using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Windows;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Surface;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What the commands of the context menu apply to. In a child process, as for <see cref="DesignerCanvasLiveBindingsTests"/>.</summary>
public sealed class DesignerCanvasContextMenuTests
{
	[Fact]
	public void The_menu_is_about_what_is_under_the_pointer()
		=> WpfTestChild.Run("-method", "*DesignerCanvasContextMenuChildTests.The_menu_is_about_what_is_under_the_pointer");
}

public sealed class DesignerCanvasContextMenuChildTests
{
	[UIFact]
	public void The_menu_is_about_what_is_under_the_pointer()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by DesignerCanvasContextMenuTests in a fresh process.");
		var surface = new DesignSurface();
		using var controller = new DesignSurfaceController(surface, DesignSurfaceKeying.Id) { ClearsSelectionOnEmptyClick = true };
		static DesignerElementNode Node(string id, double x, double y, double width, double height) => new() {
			Id = id, Path = id, Type = "Button", X = x, Y = y, Width = width, Height = height, IsDesignable = true, IsVisible = true
		};
		var root = Node("page", 0, 0, 300, 200);
		root.Children.Add(Node("one", 20, 30, 80, 25));
		root.Children.Add(Node("two", 20, 90, 80, 25));
		root.Children.Add(Node("three", 20, 150, 80, 25));
		controller.ApplySnapshot(new DesignerSessionState { Accepted = true, Version = 1, Tree = root });
		var changes = new List<string>();
		controller.SelectionChanged += (_, names) => changes.Add(String.Join(" ", names));
		var deleted = new List<string>();
		controller.ContextCommandRequested += (_, command) => deleted.Add(command.Command + " " + command.Name);

		// The surface point of a design point, whatever the viewport is.
		var (zero, unit) = (surface.ToDesignPoint(new Point(0, 0)), surface.ToDesignPoint(new Point(1, 1)));
		void RightClick(double x, double y) => controller.SelectForContextMenu(
			new Vector2((float)((x - zero.X) / (unit.X - zero.X)), (float)((y - zero.Y) / (unit.Y - zero.Y))));

		controller.SelectElement("two");
		RightClick(30, 40);
		Assert.Equal(["one"], controller.SelectedNames);
		Assert.True(surface.InvokeContextCommand("delete"));
		Assert.Equal(["delete one"], deleted);

		// The menu of one of several selected elements is that of all.
		controller.SelectElements(["one", "two"]);
		changes.Clear();
		RightClick(30, 100);
		Assert.Equal(["one", "two"], controller.SelectedNames);
		Assert.Empty(changes);
		RightClick(30, 160);
		Assert.Equal(["three"], controller.SelectedNames);

		RightClick(200, 100);
		Assert.Equal(["page"], controller.SelectedNames);
		RightClick(1000, 1000);
		Assert.Empty(controller.SelectedNames);
		Assert.False(surface.InvokeContextCommand("delete"));
	}
}
