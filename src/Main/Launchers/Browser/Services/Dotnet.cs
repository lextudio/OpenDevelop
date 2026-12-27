using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Gui;

namespace OpenDevelop.Launchers.Browser;

/// <summary>
/// `dotnet` for an IDE that starts no other programs. The platform's part has <c>Here</c>, <c>Home</c>, <c>RunCommand</c>, <c>RunProgram</c>, <c>SendInput</c>,
/// <c>SendDebugMessage</c> and <c>Kill</c>, and calls <see cref="Receive"/>. For git it has <c>GitFile</c>, an empty file that only shows the IDE that there is one.
/// </summary>
static partial class Dotnet
{
	const string DebugAdapter = "SharpDbg.Cli";
	static readonly ConcurrentDictionary<int, DotnetRun> runs = [];

	public static bool HasGit => File.Exists(GitFile);
	static partial void RunGit(DotnetRun run, string[] arguments);
	static partial void KillGit(int id);

	static void StartGit(DotnetRun run)
	{
		if (!run.IsForScreen && run.Arguments is [.., "commit"])
			Application.Current.Dispatcher.BeginInvoke(() => AskForMessage(run));
		else
			RunGit(run, run.Arguments);
	}

	/// <summary>The command of the Projects pad, for which git opens an editor on other systems.</summary>
	static void AskForMessage(DotnetRun run)
	{
		string? message = SD.MessageService.ShowInputBox("git commit --all", "The message for a commit of all changes in this repository:", "");
		if (!string.IsNullOrWhiteSpace(message)) {
			RunGit(run, [.. run.Arguments, "--all", "-m", message]);
			return;
		}
		Receive(run.Id, RunMessage.Error, "Aborting commit due to empty commit message.\n");
		Receive(run.Id, RunMessage.Exit, "1");
	}

	/// <summary>For the signs in the Projects pad.</summary>
	static async Task<string> ReadGit(string folder, string[] arguments)
	{
		var run = new DotnetRun { IsGit = true, Folder = folder, Arguments = arguments, RedirectsOutput = true };
		Start(run);
		using var reader = new StreamReader(run.Output);
		return await reader.ReadToEndAsync();
	}

	/// <summary>Throws <see cref="Win32Exception"/> for a program that does not run here.</summary>
	public static void Start(DotnetRun run)
	{
		Console.WriteLine($"[dotnet] {run.Id} {(run.IsGit ? "git " : "")}{string.Join(' ', run.Arguments.Select(argument => argument.Length > 200 ? argument[..200] + "..." : argument))}");
		runs[run.Id] = run;
		if (run.IsGit)
			StartGit(run);
		else if (run.ProgramFile is { } file)
			StartProgram(run, Path.GetFileNameWithoutExtension(file));
		else
			RunCommand(run);
	}

	public static void Kill(DotnetRun run)
	{
		runs.TryRemove(run.Id, out _);
		if (run.IsGit)
			KillGit(run.Id);
		else
			Kill(run.Id);
	}

	/// <summary>The line or the key a program asked for; null is the end of its input.</summary>
	public static void Answer(DotnetRun run, string? text) => SendInput(run.Id, text);

	static void StartProgram(DotnetRun run, string name)
	{
		if (!run.RedirectsOutput && SD.GetService<ITerminalHost>() is { } host) {
			runs.TryRemove(run.Id, out _); // The terminal starts it again, as its own.
			_ = ShowInTerminal(run, name, host);
			return;
		}
		if (!run.RedirectsOutput) {
			// Without the Terminal add-in; there is no console window.
			BaseDebuggerService.ClearDebugMessages();
			BaseDebuggerService.ActivateDebugCategory();
		}
		// A program that is fed through its input is a tool of the IDE's own, such as a language server. There is none here but the debug adapter.
		if ((!run.RedirectsInput || name == DebugAdapter) && RunProgram(run, name))
			return;
		runs.TryRemove(run.Id, out _);
		throw new Win32Exception(2, $"'{name}' cannot start {Here}.");
	}

	static async Task ShowInTerminal(DotnetRun run, string name, ITerminalHost host)
	{
		string key = Terminal.Expect(run);
		try {
			await host.StartProgramAsync(new() {
				Executable = "dotnet",
				Arguments = run.Arguments,
				WorkingDirectory = run.Folder,
				Title = name,
				Environment = new Dictionary<string, string> { [Terminal.RunVariable] = key },
			});
		} catch (Exception e) {
			Terminal.Forget(run);
			Console.WriteLine("[terminal] " + e);
			run.Receive(RunMessage.Exit, "1");
			SD.MessageService.ShowError(e.Message);
		}
	}

	/// <summary>A message of the Debug Adapter Protocol.</summary>
	public static void SendToDebugAdapter(DotnetRun run, string message)
	{
		if (message.Contains("\"launch\"") && JsonNode.Parse(message) is JsonObject request && (string?)request["command"] == "launch") {
			JsonObject arguments = request["arguments"]!.AsObject();
			run.DebuggedProgram = Path.GetFileNameWithoutExtension((string?)arguments["program"]);
			if (run.DebugTerminal != null) {
				_ = LaunchInTerminal(run, request, arguments);
				return;
			}
		}
		SendDebugMessage(run.Id, message);
	}

	/// <summary>The program learns the size of its terminal when it starts.</summary>
	static async Task LaunchInTerminal(DotnetRun run, JsonObject request, JsonObject arguments)
	{
		try {
			string size = await run.DebugTerminal!.Task.WaitAsync(TimeSpan.FromSeconds(10));
			if (arguments["env"] is not JsonObject environment)
				arguments["env"] = environment = [];
			environment[Terminal.SizeVariable] = size;
		} catch (Exception e) {
			// Then without a terminal: the Output pad and an input box.
			Console.WriteLine("[terminal] " + e);
			Terminal.Forget(run);
			run.DebugTerminal = null;
			run.Terminal = null;
		}
		if (!run.Exit.IsCompleted)
			SendDebugMessage(run.Id, request.ToJsonString());
	}

	static void Receive(int id, RunMessage kind, string text)
	{
		if (!runs.TryGetValue(id, out DotnetRun? run))
			return;
		if (kind == RunMessage.Exit) {
			runs.TryRemove(id, out _);
			Console.WriteLine($"[dotnet] {id} exit {text} after {(int)(DateTime.Now - run.Started).TotalMilliseconds} ms");
		}
		if (kind is RunMessage.ReadsLine or RunMessage.ReadsKey && run.Terminal == null) {
			Dispatcher.CurrentDispatcher.BeginInvoke(() => AskUser(run, kind));
			return;
		}
		if (!run.RedirectsOutput && run.ProgramFile is { } file) {
			BaseDebuggerService.PrintDebugMessage(kind == RunMessage.Exit
				? $"\nThe program '{Path.GetFileNameWithoutExtension(file)}' has exited with code {text}.\n"
				: text);
		}
		try {
			run.Receive(kind, text);
		} catch (Exception e) {
			Console.WriteLine($"[dotnet] {id}: {e}");
		}
	}

	/// <summary>A program without a terminal reads: an input box asks for it. Cancel is the end of the input.</summary>
	static void AskUser(DotnetRun run, RunMessage kind)
	{
		if (run.Exit.IsCompleted)
			return;
		string name = run.DebuggedProgram ?? Path.GetFileNameWithoutExtension(run.Arguments[0]);
		string? text = SD.MessageService.ShowInputBox(name, kind == RunMessage.ReadsKey ? $"{name} waits for a key." : $"{name} reads a line:", "");
		if (!run.Exit.IsCompleted)
			Answer(run, text);
	}
}
