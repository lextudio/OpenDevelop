using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using ICSharpCode.SharpDevelop.Gui;
using LibGhostty;

namespace OpenDevelop.Launchers.Android.Ide;

/// <summary>The terminal's programs: processes in a pseudo-terminal of LibGhostty.Net, because Porta.Pty does not run on Android.</summary>
sealed class TerminalStarter(string addIn) : ITerminalProcessStarter
{
	public IReadOnlyList<string> Shells { get; } = ["/system/bin/sh"];

	public Task<ITerminalProcess> StartAsync(TerminalProcessStart start, CancellationToken cancellationToken)
	{
		// The library is the Terminal add-in's, not the shell's.
		AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(addIn, "LibGhostty.Net.dll"));
		return StartCoreAsync(start, cancellationToken);
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	async Task<ITerminalProcess> StartCoreAsync(TerminalProcessStart start, CancellationToken cancellationToken)
	{
		Environment.SetEnvironmentVariable("LIBGHOSTTY_NATIVE_DIR", Path.Combine(addIn, "runtimes", GhosttyRuntimeAssets.RuntimeIdentifier, "native"));
		return new Program(await GhosttyPtyConnectionFactory.StartAsync(new GhosttyPtyOptions {
			Name = "OpenDevelop",
			Cols = start.Columns,
			Rows = start.Rows,
			App = start.Executable,
			Cwd = start.WorkingDirectory,
			CommandLine = start.Arguments?.ToArray() ?? ["-l"],
			Environment = new Dictionary<string, string>(start.Environment),
		}, cancellationToken).ConfigureAwait(false));
	}

	sealed class Program : ITerminalProcess
	{
		readonly IGhosttyPtyConnection pty;
		readonly TaskCompletionSource<int> exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public Program(IGhosttyPtyConnection pty)
		{
			this.pty = pty;
			pty.ProcessExited += (_, e) => exit.TrySetResult(e.ExitCode);
			// It can end before the line above.
			if (pty.WaitForExit(0))
				exit.TrySetResult(pty.ExitCode);
		}

		public int? ProcessId => pty.Pid;

		public string? CurrentDirectory {
			get {
				try {
					return File.ResolveLinkTarget($"/proc/{pty.Pid}/cwd", false)?.FullName;
				} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
					return null;
				}
			}
		}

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
				// It has ended meanwhile.
			}
			pty.Dispose();
			exit.TrySetResult(-1);
		}
	}
}
