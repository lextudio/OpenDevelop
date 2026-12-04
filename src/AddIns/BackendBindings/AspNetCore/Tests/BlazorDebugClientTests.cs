using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.AspNetCore;
using Xunit;
using static AspNetCore.Tests.CdpWire;

namespace AspNetCore.Tests;

public sealed class BlazorDebugClientTests
{
	/// <summary>A Blazor debug proxy stand-in: answers every command, records it, and pushes events on request.</summary>
	sealed class FakeProxy : IDisposable
	{
		readonly WebSocketServer server;
		readonly TaskCompletionSource<WebSocket> connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
		readonly SemaphoreSlim sendGate = new(1, 1);
		int breakpoints;

		public FakeProxy()
		{
			server = new WebSocketServer(async socket => {
				connected.SetResult(socket);
				try {
					while (socket.State == WebSocketState.Open) {
						var request = await ReceiveRequestAsync(socket);
						var method = request.GetProperty("method").GetString()!;
						Commands.Enqueue((method, request.TryGetProperty("params", out var p) ? p.Clone() : default));
						var result = method == "Debugger.setBreakpointByUrl" ? $"{{\"breakpointId\":\"bp-{Interlocked.Increment(ref breakpoints)}\",\"locations\":[]}}" : "{}";
						await SendAsync(socket, $"{{\"id\":{request.GetProperty("id").GetInt32()},\"result\":{result}}}");
					}
				} catch (Exception) when (socket.State != WebSocketState.Open) { }
				// Answer the client's close frame so its disposal does not wait out the close-handshake timeout.
				if (socket.State == WebSocketState.CloseReceived)
					await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
			});
		}

		public Uri Endpoint => server.Endpoint;
		public ConcurrentQueue<(string Method, JsonElement Params)> Commands { get; } = new();

		async Task SendAsync(WebSocket socket, string json)
		{
			await sendGate.WaitAsync();
			try { await SendTextAsync(socket, json); } finally { sendGate.Release(); }
		}

		public async Task PushAsync(string json) => await SendAsync(await connected.Task, json);
		public void Dispose() => server.Dispose();
	}

	static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

	static async Task<(FakeProxy Proxy, BrowserDebugSession Session, BlazorDebugClient Client)> AttachAsync()
	{
		var proxy = new FakeProxy();
		var session = await BrowserDebugSession.ConnectAsync(proxy.Endpoint, TestContext.Current.CancellationToken);
		var client = await BlazorDebugClient.AttachAsync(session, TestContext.Current.CancellationToken).WaitAsync(Wait);
		return (proxy, session, client);
	}

	static string PausedAt(string managedUrl, int line, int column) => $$$"""
		{"method":"Debugger.paused","params":{"callFrames":[
		  {"functionName":"$func1","url":"","location":{"scriptId":"15","lineNumber":0,"columnNumber":478351}},
		  {"functionName":"IncrementCount","url":"{{{managedUrl}}}","location":{"scriptId":"dotnet://1_2","lineNumber":{{{line}}},"columnNumber":{{{column}}}}}
		],"reason":"other"}}
		""";

	[Fact]
	public async Task PausedFramesAndInspectionCommandsUseProxyIdentifiers()
	{
		var (proxy, session, client) = await AttachAsync();
		using var _ = proxy;
		await using var __ = session;
		await using var ___ = client;
		await proxy.PushAsync("""{"method":"Debugger.paused","params":{"callFrames":[{"callFrameId":"frame-7","functionName":"Run","url":"file:///tmp/Run.razor","location":{"lineNumber":2,"columnNumber":3},"scopeChain":[{"type":"local","object":{"objectId":"scope-4"}}]}]}}""");
		await client.StepOverAsync(TestContext.Current.CancellationToken).WaitAsync(Wait);
		Assert.Equal("frame-7", client.GetPausedCallFrames()[0].GetProperty("callFrameId").GetString());
		var pauseVersion = client.PauseVersion;
		await client.EvaluateOnCallFrameAsync("frame-7", "counter", TestContext.Current.CancellationToken);
		await client.GetPropertiesAsync("scope-4", TestContext.Current.CancellationToken);
		var commands = proxy.Commands.ToArray();
		var evaluate = Assert.Single(commands.Where(c => c.Method == "Debugger.evaluateOnCallFrame"));
		Assert.Equal("frame-7", evaluate.Params.GetProperty("callFrameId").GetString());
		Assert.Equal("counter", evaluate.Params.GetProperty("expression").GetString());
		var properties = Assert.Single(commands.Where(c => c.Method == "Runtime.getProperties"));
		Assert.Equal("scope-4", properties.Params.GetProperty("objectId").GetString());
		await proxy.PushAsync("""{"method":"Debugger.resumed","params":{}}""");
		await client.StepOverAsync(TestContext.Current.CancellationToken).WaitAsync(Wait);
		Assert.Empty(client.GetPausedCallFrames().EnumerateArray());
		Assert.True(client.PauseVersion > pauseVersion);
	}

