using System;
using System.Collections.Generic;
using System.Windows;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Surface;
using ICSharpCode.SharpDevelop.Gui;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A control that is chosen in the Toolbox and then placed on the design canvas. In a child process, as for
/// <see cref="DesignerCanvasLiveBindingsTests"/>.</summary>
public sealed class DesignerCanvasToolTests
{
	[Fact]
	public void A_chosen_control_is_drawn_or_clicked()
		=> WpfTestChild.Run("-method", "*DesignerCanvasToolChildTests.A_chosen_control_is_drawn_or_clicked");
}

public sealed class DesignerCanvasToolChildTests
{
	[UIFact]
	public void A_chosen_control_is_drawn_or_clicked()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by DesignerCanvasToolTests in a fresh process.");
		var toolbox = SharedToolbox.Instance;
		var pointer = new SharedToolboxItem("Common", "Pointer", "tool-test");
		var button = new SharedToolboxItem("Common", "Button", "tool-test", payload: "Button");
		toolbox.AddItems([pointer, button]);
		toolbox.SetActiveScopes("tool-test");
		var surface = new DesignSurface { ChosenTool = () => toolbox.SelectedItem?.Payload };
		using var controller = new DesignSurfaceController(surface);
		controller.ApplySnapshot(new DesignerSessionState { Accepted = true, Version = 1, Tree = new() { Id = "form", Name = "form", Width = 300, Height = 200 } });
		var placed = new List<(object, Point, Rect)>();
		surface.ToolPlaced += (_, tool) => placed.Add(tool);

		Assert.False(surface.DrawTool(new(10, 10), new(50, 50)));
		Assert.False(surface.GiveUpTool());

		// Drawn from the lower right corner; afterwards the pointer is chosen again.
		toolbox.Select(button);
		Assert.True(surface.DrawTool(new(110, 70), new(10, 20)));
		Assert.Equal(("Button", new Point(110, 70), new Rect(10, 20, 100, 50)), placed[0]);
		Assert.Same(pointer, toolbox.SelectedItem);

		// A hand that shakes a little has clicked.
		toolbox.Select(button);
		Assert.True(surface.DrawTool(new(30, 40), new(32, 60)));
		Assert.Equal(("Button", new Point(30, 40), new Rect(30, 40, 0, 0)), placed[1]);

		toolbox.Select(button);
		Assert.True(surface.GiveUpTool());
		Assert.Same(pointer, toolbox.SelectedItem);
		Assert.False(surface.DrawTool(new(10, 10), new(50, 50)));
		Assert.Equal(2, placed.Count);

		// Escape in the Toolbox, while the mouse rests on the canvas.
		toolbox.Select(button);
		typeof(DesignSurface).GetProperty(nameof(DesignSurface.HasRender))!.SetValue(surface, true);
		typeof(DesignSurface).GetMethod("UpdateCursor", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(surface, [new Point(20, 20)]);
		Assert.Same(System.Windows.Input.Cursors.Cross, surface.Cursor);
		toolbox.ResetSelection();
		Assert.Same(System.Windows.Input.Cursors.Arrow, surface.Cursor);
	}
}
