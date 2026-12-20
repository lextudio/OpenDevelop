using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using OpenDevelop.Chat.Providers;
using OpenDevelop.Chat.Sessions;
using OpenDevelop.Chat.ViewModels;
using Xunit;

namespace OpenDevelop.Chat.Tests;

/// <summary>Messages sent while the agent works: steer, queue, stop and send.</summary>
public sealed class ChatSubmitModeTests : IDisposable
{
	readonly string directory = Directory.CreateTempSubdirectory("od-chat-submit-").FullName;

	public void Dispose() => Directory.Delete(directory, recursive: true);

	static CancellationToken Cancel => TestContext.Current.CancellationToken;

	static async Task WaitForAsync(Func<bool> condition, int seconds = 5)
	{
		for (var attempt = 0; attempt < seconds * 100 && !condition(); attempt++)
			await Task.Delay(10, Cancel);
		Assert.True(condition(), "The expected state was not reached in time.");
	}

	/// <summary>A conversation with a first reply running.</summary>
	static async Task<(ChatSessionBrowserViewModel Browser, Agent Agent, Task Work)> RunningAsync()
	{
		var agent = new Agent();
		var registry = new ChatProviderRegistry();
		registry.Register(agent);
		var browser = new ChatSessionBrowserViewModel(registry, _ => { }, _ => Task.CompletedTask);
		await browser.RefreshAsync();
		Assert.False(browser.IsRunning);
		browser.PromptText = "first";
		var work = browser.SendPromptAsync();
		await WaitForAsync(() => browser.IsStreaming && agent.Prompts.Count == 1);
		Assert.True(browser.IsRunning);
		Assert.Equal("", browser.PromptText);
		Assert.Equal("first", browser.Messages[^1].Text);
		return (browser, agent, work);
	}

	[Fact]
	public async Task A_language_switch_reaches_the_waiting_messages_of_a_hidden_conversation()
	{
		var agent = new Agent { TwoSessions = true };
		var registry = new ChatProviderRegistry();
		registry.Register(agent);
		using var browser = new ChatSessionBrowserViewModel(registry, _ => { }, _ => Task.CompletedTask);
		await browser.RefreshAsync();
		browser.SelectedSessionItem = browser.Sessions.Single(item => item.Session.Reference.SessionId == "s1");
		browser.PromptText = "first";
		var work = browser.SendPromptAsync();
		await WaitForAsync(() => browser.IsStreaming && agent.Prompts.Count == 1);
		browser.QueueByDefault = true;
		browser.PromptText = "later";
		await browser.SendPromptAsync();
		var row = browser.Pending.Single();

		browser.SelectedSessionItem = browser.Sessions.Single(item => item.Session.Reference.SessionId == "s2");
		Assert.Empty(browser.Pending);
		var raised = new List<string?>();
		row.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
		browser.Relocalize();
		Assert.Contains(nameof(ChatPendingRow.StateText), raised);

		agent.Finish();
		await work;
	}

	[Fact]
	public async Task A_steering_message_reaches_the_running_reply()
	{
		var (browser, agent, work) = await RunningAsync();
		using var _ = browser;
		agent.Delivery = new TaskCompletionSource<bool>();
		agent.Say("one");
		await WaitForAsync(() => browser.StreamingText == "one");

		browser.PromptText = "second";
		Assert.True(browser.SendPromptCommand.CanExecute && browser.SteerCommand.CanExecute && browser.QueueCommand.CanExecute && browser.StopAndSendCommand.CanExecute);
		var steering = browser.SendPromptAsync();
		Assert.Equal(("second", "Steering"), (browser.Pending.Single().Text, browser.Pending.Single().StateText));
		agent.Delivery.SetResult(true);
		await steering;
		Assert.False(browser.HasPending);
		Assert.Equal("second", browser.Messages[^1].Text);
		agent.Say("two");
		await WaitForAsync(() => browser.StreamingText == "one" + Environment.NewLine + Environment.NewLine + "two");

		agent.Finish();
		await work;
		Assert.Equal(new[] { "first" }, agent.Prompts);
		Assert.Equal(new[] { "second" }, agent.Steers);
		Assert.False(browser.IsRunning);
	}

