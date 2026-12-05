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

	/// <summary>Starts the browser and connects to its first page: the Runtime, Debugger and Page domains of that page.</summary>
	public static async Task<BlazorBrowserDebugRuntime> StartPageAsync(ProcessStartInfo browserStartInfo, Uri devToolsEndpoint, TimeSpan readinessTimeout, CancellationToken cancellationToken = default)
	{
		Validate(browserStartInfo, devToolsEndpoint, readinessTimeout);
		return await LaunchAsync(browserStartInfo, readinessTimeout, cancellationToken, async (httpClient, token) =>
			await BrowserDebugSession.ConnectAsync(await PageOrNewTabAsync(devToolsEndpoint, httpClient, token).ConfigureAwait(false), token).ConfigureAwait(false)).ConfigureAwait(false);
	}

	/// <summary>
	/// The first page of the browser. Some Chromium browsers (Arc) start without any page target: after a short wait one is created.
	/// </summary>
	static async Task<Uri> PageOrNewTabAsync(Uri devToolsEndpoint, HttpClient httpClient, CancellationToken cancellationToken)
	{
		var grace = DateTime.UtcNow + TimeSpan.FromSeconds(2);
		while (true) {
			try {
				return await ChromiumDevToolsEndpoint.GetPageWebSocketAsync(devToolsEndpoint, httpClient, cancellationToken).ConfigureAwait(false);
			} catch (InvalidOperationException) when (DateTime.UtcNow < grace) {
				await Task.Delay(100, cancellationToken).ConfigureAwait(false);
			} catch (InvalidOperationException) {
				return await ChromiumDevToolsEndpoint.CreatePageWebSocketAsync(devToolsEndpoint, "about:blank", httpClient, cancellationToken).ConfigureAwait(false);
			}
		}
	}

	/// <summary>Starts the browser and connects through the Blazor debug proxy named by the launch profile's inspect URI.</summary>
	public static async Task<BlazorBrowserDebugRuntime> StartBlazorAsync(ProcessStartInfo browserStartInfo, Uri devToolsEndpoint, AspNetCoreLaunchProfile profile, TimeSpan readinessTimeout, CancellationToken cancellationToken = default)
	{
		if (profile is null)
			throw new ArgumentNullException(nameof(profile));
		Validate(browserStartInfo, devToolsEndpoint, readinessTimeout);
		return await LaunchAsync(browserStartInfo, readinessTimeout, cancellationToken, async (httpClient, token) => {
			// The Blazor proxy debugs one page: {browserInspectUri} is the WebSocket of the page showing the app, not the browser's.
			var pageWebSocket = await WaitForPageAsync(devToolsEndpoint, httpClient, profile.GetBrowserUrl(), token).ConfigureAwait(false);
			if (!BlazorInspectUriResolver.TryResolve(profile, pageWebSocket, out var proxyWebSocket))
				throw new InvalidOperationException("The launch profile did not produce a valid Blazor proxy inspect URI.");
			return await BrowserDebugSession.ConnectAsync(proxyWebSocket, token).ConfigureAwait(false);
		}).ConfigureAwait(false);
	}

	/// <summary>Polls the browser's target list until a page showing <paramref name="appUrl"/> exists.</summary>
	static async Task<Uri> WaitForPageAsync(Uri devToolsEndpoint, HttpClient httpClient, string appUrl, CancellationToken cancellationToken)
	{
		// The page URL may gain a path or trailing slash; compare on the origin.
		var prefix = Uri.TryCreate(appUrl, UriKind.Absolute, out var url) ? url.GetLeftPart(UriPartial.Authority) : appUrl;
		while (true) {
			try {
				return await ChromiumDevToolsEndpoint.GetPageWebSocketAsync(devToolsEndpoint, httpClient, cancellationToken, prefix).ConfigureAwait(false);
			} catch (InvalidOperationException) {
				// The browser is up but the page is not listed yet.
				await Task.Delay(100, cancellationToken).ConfigureAwait(false);
			}
		}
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
