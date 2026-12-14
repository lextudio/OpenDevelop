using System;
using System.Collections.Generic;

namespace OpenDevelop.Chat.Sessions;

[Flags]
public enum ChatProviderCapabilities
{
	None = 0,
	ListSessions = 1 << 0,
	LoadTranscript = 1 << 1,
	ResumeInTerminal = 1 << 2,
	SendPrompt = 1 << 3,
	StreamUpdates = 1 << 4,
	Cancel = 1 << 5,
	AllProjects = 1 << 6,
	NewSession = 1 << 7,
}

public sealed record ChatSessionQuery(string WorkspaceDirectory, bool AllProjects = false);

public sealed record ChatSessionReference(
	string ProviderId,
	string SessionId,
	string WorkspaceDirectory,
	string? ProjectId = null);

public sealed record ChatSessionLaunchInfo(
	string Executable,
	IReadOnlyList<string> Arguments,
	string WorkingDirectory,
	string Title,
	string SessionKey);

public sealed record ChatSessionSummary(
	ChatSessionReference Reference,
	string Title,
	DateTimeOffset? CreatedAt = null,
	DateTimeOffset? UpdatedAt = null,
	string? Preview = null);

public enum ChatMessageRole
{
	User,
	Assistant,
	System,
	Tool,
}

public sealed record ChatToolCallSummary(
	string Id,
	string Name,
	string Status,
	string? Input = null,
	string? Output = null);

public sealed record ChatTranscriptMessage(
	ChatMessageRole Role,
	string Text,
	DateTimeOffset? Timestamp = null,
	IReadOnlyList<ChatToolCallSummary>? ToolCalls = null);

public sealed record ChatTranscript(ChatSessionSummary Session, IReadOnlyList<ChatTranscriptMessage> Messages);

public enum ChatStreamEventKind
{
	AssistantDelta,
	ReasoningDelta,
	ToolCall,
	Completed,
}

public sealed record ChatStreamEvent(
	ChatStreamEventKind Kind,
	string? Text = null,
	ChatToolCallSummary? ToolCall = null);

public enum ChatPermissionKind
{
	Command,
	FileChange,
}

/// <summary>A permission the provider CLI is waiting for before it can continue the turn.</summary>
public sealed record ChatPermissionRequest(
	string RequestId,
	ChatPermissionKind Kind,
	string Title,
	string? Detail = null,
	string? Reason = null);

public enum ChatPermissionDecision
{
	Allow,
	Deny,
}

public interface IChatStreamingSessionProvider
{
	IAsyncEnumerable<ChatStreamEvent> StreamPromptAsync(
		ChatSessionReference session,
		string prompt,
		Func<ChatPermissionRequest, CancellationToken, Task<ChatPermissionDecision>>? permissionHandler = null,
		CancellationToken cancellationToken = default);
}

public interface IChatSessionProvider
{
	string Id { get; }
	string DisplayName { get; }
	string InstallHint { get; }
	ChatProviderCapabilities Capabilities { get; }

	Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default);
	Task<IReadOnlyList<ChatSessionSummary>> ListSessionsAsync(ChatSessionQuery query, CancellationToken cancellationToken = default);
	Task<ChatTranscript> LoadTranscriptAsync(ChatSessionReference session, CancellationToken cancellationToken = default);
	Task SendPromptAsync(ChatSessionReference session, string prompt, CancellationToken cancellationToken = default);
	ChatSessionLaunchInfo CreateLaunchInfo(ChatSessionReference session);
	ChatSessionLaunchInfo CreateNewSessionLaunchInfo(string workspaceDirectory);
}

public sealed class ChatProviderUnavailableException : Exception
{
	public ChatProviderUnavailableException(string message, Exception? innerException = null)
		: base(message, innerException)
	{
	}
}

/// <summary>A model an agent offers, as its CLI names it, with the agent's own description when it gives one.</summary>
public sealed record ChatModelChoice(string Id, string? Description = null);

/// <summary>
/// An agent whose model the user can pick. The list is whatever the agent's CLI reports, in its order: the IDE does not
/// rank models or say which is cheaper, because the CLIs do not say so.
/// </summary>
public interface IChatModelProvider
{
	/// <summary>The model chats run with; null for the agent's own default.</summary>
	string? Model { get; set; }

	/// <summary>The models the agent's CLI offers; empty when it cannot list them.</summary>
	Task<IReadOnlyList<ChatModelChoice>> ListModelsAsync(CancellationToken cancellationToken = default);
}
