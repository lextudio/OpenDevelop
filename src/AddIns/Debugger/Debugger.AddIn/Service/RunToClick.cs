// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

using Debugger.AddIn.Breakpoints;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;

namespace Debugger.AddIn.Service
{
	/// <summary>
	/// Run to Click, as in Visual Studio: while the program is paused, the line under the mouse in the editor shows a green
	/// arrow at its start; clicking it runs the program to that line, as Run to Cursor does for the caret line.
	/// </summary>
	static class RunToClick
	{
		static TextView view;
		static ITextEditor editor;
		static Canvas layer;
		static Button glyph;
		static int line;
		static bool hooksInstalled;

		/// <summary>The line the arrow is shown on, or 0.</summary>
		internal static int GlyphLine => glyph != null && glyph.Visibility == Visibility.Visible ? line : 0;

		/// <summary>The editor the arrow is shown in.</summary>
		internal static ITextEditor Editor => editor;

		/// <summary>Follows the active editor while the program is paused; called at each stop.</summary>
		public static void Update()
		{
			SD.MainThread.VerifyAccess();
			EnsureHooks();
			Hide();
			var active = SD.Workbench?.ActiveViewContent?.GetService<ITextEditor>() as AvalonEditTextEditorAdapter;
			var activeView = active?.TextEditor?.TextArea?.TextView;
			if (!IsPaused || activeView == null) {
				Detach();
				return;
			}
			if (ReferenceEquals(view, activeView)) {
				editor = active;
				return;
			}
			Detach();
			view = activeView;
			editor = active;
			glyph = CreateGlyph();
			layer = new Canvas { Children = { glyph } };
			view.InsertLayer(layer, KnownLayer.Caret, LayerInsertionPosition.Above);
			view.MouseMove += ViewMouseMove;
			view.MouseLeave += ViewMouseLeave;
			view.ScrollOffsetChanged += ViewScrollOffsetChanged;
		}

		static bool IsPaused => SD.Debugger is { IsDebugging: true, IsProcessRunning: false };

		static void EnsureHooks()
		{
			if (hooksInstalled)
				return;
			hooksInstalled = true;
			if (SD.Workbench != null)
				SD.Workbench.ActiveViewContentChanged += (_, _) => SD.MainThread.InvokeAsyncAndForget(Update);
			SD.Debugger.IsProcessRunningChanged += (_, _) => SD.MainThread.InvokeAsyncAndForget(Update);
			SD.Debugger.DebugStopped += (_, _) => SD.MainThread.InvokeAsyncAndForget(Detach);
		}

		static Button CreateGlyph()
		{
			// A green disc with a white arrow, drawn so it reads the same on light and dark themes.
			var picture = new Grid { Width = 14, Height = 14 };
			picture.Children.Add(new Ellipse { Fill = new SolidColorBrush(Color.FromRgb(0x38, 0x8A, 0x34)) });
			picture.Children.Add(new Path {
				Data = Geometry.Parse("M 4,3.5 L 10.5,7 L 4,10.5 Z"), Fill = Brushes.White,
			});
			var button = new Button {
				Content = picture, Padding = new Thickness(0), BorderThickness = new Thickness(0), Background = Brushes.Transparent,
				Cursor = Cursors.Hand, Focusable = false, Visibility = Visibility.Collapsed,
				ToolTip = StringParser.Parse("${res:MainWindow.Windows.Debug.RunToClick}"),
			};
			button.Template = Template();
			button.Click += (_, _) => Run();
			return button;
		}

		static ControlTemplate Template()
		{
			var template = new ControlTemplate(typeof(Button));
			var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
			var border = new FrameworkElementFactory(typeof(Border));
			border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
			border.AppendChild(presenter);
			template.VisualTree = border;
			return template;
		}

		static void ViewMouseMove(object sender, MouseEventArgs e)
		{
			if (glyph.IsMouseOver)
				return;
			var position = view.GetPositionFloor(e.GetPosition(view) + view.ScrollOffset);
			if (position == null || !ShowAt(position.Value.Line))
				Hide();
		}

