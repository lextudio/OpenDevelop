using System.Text;
using System.Text.Json;
using OpenDevelop.Chat.Sessions;

namespace OpenDevelop.Chat.Providers;

/// <summary>
/// Codex's inline completions (doc/technotes/inline-completion.md in OpenDevelop). One resident
/// <c>codex app-server</c> serves every request, each on its own ephemeral, read-only thread: about 2 s a request, against
/// 4-5 s for a <c>codex exec</c> process each time. Codex keeps the login, model and quota; the IDE holds no key.
/// </summary>
internal sealed class CodexInlineCompleter : IAsyncDisposable
{
	static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

	readonly string executable;
	readonly SemaphoreSlim startGate = new(1, 1);
	CodexAppServerClient? client;

	public CodexInlineCompleter(string executable) => this.executable = executable;

	public async Task<string?> GetInlineCompletionAsync(ChatInlineCompletionRequest request, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		if (request.Position < 0 || request.Position > request.Text.Length)
			return null;
		CodexAppServerClient codex = await GetClientAsync(Path.GetDirectoryName(request.FilePath), cancellationToken).ConfigureAwait(false);

		var thread = await codex.StartEphemeralThreadAsync(WorkingDirectory(request.FilePath), request.Model, cancellationToken).ConfigureAwait(false);
		string threadId = thread.GetProperty("thread").GetProperty("id").GetString()
			?? throw new InvalidOperationException("Codex started a thread without an id.");

		var answer = new StringBuilder();
		var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
		void OnNotification(string method, JsonElement parameters)
		{
			if (!IsForThread(parameters, threadId))
				return;
			if (method == "item/agentMessage/delta" && parameters.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.String) {
				lock (answer)
					answer.Append(delta.GetString());
			} else if (method == "turn/completed") {
				completed.TrySetResult(true);
			}
		}
		codex.Notification += OnNotification;
		string? turnId = null;
		try {
			// Started without the caller's token, so a cancellation always finds a turn id to interrupt: a turn whose
			// start was abandoned half-way would otherwise keep running and spend quota.
			var turn = await codex.StartTurnAsync(threadId, InlineCompletionPrompt.Build(request.FilePath, request.Text, request.Position), CancellationToken.None).ConfigureAwait(false);
			turnId = turn.TryGetProperty("turn", out var t) && t.TryGetProperty("id", out var id) ? id.GetString() : null;
			cancellationToken.ThrowIfCancellationRequested();
			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			timeout.CancelAfter(RequestTimeout);
			await completed.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
		} catch (OperationCanceledException) {
			// The editor moved on (or Codex took too long): stop the turn so it spends no more quota.
			if (turnId != null)
				_ = codex.InterruptTurnAsync(threadId, turnId, CancellationToken.None).ContinueWith(_ => { }, TaskScheduler.Default);
			throw;
		} finally {
			codex.Notification -= OnNotification;
		}
		string text;
		lock (answer)
			text = answer.ToString();
		return InlineCompletionPrompt.CleanAnswer(text);
	}

	async Task<CodexAppServerClient> GetClientAsync(string? workingDirectory, CancellationToken cancellationToken)
	{
		await startGate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try {
			if (client != null && !client.HasExited)
				return client;
			if (client != null)
				await client.DisposeAsync().ConfigureAwait(false);
			client = null;
			var started = CodexAppServerClient.Start(executable, workingDirectory ?? Environment.CurrentDirectory, TimeSpan.FromSeconds(30));
			try {
				await started.InitializeAsync(cancellationToken).ConfigureAwait(false);
			} catch {
				await started.DisposeAsync().ConfigureAwait(false);
				throw;
			}
			client = started;
			return started;
		} finally {
			startGate.Release();
		}
	}

	static string WorkingDirectory(string filePath)
	{
		string? directory = Path.GetDirectoryName(filePath);
		return !string.IsNullOrEmpty(directory) && Directory.Exists(directory) ? directory : Environment.CurrentDirectory;
	}

	static bool IsForThread(JsonElement parameters, string threadId)
		=> parameters.ValueKind != JsonValueKind.Object
		   || !parameters.TryGetProperty("threadId", out var id)
		   || id.ValueKind != JsonValueKind.String
		   || id.GetString() == threadId;

	public async ValueTask DisposeAsync()
	{
		var stopping = client;
		client = null;
		if (stopping != null)
			await stopping.DisposeAsync().ConfigureAwait(false);
		startGate.Dispose();
	}
}
