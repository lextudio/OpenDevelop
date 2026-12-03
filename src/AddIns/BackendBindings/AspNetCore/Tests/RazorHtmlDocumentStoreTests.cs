using ICSharpCode.AspNetCore;
using Xunit;

namespace AspNetCore.Tests;

public sealed class RazorHtmlDocumentStoreTests
{
	[Fact]
	public void RejectsStaleProjectionsAndDropsClosedDocuments()
	{
		var store = new RazorHtmlDocumentStore();
		const string uri = "file:///workspace/Counter.razor";
		store.Update(uri, "first", "<p>one</p>");
		Assert.True(store.TryGet(uri, "first", out var first));
		Assert.Equal("<p>one</p>", first);
		store.Update(uri, "second", "<p>two</p>");
		Assert.False(store.TryGet(uri, "first", out _));
		Assert.True(store.TryGet(uri, "second", out var second));
		Assert.Equal("<p>two</p>", second);
		store.Close(uri);
		Assert.False(store.TryGet(uri, "second", out _));
	}

	[Fact]
	public void RejectsNonFileUris()
	{
		var store = new RazorHtmlDocumentStore();
		store.Update("file:///workspace/Counter.razor", "checksum", "html");
		Assert.Throws<ArgumentException>(() => store.Update("https://example.com/a", "checksum", ""));
		Assert.False(store.TryGet("https://example.com/a", "checksum", out _));
	}
}
