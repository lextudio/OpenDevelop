// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Debugger.AddIn.Service.Dap
{
	/// <summary>
	/// Minimal Debug Adapter Protocol transport: Content-Length framed JSON over a pair of streams,
	/// with request/response correlation and an event stream.
	/// </summary>
	sealed class DapClient : IDisposable
	{
		readonly StreamWriter writer;
		readonly Stream reader;
		readonly ConcurrentDictionary<int, TaskCompletionSource<JsonObject>> pending = new ConcurrentDictionary<int, TaskCompletionSource<JsonObject>>();
		readonly CancellationTokenSource cancellationTokenSource = new CancellationTokenSource();
		// Requests must be written one at a time (a torn/interleaved Content-Length + body from two
		// concurrent SendRequestAsync callers would corrupt the stream for both), and only one
		// caller may occupy a given sequence-number slot's write-then-await span at once - a plain
		// Interlocked.Increment for the sequence number was not enough on its own once reverse
		// requests (below) started sharing the same writer from the read loop.
		volatile bool isDisposed;
		volatile Exception connectionError;
		readonly SemaphoreSlim writeLock = new SemaphoreSlim(1, 1);
		readonly SemaphoreSlim requestLock = new SemaphoreSlim(1, 1);
		readonly Action<string> log;
		int sequenceNumber;

		public event Action<string, JsonObject> EventReceived;

		/// <summary>
		/// Raised on the read loop once the adapter's output stream ends (the adapter exited or closed
		/// it). A handler may call <see cref="FailPendingRequests"/> with a more specific error (exit
		/// code, stderr); whatever is still pending afterwards fails with a generic one.
		/// </summary>
		public event Action Disconnected;

		/// <param name="log">Optional sink for a SEND/RECV/error trace of every message - useful when
		/// diagnosing a hung or misbehaving adapter session. No-op by default.</param>
		public DapClient(Stream input, Stream output, Action<string> log = null)
		{
			writer = new StreamWriter(output, new UTF8Encoding(false)) { AutoFlush = true };
			reader = new BufferedStream(input);
			this.log = log ?? (_ => { });
		}

		public void Start()
		{
			_ = Task.Run(ReadLoopAsync, cancellationTokenSource.Token);
		}

		/// <param name="timeout">Overrides the default request timeout; <see cref="Timeout.InfiniteTimeSpan"/>
		/// for a request whose response legitimately waits on the debuggee, e.g. "configurationDone"
		/// launching a native host that loads the .NET runtime only later.</param>
		public async Task<JsonObject> SendRequestAsync(string command, JsonObject arguments = null, CancellationToken cancellationToken = default,
			TimeSpan? timeout = null)
		{
			// Report the CLIENT as disposed rather than letting a request fail from deep inside with
			// the name of some internal primitive - a caller can act on "the debug session is gone".
			ObjectDisposedException.ThrowIf(isDisposed, this);
			await requestLock.WaitAsync(cancellationToken).ConfigureAwait(false);
			try {
				return await SendRequestCoreAsync(command, arguments, cancellationToken, timeout ?? RequestTimeout).ConfigureAwait(false);
			} finally {
				requestLock.Release();
			}
		}

		/// <summary>
		/// Sends a request that answers something the adapter is waiting for, without queueing behind <see cref="SendRequestAsync"/>'s
		/// request lock. The adapter's request that is waiting for this answer (for example a resolveStackFrame that waits for the
		/// symbols the IDE is about to supply) holds that lock until it is answered, so an answer that waited for it would never go out.
		/// Use only for such answers.
		/// </summary>
		public Task<JsonObject> SendAnswerAsync(string command, JsonObject arguments, CancellationToken cancellationToken = default)
		{
			ObjectDisposedException.ThrowIf(isDisposed, this);
			return SendRequestCoreAsync(command, arguments, cancellationToken, RequestTimeout);
		}

		/// <summary>
		/// Sends a request beside the others instead of one after another: for a session whose adapter answers its requests
		/// independently, where one (an adapter's launch, which some answer only after configurationDone) may stay open while
		/// the next ones go out.
		/// </summary>
		public Task<JsonObject> SendConcurrentRequestAsync(string command, JsonObject arguments, CancellationToken cancellationToken = default, TimeSpan? timeout = null)
		{
			ObjectDisposedException.ThrowIf(isDisposed, this);
			return SendRequestCoreAsync(command, arguments, cancellationToken, timeout ?? RequestTimeout);
		}

		/// <summary>Whether a request still waits for its answer.</summary>
		public bool HasPendingRequests => !pending.IsEmpty;

		/// <summary>Fails every request still awaiting a response with <paramref name="error"/>.</summary>
		public void FailPendingRequests(Exception error)
		{
			connectionError ??= error;
			foreach (int sequence in pending.Keys) {
				if (pending.TryRemove(sequence, out var completionSource))
					completionSource.TrySetException(error);
			}
		}

		async Task<JsonObject> SendRequestCoreAsync(string command, JsonObject arguments, CancellationToken cancellationToken, TimeSpan timeout)
		{
			if (connectionError != null)
				throw connectionError;
			int sequence = Interlocked.Increment(ref sequenceNumber);
			var completionSource = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
			pending[sequence] = completionSource;

			var message = new JsonObject {
				["seq"] = sequence,
				["type"] = "request",
				["command"] = command
			};
			if (arguments != null) {
				message["arguments"] = arguments;
			}

			try {
				await WriteMessageAsync(message).ConfigureAwait(false);
			} catch (IOException) {
				// The adapter has ended. The read loop sees that too and fails this request with the reason (exit code, stderr),
				// which "Broken pipe" would hide; the write's own error is for an adapter that only closed its input.
				if (await Task.WhenAny(completionSource.Task, Task.Delay(BrokenPipeReasonTimeout, cancellationToken)).ConfigureAwait(false) != completionSource.Task) {
					pending.TryRemove(sequence, out _);
					cancellationToken.ThrowIfCancellationRequested();
					throw;
				}
			}
			// The connection may have dropped between the check above and registering in pending
			if (connectionError != null && pending.TryRemove(sequence, out _))
				completionSource.TrySetException(connectionError);

			// Defense-in-depth: a DAP request/response is meant to be prompt, but an adapter that
			// doesn't implement a given request simply never replies - awaiting the response then
			// hangs the IDE forever (this is exactly what "modules" did before it was rerouted to
			// events). Cap every request so a missing/slow response surfaces as a TimeoutException
			// instead of an unbreakable freeze.
			using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)) {
				timeoutCts.CancelAfter(timeout);
				using (timeoutCts.Token.Register(() => {
					TaskCompletionSource<JsonObject> removed;
					pending.TryRemove(sequence, out removed);
					if (cancellationToken.IsCancellationRequested)
						completionSource.TrySetCanceled(cancellationToken);
					else
						completionSource.TrySetException(new TimeoutException(
							"DAP request '" + command + "' timed out after " + timeout.TotalSeconds + "s (adapter did not respond)."));
				})) {
					return await completionSource.Task.ConfigureAwait(false);
				}
			}
		}

		static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
		// Longer than DapSession waits for the adapter's exit code and last lines
		static readonly TimeSpan BrokenPipeReasonTimeout = TimeSpan.FromSeconds(5);

		async Task WriteMessageAsync(JsonObject message)
		{
			// A message queued as the session tears down has nowhere to go; dropping it is correct
			// and keeps teardown from surfacing spurious errors on the read loop.
			if (isDisposed)
				return;
			string json = message.ToJsonString();
			log("SEND " + json);
			byte[] body = Encoding.UTF8.GetBytes(json);
			await writeLock.WaitAsync().ConfigureAwait(false);
			try {
				await writer.WriteAsync("Content-Length: " + body.Length + "\r\n\r\n").ConfigureAwait(false);
				await writer.BaseStream.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
				await writer.BaseStream.FlushAsync().ConfigureAwait(false);
			} finally {
				writeLock.Release();
			}
		}

		async Task ReadLoopAsync()
		{
			try {
				while (!cancellationTokenSource.IsCancellationRequested) {
					int contentLength = 0;
					while (true) {
						string line = await ReadHeaderLineAsync().ConfigureAwait(false);
						if (line == null) {
							return;
						}
						if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) {
							contentLength = int.Parse(line.Substring("Content-Length:".Length).Trim());
						} else if (line.Length == 0 && contentLength > 0) {
							break;
						}
					}

					byte[] buffer = new byte[contentLength];
					int read = 0;
					while (read < contentLength) {
						int count = await reader.ReadAsync(buffer, read, contentLength - read).ConfigureAwait(false);
						if (count == 0) {
							return;
						}
						read += count;
					}

					string json = Encoding.UTF8.GetString(buffer);
					log("RECV " + json);
					Dispatch(json);
				}
			} catch (ObjectDisposedException) {
			} catch (IOException) {
			} catch (OperationCanceledException) {
			} catch (Exception ex) {
				log("READ LOOP ERROR " + ex);
			} finally {
				// Without this, every request awaiting a response when the adapter died sat until its
				// timeout and then blamed an unresponsive adapter, hiding the real failure.
				if (!isDisposed) {
					try {
						Disconnected?.Invoke();
					} catch (Exception ex) {
						log("DISCONNECTED HANDLER ERROR " + ex);
					}
				}
				FailPendingRequests(new IOException("The debug adapter closed the connection."));
			}
		}

		async Task<string> ReadHeaderLineAsync()
		{
			using (var bytes = new MemoryStream()) {
				var one = new byte[1];
				while (await reader.ReadAsync(one, 0, 1).ConfigureAwait(false) != 0) {
					if (one[0] == '\n') {
						var line = Encoding.ASCII.GetString(bytes.ToArray());
						return line.EndsWith("\r", StringComparison.Ordinal) ? line.Substring(0, line.Length - 1) : line;
					}
					if (bytes.Length >= 8192)
						throw new IOException("The debug adapter sent an oversized header.");
					bytes.WriteByte(one[0]);
				}
				return null;
			}
		}

		void Dispatch(string json)
		{
			JsonObject message;
			try {
				message = JsonNode.Parse(json) as JsonObject;
			} catch (JsonException) {
				return;
			}
			if (message == null) {
				return;
			}

			string type = message["type"] != null ? message["type"].GetValue<string>() : null;
			if (type == "response") {
				int requestSequence = message["request_seq"] != null ? message["request_seq"].GetValue<int>() : 0;
				TaskCompletionSource<JsonObject> completionSource;
				if (pending.TryRemove(requestSequence, out completionSource)) {
					completionSource.TrySetResult(message);
				}
			} else if (type == "event") {
				string eventName = message["event"] != null ? message["event"].GetValue<string>() : string.Empty;
				EventReceived?.Invoke(eventName, message["body"] as JsonObject);
			} else if (type == "request") {
				// A "reverse request" - the adapter asking the client (us) to do something, e.g.
				// "runInTerminal". ReverseRequestHandler answers it when set; otherwise, since an
				// adapter that sends one anyway is left waiting forever unless something replies,
				// acknowledge with an empty success response rather than hanging that side of the adapter.
				_ = RespondToReverseRequestAsync(message);
			}
		}

		async Task RespondToReverseRequestAsync(JsonObject request)
		{
			int requestSequence = request["seq"] != null ? request["seq"].GetValue<int>() : 0;
			string command = request["command"] != null ? request["command"].GetValue<string>() : string.Empty;
			JsonObject body = new JsonObject();
			string error = null;
			var handler = ReverseRequestHandler;
			if (handler != null) {
				try {
					body = await handler(command, request["arguments"] as JsonObject ?? new JsonObject()).ConfigureAwait(false) ?? new JsonObject();
				} catch (Exception ex) {
					error = ex.Message;
				}
			}
			var response = new JsonObject {
				["seq"] = Interlocked.Increment(ref sequenceNumber),
				["type"] = "response",
				["request_seq"] = requestSequence,
				["success"] = error == null,
				["command"] = command,
				["body"] = error == null ? body : new JsonObject { ["error"] = new JsonObject { ["id"] = 1, ["format"] = error } }
			};
			if (error != null)
				response["message"] = error;
			await WriteMessageAsync(response).ConfigureAwait(false);
		}

		/// <summary>
		/// Answers the adapter's reverse requests (such as runInTerminal) with a response body; an exception becomes a failed
		/// response carrying its message. Null acknowledges every reverse request with an empty success.
		/// </summary>
		public Func<string, JsonObject, Task<JsonObject>> ReverseRequestHandler { get; set; }

		public void Dispose()
		{
			isDisposed = true;
			cancellationTokenSource.Cancel();
			FailPendingRequests(new ObjectDisposedException(nameof(DapClient), "The debug session ended."));
			// The two SemaphoreSlims are deliberately NOT disposed. Cancelling above does not
			// unwind requests that are already inside SendRequestAsync/WriteMessageAsync, so
			// disposing the semaphores here raced with their WaitAsync/Release and threw
			// "ObjectDisposedException: System.Threading.SemaphoreSlim" out of the debug session -
			// observed as AddInTests.DebugUnitTest_ReplacesStalePadNodeAndShowsSuccessIcon timing
			// out with that exception as its debug output. SemaphoreSlim only needs disposing when
			// its AvailableWaitHandle has been used (it never is here); otherwise letting the GC
			// collect it is both correct and the documented way out of exactly this race.
			// Disposing flushes the writer, which throws once the adapter has exited and its stdin
			// pipe is already closed - a normal way for a session to end, not a Stop failure. It also
			// throws InvalidOperationException ("The stream is currently in use by a previous operation
			// on the stream") when a request is still being written as the session ends: Dispose does not
			// hold writeLock, and that write is dropped anyway. Seen on the slower Windows ARM64 runner as
			// od.debug.stop failing in ClassLibrary_NativeStartProgramLoadingRuntimeLate.
			try {
				writer.Dispose();
			} catch (ObjectDisposedException) {
			} catch (IOException) {
			} catch (InvalidOperationException) {
			}
			reader.Dispose();
			cancellationTokenSource.Dispose();
		}
	}
}
