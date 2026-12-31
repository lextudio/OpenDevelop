#nullable enable
using System.Windows;

using ICSharpCode.SharpDevelop;

namespace ICSharpCode.ILSpy;

/// <summary>
/// The message boxes of ILSpy's own code, shown as those of the IDE. The compiler finds this class before that of WPF in every
/// namespace of ILSpy, so its files stay as they are.
/// </summary>
static class MessageBox
{
	public static MessageBoxResult Show(string text, string? caption = null, MessageBoxButton buttons = MessageBoxButton.OK,
		MessageBoxImage image = MessageBoxImage.None, MessageBoxResult defaultResult = MessageBoxResult.None)
	{
		var service = SD.MessageService;
		// Before something is deleted or written over, Enter means No.
		if (buttons == MessageBoxButton.YesNo && defaultResult == MessageBoxResult.No)
			return service.ShowCustomDialog(caption ?? service.DefaultMessageBoxTitle, text, 1, 1, "${res:Global.Yes}", "${res:Global.No}") == 0 ? MessageBoxResult.Yes : MessageBoxResult.No;
		if (buttons == MessageBoxButton.YesNo)
			return service.AskQuestion(text, caption) ? MessageBoxResult.Yes : MessageBoxResult.No;
		if (buttons != MessageBoxButton.OK)
			throw new System.NotSupportedException("No message box of the IDE has the buttons " + buttons + ".");
		if (image is MessageBoxImage.Error)
			service.ShowError(text);
		else if (image is MessageBoxImage.Warning)
			service.ShowWarning(text);
		else
			service.ShowMessage(text, caption);
		return MessageBoxResult.OK;
	}

	/// <param name="owner">The active window is the owner, as for all of the IDE.</param>
	public static MessageBoxResult Show(Window owner, string text, string? caption = null, MessageBoxButton buttons = MessageBoxButton.OK,
		MessageBoxImage image = MessageBoxImage.None, MessageBoxResult defaultResult = MessageBoxResult.None, MessageBoxOptions options = MessageBoxOptions.None)
		=> Show(text, caption, buttons, image, defaultResult);
}
