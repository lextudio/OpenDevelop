using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>Text beside the Runs of a TextBlock, and the spaces between them: the rich text editor gets them, and saving keeps them.</summary>
public sealed class MixedInlineTextTests
{
	const string Attributes = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";

	static DesignerPropertyInfo? RichText(DesignerSessionState state)
		=> state.Tree!.Children.Single().Properties.SingleOrDefault(item => item.EditorKind == "RichText");

	static string Texts(DesignerSessionState state) => string.Join("|", RichText(state)!.RichTextRuns!.Select(run => run.Text).Where(text => text != ""));

	[Theory]
	[InlineData("Hello <Run FontWeight=\"Bold\">World</Run>", "Hello |World")]
	[InlineData("<Run FontWeight=\"Bold\">World</Run>  and\n more ", "World| and more")]
	[InlineData("<Run FontWeight=\"Bold\">one</Run> <Run>two</Run>", "one| |two")]
	[InlineData("\n    <Run FontWeight=\"Bold\">one</Run>\n    <Run>two</Run>\n  ", "one| |two")]
	[InlineData("<Run FontWeight=\"Bold\">w</Run><Run>ord</Run>", "w|ord")]
	public async Task RichText_KeepsWhatStandsBesideTheRuns(string content, string runs)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, $"<Grid {Attributes}>\n  <TextBlock>{content}</TextBlock>\n</Grid>"), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		Assert.Equal(runs, Texts(opened));

		var changed = await client.SetRichTextAsync(opened.Version, opened.Tree!.Children.Single().Id, RichText(opened)!.RichTextRuns!.ToArray(), timeout.Token);
		Assert.True(changed.Accepted, changed.Error);
		Assert.Equal(runs, Texts(changed));

		// The file that is written shows the same: no space was added between the runs.
		var saved = (await client.FlushAsync(changed.Version, timeout.Token)).Files.Single().Text;
		using var second = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var reopened = await second.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, saved), timeout.Token);
		Assert.True(reopened.Accepted, reopened.Error);
		Assert.True(runs == Texts(reopened), Texts(reopened) + " in " + saved);
	}

	[Fact]
	public async Task RichText_IsOfferedAgainAfterAnEdit()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var state = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, $"<Grid {Attributes}>\n  <TextBlock>Hello <Run>World</Run></TextBlock>\n</Grid>"), timeout.Token);
		foreach (var text in new[] { "World!", "World!!" })
		{
			state = await client.SetRichTextAsync(state.Version, state.Tree!.Children.Single().Id,
				new[] { new DesignerRichTextRun { Text = "Hello " }, new DesignerRichTextRun { Text = text } }, timeout.Token);
			Assert.True(state.Accepted, state.Error);
			await client.FlushAsync(state.Version, timeout.Token);
			Assert.Equal("Hello |" + text, Texts(state));
			Assert.False(state.Tree!.Children.Single().Properties.Single(item => item.Name == "Text").ShouldSerialize);
		}
	}

	[Theory]
	[InlineData("你好\n世界 <Run FontWeight=\"Bold\">World</Run>", "")]
	[InlineData("a  b <Run FontWeight=\"Bold\">World</Run>", " xml:space=\"preserve\"")]
	public async Task RichText_IsNotOfferedForTextThatCannotBeRead(string content, string attribute)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, $"<Grid {Attributes}><TextBlock{attribute}>{content}</TextBlock></Grid>"), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		Assert.Null(RichText(opened));
		Assert.True(opened.Tree!.Children.Single().Properties.Single(item => item.Name == "Text").IsReadOnly);
	}

	[Theory]
	[InlineData("plain", true)]
	[InlineData("See <Hyperlink>the page</Hyperlink> now", false)]
	public async Task Text_ReplacesTheContentAndNothingElse(string content, bool accepted)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, $"<Grid {Attributes}><TextBlock>{content}</TextBlock></Grid>"), timeout.Token);
		Assert.Equal(!accepted, opened.Tree!.Children.Single().Properties.Single(item => item.Name == "Text").IsReadOnly);
		var changed = await client.SetPropertyAsync(opened.Version, opened.Tree!.Children.Single().Id, "Text", "new", timeout.Token);
		Assert.Equal(accepted, changed.Accepted);
		var saved = (await client.FlushAsync(changed.Version, timeout.Token)).Files.Single().Text;
		if (accepted) {
			Assert.Contains("<TextBlock Text=\"new\">", saved, StringComparison.Ordinal);
			Assert.DoesNotContain("plain", saved, StringComparison.Ordinal);
		} else {
			Assert.Contains("<TextBlock>" + content + "</TextBlock>", saved, StringComparison.Ordinal);
		}
	}
}
