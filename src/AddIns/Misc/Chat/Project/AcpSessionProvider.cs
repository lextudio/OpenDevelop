using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using OpenDevelop.Chat.Sessions;
using static OpenDevelop.Chat.Providers.AcpClient;

namespace OpenDevelop.Chat.Providers;

/// <summary>
/// An agent another extension added (<see cref="IChatAgentSource"/>), over the Agent Client Protocol. Each operation has an
/// agent process of its own, so that a reply, a stop and a session that went on in a terminal do not affect one another.
/// </summary>
public sealed class AcpSessionProvider : IChatSessionProvider, IChatStreamingSessionProvider, IChatSteeringProvider, IChatModelProvider, IChatInlineCompletionProvider, IChatTextProvider
{
	const int MaxSessions = 100;
	// Each model is asked for its efforts; with more models than this only the current one is.
	const int MaxModelsWithEfforts = 40;
	static readonly TimeSpan DiscardTime = TimeSpan.FromSeconds(10);
	static readonly TimeSpan StopTime = TimeSpan.FromSeconds(5);

	readonly ChatAgentDescription agent;
	readonly TimeSpan requestTimeout;
	RunningReply? running;

	public AcpSessionProvider(ChatAgentDescription agent, TimeSpan? requestTimeout = null)
	{
		this.agent = agent ?? throw new ArgumentNullException(nameof(agent));
		this.requestTimeout = requestTimeout ?? TimeSpan.FromSeconds(60);
	}

	// Looked up each time: the user may install the agent while the IDE runs.
	string Executable => agent.CommandVariable is { Length: > 0 } variable
		? ChatExecutableLocator.Resolve(variable, agent.Command, Array.Empty<string>(), Array.Empty<string>())
		: Path.IsPathRooted(agent.Command) ? agent.Command : ChatExecutableLocator.FindOnSearchPath(agent.Command) ?? agent.Command;

	public string Id => agent.Id;
	public string DisplayName => agent.Name;
	public string? Badge => string.IsNullOrWhiteSpace(agent.Badge) ? null : agent.Badge.Trim() is { Length: > 3 } badge ? badge[..3] : agent.Badge.Trim();
	public string InstallHint => string.IsNullOrWhiteSpace(agent.InstallHint)
		? $"{agent.Name} is not available. Install it and make sure '{agent.Command}' is on PATH."
		: agent.InstallHint;

	public ChatProviderCapabilities Capabilities =>
		ChatProviderCapabilities.ListSessions |
		ChatProviderCapabilities.LoadTranscript |
		ChatProviderCapabilities.AllProjects |
		ChatProviderCapabilities.SendPrompt |
		ChatProviderCapabilities.StreamUpdates |
		ChatProviderCapabilities.Cancel |
		(agent.NewTerminalArguments == null ? 0 : ChatProviderCapabilities.NewSession) |
		(agent.ResumeTerminalArguments == null ? 0 : ChatProviderCapabilities.ResumeInTerminal);

	/// <inheritdoc/>
	public string? Model { get; set; }

	/// <inheritdoc/>
	public string? Effort { get; set; }

	/// <inheritdoc/>
	/// <remarks>The protocol has no common form of it, so no model says it has a fast mode.</remarks>
	public bool Fast { get; set; }

	public Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
		=> Task.FromResult(File.Exists(Executable));

	Task<AcpClient> StartAsync(string workingDirectory, CancellationToken cancellationToken)
		=> AcpClient.StartAsync(Executable, agent, workingDirectory, requestTimeout, cancellationToken);

	public async Task<IReadOnlyList<ChatSessionSummary>> ListSessionsAsync(ChatSessionQuery query, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(query);
		await using var client = await StartAsync(query.WorkspaceDirectory, cancellationToken).ConfigureAwait(false);
		var sessions = new List<ChatSessionSummary>();
		string? cursor = null;
		do {
			var page = await client.ListSessionsAsync(query.AllProjects ? null : Path.GetFullPath(query.WorkspaceDirectory), cursor, cancellationToken).ConfigureAwait(false);
			foreach (var item in Items(page, "sessions")) {
				if (ParseSession(item) is { } session && !OneShot.IsWorkingDirectory(session.Reference.WorkspaceDirectory))
					sessions.Add(session);
			}
			string? next = String(page, "nextCursor");
			cursor = next == cursor ? null : next;
		} while (cursor != null && sessions.Count < MaxSessions);
		return sessions.OrderByDescending(session => session.UpdatedAt ?? DateTimeOffset.MinValue).Take(MaxSessions).ToArray();
	}

