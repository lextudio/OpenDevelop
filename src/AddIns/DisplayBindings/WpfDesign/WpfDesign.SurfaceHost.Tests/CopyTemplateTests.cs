using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

public sealed class CopyTemplateTests
{
	static string Page(string content, string resources = "") => """
		<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="240" Height="160">
		""" + (resources == "" ? "" : "<StackPanel.Resources>" + resources + "</StackPanel.Resources>") + content + "</StackPanel>";

	static async Task<string> CopiedAsync(WpfSurfaceHostClient client, string xaml, CancellationToken token)
	{
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, xaml), token);
		Assert.True(opened.Accepted, opened.Error);
		var copied = await client.CopyTemplateAsync(1, opened.Tree!.Children[0].Id, token);
		Assert.True(copied.Accepted, copied.Error);
		return Assert.Single((await client.FlushAsync(1, token)).Files).Text;
	}

	[Theory]
	[InlineData("Button", "<Button Content=\"A\" />")]
	[InlineData("CheckBox", "<CheckBox Content=\"A\" />")]
	[InlineData("TextBox", "<TextBox Text=\"A\" />")]
	[InlineData("ComboBox", "<ComboBox />")]
	[InlineData("ListBox", "<ListBox />")]
	[InlineData("ProgressBar", "<ProgressBar Height=\"10\" Value=\"5\" />")]
	[InlineData("Slider", "<Slider />")]
	[InlineData("Slider", "<Slider Orientation=\"Vertical\" />")]
	[InlineData("ComboBox", "<ComboBox IsEditable=\"True\" />")]
	[InlineData("ScrollBar", "<ScrollBar />")]
	[InlineData("TabControl", "<TabControl />")]
	[InlineData("Expander", "<Expander Header=\"A\" />")]
	[InlineData("GroupBox", "<GroupBox Header=\"A\" />")]
	[InlineData("DataGrid", "<DataGrid />")]
	[InlineData("DatePicker", "<DatePicker />")]
	[InlineData("Calendar", "<Calendar />")]
	[InlineData("TreeView", "<TreeView />")]
	[InlineData("PasswordBox", "<PasswordBox />")]
	[InlineData("Menu", "<Menu />")]
	public async Task TheThemesTemplate_IsCopiedAndOpensAgain(string type, string control)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		string text;
		using (var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token))
			text = await CopiedAsync(client, Page(control), timeout.Token);
		TestContext.Current.TestOutputHelper?.WriteLine(text);
		Assert.Contains("Template=\"{StaticResource " + type + "Template1}\"", text, StringComparison.Ordinal);
		System.Xml.Linq.XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
		var page = System.Xml.Linq.XDocument.Parse(text);
		var copy = Assert.Single(page.Descendants(), element => (string?)element.Attribute(x + "Key") == type + "Template1");
		// Everything that a trigger sets has its name in the copy, and every resource it reads came along.
		foreach (var template in page.Descendants().Where(element => element.Name.LocalName == "ControlTemplate"))
			foreach (var target in template.Descendants().Attributes("TargetName").Where(target => target.Parent!.Ancestors().First(element => element.Name.LocalName == "ControlTemplate") == template))
				Assert.Contains(template.Descendants(), element => (string?)element.Attribute(x + "Name") == target.Value || (string?)element.Attribute("Name") == target.Value);
		var keys = page.Descendants().Attributes(x + "Key").Select(key => key.Value).ToHashSet();
		foreach (System.Text.RegularExpressions.Match reference in System.Text.RegularExpressions.Regex.Matches(text, @"\{StaticResource ([^{}\s]+)\}"))
			Assert.Contains(reference.Groups[1].Value, keys);
		Assert.All(keys, key => Assert.All(key, character => Assert.True(character < 128, key)));

		using var again = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var reopened = await again.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, text), timeout.Token);
		Assert.True(reopened.Accepted, reopened.Error + "\n" + text);
	}

	[Fact]
	public async Task ATemplateOfTheDocument_IsCopiedAsItIsWritten()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var text = await CopiedAsync(client, Page("<Button Template=\"{StaticResource Mine}\" />",
			"<SolidColorBrush x:Key=\"Accent\" Color=\"Red\" /><ControlTemplate x:Key=\"Mine\" TargetType=\"Button\"><Border Background=\"{StaticResource Accent}\"><!-- kept --><ContentPresenter /></Border></ControlTemplate>"), timeout.Token);
		Assert.Contains("Template=\"{StaticResource ButtonTemplate1}\"", text, StringComparison.Ordinal);
		var copy = text.Substring(text.IndexOf("ButtonTemplate1", StringComparison.Ordinal));
		Assert.Contains("Background=\"{StaticResource Accent}\"", copy, StringComparison.Ordinal);
		Assert.Contains("<!-- kept -->", copy, StringComparison.Ordinal);
		Assert.Contains("x:Key=\"Mine\"", text, StringComparison.Ordinal);
	}

	[Fact]
	public async Task ATemplateThatAStyleOfTheDocumentSets_IsCopied()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var text = await CopiedAsync(client, Page("<Button />", "<Style TargetType=\"Button\"><Setter Property=\"Template\"><Setter.Value><ControlTemplate TargetType=\"Button\"><Border x:Name=\"mine\" /></ControlTemplate></Setter.Value></Setter></Style>"), timeout.Token);
		Assert.Contains("mine", text.Substring(text.IndexOf("ButtonTemplate1", StringComparison.Ordinal)), StringComparison.Ordinal);
	}

	/// <summary>The theme has a template of its own for the other direction; the copy is the one the control shows.</summary>
	[Theory]
	[InlineData("Horizontal", "Height=\"{TemplateBinding MinHeight}\"")]
	[InlineData("Vertical", "Width=\"{TemplateBinding MinWidth}\"")]
	public async Task TheTemplateForThePresentState_IsCopied(string orientation, string expected)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var text = await CopiedAsync(client, Page("<Slider Orientation=\"" + orientation + "\" />"), timeout.Token);
		Assert.Contains(expected, text, StringComparison.Ordinal);
	}

	[Fact]
	public async Task ATemplateInPlaceAndAnElementWithoutOne_AreRefused()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, Page(
			"<Button><Button.Template><ControlTemplate TargetType=\"Button\"><Border /></ControlTemplate></Button.Template></Button><TextBlock Text=\"T\" />")), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		foreach (var element in opened.Tree!.Children.Append(opened.Tree))
			Assert.False((await client.CopyTemplateAsync(1, element.Id, timeout.Token)).Accepted, element.Type);
	}
}
