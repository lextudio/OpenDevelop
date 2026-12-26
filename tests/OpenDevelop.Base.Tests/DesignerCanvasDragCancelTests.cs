using System;
using System.Collections.Generic;
using System.Linq;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Surface;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Escape during a drag on the design canvas. In a child process, as for <see cref="DesignerCanvasLiveBindingsTests"/>.</summary>
public sealed class DesignerCanvasDragCancelTests
{
	[Fact]
	public void A_cancelled_drag_moves_nothing()
		=> WpfTestChild.Run("-method", "*DesignerCanvasDragCancelChildTests.A_cancelled_drag_moves_nothing");
}

public sealed class DesignerCanvasDragCancelChildTests
{
	[UIFact]
	public void A_cancelled_drag_moves_nothing()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by DesignerCanvasDragCancelTests in a fresh process.");
		var surface = new DesignSurface();
		using var controller = new DesignSurfaceController(surface) { SnapToGrid = false, SnapToGuides = false };
		static DesignerElementNode Node(string name, double x, double y, double width, double height) => new() {
			Id = name, Name = name, Type = "Button", X = x, Y = y, Width = width, Height = height, IsDesignable = true, IsVisible = true
		};
		var root = Node("form", 0, 0, 300, 200);
		root.Children.Add(Node("one", 20, 30, 80, 25));
		root.Children.Add(Node("two", 20, 90, 80, 25));
		controller.ApplySnapshot(new DesignerSessionState { Accepted = true, Version = 1, Tree = root });
		var commits = new List<string>();
		controller.ElementDragCommitted += (_, drag) => commits.Add($"{drag.Name} {drag.EndX},{drag.EndY}");
		controller.ElementGroupDragCommitted += (_, moves) => commits.Add(String.Join(" ", moves.Select(move => move.Name)));

		Assert.False(surface.CancelElementDrag());
		foreach (var (selection, handle) in new[] { (new[] { "one" }, ""), (new[] { "one" }, "se"), (new[] { "one", "two" }, "") }) {
			controller.RestoreSelection(selection);
			Assert.Equal("one", surface.DragHandle(handle, 40, 10, release: false));
			Assert.NotEqual((20, 30, 80, 25), surface.CurrentSelection);
			Assert.True(surface.CancelElementDrag());
			Assert.Equal((20, 30, 80, 25), surface.CurrentSelection);
			Assert.Equal(selection, controller.SelectedNames);
			Assert.False(surface.CancelElementDrag());
		}
		Assert.Empty(commits);

		// The next drag is not affected.
		controller.RestoreSelection(["one"]);
		surface.DragHandle("", 40, 10, release: true);
		Assert.Equal(["one 60,40"], commits);
	}
}
