using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>File changes from a registered source, as in a browser, where the operating system reports none.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class FileWatcherSourceTests : IDisposable
{
	readonly string directory = Directory.CreateTempSubdirectory("od-watcher-source-").FullName;

	public FileWatcherSourceTests() => SD.InitializeForUnitTests();

	public void Dispose()
	{
		SD.TearDownForUnitTests();
		Directory.Delete(directory, recursive: true);
	}

	[Fact]
	public void WithoutASource_TheSystemWatches()
	{
		using var watcher = FileWatchers.Create(directory);

		Assert.IsAssignableFrom<FileSystemWatcher>(watcher);
		Assert.Throws<ArgumentException>(() => FileWatchers.Create(Path.Combine(directory, "missing")));
	}

	[Fact]
	public async Task ARegisteredSource_ReportsTheChanges()
	{
		var page = new Page();
		SD.Services.AddService(typeof(IFileWatcherSource), page);
		var reported = new BlockingCollection<IReadOnlyCollection<string>>();
		using (var watcher = new ProjectDirectoryWatcher([directory], reported.Add, TimeSpan.FromMilliseconds(50))) {
			await watcher.Started;
			Assert.Equal((directory, true, true), (page.Path, page.IncludeSubdirectories, page.EnableRaisingEvents));

			page.Report("New.cs"); // there is no such file: only the source says so
			Assert.True(reported.TryTake(out var paths, 10000, TestContext.Current.CancellationToken));
			Assert.Equal([Path.Combine(directory, "New.cs")], paths);
		}
		Assert.True(await page.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
	}

	sealed class Page : IFileWatcherSource, IFileWatcher
	{
		public TaskCompletionSource<bool> Disposed { get; } = new();

		public IFileWatcher CreateWatcher() => this;
		public void Report(string name) => Created?.Invoke(this, new FileSystemEventArgs(WatcherChangeTypes.Created, Path, name));
		public void Dispose() => Disposed.TrySetResult(true);

		public string Path { get; set; } = "";
		public string Filter { get; set; } = "*";
		public NotifyFilters NotifyFilter { get; set; }
		public bool IncludeSubdirectories { get; set; }
		public ISynchronizeInvoke? SynchronizingObject { get; set; }
		public bool EnableRaisingEvents { get; set; }
		public event FileSystemEventHandler? Created;
		public event FileSystemEventHandler? Changed { add { } remove { } }
		public event FileSystemEventHandler? Deleted { add { } remove { } }
		public event RenamedEventHandler? Renamed { add { } remove { } }
		public event ErrorEventHandler? Error { add { } remove { } }
	}
}
