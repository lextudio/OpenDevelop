using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ICSharpCode.GitHubAddIn.Services;
using ICSharpCode.SharpDevelop;

namespace ICSharpCode.GitHubAddIn.Views;

/// <summary>Shows the code to enter at GitHub, until the user has done that.</summary>
sealed partial class SignInWindow : Window
{
	readonly DeviceCode code;

	SignInWindow(DeviceCode code)
	{
		this.code = code;
		InitializeComponent();
		codeBox.Text = code.UserCode;
		Loaded += (_, _) => openButton.Focus();
	}

	/// <param name="signedIn">Ends when the user has entered the code.</param>
	/// <param name="cancellation">Ends <paramref name="signedIn"/>.</param>
	/// <returns>Null when the user did not want to.</returns>
	public static Tokens? Ask(DeviceCode code, Task<Tokens?> signedIn, CancellationTokenSource cancellation)
	{
		var window = new SignInWindow(code) { Owner = OwnerOf() };
		bool isClosed = false;
		window.Closed += (_, _) => isClosed = true;
		CloseAtEnd().FireAndForget();
		window.ShowDialog();
		if (!signedIn.IsCompleted) {
			cancellation.Cancel();
			return null;
		}
		return signedIn.GetAwaiter().GetResult();

		async Task CloseAtEnd()
		{
			await Task.WhenAny(signedIn);
			if (isClosed)
				return;
			window.Close();
			// The user is in the browser now.
			window.Owner?.Activate();
		}
	}

	/// <summary>A dialog that is open already, or the main window.</summary>
	internal static Window OwnerOf() => Application.Current.Windows.OfType<Window>().LastOrDefault(window => window.IsActive) ?? SD.Workbench.MainWindow;

	void CopyClick(object sender, RoutedEventArgs e) => SD.Clipboard.SetText(code.UserCode);

	void OpenClick(object sender, RoutedEventArgs e)
	{
		SD.Clipboard.SetText(code.UserCode);
		GitHubAccount.OpenPage(code.VerificationUri);
	}
}
