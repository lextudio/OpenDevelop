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

public sealed class ClaudeCodeSessionProvider : IChatSessionProvider, IChatStreamingSessionProvider, IChatInlineCompletionProvider, IChatModelProvider
{
	/// <summary>
	/// Claude Code has no command that lists models; these are the aliases its <c>--model</c> option documents, which
	/// always mean that family's current model. A full model name can still be typed.
	/// </summary>
	static readonly IReadOnlyList<ChatModelChoice> ModelAliases = new[] {
		new ChatModelChoice("haiku"),
		new ChatModelChoice("sonnet"),
		new ChatModelChoice("opus"),
	};

	string? model;

	/// <inheritdoc/>
	public string? Model {
		get => model;
		set => model = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
	}

	public Task<IReadOnlyList<ChatModelChoice>> ListModelsAsync(CancellationToken cancellationToken = default)
		=> Task.FromResult(ModelAliases);

	/// <summary><c>--model model</c> first when one is picked, then the arguments.</summary>
	string[] WithModel(params string[] arguments)
		=> model == null ? arguments : new[] { "--model", model }.Concat(arguments).ToArray();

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
			return Task.FromResult<IReadOnlyList<ChatSessionSummary>>(Array.Empty<ChatSessionSummary>());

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
		return Task.FromResult<IReadOnlyList<ChatSessionSummary>>(
			sessions.OrderByDescending(session => session.UpdatedAt).ToArray());
	}

	public Task<ChatTranscript> LoadTranscriptAsync(ChatSessionReference session, CancellationToken cancellationToken = default)
	{
		ValidateSession(session);
		var file = FindSessionFile(session.SessionId)
			?? throw new FileNotFoundException($"Claude Code session '{session.SessionId}' was not found.");
		return Task.FromResult(ParseTranscript(file, session));
	}

	public async Task SendPromptAsync(ChatSessionReference session, string prompt, CancellationToken cancellationToken = default)
	{
		ValidateSession(session);
		if (string.IsNullOrWhiteSpace(prompt))
			throw new ArgumentException("A prompt is required.", nameof(prompt));
		await ChatProcessRunner.RunAsync(
			executable,
			WithModel("--print", "--resume", session.SessionId, "--output-format", "json", prompt),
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

		// Claude Code's print mode has no interactive approval prompt; the CLI applies its own
		// permission mode, so this provider never asks the pad for a decision.
		_ = permissionHandler;
		var state = new ClaudeStreamState();
		var completed = false;
		await foreach (var line in ChatStreamingProcess.StreamLinesAsync(
			executable,
			WithModel(
				"--print",
				"--resume", session.SessionId,
				"--output-format", "stream-json",
				"--include-partial-messages",
				"--verbose",
				prompt),
			session.WorkspaceDirectory,
			TimeSpan.FromMinutes(10),
			cancellationToken).ConfigureAwait(false)) {
			foreach (var item in ParseStreamLine(line, state)) {
				if (item.Kind == ChatStreamEventKind.Completed)
					completed = true;
				yield return item;
				if (completed)
					yield break;
			}
		}
		// The final result event is the normal terminator; synthesizing it here keeps the
		// stream contract when a CLI build truncates the last line.
		if (!completed)
			yield return new ChatStreamEvent(ChatStreamEventKind.Completed);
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
