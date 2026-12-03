using System.Text.Json;
using ICSharpCode.AspNetCore;
using Xunit;

namespace AspNetCore.Tests;

public sealed class RazorHtmlRequestRouterTests
{
	[Fact]
	public void RewritesOnlyVirtualDocumentLocations()
	{
		var response = JsonSerializer.SerializeToElement(new[] {
			new { uri = "file:///a.razor.__razor.html", targetUri = "file:///other.cs", data = "file:///a.razor.__razor.html" }
		});
		var mapped = RazorHtmlRequestRouter.RewriteProjectionUris(response, "file:///a.razor.__razor.html", "file:///a.razor");
		Assert.Equal("file:///a.razor", mapped[0].GetProperty("uri").GetString());
		Assert.Equal("file:///other.cs", mapped[0].GetProperty("targetUri").GetString());
		Assert.Equal("file:///a.razor.__razor.html", mapped[0].GetProperty("data").GetString());
	}

	[Fact]
	public async Task RoutesOnlyTheProjectionMatchingTheForwardedChecksum()
	{
		var calls = 0;
		var router = new RazorHtmlRequestRouter(new RazorHtmlDocumentStore(), (method, uri, text, request, cancellationToken) => {
			calls++;
			Assert.Equal("textDocument/completion", method);
			Assert.Equal("file:///workspace/Counter.razor", uri);
			Assert.Equal("<p></p>", text);
			Assert.Equal(3, request.GetProperty("position").GetProperty("character").GetInt32());
			return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { items = Array.Empty<object>() }));
		});
		Assert.True(router.TryUpdate(JsonSerializer.SerializeToElement(new { textDocument = new { uri = "file:///workspace/Counter.razor" }, checksum = "v2", text = "<p></p>" })));
		var stale = JsonSerializer.SerializeToElement(new { textDocument = new { uri = "file:///workspace/Counter.razor" }, checksum = "v1", request = new { position = new { line = 0, character = 3 } } });
		Assert.Null(await router.ForwardAsync("textDocument/completion", stale, CancellationToken.None));
		var current = JsonSerializer.SerializeToElement(new { textDocument = new { uri = "file:///workspace/Counter.razor" }, checksum = "v2", request = new { position = new { line = 0, character = 3 } } });
		Assert.NotNull(await router.ForwardAsync("textDocument/completion", current, CancellationToken.None));
		Assert.Equal(1, calls);
	}

	[Fact]
	public void RejectsMalformedUpdates()
	{
		var router = new RazorHtmlRequestRouter(new RazorHtmlDocumentStore(), (_, _, _, _, _) => Task.FromResult<JsonElement?>(null));
		Assert.False(router.TryUpdate(JsonSerializer.SerializeToElement(new { textDocument = new { uri = "file:///a.razor" }, checksum = "x" })));
	}
}
