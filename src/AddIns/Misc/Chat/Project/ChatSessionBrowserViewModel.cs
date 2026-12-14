using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Chat.Sessions;
using OpenDevelop.Extensibility.ToolWindows;

namespace OpenDevelop.Chat.ViewModels;

// The view model holds only what Remote UI can mirror into the IDE: INotifyPropertyChanged rows, observable
// collections, plain values and AsyncCommand. Provider records stay internal to the rows.

/// <summary>The project a session belongs to; one shared instance per project, so the view can group by it.</summary>
public sealed record ChatProjectKey(string Id, string DisplayName, string WorkspaceDirectory) : INotifyPropertyChanged
{
	// Immutable: never raised. Explicit accessors keep the event out of the record's equality.
	public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }

	public static ChatProjectKey From(ChatSessionReference reference)
	{
		ArgumentNullException.ThrowIfNull(reference);
		var directory = reference.WorkspaceDirectory ?? string.Empty;
		var id = string.IsNullOrWhiteSpace(reference.ProjectId) ? directory : reference.ProjectId!;
		var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(directory));
		if (string.IsNullOrWhiteSpace(name))
			name = string.IsNullOrWhiteSpace(id) ? "(unknown project)" : id;
		return new ChatProjectKey(id, name, directory);
	}
}

public sealed class ChatSessionListItemViewModel : INotifyPropertyChanged
{
	public ChatSessionListItemViewModel(ChatSessionSummary session, ChatProjectKey? project = null)
	{
		Session = session ?? throw new ArgumentNullException(nameof(session));
		Project = project ?? ChatProjectKey.From(session.Reference);
	}

	public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }

	internal ChatSessionSummary Session { get; }
	public ChatProjectKey Project { get; }
	public string Title => Session.Title;
	public string UpdatedText => Session.UpdatedAt?.ToString("g") ?? string.Empty;
}

public sealed class ChatToolCallRow : INotifyPropertyChanged
{
	internal ChatToolCallRow(ChatToolCallSummary tool)
	{
		Name = tool.Name;
		Status = tool.Status;
		Input = tool.Input ?? string.Empty;
		Output = tool.Output ?? string.Empty;
	}

	public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }

	public string Name { get; }
	public string Status { get; }
	public string Input { get; }
	public string Output { get; }
}

public sealed class ChatMessageRow : INotifyPropertyChanged
{
	internal ChatMessageRow(ChatTranscriptMessage message)
	{
		Message = message;
		if (message.ToolCalls != null) {
			foreach (var tool in message.ToolCalls)
				ToolCalls.Add(new ChatToolCallRow(tool));
		}
	}

	public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }

	internal ChatTranscriptMessage Message { get; }
	public string Role => Message.Role.ToString();
	public string Text => Message.Text;
	public string TimestampText => Message.Timestamp?.ToString("g") ?? string.Empty;
	public ObservableCollection<ChatToolCallRow> ToolCalls { get; } = new();
}

public sealed class ChatPermissionRow : INotifyPropertyChanged
{
	internal ChatPermissionRow(ChatPermissionRequest request)
	{
		Request = request;
	}

	public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }

	internal ChatPermissionRequest Request { get; }
	public string Title => Request.Title;
	public string Detail => Request.Detail ?? string.Empty;
	public string Reason => Request.Reason ?? string.Empty;
}

public sealed class ChatProviderItemViewModel : INotifyPropertyChanged
{
	bool? isAvailable;

	public ChatProviderItemViewModel(IChatSessionProvider provider)
	{
		Provider = provider ?? throw new ArgumentNullException(nameof(provider));
	}

	public event PropertyChangedEventHandler? PropertyChanged;

	internal IChatSessionProvider Provider { get; }
	public string Id => Provider.Id;
	public string DisplayName => Provider.DisplayName;
	public bool? IsAvailable {
		get => isAvailable;
		private set {
			if (isAvailable == value)
				return;
			isAvailable = value;
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAvailable)));
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AvailabilityText)));
		}
	}
	public string AvailabilityText => IsAvailable == false ? "not installed" : string.Empty;
	public override string ToString() => DisplayName;

	public async Task CheckAvailabilityAsync()
	{
		try {
			IsAvailable = await Provider.IsAvailableAsync().ConfigureAwait(true);
		} catch (Exception) {
			IsAvailable = false;
		}
	}
}

public sealed class ChatSessionBrowserViewModel : INotifyPropertyChanged, IDisposable
{
	const int MessagePageSize = 200;
	readonly IChatProviderRegistry registry;
	readonly Action<string> copyText;
	readonly Func<Task<bool>>? canUseProviders;
	readonly Func<ChatSessionLaunchInfo, Task> openInTerminal;
	readonly Func<Task<string?>>? chooseFolder;
	readonly SynchronizationContext? uiContext = SynchronizationContext.Current;
	CancellationTokenSource? operationSource;
	TaskCompletionSource<ChatPermissionDecision>? permissionCompletion;
	ChatPermissionRow? pendingPermission;
	readonly List<(AsyncCommand Command, Func<bool> CanExecute)> commands = new();
	int requestVersion;
	bool suppressSessionLoad;
	bool suppressProviderRefresh;
	bool isBusy;
	bool allProjects;
	string workspaceDirectory = Environment.CurrentDirectory;
	string searchText = string.Empty;
	string transcriptSearchText = string.Empty;
	string promptText = string.Empty;
	string streamingText = string.Empty;
	string streamingReasoning = string.Empty;
	string streamingActivity = string.Empty;
	readonly Dictionary<string, ChatToolCallSummary> liveTools = new(StringComparer.Ordinal);
	bool isStreaming;
	string statusText = "Choose a provider and refresh to load local sessions.";
	ChatProviderItemViewModel? selectedProvider;
	ChatSessionListItemViewModel? selectedSessionItem;
	ChatSessionSummary? selectedSession;
	IReadOnlyList<ChatTranscriptMessage> allMessages = Array.Empty<ChatTranscriptMessage>();
	int transcriptScrollIndex = -1;
	IReadOnlyList<ChatTranscriptMessage> messages = Array.Empty<ChatTranscriptMessage>();
	string selectedSessionTitle = string.Empty;
	bool showSessions;
	int visibleMessageCount;
	string? resumeCommandText;

