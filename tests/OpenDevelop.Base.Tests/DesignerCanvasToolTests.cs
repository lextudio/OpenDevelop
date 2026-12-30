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
	public void A_glyph_over_a_handle_takes_its_own_press()
		=> WpfTestChild.Run("-method", "*DesignerCanvasToolChildTests.A_glyph_over_a_handle_takes_its_own_press");

	[Fact]
	public void A_click_on_the_drawn_title_bar_selects_the_window()
		=> WpfTestChild.Run("-method", "*DesignerCanvasToolChildTests.A_click_on_the_drawn_title_bar_selects_the_window");

	[Fact]
	public void A_page_without_a_background_is_not_drawn_in_the_colour_of_the_window_edge()
		=> WpfTestChild.Run("-method", "*DesignerCanvasToolChildTests.A_page_without_a_background_is_not_drawn_in_the_colour_of_the_window_edge");

	[Fact]
	public void A_click_with_Ctrl_or_Shift_takes_a_selected_element_out_and_keeps_the_others()
		=> WpfTestChild.Run("-method", "*DesignerCanvasToolChildTests.A_click_with_Ctrl_or_Shift_takes_a_selected_element_out_and_keeps_the_others");

	[Fact]
	public void A_click_beside_the_design_clears_the_selection()
		=> WpfTestChild.Run("-method", "*DesignerCanvasToolChildTests.A_click_beside_the_design_clears_the_selection");

	[Fact]
	public void A_chosen_control_is_drawn_or_clicked()
		=> WpfTestChild.Run("-method", "*DesignerCanvasToolChildTests.A_chosen_control_is_drawn_or_clicked");
}

public sealed class DesignerCanvasToolChildTests
{
	[UIFact]
	public void A_glyph_over_a_handle_takes_its_own_press()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by DesignerCanvasToolTests in a fresh process.");
		var surface = new DesignSurface();
		using var controller = new DesignSurfaceController(surface);
		var root = new DesignerElementNode { Id = "form", Name = "form", Width = 300, Height = 200, IsDesignable = true, IsVisible = true };
		root.Children.Add(new() { Id = "one", Name = "one", X = 20, Y = 30, Width = 80, Height = 25, IsDesignable = true, IsVisible = true });
		controller.ApplySnapshot(new DesignerSessionState { Accepted = true, Version = 1, Tree = root });
		var glyph = new System.Windows.Controls.Border { Width = 16, Height = 16 };
		surface.ExtensionLayer.Children.Add(glyph);
		surface.Measure(new Size(800, 600));
		surface.Arrange(new Rect(0, 0, 800, 600));
		surface.UpdateLayout();
		surface.SetRender(new DesignerRenderFrame { Width = 300, Height = 200, Dpi = 1, Data = DesignerFrameCodec.EncodeDeflateBase64(new byte[300 * 200 * 4]) });
		surface.UpdateLayout();
		controller.RestoreSelection(["one"]);

		const System.Reflection.BindingFlags own = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
		bool IsTaken(object source, Point position) => (bool)typeof(DesignSurface).GetMethod("IsDesignInteraction", own)!.Invoke(surface, [source, position])!;
		var content = System.Windows.Media.VisualTreeHelper.GetParent(surface.ExtensionLayer);
		var viewport = typeof(DesignSurface).GetMethod("CurrentViewport", own)!.Invoke(surface, null)!;
		// A place at which the canvas finds the handle of the corner.
		Point? corner = null;
		for (var x = 0; x < 800 && corner == null; x += 2)
			for (var y = 40; y < 600 && corner == null; y += 2)
				if (IsTaken(content, new Point(x, y))) corner = new Point(x, y);
		Assert.True(corner != null, viewport.ToString());
		Assert.False(IsTaken(glyph, corner.Value));

