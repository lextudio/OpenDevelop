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
