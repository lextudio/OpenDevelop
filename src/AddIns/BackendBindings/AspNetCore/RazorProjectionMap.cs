using System;
using System.Collections.Generic;
using System.Linq;

namespace ICSharpCode.AspNetCore;

/// <summary>Zero-based UTF-16 LSP position. It intentionally does not use editor line/column types.</summary>
public readonly struct RazorLspPosition : IEquatable<RazorLspPosition>
{
	public RazorLspPosition(int line, int character)
	{
		if (line < 0) throw new ArgumentOutOfRangeException(nameof(line));
		if (character < 0) throw new ArgumentOutOfRangeException(nameof(character));
		Line = line;
		Character = character;
	}

	public int Line { get; }
	public int Character { get; }
	public bool Equals(RazorLspPosition other) => Line == other.Line && Character == other.Character;
	public override bool Equals(object obj) => obj is RazorLspPosition other && Equals(other);
	public override int GetHashCode() => HashCode.Combine(Line, Character);
}

/// <summary>A half-open LSP range in one document.</summary>
public readonly struct RazorLspRange
{
	public RazorLspRange(RazorLspPosition start, RazorLspPosition end)
	{
		Start = start;
		End = end;
	}

	public RazorLspPosition Start { get; }
	public RazorLspPosition End { get; }
}

/// <summary>
/// A contiguous piece of generated C# or HTML which maps one-to-one to a contiguous physical
/// Razor source segment. Offsets are UTF-16 code-unit offsets, matching both .NET strings and
/// LSP's default position encoding.
/// </summary>
public readonly struct RazorProjectionSegment
{
	public RazorProjectionSegment(int sourceStart, int generatedStart, int length)
	{
		if (sourceStart < 0) throw new ArgumentOutOfRangeException(nameof(sourceStart));
		if (generatedStart < 0) throw new ArgumentOutOfRangeException(nameof(generatedStart));
		if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
		if (length > int.MaxValue - sourceStart || length > int.MaxValue - generatedStart)
			throw new ArgumentOutOfRangeException(nameof(length));
		SourceStart = sourceStart;
		GeneratedStart = generatedStart;
		Length = length;
	}

	public int SourceStart { get; }
	public int GeneratedStart { get; }
	public int Length { get; }
	public int SourceEnd => SourceStart + Length;
	public int GeneratedEnd => GeneratedStart + Length;
}

/// <summary>
/// Maps ranges returned for a generated Razor projection back to its physical document.
/// A result spanning two segments is rejected rather than guessed: applying generated offsets to
/// physical text is the corruption class this boundary exists to prevent.
/// </summary>
public sealed class RazorProjectionMap
{
	public static string ProjectionUri(string documentUri)
	{
		if (!Uri.TryCreate(documentUri, UriKind.Absolute, out var source) || !source.IsFile) throw new ArgumentException("A local file URI is required.", nameof(documentUri));
		return new UriBuilder(source) { Path = Uri.UnescapeDataString(source.AbsolutePath) + ".__razor.html" }.Uri.AbsoluteUri;
	}
	readonly RazorProjectionSegment[] segments;

	public RazorProjectionMap(IEnumerable<RazorProjectionSegment> segments)
	{
		if (segments == null) throw new ArgumentNullException(nameof(segments));
		this.segments = segments.OrderBy(segment => segment.GeneratedStart).ToArray();
		for (var i = 1; i < this.segments.Length; i++) {
			if (this.segments[i - 1].GeneratedEnd > this.segments[i].GeneratedStart)
				throw new ArgumentException("Generated projection segments overlap.", nameof(segments));
		}
		foreach (var orderedBySource in this.segments.OrderBy(segment => segment.SourceStart).Zip(
			this.segments.OrderBy(segment => segment.SourceStart).Skip(1), (first, second) => (first, second))) {
			if (orderedBySource.first.SourceEnd > orderedBySource.second.SourceStart)
				throw new ArgumentException("Physical Razor source segments overlap.", nameof(segments));
		}
	}

	public IReadOnlyList<RazorProjectionSegment> Segments => segments;

	/// <summary>Maps a generated range only when both endpoints belong to the same projection segment.</summary>
	public bool TryMapGeneratedRangeToSource(RazorLspRange generatedRange, string generatedText,
		string sourceText, out RazorLspRange sourceRange)
	{
		sourceRange = default;
		if (generatedText == null) throw new ArgumentNullException(nameof(generatedText));
		if (sourceText == null) throw new ArgumentNullException(nameof(sourceText));
		if (!TryGetOffset(generatedText, generatedRange.Start, out var generatedStart)
			|| !TryGetOffset(generatedText, generatedRange.End, out var generatedEnd)
			|| generatedEnd < generatedStart)
			return false;

		var segment = segments.FirstOrDefault(candidate =>
			generatedStart >= candidate.GeneratedStart && generatedEnd <= candidate.GeneratedEnd);
		if (segment.Length == 0 && !segments.Any(candidate =>
			generatedStart >= candidate.GeneratedStart && generatedEnd <= candidate.GeneratedEnd))
			return false;

		var sourceStart = segment.SourceStart + generatedStart - segment.GeneratedStart;
		var sourceEnd = segment.SourceStart + generatedEnd - segment.GeneratedStart;
		if (sourceEnd > sourceText.Length || IsInvalidBoundary(sourceText, sourceStart)
			|| IsInvalidBoundary(sourceText, sourceEnd))
			return false;
		sourceRange = new RazorLspRange(ToPosition(sourceText, sourceStart), ToPosition(sourceText, sourceEnd));
		return true;
	}

	static bool TryGetOffset(string text, RazorLspPosition position, out int offset)
	{
		offset = 0;
		var line = 0;
		var index = 0;
		while (line < position.Line && index < text.Length) {
			if (IsLineBreak(text, index, out var length)) line++;
			index += length;
		}
		if (line != position.Line) return false;
		var lineEnd = index;
		while (lineEnd < text.Length && text[lineEnd] != '\n' && text[lineEnd] != '\r') lineEnd++;
		if (position.Character > lineEnd - index) return false;
		offset = index + position.Character;
		return !IsBetweenSurrogatePair(text, offset);
	}

	static RazorLspPosition ToPosition(string text, int offset)
	{
		var line = 0;
		var lineStart = 0;
		for (var index = 0; index < offset;) {
			if (IsLineBreak(text, index, out var length)) {
				line++;
				lineStart = index + length;
			}
			index += length;
		}
		return new RazorLspPosition(line, Math.Max(0, offset - lineStart));
	}

	/// <summary>LSP line terminators are "\n", "\r\n" and a lone "\r"; <paramref name="length"/> is how many chars to skip.</summary>
	static bool IsLineBreak(string text, int index, out int length)
	{
		length = 1;
		if (text[index] == '\n') return true;
		if (text[index] != '\r') return false;
		if (index + 1 < text.Length && text[index + 1] == '\n') length = 2;
		return true;
	}

	static bool IsBetweenSurrogatePair(string text, int offset) => offset > 0 && offset < text.Length
		&& char.IsHighSurrogate(text[offset - 1]) && char.IsLowSurrogate(text[offset]);

	static bool IsInvalidBoundary(string text, int offset) => IsBetweenSurrogatePair(text, offset)
		|| (offset > 0 && offset < text.Length && text[offset - 1] == '\r' && text[offset] == '\n');
}
