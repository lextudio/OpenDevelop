using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

public sealed class ConvertToResourceTests
{
	const string Xaml = """
		<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Background="Beige" Width="240" Height="160">
		  <Button x:Name="plain" Content="Save it" Background="#FF102030" FontSize="1in" Margin="4,5" FontWeight="Bold" HorizontalAlignment="Left" Width="Auto" />
		  <Button x:Name="gradient" Content="{Binding Title}">
		    <Button.Background>
		      <LinearGradientBrush EndPoint="1,0"><GradientStop Color="Red" Offset="0" /><GradientStop Color="Blue" Offset="1" /></LinearGradientBrush>
		    </Button.Background>
		    <Button.Foreground><SolidColorBrush x:Name="named" Color="Red" /></Button.Foreground>
		  </Button>
		</StackPanel>
		""";

	[Fact]
	public async Task AValue_BecomesAResourceThatThePropertyReads()
	{
		using var timeout = new CancellationTokenSource(System.TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, Xaml), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		string Text() => Assert.Single(client.FlushAsync(1, timeout.Token).GetAwaiter().GetResult().Files).Text;
		var (plain, gradient) = (opened.Tree!.Children[0].Id, opened.Tree.Children[1].Id);
		var root = opened.Tree.Id;

		DesignerSessionState state = opened;
		foreach (var (element, property, key, resource) in new[] {
			(plain, "Background", "Dark", "<SolidColorBrush x:Key=\"Dark\" Color=\"#FF102030\" />"),
			(plain, "Content", "SaveText", "<x:String x:Key=\"SaveText\">Save it</x:String>"),
			(plain, "FontSize", "Big", "<x:Double x:Key=\"Big\">96</x:Double>"),
			(plain, "Margin", "Gap", "<Thickness x:Key=\"Gap\">4,5</Thickness>"),
			(plain, "FontWeight", "Heavy", "<FontWeight x:Key=\"Heavy\">Bold</FontWeight>"),
			(plain, "HorizontalAlignment", "Side", "<HorizontalAlignment x:Key=\"Side\">Left</HorizontalAlignment>"),
			(gradient, "Background", "Fade", "<LinearGradientBrush x:Key=\"Fade\" EndPoint=\"1,0\">"),
		}) {
			state = await client.ConvertToResourceAsync(1, element, property, key, timeout.Token);
			Assert.True(state.Accepted, property + ": " + state.Error);
			var text = Text();
			Assert.True(text.Replace(" ", "").Contains(resource.Replace(" ", ""), System.StringComparison.Ordinal), resource + " is not in\n" + text);
			Assert.Contains(property + "=\"{StaticResource " + key + "}\"", text, System.StringComparison.Ordinal);
		}
		// The attributes of the root are read before its resources, so only a dynamic reference finds them.
		state = await client.ConvertToResourceAsync(1, root, "Background", "Page", timeout.Token);
		Assert.True(state.Accepted, state.Error);
		var result = Text();
		Assert.Contains("Background=\"{DynamicResource Page}\"", result, System.StringComparison.Ordinal);
		Assert.Contains("<GradientStop", result, System.StringComparison.Ordinal);
		Assert.DoesNotContain("Button.Background", result, System.StringComparison.Ordinal);

		// What was written opens again, and the values are what they were.
		using var again = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var reopened = await again.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, result), timeout.Token);
		Assert.True(reopened.Accepted, reopened.Error);
		var size = Assert.Single(reopened.Tree!.Children[0].Properties, property => property.Name == "FontSize");
		Assert.Equal("{StaticResource Big}", size.Value);
	}

	[Fact]
	public async Task NewStylesAndTemplatesForOneType_HaveNamesOfTheirOwn()
	{
		using var timeout = new CancellationTokenSource(System.TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, Xaml), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		foreach (var button in opened.Tree!.Children.Take(2)) {
			var created = await client.CreateEmptyStyleAsync(1, button.Id, timeout.Token);
			Assert.True(created.Accepted, created.Error);
			created = await client.CreateEmptyTemplateAsync(1, button.Id, timeout.Token);
			Assert.True(created.Accepted, created.Error);
		}
		var text = Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text;
		Assert.True(text.Contains("x:Key=\"ButtonStyle1\"") && text.Contains("x:Key=\"ButtonStyle2\"")
			&& text.Contains("x:Key=\"ButtonTemplate1\"") && text.Contains("x:Key=\"ButtonTemplate2\""), text);
	}

	[Fact]
	public async Task WhatWouldLoseSomething_IsRefusedAndChangesNothing()
	{
		using var timeout = new CancellationTokenSource(System.TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, Xaml), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var (plain, gradient) = (opened.Tree!.Children[0].Id, opened.Tree.Children[1].Id);
		var taken = await client.ConvertToResourceAsync(1, plain, "Background", "Dark", timeout.Token);
		Assert.True(taken.Accepted, taken.Error);
		var before = Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text;

		foreach (var (element, property, key) in new[] {
			(plain, "Foreground", "Unset"),          // the element sets no value
			(plain, "Background", "Twice"),          // already a reference
			(plain, "Width", "Auto"),                // only the property itself knows this word
			(plain, "Name", "Names"),
			(plain, "Margin", "Dark"),               // the name is taken
			(plain, "Margin", "a{b"), (plain, "Margin", " "),
			(gradient, "Content", "Title"),          // a binding
			(gradient, "Foreground", "Named"),       // the brush has a name that code can use
		})
			Assert.False((await client.ConvertToResourceAsync(1, element, property, key, timeout.Token)).Accepted, property + " as " + key);
		Assert.Equal(before, Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text);
	}
}
