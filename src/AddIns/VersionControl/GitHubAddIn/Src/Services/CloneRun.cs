using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;

namespace ICSharpCode.GitHubAddIn.Services;

/// <param name="Text">git's own words, such as "Receiving objects".</param>
/// <param name="Share">From 0 to 1, of this step.</param>
public readonly record struct CloneProgress(string Text, double Share);

/// <summary>Lets git copy a repository.</summary>
public static partial class CloneRun
{
	/// <summary>Whether the folder is a copy of a repository, and not only what was left of a clone that did not finish.</summary>
	public static bool IsRepository(string folder)
	{
		string git = Path.Combine(folder, ".git");
		return File.Exists(git) || File.Exists(Path.Combine(git, "HEAD"));
	}

	/// <param name="git">The path of git.</param>
	/// <param name="folder">The new folder. Its parent folders are made; it is removed again if git leaves something in it when it fails.</param>
	/// <param name="token">For repositories that not everybody may read; null when git signs in by itself.</param>
	/// <exception cref="GitHubException">git's own words.</exception>
	public static async Task RunAsync(IProgramProcessStarter starter, string git, RepositoryAddress address, string folder, string? token,
		Action<CloneProgress> report, CancellationToken cancellationToken)
	{
		folder = Path.GetFullPath(folder);
		if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any() || File.Exists(folder))
			throw new GitHubException($"The folder {folder} exists already and is not empty.");
		string parent = Path.GetDirectoryName(folder) ?? throw new GitHubException($"{folder} cannot be a new folder.");
		string[] arguments = ArgumentsFor(address, Path.GetFileName(folder));
		// Windows runs such a file with cmd, which takes these characters as its own.
		if (Path.GetExtension(git).ToLowerInvariant() is ".cmd" or ".bat" && arguments.Any(argument => argument.AsSpan().ContainsAny("\"&|<>^%!\r\n")))
			throw new GitHubException($"{git} cannot take this name: {address.Branch ?? folder}");
		bool wasThere = Directory.Exists(folder), parentWasThere = Directory.Exists(parent);
		IProgramProcess process;
		try {
			Directory.CreateDirectory(parent);
			process = starter.Start(new ProgramProcessStart {
				Executable = git, Arguments = arguments, WorkingDirectory = parent,
				Environment = EnvironmentWith(token), RedirectInput = true, Output = ProgramOutput.Separate,
			});
		} catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException) {
			throw new GitHubException(ex.Message);
		}
		int exitCode = -1;
		var said = new List<string>();
		using (process) {
			var output = process.StandardOutput!.CopyToAsync(Stream.Null, CancellationToken.None);
			var errors = ReadAsync(process.StandardError!, said, report);
			try {
				process.StandardInput!.Close();
				exitCode = await process.Exit.WaitAsync(cancellationToken).ConfigureAwait(false);
				await Task.WhenAll(output, errors).ConfigureAwait(false);
			} catch (OperationCanceledException) {
				try {
					process.Kill(entireProcessTree: true);
					await process.Exit.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None).ConfigureAwait(false);
				} catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException or TimeoutException) {
					// Already gone.
				}
				// The streams are closed under the readers.
				_ = Task.WhenAll(output, errors).ContinueWith(task => task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
				throw;
			} finally {
				if (exitCode != 0 && !wasThere)
					await RemoveAsync(folder, parentWasThere ? null : parent).ConfigureAwait(false);
			}
		}
		if (exitCode != 0)
			throw new GitHubException(ProblemOf(said) ?? $"git ended with exit code {exitCode}.");
	}

	public static string[] ArgumentsFor(RepositoryAddress address, string name)
		=> ["clone", "--progress", "--recurse-submodules", .. address.Branch is { } branch ? (string[])["-b", branch] : [], "--", address.CloneAddress, name];

	/// <summary>Through the environment, as others can read the arguments of a program. Not kept in the copy's configuration either.</summary>
	static Dictionary<string, string> EnvironmentWith(string? token)
	{
		var environment = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
		foreach (DictionaryEntry variable in Environment.GetEnvironmentVariables())
			environment[(string)variable.Key] = (string?)variable.Value ?? "";
		environment["GIT_TERMINAL_PROMPT"] = "0"; // Nobody could answer.
		// git's own English words are read below, for the progress and for problems.
		environment["LC_ALL"] = "C";
		foreach (string name in (string[])["GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_PREFIX"])
			environment.Remove(name);
		if (token != null) {
			int count = environment.TryGetValue("GIT_CONFIG_COUNT", out string? text) && int.TryParse(text, out int others) && others > 0 ? others : 0;
			environment["GIT_CONFIG_COUNT"] = (count + 1).ToString();
			environment["GIT_CONFIG_KEY_" + count] = "http.https://github.com/.extraHeader";
			environment["GIT_CONFIG_VALUE_" + count] = "Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("x-access-token:" + token));
		}
		return environment;
	}

	static async Task ReadAsync(Stream stream, List<string> said, Action<CloneProgress> report)
	{
		using var reader = new StreamReader(stream, Encoding.UTF8);
		var line = new StringBuilder();
		var part = new char[1024];
		int count;
		while ((count = await reader.ReadAsync(part).ConfigureAwait(false)) > 0) {
			foreach (char letter in part.AsSpan(0, count).ToArray()) {
				// git writes over the line that says how far it is.
				if (letter is not ('\r' or '\n')) {
					line.Append(letter);
					continue;
				}
				End();
			}
		}
		End();

		void End()
		{
			string text = line.ToString();
			line.Clear();
			if (ParseProgress(text) is { } progress)
				report(progress);
			else if (text.Trim().Length > 0)
				said.Add(text.Trim());
		}
	}

	/// <summary>Of a line such as "Receiving objects:  45% (9/20), 1.2 MiB".</summary>
	public static CloneProgress? ParseProgress(string line)
	{
		Match match = Progress().Match(line);
		return match.Success ? new(match.Groups[1].Value, Math.Clamp(int.Parse(match.Groups[2].Value) / 100.0, 0, 1)) : null;
	}

	static string? ProblemOf(List<string> said)
	{
		var problems = said.Where(line => Problem().IsMatch(line)).Select(line => Problem().Replace(line, "")).ToArray();
		return problems.Length > 0 ? string.Join("\n", problems) : said.LastOrDefault();
	}

	/// <param name="parent">Removed too when nothing else is in it. Null when it was there before.</param>
	static async Task RemoveAsync(string folder, string? parent)
	{
		// Without the folder of git, the files are of another program that was faster, and git refused the folder.
		if (Directory.Exists(folder) && !Directory.Exists(Path.Combine(folder, ".git")) && Directory.EnumerateFileSystemEntries(folder).Any())
			return;
		// The programs that git started may end a little later than git, and Windows deletes no file that one of them has open.
		for (int attempt = 1; ; attempt++) {
			try {
				if (!Directory.Exists(folder))
					break;
				// git protects its objects from changes, which Windows takes as from deletion too.
				if (OperatingSystem.IsWindows()) {
					foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
						File.SetAttributes(file, FileAttributes.Normal);
				}
				Directory.Delete(folder, true);
				break;
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				if (attempt == 20)
					return; // The next attempt to clone says that the folder is there.
			}
			await Task.Delay(250).ConfigureAwait(false);
		}
		try {
			if (parent != null)
				Directory.Delete(parent);
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			// Something else is in it.
		}
	}

	[GeneratedRegex(@"^(?:\x1b\[K)?(?:remote: )?([A-Z][A-Za-z ]+): +(\d{1,3})% \(")]
	private static partial Regex Progress();

	[GeneratedRegex(@"^(?:fatal|error|remote): *", RegexOptions.IgnoreCase)]
	private static partial Regex Problem();
}
