using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>What is typed in the Properties pad for a text is the text, also when it is in braces and looks like a markup extension.
/// Written without the {} escape, a resource or class that does not exist would keep the page from opening.</summary>
public sealed class BracedTextTests
{
	const string Page = """
		<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:local="clr-namespace:MyApp">
		  <TextBlock x:Name="text" />
		  <Button x:Name="button" />
		</StackPanel>
		""";

	[Theory]
	[InlineData("text", "Text", "{StaticResource x}", false)]
	[InlineData("text", "Text", "{local:My}", false)]
	[InlineData("text", "Text", "{local:My}", true)]
	[InlineData("text", "Text", "{StaticResource x}", true)]
	[InlineData("button", "Content", "{StaticResource x}", false)]
	[InlineData("button", "Content", "{local:My}", false)]
	[InlineData("button", "Tag", "{local:My}", false)]
	[InlineData("button", "ToolTip", "{StaticResource x}", false)]
	public async Task ATextInBraces_IsWrittenAsText(string element, string property, string value, bool csharpExpressions)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var snapshot = WpfSurfaceHostRpcTests.Snapshot(1, Page);
		snapshot.CSharpExpressions = csharpExpressions;
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);

		var edited = await client.SetPropertyAsync(1, opened.Tree!.Children.Single(node => node.Name == element).Id, property, value, timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		Assert.Contains($"{property}=\"{{}}{value}\"", (await client.FlushAsync(1, timeout.Token)).Files.Single().Text, StringComparison.Ordinal);
		Assert.Equal(value, edited.Tree!.Children.Single(node => node.Name == element).Properties.Single(item => item.Name == property).Value);
	}
}
