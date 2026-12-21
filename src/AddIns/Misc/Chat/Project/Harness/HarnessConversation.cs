using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenDevelop.Chat.Sessions;

namespace OpenDevelop.Chat.Harness;

/// <summary>
/// One conversation of the built-in agent: the Messages API history as the API returned it (thinking, compaction and
/// tool blocks kept verbatim, so the history is only ever appended to), and what the session list shows.
/// </summary>
public sealed class HarnessConversation
{
	public required string Id { get; init; }
	public required string WorkspaceDirectory { get; init; }
	public string Title { get; set; } = "New conversation";
	public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;
	public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

	/// <summary>The Messages API messages, each <c>{"role":...,"content":[blocks]}</c>.</summary>
	public List<JsonObject> Messages { get; } = new();

	public static HarnessConversation Create(string workspaceDirectory)
		=> new() { Id = Guid.NewGuid().ToString("N"), WorkspaceDirectory = Path.GetFullPath(workspaceDirectory) };

	/// <summary>Adds a user message, or joins the last one when that is a user message too (a reply that was stopped).</summary>
	public void AddUser(IEnumerable<JsonNode> blocks)
	{
		if (Messages.Count > 0 && (string?)Messages[^1]["role"] == "user") {
			var content = (JsonArray)Messages[^1]["content"]!;
			foreach (var block in blocks)
				content.Add(block);
		} else {
			Messages.Add(new JsonObject { ["role"] = "user", ["content"] = new JsonArray(blocks.ToArray()) });
		}
		UpdatedAt = DateTimeOffset.Now;
	}

	public void AddAssistant(JsonArray content)
	{
		Messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = content });
		UpdatedAt = DateTimeOffset.Now;
	}

	public static JsonObject TextBlock(string text) => new() { ["type"] = "text", ["text"] = text };

	public static JsonObject ToolResultBlock(string toolUseId, string output, bool isError)
	{
		var block = new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = toolUseId, ["content"] = output };
		if (isError)
			block["is_error"] = true;
		return block;
	}

	public ChatSessionSummary Summary(string providerId)
	{
		string? preview = Messages.LastOrDefault(message => (string?)message["role"] == "assistant") is { } last ? Text(last) : null;
		return new ChatSessionSummary(
			new ChatSessionReference(providerId, Id, WorkspaceDirectory),
			Title, CreatedAt, UpdatedAt,
			preview is { Length: > 200 } ? preview[..200] : preview);
	}

	/// <summary>The history as the Chat window shows it: tool calls joined with their results, compaction as a note.</summary>
	public ChatTranscript Transcript(string providerId)
	{
		var messages = new List<ChatTranscriptMessage>();
		var calls = new Dictionary<string, (int Message, int Call)>(StringComparer.Ordinal);
		foreach (var message in Messages) {
			string role = (string?)message["role"] ?? "";
			if (message["content"] is not JsonArray content)
				continue;
			if (role == "assistant") {
				var tools = new List<ChatToolCallSummary>();
				var text = new List<string>();
				foreach (var block in content.OfType<JsonObject>()) {
					switch ((string?)block["type"]) {
						case "text":
							text.Add((string?)block["text"] ?? "");
							break;
						case "tool_use":
							tools.Add(new ChatToolCallSummary((string?)block["id"] ?? "", (string?)block["name"] ?? "tool", "running",
								block["input"]?.ToJsonString()));
							break;
						case "compaction":
							messages.Add(new ChatTranscriptMessage(ChatMessageRole.System, "The earlier conversation was summarized to make room."));
							break;
					}
				}
				for (int i = 0; i < tools.Count; i++)
					calls[tools[i].Id] = (messages.Count, i);
				if (text.Count > 0 || tools.Count > 0)
					messages.Add(new ChatTranscriptMessage(ChatMessageRole.Assistant, string.Join("\n\n", text), null, tools));
			} else if (role == "user") {
				var text = new List<string>();
				foreach (var block in content.OfType<JsonObject>()) {
					string? type = (string?)block["type"];
					if (type == "text") {
						text.Add((string?)block["text"] ?? "");
					} else if (type == "tool_result" && calls.TryGetValue((string?)block["tool_use_id"] ?? "", out var at)
					           && messages[at.Message].ToolCalls is { } owner) {
						var list = owner.ToList();
						list[at.Call] = list[at.Call] with {
							Status = block["is_error"] is JsonValue error && error.GetValue<bool>() ? "failed" : "completed",
							Output = ResultText(block["content"]),
						};
						messages[at.Message] = messages[at.Message] with { ToolCalls = list };
					}
				}
				if (text.Count > 0)
					messages.Add(new ChatTranscriptMessage(ChatMessageRole.User, string.Join("\n\n", text)));
			}
		}
		return new ChatTranscript(Summary(providerId), messages);
	}

	static string? ResultText(JsonNode? content) => content switch {
		JsonValue value => (string?)value,
		JsonArray blocks => string.Join("\n", blocks.OfType<JsonObject>().Select(block => (string?)block["text"]).Where(text => text != null)),
		_ => null,
	};

	static string Text(JsonObject message)
		=> message["content"] is JsonArray content
			? string.Join("\n", content.OfType<JsonObject>().Where(block => (string?)block["type"] == "text").Select(block => (string?)block["text"]))
			: "";

	public JsonObject ToJson() => new() {
		["id"] = Id,
		["workspace"] = WorkspaceDirectory,
		["title"] = Title,
		["created"] = CreatedAt,
		["updated"] = UpdatedAt,
		["messages"] = new JsonArray(Messages.Select(message => message.DeepClone()).ToArray()),
	};

	public static HarnessConversation FromJson(JsonObject json)
	{
		var conversation = new HarnessConversation {
			Id = (string)json["id"]!,
			WorkspaceDirectory = (string)json["workspace"]!,
			Title = (string?)json["title"] ?? "Conversation",
			CreatedAt = json["created"]?.GetValue<DateTimeOffset>() ?? DateTimeOffset.Now,
		};
		conversation.UpdatedAt = json["updated"]?.GetValue<DateTimeOffset>() ?? conversation.CreatedAt;
		if (json["messages"] is JsonArray messages)
			conversation.Messages.AddRange(messages.OfType<JsonObject>().Select(message => (JsonObject)message.DeepClone()));
		return conversation;
	}
}

