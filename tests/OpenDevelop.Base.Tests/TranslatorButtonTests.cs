using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The icon buttons of the translator do not take WPF's own look, which is light in the dark theme too.</summary>
public sealed class TranslatorButtonTests
{
	[Fact]
	public void The_icon_buttons_have_a_look_of_their_own()
		=> WpfTestChild.Run("-method", "*TranslatorButtonChildTests.The_icon_buttons_have_a_look_of_their_own");
}

public sealed class TranslatorButtonChildTests
{
	[UIFact]
	public void The_icon_buttons_have_a_look_of_their_own()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by TranslatorButtonTests in a fresh process.");
		string sources = Path.Combine(ProductCopyrightTests.RepositoryRoot(), "src", "AddIns", "Misc", "Translations", "Project", "Src");
		foreach (string file in new[] { "TranslationsExtension.cs", "TranslationProjectView.cs" }) {
			string style = Regex.Match(File.ReadAllText(Path.Combine(sources, file)), "<Style x:Key=\"IconButton\".*?</Style>", RegexOptions.Singleline).Value;
			var resources = (ResourceDictionary)XamlReader.Parse(
				"<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">" + style + "</ResourceDictionary>");
			var button = new Button { Style = (Style)resources["IconButton"], Content = "x" };
			button.ApplyTemplate();
			var frame = (Border)button.Template.FindName("Frame", button);
			Assert.Equal((1.0, Brushes.Transparent.ToString()), (button.Opacity, frame.Background.ToString()));
			button.IsEnabled = false;
			Assert.Equal((0.55, Brushes.Transparent.ToString()), (button.Opacity, frame.Background.ToString()));
			Trigger hover = Assert.Single(button.Template.Triggers.OfType<Trigger>(), t => t.Property == UIElement.IsMouseOverProperty);
			var brush = Assert.IsType<DynamicResourceExtension>(Assert.IsType<Setter>(Assert.Single(hover.Setters)).Value);
			Assert.Equal("ToolBarHoverBackground", brush.ResourceKey); // as the toggles beside them and the main toolbar
		}
	}
}
