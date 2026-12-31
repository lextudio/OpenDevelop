// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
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
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using Debugger.AddIn;
using Debugger.AddIn.Service.Dap;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Services;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>
	/// The call stacks of all threads in one picture: threads in the same calls share a box. Its Tasks view shows the tasks instead, as
	/// Visual Studio's does: a running task with its thread's stack, an awaiting async method with the async methods that wait for it.
	/// A double click goes to a frame.
	/// </summary>
	[Contribution]
	public sealed class ParallelStacksPad : ToolWindow
	{
		public override ToolWindowConfiguration ToolWindowConfiguration
			=> DebuggerToolWindows.Configure("${res:MainWindow.Windows.Debug.ParallelStacks}", "PadIcons.ParallelStacks");

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => ParallelStacksPadViewModel.Instance.Control, cancellationToken);
	}

	/// <summary>
	/// What the <see cref="ParallelStacksPad"/> tool window shows. There is one, created on the UI thread when it is first needed.
	/// </summary>
	sealed class ParallelStacksPadViewModel
	{
		const string ViewProperty = "Debugger.ParallelStacks.View";

		readonly ParallelStacksPanel panel = new ParallelStacksPanel();
		readonly ComboBox viewBox;
		bool namingViews;
		IReadOnlyList<ParallelStackNode> roots = Array.Empty<ParallelStackNode>();
		int refreshVersion;

		/// <summary>The boxes are the tasks', not the threads'.</summary>
		bool TasksView => viewBox.SelectedIndex == 1;

		static ParallelStacksPadViewModel instance;

		public static ParallelStacksPadViewModel Instance => instance ??= new ParallelStacksPadViewModel();

		/// <summary>The content of the tool window.</summary>
		public FrameworkElement Control { get; }

		ParallelStacksPadViewModel()
		{
			var scrollViewer = new ScrollViewer {
				Content = panel, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			};
			scrollViewer.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, SystemColors.WindowBrushKey);
			// Show External Code
			scrollViewer.ContextMenuOpening += (_, e) => MenuService.ShowContextMenu(scrollViewer, this, DebuggerExtension.CallStackMenu.AddInTreePath, e);
			viewBox = new ComboBox { Margin = new Thickness(4, 2, 4, 2), MinWidth = 100, HorizontalAlignment = HorizontalAlignment.Left };
			NameViews(SD.PropertyService.Get(ViewProperty, "Threads") == "Tasks" ? 1 : 0);
			SD.ResourceService.LanguageChanged += (_, _) => SD.MainThread.InvokeAsyncAndForget(() => NameViews(viewBox.SelectedIndex));
			viewBox.SelectionChanged += (_, _) => {
				if (namingViews)
					return;
				SD.PropertyService.Set(ViewProperty, TasksView ? "Tasks" : "Threads");
				RefreshPad();
			};
			var content = new DockPanel();
			DockPanel.SetDock(viewBox, Dock.Top);
			content.Children.Add(viewBox);
			content.Children.Add(scrollViewer);
			Control = content;

			// Reading every thread's stack is only worth it for a window that is seen.
			WindowsDebugger.RefreshingPads += () => {
				if (Control.IsVisible)
					RefreshPad();
				else
					Clear();
			};
			Control.IsVisibleChanged += (_, _) => {
				if (Control.IsVisible)
					RefreshPad();
			};
		}

		// New items, because the closed box keeps the text that its item had when it was selected.
		void NameViews(int selected)
		{
			namingViews = true;
			viewBox.Items.Clear();
			viewBox.Items.Add(StringParser.Parse("${res:MainWindow.Windows.Debug.Threads}"));
			viewBox.Items.Add(StringParser.Parse("${res:MainWindow.Windows.Debug.Tasks}"));
			viewBox.SelectedIndex = selected;
			namingViews = false;
		}

		void RefreshPad() => _ = PadRefresh.LogFailureAsync(RefreshPadAsync(), "Parallel Stacks");

		void Clear()
		{
			refreshVersion++;
			roots = Array.Empty<ParallelStackNode>();
			panel.Show(roots, CreateBox);
		}

		async Task RefreshPadAsync()
		{
			var version = ++refreshVersion;
			var session = WindowsDebugger.CurrentSession;
			if (session is not { IsPaused: true }) {
				Clear();
				return;
			}
			var stacks = TasksView ? await TaskStacksAsync(session).ConfigureAwait(true) : await ThreadStacksAsync(session).ConfigureAwait(true);
			if (version != refreshVersion)
				return;
			if (!session.IsPaused || !ReferenceEquals(session, WindowsDebugger.CurrentSession)) {
				Clear();
				return;
			}
			roots = ParallelStackNode.Build(stacks, CallStackPadViewModel.ShowExternalCode, StringParser.Parse("${res:MainWindow.Windows.Debug.CallStack.ExternalMethods}"));
			panel.Show(roots, CreateBox);
		}

		static async Task<IReadOnlyList<ThreadStack>> ThreadStacksAsync(DapSession session)
		{
			var threads = await session.GetThreadsAsync().ConfigureAwait(true);
			return await Task.WhenAll(threads.Select(async thread => new ThreadStack(thread, await session.GetStackFramesAsync(thread.Id).ConfigureAwait(false)))).ConfigureAwait(true);
		}

		/// <summary>
		/// The stacks of the Tasks view. Each task stands in a <see cref="DapThreadInfo"/> of its own, with a negative ID, so the boxes can merge
		/// them as they merge threads. A task that another one's chain already shows, and one that has not started, has no stack of its own.
		/// </summary>
		static async Task<IReadOnlyList<ThreadStack>> TaskStacksAsync(DapSession session)
		{
			var stacks = new List<ThreadStack>();
			foreach (var task in await session.GetTasksAsync().ConfigureAwait(true)) {
				if (task.Awaited || task.Status is not ("active" or "awaiting"))
					continue;
				var frames = task.Status == "active" && task.ThreadId is { } threadId
					? await session.GetStackFramesAsync(threadId).ConfigureAwait(true)
					: task.Frames;
				stacks.Add(new ThreadStack(new DapThreadInfo { Id = -(stacks.Count + 1), Name = TaskTitle(task) }, frames));
			}
			return stacks;
		}

		static string TaskTitle(DapTaskInfo task)
			=> StringParser.Parse("${res:MainWindow.Windows.Debug.Tasks.Task}") + (task.Id is { } id ? " " + id : string.Empty) + " - "
				+ StringParser.Parse(task.Status == "active" ? "${res:MainWindow.Windows.Debug.Tasks.Active}" : "${res:MainWindow.Windows.Debug.Tasks.Awaiting}")
				+ (task.ThreadId is { } threadId ? " (" + threadId + ")" : string.Empty);

		/// <summary>A line of a box, for the list that shows it.</summary>
		sealed class Row
		{
			public ParallelStackNode Node;
			public ParallelStackFrame Frame;
			public bool IsCurrent;
			public string Text => (IsCurrent ? "\u279C " : "    ") + Frame.Text;
			public override string ToString() => Text;
		}

		static bool IsCurrent(ParallelStackFrame frame)
		{
			var current = WindowsDebugger.CurrentStackFrame;
			// A task's frames are its thread's own, or have no adapter frame (Id 0)
			return current != null && WindowsDebugger.CurrentThread is { } thread && frame.Frames.Any(f => f.Id != 0 && f.Id == current.Id && f.ThreadId == thread.Id);
		}

		static string Title(ParallelStackNode node)
			=> node.Threads.Count == 1 ? Describe(node.Threads[0])
				: StringParser.Parse(node.Threads[0].Id < 0 ? "${res:MainWindow.Windows.Debug.Tasks}" : "${res:MainWindow.Windows.Debug.Threads}") + ": " + node.Threads.Count;

		static string Describe(DapThreadInfo thread)
			=> thread.Id < 0 || string.IsNullOrEmpty(thread.Name) ? thread.Name ?? thread.Id.ToString() : thread.Name + " (" + thread.Id + ")";

		UIElement CreateBox(ParallelStackNode node)
		{
			var title = new TextBlock { Text = Title(node), FontWeight = FontWeights.Bold, Margin = new Thickness(6, 3, 6, 3) };
			title.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.WindowTextBrushKey);
			title.ToolTip = string.Join(Environment.NewLine, node.Threads.Select(Describe));

			// Without a ScrollViewer of its own, the list leaves the mouse wheel to the window's.
			var list = new ListBox { BorderThickness = new Thickness(0), Template = new ControlTemplate(typeof(ListBox)) { VisualTree = new FrameworkElementFactory(typeof(ItemsPresenter)) } };
			foreach (var frame in node.Frames) {
				var row = new Row { Node = node, Frame = frame, IsCurrent = IsCurrent(frame) };
				var item = new ListBoxItem { Content = row.Text, Tag = row, Padding = new Thickness(4, 1, 8, 1) };
				if (row.IsCurrent)
					item.FontWeight = FontWeights.Bold;
				if (frame.IsExternalCode)
					item.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, SystemColors.GrayTextBrushKey);
				else
					item.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, SystemColors.WindowTextBrushKey);
				item.ToolTip = string.Join(Environment.NewLine, node.Threads.Select(t => Describe(t) + (ParallelStackNode.Location(frame.FrameOf(t.Id)) is { } location ? " - " + location : string.Empty)));
				item.MouseDoubleClick += (_, e) => {
					if (e.ChangedButton == MouseButton.Left)
						Open(row);
				};
				list.Items.Add(item);
			}
			list.KeyDown += (_, e) => {
				if (e.Key == Key.Enter && list.SelectedItem is ListBoxItem { Tag: Row row }) {
					Open(row);
					e.Handled = true;
				}
			};
			var content = new DockPanel();
			DockPanel.SetDock(title, Dock.Top);
			content.Children.Add(title);
			content.Children.Add(list);
			var box = new Border { BorderThickness = new Thickness(1), Child = content };
			box.SetResourceReference(Border.BackgroundProperty, SystemColors.WindowBrushKey);
			box.SetResourceReference(Border.BorderBrushProperty, SystemColors.GrayTextBrushKey);
			return box;
		}

		/// <summary>Goes to the row's frame: of the current thread when that is in the box, or else of its first thread.</summary>
		static void Open(Row row) => OpenAsync(row).FireAndForget();

		static async Task<bool> OpenAsync(Row row)
		{
			if (row.Node.Threads[0].Id >= 0) {
				var thread = row.Node.Threads.FirstOrDefault(t => t.Id == WindowsDebugger.CurrentThread?.Id) ?? row.Node.Threads[0];
				await WindowsDebugger.SwitchToThreadAsync(thread, row.Frame.FrameOf(thread.Id)).ConfigureAwait(true);
				return true;
			}
			// A task: a running one's frame is its thread's; an awaiting one's is where it waits
			var frame = row.Frame.FrameOf(row.Node.Threads[0].Id);
			if (frame is { Id: not 0 } && WindowsDebugger.CurrentSession is { IsPaused: true } session) {
				var thread = (await session.GetThreadsAsync().ConfigureAwait(true)).FirstOrDefault(t => t.Id == frame.ThreadId);
				if (thread != null) {
					await WindowsDebugger.SwitchToThreadAsync(thread, frame).ConfigureAwait(true);
					return true;
				}
			}
			if (!string.IsNullOrEmpty(frame?.FilePath) && System.IO.File.Exists(frame.FilePath) && frame.Line > 0) {
				SD.FileService.JumpToFilePosition(FileName.Create(frame.FilePath), frame.Line, 1);
				return true;
			}
			return false;
		}

		static IEnumerable<(ParallelStackNode Node, int Parent)> Flatten(IEnumerable<ParallelStackNode> nodes)
		{
			var all = new List<(ParallelStackNode, int)>();
			void Add(ParallelStackNode node, int parent)
			{
				int index = all.Count;
				all.Add((node, parent));
				foreach (var child in node.Children)
					Add(child, index);
			}
			foreach (var node in nodes)
				Add(node, -1);
			return all;
		}

		/// <summary>What "od.debug.switch-thread" does with a frame: a double click on that line, for the given thread.</summary>
		internal async Task<bool> OpenAsync(int threadId, string text)
		{
			await RefreshPadAsync().ConfigureAwait(true);
			foreach (var (node, _) in Flatten(roots)) {
				if (node.Threads.FirstOrDefault(t => t.Id == threadId) is { } thread && node.Frames.FirstOrDefault(f => f.Text == text) is { } frame) {
					await WindowsDebugger.SwitchToThreadAsync(thread, frame.FrameOf(threadId)).ConfigureAwait(true);
					return true;
				}
			}
			return false;
		}

		/// <summary>What "od.debug.parallel-stacks-view" does: chooses the Threads or the Tasks view as the list at the top does.</summary>
		internal async Task<string> SetViewAsync(string view)
		{
			if (view is "threads" or "tasks")
				viewBox.SelectedIndex = view == "tasks" ? 1 : 0;
			await RefreshPadAsync().ConfigureAwait(true);
			return TasksView ? "tasks" : "threads";
		}

		/// <summary>What "od.debug.parallel-stacks-open" does: a double click on the line of the first box that shows it.</summary>
		internal async Task<bool> OpenLineAsync(string text)
		{
			await RefreshPadAsync().ConfigureAwait(true);
			foreach (var (node, _) in Flatten(roots)) {
				if (node.Frames.FirstOrDefault(f => f.Text == text) is { } frame)
					return await OpenAsync(new Row { Node = node, Frame = frame }).ConfigureAwait(true);
			}
			return false;
		}

		/// <summary>What "od.debug.pad-snapshot" reports: the boxes, each after the one below it.</summary>
		public async Task<IEnumerable<object>> GetSnapshotAsync()
		{
			await RefreshPadAsync().ConfigureAwait(true);
			panel.UpdateLayout();
			return Flatten(roots).Select((n, i) => (object)new {
				Bounds = panel.BoundsOf(i) is var b ? new[] { b.X, b.Y, b.Width, b.Height } : null,
				Title = Title(n.Node), Threads = n.Node.Threads.Select(t => t.Id).ToArray(), Frames = n.Node.Frames.Select(f => f.Text).ToArray(),
				Current = n.Node.Frames.FirstOrDefault(IsCurrent)?.Text, n.Parent,
			}).ToArray();
		}
	}
}
