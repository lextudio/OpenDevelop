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

	[DevFlowAction("od.design-canvas.rubber-band", Description = "Draw a rubber band on the visible design canvas from one point to another (design units), as a press and drag there does; when the press would drag an element instead, accepted is false and drags names it")]
	public static string RubberBand(double fromX, double fromY, double toX, double toY)
	{
		var canvas = Require();
		var drags = canvas.DrawRubberBand(new Point(fromX, fromY), new Point(toX, toY));
		return JsonSerializer.Serialize(new { accepted = drags == null, drags, selectedKey = canvas.SelectedKey });
	}

	static DesignSurface Require()
	{
		var visible = Application.Current.Windows.OfType<Window>().SelectMany(Surfaces).Where(surface => surface.IsVisible).ToArray();
		return visible.Length switch {
			1 => visible[0],
			0 => throw new InvalidOperationException("No design canvas is visible."),
			_ => visible.FirstOrDefault(surface => surface.IsKeyboardFocusWithin)
				?? throw new InvalidOperationException(visible.Length + " design canvases are visible and none has the keyboard focus."),
		};
	}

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
