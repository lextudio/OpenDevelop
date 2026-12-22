using System.Collections.Generic;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Surface;
using Xunit;

namespace OpenDevelop.Base.Tests;

// Paste Here in the generic design view turns the host's planned insertion index into the paste's target and the
// sibling to follow; index 0 is the "$first" token the GTK and MewUI hosts insert before the first child for.
public sealed class ContributedDesignerPasteSlotTests
{
	static DesignerElementNode Panel(params string[] children)
	{
		var panel = new DesignerElementNode { Id = "panel", Type = "StackPanel" };
		foreach (var id in children) panel.Children.Add(new DesignerElementNode { Id = id, Type = "Button" });
		return panel;
	}

	[Fact]
	public void IndexZeroInsertsFirst()
		=> Assert.Equal(("panel", ContributedDesignerViewContent.PasteFirst), ContributedDesignerViewContent.PasteSlot(Panel("a", "b"), 0));

	[Fact]
	public void AnEmptyContainerTakesTheFirstSlot()
		=> Assert.Equal(("panel", ContributedDesignerViewContent.PasteFirst), ContributedDesignerViewContent.PasteSlot(Panel(), 3));

	[Fact]
	public void AMiddleIndexFollowsThePreviousChild()
		=> Assert.Equal(("panel", "a"), ContributedDesignerViewContent.PasteSlot(Panel("a", "b", "c"), 1));

	[Fact]
	public void AnIndexPastTheEndFollowsTheLastChild()
		=> Assert.Equal(("panel", "c"), ContributedDesignerViewContent.PasteSlot(Panel("a", "b", "c"), 7));
}
