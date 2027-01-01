#nullable enable

using System.Linq;
using System.Windows;

namespace ICSharpCode.Core.Presentation;

/// <summary>
/// The window that a dialog belongs to. Linked into the add-ins that open dialogs from a document or a pad.
/// </summary>
static class DialogOwner
{
	/// <summary>
	/// The active window, or <paramref name="fallback"/> when no window of the IDE is active. Window.GetWindow cannot tell the
	/// window of a floating document: its content stays a logical child of the docking manager in the main window.
	/// </summary>
	public static Window? ActiveOr(Window? fallback)
	{
		var application = Application.Current;
		if (application == null || !application.Dispatcher.CheckAccess())
			return fallback;
		return application.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive) ?? fallback;
	}
}
