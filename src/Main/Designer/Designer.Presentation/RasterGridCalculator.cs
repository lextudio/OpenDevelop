using System;

namespace ICSharpCode.SharpDevelop.Designer.Presentation;

/// <summary>
/// Pure design-coordinate raster placement. The canvas uses this only when a backend opts into
/// grid snapping; drawing gridlines alone must never silently change a user's drag result.
/// </summary>
public static class RasterGridCalculator
{
	/// <summary>Returns the correction which places a proposed move on the nearest grid crossing.
	/// A non-positive <paramref name="cellSize"/> disables snapping.</summary>
	public static (double DX, double DY) SnapMove(double startX, double startY, double deltaX, double deltaY, double cellSize)
	{
		if (cellSize <= 0 || double.IsNaN(cellSize) || double.IsInfinity(cellSize))
			return (deltaX, deltaY);
		return (Snap(startX + deltaX, cellSize) - startX, Snap(startY + deltaY, cellSize) - startY);
	}

	/// <summary>Returns the correction which places the edges that <paramref name="handle"/> drags ("e", "nw" and so on)
	/// on the nearest grid lines. The other edges stay where they are.</summary>
	public static (double DX, double DY) SnapResize(double x, double y, double width, double height, string handle,
		double deltaX, double deltaY, double cellSize)
	{
		var edgeX = handle.Contains('e') ? x + width : x;
		var edgeY = handle.Contains('s') ? y + height : y;
		var snapped = SnapMove(edgeX, edgeY, deltaX, deltaY, cellSize);
		return (handle.Contains('e') || handle.Contains('w') ? snapped.DX : deltaX,
			handle.Contains('n') || handle.Contains('s') ? snapped.DY : deltaY);
	}

	static double Snap(double value, double cellSize) => Math.Round(value / cellSize, MidpointRounding.AwayFromZero) * cellSize;
}
