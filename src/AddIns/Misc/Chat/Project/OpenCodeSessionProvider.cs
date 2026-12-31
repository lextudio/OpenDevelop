using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Chat.Sessions;

namespace OpenDevelop.Chat.Providers;

public sealed class OpenCodeSessionProvider : IChatSessionProvider, IChatStreamingSessionProvider, IChatInlineCompletionProvider, IChatTextProvider, IChatSteeringProvider, IChatModelProvider, IChatSessionCreator
{
	string? model;

	/// <summary>
	/// The model <c>opencode run</c> uses (<c>provider/model</c>); null for the configured one. OpenCode's terminal UI has
	/// no model option, so a session opened in the terminal picks its model there.
	/// </summary>
	public string? Model {
		get => model;
		set => model = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
	}

	/// <inheritdoc/>
	public string? Effort { get; set; }

	/// <inheritdoc/>
	public bool Fast { get; set; }

	/// <summary>The models of OpenCode's server that chat and use tools, with names, variants (efforts) and limits.</summary>
	public async Task<IReadOnlyList<ChatModelChoice>> ListModelsAsync(CancellationToken cancellationToken = default)
	{
		try {
			return ParseModels(await ChatProcessRunner.RunToFileAsync(executable, new[] { "api", "get", "/api/model" }, Environment.CurrentDirectory, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false));
		} catch (Exception ex) when (ex is ChatProviderUnavailableException or InvalidOperationException or TimeoutException or JsonException) {
			return Array.Empty<ChatModelChoice>();
		}
	}

	const string OwnProvider = "opencode", FastSuffix = "-fast";

	/// <summary>
	/// OpenCode's own models are the short list; those of other providers (OpenRouter alone has hundreds) only when it has
	/// none. A model that exists again as "...-fast" is one entry with a fast mode.
	/// </summary>
	internal static IReadOnlyList<ChatModelChoice> ParseModels(string json)
	{
		using var document = JsonDocument.Parse(json);
		var entries = GetProperty(document.RootElement, "data") is { ValueKind: JsonValueKind.Array } data
			? data.EnumerateArray().Where(IsUsable).ToArray()
			: Array.Empty<JsonElement>();
		var ids = entries.Select(FullId).ToHashSet(StringComparer.Ordinal);
		bool hasOwn = entries.Any(entry => GetString(entry, "providerID") == OwnProvider);
		return entries
			.Where(entry => !(FullId(entry) is var id && id.EndsWith(FastSuffix, StringComparison.Ordinal) && ids.Contains(id[..^FastSuffix.Length])))
			.OrderBy(entry => GetString(entry, "providerID") == OwnProvider ? 0 : 1)
			.ThenBy(entry => GetString(entry, "providerID"), StringComparer.Ordinal)
			.ThenByDescending(entry => GetProperty(GetProperty(entry, "time"), "released") is { ValueKind: JsonValueKind.Number } released ? released.GetDouble() : 0)
			.Select(entry => {
				string id = FullId(entry), provider = GetString(entry, "providerID")!;
				string name = ChatModelNames.Format(GetString(entry, "name"), GetString(entry, "id")!);
				string plain = name.Replace(" (free)", "", StringComparison.OrdinalIgnoreCase);
				if (plain.EndsWith(" Free", StringComparison.Ordinal))
					plain = plain[..^5];
				var facts = new List<string>();
				if (provider != OwnProvider)
					facts.Add(ChatModelNames.Format(null, provider));
				if (plain != name)
					facts.Add("Free");
				if (GetProperty(GetProperty(entry, "limit"), "context") is { ValueKind: JsonValueKind.Number } context && context.TryGetInt64(out long tokens) && tokens > 0)
					facts.Add(ChatModelNames.Context(tokens));
				return new ChatModelChoice(id, string.Join(" · ", facts)) {
					Name = plain,
					IsCommon = !hasOwn || provider == OwnProvider,
					Efforts = GetProperty(entry, "variants") is { ValueKind: JsonValueKind.Array } variants
						? variants.EnumerateArray().Select(variant => GetString(variant, "id")).OfType<string>().ToArray()
						: Array.Empty<string>(),
					FastDescription = ids.Contains(id + FastSuffix) ? "Faster answers at a higher price" : null,
				};
			})
			.ToArray();

		static string FullId(JsonElement entry) => GetString(entry, "providerID") + "/" + GetString(entry, "id");

		static bool IsUsable(JsonElement entry)
		{
			var capabilities = GetProperty(entry, "capabilities");
			return !string.IsNullOrEmpty(GetString(entry, "id")) && !string.IsNullOrEmpty(GetString(entry, "providerID"))
				&& GetProperty(entry, "enabled").ValueKind != JsonValueKind.False
				&& GetProperty(capabilities, "tools").ValueKind != JsonValueKind.False
				&& (GetProperty(capabilities, "output") is not { ValueKind: JsonValueKind.Array } output || output.EnumerateArray().Any(kind => kind.GetString() == "text"));
		}
	}

