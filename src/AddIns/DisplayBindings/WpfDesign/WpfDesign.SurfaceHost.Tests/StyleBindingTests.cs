using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>Bindings in a style have an effect in the designer: these were dropped without a word.</summary>
public sealed class StyleBindingTests
{
	const string SetterBinding = "<Setter Property=\"Width\" Value=\"{Binding Height, RelativeSource={RelativeSource Self}}\" />";

	[Theory]
	[InlineData("setter", SetterBinding)]
	[InlineData("setter element", "<Setter Property=\"Width\"><Setter.Value><Binding Path=\"Height\" RelativeSource=\"{RelativeSource Self}\" /></Setter.Value></Setter>")]
	[InlineData("trigger", "<Style.Triggers><Trigger Property=\"IsEnabled\" Value=\"True\">" + SetterBinding + "</Trigger></Style.Triggers>")]
	[InlineData("data trigger", "<Style.Triggers><DataTrigger Binding=\"{Binding Tag, RelativeSource={RelativeSource Self}}\" Value=\"on\"><Setter Property=\"Width\" Value=\"37\" /></DataTrigger></Style.Triggers>")]
	[InlineData("multi data trigger", "<Style.Triggers><MultiDataTrigger><MultiDataTrigger.Conditions><Condition Binding=\"{Binding Tag, RelativeSource={RelativeSource Self}}\" Value=\"on\" /></MultiDataTrigger.Conditions><Setter Property=\"Width\" Value=\"37\" /></MultiDataTrigger></Style.Triggers>")]
	public async Task ABindingInAStyle_HasItsEffect(string name, string style)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, """
			<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="240" Height="160">
			  <StackPanel.Resources><Style x:Key="S" TargetType="Button">
			""" + style + """
			  </Style></StackPanel.Resources>
			  <Button Style="{StaticResource S}" Tag="on" Height="37" />
			</StackPanel>
			"""), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		Assert.True(Math.Abs(opened.Tree!.Children[0].Width - 37) < 0.5, name + ": the width is " + opened.Tree.Children[0].Width);
	}

	/// <summary>The template takes the style while the page is read; a setter without its value made the whole page fail.</summary>
	[Fact]
	public async Task ATemplateThatUsesSuchAStyle_Opens()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, """
			<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="240" Height="160">
			  <StackPanel.Resources>
			    <Style x:Key="S" TargetType="TextBox"><Setter Property="AutomationProperties.Name" Value="{Binding Name}" /></Style>
			    <ControlTemplate x:Key="T" TargetType="Button"><TextBox Style="{StaticResource S}" /></ControlTemplate>
			  </StackPanel.Resources>
			  <Button Template="{StaticResource T}" />
			</StackPanel>
			"""), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
	}
}
