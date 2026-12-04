using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using ICSharpCode.AspNetCore;
using Xunit;

namespace AspNetCore.Tests;

public sealed class ChromiumDevToolsEndpointTests
{
	/// <summary>Serves one canned JSON body and records the request line it received.</summary>
	sealed class DiscoveryServer : IDisposable
	{
		readonly HttpListener listener = new();
		readonly Task serving;

		public DiscoveryServer(string json)
		{
			using var reservation = new TcpListener(IPAddress.Loopback, 0);
			reservation.Start();
			var port = ((IPEndPoint)reservation.LocalEndpoint).Port;
			reservation.Stop();
			Endpoint = new Uri($"http://127.0.0.1:{port}");
			listener.Prefixes.Add($"http://127.0.0.1:{port}/");
			listener.Start();
			serving = Task.Run(async () => {
				var context = await listener.GetContextAsync();
				Request = context.Request.HttpMethod + " " + context.Request.RawUrl;
				var body = Encoding.UTF8.GetBytes(json);
				context.Response.ContentType = "application/json";
				await context.Response.OutputStream.WriteAsync(body);
				context.Response.Close();
			});
		}

		public Uri Endpoint { get; }
		public string Request { get; private set; }
		public void Dispose() => listener.Close();
	}

	[Fact]
	public async Task RejectsWebSocketVersionEndpoint()
	{
		await Assert.ThrowsAsync<ArgumentException>(() => ChromiumDevToolsEndpoint.GetBrowserWebSocketAsync(new Uri("ws://127.0.0.1:9222")));
	}

	[Fact]
	public async Task ReadsBrowserWebSocketFromVersionEndpoint()
	{
		using var server = new DiscoveryServer("{\"webSocketDebuggerUrl\":\"ws://127.0.0.1:9222/devtools/browser/abc\"}");
		var websocket = await ChromiumDevToolsEndpoint.GetBrowserWebSocketAsync(server.Endpoint, cancellationToken: TestContext.Current.CancellationToken);
		Assert.Equal("ws://127.0.0.1:9222/devtools/browser/abc", websocket.ToString());
		Assert.Equal("GET /json/version", server.Request);
	}

	[Fact]
	public async Task RejectsVersionResponseWithoutAWebSocketUri()
	{
		using var server = new DiscoveryServer("{\"webSocketDebuggerUrl\":\"http://127.0.0.1:9222/not-a-websocket\"}");
		await Assert.ThrowsAsync<InvalidOperationException>(() => ChromiumDevToolsEndpoint.GetBrowserWebSocketAsync(server.Endpoint, cancellationToken: TestContext.Current.CancellationToken));
	}

	[Fact]
	public async Task PicksFirstPageTargetAndSkipsOtherTargetTypes()
	{
		using var server = new DiscoveryServer("[{\"type\":\"service_worker\",\"webSocketDebuggerUrl\":\"ws://127.0.0.1:1/worker\"},{\"type\":\"page\",\"webSocketDebuggerUrl\":\"ws://127.0.0.1:1/page\"}]");
		var websocket = await ChromiumDevToolsEndpoint.GetPageWebSocketAsync(server.Endpoint, cancellationToken: TestContext.Current.CancellationToken);
		Assert.Equal("ws://127.0.0.1:1/page", websocket.ToString());
		Assert.Equal("GET /json/list", server.Request);
	}

	[Fact]
	public async Task CreatesPageWithPutAndEscapedUrl()
	{
		using var server = new DiscoveryServer("{\"webSocketDebuggerUrl\":\"ws://127.0.0.1:1/new\"}");
		var websocket = await ChromiumDevToolsEndpoint.CreatePageWebSocketAsync(server.Endpoint, "https://localhost:5001/a b", cancellationToken: TestContext.Current.CancellationToken);
		Assert.Equal("ws://127.0.0.1:1/new", websocket.ToString());
		Assert.Equal("PUT /json/new?" + Uri.EscapeDataString("https://localhost:5001/a b"), server.Request);
	}
}