		static void ViewMouseLeave(object sender, MouseEventArgs e)
		{
			if (!glyph.IsMouseOver)
				Hide();
		}

		static void ViewScrollOffsetChanged(object sender, EventArgs e) => Hide();

		/// <summary>Shows the arrow at the start of the line; false when the program cannot be run to it.</summary>
		internal static bool ShowAt(int lineNumber)
		{
			if (view == null || editor == null || !IsPaused)
				return false;
			var document = editor.Document;
			if (lineNumber < 1 || lineNumber > document.LineCount)
				return false;
			// Not the line the program is on, and only where a breakpoint could stop it.
			var debugger = SD.Debugger as ICSharpCode.SharpDevelop.Services.WindowsDebugger;
			if (debugger != null && debugger.CurrentLine == lineNumber
			    && string.Equals(debugger.CurrentFile, editor.FileName?.ToString(), StringComparison.OrdinalIgnoreCase))
				return false;
			var documentLine = document.GetLineByNumber(lineNumber);
			string text = document.GetText(documentLine);
			if (!BreakpointStatementLocator.CanHoldBreakpoint(editor.FileName?.ToString(), text))
				return false;
			view.EnsureVisualLines();
			var visualLine = view.GetVisualLine(lineNumber);
			if (visualLine == null)
				return false;

			int indent = text.Length - text.TrimStart().Length;
			var start = view.GetVisualPosition(new ICSharpCode.AvalonEdit.TextViewPosition(lineNumber, indent + 1), VisualYPosition.LineTop) - view.ScrollOffset;
			double lineHeight = visualLine.Height;
			Canvas.SetLeft(glyph, Math.Max(0, start.X - 16));
			Canvas.SetTop(glyph, start.Y + Math.Max(0, (lineHeight - 14) / 2));
			line = lineNumber;
			glyph.Visibility = Visibility.Visible;
			return true;
		}

		/// <summary>
		/// What the mouse over <paramref name="lineNumber"/> does, for tests: the mouse can only be over a line on screen, so the
		/// editor first scrolls it there, as the user would (on a small screen it may be below the editor's bottom edge).
		/// Gives why no arrow is shown, or null when it is.
		/// </summary>
		internal static string Hover(int lineNumber)
		{
			if (!IsPaused)
				return "the program is not paused";
			if (view == null || editor == null)
				return "no editor follows the stop";
			if (editor is AvalonEditTextEditorAdapter adapter && lineNumber >= 1 && lineNumber <= editor.Document.LineCount) {
				adapter.TextEditor.ScrollToLine(lineNumber);
				// The scroll takes effect at the next layout pass, which also hides the arrow (ScrollOffsetChanged): run it first.
				adapter.TextEditor.UpdateLayout();
			}
			if (ShowAt(lineNumber))
				return null;
			return view.GetVisualLine(lineNumber) == null ? "the line is not on screen" : "the program cannot be run to that line";
		}

		/// <summary>Presses the arrow, as a click on it does.</summary>
		internal static void Press() => glyph?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

		/// <summary>Runs the program to the arrow's line.</summary>
		static void Run()
		{
			if (GlyphLine == 0 || editor == null)
				return;
			var target = editor;
			int targetLine = line;
			Hide();
			RunToCursorCommand.RunTo(target, targetLine);
		}

		static void Hide()
		{
			if (glyph != null)
				glyph.Visibility = Visibility.Collapsed;
		}

		static void Detach()
		{
			if (view != null) {
				view.MouseMove -= ViewMouseMove;
				view.MouseLeave -= ViewMouseLeave;
				view.ScrollOffsetChanged -= ViewScrollOffsetChanged;
				view.Layers.Remove(layer);
			}
			view = null;
			editor = null;
			layer = null;
			glyph = null;
		}
	}
}
