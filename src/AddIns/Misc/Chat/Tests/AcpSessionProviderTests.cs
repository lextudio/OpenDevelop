using System.Text.Json;
using OpenDevelop.Chat.Providers;
using OpenDevelop.Chat.Sessions;
using Xunit;

namespace OpenDevelop.Chat.Tests;

// An agent of another extension: a process that speaks the Agent Client Protocol. The messages are those of GitHub Copilot
// CLI 1.0.128, shortened.
public sealed class AcpSessionProviderTests : IDisposable
{
	static CancellationToken Cancel => TestContext.Current.CancellationToken;
	readonly string directory = Directory.CreateTempSubdirectory("od-acp-").FullName;
	string LogPath => Path.Combine(directory, "log.txt");
	string Log => File.ReadAllText(LogPath);

	public void Dispose() => Directory.Delete(directory, true);

	const string Options = "\"configOptions\":" + """[{"type":"select","id":"mode","category":"mode","currentValue":"a","options":[{"value":"a","name":"Agent"}]},{"type":"select","id":"model","name":"Model","category":"model","currentValue":"small","options":[{"value":"auto","name":"Auto","description":"Picks one"},{"value":"small","name":"Small 1"}]},{"type":"select","id":"reasoning_effort","category":"thought_level","currentValue":"medium","options":[{"value":"low","name":"low"},{"value":"medium","name":"medium"}]}]""";
	const string AutoOptions = "\"configOptions\":" + """[{"type":"select","id":"model","category":"model","currentValue":"auto","options":[{"value":"auto","name":"Auto"},{"value":"small","name":"Small 1"}]}]""";
	const string Reply = """
		update '{"sessionUpdate":"agent_thought_chunk","content":{"type":"text","text":"Hm"},"messageId":"m0"}'
		update '{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"I will "},"messageId":"m1"}'
		update '{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"look."},"messageId":"m1"}'
		update '{"sessionUpdate":"tool_call","toolCallId":"c1","title":"cat notes.txt","kind":"execute","status":"pending","rawInput":{"command":"cat notes.txt"}}'
		""";
	const string ReplyEnd = """
		update '{"sessionUpdate":"tool_call_update","toolCallId":"c1","status":"completed","content":[{"type":"content","content":{"type":"text","text":"hello"}}]}'
		update '{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"Done."},"messageId":"m2"}'
		""";

