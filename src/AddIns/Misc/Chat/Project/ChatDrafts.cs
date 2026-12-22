using OpenDevelop.Chat.Sessions;

namespace OpenDevelop.Chat.Providers;

/// <summary>
/// The conversations started in the window whose CLI saves nothing before the first message: the window lists them until the CLI
/// does, under the id the CLI has for it.
/// </summary>
sealed class ChatDrafts
{
	readonly object gate = new();
	readonly Dictionary<string, ChatSessionSummary> drafts = new(StringComparer.Ordinal);

	public ChatSessionSummary Add(string providerId, string sessionId, string workspaceDirectory)
	{
		if (string.IsNullOrWhiteSpace(workspaceDirectory))
			throw new ArgumentException("A workspace directory is required.", nameof(workspaceDirectory));
		var now = DateTimeOffset.Now;
		var summary = new ChatSessionSummary(new ChatSessionReference(providerId, sessionId, Path.GetFullPath(workspaceDirectory)), "New conversation", now, now);
		lock (gate)
			drafts[sessionId] = summary;
		return summary;
	}

	/// <summary>The empty transcript of a conversation without a message yet; null when it is no draft.</summary>
	public ChatTranscript? Transcript(string sessionId)
	{
		lock (gate)
			return drafts.TryGetValue(sessionId, out var summary) ? new ChatTranscript(summary, Array.Empty<ChatTranscriptMessage>()) : null;
	}

	public bool Contains(string sessionId)
	{
		lock (gate)
			return drafts.ContainsKey(sessionId);
	}

	/// <summary>A draft in this folder; null for none.</summary>
	public ChatSessionSummary? Find(string workspaceDirectory)
	{
		string workspace = Path.GetFullPath(workspaceDirectory);
		lock (gate)
			return drafts.Values.FirstOrDefault(draft => draft.Reference.WorkspaceDirectory == workspace);
	}

	/// <summary>The conversation has its first message.</summary>
	public void Started(string sessionId)
	{
		lock (gate)
			drafts.Remove(sessionId);
	}

	/// <summary>The CLI's list with the drafts first; one that the CLI lists is a draft no more.</summary>
	public IReadOnlyList<ChatSessionSummary> With(IReadOnlyList<ChatSessionSummary> listed, ChatSessionQuery query)
	{
		lock (gate) {
			foreach (var item in listed)
				drafts.Remove(item.Reference.SessionId);
			if (drafts.Count == 0)
				return listed;
			string workspace = Path.GetFullPath(query.WorkspaceDirectory);
			return drafts.Values
				.Where(draft => query.AllProjects || string.Equals(draft.Reference.WorkspaceDirectory, workspace, StringComparison.Ordinal))
				.OrderByDescending(draft => draft.UpdatedAt)
				.Concat(listed).ToArray();
		}
	}
}
