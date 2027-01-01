using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Hosting;

namespace OpenDevelop.Extensibility.Editor
{
	/// <summary>A range of a document: <see cref="Start"/> offset and <see cref="Length"/> in UTF-16 code units.</summary>
	public readonly record struct TextRange(int Start, int Length)
	{
		/// <summary>A range of <paramref name="document"/>, as VS's ranges are (see <see cref="Document"/>).</summary>
		public TextRange(TextDocumentSnapshot document, int start, int length)
			: this(start, length)
		{
			Document = document ?? throw new ArgumentNullException(nameof(document));
			if (start < 0 || length < 0 || start + length > document.Length)
				throw new ArgumentOutOfRangeException(nameof(start), "The range must lie within the document.");
		}

		/// <summary>
		/// The document the range was made on (VS's TextRange.Document), or null for a range of plain offsets. It does
		/// not take part in equality or serialization; Intersection, Overlap and Slice keep it, and TranslateTo(target) sets it to the target.
		/// </summary>
		[System.Text.Json.Serialization.JsonIgnore, System.Runtime.Serialization.IgnoreDataMember]
		public TextDocumentSnapshot? Document { get; init; }

		/// <summary>The character at <paramref name="index"/> within the range (VS's indexer); needs <see cref="Document"/>.</summary>
		public char this[int index] => (uint)index < (uint)Length
			? (Document ?? throw new InvalidOperationException("The range has no document.")).Text[Start + index]
			: throw new ArgumentOutOfRangeException(nameof(index));

		/// <summary>The range's text (VS's CopyToString); needs <see cref="Document"/>.</summary>
		public string CopyToString() => GetText(Document ?? throw new InvalidOperationException("The range has no document."));

		public bool Equals(TextRange other) => Start == other.Start && Length == other.Length;

		public override int GetHashCode() => HashCode.Combine(Start, Length);

		public int End => Start + Length;

		/// <summary>True for a range of no characters.</summary>
		public bool IsEmpty => Length == 0;

		/// <summary>True when <paramref name="position"/> is a character of the range: <see cref="Start"/> to before <see cref="End"/>.</summary>
		public bool Contains(int position) => position >= Start && position < End;

		/// <summary>True when <paramref name="range"/> lies within this range (an empty range at <see cref="End"/> does).</summary>
		public bool Contains(TextRange range) => range.Start >= Start && range.End <= End;

		/// <summary>True when the ranges share a character or touch (one ends where the other starts).</summary>
		public bool IntersectsWith(TextRange range) => range.Start <= End && range.End >= Start;

		/// <summary>True when the ranges share at least one character.</summary>
		public bool OverlapsWith(TextRange range) => Math.Max(Start, range.Start) < Math.Min(End, range.End);

		/// <summary>The part both ranges cover, possibly empty when they touch; null when they do not intersect.</summary>
		public TextRange? Intersection(TextRange range)
		{
			if (!IntersectsWith(range))
				return null;
			int start = Math.Max(Start, range.Start);
			return new TextRange(start, Math.Min(End, range.End) - start) { Document = Document };
		}

		/// <summary>The characters both ranges cover; null when they share none.</summary>
		public TextRange? Overlap(TextRange range) => OverlapsWith(range) ? Intersection(range) : null;

		/// <summary>The part of this range <paramref name="start"/> characters in, <paramref name="length"/> long.</summary>
		public TextRange Slice(int start, int length)
		{
			if (start < 0 || length < 0 || start + length > Length)
				throw new ArgumentOutOfRangeException(nameof(start), "The slice is outside the range.");
			return new TextRange(Start + start, length) { Document = Document };
		}

		/// <summary>Whether the range's text begins with <paramref name="value"/> (VS's TextExtensions.StartsWith), compared ordinally; needs <see cref="Document"/>.</summary>
		public bool StartsWith(string value, bool ignoreCase = false) => Characters.StartsWith(Searched(value), Comparison(ignoreCase));

		/// <summary>Whether the range's text ends with <paramref name="value"/>, as <see cref="StartsWith"/>.</summary>
		public bool EndsWith(string value, bool ignoreCase = false) => Characters.EndsWith(Searched(value), Comparison(ignoreCase));

		/// <summary>The first place of <paramref name="value"/> in the range, counted from its start, or -1; as <see cref="StartsWith"/>.</summary>
		public int IndexOf(string value, bool ignoreCase = false) => Characters.IndexOf(Searched(value), Comparison(ignoreCase));

		/// <summary>The last place of <paramref name="value"/> in the range, counted from its start, or -1; as <see cref="StartsWith"/>.</summary>
		public int LastIndexOf(string value, bool ignoreCase = false) => Characters.LastIndexOf(Searched(value), Comparison(ignoreCase));

		// Without copying the text: these run over whole documents.
		ReadOnlySpan<char> Characters => (Document ?? throw new InvalidOperationException("The range has no document.")).Text.AsSpan(Start, Length);

		static ReadOnlySpan<char> Searched(string value) => (value ?? throw new ArgumentNullException(nameof(value))).AsSpan();

		static StringComparison Comparison(bool ignoreCase) => ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

		/// <summary>The range's text in <paramref name="document"/>.</summary>
		public string GetText(TextDocumentSnapshot document)
		{
			if (document == null)
				throw new ArgumentNullException(nameof(document));
			if (Start < 0 || Length < 0 || End > document.Length)
				throw new ArgumentOutOfRangeException(nameof(document), "The range is outside the document.");
			return document.Text.Substring(Start, Length);
		}

		/// <summary>
		/// This range of <paramref name="source"/> in the later (or earlier) snapshot <paramref name="target"/> (VS's
		/// <c>TextRange.TranslateTo</c>, with the range's document given since OpenDevelop's ranges are plain offsets).
		/// </summary>
		public TextRange TranslateTo(TextDocumentSnapshot source, TextDocumentSnapshot target, TextRangeTrackingMode trackingMode)
		{
			if (target == null)
				throw new ArgumentNullException(nameof(target));
			return target.TranslateRangeFrom(source, this, trackingMode);
		}

		/// <summary>This range in the later (or earlier) snapshot <paramref name="target"/> of its <see cref="Document"/> (VS's TranslateTo).</summary>
		public TextRange TranslateTo(TextDocumentSnapshot target, TextRangeTrackingMode trackingMode)
			=> TranslateTo(Document ?? throw new InvalidOperationException("The range has no document."), target, trackingMode) with { Document = target };

		/// <summary>The range's characters, in order (VS's TextRange enumeration); needs <see cref="Document"/>.</summary>
		public IEnumerable<char> GetCharacters() => CopyToString();

		/// <summary>The range's characters in <paramref name="document"/>, in order (VS's TextRange enumeration).</summary>
		public IEnumerable<char> GetCharacters(TextDocumentSnapshot document) => GetText(document);
	}

	/// <summary>Where a position inside changed text goes (VS's TextPositionTrackingMode).</summary>
	public enum TextPositionTrackingMode
	{
		/// <summary>To the end of the new text.</summary>
		Positive,

		/// <summary>To the start of the new text.</summary>
		Negative,
	}

	/// <summary>How a range's edges follow changes at them (VS's TextRangeTrackingMode).</summary>
	public enum TextRangeTrackingMode
	{
		/// <summary>Text inserted at either edge is outside the range.</summary>
		EdgeExclusive,

		/// <summary>Text inserted at either edge is inside the range.</summary>
		EdgeInclusive,

		/// <summary>Both edges move to the end of text inserted at them.</summary>
		EdgePositive,

		/// <summary>Both edges stay before text inserted at them.</summary>
		EdgeNegative,
	}