	ChatSessionSummary? ParseSession(JsonElement item)
	{
		if (String(item, "sessionId") is not { Length: > 0 } id || String(item, "cwd") is not { Length: > 0 } directory)
			return null;
		DateTimeOffset? updated = DateTimeOffset.TryParse(String(item, "updatedAt"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time.ToLocalTime() : null;
		string title = String(item, "title")?.ReplaceLineEndings(" ").Trim() is { Length: > 0 } text ? text : id;
		return new ChatSessionSummary(new ChatSessionReference(Id, id, directory), title, UpdatedAt: updated);
	}

	public async Task<ChatTranscript> LoadTranscriptAsync(ChatSessionReference session, CancellationToken cancellationToken = default)
	{
		Validate(session);
		await using var client = await StartAsync(session.WorkspaceDirectory, cancellationToken).ConfigureAwait(false);
		var transcript = new AcpTranscript();
		client.Notification += (method, message) => {
			if (Update(method, message, session.SessionId) is { } update)
				transcript.Add(update);
		};
		await client.LoadSessionAsync(session.SessionId, session.WorkspaceDirectory, cancellationToken).ConfigureAwait(false);
		return new ChatTranscript(new ChatSessionSummary(session, transcript.Title ?? session.SessionId), transcript.ToMessages());
	}

	public async Task SendPromptAsync(ChatSessionReference session, string prompt, CancellationToken cancellationToken = default)
	{
		await foreach (var _ in StreamPromptAsync(session, prompt, null, cancellationToken).ConfigureAwait(false)) {
		}
	}

	public async IAsyncEnumerable<ChatStreamEvent> StreamPromptAsync(
		ChatSessionReference session,
		string prompt,
		Func<ChatPermissionRequest, CancellationToken, Task<ChatPermissionDecision>>? permissionHandler = null,
		[EnumeratorCancellation] CancellationToken cancellationToken = default)
	{
		Validate(session);
		if (string.IsNullOrWhiteSpace(prompt))
			throw new ArgumentException("A prompt is required.", nameof(prompt));

		await using var client = await StartAsync(session.WorkspaceDirectory, cancellationToken).ConfigureAwait(false);
		// The protocol has no instructions of its own: the IDE's server sends them.
		if (ChatAgentContext.Current is { } context)
			client.McpServers = (await context.GetServersAsync(session.WorkspaceDirectory, cancellationToken).ConfigureAwait(false))
				.Select(server => server.Name == ChatAgentContext.ServerName ? server with { Url = server.Url + ChatToolServer.InstructionsQuery } : server).ToArray();
		var opened = await client.ResumeSessionAsync(session.SessionId, session.WorkspaceDirectory, cancellationToken).ConfigureAwait(false);
		await SetModelAsync(client, session.SessionId, opened, Model, Effort, cancellationToken).ConfigureAwait(false);
		var reply = new RunningReply(client, session.SessionId);
		running = reply;
		try {
			for (string? next = prompt; next != null; next = await reply.TakeUnansweredAsync().ConfigureAwait(false)) {
				await foreach (var item in StreamReplyAsync(client, session.SessionId, next, permissionHandler, cancellationToken, reply.Parser).ConfigureAwait(false))
					yield return item;
			}
		} finally {
			Interlocked.CompareExchange(ref running, null, reply);
		}
		yield return new ChatStreamEvent(ChatStreamEventKind.Completed);
	}

	/// <summary>The updates of one reply, up to its end.</summary>
	static async IAsyncEnumerable<ChatStreamEvent> StreamReplyAsync(
		AcpClient client,
		string sessionId,
		string prompt,
		Func<ChatPermissionRequest, CancellationToken, Task<ChatPermissionDecision>>? permissionHandler,
		[EnumeratorCancellation] CancellationToken cancellationToken,
		AcpReply parser,
		Action<JsonElement>? onEnd = null)
	{
		var events = Channel.CreateUnbounded<ChatStreamEvent>();
		void Read(string method, JsonElement message)
		{
			if (Update(method, message, sessionId) is { } update) {
				foreach (var item in parser.Parse(update))
					events.Writer.TryWrite(item);
			}
		}
		async Task<JsonElement> Answer(string method, JsonElement message) => method == "session/request_permission"
			? await AnswerPermissionAsync(message, parser, permissionHandler, cancellationToken).ConfigureAwait(false)
			: throw new NotSupportedException("Unsupported request: " + method);
		client.Notification += Read;
		client.ServerRequest += Answer;
		// The updates come on the read loop before the answer to the prompt, so the channel has them all by then.
		parser.BeginTurn();
		var turn = client.PromptAsync(sessionId, prompt, parser.EndTurn, CancellationToken.None);
		_ = turn.ContinueWith(ended => events.Writer.TryComplete(ended.Exception?.InnerException), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
		try {
			await foreach (var item in events.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
				yield return item;
		} finally {
			if (!turn.IsCompleted)
				await StopAsync(client, sessionId, turn).ConfigureAwait(false);
			client.Notification -= Read;
			client.ServerRequest -= Answer;
		}
		var result = await turn.ConfigureAwait(false);
		onEnd?.Invoke(result);
		if (EndMessage(String(result, "stopReason")) is { } reason)
			throw new InvalidOperationException(reason);
	}

	/// <summary>Why a reply is not complete; null when it is.</summary>
	internal static string? EndMessage(string? stopReason) => stopReason switch {
		"refusal" => "The agent refused to go on.",
		"max_tokens" => "The reply reached the model's length limit.",
		"max_turn_requests" => "The agent reached its limit of requests for one reply.",
		"cancelled" => "The agent stopped the reply.",
		_ => null,
	};

	/// <summary>Lets the agent save what there is of the reply before its process ends.</summary>
	static async Task StopAsync(AcpClient client, string sessionId, Task turn)
	{
		try {
			await client.CancelAsync(sessionId).WaitAsync(StopTime).ConfigureAwait(false);
			await turn.WaitAsync(StopTime).ConfigureAwait(false);
		} catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException) {
			// It ended already, or does not listen: its process is ended next.
		}
	}

	/// <summary>
	/// The user's decision as one of the agent's options. Only ever for this once: an option that also decides later
	/// requests is more than the window's buttons say, so without a fitting one the request is cancelled.
	/// </summary>
	static async Task<JsonElement> AnswerPermissionAsync(
		JsonElement message,
		AcpReply reply,
		Func<ChatPermissionRequest, CancellationToken, Task<ChatPermissionDecision>>? permissionHandler,
		CancellationToken cancellationToken)
	{
		var call = Property(message, "toolCall");
		string id = String(call, "toolCallId") ?? string.Empty;
		reply.Remember(call);
		var decision = permissionHandler == null
			? ChatPermissionDecision.Deny
			: await permissionHandler(reply.Permission(id), cancellationToken).ConfigureAwait(false);
		if (decision != ChatPermissionDecision.Allow)
			reply.Deny();
		string kind = decision == ChatPermissionDecision.Allow ? "allow_once" : "reject_once";
		string? option = cancellationToken.IsCancellationRequested ? null
			: Items(message, "options").Where(item => String(item, "kind") == kind).Select(item => String(item, "optionId")).FirstOrDefault();
		return option == null
			? JsonSerializer.SerializeToElement(new { outcome = new { outcome = "cancelled" } })
			: JsonSerializer.SerializeToElement(new { outcome = new { outcome = "selected", optionId = option } });
	}

	static JsonElement? Update(string method, JsonElement message, string sessionId)
		=> method == "session/update" && String(message, "sessionId") == sessionId && Property(message, "update") is { ValueKind: JsonValueKind.Object } update ? update : null;

	/// <summary>A running reply and the messages added to it.</summary>
	sealed class RunningReply(AcpClient client, string sessionId)
	{
		readonly List<(string Text, Task<(int Messages, bool Late)?> Added)> steers = new();
		bool ended;

		public string SessionId { get; } = sessionId;
		public AcpReply Parser { get; } = new();

		public async Task<bool> SteerAsync(string text, CancellationToken cancellationToken)
		{
			Task<(int Messages, bool Late)?> added;
			lock (steers) {
				if (ended || !client.CanSteer)
					return false;
				added = AddAsync(text, cancellationToken);
				steers.Add((text, added));
			}
			return await added.ConfigureAwait(false) != null;
		}

		/// <returns>The number of messages the agent had written by then, and whether no prompt was running; null when it did
		/// not take this one.</returns>
		async Task<(int Messages, bool Late)?> AddAsync(string text, CancellationToken cancellationToken)
		{
			try {
				int messages = 0;
				bool late = Parser.IsTurnEnded;
				return await client.SteerAsync(SessionId, text, () => {
					messages = Parser.MessageCount;
					late |= Parser.IsTurnEnded;
				}, cancellationToken).ConfigureAwait(false) ? (messages, late) : null;
			} catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or OperationCanceledException) {
				// The reply ended meanwhile (an ObjectDisposedException is one of these).
				return null;
			}
		}

		/// <summary>
		/// The messages the agent took but forgot, to be sent as the next prompt; null when there are none, which ends the
		/// reply. Copilot ends a reply at once when the user denies a permission, and forgets them. Otherwise an agent may
		/// have answered a message with tool calls only, so that only one taken after the reply's end is sent again.
		/// </summary>
		public async Task<string?> TakeUnansweredAsync()
		{
			var unanswered = new List<string>();
			while (true) {
				(string Text, Task<(int Messages, bool Late)?> Added)[] taken;
				lock (steers) {
					taken = steers.ToArray();
					steers.Clear();
					if (taken.Length == 0) {
						ended = unanswered.Count == 0;
						return ended ? null : string.Join("\n\n", unanswered);
					}
				}
				foreach (var (text, added) in taken) {
					if (await added.ConfigureAwait(false) is { } at && at.Messages == Parser.MessageCount && (at.Late || Parser.IsDenied))
						unanswered.Add(text);
				}
			}
		}
	}

	/// <inheritdoc/>
	public Task<bool> SteerAsync(ChatSessionReference session, string prompt, CancellationToken cancellationToken = default)
	{
		Validate(session);
		return Volatile.Read(ref running) is { } reply && reply.SessionId == session.SessionId
			? reply.SteerAsync(prompt, cancellationToken)
			: Task.FromResult(false);
	}

	/// <summary>
	/// The models a new session offers (its option of the category <c>model</c>), with each one's efforts: the options of a
	/// session are those of its current model.
	/// </summary>
	public async Task<IReadOnlyList<ChatModelChoice>> ListModelsAsync(CancellationToken cancellationToken = default)
	{
		string directory = OneShot.WorkingDirectory();
		await using var client = await StartAsync(directory, cancellationToken).ConfigureAwait(false);
		var session = await client.NewSessionAsync(directory, cancellationToken).ConfigureAwait(false);
		string sessionId = String(session, "sessionId") ?? string.Empty;
		try {
			if (AcpOption.Find(session, AcpOption.Model) is not { } models)
				return Array.Empty<ChatModelChoice>();
			var choices = new List<ChatModelChoice>();
			bool few = models.Values.Count <= MaxModelsWithEfforts;
			foreach (var (id, name, description) in models.Values) {
				var efforts = id == models.Current ? AcpOption.Find(session, AcpOption.Effort)
					: few ? AcpOption.Find(await client.SetOptionAsync(sessionId, models.Id, id, cancellationToken).ConfigureAwait(false), AcpOption.Effort)
					: null;
				choices.Add(new ChatModelChoice(id, description) {
					Name = name,
					IsDefault = id == models.Current,
					IsCommon = few || id == models.Current,
					Efforts = efforts?.Values.Select(value => value.Id).ToArray() ?? Array.Empty<string>(),
					DefaultEffort = efforts?.Current,
				});
			}
			return choices;
		} finally {
			await DiscardAsync(client, sessionId).ConfigureAwait(false);
		}
	}

	/// <summary>Sets what differs; what the agent does not offer (any more) is left to it.</summary>
	static async Task SetModelAsync(AcpClient client, string sessionId, JsonElement session, string? model, string? effort, CancellationToken cancellationToken)
	{
		if (model != null && AcpOption.Find(session, AcpOption.Model) is { } models && models.Current != model && models.Offers(model))
			session = await client.SetOptionAsync(sessionId, models.Id, model, cancellationToken).ConfigureAwait(false);
		if (effort != null && AcpOption.Find(session, AcpOption.Effort) is { } efforts && efforts.Current != effort && efforts.Offers(effort))
			await client.SetOptionAsync(sessionId, efforts.Id, effort, cancellationToken).ConfigureAwait(false);
	}

	static async Task DiscardAsync(AcpClient client, string sessionId)
	{
		try {
			await client.DiscardSessionAsync(sessionId, CancellationToken.None).WaitAsync(DiscardTime).ConfigureAwait(false);
		} catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException) {
			// The answer is there already; a session that stays is not worth losing it.
		}
	}

	/// <inheritdoc/>
	public string? DefaultTextModel => null;

	/// <summary>One answer from a session that is deleted afterwards; without any permission.</summary>
	/// <exception cref="NotSupportedException">The agent cannot delete sessions: each request would stay in the user's history.</exception>
	public async Task<TextGenerationResult> GenerateTextAsync(TextGenerationRequest request, string? model, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		string directory = OneShot.WorkingDirectory();
		await using var client = await StartAsync(directory, cancellationToken).ConfigureAwait(false);
		if (!client.CanDelete)
			throw new NotSupportedException($"{agent.Name} keeps every request in its history, so it only chats. Pick another agent in Tools > Options > Text Editor > AI Completion.");
		var session = await client.NewSessionAsync(directory, cancellationToken).ConfigureAwait(false);
		string sessionId = String(session, "sessionId") ?? string.Empty;
		try {
			await SetModelAsync(client, sessionId, session, model, null, cancellationToken).ConfigureAwait(false);
			var text = new System.Text.StringBuilder();
			JsonElement usage = default;
			using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			limit.CancelAfter(OneShot.Timeout);
			await foreach (var item in StreamReplyAsync(client, sessionId, request.Instructions + "\n\n" + request.Prompt, null, limit.Token, new AcpReply(), result => usage = Property(result, "usage")).ConfigureAwait(false)) {
				if (item.Kind == ChatStreamEventKind.AssistantDelta)
					text.Append(item.Text);
			}
			cancellationToken.ThrowIfCancellationRequested();
			return new TextGenerationResult(text.ToString(), OneShot.Number(usage, "inputTokens"), OneShot.Number(usage, "outputTokens"));
		} catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
			throw new TimeoutException($"{agent.Name} did not answer within {OneShot.Timeout.TotalMinutes:0} minutes.");
		} finally {
			await DiscardAsync(client, sessionId).ConfigureAwait(false);
		}
	}

