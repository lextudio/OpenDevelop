using System.Diagnostics;
using System.Runtime.InteropServices.JavaScript;
using OpenDevelop.Launchers.Browser;
using OpenDevelop.Launchers.Browser.Build;
using OpenDevelop.Launchers.Browser.Build.Debugging;

/// <summary>The page's `dotnet`, in a web worker: takes command lines and answers with their output and exit code.</summary>
static partial class Worker
{
	/// <summary>MSBuild and Roslyn go deeper than the 1 MB that a thread gets by default.</summary>
	const int StackSize = 16 << 20;
	/// <summary>MSBuild has state for the whole process, such as the current folder: one run at a time.</summary>
	static readonly Lock turn = new();

	[JSImport("answer", "worker")]
	private static partial void Answer(int run, int kind, string text);

	/// <summary>Returns at once.</summary>
	/// <param name="environment">NAME=value</param>
	[JSExport]
	internal static Task Run(int id, string folder, string[] arguments, string[] environment)
	{
		StartThread(() => RunOnThread(id, folder, arguments, environment));
		return Task.CompletedTask; // The multithreaded runtime lets JavaScript call only asynchronous methods.
	}

	public static void StartThread(ThreadStart run) => new Thread(run, StackSize) { IsBackground = true }.Start();

	static void RunOnThread(int id, string folder, string[] arguments, string[] environment)
	{
		if (arguments is [var program, .. var rest] && program.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) {
			if (Path.GetFileName(program) == DebugAdapter.FileName) {
				DebugAdapter.Run(id);
			} else {
				ProgramRun.Connect(id);
				ProgramRun.Run(Path.GetFullPath(program, folder), rest, folder, environment);
			}
			return;
		}
		int exitCode = 1;
		var clock = Stopwatch.StartNew();
		var output = new LineWriter(text => Send(id, RunMessage.Output, text));
		var error = new LineWriter(text => Send(id, RunMessage.Error, text));
		lock (turn) {
			try {
				exitCode = DotnetCommand.Run(folder, arguments, environment, output, error);
			} catch (Exception e) {
				error.WriteLine(e.ToString());
			}
			output.Flush();
			error.Flush();
		}
		Console.WriteLine($"{string.Join(' ', arguments)}: exit {exitCode} in {clock.ElapsedMilliseconds} ms");
		Send(id, RunMessage.Exit, exitCode.ToString());
	}

	/// <summary>
	/// Builds a small project before the page's first run. In the first build of a worker, .NET 11.0.1's interpreter fails now and then when
	/// several threads call a method for the first time ("NIY encountered in method"), and ends the runtime: in one worker of eight, but in
	/// no later build of any. The page starts another worker when that happens, before anybody has waited for a build. The first real one is faster, too.
	/// </summary>
	static Task WarmUp()
	{
		var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		StartThread(() => {
			string folder = Directory.CreateTempSubdirectory().FullName, project = Path.Combine(folder, "WarmUp.csproj");
			var output = new StringWriter();
			int exitCode = 1;
			try {
				File.WriteAllText(project, $"""
					<Project Sdk="Microsoft.NET.Sdk">
					  <PropertyGroup>
					    <OutputType>Exe</OutputType>
					    <TargetFramework>net{Environment.Version.ToString(2)}</TargetFramework>
					  </PropertyGroup>
					</Project>
					""");
				File.WriteAllText(Path.Combine(folder, "Program.cs"), "System.Console.WriteLine();");
				exitCode = DotnetCommand.Run(folder, ["build", project], [], output, output);
			} catch (Exception e) {
				output.WriteLine(e);
			}
			// The page's builds would fail the same way, and say so.
			if (exitCode != 0)
				Console.WriteLine("The first build failed.\n" + output);
			Directory.SetCurrentDirectory("/");
			Directory.Delete(folder, recursive: true);
			done.SetResult();
		});
		return done.Task;
	}

	/// <summary>A line, or a key, that the program asked for. Null is the end of its input.</summary>
	[JSExport]
	internal static Task Input(string? text)
	{
		ProgramRun.Answer(text);
		return Task.CompletedTask;
	}

	/// <summary>A request to the debug adapter.</summary>
	[JSExport]
	internal static Task Debug(string message)
	{
		DebugAdapter.Receive(message);
		return Task.CompletedTask;
	}

	/// <summary>Only this thread, the runtime's first, may call JavaScript.</summary>
	static async Task Main()
	{
		if (Directory.Exists(SdkFolder.Dotnet)) { // Not in a worker for a program.
			SdkFolder.LoadAssembliesFromIt();
			await WarmUp();
		}
		Answer(0, (int)RunMessage.Ready, "");
		await SendAnswers();
	}
}