	/// <summary>
	/// A document's text at one moment, as VisualStudio.Extensibility's <c>ITextDocumentSnapshot</c>; implemented by
	/// <see cref="TextDocumentSnapshot"/>.
	/// </summary>
	public interface ITextDocumentSnapshot
	{
		Uri Uri { get; }

		string Text { get; }

		int Length { get; }

		bool IsDirty { get; }

		char this[int position] { get; }

		IReadOnlyList<TextDocumentSnapshotLine> Lines { get; }

		TextDocumentSnapshotLine GetLineFromPosition(int position);

		int GetLineNumberFromPosition(int position);
	}

	/// <summary>An immutable copy of a document's text at one moment. Edits are made against a snapshot.</summary>
	public sealed class TextDocumentSnapshot : ITextDocumentSnapshot
	{
		public TextDocumentSnapshot(string filePath, string text)
		{
			FilePath = filePath ?? throw new ArgumentNullException(nameof(filePath));
			Text = text ?? throw new ArgumentNullException(nameof(text));
		}

		public string FilePath { get; }
		public string Text { get; }
		public int Length => Text.Length;

		/// <summary>
		/// The document's location as VisualStudio.Extensibility's <c>ITextDocumentSnapshot.Uri</c>: a file URI for a full
		/// path; an unsaved document's name (no full path) becomes an <c>untitled:</c> URI.
		/// </summary>
		[System.Runtime.Serialization.IgnoreDataMember]
		public Uri Uri => UriOf(FilePath);

		internal static Uri UriOf(string filePath)
			=> System.IO.Path.IsPathFullyQualified(filePath) ? new Uri(filePath, UriKind.Absolute) : new Uri("untitled:" + Uri.EscapeDataString(filePath), UriKind.Absolute);

		/// <summary>The document as it is now. Only a text editor tells of unsaved changes: a file open in something else counts as saved.</summary>
		internal static async Task<TextDocumentSnapshot> ReadAsync(Hosting.IExtensibilityHost host, string path, CancellationToken cancellationToken)
		{
			string text = await host.GetDocumentTextAsync(path, cancellationToken).ConfigureAwait(false);
			TextViewSnapshot? view = await host.GetTextViewAsync(path, cancellationToken).ConfigureAwait(false);
			return new TextDocumentSnapshot(path, text) { IsDirty = view?.Document.IsDirty ?? false };
		}

		/// <summary>
		/// Whether the document had unsaved changes when the snapshot was taken, as VisualStudio.Extensibility's
		/// <c>ITextDocumentSnapshot.IsDirty</c>.
		/// </summary>
		public bool IsDirty { get; init; }

		/// <summary>The character at <paramref name="position"/>.</summary>
		public char this[int position] => Text[position];

		/// <summary>
		/// The offset in this snapshot of <paramref name="position"/> in <paramref name="source"/>, an earlier or later snapshot
		/// of the same document, as VisualStudio.Extensibility's <c>TranslatePositionTo</c>. OpenDevelop's snapshots keep no
		/// version history: the two texts are compared and their difference is treated as one replaced region (the text
		/// between their common start and common end). A position before it stays, one after it moves by the change in
		/// length, and one inside it goes to the region's end (<see cref="TextPositionTrackingMode.Positive"/>) or start
		/// (<see cref="TextPositionTrackingMode.Negative"/>).
		/// </summary>
		public int TranslatePositionFrom(TextDocumentSnapshot source, int position, TextPositionTrackingMode trackingMode)
		{
			if (source == null)
				throw new ArgumentNullException(nameof(source));
			if (position < 0 || position > source.Length)
				throw new ArgumentOutOfRangeException(nameof(position));
			if (ReferenceEquals(source, this) || string.Equals(source.Text, Text, StringComparison.Ordinal))
				return position;
			var (start, oldEnd, newEnd) = ChangedRegion(source.Text, Text);
			if (position < start || (position == start && trackingMode == TextPositionTrackingMode.Negative))
				return position;
			if (position > oldEnd || (position == oldEnd && oldEnd > start))
				return position + (newEnd - oldEnd);
			return trackingMode == TextPositionTrackingMode.Positive ? newEnd : start;
		}

		/// <summary>
		/// <paramref name="range"/> of <paramref name="source"/> in this snapshot, as VisualStudio.Extensibility's
		/// <c>TranslateRangeTo</c>: each end is translated as <see cref="TranslatePositionFrom"/> does, the start and end
		/// following <paramref name="trackingMode"/> (text inserted at an edge is inside an EdgeInclusive range, outside an
		/// EdgeExclusive one).
		/// </summary>
		public TextRange TranslateRangeFrom(TextDocumentSnapshot source, TextRange range, TextRangeTrackingMode trackingMode)
		{
			var (startMode, endMode) = trackingMode switch {
				TextRangeTrackingMode.EdgeInclusive => (TextPositionTrackingMode.Negative, TextPositionTrackingMode.Positive),
				TextRangeTrackingMode.EdgePositive => (TextPositionTrackingMode.Positive, TextPositionTrackingMode.Positive),
				TextRangeTrackingMode.EdgeNegative => (TextPositionTrackingMode.Negative, TextPositionTrackingMode.Negative),
				_ => (TextPositionTrackingMode.Positive, TextPositionTrackingMode.Negative),
			};
			int start = TranslatePositionFrom(source, range.Start, startMode);
			int end = Math.Max(start, TranslatePositionFrom(source, range.End, endMode));
			return new TextRange(start, end - start);
		}

		// The one region two texts differ in: from their common start to their common end, in each text.
		static (int Start, int OldEnd, int NewEnd) ChangedRegion(string oldText, string newText)
		{
			int max = Math.Min(oldText.Length, newText.Length);
			int start = 0;
			while (start < max && oldText[start] == newText[start])
				start++;
			int suffix = 0;
			while (suffix < max - start && oldText[oldText.Length - 1 - suffix] == newText[newText.Length - 1 - suffix])
				suffix++;
			return (start, oldText.Length - suffix, newText.Length - suffix);
		}

		int[]? lineStarts;

		/// <summary>
		/// The lines of the snapshot, as VisualStudio.Extensibility's <c>ITextDocumentSnapshot.Lines</c>: numbered from 0, split
		/// at "\r\n", "\r" or "\n". A document always has at least one line; text ending in a line break has an empty last line.
		/// </summary>
		/// <remarks>Derived from <see cref="Text"/>: not sent when a snapshot crosses to an extension process.</remarks>
		[System.Runtime.Serialization.IgnoreDataMember]
		public IReadOnlyList<TextDocumentSnapshotLine> Lines => new LineList(this);

		/// <summary>The 0-based number of the line containing <paramref name="position"/> (0 to <see cref="Length"/>).</summary>
		public int GetLineNumberFromPosition(int position)
		{
			if (position < 0 || position > Length)
				throw new ArgumentOutOfRangeException(nameof(position));
			int[] starts = LineStarts;
			int index = Array.BinarySearch(starts, position);
			return index >= 0 ? index : ~index - 1;
		}

		/// <summary>The line containing <paramref name="position"/> (0 to <see cref="Length"/>).</summary>
		public TextDocumentSnapshotLine GetLineFromPosition(int position) => GetLine(GetLineNumberFromPosition(position));

