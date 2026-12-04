using System.Text.Json;
using System.Collections.Generic;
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
	public void RewritesWorkspaceEditDocumentKeys()
	{
		var response = JsonSerializer.SerializeToElement(new {
			changes = new Dictionary<string, object?> {
				["file:///a.razor.__razor.html"] = Array.Empty<object>()
			}
		});
		var mapped = RazorHtmlRequestRouter.RewriteProjectionUris(response, "file:///a.razor.__razor.html", "file:///a.razor");
		Assert.True(mapped.GetProperty("changes").TryGetProperty("file:///a.razor", out _));
		Assert.False(mapped.GetProperty("changes").TryGetProperty("file:///a.razor.__razor.html", out _));
	}

	[Fact]
	public void RewritesUrisWhenOptionalResponseFieldsAreNull()
	{
		var response = JsonSerializer.SerializeToElement(new {
			uri = "file:///a.razor.__razor.html",
			result = (object)null,
			items = new object[] { new { targetUri = "file:///a.razor.__razor.html", detail = (string)null } }
		});
		var mapped = RazorHtmlRequestRouter.RewriteProjectionUris(response, "file:///a.razor.__razor.html", "file:///a.razor");
		Assert.Equal("file:///a.razor", mapped.GetProperty("uri").GetString());
		Assert.Equal("file:///a.razor", mapped.GetProperty("items")[0].GetProperty("targetUri").GetString());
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

	[Theory]
	[InlineData("textDocument/completion")]
	[InlineData("textDocument/hover")]
	[InlineData("textDocument/definition")]
	[InlineData("textDocument/diagnostic")]
	[InlineData("textDocument/formatting")]
	[InlineData("textDocument/rename")]
	[InlineData("textDocument/codeAction")]
	[InlineData("textDocument/references")]
	[InlineData("textDocument/documentHighlight")]
	public async Task AllEditorSemanticRequestsUseTheSameProjectionSnapshot(string method)
	{
		var calls = 0;
		var router = new RazorHtmlRequestRouter(new RazorHtmlDocumentStore(), (actual, uri, text, request, _) => {
			calls++;
			Assert.Equal(method, actual);
			Assert.Equal("file:///workspace/Page.razor", uri);
			Assert.Equal("<p>@Title</p>", text);
			return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { ok = true }));
		});
		Assert.True(router.TryUpdate(JsonSerializer.SerializeToElement(new { textDocument = new { uri = "file:///workspace/Page.razor" }, checksum = "v1", text = "<p>@Title</p>" })));
		var request = JsonSerializer.SerializeToElement(new { textDocument = new { uri = "file:///workspace/Page.razor" }, checksum = "v1", request = new { position = new { line = 0, character = 3 } } });

		Assert.NotNull(await router.ForwardAsync(method, request, CancellationToken.None));
		Assert.Equal(1, calls);
	}
}
