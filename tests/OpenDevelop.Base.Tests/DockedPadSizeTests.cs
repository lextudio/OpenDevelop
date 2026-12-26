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
}
