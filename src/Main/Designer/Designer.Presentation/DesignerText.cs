using System;
using System.Collections.Generic;
using System.Linq;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Designer.Presentation;

/// <summary>The texts of the shared designer parts in the user's language. Code, commands and tests keep the English text.</summary>
public static class DesignerText
{
	/// <summary>The words of the context menus that have a translation (<c>Designer.Menu.*</c>, the text without its blanks). The
	/// names of controls and of the Grid's units Auto and Star are not among them, nor is what a design host adds itself.</summary>
	public static readonly IReadOnlyCollection<string> MenuWords = new HashSet<string>(StringComparer.Ordinal) {
		"Align", "Bottom", "Bring Forward", "Bring to Front", "Center", "Copy", "Create Based On Current", "Create Empty", "Cut", "Delete",
		"Dock", "Duplicate", "Edit a Copy", "Edit a Copy (Project Theme)", "Edit Style", "Edit Template", "Fixed", "Go to Definition", "Grid Column", "Grid Row",
		"Horizontal", "Horizontal Alignment", "Left", "Middle", "Move Earlier", "Move First", "Move Last", "Move Later", "Order",
		"Orientation", "Paste", "Paste Here", "Right", "Send Backward", "Send to Back", "Stretch", "Top", "Unwrap", "Vertical",
		"Vertical Alignment", "Wrap"
	};

	/// <summary>One level of a menu's path in the user's language; a text that is not one of <see cref="MenuWords"/> stays as it is.</summary>
	public static string Menu(string english)
		=> MenuWords.Contains(english) ? Get(MenuResource(english), english) : english;

	public static string MenuResource(string english) => "Designer.Menu." + string.Concat(english.Where(char.IsAsciiLetter));

	/// <summary>The categories of properties and events that have a translation (<c>Designer.Category.*</c>, the text without its blanks): those
	/// of Windows Forms and WPF and the ones that the designers add. The names of the properties stay as they are written in code.</summary>
	public static readonly IReadOnlyCollection<string> CategoryWords = new HashSet<string>(StringComparer.Ordinal) {
		"Accessibility", "Action", "Appearance", "Asynchronous", "Behavior", "Binding", "Collection", "Common", "Content", "Data", "Design", "Display", "Drag Drop", "Events", "Focus",
		"Folder Browsing", "Identity", "Items", "Key", "Layout", "Misc", "Mouse", "Navigation", "Other", "Property Changed", "Text", "Window Style"
	};

	/// <summary>A category in the user's language; one of a component's own stays as it is.</summary>
	public static string Category(string english)
		=> CategoryWords.Contains(english) ? Get(CategoryResource(english), english) : english;

	public static string CategoryResource(string english) => "Designer.Category." + english.Replace(" ", "");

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