	[Fact]
	public async Task AttachEnablesTheRuntimeAndDebuggerDomains()
	{
		var (proxy, session, client) = await AttachAsync();
		using var _ = proxy;
		await using var __ = session;
		await using var ___ = client;
		Assert.Equal(new[] { "Runtime.enable", "Debugger.enable" }, proxy.Commands.Select(c => c.Method));
		Assert.False(client.IsPaused);
	}

	[Fact]
	public async Task BreakpointsAreSetByUrlPatternWithZeroBasedLinesAndReplacedPerFile()
	{
		var (proxy, session, client) = await AttachAsync();
		using var _ = proxy;
		await using var __ = session;
		await using var ___ = client;
		var file = TestPath("Pages", "Counter.razor");

		await client.SetBreakpointsAsync(file, new[] { 16, 20, 16, 0 }, TestContext.Current.CancellationToken);
		var set = proxy.Commands.Where(c => c.Method == "Debugger.setBreakpointByUrl").ToList();
		Assert.Equal(new[] { 15, 19 }, set.Select(c => c.Params.GetProperty("lineNumber").GetInt32()));
		var pattern = set[0].Params.GetProperty("urlRegex").GetString()!;
		Assert.Matches(pattern, new Uri(file).AbsoluteUri);

		await client.SetBreakpointsAsync(file, new[] { 3 }, TestContext.Current.CancellationToken);
		var removed = proxy.Commands.Where(c => c.Method == "Debugger.removeBreakpoint").Select(c => c.Params.GetProperty("breakpointId").GetString()).ToList();
		Assert.Equal(new[] { "bp-1", "bp-2" }, removed);
		Assert.Equal(3, proxy.Commands.Count(c => c.Method == "Debugger.setBreakpointByUrl"));

		await client.SetBreakpointsAsync(file, Array.Empty<int>(), TestContext.Current.CancellationToken);
		Assert.Equal(3, proxy.Commands.Count(c => c.Method == "Debugger.removeBreakpoint"));
		Assert.Equal(3, proxy.Commands.Count(c => c.Method == "Debugger.setBreakpointByUrl"));
	}

	[Theory]
	[InlineData("/work/App/Pages/Counter.razor", "file:///work/App/Pages/Counter.razor", true)]
	[InlineData("/work/My App/Pages/Counter.razor", "file:///work/My%20App/Pages/Counter.razor", true)]
	[InlineData("/work/My App/Pages/Counter.razor", "file:///work/My App/Pages/Counter.razor", true)]
	[InlineData("C:\\Work\\App\\Counter.razor", "file:///c:/work/app/Counter.razor", true)]
	[InlineData("/work/App/Pages/Counter.razor", "file:///work/Other/Pages/Counter.razor", false)]
	[InlineData("/work/App/Counter.razor", "file:///work/App/OtherCounter.razor", false)]
	[InlineData("/work/App/Counter.razor", "file:///work/App/Counter.razor.cs", false)]
	public void TheUrlPatternAnchorsTheWholePath(string file, string url, bool matches)
	{
		Assert.Equal(matches, Regex.IsMatch(url, BlazorDebugClient.SourceUrlPattern(file)));
	}

