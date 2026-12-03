using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Lsp;

namespace ICSharpCode.AspNetCore.AddIn;

/// <summary>Bridges Razor co-host HTML delegation to the registered HTML LSP service.</summary>
internal sealed class RazorHtmlBridge
{
	readonly RazorHtmlDocumentStore documents = new();
	readonly RazorHtmlRequestRouter router;

	public RazorHtmlBridge()
	{
		router = new RazorHtmlRequestRouter(documents, ForwardAsync);
	}

	public IReadOnlyDictionary<string, Func<JsonElement, CancellationToken, Task<JsonElement?>>> CreateHandlers()
	{
		var handlers = new Dictionary<string, Func<JsonElement, CancellationToken, Task<JsonElement?>>> {
			["razor/updateHtml"] = (parameters, _) => Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { accepted = router.TryUpdate(parameters) }))
			, ["razor/closeHtml"] = async (parameters, cancellationToken) => { if (router.TryGetDocumentUri(parameters, out var uri) && Uri.TryCreate(uri, UriKind.Absolute, out var source) && source.IsFile) { router.Close(parameters); var projectionUri = GetProjectionUri(uri); var projection = new Uri(projectionUri).LocalPath; var html = LspServiceManager.GetService(projection); if (html != null) await html.CloseDocumentAsync(projection).ConfigureAwait(false); } return JsonSerializer.SerializeToElement((object)null); }
		};
		foreach (var method in new[] { "textDocument/completion", "completionItem/resolve", "textDocument/hover", "textDocument/definition", "textDocument/diagnostic" }) {
			var name = method;
			handlers[name] = (parameters, cancellationToken) => router.ForwardAsync(name, parameters, cancellationToken);
		}
		return handlers;
	}

	async Task<JsonElement?> ForwardAsync(string method, string uri, string text, JsonElement request, CancellationToken cancellationToken)
	{
		var projectionUri = GetProjectionUri(uri);
		var projection = new Uri(projectionUri).LocalPath;
		var html = LspServiceManager.GetService(projection);
		if (html == null) return null;
		var parameters = JsonNode.Parse(request.GetRawText());
		if (parameters is JsonObject obj) {
			if (obj["textDocument"] is not JsonObject document) {
				document = new JsonObject();
				obj["textDocument"] = document;
			}
			document["uri"] = projectionUri;
		}
		var response = await html.RequestDocumentAsync(new DocumentId(projection), text, method,
			JsonSerializer.SerializeToElement(parameters), cancellationToken).ConfigureAwait(false);
		if (response == null) return null;
		return RazorHtmlRequestRouter.RewriteProjectionUris(response.Value, projectionUri, uri);
	}

	internal static string GetProjectionUri(string uri)
		=> RazorProjectionMap.ProjectionUri(uri);
}
