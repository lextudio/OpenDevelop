using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenDevelop.Chat.Providers;
using OpenDevelop.Chat.Sessions;
using Xunit;

namespace OpenDevelop.Chat.Tests;

public sealed class ChatToolsTests
{
	sealed class EchoSource : IChatToolSource
	{
		public string? LastArguments;

		public Task<string?> GetInstructionsAsync(CancellationToken cancellationToken) => Task.FromResult<string?>("Echo things.");

		public Task<IReadOnlyList<ChatTool>> GetToolsAsync(CancellationToken cancellationToken)
			=> Task.FromResult<IReadOnlyList<ChatTool>>(new[] {
				new ChatTool("echo", "Says it back.", """{"type":"object","properties":{"text":{"type":"string"}}}"""),
				new ChatTool("fail", "Throws.", """{"type":"object"}"""),
				new ChatTool("bad", "Its schema is no object.", "[]"),
			});

		public Task<ChatToolResult> CallToolAsync(string name, string arguments, CancellationToken cancellationToken)
		{
			LastArguments = arguments;
			if (name == "fail")
				throw new InvalidOperationException("It broke.");
			return Task.FromResult(new ChatToolResult("echo: " + JsonNode.Parse(arguments)?["text"]));
		}
	}

	static async Task<(HttpStatusCode Status, JsonNode? Body)> PostAsync(HttpClient client, string url, string json)
	{
		using var response = await client.PostAsync(url, new StringContent(json, Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);
		string text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
		bool isJson = response.Content.Headers.ContentType?.MediaType == "application/json";
		return (response.StatusCode, isJson ? JsonNode.Parse(text) : null);
	}

	[Fact]
	public async Task ToolServerAnswersTheMcpMethodsOverHttp()
	{
		var source = new EchoSource();
		using var server = ChatToolServer.Start(new[] { source });
		using var client = new HttpClient();

		var (status, body) = await PostAsync(client, server.Url, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26"}}""");
		Assert.Equal(HttpStatusCode.OK, status);
		Assert.Equal("2025-03-26", (string?)body?["result"]?["protocolVersion"]);
		Assert.Equal(ChatAgentContext.ServerName, (string?)body?["result"]?["serverInfo"]?["name"]);

		(status, body) = await PostAsync(client, server.Url, """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
		Assert.Equal(HttpStatusCode.Accepted, status);
		Assert.Null(body);

		(status, body) = await PostAsync(client, server.Url, """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
		var names = body?["result"]?["tools"]?.AsArray().Select(tool => (string?)tool?["name"]).ToArray();
		Assert.Equal(new[] { "echo", "fail" }, names);

		(status, body) = await PostAsync(client, server.Url, """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"echo","arguments":{"text":"hi"}}}""");
		Assert.Equal("echo: hi", (string?)body?["result"]?["content"]?[0]?["text"]);
		Assert.False((bool?)body?["result"]?["isError"]);
		Assert.Equal("hi", (string?)JsonNode.Parse(source.LastArguments!)?["text"]);

		(status, body) = await PostAsync(client, server.Url, """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"fail"}}""");
		Assert.True((bool?)body?["result"]?["isError"]);
		Assert.Equal("It broke.", (string?)body?["result"]?["content"]?[0]?["text"]);

		(status, body) = await PostAsync(client, server.Url, """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"missing"}}""");
		Assert.True((bool?)body?["result"]?["isError"]);

		(status, body) = await PostAsync(client, server.Url, """{"jsonrpc":"2.0","id":6,"method":"resources/list"}""");
		Assert.Equal(-32601, (int?)body?["error"]?["code"]);

		(status, body) = await PostAsync(client, server.Url, """[{"jsonrpc":"2.0","id":7,"method":"ping"},{"jsonrpc":"2.0","method":"notifications/cancelled"}]""");
		Assert.Equal(7, (int?)Assert.Single(body!.AsArray())?["id"]);

		using var get = await client.GetAsync(server.Url, TestContext.Current.CancellationToken);
		Assert.Equal(HttpStatusCode.MethodNotAllowed, get.StatusCode);
	}

	[Fact]
	public async Task ToolServerAnswersOnlyAtItsSecretPath()
	{
		using var server = ChatToolServer.Start(new[] { new EchoSource() });
		using var client = new HttpClient();
		string elsewhere = new Uri(new Uri(server.Url), "/mcp/").ToString();

		var (status, _) = await PostAsync(client, elsewhere, """{"jsonrpc":"2.0","id":1,"method":"ping"}""");

		Assert.Equal(HttpStatusCode.NotFound, status);
		Assert.Matches("^http://127\\.0\\.0\\.1:[0-9]+/mcp/[0-9a-f]{32}/$", server.Url);
	}

	[Fact]
	public void CodexSettingsBecomeThreadParameters()
	{
		var parameters = new Dictionary<string, object>();

		new ChatAgentSettingsForCodex("Be brief.", new[] { new ChatMcpServer(ChatAgentContext.ServerName) { Url = "http://127.0.0.1:1/mcp/x/" } }).AddTo(parameters);

		var json = JsonNode.Parse(JsonSerializer.Serialize(parameters))!;
		Assert.Equal("Be brief.", (string?)json["developerInstructions"]);
		Assert.Equal("http://127.0.0.1:1/mcp/x/", (string?)json["config"]?["mcp_servers"]?[ChatAgentContext.ServerName]?["url"]);
	}

	[Fact]
	public async Task CodexDraftStaysUnderItsIdOnceItsThreadStarts()
	{
		var provider = new CodexSessionProvider("codex-that-is-never-started");
		string workspace = Path.GetFullPath(Path.GetTempPath());
		var draft = await provider.CreateSessionAsync(workspace, TestContext.Current.CancellationToken);
		var query = new ChatSessionQuery(workspace);
		var other = new ChatSessionSummary(new ChatSessionReference("codex", "thread-other", workspace), "Other");

		Assert.StartsWith("draft-", draft.Reference.SessionId);
		Assert.Null(provider.ThreadOf(draft.Reference.SessionId));
		Assert.Equal("thread-other", provider.ThreadOf("thread-other"));
		Assert.Equal(new[] { draft.Reference.SessionId, "thread-other" }, provider.WithDrafts(new[] { other }, query).Select(s => s.Reference.SessionId));
		Assert.Empty(provider.WithDrafts(Array.Empty<ChatSessionSummary>(), new ChatSessionQuery(Path.Combine(workspace, "elsewhere"))));
		var transcript = await provider.LoadTranscriptAsync(draft.Reference, TestContext.Current.CancellationToken);
		Assert.Empty(transcript.Messages);

		provider.Started(draft.Reference.SessionId, "thread-new");
		var started = new ChatSessionSummary(new ChatSessionReference("codex", "thread-new", workspace), "Hello");

		Assert.Equal("thread-new", provider.ThreadOf(draft.Reference.SessionId));
		var listed = provider.WithDrafts(new[] { started, other }, query);
		Assert.Equal(new[] { draft.Reference.SessionId, "thread-other" }, listed.Select(s => s.Reference.SessionId));
		Assert.Equal("Hello", listed[0].Title);
	}
}
