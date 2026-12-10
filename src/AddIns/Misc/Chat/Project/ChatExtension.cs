using System.ComponentModel;
using OpenDevelop.Chat.Providers;
using OpenDevelop.Chat.Sessions;
using OpenDevelop.Chat.ViewModels;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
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