	/// <inheritdoc/>
	public async Task<string?> GetInlineCompletionAsync(ChatInlineCompletionRequest request, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		var answer = await GenerateTextAsync(new TextGenerationRequest(string.Empty, InlineCompletionPrompt.Build(request.FilePath, request.Text, request.Position)), request.Model, cancellationToken).ConfigureAwait(false);
		return InlineCompletionPrompt.CleanAnswer(answer.Text);
	}

	public ChatSessionLaunchInfo CreateLaunchInfo(ChatSessionReference session)
	{
		Validate(session);
		if (agent.ResumeTerminalArguments is not { } arguments)
			throw new NotSupportedException(agent.Name + " cannot go on with a session in a terminal.");
		return new ChatSessionLaunchInfo(Executable, arguments.Select(argument => argument.Replace("{sessionId}", session.SessionId, StringComparison.Ordinal)).ToArray(),
			session.WorkspaceDirectory, agent.Name, Id + ":" + session.SessionId);
	}

	public ChatSessionLaunchInfo CreateNewSessionLaunchInfo(string workspaceDirectory)
		=> agent.NewTerminalArguments is { } arguments
			? new ChatSessionLaunchInfo(Executable, arguments.ToArray(), workspaceDirectory, agent.Name, Id + ":new:" + Guid.NewGuid().ToString("N"))
			: throw new NotSupportedException(agent.Name + " has no terminal interface.");

