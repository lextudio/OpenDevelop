using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;

namespace OpenDevelop.Launchers.iPad.Programs;

/// <summary>
/// One run of a program of the user. It has the framework in common with the others; its own libraries, a console and what runs it
/// (this assembly once more) are loaded for this run alone.
/// </summary>
sealed class ProgramContext : AssemblyLoadContext
{
	static readonly string folder = Path.GetDirectoryName(typeof(ProgramContext).Assembly.Location)!;
	// The core library is beside the runtime, the others are together.
	static readonly string framework = Path.GetDirectoryName(typeof(Uri).Assembly.Location)!;
	static readonly string runnerName = typeof(ProgramContext).Assembly.GetName().Name!;

	static readonly TimeSpan timeToStop = TimeSpan.FromMilliseconds(100);

	readonly Type runner;

	public ProgramContext() => runner = LoadFromAssemblyPath(Path.Combine(folder, runnerName + ".dll")).GetType(typeof(Program).FullName!, throwOnError: true)!;

	public void Start(string[] arguments, string folder, string[] environment, string copies, Action<int, string> answer) => Call(nameof(Program.Start), arguments, folder, environment, copies, answer);
	public void Input(string? text) => Call(nameof(Program.Input), text);
	public void SendToWindow(string messages) => Call(nameof(Program.SendToWindow), messages);
	public void Kill() => Call(nameof(Program.Kill));

	void Call(string method, params object?[] arguments) => runner.GetMethod(method)!.Invoke(null, BindingFlags.DoNotWrapExceptions, null, arguments, null);

	protected override Assembly? Load(AssemblyName name)
	{
		if (name.Name == runnerName || name.Name == "System.Console")
			return LoadFromAssemblyPath(Path.Combine(folder, name.Name + ".dll"));
		if (name.Name!.StartsWith("Mono.Cecil", StringComparison.Ordinal) || File.Exists(Path.Combine(framework, name.Name + ".dll")))
			return Default.LoadFromAssemblyName(name);
		return (Assembly?)runner.GetMethod(nameof(Program.Load))!.Invoke(null, [name]);
	}

	/// <summary>Ends the program that the exception comes from.</summary>
	/// <returns>Whether there is one.</returns>
	public static bool TakeException(Exception exception)
	{
		var program = new StackTrace(exception).GetFrames()
			.Select(frame => frame.GetMethod()?.Module.Assembly).OfType<Assembly>().Select(GetLoadContext).OfType<ProgramContext>().FirstOrDefault();
		if (program == null)
			return false;
		if (!Debugger.IsAttached)
			program.Call(nameof(Program.Fail), exception);
		else {
			program.Call(nameof(Program.ShowToDebugger), exception);
			// The debugger stops the program when the runtime has taken the exception, which is after this.
			new Thread(() => {
				Thread.Sleep(timeToStop);
				program.Call(nameof(Program.Fail), exception);
			}) { IsBackground = true }.Start();
		}
		return true;
	}
}
