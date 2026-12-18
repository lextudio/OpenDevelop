using System;
using System.Collections.Generic;
using System.Linq;
using ICSharpCode.AvalonEdit.AddIn;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The semantic colorizer asks this index which tokens can touch a line; a token it misses stays uncoloured.
/// </summary>
public sealed class TokenRangeIndexTests
{
	static List<int> Overlapping((int Start, int End)[] tokens, int rangeStart, int rangeEnd)
	{
		var index = TokenRangeIndex.Create(tokens.Select(token => token.End).ToArray());
		var found = new List<int>();
		for (int i = index.FirstEndingAfter(rangeStart); i < tokens.Length && tokens[i].Start < rangeEnd; i++) {
			if (Math.Max(rangeStart, tokens[i].Start) < Math.Min(rangeEnd, tokens[i].End))
				found.Add(i);
		}
		return found;
	}

	static List<int> Expected((int Start, int End)[] tokens, int rangeStart, int rangeEnd)
	{
		var found = new List<int>();
		for (int i = 0; i < tokens.Length; i++) {
			if (Math.Max(rangeStart, tokens[i].Start) < Math.Min(rangeEnd, tokens[i].End))
				found.Add(i);
		}
		return found;
	}

	[Fact]
	public void Empty_index_finds_nothing()
	{
		Assert.Equal(0, TokenRangeIndex.Empty.FirstEndingAfter(0));
		Assert.Equal(0, TokenRangeIndex.Create(ReadOnlySpan<int>.Empty).FirstEndingAfter(100));
	}

	[Fact]
	public void Finds_a_long_token_that_starts_far_before_the_range()
	{
		// An inactive #if region covers many lines and holds shorter tokens that end before the range.
		var tokens = new[] { (0, 1000), (10, 20), (30, 40), (500, 510), (1200, 1210) };
		Assert.Equal(new[] { 0, 3 }, Overlapping(tokens, 490, 520));
		Assert.Equal(new[] { 0 }, Overlapping(tokens, 600, 700));
		Assert.Empty(Overlapping(tokens, 1000, 1200));
		Assert.Equal(new[] { 4 }, Overlapping(tokens, 1200, 1300));
	}

	[Fact]
	public void A_token_that_only_touches_the_range_is_left_out()
	{
		var tokens = new[] { (0, 10), (10, 20), (20, 30) };
		Assert.Equal(new[] { 1 }, Overlapping(tokens, 10, 20));
		Assert.Empty(Overlapping(tokens, 10, 10));
	}

	[Fact]
	public void Matches_a_full_scan_for_overlapping_and_nested_tokens()
	{
		var random = new Random(20261218);
		for (int round = 0; round < 200; round++) {
			int count = random.Next(0, 60);
			var tokens = new (int Start, int End)[count];
			for (int i = 0; i < count; i++) {
				int start = random.Next(0, 400);
				tokens[i] = (start, start + random.Next(1, random.Next(2, 120)));
			}
			// Ordered by start; equal starts keep their order, as the colorizer's stable sort does.
			tokens = tokens.OrderBy(token => token.Start).ToArray();
			for (int query = 0; query < 40; query++) {
				int rangeStart = random.Next(0, 520);
				int rangeEnd = rangeStart + random.Next(0, 80);
				Assert.Equal(Expected(tokens, rangeStart, rangeEnd), Overlapping(tokens, rangeStart, rangeEnd));
			}
		}
	}

	[Fact]
	public void Reports_whether_the_start_offsets_are_ordered()
	{
		Assert.True(TokenRangeIndex.IsOrdered(ReadOnlySpan<int>.Empty));
		Assert.True(TokenRangeIndex.IsOrdered(new[] { 1, 1, 2, 5 }));
		Assert.False(TokenRangeIndex.IsOrdered(new[] { 1, 3, 2 }));
	}
}
