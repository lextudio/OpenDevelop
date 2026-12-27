using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Logging;

namespace ICSharpCode.SharpDevelop.Services;

/// <summary>WPF-backed application message service with the workbench as dialog owner.</summary>
sealed class WpfMessageService : IMessageService
{
	// Integration-test runs (OpenDevelopAppFixture sets OD_TEST_MODE=1) have nobody to click a
	// modal dialog: showing one would hang the run/CI forever, so every dialog in this service
	// is skipped in favor of a safe default answer, logged instead of displayed.
	static bool IsTestMode => TestMode.IsActive;

	Dispatcher dispatcher;

	public void Attach(Dispatcher dispatcher, Window dialogOwner)
	{
		this.dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
		DialogOwner = dialogOwner;
	}

	public Window DialogOwner { get; set; }
	public string DefaultMessageBoxTitle => ProductName;
	public string ProductName => ICSharpCode.Core.ShellProduct.DisplayName;

	T Invoke<T>(Func<T> action) => dispatcher == null || dispatcher.CheckAccess() ? action() : dispatcher.Invoke(action);
	void Invoke(Action action)
	{
		if (dispatcher == null || dispatcher.CheckAccess())
			action();
		else
			dispatcher.Invoke(action);
	}

	Task<T> InvokeAsync<T>(Func<T> action)
	{
		if (dispatcher == null || dispatcher.CheckAccess()) {
			try { return Task.FromResult(action()); }
			catch (Exception ex) { return Task.FromException<T>(ex); }
		}
		// The IDE's main loop runs the callback as a joinable task (JoinableTaskFactory.Run can wait for it);
		// only a dispatcher other than the IDE's falls back to a plain dispatcher operation.
		var mainLoop = SD.GetService<IMessageLoop>();
		if (mainLoop != null && mainLoop.Dispatcher == dispatcher)
			return mainLoop.InvokeAsync(action);
#pragma warning disable VSTHRD001 // a dispatcher other than the IDE's main loop has no joinable context
		return dispatcher.InvokeAsync(action).Task;
#pragma warning restore VSTHRD001
	}

	public Task<bool> AskQuestionAsync(string question, string caption = null) =>
		InvokeAsync(() => AskQuestion(question, caption));

	public Task<int> ShowCustomDialogAsync(string caption, string dialogText, int acceptButtonIndex, int cancelButtonIndex, params string[] buttontexts) =>
		InvokeAsync(() => ShowCustomDialog(caption, dialogText, acceptButtonIndex, cancelButtonIndex, buttontexts));

	public Task<int> ShowCustomDialogAsync(string caption, string dialogText, string iconName, int acceptButtonIndex, int cancelButtonIndex, params string[] buttontexts) =>
		InvokeAsync(() => ShowCustomDialog(caption, dialogText, iconName, acceptButtonIndex, cancelButtonIndex, buttontexts));

	public Task<string> ShowInputBoxAsync(string caption, string dialogText, string defaultValue) =>
		InvokeAsync(() => ShowInputBox(caption, dialogText, defaultValue));

	public Task<ChooseSaveErrorResult> ChooseSaveErrorAsync(FileName fileName, string message, string dialogName, Exception exceptionGot, bool chooseLocationEnabled) =>
		InvokeAsync(() => ChooseSaveError(fileName, message, dialogName, exceptionGot, chooseLocationEnabled));

	static MessageBoxResult DefaultResult(MessageBoxButton buttons) => buttons switch {
		MessageBoxButton.OK => MessageBoxResult.OK,
		MessageBoxButton.YesNo => MessageBoxResult.No,
		MessageBoxButton.YesNoCancel => MessageBoxResult.Cancel,
		_ => MessageBoxResult.Cancel
	};

	MessageBoxResult Show(string message, string caption, MessageBoxButton buttons, MessageBoxImage image)
	{
		if (IsTestMode) {
			var result = DefaultResult(buttons);
			if (buttons == MessageBoxButton.YesNo && TestDialogAnswers.TryDequeue(TestDialogAnswers.Question, out var answer) && answer.Length > 0)
				result = string.Equals(answer[0], "yes", StringComparison.OrdinalIgnoreCase) ? MessageBoxResult.Yes : MessageBoxResult.No;
			LoggingService.Info($"OD_TEST_MODE: suppressed dialog \"{StringParser.Parse(caption)}\" ({StringParser.Parse(message)}), auto-answered {result}");
			TestDialogAnswers.RecordSuppressed(StringParser.Parse(message));
			return result;
		}
		return ShowBox(StringParser.Parse(message), StringParser.Parse(caption), buttons, image);
	}