		internal TextDocumentSnapshotLine GetLine(int lineNumber)
		{
			int[] starts = LineStarts;
			if (lineNumber < 0 || lineNumber >= starts.Length)
				throw new ArgumentOutOfRangeException(nameof(lineNumber));
			int start = starts[lineNumber];
			int endIncludingBreak = lineNumber + 1 < starts.Length ? starts[lineNumber + 1] : Length;
			int end = endIncludingBreak;
			if (end > start && Text[end - 1] == '\n')
				end--;
			if (end > start && Text[end - 1] == '\r')
				end--;
			return new TextDocumentSnapshotLine(this, lineNumber, start, end - start, endIncludingBreak - end);
		}

		int[] LineStarts {
			get {
				if (lineStarts != null)
					return lineStarts;
				// Count first, then fill one array of the right size: a snapshot is made per request, and a growing list
				// copied into an array allocated about three times the table for every one.
				string text = Text;
				int count = 1;
				for (int i = 0; i < text.Length; i++) {
					char c = text[i];
					if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
						i++;
					if (c == '\r' || c == '\n')
						count++;
				}
				var starts = new int[count];
				int line = 1;
				for (int i = 0; i < text.Length; i++) {
					char c = text[i];
					if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
						i++;
					if (c == '\r' || c == '\n')
						starts[line++] = i + 1;
				}
				return lineStarts = starts;
			}
		}

		sealed class LineList : IReadOnlyList<TextDocumentSnapshotLine>
		{
			readonly TextDocumentSnapshot snapshot;
			internal LineList(TextDocumentSnapshot snapshot) { this.snapshot = snapshot; }
			public TextDocumentSnapshotLine this[int index] => snapshot.GetLine(index);
			public int Count => snapshot.LineStarts.Length;
			public IEnumerator<TextDocumentSnapshotLine> GetEnumerator()
			{
				for (int i = 0; i < Count; i++)
					yield return snapshot.GetLine(i);
			}
			System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
		}
	}

	/// <summary>One line of a <see cref="TextDocumentSnapshot"/>, as VisualStudio.Extensibility's <c>ITextDocumentSnapshotLine</c>.</summary>
	public sealed class TextDocumentSnapshotLine
	{
		internal TextDocumentSnapshotLine(TextDocumentSnapshot document, int lineNumber, int start, int length, int lineBreakLength)
		{
			Document = document;
			LineNumber = lineNumber;
			Range = new TextRange(start, length);
			LineBreakLength = lineBreakLength;
		}

		public TextDocumentSnapshot Document { get; }

		/// <summary>The 0-based line number.</summary>
		public int LineNumber { get; }

		/// <summary>The line's range, without its line break.</summary>
		public TextRange Range { get; }

		/// <summary>The line's range, including its line break.</summary>
		public TextRange RangeIncludingLineBreak => new TextRange(Range.Start, Range.Length + LineBreakLength);

		/// <summary>The length of the line break: 0 on the last line, 1 or 2 otherwise.</summary>
		public int LineBreakLength { get; }

		/// <summary>The line's text, without its line break.</summary>
		public string Text => Document.Text.Substring(Range.Start, Range.Length);

		/// <summary>The line's text, including its line break.</summary>
		public string TextIncludingLineBreak => Document.Text.Substring(Range.Start, Range.Length + LineBreakLength);

		/// <summary>The line break ("\r\n", "\r" or "\n"), or an empty string on the last line.</summary>
		public string GetLineBreakText() => Document.Text.Substring(Range.End, LineBreakLength);
	}

	/// <summary>
	/// An editor's document, selection and caret at one moment, as VisualStudio.Extensibility's <c>ITextViewSnapshot</c>;
	/// implemented by <see cref="TextViewSnapshot"/>.
	/// </summary>
	public interface ITextViewSnapshot
	{
		ITextDocumentSnapshot Document { get; }

		TextRange Selection { get; }

		IReadOnlyList<TextRange> Selections { get; }

		Uri Uri { get; }

		string FilePath { get; }
	}

	/// <summary>An immutable copy of an editor's state: its document, selection and caret.</summary>
	public sealed class TextViewSnapshot : ITextViewSnapshot
	{
		/// <param name="selections">
		/// All of the view's selections in document order, when it has more than one (a rectangular selection reports one
		/// range per line); null or empty for just <paramref name="selection"/>.
		/// </param>
		public TextViewSnapshot(TextDocumentSnapshot document, TextRange selection, int caretOffset, IReadOnlyList<TextRange>? selections = null)
		{
			Document = document ?? throw new ArgumentNullException(nameof(document));
			if (selection.Start < 0 || selection.Length < 0 || selection.End > document.Length)
				throw new ArgumentOutOfRangeException(nameof(selection));
			if (caretOffset < 0 || caretOffset > document.Length)
				throw new ArgumentOutOfRangeException(nameof(caretOffset));
			if (selections != null) {
				foreach (TextRange range in selections) {
					if (range.Start < 0 || range.Length < 0 || range.End > document.Length)
						throw new ArgumentOutOfRangeException(nameof(selections), range, "A selection is outside the document.");
				}
			}
			Selection = selection;
			CaretOffset = caretOffset;
			Selections = selections == null || selections.Count == 0 ? new[] { selection } : selections.ToArray();
		}

		public TextDocumentSnapshot Document { get; }
		public TextRange Selection { get; }
		public int CaretOffset { get; }

		/// <summary>The document's full path, as VisualStudio.Extensibility's <c>ITextViewSnapshot.FilePath</c>.</summary>
		[System.Runtime.Serialization.IgnoreDataMember]
		public string FilePath => Document.FilePath;

		/// <summary>The document's location, as VisualStudio.Extensibility's <c>ITextViewSnapshot.Uri</c>; see <see cref="TextDocumentSnapshot.Uri"/>.</summary>
		[System.Runtime.Serialization.IgnoreDataMember]
		public Uri Uri => Document.Uri;

		/// <summary>
		/// The view's selections in document order, as VisualStudio.Extensibility's <c>ITextViewSnapshot.Selections</c>: one
		/// range per line of a rectangular selection, otherwise just <see cref="Selection"/>.
		/// </summary>
		public IReadOnlyList<TextRange> Selections { get; }

		ITextDocumentSnapshot ITextViewSnapshot.Document => Document;
	}

	/// <summary>
	/// Thrown by the host when a document no longer has the text of the snapshot an edit or selection was made against;
	/// <see cref="EditorExtensibility.EditAsync"/> reports it as a failed <see cref="EditResponse"/>. No edit of the batch
	/// has been applied; take a new snapshot and try again.
	/// </summary>
	public sealed class DocumentChangedException : InvalidOperationException
	{
		public DocumentChangedException(string filePath)
			: base("The document changed after the snapshot was taken: " + filePath)
		{
			FilePath = filePath;
		}

		public string FilePath { get; }
	}

	/// <summary>How an edit of a document or view went, as VisualStudio.Extensibility's <c>EditResult</c>.</summary>
	public enum EditResult
	{
		Applied,
		Failed,
	}

	/// <summary>A document's part of an <see cref="EditResponse"/>, as VisualStudio.Extensibility's <c>TextDocumentSnapshotEditResponse</c>.</summary>
	public sealed class TextDocumentSnapshotEditResponse
	{
		public TextDocumentSnapshotEditResponse(ITextDocumentSnapshot? after, EditResult editResult)
		{
			After = after;
			EditResult = editResult;
		}

		/// <summary>The document after the edit; null when it failed.</summary>
		public ITextDocumentSnapshot? After { get; }

		public EditResult EditResult { get; }
	}

	/// <summary>A view's part of an <see cref="EditResponse"/>, as VisualStudio.Extensibility's <c>TextViewEditResponse</c>.</summary>
	public sealed class TextViewEditResponse
	{
		public TextViewEditResponse(ITextViewSnapshot? after, EditResult editResult)
		{
			After = after;
			EditResult = editResult;
		}