	void Validate(ChatSessionReference session)
	{
		ArgumentNullException.ThrowIfNull(session);
		if (!string.Equals(session.ProviderId, Id, StringComparison.Ordinal))
			throw new ArgumentException($"The session does not belong to {agent.Name}.", nameof(session));
		if (string.IsNullOrWhiteSpace(session.SessionId))
			throw new ArgumentException("A session id is required.", nameof(session));
	}
}

/// <summary>A choice an agent offers for a session, such as its model.</summary>
internal sealed record AcpOption(string Id, string? Current, IReadOnlyList<(string Id, string Name, string? Description)> Values)
{
	internal const string Model = "model", Effort = "thought_level";

	public bool Offers(string value) => Values.Any(item => item.Id == value);

	/// <summary>The option of <paramref name="category"/> in an answer that has the session's options.</summary>
	public static AcpOption? Find(JsonElement answer, string category)
	{
		foreach (var option in Items(answer, "configOptions")) {
			if (String(option, "category") == category && String(option, "type") == "select" && String(option, "id") is { } id)
				return new AcpOption(id, String(option, "currentValue"), Items(option, "options")
					// Values may be in groups.
					.SelectMany(item => Property(item, "options").ValueKind == JsonValueKind.Array ? Items(item, "options") : new[] { item })
					.Where(item => String(item, "value") != null)
					.Select(item => (String(item, "value")!, String(item, "name") ?? String(item, "value")!, String(item, "description")))
					.ToArray());
		}
		return null;
	}
}

