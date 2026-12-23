// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

using Debugger.AddIn.Service.Dap;
using Debugger.AddIn.TreeModel;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Services;
using OpenDevelop.Extensibility;

namespace Debugger.AddIn.Service
{
	/// <summary>
	/// What the editor shows in the method of the selected frame while the program is stopped: after each line the values of the
	/// variables it uses, each in a bubble, and faded the lines this call will not run any more. Reading them runs none of the program's code beyond
	/// what the Locals window runs to print a value.
	/// </summary>
	static class InlineDebugInfo
	{
		const int MaxValueLength = 80;
		/// <summary>Fields and properties are evaluated one by one.</summary>
		const int MaxMembers = 40;

		sealed class LineValues
		{
			public TextAnchor Anchor;
			public List<InlineBubble> Bubbles;
		}

		static readonly List<LineValues> values = new List<LineValues>();
		static readonly List<ITextMarker> faded = new List<ITextMarker>();
		/// <summary>Between two bubbles.</summary>
		internal const double Gap = 6;
		static TextView view;
		static Canvas layer;
		static int generation;
		static bool hooksInstalled;

		/// <summary>The values shown, for tests: line, text and whether one of them changed since the last stop.</summary>
		internal static IEnumerable<(int Line, string Text, bool HasChanged)> Values
			=> values.Where(v => !v.Anchor.IsDeleted).Select(v => (v.Anchor.Line, string.Join(", ", v.Bubbles.Select(b => b.Text)), v.Bubbles.Any(b => b.Kind == InlineBubbleKind.Changed)));

		/// <summary>The bubbles shown, for tests.</summary>
		internal static IEnumerable<(int Line, InlineBubble Bubble)> Bubbles
			=> values.Where(v => !v.Anchor.IsDeleted).SelectMany(v => v.Bubbles.Select(b => (v.Anchor.Line, b)));

		/// <summary>The lines shown faded, for tests.</summary>
		internal static IEnumerable<int> FadedLines
			=> view == null ? Enumerable.Empty<int>() : faded.Where(m => !m.IsDeleted).SelectMany(m => {
				int first = view.Document.GetLineByOffset(m.StartOffset).LineNumber;
				return Enumerable.Range(first, view.Document.GetLineByOffset(m.EndOffset).LineNumber - first + 1);
			});

		/// <summary>Follows the stops and the selected frame from now on.</summary>
		public static void EnsureHooks()
		{
			SD.MainThread.VerifyAccess();
			if (hooksInstalled)
				return;
			hooksInstalled = true;
			WindowsDebugger.RefreshingPads += Update;
			SD.Debugger.IsProcessRunningChanged += (_, _) => {
				if (SD.Debugger.IsProcessRunning)
					SD.MainThread.InvokeAsyncAndForget(Clear);
			};
			SD.Debugger.DebugStopped += (_, _) => SD.MainThread.InvokeAsyncAndForget(() => {
				Clear();
				ValueHistory.Current.Clear();
			});
			if (SD.Workbench != null)
				SD.Workbench.ActiveViewContentChanged += (_, _) => SD.MainThread.InvokeAsyncAndForget(UpdateForOtherEditor);
		}

		/// <summary>Nothing to do while the editor shown is the one in front: a click in a tool window comes here too.</summary>
		static void UpdateForOtherEditor()
		{
			var editor = SD.Workbench?.ActiveViewContent?.GetService<ITextEditor>() as AvalonEditTextEditorAdapter;
			if (view == null || !ReferenceEquals(editor?.TextEditor?.TextArea?.TextView, view))
				Update();
		}

