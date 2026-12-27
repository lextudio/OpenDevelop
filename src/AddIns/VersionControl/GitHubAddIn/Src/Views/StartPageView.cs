using System;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.Core.Presentation;

namespace ICSharpCode.GitHubAddIn.Views;

/// <summary>Beside the buttons of the Start Page: one that opens a repository, and who has signed in. The IDE works without a sign-in, so this place does not ask for one.</summary>
sealed class StartPageView : StackPanel
{
	readonly GitHubAccount account = GitHubAccount.Current;
	readonly StackPanel user = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0) };
	readonly TextBlock name = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };

	public StartPageView()
	{
		Orientation = Orientation.Horizontal;
		Children.Add(CreateButton("KnownMonikers.GitHub", Texts.Get("OpenRepository.Menu"), () => OpenRepositoryWindow.Ask()));
		user.Children.Add(new AvatarView(22));
		user.Children.Add(name);
		Children.Add(user);
		Loaded += (_, _) => {
			account.Changed -= Update;
			account.Changed += Update;
			Update(null, EventArgs.Empty);
		};
		Unloaded += (_, _) => account.Changed -= Update;
		Update(null, EventArgs.Empty);
	}

	void Update(object? sender, EventArgs e)
	{
		user.Visibility = account.Account != null ? Visibility.Visible : Visibility.Collapsed;
		name.Text = account.Account is { } known ? Texts.Get("SignedInAs", known.DisplayName) : "";
	}

	static Button CreateButton(string icon, string text, Action action)
	{
		var content = new StackPanel { Orientation = Orientation.Horizontal };
		content.Children.Add(new Image { Source = PresentationResourceService.GetBitmapSource(icon), Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0) });
		content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
		var button = new Button { Content = content, Margin = new Thickness(8, 0, 0, 0) };
		button.SetResourceReference(StyleProperty, GlobalStyles.ButtonStyleKey);
		System.Windows.Automation.AutomationProperties.SetName(button, text);
		button.Click += (_, _) => action();
		return button;
	}
}
