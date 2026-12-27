// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;

namespace ICSharpCode.SharpDevelop.Designer.Remote
{
	/// <summary>How many pixels a frame has for each unit of the design (<see cref="DesignerRenderFrame.Dpi"/>), so that an enlarged
	/// design is not an enlarged picture. Whole numbers only: the size of the design then comes back exactly from that of the
	/// frame, and most steps of a zoom need no new frame.</summary>
	public static class DesignerRenderScale
	{
		public const int Maximum = 4;
		// What every GPU takes, and 64 MB.
		const int MaximumSide = 8192;
		const long MaximumPixels = 16 * 1024 * 1024;

		/// <summary>The scale that the IDE asks for at a zoom.</summary>
		public static int ForZoom(double zoom) => double.IsNaN(zoom) ? 1 : (int)Math.Clamp(Math.Ceiling(zoom - 0.01), 1, Maximum);

		/// <summary>The scale at which a host draws a design of this size when it was asked for <paramref name="wanted"/>.</summary>
		public static int ForSize(int wanted, int width, int height)
		{
			var scale = Math.Clamp(wanted, 1, Maximum);
			while (scale > 1 && ((long)Math.Max(width, height) * scale > MaximumSide || (long)width * scale * height * scale > MaximumPixels))
				scale--;
			return scale;
		}
	}
}
