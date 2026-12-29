using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// Reports the files and folders created, deleted or renamed below some directories, collected until things are quiet.
	/// By default what is below bin, obj, node_modules and hidden folders is left out: it changes on every build and holds
	/// no project items. Starts on the thread pool, because starting a FileSystemWatcher is slow on macOS.
	/// </summary>
	public sealed class ProjectDirectoryWatcher : IDisposable
	{
		/// <summary>A checkout or an unpacked archive can keep files coming; the changes so far are reported at the latest then.</summary>
		const int MaxDelays = 10;

		readonly object gate = new object();
		readonly Action<IReadOnlyCollection<string>> changed;
		readonly Func<string, string, bool> isIgnored;
		readonly Action<IReadOnlyCollection<string>> sourcesWritten;
		readonly TimeSpan delay;
		readonly Timer timer;
		readonly List<IFileWatcher> watchers = new List<IFileWatcher>();
		HashSet<string> pending = new HashSet<string>();
		HashSet<string> written = new HashSet<string>();
		DateTime pendingSince;
		bool disposed;

		/// <param name="changed">Called on the thread pool with full paths. A watched directory itself means: look at all of it.</param>
		/// <param name="isIgnored">
		/// Given a watched directory and a path below it, whether a change there goes unreported; <see cref="IsIgnored"/>
		/// when null.
		/// </param>
		/// <param name="sourcesWritten">Called, after <paramref name="changed"/>, with the C# and Visual Basic files that were written; null when nobody asks.</param>
		public ProjectDirectoryWatcher(IEnumerable<string> directories, Action<IReadOnlyCollection<string>> changed, TimeSpan delay,
			Func<string, string, bool> isIgnored = null, Action<IReadOnlyCollection<string>> sourcesWritten = null)
		{
			this.changed = changed;
			this.isIgnored = isIgnored ?? IsIgnored;
			this.sourcesWritten = sourcesWritten;
			this.delay = delay;
			timer = new Timer(_ => Report());
			var roots = GetRoots(directories);
			Started = Task.Run(() => {
				foreach (var root in roots)
					Start(root);
			});
		}

		/// <summary>Completes once every directory is watched.</summary>
		public Task Started { get; }

		/// <summary>The directories without those inside another one, which its recursive watcher covers.</summary>
		internal static IReadOnlyList<string> GetRoots(IEnumerable<string> directories)
		{
			var roots = new List<string>();
			foreach (var directory in directories.Select(d => Path.TrimEndingDirectorySeparator(Path.GetFullPath(d))).Distinct().OrderBy(d => d.Length)) {
				if (!roots.Any(root => FileUtility.IsBaseDirectory(root, directory) && !IsIgnored(root, directory)))
					roots.Add(directory);
			}
			return roots;
		}

		internal static bool IsIgnored(string root, string path)
			=> Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part.StartsWith('.') && part != "."
				|| part.Equals("bin", StringComparison.OrdinalIgnoreCase) || part.Equals("obj", StringComparison.OrdinalIgnoreCase)
				|| part.Equals("node_modules", StringComparison.OrdinalIgnoreCase));

		void Start(string root)
		{
			IFileWatcher watcher = null;
			try {
				if (disposed || !Directory.Exists(root))
					return;
				watcher = FileWatchers.Create(root);
				watcher.IncludeSubdirectories = true;
				watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName;
				watcher.Created += (_, e) => Add(root, e.FullPath);
				watcher.Deleted += (_, e) => Add(root, e.FullPath);
				watcher.Renamed += (_, e) => { Add(root, e.OldFullPath); Add(root, e.FullPath); };
				if (sourcesWritten != null) {
					watcher.NotifyFilter |= NotifyFilters.LastWrite;
					watcher.Changed += (_, e) => { if (IsSource(e.FullPath)) Add(root, e.FullPath, written: true); };
				}
				var source = watcher;
				watcher.Error += (_, e) => {
					if (!disposed && FileSystemWatcherRecovery.Restart(source, e, nameof(ProjectDirectoryWatcher)))
						Add(root, root);
				};
				watcher.EnableRaisingEvents = true;
				lock (gate) {
					if (!disposed) {
						watchers.Add(watcher);
						return;
					}
				}
				watcher.Dispose();
			} catch (Exception ex) {
				// No access, or the system's limit of watches (Linux): the Refresh button still works.
				LoggingService.Warn("Files created outside the IDE in " + root + " will not show by themselves: " + ex.Message);
				watcher?.Dispose();
			}
		}

		internal static bool IsSource(string path)
			=> path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".vb", StringComparison.OrdinalIgnoreCase);

		void Add(string root, string path, bool written = false)
		{
			if (path != root && isIgnored(root, path))
				return;
			lock (gate) {
				if (disposed)
					return;
				if (pending.Count == 0 && this.written.Count == 0)
					pendingSince = DateTime.UtcNow;
				(written ? this.written : pending).Add(path);
				if (DateTime.UtcNow - pendingSince < delay * MaxDelays)
					timer.Change(delay, Timeout.InfiniteTimeSpan);
			}
		}

		void Report()
		{
			HashSet<string> paths, sources;
			lock (gate) {
				if (disposed)
					return;
				(paths, sources) = (pending, written);
				(pending, written) = (new HashSet<string>(), new HashSet<string>());
			}
			if (paths.Count > 0)
				changed(paths);
			if (sourcesWritten == null)
				return;
			// A file that was replaced, by git for one, went and came back; a directory stands for all below it.
			foreach (var path in paths)
				sources.UnionWith(SourcesAt(path));
			if (sources.Count > 0)
				sourcesWritten(sources);
		}

		static IReadOnlyCollection<string> SourcesAt(string path)
		{
			if (IsSource(path) && File.Exists(path))
				return [path];
			if (!Directory.Exists(path))
				return [];
			try {
				var found = new List<string>();
				var directories = new Stack<string>([path]);
				while (directories.TryPop(out var directory)) {
					found.AddRange(Directory.EnumerateFiles(directory).Where(IsSource));
					foreach (var inner in Directory.EnumerateDirectories(directory).Where(inner => !IsIgnored(directory, inner)))
						if (!File.GetAttributes(inner).HasFlag(FileAttributes.ReparsePoint))
							directories.Push(inner);
				}
				return found;
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				// It is changing again, and that will be reported too.
				return [];
			}
		}

		public void Dispose()
		{
			IFileWatcher[] started;
			lock (gate) {
				disposed = true;
				started = watchers.ToArray();
				watchers.Clear();
			}
			timer.Dispose();
			// Stopping is as slow as starting.
			Task.Run(() => {
				foreach (var watcher in started)
					watcher.Dispose();
			}).FireAndForget();
		}
	}
}
