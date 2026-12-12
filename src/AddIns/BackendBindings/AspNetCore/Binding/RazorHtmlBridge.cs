#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Concurrent;
using ICSharpCode.SharpDevelop.LanguageServices;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Languages;

namespace ICSharpCode.AspNetCore.AddIn;

/// <summary>
/// Bridges Razor co-host HTML delegation to the HTML language server, through the new API's language servers: the Razor
/// server's <c>razor/*</c> and HTML requests come in as client requests, go to the HTML server as document requests about
/// the projection (<c>*.__razor.html</c>), and the HTML server's diagnostics come back mapped onto the Razor file.
/// </summary>
internal sealed class RazorHtmlBridge : IDisposable
{
	internal interface IHtmlLanguageService
	{
		Task<JsonElement?> RequestDocumentAsync(DocumentId documentId, string text, string method, JsonElement parameters, CancellationToken cancellationToken);
		Task CloseDocumentAsync(string fileName);
	}

	/// <summary>The HTML server, reached through the new API's document requests.</summary>
	internal sealed class ExtensibilityHtmlLanguageService : IHtmlLanguageService
	{
		readonly LanguagesExtensibility languages;
		public ExtensibilityHtmlLanguageService(LanguagesExtensibility languages) => this.languages = languages;
		public async Task<JsonElement?> RequestDocumentAsync(DocumentId documentId, string text, string method, JsonElement parameters, CancellationToken cancellationToken)
		{
			string? result = await languages.SendDocumentRequestAsync(documentId.FileName, text, method, parameters.GetRawText(), cancellationToken).ConfigureAwait(false);
			if (result == null) return null;
			using var document = JsonDocument.Parse(result);
			return document.RootElement.Clone();
		}
		public Task CloseDocumentAsync(string fileName) => languages.CloseServerDocumentAsync(fileName, CancellationToken.None);
	}

	readonly RazorHtmlDocumentStore documents = new();
	readonly RazorHtmlRequestRouter router;
	readonly ConcurrentDictionary<string, JsonElement> diagnostics = new(StringComparer.OrdinalIgnoreCase);
	readonly Func<string, IHtmlLanguageService?> htmlServiceResolver;
	// The Razor file's uri and its mapped HTML diagnostics (publishDiagnostics parameters), or null to clear them.
	Action<string, JsonElement?> razorDiagnostics = (_, _) => { };
	bool disposed;

	public RazorHtmlBridge(Func<string, IHtmlLanguageService?>? htmlServiceResolver = null)
	{
		this.htmlServiceResolver = htmlServiceResolver ?? (_ => null);
		router = new RazorHtmlRequestRouter(documents, ForwardAsync);
	}

	/// <summary>Where the HTML diagnostics mapped onto a Razor file go (its uri, or null to clear them).</summary>
	internal void SetRazorDiagnosticsSink(Action<string, JsonElement?> sink) => razorDiagnostics = sink ?? throw new ArgumentNullException(nameof(sink));

	public void Dispose() => disposed = true;

	/// <summary>The HTML server's notifications (new API, method and JSON): its diagnostics of projections.</summary>
	internal void OnHtmlServerNotification(string method, string parametersJson)
	{
		if (disposed || method != "textDocument/publishDiagnostics") return;
		using var document = JsonDocument.Parse(parametersJson);
		OnDiagnostics(document.RootElement);
	}

	public IReadOnlyDictionary<string, Func<JsonElement, CancellationToken, Task<JsonElement?>>> CreateHandlers()
	{
		var handlers = new Dictionary<string, Func<JsonElement, CancellationToken, Task<JsonElement?>>> {
			["razor/updateHtml"] = HandleUpdateHtmlAsync,
			["razor/closeHtml"] = HandleCloseHtmlAsync
		};
		foreach (var method in new[] { "textDocument/completion", "completionItem/resolve", "textDocument/hover", "textDocument/definition", "textDocument/diagnostic", "textDocument/formatting", "textDocument/rename", "textDocument/codeAction", "textDocument/references", "textDocument/documentHighlight", "textDocument/semanticTokens/full", "textDocument/documentSymbol", "textDocument/foldingRange", "textDocument/selectionRange" }) {
			var name = method;
			handlers[name] = (parameters, cancellationToken) => router.ForwardAsync(name, parameters, cancellationToken);
		}
		return handlers;
	}