	/// <summary>What the model list shows for "no model picked": the agent's own default.</summary>
	public const string DefaultModelLabel = "Default model";

	readonly Dictionary<string, string> chatModels = new(StringComparer.Ordinal);
	readonly object modelGate = new();
	readonly Dictionary<string, Task<IReadOnlyList<ChatModelChoice>>> modelLists = new(StringComparer.Ordinal);
	ObservableCollection<string> chatModelItems = new() { DefaultModelLabel };

	/// <summary>
	/// The selected agent's models as its CLI lists them, after <see cref="DefaultModelLabel"/>. Replaced as a whole (one
	/// change for the IDE to mirror, not one per model: OpenCode can list hundreds). An ObservableCollection, the list
	/// type the Remote UI mirror understands; it is never changed after it is set.
	/// </summary>
	public ObservableCollection<string> ChatModels {
		get => chatModelItems;
		private set {
			chatModelItems = value;
			OnPropertyChanged(nameof(ChatModels));
		}
	}

	/// <summary>
	/// The model the selected agent chats with: one from <see cref="ChatModels"/> or a name typed in;
	/// <see cref="DefaultModelLabel"/> (or nothing) for the agent's own default. Kept per agent.
	/// </summary>
	public string ChatModel {
		get => SelectedProvider != null && chatModels.TryGetValue(SelectedProvider.Id, out var model) && model.Length > 0 ? model : DefaultModelLabel;
		set {
			if (SelectedProvider is not { } provider)
				return;
			var model = value?.Trim() ?? string.Empty;
			if (string.Equals(model, DefaultModelLabel, StringComparison.Ordinal))
				model = string.Empty;
			chatModels.TryGetValue(provider.Id, out var current);
			if (string.Equals(current ?? string.Empty, model, StringComparison.Ordinal))
				return;
			chatModels[provider.Id] = model;
			ApplyModel(provider);
			OnPropertyChanged(nameof(ChatModel));
			OnPropertyChanged(nameof(ChatModelDescription));
		}
	}

	/// <summary>The agent's own description of the chosen model, when its CLI gives one.</summary>
	public string ChatModelDescription {
		get {
			if (SelectedProvider is not { } provider || ChatModel == DefaultModelLabel)
				return "The agent's own default model";
			Task<IReadOnlyList<ChatModelChoice>>? list;
			lock (modelGate)
				modelLists.TryGetValue(provider.Id, out list);
			return list is { IsCompletedSuccessfully: true }
				? list.Result.FirstOrDefault(choice => choice.Id == ChatModel)?.Description ?? ChatModel
				: ChatModel;
		}
	}

	/// <summary>The saved chat models, by agent id, as the tool window read them from the settings.</summary>
	public void InitializeChatModels(IReadOnlyDictionary<string, string> models)
	{
		foreach (var (id, model) in models)
			chatModels[id] = model?.Trim() ?? string.Empty;
		foreach (var provider in Providers)
			ApplyModel(provider);
		OnPropertyChanged(nameof(ChatModel));
		OnPropertyChanged(nameof(ChatModelDescription));
	}

	void ApplyModel(ChatProviderItemViewModel provider)
	{
		if (provider.Provider is IChatModelProvider agent)
			agent.Model = chatModels.TryGetValue(provider.Id, out var model) && model.Length > 0 ? model : null;
	}

	static async Task<IReadOnlyList<ChatModelChoice>> ListModelsAsync(IChatSessionProvider provider)
	{
		try {
			return provider is IChatModelProvider agent ? await agent.ListModelsAsync().ConfigureAwait(false) : Array.Empty<ChatModelChoice>();
		} catch (Exception) {
			return Array.Empty<ChatModelChoice>();
		}
	}

	/// <summary>
	/// <see cref="DefaultModelLabel"/>, then the agent's models, then <paramref name="selected"/> when the agent does not
	/// list it (a model the user typed stays selectable).
	/// </summary>
	public static IReadOnlyList<string> ModelItems(IReadOnlyList<ChatModelChoice> list, string selected)
	{
		var items = new List<string> { DefaultModelLabel };
		foreach (var choice in list)
			if (!items.Contains(choice.Id))
				items.Add(choice.Id);
		if (!string.IsNullOrWhiteSpace(selected) && !items.Contains(selected))
			items.Add(selected);
		return items;
	}

	/// <summary>Fills <see cref="ChatModels"/> with the selected agent's list, asking its CLI once.</summary>
	public async Task LoadChatModelsAsync()
	{
		if (SelectedProvider is not { } provider)
			return;
		Task<IReadOnlyList<ChatModelChoice>> loading;
		lock (modelGate) {
			// One query per agent, shared by every caller (the window and the agent switch can ask at the same time).
			if (!modelLists.TryGetValue(provider.Id, out loading!)) {
				loading = ListModelsAsync(provider.Provider);
				modelLists[provider.Id] = loading;
			}
		}
		var list = await loading.ConfigureAwait(false);
		if (!ReferenceEquals(SelectedProvider, provider))
			return;
		ChatModels = new ObservableCollection<string>(ModelItems(list, ChatModel));
		OnPropertyChanged(nameof(ChatModel));
		OnPropertyChanged(nameof(ChatModelDescription));
	}

