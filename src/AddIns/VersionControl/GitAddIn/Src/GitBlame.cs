// Copyright (c) 2025 AlphaSierraPapa for the SharpDevelop Team
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Threading;

namespace ICSharpCode.GitAddIn
{
	/// <summary>
	/// One line's "last touched by" info from <c>git blame --porcelain</c>
	/// (doc/technotes/openlens.md §10.4). Deliberately just the fields a "last edited by X, N days
	/// ago" lens needs, not a full blame-entry model.
	/// </summary>
	public sealed class GitBlameLine
	{
		public GitBlameLine(string commitHash, string author, DateTimeOffset authorTime, string summary)
		{
			CommitHash = commitHash;
			Author = author;
			AuthorTime = authorTime;
			Summary = summary;
		}

		public string CommitHash { get; }
		public string Author { get; }
		public DateTimeOffset AuthorTime { get; }
		public string Summary { get; }

		/// <summary>Whether this line has never been committed (working-copy-only content) - a
		/// literal all-zero SHA is how `git blame` reports that.</summary>
		public bool IsUncommitted => CommitHash == "0000000000000000000000000000000000000000";
	}

	/// <summary>
	/// A minimal <c>git blame --porcelain</c> wrapper - GitAddIn had no blame-style API at all
	/// before this (only <see cref="GitGuiWrapper.Log"/>, which shells a whole-file
	/// <c>git log --stat</c> out to an external viewer with no parsed result). The only caller
	/// (<c>GitHistoryCodeLensProvider</c>) asks for one declaration's header line per lens, and asks again for every lens on
	/// every edit; so the whole file is blamed once, by one process, and kept until the file on disk, the repository's index
	/// or HEAD's reflog changes (a save, a stage, a commit, a reset, a checkout) or <see cref="ClearCache"/> is called. Blame reads the file on disk,
	/// so typing changes nothing until the file is saved.
	/// </summary>
	public static class GitBlame
	{
		const int MaxCachedFiles = 64;

		// Lazy: a racing AddOrUpdate may build an entry it throws away, which must not start a process.
		sealed record CacheEntry(BlameStamp Stamp, AsyncLazy<GitBlameLine[]> Lines);

		readonly record struct BlameStamp(long FileTicks, long FileLength, long IndexTicks, long HeadLogTicks);

		// The paths StampOf watches, per working copy root: found once instead of on every lens of every pass.
		sealed record GitPaths(string Index, string HeadLog);

		static readonly ConcurrentDictionary<string, CacheEntry> cache = new(StringComparer.Ordinal);
		static readonly ConcurrentDictionary<string, GitPaths> gitPathsByRoot = new(StringComparer.Ordinal);

		/// <summary>Forgets every file's blame; the next request runs <c>git blame</c> again.</summary>
		public static void ClearCache()
		{
			cache.Clear();
			gitPathsByRoot.Clear();
		}

		/// <summary>
		/// Returns who last touched <paramref name="line"/> (1-based) of <paramref name="fileName"/>,
		/// or <see langword="null"/> if the file isn't in a Git working copy, git isn't found, the
		/// line has no history (e.g. past end of file), or the process fails for any reason -
		/// blame is a "nice to have" annotation, never something that should throw into the editor.
		/// </summary>
		public static async Task<GitBlameLine> GetLastEditAsync(string fileName, int line, CancellationToken cancellationToken)
		{
			string wcRoot = Git.FindWorkingCopyRoot(fileName);
			if (wcRoot == null)
				return null;
			if (StampOf(wcRoot, fileName) is not BlameStamp stamp)
				return null;
			CacheEntry entry = cache.AddOrUpdate(fileName,
				_ => new CacheEntry(stamp, new AsyncLazy<GitBlameLine[]>(() => BlameFileAsync(wcRoot, fileName), null)),
				(_, existing) => existing.Stamp == stamp ? existing : new CacheEntry(stamp, new AsyncLazy<GitBlameLine[]>(() => BlameFileAsync(wcRoot, fileName), null)));
			if (cache.Count > MaxCachedFiles) {
				foreach (string other in cache.Keys) {
					if (other != fileName)
						cache.TryRemove(other, out _);
				}
			}
			try {
				// The blame is shared by every lens of the file: a caller giving up stops only its own wait.
				GitBlameLine[] lines = await entry.Lines.GetValueAsync(cancellationToken).ConfigureAwait(false);
				return lines != null && line >= 1 && line <= lines.Length ? lines[line - 1] : null;
			} catch (OperationCanceledException) {
				return null;
			}
		}

		// What the blame of the file depends on: the file on disk, the index (a stage, most commits, a mixed or hard
		// reset, a checkout) and HEAD's reflog, which every commit, reset (also --soft) and checkout appends to. Null when
		// the file is gone.
		static BlameStamp? StampOf(string wcRoot, string fileName)
		{
			try {
				var file = new FileInfo(fileName);
				if (!file.Exists)
					return null;
				GitPaths paths = gitPathsByRoot.GetOrAdd(wcRoot, root => GitDirOf(root) is string gitDir
					? new GitPaths(Path.Combine(gitDir, "index"), Path.Combine(gitDir, "logs", "HEAD"))
					: new GitPaths(null, null));
				return new BlameStamp(file.LastWriteTimeUtc.Ticks, file.Length, TicksOf(paths.Index), TicksOf(paths.HeadLog));
			} catch (Exception) {
				return null;
			}
		}

		static long TicksOf(string path)
			=> path != null && File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0;

