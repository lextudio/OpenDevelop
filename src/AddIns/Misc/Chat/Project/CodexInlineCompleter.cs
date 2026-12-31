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
		var answer = await RunTurnAsync(codex, thread, InlineCompletionPrompt.Build(request.FilePath, request.Text, request.Position), RequestTimeout, cancellationToken).ConfigureAwait(false);
		return InlineCompletionPrompt.CleanAnswer(answer.Text);
	}

	/// <summary>One answer on a thread of its own with the request's instructions in place of Codex's.</summary>
	public async Task<TextGenerationResult> GenerateTextAsync(TextGenerationRequest request, string? model, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		string directory = OneShot.WorkingDirectory();
		CodexAppServerClient codex = await GetClientAsync(directory, cancellationToken).ConfigureAwait(false);
		var thread = await codex.StartEphemeralThreadAsync(directory, model, cancellationToken, request.Instructions).ConfigureAwait(false);
		var answer = await RunTurnAsync(codex, thread, request.Prompt, OneShot.Timeout, cancellationToken).ConfigureAwait(false);
		if (answer.Error != null)
			throw new InvalidOperationException(answer.Error);
		return new TextGenerationResult(answer.Text, OneShot.Number(answer.Usage, "inputTokens"), OneShot.Number(answer.Usage, "outputTokens"));
	}

	/// <summary>Runs the thread's one turn. The error is what Codex gave up with, such as no credits.</summary>
	static async Task<(string Text, string? Error, JsonElement Usage)> RunTurnAsync(CodexAppServerClient codex, JsonElement thread, string prompt, TimeSpan requestTimeout, CancellationToken cancellationToken)
	{
		string threadId = thread.GetProperty("thread").GetProperty("id").GetString()
			?? throw new InvalidOperationException("Codex started a thread without an id.");

		var answer = new StringBuilder();
		string? error = null;
		JsonElement usage = default;
		var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
		void OnNotification(string method, JsonElement parameters)
		{
			if (!IsForThread(parameters, threadId))
				return;
			if (method == "item/agentMessage/delta" && parameters.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.String) {
				lock (answer)
					answer.Append(delta.GetString());
			} else if (method == "thread/tokenUsage/updated" && parameters.TryGetProperty("tokenUsage", out var tokens) && tokens.TryGetProperty("total", out var total)) {
				usage = total.Clone();
			} else if (method == "error" && !(parameters.TryGetProperty("willRetry", out var retry) && retry.ValueKind == JsonValueKind.True)) {
				error = parameters.TryGetProperty("error", out var details) && details.TryGetProperty("message", out var message) ? message.GetString() : null;
				error ??= "Codex reported an error.";
			} else if (method == "turn/completed") {
				if (error == null && parameters.TryGetProperty("turn", out var ended) && ended.TryGetProperty("error", out var failure) && failure.ValueKind == JsonValueKind.Object)
					error = failure.TryGetProperty("message", out var reason) && reason.GetString() is { Length: > 0 } said ? said : "Codex reported an error.";
				completed.TrySetResult(true);
			}
		}
		codex.Notification += OnNotification;
		string? turnId = null;
		try {
			// Started without the caller's token, so a cancellation always finds a turn id to interrupt: a turn whose
			// start was abandoned half-way would otherwise keep running and spend quota.
			var turn = await codex.StartTurnAsync(threadId, prompt, CancellationToken.None).ConfigureAwait(false);
			turnId = turn.TryGetProperty("turn", out var t) && t.TryGetProperty("id", out var id) ? id.GetString() : null;
			cancellationToken.ThrowIfCancellationRequested();
			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			timeout.CancelAfter(requestTimeout);
			if (await Task.WhenAny(completed.Task, codex.Ended).WaitAsync(timeout.Token).ConfigureAwait(false) != completed.Task && !completed.Task.IsCompleted)
				throw new InvalidOperationException(ChatStrings.Format("Error.Ended", "Codex"));
		} catch (OperationCanceledException) {
			// The editor moved on (or Codex took too long): stop the turn so it spends no more quota.
			if (turnId != null)
				_ = codex.InterruptTurnAsync(threadId, turnId, CancellationToken.None).ContinueWith(_ => { }, TaskScheduler.Default);
			if (!cancellationToken.IsCancellationRequested)
				throw new TimeoutException(ChatStrings.Format("Error.NotFinished", "Codex", (int)requestTimeout.TotalSeconds));
			throw;
		} finally {
			codex.Notification -= OnNotification;
		}
		string text;
		lock (answer)
			text = answer.ToString();
		return (text, error, usage);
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
