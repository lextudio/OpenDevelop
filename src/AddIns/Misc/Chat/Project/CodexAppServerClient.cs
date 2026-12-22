using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Chat.Sessions;

namespace OpenDevelop.Chat.Providers;

/// <summary>The requests of <c>codex app-server</c>.</summary>
internal sealed class CodexAppServerClient : AgentRpcClient
{
	CodexAppServerClient(Process process, TimeSpan startTimeout)
		: base(process, "Codex", startTimeout)
	{
	}

	public static CodexAppServerClient Start(string executable, string workingDirectory, TimeSpan timeout)
	{
		if (string.IsNullOrWhiteSpace(executable))
			throw new ArgumentException("A Codex executable is required.", nameof(executable));

		return new CodexAppServerClient(StartProcess(executable, new[] { "app-server" }, workingDirectory, "Install Codex and make sure 'codex' is on PATH."), timeout);
	}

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

	public Task<JsonElement> ResumeThreadAsync(string threadId, CancellationToken cancellationToken, ChatAgentSettingsForCodex? agent = null)
	{
		if (string.IsNullOrWhiteSpace(threadId))
			throw new ArgumentException("A thread id is required.", nameof(threadId));
		// Only thread metadata is needed before starting a turn; hydrating every historical
		// turn would make resume of a long session needlessly slow.
		var parameters = new Dictionary<string, object> { ["threadId"] = threadId, ["excludeTurns"] = true };
		agent?.AddTo(parameters);
		return RequestAsync("thread/resume", parameters, cancellationToken);
	}

	/// <summary>Starts a thread that is kept, in <paramref name="workingDirectory"/>. Codex saves it with its first turn.</summary>
	public Task<JsonElement> StartThreadAsync(string workingDirectory, CancellationToken cancellationToken, ChatAgentSettingsForCodex? agent = null)
	{
		var parameters = new Dictionary<string, object> { ["cwd"] = workingDirectory };
		agent?.AddTo(parameters);
		return RequestAsync("thread/start", parameters, cancellationToken);
	}

	/// <param name="model">The model for this turn (and the thread's next ones); null to leave the thread's own.</param>
	/// <param name="effort">The reasoning effort, likewise.</param>
	/// <param name="fast">Whether to use the fast service tier. With a picked model, false goes back to the standard one.</param>
	public Task<JsonElement> StartTurnAsync(string threadId, string prompt, CancellationToken cancellationToken, string? model = null, string? effort = null, bool fast = false)
	{
		if (string.IsNullOrWhiteSpace(threadId))
			throw new ArgumentException("A thread id is required.", nameof(threadId));
		if (string.IsNullOrWhiteSpace(prompt))
			throw new ArgumentException("A prompt is required.", nameof(prompt));
		var parameters = new Dictionary<string, object?> {
			["threadId"] = threadId,
			["input"] = new[] { new { type = "text", text = prompt } },
		};
		if (model != null)
			parameters["model"] = model;
		if (effort != null)
			parameters["effort"] = effort;
		if (fast || model != null)
			parameters["serviceTier"] = fast ? CodexSessionProvider.FastTier : null;
		return RequestAsync("turn/start", parameters, cancellationToken);
	}

	/// <summary>
	/// Starts a thread that is not saved, cannot write and never asks for approval: the inline completion's one-shot
	/// request (doc/technotes/inline-completion.md in OpenDevelop). Instructions take the place of Codex's own, and then
	/// no AGENTS.md is read either.
	/// </summary>
	public Task<JsonElement> StartEphemeralThreadAsync(string workingDirectory, string? model, CancellationToken cancellationToken, string? instructions = null)
	{
		var parameters = new Dictionary<string, object> {
			["cwd"] = workingDirectory,
			["sandbox"] = "read-only",
			["approvalPolicy"] = "never",
			["ephemeral"] = true,
			["config"] = new Dictionary<string, object> { ["model_reasoning_effort"] = "low" },
		};
		if (instructions != null) {
			parameters["baseInstructions"] = instructions;
			parameters["config"] = new Dictionary<string, object> { ["model_reasoning_effort"] = "low", ["project_doc_max_bytes"] = 0, ["web_search"] = "disabled" };
		}
		if (!string.IsNullOrWhiteSpace(model))
			parameters["model"] = model;
		return RequestAsync("thread/start", parameters, cancellationToken);
	}

	public Task<JsonElement> InterruptTurnAsync(string threadId, string turnId, CancellationToken cancellationToken)
		=> RequestAsync("turn/interrupt", new { threadId, turnId }, cancellationToken);

	/// <summary>Adds a message to the running turn; an error when that turn is not the active one any more.</summary>
	public Task<JsonElement> SteerTurnAsync(string threadId, string turnId, string prompt, CancellationToken cancellationToken)
		=> RequestAsync("turn/steer", new { threadId, input = new[] { new { type = "text", text = prompt } }, expectedTurnId = turnId }, cancellationToken);
}

/// <summary>
/// What a thread gets from <see cref="ChatAgentContext"/>: developer instructions, and the IDE's MCP server in the thread's
/// configuration. Both are given again on every resume, because the server's port changes from one run to the next.
/// </summary>
public sealed record ChatAgentSettingsForCodex(string? Instructions, IReadOnlyList<ChatMcpServer> Servers)
{
	internal void AddTo(Dictionary<string, object> parameters)
	{
		if (!string.IsNullOrWhiteSpace(Instructions))
			parameters["developerInstructions"] = Instructions;
		if (Servers.Count > 0)
			parameters["config"] = new Dictionary<string, object> { ["mcp_servers"] = Servers.ToDictionary(server => server.Name, Configuration) };
	}

	static object Configuration(ChatMcpServer server)
	{
		var entry = new Dictionary<string, object>();
		if (server.Url != null) {
			entry["url"] = server.Url;
			if (server.Headers.Count > 0)
				entry["http_headers"] = server.Headers;
		} else {
			entry["command"] = server.Command!;
			entry["args"] = server.Arguments;
			if (server.Environment.Count > 0)
				entry["env"] = server.Environment;
		}
		return entry;
	}

	public static async Task<ChatAgentSettingsForCodex?> ReadAsync(string directory, CancellationToken cancellationToken)
	{
		if (ChatAgentContext.Current is not { } context)
			return null;
		var instructions = await context.GetInstructionsAsync(cancellationToken).ConfigureAwait(false);
		var servers = await context.GetServersAsync(directory, cancellationToken).ConfigureAwait(false);
		return instructions == null && servers.Count == 0 ? null : new ChatAgentSettingsForCodex(instructions, servers);
	}
}