/// <summary>The built-in agent's conversations, one JSON file each in a folder of the user's.</summary>
public sealed class HarnessConversationStore
{
	readonly string folder;
	readonly object gate = new();

	public HarnessConversationStore(string folder) => this.folder = folder;

	public static string DefaultFolder => Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
		"OpenDevelop", "Chat", "Agent");

	string FileOf(string id)
	{
		if (id.Length == 0 || id.Any(c => !char.IsAsciiLetterOrDigit(c)))
			throw new ArgumentException("Not a conversation id: " + id, nameof(id));
		return Path.Combine(folder, id + ".json");
	}

	public void Save(HarnessConversation conversation)
	{
		lock (gate) {
			Directory.CreateDirectory(folder);
			string file = FileOf(conversation.Id);
			string temporary = file + ".tmp";
			File.WriteAllText(temporary, conversation.ToJson().ToJsonString());
			File.Move(temporary, file, overwrite: true);
		}
	}

	public HarnessConversation? Load(string id)
	{
		lock (gate) {
			string file = FileOf(id);
			return File.Exists(file) ? HarnessConversation.FromJson(JsonNode.Parse(File.ReadAllText(file))!.AsObject()) : null;
		}
	}

	public IReadOnlyList<HarnessConversation> List()
	{
		lock (gate) {
			if (!Directory.Exists(folder))
				return Array.Empty<HarnessConversation>();
			var found = new List<HarnessConversation>();
			foreach (string file in Directory.EnumerateFiles(folder, "*.json")) {
				try {
					found.Add(HarnessConversation.FromJson(JsonNode.Parse(File.ReadAllText(file))!.AsObject()));
				} catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException or NullReferenceException) {
					Console.Error.WriteLine("Chat agent: skipped " + file + ": " + ex.Message);
				}
			}
			return found.OrderByDescending(conversation => conversation.UpdatedAt).ToList();
		}
	}
}
