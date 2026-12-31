using System;
using System.Windows;

using ICSharpCode.AvalonEdit.Editing;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>Where the context menu opens for Shift+F10 and the menu key.</summary>
	static class CaretMenuPlace
	{
		/// <summary>The caret in the coordinates of the text view; moved to the nearest edge of the view when it is scrolled out of it.</summary>
		public static Rect Of(TextArea textArea)
		{
			var view = textArea.TextView;
			Rect caret = textArea.Caret.CalculateCaretRectangle();
			if (caret.IsEmpty)
				return new Rect(0, 0, 0, 0);
			caret.Offset(-view.ScrollOffset);
			return new Rect(
				Math.Clamp(caret.X, 0, Math.Max(0, view.ActualWidth - caret.Width)),
				Math.Clamp(caret.Y, 0, Math.Max(0, view.ActualHeight - caret.Height)),
				caret.Width, caret.Height);
		}
	}
}
