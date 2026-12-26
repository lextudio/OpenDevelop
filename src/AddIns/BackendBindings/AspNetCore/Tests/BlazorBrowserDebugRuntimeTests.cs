using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.AspNetCore;
using Xunit;

namespace AspNetCore.Tests;

public sealed class BlazorBrowserDebugRuntimeTests
{
	/// <summary>Plays Chromium's discovery endpoint and a Blazor debug proxy on one loopback port.</summary>
	sealed class FakeBrowserServer : IDisposable
	{
		readonly HttpListener listener = new();
		readonly CancellationTokenSource stop = new();
		readonly Task serving;

		public FakeBrowserServer()
		{
			using var reservation = new TcpListener(IPAddress.Loopback, 0);
			reservation.Start();
			Port = ((IPEndPoint)reservation.LocalEndpoint).Port;
			reservation.Stop();
			listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
			listener.Start();
			serving = Task.Run(async () => {
				while (!stop.IsCancellationRequested) {
					HttpListenerContext context;
					try { context = await listener.GetContextAsync(); }
					catch (Exception) { return; }
					_ = Task.Run(() => HandleAsync(context));
				}
			});
		}

		public int Port { get; }
		public Uri Http => new($"http://127.0.0.1:{Port}");
		public ConcurrentQueue<string> ProxyRequests { get; } = new();
		/// <summary>When set, a proxy WebSocket request is received but the upgrade is never answered.</summary>
		public bool StallProxy { get; init; }
		/// <summary>How many times /json/list answers with no app page before it appears (the browser is up, the page is still loading).</summary>
		public int EmptyListings { get; init; }
		/// <summary>The address of a page listed last, such as the one the browser was started on.</summary>
		public string LastPage { get; init; }
		int listings;

		async Task HandleAsync(HttpListenerContext context)
		{
			try {
				if (context.Request.IsWebSocketRequest) {
					ProxyRequests.Enqueue(context.Request.RawUrl);
					if (StallProxy) {
						try { await Task.Delay(Timeout.Infinite, stop.Token); } catch (OperationCanceledException) { }
						return;
					}
					using var socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
					var buffer = new byte[16];
					try { await socket.ReceiveAsync(new ArraySegment<byte>(buffer), stop.Token); } catch (Exception) { }
					return;
				}
				// /json/list: an extension page and another tab precede the app's page, which is the one the proxy must be given.
				var body = Encoding.UTF8.GetBytes(context.Request.Url!.AbsolutePath == "/json/list"
					? (Interlocked.Increment(ref listings) <= EmptyListings
						? "[]"
						: $"[{{\"type\":\"service_worker\",\"url\":\"http://127.0.0.1:{Port}/sw.js\",\"webSocketDebuggerUrl\":\"ws://127.0.0.1:{Port}/devtools/page/worker\"}},"
							+ $"{{\"type\":\"page\",\"url\":\"https://example.com/\",\"webSocketDebuggerUrl\":\"ws://127.0.0.1:{Port}/devtools/page/other\"}},"
							+ $"{{\"type\":\"page\",\"url\":\"http://127.0.0.1:{Port}/counter\",\"webSocketDebuggerUrl\":\"ws://127.0.0.1:{Port}/devtools/page/app\"}}"
							+ (LastPage == null ? "]" : $",{{\"type\":\"page\",\"url\":\"{LastPage}\",\"webSocketDebuggerUrl\":\"ws://127.0.0.1:{Port}/devtools/page/last\"}}]"))
					: $"{{\"webSocketDebuggerUrl\":\"ws://127.0.0.1:{Port}/devtools/browser/fake\"}}");
				context.Response.ContentType = "application/json";
				await context.Response.OutputStream.WriteAsync(body);
				context.Response.Close();
			} catch (Exception) { }
		}

		public void Dispose()
		{
			stop.Cancel();
			listener.Close();
		}
	}

	/// <summary>A stand-in browser that records its pid (the shell execs sleep, so the pid stays the same).</summary>
	sealed class FakeBrowserProcess : IDisposable
	{
		readonly string pidFile = Path.Combine(Path.GetTempPath(), "OpenDevelop-fake-browser-" + Guid.NewGuid().ToString("N") + ".pid");

		public FakeBrowserProcess()
		{
			Assert.SkipWhen(OperatingSystem.IsWindows(), "Uses /bin/sh and sleep as the stand-in browser.");
			StartInfo = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
			StartInfo.ArgumentList.Add("-c");
			StartInfo.ArgumentList.Add($"echo $$ > '{pidFile}'; exec sleep 60");
		}

		public ProcessStartInfo StartInfo { get; }