	/// <summary>The command, then <c>-m provider/model[-fast][#effort]</c> when a model is picked, then the rest.</summary>
	string[] WithModel(string[] command, string[] rest)
		=> model == null
			? command.Concat(rest).ToArray()
			: command.Concat(new[] { "-m", model + (Fast ? FastSuffix : "") + (Effort == null ? "" : "#" + Effort) }).Concat(rest).ToArray();

	/// <summary>One <c>opencode run</c> per request, with the chosen model (else the configured one) and the user's login.</summary>
	public async Task<string?> GetInlineCompletionAsync(ChatInlineCompletionRequest request, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		if (request.Position < 0 || request.Position > request.Text.Length)
			return null;
		var answer = await AnswerAsync(InlineCompletionPrompt.Build(request.FilePath, request.Text, request.Position), request.Model, InlineCompletionPrompt.RequestTimeout, false, cancellationToken).ConfigureAwait(false);
		return InlineCompletionPrompt.CleanAnswer(answer.Text);
	}

	/// <inheritdoc/>
	public string? DefaultTextModel => null;

	/// <inheritdoc/>
	public Task<TextGenerationResult> GenerateTextAsync(TextGenerationRequest request, string? model, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		return AnswerAsync(request.Instructions + "\n\n" + request.Prompt, model, OneShot.Timeout, true, cancellationToken);
	}

	/// <summary>
	/// One <c>opencode run</c> in a session that may use no tool and is deleted afterwards: OpenCode allows every tool by
	/// default, and a request may have text from anywhere, such as a file to translate. The session's own rules count from
	/// the start, while those of a configuration file in the folder are read some time after it. The run keeps OpenCode's
	/// own agent and system prompt (about 11,000 tokens): its free models refuse a request with another one.
	/// </summary>
	async Task<TextGenerationResult> AnswerAsync(string prompt, string? model, TimeSpan timeout, bool needsUsage, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		string directory = OneShot.WorkingDirectory();
		string created = await ChatProcessRunner.RunAsync(
			executable,
			new[] { "api", "post", "/api/session", "--data", JsonSerializer.Serialize(new {
				location = new { directory },
				permissions = new[] { new { action = "*", resource = "*", effect = "deny" } },
			}) },
			directory,
			processTimeout,
			CancellationToken.None).ConfigureAwait(false); // else a session without a known id could stay
		var (id, isDenied) = ParseCreatedSession(created);
		if (id is not { Length: > 0 } sessionId || !isDenied) {
			if (!string.IsNullOrEmpty(id))
				await TryRunAsync(new[] { "session", "delete", id }, directory).ConfigureAwait(false);
			throw new InvalidOperationException("OpenCode did not start a session without tools. Update OpenCode, or pick another agent.");
		}
		var text = new System.Text.StringBuilder();
		var partText = new Dictionary<string, string>(StringComparer.Ordinal);
		try {
			cancellationToken.ThrowIfCancellationRequested();
			await foreach (string line in ChatStreamingProcess.StreamLinesAsync(
				executable,
				new[] { "run", "--session", sessionId }.Concat(model == null ? Array.Empty<string>() : new[] { "-m", model }).Concat(new[] { "--format", "json", prompt }).ToArray(),
				directory,
				timeout,
				cancellationToken).ConfigureAwait(false)) {
				foreach (var item in ParseStreamLine(line, partText)) {
					if (item.Kind == ChatStreamEventKind.AssistantDelta)
						text.Append(item.Text);
				}
			}
			var (input, output) = needsUsage ? await ReadUsageAsync(sessionId, directory, cancellationToken).ConfigureAwait(false) : (null, null);
			return new TextGenerationResult(text.ToString(), input, output);
		} catch (Exception ex) when (ex is OperationCanceledException or TimeoutException) {
			// The run's end does not stop the server's work.
			await InterruptAsync(new ChatSessionReference(ProviderId, sessionId, directory)).ConfigureAwait(false);
			throw;
		} finally {
			await TryRunAsync(new[] { "session", "delete", sessionId }, directory).ConfigureAwait(false);
		}
	}

