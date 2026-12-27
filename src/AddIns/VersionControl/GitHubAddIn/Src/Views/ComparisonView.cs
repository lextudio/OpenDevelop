using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using ICSharpCode.Core.Presentation;

namespace ICSharpCode.GitHubAddIn.Views;

/// <summary>What the IDE can do without a sign-in and with one, side by side.</summary>
sealed class ComparisonView : StackPanel
{
	public ComparisonView()
	{
		Children.Add(new TextBlock { Text = Texts.Get("Compare.Intro"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
		var table = new Grid();
		table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 110 });
		table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 110 });
		AddRow(table, true, new TextBlock(), Heading("Compare.Without"), Heading("Compare.With"));
		foreach (var (key, without, with) in Rows)
			AddRow(table, false, new TextBlock { Text = Texts.Get(key), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }, Answer(without), Answer(with));
		var frame = new Border { BorderThickness = new Thickness(1, 1, 1, 0), Child = table };
		frame.SetResourceReference(Border.BorderBrushProperty, "Border");
		Children.Add(frame);
	}

	const string Yes = "Compare.Yes", No = "Compare.No", IfGitCan = "Compare.GitSignIn";

	/// <summary>Where the host gives the sign-in to Git, Git has no other one, and the site of the web version refuses everything at GitHub without it.</summary>
	static IEnumerable<(string Key, string Without, string With)> Rows => GitHubAccount.Current.SignInService.ServesGit
		? [("Compare.Projects", Yes, Yes), ("Compare.Public", GitHubAccount.Current.SignInService is DeviceSignIn ? Yes : No, Yes), ("Compare.List", No, Yes), ("Compare.Private", No, Yes), ("Compare.Push", No, Yes)]
		: [("Compare.Projects", Yes, Yes), ("Compare.Public", Yes, Yes), ("Compare.List", No, Yes), ("Compare.Private", IfGitCan, Yes), ("Compare.Push", IfGitCan, IfGitCan)];

	static void AddRow(Grid table, bool isHeader, params FrameworkElement[] cells)
	{
		int row = table.RowDefinitions.Count;
		table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		for (int column = 0; column < cells.Length; column++) {
			var cell = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(8, 5, 8, 5), Child = cells[column] };
			cell.SetResourceReference(Border.BorderBrushProperty, "Border");
			if (isHeader)
				cell.SetResourceReference(Border.BackgroundProperty, "ToolWindowBackground");
			Grid.SetRow(cell, row);
			Grid.SetColumn(cell, column);
			table.Children.Add(cell);
		}
	}

	static TextBlock Heading(string key) => new() { Text = Texts.Get(key), FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };

	static FrameworkElement Answer(string key)
	{
		string text = Texts.Get(key);
		FrameworkElement element;
		if (key == Yes) {
			element = new Image { Source = PresentationResourceService.GetBitmapSource("KnownMonikers.StatusOK"), Width = 16, Height = 16 };
		} else {
			var words = new TextBlock { Text = key == No ? "\u2013" : text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 120 };
			words.SetResourceReference(TextBlock.ForegroundProperty, "MutedForeground");
			element = words;
		}
		element.HorizontalAlignment = HorizontalAlignment.Center;
		element.VerticalAlignment = VerticalAlignment.Center;
		element.ToolTip = text;
		AutomationProperties.SetName(element, text);
		return element;
	}
}
