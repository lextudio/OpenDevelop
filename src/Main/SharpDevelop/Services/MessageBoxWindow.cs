#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Logging;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.SharpDevelop.Services;

/// <summary>
/// The message box of the IDE: it follows the theme, which that of the system does not, and otherwise does the same. The first
/// button is the default one, Escape and the close button cancel or confirm an OK, a question with only Yes and No has to be
/// answered, a letter chooses its button, and Ctrl+C copies the whole box as text.
/// </summary>
sealed class MessageBoxWindow : Window
{
	readonly MessageBoxButton buttons;
	readonly string text;
	readonly List<Button> row = new();
	bool shown;

	internal MessageBoxResult Result { get; private set; }

	/// <summary>A short text would make the window narrower than its title, which is cut then. With room for the buttons of the title bar.</summary>
	internal static double WidthOfTitle(string title)
	{
		var text = new TextBlock { Text = title, FontFamily = SystemFonts.CaptionFontFamily, FontSize = SystemFonts.CaptionFontSize, FontWeight = SystemFonts.CaptionFontWeight };
		text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
		return text.DesiredSize.Width + 110;
	}
	internal MessageBoxWindow(string text, string caption, MessageBoxButton buttons, MessageBoxImage image)
	{
		this.text = text ?? "";
		this.buttons = buttons;
		SetResourceReference(StyleProperty, GlobalStyles.DialogWindowStyleKey);
		// An early message comes before the workbench has put its theme into the application.
		IdeThemeService.AddMissingTheme(Resources);
		Title = caption ?? "";
		ResizeMode = ResizeMode.NoResize;
		SizeToContent = SizeToContent.WidthAndHeight;
		MaxWidth = 620;
		MinWidth = Math.Min(MaxWidth, Math.Max(260, WidthOfTitle(Title)));

		var message = new ScrollViewer {
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
			MaxHeight = Math.Max(200, SystemParameters.WorkArea.Height * 0.6),
			Focusable = false,
			Content = new TextBlock { Text = this.text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }
		};
		var top = new DockPanel { Margin = new Thickness(20, 20, 24, 20) };
		if (IconFor(image) is { } icon) {
			DockPanel.SetDock(icon, Dock.Left);
			top.Children.Add(icon);
			message.VerticalAlignment = VerticalAlignment.Center;
		}
		top.Children.Add(message);

		var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(20, 0, 20, 16) };
		foreach (var (result, resource, english) in ButtonsOf(buttons)) {
			var button = new Button {
				Content = ExceptionBoxWindow.GetText(resource, english), MinWidth = 80, Margin = new Thickness(8, 0, 0, 0),
				IsDefault = row.Count == 0,
				IsCancel = result == ResultOfClosing
			};
			button.Click += (_, _) => {
				Result = result;
				this.CloseDialog(true);
			};
			foreach (var key in KeysOf(result, (string)button.Content))
				AccessKeyManager.Register(key, button);
			row.Add(button);
			bottom.Children.Add(button);
		}

		var content = new DockPanel();
		DockPanel.SetDock(bottom, Dock.Bottom);
		content.Children.Add(bottom);
		content.Children.Add(top);
		Content = content;

		CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, _) => Copy()));
		Loaded += (_, _) => {
			shown = true;
			row[0].Focus();
		};
		SourceInitialized += (_, _) => {
			if (ResultOfClosing == null && OperatingSystem.IsWindows())
				EnableMenuItem(GetSystemMenu(new WindowInteropHelper(this).Handle, false), CloseCommand, Grayed);
		};
		Closing += (_, e) => {
			if (Result != MessageBoxResult.None)
				return;
			if (ResultOfClosing is { } result)
				Result = result;
			else if (!Dispatcher.HasShutdownStarted)
				e.Cancel = true;
		};
	}

	/// <summary>What Escape and the close button of the window answer; null when they do nothing.</summary>
	MessageBoxResult? ResultOfClosing => buttons switch {
		MessageBoxButton.OK => MessageBoxResult.OK,
		MessageBoxButton.YesNo => null,
		_ => MessageBoxResult.Cancel
	};

	/// <summary>
	/// Shows the box and returns the answer. Where no window of WPF can be shown (there is no application yet or no longer, or
	/// another thread asks), the message box of the system does it.
	/// </summary>
	/// <param name="owner">Not used while it is not on the screen.</param>
	public static MessageBoxResult Show(Window? owner, string text, string caption, MessageBoxButton buttons, MessageBoxImage image)
	{
		if (Application.Current is not { } application || !application.Dispatcher.CheckAccess() || application.Dispatcher.HasShutdownStarted)
			return ShowOfSystem(owner, text, caption, buttons, image);

		if (owner is not { IsVisible: true })
			owner = null;
		var mainWindow = application.MainWindow;
		var shutdownMode = application.ShutdownMode;
		MessageBoxWindow? window = null;
		try {
			window = new MessageBoxWindow(text, caption, buttons, image);
			if (owner != null)
				window.Owner = owner;
			else
				// Else the end of the only window ends the application.
				application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
			window.WindowStartupLocation = owner != null && owner.WindowState != System.Windows.WindowState.Minimized ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
			window.ShowInTaskbar = owner == null;
			PlaySound(image);
			window.ShowDialog();
			return window.Result;
		} catch (Exception exception) when (window is not { shown: true }) {
			LoggingService.Warn("The message box could not be shown; that of the system is used.", exception);
			return ShowOfSystem(owner, text, caption, buttons, image);
		} finally {
			if (!application.Dispatcher.HasShutdownStarted) {
				// The first window that is made becomes the main one.
				if (window != null && application.MainWindow == window)
					application.MainWindow = mainWindow;
				if (owner == null)
					application.ShutdownMode = shutdownMode;
			}
		}
	}

	static MessageBoxResult ShowOfSystem(Window? owner, string text, string caption, MessageBoxButton buttons, MessageBoxImage image)
		=> owner != null && owner.Dispatcher.CheckAccess()
			? MessageBox.Show(owner, text, caption, buttons, image)
			: MessageBox.Show(text, caption, buttons, image);

	static IEnumerable<(MessageBoxResult, string, string)> ButtonsOf(MessageBoxButton buttons)
	{
		if (buttons is MessageBoxButton.OK or MessageBoxButton.OKCancel)
			yield return (MessageBoxResult.OK, "Global.OKButtonText", "OK");
		if (buttons is MessageBoxButton.YesNo or MessageBoxButton.YesNoCancel) {
			yield return (MessageBoxResult.Yes, "Global.Yes", "Yes");
			yield return (MessageBoxResult.No, "Global.No", "No");
		}
		if (buttons is MessageBoxButton.OKCancel or MessageBoxButton.YesNoCancel)
			yield return (MessageBoxResult.Cancel, "Global.CancelButtonText", "Cancel");
	}

	/// <summary>Yes and No have the first letter of their text; Y and N work in every language.</summary>
	static IEnumerable<string> KeysOf(MessageBoxResult result, string text)
		=> result switch {
			MessageBoxResult.Yes => new[] { "Y", text[..1].ToUpperInvariant() }.Distinct(),
			MessageBoxResult.No => new[] { "N", text[..1].ToUpperInvariant() }.Distinct(),
			_ => Array.Empty<string>()
		};

	static FrameworkElement? IconFor(MessageBoxImage image)
	{
		var name = image switch {
			MessageBoxImage.Error => "StatusError",
			MessageBoxImage.Warning => "StatusWarning",
			MessageBoxImage.Question => "StatusHelp",
			MessageBoxImage.Information => "StatusInformation",
			_ => null
		};
		if (name == null)
			return null;
		try {
			if (PresentationResourceService.LoadThemedImageSource("Icons.16x16." + name) is not { } source)
				return null;
			var icon = new Grid { Width = 32, Height = 32, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Top };
			// The sign is a hole in the icon: white, whatever the theme has behind it. The triangle has room only for a narrow one.
			icon.Children.Add(image == MessageBoxImage.Warning
				? new Rectangle { Fill = Brushes.White, Width = 5, Height = 18, Margin = new Thickness(0, 2, 0, 0) }
				: new Ellipse { Fill = Brushes.White, Width = 22, Height = 22 });
			icon.Children.Add(new Image { Source = source });
			return icon;
		} catch (Exception exception) {
			// The message counts, also before the resources are there.
			LoggingService.Warn("No icon for a message box.", exception);
			return null;
		}
	}

	static void PlaySound(MessageBoxImage image)
	{
		if (!OperatingSystem.IsWindows())
			return;
		MessageBeep((uint)image);
	}

	/// <summary>The text that the message box of Windows copies.</summary>
	internal string CopyText()
	{
		const string line = "---------------------------";
		return string.Join(Environment.NewLine, line, Title, line, text.ReplaceLineEndings(), line,
			string.Concat(row.Select(button => button.Content + "   ")), line, "");
	}

	void Copy()
	{
		try {
			Clipboard.SetText(CopyText());
		} catch (Exception exception) {
			// Another program can hold the clipboard.
			LoggingService.Warn("The text of a message box could not be copied.", exception);
		}
	}

	const uint CloseCommand = 0xF060; // SC_CLOSE
	const uint Grayed = 1; // MF_GRAYED

	[DllImport("user32.dll")]
	static extern IntPtr GetSystemMenu(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool revert);

	[DllImport("user32.dll")]
	static extern int EnableMenuItem(IntPtr menu, uint item, uint enable);

	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	static extern bool MessageBeep(uint type);
}