	[Fact]
	public async Task Queued_messages_follow_in_order_and_can_be_edited_and_removed()
	{
		var (browser, agent, work) = await RunningAsync();
		using var _ = browser;
		browser.QueueByDefault = true;
		foreach (string text in new[] { "a", "b", "c", "d" }) {
			browser.PromptText = text;
			await browser.SendPromptAsync();
		}
		Assert.Equal(new[] { "a", "b", "c", "d" }, browser.Pending.Select(row => row.Text));
		browser.PromptText = "typed";
		await browser.RemovePendingCommand.ExecuteAsync(browser.Pending[0], Cancel);
		await browser.EditPendingCommand.ExecuteAsync(browser.Pending[0], Cancel);
		Assert.Equal("typed" + Environment.NewLine + "b", browser.PromptText);

		agent.Finish();
		await WaitForAsync(() => agent.Prompts.Count == 2 && browser.IsStreaming);
		Assert.Equal("d", browser.Pending.Single().Text);
		agent.Finish();
		await WaitForAsync(() => agent.Prompts.Count == 3 && browser.IsStreaming);
		agent.Finish();
		await work;
		Assert.Equal(new[] { "first", "c", "d" }, agent.Prompts);
		Assert.Empty(agent.Steers);
		// What is in the box is not lost when the transcript is read again.
		Assert.Equal("typed" + Environment.NewLine + "b", browser.PromptText);
	}

	[Fact]
	public async Task Stop_and_send_ends_the_reply_and_goes_before_the_queue()
	{
		var (browser, agent, work) = await RunningAsync();
		using var _ = browser;
		browser.PromptText = "later";
		await browser.SubmitAsync(ChatSubmitMode.Queue);
		browser.PromptText = "now";
		await browser.SubmitAsync(ChatSubmitMode.StopAndSend);
		await WaitForAsync(() => agent.Prompts.Count == 2 && browser.IsStreaming);
		Assert.Equal(1, agent.Stopped);
		agent.Finish();
		await WaitForAsync(() => agent.Prompts.Count == 3 && browser.IsStreaming);
		agent.Finish();
		await work;
		Assert.Equal(new[] { "first", "now", "later" }, agent.Prompts);
	}

	[Fact]
	public async Task After_stop_the_queue_waits_for_the_user()
	{
		var (browser, agent, work) = await RunningAsync();
		using var _ = browser;
		agent.Say("partly");
		await WaitForAsync(() => browser.StreamingText == "partly");
		browser.PromptText = "later";
		await browser.SubmitAsync(ChatSubmitMode.Queue);
		await browser.CancelCommand.ExecuteAsync(null, Cancel);
		await work;
		Assert.Equal(new[] { "first" }, agent.Prompts);
		Assert.Equal("Queued", browser.Pending.Single().StateText);

		var next = browser.SendPendingAsync(browser.Pending.Single());
		await WaitForAsync(() => agent.Prompts.Count == 2 && browser.IsStreaming);
		agent.Finish();
		await next;
		Assert.Equal("later", agent.Prompts[1]);
		Assert.False(browser.HasPending);
	}

	[Fact]
	public async Task A_message_the_agent_did_not_take_is_sent_after_the_reply()
	{
		var (browser, agent, work) = await RunningAsync();
		using var _ = browser;
		agent.Delivery = new TaskCompletionSource<bool>();
		browser.PromptText = "late";
		var steering = browser.SubmitAsync(ChatSubmitMode.Steer);
		agent.Finish();
		await work;
		agent.Delivery.SetResult(false);
		await WaitForAsync(() => agent.Prompts.Count == 2 && browser.IsStreaming);
		agent.Finish();
		await steering;
		Assert.Equal(new[] { "first", "late" }, agent.Prompts);
		Assert.False(browser.HasPending);
	}

	[Fact]
	public async Task A_prompt_that_failed_at_once_returns_to_the_box()
	{
		var (browser, agent, work) = await RunningAsync();
		using var _ = browser;
		agent.Fail("no credit");
		await work;
		Assert.Equal("first", browser.PromptText);
		Assert.Equal("no credit", browser.StatusText);
		Assert.DoesNotContain(browser.Messages, message => message.Text == "first");
	}

