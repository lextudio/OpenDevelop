using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using OpenDevelop.Chat.Harness;
using OpenDevelop.Chat.Providers;
using OpenDevelop.Chat.Sessions;
using OpenDevelop.Chat.ViewModels;
using Xunit;

namespace OpenDevelop.Chat.Tests;

public sealed class HarnessAgentTests : IDisposable
{
	readonly string directory = Directory.CreateTempSubdirectory("OpenDevelop-agent-").FullName;
	readonly string workspace;
	readonly HarnessConversationStore store;

	public HarnessAgentTests()
	{
		workspace = Directory.CreateDirectory(Path.Combine(directory, "work")).FullName;
		store = new HarnessConversationStore(Path.Combine(directory, "store"));
	}

	public void Dispose() => Directory.Delete(directory, recursive: true);

	static CancellationToken Token => TestContext.Current.CancellationToken;

	/// <summary>A model that answers each request with the next scripted turn and keeps what it was sent.</summary>
	sealed class ScriptedModel : IHarnessModel
	{
		readonly Queue<Func<HarnessRequest, HarnessTurn>> turns;
		public readonly List<JsonArray> Sent = new();

		public ScriptedModel(params Func<HarnessRequest, HarnessTurn>[] turns) => this.turns = new(turns);

		public Task<HarnessTurn> StreamTurnAsync(HarnessRequest request, Action<HarnessDeltaKind, string> onDelta, CancellationToken cancellationToken)
		{
			Sent.Add(new JsonArray(request.Messages.Select(message => message.DeepClone()).ToArray()));
			var turn = turns.Dequeue()(request);
			foreach (var block in turn.Content.OfType<JsonObject>().Where(block => (string?)block["type"] == "text"))
				onDelta(HarnessDeltaKind.Text, (string)block["text"]!);
			return Task.FromResult(turn);
		}
	}