	/// <summary>Shows the message box without a look at the test mode.</summary>
	internal MessageBoxResult ShowBox(string text, string caption, MessageBoxButton buttons, MessageBoxImage image) =>
		Invoke(() => MessageBoxWindow.Show(GetDialogOwner(), text, caption, buttons, image));

	Window GetDialogOwner()
	{
		Window owner = DialogOwner;
		if (Application.Current != null && Application.Current.Dispatcher.CheckAccess()) {
			foreach (Window window in Application.Current.Windows) {
				if (window.IsActive) {
					owner = window;
					break;
				}
			}
		}
		return owner;
	}

	// Errors are the messages users actually need to copy (to search for, or paste into a bug
	// report), so they get the same selectable/copyable dialog as exceptions rather than the
	// message box, whose text cannot be selected. Warnings and informational messages below
	// deliberately stay with the message box: they are short and transient, and the bigger dialog
	// would overstate them.
	public void ShowError(string message)
	{
		LoggingService.Error(message);
		if (IsTestMode) {
			LoggingService.Info($"OD_TEST_MODE: suppressed error dialog ({StringParser.Parse(message)})");
			return;
		}
		Invoke(() => {
			string text = StringParser.Parse(message);
			// The copyable dialog can only be used once the workbench owns the app's lifetime.
			// Errors reported before the main window exists (add-in tree load failures) or while
			// it is tearing down would otherwise be the only window around: dismissing one would
			// shut the app down under WPF's default OnLastWindowClose mode. The message box
			// takes care of that itself.
			if (GetDialogOwner() is Window owner)
				ExceptionBox.ShowCopyableError(StringParser.Parse("${res:MessageService.ErrorOccurred}"), text, owner);
			else
				MessageBoxWindow.Show(null, text, ErrorTitle, MessageBoxButton.OK, MessageBoxImage.Error);
		});
	}

	/// <summary>An error can come before the texts are loaded.</summary>
	static string ErrorTitle => StringParser.GetValue("res:Global.ErrorText") ?? "Error";

	public void ShowWarning(string message)
	{
		LoggingService.Warn(message);
		Show(message, "${res:Global.WarningText}", MessageBoxButton.OK, MessageBoxImage.Warning);
	}

	public void ShowMessage(string message, string caption = null)
	{
		LoggingService.Info(message);
		Show(message, caption ?? DefaultMessageBoxTitle, MessageBoxButton.OK, MessageBoxImage.Information);
	}

	public void ShowException(Exception ex, string message = null)
	{
		LoggingService.Error(message, ex);
		ShowExceptionDialog(ex, message);
	}

	public void ShowHandledException(Exception ex, string message = null)
	{
		LoggingService.Warn(message, ex);
		// A file that another program holds or that is protected is no defect of the IDE: the reason, without a stack.
		if (!IsTestMode && ex is System.IO.IOException or UnauthorizedAccessException)
			ShowError(CombineException(message, ex, includeDetails: false));
		else
			ShowExceptionDialog(ex, message);
	}

	// Every ShowException/ShowHandledException call site throughout the app (command handlers,
	// FireAndForget's fault continuation, background parse failures, ...) used to end up in a
	// bare MessageBox.Show whose text cannot be selected or copied. Route them through the same
	// copyable ExceptionBox the global unhandled-exception handlers use instead.
	void ShowExceptionDialog(Exception ex, string message)
	{
		if (IsTestMode) {
			LoggingService.Info($"OD_TEST_MODE: suppressed exception dialog ({StringParser.Parse(message ?? "")})");
			TestDialogAnswers.RecordSuppressed("exception: " + (ex?.Message ?? message));
			return;
		}
		string caption = string.IsNullOrEmpty(message) ? ErrorTitle : StringParser.Parse(message);
		Invoke(() => ExceptionBox.ShowReportedError(ex, caption));
	}

	static string CombineException(string message, Exception ex, bool includeDetails)
	{
		string exceptionText = includeDetails ? ex?.ToString() : ex?.Message;
		if (string.IsNullOrEmpty(message))
			return exceptionText ?? StringParser.Parse("${res:MessageService.UnknownError}");
		return string.IsNullOrEmpty(exceptionText) || message.Contains(exceptionText, StringComparison.Ordinal) ? message : message + "\n\n" + exceptionText;
	}

	public void ShowErrorFormatted(string formatstring, params object[] formatitems) =>
		ShowError(StringParser.Format(formatstring, formatitems));

	public void ShowWarningFormatted(string formatstring, params object[] formatitems) =>
		ShowWarning(StringParser.Format(formatstring, formatitems));

