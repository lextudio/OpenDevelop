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

public sealed class ClaudeCodeSessionProvider : IChatSessionProvider, IChatStreamingSessionProvider, IChatInlineCompletionProvider, IChatTextProvider, IChatSteeringProvider, IChatModelProvider, IChatSessionCreator
{
	/// <summary>The aliases <c>--model</c> documents, for a CLI that does not answer <see cref="ListModelsAsync"/>'s question.</summary>
	static readonly IReadOnlyList<ChatModelChoice> ModelAliases = new[] {
		new ChatModelChoice("opus") { Name = "Opus" },
		new ChatModelChoice("sonnet") { Name = "Sonnet" },
		new ChatModelChoice("haiku") { Name = "Haiku" },
	};

	string? model;

	/// <inheritdoc/>
	public string? Model {
		get => model;
		set => model = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
	}

	/// <inheritdoc/>
	public string? Effort { get; set; }

	/// <inheritdoc/>
	public bool Fast { get; set; }

	/// <summary>The models Claude Code's own picker shows: the answer to its "initialize" control request, which asks no model.</summary>
	public async Task<IReadOnlyList<ChatModelChoice>> ListModelsAsync(CancellationToken cancellationToken = default)
	{
		try {
			string output = await ChatProcessRunner.RunAsync(
				executable,
				new[] { "-p", "--safe-mode", "--no-session-persistence", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose" },
				Path.GetTempPath(),
				TimeSpan.FromSeconds(30),
				cancellationToken,
				"""{"type":"control_request","request_id":"models","request":{"subtype":"initialize"}}""" + "\n").ConfigureAwait(false);
			var models = ParseModels(output);
			return models.Count > 0 ? models : ModelAliases;
		} catch (Exception ex) when (ex is ChatProviderUnavailableException or InvalidOperationException or TimeoutException or JsonException or KeyNotFoundException) {
			return ModelAliases;
		}
	}

	internal static IReadOnlyList<ChatModelChoice> ParseModels(string output)
	{
		foreach (string line in output.Split('\n')) {
			if (!line.Contains("\"control_response\"", StringComparison.Ordinal))
				continue;
			using var document = JsonDocument.Parse(line);
			if (!document.RootElement.TryGetProperty("response", out var response) || !response.TryGetProperty("response", out response)
			    || !response.TryGetProperty("models", out var list))
				continue;
			var models = new List<ChatModelChoice>();
			string? defaultModel = null;
			foreach (var entry in list.EnumerateArray()) {
				string id = entry.GetProperty("value").GetString()!;
				string? resolved = entry.TryGetProperty("resolvedModel", out var target) ? target.GetString() : null;
				if (id == "default") {
					defaultModel = resolved;
					continue;
				}
				models.Add(new ChatModelChoice(id, entry.TryGetProperty("description", out var description) ? description.GetString() : null) {
					Name = ChatModelNames.Format(entry.TryGetProperty("displayName", out var name) ? name.GetString() : null, id),
					Efforts = entry.TryGetProperty("supportedEffortLevels", out var efforts) ? efforts.EnumerateArray().Select(effort => effort.GetString()!).ToArray() : Array.Empty<string>(),
					FastDescription = entry.TryGetProperty("supportsFastMode", out var fast) && fast.ValueKind == JsonValueKind.True ? "Faster answers, paid with usage credits" : null,
					IsDefault = resolved != null && resolved == defaultModel,
				});
			}
			return ChatModelNames.MarkNewest(models);
		}
		return Array.Empty<ChatModelChoice>();
	}

	/// <summary>The chosen model, effort and fast mode as options, then the arguments.</summary>
	string[] WithModel(params string[] arguments)
	{
		var options = new List<string>();
		if (model != null)
			options.AddRange(new[] { "--model", model });
		if (Effort != null)
			options.AddRange(new[] { "--effort", Effort });
		if (Fast)
			options.AddRange(new[] { "--settings", """{"fastMode":true}""" });
		return options.Concat(arguments).ToArray();
	}

	/// <summary>
	/// One <c>claude -p</c> run per request on the chosen model, saved nowhere and with the file and shell tools
	/// turned off. Claude Code keeps the login and quota; the IDE holds no key.
	/// </summary>
	public async Task<string?> GetInlineCompletionAsync(ChatInlineCompletionRequest request, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		if (request.Position < 0 || request.Position > request.Text.Length)
			return null;
		var arguments = new List<string> {
			"-p", InlineCompletionPrompt.Build(request.FilePath, request.Text, request.Position),
			"--output-format", "text",
			"--no-session-persistence",
		};
		if (request.Model != null)
			arguments.AddRange(new[] { "--model", request.Model });
		arguments.AddRange(new[] { "--disallowedTools", "Bash", "Edit", "Write", "Read", "Glob", "Grep", "WebFetch", "WebSearch", "NotebookEdit", "Task" });
		string answer = await ChatProcessRunner.RunAsync(
			executable,
			arguments,
			InlineCompletionPrompt.WorkingDirectory(request.FilePath),
			InlineCompletionPrompt.RequestTimeout,
			cancellationToken).ConfigureAwait(false);
		return InlineCompletionPrompt.CleanAnswer(answer);
	}

	/// <inheritdoc/>
	public string? DefaultTextModel => "haiku";

	/// <summary>
	/// One <c>claude -p</c> run with a system prompt of its own, no tools and none of the user's customizations: about 800
	/// tokens besides the request, against 31,000 for a plain run in an empty folder (measured with 2.1.296).
	/// </summary>
	public async Task<TextGenerationResult> GenerateTextAsync(TextGenerationRequest request, string? model, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		string json = await ChatProcessRunner.RunAsync(
			executable,
			new[] {
				"-p", "--output-format", "json", "--no-session-persistence", "--safe-mode", "--tools", "",
				"--effort", "low", "--model", model ?? DefaultTextModel!, "--system-prompt", request.Instructions,
			},
			OneShot.WorkingDirectory(),
			OneShot.Timeout,
			cancellationToken,
			request.Prompt).ConfigureAwait(false);
		return ParseTextResult(json);
	}

	internal static TextGenerationResult ParseTextResult(string json)
	{
		using var document = JsonDocument.Parse(json);
		var root = document.RootElement;
		string text = root.TryGetProperty("result", out var result) ? result.GetString() ?? string.Empty : string.Empty;
		if (root.TryGetProperty("is_error", out var isError) && isError.ValueKind == JsonValueKind.True)
			throw new InvalidOperationException(text.Length > 0 ? text : "Claude Code reported an error.");
		var usage = root.TryGetProperty("usage", out var value) ? value : default;
		return new TextGenerationResult(
			text,
			OneShot.Sum(OneShot.Number(usage, "input_tokens"), OneShot.Number(usage, "cache_creation_input_tokens"), OneShot.Number(usage, "cache_read_input_tokens")),
			OneShot.Number(usage, "output_tokens"));
	}

	const string ProviderId = "claude-code";
	readonly string executable;
	readonly string configDirectory;

	public ClaudeCodeSessionProvider(string? executable = null, string? configDirectory = null)
	{
		this.executable = string.IsNullOrWhiteSpace(executable) ? ResolveExecutable() : executable;
		this.configDirectory = string.IsNullOrWhiteSpace(configDirectory) ? ResolveConfigDirectory() : configDirectory;
	}

	public string Id => ProviderId;
	public string DisplayName => "Claude Code";
	public string InstallHint =>
		"Claude Code is not available. Install the Claude Code CLI and make sure 'claude' is on PATH, " +
		"or set OD_CLAUDE_BIN to its absolute path.";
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

	public Task<IReadOnlyList<ChatSessionSummary>> ListSessionsAsync(ChatSessionQuery query, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(query);
		var projectsRoot = Path.Combine(configDirectory, "projects");
		if (!Directory.Exists(projectsRoot))
			return Task.FromResult(drafts.With(Array.Empty<ChatSessionSummary>(), query));

		var workspace = Path.GetFullPath(query.WorkspaceDirectory);
		var sessions = new List<ChatSessionSummary>();
		foreach (var projectDirectory in Directory.EnumerateDirectories(projectsRoot)) {
			foreach (var file in Directory.EnumerateFiles(projectDirectory, "*.jsonl", SearchOption.TopDirectoryOnly)) {
				cancellationToken.ThrowIfCancellationRequested();
				var summary = ParseSummary(new FileInfo(file), workspace);
				if (summary == null)
					continue;
				if (!query.AllProjects && !PathEquals(summary.Reference.WorkspaceDirectory, workspace))
					continue;
				sessions.Add(summary);
			}
		}
		return Task.FromResult(drafts.With(sessions.OrderByDescending(session => session.UpdatedAt).ToArray(), query));
	}

	public Task<ChatTranscript> LoadTranscriptAsync(ChatSessionReference session, CancellationToken cancellationToken = default)
	{
		ValidateSession(session);
		var file = FindSessionFile(session.SessionId);
		if (file == null && drafts.Transcript(session.SessionId) is { } empty)
			return Task.FromResult(empty);
		if (file == null)
			throw new FileNotFoundException($"Claude Code session '{session.SessionId}' was not found.");
		return Task.FromResult(ParseTranscript(file, session));
	}

	public async Task SendPromptAsync(ChatSessionReference session, string prompt, CancellationToken cancellationToken = default)
	{
		ValidateSession(session);
		if (string.IsNullOrWhiteSpace(prompt))
			throw new ArgumentException("A prompt is required.", nameof(prompt));
		await ChatProcessRunner.RunAsync(
			executable,
			WithModel("--print", SessionOption(session.SessionId), session.SessionId, "--output-format", "json", prompt),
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

		var state = new ClaudeStreamState();
		var completed = false;
		var reply = new RunningReply(session.SessionId);
		var asking = new List<Task>();
		var questions = new Dictionary<string, CancellationTokenSource>(StringComparer.Ordinal);
		using var configuration = await ClaudeRunConfiguration.CreateAsync(session.WorkspaceDirectory, SupportsPromptSnapshotAsync, cancellationToken).ConfigureAwait(false);
		running = reply;
		using var asked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		try {
			// With its messages on stdin, the CLI takes more of them while it works.
			await foreach (var line in ChatStreamingProcess.StreamLinesAsync(
				executable,
				WithModel(
					"--print",
					SessionOption(session.SessionId), session.SessionId,
					"--input-format", "stream-json",
					"--output-format", "stream-json",
					"--replay-user-messages",
					"--include-partial-messages",
					"--verbose",
					// What its permission mode does not settle, it asks here instead of refusing it.
					"--permission-prompt-tool", "stdio").Concat(configuration.Arguments),
				session.WorkspaceDirectory,
				TimeSpan.FromMinutes(10),
				cancellationToken,
				reply.Input,
				UserMessage(prompt, Guid.NewGuid().ToString("D"))).ConfigureAwait(false)) {
				reply.Acknowledge(line);
				if (ParsePermissionRequest(line) is { } request) {
					// Not awaited: the CLI goes on writing, and may withdraw the request, while the user decides.
					var question = questions[request.Request.RequestId] = CancellationTokenSource.CreateLinkedTokenSource(asked.Token);
					asking.Add(AnswerPermissionAsync(reply.Input, request, permissionHandler, question.Token));
					continue;
				}
				if (ParseWithdrawnRequest(line) is { } withdrawn && questions.TryGetValue(withdrawn, out var open))
					open.Cancel();
				foreach (var item in ParseStreamLine(line, state)) {
					if (item.Kind == ChatStreamEventKind.Completed) {
						// A message sent just before the end is not in this answer: the CLI goes on with it by itself.
						if (!reply.TryEnd())
							continue;
						completed = true;
					}
					yield return item;
					if (completed)
						yield break;
				}
			}
		} finally {
			asked.Cancel();
			reply.End();
			Interlocked.CompareExchange(ref running, null, reply);
			await Task.WhenAll(asking).ConfigureAwait(false);
			foreach (var question in questions.Values)
				question.Dispose();
		}
		// The final result event is the normal terminator; synthesizing it here keeps the
		// stream contract when a CLI build truncates the last line.
		if (!completed)
			yield return new ChatStreamEvent(ChatStreamEventKind.Completed);
	}

	readonly ChatDrafts drafts = new();

	/// <inheritdoc/>
	public Task<ChatSessionSummary> CreateSessionAsync(string workspaceDirectory, CancellationToken cancellationToken = default)
		=> Task.FromResult(drafts.Add(ProviderId, Guid.NewGuid().ToString("D"), workspaceDirectory));

	/// <summary>Goes on with a session, or starts the one a draft stands for: Claude Code saves it with its first message.</summary>
	string SessionOption(string sessionId) => drafts.Contains(sessionId) && FindSessionFile(sessionId) == null ? "--session-id" : "--resume";

	bool? supportsPromptSnapshot;

	/// <summary>
	/// Whether this CLI records a conversation's system prompt and has the option not to. With the record, a later message would
	/// still tell the agent what was open in the IDE at the first one.
	/// </summary>
	async Task<bool> SupportsPromptSnapshotAsync(CancellationToken cancellationToken)
	{
		if (supportsPromptSnapshot is { } known)
			return known;
		try {
			string help = await ChatProcessRunner.RunAsync(executable, new[] { "--help" }, Environment.CurrentDirectory, TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
			supportsPromptSnapshot = help.Contains("--system-prompt-snapshot", StringComparison.Ordinal);
			return supportsPromptSnapshot.Value;
		} catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) {
			return false;
		}
	}

	/// <summary>
	/// The options that give a run the IDE's instructions and the MCP servers. The servers go through a file only the user can
	/// read, as a command line is visible to every user of the machine and the servers have secrets.
	/// </summary>
	sealed class ClaudeRunConfiguration : IDisposable
	{
		DirectoryInfo? directory;

		public IReadOnlyList<string> Arguments { get; private set; } = Array.Empty<string>();

		public static async Task<ClaudeRunConfiguration> CreateAsync(string workspaceDirectory, Func<CancellationToken, Task<bool>> supportsPromptSnapshot, CancellationToken cancellationToken)
		{
			var result = new ClaudeRunConfiguration();
			if (ChatAgentContext.Current is not { } context)
				return result;
			var arguments = new List<string>();
			// Claude Code reads the repository's file itself, and knows which of its servers the user has turned off.
			var servers = (await context.GetServersAsync(workspaceDirectory, cancellationToken).ConfigureAwait(false)).Where(server => !server.IsFromRepository).ToArray();
			if (await context.GetInstructionsAsync(cancellationToken).ConfigureAwait(false) is { } instructions) {
				arguments.AddRange(new[] { "--append-system-prompt", instructions });
				if (await supportsPromptSnapshot(cancellationToken).ConfigureAwait(false))
					arguments.AddRange(new[] { "--system-prompt-snapshot", "off" });
			}
			if (servers.Length > 0) {
				result.directory = Directory.CreateTempSubdirectory("od-chat-"); // 0700 on Unix
				try {
					string file = Path.Combine(result.directory.FullName, "mcp.json");
					await File.WriteAllTextAsync(file, ChatMcpServers.Write(servers), cancellationToken).ConfigureAwait(false);
					arguments.AddRange(new[] { "--mcp-config", file });
				} catch {
					result.Dispose();
					throw;
				}
				// The IDE's tools only read. Those of the other servers ask, unless the user's settings allow them.
				if (servers.Any(server => server.Name == ChatAgentContext.ServerName))
					arguments.AddRange(new[] { "--allowedTools", "mcp__" + ChatAgentContext.ServerName });
			}
			result.Arguments = arguments;
			return result;
		}

		public void Dispose()
		{
			try {
				directory?.Delete(recursive: true);
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			}
			directory = null;
		}
	}

	/// <summary>A tool that Claude Code asks the user about, with the input to give back when it may run.</summary>
	internal sealed record ClaudePermissionRequest(ChatPermissionRequest Request, string Input);

	internal static ClaudePermissionRequest? ParsePermissionRequest(string line)
	{
		if (!line.Contains("\"can_use_tool\"", StringComparison.Ordinal))
			return null;
		using var document = ParseLine(line);
		if (document == null || GetString(document.RootElement, "type") != "control_request" || GetString(document.RootElement, "request_id") is not { } id)
			return null;
		var request = GetProperty(document.RootElement, "request");
		if (GetString(request, "subtype") != "can_use_tool")
			return null;
		string tool = GetString(request, "tool_name") ?? "tool";
		var input = GetProperty(request, "input");
		string raw = input.ValueKind == JsonValueKind.Object ? input.GetRawText() : "{}";
		return new ClaudePermissionRequest(new ChatPermissionRequest(
			id,
			tool is "Edit" or "MultiEdit" or "Write" or "NotebookEdit" ? ChatPermissionKind.FileChange : ChatPermissionKind.Command,
			tool,
			// All of it: the user decides on what is shown.
			tool == "Bash" ? GetString(input, "command") ?? raw : raw,
			GetString(request, "description")), raw);
	}

	/// <summary>The id of a request that Claude Code no longer needs an answer to.</summary>
	static string? ParseWithdrawnRequest(string line)
	{
		if (!line.Contains("\"control_cancel_request\"", StringComparison.Ordinal))
			return null;
		using var document = ParseLine(line);
		return document != null && GetString(document.RootElement, "type") == "control_cancel_request" ? GetString(document.RootElement, "request_id") : null;
	}

	static async Task AnswerPermissionAsync(
		ChatProcessInput output,
		ClaudePermissionRequest request,
		Func<ChatPermissionRequest, CancellationToken, Task<ChatPermissionDecision>>? handler,
		CancellationToken cancellationToken)
	{
		var decision = ChatPermissionDecision.Deny;
		try {
			if (handler != null)
				decision = await handler(request.Request, cancellationToken).ConfigureAwait(false);
		} catch (Exception ex) {
			Console.Error.WriteLine("Chat permission request: " + ex.Message);
		}
		if (!cancellationToken.IsCancellationRequested)
			await output.WriteLineAsync(PermissionAnswer(request, decision)).ConfigureAwait(false);
	}

	internal static string PermissionAnswer(ClaudePermissionRequest request, ChatPermissionDecision decision)
	{
		using var input = JsonDocument.Parse(request.Input);
		object answer = decision == ChatPermissionDecision.Allow
			? new { behavior = "allow", updatedInput = input.RootElement }
			: new { behavior = "deny", message = "The user did not allow this." };
		return JsonSerializer.Serialize(new { type = "control_response", response = new { subtype = "success", request_id = request.Request.RequestId, response = answer } });
	}

	RunningReply? running;

	/// <inheritdoc/>
	public Task<bool> SteerAsync(ChatSessionReference session, string prompt, CancellationToken cancellationToken = default)
	{
		ValidateSession(session);
		return Volatile.Read(ref running) is { } reply && reply.SessionId == session.SessionId
			? reply.SteerAsync(prompt).WaitAsync(cancellationToken)
			: Task.FromResult(false);
	}

	static string UserMessage(string text, string id) => JsonSerializer.Serialize(new {
		type = "user",
		uuid = id,
		message = new { role = "user", content = new[] { new { type = "text", text } } },
		parent_tool_use_id = (string?)null,
	});

	/// <summary>A running reply and the messages it was given that Claude has not read yet.</summary>
	sealed class RunningReply
	{
		readonly Dictionary<string, TaskCompletionSource<bool>> waiting = new(StringComparer.Ordinal);
		bool goesOn, ended;

		public RunningReply(string sessionId)
		{
			SessionId = sessionId;
			Input = new ChatProcessInput {
				StopLine = """{"type":"control_request","request_id":"stop","request":{"subtype":"interrupt"}}""",
				// A message that Claude has still read is in the session, and must not be sent again.
				LastLines = Acknowledge,
			};
		}

		public string SessionId { get; }
		public ChatProcessInput Input { get; }

		public async Task<bool> SteerAsync(string prompt)
		{
			string id = Guid.NewGuid().ToString("D");
			var read = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
			lock (waiting) {
				if (ended)
					return false;
				waiting.Add(id, read);
			}
			if (!await Input.WriteLineAsync(UserMessage(prompt, id)).ConfigureAwait(false)) {
				lock (waiting)
					waiting.Remove(id);
				return false;
			}
			return await read.Task.ConfigureAwait(false);
		}

		/// <summary>The CLI repeats a message, with its id, when Claude reads it (--replay-user-messages).</summary>
		public void Acknowledge(string line)
		{
			lock (waiting) {
				if (waiting.Count == 0 || !line.Contains("\"isReplay\"", StringComparison.Ordinal))
					return;
				using var document = ParseLine(line);
				if (document != null && GetString(document.RootElement, "uuid") is { } id && waiting.Remove(id, out var read)) {
					goesOn = false;
					read.SetResult(true);
				}
			}
		}

		/// <summary>Ends the reply, unless a message is still to be read; it is in the next answer, acknowledged or not.</summary>
		public bool TryEnd()
		{
			lock (waiting) {
				if (waiting.Count > 0 && !goesOn)
					return !(goesOn = true);
				foreach (var read in waiting.Values)
					read.SetResult(true);
				waiting.Clear();
				return ended = true;
			}
		}

		public void End()
		{
			lock (waiting) {
				ended = true;
				foreach (var read in waiting.Values)
					read.TrySetResult(false);
				waiting.Clear();
			}
		}
	}

	internal sealed class ClaudeStreamState
	{
		public bool SawTextDelta { get; set; }
	}

	internal static IReadOnlyList<ChatStreamEvent> ParseStreamLine(string line, ClaudeStreamState state)
	{
		ArgumentNullException.ThrowIfNull(state);
		var events = new List<ChatStreamEvent>();
		using var document = ParseLine(line);
		if (document == null)
			return events;
		var root = document.RootElement;
		if (root.ValueKind != JsonValueKind.Object)
			return events;

		var type = GetString(root, "type");
		if (type == "stream_event") {
			var streamEvent = GetProperty(root, "event");
			if (GetString(streamEvent, "type") == "content_block_delta") {
				var delta = GetProperty(streamEvent, "delta");
				var deltaType = GetString(delta, "type");
				if (deltaType == "text_delta" && GetString(delta, "text") is { Length: > 0 } text) {
					state.SawTextDelta = true;
					events.Add(new ChatStreamEvent(ChatStreamEventKind.AssistantDelta, text));
				} else if (deltaType == "thinking_delta" && GetString(delta, "thinking") is { Length: > 0 } thinking) {
					events.Add(new ChatStreamEvent(ChatStreamEventKind.ReasoningDelta, thinking));
				}
			}
			return events;
		}

		if (type == "assistant") {
			var content = GetProperty(root, "message", "content");
			if (content.ValueKind != JsonValueKind.Array)
				return events;
			var text = new List<string>();
			foreach (var block in content.EnumerateArray()) {
				var blockType = GetString(block, "type");
				if (blockType == "tool_use") {
					var input = GetProperty(block, "input");
					events.Add(new ChatStreamEvent(
						ChatStreamEventKind.ToolCall,
						ToolCall: new ChatToolCallSummary(
							GetString(block, "id") ?? string.Empty,
							GetString(block, "name") ?? "tool",
							"requested",
							input.ValueKind == JsonValueKind.Undefined ? null : input.GetRawText())));
				} else if (blockType == "text" && !state.SawTextDelta && GetString(block, "text") is { Length: > 0 } value) {
					text.Add(value);
				}
			}
			if (text.Count > 0)
				events.Add(new ChatStreamEvent(ChatStreamEventKind.AssistantDelta, string.Join(Environment.NewLine, text)));
			return events;
		}

		if (type == "result" && GetProperty(root, "is_error").ValueKind == JsonValueKind.True)
			throw new InvalidOperationException(GetString(root, "result") is { Length: > 0 } error ? error : "Claude Code reported an error.");
		if (type == "result")
			events.Add(new ChatStreamEvent(ChatStreamEventKind.Completed));
		return events;
	}

	public ChatSessionLaunchInfo CreateLaunchInfo(ChatSessionReference session)
	{
		ValidateSession(session);
		return new ChatSessionLaunchInfo(
			executable,
			WithModel("--resume", session.SessionId),
			session.WorkspaceDirectory,
			"Claude Code — " + session.SessionId,
			"claude-code:" + session.SessionId);
	}

	public ChatSessionLaunchInfo CreateNewSessionLaunchInfo(string workspaceDirectory)
	{
		if (string.IsNullOrWhiteSpace(workspaceDirectory))
			throw new ArgumentException("A workspace directory is required.", nameof(workspaceDirectory));
		var sessionId = Guid.NewGuid().ToString("D");
		return new ChatSessionLaunchInfo(
			executable,
			WithModel("--session-id", sessionId),
			workspaceDirectory,
			"Claude Code — new session",
			"claude-code:" + sessionId);
	}

	internal static ChatSessionSummary? ParseSummary(FileInfo file, string? fallbackDirectory)
	{
		string? sessionId = null;
		string? cwd = null;
		string? title = null;
		DateTimeOffset? created = null;
		try {
			using var reader = file.OpenText();
			for (var i = 0; i < 200 && reader.ReadLine() is { } line; i++) {
				using var document = ParseLine(line);
				if (document == null)
					continue;
				var root = document.RootElement;
				if (root.ValueKind != JsonValueKind.Object)
					continue;
				sessionId ??= GetString(root, "sessionId");
				cwd ??= GetString(root, "cwd");
				created ??= GetTimestamp(root, "timestamp");
				if (title == null && GetString(root, "type") == "user")
					title = FirstLine(ExtractUserText(root));
				if (sessionId != null && cwd != null && title != null && created != null)
					break;
			}
		} catch (IOException) {
			return null;
		} catch (UnauthorizedAccessException) {
			return null;
		}

		sessionId ??= Path.GetFileNameWithoutExtension(file.Name);
		if (string.IsNullOrWhiteSpace(sessionId))
			return null;
		cwd ??= fallbackDirectory;
		if (string.IsNullOrWhiteSpace(cwd))
			return null;
		title ??= "(untitled session)";
		var updated = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero);
		return new ChatSessionSummary(
			new ChatSessionReference(ProviderId, sessionId, cwd),
			title,
			created,
			updated);
	}

	internal static ChatTranscript ParseTranscript(FileInfo file, ChatSessionReference expectedSession)
	{
		var summary = ParseSummary(file, expectedSession.WorkspaceDirectory)
			?? new ChatSessionSummary(expectedSession, "(untitled session)");
		var messages = new List<ChatTranscriptMessage>();
		using var reader = file.OpenText();
		while (reader.ReadLine() is { } line) {
			using var document = ParseLine(line);
			if (document == null)
				continue;
			var root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object || GetBool(root, "isSidechain") == true)
				continue;
			var type = GetString(root, "type");
			if (type != "user" && type != "assistant")
				continue;
			var timestamp = GetTimestamp(root, "timestamp");
			var content = GetProperty(root, "message", "content");
			if (type == "user")
				AddUserMessage(messages, content, timestamp);
			else
				AddAssistantMessage(messages, content, timestamp);
		}
		return new ChatTranscript(summary, messages);
	}

