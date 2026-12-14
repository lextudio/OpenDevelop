using System.ComponentModel;
using OpenDevelop.Chat.Providers;
using OpenDevelop.Chat.Sessions;
using OpenDevelop.Chat.ViewModels;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.ToolWindows;
using OpenDevelop.Extensibility.Workspaces;

namespace OpenDevelop.Chat;

[Contribution]
public sealed class ChatExtension : Extension
{
	public override ExtensionConfiguration ExtensionConfiguration => new() {
		Metadata = new ExtensionMetadata("OpenDevelop.Chat", new Version(1, 0), "LeXtudio", "Chat", "Local coding-agent session browser"),
	};
}

/// <summary>
/// The editor's inline completions (ghost text) from the agent picked in the Chat window: OpenCode, Codex or Claude
/// Code. The editor only shows the suggestion; which agent writes it is the Chat add-in's business, and switching the
/// agent in the Chat window switches it here on the next request.
/// </summary>
[Contribution]
public sealed class ChatInlineCompletionSource : InlineCompletionSource
{
	public override InlineCompletionSourceConfiguration InlineCompletionSourceConfiguration => new("Chat agent");

	public override async Task<string?> GetInlineCompletionAsync(TextDocumentSnapshot document, int position, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(document);
		var (id, model) = await ResolveAsync(Extensibility.Settings(), cancellationToken).ConfigureAwait(false);
		if (ChatAgents.Get(id) is not IChatInlineCompletionProvider agent)
			return null;
		var request = new ChatInlineCompletionRequest(document.FilePath, document.Text, position, model);
		return await agent.GetInlineCompletionAsync(request, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>The agent and model that complete code now (<see cref="ChatCompletionRouting"/>).</summary>
	internal static async Task<(string ProviderId, string? Model)> ResolveAsync(SettingsExtensibility settings, CancellationToken cancellationToken)
	{
		string chatId = await settings.ReadEffectiveValueAsync(ChatToolWindow.ProviderSetting, cancellationToken).ConfigureAwait(false);
		string? chatModel = ChatToolWindow.ChatModelSettings.TryGetValue(chatId, out var chatModelSetting)
			? await settings.ReadEffectiveValueAsync(chatModelSetting, cancellationToken).ConfigureAwait(false)
			: null;
		bool useChat = await settings.ReadEffectiveValueAsync(ChatCompletionOptionsPage.UseChatModelSetting, cancellationToken).ConfigureAwait(false);
		string completionId = await settings.ReadEffectiveValueAsync(ChatCompletionOptionsPage.ProviderSetting, cancellationToken).ConfigureAwait(false);
		string completionModel = await settings.ReadEffectiveValueAsync(ChatCompletionOptionsPage.ModelSetting, cancellationToken).ConfigureAwait(false);
		return ChatCompletionRouting.Resolve(useChat, chatId, chatModel, completionId, completionModel);
	}
}

/// <summary>
/// The agents that complete code, one each for the add-in host's lifetime, shared by the editor's completion source and
/// the Options page's test, so Codex keeps one resident app server.
/// </summary>
internal static class ChatAgents
{
	static readonly object gate = new();
	static readonly Dictionary<string, IChatSessionProvider> agents = new(StringComparer.Ordinal);

	/// <summary>The agents' ids and names, in the Chat window's order.</summary>
	public static IReadOnlyList<(string Id, string DisplayName)> All { get; } = new[] {
		("opencode", "OpenCode"),
		("codex", "Codex"),
		("claude-code", "Claude Code"),
	};

	public static IChatSessionProvider? Get(string id)
	{
		lock (gate) {
			if (agents.TryGetValue(id, out var existing))
				return existing;
			IChatSessionProvider? created = id switch {
				"opencode" => new OpenCodeSessionProvider(),
				"codex" => new CodexSessionProvider(),
				"claude-code" => new ClaudeCodeSessionProvider(),
				_ => null,
			};
			if (created != null)
				agents[id] = created;
			return created;
		}
	}

	public static string DisplayName(string id) => All.FirstOrDefault(agent => agent.Id == id).DisplayName ?? id;
}

/// <summary>View &gt; Chat.</summary>
[Contribution]
public sealed class ShowChatCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Chat") {
		Placements = [CommandPlacement.KnownPlacements.ViewMenu],
		Icon = "Icons.16x16.CommentRegion",
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> Extensibility.Shell().ShowToolWindowAsync<ChatToolWindow>(activate: true, cancellationToken);
}

/// <summary>
/// The session browser: lists the local sessions of OpenCode, Codex and Claude Code for the open solution's folder,
/// shows a transcript and sends prompts. It runs the CLIs here, in the add-in host, and follows the open solution.
/// </summary>
[Contribution]
public sealed class ChatToolWindow : ToolWindow, ISolutionEventsListener
{
	internal static readonly Setting<string> ProviderSetting = Setting.String("Chat.Provider", "Chat provider", "opencode");
	internal static readonly Setting<bool> AllProjectsSetting = Setting.Boolean("Chat.AllProjects", "Sessions of all projects", false);
	/// <summary>Each agent's chat model (<see cref="ChatSessionBrowserViewModel.ChatModel"/>), by agent id; empty for its default.</summary>
	internal static readonly IReadOnlyDictionary<string, Setting<string>> ChatModelSettings = new Dictionary<string, Setting<string>>(StringComparer.Ordinal) {
		["opencode"] = Setting.String("Chat.Model.OpenCode", "OpenCode chat model", string.Empty),
		["codex"] = Setting.String("Chat.Model.Codex", "Codex chat model", string.Empty),
		["claude-code"] = Setting.String("Chat.Model.ClaudeCode", "Claude Code chat model", string.Empty),
	};
	internal static readonly Setting<string> LastProjectFolderSetting = Setting.String("Chat.LastProjectFolder", "Last new-project folder", string.Empty);

