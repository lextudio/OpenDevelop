using System;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using static AspNetCore.Tests.CdpWire;

namespace AspNetCore.Tests;

public sealed class BrowserCdpClientTests
{
	[Fact]
	public async Task EventIsDeliveredAndDisconnectFailsPendingCommand()
	{
		using var server = new WebSocketServer(async socket => {
			await ReceiveRequestAsync(socket);
			await SendTextAsync(socket, "{\"method\":\"Debugger.paused\",\"params\":{\"reason\":\"breakpoint\"}}");
			await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
		});
		await using var client = new ICSharpCode.AspNetCore.BrowserCdpClient();
		var received = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
		client.EventReceived += _ => throw new InvalidOperationException("subscriber failure");
		client.EventReceived += value => received.TrySetResult(value);
		await client.ConnectAsync(server.Endpoint);
		var command = client.SendCommandAsync("Runtime.enable");
		Assert.Equal("breakpoint", (await received.Task.WaitAsync(TimeSpan.FromSeconds(10))).GetProperty("params").GetProperty("reason").GetString());
		await Assert.ThrowsAsync<InvalidOperationException>(async () => await command.WaitAsync(TimeSpan.FromSeconds(10)));
		await client.Closed.WaitAsync(TimeSpan.FromSeconds(10));
		await server.Completion.WaitAsync(TimeSpan.FromSeconds(10));
	}

	[Fact]
	public async Task ConcurrentCommandsReceiveFragmentedUtf8Responses()
	{
		using var server = new WebSocketServer(async socket => {
			for (var i = 0; i < 2; i++) {
				var id = (await ReceiveRequestAsync(socket)).GetProperty("id").GetInt32();
				var response = Encoding.UTF8.GetBytes($"{{\"id\":{id},\"result\":{{\"value\":\"汉\"}}}}");
				// Split inside the three-byte UTF-8 sequence of the Chinese character.
				var split = Array.IndexOf(response, (byte)0xe6) + 1;
				await socket.SendAsync(new ArraySegment<byte>(response, 0, split), WebSocketMessageType.Text, false, CancellationToken.None);
				await socket.SendAsync(new ArraySegment<byte>(response, split, response.Length - split), WebSocketMessageType.Text, true, CancellationToken.None);
			}
		});
		await using var client = new ICSharpCode.AspNetCore.BrowserCdpClient();
		await client.ConnectAsync(server.Endpoint);
		var results = await Task.WhenAll(client.SendCommandAsync("Runtime.enable"), client.SendCommandAsync("Debugger.enable")).WaitAsync(TimeSpan.FromSeconds(10));
		Assert.All(results, result => Assert.Equal("汉", result.GetProperty("value").GetString()));
		await server.Completion.WaitAsync(TimeSpan.FromSeconds(10));
	}

