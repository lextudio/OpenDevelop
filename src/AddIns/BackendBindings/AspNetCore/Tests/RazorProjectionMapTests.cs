using ICSharpCode.AspNetCore;
using Xunit;

namespace AspNetCore.Tests;

public sealed class RazorProjectionMapTests
{
	[Fact]
	public void ProjectionUriPreservesPosixFileUri()
	{
		Assert.Equal("file:///Users/test/Page.razor.__razor.html", RazorProjectionMap.ProjectionUri("file:///Users/test/Page.razor"));
	}
	[Fact]
	public void ProjectionUriPreservesEscapedPath()
	{
		Assert.Equal("file:///Users/John%20Smith/Page.razor.__razor.html", RazorProjectionMap.ProjectionUri("file:///Users/John%20Smith/Page.razor"));
	}
	[Fact]
	public void RejectsOverflowAndMappingsInsideCrLf()
	{
		Assert.Throws<ArgumentOutOfRangeException>(() => new RazorProjectionSegment(int.MaxValue, 0, 1));
		var map = new RazorProjectionMap(new[] { new RazorProjectionSegment(1, 0, 1) });
		Assert.False(map.TryMapGeneratedRangeToSource(
			new RazorLspRange(new RazorLspPosition(0, 0), new RazorLspPosition(0, 0)), "x", "\r\n", out _));
	}
	[Fact]
	public void MapsOneContiguousGeneratedRangeUsingUtf16Positions()
	{
		const string source = "<p>😀</p>\n@code { var answer = 42; }";
		const string generated = "prefix var answer = 42; suffix";
		var sourceStart = source.IndexOf("var answer", StringComparison.Ordinal);
		var generatedStart = generated.IndexOf("var answer", StringComparison.Ordinal);
		var map = new RazorProjectionMap(new[] { new RazorProjectionSegment(sourceStart, generatedStart, "var answer = 42;".Length) });

		Assert.True(map.TryMapGeneratedRangeToSource(
			new RazorLspRange(new RazorLspPosition(0, generatedStart), new RazorLspPosition(0, generatedStart + 10)),
			generated, source, out var mapped));
		Assert.Equal(1, mapped.Start.Line);
		Assert.Equal(sourceStart - source.LastIndexOf('\n') - 1, mapped.Start.Character);
		Assert.Equal(mapped.Start.Character + 10, mapped.End.Character);
	}

	[Fact]
	public void RejectsRangesCrossingGeneratedProjectionSegments()
	{
		var map = new RazorProjectionMap(new[] {
			new RazorProjectionSegment(0, 0, 3),
			new RazorProjectionSegment(10, 8, 3)
		});

		Assert.False(map.TryMapGeneratedRangeToSource(
			new RazorLspRange(new RazorLspPosition(0, 2), new RazorLspPosition(0, 9)),
			"abc-----def", "abc.......def", out _));
	}

	[Fact]
	public void RejectsOffsetsInsideASurrogatePair()
	{
		var map = new RazorProjectionMap(new[] { new RazorProjectionSegment(0, 0, 4) });

		Assert.False(map.TryMapGeneratedRangeToSource(
			new RazorLspRange(new RazorLspPosition(0, 1), new RazorLspPosition(0, 2)),
			"😀xy", "😀xy", out _));
	}

	[Fact]
	public void RejectsOverlappingSourceOrGeneratedSegments()
	{
		Assert.Throws<ArgumentException>(() => new RazorProjectionMap(new[] {
			new RazorProjectionSegment(0, 0, 3), new RazorProjectionSegment(3, 2, 3)
		}));
		Assert.Throws<ArgumentException>(() => new RazorProjectionMap(new[] {
			new RazorProjectionSegment(0, 0, 3), new RazorProjectionSegment(2, 5, 3)
		}));
	}

	[Theory]
	[InlineData("a\rb\rc")]
	[InlineData("a\r\nb\r\nc")]
	[InlineData("a\nb\nc")]
	public void CountsEveryLspLineTerminatorKind(string text)
	{
		var offset = text.IndexOf('c');
		var map = new RazorProjectionMap(new[] { new RazorProjectionSegment(offset, 0, 1) });

		Assert.True(map.TryMapGeneratedRangeToSource(
			new RazorLspRange(new RazorLspPosition(0, 0), new RazorLspPosition(0, 1)), "c", text, out var mapped));
		Assert.Equal(2, mapped.Start.Line);
		Assert.Equal(0, mapped.Start.Character);
		var generated = "x" + (text.Contains("\r\n") ? "\r\n" : text.Contains('\r') ? "\r" : "\n") + "c";
		var map2 = new RazorProjectionMap(new[] { new RazorProjectionSegment(offset, 2 + (text.Contains("\r\n") ? 1 : 0), 1) });
		Assert.True(map2.TryMapGeneratedRangeToSource(
			new RazorLspRange(new RazorLspPosition(1, 0), new RazorLspPosition(1, 1)), generated, text, out var mapped2));
		Assert.Equal(2, mapped2.Start.Line);
	}
}
