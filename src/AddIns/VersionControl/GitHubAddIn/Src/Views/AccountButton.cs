using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop;

namespace ICSharpCode.GitHubAddIn.Views;

/// <summary>At the right end of the menu row, as in other IDEs: "Sign In", which first says what that is good for, then the user's picture and name with a menu.</summary>
sealed class AccountButton : Button
{
	readonly GitHubAccount account = GitHubAccount.Current;

	public AccountButton()
	{
		// A toolbar gives its button style to Button itself only, and this one is in no toolbar.
		SetResourceReference(StyleProperty, ToolBar.ButtonStyleKey);
		Padding = new Thickness(4, 0, 4, 0); // The menu row keeps its height.
		VerticalAlignment = VerticalAlignment.Center;
		ToolTipService.SetShowOnDisabled(this, true);
		AutomationProperties.SetAutomationId(this, "GitHubAccount");
		account.Changed += (_, _) => Update();
		SD.ResourceService.LanguageChanged += (_, _) => SD.MainThread.InvokeAsyncAndForget(Update);
		Update();
	}

	void Update()
	{
		var content = new StackPanel { Orientation = Orientation.Horizontal };
		var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0), MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis };
		if (account.Account is { } user) {
			content.Children.Add(new AvatarView(16));
			text.Text = user.DisplayName;
			content.Children.Add(text);
			var arrow = new Path { Data = Geometry.Parse("M0,0 L1,0 0.5,1 z"), Width = 7, Height = 3.5, Stretch = Stretch.Fill, Margin = new Thickness(5, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center };
			arrow.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = this });
			content.Children.Add(arrow);
			ToolTip = Texts.Get("SignedInAs", user.Login);
		} else {
			content.Children.Add(new Image { Source = PresentationResourceService.GetBitmapSource("KnownMonikers.GitHub"), Width = 16, Height = 16 });
			text.Text = Texts.Get("SignIn");
			content.Children.Add(text);
			ToolTip = Texts.Get("SignIn.ToolTip");
		}
		Content = content;
		AutomationProperties.SetName(this, text.Text);
		IsEnabled = !account.IsSigningIn;
	}

	protected override void OnClick()
	{
		base.OnClick();
		if (account.Account == null) {
			ComparisonWindow.Ask();
			return;
		}
		var menu = CreateMenu();
		menu.PlacementTarget = this;
		menu.Placement = PlacementMode.Bottom;
		menu.IsOpen = true;
	}

	/// <summary>Of the signed-in user.</summary>
	internal static ContextMenu CreateMenu()
	{
		var account = GitHubAccount.Current;
		var user = account.Account!;
		var names = new StackPanel { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
		names.Children.Add(new TextBlock { Text = user.DisplayName, FontWeight = FontWeights.SemiBold });
		var login = new TextBlock { Text = "@" + user.Login };
		login.SetResourceReference(TextBlock.ForegroundProperty, "MutedForeground");
		names.Children.Add(login);
		var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
		header.Children.Add(new AvatarView(32));
		header.Children.Add(names);

		var menu = new ContextMenu();
		var profile = Item(header, null, () => GitHubAccount.OpenPage(user.HtmlUrl ?? "https://github.com/" + user.Login));
		profile.ToolTip = Texts.Get("ShowProfile");
		AutomationProperties.SetName(profile, Texts.Get("ShowProfile"));
		menu.Items.Add(profile);
		menu.Items.Add(new Separator());
		menu.Items.Add(Item(Texts.Get("OpenRepository.Menu"), "KnownMonikers.Repository", () => OpenRepositoryWindow.Ask()));
		menu.Items.Add(Item(Texts.Get("ManageAccess"), "KnownMonikers.Key", () => GitHubAccount.OpenPage(account.SignInService.AccessAddress)));
		menu.Items.Add(new Separator());
		menu.Items.Add(Item(Texts.Get("SignOut"), "KnownMonikers.Exit", account.SignOut));
		return menu;
	}

	static MenuItem Item(object header, string? icon, Action action)
	{
		var item = new MenuItem { Header = header };
		if (icon != null)
			item.Icon = new Image { Source = PresentationResourceService.GetBitmapSource(icon), Width = 16, Height = 16 };
		item.Click += (_, _) => action();
		return item;
	}
}
