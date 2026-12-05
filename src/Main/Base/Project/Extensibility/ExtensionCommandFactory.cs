using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.Threading;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Hosting;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// Creates the AddInTree command for a <see cref="Command"/> of the OpenDevelop.Extensibility API
	/// (doc/technotes/extensibility-v2-design.md, phase 1). Each extension assembly gets one service provider, built from
	/// its single <see cref="Extension"/> class; commands are created through it, so they get constructor injection.
	/// </summary>
	public sealed class ExtensionCommandFactory
	{
		readonly OpenDevelopExtensibility extensibility;
		readonly Func<object, IClientContext> clientContextFactory;
		readonly Func<Func<Task>, Task> runInBackground;
		readonly Action<Exception> reportError;
		readonly ConcurrentDictionary<Assembly, Lazy<IServiceProvider>> providers = new ConcurrentDictionary<Assembly, Lazy<IServiceProvider>>();

		/// <param name="host">The IDE services the API is built on.</param>
		/// <param name="clientContextFactory">Captures the context of one command invocation (on the UI thread) from the menu's caller.</param>
		/// <param name="runInBackground">Starts a command's work; the IDE passes a joinable task on the thread pool.</param>
		/// <param name="reportError">Reports an exception thrown by a command.</param>
		public ExtensionCommandFactory(IExtensibilityHost host, Func<object, IClientContext> clientContextFactory, Func<Func<Task>, Task> runInBackground, Action<Exception> reportError)
		{
			this.extensibility = ExtensibilityHosting.CreateExtensibility(host ?? throw new ArgumentNullException(nameof(host)));
			this.clientContextFactory = clientContextFactory ?? throw new ArgumentNullException(nameof(clientContextFactory));
			this.runInBackground = runInBackground ?? throw new ArgumentNullException(nameof(runInBackground));
			this.reportError = reportError ?? throw new ArgumentNullException(nameof(reportError));
		}

		/// <summary>
		/// Returns the command for <paramref name="type"/>, or null when it is not an extension <see cref="Command"/>.
		/// </summary>
		public ExtensionCommandAdapter Create(Type type)
		{
			if (type == null)
				throw new ArgumentNullException(nameof(type));
			if (!typeof(Command).IsAssignableFrom(type) || type.IsAbstract)
				return null;
			IServiceProvider provider = providers.GetOrAdd(type.Assembly, a => new Lazy<IServiceProvider>(() => BuildProvider(a))).Value;
			var command = (Command)ActivatorUtilities.CreateInstance(provider, type);
			ExtensibilityHosting.AttachPart(command, extensibility);
			return new ExtensionCommandAdapter(command, clientContextFactory, runInBackground, reportError);
		}

		IServiceProvider BuildProvider(Assembly assembly)
		{
			var extensionTypes = assembly.GetTypes().Where(t => typeof(Extension).IsAssignableFrom(t) && !t.IsAbstract).ToArray();
			if (extensionTypes.Length != 1)
				throw new InvalidOperationException($"Extension assembly '{assembly.GetName().Name}' must contain exactly one class deriving from {typeof(Extension).FullName}; found {extensionTypes.Length}.");
			var extension = (Extension)Activator.CreateInstance(extensionTypes[0]);
			var services = new ServiceCollection();
			services.AddSingleton(extensibility);
			ExtensibilityHosting.InitializeServices(extension, services);
			return services.BuildServiceProvider();
		}
	}

	/// <summary>
	/// The AddInTree side of an extension <see cref="Command"/>: a WPF command whose execution captures the client
	/// context and runs <see cref="Command.ExecuteCommandAsync"/> off the UI thread.
	/// </summary>
	public sealed class ExtensionCommandAdapter : System.Windows.Input.ICommand
	{
		readonly Command command;
		readonly Func<object, IClientContext> clientContextFactory;
		readonly Func<Func<Task>, Task> runInBackground;
		readonly Action<Exception> reportError;
		readonly AsyncLazy<bool> initialization;

		internal ExtensionCommandAdapter(Command command, Func<object, IClientContext> clientContextFactory, Func<Func<Task>, Task> runInBackground, Action<Exception> reportError)
		{
			this.command = command;
			this.clientContextFactory = clientContextFactory;
			this.runInBackground = runInBackground;
			this.reportError = reportError;
			// No JoinableTaskFactory: initialization runs on the thread pool and never needs the UI thread.
			this.initialization = new AsyncLazy<bool>(async () => {
				await command.InitializeAsync(CancellationToken.None).ConfigureAwait(false);
				return true;
			}, null);
		}

		/// <summary>The extension command this adapter runs.</summary>
		public Command Command => command;

		event EventHandler System.Windows.Input.ICommand.CanExecuteChanged { add { } remove { } }

		public bool CanExecute(object parameter) => true;

		public void Execute(object parameter) => _ = ExecuteAsync(parameter);

		/// <summary>
		/// Runs the command once. Exceptions are reported, not thrown, as they would be from a menu click.
		/// </summary>
		/// <param name="parameter">The menu's caller (the Solution Explorer node, the text editor, ...), or null.</param>
		public Task ExecuteAsync(object parameter = null)
		{
			IClientContext context = clientContextFactory(parameter);
			return runInBackground(async () => {
				try {
					await initialization.GetValueAsync().ConfigureAwait(false);
					await command.ExecuteCommandAsync(context, CancellationToken.None).ConfigureAwait(false);
				} catch (Exception ex) {
					reportError(ex);
				}
			});
		}
	}
}
