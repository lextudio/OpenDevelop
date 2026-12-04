using System;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AspNetCore.Tests;

/// <summary>Accepts one WebSocket connection on a free loopback port and hands it to a handler.</summary>
sealed class WebSocketServer : IDisposable
{
	readonly HttpListener listener = new();

	public WebSocketServer(Func<WebSocket, Task> handler)
	{
		using var reservation = new TcpListener(IPAddress.Loopback, 0);
		reservation.Start();
		var port = ((IPEndPoint)reservation.LocalEndpoint).Port;
		reservation.Stop();
		Endpoint = new Uri($"ws://127.0.0.1:{port}/");
		listener.Prefixes.Add($"http://127.0.0.1:{port}/");
		listener.Start();
		Completion = Task.Run(async () => {
			var context = await listener.GetContextAsync();
			using var socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
			await handler(socket);
		});
	}

	public Uri Endpoint { get; }
	public Task Completion { get; }
	public void Dispose() => listener.Close();
}

/// <summary>Wire helpers for the fake CDP server side.</summary>
static class CdpWire
{
	public static async Task<JsonElement> ReceiveRequestAsync(WebSocket socket)
	{
		var buffer = new byte[4096];
		var received = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
		return JsonDocument.Parse(buffer.AsMemory(0, received.Count)).RootElement.Clone();
	}

	public static Task SendTextAsync(WebSocket socket, string json) =>
		socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(json)), WebSocketMessageType.Text, true, CancellationToken.None);
}
