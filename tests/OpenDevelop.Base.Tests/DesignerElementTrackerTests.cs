using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Shell;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class DesignerElementTrackerTests
{
	static DesignerElementNode Node(string id, string type, string? name = null, params DesignerElementNode[] children)
		=> new() { Id = id, Path = id, Type = type, Name = name!, Children = children.ToList() };

	static DesignerElementNode Panel(params DesignerElementNode[] children) => Node("", "StackPanel", null, children);

	[Fact]
	public void AnEditThatMovesNothing_KeepsEveryReference()
	{
		var tracker = new DesignerElementTracker();
		tracker.Update(Panel(Node("0", "Button"), Node("1", "Button")));
		var second = tracker.Take("1");

		tracker.Update(Panel(Node("0", "Button"), Node("1", "Button")));
		Assert.Equal("1", tracker.Resolve(second));

		// An element added at the end takes no id from another one.
		tracker.Update(Panel(Node("0", "Button"), Node("1", "Button"), Node("2", "TextBox")));
		Assert.Equal("1", tracker.Resolve(second));
	}

	[Fact]
	public void ANamedElement_IsFoundUnderItsNewId()
	{
		var tracker = new DesignerElementTracker();
		tracker.Update(Panel(Node("0", "Button", "ok"), Node("1", "Button", "cancel")));
		var cancel = tracker.Take("1");

		tracker.Update(Panel(Node("0", "Button", "cancel")));

		Assert.Equal("0", tracker.Resolve(cancel));
	}

	[Fact]
	public void AnElementThatIsGone_IsNotItsNeighbour()
	{
		var tracker = new DesignerElementTracker();
		tracker.Update(Panel(Node("0", "Button", "ok"), Node("1", "TextBox"), Node("2", "TextBox")));
		var ok = tracker.Take("0");
		var unnamed = tracker.Take("1");

		tracker.Update(Panel(Node("0", "TextBox"), Node("1", "TextBox")));

		Assert.Null(tracker.Resolve(ok));
		Assert.Null(tracker.Resolve(unnamed));
	}

	[Fact]
	public void UnnamedElementsOfOneType_AreNotGuessedAfterAMove()
	{
		var tracker = new DesignerElementTracker();
		tracker.Update(Panel(Node("0", "Button"), Node("1", "Button")));
		var first = tracker.Take("0");
		var root = tracker.Take("");

		// Swapped: the trees look the same.
		tracker.Update(Panel(Node("0", "Button"), Node("1", "Button")), idsMoved: true);

		Assert.Null(tracker.Resolve(first));
		Assert.Equal("", tracker.Resolve(root));
	}

	[Fact]
	public void ANameUsedTwice_IsNotGuessed()
	{
		var tracker = new DesignerElementTracker();
		tracker.Update(Panel(Node("0", "Border", "part"), Node("1", "Border", "part")));
		var part = tracker.Take("1");
		Assert.Equal("1", tracker.Resolve(part));

		tracker.Update(Panel(Node("0", "Border", "part"), Node("1", "Border", "part")), idsMoved: true);
		Assert.Null(tracker.Resolve(part));
	}

	[Theory]
	[InlineData("<P><B X='1'/><B X='2'/></P>", true)]
	[InlineData("<P><B X='5' Y='3'/><B X='2'/></P>", true)]
	[InlineData("<P>\n  <B X='1'>Text</B>\n  <B X='2'/>\n</P>", true)]
	[InlineData("<P><B X='2'/><B X='1'/></P>", false)]
	[InlineData("<P><B X='1'/><C X='2'/></P>", false)]
	[InlineData("<P><B X='1'><B X='2'/></B></P>", false)]
	[InlineData("<P><B X='1'/></P>", false)]
	[InlineData("<P><B X='1'/><B X='2'/><B/></P>", false)]
	[InlineData("<P><B X='1'/><B X='2'/>", false)]
	public void A_typed_text_keeps_the_places_when_only_one_element_changed(string typed, bool expected)
		=> Assert.Equal(expected, DesignerElementTracker.KeepsPlaces("<P><B X='1'/><B X='2'/></P>", typed));
}
