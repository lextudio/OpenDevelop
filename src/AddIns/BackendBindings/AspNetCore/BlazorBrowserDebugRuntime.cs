using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.AspNetCore;

/// <summary>Owns the browser process and CDP connection of one Blazor browser-debug session.</summary>
public sealed class BlazorBrowserDebugRuntime : IAsyncDisposable
{
	private readonly BlazorBrowserProcess browser;
	private Process proxy;

	private BlazorBrowserDebugRuntime(BlazorBrowserProcess browser, BrowserDebugSession session)
	{
		this.browser = browser;
		Session = session;
	}

	public BrowserDebugSession Session { get; }

	/// <summary>Completes when the DevTools connection ends, which is what closing the browser window does.</summary>
	public Task Closed => Session.Closed;

	/// <summary>How long one connect-and-enable attempt through the .NET debug proxy may take before it is retried.</summary>
	internal static TimeSpan ProxyAttemptTimeout = TimeSpan.FromSeconds(8);

	/// <summary>Launches the .NET 11 debug proxy alongside the browser and attaches to its page.</summary>
	public static async Task<BlazorBrowserDebugRuntime> StartDirectBlazorAsync(ProcessStartInfo browserStartInfo, Uri devToolsEndpoint, string dotnet, string proxyAssembly, TimeSpan readinessTimeout, CancellationToken cancellationToken = default)
	{
		Validate(browserStartInfo, devToolsEndpoint, readinessTimeout);
		var proxyPort = BrowserDebugPortAllocator.FindFreePort();
		var info = new ProcessStartInfo { FileName = dotnet, UseShellExecute = false, CreateNoWindow = true };
		info.Environment["DOTNET_ROOT"] = Path.GetDirectoryName(Path.GetFullPath(dotnet));
		info.Environment.Remove("DOTNET_HOST_PATH");
		info.Environment.Remove("MSBuildSDKsPath");
		info.ArgumentList.Add(proxyAssembly);
		info.ArgumentList.Add("--DevToolsUrl"); info.ArgumentList.Add(devToolsEndpoint.ToString());
		info.ArgumentList.Add("--DevToolsProxyPort"); info.ArgumentList.Add(proxyPort.ToString());
		info.ArgumentList.Add("--OwnerPid"); info.ArgumentList.Add(Environment.ProcessId.ToString());
		var proxy = Process.Start(info) ?? throw new InvalidOperationException("Unable to start the .NET browser debug proxy.");
		// The stage the readiness loop last reached, so a timeout says which side never answered.
		string stage = "waiting for the browser's page";
		try {
			var runtime = await LaunchAsync(browserStartInfo, readinessTimeout, cancellationToken, async (http, token) => {
				stage = "waiting for the browser's page";
				var page = await PageOrNewTabAsync(devToolsEndpoint, http, token).ConfigureAwait(false);
				if (proxy.HasExited) throw new InvalidOperationException("The .NET browser debug proxy exited before connecting.");
				stage = $"waiting for the .NET debug proxy on port {proxyPort}";
				using var response = await http.GetAsync($"http://127.0.0.1:{proxyPort}/json/version", token).ConfigureAwait(false);
				response.EnsureSuccessStatusCode();
				var address = new UriBuilder(page) { Host = "127.0.0.1", Port = proxyPort }.Uri;
				// One attempt may not hang the whole readiness window: a proxy that is still starting can accept the WebSocket and
				// leave the first command unanswered (seen when another project's dev server starts at the same time). Bound the
				// attempt; its cancellation is an OperationCanceledException the readiness loop retries on a fresh connection.
				using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
				attempt.CancelAfter(ProxyAttemptTimeout);
				stage = "connecting to the page through the .NET debug proxy";
				BrowserDebugSession session;
				try {
					session = await BrowserDebugSession.ConnectAsync(address, attempt.Token).ConfigureAwait(false);
				} catch (System.Net.WebSockets.WebSocketException ex) when (attempt.IsCancellationRequested && !token.IsCancellationRequested) {
					throw new OperationCanceledException("The .NET debug proxy did not complete the WebSocket handshake in time.", ex);
				}
				try {
					// The proxy installs its runtime bootstrap on the first CDP command. Page must be enabled
					// before navigation or Chromium does not run that bootstrap in the new document.
					stage = "enabling the Page domain through the .NET debug proxy";
					await session.Domains.EnablePageAsync(attempt.Token).ConfigureAwait(false);
					return session;
				} catch {
					await session.DisposeAsync().ConfigureAwait(false);
					throw;
				}
			}).ConfigureAwait(false);
			runtime.proxy = proxy;
			return runtime;
		} catch (TimeoutException ex) {
			StopProxy(proxy);
			throw new TimeoutException(ex.Message + " Last step: " + stage + ".", ex.InnerException);
		} catch {
			StopProxy(proxy);
			throw;
		}
	}

	static void StopProxy(Process process)
	{
		try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
		catch (InvalidOperationException) { }
		finally { process.Dispose(); }
	}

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
		if (ChromiumExecutableLocator.WhyItCannotStart(browserStartInfo.FileName) is { } reason)
			throw new InvalidOperationException(reason);
		var browser = BlazorBrowserProcess.Start(browserStartInfo);
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(readinessTimeout);
		try {
			using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(1) };
			while (true) {
				if (browser.FailureExitCode is { } exitCode)
					throw new InvalidOperationException($"The browser {browserStartInfo.FileName} exited with code {exitCode} before it accepted a DevTools connection. Run it from a terminal to see why.");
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
		finally {
			try { await browser.DisposeAsync().ConfigureAwait(false); }
			finally { if (proxy != null) StopProxy(proxy); }
		}
	}
}
