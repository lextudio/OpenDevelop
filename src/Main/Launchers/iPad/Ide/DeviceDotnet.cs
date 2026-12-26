using System.Collections.Concurrent;
using System.Windows;
using OpenDevelop.Launchers.iPad.Ide;

namespace OpenDevelop.Launchers.Browser;

/// <summary>Programs run in the IDE's process, one at a time: the folder belongs to the process.</summary>
static partial class Dotnet
{
	public const string Here = "on the iPad";
	/// <summary>The user's files.</summary>
	public static string Home { get; } = Environment.GetEnvironmentVariable("HOME")!;

	public const int Killed = 137;
	/// <summary>How long a program waits for the window, so that it cannot print faster than the window shows it. Not for good: the window may
	/// wait for the program at that moment.</summary>
	static readonly TimeSpan longestWait = TimeSpan.FromSeconds(1);

	static readonly ConcurrentDictionary<int, IRun> programs = [];

	static void RunCommand(DotnetRun run) => programs[run.Id] = new TypedCommand(run, (kind, text) => ReceiveFromProgram(run, kind, text));

	/// <returns>Whether it runs here.</returns>
	static bool RunProgram(DotnetRun run, string name)
	{
		foreach (int id in programs.Where(other => other.Value is not TypedCommand).Select(other => other.Key)) {
			Kill(id);
			Receive(id, RunMessage.Exit, Killed.ToString());
		}
		void ReceiveFromRun(RunMessage kind, string text) => ReceiveFromProgram(run, kind, text);
		programs[run.Id] = name == DebugAdapter ? new DebugSession(run, ReceiveFromRun) : new RunningProgram(run, ReceiveFromRun);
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
		if (programs.TryGetValue(id, out IRun? program))
			program.Input(text);
	}

	static void Kill(int id)
	{
		if (programs.TryRemove(id, out IRun? program))
			program.Kill();
	}

	static void SendDebugMessage(int id, string message)
	{
		if (programs.TryGetValue(id, out IRun? program))
			program.Debug(message);
	}
}
