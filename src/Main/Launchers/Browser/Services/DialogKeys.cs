using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace OpenDevelop.Launchers.Browser;

/// <summary>Closes a dialog without a Cancel button with Escape: in a page a window has no title bar, and so no button to close it.</summary>
static class DialogKeys
{
	public static void Connect() => EventManager.RegisterClassHandler(typeof(Window), Keyboard.KeyDownEvent, new KeyEventHandler((sender, e) => {
		// Only for a dialog that waits: a floating pad is a window too. A Cancel button gets the key itself, after this.
		if (e.Key != Key.Escape || !ComponentDispatcher.IsThreadModal || sender is not Window window || ReferenceEquals(window, Application.Current.MainWindow) || HasCancelButton(window))
			return;
		e.Handled = true;
		window.Close();
	}));

	static bool HasCancelButton(DependencyObject element)
	{
		if (element is Button { IsCancel: true, IsVisible: true })
			return true;
		for (int i = VisualTreeHelper.GetChildrenCount(element) - 1; i >= 0; i--) {
			if (HasCancelButton(VisualTreeHelper.GetChild(element, i)))
				return true;
		}
		return false;
	}
}
