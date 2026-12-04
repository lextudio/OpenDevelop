using System;
using System.Collections.Generic;

namespace ICSharpCode.AspNetCore;

/// <summary>
/// Tracks the HTML projections published by the Razor co-host. A delegated request may only
/// use the exact checksum published with its projection; stale requests are rejected.
/// </summary>
public sealed class RazorHtmlDocumentStore
{
	readonly object gate = new();
	readonly Dictionary<string, Projection> documents = new(StringComparer.Ordinal);
	readonly Dictionary<string, RazorProjectionMap> maps = new(StringComparer.Ordinal);
	long revision;
	static string Key(string documentUri) => Uri.TryCreate(documentUri, UriKind.Absolute, out var uri) && uri.IsFile ? uri.AbsoluteUri : documentUri;

	public void Update(string documentUri, string checksum, string text, string sourceText = null)
	{
		if (string.IsNullOrWhiteSpace(documentUri)) throw new ArgumentException("A document URI is required.", nameof(documentUri));
		if (!Uri.TryCreate(documentUri, UriKind.Absolute, out var uri) || !uri.IsFile)
			throw new ArgumentException("The document URI must identify a local file.", nameof(documentUri));
		if (string.IsNullOrWhiteSpace(checksum)) throw new ArgumentException("A checksum is required.", nameof(checksum));
		if (text == null) throw new ArgumentNullException(nameof(text));
		lock (gate) { documents[uri.AbsoluteUri] = new Projection(++revision, checksum, text, sourceText); maps.Remove(uri.AbsoluteUri); }
	}

	public bool TryGet(string documentUri, string checksum, out string text)
	{
		text = null;
		if (!Uri.TryCreate(documentUri, UriKind.Absolute, out var uri) || !uri.IsFile || string.IsNullOrWhiteSpace(checksum))
			return false;
		lock (gate) {
			if (!documents.TryGetValue(uri.AbsoluteUri, out var projection) || !string.Equals(projection.Checksum, checksum, StringComparison.Ordinal))
				return false;
			text = projection.Text;
			return true;
		}
	}

	public void SetProjectionMap(string documentUri, RazorProjectionMap map)
	{
		if (string.IsNullOrWhiteSpace(documentUri)) throw new ArgumentException("A document URI is required.", nameof(documentUri));
		if (map == null) throw new ArgumentNullException(nameof(map));
		lock (gate) {
			var key = Key(documentUri);
			maps[key] = map;
			if (documents.TryGetValue(key, out var projection)) documents[key] = projection with { Revision = ++revision };
		}
	}

	public void ClearProjectionMap(string documentUri)
	{
		if (string.IsNullOrWhiteSpace(documentUri)) return;
		lock (gate) {
			var key = Key(documentUri);
			if (maps.Remove(key) && documents.TryGetValue(key, out var projection)) documents[key] = projection with { Revision = ++revision };
		}
	}

	public bool TryGetProjectionMap(string documentUri, out RazorProjectionMap map)
	{
		lock (gate) return maps.TryGetValue(Key(documentUri), out map);
	}

	public bool TryGetProjection(string documentUri, out string projectionText, out string sourceText, out RazorProjectionMap map)
		=> TryGetProjection(documentUri, out projectionText, out sourceText, out map, out _);

	public bool TryGetProjection(string documentUri, out string projectionText, out string sourceText, out RazorProjectionMap map, out long snapshotRevision)
	{
		var key = Key(documentUri);
		lock (gate) {
			if (!documents.TryGetValue(key, out var projection)) {
				projectionText = sourceText = null; map = null; snapshotRevision = 0; return false;
			}
			projectionText = projection.Text; sourceText = projection.SourceText;
			maps.TryGetValue(key, out map);
			snapshotRevision = projection.Revision;
			return true;
		}
	}

	public bool IsCurrent(string documentUri, long snapshotRevision)
	{
		var key = Key(documentUri);
		lock (gate) return documents.TryGetValue(key, out var projection) && projection.Revision == snapshotRevision;
	}

	public void Close(string documentUri)
	{
		if (Uri.TryCreate(documentUri, UriKind.Absolute, out var uri) && uri.IsFile)
			lock (gate) { documents.Remove(uri.AbsoluteUri); maps.Remove(uri.AbsoluteUri); }
	}

	sealed record Projection(long Revision, string Checksum, string Text, string SourceText);
}
