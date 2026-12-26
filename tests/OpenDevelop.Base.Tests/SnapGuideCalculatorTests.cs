using ICSharpCode.SharpDevelop.Designer.Presentation;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class SnapGuideCalculatorTests
{
	[Fact]
	public void RasterGrid_SnapsMoveToNearestDesignCoordinate()
	{
		var snapped = RasterGridCalculator.SnapMove(11, 29, 7, 2, 20);

		Assert.Equal(9, snapped.DX);
		Assert.Equal(11, snapped.DY);
	}

	[Theory]
	[InlineData("se", 9, 11)] // right 41 + 7 and bottom 59 + 13 go to 50 and 70
	[InlineData("nw", 9, 11)] // left 11 + 7 and top 29 + 13 go to 20 and 40
	[InlineData("e", 9, 13)]
	[InlineData("s", 7, 11)]
	public void RasterGrid_SnapsTheEdgesThatAResizeDrags(string handle, double dx, double dy)
	{
		Assert.Equal((dx, dy), RasterGridCalculator.SnapResize(11, 29, 30, 30, handle, 7, 13, 10));
	}

	[Fact]
	public void RasterGrid_InvalidCellSizeLeavesMoveUntouched()
	{
		var snapped = RasterGridCalculator.SnapMove(11, 29, 7.5, -2.5, 0);

		Assert.Equal(7.5, snapped.DX);
		Assert.Equal(-2.5, snapped.DY);
	}

	[Fact]
	public void RequireOverlap_DoesNotSnapToAnUnrelatedRow()
	{
		var result = SnapGuideCalculator.ApplySnap(
			(0, 0, 10, 10), 91, 0,
			new[] { (100d, 100d, 10d, 10d) }, requireOverlap: true);

		Assert.Equal(91, result.DX);
		Assert.DoesNotContain(result.Guides, guide => guide.IsVertical);
	}

	[Fact]
	public void RequireOverlap_SnapsToTheNearestOverlappingSiblingEdge()
	{
		var result = SnapGuideCalculator.ApplySnap(
			(0, 0, 10, 10), 91, 0,
			new[] { (100d, 5d, 10d, 10d), (99d, 100d, 10d, 10d) }, requireOverlap: true);

		Assert.Equal(90, result.DX);
		Assert.Contains(result.Guides, guide => guide is (true, 100));
	}

	[Fact]
	public void SnapEdge_UsesOnlyTheActiveResizeEdgeAndOverlappingSiblings()
	{
		var result = SnapGuideCalculator.SnapEdge(
			vertical: true, position: 101, orthogonalStart: 0, orthogonalEnd: 10,
			siblingBounds: new[] { (100d, 5d, 10d, 10d), (99d, 100d, 10d, 10d) });

		Assert.Equal(-1, result.Correction);
		Assert.Equal(100, result.Guide);
	}

	[Fact]
	public void Baseline_SnapsOnlyToAnotherBaseline()
	{
		var result = SnapGuideCalculator.ApplySnap(
			(0, 0, 40, 20), 0, 101,
			new[] { new SnapGuideCalculator.Target(0, 100, 40, 20, BaselineOffset: 12) },
			ownBaselineOffset: 10, requireOverlap: true);

		Assert.Equal(102, result.DY);
		Assert.Contains(result.Guides, guide => guide is (false, 112));
	}

	[Fact]
	public void Baseline_DoesNotSnapToSiblingEdges()
	{
		var result = SnapGuideCalculator.ApplySnap(
			(0, 0, 40, 20), 0, 86,
			new[] { new SnapGuideCalculator.Target(0, 100, 40, 20) },
			ownBaselineOffset: 10, tolerance: 2, requireOverlap: true);

		Assert.Equal(86, result.DY);
		Assert.DoesNotContain(result.Guides, guide => !guide.IsVertical);
	}

	[Fact]
	public void Baseline_OutOfRangeFallsBackToNearestBoxEdge()
	{
		var result = SnapGuideCalculator.ApplySnap(
			(0, 0, 40, 20), 0, 95,
			new[] { new SnapGuideCalculator.Target(0, 100, 40, 20, BaselineOffset: 30) },
			ownBaselineOffset: 10, tolerance: 8, requireOverlap: true);

		Assert.Equal(100, result.DY);
		Assert.Contains(result.Guides, guide => guide is (false, 100));
	}

	[Fact]
	public void RequireOverlap_UsesTheAcceptedVerticalCorrectionForHorizontalGuides()
	{
		var result = SnapGuideCalculator.ApplySnap(
			(0, 0, 10, 10), 112, 85,
			new[] { (105d, 90d, 0d, 10d), (106d, 100d, 4d, 10d) },
			requireOverlap: true);

		Assert.Equal(105, result.DX);
		Assert.Contains(result.Guides, guide => guide is (true, 105));
		Assert.Contains(result.Guides, guide => guide is (false, 100));
	}
}
