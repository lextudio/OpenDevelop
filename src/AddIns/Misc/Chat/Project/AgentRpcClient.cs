using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Chat.Sessions;

namespace OpenDevelop.Chat.Providers;

/// <summary>
/// An agent process that speaks JSON-RPC over stdin and stdout, one message per line: Codex's app server and every agent
/// with the Agent Client Protocol.
/// </summary>
internal abstract class AgentRpcClient : IAsyncDisposable
{
	static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
	readonly string agentName;
	readonly Process process;
	readonly StreamWriter input;
	readonly StreamReader output;
	readonly StreamReader error;
	readonly CancellationTokenSource lifetime = new();
	readonly Dictionary<long, (TaskCompletionSource<JsonElement> Completion, Action? OnAnswer)> pending = new();
	readonly object gate = new();
	readonly SemaphoreSlim writing = new(1, 1);
	readonly Task readLoop;
	readonly Task errorLoop;
	long nextId;
	int disposed;
	string? lastError;
	string? ended;

	protected AgentRpcClient(Process process, string agentName, TimeSpan requestTimeout)
	{
		this.process = process;
		this.agentName = agentName;
		RequestTimeout = requestTimeout;
		input = process.StandardInput;
		input.AutoFlush = true;
		output = new StreamReader(process.StandardOutput.BaseStream, new UTF8Encoding(false));
		error = new StreamReader(process.StandardError.BaseStream, new UTF8Encoding(false));
		errorLoop = Task.Run(ReadErrorLoopAsync);
		readLoop = Task.Run(ReadLoopAsync);
	}

