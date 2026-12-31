using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Shell;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What a designer selects after Delete, Cut, Undo and Redo.</summary>
public class DesignerSelectionStepsTests
{
	static DesignerElementNode Node(string id, string type, params DesignerElementNode[] children)
		=> new() { Id = id, Type = type, IsDesignable = true, Children = children.ToList() };

	static DesignerElementNode Window(params DesignerElementNode[] inGrid)
		=> Node("", "Window", Node("0", "Grid", inGrid));

	static readonly DesignerElementNode Before = Window(
		Node("0.0", "StackPanel", Node("0.0.0", "Button"), Node("0.0.1", "Button")),
		Node("0.1", "Button"));

	[Theory]
	[InlineData("0.0.1", "0.0")]
	[InlineData("0.0.0 0.0.1", "0.0")]
	[InlineData("0.0.0 0.1", "0")]
	// A container that goes with its content does not count.
	[InlineData("0.0.0 0.0", "0")]
	[InlineData("0", "")]
	public void TheContainerOfAllRemovedElementsIsSelected(string removed, string expected)
		=> Assert.Equal(expected, DesignerSelectionSteps.ContainerOf(Before, removed.Split(' '), Before));

	/// <summary>Such as the page of a GTK notebook, which goes with its only child.</summary>
	[Fact]
	public void AContainerThatIsGoneTooIsPassedOver()
	{
		// "0.0" is another element now.
		Assert.Equal("0", DesignerSelectionSteps.ContainerOf(Before, ["0.0.0"], Window(Node("0.0", "Button"))));
		Assert.Equal("0", DesignerSelectionSteps.ContainerOf(Before, ["0.0.0"], Window()));
		Assert.Null(DesignerSelectionSteps.ContainerOf(Before, ["0.0.0"], null));
		Assert.Null(DesignerSelectionSteps.ContainerOf(Before, [""], Before));
	}

	[Fact]
	public void UndoAndRedoSelectWhatWasSelectedWithTheirText()
	{
		var steps = new DesignerSelectionSteps();
		steps.Add("two buttons", "one button", ["0.1"], ["0"]);
		steps.Add("one button", "two buttons", ["0"], ["0.1"]);
		Assert.Equal(["0"], steps.Find(undo: true, "two buttons", "one button"));
		Assert.Equal(["0.1"], steps.Find(undo: true, "one button", "two buttons"));
		Assert.Equal(["0"], steps.Find(undo: false, "two buttons", "one button"));
		Assert.Empty(steps.Find(undo: true, "one button", "something else"));
	}
}
