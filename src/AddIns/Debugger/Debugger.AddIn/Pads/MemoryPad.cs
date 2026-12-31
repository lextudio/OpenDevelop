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
using System.Windows.Media;

using Debugger.AddIn;
using Debugger.AddIn.Service.Dap;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Services;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>The program's memory from an address, or from the object an expression gives, on. The bytes can be changed.</summary>
	[Contribution]
	public sealed class MemoryPad : ToolWindow
	{
		public override ToolWindowConfiguration ToolWindowConfiguration
			=> DebuggerToolWindows.Configure("${res:MainWindow.Windows.Debug.MemoryPad}", "PadIcons.Memory");

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => MemoryPadViewModel.Instance.Control, cancellationToken);
	}

	/// <summary>What the <see cref="MemoryPad"/> tool window shows. There is one, created on the UI thread when it is first needed.</summary>
	sealed class MemoryPadViewModel
	{
		/// <summary>What one page shows.</summary>
		const int PageLength = 4096;

		static MemoryPadViewModel instance;

		public static MemoryPadViewModel Instance => instance ??= new MemoryPadViewModel();

		readonly TextBox address = new TextBox { MinWidth = 220, VerticalContentAlignment = VerticalAlignment.Center };
		readonly TextBlock message = new TextBlock { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
		readonly DataGrid grid;
		IReadOnlyList<MemoryRow> rows = Array.Empty<MemoryRow>();
		string expression = "";
		// From the expression's address, by the page buttons.
		long offset;
		int refreshVersion;

		/// <summary>The content of the tool window.</summary>
		public FrameworkElement Control { get; }

		MemoryPadViewModel()
		{
			var label = new Label { Target = address }.Localized(ContentControl.ContentProperty, "${res:MainWindow.Windows.Debug.MemoryPad.JumpTo}");
			var previous = new Button { Content = "\u25B2", Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(6, 1, 6, 1) }.Localized(FrameworkElement.ToolTipProperty, "${res:MainWindow.Windows.Debug.MemoryPad.PreviousAddress}");
			var next = new Button { Content = "\u25BC", Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(6, 1, 6, 1) }.Localized(FrameworkElement.ToolTipProperty, "${res:MainWindow.Windows.Debug.MemoryPad.NextAddress}");
			previous.Click += (_, _) => MovePage(-PageLength);
			next.Click += (_, _) => MovePage(PageLength);
			address.KeyDown += (_, e) => {
				if (e.Key == Key.Enter) {
					ShowAsync(address.Text).FireAndForget();
					e.Handled = true;
				}
			};
			message.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.WindowTextBrushKey);

			var bar = new DockPanel { Margin = new Thickness(2) };
			foreach (var element in new UIElement[] { label, address, previous, next, message }) {
				DockPanel.SetDock(element, Dock.Left);
				bar.Children.Add(element);
			}

			grid = new DataGrid {
				AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, CanUserSortColumns = false, CanUserReorderColumns = false,
				HeadersVisibility = DataGridHeadersVisibility.Column, GridLinesVisibility = DataGridGridLinesVisibility.None, SelectionMode = DataGridSelectionMode.Single,
				FontFamily = new FontFamily(FontService.RenderingFamilyName(SD.EditorControlService.GlobalOptions.FontFamily)),
			};
			grid.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, SystemColors.WindowBrushKey);
			grid.Columns.Add(Column("${res:MainWindow.Windows.Debug.Modules.AddressColumn}", nameof(MemoryRow.Address), true));
			grid.Columns.Add(Column("Hex", nameof(MemoryRow.Hex), false));
			grid.Columns.Add(Column("ASCII", nameof(MemoryRow.Text), true));
			grid.CellEditEnding += (_, e) => {
				if (e.EditAction == DataGridEditAction.Commit && e.Row.Item is MemoryRow row && e.EditingElement is TextBox box)
					WriteAsync(row, box.Text).FireAndForget();
			};

			var content = new DockPanel();
			DockPanel.SetDock(bar, Dock.Top);
			content.Children.Add(bar);
			content.Children.Add(grid);
			Control = content;

			WindowsDebugger.RefreshingPads += () => {
				if (Control.IsVisible)
					RefreshAsync().FireAndForget();
			};
			Control.IsVisibleChanged += (_, _) => {
				if (Control.IsVisible)
					RefreshAsync().FireAndForget();
			};
		}

		static DataGridTextColumn Column(string header, string property, bool readOnly)
		{
			var style = new Style(typeof(TextBlock));
			style.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(6, 0, 6, 0)));
			var changed = new DataTrigger { Binding = new Binding(nameof(MemoryRow.IsChanged)), Value = true };
			changed.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.Bold));
			style.Triggers.Add(changed);
			return new DataGridTextColumn {
				IsReadOnly = readOnly, ElementStyle = style,
				Binding = new Binding(property) { Mode = readOnly ? BindingMode.OneWay : BindingMode.TwoWay },
			}.Localized(DataGridColumn.HeaderProperty, header);
		}

		void MovePage(long by)
		{
			offset += by;
			RefreshAsync().FireAndForget();
		}

		/// <summary>Shows the memory at an address or at the value of an expression.</summary>
		internal Task ShowAsync(string text)
		{
			address.Text = expression = text.Trim();
			offset = 0;
			return RefreshAsync();
		}

		async Task RefreshAsync()
		{
			int version = ++refreshVersion;
			var session = WindowsDebugger.CurrentSession;
			if (session is not { IsPaused: true } || expression.Length == 0) {
				Show(Array.Empty<MemoryRow>(), "");
				return;
			}
			IReadOnlyList<MemoryRow> read = Array.Empty<MemoryRow>();
			string problem = "";
			try {
				string reference = expression;
				if (!MemoryRow.IsAddress(expression)) {
					var value = await session.EvaluateAsync(expression, WindowsDebugger.CurrentStackFrame?.Id, "watch").ConfigureAwait(true);
					if (value.Failed)
						throw new InvalidOperationException(value.Value);
					// A pointer's value is the address itself.
					reference = MemoryRow.IsAddress(value.Value) ? value.Value : value.MemoryReference;
				}
				if (reference == null) {
					problem = StringParser.Format("${res:MainWindow.Windows.Debug.MemoryPad.AddressNotFound}", expression);
				} else {
					var (start, data) = await session.ReadMemoryAsync(reference, offset, PageLength).ConfigureAwait(true);
					read = MemoryRow.Create(start, data, rows);
					if (data.Length == 0)
						problem = StringParser.Format("${res:MainWindow.Windows.Debug.MemoryPad.UnableToReadFormat}", "0x" + start.ToString("X"), PageLength);
				}
			} catch (Exception ex) when (ex is InvalidOperationException or DapEvaluationException) {
				problem = ex.Message;
			}
			// Another request, or another stop, came in between.
			if (version != refreshVersion)
				return;
			if (session.IsPaused && ReferenceEquals(session, WindowsDebugger.CurrentSession))
				Show(read, problem);
		}

		void Show(IReadOnlyList<MemoryRow> newRows, string problem)
		{
			// While the program runs the rows stay in mind, to tell what it changed.
			if (newRows.Count > 0 || WindowsDebugger.CurrentSession == null || problem.Length > 0)
				rows = newRows;
			grid.ItemsSource = newRows;
			message.Text = problem;
		}

		/// <summary>Writes a row the user has edited, and shows what is there then.</summary>
		internal async Task<string> WriteAsync(MemoryRow row, string text)
		{
			string problem = null;
			if (MemoryRow.Parse(text, row.Bytes.Length) is not { } bytes) {
				problem = StringParser.Format("${res:MainWindow.Windows.Debug.MemoryPad.BadBytes}", row.Bytes.Length);
			} else if (!bytes.AsSpan().SequenceEqual(row.Bytes) && WindowsDebugger.CurrentSession is { IsPaused: true } session) {
				try {
					// Only what was changed: the rest can have been read before something else changed it.
					int first = Enumerable.Range(0, bytes.Length).First(i => bytes[i] != row.Bytes[i]);
					int last = Enumerable.Range(0, bytes.Length).Last(i => bytes[i] != row.Bytes[i]);
					await session.WriteMemoryAsync("0x" + row.Start.ToString("X"), first, bytes[first..(last + 1)]).ConfigureAwait(true);
					// The variables can show the same memory; this window is refreshed with them.
					WindowsDebugger.RefreshPads();
				} catch (InvalidOperationException ex) {
					problem = ex.Message;
				}
			}
			await RefreshAsync().ConfigureAwait(true);
			if (problem != null)
				message.Text = problem;
			return problem;
		}

		/// <summary>What "od.debug.memory" does: enters an address or expression and, when given, new bytes for the first row.</summary>
		internal async Task<string> EnterAsync(string text, string bytes)
		{
			await ShowAsync(text).ConfigureAwait(true);
			if (bytes.Length == 0)
				return message.Text;
			return rows.Count == 0 ? message.Text : await WriteAsync(rows[0], bytes).ConfigureAwait(true) ?? "";
		}

		/// <summary>What "od.debug.pad-snapshot" reports.</summary>
		public async Task<IEnumerable<object>> GetSnapshotAsync()
		{
			await RefreshAsync().ConfigureAwait(true);
			return grid.ItemsSource.Cast<MemoryRow>().Select(r => (object)new { r.Address, r.Hex, r.Text, r.IsChanged }).ToArray();
		}
	}
}
