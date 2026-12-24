using System.ComponentModel;
using System.Runtime.InteropServices.JavaScript;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Gui;

namespace OpenDevelop.Launchers.Browser;

/// <summary>The page's `dotnet`: runs in web workers, which the page's script keeps together with the files that both sides need.</summary>
static partial class Dotnet
{
	const string DebugAdapter = "SharpDbg.Cli";
	static readonly Dictionary<int, DotnetRun> runs = [];
	static bool listens;

	/// <param name="receive">Gets the id of a run, a <see cref="RunMessage"/> and its text.</param>
	[JSImport("globalThis.shell.build.listen")]
	private static partial void Listen([JSMarshalAs<JSType.Function<JSType.Number, JSType.Number, JSType.String>>] Action<int, int, string> receive);

	[JSImport("globalThis.shell.build.run")]
	private static partial void RunCommand(int id, string folder, string[] arguments, string[] environment, string[] roots);

	/// <param name="roots">The files and folders that the run gets and may change, see <see cref="WorkFolders"/>.</param>
	/// <returns>False: the page does not run that program.</returns>
	[JSImport("globalThis.shell.build.program")]
	private static partial bool RunProgram(int id, string name, string folder, string[] arguments, string[] environment, string[] roots);

	[JSImport("globalThis.shell.build.input")]
	private static partial void SendInput(int id, string? text);

	[JSImport("globalThis.shell.build.debug")]
	private static partial void SendDebugMessage(int id, string message);

	[JSImport("globalThis.shell.build.kill")]
	private static partial void Kill(int id);

	/// <summary>Throws <see cref="Win32Exception"/> for a program that the page does not run.</summary>
	public static void Start(DotnetRun run)
	{
		Console.WriteLine($"[dotnet] {run.Id} {string.Join(' ', run.Arguments.Select(argument => argument.Length > 200 ? argument[..200] + "..." : argument))}");
		if (!listens) {
			listens = true;
			Listen((id, kind, text) => Receive(id, (RunMessage)kind, text));
		}
		runs[run.Id] = run;
		if (run.ProgramFile is { } file)
			StartProgram(run, Path.GetFileNameWithoutExtension(file));
		else
			RunCommand(run.Id, run.Folder, run.Arguments, run.Environment, WorkFolders.OfBuild(run));
	}

	public static void Kill(DotnetRun run)
	{
		runs.Remove(run.Id);
		Kill(run.Id);
	}

	/// <summary>The line or the key a program asked for; null is the end of its input.</summary>
	public static void Answer(DotnetRun run, string? text) => SendInput(run.Id, text);

	static void StartProgram(DotnetRun run, string name)
	{
		if (!run.RedirectsOutput && SD.GetService<ITerminalHost>() is { } host) {
			runs.Remove(run.Id); // The terminal starts it again, as its own.
			_ = ShowInTerminal(run, name, host);
			return;
		}
		if (!run.RedirectsOutput) {
			// Without the Terminal add-in; there is no console window.
			BaseDebuggerService.ClearDebugMessages();
			BaseDebuggerService.ActivateDebugCategory();
		}
		// A program that is fed through its input is a tool of the IDE's own, such as a language server. The page has none but the debug adapter.
		if ((!run.RedirectsInput || name == DebugAdapter) && RunProgram(run.Id, name, run.Folder, run.Arguments, run.Environment, WorkFolders.OfProgram(run)))
			return;
		runs.Remove(run.Id);
		throw new Win32Exception(2, $"A web page cannot start '{name}'.");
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
			runs.Remove(id);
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
