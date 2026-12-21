using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Anthropic;
using Anthropic.Core;
using Anthropic.Helpers;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;

namespace OpenDevelop.Chat.Harness;

/// <summary>One request of the agent loop: everything the model sees.</summary>
public sealed record HarnessRequest(
	string Model,
	string? Effort,
	string System,
	IReadOnlyList<HarnessToolDefinition> Tools,
	IReadOnlyList<JsonObject> Messages);

/// <summary>The model's answer to one request: its content blocks as the API returned them, and why it stopped.</summary>
public sealed record HarnessTurn(JsonArray Content, string StopReason, string? RefusalExplanation = null);

/// <summary>A piece of the answer while it streams.</summary>
public enum HarnessDeltaKind
{
	Text,
	Thinking,
}

/// <summary>The model the agent loop talks to; the tests put a scripted one in its place.</summary>
public interface IHarnessModel
{
	Task<HarnessTurn> StreamTurnAsync(HarnessRequest request, Action<HarnessDeltaKind, string> onDelta, CancellationToken cancellationToken);
}

/// <summary>
/// The Claude API through the official SDK, on the beta endpoint for server-side refusal fallbacks and compaction.
/// The client finds its credentials itself: ANTHROPIC_API_KEY, ANTHROPIC_AUTH_TOKEN or the profile <c>ant auth login</c> saved.
/// </summary>
public sealed class AnthropicHarnessModel : IHarnessModel
{
	/// <summary>Refusal fallbacks route a declined request to the recommended model; compaction summarizes a long history.</summary>
	static readonly string[] Betas = { "server-side-fallback-2026-07-01", "compact-2026-01-12" };

	readonly Lazy<AnthropicClient> client;

	/// <param name="createClient">Makes the client; by default one that finds its own credentials.</param>
	public AnthropicHarnessModel(Func<AnthropicClient>? createClient = null)
		=> client = new(createClient ?? (() => new AnthropicClient()));

	public async Task<HarnessTurn> StreamTurnAsync(HarnessRequest request, Action<HarnessDeltaKind, string> onDelta, CancellationToken cancellationToken)
	{
		var empty = new Dictionary<string, JsonElement>();
		var parameters = MessageCreateParams.FromRawUnchecked(rawHeaderData: empty, rawQueryData: empty, rawBodyData: Body(request)) with {
			Betas = Betas.Select(beta => (ApiEnum<string, AnthropicBeta>)beta).ToList(),
		};
		var aggregator = new BetaMessageContentAggregator();
		await foreach (var streamEvent in client.Value.Beta.Messages.CreateStreaming(parameters, cancellationToken).CollectAsync(aggregator).ConfigureAwait(false)) {
			if (!streamEvent.TryPickContentBlockDelta(out var delta))
				continue;
			if (delta.Delta.TryPickText(out var text))
				onDelta(HarnessDeltaKind.Text, text.Text);
			else if (delta.Delta.TryPickThinking(out var thinking))
				onDelta(HarnessDeltaKind.Thinking, thinking.Thinking);
		}
		var message = aggregator.Message();
		var content = new JsonArray(message.Content.Select(block => JsonNode.Parse(block.Json.GetRawText())).ToArray());
		return new HarnessTurn(content, message.StopReason?.Raw() ?? "end_turn", message.StopDetails?.Explanation);
	}

	/// <summary>The request body as the Messages API documents it.</summary>
	internal static Dictionary<string, JsonElement> Body(HarnessRequest request)
	{
		var outputConfig = new JsonObject();
		if (!string.IsNullOrEmpty(request.Effort))
			outputConfig["effort"] = request.Effort;
		var body = new JsonObject {
			["model"] = request.Model,
			["max_tokens"] = 64000,
			// The reasoning summary streams into the Chat window's "thinking" area.
			["thinking"] = new JsonObject { ["type"] = "adaptive", ["display"] = "summarized" },
			["system"] = request.System,
			// One breakpoint on the growing history: each request reads the previous one's prefix from the cache.
			["cache_control"] = new JsonObject { ["type"] = "ephemeral" },
			["fallbacks"] = "default",
			["context_management"] = new JsonObject { ["edits"] = new JsonArray(new JsonObject { ["type"] = "compact_20260112" }) },
			["tools"] = new JsonArray(request.Tools.Select(tool => (JsonNode)new JsonObject {
				["name"] = tool.Name,
				["description"] = tool.Description,
				["input_schema"] = JsonNode.Parse(tool.InputSchema),
				// Large inputs (a file's text) stream as they are written; HarnessTools.Validate checks them before they run.
				["eager_input_streaming"] = true,
			}).ToArray()),
			["messages"] = new JsonArray(request.Messages.Select(message => message.DeepClone()).ToArray()),
		};
		if (outputConfig.Count > 0)
			body["output_config"] = outputConfig;
		using var document = JsonDocument.Parse(body.ToJsonString());
		return document.RootElement.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.Clone());
	}
}
