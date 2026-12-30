using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The shared context-menu vocabulary and rules every designer composes its menu from.</summary>
public sealed class DesignerStandardCommandsTests
{
	static DesignerElementNode Node(string id, params DesignerElementNode[] children)
	{
		var node = new DesignerElementNode { Id = id, Name = id };
		node.Children.AddRange(children);
		return node;
	}

	[Fact]
	public void EveryMenuEntry_ReadsBackToItsOwnMeaning()
	{
		foreach (var (header, command) in DesignerStandardCommands.AlignmentMenu) {
			Assert.NotNull(DesignerStandardCommands.Alignment(command));
			Assert.EndsWith(DesignerStandardCommands.Alignment(command)!.Value.Value, header);
		}
		foreach (var (header, command) in DesignerStandardCommands.GridUnitMenu) {
			var unit = DesignerStandardCommands.GridUnit(command);
			Assert.NotNull(unit);
			Assert.StartsWith(unit!.Value.IsRow ? "Grid Row/" : "Grid Column/", header);
		}
		foreach (var (_, command) in DesignerStandardCommands.MoveMenu)
			Assert.True(DesignerStandardCommands.IsMoveCommand(command));
		var all = DesignerStandardCommands.AlignmentMenu.Concat(DesignerStandardCommands.GridUnitMenu).Concat(DesignerStandardCommands.MoveMenu)
			.Concat(DesignerStandardCommands.EditMenu(true)).Where(e => e.Header != "-").Select(e => e.Command).ToArray();
		Assert.Equal(all.Length, all.Distinct().Count());
	}

	[Fact]
	public void Parsing_RejectsWhatTheMenuDoesNotOffer()
	{
		Assert.Equal(("HorizontalAlignment", "Center"), DesignerStandardCommands.Alignment("set:HorizontalAlignment:Center"));
		Assert.Null(DesignerStandardCommands.Alignment("set:VerticalAlignment:Left"));
		Assert.Null(DesignerStandardCommands.Alignment("set:Width:10"));
		Assert.Equal((true, "Pixel"), DesignerStandardCommands.GridUnit("grid-row-Pixel"));
		Assert.Equal((false, "Star"), DesignerStandardCommands.GridUnit("grid-column-Star"));
		Assert.Null(DesignerStandardCommands.GridUnit("grid-row-Fixed"));
		Assert.Null(DesignerStandardCommands.GridUnit("grid-cell-Auto"));
	}

	[Fact]
	public void EditMenu_HasPasteHereOnlyWhenAsked()
	{
		Assert.Contains(DesignerStandardCommands.EditMenu(true), e => e.Command == "paste-here");
		Assert.DoesNotContain(DesignerStandardCommands.EditMenu(false), e => e.Command == "paste-here");
		Assert.Equal("delete", DesignerStandardCommands.EditMenu(false)[^1].Command);
	}

	[Fact]
	public void WrapMenuAndContainer_MatchCaseInsensitivelyAndReturnTheSpellingGiven()
	{
		var menu = DesignerStandardCommands.WrapMenu("Grid", "StackPanel");
		Assert.Equal(new[] { "wrap-Grid", "wrap-StackPanel", "unwrap" }, menu.Select(e => e.Command));
		Assert.Equal("StackPanel", DesignerStandardCommands.WrapContainer("wrap-stackpanel", new[] { "Grid", "StackPanel" }));
		Assert.Equal("Grid", DesignerStandardCommands.WrapContainer("wrap-Grid", new[] { "Grid" }));
		Assert.Null(DesignerStandardCommands.WrapContainer("wrap-bogus", new[] { "Grid" }));
		Assert.Null(DesignerStandardCommands.WrapContainer("unwrap", new[] { "Grid" }));
		Assert.Null(DesignerStandardCommands.WrapContainer(null, new[] { "Grid" }));
	}

	[Theory]
	[InlineData("move-first", 2, 4, -2)]
	[InlineData("move-first", 0, 4, 0)]
	[InlineData("move-earlier", 2, 4, -1)]
	[InlineData("move-earlier", 0, 4, 0)]
	[InlineData("move-later", 2, 4, 1)]
	[InlineData("move-later", 3, 4, 0)]
	[InlineData("move-last", 1, 4, 2)]
	[InlineData("move-last", 3, 4, 0)]
	[InlineData("bogus", 1, 4, 0)]
	public void MoveDelta_AndCanMove_AgreeOnWhatCanMove(string command, int index, int count, int delta)
	{
		Assert.Equal(delta, DesignerStandardCommands.MoveDelta(command, index, count));
		Assert.Equal(delta != 0, DesignerStandardCommands.CanMove(command, index, count));
	}

