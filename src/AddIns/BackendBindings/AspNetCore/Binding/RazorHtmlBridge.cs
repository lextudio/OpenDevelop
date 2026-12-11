#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Concurrent;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Lsp;

namespace ICSharpCode.AspNetCore.AddIn;

/// <summary>Bridges Razor co-host HTML delegation to the registered HTML LSP service.</summary>
internal sealed class RazorHtmlBridge : IDisposable
{
	internal interface IHtmlLanguageService
	{
		Task<JsonElement?> RequestDocumentAsync(DocumentId documentId, string text, string method, JsonElement parameters, CancellationToken cancellationToken);
		Task CloseDocumentAsync(string fileName);
	}

	sealed class LspHtmlLanguageService : IHtmlLanguageService, IDisposable
	{
		readonly LspLanguageService service;
		readonly Action<string, JsonElement> handler;
		public LspHtmlLanguageService(LspLanguageService service, Action<LspLanguageService, JsonElement> diagnostics)
		{
			this.service = service;
			handler = (method, parameters) => { if (method == "textDocument/publishDiagnostics") diagnostics(service, parameters); };
			service.ServerNotification += handler;
		}
		public void Dispose() => service.ServerNotification -= handler;
		public Task<JsonElement?> RequestDocumentAsync(DocumentId documentId, string text, string method, JsonElement parameters, CancellationToken cancellationToken)
			=> service.RequestDocumentAsync(documentId, text, method, parameters, cancellationToken);
		public Task CloseDocumentAsync(string fileName)
			=> service.CloseDocumentAsync(fileName);
	}

	readonly RazorHtmlDocumentStore documents = new();
	readonly RazorHtmlRequestRouter router;
	readonly ConcurrentDictionary<string, JsonElement> diagnostics = new(StringComparer.OrdinalIgnoreCase);
	readonly Func<string, IHtmlLanguageService?> htmlServiceResolver;
	Func<string, LspLanguageService?> razorServiceResolver = _ => null;
	readonly object subscriptionGate = new();
	readonly Dictionary<LspLanguageService, LspHtmlLanguageService> subscribedHtmlServices = new();
	bool disposed;

	public RazorHtmlBridge(Func<string, IHtmlLanguageService?>? htmlServiceResolver = null)
	{
		this.htmlServiceResolver = htmlServiceResolver ?? ResolveHtmlService;
		router = new RazorHtmlRequestRouter(documents, ForwardAsync);
	}

	internal void SetRazorServiceResolver(Func<string, LspLanguageService?> resolver) => razorServiceResolver = resolver ?? throw new ArgumentNullException(nameof(resolver));

	IHtmlLanguageService? ResolveHtmlService(string fileName)
	{
		var service = LspServiceManager.GetService(fileName);
		if (service == null) return null;
		lock (subscriptionGate) {
			if (disposed) return null;
			if (!subscribedHtmlServices.TryGetValue(service, out var htmlService)) {
				htmlService = new LspHtmlLanguageService(service, OnDiagnostics);
				subscribedHtmlServices.Add(service, htmlService);
			}
			return htmlService;
		}
	}
	public void Dispose()
	{
		lock (subscriptionGate) {
			if (disposed) return;
			disposed = true;
			foreach (var subscription in subscribedHtmlServices.Values) subscription.Dispose();
			subscribedHtmlServices.Clear();
		}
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
		var canonicalUri = CanonicalFileUri(uri);
		razorServiceResolver(canonicalUri)?.ClearExternalDiagnostics(canonicalUri);
		return JsonSerializer.SerializeToElement<object?>(null);
	}

	public IReadOnlyDictionary<string, Action<JsonElement>> CreateNotificationHandlers()
		=> new Dictionary<string, Action<JsonElement>> { ["textDocument/publishDiagnostics"] = parameters => OnDiagnostics(null, parameters) };


	internal bool TryGetDiagnostics(string documentUri, out JsonElement value)
		=> diagnostics.TryGetValue(documentUri, out value);

	bool TryUpdate(JsonElement parameters)
	{
		if (!router.TryUpdate(parameters)) return false;
		if (router.TryGetDocumentUri(parameters, out var updatedUri)) {
			diagnostics.TryRemove(updatedUri, out _);
			razorServiceResolver(CanonicalFileUri(updatedUri))?.ClearExternalDiagnostics(CanonicalFileUri(updatedUri));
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

	void OnDiagnostics(LspLanguageService? htmlService, JsonElement parameters)
	{
		if (!parameters.TryGetProperty("uri", out var value) || value.ValueKind != JsonValueKind.String) return;
		var uri = value.GetString();
		const string projectionSuffix = ".__razor.html";
		if (uri == null || !uri.EndsWith(projectionSuffix, StringComparison.OrdinalIgnoreCase)) return;
		if (htmlService != null && parameters.TryGetProperty("version", out var version)
			&& version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out var documentVersion)
			&& !htmlService.IsDocumentVersionCurrent(uri, documentVersion)) return;
		var physical = uri[..^projectionSuffix.Length];
		if (!documents.TryGetProjection(physical, out var projectionText, out var sourceText, out var projectionMap) || sourceText == null || projectionMap == null) return;
		var rewritten = RazorHtmlResponseMapper.MapDiagnostics(parameters, uri, physical, projectionText, sourceText, projectionMap);
		if (rewritten.ValueKind != JsonValueKind.Object
			|| !rewritten.TryGetProperty("uri", out var rewrittenUri) || rewrittenUri.ValueKind != JsonValueKind.String) return;
		diagnostics[rewrittenUri.GetString()!] = rewritten.Clone();
		if (razorServiceResolver(CanonicalFileUri(physical)) is { } razor)
			razor.PublishExternalDiagnostics(rewritten);
		LoggingService.Debug("Razor diagnostics mapped to " + rewrittenUri.GetString());
	}

	internal void OnDiagnosticsForTest(LspLanguageService service, JsonElement parameters) => OnDiagnostics(service, parameters);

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
