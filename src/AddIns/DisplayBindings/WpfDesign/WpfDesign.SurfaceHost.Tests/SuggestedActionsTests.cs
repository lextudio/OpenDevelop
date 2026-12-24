using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>What the light bulb at the selected element changes: sample data and new bindings.</summary>
public sealed class SuggestedActionsTests
{
	const string Row = "ShowSampleData";

	static async Task<(string Before, string Shown, string Hidden, DesignerElementNode ShownNode, DesignerElementNode Node)> Toggle(string xaml)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, xaml), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var node = opened.Tree!.Children[0];
		Assert.Equal("False", node.Properties.Single(row => row.Name == Row).Value);
		// An edit that is not saved yet must survive.
		var edited = await client.SetPropertyAsync(1, node.Id, "ToolTip", "Edited", timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		var before = Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text;

		var shown = await client.SetPropertyAsync(1, node.Id, Row, "True", timeout.Token);
		Assert.True(shown.Accepted, shown.Error);
		var shownText = Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text;
		var hidden = await client.SetPropertyAsync(1, node.Id, Row, "False", timeout.Token);
		Assert.True(hidden.Accepted, hidden.Error);
		var hiddenText = Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text;
		return (before, shownText, hiddenText, shown.Tree!.Children[0], node);
	}

	[Fact]
	public async Task SampleData_IsShownAndRemoved()
	{
		var result = await Toggle("""
			<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
			            xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" mc:Ignorable="d" Width="200" Height="300">
			  <ListBox />
			</StackPanel>
			""");
		Assert.Equal(result.Before.Replace("<ListBox ", "<ListBox d:ItemsSource=\"{d:SampleData}\" "), Normalize(result.Shown));
		Assert.Equal(result.Before, result.Hidden);
		Assert.Equal("True", result.ShownNode.Properties.Single(row => row.Name == Row).Value);
		Assert.True(result.ShownNode.Height > result.Node.Height + 40, $"{result.Node.Height} -> {result.ShownNode.Height}");

		static string Normalize(string text)
		{
			const string attribute = " d:ItemsSource=\"{d:SampleData}\"";
			Assert.Contains(attribute, text, StringComparison.Ordinal);
			return text.Replace(attribute, "").Replace("<ListBox ", "<ListBox" + attribute + " ");
		}
	}

	[Fact]
	public async Task SampleData_DeclaresTheIgnoredNamespace()
	{
		var result = await Toggle("""
			<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="200" Height="300">
			  <DataGrid />
			</StackPanel>
			""");
		Assert.Contains("xmlns:d=\"http://schemas.microsoft.com/expression/blend/2008\"", result.Shown, StringComparison.Ordinal);
		Assert.Contains("xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\"", result.Shown, StringComparison.Ordinal);
		Assert.Contains("mc:Ignorable=\"d\"", result.Shown, StringComparison.Ordinal);
		Assert.Contains("d:ItemsSource=\"{d:SampleData}\"", result.Shown, StringComparison.Ordinal);
		Assert.Contains("ToolTip=\"Edited\"", result.Shown, StringComparison.Ordinal);
		Assert.Equal("True", result.ShownNode.Properties.Single(row => row.Name == Row).Value);
	}

	[Theory]
	[InlineData("<ListBox><ListBoxItem Content='Own'/></ListBox>")]
	[InlineData("<ListBox d:ItemsSource='{x:Null}'/>")]
	[InlineData("<TreeView/>")]
	[InlineData("<Button/>")]
	public async Task SampleData_IsNotOffered(string element)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, """
			<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
			            xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
			            xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" mc:Ignorable="d">
			""" + element + "</StackPanel>"), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		Assert.DoesNotContain(opened.Tree!.Children[0].Properties, row => row.Name == Row);
		Assert.False((await client.SetPropertyAsync(1, opened.Tree.Children[0].Id, Row, "True", timeout.Token)).Accepted);
	}

	[Theory]
	[InlineData("{Binding Customer.Name}", "Customer.Name", "{Binding Customer.Name}")]
	[InlineData("{Binding Path=Name}", "Name", "{Binding Name}")]
	[InlineData("{Binding}", "", "{Binding}")]
	public async Task TypedBinding_BecomesABinding(string typed, string path, string written)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, """
			<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><TextBlock Text="Old" /></StackPanel>
			"""), timeout.Token);
		var id = opened.Tree!.Children[0].Id;
		foreach (var property in new[] { "Text", "Width" })
		{
			var bound = await client.SetPropertyAsync(1, id, property, typed, timeout.Token);
			Assert.True(bound.Accepted, bound.Error);
			Assert.Equal(path, bound.Tree!.Children[0].Properties.Single(row => row.Name == property).Value);
			Assert.Contains(bound.Tree.Children[0].Bindings, binding => binding.Property == property);
		}
		var text = Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text;
		Assert.Contains("Text=\"" + written + "\"", text, StringComparison.Ordinal);
		Assert.Contains("Width=\"" + written + "\"", text, StringComparison.Ordinal);
	}
}
