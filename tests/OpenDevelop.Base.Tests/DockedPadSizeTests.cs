using System.Windows;
using System.Windows.Controls;
using AvalonDock.Layout;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Opening a pad must not change the size of the pads that are there.</summary>
public sealed class DockedPadSizeTests
{
	[UITheory]
	[InlineData(Orientation.Horizontal)]
	[InlineData(Orientation.Vertical)]
	public void OnlyTheFirstPadOfAGroup_GivesItsSize(Orientation orientation)
	{
		var first = new LayoutAnchorable { Title = "First" };
		var second = new LayoutAnchorable { Title = "Second" };
		var group = new LayoutAnchorablePane(first);
		_ = new LayoutPanel(group) { Orientation = orientation };
		GridLength Size() => orientation == Orientation.Vertical ? group.DockHeight : group.DockWidth;

		DockedPadSize.Set(first, 280);
		Assert.Equal(new GridLength(280), Size());

		group.Children.Add(second);
		DockedPadSize.Set(second, 188);
		Assert.Equal(new GridLength(280), Size());
	}

	[UITheory]
	[InlineData(25, 188)]
	[InlineData(60, 60)]
	public void AGroupThatShowsOnlyItsTabs_GetsAHeight(double saved, double expected)
	{
		var bottom = new LayoutAnchorablePane(new LayoutAnchorable { Title = "Output" }) { DockHeight = new GridLength(saved) };
		var left = new LayoutAnchorablePane(new LayoutAnchorable { Title = "Projects" }) { DockWidth = new GridLength(25), DockHeight = new GridLength(25) };
		var upper = new LayoutPanel(left) { Orientation = Orientation.Horizontal };
		var stack = new LayoutPanel(upper) { Orientation = Orientation.Vertical };
		stack.Children.Add(bottom);

		DockedPadSize.RepairFlatGroups(new LayoutRoot { RootPanel = stack });

		Assert.Equal(new GridLength(expected), bottom.DockHeight);
		Assert.Equal(new GridLength(25), left.DockWidth);
		Assert.Equal(new GridLength(25), left.DockHeight);
		Assert.True(upper.DockHeight.IsStar);
	}
}
