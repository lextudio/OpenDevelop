using System.Runtime.InteropServices;
using ICSharpCode.SharpDevelop.Gui;
using Porta.Pty;

namespace OpenDevelop.Terminal
{
	/// <summary>Starts processes of the operating system in a pseudo-terminal of Porta.Pty: a Unix helper, or ConPTY on Windows.</summary>
	sealed class PortaPtyStarter : ITerminalProcessStarter
	{
		public static readonly PortaPtyStarter Instance = new PortaPtyStarter();

		static PortaPtyStarter()
		{
			// Porta.Pty installs its own resolver for conpty.dll on Windows. Registering a second
			// resolver for the same assembly makes PseudoConsole's static constructor fail.
			if (OperatingSystem.IsWindows())
				return;
			// Porta.Pty imports its helper with DllImportSearchPath.AssemblyDirectory, i.e. next to
			// the add-in DLL, but NuGet leaves it under runtimes/<rid>/native/.
			NativeLibrary.SetDllImportResolver(typeof(PtyProvider).Assembly, (name, assembly, searchPath) => {
				if (!name.Contains("porta_pty", StringComparison.Ordinal))
					return IntPtr.Zero;
				string file = OperatingSystem.IsMacOS() ? "libporta_pty.dylib" : "libporta_pty.so";
				string candidate = Path.Combine(TerminalSession.AddInDirectory, "runtimes", TerminalSession.RuntimeId, "native", file);
				return File.Exists(candidate) ? NativeLibrary.Load(candidate) : IntPtr.Zero;
			});
		}

		public IReadOnlyList<string> Shells => TerminalShells.DetectInstalled();

		public async Task<ITerminalProcess> StartAsync(TerminalProcessStart start, CancellationToken cancellationToken)
		{
			// Porta.Pty quotes every argument, and cmd.exe does not know a quoted /c.
			bool cmd = OperatingSystem.IsWindows() && CmdCommandLine.Applies(start.Executable, start.Arguments);
			var pty = await PtyProvider.SpawnAsync(new PtyOptions {
				Name = "OpenDevelop",
				Cols = start.Columns,
				Rows = start.Rows,
				Cwd = start.WorkingDirectory,
				App = start.Executable,
				CommandLine = cmd ? CmdCommandLine.Write(start.Arguments)
					: start.Arguments?.ToArray() ?? (OperatingSystem.IsWindows() ? Array.Empty<string>() : new[] { "-l" }),
				VerbatimCommandLine = cmd,
				Environment = new Dictionary<string, string>(start.Environment),
			}, cancellationToken).ConfigureAwait(false);
			return new PortaPtyProcess(pty);
		}

		sealed class PortaPtyProcess : ITerminalProcess
		{
			readonly IPtyConnection pty;
			readonly TaskCompletionSource<int> exit = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

			public PortaPtyProcess(IPtyConnection pty)
			{
				this.pty = pty;
				pty.ProcessExited += (_, e) => exit.TrySetResult(e.ExitCode);
				// The event is raised once, and a short program can end before the line above.
				if (pty.WaitForExit(0))
					exit.TrySetResult(pty.ExitCode);
			}

			public int? ProcessId => pty.Pid;
			public string CurrentDirectory => TerminalProcessInfo.GetWorkingDirectory(pty.Pid);
			public Task<int> Exit => exit.Task;
			public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken) => pty.ReaderStream.ReadAsync(buffer, cancellationToken);

			public void Write(ReadOnlySpan<byte> data)
			{
				pty.WriterStream.Write(data);
				pty.WriterStream.Flush();
			}

			public void Resize(int columns, int rows) => pty.Resize(columns, rows);

			public void Kill()
			{
				if (!exit.Task.IsCompleted)
					pty.Kill();
			}

			public void Dispose()
			{
				try {
					Kill();
				} catch (Exception ex) when (ex is InvalidOperationException or IOException) {
				}
				pty.Dispose();
				exit.TrySetResult(-1); // Porta.Pty on Windows reports no end after this
			}
		}
	}
}
