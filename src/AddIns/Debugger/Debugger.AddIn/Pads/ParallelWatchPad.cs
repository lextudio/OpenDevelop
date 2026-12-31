// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

using Debugger.AddIn;
using Debugger.AddIn.Service.Dap;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Services;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>
	/// The values of expressions in every call of the current method, on all threads: a row for each call, a column for each expression.
	/// A double click goes to a call.
	/// </summary>
	[Contribution]
	public sealed class ParallelWatchPad : ToolWindow
	{
		public override ToolWindowConfiguration ToolWindowConfiguration
			=> DebuggerToolWindows.Configure("${res:MainWindow.Windows.Debug.ParallelWatch}", "PadIcons.ParallelWatch");

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => ParallelWatchPadViewModel.Instance.Control, cancellationToken);
	}

	/// <summary>A call of the current method, a row of the Parallel Watch window.</summary>
	public sealed record ParallelWatchCall(DapThreadInfo Thread, DapStackFrameInfo Frame)
	{
		/// <summary>
		/// The calls of the method of <paramref name="current"/>, thread by thread and the innermost first; a recursive method has several on
		/// one thread. As in the Parallel Stacks window, its file tells methods of the same name apart.
		/// </summary>
		public static IReadOnlyList<ParallelWatchCall> Find(IEnumerable<ThreadStack> stacks, DapStackFrameInfo current)
			=> stacks.SelectMany(s => s.Frames.Where(f => f.Name == current.Name && f.FilePath == current.FilePath).Select(f => new ParallelWatchCall(s.Thread, f))).ToList();
	}

	/// <summary>What the <see cref="ParallelWatchPad"/> tool window shows. There is one, created on the UI thread when it is first needed.</summary>
	sealed class ParallelWatchPadViewModel
	{
		sealed class Cell
		{
			public string Text { get; init; }
			public string Type { get; init; }
			public bool IsError { get; init; }
		}

		sealed class Row
		{
			public ParallelWatchCall Call { get; init; }
			public bool IsCurrent { get; init; }
			public string Thread { get; init; }
			public string Location { get; init; }
			/// <summary>One for each expression.</summary>
			public Cell[] Cells { get; init; }
		}

		static ParallelWatchPadViewModel instance;

		public static ParallelWatchPadViewModel Instance => instance ??= new ParallelWatchPadViewModel();

		readonly TextBox entry = new TextBox { VerticalContentAlignment = VerticalAlignment.Center };
		readonly ListView list = new ListView { SelectionMode = SelectionMode.Single };
		readonly GridView view = new GridView { AllowsColumnReorder = false };
		readonly List<string> expressions = new List<string>();
		IReadOnlyList<Row> rows = Array.Empty<Row>();
		int refreshVersion;

		/// <summary>The content of the tool window.</summary>
		public FrameworkElement Control { get; }

		ParallelWatchPadViewModel()
		{
			var label = new Label { Target = entry }.Localized(ContentControl.ContentProperty, "${res:MainWindow.Windows.Debug.Watch.EnterExpression}");
			entry.KeyDown += (_, e) => {
				if (e.Key == Key.Enter) {
					AddAsync().FireAndForget();
					e.Handled = true;
				}
			};
			var bar = new DockPanel { Margin = new Thickness(2) };
			DockPanel.SetDock(label, Dock.Left);
			bar.Children.Add(label);
			bar.Children.Add(entry);

			var rowStyle = new Style(typeof(ListViewItem), list.ItemContainerStyle);
			var current = new DataTrigger { Binding = new Binding(nameof(Row.IsCurrent)), Value = true };
			current.Setters.Add(new Setter(System.Windows.Controls.Control.FontWeightProperty, FontWeights.Bold));
			rowStyle.Triggers.Add(current);
			list.ItemContainerStyle = rowStyle;
			view.Columns.Add(new GridViewColumn { Width = 140, DisplayMemberBinding = new Binding(nameof(Row.Thread)) }.Localized(GridViewColumn.HeaderProperty, "${res:MainWindow.Windows.Debug.Threads}"));
			view.Columns.Add(new GridViewColumn { Width = 140, DisplayMemberBinding = new Binding(nameof(Row.Location)) }.Localized(GridViewColumn.HeaderProperty, "${res:Global.Location}"));
			list.View = view;
			list.MouseDoubleClick += (_, e) => {
				// Not on a header or the empty part of the list.
				if (e.ChangedButton == MouseButton.Left && ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) is ListViewItem { Content: Row row })
					OpenAsync(row).FireAndForget();
			};
			list.KeyDown += (_, e) => {
				if (e.Key == Key.Enter && list.SelectedItem is Row row) {
					OpenAsync(row).FireAndForget();
					e.Handled = true;
				}
			};

			var content = new DockPanel();
			DockPanel.SetDock(bar, Dock.Top);
			content.Children.Add(bar);
			content.Children.Add(list);
			Control = content;

			// Reading every thread's stack is only worth it for a window that is seen.
			WindowsDebugger.RefreshingPads += () => {
				if (Control.IsVisible)
					_ = PadRefresh.LogFailureAsync(RefreshAsync(), "Parallel Watch");
				else
					Clear();
			};
			Control.IsVisibleChanged += (_, _) => {
				if (Control.IsVisible)
					_ = PadRefresh.LogFailureAsync(RefreshAsync(), "Parallel Watch");
			};
		}

		void Clear()
		{
			refreshVersion++;
			Show(Array.Empty<Row>());
		}

		void Show(IReadOnlyList<Row> shown) => list.ItemsSource = rows = shown;

		/// <summary>Watches the expression in the box.</summary>
		Task AddAsync()
		{
			string expression = entry.Text.Trim();
			entry.Clear();
			if (expression.Length == 0 || expressions.Contains(expression))
				return Task.CompletedTask;
			expressions.Add(expression);
			ShowColumns();
			return RefreshAsync();
		}

		Task RemoveAsync(string expression)
		{
			if (!expressions.Remove(expression))
				return Task.CompletedTask;
			ShowColumns();
			return RefreshAsync();
		}

		void ShowColumns()
		{
			// The rows have a cell for each column: none may stay behind the columns while the new ones are read.
			Clear();
			while (view.Columns.Count > 2)
				view.Columns.RemoveAt(2);
			for (int i = 0; i < expressions.Count; i++) {
				string expression = expressions[i];
				var remove = new MenuItem { Header = StringParser.Parse("${res:MainWindow.Windows.Debug.Watch.RemoveWatch}") };
				remove.Click += (_, _) => RemoveAsync(expression).FireAndForget();
				// A header's text would lose its first "_" as an access key.
				var header = new GridViewColumnHeader { Content = new TextBlock { Text = expression }, ContextMenu = new ContextMenu { Items = { remove } } };

				var cell = new FrameworkElementFactory(typeof(TextBlock), "value");
				cell.SetBinding(TextBlock.TextProperty, new Binding($"{nameof(Row.Cells)}[{i}].{nameof(Cell.Text)}"));
				cell.SetBinding(FrameworkElement.ToolTipProperty, new Binding($"{nameof(Row.Cells)}[{i}].{nameof(Cell.Type)}"));
				cell.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
				var template = new DataTemplate { VisualTree = cell };
				var failed = new DataTrigger { Binding = new Binding($"{nameof(Row.Cells)}[{i}].{nameof(Cell.IsError)}"), Value = true };
				failed.Setters.Add(new Setter(TextBlock.FontStyleProperty, FontStyles.Italic, "value"));
				template.Triggers.Add(failed);
				view.Columns.Add(new GridViewColumn { Header = header, Width = 140, CellTemplate = template });
			}
		}

		async Task RefreshAsync()
		{
			int version = ++refreshVersion;
			var session = WindowsDebugger.CurrentSession;
			if (session is not { IsPaused: true } || WindowsDebugger.CurrentStackFrame is not { } current) {
				Clear();
				return;
			}
			bool IsStale() => version != refreshVersion || !session.IsPaused || !ReferenceEquals(session, WindowsDebugger.CurrentSession);

			var threads = await session.GetThreadsAsync().ConfigureAwait(true);
			var stacks = await Task.WhenAll(threads.Select(async thread => new ThreadStack(thread, await session.GetStackFramesAsync(thread.Id).ConfigureAwait(false)))).ConfigureAwait(true);
			var asked = expressions.ToArray();
			var read = new List<Row>();
			foreach (var call in ParallelWatchCall.Find(stacks, current)) {
				var cells = new Cell[asked.Length];
				// One at a time: a property or a call in an expression runs code of the program.
				for (int i = 0; i < cells.Length; i++) {
					if (IsStale())
						return;
					cells[i] = await EvaluateAsync(session, asked[i], call.Frame.Id).ConfigureAwait(true);
				}
				read.Add(new Row {
					Call = call, IsCurrent = call.Frame.Id == current.Id, Cells = cells, Location = ParallelStackNode.Location(call.Frame),
					Thread = string.IsNullOrEmpty(call.Thread.Name) ? call.Thread.Id.ToString() : call.Thread.Name + " (" + call.Thread.Id + ")",
				});
			}
			if (!IsStale())
				Show(read);
		}

		static async Task<Cell> EvaluateAsync(DapSession session, string expression, int frameId)
		{
			try {
				var value = await session.EvaluateAsync(expression, frameId, "watch").ConfigureAwait(true);
				return new Cell { Text = value.Value, Type = value.Failed ? value.Value : value.Type, IsError = value.Failed };
			} catch (Exception e) when (e is DapEvaluationException or InvalidOperationException or TimeoutException) {
				return new Cell { Text = e.Message, Type = e.Message, IsError = true };
			}
		}

		static Task OpenAsync(Row row) => WindowsDebugger.SwitchToThreadAsync(row.Call.Thread, row.Call.Frame);

		/// <summary>What "od.debug.parallel-watch" does.</summary>
		internal async Task<bool> InvokeAsync(string command, string expression, int index)
		{
			switch (command) {
				case "add":
					entry.Text = expression;
					await AddAsync().ConfigureAwait(true);
					return true;
				case "remove":
					var header = view.Columns.Skip(2).Select(c => (GridViewColumnHeader)c.Header).FirstOrDefault(h => ((TextBlock)h.Content).Text == expression);
					((MenuItem)header?.ContextMenu.Items[0])?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
					return header != null;
				case "open" when index >= 0 && index < rows.Count:
					await OpenAsync(rows[index]).ConfigureAwait(true);
					return true;
				default:
					return false;
			}
		}

		/// <summary>What "od.debug.pad-snapshot" reports.</summary>
		public async Task<IEnumerable<object>> GetSnapshotAsync()
		{
			await RefreshAsync().ConfigureAwait(true);
			var columns = view.Columns.Skip(2).Select(c => ((TextBlock)((GridViewColumnHeader)c.Header).Content).Text).ToArray();
			return rows.Select(r => (object)new { ThreadId = r.Call.Thread.Id, r.Thread, r.Location, r.IsCurrent, Columns = columns, Values = r.Cells.Select(c => c.Text).ToArray(), Errors = r.Cells.Count(c => c.IsError) }).ToArray();
		}
	}
}
