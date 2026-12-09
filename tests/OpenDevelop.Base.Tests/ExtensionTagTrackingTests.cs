using System;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Remoting;
using Xunit;

namespace OpenDevelop.Base.Tests;

// VS's TrackingTextRange: tags a tagger computed for a text the user has edited since move to the current text by their
// tracking modes, instead of being dropped.
public class ExtensionTagTrackingTests
{
	static TextMarkerTag Tag(int start, int length, TextRangeTrackingMode mode)
		=> new TextMarkerTag(new TextRange(start, length), TextMarkerKind.Error, "tip") with { TrackingMode = mode };

	[Fact]
	public void Translate_MovesEachEdgeAsItsTrackingModeSays()
	{
		// "abcdef": the tags cover "cd" (2..4); "XY" is typed at 2 and "Z" at 6 (the range's end, after the first edit).
		var changes = new[] { new TextChangeEventArgs(2, "", "XY"), new TextChangeEventArgs(6, "", "Z") };
		var tags = new[] {
			Tag(2, 2, TextRangeTrackingMode.EdgeExclusive),
			Tag(2, 2, TextRangeTrackingMode.EdgeInclusive),
			Tag(2, 2, TextRangeTrackingMode.EdgePositive),
			Tag(2, 2, TextRangeTrackingMode.EdgeNegative),
		};
		var moved = ExtensionTextViewTagger.Translate(tags, changes);
		Assert.Equal(new TextRange(4, 2), moved[0].Range);
		Assert.Equal(new TextRange(2, 5), moved[1].Range);
		Assert.Equal(new TextRange(4, 3), moved[2].Range);
		Assert.Equal(new TextRange(2, 4), moved[3].Range);
		Assert.All(moved, t => Assert.Equal(("tip", TextMarkerKind.Error), (t.ToolTip, t.Kind)));
		Assert.Equal(TextRangeTrackingMode.EdgeInclusive, moved[1].TrackingMode);
	}

	[Fact]
	public void Translate_CollapsesARangeWhoseTextWasDeleted_AndKeepsAnUnmovedTag()
	{
		var tag = Tag(2, 2, TextRangeTrackingMode.EdgeExclusive);
		var moved = ExtensionTextViewTagger.Translate(new[] { tag }, new[] { new TextChangeEventArgs(1, "bcde", "") });
		Assert.Equal(new TextRange(1, 0), moved[0].Range);
		var untouched = ExtensionTextViewTagger.Translate(new[] { tag }, new[] { new TextChangeEventArgs(10, "", "x") });
		Assert.Equal(tag, untouched[0]);
	}

	[Fact]
	public void TrackingMode_CrossesTheProcessBoundary()
	{
		Assert.Equal(TextRangeTrackingMode.EdgePositive, RemoteTextMarkerTag.From(Tag(0, 1, TextRangeTrackingMode.EdgePositive)).ToTag().TrackingMode);
		var exclusive = RemoteTextMarkerTag.From(Tag(0, 1, TextRangeTrackingMode.EdgeExclusive));
		Assert.Null(exclusive.TrackingMode);
		Assert.Equal(TextRangeTrackingMode.EdgeExclusive, exclusive.ToTag().TrackingMode);
	}

	[Fact]
	public void Range_StaysValid_WhenATagIsMoved()
	{
		var tag = Tag(0, 1, TextRangeTrackingMode.EdgeExclusive);
		Assert.Equal(new TextRange(3, 2), (tag with { Range = new TextRange(3, 2) }).Range);
		Assert.Throws<ArgumentOutOfRangeException>(() => tag with { Range = new TextRange(-1, 2) });
	}
}
