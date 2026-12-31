using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using OpenDevelop.Chat.Sessions;

namespace OpenDevelop.Chat.Providers;

public sealed class CodexSessionProvider : IChatSessionProvider, IChatStreamingSessionProvider, IChatInlineCompletionProvider, IChatTextProvider, IChatSteeringProvider, IChatModelProvider, IChatSessionCreator
{
	string? model;

	// Codex saves a thread with its first turn, so a conversation started in the window has an id of its own until its first
	// message starts the thread. The window keeps using that id; these map it to the thread for this process's lifetime.
	const string DraftPrefix = "draft-";
	readonly object draftGate = new();
	readonly Dictionary<string, ChatSessionSummary> drafts = new(StringComparer.Ordinal);
	readonly Dictionary<string, string> threads = new(StringComparer.Ordinal);

	/// <summary>The thread a conversation of the window is; null for a draft whose first message has not been sent.</summary>
	internal string? ThreadOf(string sessionId)
	{
		lock (draftGate) {
			if (threads.TryGetValue(sessionId, out var thread))
				return thread;
			return drafts.ContainsKey(sessionId) ? null : sessionId;
		}
	}

	/// <inheritdoc/>
	public Task<ChatSessionSummary> CreateSessionAsync(string workspaceDirectory, CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrWhiteSpace(workspaceDirectory))
			throw new ArgumentException("A workspace directory is required.", nameof(workspaceDirectory));
		var now = DateTimeOffset.Now;
		var summary = new ChatSessionSummary(
			new ChatSessionReference(ProviderId, DraftPrefix + Guid.NewGuid().ToString("N"), Path.GetFullPath(workspaceDirectory)),
			"New conversation", now, now);
		lock (draftGate)
			drafts[summary.Reference.SessionId] = summary;
		return Task.FromResult(summary);
	}

	/// <summary>The threads as the window knows them: a started draft under its own id, an unstarted one as it is.</summary>
	internal IReadOnlyList<ChatSessionSummary> WithDrafts(IReadOnlyList<ChatSessionSummary> listed, ChatSessionQuery query)
	{
		lock (draftGate) {
			if (drafts.Count == 0)
				return listed;
			var byThread = threads.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal);
			var result = listed.Select(item => byThread.TryGetValue(item.Reference.SessionId, out var draft)
				? item with { Reference = item.Reference with { SessionId = draft } }
				: item).ToList();
			string workspace = Path.GetFullPath(query.WorkspaceDirectory);
			foreach (var (id, draft) in drafts) {
				if (!threads.ContainsKey(id) && (query.AllProjects || string.Equals(draft.Reference.WorkspaceDirectory, workspace, StringComparison.Ordinal)))
					result.Insert(0, draft);
			}
			return result;
		}
	}

	/// <summary>Records that the draft <paramref name="draftId"/> is now the thread <paramref name="threadId"/>.</summary>
	internal void Started(string draftId, string threadId)
	{
		lock (draftGate)
			threads[draftId] = threadId;
	}

	/// <inheritdoc/>
	public string? Model {
		get => model;
		set => model = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
	}

	/// <inheritdoc/>
	public string? Effort { get; set; }

	/// <inheritdoc/>
	public bool Fast { get; set; }

	/// <summary>
	/// The models Codex shows in its own picker: its model cache (<c>$CODEX_HOME/models_cache.json</c>, refreshed by
	/// Codex itself), the entries it lists rather than hides, in its priority order, with its description.
	/// </summary>
	public async Task<IReadOnlyList<ChatModelChoice>> ListModelsAsync(CancellationToken cancellationToken = default)
	{
		var home = Environment.GetEnvironmentVariable("CODEX_HOME");
		if (string.IsNullOrWhiteSpace(home))
			home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
		var cache = Path.Combine(home, "models_cache.json");
		if (!File.Exists(cache))
			return Array.Empty<ChatModelChoice>();
		try {
			await using var stream = File.OpenRead(cache);
			using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
			return ParseModelCache(document.RootElement);
		} catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) {
			return Array.Empty<ChatModelChoice>();
		}
	}

	internal static IReadOnlyList<ChatModelChoice> ParseModelCache(JsonElement root)
	{
		var models = GetProperty(root, "models");
		if (models.ValueKind != JsonValueKind.Array)
			return Array.Empty<ChatModelChoice>();
		return ChatModelNames.MarkNewest(models.EnumerateArray()
			.Where(entry => GetString(GetProperty(entry, "visibility")) is null or "list")
			.Where(entry => !string.IsNullOrWhiteSpace(GetString(GetProperty(entry, "slug"))))
			.OrderBy(entry => GetProperty(entry, "priority") is { ValueKind: JsonValueKind.Number } priority ? priority.GetDouble() : double.MaxValue)
			.Select(entry => {
				string slug = GetString(GetProperty(entry, "slug"))!;
				return new ChatModelChoice(slug, GetString(GetProperty(entry, "description"))) {
					Name = ChatModelNames.Format(GetString(GetProperty(entry, "display_name")), slug),
					Efforts = Items(entry, "supported_reasoning_levels").Select(level => GetString(GetProperty(level, "effort"))).OfType<string>().ToArray(),
					DefaultEffort = GetString(GetProperty(entry, "default_reasoning_level")),
					FastDescription = Items(entry, "service_tiers").Where(tier => GetString(GetProperty(tier, "id")) == FastTier)
						.Select(tier => GetString(GetProperty(tier, "description")) ?? "Faster answers").FirstOrDefault(),
				};
			})
			.ToArray());
	}

	/// <summary>The service tier that Codex shows as "Fast"; in its configuration it is called "fast".</summary>
	internal const string FastTier = "priority";

	static IEnumerable<JsonElement> Items(JsonElement element, string name)
		=> GetProperty(element, name) is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray() : Enumerable.Empty<JsonElement>();

	static string? GetString(JsonElement element) => element.ValueKind == JsonValueKind.String ? element.GetString() : null;

	/// <summary>The command, then <c>-m model</c> when one is picked, then the rest.</summary>
	string[] WithModel(string[] command, string[] rest)
	{
		var options = new List<string>(command);
		if (model != null)
			options.AddRange(new[] { "-m", model });
		if (Effort != null)
			options.AddRange(new[] { "-c", "model_reasoning_effort=" + Effort });
		if (Fast)
			options.AddRange(new[] { "-c", "service_tier=fast" });
		return options.Concat(rest).ToArray();
	}

	readonly Lazy<CodexInlineCompleter> completer;

	/// <summary>Through one resident <c>codex app-server</c> (<see cref="CodexInlineCompleter"/>), created once.</summary>
	public Task<string?> GetInlineCompletionAsync(ChatInlineCompletionRequest request, CancellationToken cancellationToken)
		=> completer.Value.GetInlineCompletionAsync(request, cancellationToken);

	/// <inheritdoc/>
	public string? DefaultTextModel => null;

	public Task<TextGenerationResult> GenerateTextAsync(TextGenerationRequest request, string? model, CancellationToken cancellationToken)
		=> completer.Value.GenerateTextAsync(request, model, cancellationToken);

	const string ProviderId = "codex";
	readonly string executable;
	readonly TimeSpan processTimeout;

	public CodexSessionProvider(string? executable = null, TimeSpan? processTimeout = null)
	{
		this.executable = string.IsNullOrWhiteSpace(executable) ? ResolveExecutable() : executable;
		completer = new Lazy<CodexInlineCompleter>(() => new CodexInlineCompleter(this.executable), LazyThreadSafetyMode.ExecutionAndPublication);
		this.processTimeout = processTimeout ?? TimeSpan.FromSeconds(30);
	}

	public string Id => ProviderId;
	public string DisplayName => "Codex";
	public string InstallHint =>
		ChatStrings.Format("Error.NotAvailable", DisplayName, "codex", "OD_CODEX_BIN");
	public ChatProviderCapabilities Capabilities =>
		ChatProviderCapabilities.ListSessions |
		ChatProviderCapabilities.LoadTranscript |
		ChatProviderCapabilities.ResumeInTerminal |
		ChatProviderCapabilities.AllProjects |
		ChatProviderCapabilities.NewSession |
		ChatProviderCapabilities.SendPrompt |
		ChatProviderCapabilities.StreamUpdates;

	public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
	{
		try {
			await ChatProcessRunner.RunAsync(
				executable,
				new[] { "--version" },
				Environment.CurrentDirectory,
				TimeSpan.FromSeconds(10),
				cancellationToken).ConfigureAwait(false);
			return true;
		} catch (ChatProviderUnavailableException) {
			return false;
		} catch (InvalidOperationException) {
			return false;
		} catch (TimeoutException) {
			return false;
		}
	}

	public async Task<IReadOnlyList<ChatSessionSummary>> ListSessionsAsync(ChatSessionQuery query, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(query);
		await using var client = CodexAppServerClient.Start(executable, query.WorkspaceDirectory, processTimeout);
		await client.InitializeAsync(cancellationToken).ConfigureAwait(false);
		var result = await client.ListThreadsAsync(query, cancellationToken).ConfigureAwait(false);
		return WithDrafts(ParseThreadList(result, query.WorkspaceDirectory), query);
	}

	public async Task<ChatTranscript> LoadTranscriptAsync(ChatSessionReference session, CancellationToken cancellationToken = default)
	{
		ValidateSession(session);
		if (ThreadOf(session.SessionId) is not { } thread) {
			lock (draftGate)
				return new ChatTranscript(drafts[session.SessionId], Array.Empty<ChatTranscriptMessage>());
		}
		await using var client = CodexAppServerClient.Start(executable, session.WorkspaceDirectory, processTimeout);
		await client.InitializeAsync(cancellationToken).ConfigureAwait(false);
		var result = await client.ReadThreadAsync(thread, cancellationToken).ConfigureAwait(false);
		var transcript = ParseTranscript(result, session);
		return thread == session.SessionId ? transcript : transcript with { Session = transcript.Session with { Reference = session } };
	}

	public async Task SendPromptAsync(ChatSessionReference session, string prompt, CancellationToken cancellationToken = default)
	{
		ValidateSession(session);
		if (string.IsNullOrWhiteSpace(prompt))
			throw new ArgumentException("A prompt is required.", nameof(prompt));
		string thread = ThreadOf(session.SessionId) ?? throw new NotSupportedException("A new conversation starts with a streamed reply.");
		await ChatProcessRunner.RunAsync(
			executable,
			WithModel(new[] { "exec", "resume" }, new[] { "--json", thread, prompt }),
			session.WorkspaceDirectory,
			TimeSpan.FromMinutes(10),
			cancellationToken).ConfigureAwait(false);
	}

	public async IAsyncEnumerable<ChatStreamEvent> StreamPromptAsync(
		ChatSessionReference session,
		string prompt,
		Func<ChatPermissionRequest, CancellationToken, Task<ChatPermissionDecision>>? permissionHandler = null,
		[EnumeratorCancellation] CancellationToken cancellationToken = default)
	{
		ValidateSession(session);
		if (string.IsNullOrWhiteSpace(prompt))
			throw new ArgumentException("A prompt is required.", nameof(prompt));

		await using var client = CodexAppServerClient.Start(executable, session.WorkspaceDirectory, processTimeout);
		await client.InitializeAsync(cancellationToken).ConfigureAwait(false);
		// Null until a draft's thread has been started below; notifications before that are not this conversation's.
		string? threadId = ThreadOf(session.SessionId);

		var channel = Channel.CreateUnbounded<ChatStreamEvent>(new UnboundedChannelOptions {
			SingleReader = true,
		});
		string? turnError = null;
		void Handler(string method, JsonElement payload)
		{
			if (threadId == null || !MatchesThread(payload, threadId))
				return;
			if (method == "turn/completed") {
				if (payload.TryGetProperty("turn", out var turn) && GetProperty(turn, "error") is { ValueKind: JsonValueKind.Object } error)
					turnError = GetString(error, "message") ?? error.GetRawText();
				channel.Writer.TryWrite(new ChatStreamEvent(ChatStreamEventKind.Completed));
				channel.Writer.TryComplete();
				return;
			}
			var item = ParseNotification(method, payload);
			if (item != null)
				channel.Writer.TryWrite(item);
		}

		client.Notification += Handler;
		using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		lifetime.CancelAfter(TimeSpan.FromMinutes(10));

		async Task<JsonElement> HandleServerRequestAsync(string method, JsonElement payload)
		{
			if (threadId == null || !MatchesThread(payload, threadId))
				throw new NotSupportedException("Codex requested an approval for another thread.");
			var request = ParsePermissionRequest(method, payload);
			if (request == null)
				throw new NotSupportedException("Unsupported Codex app-server request: " + method);
			if (permissionHandler == null)
				return CreatePermissionResponse(ChatPermissionDecision.Deny);
			var decision = await permissionHandler(request, lifetime.Token).ConfigureAwait(false);
			return CreatePermissionResponse(decision);
		}

		client.ServerRequest += HandleServerRequestAsync;
		RunningTurn? turnRunning = null;
		try {
			try {
				var agent = await ChatAgentSettingsForCodex.ReadAsync(session.WorkspaceDirectory, lifetime.Token).ConfigureAwait(false);
				if (threadId == null) {
					var thread = await client.StartThreadAsync(session.WorkspaceDirectory, lifetime.Token, agent).ConfigureAwait(false);
					var id = GetString(GetProperty(thread, "thread"), "id") ?? throw new InvalidOperationException(ChatStrings.Format("Error.NoSession", "Codex"));
					Started(session.SessionId, id);
					threadId = id;
				} else {
					await client.ResumeThreadAsync(threadId, lifetime.Token, agent).ConfigureAwait(false);
				}
				var started = await client.StartTurnAsync(threadId, prompt, lifetime.Token, Model, Effort, Fast).ConfigureAwait(false);
				if (GetString(GetProperty(started, "turn"), "id") is { } turnId)
					running = turnRunning = new RunningTurn(client, threadId, turnId);
			} catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
				throw new TimeoutException(ChatStrings.Format("Error.NotAnswered", "Codex", "turn/start", 600));
			}

			var reader = channel.Reader.ReadAllAsync(lifetime.Token).GetAsyncEnumerator(cancellationToken);
			try {
				while (true) {
					ChatStreamEvent item;
					try {
						if (!await reader.MoveNextAsync().ConfigureAwait(false))
							break;
						item = reader.Current;
						lifetime.CancelAfter(TimeSpan.FromMinutes(10));
					} catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
						throw new TimeoutException(ChatStrings.Format("Error.NotFinished", "Codex", 600));
					}
					if (item.Kind == ChatStreamEventKind.Completed && !string.IsNullOrWhiteSpace(turnError))
						throw new InvalidOperationException(ChatStrings.Format("Error.FailedWith", "Codex", turnError));
					yield return item;
					if (item.Kind == ChatStreamEventKind.Completed)
						yield break;
				}
			} finally {
				await reader.DisposeAsync().ConfigureAwait(false);
			}
		} finally {
			if (turnRunning != null) {
				Interlocked.CompareExchange(ref running, null, turnRunning);
				if (cancellationToken.IsCancellationRequested)
					await turnRunning.InterruptAsync().ConfigureAwait(false);
			}
			client.ServerRequest -= HandleServerRequestAsync;
			client.Notification -= Handler;
			channel.Writer.TryComplete();
		}
	}

	RunningTurn? running;

	sealed record RunningTurn(CodexAppServerClient Client, string ThreadId, string TurnId)
	{
		/// <summary>Lets Codex end the turn itself, so that the thread keeps what was done so far.</summary>
		public async Task InterruptAsync()
		{
			using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
			try {
				await Client.InterruptTurnAsync(ThreadId, TurnId, limit.Token).ConfigureAwait(false);
			} catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or TimeoutException or IOException) {
				// The turn is over, or the server goes down with the client.
			}
		}
	}

	/// <inheritdoc/>
	public async Task<bool> SteerAsync(ChatSessionReference session, string prompt, CancellationToken cancellationToken = default)
	{
		ValidateSession(session);
		if (Volatile.Read(ref running) is not { } turn || turn.ThreadId != ThreadOf(session.SessionId))
			return false;
		try {
			await turn.Client.SteerTurnAsync(turn.ThreadId, turn.TurnId, prompt, cancellationToken).ConfigureAwait(false);
			return true;
		} catch (Exception ex) when (ex is InvalidOperationException or IOException) {
			// "no active turn to steer": it ended in between.
			return false;
		}
	}

	public ChatSessionLaunchInfo CreateLaunchInfo(ChatSessionReference session)
	{
		ValidateSession(session);
		string thread = ThreadOf(session.SessionId) ?? throw new InvalidOperationException("Send the conversation's first message before opening it in a terminal.");
		return new ChatSessionLaunchInfo(
			executable,
			WithModel(new[] { "resume" }, new[] { "-C", session.WorkspaceDirectory, thread }),
			session.WorkspaceDirectory,
			"Codex — " + thread,
			"codex:" + thread);
	}

	public ChatSessionLaunchInfo CreateNewSessionLaunchInfo(string workspaceDirectory)
	{
		if (string.IsNullOrWhiteSpace(workspaceDirectory))
			throw new ArgumentException("A workspace directory is required.", nameof(workspaceDirectory));
		return new ChatSessionLaunchInfo(
			executable,
			WithModel(Array.Empty<string>(), new[] { "-C", workspaceDirectory }),
			workspaceDirectory,
			"Codex — new session",
			"codex:new:" + Guid.NewGuid().ToString("D"));
	}

	internal static IReadOnlyList<ChatSessionSummary> ParseThreadList(JsonElement result, string fallbackDirectory)
	{
		var sessions = new List<ChatSessionSummary>();
		if (!result.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
			return sessions;
		foreach (var item in data.EnumerateArray()) {
			var id = GetString(item, "id") ?? GetString(item, "sessionId");
			if (string.IsNullOrWhiteSpace(id))
				continue;
			var directory = GetString(item, "cwd") ?? fallbackDirectory;
			var projectId = GetString(item, "projectId");
			var preview = GetString(item, "preview");
			var title = GetString(item, "name");
			if (string.IsNullOrWhiteSpace(title))
				title = FirstLine(preview) ?? ChatStrings.Text("UntitledSession");
			var created = GetSecondsTimestamp(item, "createdAt");
			var updated = GetSecondsTimestamp(item, "updatedAt") ?? created;
			sessions.Add(new ChatSessionSummary(
				new ChatSessionReference(ProviderId, id, directory, projectId),
				title,
				created,
				updated,
				preview));
		}
		return sessions;
	}

	internal static ChatTranscript ParseTranscript(JsonElement result, ChatSessionReference expectedSession)
	{
		ValidateSession(expectedSession);
		if (!result.TryGetProperty("thread", out var thread) || thread.ValueKind != JsonValueKind.Object)
			throw new InvalidOperationException(ChatStrings.Format("Error.NoSession", "Codex"));

		var id = GetString(thread, "id") ?? expectedSession.SessionId;
		var directory = GetString(thread, "cwd") ?? expectedSession.WorkspaceDirectory;
		var projectId = GetString(thread, "projectId") ?? expectedSession.ProjectId;
		var title = GetString(thread, "name");
		if (string.IsNullOrWhiteSpace(title))
			title = FirstLine(GetString(thread, "preview")) ?? ChatStrings.Text("UntitledSession");
		var reference = expectedSession with {
			SessionId = id,
			WorkspaceDirectory = directory,
			ProjectId = projectId,
		};
		var created = GetSecondsTimestamp(thread, "createdAt");
		var updated = GetSecondsTimestamp(thread, "updatedAt") ?? created;
		var summary = new ChatSessionSummary(reference, title, created, updated);
		var messages = new List<ChatTranscriptMessage>();

		if (thread.TryGetProperty("turns", out var turns) && turns.ValueKind == JsonValueKind.Array) {
			foreach (var turn in turns.EnumerateArray()) {
				var turnTime = GetSecondsTimestamp(turn, "startedAt");
				if (!turn.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
					continue;
				foreach (var item in items.EnumerateArray())
					AddItem(messages, item, turnTime);
			}
		}
		return new ChatTranscript(summary, messages);
	}

	static void AddItem(List<ChatTranscriptMessage> messages, JsonElement item, DateTimeOffset? turnTime)
	{
		var type = GetString(item, "type");
		var timestamp = GetMillisecondsTimestamp(item, "startedAtMs") ?? turnTime;
		switch (type) {
			case "userMessage":
				var userText = ExtractUserText(item);
				if (!string.IsNullOrEmpty(userText))
					messages.Add(new ChatTranscriptMessage(ChatMessageRole.User, userText, timestamp));
				break;
			case "agentMessage":
				var agentText = GetString(item, "text");
				if (!string.IsNullOrEmpty(agentText))
					messages.Add(new ChatTranscriptMessage(ChatMessageRole.Assistant, agentText, timestamp));
				break;
			case "commandExecution":
				var command = GetString(item, "command") ?? string.Empty;
				var output = GetString(item, "aggregatedOutput");
				messages.Add(new ChatTranscriptMessage(
					ChatMessageRole.Tool,
					string.Empty,
					timestamp,
					new[] {
						new ChatToolCallSummary(
							GetString(item, "id") ?? string.Empty,
							"Command",
							GetString(item, "status") ?? "unknown",
							command,
							output),
					}));
				break;
		}
	}

	static string? ExtractUserText(JsonElement item)
	{
		if (!item.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
			return null;
		var parts = new List<string>();
		foreach (var part in content.EnumerateArray()) {
			var type = GetString(part, "type");
			if ((type == "text" || type == "input_text") && GetString(part, "text") is { Length: > 0 } text)
				parts.Add(text);
		}
		return parts.Count == 0 ? null : string.Join(Environment.NewLine, parts);
	}

	static string? FirstLine(string? value)
	{
		if (string.IsNullOrWhiteSpace(value))
			return null;
		var line = value.Split('\n').Select(candidate => candidate.Trim()).FirstOrDefault(candidate => candidate.Length > 0);
		if (string.IsNullOrEmpty(line))
			return null;
		return line.Length <= 120 ? line : line[..117] + "...";
	}

	internal static string ResolveExecutable()
	{
		var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		var desktop = new List<string>();
		if (OperatingSystem.IsMacOS()) {
			// The ChatGPT desktop app ships the Codex CLI (codex-cli 0.177.4 in the app checked); a stand-alone Codex app
			// would keep it in the same place.
			foreach (var applications in new[] { "/Applications", Path.Combine(home, "Applications") }) {
				desktop.Add(Path.Combine(applications, "ChatGPT.app", "Contents", "Resources", "codex-cli", "bin", "codex"));
				desktop.Add(Path.Combine(applications, "Codex.app", "Contents", "Resources", "codex-cli", "bin", "codex"));
			}
		}
		return ChatExecutableLocator.Resolve("OD_CODEX_BIN", "codex", Array.Empty<string>(), desktop);
	}

	static void ValidateSession(ChatSessionReference session)
	{
		ArgumentNullException.ThrowIfNull(session);
		if (!string.Equals(session.ProviderId, ProviderId, StringComparison.Ordinal))
			throw new ArgumentException("The session does not belong to the Codex provider.", nameof(session));
		if (string.IsNullOrWhiteSpace(session.SessionId))
			throw new ArgumentException("A session id is required.", nameof(session));
		if (string.IsNullOrWhiteSpace(session.WorkspaceDirectory))
			throw new ArgumentException("A workspace directory is required.", nameof(session));
	}

	static JsonElement GetProperty(JsonElement element, string name)
		=> element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

	internal static ChatStreamEvent? ParseNotification(string method, JsonElement payload)
	{
		switch (method) {
			case "item/agentMessage/delta":
				if (payload.ValueKind == JsonValueKind.Object
					&& payload.TryGetProperty("delta", out var delta)
					&& delta.ValueKind == JsonValueKind.String
					&& delta.GetString() is { Length: > 0 } text)
					return new ChatStreamEvent(ChatStreamEventKind.AssistantDelta, text);
				return null;
			case "item/reasoning/textDelta":
			case "item/reasoning/summaryTextDelta":
				if (payload.ValueKind == JsonValueKind.Object
					&& payload.TryGetProperty("delta", out var reasoning)
					&& reasoning.ValueKind == JsonValueKind.String
					&& reasoning.GetString() is { Length: > 0 } reasoningText)
					return new ChatStreamEvent(ChatStreamEventKind.ReasoningDelta, reasoningText);
				return null;
			case "item/started":
			case "item/completed":
				if (payload.ValueKind == JsonValueKind.Object
					&& payload.TryGetProperty("item", out var item)
					&& GetString(item, "type") == "commandExecution") {
					return new ChatStreamEvent(
						ChatStreamEventKind.ToolCall,
						ToolCall: new ChatToolCallSummary(
							GetString(item, "id") ?? string.Empty,
							"Command",
							GetString(item, "status") ?? "unknown",
							GetString(item, "command"),
							GetString(item, "aggregatedOutput")));
				}
				return null;
			case "turn/completed":
				return new ChatStreamEvent(ChatStreamEventKind.Completed);
			default:
				return null;
		}
	}

	/// <summary>
	/// Turns an app-server approval request into the request the Chat pad shows. Methods the
	/// pad cannot answer return null so the caller refuses them instead of guessing.
	/// </summary>
	internal static ChatPermissionRequest? ParsePermissionRequest(string method, JsonElement payload)
	{
		if (payload.ValueKind != JsonValueKind.Object)
			return null;
		var requestId = GetString(payload, "itemId") ?? GetString(payload, "approvalId") ?? string.Empty;
		switch (method) {
			case "item/commandExecution/requestApproval":
				return new ChatPermissionRequest(
					requestId,
					ChatPermissionKind.Command,
					"Run a command",
					GetString(payload, "command"),
					GetString(payload, "reason"));
			case "item/fileChange/requestApproval":
				return new ChatPermissionRequest(
					requestId,
					ChatPermissionKind.FileChange,
					"Change files",
					GetString(payload, "grantRoot"),
					GetString(payload, "reason"));
			default:
				return null;
		}
	}

	internal static JsonElement CreatePermissionResponse(ChatPermissionDecision decision)
		=> JsonSerializer.SerializeToElement(new {
			decision = decision == ChatPermissionDecision.Allow ? "accept" : "decline",
		});

	static bool MatchesThread(JsonElement payload, string threadId)
	{
		if (payload.ValueKind != JsonValueKind.Object)
			return false;
		if (!payload.TryGetProperty("threadId", out var value))
			return true;
		return value.ValueKind == JsonValueKind.String
			&& string.Equals(value.GetString(), threadId, StringComparison.Ordinal);
	}

	static string? GetString(JsonElement element, string name)
	{
		var value = GetProperty(element, name);
		return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
	}

	static DateTimeOffset? GetSecondsTimestamp(JsonElement element, string name)
	{
		var value = GetProperty(element, name);
		if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var seconds))
			return null;
		try {
			return DateTimeOffset.FromUnixTimeSeconds(seconds);
		} catch (ArgumentOutOfRangeException) {
			return null;
		}
	}

	static DateTimeOffset? GetMillisecondsTimestamp(JsonElement element, string name)
	{
		var value = GetProperty(element, name);
		if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var milliseconds))
			return null;
		try {
			return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
		} catch (ArgumentOutOfRangeException) {
			return null;
		}
	}
}
