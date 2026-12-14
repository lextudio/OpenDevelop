using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Chat.Sessions;

/// <summary>
/// The document text and the caret an inline completion is asked for, and the model the agent should use (its own id
/// for it; null for the agent's default).
/// </summary>
public sealed record ChatInlineCompletionRequest(string FilePath, string Text, int Position, string? Model = null);

/// <summary>
/// A chat provider that can also complete code in the editor. The Chat add-in's one inline completion source hands each
/// request to the provider the user picked in the Chat window, so the agent that chats is the agent that completes.
/// </summary>
public interface IChatInlineCompletionProvider
{
	/// <summary>The text to insert at the caret, possibly several lines; null for none.</summary>
	Task<string?> GetInlineCompletionAsync(ChatInlineCompletionRequest request, CancellationToken cancellationToken);
}