	public ChatSessionBrowserViewModel(
		IChatProviderRegistry registry,
		Action<string> copyText,
		Func<ChatSessionLaunchInfo, Task> openInTerminal,
		Func<Task<bool>>? canUseProviders = null,
		Func<Task<string?>>? chooseFolder = null)
	{
		this.registry = registry ?? throw new ArgumentNullException(nameof(registry));
		this.copyText = copyText ?? throw new ArgumentNullException(nameof(copyText));
		this.openInTerminal = openInTerminal ?? throw new ArgumentNullException(nameof(openInTerminal));
		this.canUseProviders = canUseProviders;
		this.chooseFolder = chooseFolder;
		registry.ProvidersChanged += RegistryProvidersChanged;
		RefreshCommand = Command(_ => RefreshAsync(), () => !IsBusy && SelectedProvider != null);
		OpenInTerminalCommand = Command(_ => OpenInTerminalAsync(), () => !IsBusy && SelectedSession != null);
		CopyResumeCommand = Command(_ => CopyResumeCommandAsync(), () => !IsBusy && SelectedSession != null);
		NewConversationCommand = Command(_ => NewConversationAsync(), CanCreateConversation);
		NewProjectCommand = Command(_ => NewProjectAsync(), CanCreateProject);
		NewConversationInProjectCommand = Command(
			parameter => parameter is ChatProjectKey project ? StartNewConversationAsync(project.WorkspaceDirectory) : Task.CompletedTask,
			CanCreateConversation);
		SendPromptCommand = Command(_ => SendPromptAsync(), CanSendPrompt);
		CancelCommand = Command(_ => CancelAsync(), () => IsBusy);
		ShowEarlierCommand = Command(_ => ShowEarlierAsync(), () => !IsBusy && HasEarlierMessages);
		CopyTranscriptCommand = Command(_ => CopyTranscriptAsync(), () => allMessages.Count > 0);
		CopyMessageCommand = Command(
			parameter => parameter is ChatMessageRow message ? CopyMessageAsync(message) : Task.CompletedTask,
			() => true);
		OpenFolderCommand = Command(_ => OpenFolderAsync(), CanOpenFolder);
		AllowPermissionCommand = Command(_ => DecidePermissionAsync(ChatPermissionDecision.Allow), () => HasPendingPermission);
		DenyPermissionCommand = Command(_ => DecidePermissionAsync(ChatPermissionDecision.Deny), () => HasPendingPermission);
		LoadProviders();
	}

	public event PropertyChangedEventHandler? PropertyChanged;

	public ObservableCollection<ChatProviderItemViewModel> Providers { get; } = new();
	/// <summary>Every session the provider listed.</summary>
	public ObservableCollection<ChatSessionListItemViewModel> Sessions { get; } = new();
	/// <summary>The sessions that match <see cref="SearchText"/>; the view groups them by <c>Project</c>.</summary>
	public ObservableCollection<ChatSessionListItemViewModel> VisibleSessions { get; } = new();
	/// <summary>The transcript messages shown: the latest page, or the matches while searching.</summary>
	public ObservableCollection<ChatMessageRow> Messages { get; } = new();

	void SetMessages(IReadOnlyList<ChatTranscriptMessage> value)
	{
		if (ReferenceEquals(messages, value))
			return;
		messages = value;
		Messages.Clear();
		foreach (var message in value)
			Messages.Add(new ChatMessageRow(message));
		OnPropertyChanged(nameof(HasEarlierMessages));
		UpdateCommands();
	}
	/// <summary>
	/// The transcript item to keep in view (core:ScrollBehavior.ItemIndex): the first match while searching, the
	/// previously first message after Show Earlier prepended older ones, otherwise the newest; -1 when empty.
	/// </summary>
	public int TranscriptScrollIndex {
		get => transcriptScrollIndex;
		private set {
			if (transcriptScrollIndex == value)
				return;
			transcriptScrollIndex = value;
			OnPropertyChanged(nameof(TranscriptScrollIndex));
		}
	}

	public bool HasEarlierMessages => string.IsNullOrWhiteSpace(TranscriptSearchText) && visibleMessageCount < allMessages.Count;

	public string TranscriptSearchText {
		get => transcriptSearchText;
		set {
			value ??= string.Empty;
			if (string.Equals(transcriptSearchText, value, StringComparison.Ordinal))
				return;
			transcriptSearchText = value;
			OnPropertyChanged(nameof(TranscriptSearchText));
			UpdateVisibleMessages();
			StatusText = MessageStatus();
		}
	}

	public AsyncCommand RefreshCommand { get; }
	public AsyncCommand OpenInTerminalCommand { get; }
	public AsyncCommand CopyResumeCommand { get; }
	public AsyncCommand NewConversationCommand { get; }
	public AsyncCommand NewProjectCommand { get; }
	public AsyncCommand NewConversationInProjectCommand { get; }
	public AsyncCommand SendPromptCommand { get; }
	public AsyncCommand CancelCommand { get; }
	public AsyncCommand ShowEarlierCommand { get; }
	public AsyncCommand CopyTranscriptCommand { get; }
	public AsyncCommand CopyMessageCommand { get; }
	public AsyncCommand OpenFolderCommand { get; }
	public AsyncCommand AllowPermissionCommand { get; }
	public AsyncCommand DenyPermissionCommand { get; }

	public string WorkspaceDirectory {
		get => workspaceDirectory;
		set {
			if (string.IsNullOrWhiteSpace(value) || string.Equals(workspaceDirectory, value, StringComparison.Ordinal))
				return;
			workspaceDirectory = value;
			OnPropertyChanged(nameof(WorkspaceDirectory));
		}
	}