		/// <summary>The view after its selection was set; null when it failed or the view closed.</summary>
		public ITextViewSnapshot? After { get; }

		public EditResult EditResult { get; }
	}

	/// <summary>
	/// What <see cref="EditorExtensibility.EditAsync"/> did, as VisualStudio.Extensibility's <c>EditResponse</c>: whether
	/// the whole batch applied, why not, and the outcome per document and view, keyed by the snapshots the batch used.
	/// </summary>
	public sealed class EditResponse
	{
		public EditResponse(bool succeeded, string message,
			IReadOnlyDictionary<ITextDocumentSnapshot, TextDocumentSnapshotEditResponse> documentEditResults,
			IReadOnlyDictionary<ITextViewSnapshot, TextViewEditResponse> textViewEditResults)
		{
			Succeeded = succeeded;
			Message = message ?? string.Empty;
			DocumentEditResults = documentEditResults ?? throw new ArgumentNullException(nameof(documentEditResults));
			TextViewEditResults = textViewEditResults ?? throw new ArgumentNullException(nameof(textViewEditResults));
		}

		public bool Succeeded { get; }

		/// <summary>Why the batch failed; empty when it succeeded.</summary>
		public string Message { get; }

		public IReadOnlyDictionary<ITextDocumentSnapshot, TextDocumentSnapshotEditResponse> DocumentEditResults { get; }

		public IReadOnlyDictionary<ITextViewSnapshot, TextViewEditResponse> TextViewEditResults { get; }
	}

	/// <summary>Collects the edits of one <see cref="EditorExtensibility.EditAsync"/> call.</summary>
	public sealed class EditBatch
	{
		readonly List<DocumentEdit> edits = new();

		internal EditBatch()
		{
		}

		internal IReadOnlyList<DocumentEdit> Edits => edits;

		/// <summary>Replaces <paramref name="range"/> of the snapshot's text with <paramref name="newText"/>.</summary>
		public EditBatch Replace(TextDocumentSnapshot document, TextRange range, string newText)
		{
			if (document == null)
				throw new ArgumentNullException(nameof(document));
			if (newText == null)
				throw new ArgumentNullException(nameof(newText));
			if (range.Start < 0 || range.Length < 0 || range.End > document.Length)
				throw new ArgumentOutOfRangeException(nameof(range), range, "The range is outside the snapshot.");
			if (edits.Count > 0 && edits.Any(e => e.Document.FilePath == document.FilePath && !ReferenceEquals(e.Document, document)))
				throw new ArgumentException("All edits of one document in a batch must use the same snapshot.", nameof(document));
			edits.Add(new DocumentEdit(document, range, newText));
			return this;
		}

		public EditBatch Insert(TextDocumentSnapshot document, int offset, string text) => Replace(document, new TextRange(offset, 0), text);

		public EditBatch Delete(TextDocumentSnapshot document, TextRange range) => Replace(document, range, string.Empty);

		internal IReadOnlyList<(TextViewSnapshot View, IReadOnlyList<TextRange> Selections)> Selections => selections;

		readonly List<(TextViewSnapshot View, IReadOnlyList<TextRange> Selections)> selections = new();

		/// <summary>
		/// Selects text in a view, as VisualStudio.Extensibility's <c>ITextViewEditor.SetSelections</c>; the ranges refer to the
		/// view's snapshot and the last is the primary selection. OpenDevelop's editor shows several ranges as one
		/// rectangular selection when they are the lines of one; otherwise it selects the primary range. A batch may not
		/// also edit that document, and sets one view's selection once.
		/// </summary>
		public EditBatch SetSelections(TextViewSnapshot view, IReadOnlyList<TextRange> ranges)
		{
			if (view == null)
				throw new ArgumentNullException(nameof(view));
			if (ranges == null || ranges.Count == 0)
				throw new ArgumentException("At least one selection is required.", nameof(ranges));
			foreach (TextRange range in ranges) {
				if (range.Start < 0 || range.Length < 0 || range.End > view.Document.Length)
					throw new ArgumentOutOfRangeException(nameof(ranges), range, "The selection is outside the view's snapshot.");
			}
			if (selections.Any(s => string.Equals(s.View.FilePath, view.FilePath, StringComparison.OrdinalIgnoreCase)))
				throw new ArgumentException("The batch already sets this view's selection.", nameof(view));
			selections.Add((view, ranges.ToArray()));
			return this;
		}
	}

	/// <summary>
	/// A change of a text view's text: the file, and a snapshot taken after the change (null when the file is no longer
	/// open in a text editor). A burst of edits (typing, one batch) is reported once; the snapshot may include later edits.
	/// </summary>
	public sealed record TextViewChangedArgs(string FilePath, TextViewSnapshot? After)
	{
		/// <summary>
		/// The view as the listener last saw it, as VisualStudio.Extensibility's <c>BeforeTextView</c>; null for the first
		/// change a subscription sees of a file.
		/// </summary>
		public TextViewSnapshot? Before { get; init; }

		/// <summary>
		/// How the text went from <see cref="Before"/> to <see cref="After"/>, as VisualStudio.Extensibility's <c>Edits</c>:
		/// ranges in <see cref="Before"/>'s text. A listener gets one edit replacing the part that differs (a burst of edits is
		/// reported once, so their union); a <see cref="TextViewTagger"/> gets each place edited, in order. Empty without both
		/// snapshots or when the text is the same.
		/// </summary>
		public IReadOnlyList<TextEdit> Edits { get; init; } = Array.Empty<TextEdit>();

		internal static TextViewChangedArgs Between(string filePath, TextViewSnapshot? before, TextViewSnapshot? after)
			=> new TextViewChangedArgs(filePath, after) {
				Before = before,
				Edits = before == null || after == null ? Array.Empty<TextEdit>() : TextEdit.Difference(before.Document.Text, after.Document.Text),
			};

		/// <summary><paramref name="first"/> and the change after it, <paramref name="second"/>, as one change.</summary>
		internal static TextViewChangedArgs Join(TextViewChangedArgs first, TextViewChangedArgs second)
		{
			if (first.Before == null || first.After == null || second.Before == null || second.After == null)
				return Between(second.FilePath, first.Before, second.After);
			// Each change's edits are of its Before text: from the last to the first they apply one after another.
			return new TextViewChangedArgs(second.FilePath, second.After) {
				Before = first.Before,
				Edits = TextEdit.Compose(first.Edits.OrderByDescending(e => e.Range.Start).Concat(second.Edits.OrderByDescending(e => e.Range.Start)),
					first.Before.Document, second.After.Document),
			};
		}
	}

	/// <summary>
	/// A replacement of text, as VisualStudio.Extensibility's <c>TextEdit</c>: <see cref="Range"/> of the text before the
	/// edit became <see cref="Text"/>.
	/// </summary>
	public sealed record TextEdit(TextRange Range, string Text)
	{
		/// <summary>Where <see cref="Text"/> is in the text after the edit, and after the other edits of the same change.</summary>
		public TextRange RangeAfterEdit {
			get => rangeAfterEdit ?? new TextRange(Range.Start, Text.Length);
			init => rangeAfterEdit = value;
		}

		readonly TextRange? rangeAfterEdit;

		/// <summary>The text after <paramref name="edits"/>, each an edit of the text the one before it left.</summary>
		internal static string Apply(string text, IEnumerable<TextEdit> edits)
		{
			var builder = new System.Text.StringBuilder(text);
			foreach (TextEdit edit in edits) {
				if (edit.Range.Start < 0 || edit.Range.Length < 0 || edit.Range.End > builder.Length)
					throw new ArgumentOutOfRangeException(nameof(edits), edit.Range, "An edit is outside the text.");
				builder.Remove(edit.Range.Start, edit.Range.Length).Insert(edit.Range.Start, edit.Text);
			}
			return builder.ToString();
		}

