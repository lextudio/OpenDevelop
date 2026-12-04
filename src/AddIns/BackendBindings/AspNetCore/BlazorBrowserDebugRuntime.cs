using System;
using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.AspNetCore;

/// <summary>Owns the browser process and CDP connection of one Blazor browser-debug session.</summary>
public sealed class BlazorBrowserDebugRuntime : IAsyncDisposable
{
	private readonly BlazorBrowserProcess browser;

	private BlazorBrowserDebugRuntime(BlazorBrowserProcess browser, BrowserDebugSession session)
	{
		this.browser = browser;
		Session = session;
	}

	public BrowserDebugSession Session { get; }

	/// <summary>Completes when the DevTools connection ends, which is what closing the browser window does.</summary>
	public Task Closed => Session.Closed;

	/// <summary>Starts the browser and connects to its browser-level DevTools endpoint.</summary>
	public static async Task<BlazorBrowserDebugRuntime> StartAsync(ProcessStartInfo browserStartInfo, Uri devToolsEndpoint, TimeSpan readinessTimeout, CancellationToken cancellationToken = default)
	{
		Validate(browserStartInfo, devToolsEndpoint, readinessTimeout);
		return await LaunchAsync(browserStartInfo, readinessTimeout, cancellationToken,
			(httpClient, token) => BrowserDebugSession.ConnectViaDevToolsAsync(devToolsEndpoint, httpClient, token)).ConfigureAwait(false);
	}

	/// <summary>Starts the browser and connects through the Blazor debug proxy named by the launch profile's inspect URI.</summary>
	public static async Task<BlazorBrowserDebugRuntime> StartBlazorAsync(ProcessStartInfo browserStartInfo, Uri devToolsEndpoint, AspNetCoreLaunchProfile profile, TimeSpan readinessTimeout, CancellationToken cancellationToken = default)
	{
		if (profile is null)
			throw new ArgumentNullException(nameof(profile));
		Validate(browserStartInfo, devToolsEndpoint, readinessTimeout);
		return await LaunchAsync(browserStartInfo, readinessTimeout, cancellationToken, async (httpClient, token) => {
			var browserWebSocket = await ChromiumDevToolsEndpoint.GetBrowserWebSocketAsync(devToolsEndpoint, httpClient, token).ConfigureAwait(false);
			if (!BlazorInspectUriResolver.TryResolve(profile, browserWebSocket, out var proxyWebSocket))
				throw new InvalidOperationException("The launch profile did not produce a valid Blazor proxy inspect URI.");
			return await BrowserDebugSession.ConnectAsync(proxyWebSocket, token).ConfigureAwait(false);
		}).ConfigureAwait(false);
	}

	static void Validate(ProcessStartInfo browserStartInfo, Uri devToolsEndpoint, TimeSpan readinessTimeout)
	{
		if (browserStartInfo is null)
			throw new ArgumentNullException(nameof(browserStartInfo));
		if (devToolsEndpoint is null)
			throw new ArgumentNullException(nameof(devToolsEndpoint));
		if (readinessTimeout <= TimeSpan.Zero)
			throw new ArgumentOutOfRangeException(nameof(readinessTimeout));
	}

	/// <summary>
	/// Starts the browser, then retries <paramref name="connect"/> until the DevTools endpoint answers. The whole readiness window,
	/// including a WebSocket handshake that never completes, is bounded by <paramref name="readinessTimeout"/>; on any failure the browser is killed.
	/// </summary>
	static async Task<BlazorBrowserDebugRuntime> LaunchAsync(ProcessStartInfo browserStartInfo, TimeSpan readinessTimeout, CancellationToken cancellationToken,
		Func<HttpClient, CancellationToken, Task<BrowserDebugSession>> connect)
	{
		var browser = BlazorBrowserProcess.Start(browserStartInfo);
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(readinessTimeout);
		try {
			using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(1) };
			while (true) {
				try {
					var session = await connect(httpClient, timeout.Token).ConfigureAwait(false);
					return new BlazorBrowserDebugRuntime(browser, session);
				} catch (HttpRequestException) when (!timeout.IsCancellationRequested) {
					await Task.Delay(100, timeout.Token).ConfigureAwait(false);
				} catch (OperationCanceledException) when (!timeout.IsCancellationRequested) {
					// HttpClient's own one-second timeout: the endpoint is not answering yet.
					await Task.Delay(100, timeout.Token).ConfigureAwait(false);
				}
			}
		} catch (Exception ex) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested) {
			await browser.DisposeAsync().ConfigureAwait(false);
			throw new TimeoutException($"The browser did not accept a DevTools connection within {readinessTimeout}.", ex);
		} catch {
			await browser.DisposeAsync().ConfigureAwait(false);
			throw;
		}
	}

	public async ValueTask DisposeAsync()
	{
		try { await Session.DisposeAsync().ConfigureAwait(false); }
		finally { await browser.DisposeAsync().ConfigureAwait(false); }
	}
}
