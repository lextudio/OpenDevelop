using System.Reflection;
using System.Runtime.Loader;

namespace OpenDevelop.Launchers.Browser.Build;

/// <summary>The program has the process of its worker for itself.</summary>
static partial class ProgramRun
{
	const string Here = "in a browser";

	static readonly Lock ending = new();

	static int ExitCode => Environment.ExitCode;

	static Assembly LoadProgramFile(string file) => AssemblyLoadContext.Default.LoadFromAssemblyPath(file);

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
	static void CheckEnd() { }
}
