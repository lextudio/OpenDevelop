#nullable enable
using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using ICSharpCode.AspNetCore;

namespace ICSharpCode.AspNetCore.AddIn;

/// <summary>Maps server results from a generated HTML projection to its physical Razor document.</summary>
internal static class RazorHtmlResponseMapper
{
	public static JsonElement MapResult(JsonElement result, string projectionUri, string sourceUri,
		string projectionText, string sourceText, RazorProjectionMap? map)
	{
		var rewritten = RazorHtmlRequestRouter.RewriteProjectionUris(result, projectionUri, sourceUri);
		if (map == null) return ContainsRange(JsonNode.Parse(rewritten.GetRawText())) ? Null() : rewritten;
		var root = JsonNode.Parse(rewritten.GetRawText());
		if (root == null || !TryMapRanges(root, map, projectionText, sourceText, sourceUri)) return Null();
		return JsonSerializer.SerializeToElement(root);
	}

	public static JsonElement MapWorkspaceEdit(JsonElement edit, string projectionUri, string sourceUri,
		string projectionText, string sourceText, RazorProjectionMap? map)
	{
		if (JsonNode.Parse(edit.GetRawText()) is not JsonObject root) return edit;
		if (map == null) return ContainsRange(JsonNode.Parse(edit.GetRawText())) ? Null() : edit;
		if (root["changes"] is JsonObject changes) {
			var projectionKey = changes.Select(pair => pair.Key).FirstOrDefault(key => UriMatches(key, projectionUri));
			if (projectionKey != null) {
				if (changes[projectionKey] is not JsonArray edits) return Null();
				var mapped = MapOwnedRanges(edits, projectionUri, projectionText, sourceText, map);
				if (mapped == null) return Null();
				changes.Remove(projectionKey);
				changes[sourceUri] = mapped;
			}
			foreach (var entry in changes)
				if (!UriMatches(entry.Key, sourceUri) && ContainsRange(entry.Value)) return Null();
		}
		if (root["documentChanges"] is JsonArray documentChanges) {
			foreach (var item in documentChanges.OfType<JsonObject>()) {
				if (item["textDocument"] is JsonObject document && UriMatches(ReadUri(document["uri"]), projectionUri)) {
					if (item["edits"] is JsonArray edits) {
						var mapped = MapOwnedRanges(edits, projectionUri, projectionText, sourceText, map);
						if (mapped == null) return Null();
						item["edits"] = mapped;
					}
					document["uri"] = sourceUri;
				} else if (ContainsRange(item["edits"])) return Null();
			}
		}
		return JsonSerializer.SerializeToElement(root);
	}

	public static JsonElement MapCodeActions(JsonElement actions, string projectionUri, string sourceUri,
		string projectionText, string sourceText, RazorProjectionMap? map)
	{
		if (actions.ValueKind != JsonValueKind.Array) return actions;
		if (JsonNode.Parse(actions.GetRawText()) is not JsonArray result) return actions;
		foreach (var action in result.OfType<JsonObject>()) {
			var key = action.ContainsKey("edit") ? "edit" : action.ContainsKey("workspaceEdit") ? "workspaceEdit" : null;
			if (key == null || action[key] is not JsonObject edit) continue;
			var mapped = MapWorkspaceEdit(JsonSerializer.SerializeToElement(edit), projectionUri, sourceUri, projectionText, sourceText, map);
			if (mapped.ValueKind == JsonValueKind.Null) return Null();
			action[key] = JsonNode.Parse(mapped.GetRawText());
		}
		return JsonSerializer.SerializeToElement(result);
	}

	public static JsonElement MapDiagnostics(JsonElement published, string projectionUri, string sourceUri,
		string projectionText, string sourceText, RazorProjectionMap map)
	{
		if (JsonNode.Parse(published.GetRawText()) is not JsonObject root || root["diagnostics"] is not JsonArray items) return Null();
		for (var index = 0; index < items.Count; index++) {
			if (items[index] is not JsonObject diagnostic || diagnostic["range"] is not JsonObject range) continue;
			if (!TryReadRange(range, out var generated) || !map.TryMapGeneratedRangeToSource(generated, projectionText, sourceText, out var source)) {
				items.RemoveAt(index--);
				continue;
			}
			diagnostic["range"] = RangeNode(source);
		}
		root["uri"] = sourceUri;
		return JsonSerializer.SerializeToElement(root);
	}

	static JsonNode? MapOwnedRanges(JsonNode node, string ownerUri, string projectionText, string sourceText, RazorProjectionMap map)
	{
		var copy = node.DeepClone();
		return TryMapRanges(copy, map, projectionText, sourceText, ownerUri) ? copy : null;
	}

