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
		}

		static DisassemblyPadViewModel instance;

		public static DisassemblyPadViewModel Instance => instance ??= new DisassemblyPadViewModel();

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

		async Task RefreshAsync()
		{
			int version = ++refreshVersion;
			var session = WindowsDebugger.CurrentSession;
			if (session is not { IsPaused: true } || WindowsDebugger.CurrentStackFrame is not { InstructionPointerReference: { } reference }) {
				list.ItemsSource = Array.Empty<Row>();
				return;
			}
			IReadOnlyList<Row> rows;
			try {
				var instructions = await session.DisassembleAsync(reference, -InstructionsBefore, InstructionsBefore + InstructionsAfter).ConfigureAwait(true);
				rows = ToRows(instructions, reference);
			} catch (InvalidOperationException ex) {
				rows = new[] { new Row { Text = ex.Message, IsSource = true } };
			}
			if (version != refreshVersion || !session.IsPaused || !ReferenceEquals(session, WindowsDebugger.CurrentSession))
				return;
			list.ItemsSource = rows;
			if (rows.FirstOrDefault(r => r.IsCurrent) is { } current) {
				list.SelectedItem = current;
				list.ScrollIntoView(current);
			}
		}

		static IReadOnlyList<Row> ToRows(IReadOnlyList<DapInstruction> instructions, string current)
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
				rows.Add(new Row { Marker = isCurrent ? "\u25B6" : "", Address = instruction.Address, Text = instruction.Text, IsCurrent = isCurrent });
			}
			return rows;
		}

		/// <summary>What "od.debug.pad-snapshot" reports.</summary>
		public async Task<IEnumerable<object>> GetSnapshotAsync()
		{
			await RefreshAsync().ConfigureAwait(true);
			return list.ItemsSource.Cast<Row>().Select(r => (object)new { r.Address, r.Text, r.IsSource, r.IsCurrent }).ToArray();
		}
	}
}
