// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using Debugger.AddIn.TreeModel;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Services;

namespace Debugger.AddIn.Tooltips
{
	/// <summary>A data tip pinned to a line of source: an expression whose value is shown there at each stop.</summary>
	public sealed class PinnedDataTip
	{
		internal PinnedDataTip(string fileName, int line, string expression)
		{
			FileName = fileName;
			Line = line;
			Expression = expression;
		}

		public string FileName { get; }
		public int Line { get; }
		public string Expression { get; }

		/// <summary>The value at the last stop it was evaluated at; null before the first.</summary>
		public string LastValue { get; internal set; }

		/// <summary>Whether <see cref="LastValue"/> was read at the current stop.</summary>
		public bool IsCurrent { get; internal set; }
	}

	/// <summary>The solution's pinned data tips, kept in its preferences, as Visual Studio keeps them with the solution.</summary>
	public static class PinnedDataTips
	{
		const string PreferencesKey = "Debugger.PinnedDataTips";
		static bool subscribed;

		public static ObservableCollection<PinnedDataTip> All { get; } = new ObservableCollection<PinnedDataTip>();

		/// <summary>Raised after a data tip was pinned or unpinned, and when another solution's tips were read.</summary>
		public static event EventHandler Changed;

		public static void EnsureLoaded()
		{
			if (subscribed)
				return;
			subscribed = true;
			SD.ProjectService.SolutionOpened += (_, e) => Load(e.Solution);
			SD.ProjectService.SolutionClosed += (_, _) => Load(null);
			Load(SD.ProjectService.CurrentSolution);
		}

		public static PinnedDataTip Add(string fileName, int line, string expression)
		{
			EnsureLoaded();
			expression = expression?.Trim();
			if (string.IsNullOrEmpty(fileName) || line < 1 || string.IsNullOrEmpty(expression))
				throw new ArgumentException("A pinned data tip needs a file, a line and an expression.");
			var existing = All.FirstOrDefault(t => t.Line == line && t.Expression == expression && SameFile(t.FileName, fileName));
			if (existing != null)
				return existing;
			var tip = new PinnedDataTip(fileName, line, expression);
			All.Add(tip);
			OnChanged();
			return tip;
		}

		public static void Remove(PinnedDataTip tip)
		{
			if (All.Remove(tip))
				OnChanged();
		}

		public static void RemoveAll()
		{
			// Before the first stop the solution's pins may not be read yet; they would come back then.
			EnsureLoaded();
			if (All.Count == 0)
				return;
			All.Clear();
			OnChanged();
		}

		internal static bool SameFile(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

		static void OnChanged()
		{
			Save();
			Changed?.Invoke(null, EventArgs.Empty);
		}

		/// <summary>One preference entry: "line|file|expression", the file and the expression escaped.</summary>
		internal static string Format(PinnedDataTip tip) => tip.Line + "|" + Uri.EscapeDataString(tip.FileName) + "|" + Uri.EscapeDataString(tip.Expression);

		internal static PinnedDataTip Parse(string entry)
		{
			string[] parts = entry?.Split('|') ?? Array.Empty<string>();
			if (parts.Length != 3 || !int.TryParse(parts[0], out int line) || line < 1)
				return null;
			string file = Uri.UnescapeDataString(parts[1]);
			string expression = Uri.UnescapeDataString(parts[2]);
			return file.Length == 0 || expression.Length == 0 ? null : new PinnedDataTip(file, line, expression);
		}

		static void Load(ISolution solution)
		{
			All.Clear();
			if (solution != null) {
				foreach (string entry in solution.Preferences.GetList<string>(PreferencesKey)) {
					if (Parse(entry) is { } tip)
						All.Add(tip);
				}
			}
			Changed?.Invoke(null, EventArgs.Empty);
		}

		static void Save()
		{
			var solution = SD.ProjectService.CurrentSolution;
			solution?.Preferences.SetList(PreferencesKey, All.Select(Format).ToList());
		}
	}

	/// <summary>
	/// Shows the pinned data tips of the active editor's file at the end of their lines while debugging, as Visual Studio
	/// does: "expression = value", read again at each stop, faded while the program runs (the last value read), with a
	/// button that unpins it.
	/// </summary>
	static class PinnedDataTipView
	{
		static TextView view;
		static Canvas layer;
		static bool hooksInstalled;

		/// <summary>The tips shown now, with the text they show (for tests).</summary>
		internal static IEnumerable<(PinnedDataTip Tip, string Text, Button Unpin)> Shown
			=> layer?.Children.OfType<Border>().Where(b => b.Tag is PinnedDataTip).Select(b => ((PinnedDataTip)b.Tag, Text(b), UnpinButton(b)))
			   ?? Enumerable.Empty<(PinnedDataTip, string, Button)>();

		static string Text(Border border) => string.Concat(((StackPanel)border.Child).Children.OfType<TextBlock>().Select(t => t.Text));

		static Button UnpinButton(Border border) => ((StackPanel)border.Child).Children.OfType<Button>().First();

