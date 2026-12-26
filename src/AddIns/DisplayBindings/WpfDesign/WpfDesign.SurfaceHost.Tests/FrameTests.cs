using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>A Frame, whose content property has no name, was missing in the designer.</summary>
public sealed class FrameTests
{
	[Fact]
	public async Task AFrame_IsShownWithItsSource_AndStays()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, """
			<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="240" Height="160">
			  <Frame x:Name="pages" Source="Pages/Home.xaml" NavigationUIVisibility="Hidden" />
			  <TextBlock x:Name="after" Text="after" />
			</Grid>
			"""), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		Assert.DoesNotContain(opened.Diagnostics, item => item.Severity == "Error");
		Assert.Equal(["pages", "after"], opened.Tree!.Children.Select(node => node.Name));
		Assert.Equal("Pages/Home.xaml", opened.Tree.Children[0].Properties.Single(row => row.Name == "Source").Value);

		// An edit writes the document again; the page that Source names was not loaded and is not needed.
		var renamed = await client.RenameAsync(opened.Version, opened.Tree.Children[0].Id, "content", timeout.Token);
		Assert.True(renamed.Accepted, renamed.Error);
		var text = (await client.FlushAsync(renamed.Version, timeout.Token)).Files.Single().Text;
		Assert.Contains("<Frame x:Name=\"content\" Source=\"Pages/Home.xaml\"", text, StringComparison.Ordinal);
		var again = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(renamed.Version + 1, text), timeout.Token);
		Assert.True(again.Accepted, again.Error);
		Assert.Equal("Frame", again.Tree!.Children[0].Type);
		Assert.Equal("Pages/Home.xaml", again.Tree.Children[0].Properties.Single(row => row.Name == "Source").Value);
	}
}