		// After the editor has come to the front and moved to the line.
		static void Update()
		{
			int asked = ++generation;
			Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => UpdateAsync(asked).FireAndForget()));
		}

		static async Task UpdateAsync(int asked)
		{
			var session = WindowsDebugger.CurrentSession;
			var frame = WindowsDebugger.CurrentStackFrame;
			bool showValues = DebuggingOptions.Instance.ShowInlineValues;
			bool fade = DebuggingOptions.Instance.FadeCodeThatWillNotRun;
			bool IsCurrent() => asked == generation && session is { IsPaused: true } && ReferenceEquals(session, WindowsDebugger.CurrentSession);
			if (asked != generation)
				return;
			var editor = SD.Workbench?.ActiveViewContent?.GetService<ITextEditor>() as AvalonEditTextEditorAdapter;
			var target = editor?.TextEditor?.TextArea?.TextView;
			if (!IsCurrent() || frame == null || frame.Line <= 0 || !WindowsDebugger.HasSourceFile(frame) || !showValues && !fade || target?.Document == null
				|| !string.Equals(editor.FileName?.ToString(), frame.FilePath, StringComparison.OrdinalIgnoreCase)) {
				Clear();
				return;
			}
			var document = target.Document;
			var version = document.Version;
			string text = document.Text;
			// Without those the SDK adds during the build, such as NET11_0_OR_GREATER.
			var symbols = (SD.ProjectService.FindProjectContainingFile(editor.FileName) as ICSharpCode.SharpDevelop.Project.MSBuildBasedProject)
				?.GetEvaluatedProperty("DefineConstants")?.Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
			var (names, unreachable) = await Task.Run(() => {
				var method = StoppedMethod.Find(frame.FilePath, text, frame.Line, frame.Column, symbols);
				return (showValues && method != null ? method.GetNames() : Array.Empty<NameOnLine>(), fade && method != null ? method.GetUnreachableLines() : Array.Empty<int>());
			}).ConfigureAwait(true);
			if (!IsCurrent())
				return;
			var (locals, members) = await ReadAsync(session, frame, showValues, names).ConfigureAwait(true);
			// Edited meanwhile, or another editor shows the file now: the lines are not these any more.
			if (!IsCurrent())
				return;
			Clear();
			if (!ReferenceEquals(target.Document, document) || document.Version.CompareAge(version) != 0)
				return;
			// All of them, also one no line shows yet: at the next stop it can be told from what it was. The keys are the Locals window's.
			var changedLocals = locals.Where(v => ValueHistory.IsChangedHere(v.Key, v.Value)).Select(v => v.Key).ToHashSet(locals.Comparer);
			var changedMembers = members.Where(v => ValueHistory.IsChangedHere("this/" + v.Key, v.Value)).Select(v => v.Key).ToHashSet(members.Comparer);
			Show(target, editor, editor.TextEditor, names.Where(n => !string.IsNullOrEmpty((n.IsMember ? members : locals).GetValueOrDefault(n.Name)))
				.Select(n => (n.Line, n.Name + " = " + Shorten((n.IsMember ? members : locals)[n.Name]), (n.IsMember ? changedMembers : changedLocals).Contains(n.Name))), unreachable);
		}

		/// <summary>The values of the frame's locals and of the fields and properties among the names. What the debugger cannot read is left out.</summary>
		static async Task<(Dictionary<string, string> Locals, Dictionary<string, string> Members)> ReadAsync(DapSession session, DapStackFrameInfo frame, bool showValues, IReadOnlyList<NameOnLine> names)
		{
			bool isVisualBasic = frame.FilePath.EndsWith(".vb", StringComparison.OrdinalIgnoreCase);
			var comparer = isVisualBasic ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
			var locals = new Dictionary<string, string>(comparer);
			var members = new Dictionary<string, string>(comparer);
			if (!showValues)
				return (locals, members);
			try {
				foreach (var scope in await session.GetScopesAsync(frame.Id).ConfigureAwait(true)) {
					if (scope.Expensive || scope.IsReturnValue)
						continue;
					foreach (var variable in await session.GetVariablesAsync(scope.VariablesReference).ConfigureAwait(true))
						locals[variable.Name] = variable.Value;
				}
				foreach (string name in names.Where(n => n.IsMember).Select(n => n.Name).Distinct(comparer).Take(MaxMembers)) {
					// A local of the same name hides it; a static one has no object to go through.
					var result = await session.EvaluateAsync(locals.ContainsKey(name) ? (isVisualBasic ? "Me." : "this.") + name : name, frame.Id, "watch").ConfigureAwait(true);
					if (!result.Failed)
						members[name] = result.Value;
				}
			} catch (Exception ex) {
				// The program ran on or ended while it was read; what came before that is dropped with the stop.
				AddInLog.Log.Info("Inline values: " + ex.Message);
			}
			return (locals, members);
		}

		static void Show(TextView target, ITextEditor editor, ICSharpCode.AvalonEdit.TextEditor control, IEnumerable<(int Line, string Text, bool HasChanged)> texts, IReadOnlyList<int> unreachable)
		{
			view = target;
			var document = view.Document;
			foreach (var line in texts.GroupBy(t => t.Line)) {
				values.Add(new LineValues {
					Anchor = document.CreateAnchor(document.GetLineByNumber(line.Key).Offset),
					Bubbles = line.Select(v => new InlineBubble(control, v.HasChanged ? InlineBubbleKind.Changed : InlineBubbleKind.Value, v.Text)).ToList(),
				});
			}
			if (values.Count > 0) {
				layer = new Canvas { IsHitTestVisible = false };
				foreach (var bubble in values.SelectMany(v => v.Bubbles))
					layer.Children.Add(bubble);
				view.InsertLayer(layer, KnownLayer.Caret, LayerInsertionPosition.Above);
				view.VisualLinesChanged += ViewVisualLinesChanged;
				Place();
			}
			if (editor.GetService(typeof(ITextMarkerService)) is not ITextMarkerService markerService)
				return;
			for (int i = 0; i < unreachable.Count; i++) {
				int first = unreachable[i];
				while (i + 1 < unreachable.Count && unreachable[i + 1] == unreachable[i] + 1)
					i++;
				int start = document.GetLineByNumber(first).Offset, end = document.GetLineByNumber(unreachable[i]).EndOffset;
				var marker = markerService.Create(start, end - start);
				// As unused code is drawn.
				marker.ForegroundColor = Colors.Gray;
				faded.Add(marker);
			}
		}

		static string Shorten(string value)
		{
			value = value.ReplaceLineEndings(" ");
			return value.Length <= MaxValueLength ? value : value.Substring(0, MaxValueLength) + "…";
		}

		static void ViewVisualLinesChanged(object sender, EventArgs e) => Place();

		/// <summary>Puts the values after their lines' ends, and after a PerfTip and pinned data tips there; hidden while the line is scrolled away.</summary>
		internal static void Place()
		{
			if (view == null || layer == null)
				return;
			var document = view.Document;
			foreach (var item in values) {
				var visualLine = item.Anchor.IsDeleted ? null : view.GetVisualLine(item.Anchor.Line);
				// In a collapsed folding several lines are one, without room after each.
				if (visualLine == null || visualLine.FirstDocumentLine != visualLine.LastDocumentLine) {
					foreach (var bubble in item.Bubbles)
						bubble.Visibility = Visibility.Hidden;
					continue;
				}
				int line = item.Anchor.Line;
				var end = view.GetVisualPosition(new ICSharpCode.AvalonEdit.TextViewPosition(line, document.GetLineByNumber(line).Length + 1), VisualYPosition.LineTop) - view.ScrollOffset;
				double left = end.X + 24 + Math.Max(PerfTip.WidthAt(line), Debugger.AddIn.Tooltips.PinnedDataTipView.WidthAt(line));
				foreach (var bubble in item.Bubbles) {
					double width = view.ActualWidth - left - 4;
					bubble.Visibility = width >= 40 ? Visibility.Visible : Visibility.Hidden;
					left += bubble.Place(view, new Point(left, end.Y), width) + Gap;
				}
			}
		}

		static void Clear()
		{
			generation++;
			if (view != null) {
				view.VisualLinesChanged -= ViewVisualLinesChanged;
				if (layer != null)
					view.Layers.Remove(layer);
			}
			foreach (var marker in faded)
				marker.Delete();
			faded.Clear();
			values.Clear();
			layer = null;
			view = null;
		}
	}
}
