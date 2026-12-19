using System.Collections.Generic;
using System.Linq;
using ICSharpCode.AvalonEdit.AddIn;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// New semantic tokens, links and hints redraw only the lines they change; a line these miss keeps old colours.
/// </summary>
public sealed class RedrawnLinesTests
{
	static long Signature(params long[] values)
		=> values.Aggregate(LineSignatureMap<string>.Empty, LineSignatureMap<string>.Add);

	[Fact]
	public void OnlyALineDrawnWithAnotherSignatureIsChanged()
	{
		var map = new LineSignatureMap<string>();
		map.Record("a", Signature(1, 2));
		map.Record("b", Signature(3));
		map.Record("c", LineSignatureMap<string>.Empty);

		var changed = map.TakeChanged(line => line == "b" ? Signature(4) : line == "a" ? Signature(1, 2) : LineSignatureMap<string>.Empty);

		Assert.Equal(new[] { "b" }, changed);
		// The changed line is drawn again, which records it again.
		Assert.Equal(2, map.Count);
	}

	[Fact]
	public void ALineThatIsNoLongerShownIsForgottenAndNotChanged()
	{
		var map = new LineSignatureMap<string>();
		map.Record("a", Signature(1));
		map.Record("b", Signature(1));

		var changed = map.TakeChanged(line => line == "a" ? null : Signature(1));

		Assert.Empty(changed);
		Assert.Equal(1, map.Count);
	}

	[Fact]
	public void ALineDrawnAgainIsComparedWithItsLastSignature()
	{
		var map = new LineSignatureMap<string>();
		map.Record("a", Signature(1));
		map.Record("a", Signature(2));

		Assert.Empty(map.TakeChanged(_ => Signature(2)));
		Assert.Equal(new[] { "a" }, map.TakeChanged(_ => Signature(1)));
	}

	[Fact]
	public void TheOrderAndTheValuesOfASignatureCount()
	{
		Assert.NotEqual(Signature(1, 2), Signature(2, 1));
		Assert.NotEqual(Signature(1), Signature(1, 0));
		Assert.NotEqual(LineSignatureMap<string>.Empty, Signature(0));
		Assert.Equal(Signature(5, 6), Signature(5, 6));
	}

	[Fact]
	public void PastTheLimitTheMapOverflowsUntilTheNextTake()
	{
		var map = new LineSignatureMap<string>(limit: 2);
		map.Record("a", 1);
		map.Record("b", 1);
		map.Record("a", 2);
		Assert.False(map.Overflowed);

		map.Record("c", 1);

		Assert.True(map.Overflowed);
		Assert.Equal(0, map.Count);
		map.Record("d", 1);
		Assert.Equal(0, map.Count);

		Assert.Empty(map.TakeChanged(_ => 1));
		Assert.False(map.Overflowed);
		map.Record("e", 1);
		Assert.Equal(1, map.Count);
	}

	[Fact]
	public void TheSameDecorationsDifferNowhere()
	{
		var items = new[] { (10, "x"), (20, "y") };

		Assert.Empty(DecorationDifference.ChangedOffsets(items, items.Reverse()));
	}

	[Fact]
	public void AnAddedARemovedAndAChangedDecorationDifferAtTheirOffsets()
	{
		var before = new[] { (10, "kept"), (20, "removed"), (30, "old text") };
		var after = new[] { (10, "kept"), (30, "new text"), (40, "added") };

		var changed = DecorationDifference.ChangedOffsets(before, after);

		Assert.Equal(new[] { 20, 30, 30, 40 }, changed.OrderBy(offset => offset));
	}

	[Fact]
	public void ADecorationThatMovedDiffersAtBothOffsets()
	{
		var changed = DecorationDifference.ChangedOffsets(new[] { (10, "x") }, new[] { (12, "x") });

		Assert.Equal(new[] { 10, 12 }, changed.OrderBy(offset => offset));
	}
}
