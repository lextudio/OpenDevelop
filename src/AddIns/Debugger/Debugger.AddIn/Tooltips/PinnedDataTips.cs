// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using ICSharpCode.Core.Presentation;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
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

		/// <summary>The user's note shown under the tip; empty when there is none.</summary>
		public string Comment { get; internal set; } = string.Empty;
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

		/// <summary>Sets the note shown under <paramref name="tip"/>; an empty one takes it away.</summary>
		public static void SetComment(PinnedDataTip tip, string comment)
		{
			comment = comment?.Trim() ?? string.Empty;
			if (tip.Comment == comment)
				return;
			tip.Comment = comment;
			if (All.Contains(tip))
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

		/// <summary>
		/// One preference entry: "line|file|expression", then "|comment" when the tip has one; all but the line escaped. Entries
		/// written before comments existed have three parts and read as tips without one.
		/// </summary>
		public static string Format(PinnedDataTip tip)
			=> tip.Line + "|" + Uri.EscapeDataString(tip.FileName) + "|" + Uri.EscapeDataString(tip.Expression)
				+ (tip.Comment.Length == 0 ? string.Empty : "|" + Uri.EscapeDataString(tip.Comment));

		public static PinnedDataTip Parse(string entry)
		{
			string[] parts = entry?.Split('|') ?? Array.Empty<string>();
			if (parts.Length is not (3 or 4) || !int.TryParse(parts[0], out int line) || line < 1)
				return null;
			string file = Uri.UnescapeDataString(parts[1]);
			string expression = Uri.UnescapeDataString(parts[2]);
			if (file.Length == 0 || expression.Length == 0)
				return null;
			return new PinnedDataTip(file, line, expression) { Comment = parts.Length == 4 ? Uri.UnescapeDataString(parts[3]) : string.Empty };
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
	/// button that unpins it and one that edits the comment shown under it.
	/// </summary>
	static class PinnedDataTipView
	{
		static TextView view;
		static Canvas layer;
		static bool hooksInstalled;

		/// <summary>The tips shown now, with the text they show and the comment under it (for tests).</summary>
		internal static IEnumerable<(PinnedDataTip Tip, string Text, string Comment, Button Unpin, Button Edit)> Shown
			=> layer?.Children.OfType<Border>().Where(b => b.Tag is PinnedDataTip).Select(b => ((PinnedDataTip)b.Tag, Text(b), CommentText(b), Buttons(b)[1], Buttons(b)[0]))
			   ?? Enumerable.Empty<(PinnedDataTip, string, string, Button, Button)>();

		static StackPanel Header(Border border) => (StackPanel)((StackPanel)border.Child).Children[0];

		static string Text(Border border) => string.Concat(Header(border).Children.OfType<TextBlock>().Select(t => t.Text));

		static string CommentText(Border border) => ((StackPanel)border.Child).Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? string.Empty;

		/// <summary>The comment button, then the unpin button.</summary>
		static Button[] Buttons(Border border) => Header(border).Children.OfType<Button>().ToArray();

		/// <summary>The box the comment of the shown tip is typed into, once its comment button was pressed; null when none is open.</summary>
		internal static TextBox CommentBox(PinnedDataTip tip)
			=> layer?.Children.OfType<Border>().FirstOrDefault(b => b.Tag == tip) is { } border
				? ((StackPanel)border.Child).Children.OfType<TextBox>().FirstOrDefault() : null;

		/// <summary>What Enter in the comment box does: keeps the text as the tip's comment.</summary>
		internal static void CommitComment(PinnedDataTip tip, TextBox box) => PinnedDataTips.SetComment(tip, box.Text);

		static int update;
		static Task updating = Task.CompletedTask;

		/// <summary>Reads the values again (when the program is paused) and redraws the active editor's tips.</summary>
		public static void Update() => _ = global::ICSharpCode.SharpDevelop.Gui.Pads.PadRefresh.LogFailureAsync(updating = RedrawAsync(), "pinned data tips");

		/// <summary>Does what <see cref="Update"/> does and waits for the values.</summary>
		internal static Task UpdateAsync()
		{
			Update();
			return global::ICSharpCode.SharpDevelop.Gui.Pads.PadRefresh.LatestAsync(() => updating);
		}

		static async Task RedrawAsync()
		{
			int version = ++update;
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
			bool paused = SD.Debugger is { IsDebugging: true, IsProcessRunning: false };
			foreach (var tip in tips) {
				if (paused)
					await EvaluateAsync(tip).ConfigureAwait(true);
				else
					tip.IsCurrent = false;
				// Another stop, another editor or a changed tip: that update draws them.
				if (version != update)
					return;
			}
			if (view == null) {
				view = activeView;
				layer = new Canvas();
				view.InsertLayer(layer, KnownLayer.Caret, LayerInsertionPosition.Above);
				view.VisualLinesChanged += ViewVisualLinesChanged;
			}
			layer.Children.Clear();
			foreach (var tip in tips)
				layer.Children.Add(CreateVisual(tip));
			Place();
			Debugger.AddIn.Service.InlineDebugInfo.Place();
		}

		static async Task EvaluateAsync(PinnedDataTip tip)
		{
			var node = new ValueNode(null, tip.Expression, tip.Expression);
			bool read = await node.Evaluated.ConfigureAwait(true);
			if (read)
				tip.LastValue = node.Value;
			tip.IsCurrent = read && node.ErrorMessage == null && !node.EvaluationFailed;
		}

		static Border CreateVisual(PinnedDataTip tip)
		{
			var unpin = new Button {
				Content = "✕", Padding = new Thickness(3, 0, 3, 0), Margin = new Thickness(4, 0, 0, 0), Focusable = false,
				ToolTip = StringParser.Parse("${res:Debugger.Tooltip.Unpin}"), VerticalAlignment = VerticalAlignment.Center,
			};
			unpin.Click += (_, _) => PinnedDataTips.Remove(tip);
			var edit = new Button {
				Content = "✎", Padding = new Thickness(3, 0, 3, 0), Margin = new Thickness(4, 0, 0, 0), Focusable = false,
				ToolTip = StringParser.Parse("${res:Debugger.Tooltip.EditComment}"), VerticalAlignment = VerticalAlignment.Center,
			};
			var header = new StackPanel { Orientation = Orientation.Horizontal };
			header.Children.Add(new TextBlock { Text = tip.Expression, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
			header.Children.Add(new TextBlock { Text = " = " + (tip.LastValue ?? "?"), VerticalAlignment = VerticalAlignment.Center });
			header.Children.Add(edit);
			header.Children.Add(unpin);
			var content = new StackPanel();
			content.Children.Add(header);
			if (tip.Comment.Length > 0)
				content.Children.Add(new TextBlock { Text = tip.Comment, FontStyle = FontStyles.Italic, TextWrapping = TextWrapping.Wrap, MaxWidth = 400 });
			edit.Click += (_, _) => OpenCommentBox(tip, content);
			var border = new Border {
				Tag = tip, Child = content, Padding = new Thickness(4, 0, 2, 0), CornerRadius = new CornerRadius(2),
				Background = ThemeBrush.Get(SystemColors.InfoBrushKey), BorderBrush = ThemeBrush.Get(SystemColors.ActiveBorderBrushKey), BorderThickness = new Thickness(1),
				Opacity = tip.IsCurrent ? 1 : 0.6,
			};
			System.Windows.Documents.TextElement.SetForeground(border, ThemeBrush.Get(SystemColors.InfoTextBrushKey));
			return border;
		}

		/// <summary>Puts a box for the comment under the tip: Enter keeps what it holds, Escape leaves the comment as it was.</summary>
		static void OpenCommentBox(PinnedDataTip tip, StackPanel content)
		{
			if (content.Children.OfType<TextBox>().FirstOrDefault() is { } open) {
				open.Focus();
				return;
			}
			foreach (var shown in content.Children.OfType<TextBlock>().ToList())
				content.Children.Remove(shown);
			var box = new TextBox { Text = tip.Comment, MinWidth = 160, MaxWidth = 400, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };
			bool done = false;
			box.KeyDown += (_, e) => {
				if (e.Key == System.Windows.Input.Key.Enter) {
					done = true;
					e.Handled = true;
					CommitComment(tip, box);
					Update();
				} else if (e.Key == System.Windows.Input.Key.Escape) {
					done = true;
					e.Handled = true;
					Update();
				}
			};
			box.LostKeyboardFocus += (_, _) => {
				if (done)
					return;
				done = true;
				CommitComment(tip, box);
				SD.MainThread.InvokeAsyncAndForget(Update);
			};
			content.Children.Add(box);
			Place();
			box.Focus();
			box.SelectAll();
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
				double below = 0;
				foreach (var border in group) {
					if (visualLine == null) {
						border.Visibility = Visibility.Hidden;
						continue;
					}
					var end = view.GetVisualPosition(new ICSharpCode.AvalonEdit.TextViewPosition(line, document.GetLineByNumber(line).Length + 1), VisualYPosition.LineTop) - view.ScrollOffset;
					Canvas.SetLeft(border, end.X + 24);
					Canvas.SetTop(border, end.Y + below);
					border.Visibility = Visibility.Visible;
					// A tip with a comment is taller than a line: the next one goes under all of it.
					border.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
					below += Math.Max(visualLine.Height, border.DesiredSize.Height) + 2;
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
