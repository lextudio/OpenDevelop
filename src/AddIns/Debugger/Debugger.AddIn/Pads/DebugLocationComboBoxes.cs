using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

using Debugger.AddIn;
using Debugger.AddIn.Service;
using Debugger.AddIn.Service.Dap;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Services;
using OpenDevelop.Extensibility;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>A thread in the Debug toolbar's list.</summary>
	public sealed class ThreadChoice
	{
		public DapThreadInfo Thread { get; }
		public string Label { get; }

		public ThreadChoice(DapThreadInfo thread)
		{
			Thread = thread;
			Label = string.IsNullOrEmpty(thread.Name) ? thread.Id.ToString() : thread.Id + " " + thread.Name;
		}
	}

	/// <summary>A stack frame in the Debug toolbar's list.</summary>
	public sealed class FrameChoice
	{
		public DapStackFrameInfo Frame { get; }

		/// <summary>The frame of a session outside the debugger service, such as a Node program's; then there is no <see cref="Frame"/>.</summary>
		public ExternalStackFrame ExternalFrame { get; }

		public string Label { get; }

		public FrameChoice(DapStackFrameInfo frame)
		{
			Frame = frame;
			Label = frame.Name;
		}

		public FrameChoice(ExternalStackFrame frame)
		{
			ExternalFrame = frame;
			Label = string.IsNullOrEmpty(frame.Name) ? System.IO.Path.GetFileName(frame.FilePath) + ":" + frame.Line : frame.Name;
		}
	}

	/// <summary>
	/// Visual Studio's Debug Location toolbar, next to the list of programs: the threads of the program the debugger windows
	/// follow, and the stack frames of the thread they show. Choosing one does what a double click in the Threads or Call Stack
	/// window does. Shown only while that program is paused.
	/// </summary>
	public abstract class DebugLocationComboBox<TItem> : ComboBox where TItem : class
	{
		bool refreshing;
		int version;

		protected DebugLocationComboBox(double width, string toolTip)
		{
			Width = width;
			Margin = new Thickness(4, 0, 4, 0);
			VerticalAlignment = VerticalAlignment.Center;
			DisplayMemberPath = "Label";
			this.Localized(ToolTipProperty, toolTip);
			Visibility = Visibility.Collapsed;
			Loaded += (_, _) => {
				// LibreWPF does not give a derived class the theme's ComboBox style.
				if (Style == null)
					Style = Application.Current?.TryFindResource(typeof(ComboBox)) as Style;
				WindowsDebugger.TargetsChanged -= Refresh;
				WindowsDebugger.TargetsChanged += Refresh;
				WindowsDebugger.RefreshingPads -= Refresh;
				WindowsDebugger.RefreshingPads += Refresh;
				ExternalDebugSessions.Changed -= Refresh;
				ExternalDebugSessions.Changed += Refresh;
				Refresh();
			};
			Unloaded += (_, _) => {
				WindowsDebugger.TargetsChanged -= Refresh;
				WindowsDebugger.RefreshingPads -= Refresh;
				ExternalDebugSessions.Changed -= Refresh;
			};
		}

		/// <summary>The entries for the paused program, and the one to select.</summary>
		protected abstract Task<(IReadOnlyList<TItem> Items, TItem Current)> LoadAsync(DapSession session);

		/// <summary>The same for a paused session outside the debugger service; none when it has no such list.</summary>
		protected virtual (IReadOnlyList<TItem> Items, TItem Current) LoadExternal(IExternalDebugInspection session) => (Array.Empty<TItem>(), null);

		/// <summary>Makes the chosen entry the one the debugger windows show.</summary>
		protected abstract Task ChooseAsync(TItem item);

		protected override void OnSelectionChanged(SelectionChangedEventArgs e)
		{
			base.OnSelectionChanged(e);
			if (!refreshing && SelectedItem is TItem item)
				ChooseAsync(item).FireAndForget();
		}

		protected override void OnDropDownClosed(EventArgs e)
		{
			base.OnDropDownClosed(e);
			Refresh();
		}

		void Refresh()
		{
			if (!Dispatcher.CheckAccess()) {
				Dispatcher.InvokeAsync(Refresh);
				return;
			}
			RefreshAsync().FireAndForget();
		}

		/// <summary>Reads the lists again; for the toolbar and for tests.</summary>
		internal async Task RefreshAsync()
		{
			// The list must not change under the mouse.
			if (IsDropDownOpen)
				return;
			int current = ++version;
			var session = WindowsDebugger.CurrentSession;
			IReadOnlyList<TItem> items = Array.Empty<TItem>();
			TItem selected = null;
			var external = ExternalDebugSessions.BrowserFocused && ExternalDebugSessions.Current is { IsPaused: true } running ? running as IExternalDebugInspection : null;
			if (external != null) {
				(items, selected) = LoadExternal(external);
			} else if (session is { IsPaused: true }) {
				try {
					(items, selected) = await LoadAsync(session).ConfigureAwait(true);
				} catch (Exception ex) {
					// The program ran on or ended while the lists were read; the next stop reads them again.
					AddInLog.Log.Info("Debug Location: " + ex.Message);
				}
			}
			// A later refresh started meanwhile, or the program ran on: that one decides.
			if (current != version || IsDropDownOpen)
				return;
			if (external == null && (!ReferenceEquals(session, WindowsDebugger.CurrentSession) || session is not { IsPaused: true }))
				items = Array.Empty<TItem>();
			refreshing = true;
			try {
				ItemsSource = items;
				SelectedItem = items.Count > 0 ? selected : null;
				Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
			} finally {
				refreshing = false;
			}
		}
	}

	/// <summary>The threads of the paused program.</summary>
	public sealed class ThreadComboBox : DebugLocationComboBox<ThreadChoice>
	{
		/// <summary>The one on the toolbar, for integration tests.</summary>
		internal static ThreadComboBox Shown { get; private set; }

		public ThreadComboBox() : base(160, "${res:MainWindow.Windows.Debug.Threads.Choose}")
		{
			Loaded += (_, _) => Shown = this;
		}

		protected override async Task<(IReadOnlyList<ThreadChoice>, ThreadChoice)> LoadAsync(DapSession session)
		{
			var threads = await session.GetThreadsAsync().ConfigureAwait(true);
			var items = threads.Select(t => new ThreadChoice(t)).ToList();
			int currentId = WindowsDebugger.CurrentThread?.Id ?? 0;
			return (items, items.FirstOrDefault(i => i.Thread.Id == currentId));
		}

		protected override Task ChooseAsync(ThreadChoice item)
		{
			if (item.Thread.Id == (WindowsDebugger.CurrentThread?.Id ?? 0))
				return Task.CompletedTask;
			return WindowsDebugger.SwitchToThreadAsync(item.Thread);
		}
	}

	/// <summary>The stack frames of the thread the debugger windows show.</summary>
	public sealed class StackFrameComboBox : DebugLocationComboBox<FrameChoice>
	{
		/// <summary>The one on the toolbar, for integration tests.</summary>
		internal static StackFrameComboBox Shown { get; private set; }

		public StackFrameComboBox() : base(260, "${res:MainWindow.Windows.Debug.CallStack.Choose}")
		{
			Loaded += (_, _) => Shown = this;
		}

		protected override async Task<(IReadOnlyList<FrameChoice>, FrameChoice)> LoadAsync(DapSession session)
		{
			var thread = WindowsDebugger.CurrentThread;
			if (thread == null)
				return (Array.Empty<FrameChoice>(), null);
			var frames = await session.GetStackFramesAsync(thread.Id).ConfigureAwait(true);
			var items = frames.Select(f => new FrameChoice(f)).ToList();
			int currentId = WindowsDebugger.CurrentStackFrame?.Id ?? 0;
			return (items, items.FirstOrDefault(i => i.Frame.Id == currentId));
		}

		protected override (IReadOnlyList<FrameChoice>, FrameChoice) LoadExternal(IExternalDebugInspection session)
		{
			var items = session.GetStackFrames().Select(frame => new FrameChoice(frame)).ToList();
			return (items, items.FirstOrDefault(i => i.ExternalFrame.Id == ExternalDebugSessions.SelectedFrameId) ?? items.FirstOrDefault());
		}

		protected override async Task ChooseAsync(FrameChoice item)
		{
			if (item.ExternalFrame is { } external) {
				if (external.Id != ExternalDebugSessions.SelectedFrameId && ExternalDebugSessions.Current is { IsPaused: true } and IExternalDebugInspection session) {
					ExternalDebugSessions.SelectedFrameId = external.Id;
					session.ShowSelectedFrame();
					ExternalDebugSessions.NotifyChanged();
				}
				return;
			}
			if (item.Frame.Id == (WindowsDebugger.CurrentStackFrame?.Id ?? 0))
				return;
			await WindowsDebugger.OpenFrameAsync(item.Frame).ConfigureAwait(true);
		}
	}
}
