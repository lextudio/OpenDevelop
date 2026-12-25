using System.Collections.Concurrent;
using System.ComponentModel;
using System.Windows;
using OpenDevelop.Launchers.iPad.Ide;

namespace OpenDevelop.Launchers.Browser;

/// <summary>Programs run in the IDE's process, one at a time: the folder and the environment belong to the process.</summary>
static partial class Dotnet
{
	public const string Here = "on the iPad";

	const int Killed = 137;
	/// <summary>How long a program waits for the window, so that it cannot print faster than the window shows it. Not for good: the window may
	/// wait for the program at that moment.</summary>
	static readonly TimeSpan longestWait = TimeSpan.FromSeconds(1);

	static readonly ConcurrentDictionary<int, ProgramContext> programs = [];

	static void RunCommand(DotnetRun run) => throw new Win32Exception(2, $"'dotnet {run.Arguments.FirstOrDefault()}' cannot start {Here}.");

	/// <returns>Whether it runs here.</returns>
	static bool RunProgram(DotnetRun run, string name)
	{
		foreach (int id in programs.Keys) {
			Kill(id);
			Receive(id, RunMessage.Exit, Killed.ToString());
		}
		programs[run.Id] = new ProgramContext(run, (kind, text) => ReceiveFromProgram(run, kind, text));
		return true;
	}

	static void ReceiveFromProgram(DotnetRun run, RunMessage kind, string text)
	{
		if (kind == RunMessage.Exit)
			programs.TryRemove(run.Id, out _);
		// The caller of a redirected run reads from a stream, on a thread of its own. Anything else is shown.
		if (run.RedirectsOutput && run.Terminal == null)
			Receive(run.Id, kind, text);
		else
			Application.Current.Dispatcher.InvokeAsync(() => Receive(run.Id, kind, text)).Task.Wait(longestWait);
	}

	static void SendInput(int id, string? text)
	{
		if (programs.TryGetValue(id, out ProgramContext? program))
			program.Input(text);
	}

	static void Kill(int id)
	{
		if (programs.TryRemove(id, out ProgramContext? program))
			program.Kill();
	}

	static void SendDebugMessage(int id, string message)
	{
		if (programs.TryGetValue(id, out ProgramContext? program))
			program.Debug(message);
	}
}
