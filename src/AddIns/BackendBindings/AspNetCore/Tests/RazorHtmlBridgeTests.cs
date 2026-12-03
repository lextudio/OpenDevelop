using System.Text.Json;
using ICSharpCode.AspNetCore.AddIn;
using Xunit;

namespace AspNetCore.Tests;

public sealed class RazorHtmlBridgeTests
{
	[Fact]
	public async Task CloseHandlerIgnoresNonFileUri()
	{
		var handlers = new RazorHtmlBridge().CreateHandlers();
		var close = JsonSerializer.SerializeToElement(new { textDocument = new { uri = "https://example.test/Page.razor" } });
		var result = await handlers["razor/closeHtml"](close, CancellationToken.None);
		Assert.NotNull(result);
	}
	[Fact]
	public async Task UpdateAndCloseHandlersUseTheProjectionStore()
	{
		var bridge = new RazorHtmlBridge();
		var handlers = bridge.CreateHandlers();
		var update = JsonSerializer.SerializeToElement(new { textDocument = new { uri = "file:///Users/test/Page.razor" }, checksum = "one", text = "<p>Hello</p>" });
		var accepted = await handlers["razor/updateHtml"](update, CancellationToken.None);
		Assert.True(accepted!.Value.GetProperty("accepted").GetBoolean());
		var close = JsonSerializer.SerializeToElement(new { textDocument = new { uri = "file:///Users/test/Page.razor" } });
		await handlers["razor/closeHtml"](close, CancellationToken.None);
		var stale = JsonSerializer.SerializeToElement(new { textDocument = new { uri = "file:///Users/test/Page.razor" }, checksum = "one", request = new { } });
		Assert.Null(await handlers["textDocument/hover"](stale, CancellationToken.None));
	}
}
