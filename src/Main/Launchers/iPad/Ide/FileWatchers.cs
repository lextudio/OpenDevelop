using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;
using ICSharpCode.SharpDevelop;

namespace OpenDevelop.Launchers.iPad.Ide;

/// <summary>
/// .NET for iOS has no file watcher, and the Files app, an application beside the IDE or a computer on the cable can change the user's files:
/// what the IDE watches is looked at again and again. A renamed file is reported as deleted and created.
/// </summary>
sealed class FileWatcherSource : IFileWatcherSource
{
	public IFileWatcher CreateWatcher() => new Watcher();

	sealed class Watcher : IFileWatcher
	{
		static readonly TimeSpan shortestWait = TimeSpan.FromSeconds(2);

		readonly Lock gate = new();
		readonly Timer timer;
		string path = "";
		/// <summary>What was there at the last look, by the path below the folder; null while stopped.</summary>
		Dictionary<string, (DateTime Written, long Size)>? last;

		public Watcher() => timer = new(_ => Look());

		public string Path {
			get => path;
			set => path = Directory.Exists(value) ? value : throw new ArgumentException($"The directory name '{value}' does not exist.", nameof(value));
		}

		public string Filter { get; set; } = "*";
		public NotifyFilters NotifyFilter { get; set; } = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName;
		public bool IncludeSubdirectories { get; set; }
		public ISynchronizeInvoke? SynchronizingObject { get; set; }
		public event FileSystemEventHandler? Changed;
		public event FileSystemEventHandler? Created;
		public event FileSystemEventHandler? Deleted;
#pragma warning disable CS0067 // see above
		public event RenamedEventHandler? Renamed;
#pragma warning restore CS0067
		public event ErrorEventHandler? Error;

		public bool EnableRaisingEvents {
			get => last != null;
			set {
				lock (gate) {
					if (value == (last != null))
						return;
					last = value ? Read() : null;
					timer.Change(value ? shortestWait : Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
				}
			}
		}

		public void Dispose()
		{
			EnableRaisingEvents = false;
			timer.Dispose();
		}

		Dictionary<string, (DateTime, long)> Read()
		{
			string root = path.TrimEnd('/') + "/";
			var options = new EnumerationOptions { RecurseSubdirectories = IncludeSubdirectories, AttributesToSkip = 0, IgnoreInaccessible = true };
			string filter = Filter is "" or "*.*" ? "*" : Filter;
			// The time of a folder changes with its files, which are reported themselves.
			return new FileSystemEnumerable<KeyValuePair<string, (DateTime, long)>>(root,
				(ref entry) => new(entry.ToFullPath()[root.Length..], entry.IsDirectory ? default : (entry.LastWriteTimeUtc.UtcDateTime, entry.Length)), options) {
				ShouldIncludePredicate = (ref entry) => FileSystemName.MatchesSimpleExpression(filter, entry.FileName),
			}.ToDictionary();
		}

		void Look()
		{
			var clock = Stopwatch.StartNew();
			var before = last;
			if (before == null)
				return;
			Dictionary<string, (DateTime, long)> now;
			try {
				now = Read();
			} catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
				EnableRaisingEvents = false;
				Raise(() => Error?.Invoke(this, new ErrorEventArgs(e)));
				return;
			}
			lock (gate) {
				if (last != before)
					return; // stopped, and perhaps started again
				last = now;
				// A large folder takes a twentieth of the time at most.
				var wait = clock.Elapsed * 20;
				timer.Change(wait > shortestWait ? wait : shortestWait, Timeout.InfiniteTimeSpan);
			}
			foreach (string name in before.Keys.Where(name => !now.ContainsKey(name)))
				Report(Deleted, WatcherChangeTypes.Deleted, name);
			foreach (var (name, state) in now) {
				if (!before.TryGetValue(name, out var earlier))
					Report(Created, WatcherChangeTypes.Created, name);
				else if (earlier != state && (NotifyFilter & (NotifyFilters.LastWrite | NotifyFilters.Size)) != 0)
					Report(Changed, WatcherChangeTypes.Changed, name);
			}
		}

		void Report(FileSystemEventHandler? handler, WatcherChangeTypes kind, string name)
		{
			if (handler != null)
				Raise(() => handler(this, new FileSystemEventArgs(kind, path, name)));
		}

		void Raise(Action action)
		{
			if (SynchronizingObject is { InvokeRequired: true } target)
				target.BeginInvoke(action, null);
			else
				action();
		}
	}
}
