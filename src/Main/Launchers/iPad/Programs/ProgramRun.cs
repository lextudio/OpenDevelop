using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using OpenDevelop.Launchers.Browser.Build.Debugging;
using OpenDevelop.Launchers.iPad.Programs;

namespace OpenDevelop.Launchers.Browser.Build;

/// <summary>
/// The program shares the process with the IDE, and the runtime with the programs before. No thread can be ended from outside, so <see cref="ProgramWeaver"/> makes the program ask
/// at every turn of a loop and every call whether it has ended, and the answer is an exception. For the same reason it gets
/// <see cref="ProcessMembers"/> in place of what .NET has once in a process.
/// </summary>
static partial class ProgramRun
{
	const string Here = "on the iPad";

	static readonly AssemblyLoadContext context = AssemblyLoadContext.GetLoadContext(typeof(ProgramRun).Assembly)!;
	static readonly ConcurrentDictionary<Assembly, string> files = [];
	static readonly ConcurrentQueue<Thread> threads = [];
	static int ended;

	sealed class ProgramEndedException() : Exception("The program has ended.");

	public static bool HasEnded => ended != 0;
	public static int ExitCode { get; set; }
	/// <summary>With a slash at its end, as .NET has it.</summary>
	public static string Home { get; private set; } = "";
	public static Assembly? Assembly { get; private set; }
	public static string[] CommandLine { get; private set; } = [];

	/// <summary>Those that the program can use: not those of programs before.</summary>
	public static Assembly[] Assemblies => [.. context.Assemblies, .. AssemblyLoadContext.Default.Assemblies.Where(assembly => assembly.GetName().Name!.StartsWith("System", StringComparison.Ordinal))];

	/// <summary>Whether this thread runs code of the program. The thread pool is also that of the programs before.</summary>
	public static bool IsOnStack => new StackTrace().GetFrames().Any(frame => frame.GetMethod()?.Module.Assembly is { } assembly && files.ContainsKey(assembly));

	public static string? FileOf(Assembly assembly) => files.GetValueOrDefault(assembly);

	static void SetHome(string home) => Home = home + "/";

	static void SetProgram(Assembly program, string file, string[] arguments)
	{
		(Assembly, CommandLine) = (program, [file, .. arguments]);
		if (program.GetReferencedAssemblies().Any(name => name.Name is "PresentationFramework" or "System.Windows.Forms")) {
			host.Print(isError: true, $"{Path.GetFileName(file)} has windows of its own, which do not work {Here}. Only console programs run there.\n");
			End(MissingFramework);
		}
	}

	public static Assembly? LoadLibrary(AssemblyName name)
	{
		string file = Path.Combine(Home, name.CultureName ?? "", name.Name + ".dll");
		return Home != "" && File.Exists(file) ? host.Load(file) : null;
	}

	/// <summary>From memory: the runtime keeps a file that it has loaded, and would give it again after the next build.</summary>
	public static Assembly LoadProgramFile(string file)
	{
		var (image, symbols) = ProgramWeaver.Weave(file);
		return Load(file, image, symbols);
	}

	public static Assembly LoadInPlaceOf(string file, byte[] woven) => Load(file, woven, symbols: null);

	static Assembly Load(string file, byte[] image, byte[]? symbols)
	{
		Assembly assembly = context.LoadFromStream(new MemoryStream(image), symbols == null ? null : new MemoryStream(symbols));
		files[assembly] = file;
		return assembly;
	}

	public static void Start(Thread thread)
	{
		Remember(thread);
		thread.Start();
	}

	/// <summary>Comes before the start of a thread.</summary>
	public static void Remember(Thread thread)
	{
		CheckEnd();
		threads.Enqueue(thread);
	}

	static void BeginEnd()
	{
		if (Interlocked.Exchange(ref ended, 1) != 0)
			throw new ProgramEndedException();
	}

	static void LeaveProcess()
	{
		WakeThreads();
		throw new ProgramEndedException();
	}

	public static void CheckEnd()
	{
		if (Volatile.Read(ref ended) != 0)
			throw new ProgramEndedException();
	}

	/// <summary>Those that sleep or wait go on with an exception.</summary>
	static void WakeThreads()
	{
		Execution.Release();
		foreach (Thread thread in threads.Where(thread => thread != Thread.CurrentThread && thread.IsAlive))
			thread.Interrupt();
	}

	public static void Kill()
	{
		Interlocked.Exchange(ref ended, 1);
		WakeThreads();
	}

	public static void Fail(Exception exception)
	{
		try {
			Abort(exception);
		} catch (ProgramEndedException) {
			// Now or before.
		}
	}
}