	static bool TryMapRanges(JsonNode node, RazorProjectionMap map, string projectionText, string sourceText, string ownerUri)
	{
		if (node is JsonObject obj) {
			if (obj.ContainsKey("selectionRange") || obj.ContainsKey("startLine") || obj.ContainsKey("startCharacter") || obj.ContainsKey("endLine") || obj.ContainsKey("endCharacter")) return false;
			var ownsRanges = UriMatches(ReadUri(obj["uri"]), ownerUri)
				|| UriMatches(ReadUri(obj["targetUri"]), ownerUri)
				|| obj["textDocument"] is JsonObject td && UriMatches(ReadUri(td["uri"]), ownerUri)
				|| !HasDocumentOwner(obj);
			foreach (var name in new[] { "range", "targetRange", "targetSelectionRange" }) {
				if (obj[name] is not JsonObject range || !ownsRanges) continue;
				if (!TryMapRange(range, map, projectionText, sourceText, out var mapped)) return false;
				obj[name] = mapped;
			}
			if (obj["editRange"] is JsonObject editRange && ownsRanges && !TryMapEditRange(editRange, map, projectionText, sourceText)) return false;
			if (obj.ContainsKey("newText") && ownsRanges && (obj.ContainsKey("insert") || obj.ContainsKey("replace"))) {
				foreach (var key in new[] { "insert", "replace" }) {
					if (obj[key] is not JsonObject insertReplaceRange || !TryMapRange(insertReplaceRange, map, projectionText, sourceText, out var mapped)) return false;
					obj[key] = mapped;
				}
			}
			foreach (var child in obj)
				if (child.Value != null && !TryMapRanges(child.Value, map, projectionText, sourceText, ownerUri)) return false;
		} else if (node is JsonArray array) {
			foreach (var child in array) if (child != null && !TryMapRanges(child, map, projectionText, sourceText, ownerUri)) return false;
		}
		return true;
	}

	static bool HasDocumentOwner(JsonObject obj) => obj.ContainsKey("uri") || obj.ContainsKey("targetUri") || obj.ContainsKey("textDocument");
	static bool ContainsRange(JsonNode? node) => node is JsonObject obj
		? obj.ContainsKey("insert") || obj.ContainsKey("replace") || obj.Any(pair => pair.Key is "range" or "targetRange" or "targetSelectionRange" or "editRange" || ContainsRange(pair.Value))
		: node is JsonArray array && array.Any(ContainsRange);
	static string? ReadUri(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var uri) ? uri : null;
	static bool UriMatches(string? left, string right) => left != null && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
	static bool TryReadRange(JsonObject range, out RazorLspRange result)
	{
		result = default;
		if (range["start"] is not JsonObject start || range["end"] is not JsonObject end
			|| !TryReadPosition(start, out var from) || !TryReadPosition(end, out var to)) return false;
		result = new RazorLspRange(from, to);
		return true;
	}
	static bool TryReadPosition(JsonObject position, out RazorLspPosition result)
	{
		result = default;
		if (position["line"] is not JsonValue line || position["character"] is not JsonValue character
			|| !line.TryGetValue<int>(out var lineValue) || !character.TryGetValue<int>(out var characterValue)
			|| lineValue < 0 || characterValue < 0) return false;
		result = new RazorLspPosition(lineValue, characterValue);
		return true;
	}
	static bool TryMapRange(JsonObject range, RazorProjectionMap map, string projectionText, string sourceText, out JsonObject mapped)
	{
		mapped = range;
		if (!TryReadRange(range, out var generated) || !map.TryMapGeneratedRangeToSource(generated, projectionText, sourceText, out var source)) return false;
		mapped = RangeNode(source);
		return true;
	}
	static bool TryMapEditRange(JsonObject editRange, RazorProjectionMap map, string projectionText, string sourceText)
	{
		if (editRange.ContainsKey("start") && editRange.ContainsKey("end")) {
			if (!TryMapRange(editRange, map, projectionText, sourceText, out var mapped)) return false;
			editRange.ReplaceWith(mapped);
			return true;
		}
		foreach (var key in new[] { "insert", "replace" }) {
			if (editRange[key] is not JsonObject range || !TryMapRange(range, map, projectionText, sourceText, out var mapped)) return false;
			editRange[key] = mapped;
		}
		return editRange.ContainsKey("insert") && editRange.ContainsKey("replace");
	}
	static JsonObject RangeNode(RazorLspRange range) => new() {
		["start"] = new JsonObject { ["line"] = range.Start.Line, ["character"] = range.Start.Character },
		["end"] = new JsonObject { ["line"] = range.End.Line, ["character"] = range.End.Character }
	};
	static JsonElement Null() => JsonSerializer.SerializeToElement<object?>(null);
}
