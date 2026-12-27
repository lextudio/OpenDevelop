#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace ICSharpCode.SharpDevelop;

/// <summary>
/// Starts programs through <see cref="Process"/> on every platform. A handle of our own pipe must never be
/// inheritable while some other process may start: that process would inherit it, and the reader would wait for the
/// end of the output until that unrelated process ended too. <see cref="Process"/> makes the handles inheritable
/// only inside the lock that all its starts share, so nothing else started here can pick them up.
/// </summary>
public sealed class ChildProcessStarter : IProgramProcessStarter
{
	public static ChildProcessStarter Instance { get; } = new ChildProcessStarter();

	ChildProcessStarter() { }

	public bool StartsProcesses => true;

	/// <summary>What starts the IDE's programs: the registered service, or <see cref="Instance"/>.</summary>
	public static IProgramProcessStarter Current => SD.GetService<IProgramProcessStarter>() ?? Instance;

	public IProgramProcess Start(ProgramProcessStart start)
	{
		var startInfo = new ProcessStartInfo(start.Executable) {
			UseShellExecute = false,
			// A GUI process has no console to share, so a console program gets a window of its own without this flag.
			CreateNoWindow = start.CreateNoWindow,
			WorkingDirectory = start.WorkingDirectory ?? "",
			RedirectStandardInput = start.RedirectInput,
			RedirectStandardOutput = start.Output is ProgramOutput.OutputOnly or ProgramOutput.Separate,
			RedirectStandardError = start.Output is ProgramOutput.ErrorOnly or ProgramOutput.Separate,
		};
		if (start.WindowsArguments != null && OperatingSystem.IsWindows()) {
			startInfo.Arguments = start.WindowsArguments;
		} else {
			foreach (string argument in start.Arguments)
				startInfo.ArgumentList.Add(argument);
		}
		if (start.Environment != null) {
			// It is the whole environment, so a variable the caller removed stays removed.
			startInfo.Environment.Clear();
			foreach (var pair in start.Environment)
				startInfo.Environment[pair.Key] = pair.Value;
		}

		if (start.Output != ProgramOutput.Combined)
			return new ChildProcess(startInfo, null);

		SafeFileHandle.CreateAnonymousPipe(out SafeFileHandle read, out SafeFileHandle write);
		try {
			startInfo.StandardOutputHandle = write;
			startInfo.StandardErrorHandle = write;
			return new ChildProcess(startInfo, read);
		} catch {
			read.Dispose();
			throw;
		} finally {
			// The process has its own copies; the reader sees the end only when ours is closed too.
			write.Dispose();
		}
	}

	sealed class ChildProcess : IProgramProcess
	{
		readonly Process process;
		readonly TaskCompletionSource<int> exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public ChildProcess(ProcessStartInfo startInfo, SafeFileHandle? combined)
		{
			process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
			process.Exited += (_, _) => SetExit();
			try {
				process.Start();
				ProcessId = process.Id;
				StandardInput = startInfo.RedirectStandardInput ? process.StandardInput.BaseStream : null;
				StandardOutput = combined != null ? new FileStream(combined, FileAccess.Read)
					: startInfo.RedirectStandardOutput ? process.StandardOutput.BaseStream : null;
				StandardError = startInfo.RedirectStandardError ? process.StandardError.BaseStream : null;
			} catch {
				process.Dispose();
				throw;
			}
		}

		public int? ProcessId { get; }
		public Stream? StandardInput { get; }
		public Stream? StandardOutput { get; }
		public Stream? StandardError { get; }
		public Task<int> Exit => exit.Task;

		void SetExit()
		{
			try {
				exit.TrySetResult(process.ExitCode);
			} catch (InvalidOperationException) {
				// Disposed at the same moment; nobody waits any more.
			}
		}

		public bool WaitForExit(int millisecondsTimeout)
		{
			if (exit.Task.IsCompleted)
				return true;
			if (!process.WaitForExit(millisecondsTimeout))
				return false;
			SetExit();
			return true;
		}

		public void Kill(bool entireProcessTree) => process.Kill(entireProcessTree);

		public void Dispose()
		{
			StandardInput?.Dispose();
			StandardOutput?.Dispose();
			StandardError?.Dispose();
			process.Dispose();
		}
	}
}
