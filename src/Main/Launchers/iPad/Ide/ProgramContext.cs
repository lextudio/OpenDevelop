using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Loader;
using OpenDevelop.Launchers.Browser;
using OpenDevelop.Launchers.Ide;

namespace OpenDevelop.Launchers.iPad.Ide;

/// <summary>
/// One run of a program of the user. It has the framework in common with the IDE; its own libraries, a console and what runs it
/// (../Programs) are loaded for this run alone.
/// </summary>
sealed class ProgramContext : AssemblyLoadContext
{
	const string Runner = "OpenDevelop.iPad.Programs";

	/// <summary>With the runner and the console.</summary>
	static string programs = "";
	/// <summary>With the reference assemblies of the framework, whose names tell it from a program's libraries.</summary>
	static string framework = "";

	readonly Type runner;
	readonly DotnetRun run;
	readonly Action<RunMessage, string> receive;
	readonly CancellationTokenSource gone = new();
	BuildHost.ProgramTurn? turn;

	/// <param name="programs">The folder with the assembly of the runner.</param>
	/// <param name="dotnet">The packed SDK.</param>
	public static void Prepare(string programs, string dotnet)
	{
		ProgramContext.programs = programs;
		framework = Directory.GetDirectories(Path.Combine(Directory.GetDirectories(Path.Combine(dotnet, "packs", "Microsoft.NETCore.App.Ref")).Single(), "ref")).Single();
		// An exception that nobody catches would end the IDE with the program.
		ExceptionHandling.SetUnhandledExceptionHandler(exception => {
			if (FindProgram(exception) is not { } program)
				return false;
			program.Call("Fail", exception);
			return true;
		});
	}

	/// <param name="receive">Called on any thread, by one at a time. The exit code comes last.</param>
	public ProgramContext(DotnetRun run, Action<RunMessage, string> receive) : base(run.ProgramFile)
	{
		(this.run, this.receive) = (run, receive);
		runner = LoadFromAssemblyPath(Path.Combine(programs, Runner + ".dll")).GetType(Runner.Replace("OpenDevelop.", "OpenDevelop.Launchers.") + ".Program", throwOnError: true)!;
		new Thread(Start) { IsBackground = true, Name = "program" }.Start();
	}

	void Start()
	{
		try {
			// The folder and the environment are those of the process, and a build needs them as well.
			turn = BuildHost.TakeTurn(() => run.DebuggedProgram ?? Path.GetFileNameWithoutExtension(run.ProgramFile!), gone.Token);
		} catch (OperationCanceledException) {
			return;
		}
		if (gone.IsCancellationRequested)
			turn.Dispose();
		else
			Call("Start", run.Arguments, run.Folder, run.Environment, (Action<int, string>)Receive);
	}

	void Receive(int kind, string text)
	{
		if ((RunMessage)kind == RunMessage.Exit)
			turn?.Dispose();
		if (!gone.IsCancellationRequested)
			receive((RunMessage)kind, text);
	}

	public void Input(string? text) => Call("Input", text);

	/// <summary>A message for the debug adapter.</summary>
	public void Debug(string message) => Call("Debug", message);

	/// <summary>The program gets no further, but a thread that computes in a library or waits outside of .NET goes on until it returns.</summary>
	public void Kill()
	{
		gone.Cancel();
		Call("Kill");
		turn?.Dispose();
	}

	void Call(string method, params object?[] arguments) => runner.GetMethod(method)!.Invoke(null, BindingFlags.DoNotWrapExceptions, null, arguments, null);

	protected override Assembly? Load(AssemblyName name)
	{
		if (name.Name is Runner or "System.Console")
			return LoadFromAssemblyPath(Path.Combine(programs, name.Name + ".dll"));
		if (name.Name!.StartsWith("Mono.Cecil", StringComparison.Ordinal) || File.Exists(Path.Combine(framework, name.Name + ".dll")))
			return Default.LoadFromAssemblyName(name);
		return (Assembly?)runner.GetMethod("Load")!.Invoke(null, [name]);
	}

	static ProgramContext? FindProgram(Exception exception) => new StackTrace(exception).GetFrames()
		.Select(frame => frame.GetMethod()?.Module.Assembly).OfType<Assembly>().Select(GetLoadContext).OfType<ProgramContext>().FirstOrDefault();
}
