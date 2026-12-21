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

/// <summary>An agent that takes another message while it works on a reply.</summary>
public interface IChatSteeringProvider
{
	/// <summary>
	/// Hands a message to the running <see cref="IChatStreamingSessionProvider.StreamPromptAsync"/> of the session: the
	/// agent reads it after the tool it is running, and the same stream goes on until that is answered as well.
	/// </summary>
	/// <returns>True once the agent has the message; false when the reply ended before, so that it was not delivered.</returns>
	Task<bool> SteerAsync(ChatSessionReference session, string prompt, CancellationToken cancellationToken = default);
}

/// <summary>An agent whose conversations start in the Chat window rather than in a terminal.</summary>
public interface IChatSessionCreator
{
	/// <summary>Starts an empty conversation in the folder; the first prompt sent to it begins the work.</summary>
	Task<ChatSessionSummary> CreateSessionAsync(string workspaceDirectory, CancellationToken cancellationToken = default);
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
public sealed record ChatModelChoice(string Id, string? Description = null)
{
	/// <summary>The short name the Chat window shows.</summary>
	public string Name { get; init; } = Id;

	/// <summary>Whether the Chat window's short list has it; the others are behind its "All models..." entry.</summary>
	public bool IsCommon { get; init; } = true;

	/// <summary>The reasoning efforts the model takes, lowest first; empty when it has no such choice.</summary>
	public IReadOnlyList<string> Efforts { get; init; } = Array.Empty<string>();

	/// <summary>The effort used when none is picked, when the CLI says so.</summary>
	public string? DefaultEffort { get; init; }

	/// <summary>Whether the agent uses this model when none is picked, when the CLI says so.</summary>
	public bool IsDefault { get; init; }

	/// <summary>What the fast mode costs, for a model that has one; null for the others.</summary>
	public string? FastDescription { get; init; }
}

/// <summary>
/// An agent whose model the user can pick. The list is whatever the agent's CLI reports, in its order: the IDE does not
/// rank models or say which is cheaper, because the CLIs do not say so.
/// </summary>
public interface IChatModelProvider
{
	/// <summary>The model chats run with; null for the agent's own default.</summary>
	string? Model { get; set; }

	/// <summary>The reasoning effort chats run with, one of the model's <see cref="ChatModelChoice.Efforts"/>; null for the agent's own.</summary>
	string? Effort { get; set; }

	/// <summary>Whether chats use the model's fast mode (<see cref="ChatModelChoice.FastDescription"/>).</summary>
	bool Fast { get; set; }

	/// <summary>The models the agent's CLI offers; empty when it cannot list them.</summary>
	Task<IReadOnlyList<ChatModelChoice>> ListModelsAsync(CancellationToken cancellationToken = default);
}