	static void AddUserMessage(List<ChatTranscriptMessage> messages, JsonElement content, DateTimeOffset? timestamp)
	{
		if (content.ValueKind == JsonValueKind.String) {
			if (!string.IsNullOrWhiteSpace(content.GetString()))
				messages.Add(new ChatTranscriptMessage(ChatMessageRole.User, content.GetString()!, timestamp));
			return;
		}
		if (content.ValueKind != JsonValueKind.Array)
			return;

		var text = new List<string>();
		var toolResults = new List<string>();
		foreach (var block in content.EnumerateArray()) {
			var type = GetString(block, "type");
			if (type == "text" && GetString(block, "text") is { Length: > 0 } value) {
				text.Add(value);
			} else if (type == "tool_result") {
				var output = ExtractContent(GetProperty(block, "content"));
				if (!string.IsNullOrWhiteSpace(output))
					toolResults.Add(output);
			}
		}
		if (text.Count > 0)
			messages.Add(new ChatTranscriptMessage(ChatMessageRole.User, string.Join(Environment.NewLine, text), timestamp));
		foreach (var output in toolResults)
			messages.Add(new ChatTranscriptMessage(ChatMessageRole.Tool, output, timestamp));
	}

	static void AddAssistantMessage(List<ChatTranscriptMessage> messages, JsonElement content, DateTimeOffset? timestamp)
	{
		if (content.ValueKind != JsonValueKind.Array)
			return;
		var text = new List<string>();
		var tools = new List<ChatToolCallSummary>();
		foreach (var block in content.EnumerateArray()) {
			var type = GetString(block, "type");
			if (type == "text" && GetString(block, "text") is { Length: > 0 } value) {
				text.Add(value);
			} else if (type == "tool_use") {
				var input = GetProperty(block, "input");
				tools.Add(new ChatToolCallSummary(
					GetString(block, "id") ?? string.Empty,
					GetString(block, "name") ?? "tool",
					"requested",
					input.ValueKind == JsonValueKind.Undefined ? null : input.GetRawText()));
			}
		}
		if (text.Count > 0 || tools.Count > 0)
			messages.Add(new ChatTranscriptMessage(
				ChatMessageRole.Assistant,
				string.Join(Environment.NewLine, text),
				timestamp,
				tools));
	}

