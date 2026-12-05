using System;
using System.Diagnostics;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Hosting;

namespace OpenDevelop.Extensibility.Remoting
{
	/// <summary>
	/// The IDE's handle on one add-in host process: starts it for an extension assembly, connects it to the IDE's
	/// <see cref="IExtensibilityHost"/> over a named pipe, and runs the extension's commands there. A crash of the
	/// process ends <see cref="Completion"/> and fails pending calls; it does not take the IDE with it.
	/// </summary>
	public sealed class ExtensionProcessHost : IDisposable
	{
		readonly Process process;
		readonly ExtensibilityHostServer server;

		ExtensionProcessHost(Process process, ExtensibilityHostServer server)
		{
			this.process = process;
			this.server = server;
		}

		/// <param name="hostExecutable">The add-in host's apphost (OpenDevelop.Extensibility.AddInHost).</param>
		/// <param name="extensionAssembly">The full path of the extension assembly to load.</param>
		public static async Task<ExtensionProcessHost> StartAsync(string hostExecutable, string extensionAssembly, IExtensibilityHost host, CancellationToken cancellationToken)
		{
			ArgumentException.ThrowIfNullOrEmpty(hostExecutable);
			ArgumentException.ThrowIfNullOrEmpty(extensionAssembly);
			ArgumentNullException.ThrowIfNull(host);
			string pipeName = "od-ext-" + Guid.NewGuid().ToString("N");
			var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
			Process? process = null;
			try {
				var startInfo = new ProcessStartInfo(hostExecutable) { UseShellExecute = false };
				startInfo.ArgumentList.Add("--pipe");
				startInfo.ArgumentList.Add(pipeName);
				startInfo.ArgumentList.Add("--assembly");
				startInfo.ArgumentList.Add(extensionAssembly);
				process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start " + hostExecutable);
				process.EnableRaisingEvents = true;

				// Stop waiting when the process exits before it connects (a bad assembly path, a missing runtime).
				using var exited = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
				Process started = process;
				// Unsubscribed before the token source is disposed: the process may exit long after the wait.
				EventHandler onExited = (_, _) => exited.Cancel();
				started.Exited += onExited;
				try {
					if (started.HasExited)
						exited.Cancel();
					await pipe.WaitForConnectionAsync(exited.Token).ConfigureAwait(false);
				} catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
					started.WaitForExit();
					throw new InvalidOperationException($"The add-in host exited with code {started.ExitCode} before it connected.");
				} finally {
					started.Exited -= onExited;
				}
				return new ExtensionProcessHost(started, ExtensibilityHostServer.Start(host, pipe));
			} catch {
				pipe.Dispose();
				if (process is { HasExited: false })
					process.Kill(entireProcessTree: true);
				process?.Dispose();
				throw;
			}
		}

		public int ProcessId => process.Id;

		/// <summary>Completes when the process disconnects (it exited, crashed, or was disposed).</summary>
		public Task Completion => server.Completion;

		/// <inheritdoc cref="ExtensibilityHostServer.ExecuteCommandAsync"/>
		public Task ExecuteCommandAsync(string commandType, string? activeDocumentPath, string? selectedPath, CancellationToken cancellationToken)
			=> server.ExecuteCommandAsync(commandType, activeDocumentPath, selectedPath, cancellationToken);

		public void Dispose()
		{
			server.Dispose();
			try {
				if (!process.HasExited && !process.WaitForExit(TimeSpan.FromSeconds(5)))
					process.Kill(entireProcessTree: true);
			} catch (InvalidOperationException) {
			}
			process.Dispose();
		}
	}
}
