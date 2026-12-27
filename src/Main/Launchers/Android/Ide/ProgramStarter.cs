using System.ComponentModel;
using System.IO;
using System.Windows.Threading;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui;

namespace OpenDevelop.Launchers.Android.Ide;

/// <summary>
/// Shows a program that the user runs in the Terminal pad: Android has no console windows, and a WPF program covers the IDE, so what it
/// printed is read afterwards. Everything else is a child process, as on a desktop.
/// </summary>
sealed class ProgramStarter(ITerminalProcessStarter terminals) : IProgramProcessStarter
{
	public bool StartsProcesses => true;

	public IProgramProcess Start(ProgramProcessStart start)
	{
		if (start.Arguments is [var adapter, ..] && Path.GetFileName(adapter) == "SharpDbg.Cli.dll")
			return new DebugSession(start, terminals);
		if (start.RedirectInput || start.Output != ProgramOutput.None || start.Arguments is not [var file, ..] || !file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
			|| SD.GetService<ITerminalHost>() is not { } host)
			return ChildProcessStarter.Instance.Start(start);
		var program = new ProgramInTerminal(terminals);
		_ = program.StartAsync(host, start, Path.GetFileNameWithoutExtension(file));
		return program;
	}

	sealed class ProgramInTerminal(ITerminalProcessStarter terminals) : IProgramProcess, ITerminalProcessStarter
	{
		readonly TaskCompletionSource<int> exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
		ITerminalProcess? process;
		bool isKilled;

		public async Task StartAsync(ITerminalHost host, ProgramProcessStart start, string title)
		{
			try {
				// First what a solution that was just loaded still has to do, such as opening its files again, which takes seconds: when the screen of a
				// WPF program covers the IDE, Android ends an IDE that does not answer for five. Lower priorities may never get their turn.
				await Dispatcher.Yield(DispatcherPriority.Background);
				await host.StartProgramAsync(new() {
					Executable = start.Executable,
					Arguments = start.Arguments,
					WorkingDirectory = start.WorkingDirectory,
					Environment = start.Environment?.ToDictionary() ?? [],
					Title = title,
					Starter = this,
				});
			} catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException) {
				exit.TrySetResult(-1);
				SD.MessageService.ShowError($"Could not start {title}: {ex.Message}");
			}
		}

		IReadOnlyList<string> ITerminalProcessStarter.Shells => terminals.Shells;

		async Task<ITerminalProcess> ITerminalProcessStarter.StartAsync(TerminalProcessStart start, CancellationToken cancellationToken)
		{
			var started = await terminals.StartAsync(start, cancellationToken).ConfigureAwait(false);
			lock (exit) {
				process = started;
				if (isKilled)
					started.Kill();
			}
			_ = started.Exit.ContinueWith(end => exit.TrySetResult(end.Result), TaskScheduler.Default);
			return started;
		}

		public int? ProcessId => process?.ProcessId;
		public Task<int> Exit => exit.Task;
		public bool WaitForExit(int millisecondsTimeout) => exit.Task.Wait(millisecondsTimeout);

		public void Kill(bool entireProcessTree)
		{
			lock (exit) {
				isKilled = true;
				process?.Kill();
			}
		}

		public Stream? StandardInput => null;
		public Stream? StandardOutput => null;
		public Stream? StandardError => null;

		/// <summary>The terminal shows the program on.</summary>
		public void Dispose() { }
	}
}
