using System.Collections.Generic;
using System.Linq;

namespace ICSharpCode.WpfDesign.AddIn.OutOfProcess
{
	/// <summary>The event that a double click on an element makes a handler for, as in Visual Studio's designer.</summary>
	static class WpfDefaultEvent
	{
		// WPF names a default event on few types only. The special ones come first: a DatePicker has several events, a
		// Button only Click.
		static readonly string[] ByPreference = {
			"SelectedDatesChanged", "SelectedDateChanged", "SelectedItemChanged", "PasswordChanged", "TextChanged",
			"SelectionChanged", "ValueChanged", "Checked", "Click"
		};

		/// <summary>The name of the default event among those of an element, or null if it has none (a panel, a border).</summary>
		public static string? Of(IEnumerable<string> events, bool isRoot)
		{
			var names = events.ToHashSet();
			if (isRoot)
				return names.Contains("Loaded") ? "Loaded" : null;
			// A MenuItem can be checked, but it is there to be clicked.
			return names.Contains("SubmenuOpened") && names.Contains("Click") ? "Click" : ByPreference.FirstOrDefault(names.Contains);
		}

		/// <summary>Whether a double click opens the handler even if the element has a text to edit, as for a Button or a
		/// ComboBox. The text of a TextBlock, a Label, a TextBox or a MenuItem is edited in place.</summary>
		public static bool ComesBeforeText(string elementType, string? defaultEvent, bool isRoot)
			=> !isRoot && elementType != "MenuItem" && defaultEvent is not (null or "TextChanged");
	}
}
