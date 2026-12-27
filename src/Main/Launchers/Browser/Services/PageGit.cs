using System.Runtime.InteropServices.JavaScript;
using ICSharpCode.SharpDevelop.Services;

namespace OpenDevelop.Launchers.Browser;

/// <summary>`git` in a worker of the page (Page/wwwroot/git.js).</summary>
static partial class Dotnet
{
	/// <summary>Where git is on other systems.</summary>
	const string GitFile = "/usr/bin/git";

	static bool listensToGit;

	/// <param name="receive">Gets the id of a run, a <see cref="RunMessage"/> and its text.</param>
	[JSImport("globalThis.shell.git.listen")]
	private static partial void ListenToGit([JSMarshalAs<JSType.Function<JSType.Number, JSType.Number, JSType.String>>] Action<int, int, string> receive);

	[JSImport("globalThis.shell.git.run")]
	private static partial void RunGitInWorker(int id, string folder, string[] arguments, bool isTerminal, string[] environment, string input);

	[JSImport("globalThis.shell.git.kill")]
	private static partial void KillGitInWorker(int id);

	static partial void KillGit(int id) => KillGitInWorker(id);

	static partial void RunGit(DotnetRun run, string[] arguments)
	{
		if (!listensToGit) {
			listensToGit = true;
			ListenToGit((id, kind, text) => Receive(id, (RunMessage)kind, text));
		}
		_ = RunWithInput(run, arguments);
	}

	/// <summary>It gets all of its input at once.</summary>
	static async Task RunWithInput(DotnetRun run, string[] arguments)
	{
		string input = run.RedirectsInput ? await run.GitInput.Text : "";
		if (!run.Exit.IsCompleted) // Killed meanwhile.
			RunGitInWorker(run.Id, run.Folder, arguments, run.IsForScreen, [.. run.Environment.Where(variable => variable.StartsWith("GIT_", StringComparison.Ordinal))], input);
	}

	/// <summary>Lets the IDE find it. Before anything looks for it.</summary>
	public static void InstallGit()
	{
		Directory.CreateDirectory(Path.GetDirectoryName(GitFile)!);
		File.WriteAllText(GitFile, "");
		Environment.SetEnvironmentVariable("PATH", Path.GetDirectoryName(GitFile));
		GitStatusService.RunGitAsync = ReadGit;
		GitStatusService.IsGitComplete = true;
		FolderWatchers.Reported += file => {
			GitStatusService.ClearCachedStatus(file);
			GitStatusService.Refresh(file);
		};
	}
}