		/// <summary>
		/// <paramref name="sequence"/>, each an edit of the text the one before it left, as separate edits of the text they
		/// began with, <paramref name="before"/>, in order; edits that touch become one.
		/// </summary>
		internal static IReadOnlyList<TextEdit> Compose(IEnumerable<TextEdit> sequence, TextDocumentSnapshot before, TextDocumentSnapshot after)
		{
			var pieces = new List<(int Start, int End, string Text)>();
			foreach (TextEdit edit in sequence) {
				int start = edit.Range.Start, end = edit.Range.End;
				// How far the pieces ahead moved the text; current offset - shift = offset in the original text.
				int shift = 0, first = 0;
				while (first < pieces.Count && pieces[first].Start + shift + pieces[first].Text.Length < start) {
					shift += pieces[first].Text.Length - (pieces[first].End - pieces[first].Start);
					first++;
				}
				int originalStart = start - shift;
				string head = string.Empty, tail = string.Empty;
				int last = first, originalEnd = -1;
				while (last < pieces.Count && pieces[last].Start + shift <= end) {
					var piece = pieces[last];
					int pieceStart = piece.Start + shift, pieceEnd = pieceStart + piece.Text.Length;
					if (pieceStart < start) {
						originalStart = piece.Start;
						head = piece.Text.Substring(0, start - pieceStart);
					}
					if (pieceEnd > end) {
						originalEnd = piece.End;
						tail = piece.Text.Substring(end - pieceStart);
					}
					shift += piece.Text.Length - (piece.End - piece.Start);
					last++;
				}
				if (originalEnd < 0)
					originalEnd = end - shift;
				pieces.RemoveRange(first, last - first);
				pieces.Insert(first, (originalStart, originalEnd, head + edit.Text + tail));
			}
			var result = new List<TextEdit>(pieces.Count);
			int moved = 0;
			foreach (var piece in pieces) {
				int length = piece.End - piece.Start;
				result.Add(new TextEdit(new TextRange(before, piece.Start, length), piece.Text) { RangeAfterEdit = new TextRange(after, piece.Start + moved, piece.Text.Length) });
				moved += piece.Text.Length - length;
			}
			return result;
		}

		/// <summary>The one edit that turns <paramref name="before"/> into <paramref name="after"/> (common start and end kept); none when equal.</summary>
		public static IReadOnlyList<TextEdit> Difference(string before, string after)
		{
			if (before == null)
				throw new ArgumentNullException(nameof(before));
			if (after == null)
				throw new ArgumentNullException(nameof(after));
			if (string.Equals(before, after, StringComparison.Ordinal))
				return Array.Empty<TextEdit>();
			int prefix = 0;
			int max = Math.Min(before.Length, after.Length);
			while (prefix < max && before[prefix] == after[prefix])
				prefix++;
			int suffix = 0;
			while (suffix < max - prefix && before[before.Length - 1 - suffix] == after[after.Length - 1 - suffix])
				suffix++;
			return new[] { new TextEdit(new TextRange(prefix, before.Length - prefix - suffix), after.Substring(prefix, after.Length - prefix - suffix)) };
		}
	}

	/// <summary>An option subscription: the host says options may have changed; a changed value read at delivery is reported.</summary>
	internal sealed class EditorOptionChangedSubscription<T> : OrderedEventSubscription<bool>
	{
		readonly Hosting.IExtensibilityHost host;
		readonly string filePath;
		readonly IEditorOption<T> option;
		readonly Func<T, Task> handler;
		// The last value read (touched only by deliveries, one at a time); hasLast is false when none could be read.
		bool hasLast;
		T last = default!;

		internal EditorOptionChangedSubscription(Hosting.IExtensibilityHost host, string filePath, IEditorOption<T> option, EditorOptionValue<T>? current, Func<T, Task> handler)
			: base(host)
		{
			this.host = host;
			this.filePath = filePath;
			this.option = option;
			this.handler = handler;
			if (current is { Succeeded: true } value) {
				hasLast = true;
				last = value.Value;
			}
		}

		/// <summary>Called by the host, on any thread, when options may have changed; returns at once.</summary>
		internal void Post() => Enqueue(true);

		protected override async Task DeliverAsync(bool e, CancellationToken cancellationToken)
		{
			IReadOnlyDictionary<string, string>? values = await host.GetEditorOptionsAsync(filePath, cancellationToken).ConfigureAwait(false);
			if (values == null || option.GetValue(values) is not { Succeeded: true } read)
				return;
			T value = read.Value;
			bool changed = !hasLast || !EqualityComparer<T>.Default.Equals(last, value);
			hasLast = true;
			last = value;
			if (changed)
				await handler(value).ConfigureAwait(false);
		}
	}

	/// <summary>
	/// Receives text changes of open text views, after VisualStudio.Extensibility's ITextViewChangedListener. Calls arrive
	/// on a background thread, one at a time per subscription, in the order the IDE reported the changes.
	/// </summary>
	public interface ITextViewChangedListener
	{
		Task TextViewChangedAsync(TextViewChangedArgs e, CancellationToken cancellationToken);
	}

	internal sealed class TextViewChangedSubscription : OrderedEventSubscription<string>
	{
		readonly Hosting.IExtensibilityHost host;
		readonly ITextViewChangedListener listener;
		readonly Regex? filter;
		// The last snapshot delivered per file, for the next change's Before; touched only by deliveries, one at a time.
		readonly Dictionary<string, TextViewSnapshot> lastSeen = new(StringComparer.OrdinalIgnoreCase);

		internal TextViewChangedSubscription(Hosting.IExtensibilityHost host, ITextViewChangedListener listener, string? filterRegex)
			: base(host)
		{
			this.host = host;
			this.listener = listener;
			filter = filterRegex == null ? null : new Regex(filterRegex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
		}

		/// <summary>Called by the host, on any thread, for each changed file; returns at once.</summary>
		internal void Post(string filePath)
		{
			if (filePath != null && (filter == null || filter.IsMatch(filePath)))
				Enqueue(filePath);
		}

		// The snapshot is taken when the change is delivered, so only paths cross the process for every burst of edits.
		protected override async Task DeliverAsync(string filePath, CancellationToken cancellationToken)
		{
			TextViewSnapshot? after = await host.GetTextViewAsync(filePath, cancellationToken).ConfigureAwait(false);
			lastSeen.TryGetValue(filePath, out TextViewSnapshot? before);
			if (after == null)
				lastSeen.Remove(filePath);
			else
				lastSeen[filePath] = after;
			await listener.TextViewChangedAsync(TextViewChangedArgs.Between(filePath, before, after), cancellationToken).ConfigureAwait(false);
		}
	}

	/// <summary>
	/// Told when a text view opens and closes, after VisualStudio.Extensibility's ITextViewOpenClosedListener. A
	/// [Contribution] <see cref="ExtensionPart"/> implementing it (or <see cref="ITextViewChangedListener"/>) is created when
	/// the IDE starts and told about the text views its <see cref="ITextViewExtensionConfigurationProvider"/> applies to,
	/// including those already open; calls arrive on a background thread, one at a time, in order.
	/// </summary>
	public interface ITextViewOpenClosedListener
	{
		Task TextViewOpenedAsync(TextViewSnapshot textView, CancellationToken cancellationToken);

