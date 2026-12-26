using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>A value that WPF cannot lay out is refused, and the host goes on working.</summary>
public sealed class FailingLayoutTests
{
	static string Xaml(string attributes, string root = "") => $"""
		<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:c="clr-namespace:CustomControlFixture;assembly=CustomControlFixture" Width="400" Height="300"{root}>
		  <c:FailingBadge x:Name="badge" Content="Hi"{attributes}/>
		</Grid>
		""";

	static DesignerDocumentSnapshot Snapshot(long version, string xaml)
	{
		var snapshot = WpfSurfaceHostRpcTests.Snapshot(version, xaml);
		snapshot.ProjectAssemblyPath = WpfSurfaceHostRpcTests.CustomControlFixtureDll();
		return snapshot;
	}

	[Fact]
	public async Task AnEditThatCannotBeLaidOut_IsTakenBack()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(Snapshot(1, Xaml("")), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var badge = opened.Tree!.Children[0].Id;
		async Task<string> Text() => Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text;

		// An earlier edit stays.
		Assert.True((await client.SetPropertyAsync(1, badge, "Content", "Hello", timeout.Token)).Accepted);
		var refused = await client.SetPropertyAsync(1, badge, "Fails", "True", timeout.Token);
		Assert.False(refused.Accepted);
		Assert.Contains("no layout for this badge", refused.Error, StringComparison.Ordinal);
		Assert.Equal(Xaml("").Replace("\"Hi\"", "\"Hello\""), await Text());

		// The same document can be edited, and another one opened.
		var next = await client.SetPropertyAsync(1, badge, "Content", "Again", timeout.Token);
		Assert.True(next.Accepted, next.Error);
		Assert.Contains("\"Again\"", await Text(), StringComparison.Ordinal);
		var clean = await client.UpdateAsync(Snapshot(2, Xaml("")), timeout.Token);
		Assert.True(clean.Accepted, clean.Error);
	}

	[Theory]
	[InlineData(" Fails=\"True\"", "")]
	[InlineData("", " IsItemsHost=\"True\"")]
	public async Task ADocumentThatCannotBeLaidOut_DoesNotBlockTheNext(string attributes, string root)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var failed = await client.OpenAsync(Snapshot(1, Xaml(attributes, root)), timeout.Token);
		Assert.False(failed.Accepted);
		Assert.NotEmpty(failed.Error);
		var clean = await client.UpdateAsync(Snapshot(2, Xaml("")), timeout.Token);
		Assert.True(clean.Accepted, clean.Error);
		Assert.Single(clean.Tree!.Children);
	}
}
