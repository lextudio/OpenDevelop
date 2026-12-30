using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The bar between the design and the source. In a child process, as for <see cref="DesignerCanvasLiveBindingsTests"/>.</summary>
public sealed class SplitBarThumbTests
{
	[Fact]
	public void A_drag_goes_on_when_the_window_changes_its_size()
		=> WpfTestChild.Run("-method", "*SplitBarThumbChildTests.A_drag_goes_on_when_the_window_changes_its_size");
}

public sealed class SplitBarThumbChildTests
{
	[UITheory]
	[InlineData(true)]
	[InlineData(false)]
	public void A_drag_goes_on_when_the_window_changes_its_size(bool rows)
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by SplitBarThumbTests in a fresh process.");
		var grid = new Grid { UseLayoutRounding = true };
		foreach (var length in new[] { new GridLength(1, GridUnitType.Star), new GridLength(20), new GridLength(1, GridUnitType.Star) })
			if (rows) grid.RowDefinitions.Add(new RowDefinition { Height = length });
			else grid.ColumnDefinitions.Add(new ColumnDefinition { Width = length });
		var bar = new SplitBarThumb(grid, rows);
		if (rows) Grid.SetRow(bar, 1); else Grid.SetColumn(bar, 1);
		grid.Children.Add(bar);
		Layout(420);
		Assert.Equal((200, 200), Sizes());

		bar.RaiseEvent(new DragStartedEventArgs(0, 0));
		Drag(50);
		Assert.Equal((250, 150), Sizes());
		Layout(220); // a tool bar appears, for example
		Drag(-25);
		Assert.Equal((100, 100), Sizes());
		Drag(-500);
		Assert.Equal((0, 200), Sizes());
		Drag(60);
		Assert.Equal((60, 140), Sizes());
		// The proportions stay when the window grows.
		Layout(420);
		Assert.Equal((120, 280), Sizes());

		// Two equal panes in an odd space, each rounded up: a GridSplitter gives up here.
		foreach (var length in new[] { 0, 2 })
			if (rows) grid.RowDefinitions[length].Height = new GridLength(1, GridUnitType.Star);
			else grid.ColumnDefinitions[length].Width = new GridLength(1, GridUnitType.Star);
		Layout(665);
		var start = Sizes().Item1;
		for (var step = 1; step <= 3; step++) {
			Drag(1);
			Assert.Equal((start + step, 645 - start - step), Sizes());
		}

		void Layout(double size)
		{
			grid.Measure(new Size(size, size));
			grid.Arrange(new Rect(0, 0, size, size));
		}
		void Drag(double delta)
		{
			bar.RaiseEvent(new DragDeltaEventArgs(delta, delta));
			grid.UpdateLayout();
		}
		(double, double) Sizes() => rows ? (grid.RowDefinitions[0].ActualHeight, grid.RowDefinitions[2].ActualHeight)
			: (grid.ColumnDefinitions[0].ActualWidth, grid.ColumnDefinitions[2].ActualWidth);
	}
}
