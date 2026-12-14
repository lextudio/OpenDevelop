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

public sealed class OpenCodeSessionProvider : IChatSessionProvider, IChatStreamingSessionProvider, IChatInlineCompletionProvider, IChatModelProvider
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

	/// <summary>Every model <c>opencode models</c> lists, one per line, in its order.</summary>
	public async Task<IReadOnlyList<ChatModelChoice>> ListModelsAsync(CancellationToken cancellationToken = default)
	{
		string output;
		try {
			output = await ChatProcessRunner.RunAsync(executable, new[] { "models" }, Environment.CurrentDirectory, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
		} catch (Exception ex) when (ex is ChatProviderUnavailableException or InvalidOperationException or TimeoutException) {
			return Array.Empty<ChatModelChoice>();
		}
		return ParseModelList(output);
	}

	internal static IReadOnlyList<ChatModelChoice> ParseModelList(string output)
		=> output.Split('\n')
			.Select(line => line.Trim())
			.Where(line => line.Length > 0 && !line.Contains(' ') && line.Contains('/'))
			.Distinct(StringComparer.Ordinal)
			.Select(line => new ChatModelChoice(line))
			.ToArray();

	/// <summary>The command, then <c>-m model</c> when one is picked, then the rest.</summary>
	string[] WithModel(string[] command, string[] rest)
		=> model == null ? command.Concat(rest).ToArray() : command.Concat(new[] { "-m", model }).Concat(rest).ToArray();

	/// <summary>One <c>opencode run</c> per request, with the chosen model (else the configured one) and the user's login.</summary>
	public async Task<string?> GetInlineCompletionAsync(ChatInlineCompletionRequest request, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		if (request.Position < 0 || request.Position > request.Text.Length)
			return null;
		string answer = await ChatProcessRunner.RunAsync(
			executable,
			request.Model == null
				? new[] { "run", InlineCompletionPrompt.Build(request.FilePath, request.Text, request.Position) }
				: new[] { "run", "-m", request.Model, InlineCompletionPrompt.Build(request.FilePath, request.Text, request.Position) },
			InlineCompletionPrompt.WorkingDirectory(request.FilePath),
			InlineCompletionPrompt.RequestTimeout,
			cancellationToken).ConfigureAwait(false);
		return InlineCompletionPrompt.CleanAnswer(answer);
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
		"OpenCode is not available. Install the OpenCode CLI and make sure 'opencode' is on PATH, " +
		"or set OD_OPENCODE_BIN to its absolute path.";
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
			var apiJson = await ChatProcessRunner.RunAsync(
				executable,
				new[] { "api", "get", "/api/session", "--param", "limit=100" },
				query.WorkspaceDirectory,
				processTimeout,
				cancellationToken).ConfigureAwait(false);
			return ParseApiSessionList(apiJson, query.WorkspaceDirectory);
		}
		var json = await ChatProcessRunner.RunAsync(
			executable,
			new[] { "session", "list", "--format", "json", "--max-count", "100" },
			query.WorkspaceDirectory,
			processTimeout,
			cancellationToken).ConfigureAwait(false);
		return ParseSessionList(json, Id, query.WorkspaceDirectory);
	}

	public async Task<ChatTranscript> LoadTranscriptAsync(ChatSessionReference session, CancellationToken cancellationToken = default)
	{
		ValidateSession(session);
		var json = await ChatProcessRunner.RunAsync(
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
		var completed = false;
		await foreach (var line in ChatStreamingProcess.StreamLinesAsync(
			executable,
			WithModel(new[] { "run" }, new[] { "--session", session.SessionId, "--format", "json", prompt }),
			session.WorkspaceDirectory,
			TimeSpan.FromMinutes(10),
			cancellationToken).ConfigureAwait(false)) {
			foreach (var item in ParseStreamLine(line, partText)) {
				if (item.Kind == ChatStreamEventKind.Completed)
					completed = true;
				yield return item;
				if (completed)
					yield break;
			}
		}
		// A run can close its stdout after the final text without emitting step_finish.
		if (!completed)
			yield return new ChatStreamEvent(ChatStreamEventKind.Completed);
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
					?? "OpenCode reported an error.");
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
				title = "(untitled session)";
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
				title = "(untitled session)";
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
		var title = GetString(info, "title") ?? "(untitled session)";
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
