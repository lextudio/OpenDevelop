using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>Storyboards and triggers name elements. After one was renamed or deleted, the document did not open again.</summary>
public sealed class NameReferenceTests
{
	const string Page = """
		<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="240" Height="160">
		  <StackPanel.Resources>
		    <Storyboard x:Key="fade"><DoubleAnimation Storyboard.TargetName="ok" Storyboard.TargetProperty="Opacity" To="0.5" /></Storyboard>
		    <ControlTemplate x:Key="T" TargetType="Button"><Border x:Name="ok" /><ControlTemplate.Triggers><Trigger Property="IsEnabled" Value="False"><Setter TargetName="ok" Property="Opacity" Value="0.5" /></Trigger></ControlTemplate.Triggers></ControlTemplate>
		  </StackPanel.Resources>
		  <StackPanel.Triggers>
		    <EventTrigger RoutedEvent="Button.Click" SourceName="ok"><BeginStoryboard><Storyboard><DoubleAnimation Storyboard.TargetName="ok" Storyboard.TargetProperty="Width" To="50" /></Storyboard></BeginStoryboard></EventTrigger>
		    <EventTrigger RoutedEvent="Button.Click" SourceName="other" />
		    <EventTrigger RoutedEvent="Loaded"><BeginStoryboard Storyboard="{StaticResource fade}" /></EventTrigger>
		  </StackPanel.Triggers>
		  <Button x:Name="ok" Content="ok" />
		  <Button x:Name="other" Content="other" />
		</StackPanel>
		""";

	[Fact]
	public async Task ARenamedElement_IsNamedSoInStoryboardsAndTriggers()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, Page), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);

		var renamed = await client.RenameAsync(opened.Version, opened.Tree!.Children.Single(node => node.Name == "ok").Id, "accept", timeout.Token);
		Assert.True(renamed.Accepted, renamed.Error);
		var text = (await client.FlushAsync(renamed.Version, timeout.Token)).Files.Single().Text;
		Assert.Contains("SourceName=\"accept\"", text, StringComparison.Ordinal);
		Assert.Contains("SourceName=\"other\"", text, StringComparison.Ordinal);
		Assert.Equal(3, text.Split("Storyboard.TargetName=\"accept\"").Length);
		// The template has names of its own.
		Assert.Contains("<Border x:Name=\"ok\"", text, StringComparison.Ordinal);
		Assert.Contains("<Setter TargetName=\"ok\"", text, StringComparison.Ordinal);

		var again = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(renamed.Version + 1, text), timeout.Token);
		Assert.True(again.Accepted, again.Error);
		Assert.DoesNotContain(again.Diagnostics, item => item.Message.Contains("accept", StringComparison.Ordinal));
	}

	[Fact]
	public async Task ADocumentThatNamesADeletedElement_OpensWithAMessage()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, Page), timeout.Token);
		var deleted = await client.DeleteElementsAsync(opened.Version, [opened.Tree!.Children.Single(node => node.Name == "ok").Id], timeout.Token);
		Assert.True(deleted.Accepted, deleted.Error);
		var text = (await client.FlushAsync(deleted.Version, timeout.Token)).Files.Single().Text;
		Assert.Contains("SourceName=\"ok\"", text, StringComparison.Ordinal);

		var again = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(deleted.Version + 1, text), timeout.Token);
		Assert.True(again.Accepted, again.Error);
		Assert.Equal("other", Assert.Single(again.Tree!.Children).Name);
		Assert.Contains(again.Diagnostics, item => item.Message.Contains("'ok'", StringComparison.Ordinal));
	}

	[Fact]
	public async Task AnElementOfAStackPanel_IsWrappedInItsPlace()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, """
			<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="240" Height="160">
			  <Button x:Name="a" Content="A" /><Button x:Name="b" Content="B" /><Button x:Name="c" Content="C" />
			</StackPanel>
			"""), timeout.Token);
		var wrapped = await client.WrapElementsAsync(opened.Version, [opened.Tree!.Children[1].Id], "Grid", timeout.Token);
		Assert.True(wrapped.Accepted, wrapped.Error);
		Assert.Equal(["Button", "Grid", "Button"], wrapped.Tree!.Children.Select(node => node.Type));
		Assert.Equal("b", Assert.Single(wrapped.Tree.Children[1].Children).Name);
	}
}