		/// <summary>Asserts the stand-in browser was started and is no longer running.</summary>
		public void AssertStopped()
		{
			Assert.True(SpinWait.SpinUntil(() => File.Exists(pidFile) && new FileInfo(pidFile).Length > 0, TimeSpan.FromSeconds(10)), "the stand-in browser never started");
			var pid = int.Parse(File.ReadAllText(pidFile).Trim());
			Assert.True(SpinWait.SpinUntil(() => !IsRunning(pid), TimeSpan.FromSeconds(10)), "the stand-in browser is still running");
		}

		static bool IsRunning(int pid)
		{
			try {
				using var process = Process.GetProcessById(pid);
				return !process.HasExited;
			} catch (ArgumentException) {
				return false;
			}
		}

		public void Dispose() { try { File.Delete(pidFile); } catch (IOException) { } }
	}

	static AspNetCoreLaunchProfile BlazorProfile(int port)
	{
		var directory = Path.Combine(Path.GetTempPath(), "OpenDevelop-runtime-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(Path.Combine(directory, "Properties"));
		try {
			File.WriteAllText(Path.Combine(directory, "Properties", "launchSettings.json"),
				$"{{\"profiles\":{{\"Client\":{{\"commandName\":\"Project\",\"applicationUrl\":\"http://127.0.0.1:{port}\",\"inspectUri\":\"{{wsProtocol}}://{{url.hostname}}:{{url.port}}/proxy?browser={{browserInspectUri}}\"}}}}}}");
			var provider = new AspNetCoreLaunchProfileProvider(directory, "Client");
			provider.LoadLaunchSettings();
			return provider.GetProfile("Client");
		} finally {
			Directory.Delete(directory, recursive: true);
		}
	}

	[Fact]
	public async Task ConnectsToTheBrowserEndpointAndStopsTheBrowserOnDispose()
	{
		using var server = new FakeBrowserServer();
		using var browser = new FakeBrowserProcess();
		var runtime = await BlazorBrowserDebugRuntime.StartAsync(browser.StartInfo, server.Http, TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
		Assert.NotNull(runtime.Session);
		Assert.Equal("/devtools/browser/fake", Single(server.ProxyRequests));
		await runtime.DisposeAsync();
		browser.AssertStopped();
	}

	[Fact]
	public async Task BlazorStartConnectsThroughTheProfileProxyWithThePageEndpoint()
	{
		// The Blazor proxy debugs one page, so {browserInspectUri} must be the app page's WebSocket and not the browser's, and it must
		// wait for that page to be listed.
		using var server = new FakeBrowserServer { EmptyListings = 3 };
		using var browser = new FakeBrowserProcess();
		var runtime = await BlazorBrowserDebugRuntime.StartBlazorAsync(browser.StartInfo, server.Http, BlazorProfile(server.Port), TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
		Assert.NotNull(runtime.Session);
		Assert.Equal($"/proxy?browser=ws://127.0.0.1:{server.Port}/devtools/page/app", Single(server.ProxyRequests));
		await runtime.DisposeAsync();
		browser.AssertStopped();
	}

	[Fact]
	public async Task BlazorStartTimesOutAndKillsTheBrowserWhenTheAppPageNeverAppears()
	{
		using var server = new FakeBrowserServer { EmptyListings = int.MaxValue };
		using var browser = new FakeBrowserProcess();
		await Assert.ThrowsAsync<TimeoutException>(() => BlazorBrowserDebugRuntime.StartBlazorAsync(browser.StartInfo, server.Http, BlazorProfile(server.Port), TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
		Assert.Empty(server.ProxyRequests);
		browser.AssertStopped();
	}

	[Fact]
	public async Task ConnectsToTheBlankPageNotToADialogOfTheBrowserListedBeforeIt()
	{
		using var server = new FakeBrowserServer { LastPage = "about:blank" };
		using var browser = new FakeBrowserProcess();
		await using (await BlazorBrowserDebugRuntime.StartPageAsync(browser.StartInfo, server.Http, TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken))
			Assert.Equal("/devtools/page/last", Assert.Single(server.ProxyRequests));
	}

	[Fact]
	public async Task OnlyAPageOnTheAppsOriginQualifiesNotOneWhosePortMerelySharesThePrefix()
	{
		using var server = new FakeBrowserServer();
		var http = server.Http;
		var shorterPort = $"http://127.0.0.1:{server.Port / 10}"; // 5123 is a string prefix of 51234 but another origin
		var found = await ChromiumDevToolsEndpoint.GetPageWebSocketAsync(http, urlPrefix: $"http://127.0.0.1:{server.Port}/", cancellationToken: TestContext.Current.CancellationToken);
		Assert.Equal($"/devtools/page/app", found.AbsolutePath);
		await Assert.ThrowsAsync<InvalidOperationException>(() => ChromiumDevToolsEndpoint.GetPageWebSocketAsync(http, urlPrefix: shorterPort, cancellationToken: TestContext.Current.CancellationToken));
	}

	[Fact]
	public async Task ClosedCompletesWhenTheBrowserSideConnectionEnds()
	{
		var server = new FakeBrowserServer();
		using var browser = new FakeBrowserProcess();
		var runtime = await BlazorBrowserDebugRuntime.StartAsync(browser.StartInfo, server.Http, TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
		Assert.False(runtime.Closed.IsCompleted);
		server.Dispose(); // what closing the browser window does to the DevTools connection
		await runtime.Closed.WaitAsync(TimeSpan.FromSeconds(10));
		await runtime.DisposeAsync();
		browser.AssertStopped();
	}

	[Fact]
	public async Task TimesOutAndKillsTheBrowserWhenTheEndpointNeverAnswers()
	{
		using var browser = new FakeBrowserProcess();
		var started = Stopwatch.StartNew();
		await Assert.ThrowsAsync<TimeoutException>(() =>
			BlazorBrowserDebugRuntime.StartAsync(browser.StartInfo, new Uri($"http://127.0.0.1:{FreePort()}"), TimeSpan.FromMilliseconds(600), TestContext.Current.CancellationToken));
		Assert.True(started.Elapsed < TimeSpan.FromSeconds(10));
		browser.AssertStopped();
	}

	[Fact]
	public async Task ABrowserThatExitsWithAnErrorIsReportedAtOnce()
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "Uses /bin/sh as the stand-in browser.");
		var browser = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, ArgumentList = { "-c", "exit 7" } };
		var started = Stopwatch.StartNew();
		var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
			BlazorBrowserDebugRuntime.StartAsync(browser, new Uri($"http://127.0.0.1:{FreePort()}"), TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
		Assert.Contains("/bin/sh exited with code 7", error.Message);
		Assert.True(started.Elapsed < TimeSpan.FromSeconds(10));
	}

	[Fact]
	public async Task TimesOutAndKillsTheBrowserWhenTheWebSocketHandshakeStalls()
	{
		using var server = new FakeBrowserServer { StallProxy = true };
		using var browser = new FakeBrowserProcess();
		var started = Stopwatch.StartNew();
		await Assert.ThrowsAsync<TimeoutException>(() =>
			BlazorBrowserDebugRuntime.StartAsync(browser.StartInfo, server.Http, TimeSpan.FromMilliseconds(800), TestContext.Current.CancellationToken));
		Assert.True(started.Elapsed < TimeSpan.FromSeconds(10));
		Assert.Single(server.ProxyRequests);
		browser.AssertStopped();
	}

	[Fact]
	public async Task CallerCancellationStopsStartupAndKillsTheBrowser()
	{
		using var browser = new FakeBrowserProcess();
		using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
			BlazorBrowserDebugRuntime.StartAsync(browser.StartInfo, new Uri($"http://127.0.0.1:{FreePort()}"), TimeSpan.FromSeconds(30), cancellation.Token));
		browser.AssertStopped();
	}

	[Fact]
	public async Task ValidatesArguments()
	{
		var info = new ProcessStartInfo("/bin/sleep");
		var endpoint = new Uri("http://127.0.0.1:1");
		await Assert.ThrowsAsync<ArgumentNullException>(() => BlazorBrowserDebugRuntime.StartAsync(null, endpoint, TimeSpan.FromSeconds(1)));
		await Assert.ThrowsAsync<ArgumentNullException>(() => BlazorBrowserDebugRuntime.StartAsync(info, null, TimeSpan.FromSeconds(1)));
		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => BlazorBrowserDebugRuntime.StartAsync(info, endpoint, TimeSpan.Zero));
		await Assert.ThrowsAsync<ArgumentNullException>(() => BlazorBrowserDebugRuntime.StartBlazorAsync(info, endpoint, null, TimeSpan.FromSeconds(1)));
	}

	static int FreePort()
	{
		using var reservation = new TcpListener(IPAddress.Loopback, 0);
		reservation.Start();
		return ((IPEndPoint)reservation.LocalEndpoint).Port;
	}

	static string Single(ConcurrentQueue<string> requests)
	{
		Assert.True(SpinWait.SpinUntil(() => !requests.IsEmpty, TimeSpan.FromSeconds(10)));
		Assert.True(requests.TryPeek(out var first));
		return first;
	}
}
