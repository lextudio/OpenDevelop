using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using OpenDevelop.Chat.Sessions;

namespace OpenDevelop.Chat.Harness;

/// <summary>
/// The built-in agent's loop: send the history, stream the answer, run the tools it asks for (after the user allows the
/// ones that change something), append their results and go on until the model ends its turn. Every step is saved, so
/// a stopped or failed reply leaves a history the next prompt can continue.
/// </summary>
public sealed class HarnessAgent
{
	sealed class Run
	{
		public readonly Queue<string> Steering = new();
		public bool Closed;
	}

	readonly IHarnessModel model;
	readonly HarnessConversationStore store;
	readonly Dictionary<string, Run> running = new(StringComparer.Ordinal);

	public HarnessAgent(IHarnessModel model, HarnessConversationStore store)
	{
		this.model = model;
		this.store = store;
	}

	/// <summary>A safety stop for a loop that never ends its turn, far above what a task needs.</summary>
	public int MaxRequests { get; init; } = 500;

	internal static string SystemPrompt(string workspaceDirectory) =>
		"You are the coding agent built into OpenDevelop, an IDE for .NET and other languages. You work in the user's " +
		"workspace folder " + workspaceDirectory + " on " + RuntimeInformation.OSDescription + ". Use the tools to read, " +
		"search and change files there and to run commands; paths are relative to the workspace folder. Reading and " +
		"searching run at once; writing a file and running a command wait until the user allows them, and the user may " +
		"decline: then take another way or ask. Look at the code before you change it, keep changes small and in the " +
		"project's style, and check them (build, tests) when the project lets you. Answer in the user's language, " +
		"briefly, and say what you changed and what you could not check.";

	/// <summary>Hands a message to the running reply of the conversation; false when no reply runs.</summary>
	public bool Steer(string conversationId, string text)
	{
		lock (running) {
			if (!running.TryGetValue(conversationId, out var run) || run.Closed)
				return false;
			run.Steering.Enqueue(text);
			return true;
		}
	}

	public bool IsRunning(string conversationId)
	{
		lock (running)
			return running.ContainsKey(conversationId);
	}

