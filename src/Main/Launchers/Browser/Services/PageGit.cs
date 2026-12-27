using System.Runtime.InteropServices.JavaScript;
using System.Windows.Threading;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Services;

namespace OpenDevelop.Launchers.Browser;

/// <summary>`git` in a worker of the page (Page/wwwroot/git.js).</summary>
static partial class Dotnet
{
	static bool listensToGit;

	/// <param name="receive">Gets the id of a run, a <see cref="RunMessage"/> and its text.</param>
	[JSImport("globalThis.shell.git.listen")]
	private static partial void ListenToGit([JSMarshalAs<JSType.Function<JSType.Number, JSType.Number, JSType.String>>] Action<int, int, string> receive);

	[JSImport("globalThis.shell.git.run")]
	private static partial void RunGitInWorker(int id, string folder, string[] arguments, bool isTerminal);

	[JSImport("globalThis.shell.git.kill")]
	private static partial void KillGitInWorker(int id);

	static partial void KillGit(int id) => KillGitInWorker(id);

	static partial void RunGit(DotnetRun run)
	{
		if (!listensToGit) {
			listensToGit = true;
			ListenToGit((id, kind, text) => Receive(id, (RunMessage)kind, text));
		}
		if (!run.IsForScreen && run.Arguments is [.., "commit"])
			Dispatcher.CurrentDispatcher.BeginInvoke(() => AskForMessage(run));
		else
			RunGitInWorker(run.Id, run.Folder, run.Arguments, run.IsForScreen);
	}

	/// <summary>The command of the Projects pad, for which git opens an editor on other systems.</summary>
	static void AskForMessage(DotnetRun run)
	{
		string? message = SD.MessageService.ShowInputBox("git commit --all", "The message for a commit of all changes in this repository:", "");
		if (!string.IsNullOrWhiteSpace(message)) {
			RunGitInWorker(run.Id, run.Folder, [.. run.Arguments, "--all", "-m", message], false);
			return;
		}
		Receive(run.Id, RunMessage.Error, "Aborting commit due to empty commit message.\n");
		Receive(run.Id, RunMessage.Exit, "1");
	}

	/// <summary>Lets the IDE find it. Before anything looks for it.</summary>
	public static void InstallGit()
	{
		Directory.CreateDirectory(Path.GetDirectoryName(GitFile)!);
		File.WriteAllText(GitFile, "");
		Environment.SetEnvironmentVariable("PATH", Path.GetDirectoryName(GitFile));
		GitStatusService.RunGitAsync = ReadGit;
		FolderWatchers.Reported += file => {
			GitStatusService.ClearCachedStatus(file);
			GitStatusService.Refresh(file);
		};
	}

	static async Task<string> ReadGit(string folder, string[] arguments)
	{
		var run = new DotnetRun { IsGit = true, Folder = folder, Arguments = arguments, RedirectsOutput = true };
		Start(run);
		using var reader = new StreamReader(run.Output);
		return await reader.ReadToEndAsync();
	}
}
