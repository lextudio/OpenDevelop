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
	public override InlineCompletionSourceConfiguration InlineCompletionSourceConfiguration => new("%OpenDevelop.Chat.InlineCompletionSource%");

	public override async Task<string?> GetInlineCompletionAsync(TextDocumentSnapshot document, int position, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(document);
		var (id, model) = await ResolveAsync(Extensibility.Settings(), cancellationToken).ConfigureAwait(false);
		if (await ChatAgents.GetAsync(Extensibility, id, cancellationToken).ConfigureAwait(false) is not IChatInlineCompletionProvider agent)
			return null;
		var request = new ChatInlineCompletionRequest(document.FilePath, document.Text, position, model);
		return await agent.GetInlineCompletionAsync(request, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>The agent and model that complete code now (<see cref="ChatCompletionRouting"/>).</summary>
	internal static async Task<(string ProviderId, string? Model)> ResolveAsync(SettingsExtensibility settings, CancellationToken cancellationToken)
	{
		string chatId = await settings.ReadEffectiveValueAsync(ChatToolWindow.ProviderSetting, cancellationToken).ConfigureAwait(false);
		string? chatModel = await settings.ReadEffectiveValueAsync(ChatAgentSettings.Model(chatId), cancellationToken).ConfigureAwait(false);
		bool useChat = await settings.ReadEffectiveValueAsync(ChatCompletionOptionsPage.UseChatModelSetting, cancellationToken).ConfigureAwait(false);
		string completionId = await settings.ReadEffectiveValueAsync(ChatCompletionOptionsPage.ProviderSetting, cancellationToken).ConfigureAwait(false);
		string completionModel = await settings.ReadEffectiveValueAsync(ChatCompletionOptionsPage.ModelSetting, cancellationToken).ConfigureAwait(false);
		return ChatCompletionRouting.Resolve(useChat, chatId, chatModel, completionId, completionModel);
	}
}

/// <summary>
/// One answer for another extension, such as the Translator, from the agent and model that complete code
/// (<see cref="ChatInlineCompletionSource.ResolveAsync"/>).
/// </summary>
public sealed class TextGenerationService(OpenDevelopExtensibility extensibility) : ITextGenerationService
{
	[Contribution]
	public static BrokeredServiceConfiguration Configuration { get; } = new("OpenDevelop.Chat.TextGeneration", new Version(1, 0), typeof(ITextGenerationService), typeof(TextGenerationService));

	public async Task<TextGenerationAgent> GetAgentAsync(CancellationToken cancellationToken)
	{
		var (agent, name, model) = await ResolveAsync(cancellationToken).ConfigureAwait(false);
		return new TextGenerationAgent(name, model ?? agent.DefaultTextModel ?? string.Empty);
	}

	public async Task<TextGenerationResult> GenerateAsync(TextGenerationRequest request, CancellationToken cancellationToken)
	{
		var (agent, _, model) = await ResolveAsync(cancellationToken).ConfigureAwait(false);
		return await agent.GenerateTextAsync(request, model, cancellationToken).ConfigureAwait(false);
	}

	async Task<(IChatTextProvider Agent, string Name, string? Model)> ResolveAsync(CancellationToken cancellationToken)
	{
		var (id, model) = await ChatInlineCompletionSource.ResolveAsync(extensibility.Settings(), cancellationToken).ConfigureAwait(false);
		return await ChatAgents.GetAsync(extensibility, id, cancellationToken).ConfigureAwait(false) is IChatTextProvider agent
			? (agent, ChatAgents.DisplayName(id), model)
			: throw new InvalidOperationException("The agent '" + id + "' cannot answer single requests.");
	}
}

/// <summary>
/// The agents: the add-in's own three, then those of other extensions (<see cref="IChatAgentSource"/>).
/// </summary>
internal static class ChatAgents
{
	static readonly object gate = new();
	static readonly Dictionary<string, IChatSessionProvider> agents = new(StringComparer.Ordinal);
	static readonly (string Id, string DisplayName, Func<IChatSessionProvider> Create)[] builtIn = {
		("opencode", "OpenCode", () => new OpenCodeSessionProvider()),
		("codex", "Codex", () => new CodexSessionProvider()),
		("claude-code", "Claude Code", () => new ClaudeCodeSessionProvider()),
	};
	static IReadOnlyList<ChatAgentDescription> added = Array.Empty<ChatAgentDescription>();
	static Task? loading;

	// How long the window waits for the extensions that add agents; a slower one is there the next time it opens.
	static readonly TimeSpan LoadTime = TimeSpan.FromSeconds(15);

	/// <summary>
	/// Asks the other extensions for their agents, once for the add-in host's lifetime. Never fails: an extension that does
	/// is reported to the IDE's log, and the other agents work without it.
	/// </summary>
	public static async Task LoadAsync(OpenDevelopExtensibility extensibility, CancellationToken cancellationToken)
	{
		Task load;
		lock (gate)
			load = loading ??= Task.Run(() => LoadAsync(extensibility), CancellationToken.None);
		try {
			await load.WaitAsync(LoadTime, cancellationToken).ConfigureAwait(false);
		} catch (TimeoutException) {
			Report("the extensions did not answer in time.");
		}
	}

	static async Task LoadAsync(OpenDevelopExtensibility extensibility)
	{
		var found = new List<ChatAgentDescription>();
		try {
			var sources = await extensibility.Services().GetServicesAsync<IChatAgentSource>(
				ChatAgentDescriptions.ServiceName, ChatAgentDescriptions.ServiceVersion, CancellationToken.None).ConfigureAwait(false);
			foreach (var source in sources) {
				using (source as IDisposable) {
					try {
						using var limit = new CancellationTokenSource(LoadTime);
						ChatAgentDescriptions.Merge(found, builtIn.Select(agent => agent.Id), await source.GetAgentsAsync(limit.Token).ConfigureAwait(false), Report);
					} catch (Exception ex) {
						Report(ex.Message);
					}
				}
			}
		} catch (Exception ex) {
			Report(ex.Message);
			// Asked again the next time.
			lock (gate)
				loading = null;
		}
		lock (gate)
			added = found;
	}

	static void Report(string message) => Console.Error.WriteLine("Chat agents of other extensions: " + message);

	/// <summary>The agents' ids and names, in the Chat window's order.</summary>
	public static IReadOnlyList<(string Id, string DisplayName)> All {
		get {
			lock (gate)
				return builtIn.Select(agent => (agent.Id, agent.DisplayName)).Concat(added.Select(agent => (agent.Id, agent.Name))).ToArray();
		}
	}

	/// <summary>A provider of its own for each caller, as the model is a property of it; null for an unknown id.</summary>
	public static IChatSessionProvider? Create(string id)
	{
		lock (gate) {
			return builtIn.FirstOrDefault(agent => agent.Id == id).Create?.Invoke()
				?? (added.FirstOrDefault(agent => agent.Id == id) is { } description ? new AcpSessionProvider(description) : null);
		}
	}

	/// <summary>
	/// The one that completes code and answers single requests: one each for the add-in host's lifetime, shared by the
	/// editor's completion source and the Options page's test, so Codex keeps one resident app server.
	/// </summary>
	public static async Task<IChatSessionProvider?> GetAsync(OpenDevelopExtensibility extensibility, string id, CancellationToken cancellationToken)
	{
		if (builtIn.All(agent => agent.Id != id))
			await LoadAsync(extensibility, cancellationToken).ConfigureAwait(false);
		lock (gate) {
			if (!agents.TryGetValue(id, out var agent) && Create(id) is { } created)
				agents[id] = agent = created;
			return agent;
		}
	}

	public static string DisplayName(string id) => All.FirstOrDefault(agent => agent.Id == id).DisplayName ?? id;
}

/// <summary>What the Chat window remembers for each agent. The names for the add-in's own agents are older than the rule.</summary>
internal static class ChatAgentSettings
{
	static string Name(string id) => id switch {
		"opencode" => "OpenCode",
		"codex" => "Codex",
		"claude-code" => "ClaudeCode",
		_ => id,
	};

	/// <summary>The agent's chat model (<see cref="ChatSessionBrowserViewModel.ChatModel"/>); empty for its default.</summary>
	public static Setting<string> Model(string id) => Setting.String("Chat.Model." + Name(id), ChatAgents.DisplayName(id) + " chat model", string.Empty);

	public static Setting<string> Effort(string id) => Setting.String("Chat.Effort." + Name(id), ChatAgents.DisplayName(id) + " reasoning effort", string.Empty);

	public static Setting<bool> Fast(string id) => Setting.Boolean("Chat.Fast." + Name(id), ChatAgents.DisplayName(id) + " fast mode", false);
}

/// <summary>View &gt; Chat.</summary>
[Contribution]
public sealed class ShowChatCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("%OpenDevelop.Chat.Chat%") {
		Placements = [CommandPlacement.KnownPlacements.ViewMenu],
		Icon = "Icons.16x16.CommentRegion",
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> Extensibility.Shell().ShowToolWindowAsync<ChatToolWindow>(activate: true, cancellationToken);
}

/// <summary>
/// The session browser: lists the local sessions of the agents (<see cref="ChatAgents"/>) for the open solution's folder,
/// shows a transcript and sends prompts. It runs the CLIs here, in the add-in host, and follows the open solution.
/// </summary>
[Contribution]
public sealed class ChatToolWindow : ToolWindow, ISolutionEventsListener
{
	internal static readonly Setting<string> ProviderSetting = Setting.String("Chat.Provider", "%OpenDevelop.Chat.Setting.Provider%", "opencode");
	internal static readonly Setting<bool> QueueByDefaultSetting = Setting.Boolean("Chat.QueueByDefault", "%OpenDevelop.Chat.Setting.QueueByDefault%", false);
	internal static readonly Setting<bool> AllProjectsSetting = Setting.Boolean("Chat.AllProjects", "%OpenDevelop.Chat.Setting.AllProjects%", false);
	internal static readonly Setting<string> LastProjectFolderSetting = Setting.String("Chat.LastProjectFolder", "%OpenDevelop.Chat.Setting.LastProjectFolder%", string.Empty);

	ChatSessionBrowserViewModel? viewModel;
	IDisposable? solutionEvents;
	int solutionEventCount;
	IDisposable? languageEvents;

	public override ToolWindowConfiguration ToolWindowConfiguration => new("%OpenDevelop.Chat.Chat%") {
		Placement = ToolWindowPlacement.Right,
		// Not "Main", or the View menu would list it a second time beside ShowChatCommand.
		Category = "Chat",
	};

	public override async Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
	{
		viewModel?.Dispose();
		var settings = Extensibility.Settings();
		var registry = new ChatProviderRegistry();
		await ChatStrings.LoadAsync(Extensibility, cancellationToken);
		await ChatAgents.LoadAsync(Extensibility, cancellationToken);
		foreach (var (id, _) in ChatAgents.All)
			registry.Register(ChatAgents.Create(id)!);
		await ChatAgentContexts.EnsureAsync(Extensibility, GetWorkspaceDirectoryAsync, cancellationToken);
		var model = new ChatSessionBrowserViewModel(
			registry,
			text => _ = Extensibility.Shell().SetClipboardTextAsync(text, CancellationToken.None),
			launch => Extensibility.Shell().OpenTerminalAsync(
				new TerminalRequest(launch.Executable, launch.Arguments, launch.WorkingDirectory, launch.Title, launch.SessionKey),
				CancellationToken.None),
			() => Extensibility.Workspaces().IsTrustedForAsync(WorkspaceCapability.RunProgram, CancellationToken.None),
			ChooseFolderAsync);
		viewModel = model;
		solutionEvents ??= await Extensibility.Workspaces().SubscribeAsync(this, cancellationToken);
		languageEvents ??= await Extensibility.Shell().SubscribeUILanguageChangedAsync(() => _ = RelocalizeAsync(), cancellationToken);
		string provider = await settings.ReadEffectiveValueAsync(ProviderSetting, cancellationToken);
		bool allProjects = await settings.ReadEffectiveValueAsync(AllProjectsSetting, cancellationToken);
		int events = Volatile.Read(ref solutionEventCount);
		string directory = await GetWorkspaceDirectoryAsync(cancellationToken);
		// A solution opened or closed while the IDE answered: the event knows better than the answer.
		model.InitializeWorkspace(events == Volatile.Read(ref solutionEventCount) ? directory : model.WorkspaceDirectory, provider, allProjects);
		var models = new Dictionary<string, string>(StringComparer.Ordinal);
		var efforts = new Dictionary<string, string>(StringComparer.Ordinal);
		var fast = new List<string>();
		foreach (var (id, _) in ChatAgents.All) {
			models[id] = await settings.ReadEffectiveValueAsync(ChatAgentSettings.Model(id), cancellationToken);
			efforts[id] = await settings.ReadEffectiveValueAsync(ChatAgentSettings.Effort(id), cancellationToken);
			if (await settings.ReadEffectiveValueAsync(ChatAgentSettings.Fast(id), cancellationToken))
				fast.Add(id);
		}
		model.InitializeChatModels(models, efforts, fast);
		model.QueueByDefault = await settings.ReadEffectiveValueAsync(QueueByDefaultSetting, cancellationToken);
		// Only now: what is shown before the settings are read must not replace them.
		model.PropertyChanged += SaveSettings;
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
		         && model.SelectedProvider is { } provider)
			_ = settings.WriteValueAsync(
				ChatAgentSettings.Model(provider.Id),
				model.ChatModel == ChatSessionBrowserViewModel.DefaultModelLabel ? string.Empty : model.ChatModel,
				CancellationToken.None);
		// Only a pick raises ChatEffort; ChatFast is also raised for a model without a fast mode, which says nothing.
		else if (e.PropertyName == nameof(ChatSessionBrowserViewModel.ChatEffort)
		         && model.SelectedProvider is { } effortAgent)
			_ = settings.WriteValueAsync(ChatAgentSettings.Effort(effortAgent.Id), model.ChatEffort, CancellationToken.None);
		else if (e.PropertyName == nameof(ChatSessionBrowserViewModel.ChatFast)
		         && model.HasFastMode
		         && model.SelectedProvider is { } fastAgent)
			_ = settings.WriteValueAsync(ChatAgentSettings.Fast(fastAgent.Id), model.ChatFast, CancellationToken.None);
		else if (e.PropertyName == nameof(ChatSessionBrowserViewModel.QueueByDefault))
			_ = settings.WriteValueAsync(QueueByDefaultSetting, model.QueueByDefault, CancellationToken.None);
		else if (e.PropertyName == nameof(ChatSessionBrowserViewModel.AllProjects))
			_ = settings.WriteValueAsync(AllProjectsSetting, model.AllProjects, CancellationToken.None);
	}

	async Task<string?> ChooseFolderAsync()
	{
		var settings = Extensibility.Settings();
		var last = await settings.ReadEffectiveValueAsync(LastProjectFolderSetting, CancellationToken.None);
		var initial = !string.IsNullOrWhiteSpace(last) && Directory.Exists(last) ? last : await GetWorkspaceDirectoryAsync(CancellationToken.None);
		var folder = await Extensibility.Shell().ShowOpenFolderDialogAsync(new() { Title = ChatStrings.Text("NewProject"), InitialDirectory = initial }, CancellationToken.None);
		if (!string.IsNullOrWhiteSpace(folder))
			await settings.WriteValueAsync(LastProjectFolderSetting, folder, CancellationToken.None);
		return folder;
	}

	/// <summary>
	/// The open solution's folder, else the add-in host's current directory. A host started from the Finder or a desktop
	/// shortcut runs in the file system's root, which is no place for an agent: then the product's own folder for Chat
	/// (<c>~/Library/Application Support/&lt;product&gt;/Chat</c> on macOS) takes its place.
	/// </summary>
	async Task<string> GetWorkspaceDirectoryAsync(CancellationToken cancellationToken)
		=> await GetWorkspaceDirectoryAsync((await Extensibility.Workspaces().GetSolutionAsync(cancellationToken))?.Path, cancellationToken);

	async Task<string> GetWorkspaceDirectoryAsync(string? solutionPath, CancellationToken cancellationToken)
	{
		var directory = Path.GetDirectoryName(solutionPath);
		if (!string.IsNullOrWhiteSpace(directory))
			return directory;
		string current = Environment.CurrentDirectory;
		if (!string.Equals(Path.GetPathRoot(current), current, StringComparison.Ordinal) && !IsInsideApplication(current))
			return current;
		var product = await Extensibility.Shell().GetProductInfoAsync(cancellationToken);
		string own = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), product.Name, "Chat");
		Directory.CreateDirectory(own);
		return own;
	}

	/// <summary>
	/// Whether <paramref name="directory"/> is in the installed application: its macOS bundle (where a packaged product starts in
	/// <c>Contents/Resources</c>), or the folder above the add-in host's own.
	/// </summary>
	static bool IsInsideApplication(string directory)
	{
		string host = AppContext.BaseDirectory;
		int bundle = host.IndexOf(".app" + Path.DirectorySeparatorChar, StringComparison.Ordinal);
		string application = bundle > 0
			? host[..(bundle + 4)]
			: Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(host)) ?? host;
		string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
		return full.Equals(application, StringComparison.Ordinal)
			|| full.StartsWith(application + Path.DirectorySeparatorChar, StringComparison.Ordinal);
	}

	Task ISolutionEventsListener.OpenedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => FollowSolutionAsync(e.SolutionPath, cancellationToken);

	Task ISolutionEventsListener.ClosedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => FollowSolutionAsync(null, cancellationToken);

	// The event says which solution: asking for it would make the IDE collect every file of it on its UI thread.
	async Task FollowSolutionAsync(string? solutionPath, CancellationToken cancellationToken)
	{
		int own = Interlocked.Increment(ref solutionEventCount);
		if (viewModel is not { } model)
			return;
		string directory = await GetWorkspaceDirectoryAsync(solutionPath, cancellationToken);
		if (own != Volatile.Read(ref solutionEventCount))
			return;
		model.WorkspaceDirectory = directory;
		_ = model.RefreshAsync();
	}

	/// <summary>The user switched the IDE's UI language: read Chat's texts again and show them.</summary>
	async Task RelocalizeAsync()
	{
		try {
			await ChatStrings.LoadAsync(Extensibility, CancellationToken.None, reload: true);
			viewModel?.Relocalize();
		} catch (Exception ex) {
			Console.Error.WriteLine("Chat could not switch its language: " + ex.Message);
		}
	}

	public override void Dispose()
	{
		solutionEvents?.Dispose();
		solutionEvents = null;
		languageEvents?.Dispose();
		languageEvents = null;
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

/// <summary>Sets <see cref="ChatAgentContext.Current"/> once for the add-in host: the product's name and the extensions' tools.</summary>
static class ChatAgentContexts
{
	static readonly SemaphoreSlim gate = new(1, 1);
	static ChatToolServer? server;

	public static async Task EnsureAsync(OpenDevelopExtensibility extensibility, Func<CancellationToken, Task<string>> workspace, CancellationToken cancellationToken)
	{
		await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try {
			if (ChatAgentContext.Current != null)
				return;
			IReadOnlyList<IChatToolSource> sources = Array.Empty<IChatToolSource>();
			try {
				sources = (await extensibility.Services().GetServicesAsync<IChatToolSource>(
					ChatToolSources.ServiceName, ChatToolSources.ServiceVersion, cancellationToken).ConfigureAwait(false)).ToList();
			} catch (Exception ex) {
				Console.Error.WriteLine("Chat tools of other extensions: " + ex.Message);
			}
			if (sources.Count > 0) {
				// Without the server the window still works: the agents only miss the extensions' tools.
				try {
					server = ChatToolServer.Start(sources);
				} catch (Exception ex) when (ex is System.Net.HttpListenerException or System.Net.Sockets.SocketException or InvalidOperationException) {
					Console.Error.WriteLine("Chat tool server: " + ex.Message);
				}
			}
			var product = await extensibility.Shell().GetProductInfoAsync(cancellationToken).ConfigureAwait(false);
			ChatAgentContext.Current = new ChatAgentContext(
				token => InstructionsAsync(product.Name, sources, server != null, workspace, token),
				server?.Url,
				(directory, token) => GetServersAsync(extensibility, directory, token));
		} finally {
			gate.Release();
		}
	}

	/// <summary>
	/// The user's servers from Options and, for a conversation in the open solution's folder, those of the repository's
	/// <c>.mcp.json</c>.
	/// </summary>
	static async Task<IReadOnlyList<ChatMcpServer>> GetServersAsync(OpenDevelopExtensibility extensibility, string directory, CancellationToken cancellationToken)
	{
		string user = await extensibility.Settings().ReadEffectiveValueAsync(ChatMcpOptionsPage.ServersSetting, cancellationToken).ConfigureAwait(false);
		var (solution, isTrusted) = await GetSolutionFolderAsync(extensibility, cancellationToken).ConfigureAwait(false);
		bool includeRepository = isTrusted && solution != null && IsSameFolder(solution, directory);
		return ChatMcpServers.Resolve(user, directory, includeRepository, message => Console.Error.WriteLine("Chat MCP servers: " + message));
	}

	static bool IsSameFolder(string one, string other)
		=> string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(one)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(other)),
			OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// The open solution's folder, and whether the user lets it run programs. Without a solution there is no answer to the
	/// second question (the IDE says yes when nothing is open), so nothing counts as trusted then.
	/// </summary>
	internal static async Task<(string? Directory, bool IsTrusted)> GetSolutionFolderAsync(OpenDevelopExtensibility extensibility, CancellationToken cancellationToken)
	{
		var solution = await extensibility.Workspaces().GetSolutionAsync(cancellationToken).ConfigureAwait(false);
		string? directory = solution == null ? null : Path.GetDirectoryName(solution.Path);
		return string.IsNullOrWhiteSpace(directory) ? (null, false)
			: (directory, await extensibility.Workspaces().IsTrustedForAsync(WorkspaceCapability.RunProgram, cancellationToken).ConfigureAwait(false));
	}

	static async Task<string?> InstructionsAsync(string product, IReadOnlyList<IChatToolSource> sources, bool tools, Func<CancellationToken, Task<string>> workspace, CancellationToken cancellationToken)
	{
		var text = new System.Text.StringBuilder();
		text.Append("You are running inside ").Append(product).Append(", and the user talks to you from its Chat window. ")
			.Append("Your working folder is ").Append(await workspace(cancellationToken).ConfigureAwait(false)).Append('.');
		if (tools)
			text.Append(" The MCP server '").Append(ChatAgentContext.ServerName).Append("' has tools that act on what ").Append(product)
				.Append(" shows; use them for questions about it before anything else.");
		foreach (var source in sources) {
			try {
				if (await source.GetInstructionsAsync(cancellationToken).ConfigureAwait(false) is { Length: > 0 } more)
					text.AppendLine().AppendLine().Append(more);
			} catch (Exception ex) when (!cancellationToken.IsCancellationRequested) {
				Console.Error.WriteLine("Chat instructions of an extension: " + ex.Message);
			}
		}
		return text.ToString();
	}
}
