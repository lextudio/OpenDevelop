// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

public sealed class RenderScaleTests
{
	[Theory]
	[InlineData(0.25, 1)]
	[InlineData(1, 1)]
	[InlineData(1.005, 1)]
	[InlineData(1.25, 2)]
	[InlineData(2, 2)]
	[InlineData(2.2, 3)]
	[InlineData(16, 4)]
	public void AZoomNeedsWholePixels(double zoom, int scale) => Assert.Equal(scale, DesignerRenderScale.ForZoom(zoom));

	[Theory]
	[InlineData(4, 800, 600, 4)]
	[InlineData(0, 800, 600, 1)]
	// 64 MB at the most, and no side that a GPU does not take.
	[InlineData(4, 1920, 1080, 2)]
	[InlineData(4, 300, 3000, 2)]
	[InlineData(4, 9000, 9000, 1)]
	public void ALargeDesignHasFewerPixels(int wanted, int width, int height, int scale) => Assert.Equal(scale, DesignerRenderScale.ForSize(wanted, width, height));
}
