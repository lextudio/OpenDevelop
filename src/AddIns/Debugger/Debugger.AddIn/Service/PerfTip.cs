// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using ICSharpCode.Core.Presentation;
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Services;
using ICSharpCode.SharpDevelop.Editor;

namespace Debugger.AddIn.Service
{
	/// <summary>
	/// The PerfTip, as in Visual Studio: after a step or a run to a breakpoint, the time the program ran is shown in grey at
	/// the end of the line it stopped on ("≤ 12ms elapsed"). It goes when the program runs on or debugging ends.
	/// </summary>
	static class PerfTip
	{
		static TextView view;
		static Canvas layer;
		static TextBlock label;
		static string fileName;
		static int line;
		static int generation;
		static bool hooksInstalled;

		/// <summary>The text shown, or null.</summary>
		internal static string Text => label != null && label.Visibility == Visibility.Visible ? label.Text : null;

		/// <summary>The line it is shown at, or 0.</summary>
		internal static int Line => Text != null ? line : 0;

		/// <summary>The text for <paramref name="elapsed"/>: whole milliseconds rounded up, as the time includes the debugger's own.</summary>
		internal static string Format(TimeSpan elapsed)
		{
			long milliseconds = Math.Max(1, (long)Math.Ceiling(elapsed.TotalMilliseconds));
			return StringParser.Parse("${res:MainWindow.Windows.Debug.PerfTip}",
				new StringTagPair("Milliseconds", milliseconds.ToString("N0", CultureInfo.CurrentUICulture)));
		}

		/// <summary>Shows the time at the end of <paramref name="lineNumber"/> of <paramref name="file"/>, once the editor shows that line.</summary>
		public static void Show(string file, int lineNumber, TimeSpan elapsed)
		{
			SD.MainThread.VerifyAccess();
			EnsureHooks();
			Close();
			if (!DebuggingOptions.Instance.ShowPerfTips || string.IsNullOrEmpty(file) || lineNumber < 1)
				return;
			fileName = file;
			line = lineNumber;
			int shown = generation;
			string text = Format(elapsed);
			Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
				// Closed, or shown again, before the editor got here; or the program ran on.
				if (shown != generation || SD.Debugger is not { IsDebugging: true, IsProcessRunning: false })
					return;
				var editor = SD.Workbench?.ActiveViewContent?.GetService<ITextEditor>() as AvalonEditTextEditorAdapter;
				var activeView = editor?.TextEditor?.TextArea?.TextView;
				if (activeView == null || !string.Equals(editor.FileName?.ToString(), file, StringComparison.OrdinalIgnoreCase))
					return;
				view = activeView;
				label = new TextBlock {
					// The editor's font, inherited through the layer.
					Text = text, Foreground = ThemeBrush.Get(SystemColors.GrayTextBrushKey), IsHitTestVisible = false,
				};
				layer = new Canvas { IsHitTestVisible = false, Children = { label } };
				view.InsertLayer(layer, KnownLayer.Caret, LayerInsertionPosition.Above);
				view.VisualLinesChanged += ViewVisualLinesChanged;
				Place();
			}));
		}

		static void EnsureHooks()
		{
			if (hooksInstalled)
				return;
			hooksInstalled = true;
			SD.Debugger.IsProcessRunningChanged += (_, _) => {
				if (SD.Debugger.IsProcessRunning)
					SD.MainThread.InvokeAsyncAndForget(Close);
			};
			SD.Debugger.DebugStopped += (_, _) => SD.MainThread.InvokeAsyncAndForget(Close);
			if (SD.Workbench != null)
				SD.Workbench.ActiveViewContentChanged += (_, _) => SD.MainThread.InvokeAsyncAndForget(CloseUnlessShowing);
		}

		/// <summary>
		/// Another editor came to the front: close, unless it is the one the tip is for. Stopping in another file brings that
		/// file to the front just before the tip is shown, and this runs after <see cref="Show"/>.
		/// </summary>
		static void CloseUnlessShowing()
		{
			var editor = SD.Workbench?.ActiveViewContent?.GetService<ITextEditor>();
			if (fileName == null || !string.Equals(editor?.FileName?.ToString(), fileName, StringComparison.OrdinalIgnoreCase))
				Close();
		}

		static void ViewVisualLinesChanged(object sender, EventArgs e) => Place();

		/// <summary>Puts the text after the line's end, or hides it while the line is scrolled away.</summary>
		static void Place()
		{
			if (view == null || label == null)
				return;
			var document = view.Document;
			var visualLine = line <= document.LineCount ? view.GetVisualLine(line) : null;
			if (visualLine == null) {
				label.Visibility = Visibility.Hidden;
				return;
			}
			var end = view.GetVisualPosition(new ICSharpCode.AvalonEdit.TextViewPosition(line, document.GetLineByNumber(line).Length + 1), VisualYPosition.LineTop) - view.ScrollOffset;
			Canvas.SetLeft(label, end.X + 24);
			Canvas.SetTop(label, end.Y);
			label.Visibility = Visibility.Visible;
			InlineDebugInfo.Place();
		}

		/// <summary>The room the tip takes after the end of the line, with the gap to what follows it; 0 on another line.</summary>
		internal static double WidthAt(int lineNumber)
		{
			if (label == null || line != lineNumber)
				return 0;
			label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
			return label.DesiredSize.Width + 24;
		}

		public static void Close()
		{
			generation++;
			if (view != null) {
				view.VisualLinesChanged -= ViewVisualLinesChanged;
				view.Layers.Remove(layer);
			}
			view = null;
			layer = null;
			label = null;
			fileName = null;
			line = 0;
		}
	}
}
