using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor.Bookmarks;

namespace Debugger.AddIn.Breakpoints
{
	/// <summary>
	/// A position the debug adapter offers for a breakpoint, on a line that already has one: shown in the text as a
	/// faint breakpoint icon that sets the breakpoint when clicked. Lives only in the editor's margin list, never in
	/// the bookmark manager, and only while a debug session can say where the statements of the line are.
	/// </summary>
	sealed class BreakpointCandidateBookmark : BookmarkBase, IInlineGlyphBookmark
	{
		readonly Action<BreakpointCandidateBookmark> set;

		public BreakpointCandidateBookmark(TextLocation location, bool isFirstOfLine, Action<BreakpointCandidateBookmark> set)
		{
			this.Location = location;
			this.IsFirstOfLine = isFirstOfLine;
			this.set = set;
		}

		/// <summary>The line's first statement is set with a plain line breakpoint.</summary>
		public bool IsFirstOfLine { get; }

		public override bool CanToggle {
			get { return false; }
		}

		// Never the icon the margin picks for the line: a breakpoint is always there too
		public override int ZOrder {
			get { return -100; }
		}

		public override IImage Image {
			get { return BreakpointBookmark.BreakpointImage; }
		}

		public override void MouseUp(MouseButtonEventArgs e)
		{
		}

		bool IInlineGlyphBookmark.ShowsInlineGlyph {
			get { return true; }
		}

		string IInlineGlyphBookmark.InlineGlyphKey {
			get { return "candidate"; }
		}

		UIElement IInlineGlyphBookmark.CreateInlineGlyph()
		{
			var glyph = new Image {
				Source = this.Image.ImageSource,
				Width = 11, Height = 11,
				Margin = new Thickness(1, 0, 2, 0),
				VerticalAlignment = VerticalAlignment.Center,
				Cursor = Cursors.Arrow,
				Opacity = 0.3
			};
			glyph.MouseEnter += delegate { glyph.Opacity = 0.7; };
			glyph.MouseLeave += delegate { glyph.Opacity = 0.3; };
			glyph.MouseLeftButtonDown += (sender, e) => e.Handled = true;
			glyph.MouseLeftButtonUp += (sender, e) => {
				e.Handled = true;
				set(this);
			};
			return glyph;
		}
	}
}