	[Fact]
	public void WrapAndUnwrapRules()
	{
		Assert.True(DesignerStandardCommands.CanWrap(2, true, containerHoldsOneChild: false));
		Assert.False(DesignerStandardCommands.CanWrap(2, true, containerHoldsOneChild: true));
		Assert.True(DesignerStandardCommands.CanWrap(1, true, containerHoldsOneChild: true));
		Assert.False(DesignerStandardCommands.CanWrap(1, false, containerHoldsOneChild: false));
		Assert.False(DesignerStandardCommands.CanWrap(0, true, containerHoldsOneChild: false));
		Assert.True(DesignerStandardCommands.CanUnwrap(1, true, true));
		Assert.False(DesignerStandardCommands.CanUnwrap(2, true, true));
		Assert.False(DesignerStandardCommands.CanUnwrap(1, false, true));
		Assert.False(DesignerStandardCommands.CanUnwrap(1, true, false));
	}

	[Fact]
	public void TreeQueries_FindParentsSiblingsAndSharedParents()
	{
		var root = Node("root", Node("a", Node("a1"), Node("a2")), Node("b"), Node("c"));
		Assert.Equal(new[] { "root", "a", "a1", "a2", "b", "c" }, DesignerStandardCommands.Flatten(root).Select(n => n.Id));
		Assert.Equal("a", DesignerStandardCommands.ParentOf(root, "a2")!.Id);
		Assert.Null(DesignerStandardCommands.ParentOf(root, "root"));
		Assert.Equal((1, 3), DesignerStandardCommands.SiblingPosition(root, new[] { "b" }));
		Assert.Null(DesignerStandardCommands.SiblingPosition(root, new[] { "root" }));
		Assert.Null(DesignerStandardCommands.SiblingPosition(root, new[] { "a", "b" }));
		Assert.Null(DesignerStandardCommands.SiblingPosition(null, new[] { "a" }));
		Assert.True(DesignerStandardCommands.SharesOneParent(root, new[] { "b", "c", "a" }));
		Assert.False(DesignerStandardCommands.SharesOneParent(root, new[] { "a1", "b" }));
		Assert.False(DesignerStandardCommands.SharesOneParent(root, new[] { "root" }));
		Assert.False(DesignerStandardCommands.SharesOneParent(root, Array.Empty<string>()));
	}

	[Fact]
	public void NearestContainer_ReorderDelta_AndSelectedHasChildren()
	{
		var a1 = Node("a1"); var a2 = Node("a2"); var a = Node("a", a1, a2); var b = Node("b");
		var root = Node("root", a, b);
		Func<DesignerElementNode, bool> isContainer = node => node.Id is "a" or "root";
		Assert.Equal("a", DesignerStandardCommands.NearestContainer(root, a1, isContainer)!.Id);
		Assert.Equal("a", DesignerStandardCommands.NearestContainer(root, a, isContainer)!.Id);
		Assert.Equal("root", DesignerStandardCommands.NearestContainer(root, b, isContainer)!.Id);
		Assert.Null(DesignerStandardCommands.NearestContainer(root, b, _ => false));
		Assert.Null(DesignerStandardCommands.NearestContainer(null, b, isContainer));
		Assert.Equal(1, DesignerStandardCommands.ReorderDelta(root, a1, a2));
		Assert.Equal(-1, DesignerStandardCommands.ReorderDelta(root, a2, a1));
		Assert.Equal(0, DesignerStandardCommands.ReorderDelta(root, a1, a1));
		Assert.Equal(0, DesignerStandardCommands.ReorderDelta(root, a1, b));
		Assert.True(DesignerStandardCommands.SelectedHasChildren(root, new[] { "a" }));
		Assert.False(DesignerStandardCommands.SelectedHasChildren(root, new[] { "b" }));
		Assert.False(DesignerStandardCommands.SelectedHasChildren(root, new[] { "a", "b" }));
		Assert.False(DesignerStandardCommands.SelectedHasChildren(null, new[] { "a" }));
	}

	static DesignerElementNode At(DesignerElementNode node, double x, double y, double width, double height)
	{
		(node.X, node.Y, node.Width, node.Height) = (x, y, width, height);
		return node;
	}