	public void ShowMessageFormatted(string formatstring, string caption, params object[] formatitems) =>
		ShowMessage(StringParser.Format(formatstring, formatitems), caption);

	public bool AskQuestion(string question, string caption = null) =>
		Show(question, caption ?? "${res:Global.QuestionText}", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

	public int ShowCustomDialog(string caption, string dialogText, int acceptButtonIndex, int cancelButtonIndex, params string[] buttontexts)
		=> ShowCustomDialog(caption, dialogText, null, acceptButtonIndex, cancelButtonIndex, buttontexts);

	// In test mode a dialog with an icon is recorded as "[icon] text".
	int ShowCustomDialog(string caption, string dialogText, string iconName, int acceptButtonIndex, int cancelButtonIndex, string[] buttontexts)
	{
		if (IsTestMode) {
			int answer = TestDialogAnswers.TryDequeue(TestDialogAnswers.Button, out var queued) && queued.Length > 0 ? int.Parse(queued[0]) : cancelButtonIndex;
			LoggingService.Info($"OD_TEST_MODE: suppressed custom dialog \"{StringParser.Parse(caption)}\" ({StringParser.Parse(dialogText)}), auto-answered {answer}");
			TestDialogAnswers.RecordSuppressed((string.IsNullOrEmpty(iconName) ? "" : "[" + iconName + "] ") + StringParser.Parse(dialogText));
			return answer;
		}
		return Invoke(() => ShowButtonDialog(caption, dialogText, iconName, acceptButtonIndex, cancelButtonIndex, buttontexts));
	}

	int ShowButtonDialog(string caption, string dialogText, string iconName, int acceptButtonIndex, int cancelButtonIndex, string[] buttontexts)
	{
		int result = -1;
		var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
		var window = CreateDialog(caption, dialogText, iconName, buttons);
		for (int index = 0; index < buttontexts.Length; index++) {
			int selectedIndex = index;
			var button = new Button {
				Content = StringParser.Parse(buttontexts[index]), MinWidth = 80, Margin = new Thickness(4, 0, 0, 0),
				IsDefault = index == acceptButtonIndex, IsCancel = index == cancelButtonIndex
			};
				button.Click += (_, _) => { result = selectedIndex; CloseDialog(window); };
			buttons.Children.Add(button);
		}
		window.ShowDialog();
		return result;
	}

	public string ShowInputBox(string caption, string dialogText, string defaultValue)
	{
		if (IsTestMode) {
			string answer = TestDialogAnswers.TryDequeue(TestDialogAnswers.Input, out var queued) && queued.Length > 0 ? queued[0] : null;
			LoggingService.Info($"OD_TEST_MODE: suppressed input box \"{StringParser.Parse(caption)}\" ({StringParser.Parse(dialogText)}), auto-answered {(answer == null ? "null (cancel)" : "\"" + answer + "\" (queued)")}");
			return answer;
		}
		return Invoke(() => {
		var textBox = new TextBox { Text = defaultValue ?? string.Empty, MinWidth = 360, Margin = new Thickness(0, 8, 0, 12) };
		var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
		var content = new StackPanel();
		content.Children.Add(new TextBlock { Text = StringParser.Parse(dialogText), TextWrapping = TextWrapping.Wrap });
		content.Children.Add(textBox);
		content.Children.Add(buttons);
		var window = CreateDialog(caption, content);
		var ok = new Button { Content = StringParser.Parse("${res:Global.OKButtonText}"), IsDefault = true, MinWidth = 80, Margin = new Thickness(4, 0, 0, 0) };
		var cancel = new Button { Content = StringParser.Parse("${res:Global.CancelButtonText}"), IsCancel = true, MinWidth = 80, Margin = new Thickness(4, 0, 0, 0) };
		ok.Click += (_, _) => CloseDialog(window);
		buttons.Children.Add(ok);
		buttons.Children.Add(cancel);
		textBox.Loaded += (_, _) => {
			textBox.Focus();
			textBox.SelectAll();
		};
		return window.ShowDialog() == true ? textBox.Text : null;
		});
	}

