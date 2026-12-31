#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Workbench;

using OpenAvalon.Dialogs;

namespace ICSharpCode.SharpDevelop.Services;

/// <summary>
/// The message boxes and questions of the IDE, shown with the task dialogs of OpenAvalon: the same on every platform, in the
/// light or dark theme of the IDE, with the texts, keys, sound and copying (Ctrl+C) of the message box of Windows.
/// </summary>
static class MessageDialogs
{
	/// <summary>
	/// Shows a message box and returns the answer. Where no window of WPF can be shown (there is no application yet or no
	/// longer, or another thread asks), the message box of the system does it.
	/// </summary>
	/// <param name="owner">Not used while it is not on the screen.</param>
	public static MessageBoxResult Show(Window? owner, string text, string caption, MessageBoxButton buttons, MessageBoxImage image)
	{
		if (Application.Current is not { } application || !application.Dispatcher.CheckAccess() || application.Dispatcher.HasShutdownStarted)
			return ShowOfSystem(owner, text, caption, buttons, image);
		var page = CreateMessage(text, caption, buttons, image);
		bool shown = false;
		page.Created += (_, _) => shown = true;
		try {
			return ResultOf(Show(application, owner, page), buttons);
		} catch (Exception exception) when (!shown) {
			LoggingService.Warn("The message box could not be shown; that of the system is used.", exception);
			return ShowOfSystem(owner, text, caption, buttons, image);
		}
	}

	/// <summary>Asks with buttons of the caller and returns the number of the chosen one; -1 when the dialog is closed without one.</summary>
	public static int Ask(Window? owner, string text, string caption, DialogIcon icon, int acceptButton, int cancelButton, IReadOnlyList<DialogButton> buttons)
	{
		var page = CreateQuestion(text, caption, icon, acceptButton, cancelButton, buttons);
		return IndexOf(page, Show(Application.Current, owner, page));
	}

	internal static DialogPage CreateMessage(string text, string caption, MessageBoxButton buttons, MessageBoxImage image)
	{
		DialogCommand[] commands = buttons switch {
			MessageBoxButton.OKCancel => [DialogCommand.OK, DialogCommand.Cancel],
			MessageBoxButton.YesNo => [DialogCommand.Yes, DialogCommand.No],
			MessageBoxButton.YesNoCancel => [DialogCommand.Yes, DialogCommand.No, DialogCommand.Cancel],
			_ => [DialogCommand.OK]
		};
		var page = DialogPage.Message(text, caption, commands);
		page.Icon = image switch {
			MessageBoxImage.Error => DialogIcon.Error,
			MessageBoxImage.Warning => DialogIcon.Warning,
			MessageBoxImage.Question => DialogIcon.Question,
			MessageBoxImage.Information => DialogIcon.Information,
			_ => DialogIcon.None
		};
		return page;
	}

	internal static DialogPage CreateQuestion(string text, string caption, DialogIcon icon, int acceptButton, int cancelButton, IReadOnlyList<DialogButton> buttons)
	{
		var page = new DialogPage { Text = text ?? "", Caption = caption ?? "", Icon = icon };
		foreach (var button in buttons)
			page.Buttons.Add(button);
		page.DefaultButton = page.Buttons.ElementAtOrDefault(acceptButton);
		page.CloseButton = page.Buttons.ElementAtOrDefault(cancelButton);
		page.AllowCancel = page.CloseButton == null;
		return page;
	}

	internal static int IndexOf(DialogPage page, DialogButton answer) => page.Buttons.IndexOf(answer);

	/// <summary>The end of the program closes a box without an answer.</summary>
	internal static MessageBoxResult ResultOf(DialogButton answer, MessageBoxButton buttons) => answer.Command switch {
		DialogCommand.OK => MessageBoxResult.OK,
		DialogCommand.Yes => MessageBoxResult.Yes,
		DialogCommand.No => MessageBoxResult.No,
		_ => buttons switch {
			MessageBoxButton.OK => MessageBoxResult.OK,
			MessageBoxButton.YesNo => MessageBoxResult.None,
			_ => MessageBoxResult.Cancel
		}
	};

	static DialogButton Show(Application? application, Window? owner, DialogPage page)
	{
		if (owner is not { IsVisible: true })
			owner = null;
		if (application == null || application.Dispatcher.HasShutdownStarted)
			return page.Show(owner);
		var mainWindow = application.MainWindow;
		var shutdownMode = application.ShutdownMode;
		// An early message comes before the workbench has put its theme into the application.
		var earlyTheme = new ResourceDictionary();
		IdeThemeService.AddMissingTheme(earlyTheme);
		bool isEarly = earlyTheme.MergedDictionaries.Count > 0;
		try {
			if (isEarly)
				application.Resources.MergedDictionaries.Add(earlyTheme);
			if (owner == null)
				// Else the end of the only window ends the application.
				application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
			return page.Show(owner);
		} finally {
			if (!application.Dispatcher.HasShutdownStarted) {
				if (isEarly)
					application.Resources.MergedDictionaries.Remove(earlyTheme);
				if (owner == null) {
					// The first window that is made becomes the main one.
					if (application.MainWindow != mainWindow)
						application.MainWindow = mainWindow;
					application.ShutdownMode = shutdownMode;
				}
			}
		}
	}

	static MessageBoxResult ShowOfSystem(Window? owner, string text, string caption, MessageBoxButton buttons, MessageBoxImage image)
		=> owner is { } && owner.Dispatcher.CheckAccess() && owner.IsVisible
			? MessageBox.Show(owner, text, caption, buttons, image)
			: MessageBox.Show(text, caption, buttons, image);
}
