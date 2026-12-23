using System.Collections;
using System.ComponentModel;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui;

namespace OpenDevelop.Launchers.Browser;

/// <summary>`dotnet` and what it built: builds, restores, the debug adapter and the user's programs. A page starts nothing else.</summary>
sealed class ProgramStarter : IProgramProcessStarter
{
	public IProgramProcess Start(ProgramProcessStart start)
	{
		var run = new DotnetRun {
			Arguments = ArgumentsForDotnet(start),
			Environment = EnvironmentOf(start),
			Folder = string.IsNullOrEmpty(start.WorkingDirectory) ? Environment.CurrentDirectory : start.WorkingDirectory,
			RedirectsOutput = start.Output != ProgramOutput.None,
			RedirectsInput = start.RedirectInput,
			CombinesErrors = start.Output == ProgramOutput.Combined,
		};
		Dotnet.Start(run);
		return Path.GetFileName(run.ProgramFile) == "SharpDbg.Cli.dll" ? new DebugAdapter(run, start) : new Program(run, start);
	}

	static string[] ArgumentsForDotnet(ProgramProcessStart start)
	{
		string program = start.Executable;
		// The launcher that a build puts beside the program's assembly.
		if (Path.IsPathRooted(program) && Path.GetExtension(program) == "" && File.Exists(program + ".dll"))
			return [program + ".dll", .. start.Arguments];
		if (Path.GetFileNameWithoutExtension(program) == "dotnet")
			return [.. start.Arguments];
		throw new Win32Exception(2, $"A web page cannot start '{program}'.");
	}

	static string[] EnvironmentOf(ProgramProcessStart start)
		=> start.Environment != null
			? [.. start.Environment.Select(variable => $"{variable.Key}={variable.Value}")]
			: [.. Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().Select(variable => $"{variable.Key}={variable.Value}")];

	class Program(DotnetRun run, ProgramProcessStart start) : IProgramProcess
	{
		protected DotnetRun Run => run;
		public int? ProcessId => null;
		public Task<int> Exit => run.Exit;
		public Stream? StandardInput => start.RedirectInput ? run.Input : null;
		public Stream? StandardOutput => start.Output is ProgramOutput.None or ProgramOutput.ErrorOnly ? null : run.Output;
		public Stream? StandardError => start.Output is ProgramOutput.Separate or ProgramOutput.ErrorOnly ? run.Error : null;
		public bool WaitForExit(int millisecondsTimeout) => PageWait.Until(run.Exit, millisecondsTimeout);

		public void Kill(bool entireProcessTree)
		{
			if (run.Exit.IsCompleted)
				return;
			Dotnet.Kill(run);
			run.Receive(RunMessage.Exit, "137");
		}

		public void Dispose() { }
	}

	/// <summary>It runs the program itself. The IDE asks it for the program's terminal, see <see cref="Dotnet.SendToDebugAdapter"/>.</summary>
	sealed class DebugAdapter(DotnetRun run, ProgramProcessStart start) : Program(run, start), ITerminalProcessStarter
	{
		public IReadOnlyList<string> Shells => [];

		public Task<ITerminalProcess> StartAsync(TerminalProcessStart start, CancellationToken cancellationToken)
		{
			Run.DebugTerminal = new(TaskCreationOptions.RunContinuationsAsynchronously);
			return Task.FromResult<ITerminalProcess>(new Terminal(start, Run));
		}
	}
}

/// <summary>The page's command line, and programs, for the Terminal pad.</summary>
sealed class TerminalStarter : ITerminalProcessStarter
{
	public IReadOnlyList<string> Shells => [Terminal.ShellName];

	public Task<ITerminalProcess> StartAsync(TerminalProcessStart start, CancellationToken cancellationToken)
		=> Task.FromResult<ITerminalProcess>(new Terminal(start));
}