		// A working copy's ".git" is the metadata directory, or (a submodule or a linked worktree) a file naming it.
		static string GitDirOf(string wcRoot)
		{
			string gitEntry = Path.Combine(wcRoot, ".git");
			if (Directory.Exists(gitEntry))
				return gitEntry;
			if (!File.Exists(gitEntry))
				return null;
			const string prefix = "gitdir:";
			string content = File.ReadAllText(gitEntry).Trim();
			if (!content.StartsWith(prefix, StringComparison.Ordinal))
				return null;
			string gitDir = content.Substring(prefix.Length).Trim();
			return Path.IsPathRooted(gitDir) ? gitDir : Path.GetFullPath(Path.Combine(wcRoot, gitDir));
		}

		// Null when git isn't found or the process fails.
		static async Task<GitBlameLine[]> BlameFileAsync(string wcRoot, string fileName)
		{
			string git = Git.FindGit();
			if (git == null)
				return null;
			var startInfo = new ProcessStartInfo(git) {
				WorkingDirectory = wcRoot,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false,
				CreateNoWindow = true,
			};
			// core.fsmonitor in a cloned repository's config names a command git runs; force it off.
			startInfo.ArgumentList.Add("-c");
			startInfo.ArgumentList.Add("core.fsmonitor=false");
			startInfo.ArgumentList.Add("blame");
			startInfo.ArgumentList.Add("--porcelain");
			startInfo.ArgumentList.Add("--");
			startInfo.ArgumentList.Add(Git.AdaptFileName(wcRoot, fileName));

			try {
				using var process = Process.Start(startInfo);
				if (process == null)
					return null;
				// Read both streams: a full stderr pipe would stop git before it finishes stdout.
				Task<string> error = process.StandardError.ReadToEndAsync();
				string output = await process.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
				await error.ConfigureAwait(false);
				await process.WaitForExitAsync().ConfigureAwait(false);
				if (process.ExitCode != 0)
					return null;
				return ParsePorcelain(output);
			} catch (Exception) {
				// Uncommitted file, detached/corrupt repo state, git binary missing permissions,
				// process start failure, etc. - none of these should surface as an editor error.
				return null;
			}
		}

		/// <summary>
		/// The lines of a whole-file <c>git blame --porcelain</c>, index 0 for line 1. Each line starts with a header
		/// "&lt;sha&gt; &lt;original line&gt; &lt;final line&gt; [&lt;group size&gt;]"; the author and summary fields follow only the
		/// first header of a commit, and the line's own text, after a tab, ends it.
		/// </summary>
		internal static GitBlameLine[] ParsePorcelain(string output)
		{
			if (string.IsNullOrEmpty(output))
				return null;

			var lines = new List<GitBlameLine>();
			var commits = new Dictionary<string, GitBlameLine>(StringComparer.Ordinal);
			string commitHash = null;
			int finalLine = 0;
			string author = null;
			long authorTimeUnix = 0;
			string summary = null;

			foreach (var rawLine in output.Split('\n')) {
				if (rawLine.Length == 0)
					continue;
				if (rawLine[0] == '\t') {
					// The blamed line's own content ends its entry.
					if (commitHash != null && finalLine > 0) {
						if (!commits.TryGetValue(commitHash, out GitBlameLine blame) && author != null) {
							blame = new GitBlameLine(commitHash, author, DateTimeOffset.FromUnixTimeSeconds(authorTimeUnix), summary ?? string.Empty);
							commits[commitHash] = blame;
						}
						while (lines.Count < finalLine)
							lines.Add(null);
						lines[finalLine - 1] = blame;
					}
					commitHash = null;
					continue;
				}

				if (commitHash == null) {
					// "<sha> <origline> <finalline> [<numlines>]"
					string[] parts = rawLine.Split(' ');
					commitHash = parts[0];
					finalLine = parts.Length > 2 && int.TryParse(parts[2], out int number) ? number : 0;
					author = null;
					authorTimeUnix = 0;
					summary = null;
					continue;
				}

				if (rawLine.StartsWith("author ", StringComparison.Ordinal))
					author = rawLine.Substring("author ".Length);
				else if (rawLine.StartsWith("author-time ", StringComparison.Ordinal))
					long.TryParse(rawLine.Substring("author-time ".Length), out authorTimeUnix);
				else if (rawLine.StartsWith("summary ", StringComparison.Ordinal))
					summary = rawLine.Substring("summary ".Length);
			}

			return lines.Count == 0 ? null : lines.ToArray();
		}

		/// <summary>"3 days ago"/"just now"/"2 years ago" - deliberately coarse (doc §10.4's
		/// "4 days ago" example), not a full localized relative-time library.</summary>
		public static string FormatRelativeTime(DateTimeOffset time, DateTimeOffset now)
		{
			var delta = now - time;
			if (delta.TotalSeconds < 60)
				return "just now";
			if (delta.TotalMinutes < 60)
				return FormatUnit(delta.TotalMinutes, "minute");
			if (delta.TotalHours < 24)
				return FormatUnit(delta.TotalHours, "hour");
			if (delta.TotalDays < 30)
				return FormatUnit(delta.TotalDays, "day");
			if (delta.TotalDays < 365)
				return FormatUnit(delta.TotalDays / 30, "month");
			return FormatUnit(delta.TotalDays / 365, "year");
		}

		static string FormatUnit(double value, string unit)
		{
			int rounded = Math.Max(1, (int)value);
			return rounded == 1 ? "1 " + unit + " ago" : rounded + " " + unit + "s ago";
		}
	}
}
