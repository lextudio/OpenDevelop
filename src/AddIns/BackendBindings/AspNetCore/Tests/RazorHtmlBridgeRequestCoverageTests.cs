using ICSharpCode.AspNetCore.AddIn;
using Xunit;

namespace AspNetCore.Tests;

public sealed class RazorHtmlBridgeRequestCoverageTests
{
	[Fact]
	public void RegistersCommonHtmlSemanticRequests()
	{
		var handlers = new RazorHtmlBridge().CreateHandlers();
		Assert.Contains("textDocument/semanticTokens/full", handlers.Keys);
		Assert.Contains("textDocument/documentSymbol", handlers.Keys);
		Assert.Contains("textDocument/foldingRange", handlers.Keys);
		Assert.Contains("textDocument/selectionRange", handlers.Keys);
	}
}
