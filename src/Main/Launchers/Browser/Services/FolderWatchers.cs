using System.ComponentModel;
using System.IO.Enumeration;
using ICSharpCode.SharpDevelop;

namespace OpenDevelop.Launchers.Browser;

/// <summary>Reports what other programs changed in a folder of the computer, and what git changed. Changes that the page makes itself are not reported.</summary>
sealed class FolderWatchers : IFileWatcherSource
{
	static readonly List<WeakReference<Watcher>> all = [];

	public IFileWatcher CreateWatcher()
	{
		var watcher = new Watcher();
		lock (all) {
			all.RemoveAll(reference => !reference.TryGetTarget(out _));
			all.Add(new(watcher));
		}
		return watcher;
	}

	/// <summary>Gets every file, watched or not.</summary>
	public static event Action<string>? Reported;

	public static void Report(WatcherChangeTypes kind, string file)
	{
		Reported?.Invoke(file);
		Watcher[] watchers;
		lock (all)
			watchers = all.Select(reference => reference.TryGetTarget(out var watcher) ? watcher : null).OfType<Watcher>().ToArray();
		foreach (Watcher watcher in watchers) {
			try {
				watcher.Report(kind, file);
			} catch (Exception e) {
				Console.WriteLine("[folders] " + e);
			}
		}
	}

	sealed class Watcher : IFileWatcher
	{
		string path = "";

		public string Path {
			get => path;
			set => path = Directory.Exists(value) ? value : throw new ArgumentException($"The directory name '{value}' does not exist.", nameof(value));
		}

		public string Filter { get; set; } = "*";
		public NotifyFilters NotifyFilter { get; set; }
		public bool IncludeSubdirectories { get; set; }
		public ISynchronizeInvoke? SynchronizingObject { get; set; } // a page has one thread
		public bool EnableRaisingEvents { get; set; }
		public event FileSystemEventHandler? Changed;
		public event FileSystemEventHandler? Created;
		public event FileSystemEventHandler? Deleted;
#pragma warning disable CS0067 // the page learns of a renamed file as deleted and created, and of every change
		public event RenamedEventHandler? Renamed;
		public event ErrorEventHandler? Error;
#pragma warning restore CS0067

		public void Report(WatcherChangeTypes kind, string file)
		{
			if (!EnableRaisingEvents)
				return;
			string root = path.TrimEnd('/');
			string folder = System.IO.Path.GetDirectoryName(file)!;
			bool isInside = folder == root || IncludeSubdirectories && folder.StartsWith(root + "/", StringComparison.Ordinal);
			if (!isInside || !MatchesFilter(System.IO.Path.GetFileName(file)))
				return;
			FileSystemEventHandler? handler = kind switch {
				WatcherChangeTypes.Created => Created,
				WatcherChangeTypes.Deleted => Deleted,
				_ => Changed,
			};
			handler?.Invoke(this, new FileSystemEventArgs(kind, root, file[(root.Length + 1)..]));
		}

		bool MatchesFilter(string name) => Filter is "" or "*" or "*.*" || FileSystemName.MatchesSimpleExpression(Filter, name);

		public void Dispose() => EnableRaisingEvents = false;
	}
}
