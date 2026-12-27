using System.IO;
using System.Net;
using System.Text;
using System.Windows;
using ICSharpCode.GitHubAddIn;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Services;
using LeXtudio.EmbeddedGit;

namespace OpenDevelop.Launchers.Ide;

/// <summary>Does the work of `git` in the IDE's process, with libgit2 of LeXtudio.EmbeddedGit. The commands run one after the other.</summary>
static class GitCommands
{
	/// <summary>The commands that the IDE runs often and that change nothing.</summary>
	static readonly string[] readingCommands = ["blame", "cat-file", "diff", "log", "ls-files", "ls-tree", "rev-parse", "show", "status"];

	static string Home => Environment.GetEnvironmentVariable("HOME")!;

	/// <summary>The Projects pad would wait for its answer on the main thread, also during a long clone.</summary>
	public static void ReadStatusInBackground() => GitStatusService.RunGitAsync = (repository, arguments) => Task.Run(() => {
		var text = new StringBuilder();
		EmbeddedGit.Run(repository, arguments, new GitHost { HomeFolder = Home, Write = (part, isError) => { if (!isError) text.Append(part); } });
		return text.ToString();
	});

	/// <summary>Does what one program wants. Not on the main thread.</summary>
	public static void Serve(WorkerProtocol program)
	{
		int code = 1;
		try {
			code = Run(program);
		} catch (OperationCanceledException) {
			// It was stopped, and nobody reads an answer.
		} catch (Exception ex) {
			program.Error.WriteLine("fatal: " + ex.Message);
			Console.WriteLine("[git] " + ex);
		}
		program.SendExitCode(code);
		if (!readingCommands.Contains(NameOf(program.Arguments)))
			Application.Current.Dispatcher.BeginInvoke(() => {
				GitStatusService.ClearCachedStatus(program.Folder);
				GitStatusService.Refresh(program.Folder);
			});
	}

	/// <summary>The command, after options for all of them such as "-c core.fsmonitor=false".</summary>
	static string? NameOf(string[] arguments)
	{
		int at = 0;
		while (at < arguments.Length && arguments[at].StartsWith('-'))
			at += arguments[at] is "-c" or "-C" ? 2 : 1;
		return arguments.ElementAtOrDefault(at);
	}

	static int Run(WorkerProtocol program)
	{
		// Set by a program whose output a terminal shows.
		bool isTerminal = program.Environment.ContainsKey("OD_TERMINAL");
		string[] arguments = program.Arguments;
		if (!isTerminal && CommitMessage.IsMissing(arguments)) {
			if (Application.Current.Dispatcher.Invoke(() => CommitMessage.Ask(arguments)) is not { } complete) {
				program.Error.Write(CommitMessage.Missing);
				return 1;
			}
			arguments = complete;
		}
		// As with git itself, a program that wants to know how far it is has to say so.
		bool showsProgress = isTerminal || arguments.Contains("--progress");
		arguments = [.. arguments.Where(argument => argument != "--progress")];
		(string, string) ended = default;
		return EmbeddedGit.Run(program.Folder, arguments, new GitHost {
			HomeFolder = program.Environment.GetValueOrDefault("HOME", Home),
			IsTerminal = isTerminal,
			Write = (text, isError) => {
				TextWriter writer = isError ? program.Error : program.Output;
				writer.Write(text);
				writer.Flush();
			},
			Progress = showsProgress ? Show : null,
			GetCredential = GetCredential,
		}, program.Gone);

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
			program.Error.Write($"\r\x1b[K{phase}: {progress.Done * 100 / progress.Total}% ({progress.Done}/{progress.Total}){size}{(isDone ? ", done.\n" : "")}");
			program.Error.Flush();
		}
	}

	/// <summary>The sign-in of the GitHub add-in: there are no credential helpers.</summary>
	static NetworkCredential? GetCredential(Uri address)
		=> address is { Scheme: "https", Host: "github.com" } && GitHubAccount.Current.SignInService.GetTokenAsync(CancellationToken.None).GetAwaiter().GetResult() is { } token
			? new("x-access-token", token) : null;
}
