using System;
using System.Text.Json;
using System.Threading.Tasks;
using ICSharpCode.AspNetCore;
using Xunit;
using static AspNetCore.Tests.CdpWire;

namespace AspNetCore.Tests;

public sealed class BrowserDebugSessionTests
{
	[Fact]
	public async Task RejectsMissingInspectUri()
	{
		await Assert.ThrowsAsync<ArgumentNullException>(() => BrowserDebugSession.ConnectAsync(null));
	}

	[Fact]
	public async Task RejectsNonWebSocketInspectUri()
	{
		await Assert.ThrowsAsync<ArgumentException>(() => BrowserDebugSession.ConnectAsync(new Uri("http://localhost:9222")));
	}

	[Fact]
	public async Task RejectsMissingDevToolsEndpoint()
	{
		await Assert.ThrowsAsync<ArgumentNullException>(() => BrowserDebugSession.ConnectViaDevToolsAsync(null));
	}

	[Fact]
	public async Task RaisesCdpEventsWithMethodAndParamsButNotCommandResponses()
	{
		using var server = new WebSocketServer(async socket => {
			var id = (await ReceiveRequestAsync(socket)).GetProperty("id").GetInt32();
			await SendTextAsync(socket, $"{{\"id\":{id},\"result\":{{}}}}");
			await SendTextAsync(socket, "{\"method\":\"Debugger.paused\",\"params\":{\"reason\":\"breakpoint\"}}");
			await SendTextAsync(socket, "{\"method\":\"Page.loadEventFired\"}");
		});
		await using var session = await BrowserDebugSession.ConnectAsync(server.Endpoint, TestContext.Current.CancellationToken);
		var events = new System.Collections.Concurrent.ConcurrentQueue<(string Method, JsonElement Params)>();
		var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		session.EventReceived += (method, parameters) => {
			events.Enqueue((method, parameters));
			if (events.Count == 2) both.TrySetResult();
		};
		await session.Domains.EnableRuntimeAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(10));
		await both.Task.WaitAsync(TimeSpan.FromSeconds(10));
		Assert.Equal(2, events.Count);
		events.TryDequeue(out var paused);
		events.TryDequeue(out var loaded);
		Assert.Equal("Debugger.paused", paused.Method);
		Assert.Equal("breakpoint", paused.Params.GetProperty("reason").GetString());
		Assert.Equal("Page.loadEventFired", loaded.Method);
		Assert.Equal(JsonValueKind.Null, loaded.Params.ValueKind);
	}
}