/// <summary>The updates of a reply as the Chat window shows them while it runs.</summary>
internal sealed class AcpReply
{
	const int MaxText = 20000;
	// The read loop adds calls while a permission is being asked for.
	readonly object gate = new();
	readonly Dictionary<string, (ChatToolCallSummary Call, string? Kind)> calls = new(StringComparer.Ordinal);
	string? messageId;
	bool hasText;
	// Whether the agent writes messages without an id, beside Copilot's notice.
	bool hasNoIds;
	volatile bool denied;
	volatile bool turnEnded = true;
	volatile int messageCount;

	/// <summary>Grows with what the agent writes: by its messages, or by their parts when they have no id.</summary>
	public int MessageCount => messageCount;

	/// <summary>
	/// The user denied a permission. Copilot then ends the reply with a notice of its own ("Operation cancelled by user"),
	/// which unlike the model's messages has no id, and answers nothing more.
	/// </summary>
	public void Deny() => denied = true;

	/// <summary>Whether the user denied a permission in the current turn.</summary>
	public bool IsDenied => denied;

	/// <summary>Whether no prompt is running.</summary>
	public bool IsTurnEnded => turnEnded;

	public void BeginTurn() => denied = turnEnded = false;

	public void EndTurn() => turnEnded = true;

	public IEnumerable<ChatStreamEvent> Parse(JsonElement update)
	{
		switch (String(update, "sessionUpdate")) {
			case "agent_message_chunk":
				if (String(Property(update, "content"), "text") is { Length: > 0 } text) {
					string? id = String(update, "messageId");
					// Another message of the same reply, such as the one after a tool call, is a paragraph of its own.
					bool isNew = !hasText || id != messageId;
					string separator = isNew && hasText ? "\n\n" : string.Empty;
					messageId = id;
					hasText = true;
					hasNoIds |= id == null && !denied;
					if (id != null ? isNew : hasNoIds)
						messageCount++;
					yield return new ChatStreamEvent(ChatStreamEventKind.AssistantDelta, separator + text);
				}
				break;
			case "agent_thought_chunk":
				if (String(Property(update, "content"), "text") is { Length: > 0 } thought)
					yield return new ChatStreamEvent(ChatStreamEventKind.ReasoningDelta, thought);
				break;
			case "tool_call":
			case "tool_call_update":
				if (Remember(update) is { } call)
					yield return new ChatStreamEvent(ChatStreamEventKind.ToolCall, ToolCall: call);
				break;
		}
	}

