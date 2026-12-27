using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ICSharpCode.GitHubAddIn.Views;

/// <summary>The round picture of the account, or its initials until there is one.</summary>
sealed class AvatarView : Grid
{
	public AvatarView(double size)
	{
		Width = Height = size;
		VerticalAlignment = VerticalAlignment.Center;
		Loaded += (_, _) => {
			GitHubAccount.Current.Changed -= Update;
			GitHubAccount.Current.Changed += Update;
			Update(null, EventArgs.Empty);
		};
		Unloaded += (_, _) => GitHubAccount.Current.Changed -= Update;
		Update(null, EventArgs.Empty);
	}

	void Update(object? sender, EventArgs e)
	{
		Children.Clear();
		if (GitHubAccount.Current.Account is not { } account)
			return;
		if (GitHubAccount.Current.Picture is { } picture) {
			var image = new Image { Source = picture, Width = Width, Height = Height, Stretch = Stretch.UniformToFill, Clip = new EllipseGeometry(new Point(Width / 2, Height / 2), Width / 2, Height / 2) };
			RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
			Children.Add(image);
			return;
		}
		var circle = new Ellipse();
		circle.SetResourceReference(Shape.FillProperty, "Selection");
		var initials = new TextBlock {
			Text = InitialsOf(account.DisplayName), FontSize = Width * 0.42, FontWeight = FontWeights.SemiBold,
			HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
		};
		initials.SetResourceReference(TextBlock.ForegroundProperty, "SelectionForeground");
		Children.Add(circle);
		Children.Add(initials);
	}

	static string InitialsOf(string name) => string.Concat(name.Split([' ', '-', '_', '.'], StringSplitOptions.RemoveEmptyEntries)
		.Take(2).Select(word => System.Globalization.StringInfo.GetNextTextElement(word))).ToUpperInvariant();
}
