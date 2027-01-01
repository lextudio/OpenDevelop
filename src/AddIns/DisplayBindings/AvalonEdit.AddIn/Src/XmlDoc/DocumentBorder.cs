using System;
using System.Windows;
using System.Windows.Controls;

namespace ICSharpCode.AvalonEdit.AddIn.XmlDoc
{
	/// <summary>
	/// As wide as its document needs. A document is laid out 500 units wide when nothing limits it, also for one short line.
	/// </summary>
	internal sealed class DocumentBorder : Border
	{
		const double Widest = 500, Narrowest = 40, Step = 4;

		protected override Size MeasureOverride(Size constraint)
		{
			if (Child is not { } child)
				return base.MeasureOverride(constraint);
			double frame = BorderThickness.Left + BorderThickness.Right;
			double wide = Math.Min(Widest, Math.Max(0, constraint.Width - frame));
			double height = HeightAt(wide);
			// One that has to be scrolled keeps the width.
			if (height + BorderThickness.Top + BorderThickness.Bottom <= constraint.Height) {
				// The narrowest one without another line.
				double narrow = Math.Min(Narrowest, wide);
				while (wide - narrow > Step) {
					double middle = (wide + narrow) / 2;
					if (HeightAt(middle) <= height)
						wide = middle;
					else
						narrow = middle;
				}
			}
			return base.MeasureOverride(new Size(wide + frame, constraint.Height));

			double HeightAt(double width)
			{
				child.Measure(new Size(width, double.PositiveInfinity));
				return child.DesiredSize.Height;
			}
		}
	}
}
