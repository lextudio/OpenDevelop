using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Chat.Providers;

/// <summary>The requests of an agent with the Agent Client Protocol, version 1 (https://agentclientprotocol.com).</summary>
internal sealed class AcpClient : AgentRpcClient
{
	const int ProtocolVersion = 1;
	readonly string name;
	JsonElement capabilities;

	AcpClient(Process process, string name, TimeSpan requestTimeout)
		: base(process, name, requestTimeout)
	{
		this.name = name;
	}

	/// <summary>Whether a message can be added to a running reply. Not part of the protocol yet: an extension several agents share.</summary>
	public bool CanSteer { get; private set; }

	public bool CanDelete => Has("delete");

	public static async Task<AcpClient> StartAsync(string executable, ChatAgentDescription agent, string workingDirectory, TimeSpan requestTimeout, CancellationToken cancellationToken)
	{
		var client = new AcpClient(StartProcess(executable, agent.Arguments, workingDirectory, agent.InstallHint ?? string.Empty), agent.Name, requestTimeout);
		try {
			// No file system or terminal of the client: the agent uses its own, under its own permission rules.
			var result = await client.RequestAsync("initialize", new {
				protocolVersion = ProtocolVersion,
				clientCapabilities = new { },
				clientInfo = new { name = "OpenDevelop.Chat", title = "OpenDevelop", version = "1.0" },
			}, cancellationToken).ConfigureAwait(false);
			if (Property(result, "protocolVersion") is { ValueKind: JsonValueKind.Number } version && version.GetInt32() != ProtocolVersion)
				throw new InvalidOperationException($"{agent.Name} speaks version {version} of the Agent Client Protocol, not {ProtocolVersion}.");
			client.capabilities = Property(result, "agentCapabilities");
			client.CanSteer = IsTrue(Property(Property(Property(result, "_meta"), "steering"), "supported"))
				|| IsTrue(Property(Property(Property(client.capabilities, "_meta"), "steering"), "supported"));
			return client;
		} catch {
			await client.DisposeAsync().ConfigureAwait(false);
			throw;
		}
	}

	public Task<JsonElement> ListSessionsAsync(string? workingDirectory, string? cursor, CancellationToken cancellationToken)
	{
		if (!Has("list"))
			throw new NotSupportedException(name + " cannot list its sessions.");
		var parameters = new Dictionary<string, object>();
		if (workingDirectory != null)
			parameters["cwd"] = workingDirectory;
		if (cursor != null)
			parameters["cursor"] = cursor;
		return RequestAsync("session/list", parameters, cancellationToken);
	}

	/// <summary>The MCP servers the next opened session gets; an agent that has no HTTP transport gets only the programs.</summary>
	public IReadOnlyList<ChatMcpServer> McpServers { get; set; } = Array.Empty<ChatMcpServer>();

	object[] McpServerList()
	{
		bool http = IsTrue(Property(Property(capabilities, "mcpCapabilities"), "http"));
		return McpServers.Where(server => server.Url == null || http).Select(server => server.Url != null
			? (object)new { type = "http", name = server.Name, url = server.Url, headers = Pairs(server.Headers) }
			: new { name = server.Name, command = server.Command, args = server.Arguments, env = Pairs(server.Environment) }).ToArray();

		static object[] Pairs(IReadOnlyDictionary<string, string> pairs) => pairs.Select(pair => (object)new { name = pair.Key, value = pair.Value }).ToArray();
	}

	public Task<JsonElement> NewSessionAsync(string workingDirectory, CancellationToken cancellationToken)
		=> RequestAsync("session/new", new { cwd = Path.GetFullPath(workingDirectory), mcpServers = McpServerList() }, cancellationToken);

	/// <summary>Opens a session; its whole conversation comes as updates before this returns.</summary>
	public Task<JsonElement> LoadSessionAsync(string sessionId, string workingDirectory, CancellationToken cancellationToken)
		=> IsTrue(Property(capabilities, "loadSession"))
			? RequestAsync("session/load", new { sessionId, cwd = Path.GetFullPath(workingDirectory), mcpServers = McpServerList() }, cancellationToken)
			: throw new NotSupportedException(name + " cannot open an earlier session.");

	/// <summary>Opens a session without its conversation, when the agent can.</summary>
	public Task<JsonElement> ResumeSessionAsync(string sessionId, string workingDirectory, CancellationToken cancellationToken)
		=> Has("resume")
			? RequestAsync("session/resume", new { sessionId, cwd = Path.GetFullPath(workingDirectory), mcpServers = McpServerList() }, cancellationToken)
			: LoadSessionAsync(sessionId, workingDirectory, cancellationToken);

	public Task<JsonElement> SetOptionAsync(string sessionId, string configId, string value, CancellationToken cancellationToken)
		=> RequestAsync("session/set_config_option", new { sessionId, configId, value }, cancellationToken);

	/// <summary>Sends a message; returns when the agent's whole reply has come as updates.</summary>
	/// <param name="onEnd">Called when the reply ends, before what the agent writes after that is read.</param>
	public Task<JsonElement> PromptAsync(string sessionId, string text, Action onEnd, CancellationToken cancellationToken)
		=> RequestAsync("session/prompt", new { sessionId, prompt = Text(text) }, cancellationToken, Timeout.InfiniteTimeSpan, onEnd);

	/// <param name="onAnswer">Called when the agent answers, before the updates after that are read.</param>
	/// <returns>False when no reply is running.</returns>
	public async Task<bool> SteerAsync(string sessionId, string text, Action onAnswer, CancellationToken cancellationToken)
	{
		var result = await RequestAsync("_session/steering", new { sessionId, prompt = Text(text) }, cancellationToken, onAnswer: onAnswer).ConfigureAwait(false);
		return String(result, "outcome") == "injected";
	}

	/// <summary>Stops the reply, whose request then returns.</summary>
	public Task CancelAsync(string sessionId) => NotifyAsync("session/cancel", new { sessionId }, CancellationToken.None);

	/// <summary>Removes a session that was only needed for one question, as far as the agent can.</summary>
	public Task DiscardSessionAsync(string sessionId, CancellationToken cancellationToken)
		=> CanDelete ? RequestAsync("session/delete", new { sessionId }, cancellationToken)
			: Has("close") ? RequestAsync("session/close", new { sessionId }, cancellationToken)
			: Task.CompletedTask;

	bool Has(string sessionCapability) => Property(Property(capabilities, "sessionCapabilities"), sessionCapability).ValueKind is JsonValueKind.Object or JsonValueKind.True;

	static object[] Text(string text) => new object[] { new { type = "text", text } };

	internal static JsonElement Property(JsonElement element, string name)
		=> element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

	internal static string? String(JsonElement element, string name)
		=> Property(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

	internal static IEnumerable<JsonElement> Items(JsonElement element, string name)
		=> Property(element, name) is { ValueKind: JsonValueKind.Array } value ? value.EnumerateArray() : Enumerable.Empty<JsonElement>();

	static bool IsTrue(JsonElement element) => element.ValueKind == JsonValueKind.True;
}
