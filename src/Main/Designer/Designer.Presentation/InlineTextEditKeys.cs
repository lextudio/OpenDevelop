using System.Windows.Input;

namespace ICSharpCode.SharpDevelop.Designer.Presentation;

/// <summary>What a key press does in a designer's inline text editor.</summary>
public enum InlineTextEditKeyAction
{
	/// <summary>Not an editor command; let the text box handle it.</summary>
	None,
	Commit,
	Cancel,
	InsertNewline
}

/// <summary>
/// The in-process WPF designer's <c>InPlaceEditor</c> contract: Enter commits, Shift+Enter inserts a
/// newline, Escape cancels. A newline is only meaningful where the edited value is multi-line text
/// (a TextBlock's Text); elsewhere Shift+Enter commits like Enter.
/// </summary>
public static class InlineTextEditKeys
{
	public static string MultilineToolTip => DesignerText.Get("Designer.TextEdit.Keys", "Press Enter to apply changes,\nShift+Enter to insert a newline,\nEsc to cancel editing.");

	public static InlineTextEditKeyAction Resolve(Key key, ModifierKeys modifiers, bool acceptsNewlines)
	{
		if (key == Key.Escape)
			return InlineTextEditKeyAction.Cancel;
		if (key != Key.Enter)
			return InlineTextEditKeyAction.None;
		return acceptsNewlines && (modifiers & ModifierKeys.Shift) != 0
			? InlineTextEditKeyAction.InsertNewline
			: InlineTextEditKeyAction.Commit;
	}

	/// <summary>
	/// The key that a box over the canvas goes by. On Windows a key that an input method took belongs to it: Enter ends its
	/// composition and not the edit. The other platforms report every key that way while an input method is on.
	/// </summary>
	public static Key KeyOf(Key key, Key imeProcessedKey, bool onWindows) => key == Key.ImeProcessed && !onWindows ? imeProcessedKey : key;

	/// <summary>
	/// Whether the KeyDown event has to stay unhandled, because on Windows a handled one brings no text. The other keys, which
	/// the text box has seen already, can be handled so that no shortcut of the designer or the IDE takes them.
	/// </summary>
	public static bool CanBringText(Key key, ModifierKeys modifiers)
	{
		if (key is >= Key.F1 and <= Key.F24 or Key.Back or Key.Delete or Key.Insert or Key.Home or Key.End or Key.PageUp or Key.PageDown
			or Key.Left or Key.Right or Key.Up or Key.Down or Key.Apps)
			return false;
		// Ctrl+Alt is AltGr, which writes "@" and the like. Alt alone reports Key.System and is for the window.
		return (modifiers & ModifierKeys.Alt) != 0 || (modifiers & (ModifierKeys.Control | ModifierKeys.Windows)) == 0;
	}
}
