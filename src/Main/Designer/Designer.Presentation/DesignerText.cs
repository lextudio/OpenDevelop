using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.SharpDevelop.Designer.Presentation;

/// <summary>The texts of the shared designer parts in the user's language. Code, commands and tests keep the English text.</summary>
public static class DesignerText
{
	/// <summary>The words of the context menus that have a translation (<c>Designer.Menu.*</c>, the text without its blanks). The
	/// names of controls and of the Grid's units Auto and Star are not among them, nor is what a design host adds itself.</summary>
	public static readonly IReadOnlyCollection<string> MenuWords = new HashSet<string>(StringComparer.Ordinal) {
		"Add Column", "Add Row", "Align", "Bottom", "Bring Forward", "Bring to Front", "Center", "Copy", "Create Based On Current", "Create Empty", "Cut", "Delete",
		"Dock", "Duplicate", "Edit a Copy", "Edit a Copy (Project Theme)", "Edit Style", "Edit Template", "Fixed", "Go to Definition", "Grid Column", "Grid Row",
		"Horizontal", "Horizontal Alignment", "Insert Column Before", "Insert Row Before", "Left", "Middle", "Move Earlier", "Move First", "Move Last", "Move Later", "Order",
		"Orientation", "Paste", "Paste Here", "Remove Last Column", "Remove Last Row", "Remove This Column", "Remove This Row", "Right", "Send Backward", "Send to Back", "Stretch", "Top", "Unwrap", "Vertical",
		"Vertical Alignment", "Wrap"
	};

	/// <summary>One level of a menu's path in the user's language; a text that is not one of <see cref="MenuWords"/> stays as it is.</summary>
	public static string Menu(string english)
		=> MenuWords.Contains(english) ? Get(MenuResource(english), english) : english;

	/// <summary>A row or column command of a TableLayoutPanel in the user's language. The size types stay as they are written in code, as in the dialog.</summary>
	public static string TableCommand(string english) => english.Split(": ") switch {
		["Column Size", var type] => string.Format(Get("Designer.Grid.ColumnSize", "Column Size: {0}"), type),
		["Row Size", var type] => string.Format(Get("Designer.Grid.RowSize", "Row Size: {0}"), type),
		["Edit Rows and Columns..."] => Get("Designer.Grid.EditRowsAndColumns", "Edit Rows and Columns") + "...",
		_ => Menu(english)
	};

	public static string MenuResource(string english) => "Designer.Menu." + string.Concat(english.Where(char.IsAsciiLetter));

	/// <summary>The categories of properties and events that have a translation (<c>Designer.Category.*</c>, the text without its blanks): those
	/// of Windows Forms and WPF and the ones that the designers and the Projects pad add. The names of the properties stay as they are written in code.</summary>
	public static readonly IReadOnlyCollection<string> CategoryWords = new HashSet<string>(StringComparer.Ordinal) {
		"Accessibility", "Action", "Appearance", "Asynchronous", "Behavior", "Binding", "Collection", "Common", "Content", "Data", "Design", "Display", "Drag Drop", "Events", "File", "Focus",
		"Folder Browsing", "General", "Identity", "Items", "Key", "Layout", "Misc", "Mouse", "Navigation", "Other", "Project Item", "Property Changed", "Reference", "Text", "Window Style"
	};

	/// <summary>A category in the user's language; one of a component's own stays as it is.</summary>
	public static string Category(string english)
		=> CategoryWords.Contains(english) ? Get(CategoryResource(english), english) : english;

	public static string CategoryResource(string english) => "Designer.Category." + english.Replace(" ", "");

	/// <summary>What a design host counts in the value of a collection, as in "(3 items)" (<c>Designer.Count.*</c>).</summary>
	public static readonly IReadOnlyCollection<string> CountWords = new HashSet<string>(StringComparer.Ordinal) {
		"item", "column", "image", "page", "node", "line", "binding", "run"
	};

	public static string CountResource(string word, bool one) => "Designer.Count." + char.ToUpperInvariant(word[0]) + word[1..] + (one ? ".One" : "");