	[Fact]
	public async Task Messages_the_agent_does_not_take_keep_their_order()
	{
		var (browser, agent, work) = await RunningAsync();
		using var _ = browser;
		agent.Delivery = new TaskCompletionSource<bool>();
		agent.Delivery.SetResult(false);
		browser.PromptText = "a";
		await browser.SubmitAsync(ChatSubmitMode.Queue);
		foreach (string text in new[] { "b", "c" }) {
			browser.PromptText = text;
			await browser.SubmitAsync(ChatSubmitMode.Steer);
		}
		Assert.Equal(new[] { "a", "b", "c" }, browser.Pending.Select(row => row.Text));
		await browser.CancelCommand.ExecuteAsync(null, Cancel);
		await work;
	}

	[Fact]
	public async Task Permissions_asked_for_at_once_are_shown_one_after_the_other()
	{
		var (browser, agent, work) = await RunningAsync();
		using var _ = browser;
		var first = agent.Ask!(new ChatPermissionRequest("1", ChatPermissionKind.Command, "one"), Cancel);
		var second = agent.Ask(new ChatPermissionRequest("2", ChatPermissionKind.Command, "two"), Cancel);
		Assert.Equal("one", browser.PendingPermission!.Title);
		Assert.False(first.IsCompleted || second.IsCompleted);
		await browser.AllowPermissionAsync();
		await WaitForAsync(() => browser.PendingPermission?.Title == "two");
		await browser.DenyPermissionAsync();
		Assert.Equal((ChatPermissionDecision.Allow, ChatPermissionDecision.Deny), (await first, await second));

		// None is left to ask when the reply is stopped.
		first = agent.Ask(new ChatPermissionRequest("3", ChatPermissionKind.Command, "three"), Cancel);
		second = agent.Ask(new ChatPermissionRequest("4", ChatPermissionKind.Command, "four"), Cancel);
		await browser.CancelCommand.ExecuteAsync(null, Cancel);
		await work;
		Assert.Equal((ChatPermissionDecision.Deny, ChatPermissionDecision.Deny), (await first, await second));
		Assert.False(browser.HasPendingPermission);
	}

	[Fact]
	public async Task A_message_that_failed_while_the_user_typed_returns_to_the_queue()
	{
		var (browser, agent, work) = await RunningAsync();
		using var _ = browser;
		browser.PromptText = "typing";
		agent.Fail("no credit");
		await work;
		Assert.Equal("typing", browser.PromptText);
		Assert.Equal(("first", "Queued"), (browser.Pending.Single().Text, browser.Pending.Single().StateText));
	}

	[Fact]
	public async Task A_second_message_while_trust_is_asked_for_starts_no_second_reply()
	{
		var agent = new Agent();
		var registry = new ChatProviderRegistry();
		registry.Register(agent);
		var trusted = new TaskCompletionSource<bool>();
		bool asks = false;
		using var browser = new ChatSessionBrowserViewModel(registry, _ => { }, _ => Task.CompletedTask, canUseProviders: () => asks ? trusted.Task : Task.FromResult(true));
		await browser.RefreshAsync();
		asks = true;
		browser.PromptText = "first";
		var work = browser.SendPromptAsync();
		browser.PromptText = "second";
		await browser.SendPromptAsync();
		Assert.Equal("second", browser.Pending.Single().Text);
		trusted.SetResult(false);
		await work;
		Assert.Equal(("first", false), (browser.PromptText, browser.IsRunning));
		Assert.Empty(agent.Prompts);
		Assert.Equal("second", browser.Pending.Single().Text);
	}

