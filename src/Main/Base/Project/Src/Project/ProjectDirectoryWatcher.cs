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
		readonly TimeSpan delay;
		readonly Timer timer;
		readonly List<FileSystemWatcher> watchers = new List<FileSystemWatcher>();
		HashSet<string> pending = new HashSet<string>();
		DateTime pendingSince;
		bool disposed;

		/// <param name="changed">Called on the thread pool with full paths. A watched directory itself means: look at all of it.</param>
		/// <param name="isIgnored">
		/// Given a watched directory and a path below it, whether a change there goes unreported; <see cref="IsIgnored"/>
		/// when null.
		/// </param>
		public ProjectDirectoryWatcher(IEnumerable<string> directories, Action<IReadOnlyCollection<string>> changed, TimeSpan delay,
			Func<string, string, bool> isIgnored = null)
		{
			this.changed = changed;
			this.isIgnored = isIgnored ?? IsIgnored;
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
			FileSystemWatcher watcher = null;
			try {
				if (disposed || !Directory.Exists(root))
					return;
				watcher = new FileSystemWatcher(root) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
				watcher.Created += (_, e) => Add(root, e.FullPath);
				watcher.Deleted += (_, e) => Add(root, e.FullPath);
				watcher.Renamed += (_, e) => { Add(root, e.OldFullPath); Add(root, e.FullPath); };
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

		void Add(string root, string path)
		{
			if (path != root && isIgnored(root, path))
				return;
			lock (gate) {
				if (disposed)
					return;
				if (pending.Count == 0)
					pendingSince = DateTime.UtcNow;
				pending.Add(path);
				if (DateTime.UtcNow - pendingSince < delay * MaxDelays)
					timer.Change(delay, Timeout.InfiniteTimeSpan);
			}
		}

		void Report()
		{
			HashSet<string> paths;
			lock (gate) {
				if (disposed || pending.Count == 0)
					return;
				paths = pending;
				pending = new HashSet<string>();
			}
			changed(paths);
		}

		public void Dispose()
		{
			FileSystemWatcher[] started;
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
