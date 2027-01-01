using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>An event handler in a style belongs to the program: the designer shows the element and keeps the text.</summary>
public sealed class StyleEventSetterTests
{
	static string Page(string setters, string targetType = "TargetType=\"Button\"") => """
		<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="240" Height="160">
		  <StackPanel.Resources><Style x:Key="S"
		""" + " " + targetType + ">" + setters + """
		  </Style></StackPanel.Resources>
		  <Button Style="{StaticResource S}" Height="20" />
		</StackPanel>
		""";

	const string Width = "<Setter Property=\"FrameworkElement.Width\" Value=\"37\" />";

	[Theory]
	[InlineData("short name", "<EventSetter Event=\"Click\" Handler=\"OnClick\" />" + Width)]
	[InlineData("handler first", Width + "<EventSetter Handler=\"OnClick\" Event=\"Click\" />")]
	[InlineData("name with its type", "<EventSetter Event=\"ButtonBase.Click\" Handler=\"OnClick\" />" + Width)]
	[InlineData("event of a base class", "<EventSetter Event=\"Loaded\" Handler=\"OnLoaded\" HandledEventsToo=\"True\" />" + Width)]
	[InlineData("attached event", "<EventSetter Event=\"Mouse.MouseEnter\" Handler=\"OnEnter\" />" + Width)]
	[InlineData("no target type", "<EventSetter Event=\"MouseDown\" Handler=\"OnDown\" />" + Width, "")]
	public async Task AnEventHandlerInAStyle_IsKeptAndTheElementIsShown(string name, string setters, string targetType = "TargetType=\"Button\"")
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, Page(setters, targetType)), timeout.Token);
		Assert.True(opened.Accepted, name + ": " + opened.Error);
		Assert.True(!opened.Diagnostics.Any(item => item.Severity == "Error"), name + ": " + string.Join("; ", opened.Diagnostics.Select(item => item.Message)));
		var button = Assert.Single(opened.Tree!.Children);
		Assert.True(Math.Abs(button.Width - 37) < 0.5, name + ": the width is " + button.Width);

		var changed = await client.SetPropertyAsync(1, button.Id, "Height", "30", timeout.Token);
		Assert.True(changed.Accepted, changed.Error);
		Assert.Contains(setters, Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text, StringComparison.Ordinal);
	}
}
