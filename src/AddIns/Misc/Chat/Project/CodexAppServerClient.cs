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

internal sealed class CodexAppServerClient : IAsyncDisposable
{
	static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
	readonly Process process;
	readonly StreamWriter input;
	readonly StreamReader output;
	readonly StreamReader error;
	readonly CancellationTokenSource lifetime = new();
	readonly Dictionary<long, TaskCompletionSource<JsonElement>> pending = new();
	readonly object gate = new();
	readonly Task readLoop;
	readonly Task errorLoop;
	long nextId;
	int disposed;
	string? lastError;

	CodexAppServerClient(Process process, TimeSpan startTimeout)
	{
		this.process = process;
		StartTimeout = startTimeout;
		input = process.StandardInput;
		input.AutoFlush = true;
		output = new StreamReader(process.StandardOutput.BaseStream, new UTF8Encoding(false));
		error = new StreamReader(process.StandardError.BaseStream, new UTF8Encoding(false));
		readLoop = Task.Run(ReadLoopAsync);
		errorLoop = Task.Run(ReadErrorLoopAsync);
	}

	public static CodexAppServerClient Start(string executable, string workingDirectory, TimeSpan timeout)
	{
		if (string.IsNullOrWhiteSpace(executable))
			throw new ArgumentException("A Codex executable is required.", nameof(executable));

		var startInfo = new ProcessStartInfo {
			FileName = executable,
			WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory) ? Environment.CurrentDirectory : workingDirectory,
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
		};
		startInfo.ArgumentList.Add("app-server");
		try {
			var process = new Process { StartInfo = startInfo };
			if (!process.Start())
				throw new InvalidOperationException("The Codex app server did not start.");
			return new CodexAppServerClient(process, timeout);
		} catch (Win32Exception ex) {
			throw new ChatProviderUnavailableException(
				$"Could not start '{executable}'. Install Codex and make sure 'codex' is on PATH.",
				ex);
		}
	}

	internal TimeSpan StartTimeout { get; }

	/// <summary>Raised for JSON-RPC notifications (a method without an id) on the read loop.</summary>
	public event Action<string, JsonElement>? Notification;

	/// <summary>
	/// Raised for server-initiated requests (a method with an id, such as an approval prompt).
	/// The returned element becomes the JSON-RPC result; a null handler, or an exception,
	/// answers with an error so the turn never gains a permission the user did not grant.
	/// </summary>
	public event Func<string, JsonElement, Task<JsonElement>>? ServerRequest;

	public async Task InitializeAsync(CancellationToken cancellationToken)
	{
		await RequestAsync(
			"initialize",
			new { clientInfo = new { name = "OpenDevelop.Chat", version = "0.1" } },
			cancellationToken).ConfigureAwait(false);
		await NotifyAsync("initialized", new { }, cancellationToken).ConfigureAwait(false);
	}

	public Task<JsonElement> ListThreadsAsync(ChatSessionQuery query, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(query);
		object parameters = query.AllProjects
			? new { limit = 100, sortKey = "updated_at", sortDirection = "desc" }
			: new { limit = 100, sortKey = "updated_at", sortDirection = "desc", cwd = new[] { Path.GetFullPath(query.WorkspaceDirectory) } };
		return RequestAsync("thread/list", parameters, cancellationToken);
	}

	public Task<JsonElement> ReadThreadAsync(string threadId, CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(threadId))
			throw new ArgumentException("A thread id is required.", nameof(threadId));
		return RequestAsync("thread/read", new { threadId, includeTurns = true }, cancellationToken);
	}

	public Task<JsonElement> ResumeThreadAsync(string threadId, CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(threadId))
			throw new ArgumentException("A thread id is required.", nameof(threadId));
		// Only thread metadata is needed before starting a turn; hydrating every historical
		// turn would make resume of a long session needlessly slow.
		return RequestAsync("thread/resume", new { threadId, excludeTurns = true }, cancellationToken);
	}

	/// <param name="model">The model for this turn (and the thread's next ones); null to leave the thread's own.</param>
	public Task<JsonElement> StartTurnAsync(string threadId, string prompt, CancellationToken cancellationToken, string? model = null)
	{
		if (string.IsNullOrWhiteSpace(threadId))
			throw new ArgumentException("A thread id is required.", nameof(threadId));
		if (string.IsNullOrWhiteSpace(prompt))
			throw new ArgumentException("A prompt is required.", nameof(prompt));
		return RequestAsync(
			"turn/start",
			model == null
				? new { threadId, input = new[] { new { type = "text", text = prompt } } }
				: (object)new { threadId, input = new[] { new { type = "text", text = prompt } }, model },
			cancellationToken);
	}

	/// <summary>
	/// Starts a thread that is not saved, cannot write and never asks for approval: the inline completion's one-shot
	/// request (doc/technotes/inline-completion.md in OpenDevelop).
	/// </summary>
	public Task<JsonElement> StartEphemeralThreadAsync(string workingDirectory, string? model, CancellationToken cancellationToken)
	{
		var parameters = new Dictionary<string, object> {
			["cwd"] = workingDirectory,
			["sandbox"] = "read-only",
			["approvalPolicy"] = "never",
			["ephemeral"] = true,
			["config"] = new Dictionary<string, object> { ["model_reasoning_effort"] = "low" },
		};
		if (!string.IsNullOrWhiteSpace(model))
			parameters["model"] = model;
		return RequestAsync("thread/start", parameters, cancellationToken);
	}

	public Task<JsonElement> InterruptTurnAsync(string threadId, string turnId, CancellationToken cancellationToken)
		=> RequestAsync("turn/interrupt", new { threadId, turnId }, cancellationToken);

	/// <summary>True once the app server process has exited.</summary>
	public bool HasExited {
		get {
			try {
				return process.HasExited;
			} catch (InvalidOperationException) {
				return true;
			}
		}
	}

	async Task<JsonElement> RequestAsync(string method, object parameters, CancellationToken cancellationToken)
	{
		ThrowIfDisposed();
		var id = Interlocked.Increment(ref nextId);
		var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
		lock (gate)
			pending[id] = completion;
		try {
			await WriteAsync(new { jsonrpc = "2.0", id, method, @params = parameters }, cancellationToken).ConfigureAwait(false);
			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			timeout.CancelAfter(StartTimeout);
			return await completion.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
		} catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
			throw new TimeoutException($"Codex did not answer '{method}' within {StartTimeout.TotalSeconds:0} seconds.");
		} finally {
			lock (gate)
				pending.Remove(id);
		}
	}

	async Task NotifyAsync(string method, object parameters, CancellationToken cancellationToken)
	{
		ThrowIfDisposed();
		await WriteAsync(new { jsonrpc = "2.0", method, @params = parameters }, cancellationToken).ConfigureAwait(false);
	}

	async Task WriteAsync(object message, CancellationToken cancellationToken)
	{
		var text = JsonSerializer.Serialize(message, JsonOptions);
		await input.WriteLineAsync(text.AsMemory(), cancellationToken).ConfigureAwait(false);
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
					await HandleMessageAsync(document.RootElement.Clone()).ConfigureAwait(false);
			}
		} catch (OperationCanceledException) {
		} catch (Exception ex) {
			FailAll(new InvalidOperationException(
				string.IsNullOrWhiteSpace(lastError) ? ex.Message : lastError,
				ex));
		}
	}

	async Task HandleMessageAsync(JsonElement message)
	{
		var hasId = message.TryGetProperty("id", out var idValue);
		var hasMethod = message.TryGetProperty("method", out var methodValue)
			&& methodValue.ValueKind == JsonValueKind.String;

		// A response has an id and no method. Check the method first so a server request whose
		// id happens to match an in-flight request of ours is never mistaken for its answer.
		if (!hasMethod && hasId && idValue.ValueKind == JsonValueKind.Number && idValue.TryGetInt64(out var id) && TryTakePending(id, out var completion)) {
			if (message.TryGetProperty("error", out var errorValue)) {
				var errorMessage = errorValue.TryGetProperty("message", out var text) && text.ValueKind == JsonValueKind.String
					? text.GetString()
					: errorValue.GetRawText();
				completion.SetException(new InvalidOperationException("Codex app server error: " + errorMessage));
			} else if (message.TryGetProperty("result", out var result)) {
				completion.SetResult(result.Clone());
			} else {
				completion.SetResult(JsonSerializer.SerializeToElement<object?>(null));
			}
			return;
		}

		if (!hasMethod)
			return;
		var method = methodValue.GetString()!;

		if (hasId) {
			// A server-initiated request (for example an approval prompt). Anything we cannot
			// answer or the user did not allow is refused, never granted on the user's behalf.
			var requestPayload = message.TryGetProperty("params", out var requestParams)
				? requestParams
				: JsonSerializer.SerializeToElement<object?>(null);
			var requestHandler = ServerRequest;
			try {
				if (requestHandler == null)
					throw new NotSupportedException("Unsupported Codex app-server request.");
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

	bool TryTakePending(long id, out TaskCompletionSource<JsonElement> completion)
	{
		lock (gate) {
			if (pending.TryGetValue(id, out var found)) {
				completion = found;
				pending.Remove(id);
				return true;
			}
		}
		completion = null!;
		return false;
	}

	void FailAll(Exception exception)
	{
		lock (gate) {
			foreach (var completion in pending.Values)
				completion.TrySetException(exception);
			pending.Clear();
		}
	}

	void ThrowIfDisposed()
	{
		if (Volatile.Read(ref disposed) != 0)
			throw new ObjectDisposedException(nameof(CodexAppServerClient));
	}

	public async ValueTask DisposeAsync()
	{
		if (Interlocked.Exchange(ref disposed, 1) != 0)
			return;
		lifetime.Cancel();
		try {
			input.Close();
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
