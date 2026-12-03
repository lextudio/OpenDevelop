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

	public void Update(string documentUri, string checksum, string text)
	{
		if (string.IsNullOrWhiteSpace(documentUri)) throw new ArgumentException("A document URI is required.", nameof(documentUri));
		if (!Uri.TryCreate(documentUri, UriKind.Absolute, out var uri) || !uri.IsFile)
			throw new ArgumentException("The document URI must identify a local file.", nameof(documentUri));
		if (string.IsNullOrWhiteSpace(checksum)) throw new ArgumentException("A checksum is required.", nameof(checksum));
		if (text == null) throw new ArgumentNullException(nameof(text));
		lock (gate) documents[uri.AbsoluteUri] = new Projection(checksum, text);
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

	public void Close(string documentUri)
	{
		if (Uri.TryCreate(documentUri, UriKind.Absolute, out var uri) && uri.IsFile)
			lock (gate) documents.Remove(uri.AbsoluteUri);
	}

	sealed record Projection(string Checksum, string Text);
}
