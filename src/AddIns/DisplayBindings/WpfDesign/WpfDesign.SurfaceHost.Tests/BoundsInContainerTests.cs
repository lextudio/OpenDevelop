using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>The bounds that the client sends are relative to the root, also for an element in a container that is not at the root's
/// corner.</summary>
public sealed class BoundsInContainerTests
{
	static string Xaml(string content) => $"""
		<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="600" Height="400">
		{content}
		</Grid>
		""";

	static DesignerElementNode Node(DesignerSessionState state, string name)
	{
		DesignerElementNode? Find(DesignerElementNode node) => node.Name == name ? node : node.Children.Select(Find).FirstOrDefault(found => found != null);
		return Find(state.Tree!) ?? throw new InvalidOperationException(name);
	}

	static DesignerBoundsEdit Moved(DesignerSessionState state, string name, double dx, double dy)
	{
		var node = Node(state, name);
		return new DesignerBoundsEdit { ElementId = node.Id, X = node.X + dx, Y = node.Y + dy, Width = node.Width, Height = node.Height };
	}

	static async Task<DesignerSessionState> Move(WpfSurfaceHostClient client, CancellationToken token, params DesignerBoundsEdit[] edits)
	{
		var state = edits.Length == 1
			? await client.SetBoundsAsync(1, edits[0].ElementId, edits[0].X, edits[0].Y, edits[0].Width, edits[0].Height, token)
			: await client.SetBoundsBatchAsync(1, edits, token);
		Assert.True(state.Accepted, state.Error);
		Assert.Empty(state.Diagnostics);
		return state;
	}

	static void At(DesignerSessionState state, string name, double x, double y)
	{
		var node = Node(state, name);
		Assert.True(Math.Abs(node.X - x) < 0.1 && Math.Abs(node.Y - y) < 0.1, $"{name} is at {node.X},{node.Y} and not at {x},{y}");
	}

