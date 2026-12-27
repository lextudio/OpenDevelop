// DevFlow actions on the shared design canvas itself, whichever designer (WPF, WinForms, WinUI, GTK, MewUI) shows it. They run
// the canvas's own gesture and key handling in process, so a test needs neither the mouse nor the keyboard focus.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

[DevFlowUIThread]
public static class DesignCanvasDevFlowActions
{
	[DevFlowAction("od.design-canvas.press-key", Description = "Press and release a key (a WPF Key name such as Tab, Left or Delete) on the visible design canvas in process, without needing the keyboard focus; accepted says whether the press was handled")]
	public static string PressKey(string key)
	{
		var canvas = Require();
		var accepted = Enum.TryParse<Key>(key, ignoreCase: true, out var parsed) && canvas.PressKey(parsed);
		return JsonSerializer.Serialize(new { accepted, selectedKey = canvas.SelectedKey });
	}

	[DevFlowAction("od.design-canvas.drag", Description = "Drag whatever is under a point of the visible design canvas by a distance (design units, snapping applies), as a press and drag there does; an element of a multi-selection takes its group along. accepted is false when the press would draw a rubber band")]
	public static string Drag(double fromX, double fromY, double dx, double dy)
	{
		var canvas = Require();
		var dragged = canvas.DragElement(new Point(fromX, fromY), dx, dy);
		return JsonSerializer.Serialize(new { accepted = dragged != null, dragged, selectedKey = canvas.SelectedKey });
	}

	[DevFlowAction("od.design-canvas.resize", Description = "Drag a resize handle (e, s, se, nw and so on) of the selected element of the visible design canvas by a distance (design units, snapping applies). With release false the drag is held, and a next call goes on with it. right and bottom are the edges of the outline")]
	public static string Resize(string handle, double dx, double dy, bool release)
	{
		var canvas = Require();
		var resized = canvas.DragHandle(handle, dx, dy, release);
		var outline = canvas.CurrentSelection;
		return JsonSerializer.Serialize(new { accepted = resized != null, resized, right = outline.X + outline.Width, bottom = outline.Y + outline.Height, rasterShown = canvas.IsRasterShown });
	}

	[DevFlowAction("od.design-canvas.draw-tool", Description = "Place what is chosen in the Toolbox on the visible design canvas with a press at the first point and a release at the second one, in design units; the same point twice is a click. accepted is false when nothing is chosen")]
	public static string DrawTool(double fromX, double fromY, double toX, double toY)
	{
		return JsonSerializer.Serialize(new { accepted = Require().DrawTool(new Point(fromX, fromY), new Point(toX, toY)) });
	}

	[DevFlowAction("od.design-canvas.rubber-band", Description = "Draw a rubber band on the visible design canvas from one point to another (design units), as a press and drag there does; when the press would drag an element instead, accepted is false and drags names it")]
	public static string RubberBand(double fromX, double fromY, double toX, double toY)
	{
		var canvas = Require();
		var drags = canvas.DrawRubberBand(new Point(fromX, fromY), new Point(toX, toY));
		return JsonSerializer.Serialize(new { accepted = drags == null, drags, selectedKey = canvas.SelectedKey });
	}

	[DevFlowAction("od.design-canvas.show-source", Description = "Make the source pane the active view of the active designer document, as a click into it does; when find is given, also replace its first occurrence in the source editor, as typing would")]
	public static string ShowSource(string find = "", string replace = "")
	{
		Require();
		var window = SD.Workbench.ActiveWorkbenchWindow ?? throw new InvalidOperationException("No document is active.");
		window.SwitchView(0);
		if (find.Length > 0) {
			var document = window.ViewContents[0].GetService<ICSharpCode.SharpDevelop.Editor.ITextEditor>()?.Document
				?? throw new InvalidOperationException("The document has no source editor.");
			var offset = document.Text.IndexOf(find, StringComparison.Ordinal);
			if (offset < 0) throw new InvalidOperationException("Not in the source: " + find);
			document.Replace(offset, find.Length, replace);
		}
		return JsonSerializer.Serialize(new { success = true, activeView = window.ActiveViewContent?.GetType().Name });
	}

	static DesignSurface Require()
	{
		var visible = VisibleSurfaces();
		if (visible.Length == 0) {
			// A design that was only just shown becomes part of its window with the next layout.
			foreach (var window in Application.Current.Windows.OfType<Window>())
				window.UpdateLayout();
			visible = VisibleSurfaces();
		}
		return visible.Length switch {
			1 => visible[0],
			0 => throw new InvalidOperationException("No design canvas is visible."),
			_ => visible.FirstOrDefault(surface => surface.IsKeyboardFocusWithin)
				?? throw new InvalidOperationException(visible.Length + " design canvases are visible and none has the keyboard focus."),
		};
	}

	static DesignSurface[] VisibleSurfaces()
		=> Application.Current.Windows.OfType<Window>().SelectMany(Surfaces).Where(surface => surface.IsVisible).ToArray();

	static IEnumerable<DesignSurface> Surfaces(DependencyObject parent)
	{
		if (parent is DesignSurface surface) {
			yield return surface;
			yield break;
		}
		for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
			foreach (var found in Surfaces(VisualTreeHelper.GetChild(parent, i)))
				yield return found;
	}
}
