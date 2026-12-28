using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A menu gives its separators the style of MenuItem.SeparatorStyleKey, not the one for all separators.</summary>
public sealed class MenuSeparatorTests
{
	[Fact]
	public void The_dark_theme_colors_the_separators_of_menus()
		=> WpfTestChild.Run("-method", "*MenuSeparatorChildTests.The_dark_theme_colors_the_separators_of_menus");
}

public sealed class MenuSeparatorChildTests
{
	[UIFact]
	public void The_dark_theme_colors_the_separators_of_menus()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by MenuSeparatorTests in a fresh process.");
		using var stream = File.OpenRead(Path.Combine(ProductCopyrightTests.RepositoryRoot(), "src", "Main", "SharpDevelop", "Themes", "Theme.Dark.xaml"));
		var theme = (ResourceDictionary)XamlReader.Load(stream);
		var separator = new Separator();
		var menu = new Menu { Items = { separator } };
		menu.Resources.MergedDictionaries.Add(theme);
		menu.Measure(new Size(200, 200));
		menu.Arrange(new Rect(0, 0, 200, 200));

		Assert.Same(theme[MenuItem.SeparatorStyleKey], separator.Style);
		Assert.Equal(((SolidColorBrush)theme["Border"]).Color, Assert.IsType<SolidColorBrush>(separator.Background).Color);
	}
}