	public ChatProviderItemViewModel? SelectedProvider {
		get => selectedProvider;
		set {
			if (ReferenceEquals(selectedProvider, value))
				return;
			selectedProvider = value;
			if (allProjects && !CanListAllProjects) {
				allProjects = false;
				OnPropertyChanged(nameof(AllProjects));
			}
			OnPropertyChanged(nameof(SelectedProvider));
			OnPropertyChanged(nameof(CanListAllProjects));
			OnPropertyChanged(nameof(ChatModel));
			OnPropertyChanged(nameof(ChatModelDescription));
			_ = LoadChatModelsAsync();
			UpdateCommands();
			UpdateResumeCommand();
			if (!suppressProviderRefresh)
				_ = RefreshAsync();
		}
	}

	public string SearchText {
		get => searchText;
		set {
			value ??= string.Empty;
			if (string.Equals(searchText, value, StringComparison.Ordinal))
				return;
			searchText = value;
			OnPropertyChanged(nameof(SearchText));
			UpdateVisibleSessions();
		}
	}

	public string PromptText {
		get => promptText;
		set {
			value ??= string.Empty;
			if (string.Equals(promptText, value, StringComparison.Ordinal))
				return;
			promptText = value;
			OnPropertyChanged(nameof(PromptText));
			UpdateCommands();
		}
	}

	/// <summary>The assistant text received so far for the running turn, before the transcript reloads.</summary>
	public string StreamingText {
		get => streamingText;
		private set {
			value ??= string.Empty;
			if (string.Equals(streamingText, value, StringComparison.Ordinal))
				return;
			streamingText = value;
			OnPropertyChanged(nameof(StreamingText));
			OnPropertyChanged(nameof(HasLiveResponse));
		}
	}

	/// <summary>Reasoning/thinking text received before the visible answer.</summary>
	public string StreamingReasoning {
		get => streamingReasoning;
		private set {
			value ??= string.Empty;
			if (string.Equals(streamingReasoning, value, StringComparison.Ordinal))
				return;
			streamingReasoning = value;
			OnPropertyChanged(nameof(StreamingReasoning));
			OnPropertyChanged(nameof(HasStreamingReasoning));
			OnPropertyChanged(nameof(HasLiveResponse));
		}
	}

	/// <summary>One line per tool the running turn has reported.</summary>
	public string StreamingActivity {
		get => streamingActivity;
		private set {
			value ??= string.Empty;
			if (string.Equals(streamingActivity, value, StringComparison.Ordinal))
				return;
			streamingActivity = value;
			OnPropertyChanged(nameof(StreamingActivity));
			OnPropertyChanged(nameof(HasStreamingActivity));
			OnPropertyChanged(nameof(HasLiveResponse));
		}
	}

	public bool HasStreamingReasoning => streamingReasoning.Length > 0;
	public bool HasStreamingActivity => streamingActivity.Length > 0;

	public bool IsStreaming {
		get => isStreaming;
		private set {
			if (isStreaming == value)
				return;
			isStreaming = value;
			OnPropertyChanged(nameof(IsStreaming));
			OnPropertyChanged(nameof(HasLiveResponse));
			OnPropertyChanged(nameof(LiveResponseHeader));
		}
	}

	public bool HasLiveResponse => isStreaming
		|| streamingText.Length > 0
		|| streamingReasoning.Length > 0
		|| streamingActivity.Length > 0;
	public string LiveResponseHeader => isStreaming ? "Live reply" : "Incomplete reply";

	/// <summary>The permission the running turn is blocked on, or null when nothing is pending.</summary>
	public ChatPermissionRow? PendingPermission {
		get => pendingPermission;
		private set {
			if (ReferenceEquals(pendingPermission, value))
				return;
			pendingPermission = value;
			OnPropertyChanged(nameof(PendingPermission));
			OnPropertyChanged(nameof(HasPendingPermission));
			UpdateCommands();
		}
	}

	public bool HasPendingPermission => pendingPermission != null;

	public bool CanListAllProjects => SelectedProvider?.Provider.Capabilities.HasFlag(ChatProviderCapabilities.AllProjects) == true;

	public bool AllProjects {
		get => allProjects;
		set {
			if (allProjects == value)
				return;
			allProjects = value;
			OnPropertyChanged(nameof(AllProjects));
			if (!IsBusy)
				_ = RefreshAsync();
		}
	}

	public ChatSessionListItemViewModel? SelectedSessionItem {
		get => selectedSessionItem;
		set {
			if (ReferenceEquals(selectedSessionItem, value))
				return;
			selectedSessionItem = value;
			OnPropertyChanged(nameof(SelectedSessionItem));
			SelectedSession = value?.Session;
		}
	}

	/// <summary>Whether the session history is shown beside the conversation (the tool bar toggles it).</summary>
	public bool ShowSessions {
		get => showSessions;
		set {
			if (showSessions == value)
				return;
			showSessions = value;
			OnPropertyChanged(nameof(ShowSessions));
		}
	}

	/// <summary>The selected session's title, for the transcript header.</summary>
	public string SelectedSessionTitle {
		get => selectedSessionTitle;
		private set {
			if (string.Equals(selectedSessionTitle, value, StringComparison.Ordinal))
				return;
			selectedSessionTitle = value;
			OnPropertyChanged(nameof(SelectedSessionTitle));
		}
	}

	internal ChatSessionSummary? SelectedSession {
		get => selectedSession;
		private set {
			if (ReferenceEquals(selectedSession, value))
				return;
			selectedSession = value;
			SelectedSessionTitle = value?.Title ?? string.Empty;
			ResetLiveResponse();
			PromptText = string.Empty;
			UpdateCommands();
			UpdateResumeCommand();
			if (!suppressSessionLoad)
				_ = LoadSelectedSessionAsync();
		}
	}

	public string? ResumeCommandText {
		get => resumeCommandText;
		private set {
			if (string.Equals(resumeCommandText, value, StringComparison.Ordinal))
				return;
			resumeCommandText = value;
			OnPropertyChanged(nameof(ResumeCommandText));
		}
	}

