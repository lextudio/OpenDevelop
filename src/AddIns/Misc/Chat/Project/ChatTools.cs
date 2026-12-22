using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenDevelop.Chat;

/// <summary>A tool that another extension lets the coding agents call, such as reading a container's log. It must only read: agents call it
/// without asking the user.</summary>
/// <param name="Name">Unique among the extensions' tools: lower-case letters, digits and '_', such as <c>container_logs</c>.</param>
/// <param name="Description">What it does and when to use it, for the model.</param>
/// <param name="InputSchema">The JSON Schema of its arguments, an object schema.</param>
public sealed record ChatTool(string Name, string Description, string InputSchema);

/// <summary>What a tool call returns: text for the model, and whether the call failed.</summary>
public sealed record ChatToolResult(string Text, bool IsError = false);

/// <summary>
/// The service <c>OpenDevelop.Chat.Tools</c> that other extensions offer to the Chat add-in: what the coding agents should know
/// about the extension and what the user has open in it, and the tools they may call. Every extension may offer one. They have
/// a copy of the interface and its records, as for <see cref="IChatAgentSource"/>.
/// </summary>
public interface IChatToolSource
{
	/// <summary>Instructions for the agent, asked again before every reply so they can say what is open or selected now; null for none.</summary>
	Task<string?> GetInstructionsAsync(CancellationToken cancellationToken);

	Task<IReadOnlyList<ChatTool>> GetToolsAsync(CancellationToken cancellationToken);

	/// <param name="arguments">The arguments as a JSON object.</param>
	Task<ChatToolResult> CallToolAsync(string name, string arguments, CancellationToken cancellationToken);
}

/// <summary>
/// What the coding agents get from the IDE or the Keystone Shell product they run in: instructions, and the extensions' tools on a
/// Model Context Protocol server that only this machine can reach and only with its secret path. Providers that can pass them to
/// their CLI do so for every reply; the agents still work without them.
/// </summary>
public sealed class ChatAgentContext
{
	public static ChatAgentContext? Current { get; set; }

	/// <summary>The name the MCP server has in the agents' configuration.</summary>
	public const string ServerName = "opendevelop";

	readonly Func<CancellationToken, Task<string?>> instructions;
	readonly Func<string, CancellationToken, Task<IReadOnlyList<ChatMcpServer>>>? servers;

	/// <param name="servers">The user's and the repository's MCP servers for a conversation in a folder.</param>
	public ChatAgentContext(Func<CancellationToken, Task<string?>> instructions, string? mcpUrl, Func<string, CancellationToken, Task<IReadOnlyList<ChatMcpServer>>>? servers = null)
	{
		this.instructions = instructions;
		this.servers = servers;
		McpUrl = mcpUrl;
	}

	/// <summary>The MCP server's URL (streamable HTTP), or null when no extension offers tools.</summary>
	public string? McpUrl { get; }

	/// <summary>
	/// The MCP servers for the next reply in <paramref name="directory"/>: the IDE's own first, then the user's and the
	/// repository's. Those that could not be read are left out.
	/// </summary>
	public async Task<IReadOnlyList<ChatMcpServer>> GetServersAsync(string directory, CancellationToken cancellationToken)
	{
		var result = new List<ChatMcpServer>();
		if (McpUrl != null)
			result.Add(new ChatMcpServer(ServerName) { Url = McpUrl });
		if (servers != null) {
			try {
				using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
				limit.CancelAfter(TimeSpan.FromSeconds(10));
				result.AddRange(await servers(directory, limit.Token).ConfigureAwait(false));
			} catch (Exception ex) when (!cancellationToken.IsCancellationRequested) {
				Console.Error.WriteLine("Chat could not read the MCP servers: " + ex.Message);
			}
		}
		return result;
	}

	/// <summary>The instructions for the next reply; null when there are none or they could not be read in time.</summary>
	public async Task<string?> GetInstructionsAsync(CancellationToken cancellationToken)
	{
		try {
			using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			limit.CancelAfter(TimeSpan.FromSeconds(10));
			return await instructions(limit.Token).ConfigureAwait(false);
		} catch (Exception ex) when (!cancellationToken.IsCancellationRequested) {
			Console.Error.WriteLine("Chat could not read the agent instructions: " + ex.Message);
			return null;
		}
	}
}

/// <summary>
/// The extensions' tools on one MCP server (streamable HTTP, JSON responses only) at
/// <c>http://127.0.0.1:&lt;port&gt;/mcp/&lt;secret&gt;/</c>. A tool name that two extensions use stays with the first.
/// </summary>
public sealed class ChatToolServer : IDisposable
{
	readonly HttpListener listener = new();
	readonly IReadOnlyList<IChatToolSource> sources;
	readonly CancellationTokenSource lifetime = new();

	/// <summary>
	/// The query of the URL for an agent that has no other way to get the instructions: the server then sends them when the agent
	/// connects, which it does for every reply.
	/// </summary>
	public const string InstructionsQuery = "?instructions=1";

	Dictionary<string, (ChatTool Tool, IChatToolSource Source)>? tools;

	ChatToolServer(IReadOnlyList<IChatToolSource> sources, int port, string secret)
	{
		this.sources = sources;
		Url = $"http://127.0.0.1:{port}/mcp/{secret}/";
		listener.Prefixes.Add(Url);
	}

	public string Url { get; }

	/// <summary>Starts a server for <paramref name="sources"/>.</summary>
	public static ChatToolServer Start(IReadOnlyList<IChatToolSource> sources)
	{
		var probe = new TcpListener(IPAddress.Loopback, 0);
		probe.Start();
		int port = ((IPEndPoint)probe.LocalEndpoint).Port;
		probe.Stop();
		var server = new ChatToolServer(sources, port, Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant());
		server.listener.Start();
		_ = server.ServeAsync();
		return server;
	}