	/// <param name="cases">The shell cases for the requests a test needs: <c>method) ... ;;</c>, with <c>answer RESULT</c> and <c>update UPDATE</c>.</param>
	AcpSessionProvider Agent(string cases, string session = "\"list\":{},\"close\":{}", string meta = "")
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake agent is a POSIX shell script.");
		string path = Path.Combine(directory, "agent");
		File.WriteAllText(path, $$$"""
			#!/bin/bash
			answer() { echo '{"jsonrpc":"2.0","id":'"$id"',"result":'"$1"'}'; }
			update() { echo '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s1","update":'"$1"'}}'; }
			echo "args $*" >> "{{{LogPath}}}"
			while read -r line; do
				echo "$line" >> "{{{LogPath}}}"
				id=$(echo "$line" | sed -nE 's/.*"id":([0-9]+).*/\1/p')
				method=$(echo "$line" | sed -nE 's/.*"method":"([^"]+)".*/\1/p')
				case "$method" in
				initialize) answer '{"protocolVersion":1,"agentCapabilities":{"loadSession":true,"sessionCapabilities":{{{{session}}}}{{{meta}}}}}' ;;
				{{{cases}}}
				esac
			done
			""".Replace("\r\n", "\n"));
		File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		return new AcpSessionProvider(new ChatAgentDescription("agent", "Agent", path, new[] { "--acp" }) {
			NewTerminalArguments = Array.Empty<string>(),
			ResumeTerminalArguments = new[] { "--resume={sessionId}" },
		}, TimeSpan.FromSeconds(20));
	}

	ChatSessionReference Session => new("agent", "s1", directory);

	[Fact]
	public async Task Sessions_are_listed_page_by_page_without_those_of_single_questions()
	{
		var agent = Agent("""
			session/list) if [[ "$line" == *cursor* ]]; then
				answer '{"sessions":[{"sessionId":"s3","cwd":"/b","title":"Third","updatedAt":"2026-12-03T10:00:00Z"}]}'
			else
				answer '{"sessions":[{"sessionId":"s1","cwd":"/a","title":"First\nline","updatedAt":"2026-12-01T10:00:00Z"},{"sessionId":"s2","cwd":"/private/tmp/OpenDevelop.Chat.OneShot"}],"nextCursor":"p2"}'
			fi ;;
			""");
		var sessions = await agent.ListSessionsAsync(new ChatSessionQuery(directory, AllProjects: true), Cancel);
		Assert.Equal(new[] { ("s3", "/b", "Third"), ("s1", "/a", "First line") }, sessions.Select(s => (s.Reference.SessionId, s.Reference.WorkspaceDirectory, s.Title)));
		Assert.Equal("agent", sessions[0].Reference.ProviderId);
		Assert.DoesNotContain("\"cwd\"", Log);
		Assert.StartsWith("args --acp", Log);
		await agent.ListSessionsAsync(new ChatSessionQuery(directory), Cancel);
		Assert.Contains("\"cwd\":" + JsonSerializer.Serialize(directory), Log);
	}

	[Fact]
	public async Task A_transcript_is_what_loading_the_session_replays()
	{
		var agent = Agent("session/load)\nupdate '{\"sessionUpdate\":\"session_info_update\",\"title\":\"Notes\"}'\nupdate '{\"sessionUpdate\":\"user_message_chunk\",\"content\":{\"type\":\"text\",\"text\":\"Read it\"}}'\n"
			+ Reply + "\nupdate '{\"sessionUpdate\":\"user_message_chunk\",\"content\":{\"type\":\"text\",\"text\":\"And then?\"}}'\n" + ReplyEnd + "\nanswer '{}' ;;");
		var transcript = await agent.LoadTranscriptAsync(Session, Cancel);
		Assert.Equal("Notes", transcript.Session.Title);
		Assert.Equal(new[] { (ChatMessageRole.User, "Read it"), (ChatMessageRole.Assistant, "I will look."), (ChatMessageRole.User, "And then?"), (ChatMessageRole.Assistant, "Done.") },
			transcript.Messages.Select(m => (m.Role, m.Text)));
		// The call's result, although it came after the next question.
		Assert.Equal(new ChatToolCallSummary("c1", "cat notes.txt", "completed", "cat notes.txt", "hello"), Assert.Single(transcript.Messages[1].ToolCalls!));
	}

	const string Permission = """echo '{"jsonrpc":"2.0","id":900,"method":"session/request_permission","params":{"sessionId":"s1","toolCall":{"toolCallId":"c1"},"options":[{"optionId":"ever","kind":"allow_always","name":"Always"},{"optionId":"yes","kind":"allow_once","name":"Once"},{"optionId":"no","kind":"reject_once","name":"No"}]}}'; read -r decision; echo "decision $decision" >> "$0.log" """;

	[Theory]
	[InlineData(ChatPermissionDecision.Allow, "yes")]
	[InlineData(ChatPermissionDecision.Deny, "no")]
	public async Task A_reply_streams_and_asks_for_permission_once(ChatPermissionDecision decision, string option)
	{
		var agent = Agent($$$"""
			session/load) update '{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"Old"}}'; answer '{ {{{Options}}} }' ;;
			session/set_config_option) answer '{ {{{Options}}} }' ;;
			session/prompt) {{{Reply}}}
			{{{Permission}}}
			{{{ReplyEnd}}}
			answer '{"stopReason":"end_turn"}' ;;
			""");
		agent.Model = "auto";
		agent.Effort = "low";
		ChatPermissionRequest? asked = null;
		var events = new List<ChatStreamEvent>();
		await foreach (var item in agent.StreamPromptAsync(Session, "Read it", (request, _) => { asked = request; return Task.FromResult(decision); }, Cancel))
			events.Add(item);
		Assert.Equal("I will look.\n\nDone.", string.Concat(events.Where(e => e.Kind == ChatStreamEventKind.AssistantDelta).Select(e => e.Text)));
		Assert.Equal(new[] { "running", "completed" }, events.Where(e => e.ToolCall != null).Select(e => e.ToolCall!.Status));
		Assert.Equal(ChatStreamEventKind.Completed, events[^1].Kind);
		Assert.Equal(new ChatPermissionRequest("c1", ChatPermissionKind.Command, "cat notes.txt", "cat notes.txt"), asked);
		Assert.Contains("\"optionId\":\"" + option + "\"", File.ReadAllText(Path.Combine(directory, "agent.log")));
		Assert.Contains("\"configId\":\"model\",\"value\":\"auto\"", Log);
		Assert.Contains("\"configId\":\"reasoning_effort\",\"value\":\"low\"", Log);
	}

	[Fact]
	public async Task Without_someone_to_ask_permission_is_refused()
	{
		var agent = Agent("session/load) answer '{}' ;;\nsession/prompt) " + Permission + "\nanswer '{\"stopReason\":\"end_turn\"}' ;;");
		await agent.SendPromptAsync(Session, "Read it", Cancel);
		Assert.Contains("\"optionId\":\"no\"", File.ReadAllText(Path.Combine(directory, "agent.log")));
	}

	[Fact]
	public async Task A_message_is_added_to_the_running_reply()
	{
		var agent = Agent("session/load) answer '{}' ;;\nsession/prompt) prompt=$id\n" + Reply + " ;;\n"
			+ "_session/steering) answer '{\"outcome\":\"injected\"}'; id=$prompt\n" + ReplyEnd + "\nanswer '{\"stopReason\":\"end_turn\"}' ;;", meta: ",\"_meta\":{\"steering\":{\"supported\":true}}");
		Assert.False(await agent.SteerAsync(Session, "Early", Cancel));
		Task<bool>? steer = null;
		string text = "";
		await foreach (var item in agent.StreamPromptAsync(Session, "Read it", null, Cancel)) {
			text += item.Kind == ChatStreamEventKind.AssistantDelta ? item.Text : "";
			if (item.Kind == ChatStreamEventKind.ToolCall)
				steer ??= agent.SteerAsync(Session, "More", Cancel);
		}
		Assert.True(await steer!);
		Assert.EndsWith("Done.", text);
		Assert.Contains("\"text\":\"More\"", Log);
		Assert.False(await agent.SteerAsync(Session, "Late", Cancel));
	}

	[Fact]
	public void A_call_the_user_stopped_does_not_run_in_the_history()
	{
		var transcript = new AcpTranscript();
		transcript.Add(JsonSerializer.Deserialize<JsonElement>("""{"sessionUpdate":"tool_call","toolCallId":"c","title":"sleep 30","kind":"execute","status":"pending"}"""));
		Assert.Equal("stopped", Assert.Single(Assert.Single(transcript.ToMessages()).ToolCalls!).Status);
	}

	// Copilot, after a denied permission.
	[Fact]
	public async Task A_message_the_agent_took_but_did_not_answer_is_sent_again()
	{
		var agent = Agent("session/load) answer '{}' ;;\nsession/prompt) if [[ \"$line\" == *More* ]]; then\n" + ReplyEnd + "\nanswer '{\"stopReason\":\"end_turn\"}'\nelse prompt=$id\n" + Reply + "\nfi ;;\n"
			+ "_session/steering) answer '{\"outcome\":\"injected\"}'; id=$prompt; " + Permission + "\nupdate '{\"sessionUpdate\":\"agent_message_chunk\",\"content\":{\"type\":\"text\",\"text\":\"Info: cancelled\"}}'\nanswer '{\"stopReason\":\"end_turn\"}' ;;", meta: ",\"_meta\":{\"steering\":{\"supported\":true}}");
		Task<bool>? steer = null;
		string text = "";
		await foreach (var item in agent.StreamPromptAsync(Session, "Read it", null, Cancel)) {
			text += item.Kind == ChatStreamEventKind.AssistantDelta ? item.Text : "";
			if (item.ToolCall?.Status == "running")
				steer ??= agent.SteerAsync(Session, "More", Cancel);
		}
		Assert.True(await steer!);
		Assert.Equal("I will look.\n\nInfo: cancelled\n\nDone.", text);
		Assert.Equal(2, Log.Split("session/prompt").Length - 1);
	}

	// It may have answered with a tool call only, and messages need no id.
	[Fact]
	public async Task A_message_is_sent_once_when_nothing_was_denied()
	{
		var agent = Agent("session/load) answer '{}' ;;\nsession/prompt) prompt=$id\n" + Reply.Replace(",\"messageId\":\"m1\"", "") + " ;;\n"
			+ "_session/steering) answer '{\"outcome\":\"injected\"}'; id=$prompt; answer '{\"stopReason\":\"end_turn\"}' ;;", meta: ",\"_meta\":{\"steering\":{\"supported\":true}}");
		Task<bool>? steer = null;
		await foreach (var item in agent.StreamPromptAsync(Session, "Read it", null, Cancel)) {
			if (item.Kind == ChatStreamEventKind.ToolCall)
				steer ??= agent.SteerAsync(Session, "More", Cancel);
		}
		Assert.True(await steer!);
		Assert.Equal(1, Log.Split("session/prompt").Length - 1);
	}

	[Fact]
	public async Task Stopping_cancels_the_reply()
	{
		var agent = Agent("session/load) answer '{}' ;;\nsession/prompt) prompt=$id\n" + Reply + " ;;\nsession/cancel) id=$prompt; answer '{\"stopReason\":\"cancelled\"}' ;;");
		using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
		await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => {
			await foreach (var item in agent.StreamPromptAsync(Session, "Read it", null, stop.Token)) {
				if (item.Kind == ChatStreamEventKind.ToolCall)
					stop.Cancel();
			}
		});
		Assert.Contains("session/cancel", Log);
	}

	[Fact]
	public async Task An_agent_that_does_not_read_is_ended_when_the_reply_is_stopped()
	{
		var agent = Agent("session/load) answer '{}'; sleep 60 ;;");
		using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
		stop.CancelAfter(TimeSpan.FromSeconds(1));
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => agent.SendPromptAsync(Session, new string('x', 1_000_000), stop.Token)).WaitAsync(TimeSpan.FromSeconds(30), Cancel);
	}

	[Fact]
	public async Task An_agent_that_ends_says_why()
	{
		var agent = Agent("session/load) answer '{}' ;;\nsession/prompt) echo 'No quota left.' >&2; exit 1 ;;");
		var error = await Assert.ThrowsAsync<InvalidOperationException>(() => agent.SendPromptAsync(Session, "Read it", Cancel));
		Assert.Equal("Agent ended: No quota left.", error.Message);
		// Such as an old version without a protocol server.
		File.WriteAllText(Path.Combine(directory, "agent"), "#!/bin/bash\necho \"error: unknown option '$1'\" >&2\nexit 1\n");
		error = await Assert.ThrowsAsync<InvalidOperationException>(() => agent.ListSessionsAsync(new ChatSessionQuery(directory), Cancel));
		Assert.Equal("Agent ended: error: unknown option '--acp'", error.Message);
	}

	[Fact]
	public async Task Models_have_the_efforts_they_take()
	{
		var agent = Agent($$"""
			session/new) answer '{"sessionId":"s1", {{Options}} }' ;;
			session/set_config_option) answer '{ {{AutoOptions}} }' ;;
			session/close) answer '{}' ;;
			""");
		var models = await agent.ListModelsAsync(Cancel);
		Assert.Equal(new (string, string, string?, bool, int, string?)[] { ("auto", "Auto", "Picks one", false, 0, null), ("small", "Small 1", null, true, 2, "medium") },
			models.Select(m => (m.Id, m.Name, m.Description, m.IsDefault, m.Efforts.Count, m.DefaultEffort)));
		Assert.Contains("session/close", Log);
	}

	[Fact]
	public async Task A_single_question_leaves_no_session()
	{
		string cases = "session/new) answer '{\"sessionId\":\"s1\"}' ;;\nsession/delete) answer '{}' ;;\nsession/prompt) " + Reply + ReplyEnd + "\nanswer '{\"stopReason\":\"end_turn\",\"usage\":{\"inputTokens\":12,\"outputTokens\":3}}' ;;";
		var request = new TextGenerationRequest("Be short.", "Hi");
		await Assert.ThrowsAsync<NotSupportedException>(() => Agent(cases).GenerateTextAsync(request, null, Cancel));
		Assert.DoesNotContain("session/new", Log);
		var result = await Agent(cases, session: "\"delete\":{}").GenerateTextAsync(request, null, Cancel);
		Assert.Equal(new TextGenerationResult("I will look.\n\nDone.", 12, 3), result);
		Assert.Contains("session/delete", Log);
	}

	[Fact]
	public void Terminal_arguments_have_the_session()
	{
		var agent = Agent("");
		Assert.Equal(new[] { "--resume=s1" }, agent.CreateLaunchInfo(Session).Arguments);
		Assert.Empty(agent.CreateNewSessionLaunchInfo(directory).Arguments);
		Assert.True(agent.Capabilities.HasFlag(ChatProviderCapabilities.NewSession | ChatProviderCapabilities.ResumeInTerminal));
		var plain = new AcpSessionProvider(new ChatAgentDescription("x", "X", "no-such-command", Array.Empty<string>()));
		Assert.False(plain.Capabilities.HasFlag(ChatProviderCapabilities.NewSession));
		Assert.False(plain.Capabilities.HasFlag(ChatProviderCapabilities.ResumeInTerminal));
		Assert.Contains("no-such-command", plain.InstallHint);
	}

	[Fact]
	public void Added_agents_are_checked_and_take_no_id()
	{
		var agents = new List<ChatAgentDescription>();
		var errors = new List<string>();
		var arguments = new[] { "--acp" };
		ChatAgentDescriptions.Merge(agents, new[] { "codex" }, new[] {
			new ChatAgentDescription("copilot", "Copilot", "copilot", arguments),
			new ChatAgentDescription("copilot", "Other", "other", arguments),
			new ChatAgentDescription("codex", "Mine", "mine", arguments),
			new ChatAgentDescription("Not valid", "X", "x", arguments),
			new ChatAgentDescription("empty", "", "x", arguments),
			null,
		}, errors.Add);
		Assert.Equal("Copilot", Assert.Single(agents).Name);
		Assert.Equal(5, errors.Count);
		ChatAgentDescriptions.Merge(agents, Array.Empty<string>(), null, errors.Add);
	}

	/// <summary>The installed, signed-in CLI: one small request. OD_CHAT_LIVE_ACP is its command line, such as "copilot --acp --stdio".</summary>
	[Fact]
	public async Task Installed_agent_works()
	{
		string[]? command = Environment.GetEnvironmentVariable("OD_CHAT_LIVE_ACP")?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		Assert.SkipWhen(command is null or { Length: 0 }, "Set OD_CHAT_LIVE_ACP to run a signed-in agent CLI.");
		var agent = new AcpSessionProvider(new ChatAgentDescription("agent", "Agent", command[0], command[1..]));
		Assert.True(await agent.IsAvailableAsync(Cancel), agent.InstallHint);
		var output = TestContext.Current.TestOutputHelper!;
		foreach (var model in await agent.ListModelsAsync(Cancel))
			output.WriteLine($"{(model.IsDefault ? "*" : " ")} {model.Id} | {model.Name} | {model.Description} | {string.Join(' ', model.Efforts)} ({model.DefaultEffort})");
		var sessions = await agent.ListSessionsAsync(new ChatSessionQuery(directory, AllProjects: true), Cancel);
		output.WriteLine(sessions.Count + " sessions");
		string? id = Environment.GetEnvironmentVariable("OD_CHAT_LIVE_ACP_SESSION");
		if (sessions.FirstOrDefault(s => s.Reference.SessionId == id) is not { } session)
			return;
		agent.Model = Environment.GetEnvironmentVariable("OD_CHAT_LIVE_ACP_MODEL");
		int Answers(ChatTranscript transcript) => transcript.Messages.Count(message => message.Role == ChatMessageRole.Assistant && message.Text.Contains("MANGO", StringComparison.Ordinal));
		int before = Answers(await agent.LoadTranscriptAsync(session.Reference, Cancel));
		Task<bool>? steer = null;
		bool asked = false;
		await foreach (var item in agent.StreamPromptAsync(session.Reference, "Run the shell command `sleep 3; touch made2.txt`, then answer DONE.", (request, _) => {
			asked = true;
			output.WriteLine("asked: " + request);
			return Task.FromResult(ChatPermissionDecision.Deny);
		}, Cancel)) {
			if (item.ToolCall != null)
				output.WriteLine(item.ToolCall.ToString());
			steer ??= agent.SteerAsync(session.Reference, "Also write the word MANGO at the very end.", Cancel);
		}
		// A model that was refused before may not try again.
		output.WriteLine("asked for permission: " + asked);
		Assert.True(await steer!);
		var transcript = await agent.LoadTranscriptAsync(session.Reference, Cancel);
		foreach (var message in transcript.Messages)
			output.WriteLine(message.Role + ": " + message.Text + " [" + message.ToolCalls?.Count + "]");
		Assert.Equal(before + 1, Answers(transcript));
	}
}