	/// <summary>The id of the created session, and whether the answer says that it denies every tool.</summary>
	internal static (string? Id, bool IsDenied) ParseCreatedSession(string json)
	{
		using var document = ParseLine(json);
		if (document == null)
			return (null, false);
		var session = GetProperty(document.RootElement, "data");
		var permissions = GetProperty(session, "permissions");
		return (GetString(session, "id"), permissions.ValueKind == JsonValueKind.Array && permissions.GetArrayLength() == 1
			&& GetString(permissions[0], "action") == "*" && GetString(permissions[0], "resource") == "*" && GetString(permissions[0], "effect") == "deny");
	}

	async Task<(long? Input, long? Output)> ReadUsageAsync(string sessionId, string directory, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		return await TryRunAsync(new[] { "api", "get", "/api/session/" + sessionId }, directory).ConfigureAwait(false) is { } json ? ParseUsage(json) : (null, null);
	}

	// The answer is there already: its usage and the clean-up must not lose it.
	async Task<string?> TryRunAsync(string[] arguments, string directory)
	{
		try {
			return await ChatProcessRunner.RunAsync(executable, arguments, directory, processTimeout).ConfigureAwait(false);
		} catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or ChatProviderUnavailableException) {
			return null;
		}
	}

	internal static (long? Input, long? Output) ParseUsage(string json)
	{
		using var document = ParseLine(json);
		if (document == null)
			return (null, null);
		var tokens = GetProperty(GetProperty(document.RootElement, "data"), "tokens");
		var cache = GetProperty(tokens, "cache");
		return (OneShot.Sum(OneShot.Number(tokens, "input"), OneShot.Number(cache, "read"), OneShot.Number(cache, "write")),
			OneShot.Sum(OneShot.Number(tokens, "output"), OneShot.Number(tokens, "reasoning")));
	}

	const string ProviderId = "opencode";
	readonly string executable;
	readonly TimeSpan processTimeout;

	public OpenCodeSessionProvider(string? executable = null, TimeSpan? processTimeout = null)
	{
		this.executable = string.IsNullOrWhiteSpace(executable) ? ResolveExecutable() : executable;
		this.processTimeout = processTimeout ?? TimeSpan.FromSeconds(30);
	}

	public string Id => ProviderId;
	public string DisplayName => "OpenCode";
	public string InstallHint =>
		ChatStrings.Format("Error.NotAvailable", DisplayName, "opencode", "OD_OPENCODE_BIN");
	public ChatProviderCapabilities Capabilities =>
		ChatProviderCapabilities.ListSessions |
		ChatProviderCapabilities.LoadTranscript |
		ChatProviderCapabilities.ResumeInTerminal |
		ChatProviderCapabilities.NewSession |
		ChatProviderCapabilities.AllProjects |
		ChatProviderCapabilities.SendPrompt |
		ChatProviderCapabilities.StreamUpdates;

	public Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
	{
		return IsAvailableCoreAsync(cancellationToken);
	}

	async Task<bool> IsAvailableCoreAsync(CancellationToken cancellationToken)
	{
		try {
			await ChatProcessRunner.RunAsync(executable, new[] { "--version" }, Environment.CurrentDirectory, TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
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
		if (query.AllProjects) {
			var apiJson = await ChatProcessRunner.RunToFileAsync(
				executable,
				new[] { "api", "get", "/api/session", "--param", "limit=100" },
				query.WorkspaceDirectory,
				processTimeout,
				cancellationToken).ConfigureAwait(false);
			return WithDrafts(ParseApiSessionList(apiJson, query.WorkspaceDirectory), query);
		}
		var json = await ChatProcessRunner.RunToFileAsync(
			executable,
			new[] { "session", "list", "--format", "json", "--max-count", "100" },
			query.WorkspaceDirectory,
			processTimeout,
			cancellationToken).ConfigureAwait(false);
		return WithDrafts(ParseSessionList(json, Id, query.WorkspaceDirectory), query);
	}

	public async Task<ChatTranscript> LoadTranscriptAsync(ChatSessionReference session, CancellationToken cancellationToken = default)
	{
		ValidateSession(session);
		if (drafts.Transcript(session.SessionId) is { } empty)
			return empty;
		var json = await ChatProcessRunner.RunToFileAsync(
			executable,
			new[] { "session", "export", session.SessionId },
			session.WorkspaceDirectory,
			processTimeout,
			cancellationToken).ConfigureAwait(false);
		return ParseTranscript(json, session);
	}

	public async Task SendPromptAsync(ChatSessionReference session, string prompt, CancellationToken cancellationToken = default)
	{
		ValidateSession(session);
		if (string.IsNullOrWhiteSpace(prompt))
			throw new ArgumentException("A prompt is required.", nameof(prompt));
		await ChatProcessRunner.RunAsync(
			executable,
			WithModel(new[] { "run" }, new[] { "--session", session.SessionId, "--format", "json", prompt }),
			session.WorkspaceDirectory,
			TimeSpan.FromMinutes(10),
			cancellationToken).ConfigureAwait(false);
	}

	readonly ChatDrafts drafts = new();

	// OpenCode lists an empty session as well; until its first message it is the window's.
	IReadOnlyList<ChatSessionSummary> WithDrafts(IReadOnlyList<ChatSessionSummary> listed, ChatSessionQuery query)
		=> drafts.With(listed.Where(item => !drafts.Contains(item.Reference.SessionId)).ToArray(), query);

	/// <summary>
	/// OpenCode creates the session, and names it: its free models refuse a session with an id made here. One without a message
	/// yet is given again, so that New does not fill the user's history with empty sessions.
	/// </summary>
	public async Task<ChatSessionSummary> CreateSessionAsync(string workspaceDirectory, CancellationToken cancellationToken = default)
	{
		if (drafts.Find(workspaceDirectory) is { } unused)
			return unused;
		string directory = Path.GetFullPath(workspaceDirectory);
		string created = await ChatProcessRunner.RunAsync(
			executable,
			new[] { "api", "post", "/api/session", "--data", JsonSerializer.Serialize(new { location = new { directory } }) },
			directory,
			processTimeout,
			cancellationToken).ConfigureAwait(false);
		return ParseCreatedSession(created).Id is { Length: > 0 } id
			? drafts.Add(ProviderId, id, directory)
			: throw new InvalidOperationException(ChatStrings.Format("Error.NoSession", "OpenCode"));
	}

	/// <summary>
	/// Gives the session the IDE's instructions, and OpenCode's server the MCP servers for the session's folder. That server is
	/// shared with the user's other OpenCode windows, so the MCP servers are removed after the reply; its configuration files stay
	/// as they are, and a server the user has there under the same name is left alone.
	/// </summary>
	/// <returns>The names of the added servers.</returns>
	async Task<IReadOnlyList<string>> AddContextAsync(ChatSessionReference session, CancellationToken cancellationToken)
	{
		var added = new List<string>();
		if (ChatAgentContext.Current is not { } context)
			return added;
		string directory = session.WorkspaceDirectory;
		if (await context.GetInstructionsAsync(cancellationToken).ConfigureAwait(false) is { } instructions)
			await TryRunAsync(new[] { "api", "put", $"/api/experimental/session/{session.SessionId}/instructions/entries/{ChatAgentContext.ServerName}", "--data", JsonSerializer.Serialize(new { value = instructions }) }, directory).ConfigureAwait(false);
		var servers = await context.GetServersAsync(directory, cancellationToken).ConfigureAwait(false);
		if (servers.Count == 0)
			return added;
		// An OpenCode that cannot say what it has, or cannot take servers while it runs, answers without them.
		if (await TryRunAsync(new[] { "api", "get", "/api/mcp" + Location(directory) }, directory).ConfigureAwait(false) is not { } listed)
			return added;
		var present = ParseMcpNames(listed);
		// Together: a program that has to be downloaded first takes its time.
		var results = await Task.WhenAll(servers
			.Where(server => server.Name == ChatAgentContext.ServerName || !present.Contains(server.Name))
			.Select(async server => (server.Name, Answer: await TryRunAsync(new[] { "api", "put", McpPath(server.Name, directory), "--data", McpConfiguration(server) }, directory).ConfigureAwait(false)))).ConfigureAwait(false);
		foreach (var (name, answer) in results) {
			// One that did not answer in time may be there all the same.
			added.Add(name);
			if (answer == null)
				Console.Error.WriteLine("OpenCode did not take the MCP server " + name + ".");
		}
		return added;
	}

	static string Location(string directory) => "?location%5Bdirectory%5D=" + Uri.EscapeDataString(directory);

	static string McpPath(string name, string directory) => "/api/experimental/mcp/" + name + Location(directory);

	internal static IReadOnlySet<string> ParseMcpNames(string json)
	{
		using var document = ParseLine(json);
		return document != null && GetProperty(document.RootElement, "data") is { ValueKind: JsonValueKind.Array } data
			? data.EnumerateArray().Select(entry => GetString(entry, "name")).OfType<string>().ToHashSet(StringComparer.Ordinal)
			: new HashSet<string>();
	}

	internal static string McpConfiguration(ChatMcpServer server)
		=> JsonSerializer.Serialize(new {
			config = server.Url != null
				? new Dictionary<string, object> { ["type"] = "remote", ["url"] = server.Url, ["headers"] = server.Headers }
				: new Dictionary<string, object> { ["type"] = "local", ["command"] = server.Arguments.Prepend(server.Command!).ToArray(), ["environment"] = server.Environment },
		});

	public async IAsyncEnumerable<ChatStreamEvent> StreamPromptAsync(
		ChatSessionReference session,
		string prompt,
		Func<ChatPermissionRequest, CancellationToken, Task<ChatPermissionDecision>>? permissionHandler = null,
		[EnumeratorCancellation] CancellationToken cancellationToken = default)
	{
		ValidateSession(session);
		if (string.IsNullOrWhiteSpace(prompt))
			throw new ArgumentException("A prompt is required.", nameof(prompt));

		// The OpenCode CLI answers its own permission prompts in run mode, so there is nothing
		// for the pad to approve.
		_ = permissionHandler;
		var partText = new Dictionary<string, string>(StringComparer.Ordinal);
		var reply = new RunningReply(session.SessionId);
		running = reply;
		var completed = false;
		IReadOnlyList<string> added = Array.Empty<string>();
		try {
			drafts.Started(session.SessionId);
			added = await AddContextAsync(session, cancellationToken).ConfigureAwait(false);
			await foreach (var line in ChatStreamingProcess.StreamLinesAsync(
				executable,
				WithModel(new[] { "run" }, new[] { "--session", session.SessionId, "--format", "json", prompt }),
				session.WorkspaceDirectory,
				TimeSpan.FromMinutes(10),
				cancellationToken).ConfigureAwait(false)) {
				foreach (var item in ParseStreamLine(line, partText)) {
					// The run ends by itself, after it has answered the messages that were added as well.
					if (item.Kind != ChatStreamEventKind.Completed)
						yield return item;
				}
			}
			// A message that came after the run's last look is answered by the server alone; the transcript shows it.
			while (!await reply.TryEndAsync().ConfigureAwait(false))
				await ChatProcessRunner.RunAsync(executable, new[] { "api", "post", $"/api/experimental/session/{session.SessionId}/wait" },
					session.WorkspaceDirectory, TimeSpan.FromMinutes(10), cancellationToken).ConfigureAwait(false);
			completed = true;
		} finally {
			Interlocked.CompareExchange(ref running, null, reply);
			// The agent works in OpenCode's server: it would go on without the run that was stopped.
			if (!completed)
				await InterruptAsync(session).ConfigureAwait(false);
			foreach (string name in added)
				await TryRunAsync(new[] { "api", "delete", McpPath(name, session.WorkspaceDirectory) }, session.WorkspaceDirectory).ConfigureAwait(false);
		}
		yield return new ChatStreamEvent(ChatStreamEventKind.Completed);
	}

	RunningReply? running;

	/// <summary>A running reply and the messages being added to it.</summary>
	sealed class RunningReply(string sessionId)
	{
		readonly List<Task<bool>> steers = new();
		bool ended;

		public string SessionId { get; } = sessionId;

		public Task<bool> SteerAsync(Func<Task<bool>> send)
		{
			lock (steers) {
				if (ended)
					return Task.FromResult(false);
				var task = send();
				steers.Add(task);
				return task;
			}
		}

		/// <summary>Ends the reply, unless messages were added since the last call.</summary>
		public async Task<bool> TryEndAsync()
		{
			Task<bool>[] added;
			lock (steers) {
				added = steers.ToArray();
				steers.Clear();
				if (added.Length == 0)
					return ended = true;
			}
			await Task.WhenAll(added).ConfigureAwait(false);
			return false;
		}
	}

	/// <inheritdoc/>
	public Task<bool> SteerAsync(ChatSessionReference session, string prompt, CancellationToken cancellationToken = default)
	{
		ValidateSession(session);
		return Volatile.Read(ref running) is { } reply && reply.SessionId == session.SessionId
			? reply.SteerAsync(SendAsync)
			: Task.FromResult(false);

		async Task<bool> SendAsync()
		{
			try {
				await ChatProcessRunner.RunAsync(
					executable,
					new[] { "api", "post", $"/api/session/{session.SessionId}/prompt", "--data", JsonSerializer.Serialize(new { text = prompt, delivery = "steer" }) },
					session.WorkspaceDirectory,
					TimeSpan.FromSeconds(30),
					cancellationToken).ConfigureAwait(false);
				return true;
			} catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or OperationCanceledException) {
				return false;
			}
		}
	}

	async Task InterruptAsync(ChatSessionReference session)
	{
		try {
			await ChatProcessRunner.RunAsync(executable, new[] { "api", "post", $"/api/session/{session.SessionId}/interrupt" },
				session.WorkspaceDirectory, TimeSpan.FromSeconds(10), CancellationToken.None).ConfigureAwait(false);
		} catch (Exception ex) when (ex is ChatProviderUnavailableException or InvalidOperationException or TimeoutException) {
			// Nothing to interrupt, or no server.
		}
	}

	internal static IReadOnlyList<ChatStreamEvent> ParseStreamLine(string line, IDictionary<string, string> partText)
	{
		ArgumentNullException.ThrowIfNull(partText);
		var events = new List<ChatStreamEvent>();
		using var document = ParseLine(line);
		if (document == null)
			return events;
		var root = document.RootElement;
		if (root.ValueKind != JsonValueKind.Object)
			return events;

		var type = GetString(root, "type");
		var part = GetProperty(root, "part");
		switch (type) {
			case "text":
			case "reasoning":
			case "thinking":
				var text = GetString(part, "text");
				if (string.IsNullOrEmpty(text))
					break;
				var id = GetString(part, "id") ?? string.Empty;
				var kind = type == "text" ? ChatStreamEventKind.AssistantDelta : ChatStreamEventKind.ReasoningDelta;
				if (partText.TryGetValue(id, out var previous)) {
					if (text.Length > previous.Length && text.StartsWith(previous, StringComparison.Ordinal)) {
						partText[id] = text;
						events.Add(new ChatStreamEvent(kind, text[previous.Length..]));
					}
				} else {
					partText[id] = text;
					events.Add(new ChatStreamEvent(kind, text));
				}
				break;
			case "tool":
			case "tool_use":
				events.Add(new ChatStreamEvent(ChatStreamEventKind.ToolCall, ToolCall: ParseToolCall(part)));
				break;
			case "step_finish":
				var reason = GetString(part, "reason");
				if (reason is "stop" or "end_turn" or "length" or "content-filter")
					events.Add(new ChatStreamEvent(ChatStreamEventKind.Completed));
				break;
			case "error":
				var error = GetProperty(root, "error");
				throw new InvalidOperationException(
					GetString(root, "message")
					?? GetString(error, "message")
					?? GetString(error, "data")
					?? ChatStrings.Format("Error.Failed", "OpenCode"));
		}
		return events;
	}

	public ChatSessionLaunchInfo CreateLaunchInfo(ChatSessionReference session)
	{
		ValidateSession(session);
		return new ChatSessionLaunchInfo(
			executable,
			new[] { "--session", session.SessionId, session.WorkspaceDirectory },
			session.WorkspaceDirectory,
			"OpenCode — " + session.SessionId,
			"opencode:" + session.SessionId);
	}

	public ChatSessionLaunchInfo CreateNewSessionLaunchInfo(string workspaceDirectory)
	{
		if (string.IsNullOrWhiteSpace(workspaceDirectory))
			throw new ArgumentException("A workspace directory is required.", nameof(workspaceDirectory));
		// OpenCode validates that a client-supplied session id starts with "ses".
		var sessionId = "ses_" + Guid.NewGuid().ToString("N");
		return new ChatSessionLaunchInfo(
			executable,
			new[] { "--session", sessionId, workspaceDirectory },
			workspaceDirectory,
			"OpenCode — new session",
			"opencode:" + sessionId);
	}

	internal static IReadOnlyList<ChatSessionSummary> ParseSessionList(string json, string providerId, string fallbackDirectory)
	{
		using var document = JsonDocument.Parse(json);
		var root = document.RootElement;
		var sessions = root.ValueKind == JsonValueKind.Array ? root : root.GetProperty("data");
		var result = new List<ChatSessionSummary>();
		foreach (var item in sessions.EnumerateArray()) {
			var id = GetString(item, "id");
			if (string.IsNullOrWhiteSpace(id))
				continue;
			var directory = GetString(item, "directory") ?? fallbackDirectory;
			var projectId = GetString(item, "projectId") ?? GetString(item, "projectID");
			var created = GetTimestamp(item, "created");
			var updated = GetTimestamp(item, "updated") ?? created;
			var title = GetString(item, "title");
			if (string.IsNullOrWhiteSpace(title))
				title = ChatStrings.Text("UntitledSession");
			result.Add(new ChatSessionSummary(
				new ChatSessionReference(providerId, id, directory, projectId),
				title,
				created,
				updated));
		}
		return result;
	}

	internal static IReadOnlyList<ChatSessionSummary> ParseApiSessionList(string json, string fallbackDirectory)
	{
		using var document = JsonDocument.Parse(json);
		if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
			return Array.Empty<ChatSessionSummary>();
		var result = new List<ChatSessionSummary>();
		foreach (var item in data.EnumerateArray()) {
			var id = GetString(item, "id");
			if (string.IsNullOrWhiteSpace(id))
				continue;
			var title = GetString(item, "title");
			if (string.IsNullOrWhiteSpace(title))
				title = ChatStrings.Text("UntitledSession");
			var directory = GetString(GetProperty(item, "location"), "directory") ?? fallbackDirectory;
			var projectId = GetString(item, "projectID") ?? GetString(item, "projectId");
			var created = GetTimestamp(GetProperty(item, "time"), "created");
			var updated = GetTimestamp(GetProperty(item, "time"), "updated") ?? created;
			result.Add(new ChatSessionSummary(
				new ChatSessionReference(ProviderId, id, directory, projectId),
				title,
				created,
				updated));
		}
		return result;
	}

	internal static ChatTranscript ParseTranscript(string json, ChatSessionReference expectedSession)
	{
		ValidateSession(expectedSession);
		using var document = JsonDocument.Parse(json);
		var root = document.RootElement;
		var info = root.TryGetProperty("info", out var infoValue) ? infoValue : default;
		var sessionId = GetString(info, "id") ?? expectedSession.SessionId;
		var directory = GetDirectory(info) ?? expectedSession.WorkspaceDirectory;
		var projectId = GetString(info, "projectID") ?? GetString(info, "projectId") ?? expectedSession.ProjectId;
		var reference = expectedSession with {
			SessionId = sessionId,
			WorkspaceDirectory = directory,
			ProjectId = projectId,
		};
		var title = GetString(info, "title") ?? ChatStrings.Text("UntitledSession");
		var created = GetTimestamp(GetProperty(info, "time"), "created");
		var updated = GetTimestamp(GetProperty(info, "time"), "updated") ?? created;
		var summary = new ChatSessionSummary(reference, title, created, updated);

		var messages = new List<ChatTranscriptMessage>();
		if (root.TryGetProperty("messages", out var messageItems) && messageItems.ValueKind == JsonValueKind.Array) {
			foreach (var message in messageItems.EnumerateArray()) {
				var type = GetString(message, "type");
				var timestamp = GetTimestamp(GetProperty(message, "time"), "created");
				if (type == "user") {
					messages.Add(new ChatTranscriptMessage(ChatMessageRole.User, GetString(message, "text") ?? string.Empty, timestamp));
					continue;
				}
				if (type != "assistant")
					continue;

				var textParts = new List<string>();
				var toolCalls = new List<ChatToolCallSummary>();
				if (message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array) {
					foreach (var part in content.EnumerateArray()) {
						var partType = GetString(part, "type");
						if (partType == "text") {
							var text = GetString(part, "text");
							if (!string.IsNullOrEmpty(text))
								textParts.Add(text);
						} else if (partType == "tool") {
							toolCalls.Add(ParseToolCall(part));
						}
					}
				}
				if (textParts.Count == 0 && toolCalls.Count == 0)
					continue;
				messages.Add(new ChatTranscriptMessage(
					ChatMessageRole.Assistant,
					string.Join(Environment.NewLine, textParts),
					timestamp,
					toolCalls));
			}
		}
		return new ChatTranscript(summary, messages);
	}

	static ChatToolCallSummary ParseToolCall(JsonElement tool)
	{
		var state = GetProperty(tool, "state");
		var status = GetString(state, "status") ?? "unknown";
		var input = state.ValueKind == JsonValueKind.Object && state.TryGetProperty("input", out var inputValue)
			? inputValue.GetRawText()
			: null;
		var output = ExtractToolOutput(state);
		return new ChatToolCallSummary(
			GetString(tool, "id") ?? string.Empty,
			GetString(tool, "name") ?? "tool",
			status,
			input,
			output);
	}

	static string? ExtractToolOutput(JsonElement state)
	{
		if (state.ValueKind != JsonValueKind.Object || !state.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
			return null;
		var parts = new List<string>();
		foreach (var item in content.EnumerateArray()) {
			if (GetString(item, "type") == "text" && GetString(item, "text") is { Length: > 0 } text)
				parts.Add(text);
		}
		return parts.Count == 0 ? null : string.Join(Environment.NewLine, parts);
	}

	static string ResolveExecutable()
	{
		var installed = new List<string>();
		var desktop = new List<string>();
		var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		if (OperatingSystem.IsWindows()) {
			installed.Add(Path.Combine(
				Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
				"npm", "node_modules", "@opencode", "cli", "bin", "opencode.exe"));
			desktop.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "OpenCode", "opencode-cli.exe"));
		} else if (OperatingSystem.IsMacOS()) {
			// The OpenCode desktop app ships its CLI as Resources/opencode-cli (v2.4.4 in the app checked).
			foreach (var applications in new[] { "/Applications", Path.Combine(home, "Applications") })
				desktop.Add(Path.Combine(applications, "OpenCode.app", "Contents", "Resources", "opencode-cli"));
		}
		return ChatExecutableLocator.Resolve("OD_OPENCODE_BIN", "opencode", installed, desktop);
	}

	static void ValidateSession(ChatSessionReference session)
	{
		ArgumentNullException.ThrowIfNull(session);
		if (!string.Equals(session.ProviderId, ProviderId, StringComparison.Ordinal))
			throw new ArgumentException("The session does not belong to the OpenCode provider.", nameof(session));
		if (string.IsNullOrWhiteSpace(session.SessionId))
			throw new ArgumentException("A session id is required.", nameof(session));
		if (string.IsNullOrWhiteSpace(session.WorkspaceDirectory))
			throw new ArgumentException("A workspace directory is required.", nameof(session));
	}

	static JsonElement GetProperty(JsonElement element, string name)
		=> element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

	static JsonDocument? ParseLine(string line)
	{
		try {
			return JsonDocument.Parse(line);
		} catch (JsonException) {
			return null;
		}
	}

	static string? GetString(JsonElement element, string name)
	{
		var value = GetProperty(element, name);
		return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
	}

	static string? GetDirectory(JsonElement info)
		=> GetString(GetProperty(info, "location"), "directory");

	static DateTimeOffset? GetTimestamp(JsonElement element, string name)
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
