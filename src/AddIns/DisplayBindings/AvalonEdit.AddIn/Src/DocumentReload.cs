// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
using System.Collections.Generic;
using System.Diagnostics;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.SharpDevelop.Widgets.MyersDiff;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>Gives a document that is open already another text.</summary>
	public static class DocumentReload
	{
		/// <summary>Replaces only the part between the first and the last difference. A replacement of the whole text makes every line a new
		/// one: each got the mark of a change, also when a designer had changed one attribute.</summary>
		/// <param name="moveAnchors">Whether anchors inside that part move with the characters around them; the comparison takes too long
		/// for a large text.</param>
		public static void ReplaceChangedPart(TextDocument document, string newText, bool moveAnchors)
		{
			var oldText = document.Text;
			int start = 0, oldEnd = oldText.Length, newEnd = newText.Length;
			while (start < oldEnd && start < newEnd && oldText[start] == newText[start])
				start++;
			if (start == oldEnd && start == newEnd)
				return;
			while (oldEnd > start && newEnd > start && oldText[oldEnd - 1] == newText[newEnd - 1]) {
				oldEnd--;
				newEnd--;
			}
			// A line end of two characters stays in one piece.
			if (start > 0 && oldText[start - 1] == '\r')
				start--;
			if (oldEnd < oldText.Length && oldText[oldEnd] == '\n') {
				oldEnd++;
				newEnd++;
			}
			var newPart = newText.Substring(start, newEnd - start);
			if (moveAnchors) {
				var diff = new MyersDiffAlgorithm(new StringSequence(oldText.Substring(start, oldEnd - start)), new StringSequence(newPart));
				document.Replace(start, oldEnd - start, newPart, ToOffsetChangeMap(diff.GetEdits(), start));
			} else {
				document.Replace(start, oldEnd - start, newPart);
			}
		}

		static OffsetChangeMap ToOffsetChangeMap(IEnumerable<Edit> edits, int start)
		{
			var map = new OffsetChangeMap();
			int diff = start;
			foreach (var edit in edits) {
				Debug.Assert(edit.EditType != ChangeType.None && edit.EditType != ChangeType.Unsaved);
				int offset = edit.BeginA + diff;
				int removalLength = edit.EndA - edit.BeginA;
				int insertionLength = edit.EndB - edit.BeginB;

				diff += (insertionLength - removalLength);
				map.Add(new OffsetChangeMapEntry(offset, removalLength, insertionLength));
			}
			return map;
		}
	}
}
