// The desktop's way to start a designer host: a child process that connects back to a port of
// the loopback interface.

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.Designer.Remote
{
	public sealed class ProcessDesignerHostStarter : IDesignerHostStarter
	{
		public static ProcessDesignerHostStarter Instance { get; } = new ProcessDesignerHostStarter();

		ProcessDesignerHostStarter() { }

		// A relative path would be looked up in whatever the current directory is.
		public bool CanStart(string hostAssembly) => Path.IsPathFullyQualified(hostAssembly) && File.Exists(hostAssembly);

		public async Task<IDesignerHostConnection> StartAsync(DesignerHostStart start, CancellationToken cancellationToken)
		{
			if (String.IsNullOrEmpty(start.HostAssembly) || !File.Exists(start.HostAssembly))
				throw new FileNotFoundException("The out-of-process designer host is not deployed.", start.HostAssembly);

			using var listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			var port = ((IPEndPoint)listener.LocalEndpoint).Port;

			var startInfo = new ProcessStartInfo(start.Program, start.CommandLine(port)) {
				UseShellExecute = false,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				CreateNoWindow = true
			};
			if (!String.IsNullOrEmpty(start.WorkingDirectory))
				startInfo.WorkingDirectory = start.WorkingDirectory;
			foreach (var variable in start.Environment)
				startInfo.Environment[variable.Key] = variable.Value;
			start.Configure?.Invoke(startInfo);

			var connection = new Connection(startInfo);
			try {
				// Drain stdout/stderr immediately, before waiting on the TCP accept below - the child's
				// pipes are redirected from the moment Start() returns, and their OS buffer is finite.
				// If the child writes enough startup output (WPF/LibreWPF banners, warnings) before it
				// gets around to connecting, and nothing is reading those pipes yet, the child blocks
				// on its own Console.Write and never connects - while this host sits waiting on
				// AcceptTcpClientAsync below. Starting the pumps here, rather than only after a
				// successful handshake, removes that deadlock window entirely.
				connection.Start(start.Output);

				// Fail fast if the child process exits before connecting — don't wait the
				// full timeout on TCP accept when the child has already crashed.
				using var stopWaiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
				var accepted = listener.AcceptTcpClientAsync(stopWaiting.Token).AsTask();
				try {
					var first = await Task.WhenAny(accepted, connection.Exited)
						.WaitAsync(start.ConnectTimeout, cancellationToken).ConfigureAwait(false);
					if (first != accepted)
						throw new DesignerHostExitedException(await connection.Exited.ConfigureAwait(false));
					connection.Attach(await accepted.ConfigureAwait(false));
				} catch {
					stopWaiting.Cancel();
					// A connection that arrived just now has no owner any more.
					_ = accepted.ContinueWith(task => {
						if (task.IsCompletedSuccessfully)
							task.Result.Dispose();
						else
							_ = task.Exception;
					}, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
					throw;
				}
				return connection;
			} catch {
				connection.Kill();
				connection.Dispose();
				throw;
			}
		}

		sealed class Connection : IDesignerHostConnection
		{
			readonly Process process;
			readonly TaskCompletionSource<int?> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
			TcpClient? tcp;
			int processId;
			bool started;

			public Connection(ProcessStartInfo startInfo)
			{
				process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
				// Process.HasExited runs this handler inline on whoever asked. Whoever waits for Exited continues on another
				// thread (see the task's options), so nothing of theirs runs inside a caller that holds a lock.
				process.Exited += (_, _) => exited.TrySetResult(ExitCode());
			}

			public void Start(Action<string> output)
			{
				process.Start();
				started = true;
				processId = process.Id;
				_ = PumpAsync(process.StandardOutput, output);
				_ = PumpAsync(process.StandardError, output);
			}

			public void Attach(TcpClient client)
			{
				tcp = client;
				Stream = client.GetStream();
			}

			public Stream Stream { get; private set; } = Stream.Null;
			public int? ProcessId => processId;
			public Task<int?> Exited => exited.Task;

			public bool HasExited {
				get {
					try {
						return process.HasExited;
					} catch (InvalidOperationException) {
						return true; // disposed
					}
				}
			}

			public TimeSpan? ProcessorTime {
				get {
					try {
						return process.TotalProcessorTime;
					} catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException) {
						return null; // ended or disposed
					}
				}
			}

			int? ExitCode()
			{
				try {
					return process.ExitCode;
				} catch (InvalidOperationException) {
					return null; // disposed between the end and this read
				}
			}

			public void Kill()
			{
				try {
					if (!process.HasExited)
						process.Kill(entireProcessTree: true);
				} catch (InvalidOperationException) {
					// The child exited, or this was disposed, between the check and the kill (a Process whose
					// handle is gone reports "No process is associated with this object"). Either way it is gone, and
					// letting this escape would replace the error that made the caller end the host.
				} catch (Win32Exception) {
					// Access denied or already terminating: the same race, seen from the OS.
				}
			}

			/// <summary>Closes the channel and gives the child a moment to end by itself.</summary>
			public void Dispose()
			{
				try { tcp?.Dispose(); } catch { }
				try {
					if (started && !process.WaitForExit(3000))
						process.Kill(entireProcessTree: true);
				} catch { }
				exited.TrySetResult(started ? ExitCode() : null);
				try { process.Dispose(); } catch { }
			}

			static async Task PumpAsync(StreamReader reader, Action<string> output)
			{
				try {
					while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line) {
						try {
							output(line);
						} catch {
							// A subscriber's failure must not stop draining the child's pipes: that buffer
							// is finite, and a full one blocks the child on its own Console.Write.
						}
					}
				} catch { }
			}
		}
	}
}
