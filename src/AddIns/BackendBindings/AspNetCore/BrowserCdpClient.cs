using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.AspNetCore;

/// <summary>Small transport-only client for a Chrome DevTools Protocol endpoint.</summary>
public sealed class BrowserCdpClient : IAsyncDisposable
{
	private readonly ClientWebSocket socket = new();
	private readonly SemaphoreSlim sendGate = new(1, 1);
	private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> pending = new();
	private int nextId;
	private CancellationTokenSource receiveCancellation;
	private Task receiveTask;
	private readonly object stateGate = new();
	private bool connectionClosed;
	private int disposed;
	private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

	public event Action<JsonElement> EventReceived;

	/// <summary>Completes when the connection has ended: the remote closed it, it failed, or the client was disposed.</summary>
	public Task Closed => closed.Task;

	public async Task ConnectAsync(Uri endpoint, CancellationToken cancellationToken = default)
	{
		if (endpoint is null)
			throw new ArgumentNullException(nameof(endpoint));
		// No keep-alive frames. .NET sends an unsolicited pong every 30 s by default, and Node's inspector drops the
		// connection when it gets one: a Node program paused at a breakpoint for 30 s lost its debugger and ran on. The
		// endpoint is a local process, so there is no idle proxy to keep the connection alive for.
		socket.Options.KeepAliveInterval = TimeSpan.Zero;
		await socket.ConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);
		// The receive loop must outlive the token that bounded the handshake; only DisposeAsync stops it.
		receiveCancellation = new CancellationTokenSource();
		receiveTask = ReceiveLoopAsync(receiveCancellation.Token);
	}

	public async Task<JsonElement> SendCommandAsync(string method, object parameters = null, CancellationToken cancellationToken = default)
	{
		if (socket.State != WebSocketState.Open)
			throw new InvalidOperationException("The CDP connection is not open.");
		if (string.IsNullOrWhiteSpace(method))
			throw new ArgumentException("A CDP method is required.", nameof(method));
		var id = Interlocked.Increment(ref nextId);
		var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
		lock (stateGate) {
			if (connectionClosed) throw new InvalidOperationException("The CDP connection is closed.");
			pending[id] = completion;
		}
		var message = parameters == null ? JsonSerializer.SerializeToUtf8Bytes(new { id, method }) : JsonSerializer.SerializeToUtf8Bytes(new { id, method, @params = parameters });
		try {
			await sendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
			// ClientWebSocket aborts the whole socket when a send is cancelled, so a caller's token must not reach it;
			// disposal (receiveCancellation) is the only thing allowed to interrupt a send.
			try { await socket.SendAsync(message, WebSocketMessageType.Text, true, receiveCancellation.Token).ConfigureAwait(false); }
			finally { sendGate.Release(); }
			using var registration = cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));
			return await completion.Task.ConfigureAwait(false);
		} finally {
			pending.TryRemove(id, out _);
		}
	}

	private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
	{
		var buffer = new byte[16 * 1024];
		Exception failure = null;
		try {
			while (!cancellationToken.IsCancellationRequested && socket.State == WebSocketState.Open) {
				using var message = new MemoryStream();
				WebSocketReceiveResult result;
				do {
					result = await socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
					if (result.MessageType == WebSocketMessageType.Close) {
						return;
					}
					message.Write(buffer, 0, result.Count);
				} while (!result.EndOfMessage);
				using var document = JsonDocument.Parse(message.ToArray());
				var root = document.RootElement.Clone();
				if (root.TryGetProperty("id", out var idProperty) && idProperty.TryGetInt32(out var id) && pending.TryGetValue(id, out var completion)) {
					if (root.TryGetProperty("error", out var error))
						completion.TrySetException(new InvalidOperationException(error.GetRawText()));
					else if (root.TryGetProperty("result", out var response))
						completion.TrySetResult(response.Clone());
				} else if (root.TryGetProperty("method", out _)) {
					var handlers = EventReceived;
					if (handlers != null) {
						foreach (Action<JsonElement> handler in handlers.GetInvocationList()) {
							try { handler(root); }
							catch (Exception ex) { System.Diagnostics.Trace.TraceError("CDP event handler failed: {0}", ex); }
						}
					}
				}
			}
		} catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
		} catch (Exception ex) {
			failure = ex;
		} finally {
			lock (stateGate) {
				connectionClosed = true;
				foreach (var item in pending.Values)
					item.TrySetException(failure ?? new InvalidOperationException("The CDP connection was closed."));
			}
			closed.TrySetResult();
		}
	}

	public async ValueTask DisposeAsync()
	{
		if (Interlocked.Exchange(ref disposed, 1) != 0)
			return;
		receiveCancellation?.Cancel();
		if (receiveTask is not null) {
			try { await receiveTask.ConfigureAwait(false); } catch (OperationCanceledException) { }
		}
		receiveCancellation?.Dispose();
		socket.Dispose();
		foreach (var item in pending.Values)
			item.TrySetCanceled();
		pending.Clear();
		closed.TrySetResult();
	}
}