	static string? ExtractUserText(JsonElement root)
	{
		var content = GetProperty(root, "message", "content");
		if (content.ValueKind == JsonValueKind.String)
			return content.GetString();
		if (content.ValueKind != JsonValueKind.Array)
			return null;
		var parts = new List<string>();
		foreach (var block in content.EnumerateArray()) {
			if (GetString(block, "type") == "text" && GetString(block, "text") is { Length: > 0 } text)
				parts.Add(text);
		}
		return parts.Count == 0 ? null : string.Join(Environment.NewLine, parts);
	}

	static string? ExtractContent(JsonElement content)
	{
		if (content.ValueKind == JsonValueKind.String)
			return content.GetString();
		if (content.ValueKind == JsonValueKind.Array) {
			var parts = new List<string>();
			foreach (var block in content.EnumerateArray()) {
				if (GetString(block, "type") == "text" && GetString(block, "text") is { Length: > 0 } text)
					parts.Add(text);
			}
			return parts.Count == 0 ? null : string.Join(Environment.NewLine, parts);
		}
		return null;
	}

	static JsonDocument? ParseLine(string line)
	{
		try {
			return JsonDocument.Parse(line);
		} catch (JsonException) {
			return null;
		}
	}

	FileInfo? FindSessionFile(string sessionId)
	{
		var projectsRoot = Path.Combine(configDirectory, "projects");
		if (!Directory.Exists(projectsRoot))
			return null;
		var fileName = sessionId + ".jsonl";
		foreach (var projectDirectory in Directory.EnumerateDirectories(projectsRoot)) {
			var candidate = Path.Combine(projectDirectory, fileName);
			if (File.Exists(candidate))
				return new FileInfo(candidate);
		}
		return null;
	}

