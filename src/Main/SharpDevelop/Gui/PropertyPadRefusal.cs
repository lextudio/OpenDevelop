// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
#nullable enable

using System.Windows;
using System.Windows.Media;
using ICSharpCode.Core;
using Xceed.Wpf.Toolkit.PropertyGrid;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>Says in the status bar why the Properties pad did not take what was typed: the boxes for numbers go back to the last value.</summary>
static class PropertyPadRefusal
{
	static string? shown;

	static void Show(string message) => SD.StatusBar.SetMessage(shown = message);

	/// <summary>Takes the reason away, once the pad shows values that were taken or something else.</summary>
	public static void Clear()
	{
		if (shown != null && SD.StatusBar.CurrentMessage == shown) SD.StatusBar.SetMessage("");
		shown = null;
	}

	/// <summary>The text is no value of this property. An empty box is no mistake: it stands for several values or for none.</summary>
	public static void Value(string? typed, string property, string? reason = null)
	{
		if (!string.IsNullOrWhiteSpace(typed))
			Show((string.Format(ResourceService.GetString("PropertyPad.InvalidValue"), typed.Trim(), property) + " " + reason).TrimEnd());
	}

	/// <summary>The same for an editor inside a row of the grid.</summary>
	public static void Value(string? typed, DependencyObject editor)
	{
		for (DependencyObject? element = editor; element != null; element = VisualTreeHelper.GetParent(element)) {
			if (element is PropertyItem row) {
				Value(typed, row.DisplayName);
				return;
			}
		}
	}

	public static void HandlerName() => Show(ResourceService.GetString("PropertyPad.InvalidHandlerName"));
}