	// Setting DialogResult straight from a Click handler closes (and disposes) the window while we
	// are still inside the host's input callback, which on the portable WPF backend runs inside the
	// Silk.NET render loop -- disposing the view there throws "You cannot call `Reset` inside of the
	// render loop!". Post the close so it happens after the input pump has unwound.
	static void CloseDialog(Window window) =>
		window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => {
			if (window.IsVisible)
				window.DialogResult = true;
		}));

	Window CreateDialog(string caption, string text, UIElement buttons) => CreateDialog(caption, text, null, buttons);

	Window CreateDialog(string caption, string text, string iconName, UIElement buttons)
	{
		var panel = new StackPanel();
		UIElement message = new TextBlock { Text = StringParser.Parse(text), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
		var icon = string.IsNullOrEmpty(iconName) ? null : PresentationResourceService.GetBitmapSource(iconName);
		if (icon != null) {
			var row = new DockPanel();
			var image = new Image { Source = icon, Width = 32, Height = 32, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top };
			DockPanel.SetDock(image, Dock.Left);
			row.Children.Add(image);
			row.Children.Add(message);
			message = row;
		}
		((FrameworkElement)message).Margin = new Thickness(0, 0, 0, 16);
		panel.Children.Add(message);
		panel.Children.Add(buttons);
		return CreateDialog(caption, panel);
	}

	// The text of a button or menu entry is often the title too; a title has no access key.
	static string ParseCaption(string caption) => caption.StartsWith("${res:", StringComparison.Ordinal)
		? System.Text.RegularExpressions.Regex.Replace(StringParser.Parse(caption), @"\s*\(&\w\)|&(?=\w)", "") : StringParser.Parse(caption);

	Window CreateDialog(string caption, UIElement content)
	{
		var owner = GetDialogOwner();
		var window = new Window {
			Title = ParseCaption(caption ?? DefaultMessageBoxTitle), Owner = owner,
			WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
			SizeToContent = SizeToContent.WidthAndHeight, MinWidth = 420, MaxWidth = 720,
			Content = new Border { Padding = new Thickness(20), Child = content }, ShowInTaskbar = false
		};
		window.SetResourceReference(FrameworkElement.StyleProperty, GlobalStyles.DialogWindowStyleKey);
		return window;
	}

	public void InformSaveError(FileName fileName, string message, string dialogName, Exception exceptionGot) =>
		ShowError(CombineException($"{ResolveSaveErrorMessage(fileName, message, exceptionGot)}\n\n{fileName}", exceptionGot, includeDetails: false));

	public ChooseSaveErrorResult ChooseSaveError(FileName fileName, string message, string dialogName, Exception exceptionGot, bool chooseLocationEnabled)
	{
		string text = CombineException($"{ResolveSaveErrorMessage(fileName, message, exceptionGot)}\n\n{fileName}", exceptionGot, includeDetails: false);
		string[] buttons = chooseLocationEnabled
			? ["${res:Global.RetryButtonText}", "${res:Global.IgnoreButtonText}", "${res:Global.ChooseLocationButtonText}"]
			: ["${res:Global.RetryButtonText}", "${res:Global.IgnoreButtonText}"];
		while (true) {
			switch (ShowCustomDialog(dialogName ?? "${res:FileUtilityService.ErrorWhileSaving}", text, "Icons.16x16.Error", 0, 1, buttons)) {
				case 0:
					return ChooseSaveErrorResult.Retry;
				case 2 when chooseLocationEnabled:
					// Cancelled: ask again, so that the changes are not lost by it.
					if (Invoke(() => ChooseLocation(fileName)) is { } location)
						return ChooseSaveErrorResult.SaveAlternative(location);
					break;
				default:
					return ChooseSaveErrorResult.Ignore;
			}
		}
	}

	FileName ChooseLocation(FileName fileName)
	{
		var dialog = new Microsoft.Win32.SaveFileDialog {
			OverwritePrompt = true, InitialDirectory = System.IO.Path.GetDirectoryName(fileName),
			FileName = System.IO.Path.GetFileName(fileName), DefaultExt = System.IO.Path.GetExtension(fileName)
		};
		return dialog.ShowDialog(GetDialogOwner()) == true ? FileName.Create(dialog.FileName) : null;
	}

	// message comes in as a raw resource template (e.g. FileUtilityService.CantLoadFileStandardText,
	// "Can't load file ${FileNameWithoutPath} under ${Path}.") - the WinForms SaveErrorInformDialog
	// this replaced used to run it through StringParser.Parse with these same tags before display;
	// this port dropped that step, so the dialog showed the literal "${FileNameWithoutPath}" text.
	static string ResolveSaveErrorMessage(FileName fileName, string message, Exception exceptionGot) =>
		StringParser.Parse(message,
			new StringTagPair("FileName", fileName),
			new StringTagPair("Path", System.IO.Path.GetDirectoryName(fileName)),
			new StringTagPair("FileNameWithoutPath", System.IO.Path.GetFileName(fileName)),
			new StringTagPair("Exception", exceptionGot.GetType().FullName));
}
