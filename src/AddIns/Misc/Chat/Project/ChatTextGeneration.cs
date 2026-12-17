using System.Text.Json;

namespace OpenDevelop.Chat;

/// <summary>What an agent is asked once: how to answer, and what.</summary>
public sealed record TextGenerationRequest(string Instructions, string Prompt);

/// <summary>The answer, and what it used; null when the agent did not say.</summary>
public sealed record TextGenerationResult(string Text, long? InputTokens, long? OutputTokens);

/// <summary>Who answers; the model is empty for the agent's own default.</summary>
public sealed record TextGenerationAgent(string Name, string Model);

/// <summary>
/// The service <c>OpenDevelop.Chat.TextGeneration</c> for other extensions: one answer from the user's coding agent, without
/// a conversation, a project or tools (Codex can still read files). Clients have a copy of the interface and its records.
/// </summary>
public interface ITextGenerationService
{
	/// <summary>The agent and model that would answer now.</summary>
	Task<TextGenerationAgent> GetAgentAsync(CancellationToken cancellationToken);

	/// <summary>The answer; an agent that cannot give one (not installed, no quota) is an exception with its own message.</summary>
	Task<TextGenerationResult> GenerateAsync(TextGenerationRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// An agent that can answer a single request. Its own system prompt, the user's and the project's instruction files and the
/// tool descriptions are many times the size of a small request, so a provider leaves out what its CLI lets it leave out.
/// </summary>
public interface IChatTextProvider
{
	/// <summary>The model for such requests when the user picked none; null for the agent's own default.</summary>
	string? DefaultTextModel { get; }

	Task<TextGenerationResult> GenerateTextAsync(TextGenerationRequest request, string? model, CancellationToken cancellationToken);
}

static class OneShot
{
	/// <summary>How long one answer may take.</summary>
	internal static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);

	/// <summary>An empty folder to run the agent in, so that it finds no instruction files of a project.</summary>
	internal static string WorkingDirectory()
		=> Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), FolderName)).FullName;

	const string FolderName = "OpenDevelop.Chat.OneShot";

	/// <summary>Whether a session ran there: by its name, as an agent may have resolved the links in the path.</summary>
	internal static bool IsWorkingDirectory(string directory)
		=> Path.GetFileName(Path.TrimEndingDirectorySeparator(directory)) == FolderName;

	internal static long? Number(JsonElement element, string name)
		=> element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) ? number : null;

	/// <summary>The sum of the numbers there are, or null without any.</summary>
	internal static long? Sum(params long?[] numbers) => numbers.Any(n => n != null) ? numbers.Sum(n => n ?? 0) : null;
}
