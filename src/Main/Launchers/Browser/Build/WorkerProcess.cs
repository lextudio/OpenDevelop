using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json.Nodes;

namespace OpenDevelop.Launchers.Browser.Build;

/// <summary>The program has the process of its worker for itself.</summary>
static partial class ProgramRun
{
	const string Here = "in a browser", Runs = "Only console programs";

	static readonly Lock ending = new();

	static int ExitCode => Environment.ExitCode;

	static bool HasFramework(string name) => false;

	/// <summary>The page debugs a WPF program in the program's tab.</summary>
	public static string? WhyNotDebugged(string program) => ProgramWindowsReader.Read(program) == ProgramWindows.None ? null
		: $"{Path.GetFileNameWithoutExtension(program)} has windows of Windows Forms, which are not available {Here}. Console and WPF programs run there.";

	/// <summary>For the thread that has stopped.</summary>
	public static JsonObject TakeRequest(BlockingCollection<JsonObject> requests) => requests.Take();

	public static void WhileStopped(Action answer) => answer();

	/// <summary>Those that the program can use.</summary>
	public static Assembly[] Assemblies => AppDomain.CurrentDomain.GetAssemblies();

	public static Assembly LoadProgramFile(string file) => AssemblyLoadContext.Default.LoadFromAssemblyPath(file);

	/// <summary>The program may ask for the path of its assembly, so it is loaded from there. The file is put back at once.</summary>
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

	static void SetHome(string home)
	{
		AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", home + "/");
		AssemblyLoadContext.Default.Resolving += (_, name) => {
			string path = Path.Combine(home, name.CultureName ?? "", name.Name + ".dll");
			return File.Exists(path) ? host.Load(path) : null;
		};
	}

	static void SetProgram(Assembly program, string file, string[] arguments)
	{
		Assembly.SetEntryAssembly(program);
		AppDomain.CurrentDomain.UnhandledException += (_, e) => Abort(e.ExceptionObject);
		AppDomain.CurrentDomain.ProcessExit += (_, _) => End(Environment.ExitCode); // Environment.Exit
	}

	/// <summary>The first thread that ends the program goes on, and any other one waits for good.</summary>
	static void BeginEnd() => ending.Enter();

	/// <summary>Nothing of the program may run on, nor the runtime end before the message is through. The page ends this worker then.</summary>
	static void LeaveProcess() => Thread.Sleep(Timeout.Infinite);

	/// <summary>Nothing runs after the end.</summary>
	public static void CheckEnd() { }

	/// <summary>Whether this thread runs code of the program: no other one has frames of it.</summary>
	public static bool IsOnStack => true;
}