		/// <param name="textView">The last snapshot the listener was given for the view (the view is gone).</param>
		Task TextViewClosedAsync(TextViewSnapshot textView, CancellationToken cancellationToken);
	}

	/// <summary>Which text views a contributed listener applies to, as in VisualStudio.Extensibility; without it, every one.</summary>
	public interface ITextViewExtensionConfigurationProvider
	{
		TextViewExtensionConfiguration TextViewExtensionConfiguration { get; }
	}

	/// <summary>The activation of a contributed text view listener: opened, changed and closed views in one ordered queue.</summary>
	internal sealed class TextViewListenerActivation : OrderedEventSubscription<(TextViewListenerActivation.Kind Kind, string Path)>
	{
		internal enum Kind { Opened, Changed, Closed }

		readonly Hosting.IExtensibilityHost host;
		readonly ITextViewOpenClosedListener? openClosed;
		readonly ITextViewChangedListener? changed;
		readonly IReadOnlyList<string> extensions;
		readonly Regex[] patterns;
		// Touched only by deliveries, which run one at a time.
		readonly Dictionary<string, TextViewSnapshot> open = new(StringComparer.OrdinalIgnoreCase);

		internal TextViewListenerActivation(Hosting.IExtensibilityHost host, object listener)
			: base(host)
		{
			this.host = host;
			openClosed = listener as ITextViewOpenClosedListener;
			changed = listener as ITextViewChangedListener;
			if (openClosed == null && changed == null)
				throw new ArgumentException(listener.GetType() + " is not a text view listener.", nameof(listener));
			TextViewExtensionConfiguration configuration = (listener as ITextViewExtensionConfigurationProvider)?.TextViewExtensionConfiguration
				?? new TextViewExtensionConfiguration();
			extensions = configuration.Extensions.Concat(configuration.AppliesTo.SelectMany(f => f.Extensions)).ToArray();
			patterns = configuration.AppliesTo.Where(f => f.FileNamePattern != null)
				.Select(f => new Regex(f.FileNamePattern!, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)).ToArray();
		}

		/// <summary>Whether the listener applies to the file; with no extension and no pattern, to every file.</summary>
		internal bool AppliesTo(string filePath)
		{
			if (extensions.Count == 0 && patterns.Length == 0)
				return true;
			return extensions.Any(e => filePath.EndsWith(e, StringComparison.OrdinalIgnoreCase))
				|| patterns.Any(p => p.IsMatch(filePath.Replace('\\', '/')));
		}

		internal void Post(Kind kind, string filePath)
		{
			if (filePath != null && AppliesTo(filePath))
				Enqueue((kind, filePath));
		}

		internal void PostDocumentEvent(Documents.DocumentEventKind kind, string filePath, string? oldFilePath)
		{
			if (kind == Documents.DocumentEventKind.Opened)
				Post(Kind.Opened, filePath);
			else if (kind == Documents.DocumentEventKind.Closed)
				Post(Kind.Closed, filePath);
			else if (kind == Documents.DocumentEventKind.Renamed && oldFilePath != null) {
				// The view of the old name is gone and one of the new name is open (each only if the listener applies to it).
				Post(Kind.Closed, oldFilePath);
				Post(Kind.Opened, filePath);
			}
		}

		protected override async Task DeliverAsync((Kind Kind, string Path) e, CancellationToken cancellationToken)
		{
			if (e.Kind == Kind.Closed) {
				if (open.Remove(e.Path, out TextViewSnapshot? last) && openClosed != null)
					await openClosed.TextViewClosedAsync(last, cancellationToken).ConfigureAwait(false);
				return;
			}
			// Not a text editor (a designer, an image), or already closed again: nothing to tell.
			TextViewSnapshot? snapshot = await host.GetTextViewAsync(e.Path, cancellationToken).ConfigureAwait(false);
			if (snapshot == null)
				return;
			bool known = open.TryGetValue(e.Path, out TextViewSnapshot? previous);
			// A repeated open of a known view tells the listener nothing: keep the snapshot it last saw, which the next
			// change reports as Before and a close carries.
			if (known && e.Kind != Kind.Changed)
				return;
			open[e.Path] = snapshot;
			// An edit of a view the listener was not told about (opened as it was being activated) opens it first.
			if (!known && openClosed != null)
				await openClosed.TextViewOpenedAsync(snapshot, cancellationToken).ConfigureAwait(false);
			if (e.Kind == Kind.Changed && changed != null)
				await changed.TextViewChangedAsync(TextViewChangedArgs.Between(e.Path, previous, snapshot), cancellationToken).ConfigureAwait(false);
		}

		/// <summary>Subscribes to the host's document and text events, then queues the views already open.</summary>
		internal async Task StartAsync(CancellationToken cancellationToken)
		{
			IDisposable documents = await host.SubscribeDocumentEventsAsync(PostDocumentEvent, cancellationToken).ConfigureAwait(false);
			IDisposable text;
			try {
				text = await host.SubscribeTextChangesAsync(path => Post(Kind.Changed, path), cancellationToken).ConfigureAwait(false);
			} catch {
				documents.Dispose();
				throw;
			}
			Attach(new Both(documents, text));
			foreach (string path in await host.GetOpenDocumentsAsync(cancellationToken).ConfigureAwait(false))
				Post(Kind.Opened, path);
		}

		sealed class Both : IDisposable
		{
			readonly IDisposable first, second;
			internal Both(IDisposable first, IDisposable second) { this.first = first; this.second = second; }
			public void Dispose() { first.Dispose(); second.Dispose(); }
		}
	}

	/// <summary>
	/// The editor area: snapshots of text views and batches of edits. A batch is applied atomically, as one undo step
	/// per document, and only if every document still has its snapshot's text.
	/// </summary>
	public sealed class EditorExtensibility
	{
		readonly OpenDevelopExtensibility extensibility;

		internal EditorExtensibility(OpenDevelopExtensibility extensibility)
		{
			this.extensibility = extensibility;
		}

		/// <summary>
		/// Asks the IDE to ask the CodeLens provider <typeparamref name="TProvider"/> for its lenses again, in every editor (an
		/// OpenDevelop addition). <see cref="CodeLens.Invalidate"/> refreshes a lens that exists; this also reaches the elements
		/// the provider gave none, for example when a test run has finished.
		/// </summary>
		public void InvalidateCodeLenses<TProvider>() where TProvider : ExtensionPart, ICodeLensProvider
			=> extensibility.Host.InvalidateCodeLens(typeof(TProvider).FullName!);

		/// <summary>
		/// A snapshot of the text editor of the document that was active when the command was invoked, or null when
		/// that document is not open in a text editor.
		/// </summary>
		public async Task<TextViewSnapshot?> GetActiveTextViewAsync(IClientContext context, CancellationToken cancellationToken)
		{
			if (context == null)
				throw new ArgumentNullException(nameof(context));
			string? path = await context.GetActiveDocumentPathAsync(cancellationToken).ConfigureAwait(false);
			if (path == null)
				return null;
			return await extensibility.Host.GetTextViewAsync(path, cancellationToken).ConfigureAwait(false);
		}

