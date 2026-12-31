using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows.Threading;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A file with unsaved text that another program changes while the IDE is the active window.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class FileChangeWatcherTests : IDisposable
{
	readonly string folder = Directory.CreateTempSubdirectory("opendevelop-file-change-test-").FullName;

	public void Dispose()
	{
		SD.TearDownForUnitTests();
		Directory.Delete(folder, recursive: true);
	}

	[UIFact]
	public void AFileWithUnsavedTextIsAskedAboutInTheActiveWindow_AndSoIsOneThatChangesDuringTheQuestion()
	{
		var asked = new List<string>();
		TestFile? first = null, second = null;
		StartIdeWithAnActiveWindow();
		SD.Services.AddService(typeof(IMessageService), Answering<IMessageService>.Create((name, arguments) => {
			if (name != "AskQuestion")
				return null;
			asked.Add((string)arguments[0]!);
			if (asked.Count == 1) {
				// Another file changes while this question is on the screen; a dialog keeps the events going.
				File.WriteAllText(second!.FileName, "changed");
				Pump(TimeSpan.FromSeconds(3));
			}
			return asked.Count == 1;
		}));
		first = new TestFile(Path.Combine(folder, "First.txt"));
		second = new TestFile(Path.Combine(folder, "Second.txt"));
		using (new FileChangeWatcher(first))
		using (new FileChangeWatcher(second)) {
			File.WriteAllText(first.FileName, "changed");
			for (int i = 0; i < 150 && asked.Count < 2; i++)
				Pump(TimeSpan.FromMilliseconds(100));
			Pump(TimeSpan.FromMilliseconds(500));
		}

		Assert.Equal(2, asked.Count);
		Assert.Equal(1, first.Reloads); // answered with yes
		Assert.Equal(0, second.Reloads);
		Assert.True(second.IsDirty);
	}

	[UIFact]
	public void AnEventWithoutANewWriteTimeIsNotAskedAbout()
	{
		int asked = 0;
		var system = new ReportingSource();
		StartIdeWithAnActiveWindow();
		SD.Services.AddService(typeof(IFileWatcherSource), system);
		SD.Services.AddService(typeof(IMessageService), Answering<IMessageService>.Create((name, _) => {
			if (name == "AskQuestion")
				asked++;
			return null;
		}));
		var file = new TestFile(Path.Combine(folder, "Saved.txt"));
		using (new FileChangeWatcher(file)) {
			system.Report(file.FileName); // late news of what was written before
			Pump(TimeSpan.FromSeconds(1));
			Assert.Equal(0, asked);

			File.WriteAllText(file.FileName, "changed");
			system.Report(file.FileName);
			for (int i = 0; i < 150 && asked == 0; i++)
				Pump(TimeSpan.FromMilliseconds(100));
			system.Report(file.FileName); // the same change once more
			Pump(TimeSpan.FromSeconds(1));
			Assert.Equal(1, asked);
		}
	}

	/// <summary>Directory.Build.props in an editor: the window may be the active one, and then no activation comes that looks at the imports.</summary>
	[UIFact]
	public void AnOpenFileChangedOutsideMayBeAnImportOfAProject()
	{
		int looks = 0;
		void Look() => looks++;
		var system = new ReportingSource();
		StartIdeWithAnActiveWindow();
		SD.Services.AddService(typeof(IFileWatcherSource), system);
		var file = new TestFile(Path.Combine(folder, "Directory.Build.props"));
		ProjectChangeWatcher.ImportsMayHaveChanged += Look;
		try {
			using var watcher = new FileChangeWatcher(file);
			watcher.Enabled = false; // as while the IDE saves it
			File.WriteAllText(file.FileName, "saved");
			watcher.Enabled = true;
			system.Report(file.FileName);
			Assert.Equal(0, looks);

			File.WriteAllText(file.FileName, "changed");
			File.SetLastWriteTimeUtc(file.FileName, DateTime.UtcNow.AddMinutes(1));
			system.Report(file.FileName);
			system.Report(file.FileName);
			Assert.Equal(1, looks);
		} finally {
			ProjectChangeWatcher.ImportsMayHaveChanged -= Look;
		}
	}

	[UIFact]
	public void AFileWithoutContentInMemoryIsNotEmptiedBySaving()
	{
		StartIdeWithAnActiveWindow();
		SD.Services.AddService(typeof(IFileService), Answering<IFileService>.Create((name, _) => name == "get_SaveUsingTemporaryFile" ? true : null));
		var file = new TestFile(Path.Combine(folder, "Form1.Designer.cs"));

		Assert.Throws<IOException>(file.SaveToDisk);

		Assert.True(file.IsDirty);
		Assert.Equal("original", File.ReadAllText(file.FileName));
		Assert.False(File.Exists(file.FileName + ".bak"));
	}

	internal static void StartIdeWithAnActiveWindow()
	{
		var mainWindow = new System.Windows.Window();
		SD.InitializeForUnitTests();
		SD.Services.AddService(typeof(IMessageLoop), Activator.CreateInstance(Assembly.Load("OpenDevelop").GetType("ICSharpCode.SharpDevelop.DispatcherMessageLoop", throwOnError: true)!,
			Dispatcher.CurrentDispatcher, new DispatcherSynchronizationContext())!);
		SD.Services.AddService(typeof(IWorkbench), Answering<IWorkbench>.Create((name, _) => name switch {
			"get_MainWindow" => mainWindow,
			"get_IsActiveWindow" => true,
			_ => null
		}));
		SD.Services.AddService(typeof(IProjectService), Answering<IProjectService>.Create((_, _) => null)); // no solution
	}

	sealed class ReportingSource : IFileWatcherSource
	{
		Watcher? watcher;

		public IFileWatcher CreateWatcher() => watcher = new Watcher();
		public void Report(string fileName) => watcher!.Report(fileName);

		/// <summary>The system's watcher that is never started, so that only <see cref="Report"/> raises events.</summary>
		sealed class Watcher : FileSystemWatcher, IFileWatcher
		{
			bool IFileWatcher.EnableRaisingEvents { get; set; }
			public void Report(string fileName)
				=> OnChanged(new FileSystemEventArgs(WatcherChangeTypes.Changed, System.IO.Path.GetDirectoryName(fileName)!, System.IO.Path.GetFileName(fileName)));
		}
	}

	static void Pump(TimeSpan time)
	{
		var frame = new DispatcherFrame();
		var timer = new DispatcherTimer { Interval = time };
		timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
		timer.Start();
		Dispatcher.PushFrame(frame);
	}

	sealed class TestFile : OpenedFile
	{
		public TestFile(string path)
		{
			File.WriteAllText(path, "original");
			File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1)); // a clock tick can be longer than the time to the next write
			FileName = ICSharpCode.Core.FileName.Create(path);
			IsDirty = true;
		}

		public int Reloads;
		public override void ReloadFromDisk() => Reloads++;
		public override event EventHandler FileClosed { add { } remove { } }
		public override void RegisterView(IViewContent view) { }
		public override void UnregisterView(IViewContent view) { }
		public override IList<IViewContent> RegisteredViewContents => [];
	}

	public class Answering<T> : DispatchProxy where T : class
	{
		Func<string, object?[], object?> answer = null!;

		public static T Create(Func<string, object?[], object?> answer)
		{
			T proxy = Create<T, Answering<T>>();
			((Answering<T>)(object)proxy).answer = answer;
			return proxy;
		}

		protected override object? Invoke(MethodInfo? method, object?[]? arguments)
		{
			Type type = method!.ReturnType;
			return answer(method.Name, arguments ?? []) ?? (type == typeof(void) || !type.IsValueType ? null : Activator.CreateInstance(type));
		}
	}
}
