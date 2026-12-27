using System.Windows;
using ICSharpCode.SharpDevelop;

namespace ICSharpCode.GitHubAddIn.Views;

/// <summary>Before a sign-in: says what it is good for, so that nobody signs in without a need.</summary>
sealed partial class ComparisonWindow : Window
{
	ComparisonWindow()
	{
		InitializeComponent();
		Owner = SignInWindow.OwnerOf();
	}

	public static void Ask()
	{
		if (new ComparisonWindow().ShowDialog() == true)
			GitHubAccount.Current.SignInAsync().FireAndForget();
	}

	void SignInClick(object sender, RoutedEventArgs e) => DialogResult = true;
}