	// Three elements of 20 with gaps of 20, along either axis; h and i have no size.
	static DesignerElementNode Ordered(string? order, params string[] ids)
	{
		var (children, shown) = (new List<DesignerElementNode>(), 0);
		foreach (var id in ids) {
			var hidden = id is "h" or "i";
			var start = hidden ? 0 : shown++ * 40;
			children.Add(order == "Horizontal" ? At(Node(id), start, 0, hidden ? 0 : 20, hidden ? 0 : 100) : At(Node(id), 0, start, hidden ? 0 : 100, hidden ? 0 : 20));
		}
		var box = order == "Horizontal" ? At(Node("box", children.ToArray()), 0, 0, 120, 100) : At(Node("box", children.ToArray()), 0, 0, 100, 120);
		box.ChildOrder = order;
		return Node("root", box);
	}

	[Theory]
	[InlineData("a b c", "a", 55, 1, 69)] // the far half of the neighbour
	[InlineData("a b c", "a", 70, 1, 69)] // a gap
	[InlineData("a b c", "a", 95, 2, 99)] // last: the outer edge
	[InlineData("a b c", "a", 118, 2, 99)]
	[InlineData("a b c", "c", 5, -2, -1)] // first: the outer edge
	[InlineData("a b c", "c", 45, -1, 29)]
	[InlineData("a b c", "a", 45, 0, 0)] // the near half of the neighbour
	[InlineData("a b c", "b", 50, 0, 0)] // its own place, and the gaps beside it
	[InlineData("a b c", "b", 30, 0, 0)]
	[InlineData("a b c", "b", 70, 0, 0)]
	[InlineData("a h b c", "b", 30, 0, 0)] // a hidden sibling directly before it
	[InlineData("a b h c", "b", 70, 0, 0)] // and directly after it
	[InlineData("a b h c", "a", 70, 1, 69)]
	[InlineData("h a b c", "c", 5, -2, -1)]
	[InlineData("a h b i c", "a", 95, 4, 99)]
	public void PlanReorder_LandsBetweenTheVisibleSiblingsAroundThePointer(string ids, string source, double along, int delta, double line)
	{
		foreach (var order in new[] { "Vertical", "Horizontal" }) {
			var root = Ordered(order, ids.Split(' '));
			var node = root.Children[0].Children.Single(child => child.Id == source);
			var vertical = order == "Vertical";
			var plan = DesignerStandardCommands.PlanReorder(root, node, vertical ? 50 : along, vertical ? along : 50);
			Assert.Equal(delta == 0 ? null : vertical ? new DesignerStandardCommands.ReorderPlan(delta, 0, line, 100, 2) : new DesignerStandardCommands.ReorderPlan(delta, line, 0, 2, 100), plan);
		}
	}

	[Fact]
	public void PlanReorder_NeedsAnOrderedParentUnderThePointer()
	{
		var root = Ordered("Vertical", "a", "b", "c");
		var a = root.Children[0].Children[0];
		Assert.NotNull(DesignerStandardCommands.PlanReorder(root, a, 50, 110));
		Assert.Null(DesignerStandardCommands.PlanReorder(root, a, 101, 110));
		Assert.Null(DesignerStandardCommands.PlanReorder(root, a, 50, 121));
		Assert.Null(DesignerStandardCommands.PlanReorder(root, root.Children[0], 50, 50));
		root = Ordered(null, "a", "b", "c");
		Assert.Null(DesignerStandardCommands.PlanReorder(root, root.Children[0].Children[0], 50, 110));
		root = Ordered("Vertical", "a");
		Assert.Null(DesignerStandardCommands.PlanReorder(root, root.Children[0].Children[0], 50, 110));
	}

	static readonly string[] Wraps = { "Box", "Frame" };
	static bool OneChild(string container) => container == "Frame";
	static DesignerStandardCommands.Context Ctx(bool alive = true, int selected = 1, bool clipboard = false, bool point = false,
		(int, int)? sibling = null, bool sharesParent = true, bool hasChildren = false)
		=> new(alive, selected, clipboard, point, sibling, sharesParent, hasChildren);

	[Fact]
	public void CanExecute_NothingIsEnabledWithoutALiveHost()
	{
		foreach (var command in new[] { "cut", "paste", "paste-here", "move-first", "unwrap", "wrap-Box", "anything" })
			Assert.False(DesignerStandardCommands.CanExecute(command, Ctx(alive: false, selected: 3, clipboard: true, point: true, sibling: (2, 5), hasChildren: true), Wraps, OneChild));
	}

