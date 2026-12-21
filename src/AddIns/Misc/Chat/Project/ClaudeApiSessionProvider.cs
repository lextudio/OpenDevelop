using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Chat.Harness;
using OpenDevelop.Chat.Sessions;

namespace OpenDevelop.Chat.Providers;

/// <summary>
/// The agent built into the Chat add-in: it calls the Claude API itself (no coding-agent CLI) and works in the workspace
/// with the tools of <see cref="HarnessTools"/>. Conversations are kept by the add-in (<see cref="HarnessConversationStore"/>).
/// </summary>
public sealed class ClaudeApiSessionProvider : IChatSessionProvider, IChatStreamingSessionProvider, IChatSteeringProvider, IChatModelProvider, IChatSessionCreator
{
	public const string ProviderId = "claude-api";
	const string DefaultModel = "claude-opus-5-5";

	static readonly string[] AllEfforts = { "low", "medium", "high", "xhigh", "max" };

	static readonly IReadOnlyList<ChatModelChoice> Models = new[] {
		new ChatModelChoice("claude-opus-5-5", "The most capable model for coding and agent work") {
			Name = "Opus 5.5", Efforts = AllEfforts, DefaultEffort = "high", IsDefault = true,
		},
		new ChatModelChoice("claude-sonnet-5-5", "Fast and capable for everyday coding") {
			Name = "Sonnet 5.5", Efforts = AllEfforts, DefaultEffort = "medium",
		},
		new ChatModelChoice("claude-haiku-5-5", "The fastest and cheapest") {
			Name = "Haiku 5.5", Efforts = AllEfforts, DefaultEffort = "low",
		},
		new ChatModelChoice("claude-fable-5-2", "Anthropic's most capable model, at a higher price") {
			Name = "Fable 5.2", Efforts = AllEfforts, DefaultEffort = "high", IsCommon = false,
		},
	};

	readonly HarnessConversationStore store;
	readonly HarnessAgent agent;
	string? model;

	public ClaudeApiSessionProvider()
		: this(new AnthropicHarnessModel(), new HarnessConversationStore(HarnessConversationStore.DefaultFolder))
	{
	}

	public ClaudeApiSessionProvider(IHarnessModel model, HarnessConversationStore store)
	{
		this.store = store;
		agent = new HarnessAgent(model, store);
	}

	public string Id => ProviderId;
	public string DisplayName => "Claude API";
	public string InstallHint => "Sign in with `ant auth login` (Anthropic's CLI), or set ANTHROPIC_API_KEY, then open the Chat window again.";

	public ChatProviderCapabilities Capabilities =>
		ChatProviderCapabilities.ListSessions | ChatProviderCapabilities.LoadTranscript | ChatProviderCapabilities.SendPrompt
		| ChatProviderCapabilities.StreamUpdates | ChatProviderCapabilities.Cancel | ChatProviderCapabilities.AllProjects
		| ChatProviderCapabilities.NewSession;

	/// <inheritdoc/>
	public string? Model {
		get => model;
		set => model = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
	}

	/// <inheritdoc/>
	public string? Effort { get; set; }

	/// <inheritdoc/>
	public bool Fast { get; set; }

	public Task<IReadOnlyList<ChatModelChoice>> ListModelsAsync(CancellationToken cancellationToken = default) => Task.FromResult(Models);

	/// <summary>True when the SDK can find credentials: an environment variable or a profile saved by <c>ant auth login</c>.</summary>
	public Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(HasCredentials());

	internal static bool HasCredentials()
	{
		if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY"))
		    || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ANTHROPIC_AUTH_TOKEN"))
		    || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ANTHROPIC_PROFILE")))
			return true;
		string config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg
			? xdg
			: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
		// The profiles `ant auth login` writes; their content is the SDK's business, never read here.
		return Directory.Exists(Path.Combine(config, "anthropic"));
	}

	public Task<IReadOnlyList<ChatSessionSummary>> ListSessionsAsync(ChatSessionQuery query, CancellationToken cancellationToken = default)
	{
		string workspace = Normalize(query.WorkspaceDirectory);
		IReadOnlyList<ChatSessionSummary> sessions = store.List()
			.Where(conversation => query.AllProjects || string.Equals(Normalize(conversation.WorkspaceDirectory), workspace, PathComparison))
			.Select(conversation => conversation.Summary(Id))
			.ToList();
		return Task.FromResult(sessions);
	}

	public Task<ChatTranscript> LoadTranscriptAsync(ChatSessionReference session, CancellationToken cancellationToken = default)
		=> Task.FromResult(Load(session).Transcript(Id));

	public Task<ChatSessionSummary> CreateSessionAsync(string workspaceDirectory, CancellationToken cancellationToken = default)
	{
		if (!Directory.Exists(workspaceDirectory))
			throw new DirectoryNotFoundException(workspaceDirectory + " does not exist.");
		var conversation = HarnessConversation.Create(workspaceDirectory);
		store.Save(conversation);
		return Task.FromResult(conversation.Summary(Id));
	}

	public async Task SendPromptAsync(ChatSessionReference session, string prompt, CancellationToken cancellationToken = default)
	{
		await foreach (var _ in StreamPromptAsync(session, prompt, null, cancellationToken).ConfigureAwait(false)) {
		}
	}

	public async IAsyncEnumerable<ChatStreamEvent> StreamPromptAsync(
		ChatSessionReference session,
		string prompt,
		Func<ChatPermissionRequest, CancellationToken, Task<ChatPermissionDecision>>? permissionHandler = null,
		[EnumeratorCancellation] CancellationToken cancellationToken = default)
	{
		var conversation = Load(session);
		string chosen = model ?? DefaultModel;
		string? effort = Effort ?? Models.FirstOrDefault(choice => choice.Id == chosen)?.DefaultEffort;
		await foreach (var item in agent.RunAsync(conversation, prompt, chosen, effort, permissionHandler, cancellationToken).ConfigureAwait(false))
			yield return item;
	}

	public Task<bool> SteerAsync(ChatSessionReference session, string prompt, CancellationToken cancellationToken = default)
		=> Task.FromResult(agent.Steer(session.SessionId, prompt));

	/// <summary>The built-in agent has no terminal program to resume in.</summary>
	public ChatSessionLaunchInfo CreateLaunchInfo(ChatSessionReference session)
		=> throw new NotSupportedException(DisplayName + " conversations continue in the Chat window.");

	public ChatSessionLaunchInfo CreateNewSessionLaunchInfo(string workspaceDirectory)
		=> throw new NotSupportedException(DisplayName + " conversations start in the Chat window.");

	HarnessConversation Load(ChatSessionReference session)
		=> store.Load(session.SessionId) ?? throw new InvalidOperationException("The conversation " + session.SessionId + " no longer exists.");

	static StringComparison PathComparison => OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

	static string Normalize(string directory)
		=> string.IsNullOrEmpty(directory) ? "" : Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
}
