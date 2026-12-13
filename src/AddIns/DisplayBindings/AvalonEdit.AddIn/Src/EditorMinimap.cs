using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Highlighting;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// A compact overview of a text editor's document and visible lines. The code editor template puts it between the
	/// text and the vertical scroll bar (<c>ZoomScrollViewer.RightContent</c>), as VS Code does; it is shown while
	/// <see cref="IsShownProperty"/> is set on the editor (Tools &gt; Options &gt; Text Editor &gt; General).
	/// </summary>
	public class EditorMinimap : FrameworkElement
	{
		/// <summary>Whether an editor shows its minimap; set on the <see cref="TextEditor"/>.</summary>
		public static readonly DependencyProperty IsShownProperty = DependencyProperty.RegisterAttached(
			"IsShown", typeof(bool), typeof(EditorMinimap), new FrameworkPropertyMetadata(false));

		public static bool GetIsShown(DependencyObject editor) { return (bool)editor.GetValue(IsShownProperty); }

		public static void SetIsShown(DependencyObject editor, bool value) { editor.SetValue(IsShownProperty, value); }

		/// <summary>Identifies the editor displayed by this minimap.</summary>
		public static readonly DependencyProperty EditorProperty = DependencyProperty.Register(
			nameof(Editor), typeof(TextEditor), typeof(EditorMinimap),
			new FrameworkPropertyMetadata(null, OnEditorChanged));

		/// <summary>Gets or sets the editor displayed by this minimap.</summary>
		public TextEditor Editor {
			get { return (TextEditor)GetValue(EditorProperty); }
			set { SetValue(EditorProperty, value); }
		}

		bool attached;
		const double RowHeight = 3;
		const double CharWidth = 2;
		readonly Dictionary<char, Geometry> glyphs = new Dictionary<char, Geometry>();
		GlyphTypeface glyphTypeface;
		FontFamily glyphFamily;
		int firstMapLine = 1;
		bool dragging;

		/// <summary>Creates a minimap.</summary>
		public EditorMinimap()
		{
			Width = 100;
			ClipToBounds = true;
			Loaded += (s, e) => Attach();
			Unloaded += (s, e) => Detach();
		}

		static void OnEditorChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
		{
			var minimap = (EditorMinimap)sender;
			minimap.Detach((TextEditor)e.OldValue);
			if (minimap.IsLoaded)
				minimap.Attach();
			minimap.InvalidateVisual();
		}

		void Attach()
		{
			if (attached || Editor == null)
				return;
			attached = true;
			Editor.TextChanged += Changed;
			Editor.DocumentChanged += Changed;
			Editor.TextArea.TextView.ScrollOffsetChanged += Changed;
			Editor.TextArea.TextView.VisualLinesChanged += Changed;
			InvalidateVisual();
		}

		void Detach() { Detach(Editor); }

		void Detach(TextEditor editor)
		{
			if (!attached || editor == null)
				return;
			attached = false;
			editor.TextChanged -= Changed;
			editor.DocumentChanged -= Changed;
			editor.TextArea.TextView.ScrollOffsetChanged -= Changed;
			editor.TextArea.TextView.VisualLinesChanged -= Changed;
		}

		void Changed(object sender, EventArgs e) { InvalidateVisual(); }

		/// <inheritdoc/>
		protected override void OnRender(DrawingContext drawingContext)
		{
			base.OnRender(drawingContext);
			var document = Editor?.Document;
			if (document == null || ActualHeight <= 0 || ActualWidth <= 0)
				return;
			drawingContext.DrawRectangle(Editor.Background ?? Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
			int count = document.LineCount;
			int rows = Math.Max(1, (int)(ActualHeight / RowHeight));
			var view = Editor.TextArea.TextView;
			int firstVisible = view.VisualLinesValid && view.VisualLines.Count > 0 ? view.VisualLines.First().FirstDocumentLine.LineNumber : 1;
			int lastVisible = view.VisualLinesValid && view.VisualLines.Count > 0 ? view.VisualLines.Last().LastDocumentLine.LineNumber : firstVisible;
			if (!dragging)
				firstMapLine = Math.Max(1, Math.Min(Math.Max(1, count - rows + 1), firstVisible - rows / 2));
			if (glyphFamily != Editor.FontFamily) {
				glyphFamily = Editor.FontFamily;
				glyphs.Clear();
				new Typeface(glyphFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out glyphTypeface);
			}
			if (glyphTypeface != null) {
				var colorizer = view.LineTransformers.OfType<IMinimapColorizer>().FirstOrDefault();
				var highlighter = colorizer == null ? view.Services.GetService(typeof(IHighlighter)) as IHighlighter : null;
				for (int row = 0; row < rows && firstMapLine + row <= count; row++) {
					var line = document.GetLineByNumber(firstMapLine + row);
					string text = document.GetText(line.Offset, Math.Min(line.Length, 200));
					var spans = colorizer?.GetMinimapColors(firstMapLine + row)?.ToArray()
						?? highlighter?.HighlightLine(firstMapLine + row).Sections
							.Select(section => new MinimapColorSpan(section.Offset - line.Offset, section.Length, section.Color.Foreground?.GetBrush(null)))
							.ToArray() ?? Array.Empty<MinimapColorSpan>();
					double x = 2;
					for (int column = 0; column < text.Length; column++) {
						char ch = text[column];
						if (x >= ActualWidth - CharWidth) break;
						if (ch == '\t') { x += CharWidth * Math.Max(1, Editor.Options.IndentationSize); continue; }
						if (!char.IsWhiteSpace(ch)) {
							if (!glyphs.TryGetValue(ch, out var glyph)) {
								glyph = glyphTypeface.CharacterToGlyphMap.TryGetValue(ch, out var index)
									? glyphTypeface.GetGlyphOutline(index, 3.2, 3.2) : Geometry.Empty;
								glyphs[ch] = glyph;
							}
							drawingContext.PushTransform(new TranslateTransform(x, row * RowHeight + 2.5));
							var foreground = spans.LastOrDefault(span => column >= span.Start && column < span.Start + span.Length && span.Foreground != null)?.Foreground;
							drawingContext.DrawGeometry(foreground ?? Editor.Foreground ?? Brushes.Gray, null, glyph);
							drawingContext.Pop();
						}
						x += CharWidth;
					}
				}
			}
			double top = Math.Max(0, (firstVisible - firstMapLine) * RowHeight);
			double bottom = Math.Min(ActualHeight, (lastVisible - firstMapLine + 1) * RowHeight);
			if (bottom > top) {
				var brush = new SolidColorBrush(Colors.Gray) { Opacity = 0.3 };
				drawingContext.DrawRectangle(brush, null, new Rect(0, top, ActualWidth, bottom - top));
			}
		}

		/// <inheritdoc/>
		protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
		{
			base.OnMouseLeftButtonDown(e);
			if (Editor?.Document == null) return;
			dragging = CaptureMouse();
			JumpTo(e.GetPosition(this).Y);
			e.Handled = true;
		}

		/// <inheritdoc/>
		protected override void OnMouseMove(MouseEventArgs e)
		{
			base.OnMouseMove(e);
			if (dragging && e.LeftButton == MouseButtonState.Pressed) {
				JumpTo(e.GetPosition(this).Y);
				e.Handled = true;
			}
		}

		/// <inheritdoc/>
		protected override void OnMouseWheel(MouseWheelEventArgs e)
		{
			base.OnMouseWheel(e);
			if (Editor == null) return;
			Editor.ScrollToVerticalOffset(Math.Max(0, Editor.VerticalOffset - e.Delta));
			e.Handled = true;
		}

		/// <inheritdoc/>
		protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
		{
			base.OnMouseLeftButtonUp(e);
			if (!dragging) return;
			dragging = false;
			ReleaseMouseCapture();
			InvalidateVisual();
			e.Handled = true;
		}

		/// <inheritdoc/>
		protected override void OnLostMouseCapture(MouseEventArgs e)
		{
			base.OnLostMouseCapture(e);
			dragging = false;
			InvalidateVisual();
		}

		void JumpTo(double y)
		{
			var document = Editor?.Document;
			if (document == null || ActualHeight <= 0) return;
			int line = Math.Min(document.LineCount, Math.Max(1, firstMapLine + (int)(y / RowHeight)));
			// Use the height tree's estimated position. ScrollToLine constructs the target
			// visual line synchronously inside the mouse event, which can fail in native text
			// formatting before the view has had a chance to lay that line out.
			double top = Editor.TextArea.TextView.GetVisualTopByDocumentLine(line);
			Editor.ScrollToVerticalOffset(Math.Max(0, top - Editor.ViewportHeight / 2));
		}
	}
}
