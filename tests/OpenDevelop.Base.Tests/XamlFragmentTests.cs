using System.Windows;
using System.Windows.Controls;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility.Remoting;
using OpenDevelop.Extensibility.ToolWindows;
using Xunit;

namespace OpenDevelop.Base.Tests;

// XamlFragment (VS's): a data context value the IDE shows as parsed XAML.
public class XamlFragmentTests
{
	sealed class Card : NotifyPropertyChangedObject
	{
		XamlFragment body = new("<TextBlock xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Text=\"hi\"/>");

		public XamlFragment Body { get => body; set => SetProperty(ref body, value); }
	}

	[Fact]
	public void ObjectConstructor_TakesText_AndRefusesAnythingElse()
	{
		Assert.Equal("<TextBlock/>", new XamlFragment((object)"<TextBlock/>").Xaml);
		using var json = System.Text.Json.JsonDocument.Parse("\"<Border/>\"");
		Assert.Equal("<Border/>", new XamlFragment((object)json.RootElement).Xaml);
		Assert.Throws<System.ArgumentException>(() => new XamlFragment((object)42));
		Assert.Throws<System.ArgumentNullException>(() => new XamlFragment((object)null!));
	}

	[Fact]
	public void Mirror_SendsAFragmentAsXaml_NotAsAReference()
	{
		using var mirror = new DataContextMirror(new Card(), new ExtensionToolWindowTests.RecordingSink());
		var root = mirror.Describe(1, "").Root;
		Assert.Equal(RemoteValue.XamlKind, root.Properties["Body"].Kind);
		Assert.Contains("Text=\"hi\"", (string)root.Properties["Body"].Value!);
		Assert.DoesNotContain("Body", root.References);
	}

	[Xunit.UIFactAttribute]
	public void Template_ShowsTheFragmentsElements_OrItsParseError()
	{
		var resources = new ResourceDictionary();
		ExtensionToolWindowPad.AddXamlFragmentTemplate(resources);
		ExtensionToolWindowPad.AddXamlFragmentTemplate(resources); // once is enough
		Assert.Single(resources.Keys);
		var parsed = ExtensionToolWindowPad.XamlFragmentConverter.Instance.Convert(new Card().Body, typeof(object), null!, System.Globalization.CultureInfo.InvariantCulture);
		Assert.Equal("hi", Assert.IsType<TextBlock>(parsed).Text);
		var broken = ExtensionToolWindowPad.XamlFragmentConverter.Instance.Convert(new XamlFragment("<Nope"), typeof(object), null!, System.Globalization.CultureInfo.InvariantCulture);
		Assert.IsType<TextBlock>(broken);
	}
}