	ChatSessionBrowserViewModel? viewModel;
	IDisposable? solutionEvents;

	public override ToolWindowConfiguration ToolWindowConfiguration => new("Chat") {
		Placement = ToolWindowPlacement.Right,
	};

	public override async Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
	{
		viewModel?.Dispose();
		var settings = Extensibility.Settings();
		var registry = new ChatProviderRegistry();
		registry.Register(new OpenCodeSessionProvider());
		registry.Register(new CodexSessionProvider());
		registry.Register(new ClaudeCodeSessionProvider());
		var model = new ChatSessionBrowserViewModel(
			registry,
			text => _ = Extensibility.Shell().SetClipboardTextAsync(text, CancellationToken.None),
			launch => Extensibility.Shell().OpenTerminalAsync(
				new TerminalRequest(launch.Executable, launch.Arguments, launch.WorkingDirectory, launch.Title, launch.SessionKey),
				CancellationToken.None),
			() => Extensibility.Workspaces().IsTrustedForAsync(WorkspaceCapability.RunProgram, CancellationToken.None),
			ChooseFolderAsync);
		viewModel = model;
		model.PropertyChanged += SaveSettings;
		solutionEvents ??= await Extensibility.Workspaces().SubscribeAsync(this, cancellationToken);
		model.InitializeWorkspace(
			await GetWorkspaceDirectoryAsync(cancellationToken),
			await settings.ReadEffectiveValueAsync(ProviderSetting, cancellationToken),
			await settings.ReadEffectiveValueAsync(AllProjectsSetting, cancellationToken));
		var models = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var (id, setting) in ChatModelSettings)
			models[id] = await settings.ReadEffectiveValueAsync(setting, cancellationToken);
		model.InitializeChatModels(models);
		_ = model.LoadChatModelsAsync();
		_ = model.CheckProviderAvailabilityAsync();
		return new RemoteUserControl(model, Xaml);
	}

	void SaveSettings(object? sender, PropertyChangedEventArgs e)
	{
		if (sender is not ChatSessionBrowserViewModel model)
			return;
		var settings = Extensibility.Settings();
		if (e.PropertyName == nameof(ChatSessionBrowserViewModel.SelectedProvider))
			_ = settings.WriteValueAsync(ProviderSetting, model.SelectedProvider?.Id ?? string.Empty, CancellationToken.None);
		else if (e.PropertyName == nameof(ChatSessionBrowserViewModel.ChatModel)
		         && model.SelectedProvider is { } provider
		         && ChatModelSettings.TryGetValue(provider.Id, out var modelSetting))
			_ = settings.WriteValueAsync(
				modelSetting,
				model.ChatModel == ChatSessionBrowserViewModel.DefaultModelLabel ? string.Empty : model.ChatModel,
				CancellationToken.None);
		else if (e.PropertyName == nameof(ChatSessionBrowserViewModel.AllProjects))
			_ = settings.WriteValueAsync(AllProjectsSetting, model.AllProjects, CancellationToken.None);
	}

	async Task<string?> ChooseFolderAsync()
	{
		var settings = Extensibility.Settings();
		var last = await settings.ReadEffectiveValueAsync(LastProjectFolderSetting, CancellationToken.None);
		var initial = !string.IsNullOrWhiteSpace(last) && Directory.Exists(last) ? last : await GetWorkspaceDirectoryAsync(CancellationToken.None);
		var folder = await Extensibility.Shell().ShowOpenFolderDialogAsync(new() { Title = "New Project", InitialDirectory = initial }, CancellationToken.None);
		if (!string.IsNullOrWhiteSpace(folder))
			await settings.WriteValueAsync(LastProjectFolderSetting, folder, CancellationToken.None);
		return folder;
	}

	/// <summary>The open solution's folder, else the add-in host's current directory.</summary>
	async Task<string> GetWorkspaceDirectoryAsync(CancellationToken cancellationToken)
	{
		var solution = await Extensibility.Workspaces().GetSolutionAsync(cancellationToken);
		var directory = solution == null ? null : Path.GetDirectoryName(solution.Path);
		return string.IsNullOrWhiteSpace(directory) ? Environment.CurrentDirectory : directory;
	}

	Task ISolutionEventsListener.OpenedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => FollowSolutionAsync(cancellationToken);

	Task ISolutionEventsListener.ClosedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => FollowSolutionAsync(cancellationToken);

	async Task FollowSolutionAsync(CancellationToken cancellationToken)
	{
		if (viewModel is not { } model)
			return;
		model.WorkspaceDirectory = await GetWorkspaceDirectoryAsync(cancellationToken);
		_ = model.RefreshAsync();
	}

	public override void Dispose()
	{
		solutionEvents?.Dispose();
		solutionEvents = null;
		if (viewModel != null) {
			viewModel.PropertyChanged -= SaveSettings;
			viewModel.Dispose();
			viewModel = null;
		}
		base.Dispose();
	}

	internal static string Xaml { get; } = LoadXaml();

	static string LoadXaml()
	{
		using var stream = typeof(ChatToolWindow).Assembly.GetManifestResourceStream("OpenDevelop.Chat.ChatSessionBrowserView.xaml")
			?? throw new InvalidOperationException("The Chat view's XAML is not embedded.");
		using var reader = new StreamReader(stream);
		return reader.ReadToEnd();
	}
}
