using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>What the host writes for a pasted group and for a text in braces.</summary>
public sealed class PastedNamesTests
{
	static string Xaml(string content) => $"""
		<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="300" Height="300">
		{content}
		</StackPanel>
		""";

	static string Id(DesignerSessionState state, string name)
	{
		string? Find(DesignerElementNode node) => node.Name == name ? node.Id : node.Children.Select(Find).FirstOrDefault(id => id != null);
		return Find(state.Tree!) ?? throw new InvalidOperationException(name);
	}

	[Fact]
	public async Task APastedGroup_RefersToItsOwnElements()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, Xaml("""
			  <CheckBox x:Name="other"/>
			  <Slider x:Name="slider1" Value="3"/>
			  <Grid x:Name="group">
			    <Grid.Triggers>
			      <EventTrigger RoutedEvent="Button.Click" SourceName="ok">
			        <BeginStoryboard><Storyboard><DoubleAnimation Storyboard.TargetName="turn" Storyboard.TargetProperty="Angle" To="90"/></Storyboard></BeginStoryboard>
			      </EventTrigger>
			    </Grid.Triggers>
			    <Button x:Name="ok" IsEnabled="{Binding IsChecked, ElementName=other}">
			      <Button.RenderTransform><RotateTransform x:Name="turn"/></Button.RenderTransform>
			      <Button.Template><ControlTemplate TargetType="Button"><Border x:Name="ok" Width="{Binding ActualWidth, ElementName=group}" Tag="{Binding Name, ElementName=ok}"/></ControlTemplate></Button.Template>
			    </Button>
			    <Label x:Name="label" Target="{x:Reference ok}"/>
			  </Grid>
			  <TextBlock x:Name="text" Text="{Binding ElementName=slider1, Path=Value}"/>
			  <TextBlock x:Name="long"><TextBlock.Text><Binding ElementName="slider1" Path="Value"/></TextBlock.Text></TextBlock>
			""")), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		async Task<string> Text() => Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text;
		var before = await Text();
		static int Count(string text, string part) => text.Split(part).Length - 1;

		// The text comes before its slider; both are of one paste.
		var copied = await client.CopyElementsAsync(1, new[] { "text", "long", "slider1", "group" }.Select(name => Id(opened, name)).ToArray(), timeout.Token);
		var pasted = await client.PasteElementsAsync(1, "", copied.Snippets.ToArray(), timeout.Token);
		Assert.True(pasted.Accepted, pasted.Error);
		var text = await Text();
		foreach (var part in new[] { "x:Name=\"slider2\"", "ElementName=\"slider2\"", "SourceName=\"ok1\"", "x:Name=\"turn1\"", "TargetName=\"turn1\"", "ElementName=group1" })
			Assert.True(Count(text, part) == 1, part + " in " + text);
		Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(text, @"\{Binding [^}]*ElementName=slider2").Count);
		Assert.Matches(@"\{x:Reference (Name=)?ok1\}", text);
		// Not copied, and the names in a template.
		Assert.Equal(2, Count(text, "ElementName=other"));
		Assert.Equal(2, Count(text, "<Border x:Name=\"ok\""));
		Assert.Equal(2, Count(text, "ElementName=ok}"));
		// The original is as before.
		Assert.Equal(Count(before, "slider1"), Count(text, "slider1"));

		// The Outline's copy of one element: its slider was not copied.
		Assert.True((await client.CloneIntoAsync(1, Id(pasted, "text"), "", null, timeout.Token)).Accepted);
		Assert.Equal(Count(before, "slider1") + 1, Count(await Text(), "slider1"));
	}

	[Theory]
	[InlineData("{hello}", "{}{hello}")]
	[InlineData("{0} items", "{}{0} items")]
	[InlineData("{0}", "{}{0}")]
	[InlineData("{Binding Name}", "{Binding Name}", "{Binding Path=Name}")]
	public async Task ATextInBraces_IsWrittenWithTheEscape(string typed, params string[] written)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, Xaml("""  <Button x:Name="button"/><TextBlock x:Name="text"/>""")), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		Assert.True((await client.SetPropertyAsync(1, Id(opened, "button"), "Content", typed, timeout.Token)).Accepted);
		Assert.True((await client.SetPropertyAsync(1, Id(opened, "text"), "Text", typed, timeout.Token)).Accepted);
		var text = Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text;
		Assert.True(written.Any(value => text.Contains($"Content=\"{value}\"", StringComparison.Ordinal)), text);
		Assert.True(written.Any(value => text.Contains($"Text=\"{value}\"", StringComparison.Ordinal)), text);
		var reopened = await client.UpdateAsync(WpfSurfaceHostRpcTests.Snapshot(2, text), timeout.Token);
		Assert.True(reopened.Accepted, reopened.Error);
	}
}
