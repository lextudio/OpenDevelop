using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// Resizes the two panes beside it, the first and the third row or column of its grid, with the mouse and the arrow keys.
	/// Not a GridSplitter: that one gives up a drag, with the mouse still captured, as soon as both panes together have another size
	/// than at the start. Two equal panes in a space with an odd number of pixels are each rounded up and so are one pixel larger
	/// together than after the first move: at every second height of the window the bar could not be dragged.
	/// </summary>
	public sealed class SplitBarThumb : Thumb
	{
		const double KeyboardIncrement = 10;
		readonly Grid panes;
		readonly bool rows;

		public SplitBarThumb(Grid panes, bool rows)
		{
			this.panes = panes;
			this.rows = rows;
			Focusable = true;
			var face = new FrameworkElementFactory(typeof(Border));
			face.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
			Template = new ControlTemplate(typeof(SplitBarThumb)) { VisualTree = face };
			// The bar moves with the panes, so each change counts from its present place.
			DragDelta += (_, e) => MoveBy(rows ? e.VerticalChange : e.HorizontalChange);
		}

		void MoveBy(double delta)
		{
			// The space there is, which the rounded sizes of the panes can exceed.
			var space = LayoutInformation.GetLayoutSlot(panes);
			var (first, second, total) = rows
				? (panes.RowDefinitions[0].ActualHeight, panes.RowDefinitions[2].ActualHeight, space.Height - panes.RowDefinitions[1].ActualHeight)
				: (panes.ColumnDefinitions[0].ActualWidth, panes.ColumnDefinitions[2].ActualWidth, space.Width - panes.ColumnDefinitions[1].ActualWidth);
			total = Math.Min(total, first + second);
			if (total <= 0)
				return;
			first = Math.Clamp(first + delta, 0, total);
			second = total - first;
			if (rows) {
				panes.RowDefinitions[0].Height = new GridLength(first, GridUnitType.Star);
				panes.RowDefinitions[2].Height = new GridLength(second, GridUnitType.Star);
			} else {
				panes.ColumnDefinitions[0].Width = new GridLength(first, GridUnitType.Star);
				panes.ColumnDefinitions[2].Width = new GridLength(second, GridUnitType.Star);
			}
		}

		protected override void OnKeyDown(KeyEventArgs e)
		{
			base.OnKeyDown(e);
			if (e.Handled)
				return;
			var delta = e.Key == (rows ? Key.Up : Key.Left) ? -KeyboardIncrement : e.Key == (rows ? Key.Down : Key.Right) ? KeyboardIncrement : 0;
			if (delta == 0)
				return;
			MoveBy(!rows && FlowDirection == FlowDirection.RightToLeft ? -delta : delta);
			e.Handled = true;
		}
	}
}
