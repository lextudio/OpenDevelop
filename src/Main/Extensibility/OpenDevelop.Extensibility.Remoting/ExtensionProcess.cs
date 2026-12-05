using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Hosting;
using StreamJsonRpc;

namespace OpenDevelop.Extensibility.Remoting
{
	/// <summary>What the IDE calls in an extension process.</summary>
	public interface IExtensionProcessRpc
	{
		/// <summary>
		/// Runs the command whose full type name is <paramref name="commandType"/>, with the client context the IDE
		/// captured when it was invoked. The command's exception, if any, is the call's error.
		/// </summary>
		Task ExecuteCommandAsync(string commandType, string? activeDocumentPath, string? selectedPath, CancellationToken cancellationToken);
	}

	/// <summary>
	/// Runs in the add-in host process: serves one extension assembly to the IDE over one connection, which also
	/// carries the extension's calls back to the IDE (<see cref="RemoteExtensibilityHost"/>). Like the in-process
	/// factory, it builds one service provider from the assembly's single <see cref="Extension"/>, creates each command
	/// through it once, and initializes it before its first run.
	/// </summary>
	public sealed class ExtensionProcess : IExtensionProcessRpc
	{
		readonly Assembly assembly;
		readonly OpenDevelopExtensibility extensibility;
		readonly Lazy<IServiceProvider> provider;
		readonly ConcurrentDictionary<string, Lazy<Task<Command>>> commands = new(StringComparer.Ordinal);

		ExtensionProcess(Assembly assembly, IExtensibilityHost host)
		{
			this.assembly = assembly;
			extensibility = ExtensibilityHosting.CreateExtensibility(host);
			provider = new Lazy<IServiceProvider>(BuildProvider);
		}

		/// <summary>Serves <paramref name="assembly"/> over <paramref name="stream"/> until the IDE disconnects.</summary>
		public static Task RunAsync(Stream stream, Assembly assembly)
		{
			ArgumentNullException.ThrowIfNull(stream);
			ArgumentNullException.ThrowIfNull(assembly);
			var rpc = new JsonRpc(stream);
			var host = new RemoteExtensibilityHost(rpc);
			rpc.AddLocalRpcTarget<IExtensionProcessRpc>(new ExtensionProcess(assembly, host), null);
			rpc.StartListening();
			return rpc.Completion;
		}

		public async Task ExecuteCommandAsync(string commandType, string? activeDocumentPath, string? selectedPath, CancellationToken cancellationToken)
		{
			Lazy<Task<Command>> entry = commands.GetOrAdd(commandType, type => new Lazy<Task<Command>>(() => CreateAsync(type)));
			Command command;
			try {
				command = await entry.Value.ConfigureAwait(false);
			} catch {
				// A failed creation or initialization is retried on the next invocation, as a menu click would.
				commands.TryRemove(new(commandType, entry));
				throw;
			}
			await command.ExecuteCommandAsync(new ClientContext(activeDocumentPath, selectedPath), cancellationToken).ConfigureAwait(false);
		}

		async Task<Command> CreateAsync(string commandType)
		{
			Type type = assembly.GetType(commandType, throwOnError: false)
				?? throw new ArgumentException($"{assembly.GetName().Name} has no type {commandType}.");
			if (!typeof(Command).IsAssignableFrom(type) || type.IsAbstract)
				throw new ArgumentException(commandType + " is not an extension command.");
			var command = (Command)ActivatorUtilities.CreateInstance(provider.Value, type);
			ExtensibilityHosting.AttachPart(command, extensibility);
			await command.InitializeAsync(CancellationToken.None).ConfigureAwait(false);
			return command;
		}

		IServiceProvider BuildProvider()
		{
			Type[] extensionTypes = assembly.GetTypes().Where(t => typeof(Extension).IsAssignableFrom(t) && !t.IsAbstract).ToArray();
			if (extensionTypes.Length != 1)
				throw new InvalidOperationException($"Extension assembly '{assembly.GetName().Name}' must contain exactly one class deriving from {typeof(Extension).FullName}; found {extensionTypes.Length}.");
			var extension = (Extension)Activator.CreateInstance(extensionTypes[0])!;
			var services = new ServiceCollection();
			services.AddSingleton(extensibility);
			ExtensibilityHosting.InitializeServices(extension, services);
			return services.BuildServiceProvider();
		}

		sealed class ClientContext(string? activeDocumentPath, string? selectedPath) : IClientContext
		{
			public Task<string?> GetActiveDocumentPathAsync(CancellationToken cancellationToken) => Task.FromResult(activeDocumentPath);
			public Task<string?> GetSelectedPathAsync(CancellationToken cancellationToken) => Task.FromResult(selectedPath);
		}
	}
}