		/// <summary>Reads the values again (when the program is paused) and redraws the active editor's tips.</summary>
		public static void Update()
		{
			SD.MainThread.VerifyAccess();
			EnsureHooks();
			var active = SD.Workbench?.ActiveViewContent?.GetService<ITextEditor>() as AvalonEditTextEditorAdapter;
			var activeView = active?.TextEditor?.TextArea?.TextView;
			if (!ReferenceEquals(activeView, view) || SD.Debugger is not { IsDebugging: true })
				Detach();
			if (activeView == null || active.FileName == null || SD.Debugger is not { IsDebugging: true })
				return;
			var tips = PinnedDataTips.All.Where(t => PinnedDataTips.SameFile(t.FileName, active.FileName.ToString())).ToList();
			if (tips.Count == 0) {
				Detach();
				Debugger.AddIn.Service.InlineDebugInfo.Place();
				return;
			}
			if (view == null) {
				view = activeView;
				layer = new Canvas();
				view.InsertLayer(layer, KnownLayer.Caret, LayerInsertionPosition.Above);
				view.VisualLinesChanged += ViewVisualLinesChanged;
			}
			bool paused = SD.Debugger is { IsDebugging: true, IsProcessRunning: false };
			layer.Children.Clear();
			foreach (var tip in tips) {
				if (paused)
					Evaluate(tip);
				else
					tip.IsCurrent = false;
				layer.Children.Add(CreateVisual(tip));
			}
			Place();
			Debugger.AddIn.Service.InlineDebugInfo.Place();
		}

		static void Evaluate(PinnedDataTip tip)
		{
			try {
				var node = new ValueNode(null, tip.Expression, tip.Expression);
				tip.LastValue = node.Value;
				tip.IsCurrent = node.ErrorMessage == null && !node.EvaluationFailed;
			} catch (Exception ex) {
				tip.LastValue = ex.Message;
				tip.IsCurrent = false;
			}
		}

		static Border CreateVisual(PinnedDataTip tip)
		{
			var unpin = new Button {
				Content = "✕", Padding = new Thickness(3, 0, 3, 0), Margin = new Thickness(4, 0, 0, 0), Focusable = false,
				ToolTip = StringParser.Parse("${res:Debugger.Tooltip.Unpin}"), VerticalAlignment = VerticalAlignment.Center,
			};
			unpin.Click += (_, _) => PinnedDataTips.Remove(tip);
			var content = new StackPanel { Orientation = Orientation.Horizontal };
			content.Children.Add(new TextBlock { Text = tip.Expression, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
			content.Children.Add(new TextBlock { Text = " = " + (tip.LastValue ?? "?"), VerticalAlignment = VerticalAlignment.Center });
			content.Children.Add(unpin);
			var border = new Border {
				Tag = tip, Child = content, Padding = new Thickness(4, 0, 2, 0), CornerRadius = new CornerRadius(2),
				Background = SystemColors.InfoBrush, BorderBrush = SystemColors.ActiveBorderBrush, BorderThickness = new Thickness(1),
				Opacity = tip.IsCurrent ? 1 : 0.6,
			};
			System.Windows.Documents.TextElement.SetForeground(border, SystemColors.InfoTextBrush);
			return border;
		}

		static void ViewVisualLinesChanged(object sender, EventArgs e) => Place();

		/// <summary>Puts each tip after its line's end, the tips of one line under each other; hidden while their line is scrolled away.</summary>
		static void Place()
		{
			if (view == null || layer == null)
				return;
			var document = view.Document;
			foreach (var group in layer.Children.OfType<Border>().GroupBy(b => ((PinnedDataTip)b.Tag).Line)) {
				int line = group.Key;
				var visualLine = line <= document.LineCount ? view.GetVisualLine(line) : null;
				int index = 0;
				foreach (var border in group) {
					if (visualLine == null) {
						border.Visibility = Visibility.Hidden;
						continue;
					}
					var end = view.GetVisualPosition(new ICSharpCode.AvalonEdit.TextViewPosition(line, document.GetLineByNumber(line).Length + 1), VisualYPosition.LineTop) - view.ScrollOffset;
					Canvas.SetLeft(border, end.X + 24);
					Canvas.SetTop(border, end.Y + index++ * (visualLine.Height + 2));
					border.Visibility = Visibility.Visible;
				}
			}
		}

		/// <summary>The room the tips take after the end of the line, with the gap to what follows them; 0 when it has none.</summary>
		internal static double WidthAt(int line)
		{
			if (layer == null)
				return 0;
			var tips = layer.Children.OfType<Border>().Where(b => ((PinnedDataTip)b.Tag).Line == line).ToList();
			foreach (var tip in tips)
				tip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
			return tips.Count == 0 ? 0 : tips.Max(t => t.DesiredSize.Width) + 24;
		}

		static void EnsureHooks()
		{
			if (hooksInstalled)
				return;
			hooksInstalled = true;
			PinnedDataTips.EnsureLoaded();
			PinnedDataTips.Changed += (_, _) => SD.MainThread.InvokeAsyncAndForget(Update);
			WindowsDebugger.RefreshingPads += () => SD.MainThread.InvokeAsyncAndForget(Update);
			SD.Debugger.IsProcessRunningChanged += (_, _) => SD.MainThread.InvokeAsyncAndForget(Update);
			SD.Debugger.DebugStopped += (_, _) => SD.MainThread.InvokeAsyncAndForget(Update);
			if (SD.Workbench != null)
				SD.Workbench.ActiveViewContentChanged += (_, _) => SD.MainThread.InvokeAsyncAndForget(Update);
		}

		static void Detach()
		{
			if (view != null) {
				view.VisualLinesChanged -= ViewVisualLinesChanged;
				view.Layers.Remove(layer);
			}
			view = null;
			layer = null;
		}
	}
}