		// A click into the text of a RichTextBox, such as the one that edits formatted text, comes from the text itself.
		var run = new System.Windows.Documents.Run("text");
		var document = new System.Windows.Documents.FlowDocument(new System.Windows.Documents.Paragraph(run));
		surface.ExtensionLayer.Children.Add(new System.Windows.Controls.RichTextBox { Document = document });
		Assert.False(IsTaken(run, corner.Value));
		Assert.False(IsTaken(document, corner.Value));
	}

	[UIFact]
	public void A_page_without_a_background_is_not_drawn_in_the_colour_of_the_window_edge()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by DesignerCanvasToolTests in a fresh process.");
		var surface = new DesignSurface();
		surface.Measure(new Size(800, 600));
		surface.Arrange(new Rect(0, 0, 800, 600));
		surface.SetRender(new DesignerRenderFrame { Width = 300, Height = 200, Dpi = 1, Data = DesignerFrameCodec.EncodeDeflateBase64(new byte[300 * 200 * 4]) });
		System.Windows.Media.Color? Page() => (((System.Windows.Controls.Border)typeof(DesignSurface)
			.GetField("frameBackdrop", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(surface)!)
			.Background as System.Windows.Media.SolidColorBrush)?.Color;
		surface.SetTheme("Light");
		Assert.Null(Page()); // without a window the canvas shows through

		surface.DeviceChrome = DesignerDeviceChrome.ForWindow(new DesignerWindowChrome { Platform = DesignerWindowChromePlatforms.Gnome, Title = "Window" }, false);
		surface.UpdateLayout();
		Assert.Equal(System.Windows.Media.Colors.White, Page());
		surface.SetTheme("Dark");
		Assert.Equal(System.Windows.Media.Color.FromRgb(0x20, 0x20, 0x20), Page());
		surface.FrameBackground = System.Windows.Media.Brushes.Red;
		Assert.Equal(System.Windows.Media.Colors.Red, Page());
		surface.FrameBackground = null;
		surface.DeviceChrome = null;
		surface.UpdateLayout();
		Assert.Null(Page());
	}

	[UIFact]
	public void A_click_on_the_drawn_title_bar_selects_the_window()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by DesignerCanvasToolTests in a fresh process.");
		// As the designers of the add-ins (GTK, MewUI) set the canvas up.
		var surface = new DesignSurface { WindowTitleBarSelectsRoot = true };
		using var controller = new DesignSurfaceController(surface, DesignSurfaceKeying.Id) { ClearsSelectionOnEmptyClick = true };
		var root = new DesignerElementNode { Id = "window", Type = "GtkWindow", Width = 300, Height = 200 };
		root.Children.Add(new() { Id = "one", Path = "0", Type = "GtkButton", X = 20, Y = 30, Width = 80, Height = 25 });
		controller.ApplySnapshot(new DesignerSessionState { Accepted = true, Version = 1, Tree = root });
		surface.Measure(new Size(800, 600));
		surface.Arrange(new Rect(0, 0, 800, 600));
		surface.UpdateLayout();
		surface.SetRender(new DesignerRenderFrame { Width = 300, Height = 200, Dpi = 1, Data = DesignerFrameCodec.EncodeDeflateBase64(new byte[300 * 200 * 4]) });
		surface.DeviceChrome = DesignerDeviceChrome.ForWindow(new DesignerWindowChrome { Platform = DesignerWindowChromePlatforms.Gnome, Title = "Window" }, false);
		surface.UpdateLayout();
		Point? bar = null;
		for (var y = 0; y < 600 && bar == null; y += 2)
			if (surface.IsOverWindowTitleBar(new Point(150, y))) bar = new Point(150, y);
		Assert.NotNull(bar);
		var onBar = new System.Numerics.Vector2((float)bar.Value.X, (float)bar.Value.Y + 2);
		// What the release of the button does after a press that was no drag.
		void Click(Point point) => typeof(DesignSurface)
			.GetMethod("PickAt", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(surface, [point]);

		controller.SelectElement("one");
		Click(new Point(onBar.X, onBar.Y));
		Assert.Equal(["window"], controller.SelectedNames);
		Assert.Equal(("window", null), controller.ResolveNameAtWithPath(onBar));

		// Beside the window there is still nothing.
		controller.SelectForContextMenu(new System.Numerics.Vector2(700, onBar.Y));
		Assert.Empty(controller.SelectedNames);
	}

	[UIFact]
	public void A_click_with_Ctrl_or_Shift_takes_a_selected_element_out_and_keeps_the_others()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by DesignerCanvasToolTests in a fresh process.");
		var surface = new DesignSurface();
		using var controller = new DesignSurfaceController(surface, DesignSurfaceKeying.Id);
		var root = new DesignerElementNode { Id = "form", Name = "form", Width = 300, Height = 200, IsDesignable = true, IsVisible = true };
		foreach (var (name, x) in new[] { ("one", 20), ("two", 110), ("three", 200) })
			root.Children.Add(new() { Id = name, Path = name, Name = name, X = x, Y = 30, Width = 60, Height = 25, IsDesignable = true, IsVisible = true });
		controller.ApplySnapshot(new DesignerSessionState { Accepted = true, Version = 1, Tree = root });
		surface.Measure(new Size(800, 600));
		surface.Arrange(new Rect(0, 0, 800, 600));
		surface.UpdateLayout();
		surface.SetRender(new DesignerRenderFrame { Width = 300, Height = 200, Dpi = 1, Data = DesignerFrameCodec.EncodeDeflateBase64(new byte[300 * 200 * 4]) });
		controller.SetViewport(1, 0, 0);
		surface.UpdateLayout();
		IReadOnlyList<string> announced = [];
		controller.SelectionChanged += (_, names) => announced = names;
		// The press with or without a key, then what its release does when it was no drag.
		void Click(string name, bool adds)
		{
			typeof(DesignSurface).GetField("addsAtPress", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(surface, adds);
			var node = root.Children.Single(child => child.Name == name);
			for (var y = 0; y < 600; y += 5)
				for (var x = 0; x < 800; x += 5)
					if (surface.ToDesignPoint(new Point(x, y)) is var at && at.X > node.X + 5 && at.X < node.X + node.Width - 5 && at.Y > node.Y + 5 && at.Y < node.Y + node.Height - 5) {
						typeof(DesignSurface).GetMethod("PickAt", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(surface, [new Point(x, y)]);
						Assert.Equal(controller.SelectedNames, announced);
						return;
					}
			Assert.Fail(name + " is not on the canvas");
		}

		Click("one", false);
		Click("two", true);
		Click("three", true);
		Assert.Equal(["one", "two", "three"], controller.SelectedNames);
		// One that is not the primary, then the primary itself, then the last.
		Click("one", true);
		Assert.Equal(new[] { "two", "three" }, controller.SelectedNames);
		Assert.Equal("three", controller.SelectedElementName);
		Click("three", true);
		Assert.Equal(new[] { "two" }, controller.SelectedNames);
		Assert.Equal("two", controller.SelectedElementName);
		Click("two", true);
		Assert.Empty(controller.SelectedNames);
		// Without a key the one that was clicked is chosen, also out of several.
		Click("one", true);
		Click("two", true);
		Click("one", false);
		Assert.Equal(["one"], controller.SelectedNames);
	}

	[UIFact]
	public void A_click_beside_the_design_clears_the_selection()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by DesignerCanvasToolTests in a fresh process.");
		object? tool = null;
		var surface = new DesignSurface { ChosenTool = () => tool };
		using var controller = new DesignSurfaceController(surface);
		var root = new DesignerElementNode { Id = "form", Name = "form", Width = 300, Height = 200, IsDesignable = true, IsVisible = true };
		root.Children.Add(new() { Id = "one", Name = "one", X = 20, Y = 30, Width = 80, Height = 25, IsDesignable = true, IsVisible = true });
		controller.ApplySnapshot(new DesignerSessionState { Accepted = true, Version = 1, Tree = root });
		var glyph = new System.Windows.Controls.Border { Width = 16, Height = 16, Background = System.Windows.Media.Brushes.Red };
		System.Windows.Controls.Canvas.SetLeft(glyph, 700);
		System.Windows.Controls.Canvas.SetTop(glyph, 400);
		surface.ExtensionLayer.Children.Add(glyph);
		surface.Measure(new Size(800, 600));
		surface.Arrange(new Rect(0, 0, 800, 600));
		surface.UpdateLayout();
		surface.SetRender(new DesignerRenderFrame { Width = 300, Height = 200, Dpi = 1, Data = DesignerFrameCodec.EncodeDeflateBase64(new byte[300 * 200 * 4]) });
		controller.SetViewport(1, 0, 0);
		surface.UpdateLayout();
		var changes = 0;
		controller.SelectionChanged += (_, _) => changes++;

		// With the element that the mouse really hits there.
		void Press(Point point, bool ctrl = false) => typeof(DesignSurface)
			.GetMethod("PressOutsideDesign", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
			.Invoke(surface, [System.Windows.Media.VisualTreeHelper.HitTest(surface, point)?.VisualHit, point, ctrl]);
		var beside = new Point(600, 500);
		var inside = surface.ToDesignPoint(beside);
		Assert.True(inside.X > 310 && inside.Y > 210, inside.ToString());

		controller.RestoreSelection(["one"]);
		Press(beside, ctrl: true);
		Press(glyph.TranslatePoint(new Point(8, 8), surface));
		tool = "Button";
		Press(beside);
		Assert.Equal(["one"], controller.SelectedNames);
		Assert.Equal(0, changes);

		tool = null;
		Press(beside);
		Assert.Empty(controller.SelectedNames);
		Assert.Equal(1, changes);
		// The designer may still have a component of the tray selected, which the canvas does not know.
		Press(beside);
		Assert.Equal(2, changes);
	}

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