	/// <summary>The value of a property in the user's language where it is a text of the design host about a brush, a collection or an
	/// empty transform. The hosts send English; every other value, and what .NET's type converters say, stays as it is.</summary>
	public static string Value(DesignerPropertyInfo property)
	{
		if (property.EditorKind == "Transform" && property.Value == "(none)")
			return ResourceReferenceEntries.NoneEntry;
		if (property.Brush != null)
			return BrushValue(property.Brush, property.Value);
		if (property.Kind != "Collection" || Regex.Match(property.Value ?? "", @"^\((\d+) ([a-z]+?)s?\)$") is not { Success: true } match
			|| !CountWords.Contains(match.Groups[2].Value))
			return property.Value;
		var (count, word) = (match.Groups[1].Value, match.Groups[2].Value);
		return count == "1" ? Get(CountResource(word, one: true), property.Value) : string.Format(Get(CountResource(word, one: false), "({0} " + word + "s)"), count);
	}

	/// <summary>The row of a brush: colors and references stay as the document writes them.</summary>
	static string BrushValue(DesignerBrushInfo brush, string value) => brush.Kind switch {
		BrushEditModel.NullKind => Get("Designer.Brush.NoBrush", "No brush"),
		BrushEditModel.ImageKind => Get("Designer.Brush.Image", "Image") + " (" + brush.ImageSource + ")",
		BrushEditModel.LinearKind when brush.Stops.Count == 1 => Get("Designer.Brush.LinearStops.One", "Linear gradient (1 stop)"),
		BrushEditModel.LinearKind => string.Format(Get("Designer.Brush.LinearStops", "Linear gradient ({0} stops)"), brush.Stops.Count),
		BrushEditModel.RadialKind when brush.Stops.Count == 1 => Get("Designer.Brush.RadialStops.One", "Radial gradient (1 stop)"),
		BrushEditModel.RadialKind => string.Format(Get("Designer.Brush.RadialStops", "Radial gradient ({0} stops)"), brush.Stops.Count),
		_ => BrushKind(brush.Kind, value)
	};

	/// <summary>The name of a brush that is shown by its kind alone, or <paramref name="other"/>.</summary>
	public static string BrushKind(string kind, string other) => kind switch {
		BrushEditModel.ImageKind => Get("Designer.Brush.Image", "Image"),
		BrushEditModel.DrawingKind => Get("Designer.Brush.Drawing", "Drawing brush"),
		BrushEditModel.VisualKind => Get("Designer.Brush.Visual", "Visual brush"),
		_ => other
	};

	/// <summary>The name of a property's row. The names that code has stay; the design hosts add two rows with a name of their own.</summary>
	public static string Name(DesignerPropertyInfo property) => property switch {
		{ DisplayName: "Formatted Text", EditorKind: "RichText" } => Get("Designer.FormattedText.Title", "Formatted text"),
		{ DisplayName: "Show Sample Data", Name: "ShowSampleData" } => Get("Designer.SampleData.Show", "Show sample data"),
		_ => string.IsNullOrEmpty(property.DisplayName) ? property.Name : property.DisplayName
	};

	public static string Description(DesignerPropertyInfo property) => property is { DisplayName: "Show Sample Data", Name: "ShowSampleData" }
		? Get("Designer.SampleData.Show.Description", "Fills the list with sample items in the designer only (d:ItemsSource).")
		: property.Description ?? "";

	/// <summary>The text of a button, with its access key as WPF marks it.</summary>
	public static string Button(string resource, string english) => Core.Presentation.MenuService.ConvertLabel(Get(resource, english));

	/// <summary>The title of an editor for one property, whose name stays as it is written in code.</summary>
	public static string EditTitle(string propertyName) => string.Format(Get("Designer.Edit.Property", "Edit {0}"), propertyName);

	/// <summary>A string resource, or the English text where there are no resources (a unit test, a tool).</summary>
	public static string Get(string resource, string english)
	{
		try {
			return ResourceService.GetString(resource) ?? english;
		} catch (ResourceNotFoundException) {
			return english;
		}
	}
}