	/// <summary>Adds what an update says to what is known about its tool call: later ones have only what changed.</summary>
	public ChatToolCallSummary? Remember(JsonElement update)
	{
		if (String(update, "toolCallId") is not { Length: > 0 } id)
			return null;
		lock (gate) {
			var (known, kind) = calls.TryGetValue(id, out var entry) ? entry : (new ChatToolCallSummary(id, "Tool", "running"), null);
			var call = known with {
				Name = String(update, "title")?.ReplaceLineEndings(" ") is { Length: > 0 } title ? title : known.Name,
				Status = String(update, "status") switch {
					null => known.Status,
					"pending" or "in_progress" => "running",
					var status => status,
				},
				Input = Input(Property(update, "rawInput")) ?? known.Input,
				Output = Output(update) ?? known.Output,
			};
			calls[id] = (call, String(update, "kind") ?? kind);
			return call;
		}
	}

	public ChatPermissionRequest Permission(string id)
	{
		lock (gate) {
			var (call, kind) = calls.TryGetValue(id, out var entry) ? entry : (new ChatToolCallSummary(id, "Use a tool", "running"), null);
			return new ChatPermissionRequest(id, kind is "edit" or "delete" or "move" ? ChatPermissionKind.FileChange : ChatPermissionKind.Command, call.Name, call.Input);
		}
	}