	public bool IsBusy {
		get => isBusy;
		private set {
			if (isBusy == value)
				return;
			isBusy = value;
			OnPropertyChanged(nameof(IsBusy));
			UpdateCommands();
		}
	}

	public string StatusText {
		get => statusText;
		private set {
			if (string.Equals(statusText, value, StringComparison.Ordinal))
				return;
			statusText = value;
			OnPropertyChanged(nameof(StatusText));
		}
	}

	public async Task CheckProviderAvailabilityAsync()
	{
		foreach (var provider in Providers)
			await provider.CheckAvailabilityAsync().ConfigureAwait(true);
	}

	public void InitializeWorkspace(string directory, string? providerId = null, bool allProjects = false)
	{
		WorkspaceDirectory = directory;
		if (!string.IsNullOrWhiteSpace(providerId)) {
			var provider = Providers.FirstOrDefault(item => string.Equals(item.Provider.Id, providerId, StringComparison.Ordinal));
			if (provider != null) {
				suppressProviderRefresh = true;
				try { SelectedProvider = provider; } finally { suppressProviderRefresh = false; }
			}
		}
		if (allProjects && CanListAllProjects) {
			this.allProjects = true;
			OnPropertyChanged(nameof(AllProjects));
		}
		_ = RefreshAsync();
	}

	public async Task RefreshAsync()
	{
		var provider = SelectedProvider?.Provider;
		if (provider == null) {
			StatusText = "No chat provider is selected.";
			return;
		}
		if (canUseProviders != null && !await canUseProviders().ConfigureAwait(true)) {
			StatusText = "Chat providers are disabled in Restricted Mode. Use Tools > Workspace Trust to trust this workspace.";
			return;
		}

		var previousSessionId = SelectedSession?.Reference.SessionId;
		var version = BeginOperation();
		IsBusy = true;
		Sessions.Clear();
		VisibleSessions.Clear();
		allMessages = Array.Empty<ChatTranscriptMessage>();
		visibleMessageCount = 0;
		SetMessages(Array.Empty<ChatTranscriptMessage>());
		suppressSessionLoad = true;
		SelectedSessionItem = null;
		suppressSessionLoad = false;
		StatusText = "Loading sessions...";
		try {
			if (!provider.Capabilities.HasFlag(ChatProviderCapabilities.ListSessions))
				throw new InvalidOperationException($"{provider.DisplayName} does not support listing sessions.");
			if (!await provider.IsAvailableAsync(operationSource!.Token).ConfigureAwait(true))
				throw new ChatProviderUnavailableException(provider.InstallHint);
			var sessions = await provider.ListSessionsAsync(
				new ChatSessionQuery(WorkspaceDirectory, AllProjects && CanListAllProjects),
				operationSource!.Token).ConfigureAwait(true);
			if (version != requestVersion)
				return;
			var projects = new Dictionary<string, ChatProjectKey>(StringComparer.Ordinal);
			foreach (var session in sessions) {
				var project = ChatProjectKey.From(session.Reference);
				if (!projects.TryGetValue(project.Id, out var shared))
					projects.Add(project.Id, shared = project);
				Sessions.Add(new ChatSessionListItemViewModel(session, shared));
			}
			UpdateVisibleSessions();
			StatusText = sessions.Count == 0 ? "No local sessions were found for this workspace." : $"{sessions.Count} local session(s).";
			if (Sessions.Count > 0) {
				suppressSessionLoad = true;
				SelectedSessionItem = Sessions.FirstOrDefault(item => string.Equals(item.Session.Reference.SessionId, previousSessionId, StringComparison.Ordinal))
					?? Sessions[0];
				suppressSessionLoad = false;
			}
		} catch (OperationCanceledException) {
		} catch (Exception ex) {
			if (version == requestVersion)
				StatusText = ex.Message;
		} finally {
			if (version == requestVersion)
				IsBusy = false;
		}

		if (SelectedSession != null)
			await LoadSelectedSessionAsync().ConfigureAwait(true);
	}

	async Task LoadSelectedSessionAsync()
	{
		var provider = SelectedProvider?.Provider;
		var session = SelectedSession;
		if (provider == null || session == null)
			return;
		if (!provider.Capabilities.HasFlag(ChatProviderCapabilities.LoadTranscript)) {
			StatusText = $"{provider.DisplayName} does not support loading transcripts.";
			return;
		}

		var version = BeginOperation();
		IsBusy = true;
		allMessages = Array.Empty<ChatTranscriptMessage>();
		visibleMessageCount = 0;
		SetMessages(Array.Empty<ChatTranscriptMessage>());
		StatusText = "Loading transcript...";
		try {
			var transcript = await provider.LoadTranscriptAsync(session.Reference, operationSource!.Token).ConfigureAwait(true);
			if (version != requestVersion)
				return;
			allMessages = transcript.Messages;
			visibleMessageCount = Math.Min(MessagePageSize, allMessages.Count);
			UpdateVisibleMessages();
			StatusText = MessageStatus();
		} catch (OperationCanceledException) {
		} catch (Exception ex) {
			if (version == requestVersion)
				StatusText = ex.Message;
		} finally {
			if (version == requestVersion)
				IsBusy = false;
		}
	}

	async Task OpenInTerminalAsync()
	{
		var provider = SelectedProvider?.Provider;
		var session = SelectedSession;
		if (provider == null || session == null)
			return;
		try {
			if (!provider.Capabilities.HasFlag(ChatProviderCapabilities.ResumeInTerminal))
				throw new InvalidOperationException($"{provider.DisplayName} does not support opening a session in the terminal.");
			var launch = provider.CreateLaunchInfo(session.Reference) with {
				Title = provider.DisplayName + " — " + session.Title,
			};
			ResumeCommandText = ChatCommandLine.Format(launch);
			await openInTerminal(launch).ConfigureAwait(true);
			StatusText = "Opened " + session.Title + " in Terminal.";
		} catch (Exception ex) {
			StatusText = ex.Message;
		}
	}

