// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
using System.Collections.Generic;
using System.Diagnostics;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.SharpDevelop.Widgets.MyersDiff;

namespace ICSharpCode.SharpDevelop.Editor
{
	/// <summary>Gives a document that is open already another text.</summary>
	public static class DocumentReload
	{
		/// <summary>Replaces only the lines that differ. A replacement of the whole text makes every line a new one: each got the mark of a
		/// change, also when a designer had changed one attribute. A new control changes a form's code in several places, so the lines between them stay as well.</summary>
		/// <param name="moveAnchors">Whether anchors inside a replaced part move with the characters around them. The comparison takes too long
		/// for a large text, where everything between the first and the last difference is replaced.</param>
		public static void ReplaceChangedPart(TextDocument document, string newText, bool moveAnchors)
		{
			var oldText = document.Text;
			if (oldText == newText)
				return;
			if (!moveAnchors) {
				Replace(document, oldText, 0, oldText.Length, newText, moveAnchors);
				return;
			}
			var numbers = new Dictionary<string, int>();
			var oldLines = new LineSequence(oldText, numbers);
			var newLines = new LineSequence(newText, numbers);
			var edits = new List<Edit>(new MyersDiffAlgorithm(oldLines, newLines).GetEdits());
			// One step for Undo.
			using (document.RunUpdate()) {
				// From the end, so that the places of the others stay right.
				for (int i = edits.Count - 1; i >= 0; i--) {
					int start = newLines.Start(edits[i].BeginB);
					Replace(document, oldText, oldLines.Start(edits[i].BeginA), oldLines.Start(edits[i].EndA),
						newText.Substring(start, newLines.Start(edits[i].EndB) - start), moveAnchors);
				}
			}
		}

		/// <summary>The lines of a text with their line ends; equal lines have the same number.</summary>
		sealed class LineSequence : ISequence
		{
			readonly List<int> starts = new List<int> { 0 };
			readonly List<int> lines = new List<int>();

			public LineSequence(string text, Dictionary<string, int> numbers)
			{
				for (int i = 0; i < text.Length; i++) {
					bool isEnd = i == text.Length - 1 || text[i] == '\n' || text[i] == '\r' && text[i + 1] != '\n';
					if (!isEnd)
						continue;
					var line = text.Substring(starts[starts.Count - 1], i + 1 - starts[starts.Count - 1]);
					if (!numbers.TryGetValue(line, out int number))
						numbers.Add(line, number = numbers.Count);
					lines.Add(number);
					starts.Add(i + 1);
				}
			}

			/// <summary>Where a line starts; for the number of lines, the end of the text.</summary>
			public int Start(int line) => starts[line];

			public int Size() => lines.Count;

			public bool Equals(int i, ISequence other, int j) => lines[i] == ((LineSequence)other).lines[j];
		}

		/// <summary>Replaces what differs between a part of the old text and <paramref name="newText"/>, from its first to its last difference.</summary>
		static void Replace(TextDocument document, string text, int partStart, int partEnd, string newText, bool moveAnchors)
		{
			var oldText = text.Substring(partStart, partEnd - partStart);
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
				document.Replace(partStart + start, oldEnd - start, newPart, ToOffsetChangeMap(diff.GetEdits(), partStart + start));
			} else {
				document.Replace(partStart + start, oldEnd - start, newPart);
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