	static string? Input(JsonElement input) => input.ValueKind switch {
		JsonValueKind.Undefined or JsonValueKind.Null => null,
		JsonValueKind.String => Limit(input.GetString()!),
		_ => Limit(String(input, "command") ?? input.GetRawText()),
	};

	static string? Output(JsonElement update)
	{
		var parts = Items(update, "content").Select(item => String(item, "type") switch {
			"content" => String(Property(item, "content"), "text"),
			"diff" => String(item, "path"),
			_ => null,
		}).Where(text => !string.IsNullOrEmpty(text)).ToArray();
		// A failed call says why only in the agent's own form.
		return parts.Length > 0 ? Limit(string.Join(Environment.NewLine, parts))
			: String(Property(update, "rawOutput"), "message") is { Length: > 0 } message ? Limit(message) : null;
	}

	static string Limit(string text) => text.Length > MaxText ? text[..MaxText] + "..." : text;
}

/// <summary>A conversation from the updates an agent sends when it loads a session.</summary>
internal sealed class AcpTranscript
{
	sealed class Message(ChatMessageRole role, string? id)
	{
		public ChatMessageRole Role { get; } = role;
		public string? Id { get; } = id;
		public System.Text.StringBuilder Text { get; } = new();
		public List<string> Calls { get; } = new();
	}

	readonly List<Message> messages = new();
	readonly Dictionary<string, ChatToolCallSummary> calls = new(StringComparer.Ordinal);
	readonly AcpReply tools = new();

	public string? Title { get; private set; }

	public void Add(JsonElement update)
	{
		switch (String(update, "sessionUpdate")) {
			case "user_message_chunk":
				AddText(ChatMessageRole.User, update);
				break;
			case "agent_message_chunk":
				AddText(ChatMessageRole.Assistant, update);
				break;
			case "session_info_update":
				Title = String(update, "title") ?? Title;
				break;
			case "tool_call":
			case "tool_call_update":
				if (tools.Remember(update) is not { } call)
					break;
				if (!calls.ContainsKey(call.Id)) {
					if (messages.Count == 0 || messages[^1].Role != ChatMessageRole.Assistant)
						messages.Add(new Message(ChatMessageRole.Assistant, null));
					messages[^1].Calls.Add(call.Id);
				}
				calls[call.Id] = call;
				break;
		}
	}

	void AddText(ChatMessageRole role, JsonElement update)
	{
		if (String(Property(update, "content"), "text") is not { Length: > 0 } text)
			return;
		string? id = String(update, "messageId");
		// Pieces of one message have its id; without ids, everything up to the other side's turn is one message.
		if (messages.Count == 0 || messages[^1].Role != role || messages[^1].Id != id)
			messages.Add(new Message(role, id));
		messages[^1].Text.Append(text);
	}

	public IReadOnlyList<ChatTranscriptMessage> ToMessages()
		=> messages.Select(message => new ChatTranscriptMessage(message.Role, message.Text.ToString(),
			ToolCalls: message.Calls.Count == 0 ? null : message.Calls.Select(id => Ended(calls[id])).ToArray())).ToArray();

	/// <summary>An agent leaves a call that the user stopped as it was; in the history it runs no more.</summary>
	static ChatToolCallSummary Ended(ChatToolCallSummary call) => call.Status == "running" ? call with { Status = "stopped" } : call;
}
