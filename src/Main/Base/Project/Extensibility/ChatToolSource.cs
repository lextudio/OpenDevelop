using System;
using System.Collections.Generic;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	// The Chat add-in's contract for the coding agents' tools, service OpenDevelop.Chat.Tools 1.0 (its README, "Tools of other
	// add-ins"). Chat runs in the add-in host and has a copy; this one is for the add-ins that run in the IDE's process.

	/// <summary>A tool a coding agent may call. It only reads: Chat lets the agents call it without asking the user.</summary>
	/// <param name="InputSchema">A JSON Schema object.</param>
	public sealed record ChatTool(string Name, string Description, string InputSchema);

	public sealed record ChatToolResult(string Text, bool IsError = false);

	/// <summary>What a part of the IDE tells the coding agents in the Chat window.</summary>
	public interface IChatToolSource
	{
		/// <summary>A few sentences on what is shown now, read for every message; null for nothing.</summary>
		Task<string> GetInstructionsAsync(CancellationToken cancellationToken);
		Task<IReadOnlyList<ChatTool>> GetToolsAsync(CancellationToken cancellationToken);
		/// <param name="arguments">A JSON object.</param>
		Task<ChatToolResult> CallToolAsync(string name, string arguments, CancellationToken cancellationToken);
	}

	/// <summary>The service's identity, and what its implementations in the IDE share.</summary>
	public static class ChatToolService
	{
		public const string Name = "OpenDevelop.Chat.Tools";
		public static Version Version { get; } = new Version(1, 0);

		/// <summary>The schema of a tool without arguments.</summary>
		public const string NoArguments = """{"type":"object","properties":{}}""";

		static readonly JsonSerializerOptions options = new() {
			PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
			Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // read by a model, not by a browser
			DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
		};

		public static ChatToolResult Json(object value) => new(JsonSerializer.Serialize(value, options));

		public static ChatToolResult Error(string message) => new(message, true);

		public static ChatToolResult Unknown(string name) => Error("There is no tool " + name + ".");

		/// <summary>A whole-number argument, or null when it is absent.</summary>
		public static int? Number(JsonElement arguments, string name)
			=> arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : null;

		/// <summary>A text argument, or null when it is absent or empty.</summary>
		public static string Text(JsonElement arguments, string name)
			=> arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;
	}
}
