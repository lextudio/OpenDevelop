// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using ICSharpCode.Core.Presentation;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>
	/// Lays out the boxes of the Parallel Stacks window as trees that grow upwards: the outermost calls at the bottom, the calls of each
	/// group of threads above the ones they share, joined by lines.
	/// </summary>
	sealed class ParallelStacksPanel : Panel
	{
		const double HorizontalGap = 24, VerticalGap = 32;

		sealed class Branch
		{
			public UIElement Box;
			public Branch Parent;
			public List<Branch> Children = new List<Branch>();
			public Rect Bounds;
			/// <summary>The width of the box or, when they need more, of the branches above it.</summary>
			public double Width;
			public double ChildrenWidth => Children.Sum(c => c.Width) + HorizontalGap * Math.Max(0, Children.Count - 1);
		}

		readonly List<Branch> roots = new List<Branch>();
		readonly List<Branch> all = new List<Branch>();

		public ParallelStacksPanel()
		{
			SnapsToDevicePixels = true;
		}

		/// <summary>Replaces what is shown; <paramref name="createBox"/> makes the box of a node.</summary>
		public void Show(IReadOnlyList<ParallelStackNode> nodes, Func<ParallelStackNode, UIElement> createBox)
		{
			InternalChildren.Clear();
			roots.Clear();
			all.Clear();
			foreach (var node in nodes)
				roots.Add(Add(node, null, createBox));
			InvalidateMeasure();
			InvalidateVisual();
		}

		/// <summary>Where a box was laid out; the boxes count in the order they were made, each before those above it.</summary>
		internal Rect BoundsOf(int index) => all[index].Bounds;

		Branch Add(ParallelStackNode node, Branch parent, Func<ParallelStackNode, UIElement> createBox)
		{
			var branch = new Branch { Box = createBox(node), Parent = parent };
			all.Add(branch);
			InternalChildren.Add(branch.Box);
			foreach (var child in node.Children)
				branch.Children.Add(Add(child, branch, createBox));
			return branch;
		}

		protected override Size MeasureOverride(Size availableSize)
		{
			double height = 0;
			foreach (var root in roots)
				height = Math.Max(height, Measure(root));
			return new Size(roots.Sum(r => r.Width) + HorizontalGap * (roots.Count + 1), roots.Count == 0 ? 0 : height + 2 * VerticalGap);
		}

		/// <summary>Sets the widths of a branch and those above it, and returns their height.</summary>
		static double Measure(Branch branch)
		{
			branch.Box.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
			double above = 0;
			foreach (var child in branch.Children)
				above = Math.Max(above, Measure(child) + VerticalGap);
			branch.Width = Math.Max(branch.Box.DesiredSize.Width, branch.ChildrenWidth);
			return above + branch.Box.DesiredSize.Height;
		}

		protected override Size ArrangeOverride(Size finalSize)
		{
			double x = HorizontalGap;
			foreach (var root in roots) {
				Arrange(root, x, finalSize.Height - VerticalGap);
				x += root.Width + HorizontalGap;
			}
			InvalidateVisual();
			return finalSize;
		}

		static void Arrange(Branch branch, double left, double bottom)
		{
			var size = branch.Box.DesiredSize;
			branch.Bounds = new Rect(left + (branch.Width - size.Width) / 2, bottom - size.Height, size.Width, size.Height);
			branch.Box.Arrange(branch.Bounds);
			double x = left + (branch.Width - branch.ChildrenWidth) / 2;
			foreach (var child in branch.Children) {
				Arrange(child, x, branch.Bounds.Top - VerticalGap);
				x += child.Width + HorizontalGap;
			}
		}

		protected override void OnRender(DrawingContext drawingContext)
		{
			base.OnRender(drawingContext);
			var pen = new Pen(ThemeBrush.Get(SystemColors.GrayTextBrushKey), 1);
			foreach (var branch in all.Where(b => b.Parent != null)) {
				double childX = Center(branch.Bounds), parentX = Center(branch.Parent.Bounds);
				double top = branch.Bounds.Bottom, bottom = branch.Parent.Bounds.Top, middle = Math.Round((top + bottom) / 2);
				drawingContext.DrawLine(pen, new Point(childX, top), new Point(childX, middle));
				drawingContext.DrawLine(pen, new Point(childX, middle), new Point(parentX, middle));
				drawingContext.DrawLine(pen, new Point(parentX, middle), new Point(parentX, bottom));
			}
		}

		static double Center(Rect bounds) => Math.Round(bounds.Left + bounds.Width / 2);
	}
}