	[Fact]
	public async Task ProtocolErrorFailsOnlyThatCommand()
	{
		using var server = new WebSocketServer(async socket => {
			var id = (await ReceiveRequestAsync(socket)).GetProperty("id").GetInt32();
			await SendTextAsync(socket, $"{{\"id\":{id},\"error\":{{\"code\":-32601,\"message\":\"'Nope.method' wasn't found\"}}}}");
			id = (await ReceiveRequestAsync(socket)).GetProperty("id").GetInt32();
			await SendTextAsync(socket, $"{{\"id\":{id},\"result\":{{\"ok\":true}}}}");
		});
		await using var client = new ICSharpCode.AspNetCore.BrowserCdpClient();
		await client.ConnectAsync(server.Endpoint);
		var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await client.SendCommandAsync("Nope.method").WaitAsync(TimeSpan.FromSeconds(10)));
		Assert.Contains("-32601", error.Message);
		var next = await client.SendCommandAsync("Runtime.enable").WaitAsync(TimeSpan.FromSeconds(10));
		Assert.True(next.GetProperty("ok").GetBoolean());
		await server.Completion.WaitAsync(TimeSpan.FromSeconds(10));
	}

	[Fact]
	public async Task RejectsCommandsBeforeConnection()
	{
		await using var client = new ICSharpCode.AspNetCore.BrowserCdpClient();
		var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendCommandAsync("Runtime.enable"));
		Assert.Contains("not open", error.Message, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public async Task DisposeIsIdempotentWithAndWithoutConnection()
	{
		var unconnected = new ICSharpCode.AspNetCore.BrowserCdpClient();
		await unconnected.DisposeAsync();
		await unconnected.DisposeAsync();

		using var server = new WebSocketServer(async socket => {
			var buffer = new byte[16];
			await socket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
		});
		var connected = new ICSharpCode.AspNetCore.BrowserCdpClient();
		await connected.ConnectAsync(server.Endpoint);
		await connected.DisposeAsync();
		await connected.DisposeAsync();
	}

	[Fact]
	public async Task CancellingOneCommandLeavesTheConnectionUsable()
	{
		using var server = new WebSocketServer(async socket => {
			await ReceiveRequestAsync(socket); // first command: never answered
			var id = (await ReceiveRequestAsync(socket)).GetProperty("id").GetInt32();
			await SendTextAsync(socket, $"{{\"id\":{id},\"result\":{{\"ok\":true}}}}");
		});
		await using var client = new ICSharpCode.AspNetCore.BrowserCdpClient();
		await client.ConnectAsync(server.Endpoint);
		using var cancellation = new CancellationTokenSource();
		var cancelled = client.SendCommandAsync("Runtime.enable", cancellationToken: cancellation.Token);
		cancellation.Cancel();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await cancelled.WaitAsync(TimeSpan.FromSeconds(10)));
		var next = await client.SendCommandAsync("Debugger.enable").WaitAsync(TimeSpan.FromSeconds(10));
		Assert.True(next.GetProperty("ok").GetBoolean());
		await server.Completion.WaitAsync(TimeSpan.FromSeconds(10));
	}

	[Fact]
	public async Task ConnectionOutlivesTheTokenGivenToConnect()
	{
		using var server = new WebSocketServer(async socket => {
			var id = (await ReceiveRequestAsync(socket)).GetProperty("id").GetInt32();
			await SendTextAsync(socket, $"{{\"id\":{id},\"result\":{{\"ok\":true}}}}");
		});
		await using var client = new ICSharpCode.AspNetCore.BrowserCdpClient();
		using var handshake = new CancellationTokenSource();
		await client.ConnectAsync(server.Endpoint, handshake.Token);
		handshake.Cancel();
		var result = await client.SendCommandAsync("Runtime.enable").WaitAsync(TimeSpan.FromSeconds(10));
		Assert.True(result.GetProperty("ok").GetBoolean());
		await server.Completion.WaitAsync(TimeSpan.FromSeconds(10));
	}

	[Fact]
	public async Task AlreadyCancelledCommandIsNotSentAndConnectionStaysUsable()
	{
		using var server = new WebSocketServer(async socket => {
			// Only the second command may arrive; a leaked first one would show up as id 1 here.
			var request = await ReceiveRequestAsync(socket);
			await SendTextAsync(socket, $"{{\"id\":{request.GetProperty("id").GetInt32()},\"result\":{{\"method\":\"{request.GetProperty("method").GetString()}\"}}}}");
		});
		await using var client = new ICSharpCode.AspNetCore.BrowserCdpClient();
		await client.ConnectAsync(server.Endpoint);
		using var cancelled = new CancellationTokenSource();
		cancelled.Cancel();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SendCommandAsync("Runtime.enable", cancellationToken: cancelled.Token));
		var next = await client.SendCommandAsync("Debugger.enable").WaitAsync(TimeSpan.FromSeconds(10));
		Assert.Equal("Debugger.enable", next.GetProperty("method").GetString());
		await server.Completion.WaitAsync(TimeSpan.FromSeconds(10));
	}

	[Fact]
	public async Task ClosedStaysPendingWhileConnectedAndCompletesOnDispose()
	{
		using var server = new WebSocketServer(async socket => {
			var buffer = new byte[16];
			await socket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
		});
		var client = new ICSharpCode.AspNetCore.BrowserCdpClient();
		await client.ConnectAsync(server.Endpoint);
		await Task.Delay(200);
		Assert.False(client.Closed.IsCompleted);
		await client.DisposeAsync();
		await client.Closed.WaitAsync(TimeSpan.FromSeconds(10));
	}
}