	Task<JsonElement?> HandleUpdateHtmlAsync(JsonElement parameters, CancellationToken cancellationToken)
		=> Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { accepted = TryUpdate(parameters) }));

	async Task<JsonElement?> HandleCloseHtmlAsync(JsonElement parameters, CancellationToken cancellationToken)
	{
		if (!router.TryGetDocumentUri(parameters, out var uri)
			|| !Uri.TryCreate(uri, UriKind.Absolute, out var source) || !source.IsFile)
			return JsonSerializer.SerializeToElement<object?>(null);

		router.Close(parameters);
		diagnostics.TryRemove(uri, out _);
		var projection = new Uri(GetProjectionUri(uri)).LocalPath;
		if (htmlServiceResolver(projection) is { } html)
			await html.CloseDocumentAsync(projection).ConfigureAwait(false);
		razorDiagnostics(CanonicalFileUri(uri), null);
		return JsonSerializer.SerializeToElement<object?>(null);
	}

	public IReadOnlyDictionary<string, Action<JsonElement>> CreateNotificationHandlers()
		=> new Dictionary<string, Action<JsonElement>> { ["textDocument/publishDiagnostics"] = OnDiagnostics };


	internal bool TryGetDiagnostics(string documentUri, out JsonElement value)
		=> diagnostics.TryGetValue(documentUri, out value);

	bool TryUpdate(JsonElement parameters)
	{
		if (!router.TryUpdate(parameters)) return false;
		if (router.TryGetDocumentUri(parameters, out var updatedUri)) {
			diagnostics.TryRemove(updatedUri, out _);
			razorDiagnostics(CanonicalFileUri(updatedUri), null);
		}
		if (!parameters.TryGetProperty("projectionMap", out var map) || map.ValueKind != JsonValueKind.Array) {
			if (router.TryGetDocumentUri(parameters, out var staleUri)) documents.ClearProjectionMap(staleUri);
			return true;
		}
		if (!router.TryGetDocumentUri(parameters, out var uri)) return false;
		var segments = new List<RazorProjectionSegment>();
		foreach (var item in map.EnumerateArray()) {
				if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("sourceStart", out var source) || !item.TryGetProperty("generatedStart", out var generated) || !item.TryGetProperty("length", out var length)
				|| source.ValueKind != JsonValueKind.Number || generated.ValueKind != JsonValueKind.Number || length.ValueKind != JsonValueKind.Number
				|| !source.TryGetInt32(out var sourceStart) || !generated.TryGetInt32(out var generatedStart) || !length.TryGetInt32(out var segmentLength)
				|| sourceStart < 0 || generatedStart < 0 || segmentLength < 0)
			{
				router.Close(parameters);
				return false;
			}
			segments.Add(new RazorProjectionSegment(sourceStart, generatedStart, segmentLength));
		}
		documents.SetProjectionMap(uri, new RazorProjectionMap(segments));
		return true;
	}

	internal bool TryUpdateForTest(JsonElement parameters) => TryUpdate(parameters);

	// A stale document version's diagnostics never get here: the IDE drops them before it passes the HTML server's on.
	void OnDiagnostics(JsonElement parameters)
	{
		if (!parameters.TryGetProperty("uri", out var value) || value.ValueKind != JsonValueKind.String) return;
		var uri = value.GetString();
		const string projectionSuffix = ".__razor.html";
		if (uri == null || !uri.EndsWith(projectionSuffix, StringComparison.OrdinalIgnoreCase)) return;
		var physical = uri[..^projectionSuffix.Length];
		if (!documents.TryGetProjection(physical, out var projectionText, out var sourceText, out var projectionMap) || sourceText == null || projectionMap == null) return;
		var rewritten = RazorHtmlResponseMapper.MapDiagnostics(parameters, uri, physical, projectionText, sourceText, projectionMap);
		if (rewritten.ValueKind != JsonValueKind.Object
			|| !rewritten.TryGetProperty("uri", out var rewrittenUri) || rewrittenUri.ValueKind != JsonValueKind.String) return;
		diagnostics[rewrittenUri.GetString()!] = rewritten.Clone();
		razorDiagnostics(CanonicalFileUri(physical), rewritten.Clone());
	}


	async Task<JsonElement?> ForwardAsync(string method, string uri, string text, JsonElement request, CancellationToken cancellationToken)
	{
		if (method == "textDocument/diagnostic" && diagnostics.TryGetValue(uri, out var cached))
			return ToPullDiagnostics(cached);

		var projectionUri = GetProjectionUri(uri);
		var projection = new Uri(projectionUri).LocalPath;
		if (!documents.TryGetProjection(uri, out var projectionText, out var sourceText, out var projectionMap, out var snapshotRevision)) return null;
		if (sourceText == null && projectionMap != null) return null;
		var html = htmlServiceResolver(projection);
		if (html == null)
			return method == "textDocument/diagnostic" && diagnostics.TryGetValue(uri, out cached)
				? ToPullDiagnostics(cached)
				: null;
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
		if (!documents.IsCurrent(uri, snapshotRevision)) return JsonSerializer.SerializeToElement<object?>(null);
		// The Razor server publishes only the HTML text: every markup character keeps its source position and the C# is
		// masked in place, so the answer's positions are the Razor file's and the server does any mapping itself.
		if (sourceText == null)
			return RazorHtmlRequestRouter.RewriteProjectionUris(response.Value, projectionUri, uri);
		if (method == "textDocument/rename")
			return RazorHtmlResponseMapper.MapWorkspaceEdit(response.Value, projectionUri, uri, projectionText, sourceText, projectionMap);
		if (method == "textDocument/codeAction")
			return RazorHtmlResponseMapper.MapCodeActions(response.Value, projectionUri, uri, projectionText, sourceText, projectionMap);
		// These result shapes encode positions in a format that is not safely reversible
		// without a dedicated mapper. Never expose generated coordinates to the editor.
		if (method is "textDocument/semanticTokens/full" or "textDocument/documentSymbol" or "textDocument/foldingRange" or "textDocument/selectionRange")
			return null;
		return RazorHtmlResponseMapper.MapResult(response.Value, projectionUri, uri, projectionText, sourceText, projectionMap);
	}
	static string CanonicalFileUri(string uri) => Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && parsed.IsFile ? parsed.AbsoluteUri : new Uri(Path.GetFullPath(uri)).AbsoluteUri;

	static JsonElement ToPullDiagnostics(JsonElement published)
	{
		if (!published.TryGetProperty("diagnostics", out var items))
			items = JsonSerializer.SerializeToElement(Array.Empty<object>());
		return JsonSerializer.SerializeToElement(new { kind = "full", items });
	}

	internal static string GetProjectionUri(string uri)
		=> RazorProjectionMap.ProjectionUri(uri);
}
