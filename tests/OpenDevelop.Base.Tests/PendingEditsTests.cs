using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows.Threading;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Commands;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Closing and saving wait for an edit that another process still works on, so that it is neither lost nor
/// missing from the file.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class PendingEditsTests : IDisposable
{
	const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
	readonly string folder = Directory.CreateTempSubdirectory("od-pending-").FullName;

	readonly List<OpenedFile> openedFiles = new();

	public PendingEditsTests()
	{
		AddInTestSupport.InitializeServices();
		SD.Services.AddService(typeof(IMessageService), AddInTestSupport.FakeMessageService.Create().Service);
		SD.Services.AddService(typeof(IFileService), Answer<IFileService>(name => name == "get_OpenedFiles" ? openedFiles : null));
		SD.Services.AddService(typeof(IMessageLoop), DispatchProxy.Create<IMessageLoop, SplitViewRebuildTests.CurrentThreadLoop>());
	}

	public void Dispose()
	{
		SD.TearDownForUnitTests();
		Directory.Delete(folder, true);
	}

	/// <summary>A view whose text changes only when its "host" answers, which also makes the file dirty.</summary>
	sealed class SlowView : AbstractViewContent, IPendingEdits
	{
		public SlowView() { }
		public SlowView(OpenedFile file) : base(file) { }

		TaskCompletionSource? edit;
		public string Text = "";
		public int Closed;
		public override object Control { get; } = new System.Windows.Controls.TextBlock();
		public override void Load(OpenedFile file, Stream stream) => Text = new StreamReader(stream).ReadToEnd();
		public override void Save(OpenedFile file, Stream stream) => stream.Write(System.Text.Encoding.UTF8.GetBytes(Text));
		public override object? GetService(Type serviceType) => serviceType == typeof(IPendingEdits) ? this : base.GetService(serviceType);
		public override void Dispose()
		{
			Closed++;
			base.Dispose();
		}

		public bool HasPendingEdits => edit != null;
		public Task WhenEditsLandedAsync() => edit!.Task;
		public void BeginEdit() => edit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		public void Land(string text)
		{
			Text = text;
			PrimaryFile?.MakeDirty();
			var landed = edit!;
			edit = null;
			landed.SetResult();
		}
		public void Fail(string message)
		{
			var failed = edit!;
			edit = null;
			failed.SetException(new IOException(message));
		}
	}

	static T Answer<T>(Func<string, object?> answer) where T : class
	{
		var proxy = DispatchProxy.Create<T, Answers>();
		((Answers)(object)proxy).ByName = answer;
		return proxy;
	}

	public class Answers : SplitViewRebuildTests.CurrentThreadLoop
	{
		public Func<string, object?> ByName = _ => null;
		protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => ByName(targetMethod!.Name) ?? base.Invoke(targetMethod, args);
	}

	static void After(int milliseconds, Action action)
	{
		var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
		timer.Tick += (_, _) => { timer.Stop(); action(); };
		timer.Start();
	}

	SlowView OpenFile(out string path)
	{
		path = Path.Combine(folder, "form.cs");
		File.WriteAllText(path, "old");
		var file = new SimpleOpenedFile(path);
		openedFiles.Add(file);
		file.SetData("old"u8.ToArray());
		var view = new SlowView(file);
		file.SwitchedToView(view);
		return view;
	}

	static IWorkbenchWindow NewWindow(IViewContent view)
	{
		var assembly = Assembly.Load("OpenDevelop");
		object Blank(string name) => RuntimeHelpers.GetUninitializedObject(assembly.GetType("ICSharpCode.SharpDevelop.Workbench." + name, throwOnError: true)!);
		object layout = Blank("AvalonDockLayout");
		layout.GetType().GetField("workbench", Any)!.SetValue(layout, Blank("WpfWorkbench"));
		// A new title looks for other documents of the same name.
		layout.GetType().GetField("workbenchWindows", Any)!.SetValue(layout, new List<IWorkbenchWindow>());
		var window = (IWorkbenchWindow)Activator.CreateInstance(assembly.GetType("ICSharpCode.SharpDevelop.Workbench.AvalonWorkbenchWindow", throwOnError: true)!, layout)!;
		window.ViewContents.Add(view);
		return window;
	}

	[UIFact]
	public void A_save_has_the_edit_that_was_under_way_and_that_made_the_file_dirty()
	{
		var view = OpenFile(out var path);
		view.BeginEdit();
		Assert.False(view.IsDirty);
		After(150, () => view.Land("new"));
		SaveFileHelper.Save(view);
		Assert.Equal("new", File.ReadAllText(path));
		Assert.False(view.IsDirty);
	}

	[UIFact]
	public void The_save_before_a_build_has_the_edit_that_was_under_way()
	{
		var view = OpenFile(out var path);
		SD.Services.AddService(typeof(IWorkbench), Answer<IWorkbench>(name => name == "get_ViewContentCollection" ? new IViewContent[] { view } : null));
		view.BeginEdit();
		After(150, () => view.Land("new"));
		SaveAllFiles.SaveAll();
		Assert.Equal("new", File.ReadAllText(path));
	}

	[UIFact]
	public void Without_a_pending_edit_nothing_waits()
	{
		var view = OpenFile(out _);
		bool ran = false;
		Dispatcher.CurrentDispatcher.BeginInvoke(() => ran = true);
		Assert.Null(PendingEdits.Finish([view]));
		Assert.False(ran, "The dispatcher ran.");
	}

	[UIFact]
	public void A_host_that_ends_ends_the_wait_with_its_error()
	{
		var view = OpenFile(out _);
		view.BeginEdit();
		After(100, () => view.Fail("The host has ended."));
		Assert.Equal("The host has ended.", PendingEdits.Finish([view]));
	}

	[UIFact]
	public void A_host_that_never_answers_ends_the_wait_after_the_time_limit()
	{
		var view = OpenFile(out _);
		view.BeginEdit();
		var watch = Stopwatch.StartNew();
		Assert.NotNull(PendingEdits.Finish([view], TimeSpan.FromMilliseconds(300)));
		Assert.InRange(watch.Elapsed, TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(10));
		Assert.True(view.HasPendingEdits);
	}

	[UIFact]
	public void A_window_waits_and_a_second_close_meanwhile_does_nothing()
	{
		var view = new SlowView();
		var window = NewWindow(view);
		view.BeginEdit();
		bool? second = null;
		int closedAtSecond = -1;
		After(50, () => { second = window.CloseWindow(false); closedAtSecond = view.Closed; });
		After(200, () => view.Land("new"));
		try {
			window.CloseWindow(false);
		} catch (NullReferenceException) {
			// The blank layout cannot remove the document; the views are closed before that.
		}
		Assert.False(second);
		Assert.Equal(0, closedAtSecond);
		Assert.Equal(1, view.Closed);
	}

	[UIFact]
	public void A_window_whose_edit_fails_stays_open()
	{
		var view = new SlowView();
		var window = NewWindow(view);
		view.BeginEdit();
		After(100, () => view.Fail("refused"));
		Assert.False(window.CloseWindow(false));
		Assert.Equal(0, view.Closed);
		Assert.Single(window.ViewContents);
	}

	/// <summary>A view with a box that writes its text when it loses the focus, as the editing cell of a table does.</summary>
	sealed class FormView : AbstractViewContent
	{
		public readonly System.Windows.Controls.TextBox Box = new();
		string text = "";
		public FormView(OpenedFile file) : base(file)
		{
			Box.SetBinding(System.Windows.Controls.TextBox.TextProperty, new System.Windows.Data.Binding(nameof(Text)) { Source = this });
			var panel = new System.Windows.Controls.StackPanel { Children = { Box } };
			System.Windows.Input.FocusManager.SetIsFocusScope(panel, true);
			Control = panel;
		}

		public string Text {
			get => text;
			set { text = value; PrimaryFile?.MakeDirty(); }
		}

		public override object Control { get; }
		public override void Load(OpenedFile file, Stream stream) => text = new StreamReader(stream).ReadToEnd();
		public override void Save(OpenedFile file, Stream stream) => stream.Write(System.Text.Encoding.UTF8.GetBytes(text));
		public void Type(string typed)
		{
			System.Windows.Input.FocusManager.SetFocusedElement((System.Windows.DependencyObject)Control, Box);
			Box.Text = typed;
		}
	}

	FormView OpenForm(out string path)
	{
		path = Path.Combine(folder, "texts.resx");
		File.WriteAllText(path, "old");
		var file = new SimpleOpenedFile(path);
		openedFiles.Add(file);
		file.SetData("old"u8.ToArray());
		var view = new FormView(file);
		file.SwitchedToView(view);
		return view;
	}

	[UIFact]
	public void A_save_has_the_text_that_is_being_typed()
	{
		var view = OpenForm(out var path);
		Assert.False(PendingEdits.HasTypedText([view]));
		view.Type("new");
		Assert.False(view.IsDirty);
		Assert.True(PendingEdits.HasTypedText([view])); // which is what makes Save available
		SaveFileHelper.Save(view);
		Assert.Equal("new", File.ReadAllText(path));
		Assert.False(PendingEdits.HasTypedText([view]));
	}

	[UIFact]
	public void Save_All_and_a_build_have_the_text_that_is_being_typed()
	{
		var view = OpenForm(out var path);
		SD.Services.AddService(typeof(IWorkbench), Answer<IWorkbench>(name => name == "get_ViewContentCollection" ? new IViewContent[] { view } : null));
		view.Type("new");
		SaveAllFiles.SaveAll();
		Assert.Equal("new", File.ReadAllText(path));
	}

	[UIFact]
	public void Closing_knows_of_the_text_that_is_being_typed()
	{
		var view = OpenForm(out _);
		view.Type("new");
		Assert.Null(PendingEdits.Finish([view]));
		Assert.True(view.IsDirty);
	}
}
