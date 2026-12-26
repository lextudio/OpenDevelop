using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>A drop or paste lands under the pointer, also in a container that is drawn scaled or rotated. The point goes over the wire as
/// the distance from the container's corner in units of the page, as WpfSurfaceDesignerControl sends it.</summary>
public sealed class ScaledContainerTests
{
	const string Page = """
		<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="600" Height="500">
		  <Canvas x:Name="panel" Canvas.Left="50" Canvas.Top="40" Width="200" Height="150">
		    <Canvas.RenderTransform>TRANSFORM</Canvas.RenderTransform>
		  </Canvas>
		  <Grid x:Name="cells" Canvas.Left="300" Canvas.Top="300" Width="100" Height="50">
		    <Grid.LayoutTransform><ScaleTransform ScaleX="2" ScaleY="2" /></Grid.LayoutTransform>
		    <Grid.ColumnDefinitions><ColumnDefinition Width="50" /><ColumnDefinition Width="50" /></Grid.ColumnDefinitions>
		  </Grid>
		  <Button x:Name="source" Width="20" Height="10" />
		</Canvas>
		""";

	[Theory]
	[InlineData("<ScaleTransform ScaleX=\"2\" ScaleY=\"2\" />", 200, 150)]
	[InlineData("<RotateTransform Angle=\"90\" />", 10, 100)]
	[InlineData("<ScaleTransform ScaleX=\"0\" ScaleY=\"0\" />", double.NaN, double.NaN)]
	public async Task ADropAndAPaste_LandAtThePointer(string transform, double x, double y)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, Page.Replace("TRANSFORM", transform)), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var panel = Node(opened, "panel");
		var copied = await client.CopyElementsAsync(1, [Node(opened, "source").Id], timeout.Token);
		var visible = !double.IsNaN(x);
		if (!visible)
			(x, y) = (60, 60);

		var added = await client.AddElementAsync(1, panel.Id, new DesignerToolboxItemInfo { TypeName = "Button", XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml/presentation" },
			"dropped", x - panel.X, y - panel.Y, cancellationToken: timeout.Token);
		Assert.True(added.Accepted, added.Error);
		var pasted = await client.PasteElementsAtAsync(1, panel.Id, copied.Snippets.ToArray(), x - panel.X, y - panel.Y, timeout.Token);
		Assert.True(pasted.Accepted, pasted.Error);
		if (!visible)
			return;
		foreach (var node in Node(pasted, "panel").Children)
		{
			Assert.Equal(x, node.X, 2);
			Assert.Equal(y, node.Y, 2);
		}
		Assert.Equal(2, Node(pasted, "panel").Children.Count);
	}

	[Fact]
	public async Task APasteIntoAScaledGrid_TakesTheColumnUnderThePointer()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, Page.Replace("TRANSFORM", "<ScaleTransform />")), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var copied = await client.CopyElementsAsync(1, [Node(opened, "source").Id], timeout.Token);
		var grid = Node(opened, "cells").Id;

		// The columns are drawn 100 wide each: 80 is still in the first, 150 in the second.
		Assert.True((await client.PasteElementsIntoCellAsync(1, grid, copied.Snippets.ToArray(), 80, 20, timeout.Token)).Accepted);
		Assert.DoesNotContain("Grid.Column=\"1\"", (await client.FlushAsync(1, timeout.Token)).Files.Single().Text, StringComparison.Ordinal);
		Assert.True((await client.PasteElementsIntoCellAsync(1, grid, copied.Snippets.ToArray(), 150, 20, timeout.Token)).Accepted);
		Assert.Contains("Grid.Column=\"1\"", (await client.FlushAsync(1, timeout.Token)).Files.Single().Text, StringComparison.Ordinal);
	}

	static DesignerElementNode Node(DesignerSessionState state, string name) => All(state.Tree!).Single(node => node.Name == name);

	static System.Collections.Generic.IEnumerable<DesignerElementNode> All(DesignerElementNode node) => node.Children.SelectMany(All).Prepend(node);
}
