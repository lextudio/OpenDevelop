// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>What the host answers to a text that is still being typed, and that it goes on with the last complete one afterwards.</summary>
public class TypedTextTests
{
	static string Page(string content) => $"""<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="200" Height="100">{content}</Canvas>""";

	[Theory]
	[InlineData("<Butto />")]
	[InlineData("<Button Widt=\"5\" />")]
	[InlineData("<Button")]
	public async Task AnUnfinishedText_IsReported_AndTheCompleteOneCanBeEditedAfterwards(string unfinished)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, Page("<Button Width=\"40\" />")), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		Assert.DoesNotContain(opened.Diagnostics, diagnostic => diagnostic.Severity == "Error");

		var typed = await client.UpdateAsync(WpfSurfaceHostRpcTests.Snapshot(2, Page(unfinished)), timeout.Token);
		Assert.True(!typed.Accepted || typed.Diagnostics.Any(diagnostic => diagnostic.Severity == "Error"));

		var again = await client.UpdateAsync(WpfSurfaceHostRpcTests.Snapshot(3, Page("<Button Width=\"40\" />")), timeout.Token);
		Assert.True(again.Accepted, again.Error);
		var edited = await client.SetPropertyAsync(again.Version, again.Tree!.Children.Single().Id, "Width", "60", timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		Assert.Contains("Width=\"60\"", (await client.FlushAsync(edited.Version, timeout.Token)).Files.Single().Text, StringComparison.Ordinal);
	}
}