		/// <summary>
		/// Reads an editor option of the text editor open on <paramref name="document"/>'s file, as VisualStudio.Extensibility's
		/// <c>ITextDocumentSnapshot.GetEditorOptionValueAsync</c>, such as <see cref="KnownDocumentOptions.TabSizeOption"/>.
		/// The value is the editor's current one, which may be newer than the snapshot. Fails (without throwing) when the file
		/// is no longer open in a text editor or OpenDevelop does not report the option.
		/// </summary>
		public async Task<EditorOptionValue<T>> GetEditorOptionValueAsync<T>(TextDocumentSnapshot document, IEditorOption<T> option, CancellationToken cancellationToken)
		{
			if (document == null)
				throw new ArgumentNullException(nameof(document));
			if (option == null)
				throw new ArgumentNullException(nameof(option));
			IReadOnlyDictionary<string, string>? values = await extensibility.Host.GetEditorOptionsAsync(document.FilePath, cancellationToken).ConfigureAwait(false);
			return values == null
				? EditorOptionValue<T>.Failed(document.FilePath + " is not open in a text editor.")
				: option.GetValue(values);
		}

		/// <summary>
		/// Calls <paramref name="changeHandler"/> with the new value each time <paramref name="option"/> of the text editor open
		/// on <paramref name="document"/>'s file changes, as VisualStudio.Extensibility's
		/// <c>EditorExtensibility.SubscribeToOptionChangesAsync</c>. Calls are made one at a time; a value that cannot be read
		/// (the file closed) is not reported. Dispose the result to stop.
		/// </summary>
		public Task<IDisposable> SubscribeToOptionChangesAsync<T>(TextDocumentSnapshot document, TextDocumentOption<T> option, CancellationToken cancellationToken, Func<T, Task> changeHandler)
			=> SubscribeToOptionAsync(document?.FilePath!, option, cancellationToken, changeHandler);

		/// <summary>As the <see cref="TextDocumentSnapshot"/> overload, for an option of the view's text editor.</summary>
		public Task<IDisposable> SubscribeToOptionChangesAsync<T>(TextViewSnapshot textView, TextViewOption<T> option, CancellationToken cancellationToken, Func<T, Task> changeHandler)
			=> SubscribeToOptionAsync(textView?.Document.FilePath!, option, cancellationToken, changeHandler);

		async Task<IDisposable> SubscribeToOptionAsync<T>(string filePath, IEditorOption<T> option, CancellationToken cancellationToken, Func<T, Task> changeHandler)
		{
			if (filePath == null)
				throw new ArgumentNullException("document");
			if (option == null)
				throw new ArgumentNullException(nameof(option));
			if (changeHandler == null)
				throw new ArgumentNullException(nameof(changeHandler));
			IReadOnlyDictionary<string, string>? values = await extensibility.Host.GetEditorOptionsAsync(filePath, cancellationToken).ConfigureAwait(false);
			EditorOptionValue<T>? current = values == null ? null : option.GetValue(values);
			var subscription = new EditorOptionChangedSubscription<T>(extensibility.Host, filePath, option, current, changeHandler);
			subscription.Attach(await extensibility.Host.SubscribeEditorOptionChangesAsync(subscription.Post, cancellationToken).ConfigureAwait(false));
			return subscription;
		}

		/// <summary>
		/// Subscribes <paramref name="listener"/> to text changes of open text views whose full path matches
		/// <paramref name="filterRegex"/> (case-insensitive; null for every file). Dispose the result to stop.
		/// </summary>
		public async Task<IDisposable> SubscribeAsync(ITextViewChangedListener listener, string? filterRegex, CancellationToken cancellationToken)
		{
			if (listener == null)
				throw new ArgumentNullException(nameof(listener));
			cancellationToken.ThrowIfCancellationRequested();
			var subscription = new TextViewChangedSubscription(extensibility.Host, listener, filterRegex);
			subscription.Attach(await extensibility.Host.SubscribeTextChangesAsync(subscription.Post, cancellationToken).ConfigureAwait(false));
			return subscription;
		}

		/// <summary>
		/// Applies the edits <paramref name="buildBatch"/> adds and sets its selections, as VisualStudio.Extensibility's
		/// <c>EditAsync</c>. Edits of one document must not overlap; offsets refer to the snapshot, so edits need no
		/// adjusting for each other. A document that changed after its snapshot is not an error: the response says the
		/// batch failed (and none of its edits was applied), as VS reports it.
		/// </summary>
		/// <exception cref="ArgumentException">The batch is malformed (overlapping edits, an edited view's selection).</exception>
		public Task<EditResponse> EditAsync(Action<EditBatch> buildBatch, CancellationToken cancellationToken)
		{
			if (buildBatch == null)
				throw new ArgumentNullException(nameof(buildBatch));
			cancellationToken.ThrowIfCancellationRequested();
			var batch = new EditBatch();
			buildBatch(batch);
			var edits = batch.Edits;
			var selections = batch.Selections;
			foreach (var (view, _) in selections) {
				if (edits.Any(e => string.Equals(e.Document.FilePath, view.FilePath, StringComparison.OrdinalIgnoreCase)))
					throw new ArgumentException("A batch cannot both edit " + view.FilePath + " and set its selection.", nameof(buildBatch));
			}
			CheckOverlaps(edits);
			return ApplyThenSelectAsync(edits, selections, cancellationToken);
		}

		static void CheckOverlaps(IReadOnlyList<DocumentEdit> edits)
		{
			foreach (var group in edits.GroupBy(e => e.Document.FilePath)) {
				var ordered = group.OrderBy(e => e.Range.Start).ThenBy(e => e.Range.Length).ToArray();
				for (int i = 1; i < ordered.Length; i++) {
					var previous = ordered[i - 1].Range;
					var current = ordered[i].Range;
					// Two insertions at one offset are ambiguous; a range may not start inside the previous one.
					if (current.Start < previous.End || (current.Start == previous.Start && current.Length == 0 && previous.Length == 0))
						throw new ArgumentException($"Edits of {group.Key} overlap: {previous} and {current}.", "buildBatch");
				}
			}
		}

		async Task<EditResponse> ApplyThenSelectAsync(IReadOnlyList<DocumentEdit> edits, IReadOnlyList<(TextViewSnapshot View, IReadOnlyList<TextRange> Selections)> selections, CancellationToken cancellationToken)
		{
			var documents = new Dictionary<ITextDocumentSnapshot, TextDocumentSnapshotEditResponse>(ReferenceEqualityComparer.Instance);
			var views = new Dictionary<ITextViewSnapshot, TextViewEditResponse>(ReferenceEqualityComparer.Instance);
			var edited = edits.Select(e => e.Document).Distinct<TextDocumentSnapshot>(ReferenceEqualityComparer.Instance).ToArray();
			if (edits.Count > 0) {
				try {
					await extensibility.Host.ApplyEditsAsync(edits, cancellationToken).ConfigureAwait(false);
				} catch (DocumentChangedException ex) {
					// The host applies all of a batch or none of it.
					foreach (TextDocumentSnapshot document in edited)
						documents[document] = new TextDocumentSnapshotEditResponse(null, EditResult.Failed);
					foreach (var (view, _) in selections)
						views[view] = new TextViewEditResponse(null, EditResult.Failed);
					return new EditResponse(false, ex.Message, documents, views);
				}
				foreach (TextDocumentSnapshot document in edited)
					documents[document] = new TextDocumentSnapshotEditResponse(await AfterAsync(document.FilePath, cancellationToken).ConfigureAwait(false), EditResult.Applied);
			}
			bool succeeded = true;
			string message = string.Empty;
			foreach (var (view, ranges) in selections) {
				try {
					await extensibility.Host.SetSelectionAsync(view.FilePath, view.Document.Text, ranges, cancellationToken).ConfigureAwait(false);
				} catch (DocumentChangedException ex) {
					views[view] = new TextViewEditResponse(null, EditResult.Failed);
					succeeded = false;
					message = ex.Message;
					continue;
				}
				views[view] = new TextViewEditResponse(await extensibility.Host.GetTextViewAsync(view.FilePath, cancellationToken).ConfigureAwait(false), EditResult.Applied);
			}
			return new EditResponse(succeeded, message, documents, views);
		}

