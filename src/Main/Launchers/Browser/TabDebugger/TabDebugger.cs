using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json.Nodes;
using OpenDevelop.Launchers.Browser;
using OpenDevelop.Launchers.Browser.Build;
using OpenDevelop.Launchers.Browser.Build.Debugging;

/// <summary>What ProgramLauncher in the page gives the debugger, and calls. The page's one thread runs the program, the debugger and the windows: while
/// the program is stopped, it waits in the statement where it is.</summary>
public static class TabDebugger
{
	internal static Action<int, string> Send = null!;
	internal static Func<string?> NextRequest = null!;
	/// <summary>Returns when a request may have come. Other calls into .NET can happen in between.</summary>
	internal static Action Wait = null!;
	internal static Action<bool> SetWaiting = null!;
	/// <summary>Runs Main and gives the exit code.</summary>
	internal static Func<string, string[], string, string[], Func<string, Assembly>, int> RunMain = null!;
	/// <summary>Leaves the program and tells the IDE.</summary>
	internal static Action<int> Leave = null!;
	/// <summary>Set when the IDE has set its breakpoints.</summary>
	internal static ThreadStart? Program;

	/// <summary>Until the program has ended.</summary>
	public static void Run(Action<int, string> send, Func<string?> nextRequest, Action wait, Action<bool> setWaiting,
		Func<string, string[], string, string[], Func<string, Assembly>, int> runMain, Action<int> leave)
	{
		(Send, NextRequest, Wait, SetWaiting, RunMain, Leave) = (send, nextRequest, wait, setWaiting, runMain, leave);
		DebugAdapter.Connect(0);
		SetWaiting(true);
		while (Program == null) {
			if (NextRequest() is { } request)
				DebugAdapter.Take((JsonObject)JsonNode.Parse(request)!);
			else
				Wait();
		}
		SetWaiting(false);
		Program();
	}

	/// <summary>Requests came while the program runs.</summary>
	public static void TakeRequests()
	{
		while (Execution.StoppedThread == null && NextRequest() is { } request)
			DebugAdapter.Take((JsonObject)JsonNode.Parse(request)!);
	}

	public static void Print(bool isError, string text) => ProgramRun.Host.Print(isError, text);

	/// <summary>The program ends, for whatever reason.</summary>
	public static void End(int exitCode) => ProgramRun.Host.End(exitCode);
}

/// <summary>The part of the build worker's that the debugger uses.</summary>
static class Worker
{
	public static TimeSpan PauseOfAnswers { get; set; }
	public static void Send(int run, RunMessage kind, string text) => TabDebugger.Send((int)kind, text);
	public static void StartThread(ThreadStart run) => TabDebugger.Program = run;
}

namespace OpenDevelop.Launchers.Browser.Build
{
	/// <summary>The part of the build worker's that the debugger uses.</summary>
	static class ProgramRun
	{
		public static IProgramHost Host { get; private set; } = null!;
		public static bool HasTerminal => false;
		public static bool IsOnStack => true;
		public static Assembly[] Assemblies => AppDomain.CurrentDomain.GetAssemblies();
		public static void Connect(int id, IProgramHost host) => Host = host;
		public static void CheckEnd() { }
		public static string? WhyNotDebugged(string program) => null;
		public static void End(int exitCode) => TabDebugger.Leave(exitCode);
		public static Assembly LoadProgramFile(string file) => AssemblyLoadContext.Default.LoadFromAssemblyPath(file);

		public static Assembly LoadInPlaceOf(string file, byte[] woven)
		{
			byte[] original = File.ReadAllBytes(file);
			DateTime time = File.GetLastWriteTimeUtc(file);
			try {
				File.WriteAllBytes(file, woven);
				return AssemblyLoadContext.Default.LoadFromAssemblyPath(file);
			} finally {
				File.WriteAllBytes(file, original);
				File.SetLastWriteTimeUtc(file, time);
			}
		}

		public static void Run(string file, string[] arguments, string folder, string[] environment)
			=> End(TabDebugger.RunMain(file, arguments, folder, environment, Host.Load));

		public static void WhileStopped(Action answer)
		{
			TabDebugger.SetWaiting(true);
			try {
				answer();
			} finally {
				TabDebugger.SetWaiting(false);
			}
		}

		public static JsonObject TakeRequest(BlockingCollection<JsonObject> late)
		{
			while (true) {
				if (late.TryTake(out JsonObject? first))
					return first;
				if (TabDebugger.NextRequest() is { } request)
					return (JsonObject)JsonNode.Parse(request)!;
				TabDebugger.Wait();
			}
		}
	}
}