	static string ResolveExecutable()
	{
		var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		var installed = new List<string> { Path.Combine(profile, ".local", "bin", "claude") };
		var desktop = new List<string>();
		if (OperatingSystem.IsMacOS()) {
			installed.Add(Path.Combine(profile, ".local", "share", "claude", "ClaudeCode.app", "Contents", "MacOS", "claude"));
			// The Claude desktop app keeps the Claude Code it runs under
			// Application Support/Claude/claude-code/<version>/<build>/claude.app (2.1.345 in the app checked).
			var root = Path.Combine(profile, "Library", "Application Support", "Claude", "claude-code");
			desktop.AddRange(ChatExecutableLocator.Versioned(root, version => ChatExecutableLocator.Subdirectories(version)
				.Select(build => Path.Combine(build, "claude.app", "Contents", "MacOS", "claude"))));
		} else if (OperatingSystem.IsWindows()) {
			var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude", "claude-code");
			desktop.AddRange(ChatExecutableLocator.Versioned(root, version => ChatExecutableLocator.Subdirectories(version)
				.Select(build => Path.Combine(build, "claude.exe"))));
		}
		return ChatExecutableLocator.Resolve("OD_CLAUDE_BIN", "claude", installed, desktop);
	}

	static string ResolveConfigDirectory()
	{
		var configured = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
		if (!string.IsNullOrWhiteSpace(configured))
			return configured;
		return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
	}

