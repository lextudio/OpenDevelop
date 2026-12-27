using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.Loader;
using OpenDevelop.Launchers.iPad.Programs;

namespace OpenDevelop.Launchers.Browser.Build;

/// <summary>
/// The program shares the process with the IDE, and the runtime with the programs before. No thread can be ended from outside, so <see cref="ProgramWeaver"/> makes the program ask
/// at every turn of a loop and every call whether it has ended, and the answer is an exception. For the same reason it gets
/// <see cref="ProcessMembers"/> in place of what .NET has once in a process.
/// </summary>
static partial class ProgramRun
{
	const string Here = "on the iPad", Runs = "Only programs with windows of WPF or Windows Forms, console programs and web servers";
	/// <summary>The one framework that a program can use beside .NET's own.</summary>
	const string AspNetCore = "Microsoft.AspNetCore.App";

	static readonly AssemblyLoadContext context = AssemblyLoadContext.GetLoadContext(typeof(ProgramRun).Assembly)!;
	static readonly ConcurrentDictionary<Assembly, string> files = [];
	static readonly ConcurrentQueue<Thread> threads = [];
	static readonly ConcurrentQueue<IDisposable> listeners = [];
	static int ended, copies;
	/// <summary>Set as soon as nobody has caught an exception. A debugger may stop the program before <see cref="Fail"/> ends it.</summary>
	static volatile bool failed;
	[ThreadStatic] static bool reportsFailure;
	/// <summary>In ../Windows/Surface.cs, for a program with windows.</summary>
	static Type? surface;
	static readonly string windowLibraries = Path.Combine(Path.GetDirectoryName(typeof(Uri).Assembly.Location)!, "wpf");
	static string framework = "";

	sealed class ProgramEndedException() : Exception("The program has ended.");

	/// <summary>A folder for this run.</summary>
	public static string Copies { get; set; } = "";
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
		string[] references = [.. program.GetReferencedAssemblies().Select(name => name.Name!)];
		bool hasForms = references.Contains("System.Windows.Forms"); // Maybe beside WPF.
		if (hasForms || references.Contains("PresentationFramework"))
			StartWindow(program, file, hasForms);
	}

	/// <summary>For ../Windows/Surface.cs.</summary>
	public static BlockingCollection<string> WindowMessages { get; } = [];

	static void StartWindow(Assembly program, string file, bool hasForms)
	{
		surface = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("OpenDevelop.iPad.Windows")).GetType("OpenDevelop.Launchers.iPad.Windows.Surface", throwOnError: true)!;
		// The module initializer of the program starts OpenAvalon for a desktop, unless something else is the program.
		Assembly = typeof(ProgramRun).Assembly;
		System.Reflection.Assembly.SetEntryAssembly(Assembly);
		// Once in the runtime, these look for the start code of a VB program in the entry assembly.
		foreach (string library in (string[])["PresentationFramework", .. hasForms ? ["System.Windows.Forms"] : Array.Empty<string>()])
			RuntimeHelpers.RunModuleConstructor(AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName(library)).ManifestModule.ModuleHandle);
		RuntimeHelpers.RunModuleConstructor(program.ManifestModule.ModuleHandle);
		Assembly = program;
		System.Reflection.Assembly.SetEntryAssembly(program); // WPF looks for its resources there.
		static void Send(string message) => Worker.Send(run, RunMessage.Window, message + "\n");
		Send("open\t" + Path.GetFileNameWithoutExtension(file));
		surface.GetMethod("Start")!.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [WindowMessages, (Action)CheckEnd, (Action<string>)Send, hasForms ? file : null], null);
	}

	/// <summary>On the thread of the program, at its end.</summary>
	public static void CloseWindow() => surface?.GetMethod("Stop")!.Invoke(null, null);

	/// <summary>In the packed SDK beside this library, which may be missing.</summary>
	static bool HasFramework(string name)
	{
		string folder = Path.Combine(AppContext.BaseDirectory, "../dotnet/shared", name);
		if (name != AspNetCore || !Directory.Exists(folder))
			return false;
		framework = Path.GetFullPath(Directory.GetDirectories(folder)[0]);
		return true;
	}

	public static Assembly? LoadLibrary(AssemblyName name)
	{
		// OpenAvalon is there once for all programs. Others may have another version of a library that it uses.
		if (surface != null && File.Exists(Path.Combine(windowLibraries, name.Name + ".dll")))
			return AssemblyLoadContext.Default.LoadFromAssemblyName(name);
		string? file = new[] { Home, framework }.Where(folder => folder != "")
			.Select(folder => Path.Combine(folder, name.CultureName ?? "", name.Name + ".dll")).FirstOrDefault(File.Exists);
		return file == null ? null : host.Load(file);
	}

	/// <summary>Loads a copy in a folder of its own: the runtime keeps a file that it has loaded, and would give it again after the next build.</summary>
	public static Assembly LoadProgramFile(string file)
	{
		string folder = Path.Combine(Copies, Interlocked.Increment(ref copies).ToString());
		Directory.CreateDirectory(folder);
		Assembly assembly = context.LoadFromAssemblyPath(ProgramWeaver.Weave(file, folder));
		files[assembly] = file;
		return assembly;
	}

	public static void Start(Thread thread)
	{
		Remember(thread);
		thread.Start();
	}

	/// <summary>Closes it at the end of the program: its port would stay in use.</summary>
	public static void Remember(IDisposable listener)
	{
		CheckEnd();
		listeners.Enqueue(listener);
	}

	/// <summary>Comes before the start of a thread.</summary>
	public static void Remember(Thread thread)
	{
		CheckEnd();
		threads.Enqueue(thread);
	}

	static void BeginEnd()
	{
		// In a process of its own the program would not have come to its normal end.
		if ((failed && !reportsFailure) || Interlocked.Exchange(ref ended, 1) != 0)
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
		while (listeners.TryDequeue(out IDisposable? listener))
			listener.Dispose();
		foreach (Thread thread in threads.Where(thread => thread != Thread.CurrentThread && thread.IsAlive))
			thread.Interrupt();
	}

	public static void Kill()
	{
		Interlocked.Exchange(ref ended, 1);
		WakeThreads();
	}

	/// <summary>
	/// A debugger stops when an exception leaves the user's code. That of an async void method comes from the thread pool without any, so it
	/// is sent through some here, while its thread still waits for an answer.
	/// </summary>
	public static void ShowToDebugger(Exception exception)
	{
		if (exception is ProgramEndedException)
			return;
		failed = true;
		if (IsOnStack || Assembly?.ManifestModule.GetMethod(ProgramWeaver.Rethrow) is not { } rethrow)
			return;
		try {
			rethrow.CreateDelegate<Action<ExceptionDispatchInfo>>()(ExceptionDispatchInfo.Capture(exception));
		} catch (Exception e) when (e == exception) {
			// The debugger has stopped, and the user goes on.
		}
	}

	public static void Fail(Exception exception)
	{
		if (exception is ProgramEndedException) // It has left a thread of the program.
			return;
		failed = reportsFailure = true;
		try {
			Abort(exception);
		} catch (ProgramEndedException) {
			// Now or before.
		}
	}
}