	static Func<HarnessRequest, HarnessTurn> Says(string text)
		=> _ => new HarnessTurn(new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }), "end_turn");

	static Func<HarnessRequest, HarnessTurn> Calls(string id, string name, string input, string stopReason = "tool_use")
		=> _ => new HarnessTurn(new JsonArray(
			new JsonObject { ["type"] = "thinking", ["thinking"] = "", ["signature"] = "sig-" + id },
			new JsonObject { ["type"] = "tool_use", ["id"] = id, ["name"] = name, ["input"] = JsonNode.Parse(input) }), stopReason);

	async Task<List<ChatStreamEvent>> RunAsync(
		HarnessAgent agent,
		HarnessConversation conversation,
		string prompt,
		Func<ChatPermissionRequest, CancellationToken, Task<ChatPermissionDecision>>? permission = null,
		CancellationToken cancellationToken = default)
	{
		var events = new List<ChatStreamEvent>();
		await foreach (var item in agent.RunAsync(conversation, prompt, "claude-opus-5-5", "high", permission,
			               cancellationToken == default ? Token : cancellationToken))
			events.Add(item);
		return events;
	}

	static JsonObject ResultFor(HarnessConversation conversation, string id)
		=> conversation.Messages.SelectMany(message => ((JsonArray)message["content"]!).OfType<JsonObject>())
			.Single(block => (string?)block["type"] == "tool_result" && (string?)block["tool_use_id"] == id);

	[Fact]
	public async Task ReadingRunsAtOnceAndItsResultGoesBackWithTheHistoryKeptVerbatim()
	{
		File.WriteAllText(Path.Combine(workspace, "a.txt"), "alpha\nbeta\n");
		var model = new ScriptedModel(Calls("t1", "read_file", """{"path":"a.txt"}"""), Says("It has two lines."));
		var agent = new HarnessAgent(model, store);
		var conversation = HarnessConversation.Create(workspace);

		var events = await RunAsync(agent, conversation, "What is in a.txt?");

		Assert.Equal(ChatStreamEventKind.Completed, events[^1].Kind);
		Assert.Contains(events, item => item.ToolCall is { Name: "read_file", Status: "completed" } call && call.Output!.Contains("2\tbeta"));
		Assert.Equal("1\talpha\n2\tbeta\n", (string)ResultFor(conversation, "t1")["content"]!);
		// The second request carries the first answer as it came, thinking signature included.
		Assert.Equal("sig-t1", (string)model.Sent[1][1]!["content"]![0]!["signature"]!);
		Assert.Equal(new[] { "user", "assistant", "user", "assistant" }, conversation.Messages.Select(message => (string)message["role"]!));

		var reloaded = store.Load(conversation.Id)!;
		Assert.Equal(conversation.ToJson().ToJsonString(), reloaded.ToJson().ToJsonString());
		Assert.Equal("What is in a.txt?", reloaded.Title);
		var transcript = reloaded.Transcript(ClaudeApiSessionProvider.ProviderId);
		Assert.Equal(new[] { ChatMessageRole.User, ChatMessageRole.Assistant, ChatMessageRole.Assistant }, transcript.Messages.Select(message => message.Role));
		Assert.Equal("completed", transcript.Messages[1].ToolCalls!.Single().Status);
	}

	[Theory]
	[InlineData(ChatPermissionDecision.Deny)]
	[InlineData(ChatPermissionDecision.Allow)]
	public async Task WritingWaitsForTheUser(ChatPermissionDecision decision)
	{
		var model = new ScriptedModel(Calls("w", "write_file", """{"path":"src/new.txt","content":"hello"}"""), Says("Done."));
		var agent = new HarnessAgent(model, store);
		var conversation = HarnessConversation.Create(workspace);
		var asked = new List<ChatPermissionRequest>();

		await RunAsync(agent, conversation, "Create it.", (request, _) => {
			asked.Add(request);
			return Task.FromResult(decision);
		});

		var request = Assert.Single(asked);
		Assert.Equal(ChatPermissionKind.FileChange, request.Kind);
		Assert.Equal("Write src/new.txt", request.Title);
		string file = Path.Combine(workspace, "src", "new.txt");
		var result = ResultFor(conversation, "w");
		if (decision == ChatPermissionDecision.Allow) {
			Assert.Equal("hello", File.ReadAllText(file));
			Assert.Null(result["is_error"]);
		} else {
			Assert.False(File.Exists(file));
			Assert.True((bool)result["is_error"]!);
			Assert.Contains("declined", (string)result["content"]!);
		}
	}

	[Fact]
	public async Task WithoutAWindowToAskInNothingChangesTheWorkspace()
	{
		var model = new ScriptedModel(Calls("c", "run_command", """{"command":"touch made"}"""), Says("Could not."));
		var conversation = HarnessConversation.Create(workspace);

		await RunAsync(new HarnessAgent(model, store), conversation, "Run it.");

		Assert.False(File.Exists(Path.Combine(workspace, "made")));
		Assert.True((bool)ResultFor(conversation, "c")["is_error"]!);
	}

	[Theory]
	[InlineData("""{"content":"x"}""", "needs \"path\"")]
	[InlineData("""{"path":3,"content":"x"}""", "must be a string")]
	[InlineData("""{"path":"a","content":"x","mode":"w"}""", "no input \"mode\"")]
	public async Task AnInputThatDoesNotMatchTheSchemaIsAnsweredWithAnErrorAndNotRun(string input, string error)
	{
		var model = new ScriptedModel(Calls("w", "write_file", input), Says("Sorry."));
		var conversation = HarnessConversation.Create(workspace);
		int asked = 0;

		await RunAsync(new HarnessAgent(model, store), conversation, "Write.", (_, _) => {
			asked++;
			return Task.FromResult(ChatPermissionDecision.Allow);
		});

		Assert.Equal(0, asked);
		var result = ResultFor(conversation, "w");
		Assert.True((bool)result["is_error"]!);
		Assert.Contains(error, (string)result["content"]!);
	}

	[Fact]
	public async Task ACallCutOffAtTheOutputLimitIsNotRun()
	{
		var model = new ScriptedModel(Calls("w", "write_file", """{"path":"a","content":"x"}""", "max_tokens"), Says("Again."));
		var conversation = HarnessConversation.Create(workspace);

		await RunAsync(new HarnessAgent(model, store), conversation, "Write.", (_, _) => Task.FromResult(ChatPermissionDecision.Allow));

		Assert.False(File.Exists(Path.Combine(workspace, "a")));
		Assert.Contains("cut off", (string)ResultFor(conversation, "w")["content"]!);
	}

	[Fact]
	public async Task AMessageSentWhileAToolRunsGoesWithItsResult()
	{
		HarnessAgent? agent = null;
		HarnessConversation conversation = HarnessConversation.Create(workspace);
		var model = new ScriptedModel(
			request => {
				Assert.True(agent!.Steer(conversation.Id, "Also count the files."));
				return Calls("l", "list_directory", """{"path":""}""")(request);
			},
			Says("Two."));
		agent = new HarnessAgent(model, store);

		await RunAsync(agent, conversation, "List the folder.");

		var last = (JsonArray)model.Sent[1][^1]!["content"]!;
		Assert.Equal("tool_result", (string)last[0]!["type"]!);
		Assert.Equal("Also count the files.", (string)last[1]!["text"]!);
		Assert.False(agent.Steer(conversation.Id, "Too late."));
	}

	[Fact]
	public async Task AMessageSentWhileTheModelDeclinesStillReachesIt()
	{
		HarnessAgent? agent = null;
		var conversation = HarnessConversation.Create(workspace);
		var model = new ScriptedModel(
			_ => {
				Assert.True(agent!.Steer(conversation.Id, "Then just explain it."));
				return new HarnessTurn(new JsonArray(), "refusal", "Declined.");
			},
			Says("Here is the explanation."));
		agent = new HarnessAgent(model, store);

		var events = await RunAsync(agent, conversation, "Do it.");

		Assert.Equal(2, model.Sent.Count);
		Assert.Equal("Then just explain it.", (string)model.Sent[1][^1]!["content"]![0]!["text"]!);
		Assert.Contains(events, item => item.Text?.Contains("declined", StringComparison.Ordinal) == true);
	}

	[Fact]
	public async Task AMessageTakenByAReplyThatFailsStaysInTheHistory()
	{
		HarnessAgent? agent = null;
		var conversation = HarnessConversation.Create(workspace);
		var model = new ScriptedModel(_ => {
			Assert.True(agent!.Steer(conversation.Id, "And this."));
			throw new InvalidOperationException("The network went away.");
		});
		agent = new HarnessAgent(model, store);

		await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(agent, conversation, "Start."));

		Assert.False(agent.Steer(conversation.Id, "Too late."));
		var saved = store.Load(conversation.Id)!;
		var only = Assert.Single(saved.Messages);
		Assert.Equal(new[] { "Start.", "And this." }, ((JsonArray)only["content"]!).Select(block => (string)block!["text"]!));
	}

	[Fact]
	public async Task AStoppedReplyLeavesAHistoryTheNextPromptContinues()
	{
		using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
		var model = new ScriptedModel(Calls("c", "run_command", """{"command":"true"}"""), Says("Hello again."));
		var agent = new HarnessAgent(model, store);
		var conversation = HarnessConversation.Create(workspace);

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(agent, conversation, "Run it.", (_, token) => {
			stop.Cancel();
			return Task.FromResult(ChatPermissionDecision.Allow);
		}, stop.Token));

		Assert.Contains("Stopped", (string)ResultFor(conversation, "c")["content"]!);
		await RunAsync(agent, conversation, "Never mind.");
		// The answers to the stopped call and the new prompt share one user message.
		Assert.Equal(new[] { "user", "assistant", "user", "assistant" }, conversation.Messages.Select(message => (string)message["role"]!));
		var joined = (JsonArray)conversation.Messages[2]["content"]!;
		Assert.Equal(new[] { "tool_result", "text" }, joined.Select(block => (string)block!["type"]!));
	}

	[Fact]
	public void PathsThatLeadOutOfTheWorkspaceAreRefused()
	{
		var tools = new HarnessTools(workspace);
		Assert.Throws<HarnessToolInputException>(() => tools.Resolve("../outside.txt"));
		Assert.Throws<HarnessToolInputException>(() => tools.Resolve(Path.Combine(directory, "store", "x.json")));
		Assert.Equal(Path.Combine(workspace, "a", "b.txt"), tools.Resolve("a/b.txt"));
		if (!OperatingSystem.IsWindows()) {
			Directory.CreateSymbolicLink(Path.Combine(workspace, "link"), directory);
			Assert.Throws<HarnessToolInputException>(() => tools.Resolve("link/store"));
		}
	}

	[Theory]
	[InlineData("**/*.cs", "src/a/B.cs", true)]
	[InlineData("**/*.cs", "B.cs", true)]
	[InlineData("src/*.cs", "src/a/B.cs", false)]
	[InlineData("src/?.json", "src/a.json", true)]
	public void GlobsMatchRelativePaths(string glob, string path, bool matches)
		=> Assert.Equal(matches, HarnessTools.Glob(glob).IsMatch(path));

	[Fact]
	public async Task AnEditNeedsTextThatOccursOnce()
	{
		File.WriteAllText(Path.Combine(workspace, "c.txt"), "one two two");
		var tools = new HarnessTools(workspace);
		using var twice = JsonDocument.Parse("""{"path":"c.txt","old_text":"two","new_text":"2"}""");
		using var once = JsonDocument.Parse("""{"path":"c.txt","old_text":"one","new_text":"1"}""");

		Assert.True((await tools.RunAsync("edit_file", twice.RootElement, Token)).IsError);
		Assert.False((await tools.RunAsync("edit_file", once.RootElement, Token)).IsError);
		Assert.Equal("1 two two", File.ReadAllText(Path.Combine(workspace, "c.txt")));
	}

	[Fact]
	public async Task TheProviderStartsListsAndLoadsConversationsPerFolder()
	{
		var provider = new ClaudeApiSessionProvider(new ScriptedModel(Says("Hi.")), store);
		string other = Directory.CreateDirectory(Path.Combine(directory, "other")).FullName;

		var created = await provider.CreateSessionAsync(workspace, Token);
		await provider.CreateSessionAsync(other, Token);
		await foreach (var _ in provider.StreamPromptAsync(created.Reference, "Hello", null, Token)) {
		}

		var listed = Assert.Single(await provider.ListSessionsAsync(new ChatSessionQuery(workspace + Path.DirectorySeparatorChar), Token));
		Assert.Equal("Hello", listed.Title);
		Assert.Equal("Hi.", listed.Preview);
		Assert.Equal(2, (await provider.ListSessionsAsync(new ChatSessionQuery(workspace, AllProjects: true), Token)).Count);
		var transcript = await provider.LoadTranscriptAsync(created.Reference, Token);
		Assert.Equal(new[] { "Hello", "Hi." }, transcript.Messages.Select(message => message.Text));
	}

	[Fact]
	public async Task TheClaudeApiRequestCarriesTheAgentSettingsAndTheStreamBecomesATurn()
	{
		using var listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		int port = ((IPEndPoint)listener.LocalEndpoint).Port;
		string sse = string.Concat(
			Event("message_start", """{"type":"message_start","message":{"id":"msg_1","type":"message","role":"assistant","model":"claude-opus-5-5","content":[],"stop_reason":null,"stop_sequence":null,"usage":{"input_tokens":10,"output_tokens":1}}}"""),
			Event("content_block_start", """{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}"""),
			Event("content_block_delta", """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Hel"}}"""),
			Event("content_block_delta", """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"lo"}}"""),
			Event("content_block_stop", """{"type":"content_block_stop","index":0}"""),
			Event("message_delta", """{"type":"message_delta","delta":{"stop_reason":"end_turn","stop_sequence":null},"usage":{"output_tokens":2}}"""),
			Event("message_stop", """{"type":"message_stop"}"""));
		var served = ServeOnceAsync(listener, sse);
		var model = new AnthropicHarnessModel(() => new AnthropicClient { ApiKey = "test-key", BaseUrl = "http://127.0.0.1:" + port });
		var deltas = new StringBuilder();

		var turn = await model.StreamTurnAsync(
			new HarnessRequest("claude-opus-5-5", "high", "System text.", HarnessTools.Definitions,
				new[] { new JsonObject { ["role"] = "user", ["content"] = new JsonArray(HarnessConversation.TextBlock("Hi")) } }),
			(kind, text) => deltas.Append(text), Token);

		var (headers, body) = await served;
		Assert.Equal("Hello", deltas.ToString());
		Assert.Equal("end_turn", turn.StopReason);
		Assert.Equal("Hello", (string)turn.Content[0]!["text"]!);
		Assert.Contains("server-side-fallback-2026-07-01", headers);
		Assert.Contains("compact-2026-01-12", headers);
		var json = JsonNode.Parse(body)!;
		Assert.Equal("claude-opus-5-5", (string)json["model"]!);
		Assert.True((bool)json["stream"]!);
		Assert.Equal("adaptive", (string)json["thinking"]!["type"]!);
		Assert.Equal("high", (string)json["output_config"]!["effort"]!);
		Assert.Equal("default", (string)json["fallbacks"]!);
		Assert.Equal("compact_20260112", (string)json["context_management"]!["edits"]![0]!["type"]!);
		var tools = (JsonArray)json["tools"]!;
		Assert.Equal(HarnessTools.Definitions.Count, tools.Count);
		Assert.All(tools, tool => Assert.True((bool)tool!["eager_input_streaming"]!));
		Assert.Equal("Hi", (string)json["messages"]![0]!["content"]![0]!["text"]!);
	}

	[Fact]
	public async Task ANewConversationOfTheBuiltInAgentStartsInTheWindowNotInATerminal()
	{
		var registry = new ChatProviderRegistry();
		registry.Register(new ClaudeApiSessionProvider(new ScriptedModel(), store));
		int terminals = 0;
		using var browser = new ChatSessionBrowserViewModel(registry, _ => { }, _ => {
			terminals++;
			return Task.CompletedTask;
		});

		await browser.StartNewConversationAsync(workspace);

		Assert.Equal(0, terminals);
		var item = Assert.Single(browser.Sessions);
		Assert.Same(item, browser.SelectedSessionItem);
		Assert.Equal(workspace, item.Session.Reference.WorkspaceDirectory);
		Assert.Single(store.List());
	}

	static string Event(string name, string data) => "event: " + name + "\ndata: " + data + "\n\n";

	/// <summary>Answers one HTTP request with the server-sent events, and returns its headers and body.</summary>
	static async Task<(string Headers, string Body)> ServeOnceAsync(TcpListener listener, string sse)
	{
		using var client = await listener.AcceptTcpClientAsync(Token);
		using var stream = client.GetStream();
		var received = new MemoryStream();
		var buffer = new byte[65536];
		int headerEnd = -1, length = 0;
		while (true) {
			int read = await stream.ReadAsync(buffer, Token);
			if (read == 0)
				break;
			received.Write(buffer, 0, read);
			string text = Encoding.UTF8.GetString(received.ToArray());
			if (headerEnd < 0 && (headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal)) >= 0) {
				var line = text[..headerEnd].Split("\r\n").First(header => header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
				length = int.Parse(line["Content-Length:".Length..].Trim());
			}
			if (headerEnd >= 0 && received.Length >= headerEnd + 4 + length)
				break;
		}
		string all = Encoding.UTF8.GetString(received.ToArray());
		byte[] payload = Encoding.UTF8.GetBytes(sse);
		byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nContent-Length: " + payload.Length + "\r\nConnection: close\r\n\r\n");
		await stream.WriteAsync(head, Token);
		await stream.WriteAsync(payload, Token);
		return (all[..headerEnd], all[(headerEnd + 4)..]);
	}
}
