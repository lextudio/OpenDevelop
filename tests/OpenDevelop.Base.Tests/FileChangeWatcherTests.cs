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