	[Fact]
	public async Task Claude_message_read_after_stop_is_not_returned()
	{
		var provider = new ClaudeCodeSessionProvider(Script("""
			read -r first
			echo '{"type":"assistant","message":{"content":[{"type":"text","text":"one"}]}}'
			read -r second; read -r stop
			id=$(echo "$second" | sed 's/.*"uuid":"\([^"]*\)".*/\1/')
			echo '{"type":"user","isReplay":true,"uuid":"'$id'","message":{"content":"second"}}'
			"""), directory);
		using var stop = new CancellationTokenSource();
		Task<bool>? steering = null;
		var session = new ChatSessionReference("claude-code", "s1", directory);
		await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => {
			await foreach (var _ in provider.StreamPromptAsync(session, "first", null, stop.Token)) {
				steering ??= provider.SteerAsync(session, "second", Cancel);
				stop.Cancel();
			}
		});
		Assert.True(await steering!);
	}

	string Script(string body)
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake agent is a POSIX shell script.");
		string file = Path.Combine(directory, "agent");
		File.WriteAllText(file, "#!/bin/bash\nLOG='" + directory + "/log'\n" + body);
		File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		return file;
	}

	string Log => File.Exists(Path.Combine(directory, "log")) ? File.ReadAllText(Path.Combine(directory, "log")) : "";

	/// <summary>Streams a reply, steers it when the first text came, and returns the text and whether the message was taken.</summary>
	static async Task<(string Text, bool Taken)> SteerAsync<T>(T provider, ChatSessionReference session) where T : IChatStreamingSessionProvider, IChatSteeringProvider
	{
		Assert.False(await provider.SteerAsync(session, "too early", Cancel));
		string text = "";
		Task<bool>? steering = null;
		await foreach (var item in provider.StreamPromptAsync(session, "first", null, Cancel)) {
			text += item.Kind == ChatStreamEventKind.AssistantDelta ? item.Text : "";
			steering ??= provider.SteerAsync(session, "second", Cancel);
		}
		Assert.NotNull(steering);
		bool taken = await steering!;
		Assert.False(await provider.SteerAsync(session, "too late", Cancel));
		return (text, taken);
	}

	[Fact]
	public async Task Claude_answers_an_added_message_even_after_the_first_result()
	{
		var provider = new ClaudeCodeSessionProvider(Script("""
			read -r first; echo "$first" >> "$LOG"
			echo '{"type":"assistant","message":{"content":[{"type":"text","text":"one"}]}}'
			read -r second; echo "$second" >> "$LOG"
			echo '{"type":"result","is_error":false,"result":"one"}'
			id=$(echo "$second" | sed 's/.*"uuid":"\([^"]*\)".*/\1/')
			echo '{"type":"user","isReplay":true,"uuid":"'$id'","message":{"content":"second"}}'
			echo '{"type":"assistant","message":{"content":[{"type":"text","text":" two"}]}}'
			echo '{"type":"result","is_error":false,"result":"two"}'
			cat >> "$LOG"; echo "input closed" >> "$LOG"
			"""), directory);
		Assert.Equal(("one two", true), await SteerAsync(provider, new ChatSessionReference("claude-code", "s1", directory)));
		Assert.Contains("\"text\":\"first\"", Log);
		Assert.EndsWith("input closed\n", Log);
	}

	[Fact]
	public async Task Claude_is_asked_to_stop_before_it_is_ended()
	{
		var provider = new ClaudeCodeSessionProvider(Script("""
			read -r first
			echo '{"type":"assistant","message":{"content":[{"type":"text","text":"one"}]}}'
			read -r stop; echo "$stop" >> "$LOG"; cat > /dev/null; echo "saved" >> "$LOG"
			"""), directory);
		using var stop = new CancellationTokenSource();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => {
			await foreach (var _ in provider.StreamPromptAsync(new ChatSessionReference("claude-code", "s1", directory), "first", null, stop.Token))
				stop.Cancel();
		});
		Assert.Contains("\"subtype\":\"interrupt\"", Log);
		Assert.EndsWith("saved\n", Log);
	}

	[Fact]
	public async Task Codex_takes_a_message_into_the_running_turn()
	{
		var provider = new CodexSessionProvider(Script("""
			reply() { echo '{"jsonrpc":"2.0","id":'$(echo "$line" | sed 's/.*"id":\([0-9]*\).*/\1/')',"result":'"$1"'}'; }
			while read -r line; do
			  case "$line" in
			    *'"method":"initialize"'*|*'"method":"thread/resume"'*) reply '{}' ;;
			    *'"method":"turn/start"'*) reply '{"turn":{"id":"turn_1"}}'
			      echo '{"jsonrpc":"2.0","method":"item/agentMessage/delta","params":{"threadId":"t1","turnId":"turn_1","delta":"one"}}' ;;
			    *'"method":"turn/steer"'*) echo "$line" >> "$LOG"; reply '{"turnId":"turn_1"}'
			      echo '{"jsonrpc":"2.0","method":"item/agentMessage/delta","params":{"threadId":"t1","turnId":"turn_1","delta":" two"}}'
			      echo '{"jsonrpc":"2.0","method":"turn/completed","params":{"threadId":"t1","turn":{"id":"turn_1"}}}' ;;
			  esac
			done
			"""), TimeSpan.FromSeconds(10));
		Assert.Equal(("one two", true), await SteerAsync(provider, new ChatSessionReference("codex", "t1", directory)));
		Assert.Contains("\"expectedTurnId\":\"turn_1\"", Log);
		Assert.Contains("\"text\":\"second\"", Log);
	}

	[Fact]
	public async Task OpenCode_waits_for_a_message_the_run_did_not_see()
	{
		var provider = new OpenCodeSessionProvider(Script("""
			echo "$@" >> "$LOG"
			if [ "$1" = run ]; then echo '{"type":"text","part":{"id":"p","text":"one"}}'; echo '{"type":"step_finish","part":{"reason":"stop"}}'; sleep 0.5; fi
			"""));
		Assert.Equal(("one", true), await SteerAsync(provider, new ChatSessionReference("opencode", "ses_1", directory)));
		string[] calls = Log.Split('\n', StringSplitOptions.RemoveEmptyEntries);
		Assert.Equal(3, calls.Length);
		Assert.Equal("""api post /api/session/ses_1/prompt --data {"text":"second","delivery":"steer"}""", calls[1]);
		Assert.Equal("api post /api/experimental/session/ses_1/wait", calls[2]);
	}

	[Fact]
	public async Task OpenCode_server_is_interrupted_when_the_reply_is_stopped()
	{
		var provider = new OpenCodeSessionProvider(Script("""
			echo "$@" >> "$LOG"
			if [ "$1" = run ]; then echo '{"type":"text","part":{"id":"p","text":"one"}}'; sleep 20; fi
			"""));
		using var stop = new CancellationTokenSource();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => {
			await foreach (var _ in provider.StreamPromptAsync(new ChatSessionReference("opencode", "ses_1", directory), "first", null, stop.Token))
				stop.Cancel();
		});
		Assert.EndsWith("api post /api/session/ses_1/interrupt\n", Log);
	}

	/// <summary>The installed, signed-in CLI: two small requests. OD_CHAT_LIVE_STEER=claude-code or opencode.</summary>
	[Fact]
	public async Task Installed_agent_takes_a_message_while_it_works()
	{
		string? agent = Environment.GetEnvironmentVariable("OD_CHAT_LIVE_STEER");
		Assert.SkipWhen(string.IsNullOrEmpty(agent), "Set OD_CHAT_LIVE_STEER to run a signed-in agent CLI.");
		string id;
		IChatStreamingSessionProvider provider;
		if (agent == "opencode") {
			id = "ses_" + Guid.NewGuid().ToString("N");
			provider = new OpenCodeSessionProvider { Model = "opencode/deepseek-v4.1-flash-free" };
		} else {
			id = Guid.NewGuid().ToString("D");
			provider = new ClaudeCodeSessionProvider { Model = "haiku", Effort = "low" };
			await ChatProcessRunner.RunAsync("claude", new[] { "-p", "--model", "haiku", "--session-id", id, "Answer OK." }, directory, TimeSpan.FromMinutes(1), Cancel);
		}
		var session = new ChatSessionReference(agent!, id, directory);
		string text = "";
		Task<bool>? steering = null;
		await foreach (var item in provider.StreamPromptAsync(session, "Read the file notes.txt in this folder if there is one, then write the numbers 1 to 120, one per line.", null, Cancel)) {
			text += item.Text;
			steering ??= ((IChatSteeringProvider)provider).SteerAsync(session, "Also write the word PINEAPPLE at the very end.", Cancel);
		}
		Assert.True(await steering!);
		var transcript = await ((IChatSessionProvider)provider).LoadTranscriptAsync(session, Cancel);
		TestContext.Current.TestOutputHelper?.WriteLine(session.SessionId + " live: " + text[Math.Max(0, text.Length - 60)..]);
		Assert.Contains(transcript.Messages, message => message.Role == ChatMessageRole.Assistant && message.Text.Contains("PINEAPPLE", StringComparison.Ordinal));
	}

	/// <summary>An agent whose replies the test writes.</summary>
	sealed class Agent : IChatSessionProvider, IChatStreamingSessionProvider, IChatSteeringProvider
	{
		Channel<ChatStreamEvent> reply = Channel.CreateUnbounded<ChatStreamEvent>();
		public List<string> Prompts { get; } = new();
		public List<string> Steers { get; } = new();
		public int Stopped { get; private set; }
		public TaskCompletionSource<bool>? Delivery { get; set; }
		public Func<ChatPermissionRequest, CancellationToken, Task<ChatPermissionDecision>>? Ask { get; private set; }
		public void Say(string text) => reply.Writer.TryWrite(new ChatStreamEvent(ChatStreamEventKind.AssistantDelta, text));
		public void Finish() => reply.Writer.TryWrite(new ChatStreamEvent(ChatStreamEventKind.Completed));
		public void Fail(string message) => reply.Writer.TryComplete(new InvalidOperationException(message));

		/// <summary>Lists a second conversation besides the one the replies go to.</summary>
		public bool TwoSessions { get; init; }

		public string Id => "agent";
		public string DisplayName => "Agent";
		public string InstallHint => "";
		public ChatProviderCapabilities Capabilities => ChatProviderCapabilities.ListSessions | ChatProviderCapabilities.LoadTranscript | ChatProviderCapabilities.SendPrompt | ChatProviderCapabilities.StreamUpdates;
		static ChatSessionSummary Session => new(new ChatSessionReference("agent", "s1", "/work"), "Session", null, null);
		public Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
		public Task<IReadOnlyList<ChatSessionSummary>> ListSessionsAsync(ChatSessionQuery query, CancellationToken cancellationToken = default)
			=> Task.FromResult<IReadOnlyList<ChatSessionSummary>>(TwoSessions
				? new[] { Session, new ChatSessionSummary(new ChatSessionReference("agent", "s2", "/work"), "Other", null, null) }
				: new[] { Session });
		public Task<ChatTranscript> LoadTranscriptAsync(ChatSessionReference session, CancellationToken cancellationToken = default) => Task.FromResult(new ChatTranscript(Session, Array.Empty<ChatTranscriptMessage>()));
		public Task SendPromptAsync(ChatSessionReference session, string prompt, CancellationToken cancellationToken = default) => throw new NotSupportedException();

		public async IAsyncEnumerable<ChatStreamEvent> StreamPromptAsync(ChatSessionReference session, string prompt, Func<ChatPermissionRequest, CancellationToken, Task<ChatPermissionDecision>>? permissionHandler = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
		{
			reply = Channel.CreateUnbounded<ChatStreamEvent>();
			Ask = permissionHandler;
			Prompts.Add(prompt);
			try {
				await foreach (var item in reply.Reader.ReadAllAsync(cancellationToken)) {
					yield return item;
					if (item.Kind == ChatStreamEventKind.Completed)
						yield break;
				}
			} finally {
				if (cancellationToken.IsCancellationRequested)
					Stopped++;
			}
		}

		public Task<bool> SteerAsync(ChatSessionReference session, string prompt, CancellationToken cancellationToken = default)
		{
			Steers.Add(prompt);
			return Delivery?.Task ?? Task.FromResult(true);
		}

		public ChatSessionLaunchInfo CreateLaunchInfo(ChatSessionReference session) => new("agent", Array.Empty<string>(), "/work", "Agent", "agent");
		public ChatSessionLaunchInfo CreateNewSessionLaunchInfo(string workspaceDirectory) => new("agent", Array.Empty<string>(), workspaceDirectory, "Agent", "agent");
	}
}
