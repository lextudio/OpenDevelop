using System;
using System.Linq;
using System.Xml.Linq;

using ICSharpCode.WpfDesign.AddIn;

using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class ResourceReferenceSourceTests
{
	static string Page(string button) => $"""
		<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
		  <Window.Resources>
		    <ResourceDictionary>
		      <SolidColorBrush x:Key="Accent" Color="Red" />
		    </ResourceDictionary>
		  </Window.Resources>
		  <StackPanel>
		    <StackPanel.Resources><SolidColorBrush x:Key="Near" Color="Blue" /></StackPanel.Resources>
		    {button}
		  </StackPanel>
		</Window>
		""";

	static XElement ButtonOf(string text) => XDocument.Parse(text, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo).Descendants().Single(element => element.Name.LocalName == "Button");

	[Theory]
	[InlineData("<Button Background=\"{StaticResource Accent}\" />")]
	[InlineData("<Button Background=\"{DynamicResource ResourceKey=Accent}\" />")]
	[InlineData("<Button><Button.Background><StaticResource ResourceKey=\"Accent\"/></Button.Background></Button>")]
	[InlineData("<Button Content=\"Accent\">\n<Control.Background>\n<!-- Accent -->\n<DynamicResource\n ResourceKey = 'Accent' />\n</Control.Background></Button>")]
	public void FindsTheKeyThatThePropertyRefersTo(string button)
	{
		var text = Page(button);
		var found = ResourceReferenceSource.Find(text, ButtonOf(text), "Background");
		Assert.NotNull(found);
		Assert.Equal("Accent", found!.Value.Key);
		// The place is the key in the reference itself, not the same word before it.
		Assert.Equal(text.LastIndexOf("Accent", StringComparison.Ordinal), found.Value.Offset);
	}

	[Theory]
	[InlineData("<Button Background=\"Red\" />")]
	[InlineData("<Button Background=\"{Binding A, Converter={StaticResource Accent}}\" />")]
	[InlineData("<Button Foreground=\"{StaticResource Accent}\" />")]
	[InlineData("<Button><Button.Background><SolidColorBrush Color=\"{StaticResource Accent}\"/></Button.Background></Button>")]
	[InlineData("<Button><Button.Background><StaticResource ResourceKey=\"{x:Static SystemColors.WindowBrushKey}\"/></Button.Background></Button>")]
	[InlineData("<Button><StackPanel><StackPanel.Background><StaticResource ResourceKey=\"Accent\"/></StackPanel.Background></StackPanel></Button>")]
	public void OtherValuesAreNoReference(string button)
	{
		var text = Page(button);
		Assert.Null(ResourceReferenceSource.Find(text, ButtonOf(text), "Background"));
	}

	[Theory]
	[InlineData("Accent", 4)]
	[InlineData("Near", 8)]
	[InlineData("Missing", 0)]
	public void FindsTheDefinitionInThePage(string key, int line)
		=> Assert.Equal(line, ResourceReferenceSource.FindDefinition(ButtonOf(Page("<Button />")), key)?.Line ?? 0);
}