		async Task<TextDocumentSnapshot?> AfterAsync(string path, CancellationToken cancellationToken)
		{
			try {
				return await TextDocumentSnapshot.ReadAsync(extensibility.Host, path, cancellationToken).ConfigureAwait(false);
			} catch (System.IO.IOException) {
				// A document closed and deleted right after the edit has no text to report.
				return null;
			}
		}
	}

	/// <summary>Describes a <see cref="TextViewExtension"/>; read at build time from an uninitialized instance.</summary>
	public sealed class TextViewExtensionConfiguration
	{
		static readonly Regex ExtensionPattern = new(@"^\.[A-Za-z0-9_+\-]+$", RegexOptions.CultureInvariant);

		/// <param name="extensions">The file name extensions, with their dot, of the documents it attaches to; none for every document.</param>
		public TextViewExtensionConfiguration(params string[] extensions)
		{
			if (extensions == null || extensions.Any(e => e == null || !ExtensionPattern.IsMatch(e)))
				throw new ArgumentException("A text view extension's file name extensions start with a dot, such as \".cs\".", nameof(extensions));
			Extensions = extensions.ToArray();
		}

		public IReadOnlyList<string> Extensions { get; }

		/// <summary>
		/// More documents it attaches to, as VisualStudio.Extensibility's <c>AppliesTo</c>: a document matching any filter
		/// here, or any of <see cref="Extensions"/>. With neither, it attaches to every document.
		/// </summary>
		public IReadOnlyList<DocumentFilter> AppliesTo { get; init; } = Array.Empty<DocumentFilter>();
	}

	/// <summary>
	/// Which documents a <see cref="TextViewExtensionConfiguration"/> applies to, as VisualStudio.Extensibility's
	/// <c>DocumentFilter</c>: the documents of a file type, or the files a glob pattern matches.
	/// </summary>
	public sealed class DocumentFilter
	{
		DocumentFilter(IReadOnlyList<string> extensions, string? fileNamePattern, bool relativePath)
		{
			Extensions = extensions;
			FileNamePattern = fileNamePattern;
			RelativePath = relativePath;
		}

		/// <summary>
		/// For a glob pattern: true when it matches the end of a file's path (any folders before it), false when it must
		/// match the whole full path. False for a file type.
		/// </summary>
		public bool RelativePath { get; }

		/// <summary>The file name extensions it matches, with their dot; empty for a glob pattern.</summary>
		public IReadOnlyList<string> Extensions { get; }

		/// <summary>For a glob pattern: the regular expression the file's full path (with '/' separators) must match, case-insensitive.</summary>
		public string? FileNamePattern { get; }

		/// <summary>
		/// The documents of a file type the extension declares (a [Contribution] <see cref="Documents.FileType"/>, VS's
		/// document type): its extensions.
		/// </summary>
		public static DocumentFilter FromDocumentType(Documents.FileType fileType) =>
			new DocumentFilter((fileType ?? throw new ArgumentNullException(nameof(fileType))).Extensions, null, false);

		/// <summary>
		/// The files a glob pattern matches: <c>*</c> is any part of a name, <c>?</c> one character and <c>**/</c> any folders,
		/// such as <c>**/*.Designer.cs</c> or <c>*.md</c>. The pattern matches the end of the file's full path, so
		/// <c>docs/*.md</c> is a <c>.md</c> file in any folder named <c>docs</c>; case is ignored.
		/// </summary>
		public static DocumentFilter FromGlobPattern(string glob)
		{
			if (string.IsNullOrWhiteSpace(glob))
				throw new ArgumentException("A glob pattern is required.", nameof(glob));
			return FromGlobPattern(glob, !glob.Replace('\\', '/').StartsWith("/", StringComparison.Ordinal));
		}

		/// <summary>
		/// The files a glob pattern matches, as VisualStudio.Extensibility's <c>FromGlobPattern(pattern, relativePath)</c>:
		/// with <paramref name="relativePath"/> the pattern matches the end of the path as in
		/// <see cref="FromGlobPattern(string)"/>; without it the pattern must match the whole full path (with '/'
		/// separators), such as <c>/home/me/notes/**/*.md</c>.
		/// </summary>
		public static DocumentFilter FromGlobPattern(string glob, bool relativePath)
		{
			if (string.IsNullOrWhiteSpace(glob))
				throw new ArgumentException("A glob pattern is required.", nameof(glob));
			string normalized = glob.Replace('\\', '/');
			// "*.rs" or "**/*.rs" (any folder) names files by extension alone.
			Match byExtension = Regex.Match(normalized, @"^(\*\*/)?\*(\.[A-Za-z0-9_+\-]+)$", RegexOptions.CultureInvariant);
			return new DocumentFilter(Array.Empty<string>(), GlobToRegex(normalized, relativePath), relativePath) {
				GlobExtension = relativePath && byExtension.Success ? byExtension.Groups[2].Value : null,
			};
		}

		/// <summary>The extension, with its dot, of a relative glob that matches files by extension alone (<c>**/*.rs</c>); otherwise null.</summary>
		internal string? GlobExtension { get; private init; }

		static string GlobToRegex(string glob, bool relativePath)
		{
			var pattern = new System.Text.StringBuilder(!relativePath || glob.StartsWith("/", StringComparison.Ordinal) ? "^" : "(^|/)");
			for (int i = 0; i < glob.Length; i++) {
				char c = glob[i];
				if (string.CompareOrdinal(glob, i, "**/", 0, 3) == 0) {
					pattern.Append("(.*/)?");
					i += 2;
				} else if (c == '*' && i + 1 < glob.Length && glob[i + 1] == '*') {
					pattern.Append(".*");
					i++;
				} else if (c == '*') {
					pattern.Append("[^/]*");
				} else if (c == '?') {
					pattern.Append("[^/]");
				} else {
					pattern.Append(Regex.Escape(c.ToString()));
				}
			}
			return pattern.Append('$').ToString();
		}
	}

	/// <summary>
	/// Attached to each text editor the IDE opens (on the documents <see cref="TextViewExtensionConfiguration"/> names), and
	/// detached when it closes or its file is renamed ([Contribution]). Only for an extension with
	/// <see cref="OpenDevelop.Extensibility.ExtensionConfiguration.RequiresInProcessHosting"/>: the IDE creates one instance per editor with the
	/// public parameterless constructor, and hands it the editor as an <see cref="IServiceProvider"/> whose services are the
	/// IDE's own editor objects (in OpenDevelop, <c>ITextEditor</c> and AvalonEdit's <c>TextArea</c>).
	/// </summary>
	public abstract class TextViewExtension
	{
		/// <summary>Which documents it attaches to; by default every document.</summary>
		public virtual TextViewExtensionConfiguration TextViewExtensionConfiguration => new();

		/// <summary>Called on the UI thread when the editor opens.</summary>
		public abstract void Attach(IServiceProvider textView);

		/// <summary>Called on the UI thread when the editor closes or is reattached for a new file name.</summary>
		public abstract void Detach();
	}
}

namespace OpenDevelop.Extensibility
{
	using OpenDevelop.Extensibility.Editor;

	public static class EditorExtensibilityExtensions
	{
		/// <summary>The editor area of the IDE API.</summary>
		public static EditorExtensibility Editor(this OpenDevelopExtensibility extensibility)
		{
			if (extensibility == null)
				throw new ArgumentNullException(nameof(extensibility));
			return new EditorExtensibility(extensibility);
		}
	}
}