	public async IAsyncEnumerable<ChatStreamEvent> RunAsync(
		HarnessConversation conversation,
		string prompt,
		string modelId,
		string? effort,
		Func<ChatPermissionRequest, CancellationToken, Task<ChatPermissionDecision>>? permissionHandler,
		[EnumeratorCancellation] CancellationToken cancellationToken)
	{
		var run = new Run();
		lock (running) {
			if (!running.TryAdd(conversation.Id, run))
				throw new InvalidOperationException("The conversation is already answering a message.");
		}
		var events = Channel.CreateUnbounded<ChatStreamEvent>(new UnboundedChannelOptions { SingleReader = true });
		var work = Task.Run(async () => {
			try {
				await LoopAsync(conversation, prompt, modelId, effort, permissionHandler, run, events.Writer, cancellationToken).ConfigureAwait(false);
				events.Writer.TryComplete();
			} catch (Exception ex) {
				events.Writer.TryComplete(ex);
			} finally {
				lock (running) {
					run.Closed = true;
					running.Remove(conversation.Id);
				}
			}
		}, CancellationToken.None);
		await foreach (var item in events.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
			yield return item;
		await work.ConfigureAwait(false);
	}

	async Task LoopAsync(
		HarnessConversation conversation,
		string prompt,
		string modelId,
		string? effort,
		Func<ChatPermissionRequest, CancellationToken, Task<ChatPermissionDecision>>? permissionHandler,
		Run run,
		ChannelWriter<ChatStreamEvent> events,
		CancellationToken cancellationToken)
	{
		try {
			if (conversation.Messages.Count == 0)
				conversation.Title = Title(prompt);
			conversation.AddUser(new[] { HarnessConversation.TextBlock(prompt) });
			store.Save(conversation);

			var tools = new HarnessTools(conversation.WorkspaceDirectory);
			string system = SystemPrompt(tools.WorkspaceDirectory);
			for (int request = 0; request < MaxRequests; request++) {
				var turn = await model.StreamTurnAsync(
					new HarnessRequest(modelId, effort, system, HarnessTools.Definitions, conversation.Messages),
					(kind, text) => events.TryWrite(new ChatStreamEvent(
						kind == HarnessDeltaKind.Text ? ChatStreamEventKind.AssistantDelta : ChatStreamEventKind.ReasoningDelta, text)),
					cancellationToken).ConfigureAwait(false);
				conversation.AddAssistant(turn.Content);
				store.Save(conversation);

				var uses = turn.Content.OfType<JsonObject>().Where(block => (string?)block["type"] == "tool_use").ToList();
				if (turn.StopReason == "refusal") {
					events.TryWrite(new ChatStreamEvent(ChatStreamEventKind.AssistantDelta,
						"\n\nThe model declined this request." + (turn.RefusalExplanation is { Length: > 0 } why ? " " + why : "")));
					// Nothing of a declined turn runs; a message sent meanwhile still goes to the model below.
					uses.Clear();
				}
				if (turn.StopReason == "pause_turn")
					continue;

				var results = new List<JsonNode>();
				foreach (var use in uses) {
					// Answer every call, also after a stop, so that the history stays valid for the next prompt.
					if (cancellationToken.IsCancellationRequested) {
						results.Add(HarnessConversation.ToolResultBlock((string)use["id"]!, "Stopped by the user.", true));
						continue;
					}
					results.Add(await CallAsync(tools, use, turn.StopReason == "max_tokens", permissionHandler, events, cancellationToken).ConfigureAwait(false));
				}

				List<string> steering;
				lock (running) {
					steering = run.Steering.ToList();
					run.Steering.Clear();
					// Nothing more to do: close the run under the lock, so that a later message is not taken and lost.
					if (results.Count == 0 && steering.Count == 0)
						run.Closed = true;
				}
				if (results.Count == 0 && steering.Count == 0)
					break;
				conversation.AddUser(results.Concat(steering.Select(text => (JsonNode)HarnessConversation.TextBlock(text))));
				store.Save(conversation);
				cancellationToken.ThrowIfCancellationRequested();
			}
			events.TryWrite(new ChatStreamEvent(ChatStreamEventKind.Completed));
		} finally {
			Close(conversation, run);
		}
	}

	/// <summary>
	/// Ends the run under the lock, so that <see cref="Steer"/> takes nothing more. A message it took that never reached
	/// the model (the reply was stopped, failed or hit <see cref="MaxRequests"/>) stays in the history, where the next
	/// prompt joins it.
	/// </summary>
	void Close(HarnessConversation conversation, Run run)
	{
		List<string> left;
		lock (running) {
			run.Closed = true;
			left = run.Steering.ToList();
			run.Steering.Clear();
		}
		if (left.Count == 0)
			return;
		// After an unanswered tool call a text alone would break the history; every call is answered before a stop, so
		// this only guards against an error in between.
		if (conversation.Messages.Count > 0 && (string?)conversation.Messages[^1]["role"] == "assistant"
		    && ((JsonArray)conversation.Messages[^1]["content"]!).OfType<JsonObject>().Any(block => (string?)block["type"] == "tool_use"))
			return;
		conversation.AddUser(left.Select(text => (JsonNode)HarnessConversation.TextBlock(text)));
		store.Save(conversation);
	}

	async Task<JsonNode> CallAsync(
		HarnessTools tools,
		JsonObject use,
		bool truncated,
		Func<ChatPermissionRequest, CancellationToken, Task<ChatPermissionDecision>>? permissionHandler,
		ChannelWriter<ChatStreamEvent> events,
		CancellationToken cancellationToken)
	{
		string id = (string?)use["id"] ?? "";
		string name = (string?)use["name"] ?? "";
		string inputText = use["input"]?.ToJsonString() ?? "{}";
		var call = new ChatToolCallSummary(id, name, "running", inputText);
		events.TryWrite(new ChatStreamEvent(ChatStreamEventKind.ToolCall, ToolCall: call));

		HarnessToolResult result;
		try {
			if (truncated)
				throw new HarnessToolInputException("The input was cut off at the output limit; send it again, in smaller pieces.");
			var definition = HarnessTools.Find(name) ?? throw new HarnessToolInputException("There is no tool named " + name + ".");
			using var input = JsonDocument.Parse(inputText);
			HarnessTools.Validate(definition, input.RootElement);
			var approval = tools.Approval(name, input.RootElement);
			if (approval != null && !await AllowAsync(id, approval, permissionHandler, cancellationToken).ConfigureAwait(false))
				result = new HarnessToolResult("The user declined this " + (approval.Kind == ChatPermissionKind.Command ? "command." : "change."), true);
			else
				result = await tools.RunAsync(name, input.RootElement, cancellationToken).ConfigureAwait(false);
		} catch (JsonException) {
			result = new HarnessToolResult("INVALID_JSON: the input is not valid JSON; send the call again.", true);
		} catch (HarnessToolInputException ex) {
			result = new HarnessToolResult(ex.Message, true);
		} catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
			result = new HarnessToolResult("Stopped by the user.", true);
		}
		events.TryWrite(new ChatStreamEvent(ChatStreamEventKind.ToolCall,
			ToolCall: call with { Status = result.IsError ? "failed" : "completed", Output = result.Output }));
		return HarnessConversation.ToolResultBlock(id, result.Output, result.IsError);
	}

	static async Task<bool> AllowAsync(
		string id,
		HarnessApproval approval,
		Func<ChatPermissionRequest, CancellationToken, Task<ChatPermissionDecision>>? permissionHandler,
		CancellationToken cancellationToken)
	{
		// Without a window to ask in, nothing that changes the workspace runs.
		if (permissionHandler == null)
			return false;
		var decision = await permissionHandler(new ChatPermissionRequest(id, approval.Kind, approval.Title, approval.Detail), cancellationToken).ConfigureAwait(false);
		return decision == ChatPermissionDecision.Allow;
	}

	static string Title(string prompt)
	{
		string line = prompt.Trim().Split('\n')[0].Trim();
		return line.Length <= 60 ? line : line[..60] + "...";
	}
}