	[Fact]
	public async Task AManagedPauseIsReportedInOneBasedPositionsSkippingNonManagedFrames()
	{
		var (proxy, session, client) = await AttachAsync();
		using var _ = proxy;
		await using var __ = session;
		await using var ___ = client;
		var paused = new TaskCompletionSource<BlazorPauseLocation>(TaskCreationOptions.RunContinuationsAsynchronously);
		client.Paused += location => paused.TrySetResult(location);
		var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		client.Resumed += () => resumed.TrySetResult();

		await proxy.PushAsync(PausedAt(new Uri(TestPath("Pages", "Counter.razor")).AbsoluteUri, 15, 8));
		var location = await paused.Task.WaitAsync(Wait);

		Assert.Equal(new BlazorPauseLocation(TestPath("Pages", "Counter.razor"), 16, 9), location);
		Assert.True(client.IsPaused);

		await proxy.PushAsync("""{"method":"Debugger.resumed","params":{}}""");
		await resumed.Task.WaitAsync(Wait);
		Assert.False(client.IsPaused);
	}

	[Fact]
	public async Task APauseWithoutASourceFileStillCountsAsPausedButShowsNoLocation()
	{
		var (proxy, session, client) = await AttachAsync();
		using var _ = proxy;
		await using var __ = session;
		await using var ___ = client;
		var raised = 0;
		client.Paused += _ => Interlocked.Increment(ref raised);
		var stateChanged = 0;
		client.PauseStateChanged += () => Interlocked.Increment(ref stateChanged);
		var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		client.Resumed += () => resumed.TrySetResult();

		await proxy.PushAsync("""{"method":"Debugger.paused","params":{"callFrames":[{"functionName":"$f","url":"","location":{"scriptId":"1","lineNumber":0}}],"reason":"other"}}""");
		// A command round trip proves the event before it has been processed (one receive loop, in order).
		await client.StepOverAsync(TestContext.Current.CancellationToken).WaitAsync(Wait);

		Assert.Equal(0, raised);
		Assert.Equal(1, stateChanged);
		Assert.True(client.IsPaused);

		await proxy.PushAsync("""{"method":"Debugger.resumed","params":{}}""");
		await resumed.Task.WaitAsync(Wait);
		Assert.False(client.IsPaused);
	}

	[Fact]
	public async Task ResumeAndStepsSendTheMatchingCommands()
	{
		var (proxy, session, client) = await AttachAsync();
		using var _ = proxy;
		await using var __ = session;
		await using var ___ = client;
		var token = TestContext.Current.CancellationToken;

		await client.ResumeAsync(token);
		await client.StepOverAsync(token);
		await client.StepIntoAsync(token);
		await client.StepOutAsync(token);

		Assert.Equal(new[] { "Debugger.resume", "Debugger.stepOver", "Debugger.stepInto", "Debugger.stepOut" },
			proxy.Commands.Select(c => c.Method).Skip(2));
	}

	[Fact]
	public void OnlyFileUrlsHaveALocalPath()
	{
		Assert.Equal(TestPath("a b", "x.razor"), BlazorDebugClient.LocalPathOf(new Uri(TestPath("a b", "x.razor")).AbsoluteUri));
		Assert.Null(BlazorDebugClient.LocalPathOf("http://localhost:5266/_framework/dotnet.js"));
		Assert.Null(BlazorDebugClient.LocalPathOf("dotnet://App.dll/Counter.razor"));
		Assert.Null(BlazorDebugClient.LocalPathOf(""));
		Assert.Null(BlazorDebugClient.LocalPathOf(null));
	}

	static string TestPath(params string[] parts) =>
		System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "od-blazor-app", System.IO.Path.Combine(parts)));
}

public sealed class BlazorDebugValueFormatTests
{
	[Theory]
	[InlineData("41.0", "41")]
	[InlineData("-3.0", "-3")]
	[InlineData("0", "0")]
	[InlineData("2.5", "2.5")]
	[InlineData("1e15", "1e15")]
	[InlineData("\"text\"", "text")]
	[InlineData("true", "True")]
	public void ScalarsAreShownTheWayTheManagedDebuggerShowsThem(string json, string expected)
	{
		using var document = System.Text.Json.JsonDocument.Parse(json);
		Assert.Equal(expected, ICSharpCode.AspNetCore.AddIn.BlazorIdeDebugSession.FormatScalar(document.RootElement));
	}
}
