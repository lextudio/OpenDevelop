// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

using Debugger.AddIn;
using Debugger.AddIn.Service.Dap;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Services;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>The machine code of the selected stack frame's method, between the source lines it came from.</summary>
	[Contribution]
	public sealed class DisassemblyPad : ToolWindow
	{
		public override ToolWindowConfiguration ToolWindowConfiguration
			=> DebuggerToolWindows.Configure("${res:MainWindow.Windows.Debug.Disassembly}", "PadIcons.Disassembly");

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => DisassemblyPadViewModel.Instance.Control, cancellationToken);
	}

	/// <summary>What the <see cref="DisassemblyPad"/> tool window shows. There is one, created on the UI thread when it is first needed.</summary>
	sealed class DisassemblyPadViewModel
	{
		// As much of a long method as is of use around the frame.
		const int InstructionsBefore = 500, InstructionsAfter = 1500;

		sealed class Row
		{
			public string Marker { get; init; } = "";
			public string Address { get; init; } = "";
			public string Text { get; init; }
			public bool IsSource { get; init; }
			public bool IsCurrent { get; init; }
			/// <summary>The icon of its breakpoint; null without one.</summary>
			public ImageSource Breakpoint { get; init; }
		}

		static DisassemblyPadViewModel instance;

		public static DisassemblyPadViewModel Instance => instance ??= new DisassemblyPadViewModel();

		/// <summary>Whether the user works in the window: then a step goes by instruction, and a breakpoint is for one.</summary>
		public static bool IsInUse => SD.MainThread.InvokeIfRequired(() => instance?.list is { IsVisible: true } list
			&& (list.IsKeyboardFocusWithin || list.ContextMenu.IsOpen));

		/// <summary>Gives the window the focus again.</summary>
		public static void Activate()
		{
			SD.Workbench.GetPad(typeof(DisassemblyPad))?.BringPadToFront();
			Instance.FocusSelected();
			// An editor that was just activated takes the focus a little later, at this priority
			Instance.list.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => {
				if (!IsInUse)
					Instance.FocusSelected();
			});
		}

		/// <summary>Marks the elements a click on which toggles the breakpoint. A name in a template made in code does not reach the element.</summary>
		const string MarginTag = "margin";

		readonly ListBox list = new ListBox();
		int refreshVersion;

		/// <summary>The content of the tool window.</summary>
		public FrameworkElement Control => list;

		DisassemblyPadViewModel()
		{
			list.FontFamily = new FontFamily(FontService.RenderingFamilyName(SD.EditorControlService.GlobalOptions.FontFamily));
			list.FontSize = SD.EditorControlService.GlobalOptions.FontSize;

			var row = new FrameworkElementFactory(typeof(StackPanel));
			row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
			// The border is there to be clicked, also without a breakpoint
			var margin = new FrameworkElementFactory(typeof(Border));
			margin.SetValue(FrameworkElement.TagProperty, MarginTag);
			margin.SetValue(FrameworkElement.WidthProperty, 18.0);
			margin.SetValue(Border.BackgroundProperty, Brushes.Transparent);
			var breakpoint = new FrameworkElementFactory(typeof(Image));
			breakpoint.SetValue(FrameworkElement.TagProperty, MarginTag);
			// Bound: a value set here would be frozen with the template, and the icon changes with the theme
			breakpoint.SetBinding(Image.SourceProperty, new Binding(nameof(Row.Breakpoint)));
			breakpoint.SetValue(FrameworkElement.WidthProperty, 14.0);
			breakpoint.SetValue(FrameworkElement.HeightProperty, 14.0);
			margin.AppendChild(breakpoint);
			row.AppendChild(margin);
			row.AppendChild(Text(nameof(Row.Marker), 16));
			var address = Text(nameof(Row.Address), double.NaN);
			address.SetValue(UIElement.OpacityProperty, 0.6);
			address.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 16, 0));
			address.Name = "address";
			row.AppendChild(address);
			var text = Text(nameof(Row.Text), double.NaN);
			text.Name = "text";
			row.AppendChild(text);
			var template = new DataTemplate(typeof(Row)) { VisualTree = row };
			template.Triggers.Add(new DataTrigger { Binding = new Binding(nameof(Row.IsCurrent)), Value = true, Setters = { new Setter(TextBlock.FontWeightProperty, FontWeights.Bold, "text") } });
			template.Triggers.Add(new DataTrigger {
				Binding = new Binding(nameof(Row.IsSource)), Value = true,
				Setters = { new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "address"), new Setter(TextBlock.FontStyleProperty, FontStyles.Italic, "text") }
			});
			list.ItemTemplate = template;
			list.PreviewMouseLeftButtonDown += (_, e) => {
				if (e.OriginalSource is FrameworkElement { Tag: MarginTag, DataContext: Row clicked }) {
					list.SelectedItem = clicked;
					ToggleBreakpointAsync().FireAndForget();
				}
			};
			var toggle = new MenuItem { Header = StringParser.Parse("${res:XML.MainMenu.DebugMenu.ToggleBreakpoint}"), Icon = new Image { Source = SD.ResourceService.GetImageSource("Bookmarks.Breakpoint") } };
			toggle.Click += (_, _) => ToggleBreakpointAsync().FireAndForget();
			list.ContextMenu = new ContextMenu { Items = { toggle } };
			list.ContextMenuOpening += (_, _) => toggle.IsEnabled = CanToggleBreakpoint;

			WindowsDebugger.RefreshingPads += () => {
				if (list.IsVisible)
					RefreshAsync().FireAndForget();
			};
			list.IsVisibleChanged += (_, _) => {
				if (list.IsVisible)
					RefreshAsync().FireAndForget();
			};
		}

		static FrameworkElementFactory Text(string property, double width)
		{
			var text = new FrameworkElementFactory(typeof(TextBlock));
			text.SetBinding(TextBlock.TextProperty, new Binding(property));
			text.SetValue(FrameworkElement.WidthProperty, width);
			return text;
		}

		bool CanToggleBreakpoint => list.SelectedItem is Row { IsSource: false } && WindowsDebugger.CurrentSession is { IsPaused: true, SupportsInstructionBreakpoints: true };

		/// <summary>Sets or removes the breakpoint on the selected instruction.</summary>
		public async Task ToggleBreakpointAsync()
		{
			if (!CanToggleBreakpoint)
				return;
			var address = ((Row)list.SelectedItem).Address;
			var problem = await WindowsDebugger.CurrentSession.ToggleInstructionBreakpointAsync(address).ConfigureAwait(true);
			if (problem != null)
				WindowsDebugger.PrintDebugMessage(address + ": " + problem + Environment.NewLine);
			await RefreshAsync(address).ConfigureAwait(true);
		}

		void FocusSelected()
		{
			if (list.SelectedItem != null) {
				list.UpdateLayout();
				if (list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem) is ListBoxItem item) {
					item.Focus();
					return;
				}
			}
			list.Focus();
		}

		/// <param name="selected">The address to select instead of the frame's, when it is still there.</param>
		async Task RefreshAsync(string selected = null)
		{
			int version = ++refreshVersion;
			var session = WindowsDebugger.CurrentSession;
			if (session is not { IsPaused: true } || WindowsDebugger.CurrentStackFrame is not { InstructionPointerReference: { } reference }) {
				Show(Array.Empty<Row>(), null);
				return;
			}
			IReadOnlyList<Row> rows;
			try {
				var instructions = await session.DisassembleAsync(reference, -InstructionsBefore, InstructionsBefore + InstructionsAfter).ConfigureAwait(true);
				rows = ToRows(instructions, reference, session.InstructionBreakpoints);
			} catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) {
				rows = new[] { new Row { Text = ex.Message, IsSource = true } };
			}
			if (version != refreshVersion || !session.IsPaused || !ReferenceEquals(session, WindowsDebugger.CurrentSession))
				return;
			Show(rows, (selected == null ? null : rows.FirstOrDefault(r => r.Address == selected)) ?? rows.FirstOrDefault(r => r.IsCurrent));
		}

		void Show(IReadOnlyList<Row> rows, Row selected)
		{
			// The focused row goes with the old ones, also when the program runs and there is nothing to show
			bool hadFocus = list.IsKeyboardFocusWithin;
			list.ItemsSource = rows;
			if (selected != null) {
				list.SelectedItem = selected;
				list.ScrollIntoView(selected);
			}
			if (hadFocus)
				FocusSelected();
		}

		static IReadOnlyList<Row> ToRows(IReadOnlyList<DapInstruction> instructions, string current, IReadOnlyCollection<string> breakpoints)
		{
			var rows = new List<Row>();
			var files = new Dictionary<string, string[]>();
			string file = null;
			foreach (var instruction in instructions) {
				if (instruction.Symbol != null)
					rows.Add(new Row { Text = instruction.Symbol, IsSource = true });
				file = instruction.FilePath ?? file;
				if (instruction.Line > 0 && file != null) {
					if (!files.TryGetValue(file, out string[] lines))
						files[file] = lines = File.Exists(file) ? File.ReadAllLines(file) : Array.Empty<string>();
					for (int line = instruction.Line; line <= Math.Max(instruction.Line, Math.Min(instruction.EndLine, instruction.Line + 10)); line++)
						rows.Add(new Row { Text = Path.GetFileName(file) + ":" + line + (line <= lines.Length ? "  " + lines[line - 1].Replace("\t", "    ") : ""), IsSource = true });
				}
				bool isCurrent = instruction.Address == current;
				rows.Add(new Row { Marker = isCurrent ? "\u25B6" : "", Address = instruction.Address, Text = instruction.Text, IsCurrent = isCurrent, Breakpoint = breakpoints.Contains(instruction.Address) ? SD.ResourceService.GetImageSource("Bookmarks.Breakpoint") : null });
			}
			return rows;
		}

		/// <summary>What "od.debug.disassembly" does: selects the instruction at the address, gives the window the focus, and runs the command there.</summary>
		internal async Task<bool> InvokeAsync(string command, string address)
		{
			if (command == "state")
				return IsInUse;
			Activate();
			await RefreshAsync(address.Length > 0 ? address : null).ConfigureAwait(true);
			if (list.SelectedItem is not Row row || address.Length > 0 && row.Address != address)
				return false;
			FocusSelected();
			if (command == "press-margin" && list.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem item)
				PressMargin(item);
			return IsInUse;
		}

		static bool PressMargin(DependencyObject element)
		{
			if (element is Border { Tag: MarginTag } margin) {
				margin.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent });
				return true;
			}
			return Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(element)).Any(i => PressMargin(VisualTreeHelper.GetChild(element, i)));
		}

		/// <summary>What "od.debug.pad-snapshot" reports.</summary>
		public async Task<IEnumerable<object>> GetSnapshotAsync()
		{
			await RefreshAsync().ConfigureAwait(true);
			return list.ItemsSource.Cast<Row>().Select(r => (object)new { r.Address, r.Text, r.IsSource, r.IsCurrent, HasBreakpoint = r.Breakpoint != null }).ToArray();
		}
	}
}
