using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.AspNetCore;

/// <summary>Resolves Chromium DevTools WebSocket endpoints from the browser's HTTP discovery endpoints.</summary>
public static class ChromiumDevToolsEndpoint
{
	/// <summary>Returns the browser-level WebSocket from <c>/json/version</c>.</summary>
	public static Task<Uri> GetBrowserWebSocketAsync(Uri httpEndpoint, HttpClient client = null, CancellationToken cancellationToken = default) =>
		RequestAsync(httpEndpoint, HttpMethod.Get, "/json/version", client, WebSocketOf,
			"Chromium did not return a valid webSocketDebuggerUrl.", cancellationToken);

	/// <summary>
	/// Returns the first page target WebSocket, suitable for Page/Runtime/Debugger domains. With <paramref name="urlPrefix"/> only a page
	/// currently showing a URL on the same origin (scheme, host, port) as it qualifies (extension pages and other tabs do not).
	/// </summary>
	public static Task<Uri> GetPageWebSocketAsync(Uri httpEndpoint, HttpClient client = null, CancellationToken cancellationToken = default, string urlPrefix = null) =>
		RequestAsync(httpEndpoint, HttpMethod.Get, "/json/list", client, targets => {
			if (targets.ValueKind != JsonValueKind.Array)
				return null;
			foreach (var target in targets.EnumerateArray()) {
				if (target.ValueKind == JsonValueKind.Object && target.TryGetProperty("type", out var type) && type.GetString() != "page")
					continue;
				if (!string.IsNullOrEmpty(urlPrefix)
					&& !(target.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String && IsUnder(url.GetString()!, urlPrefix)))
					continue;
				if (WebSocketOf(target) is { } websocket)
					return websocket;
			}
			return null;
		}, "Chromium did not return a page target WebSocket.", cancellationToken);

	/// <summary>Opens a new page target at <paramref name="url"/> and returns its WebSocket.</summary>
	public static Task<Uri> CreatePageWebSocketAsync(Uri httpEndpoint, string url = "about:blank", HttpClient client = null, CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrWhiteSpace(url))
			throw new ArgumentException("A page URL is required.", nameof(url));
		return RequestAsync(httpEndpoint, HttpMethod.Put, "/json/new?" + Uri.EscapeDataString(url), client, WebSocketOf,
			"Chromium did not return a page target WebSocket.", cancellationToken);
	}

	static async Task<Uri> RequestAsync(Uri httpEndpoint, HttpMethod method, string pathAndQuery, HttpClient client,
		Func<JsonElement, Uri> select, string failureMessage, CancellationToken cancellationToken)
	{
		if (httpEndpoint is null)
			throw new ArgumentNullException(nameof(httpEndpoint));
		if (!string.Equals(httpEndpoint.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
			&& !string.Equals(httpEndpoint.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
			throw new ArgumentException("The DevTools endpoint must use http or https.", nameof(httpEndpoint));
		var ownsClient = client is null;
		client ??= new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
		try {
			using var request = new HttpRequestMessage(method, new Uri(httpEndpoint, pathAndQuery));
			using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
			response.EnsureSuccessStatusCode();
			using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false));
			return select(document.RootElement) ?? throw new InvalidOperationException(failureMessage);
		} finally {
			if (ownsClient)
				client.Dispose();
		}
	}

	/// <summary>
	/// Whether <paramref name="url"/> is on the origin (scheme, host and port) of <paramref name="origin"/>. A plain string prefix would
	/// let port 5000 match a page on port 50001.
	/// </summary>
	static bool IsUnder(string url, string origin)
	{
		if (!Uri.TryCreate(origin, UriKind.Absolute, out var expected))
			return url.StartsWith(origin, StringComparison.OrdinalIgnoreCase);
		return Uri.TryCreate(url, UriKind.Absolute, out var actual)
			&& string.Equals(actual.Scheme, expected.Scheme, StringComparison.OrdinalIgnoreCase)
			&& string.Equals(actual.Host, expected.Host, StringComparison.OrdinalIgnoreCase)
			&& actual.Port == expected.Port;
	}

	/// <summary>The <c>webSocketDebuggerUrl</c> of a target object when it is an absolute ws/wss URI, otherwise null.</summary>
	static Uri WebSocketOf(JsonElement target) =>
		target.ValueKind == JsonValueKind.Object
			&& target.TryGetProperty("webSocketDebuggerUrl", out var value) && value.ValueKind == JsonValueKind.String
			&& Uri.TryCreate(value.GetString(), UriKind.Absolute, out var websocket)
			&& (string.Equals(websocket.Scheme, "ws", StringComparison.OrdinalIgnoreCase) || string.Equals(websocket.Scheme, "wss", StringComparison.OrdinalIgnoreCase))
				? websocket
				: null;
}