	[Theory]
	[InlineData("""<Canvas Margin="50,40,0,0"><Button x:Name="a" Canvas.Left="10" Canvas.Top="10" Width="60" Height="20"/><Button x:Name="b" Canvas.Left="10" Canvas.Top="60" Width="60" Height="20"/></Canvas>""", "Canvas.Left=\"11\" Canvas.Top=\"10\"")]
	[InlineData("""<Grid Margin="50,40,0,0"><Button x:Name="a" Margin="10,10,0,0" Width="60" Height="20" HorizontalAlignment="Left" VerticalAlignment="Top"/><Button x:Name="b" Margin="10,60,0,0" Width="60" Height="20" HorizontalAlignment="Left" VerticalAlignment="Top"/></Grid>""", "Margin=\"11,10,0,0\"")]
	public async Task AMove_LandsWhereItWasDropped(string content, string written)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var state = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, Xaml(content)), timeout.Token);
		Assert.True(state.Accepted, state.Error);
		At(state, "a", 60, 50);

		state = await Move(client, timeout.Token, Moved(state, "a", 1, 0));
		At(state, "a", 61, 50);
		Assert.Contains(written, Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text, StringComparison.Ordinal);
		state = await Move(client, timeout.Token, Moved(state, "a", 1, 0));
		At(state, "a", 62, 50);
		for (var i = 1; i <= 2; i++)
		{
			state = await Move(client, timeout.Token, Moved(state, "a", 0, 5), Moved(state, "b", 0, 5));
			At(state, "a", 62, 50 + 5 * i);
			At(state, "b", 60, 100 + 5 * i);
		}
	}

	/// <summary>A size that is set stays, with the margins of one side: the window can be smaller when the program runs, and margins on both
	/// sides would leave no room. Without a size the element stays stretched.</summary>
	[Theory]
	[InlineData("Width=\"80\" Height=\"24\" Margin=\"5\" HorizontalAlignment=\"Left\"", 1, 0, 0, "Width=\"80\" Height=\"24\" Margin=\"6,188,0,0\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\"")]
	[InlineData("Width=\"80\" Height=\"24\" VerticalAlignment=\"Top\"", 0, 5, 0, "Width=\"80\" Height=\"24\" Margin=\"260,5,0,0\" VerticalAlignment=\"Top\" HorizontalAlignment=\"Left\"")]
	[InlineData("Width=\"80\" Height=\"24\"", 2, 2, 10, "Width=\"90\" Height=\"34\" Margin=\"262,190,0,0\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\"")]
	[InlineData("Margin=\"5\"", 1, 2, 0, "Margin=\"6,7,4,3\"")]
	public async Task AMoveInAGrid_KeepsTheSizeThatIsSet(string attributes, double dx, double dy, double wider, string written)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var state = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, Xaml($"<Button x:Name=\"a\" {attributes}/>")), timeout.Token);
		Assert.True(state.Accepted, state.Error);
		var (x, y) = (Node(state, "a").X, Node(state, "a").Y);

		var edit = Moved(state, "a", dx, dy);
		(edit.Width, edit.Height) = (edit.Width + wider, edit.Height + wider);
		state = await Move(client, timeout.Token, edit);

		At(state, "a", x + dx, y + dy);
		string[] Attributes(string text) => System.Text.RegularExpressions.Regex.Matches(text, "[A-Z]\\w+=\"[^\"]*\"").Select(match => match.Value).Order().ToArray();
		var text = Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text;
		Assert.Equal(Attributes(written), Attributes(text[text.IndexOf("<Button", StringComparison.Ordinal)..].Replace("x:Name=\"a\"", "")));
	}

	[Fact]
	public async Task AMove_FollowsTransformsAndMovedContainers()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var state = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, Xaml("""
			<Canvas x:Name="outer" Margin="50,40,0,0">
			  <Canvas x:Name="scaled" Canvas.Left="20" Canvas.Top="20" Width="100" Height="100"><Canvas.RenderTransform><ScaleTransform ScaleX="2" ScaleY="2"/></Canvas.RenderTransform>
			    <Button x:Name="inner" Canvas.Left="10" Canvas.Top="10" Width="30" Height="20"/>
			  </Canvas>
			  <Button x:Name="rotated" Canvas.Left="300" Canvas.Top="100" Width="60" Height="20" RenderTransformOrigin="0.5,0.5"><Button.RenderTransform><RotateTransform Angle="30"/></Button.RenderTransform></Button>
			</Canvas>
			""")), timeout.Token);
		Assert.True(state.Accepted, state.Error);
		async Task<string> Text() => Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text;

		At(state, "inner", 90, 80);
		state = await Move(client, timeout.Token, Moved(state, "inner", 10, 0));
		At(state, "inner", 100, 80);
		Assert.Contains("Canvas.Left=\"15\" Canvas.Top=\"10\" Width=\"30\" Height=\"20\"", await Text(), StringComparison.Ordinal);
		await Move(client, timeout.Token, Moved(state, "rotated", 1, 0));
		Assert.Contains("Canvas.Left=\"301\" Canvas.Top=\"100\"", await Text(), StringComparison.Ordinal);
		// The container and an element in it, in any order: the element moves once.
		state = await Move(client, timeout.Token, Moved(state, "inner", 6, 0), Moved(state, "scaled", 6, 0));
		At(state, "scaled", 76, 60);
		At(state, "inner", 106, 80);
	}

	[Theory]
	[InlineData("Vertical")]
	[InlineData("Horizontal")]
	public async Task InAStackPanel_OnlyAMoveAlongItChangesTheOrder(string orientation)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var state = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, Xaml($"""
			<StackPanel Margin="50,40,0,0" Orientation="{orientation}">
			  <Button x:Name="a" Width="60" Height="20"/>
			  <Button x:Name="hidden" Visibility="Collapsed"/>
			  <Button x:Name="b" Width="60" Height="20"/>
			  <Button x:Name="c" Width="60" Height="20"/>
			</StackPanel>
			""")), timeout.Token);
		Assert.True(state.Accepted, state.Error);
		var vertical = orientation == "Vertical";
		var before = Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text;
		static string Order(DesignerSessionState state) => string.Concat(state.Tree!.Children[0].Children.Where(child => child.Name != "hidden").Select(child => child.Name));

		foreach (var name in new[] { "a", "b", "c" })
			state = await Move(client, timeout.Token, Moved(state, name, vertical ? 1 : 0, vertical ? 0 : 1));
		state = await Move(client, timeout.Token, Moved(state, "a", vertical ? 1 : 0, vertical ? 0 : 1), Moved(state, "b", vertical ? 1 : 0, vertical ? 0 : 1));
		Assert.Equal(before, Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text);

		state = await Move(client, timeout.Token, Moved(state, "a", vertical ? 0 : 70, vertical ? 25 : 0));
		Assert.Equal("bac", Order(state));
		state = await Move(client, timeout.Token, Moved(state, "c", vertical ? 0 : -200, vertical ? -60 : 0));
		Assert.Equal("cba", Order(state));
	}
}
