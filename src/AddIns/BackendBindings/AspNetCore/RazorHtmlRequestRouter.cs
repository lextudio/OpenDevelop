using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.AspNetCore;

/// <summary>Decodes Razor co-host HTML requests and rejects requests for stale projections.</summary>
public sealed class RazorHtmlRequestRouter
{
	readonly RazorHtmlDocumentStore documents;
	readonly Func<string, string, string, JsonElement, CancellationToken, Task<JsonElement?>> forward;

	public RazorHtmlRequestRouter(RazorHtmlDocumentStore documents,
		Func<string, string, string, JsonElement, CancellationToken, Task<JsonElement?>> forward)
	{
		this.documents = documents ?? throw new ArgumentNullException(nameof(documents));
		this.forward = forward ?? throw new ArgumentNullException(nameof(forward));
	}

	public bool TryUpdate(JsonElement parameters)
	{
		if (!TryReadIdentity(parameters, out var uri, out var checksum)
			|| !parameters.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String)
			return false;
		try {
		documents.Update(uri, checksum, text.GetString(),
			parameters.TryGetProperty("sourceText", out var source) && source.ValueKind == JsonValueKind.String ? source.GetString() : null);
			return true;
		} catch (ArgumentException) {
			return false;
		}
	}

	public async Task<JsonElement?> ForwardAsync(string method, JsonElement parameters, CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(method) || !TryReadIdentity(parameters, out var uri, out var checksum)
			|| !parameters.TryGetProperty("request", out var request) || request.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
			|| !documents.TryGet(uri, checksum, out var text))
			return null;
		return await forward(method, uri, text, request.Clone(), cancellationToken).ConfigureAwait(false);
	}

	public bool Close(JsonElement parameters)
	{
		if (!TryGetDocumentUri(parameters, out var uri)) return false;
		documents.Close(uri);
		return true;
	}

	public bool TryGetUri(JsonElement parameters, out string uri) { return TryReadIdentity(parameters, out uri, out _); }
	public bool TryGetDocumentUri(JsonElement parameters, out string uri)
	{
		uri = null;
		if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty("textDocument", out var document) || document.ValueKind != JsonValueKind.Object || !document.TryGetProperty("uri", out var value) || value.ValueKind != JsonValueKind.String) return false;
		uri = value.GetString();
		return !string.IsNullOrWhiteSpace(uri);
	}

	/// <summary>Rewrites locations owned by the virtual HTML projection while preserving external targets.</summary>
	public static JsonElement RewriteProjectionUris(JsonElement response, string projectionUri, string physicalUri)
	{
		var node = JsonNode.Parse(response.GetRawText());
		Rewrite(node, projectionUri, physicalUri);
		return JsonSerializer.SerializeToElement(node);
	}

	static void Rewrite(JsonNode node, string projectionUri, string physicalUri)
	{
		if (node == null) return;
		if (node is JsonObject obj) {
			foreach (var property in obj.ToArray()) {
				if (string.Equals(property.Key, projectionUri, StringComparison.Ordinal)) {
					obj.Remove(property.Key);
					obj[physicalUri] = property.Value;
					continue;
				}
				if ((property.Key == "uri" || property.Key == "targetUri") && property.Value is JsonValue value
					&& value.TryGetValue<string>(out var uri) && string.Equals(uri, projectionUri, StringComparison.Ordinal))
					obj[property.Key] = physicalUri;
				else Rewrite(property.Value, projectionUri, physicalUri);
			}
		} else if (node is JsonArray array) {
			foreach (var child in array) Rewrite(child, projectionUri, physicalUri);
		}
	}

	static bool TryReadIdentity(JsonElement parameters, out string uri, out string checksum)
	{
		uri = checksum = null;
		if (parameters.ValueKind != JsonValueKind.Object
			|| !parameters.TryGetProperty("textDocument", out var document) || document.ValueKind != JsonValueKind.Object
			|| !document.TryGetProperty("uri", out var uriValue) || uriValue.ValueKind != JsonValueKind.String
			|| !parameters.TryGetProperty("checksum", out var checksumValue) || checksumValue.ValueKind != JsonValueKind.String)
			return false;
		uri = uriValue.GetString();
		checksum = checksumValue.GetString();
		return !string.IsNullOrWhiteSpace(uri) && !string.IsNullOrWhiteSpace(checksum);
	}
}