	protected static Process StartProcess(string executable, IEnumerable<string> arguments, string workingDirectory, string? installHint = null)
	{
		var startInfo = new ProcessStartInfo {
			FileName = executable,
			WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory) ? Environment.CurrentDirectory : workingDirectory,
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			StandardInputEncoding = new UTF8Encoding(false),
		};
		foreach (var argument in arguments)
			startInfo.ArgumentList.Add(argument);
		// A CLI that npm installed runs the node beside it, which an IDE started from the Dock does not have on PATH.
		if (Path.GetDirectoryName(executable) is { Length: > 0 } directory)
			startInfo.Environment["PATH"] = directory + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
		try {
			return Process.Start(startInfo) ?? throw new InvalidOperationException(ChatStrings.Format("Error.CannotStart", executable));
		} catch (Win32Exception ex) {
			throw new ChatProviderUnavailableException(ChatStrings.CannotStart(executable, installHint), ex);
		}
	}

	protected TimeSpan RequestTimeout { get; }

	/// <summary>Raised for JSON-RPC notifications (a method without an id) on the read loop.</summary>
	public event Action<string, JsonElement>? Notification;

	/// <summary>
	/// Raised for server-initiated requests (a method with an id, such as an approval prompt).
	/// The returned element becomes the JSON-RPC result; a null handler, or an exception,
	/// answers with an error so the turn never gains a permission the user did not grant.
	/// </summary>
	public event Func<string, JsonElement, Task<JsonElement>>? ServerRequest;

	/// <summary>Ends when the agent writes nothing more.</summary>
	public Task Ended => readLoop;

	/// <summary>True once the process has exited.</summary>
	public bool HasExited {
		get {
			try {
				return process.HasExited;
			} catch (InvalidOperationException) {
				return true;
			}
		}
	}

	/// <param name="timeout">How long the agent may take; null for <see cref="RequestTimeout"/>, infinite for a whole reply.</param>
	/// <param name="onAnswer">Called on the read loop when the answer comes, before any message after it is read.</param>
	protected async Task<JsonElement> RequestAsync(string method, object parameters, CancellationToken cancellationToken, TimeSpan? timeout = null, Action? onAnswer = null)
	{
		ThrowIfDisposed();
		var id = Interlocked.Increment(ref nextId);
		var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
		lock (gate)
			// Nothing will answer any more once the process has ended.
			if (ended is { } reason)
				throw new InvalidOperationException(reason);
			else
				pending[id] = (completion, onAnswer);
		try {
			using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			limit.CancelAfter(timeout ?? RequestTimeout);
			await WriteAsync(new { jsonrpc = "2.0", id, method, @params = parameters }, limit.Token).WaitAsync(limit.Token).ConfigureAwait(false);
			return await completion.Task.WaitAsync(limit.Token).ConfigureAwait(false);
		} catch (IOException) {
			// It ended before it read the request; the read loop knows why.
			await Task.WhenAny(readLoop, Task.Delay(1000, cancellationToken)).ConfigureAwait(false);
			throw new InvalidOperationException(ended ?? ChatStrings.Format("Error.Ended", agentName));
		} catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
			throw new TimeoutException(ChatStrings.Format("Error.NotAnswered", agentName, method, (int)(timeout ?? RequestTimeout).TotalSeconds));
		} finally {
			lock (gate)
				pending.Remove(id);
		}
	}

	protected async Task NotifyAsync(string method, object parameters, CancellationToken cancellationToken)
	{
		ThrowIfDisposed();
		await WriteAsync(new { jsonrpc = "2.0", method, @params = parameters }, cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
	}

	// An agent that does not read its input blocks this until its process ends, so a caller waits for it with a limit. A
	// message that is begun is not cancelled: half of one would spoil the next.
	async Task WriteAsync(object message, CancellationToken cancellationToken)
	{
		var text = JsonSerializer.Serialize(message, JsonOptions);
		// One message at a time: a steer can come while an approval is being answered.
		await writing.WaitAsync(cancellationToken).ConfigureAwait(false);
		try {
			await input.WriteLineAsync(text.AsMemory(), CancellationToken.None).ConfigureAwait(false);
		} finally {
			writing.Release();
		}
	}

	async Task ReadLoopAsync()
	{
		try {
			while (!lifetime.IsCancellationRequested) {
				var line = await output.ReadLineAsync(lifetime.Token).ConfigureAwait(false);
				if (line == null)
					break;
				if (string.IsNullOrWhiteSpace(line))
					continue;
				JsonDocument document;
				try {
					document = JsonDocument.Parse(line);
				} catch (JsonException) {
					continue;
				}
				using (document)
					HandleMessage(document.RootElement.Clone());
			}
			// What it wrote to stderr last usually says why it ended.
			await Task.WhenAny(errorLoop, Task.Delay(500)).ConfigureAwait(false);
			FailAll(string.IsNullOrWhiteSpace(lastError) ? ChatStrings.Format("Error.Ended", agentName) : ChatStrings.Format("Error.EndedWith", agentName, lastError));
		} catch (OperationCanceledException) {
			FailAll(ChatStrings.Format("Error.Stopped", agentName));
		} catch (Exception ex) {
			FailAll(string.IsNullOrWhiteSpace(lastError) ? ex.Message : lastError);
		}
	}

	void HandleMessage(JsonElement message)
	{
		var hasId = message.TryGetProperty("id", out var idValue);
		var hasMethod = message.TryGetProperty("method", out var methodValue)
			&& methodValue.ValueKind == JsonValueKind.String;

		// A response has an id and no method. Check the method first so a server request whose
		// id happens to match an in-flight request of ours is never mistaken for its answer.
		if (!hasMethod && hasId && idValue.ValueKind == JsonValueKind.Number && idValue.TryGetInt64(out var id) && TryTakePending(id, out var completion, out var onAnswer)) {
			onAnswer?.Invoke();
			if (message.TryGetProperty("error", out var errorValue)) {
				var errorMessage = errorValue.TryGetProperty("message", out var text) && text.ValueKind == JsonValueKind.String
					? text.GetString()
					: errorValue.GetRawText();
				completion.TrySetException(new InvalidOperationException(ChatStrings.Format("Error.FailedWith", agentName, errorMessage)));
			} else if (message.TryGetProperty("result", out var result)) {
				completion.TrySetResult(result.Clone());
			} else {
				completion.TrySetResult(JsonSerializer.SerializeToElement<object?>(null));
			}
			return;
		}

		if (!hasMethod)
			return;
		var method = methodValue.GetString()!;

		if (hasId) {
			// Not awaited: the user may take long to answer, and the messages after it must not wait.
			_ = AnswerAsync(idValue, method, message);
			return;
		}

		var payload = message.TryGetProperty("params", out var paramsValue)
			? paramsValue
			: JsonSerializer.SerializeToElement<object?>(null);
		var handler = Notification;
		if (handler == null)
			return;
		try {
			handler(method, payload);
		} catch (Exception) {
			// A UI callback must not break the protocol read loop.
		}
	}

	async Task AnswerAsync(JsonElement idValue, string method, JsonElement message)
	{
		// A server-initiated request (for example an approval prompt). Anything we cannot
		// answer or the user did not allow is refused, never granted on the user's behalf.
		var requestPayload = message.TryGetProperty("params", out var requestParams)
			? requestParams
			: JsonSerializer.SerializeToElement<object?>(null);
		var requestHandler = ServerRequest;
		try {
			if (requestHandler == null)
				throw new NotSupportedException("Unsupported request.");
			var result = await requestHandler(method, requestPayload).ConfigureAwait(false);
			await WriteAsync(new {
				jsonrpc = "2.0",
				id = idValue,
				result,
			}, CancellationToken.None).ConfigureAwait(false);
		} catch (Exception ex) {
			try {
				await WriteAsync(new {
					jsonrpc = "2.0",
					id = idValue,
					error = new { code = -32601, message = ex.Message },
				}, CancellationToken.None).ConfigureAwait(false);
			} catch (Exception) {
				// The connection is already failing; read/error loops surface the real error.
			}
		}
	}

	async Task ReadErrorLoopAsync()
	{
		try {
			while (!lifetime.IsCancellationRequested) {
				var line = await error.ReadLineAsync(lifetime.Token).ConfigureAwait(false);
				if (line == null)
					break;
				if (!string.IsNullOrWhiteSpace(line))
					lastError = line;
			}
		} catch (OperationCanceledException) {
		} catch (Exception) {
		}
	}

	bool TryTakePending(long id, out TaskCompletionSource<JsonElement> completion, out Action? onAnswer)
	{
		lock (gate) {
			if (pending.TryGetValue(id, out var found)) {
				(completion, onAnswer) = found;
				pending.Remove(id);
				return true;
			}
		}
		completion = null!;
		onAnswer = null;
		return false;
	}

	void FailAll(string reason)
	{
		lock (gate) {
			ended = reason;
			foreach (var (completion, _) in pending.Values)
				completion.TrySetException(new InvalidOperationException(reason));
			pending.Clear();
		}
	}

	void ThrowIfDisposed()
	{
		if (Volatile.Read(ref disposed) != 0)
			throw new ObjectDisposedException(GetType().Name);
	}

	public async ValueTask DisposeAsync()
	{
		if (Interlocked.Exchange(ref disposed, 1) != 0)
			return;
		lifetime.Cancel();
		try {
			// Closing writes what is left, for which an agent that does not read keeps it waiting.
			await Task.Run(input.Close).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
		} catch (Exception) {
		}
		try {
			await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
		} catch (Exception) {
			try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (Win32Exception) { }
		}
		try { await readLoop.ConfigureAwait(false); } catch (Exception) { }
		try { await errorLoop.ConfigureAwait(false); } catch (Exception) { }
		output.Dispose();
		error.Dispose();
		process.Dispose();
		lifetime.Dispose();
	}
}