	async Task ServeAsync()
	{
		while (!lifetime.IsCancellationRequested) {
			HttpListenerContext context;
			try {
				context = await listener.GetContextAsync().ConfigureAwait(false);
			} catch (Exception) when (lifetime.IsCancellationRequested || !listener.IsListening) {
				return;
			}
			_ = Task.Run(() => AnswerAsync(context));
		}
	}

	async Task AnswerAsync(HttpListenerContext context)
	{
		var response = context.Response;
		try {
			if (context.Request.HttpMethod != "POST") {
				// No server-sent events: every answer comes back in the response to its request.
				response.StatusCode = 405;
				return;
			}
			JsonNode? message;
			using (var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8))
				message = JsonNode.Parse(await reader.ReadToEndAsync().ConfigureAwait(false));
			JsonNode? answer;
			if (message is JsonArray batch) {
				var answers = await Task.WhenAll(batch.OfType<JsonObject>().Select(item => HandleAsync(item))).ConfigureAwait(false);
				answer = new JsonArray(answers.Where(item => item != null).ToArray());
			} else {
				answer = message is JsonObject single ? await HandleAsync(single, context.Request.Url?.Query == InstructionsQuery).ConfigureAwait(false) : Error(null, -32600, "Not a JSON-RPC message.");
			}
			if (answer == null || answer is JsonArray { Count: 0 }) {
				response.StatusCode = 202;
				return;
			}
			var bytes = Encoding.UTF8.GetBytes(answer.ToJsonString());
			response.ContentType = "application/json";
			response.ContentLength64 = bytes.Length;
			await response.OutputStream.WriteAsync(bytes, lifetime.Token).ConfigureAwait(false);
		} catch (Exception ex) {
			Console.Error.WriteLine("Chat tool server: " + ex.Message);
			try { response.StatusCode = 400; } catch (InvalidOperationException) { }
		} finally {
			try { response.Close(); } catch (Exception) { }
		}
	}

	internal async Task<JsonNode?> HandleAsync(JsonObject message, bool sendInstructions = false)
	{
		var id = message["id"]?.DeepClone();
		string? method = (string?)message["method"];
		if (id == null)
			return null; // a notification, such as notifications/initialized
		try {
			switch (method) {
				case "initialize":
					var initialized = new JsonObject {
						["protocolVersion"] = (string?)message["params"]?["protocolVersion"] ?? "2025-06-18",
						["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
						["serverInfo"] = new JsonObject { ["name"] = ChatAgentContext.ServerName, ["version"] = "1.0" },
					};
					if (sendInstructions && ChatAgentContext.Current is { } agent && await agent.GetInstructionsAsync(lifetime.Token).ConfigureAwait(false) is { } text)
						initialized["instructions"] = text;
					return Result(id, initialized);
				case "ping":
					return Result(id, new JsonObject());
				case "tools/list":
					return Result(id, new JsonObject {
						["tools"] = new JsonArray((await GetToolsAsync().ConfigureAwait(false)).Values.Select(entry => (JsonNode)new JsonObject {
							["name"] = entry.Tool.Name,
							["description"] = entry.Tool.Description,
							["inputSchema"] = JsonNode.Parse(entry.Tool.InputSchema),
							["annotations"] = new JsonObject { ["readOnlyHint"] = true },
						}).ToArray()),
					});
				case "tools/call":
					string name = (string?)message["params"]?["name"] ?? string.Empty;
					var arguments = message["params"]?["arguments"]?.ToJsonString() ?? "{}";
					ChatToolResult result;
					if (!(await GetToolsAsync().ConfigureAwait(false)).TryGetValue(name, out var target)) {
						result = new ChatToolResult("There is no tool " + name + ".", true);
					} else {
						try {
							using var limit = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
							limit.CancelAfter(TimeSpan.FromMinutes(2));
							result = await target.Source.CallToolAsync(name, arguments, limit.Token).ConfigureAwait(false);
						} catch (Exception ex) {
							result = new ChatToolResult(ex.Message, true);
						}
					}
					return Result(id, new JsonObject {
						["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = result.Text }),
						["isError"] = result.IsError,
					});
				default:
					return Error(id, -32601, "Unknown method " + method + ".");
			}
		} catch (Exception ex) {
			return Error(id, -32603, ex.Message);
		}
	}

	async Task<Dictionary<string, (ChatTool Tool, IChatToolSource Source)>> GetToolsAsync()
	{
		if (tools != null)
			return tools;
		var found = new Dictionary<string, (ChatTool, IChatToolSource)>(StringComparer.Ordinal);
		foreach (var source in sources) {
			try {
				using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
				foreach (var tool in await source.GetToolsAsync(limit.Token).ConfigureAwait(false)) {
					if (tool?.Name is { Length: > 0 } name && !found.ContainsKey(name) && JsonNode.Parse(tool.InputSchema) is JsonObject)
						found[name] = (tool, source);
				}
			} catch (Exception ex) {
				Console.Error.WriteLine("Chat tools of an extension: " + ex.Message);
			}
		}
		return tools = found;
	}

	static JsonObject Result(JsonNode id, JsonNode result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

	static JsonObject Error(JsonNode? id, int code, string message)
		=> new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };

	public void Dispose()
	{
		lifetime.Cancel();
		try { listener.Close(); } catch (ObjectDisposedException) { }
	}
}

static class ChatToolSources
{
	internal const string ServiceName = "OpenDevelop.Chat.Tools";
	internal static readonly Version ServiceVersion = new(1, 0);
}
