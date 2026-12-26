using System.Runtime.InteropServices.JavaScript;
using System.Text.Json.Nodes;
using System.Windows.Threading;

namespace OpenDevelop.Launchers.Browser;

/// <summary>Runs in web workers, which the page's script keeps together with the files that both sides need.</summary>
static partial class Dotnet
{
	public const string Here = "in a browser";
	public const string Home = "/home";

	static bool listens;

	/// <param name="receive">Gets the id of a run, a <see cref="RunMessage"/> and its text.</param>
	[JSImport("globalThis.shell.build.listen")]
	private static partial void Listen([JSMarshalAs<JSType.Function<JSType.Number, JSType.Number, JSType.String>>] Action<int, int, string> receive);

	[JSImport("globalThis.shell.build.run")]
	private static partial void RunInWorker(int id, string folder, string[] arguments, string[] environment, string[] roots);

	/// <param name="roots">The files and folders that the run gets and may change, see <see cref="WorkFolders"/>.</param>
	/// <param name="hasWindows">It gets a tab of its own instead of a worker.</param>
	/// <returns>False: the page does not run that program.</returns>
	[JSImport("globalThis.shell.build.program")]
	private static partial bool RunInOwnWorker(int id, string name, string folder, string[] arguments, string[] environment, string[] roots, bool hasWindows);

	[JSImport("globalThis.shell.build.input")]
	private static partial void SendInput(int id, string? text);

	[JSImport("globalThis.shell.build.debug")]
	private static partial void PostDebugMessage(int id, string message);

	/// <summary>Moves the debugger of a run into a tab for a WPF program.</summary>
	[JSImport("globalThis.shell.build.debugInTab")]
	private static partial void DebugInTab(int id, string name);

	static void SendDebugMessage(int id, string message)
	{
		if (message.Contains("\"launch\"") && JsonNode.Parse(message) is JsonObject request && (string?)request["command"] == "launch"
			&& (string?)request["arguments"]?["program"] is { } program && ProgramWindowsReader.Read(program) == ProgramWindows.Wpf)
			DebugInTab(id, Path.GetFileNameWithoutExtension(program));
		PostDebugMessage(id, message);
	}

	[JSImport("globalThis.shell.build.kill")]
	private static partial void Kill(int id);

	static void RunCommand(DotnetRun run)
	{
		ListenOnce();
		RunInWorker(run.Id, run.Folder, run.Arguments, run.Environment, WorkFolders.OfBuild(run));
	}

	/// <returns>False: the page does not run that program.</returns>
	static bool RunProgram(DotnetRun run, string name)
	{
		ListenOnce();
		ProgramWindows windows = ProgramWindowsReader.Read(Path.GetFullPath(run.ProgramFile!, run.Folder));
		if (windows == ProgramWindows.WindowsForms) {
			// After the caller has the run.
			Dispatcher.CurrentDispatcher.BeginInvoke(() => {
				Receive(run.Id, RunMessage.Error, $"{name} has windows of Windows Forms, which are not available {Here}. Console and WPF programs run there.\n");
				Receive(run.Id, RunMessage.Exit, "150");
			});
			return true;
		}
		return RunInOwnWorker(run.Id, name, run.Folder, run.Arguments, run.Environment, WorkFolders.OfProgram(run), windows == ProgramWindows.Wpf);
	}

	static void ListenOnce()
	{
		if (listens)
			return;
		listens = true;
		Listen((id, kind, text) => Receive(id, (RunMessage)kind, text));
	}
}