	static bool PathEquals(string left, string right)
	{
		if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
			return false;
		try {
			return string.Equals(
				Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar),
				Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar),
				OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
		} catch (ArgumentException) {
			return false;
		}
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

	static void ValidateSession(ChatSessionReference session)
	{
		ArgumentNullException.ThrowIfNull(session);
		if (!string.Equals(session.ProviderId, ProviderId, StringComparison.Ordinal))
			throw new ArgumentException("The session does not belong to the Claude Code provider.", nameof(session));
		if (string.IsNullOrWhiteSpace(session.SessionId))
			throw new ArgumentException("A session id is required.", nameof(session));
		if (string.IsNullOrWhiteSpace(session.WorkspaceDirectory))
			throw new ArgumentException("A workspace directory is required.", nameof(session));
	}

	static JsonElement GetProperty(JsonElement element, params string[] path)
	{
		var current = element;
		foreach (var name in path) {
			if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(name, out current))
				return default;
		}
		return current;
	}

	static string? GetString(JsonElement element, string name)
	{
		var value = GetProperty(element, name);
		return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
	}

	static bool? GetBool(JsonElement element, string name)
	{
		var value = GetProperty(element, name);
		return value.ValueKind == JsonValueKind.True ? true : value.ValueKind == JsonValueKind.False ? false : null;
	}

	static DateTimeOffset? GetTimestamp(JsonElement element, string name)
	{
		var value = GetProperty(element, name);
		if (value.ValueKind != JsonValueKind.String || !value.TryGetDateTimeOffset(out var timestamp))
			return null;
		return timestamp;
	}
}