	Task CopyResumeCommandAsync()
	{
		if (string.IsNullOrWhiteSpace(ResumeCommandText)) {
			StatusText = "No resume command is available.";
			return Task.CompletedTask;
		}
		copyText(ResumeCommandText);
		StatusText = "Resume command copied to the clipboard.";
		return Task.CompletedTask;
	}

	bool CanOpenFolder()
	{
		var directory = SelectedSession?.Reference.WorkspaceDirectory ?? WorkspaceDirectory;
		return !IsBusy && !string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory);
	}

	Task OpenFolderAsync()
	{
		var directory = SelectedSession?.Reference.WorkspaceDirectory ?? WorkspaceDirectory;
		if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) {
			StatusText = "The project folder does not exist.";
			return Task.CompletedTask;
		}
		try {
			Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
			StatusText = "Opened " + directory + ".";
		} catch (Exception ex) {
			StatusText = ex.Message;
		}
		return Task.CompletedTask;
	}

	bool CanCreateConversation()
	{
		var provider = SelectedProvider?.Provider;
		return !IsBusy && provider != null && provider.Capabilities.HasFlag(ChatProviderCapabilities.NewSession);
	}

	bool CanCreateProject()
		=> CanCreateConversation() && chooseFolder != null;

	bool CanSendPrompt()
	{
		var provider = SelectedProvider?.Provider;
		return !IsBusy
			&& SelectedSession != null
			&& provider != null
			&& provider.Capabilities.HasFlag(ChatProviderCapabilities.SendPrompt)
			&& !string.IsNullOrWhiteSpace(PromptText);
	}

	internal async Task SendPromptAsync()
	{
		var provider = SelectedProvider?.Provider;
		var session = SelectedSession;
		var prompt = PromptText;
		if (provider == null || session == null || string.IsNullOrWhiteSpace(prompt))
			return;
		if (canUseProviders != null && !await canUseProviders().ConfigureAwait(true)) {
			StatusText = "Chat providers are disabled in Restricted Mode. Use Tools > Workspace Trust to trust this workspace.";
			return;
		}

		var version = BeginOperation();
		IsBusy = true;
		if (provider is IChatStreamingSessionProvider streaming) {
			await StreamPromptAsync(streaming, session, prompt, version).ConfigureAwait(true);
			return;
		}

		StatusText = "Sending prompt...";
		var sent = false;
		try {
			await provider.SendPromptAsync(session.Reference, prompt, operationSource!.Token).ConfigureAwait(true);
			if (version != requestVersion)
				return;
			sent = true;
			PromptText = string.Empty;
			StatusText = "Prompt sent. Refreshing transcript...";
		} catch (OperationCanceledException) {
			if (version == requestVersion)
				StatusText = "Prompt cancelled.";
			return;
		} catch (Exception ex) {
			if (version == requestVersion)
				StatusText = ex.Message;
			return;
		} finally {
			if (version == requestVersion)
				IsBusy = false;
		}

		if (sent && SelectedSession?.Reference.SessionId == session.Reference.SessionId)
			await RefreshAsync().ConfigureAwait(true);
	}

	async Task StreamPromptAsync(
		IChatStreamingSessionProvider provider,
		ChatSessionSummary session,
		string prompt,
		int version)
	{
		StreamingText = string.Empty;
		StreamingReasoning = string.Empty;
		StreamingActivity = string.Empty;
		liveTools.Clear();
		IsStreaming = true;
		StatusText = "Waiting for the first reply...";
		try {
			await foreach (var item in provider.StreamPromptAsync(session.Reference, prompt, HandlePermissionRequestAsync, operationSource!.Token).ConfigureAwait(true)) {
				if (version != requestVersion)
					return;
				switch (item.Kind) {
					case ChatStreamEventKind.AssistantDelta:
						if (!string.IsNullOrEmpty(item.Text)) {
							StreamingText += item.Text;
							StatusText = "Receiving reply...";
						}
						break;
					case ChatStreamEventKind.ReasoningDelta:
						if (!string.IsNullOrEmpty(item.Text)) {
							StreamingReasoning += item.Text;
							StatusText = "Thinking...";
						}
						break;
					case ChatStreamEventKind.ToolCall:
						if (item.ToolCall is { } tool) {
							var key = string.IsNullOrEmpty(tool.Id) ? tool.Name : tool.Id;
							liveTools[key] = tool;
							StreamingActivity = string.Join(
								Environment.NewLine,
								liveTools.Values.Select(value => value.Name + " — " + value.Status));
							StatusText = "Running " + tool.Name + " (" + tool.Status + ")...";
						}
						break;
					case ChatStreamEventKind.Completed:
						StatusText = "Reply complete. Refreshing transcript...";
						break;
				}
				if (item.Kind == ChatStreamEventKind.Completed)
					break;
			}
		} catch (OperationCanceledException) {
			if (version == requestVersion)
				StatusText = "Prompt cancelled.";
			return;
		} catch (Exception ex) {
			if (version == requestVersion)
				StatusText = ex.Message;
			return;
		} finally {
			if (version == requestVersion) {
				IsStreaming = false;
				IsBusy = false;
			}
		}

		if (version != requestVersion)
			return;
		PromptText = string.Empty;
		ResetLiveResponse();
		if (SelectedSession?.Reference.SessionId == session.Reference.SessionId)
			await RefreshAsync().ConfigureAwait(true);
	}

	/// <summary>
	/// Called by a provider when the CLI is blocked on a permission prompt. The provider may
	/// raise it off the UI thread, so hop to the captured UI context before touching state.
	/// </summary>
	async Task<ChatPermissionDecision> HandlePermissionRequestAsync(
		ChatPermissionRequest request,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		if (uiContext == null || SynchronizationContext.Current == uiContext)
			return await ShowPermissionRequestAsync(request, cancellationToken).ConfigureAwait(true);

		var completion = new TaskCompletionSource<ChatPermissionDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
		uiContext.Post(async _ => {
			try {
				completion.TrySetResult(await ShowPermissionRequestAsync(request, cancellationToken).ConfigureAwait(true));
			} catch (Exception ex) {
				completion.TrySetException(ex);
			}
		}, null);
		return await completion.Task.ConfigureAwait(false);
	}

	async Task<ChatPermissionDecision> ShowPermissionRequestAsync(
		ChatPermissionRequest request,
		CancellationToken cancellationToken)
	{
		if (cancellationToken.IsCancellationRequested)
			return ChatPermissionDecision.Deny;

		var completion = new TaskCompletionSource<ChatPermissionDecision>();
		// Only one approval can be pending; a second request refuses the first rather than
		// leaving it waiting forever.
		permissionCompletion?.TrySetResult(ChatPermissionDecision.Deny);
		permissionCompletion = completion;
		PendingPermission = new ChatPermissionRow(request);
		StatusText = request.Kind == ChatPermissionKind.Command
			? "The agent is waiting for permission to run a command."
			: "The agent is waiting for permission to change files.";
		try {
			using var registration = cancellationToken.Register(() => completion.TrySetResult(ChatPermissionDecision.Deny));
			var decision = await completion.Task.ConfigureAwait(true);
			StatusText = decision == ChatPermissionDecision.Allow
				? "Permission granted. Continuing..."
				: "Permission denied. Continuing...";
			return decision;
		} finally {
			if (ReferenceEquals(permissionCompletion, completion))
				permissionCompletion = null;
			PendingPermission = null;
		}
	}

	internal Task AllowPermissionAsync() => DecidePermissionAsync(ChatPermissionDecision.Allow);

	internal Task DenyPermissionAsync() => DecidePermissionAsync(ChatPermissionDecision.Deny);

	Task DecidePermissionAsync(ChatPermissionDecision decision)
	{
		permissionCompletion?.TrySetResult(decision);
		return Task.CompletedTask;
	}

	void ResetLiveResponse()
	{
		IsStreaming = false;
		permissionCompletion?.TrySetResult(ChatPermissionDecision.Deny);
		permissionCompletion = null;
		PendingPermission = null;
		StreamingText = string.Empty;
		StreamingReasoning = string.Empty;
		StreamingActivity = string.Empty;
		liveTools.Clear();
	}

	Task CancelAsync()
	{
		permissionCompletion?.TrySetResult(ChatPermissionDecision.Deny);
		operationSource?.Cancel();
		StatusText = "Cancelling...";
		return Task.CompletedTask;
	}

	internal Task CopyTranscriptAsync()
	{
		copyText(FormatTranscript(allMessages));
		StatusText = "Transcript copied to the clipboard.";
		return Task.CompletedTask;
	}

	internal Task CopyMessageAsync(ChatMessageRow message)
	{
		if (message == null)
			return Task.CompletedTask;
		copyText(FormatTranscript(new[] { message.Message }));
		StatusText = "Message copied to the clipboard.";
		return Task.CompletedTask;
	}

	internal static string FormatTranscript(IReadOnlyList<ChatTranscriptMessage> messages)
	{
		var builder = new StringBuilder();
		foreach (var message in messages) {
			builder.Append("### ").Append(message.Role).AppendLine();
			if (message.Timestamp is { } timestamp)
				builder.Append('_').Append(timestamp.ToString("g")).AppendLine("_");
			if (!string.IsNullOrWhiteSpace(message.Text))
				builder.AppendLine(message.Text);
			if (message.ToolCalls != null) {
				foreach (var tool in message.ToolCalls) {
					builder.Append("**Tool: ").Append(tool.Name).Append("** (`").Append(tool.Status).AppendLine("`)");
					AppendCode(builder, tool.Input);
					AppendCode(builder, tool.Output);
				}
			}
			builder.AppendLine();
		}
		return builder.ToString().TrimEnd();
	}

	static void AppendCode(StringBuilder builder, string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
			return;
		builder.AppendLine("```");
		builder.AppendLine(text);
		builder.AppendLine("```");
	}

	internal Task ShowEarlierAsync()
	{
		if (!HasEarlierMessages)
			return Task.CompletedTask;
		visibleMessageCount = Math.Min(allMessages.Count, visibleMessageCount + MessagePageSize);
		UpdateVisibleMessages();
		StatusText = MessageStatus();
		return Task.CompletedTask;
	}

	void UpdateVisibleMessages()
	{
		ChatTranscriptMessage? previousFirst = messages.Count > 0 ? messages[0] : null;
		if (!string.IsNullOrWhiteSpace(TranscriptSearchText)) {
			SetMessages(allMessages.Where(MatchesTranscriptSearch).ToArray());
			TranscriptScrollIndex = messages.Count > 0 ? 0 : -1;
			return;
		}
		SetMessages(visibleMessageCount >= allMessages.Count
			? allMessages
			: allMessages.Skip(allMessages.Count - visibleMessageCount).ToArray());
		// Show Earlier prepends messages: keep the previously first one in view instead of jumping to the newest.
		int anchor = previousFirst == null ? -1 : IndexOf(messages, previousFirst);
		TranscriptScrollIndex = anchor > 0 ? anchor : messages.Count - 1;
	}

	static int IndexOf(IReadOnlyList<ChatTranscriptMessage> list, ChatTranscriptMessage item)
	{
		for (int i = 0; i < list.Count; i++) {
			if (ReferenceEquals(list[i], item))
				return i;
		}
		return -1;
	}

	bool MatchesTranscriptSearch(ChatTranscriptMessage message)
	{
		if (Contains(message.Text, TranscriptSearchText) || Contains(message.Role.ToString(), TranscriptSearchText))
			return true;
		if (message.ToolCalls == null)
			return false;
		return message.ToolCalls.Any(tool =>
			Contains(tool.Name, TranscriptSearchText)
			|| Contains(tool.Status, TranscriptSearchText)
			|| Contains(tool.Input, TranscriptSearchText)
			|| Contains(tool.Output, TranscriptSearchText));
	}

	string MessageStatus()
	{
		if (!string.IsNullOrWhiteSpace(TranscriptSearchText))
			return $"{messages.Count} matching message(s).";
		return visibleMessageCount >= allMessages.Count
			? $"{allMessages.Count} message(s)."
			: $"Showing latest {visibleMessageCount} of {allMessages.Count} messages.";
	}

	async Task NewConversationAsync()
	{
		var workspace = SelectedSession?.Reference.WorkspaceDirectory;
		if (string.IsNullOrWhiteSpace(workspace))
			workspace = WorkspaceDirectory;
		await StartNewConversationAsync(workspace).ConfigureAwait(true);
	}

	async Task NewProjectAsync()
	{
		if (chooseFolder == null)
			return;
		var directory = await chooseFolder().ConfigureAwait(true);
		if (string.IsNullOrWhiteSpace(directory))
			return;
		await UseProjectFolderAsync(directory).ConfigureAwait(true);
	}

	internal async Task UseProjectFolderAsync(string directory)
	{
		if (string.IsNullOrWhiteSpace(directory))
			return;
		try {
			Directory.CreateDirectory(directory);
		} catch (Exception ex) {
			StatusText = "Could not use the project folder: " + ex.Message;
			return;
		}

		WorkspaceDirectory = directory;
		if (allProjects) {
			allProjects = false;
			OnPropertyChanged(nameof(AllProjects));
		}
		await StartNewConversationAsync(directory).ConfigureAwait(true);
	}

	internal async Task StartNewConversationAsync(string workspaceDirectory)
	{
		var provider = SelectedProvider?.Provider;
		if (provider == null) {
			StatusText = "Select a provider before starting a conversation.";
			return;
		}
		if (!provider.Capabilities.HasFlag(ChatProviderCapabilities.NewSession)) {
			StatusText = $"{provider.DisplayName} cannot start a new conversation.";
			return;
		}
		try {
			var launch = provider.CreateNewSessionLaunchInfo(workspaceDirectory);
			await openInTerminal(launch).ConfigureAwait(true);
			StatusText = $"Started a new {provider.DisplayName} conversation in {workspaceDirectory}.";
		} catch (Exception ex) {
			StatusText = ex.Message;
		}
	}

	void UpdateVisibleSessions()
	{
		// VisibleSessions stays an ordered subset of Sessions: insert and remove in place, so a session that stays
		// visible keeps its selection while the search text changes.
		int visible = 0;
		foreach (var session in Sessions) {
			bool shown = visible < VisibleSessions.Count && ReferenceEquals(VisibleSessions[visible], session);
			if (MatchesSearch(session)) {
				if (!shown)
					VisibleSessions.Insert(visible, session);
				visible++;
			} else if (shown) {
				VisibleSessions.RemoveAt(visible);
			}
		}
	}

	bool MatchesSearch(ChatSessionListItemViewModel session)
	{
		if (string.IsNullOrWhiteSpace(SearchText))
			return true;
		return Contains(session.Title, SearchText)
			|| Contains(session.Project.DisplayName, SearchText)
			|| Contains(session.Project.WorkspaceDirectory, SearchText)
			|| Contains(session.Session.Reference.SessionId, SearchText);
	}

	static bool Contains(string? value, string search)
		=> !string.IsNullOrEmpty(value) && value.Contains(search, StringComparison.OrdinalIgnoreCase);

	void LoadProviders()
	{
		suppressProviderRefresh = true;
		try {
			Providers.Clear();
			foreach (var provider in registry.Providers)
				Providers.Add(new ChatProviderItemViewModel(provider));
			if (SelectedProvider == null && Providers.Count > 0)
				SelectedProvider = Providers[0];
		} finally {
			suppressProviderRefresh = false;
		}
	}

	void RegistryProvidersChanged(object? sender, EventArgs e) => LoadProviders();

	void UpdateResumeCommand()
	{
		var provider = SelectedProvider?.Provider;
		var session = SelectedSession;
		try {
			ResumeCommandText = provider == null || session == null
				? null
				: ChatCommandLine.Format(provider.CreateLaunchInfo(session.Reference));
		} catch (Exception) {
			ResumeCommandText = null;
		}
	}

	int BeginOperation()
	{
		operationSource?.Cancel();
		operationSource?.Dispose();
		operationSource = new CancellationTokenSource();
		return ++requestVersion;
	}

	public void Dispose()
	{
		registry.ProvidersChanged -= RegistryProvidersChanged;
		permissionCompletion?.TrySetResult(ChatPermissionDecision.Deny);
		permissionCompletion = null;
		pendingPermission = null;
		operationSource?.Cancel();
		operationSource?.Dispose();
		operationSource = null;
	}

	AsyncCommand Command(Func<object?, Task> execute, Func<bool> canExecute)
	{
		var command = new AsyncCommand((parameter, _) => execute(parameter));
		command.Faulted += ex => StatusText = ex.Message;
		command.CanExecute = canExecute();
		commands.Add((command, canExecute));
		return command;
	}

	/// <summary>Recomputes every command's CanExecute after the state its predicate reads has changed.</summary>
	void UpdateCommands()
	{
		foreach (var (command, canExecute) in commands)
			command.CanExecute = canExecute();
	}

	void OnPropertyChanged(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
