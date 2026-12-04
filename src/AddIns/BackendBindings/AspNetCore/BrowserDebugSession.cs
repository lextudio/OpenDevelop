using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.AspNetCore;

/// <summary>Host-facing Blazor browser-debug session without a Node dependency.</summary>
public sealed class BrowserDebugSession : IAsyncDisposable
{
	private readonly BrowserCdpClient client;

	private BrowserDebugSession(BrowserCdpClient client)
	{
		this.client = client;
		Domains = new BrowserCdpDomains(client);
		client.EventReceived += OnEvent;
	}

	public BrowserCdpDomains Domains { get; }

	/// <summary>Completes when the connection ends, for example because the user closed the browser.</summary>
	public Task Closed => client.Closed;
	public event Action<string, JsonElement> EventReceived;

	void OnEvent(JsonElement message)
	{
		if (!message.TryGetProperty("method", out var method) || method.ValueKind != JsonValueKind.String) return;
		var parameters = message.TryGetProperty("params", out var value) ? value : JsonSerializer.SerializeToElement<object>(null);
		EventReceived?.Invoke(method.GetString()!, parameters.Clone());
	}

	public static async Task<BrowserDebugSession> ConnectAsync(Uri inspectUri, CancellationToken cancellationToken = default)
	{
		if (inspectUri is null)
			throw new ArgumentNullException(nameof(inspectUri));
		if (!string.Equals(inspectUri.Scheme, "ws", StringComparison.OrdinalIgnoreCase)
			&& !string.Equals(inspectUri.Scheme, "wss", StringComparison.OrdinalIgnoreCase))
			throw new ArgumentException("The inspect URI must use the ws or wss scheme.", nameof(inspectUri));
		var client = new BrowserCdpClient();
		try {
			await client.ConnectAsync(inspectUri, cancellationToken).ConfigureAwait(false);
			return new BrowserDebugSession(client);
		} catch {
			await client.DisposeAsync().ConfigureAwait(false);
			throw;
		}
	}

	public static async Task<BrowserDebugSession> ConnectViaDevToolsAsync(Uri devToolsHttpEndpoint, HttpClient httpClient = null, CancellationToken cancellationToken = default)
	{
		if (devToolsHttpEndpoint is null)
			throw new ArgumentNullException(nameof(devToolsHttpEndpoint));
		var websocket = await ChromiumDevToolsEndpoint.GetBrowserWebSocketAsync(devToolsHttpEndpoint, httpClient, cancellationToken).ConfigureAwait(false);
		return await ConnectAsync(websocket, cancellationToken).ConfigureAwait(false);
	}

	public static async Task<BrowserDebugSession> ConnectViaPageAsync(Uri devToolsHttpEndpoint, HttpClient httpClient = null, CancellationToken cancellationToken = default)
	{
		var websocket = await ChromiumDevToolsEndpoint.GetPageWebSocketAsync(devToolsHttpEndpoint, httpClient, cancellationToken).ConfigureAwait(false);
		return await ConnectAsync(websocket, cancellationToken).ConfigureAwait(false);
	}

	public static async Task<BrowserDebugSession> CreatePageViaDevToolsAsync(Uri devToolsHttpEndpoint, string url = "about:blank", HttpClient httpClient = null, CancellationToken cancellationToken = default)
	{
		var websocket = await ChromiumDevToolsEndpoint.CreatePageWebSocketAsync(devToolsHttpEndpoint, url, httpClient, cancellationToken).ConfigureAwait(false);
		return await ConnectAsync(websocket, cancellationToken).ConfigureAwait(false);
	}

	public ValueTask DisposeAsync() => client.DisposeAsync();
}
