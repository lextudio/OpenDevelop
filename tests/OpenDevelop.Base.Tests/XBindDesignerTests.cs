using System.IO;
using ICSharpCode.WpfDesign.AddIn;
using ICSharpCode.WpfDesign.XamlDom;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// <c>{x:Bind ...}</c> is understood only by LibreWPF's XAML source generator (compiled bindings), like <c>{cs: ...}</c> expressions: the
/// designer keeps its text when the project has it on, and reports it as the unknown markup extension it is for BAML.
/// </summary>
public sealed class XBindDesignerTests
{
	const string Document = "<TextBlock xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" "
		+ "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" Text=\"{x:Bind Title, Mode=OneWay}\" />";

	static Func<string, string> Properties(params (string Name, string Value)[] values)
		=> name => values.Where(v => v.Name == name).Select(v => v.Value).FirstOrDefault();

	static XamlDocument Parse(string xaml, bool xBind)
	{
		var settings = new XamlParserSettings();
		settings.TypeFinder.XBind = xBind;
		return XamlParser.Parse(new StringReader(xaml), settings);
	}

	[Fact]
	public void XBind_FollowsTheXsgSwitch_AndTheCompiledBindingsSwitch()
	{
		Assert.False(XsgProjectFeatures.XBind(Properties()));
		Assert.False(XsgProjectFeatures.XBind(Properties(("LibreWpfCompiledBindings", "true"))));
		Assert.True(XsgProjectFeatures.XBind(Properties(("UseLibreWpfXamlSourceGenerator", "true"))));
		Assert.False(XsgProjectFeatures.XBind(Properties(("UseLibreWpfXamlSourceGenerator", "true"), ("LibreWpfCompiledBindings", "false"))));
		Assert.False(XsgProjectFeatures.XBind(null));
		Assert.False(XsgProjectFeatures.XBind(_ => throw new InvalidOperationException("evaluation failed")));
	}

	[Theory]
	[InlineData("{x:Bind Title}", true)]
	[InlineData("{x:Bind}", true)]
	[InlineData("  {k:Bind Path.Name, Mode=TwoWay}", true)]
	[InlineData("{x:Binding Title}", false)]
	[InlineData("{Binding Title}", false)]
	[InlineData("{local:Bind Title}", true)] // the prefix is the caller's to check
	[InlineData("x:Bind Title", false)]
	[InlineData("", false)]
	[InlineData(null, false)]
	public void IsXBind_IsTheExtensionNameAfterAPrefix(string value, bool expected)
		=> Assert.Equal(expected, XamlExpressionSyntax.IsXBind(value));

	[UIFact]
	public void WithXBindOn_TheTextIsKeptAsWritten_AndIsNotAValueTheDesignInstanceTakes()
	{
		var document = Parse(Document, xBind: true);

		var property = document.RootElement.FindOrCreateProperty("Text");
		var text = Assert.IsType<XamlTextValue>(property.PropertyValue);
		Assert.Equal("{x:Bind Title, Mode=OneWay}", text.Text);
		Assert.True(text.IsExpression);
	}

	[UIFact]
	public void WithXBindOff_ItIsAnUnknownMarkupExtension_AsItIsForBaml()
	{
		Assert.ThrowsAny<Exception>(() => Parse(Document, xBind: false));
	}

	[UIFact]
	public void AnXBindPrefixThatIsNotTheXamlNamespace_IsNotAnXBind()
	{
		var other = Document.Replace("xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"", "xmlns:x=\"clr-namespace:System;assembly=System.Runtime\"");
		Assert.ThrowsAny<Exception>(() => Parse(other, xBind: true));
	}
}
