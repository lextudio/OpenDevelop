using System;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace ICSharpCode.AvalonEdit.AddIn
{
	static class ChangedLineRedraw
	{
		/// <summary>
		/// Builds again the lines of <paramref name="textView"/> whose <paramref name="signature"/> is no longer what
		/// <paramref name="drawn"/> recorded when they were built, and no others. A line the view no longer holds is
		/// forgotten: it gets its current content when it is built again. After an overflow of
		/// <paramref name="drawn"/> the whole view is redrawn, since the changed lines are not known.
		/// </summary>
		public static void Redraw(TextView textView, LineSignatureMap<DocumentLine> drawn, Func<DocumentLine, long> signature)
		{
			if (drawn.Overflowed) {
				drawn.TakeChanged(_ => null);
				textView.Redraw();
				return;
			}
			var changed = drawn.TakeChanged(line => line.IsDeleted || textView.GetVisualLine(line.LineNumber) == null
				? null : signature(line));
			foreach (var line in changed) {
				// Null when an earlier line of this loop was in the same visual line (a folded section).
				if (textView.GetVisualLine(line.LineNumber) is { } visualLine)
					textView.Redraw(visualLine);
			}
		}
	}
}
