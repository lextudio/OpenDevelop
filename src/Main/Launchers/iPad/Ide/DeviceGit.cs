using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Windows;
using ICSharpCode.GitHubAddIn;
using ICSharpCode.SharpDevelop.Services;
using LeXtudio.EmbeddedGit;

namespace OpenDevelop.Launchers.Browser;

/// <summary>`git` in the IDE's process, with libgit2 of LeXtudio.EmbeddedGit. The commands run one after the other.</summary>
static partial class Dotnet
{
	/// <summary>The commands that the IDE runs often and that change nothing.</summary>
	static readonly string[] readingCommands = ["blame", "cat-file", "diff", "diff-tree", "for-each-ref", "log", "ls-files", "ls-remote", "ls-tree", "rev-parse", "show", "status"];

	static string GitFile => Path.Combine(Path.GetDirectoryName(Home)!, "Library", "git", "git");
	static readonly ConcurrentDictionary<int, CancellationTokenSource> gitRuns = [];

	/// <summary>Lets the IDE find it. Before anything looks for it.</summary>
	public static void InstallGit()
	{
		string folder = Path.GetDirectoryName(GitFile)!;
		Directory.CreateDirectory(folder);
		File.WriteAllText(GitFile, "");
		Environment.SetEnvironmentVariable("PATH", folder + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"));
		// The Projects pad would wait for its answer on the main thread, also during a long clone.
		GitStatusService.RunGitAsync = ReadGit;
		GitStatusService.IsGitComplete = true;
	}

	static partial void KillGit(int id)
	{
		if (gitRuns.TryRemove(id, out var stop))
			stop.Cancel();
	}

	static partial void RunGit(DotnetRun run, string[] arguments)
	{
		var stop = gitRuns[run.Id] = new CancellationTokenSource();
		// With the stack of a program's main thread, which libgit2 expects.
		new Thread(() => {
			int code = 1;
			try {
				code = ExecuteGit(run, arguments, stop.Token);
			} catch (OperationCanceledException) {
				// It was stopped, and nobody reads an answer.
			} catch (Exception ex) {
				ReceiveFromProgram(run, RunMessage.Error, "fatal: " + ex.Message + "\n");
				Console.WriteLine("[git] " + ex);
			}
			gitRuns.TryRemove(run.Id, out _);
			ReceiveFromProgram(run, RunMessage.Exit, code.ToString());
			if (!OnlyReads(run, arguments))
				Application.Current.Dispatcher.BeginInvoke(() => {
					GitStatusService.ClearCachedStatus(run.Folder);
					GitStatusService.Refresh(run.Folder);
				});
		}, 8 << 20) { IsBackground = true, Name = "git" }.Start();
	}

	/// <summary>The Git add-in says so itself, also for a command that can do both, such as `remote`.</summary>
	static bool OnlyReads(DotnetRun run, string[] arguments)
		=> run.Environment.Contains("GIT_OPTIONAL_LOCKS=0") || readingCommands.Contains(NameOf(arguments));

	/// <summary>The command, after options for all of them such as "-c core.fsmonitor=false".</summary>
	static string? NameOf(string[] arguments)
	{
		int at = 0;
		while (at < arguments.Length && arguments[at].StartsWith('-'))
			at += arguments[at] is "-c" or "-C" ? 2 : 1;
		return arguments.ElementAtOrDefault(at);
	}

	static int ExecuteGit(DotnetRun run, string[] arguments, CancellationToken cancelled)
	{
		// As with git itself, a program that wants to know how far it is has to say so.
		bool showsProgress = run.IsForScreen || arguments.Contains("--progress");
		(string, string) ended = default;
		var input = run.RedirectsInput ? ReadInput(run, cancelled) : null;
		return EmbeddedGit.Run(run.Folder, arguments.Where(argument => argument != "--progress"), new GitHost {
			HomeFolder = Home,
			IsTerminal = run.IsForScreen,
			Input = input,
			Write = (text, isError) => ReceiveFromProgram(run, isError ? RunMessage.Error : RunMessage.Output, text),
			Progress = showsProgress ? Show : null,
			GetCredential = GetCredential,
		}, cancelled);

		// One line that says how far it is, as git writes it: the window for a clone reads it.
		void Show(GitProgress progress)
		{
			string? phase = progress.Phase switch {
				"receive" => "Receiving objects",
				"resolve" => "Resolving deltas",
				"files" => "Updating files",
				"send" => "Writing objects",
				_ => null,
			};
			var step = (progress.Name, progress.Phase);
			if (phase == null || progress.Total <= 0 || ended == step)
				return; // It says more than once that it is done.
			bool isDone = progress.Done >= progress.Total;
			ended = isDone ? step : default;
			string size = progress.Bytes > 0 ? FormattableString.Invariant($", {progress.Bytes / 1048576.0:0.0} MiB") : "";
			ReceiveFromProgram(run, RunMessage.Error, $"\r\x1b[K{phase}: {progress.Done * 100 / progress.Total}% ({progress.Done}/{progress.Total}){size}{(isDone ? ", done.\n" : "")}");
		}
	}

	/// <summary>All of it, before the command starts: the next command waits for this one.</summary>
	static MemoryStream ReadInput(DotnetRun run, CancellationToken cancelled)
	{
		run.GitInput.Text.Wait(cancelled);
		return new(run.GitInput.ToArray());
	}

	/// <summary>The sign-in of the GitHub add-in: there are no credential helpers.</summary>
	static NetworkCredential? GetCredential(Uri address)
		=> address is { Scheme: "https", Host: "github.com" } && GitHubAccount.Current.SignInService.GetTokenAsync(CancellationToken.None).GetAwaiter().GetResult() is { } token
			? new("x-access-token", token) : null;
}
