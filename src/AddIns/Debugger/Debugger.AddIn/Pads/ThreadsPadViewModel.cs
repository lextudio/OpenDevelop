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
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using Debugger.AddIn.Service.Dap;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Services;
using global::Debugger.AddIn;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>
	/// What the <see cref="ThreadsPad"/> tool window shows. There is one, created on the UI thread when it is first needed.
	/// </summary>
	sealed class ThreadsPadViewModel
	{
		readonly ListView listView;
		readonly CheckBox flaggedOnly;

		// The threads the user flagged, by ID, for the session they belong to: a new session starts with none.
		readonly HashSet<int> flaggedIds = new();
		object flagsSession;

		static ThreadsPadViewModel instance;

		public static ThreadsPadViewModel Instance => instance ??= new ThreadsPadViewModel();

		/// <summary>The content of the tool window.</summary>
		public FrameworkElement Control { get; }

		ThreadsPadViewModel()
		{
			var res = new CommonResources();
			res.InitializeComponent();

			listView = new ListView();
			listView.View = (GridView)res["threadsGridView"];
			listView.MouseDoubleClick += listView_MouseDoubleClick;
			listView.MouseRightButtonUp += (_, e) => {
				if (ContextMenuPath is { } path) {
					MenuService.ShowContextMenu(listView, this, path);
					e.Handled = true;
				}
			};
			listView.SetValue(GridViewColumnAutoSize.AutoWidthProperty, "50;70;100%;75;75");

			flaggedOnly = new CheckBox {
				Content = StringParser.Parse("${res:MainWindow.Windows.Debug.Threads.ShowFlaggedOnly}"),
				Margin = new Thickness(4, 2, 4, 2),
			};
			flaggedOnly.Click += (_, _) => RefreshPad();
			var panel = new DockPanel();
			DockPanel.SetDock(flaggedOnly, Dock.Top);
			panel.Children.Add(flaggedOnly);
			panel.Children.Add(listView);
			Control = panel;

			WindowsDebugger.RefreshingPads += RefreshPad;
			RefreshPad();
		}

		void RefreshPad() => _ = PadRefresh.LogFailureAsync(RefreshPadAsync(), "Threads");

		async Task<IReadOnlyList<ThreadItem>> RefreshPadAsync()
		{
			var session = WindowsDebugger.CurrentSession;
			if (session == null || !session.IsPaused) {
				listView.ItemsSource = null;
				return Array.Empty<ThreadItem>();
			}

			var threads = await session.GetThreadsAsync().ConfigureAwait(true);
			var flagged = FlaggedIdsOf(session);
			var items = new List<ThreadItem>();
			foreach (var thread in threads) {
				if (flaggedOnly.IsChecked == true && !flagged.Contains(thread.Id))
					continue;
				items.Add(new ThreadItem(thread, session.FrozenThreadIds.Contains(thread.Id), flagged.Contains(thread.Id), OnFlagChanged));
			}
			listView.ItemsSource = items;
			return items;
		}

		HashSet<int> FlaggedIdsOf(object session)
		{
			if (!ReferenceEquals(session, flagsSession)) {
				flagsSession = session;
				flaggedIds.Clear();
			}
			return flaggedIds;
		}

		void OnFlagChanged(ThreadItem item, bool flagged)
		{
			var ids = FlaggedIdsOf(WindowsDebugger.CurrentSession);
			if (flagged)
				ids.Add(item.ID);
			else
				ids.Remove(item.ID);
			if (!flagged && flaggedOnly.IsChecked == true)
				RefreshPad();
		}

		/// <summary>Flags the selected threads, or takes their flags away.</summary>
		public async Task SetSelectedThreadsFlaggedAsync(bool flagged)
		{
			var selected = SelectedThreads.Select(t => t.ID).ToHashSet();
			var ids = FlaggedIdsOf(WindowsDebugger.CurrentSession);
			if (flagged)
				ids.UnionWith(selected);
			else
				ids.ExceptWith(selected);
			await RefreshPadAsync().ConfigureAwait(true);
			foreach (var item in listView.Items.OfType<ThreadItem>().Where(t => selected.Contains(t.ID)))
				listView.SelectedItems.Add(item);
		}

		/// <summary>What "od.debug.threads-pad.flagged-only" does: a click on Show Flagged Threads Only, when it is not already so.</summary>
		internal async Task<IEnumerable<object>> ShowFlaggedOnlyAsync(bool flaggedOnlyChecked)
		{
			flaggedOnly.IsChecked = flaggedOnlyChecked;
			return await GetSnapshotAsync().ConfigureAwait(true);
		}

		IReadOnlyList<ThreadItem> SelectedThreads => listView.SelectedItems.OfType<ThreadItem>().ToList();

		/// <summary>The menu for the selected threads; null when nothing can be done to them.</summary>
		string ContextMenuPath {
			get {
				var selected = SelectedThreads;
				if (selected.Count == 0 || WindowsDebugger.CurrentSession is not { } session)
					return null;
				if (!session.SupportsFreezeThreads)
					return DebuggerExtension.UnfreezableThreadMenu.AddInTreePath;
				return (selected.All(t => t.IsFrozen) ? DebuggerExtension.FrozenThreadMenu : DebuggerExtension.ThreadMenu).AddInTreePath;
			}
		}

		/// <summary>Keeps the selected threads suspended while the others run, or lets them run again.</summary>
		public async Task SetSelectedThreadsFrozenAsync(bool frozen)
		{
			var session = WindowsDebugger.CurrentSession;
			if (session is not { IsPaused: true }) {
				SD.MessageService.ShowMessage("${res:MainWindow.Windows.Debug.Threads.CannotFreezeWhileRunning}");
				return;
			}
			var selected = SelectedThreads.Select(t => t.ID).ToHashSet();
			try {
				await session.SetThreadsFrozenAsync(selected, frozen).ConfigureAwait(true);
			} catch (Exception ex) {
				SD.MessageService.ShowWarning(ex.Message);
				return;
			}
			await RefreshPadAsync().ConfigureAwait(true);
			foreach (var item in listView.Items.OfType<ThreadItem>().Where(t => selected.Contains(t.ID)))
				listView.SelectedItems.Add(item);
		}

		/// <summary>Selects the thread as a click does and returns what its context menu is built from, for the "od.debug.context-menu" test action.</summary>
		internal async Task<(object Owner, string Path)> SelectForMenuAsync(int threadId)
		{
			listView.SelectedItem = (await RefreshPadAsync().ConfigureAwait(true)).FirstOrDefault(t => t.ID == threadId);
			return (this, ContextMenuPath);
		}

		/// <summary>What "od.debug.switch-thread" does: a double click on the thread.</summary>
		internal async Task<bool> SwitchToAsync(int threadId)
		{
			var item = (await RefreshPadAsync().ConfigureAwait(true)).FirstOrDefault(t => t.ID == threadId);
			if (item == null)
				return false;
			await WindowsDebugger.SwitchToThreadAsync(item.Thread).ConfigureAwait(true);
			return true;
		}

		/// <summary>What "od.debug.pad-snapshot" reports.</summary>
		public async Task<IEnumerable<object>> GetSnapshotAsync()
		{
			var items = await RefreshPadAsync().ConfigureAwait(true);
			return items.Select(i => (object)new { i.ID, i.Name, i.IsFrozen, i.IsFlagged });
		}

		void listView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
		{
			ThreadItem item = listView.SelectedItem as ThreadItem;
			if (item == null)
				return;

			var session = WindowsDebugger.CurrentSession;
			if (session != null) {
				if (session.IsPaused) {
					WindowsDebugger.SwitchToThreadAsync(item.Thread).FireAndForget();
				} else {
					SD.MessageService.ShowMessage("${res:MainWindow.Windows.Debug.Threads.CannotSwitchWhileRunning}", "${res:MainWindow.Windows.Debug.Threads.ThreadSwitch}");
				}
			}
		}
	}
}
