using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.SharpDevelop.Editor.Bookmarks;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// Shows the bookmarks that mark a position within a line (<see cref="IInlineGlyphBookmark"/>) as a glyph in the
	/// text, in front of that position. One per text view, like the <see cref="IconBarMargin"/> that shows the
	/// line's bookmarks.
	/// </summary>
	sealed class InlineBookmarkGlyphGenerator : VisualLineElementGenerator, IDisposable
	{
		readonly IBookmarkMargin manager;
		readonly TextView textView;
		string shown = string.Empty;

		public InlineBookmarkGlyphGenerator(IBookmarkMargin manager, TextView textView)
		{
			this.manager = manager;
			this.textView = textView;
			manager.RedrawRequested += OnRedrawRequested;
		}

		bool disposed, redrawCheckQueued;

		public void Dispose()
		{
			disposed = true;
			manager.RedrawRequested -= OnRedrawRequested;
		}

		IEnumerable<IInlineGlyphBookmark> Glyphs {
			get { return manager.Bookmarks.OfType<IInlineGlyphBookmark>().Where(b => b.ShowsInlineGlyph); }
		}

		void OnRedrawRequested(object sender, EventArgs e)
		{
			// The margin asks once for every bookmark that is added or removed, and the check below reads them all:
			// done per request, the entity bookmarks of a 10 MB file took 69% of the CPU of opening it. One check
			// answers every request made before it runs.
			if (redrawCheckQueued)
				return;
			redrawCheckQueued = true;
			textView.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(CheckGlyphs));
		}

		void CheckGlyphs()
		{
			redrawCheckQueued = false;
			if (disposed)
				return;
			// The margin also asks after every parse; the text is laid out again only when a glyph changed
			var builder = new StringBuilder();
			foreach (var glyph in Glyphs) {
				builder.Append(glyph.LineNumber).Append(':').Append(glyph.ColumnNumber).Append(':').Append(glyph.InlineGlyphKey).Append('\n');
			}
			string now = builder.ToString();
			if (now != shown) {
				shown = now;
				textView.Redraw();
			}
		}

		int OffsetOf(IInlineGlyphBookmark glyph)
		{
			TextDocument document = CurrentContext.Document;
			if (glyph.LineNumber < 1 || glyph.LineNumber > document.LineCount)
				return -1;
			DocumentLine line = document.GetLineByNumber(glyph.LineNumber);
			return Math.Min(line.EndOffset, line.Offset + Math.Max(0, glyph.ColumnNumber - 1));
		}

		public override int GetFirstInterestedOffset(int startOffset)
		{
			int firstLine = CurrentContext.VisualLine.FirstDocumentLine.LineNumber;
			int lastLine = CurrentContext.VisualLine.LastDocumentLine.LineNumber;
			int endOffset = CurrentContext.VisualLine.LastDocumentLine.EndOffset;
			int first = -1;
			foreach (var glyph in manager.Bookmarks.OfType<IInlineGlyphBookmark>()) {
				// Asked for every line of the view: look at the line before asking the bookmark anything else
				if (glyph.LineNumber < firstLine || glyph.LineNumber > lastLine || !glyph.ShowsInlineGlyph)
					continue;
				int offset = OffsetOf(glyph);
				if (offset >= startOffset && offset <= endOffset && (first < 0 || offset < first))
					first = offset;
			}
			return first;
		}

		public override VisualLineElement ConstructElement(int offset)
		{
			foreach (var glyph in Glyphs) {
				if (OffsetOf(glyph) == offset) {
					var element = glyph.CreateInlineGlyph();
					return element != null ? new InlineObjectElement(0, FitToLine(element)) : null;
				}
			}
			return null;
		}

		/// <summary>
		/// The text view arranges an embedded element at the top of its text line, at the element's own size, whatever
		/// baseline it asks for: a glyph smaller than the line would hang from the line's top, above the middle of the
		/// text and of the line's icon in the margin. The glyph is therefore put in a box with exactly the line's
		/// height and baseline, which leaves the line's metrics alone, and centred in it.
		/// </summary>
		UIElement FitToLine(UIElement glyph)
		{
			var frameworkElement = glyph as FrameworkElement;
			if (frameworkElement != null)
				frameworkElement.VerticalAlignment = VerticalAlignment.Center;
			var box = new Border {
				Height = textView.DefaultLineHeight,
				Child = glyph
			};
			TextBlock.SetBaselineOffset(box, textView.DefaultBaseline);
			return box;
		}
	}
}