	[Fact]
	public void CanExecute_PasteNeedsClipboard_AndPasteHereAlsoADesignPoint()
	{
		Assert.False(DesignerStandardCommands.CanExecute("paste", Ctx(selected: 0), Wraps, OneChild));
		Assert.True(DesignerStandardCommands.CanExecute("paste", Ctx(selected: 0, clipboard: true), Wraps, OneChild));
		Assert.False(DesignerStandardCommands.CanExecute("paste-here", Ctx(clipboard: true), Wraps, OneChild));
		Assert.True(DesignerStandardCommands.CanExecute("paste-here", Ctx(clipboard: true, point: true), Wraps, OneChild));
		Assert.False(DesignerStandardCommands.CanExecute("paste-here", Ctx(point: true), Wraps, OneChild));
	}

	[Fact]
	public void CanExecute_MoveFollowsTheSiblingPosition()
	{
		Assert.False(DesignerStandardCommands.CanExecute("move-first", Ctx(), Wraps, OneChild));   // not one non-root node
		Assert.False(DesignerStandardCommands.CanExecute("move-earlier", Ctx(sibling: (0, 3)), Wraps, OneChild));
		Assert.True(DesignerStandardCommands.CanExecute("move-later", Ctx(sibling: (0, 3)), Wraps, OneChild));
		Assert.True(DesignerStandardCommands.CanExecute("move-first", Ctx(sibling: (2, 3)), Wraps, OneChild));
		Assert.False(DesignerStandardCommands.CanExecute("move-last", Ctx(sibling: (2, 3)), Wraps, OneChild));
	}

	[Fact]
	public void CanExecute_WrapAndUnwrapUseTheirRules_AndEverythingElseNeedsASelection()
	{
		Assert.True(DesignerStandardCommands.CanExecute("wrap-Box", Ctx(selected: 2), Wraps, OneChild));
		Assert.False(DesignerStandardCommands.CanExecute("wrap-Frame", Ctx(selected: 2), Wraps, OneChild));
		Assert.True(DesignerStandardCommands.CanExecute("wrap-Frame", Ctx(selected: 1), Wraps, OneChild));
		Assert.False(DesignerStandardCommands.CanExecute("wrap-Box", Ctx(sharesParent: false), Wraps, OneChild));
		Assert.True(DesignerStandardCommands.CanExecute("unwrap", Ctx(hasChildren: true), Wraps, OneChild));
		Assert.False(DesignerStandardCommands.CanExecute("unwrap", Ctx(hasChildren: false), Wraps, OneChild));
		Assert.True(DesignerStandardCommands.CanExecute("delete", Ctx(selected: 1), Wraps, OneChild));
		Assert.False(DesignerStandardCommands.CanExecute("delete", Ctx(selected: 0), Wraps, OneChild));
		Assert.False(DesignerStandardCommands.CanExecute("wrap-Other", Ctx(selected: 0), Wraps, OneChild));   // not a wrap of a listed container: the default
	}

	[Fact]
	public void CanExecute_AsTheWinFormsEditMenuUsesIt_NoWrapContainersNoSiblings()
	{
		// The WinForms view asks only cut/copy/paste/delete, with its removable-selection count (0 for the root or nothing, else 1)
		// and its own clipboard; there are no wrap containers and no sibling/design-point information.
		var none = Array.Empty<string>();
		static bool Can(string command, bool loaded, int removable, bool clipboard)
			=> DesignerStandardCommands.CanExecute(command, new DesignerStandardCommands.Context(loaded, removable, clipboard, false, null, false, false), Array.Empty<string>(), _ => false);
		Assert.False(Can("cut", loaded: false, removable: 1, clipboard: true));
		Assert.False(Can("paste", loaded: false, removable: 1, clipboard: true));
		foreach (var command in new[] { "cut", "copy", "delete" }) {
			Assert.True(Can(command, loaded: true, removable: 1, clipboard: false));
			Assert.False(Can(command, loaded: true, removable: 0, clipboard: true));   // the root / nothing selected
		}
		Assert.True(Can("paste", loaded: true, removable: 0, clipboard: true));
		Assert.False(Can("paste", loaded: true, removable: 1, clipboard: false));
		Assert.Empty(none);
	}
}
