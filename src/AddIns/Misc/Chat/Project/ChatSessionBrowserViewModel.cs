using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Chat.Providers;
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

/// <summary>A message that waits while the agent works: in the queue, or handed to the agent but not read yet.</summary>
public sealed class ChatPendingRow : INotifyPropertyChanged
{
	internal ChatPendingRow(string sessionId, string text, bool isSteering = false)
	{
		SessionId = sessionId;
		Text = text;
		IsSteering = isSteering;
	}

	public event PropertyChangedEventHandler? PropertyChanged;

	internal string SessionId { get; }
	public string Text { get; }
	public bool IsSteering { get; }
	/// <summary>A message the agent has cannot be taken back.</summary>
	public bool IsQueued => !IsSteering;
	public string StateText => ChatStrings.Text(IsSteering ? "Steering" : "Queued");

	/// <summary>Shows <see cref="StateText"/> again after a UI language switch.</summary>
	internal void Relocalize() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StateText)));
}

/// <summary>What happens with a message that is sent while the agent works.</summary>
public enum ChatSubmitMode
{
	/// <summary>The agent reads it after the tool it is running, within the same reply.</summary>
	Steer,
	/// <summary>It is sent when the reply is complete.</summary>
	Queue,
	/// <summary>The reply is stopped and the message sent at once.</summary>
	StopAndSend,
}

/// <summary>A model in the Chat window's list; an empty id is the agent's own default.</summary>
public sealed record ChatModelRow(string Id, string Name, string Description) : INotifyPropertyChanged
{
	public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
}

/// <summary>A reasoning effort to pick; an empty id is the model's own default.</summary>
public sealed record ChatEffortRow(string Id, string Name) : INotifyPropertyChanged
{
	public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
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
	/// <summary>Two letters for the agent's badge. Not the vendors' logos: those need their permission.</summary>
	public string Badge => Id switch {
		"claude-code" => "CC",
		"codex" => "CX",
		"opencode" => "OC",
		_ when (Provider as AcpSessionProvider)?.Badge is { } badge => badge,
		_ => DisplayName.Length > 2 ? DisplayName[..2].ToUpperInvariant() : DisplayName.ToUpperInvariant(),
	};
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
	public string AvailabilityText => IsAvailable == false ? ChatStrings.Text("NotInstalled") : string.Empty;

	/// <summary>Shows <see cref="AvailabilityText"/> again after a UI language switch.</summary>
	internal void Relocalize() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AvailabilityText)));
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
	// An agent may ask for several permissions at once; the window shows one after the other.
	readonly SemaphoreSlim permissionTurn = new(1, 1);
	int permissionRound;
	ChatPermissionRow? pendingPermission;
	readonly List<(AsyncCommand Command, Func<bool> CanExecute)> commands = new();
	int requestVersion;
	readonly List<ChatPendingRow> pendingRows = new();
	ObservableCollection<ChatPendingRow> pending = new();
	// The session whose reply is running, from its prompt to the end of its queue.
	volatile string? runningSessionId;
	// The session the window last showed: a refresh selects none in between.
	string? shownSessionId;
	// Whether the next queued message follows although the reply was stopped.
	volatile bool goOnAfterStop;
	// Whether the last reply ended by itself; after a stop or an error the queue waits for the user.
	volatile bool lastReplyComplete = true;
	volatile bool separateText;
	bool queueByDefault;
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
	string statusText = ChatStrings.Text("Status.ChooseProvider");
	// How the status line was written, when it is one of Chat's texts: read again after a UI language switch.
	Func<string>? statusSource = () => ChatStrings.Text("Status.ChooseProvider");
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
	public static string DefaultModelLabel => ChatStrings.Text("DefaultModel");

	readonly Dictionary<string, string> chatModels = new(StringComparer.Ordinal);
	readonly object modelGate = new();
	readonly Dictionary<string, Task<IReadOnlyList<ChatModelChoice>>> modelLists = new(StringComparer.Ordinal);
	readonly Dictionary<string, string> chatEfforts = new(StringComparer.Ordinal);
	readonly HashSet<string> fastAgents = new(StringComparer.Ordinal);
	readonly HashSet<string> expandedModels = new(StringComparer.Ordinal);
	ObservableCollection<ChatModelRow> chatModelRows = new() { new ChatModelRow(string.Empty, DefaultModelLabel, string.Empty) };
	ObservableCollection<ChatEffortRow> chatEffortRows = new();
	string modelFilter = string.Empty;

	/// <summary>
	/// The selected agent's models, see <see cref="ModelRows"/>. Replaced as a whole (one change for the IDE to mirror, not
	/// one per model: OpenCode can list hundreds). An ObservableCollection, the list type the Remote UI mirror understands;
	/// it is never changed after it is set.
	/// </summary>
	public ObservableCollection<ChatModelRow> ChatModels {
		get => chatModelRows;
		private set {
			chatModelRows = value;
			OnPropertyChanged(nameof(ChatModels));
		}
	}

	/// <summary>The efforts the picked model takes, after its default; empty when there is nothing to pick.</summary>
	public ObservableCollection<ChatEffortRow> ChatEfforts {
		get => chatEffortRows;
		private set {
			chatEffortRows = value;
			OnPropertyChanged(nameof(ChatEfforts));
			OnPropertyChanged(nameof(HasEfforts));
		}
	}

	public bool HasEfforts => ChatEfforts.Count > 0;

	/// <summary>
	/// The model the selected agent chats with, as its CLI names it;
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
			RaiseModelChanged();
		}
	}

	/// <summary>The entry of <see cref="ChatModels"/> for <see cref="ChatModel"/>.</summary>
	public ChatModelRow? SelectedModel {
		get => ChatModels.FirstOrDefault(row => row.Id == ModelId);
		set {
			// The list sets null while its items are replaced.
			if (value != null)
				ChatModel = value.Id;
		}
	}

	string ModelId => ChatModel == DefaultModelLabel ? string.Empty : ChatModel;

	/// <summary>What is known about the picked model, or about the default one when the CLI says which that is.</summary>
	ChatModelChoice? Choice => ListedModels().FirstOrDefault(choice => ModelId.Length == 0 ? choice.IsDefault : choice.Id == ModelId);

	/// <summary>The picked model as the prompt box shows it.</summary>
	public string ChatModelName => ModelId.Length == 0 ? DefaultModelLabel : Choice?.Name ?? ChatModel;

	/// <summary>The picked effort of the selected agent, when the picked model takes it; empty for the model's own.</summary>
	public string ChatEffort {
		get => SelectedProvider != null && chatEfforts.TryGetValue(SelectedProvider.Id, out var effort) && (Choice == null ? ModelId.Length > 0 : Choice.Efforts.Contains(effort)) ? effort : string.Empty;
		set {
			if (SelectedProvider is not { } provider || ChatEffort == value)
				return;
			chatEfforts[provider.Id] = value;
			ApplyModel(provider);
			OnPropertyChanged(nameof(ChatEffort));
			OnPropertyChanged(nameof(SelectedEffort));
			OnPropertyChanged(nameof(ChatEffortName));
		}
	}

	public ChatEffortRow? SelectedEffort {
		get => ChatEfforts.FirstOrDefault(row => row.Id == ChatEffort);
		set {
			if (value != null)
				ChatEffort = value.Id;
		}
	}

	public string ChatEffortName => ChatEffort.Length == 0 ? string.Empty : ChatModelNames.Effort(ChatEffort);

	/// <summary>Whether the selected agent uses the fast mode of the picked model, when that has one.</summary>
	public bool ChatFast {
		get => HasFastMode && SelectedProvider != null && fastAgents.Contains(SelectedProvider.Id);
		set {
			if (SelectedProvider is not { } provider || !HasFastMode || ChatFast == value)
				return;
			if (value)
				fastAgents.Add(provider.Id);
			else
				fastAgents.Remove(provider.Id);
			ApplyModel(provider);
			OnPropertyChanged(nameof(ChatFast));
		}
	}

	// The default model is the agent's to choose, and so is its speed.
	public bool HasFastMode => ModelId.Length > 0 && Choice?.FastDescription != null;
	public string FastDescription => Choice?.FastDescription ?? string.Empty;

	/// <summary>Whether some models are left out of the list; <see cref="ShowAllModelsCommand"/> adds them.</summary>
	public bool HasMoreModels => SelectedProvider != null && !expandedModels.Contains(SelectedProvider.Id) && ListedModels().Any(choice => !choice.IsCommon);

	/// <summary>Whether the list is long enough to need <see cref="ModelFilter"/>.</summary>
	public bool CanFilterModels => !HasMoreModels && ListedModels().Count > 20;

	public string ModelFilter {
		get => modelFilter;
		set {
			value ??= string.Empty;
			if (modelFilter == value)
				return;
			modelFilter = value;
			OnPropertyChanged(nameof(ModelFilter));
			ShowModels();
		}
	}

	IReadOnlyList<ChatModelChoice> ListedModels()
	{
		lock (modelGate)
			return SelectedProvider is { } provider && modelLists.TryGetValue(provider.Id, out var list) && list.IsCompletedSuccessfully
				? list.Result
				: Array.Empty<ChatModelChoice>();
	}

	Task ShowAllModelsAsync()
	{
		if (SelectedProvider is { } provider)
			expandedModels.Add(provider.Id);
		ShowModels();
		return Task.CompletedTask;
	}

	void ShowModels()
	{
		if (SelectedProvider is { } provider) {
			ChatModels = new ObservableCollection<ChatModelRow>(ModelRows(ListedModels(), ModelId, expandedModels.Contains(provider.Id), CanFilterModels ? ModelFilter : string.Empty));
			ApplyModel(provider);
		}
		RaiseModelChanged();
	}

	void RaiseModelChanged()
	{
		var efforts = Choice?.Efforts ?? Array.Empty<string>();
		// OpenCode takes an effort only together with a model.
		if (ModelId.Length == 0 && Choice == null)
			efforts = Array.Empty<string>();
		var rows = efforts.Select(effort => new ChatEffortRow(effort, ChatModelNames.Effort(effort))).ToList();
		if (rows.Count > 0)
			rows.Insert(0, new ChatEffortRow(string.Empty, Choice?.DefaultEffort is { } own ? ChatStrings.Format("Effort.DefaultOf", ChatModelNames.Effort(own)) : ChatStrings.Text("Effort.Default")));
		if (!rows.SequenceEqual(ChatEfforts))
			ChatEfforts = new ObservableCollection<ChatEffortRow>(rows);
		foreach (string name in new[] {
			nameof(ChatModel), nameof(SelectedModel), nameof(ChatModelName), nameof(ChatModelDescription), nameof(SelectedEffort), nameof(ChatEffortName),
			nameof(HasFastMode), nameof(FastDescription), nameof(ChatFast), nameof(HasMoreModels), nameof(CanFilterModels),
		})
			OnPropertyChanged(name);
	}

	/// <summary>The agent's own description of the chosen model, when its CLI gives one.</summary>
	public string ChatModelDescription => ModelId.Length == 0
		? ChatStrings.Text("DefaultModel.Description")
		: Choice?.Description is { Length: > 0 } description ? ChatModelName + ": " + description : ChatModel;

	/// <summary>The saved chat models, by agent id, as the tool window read them from the settings.</summary>
	public void InitializeChatModels(IReadOnlyDictionary<string, string> models, IReadOnlyDictionary<string, string>? efforts = null, IEnumerable<string>? fast = null)
	{
		foreach (var (id, effort) in efforts ?? new Dictionary<string, string>())
			if (!string.IsNullOrWhiteSpace(effort))
				chatEfforts[id] = effort.Trim();
		fastAgents.UnionWith(fast ?? Array.Empty<string>());
		foreach (var (id, model) in models)
			chatModels[id] = model?.Trim() ?? string.Empty;
		foreach (var provider in Providers)
			ApplyModel(provider);
		RaiseModelChanged();
	}

	void ApplyModel(ChatProviderItemViewModel provider)
	{
		if (provider.Provider is IChatModelProvider agent) {
			agent.Model = chatModels.TryGetValue(provider.Id, out var model) && model.Length > 0 ? model : null;
			string? effort = chatEfforts.TryGetValue(provider.Id, out var picked) && picked.Length > 0 ? picked : null;
			bool fast = agent.Model != null && fastAgents.Contains(provider.Id);
			IReadOnlyList<ChatModelChoice>? list;
			lock (modelGate)
				list = modelLists.TryGetValue(provider.Id, out var loading) && loading.IsCompletedSuccessfully ? loading.Result : null;
			// Once the list is there, only what the model takes.
			if (list?.FirstOrDefault(choice => agent.Model == null ? choice.IsDefault : choice.Id == agent.Model) is { } known) {
				effort = effort != null && known.Efforts.Contains(effort) ? effort : agent.Model == null ? null : known.DefaultEffort;
				fast &= known.FastDescription != null;
			} else if (list != null && agent.Model == null) {
				// Nobody knows what the agent's default takes, and the window offers no effort for it.
				effort = null;
			}
			agent.Effort = effort;
			agent.Fast = fast;
		}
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
	/// The agent's default, then its common models (or, with <paramref name="all"/>, all of them) whose name or description
	/// contains <paramref name="filter"/>, and the picked one in any case.
	/// </summary>
	public static IReadOnlyList<ChatModelRow> ModelRows(IReadOnlyList<ChatModelChoice> list, string selected, bool all = false, string filter = "")
	{
		var rows = new List<ChatModelRow> { new(string.Empty, DefaultModelLabel, list.FirstOrDefault(choice => choice.IsDefault)?.Name ?? ChatStrings.Text("ChosenByAgent")) };
		foreach (var choice in list) {
			bool matches = (choice.Name + " " + choice.Description).Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase);
			if (choice.Id == selected || (all || choice.IsCommon) && matches)
				rows.Add(new ChatModelRow(choice.Id, choice.Name, choice.Description ?? string.Empty));
		}
		if (selected.Length > 0 && rows.All(row => row.Id != selected))
			rows.Add(new ChatModelRow(selected, selected, string.Empty));
		return rows;
	}

	/// <summary>
	/// <see cref="DefaultModelLabel"/>, then the ids of the agent's models, then <paramref name="selected"/> when the agent
	/// does not list it: the options page, where an id can be typed.
	/// </summary>
	public static IReadOnlyList<string> ModelItems(IReadOnlyList<ChatModelChoice> list, string selected)
		=> new[] { DefaultModelLabel }.Concat(list.Select(choice => choice.Id)).Concat(string.IsNullOrWhiteSpace(selected) ? Array.Empty<string>() : new[] { selected })
			.Distinct(StringComparer.Ordinal).ToArray();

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
		await loading.ConfigureAwait(true);
		if (ReferenceEquals(SelectedProvider, provider))
			ShowModels();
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
		ShowAllModelsCommand = Command(_ => ShowAllModelsAsync(), () => true);
		// A command runs once at a time; a reply must not keep the next message from being sent.
		SendPromptCommand = Command(_ => Start(SendPromptAsync()), CanSendPrompt);
		SteerCommand = Command(_ => Start(SubmitAsync(ChatSubmitMode.Steer)), () => IsRunning && CanSendPrompt());
		QueueCommand = Command(_ => Start(SubmitAsync(ChatSubmitMode.Queue)), () => IsRunning && CanSendPrompt());
		StopAndSendCommand = Command(_ => Start(SubmitAsync(ChatSubmitMode.StopAndSend)), () => IsRunning && CanSendPrompt());
		SendPendingCommand = Command(parameter => Start(parameter is ChatPendingRow row ? SendPendingAsync(row) : Task.CompletedTask), () => true);
		EditPendingCommand = Command(parameter => {
			if (parameter is ChatPendingRow row && RemovePending(row))
				PromptText = PromptText.Length == 0 ? row.Text : PromptText + Environment.NewLine + row.Text;
			return Task.CompletedTask;
		}, () => true);
		RemovePendingCommand = Command(parameter => {
			if (parameter is ChatPendingRow row)
				RemovePending(row);
			return Task.CompletedTask;
		}, () => true);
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
			SetStatus(() => MessageStatus());
		}
	}

	public AsyncCommand RefreshCommand { get; }
	public AsyncCommand OpenInTerminalCommand { get; }
	public AsyncCommand CopyResumeCommand { get; }
	public AsyncCommand NewConversationCommand { get; }
	public AsyncCommand NewProjectCommand { get; }
	public AsyncCommand NewConversationInProjectCommand { get; }
	public AsyncCommand ShowAllModelsCommand { get; }
	public AsyncCommand SendPromptCommand { get; }
	public AsyncCommand SteerCommand { get; }
	public AsyncCommand QueueCommand { get; }
	public AsyncCommand StopAndSendCommand { get; }
	public AsyncCommand SendPendingCommand { get; }
	public AsyncCommand EditPendingCommand { get; }
	public AsyncCommand RemovePendingCommand { get; }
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
			OnPropertyChanged(nameof(PromptHint));
			modelFilter = string.Empty;
			OnPropertyChanged(nameof(ModelFilter));
			ShowModels();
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

	/// <summary>What the empty prompt box says.</summary>
	public string PromptHint => SelectedSession == null
		? ChatStrings.Text("PromptHint.Pick")
		: IsRunning
			? (QueueByDefault ? ChatStrings.Text("PromptHint.Queue") : ChatStrings.Format("PromptHint.Steer", SelectedProvider?.DisplayName))
			: ChatStrings.Format("PromptHint.Ask", SelectedProvider?.DisplayName);

	public string SendToolTip => ChatStrings.Text(!IsRunning ? "Send.ToolTip" : QueueByDefault ? "AddToQueue.Shortcut" : "SteerWithMessage.Shortcut");

	/// <summary>Whether a message sent while the agent works waits for the end of the reply instead of steering it.</summary>
	public bool QueueByDefault {
		get => queueByDefault;
		set {
			if (queueByDefault == value)
				return;
			queueByDefault = value;
			OnPropertyChanged(nameof(QueueByDefault));
			OnPropertyChanged(nameof(PromptHint));
			OnPropertyChanged(nameof(SendToolTip));
		}
	}

	/// <summary>Whether the selected session has a reply running, so that a message steers, waits or stops it.</summary>
	public bool IsRunning => runningSessionId != null && runningSessionId == SelectedSession?.Reference.SessionId;

	/// <summary>The selected session's waiting messages, in the order they go out. Replaced as a whole.</summary>
	public ObservableCollection<ChatPendingRow> Pending {
		get => pending;
		private set {
			pending = value;
			OnPropertyChanged(nameof(Pending));
			OnPropertyChanged(nameof(HasPending));
		}
	}

	public bool HasPending => Pending.Count > 0;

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
	public string LiveResponseHeader => ChatStrings.Text(isStreaming ? "LiveReply" : "IncompleteReply");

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
			OnPropertyChanged(nameof(PromptHint));
			if (value != null && value.Reference.SessionId != shownSessionId) {
				if (shownSessionId != null)
					PromptText = string.Empty;
				shownSessionId = value.Reference.SessionId;
				ShowPending();
			}
			ResetLiveResponse();
			RaiseRunningChanged();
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
			// Text from elsewhere (an exception's message) stays as it is.
			statusSource = null;
			ShowStatus(value);
		}
	}

	/// <summary>Shows a status line built from Chat's texts; <see cref="Relocalize"/> builds it again.</summary>
	void SetStatus(Func<string> source)
	{
		statusSource = source;
		ShowStatus(source());
	}

	void ShowStatus(string value)
	{
		if (string.Equals(statusText, value, StringComparison.Ordinal))
			return;
		statusText = value;
		OnPropertyChanged(nameof(StatusText));
	}

	/// <summary>
	/// Shows the view model's texts again after <see cref="ChatStrings"/> read the IDE's new UI language: the status
	/// line, the model and effort lists, and the properties computed from Chat's texts.
	/// </summary>
	public void Relocalize()
	{
		if (statusSource != null)
			ShowStatus(statusSource());
		// ShowModels raises the model and effort names; these are the other texts the view binds. Each by name: the
		// Remote UI proxy does not pass on an all-properties (empty name) notification.
		ShowModels();
		foreach (string name in new[] { nameof(PromptHint), nameof(SendToolTip), nameof(LiveResponseHeader) })
			OnPropertyChanged(name);
		foreach (var provider in Providers)
			provider.Relocalize();
		// Every session's rows, not only the shown ones: a row keeps its object (and the view its texts) when its
		// session is shown again.
		ChatPendingRow[] rows;
		lock (pendingRows)
			rows = pendingRows.ToArray();
		foreach (var row in rows)
			row.Relocalize();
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
			SetStatus(() => ChatStrings.Text("Status.NoProvider"));
			return;
		}
		if (canUseProviders != null && !await canUseProviders().ConfigureAwait(true)) {
			SetStatus(() => ChatStrings.Text("Status.Restricted"));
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
		SetStatus(() => ChatStrings.Text("Status.LoadingSessions"));
		try {
			if (!provider.Capabilities.HasFlag(ChatProviderCapabilities.ListSessions)) {
				SetStatus(() => ChatStrings.Format("Status.NoSessionList", provider.DisplayName));
				return;
			}
			if (!await provider.IsAvailableAsync(operationSource!.Token).ConfigureAwait(true)) {
				if (version == requestVersion)
					SetStatus(() => provider.InstallHint);
				return;
			}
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
			SetStatus(() => sessions.Count == 0 ? ChatStrings.Text("Status.NoSessions") : ChatStrings.Format("Status.SessionCount", sessions.Count));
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
			SetStatus(() => ChatStrings.Format("Status.NoTranscripts", provider.DisplayName));
			return;
		}

		var version = BeginOperation();
		IsBusy = true;
		allMessages = Array.Empty<ChatTranscriptMessage>();
		visibleMessageCount = 0;
		SetMessages(Array.Empty<ChatTranscriptMessage>());
		SetStatus(() => ChatStrings.Text("Status.LoadingTranscript"));
		try {
			var transcript = await provider.LoadTranscriptAsync(session.Reference, operationSource!.Token).ConfigureAwait(true);
			if (version != requestVersion)
				return;
			allMessages = transcript.Messages;
			visibleMessageCount = Math.Min(MessagePageSize, allMessages.Count);
			UpdateVisibleMessages();
			SetStatus(() => MessageStatus());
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
				throw new InvalidOperationException(ChatStrings.Format("Status.NoTerminal", provider.DisplayName));
			var launch = provider.CreateLaunchInfo(session.Reference) with {
				Title = provider.DisplayName + " — " + session.Title,
			};
			ResumeCommandText = ChatCommandLine.Format(launch);
			await openInTerminal(launch).ConfigureAwait(true);
			SetStatus(() => ChatStrings.Format("Status.OpenedInTerminal", session.Title));
		} catch (Exception ex) {
			StatusText = ex.Message;
		}
	}

	Task CopyResumeCommandAsync()
	{
		if (string.IsNullOrWhiteSpace(ResumeCommandText)) {
			SetStatus(() => ChatStrings.Text("Status.NoResumeCommand"));
			return Task.CompletedTask;
		}
		copyText(ResumeCommandText);
		SetStatus(() => ChatStrings.Text("Status.ResumeCommandCopied"));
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
			SetStatus(() => ChatStrings.Text("Status.FolderMissing"));
			return Task.CompletedTask;
		}
		try {
			Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
			SetStatus(() => ChatStrings.Format("Status.OpenedFolder", directory));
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
		return (IsRunning || !IsBusy && runningSessionId == null)
			&& SelectedSession != null
			&& provider != null
			&& provider.Capabilities.HasFlag(ChatProviderCapabilities.SendPrompt)
			&& !string.IsNullOrWhiteSpace(PromptText);
	}

	Task Start(Task work)
	{
		_ = ReportAsync();
		return Task.CompletedTask;

		async Task ReportAsync()
		{
			try {
				await work.ConfigureAwait(true);
			} catch (Exception ex) {
				StatusText = ex.Message;
			}
		}
	}

	internal async Task SendPromptAsync()
	{
		if (IsRunning) {
			await SubmitAsync(QueueByDefault ? ChatSubmitMode.Queue : ChatSubmitMode.Steer).ConfigureAwait(true);
			return;
		}
		var prompt = PromptText;
		if (SelectedSession == null || runningSessionId != null || string.IsNullOrWhiteSpace(prompt))
			return;
		PromptText = string.Empty;
		await RunAsync(prompt).ConfigureAwait(true);
	}

	/// <summary>Sends the prompt while a reply runs.</summary>
	internal async Task SubmitAsync(ChatSubmitMode mode)
	{
		var prompt = PromptText;
		if (!IsRunning || SelectedSession is not { } session || string.IsNullOrWhiteSpace(prompt))
			return;
		PromptText = string.Empty;
		var row = new ChatPendingRow(session.Reference.SessionId, prompt);
		// A message that the agent does not take into its reply waits for its turn behind the earlier ones.
		AddPending(row, first: mode == ChatSubmitMode.StopAndSend);
		if (mode == ChatSubmitMode.StopAndSend) {
			if (IsStreaming) {
				goOnAfterStop = true;
				await CancelAsync().ConfigureAwait(true);
			}
		} else if (mode == ChatSubmitMode.Steer) {
			await SteerAsync(row).ConfigureAwait(true);
		}
	}

	/// <summary>A waiting message's "Send Now": it steers the running reply, or starts the next one.</summary>
	internal async Task SendPendingAsync(ChatPendingRow row)
	{
		if (IsRunning)
			await SteerAsync(row).ConfigureAwait(true);
		else if (runningSessionId == null && !IsBusy && row.SessionId == SelectedSession?.Reference.SessionId && RemovePending(row))
			await RunAsync(row.Text).ConfigureAwait(true);
	}

	async Task SteerAsync(ChatPendingRow row)
	{
		if (!IsStreaming || SelectedProvider?.Provider is not IChatSteeringProvider provider || SelectedSession is not { } session)
			return; // It stays in the queue, whose turn comes next.
		var handed = new ChatPendingRow(row.SessionId, row.Text, isSteering: true);
		if (!ReplacePending(row, handed))
			return;
		bool delivered = false;
		try {
			delivered = await provider.SteerAsync(session.Reference, row.Text).ConfigureAwait(true);
		} catch (Exception ex) {
			StatusText = ex.Message;
		}
		if (delivered) {
			RemovePending(handed);
			separateText = true;
			if (IsRunning)
				ShowSentMessage(row.Text);
			return;
		}
		ReplacePending(handed, row);
		// The reply ended in between, and with it the queue that would have sent the message.
		if (runningSessionId == null && lastReplyComplete)
			await SendPendingAsync(row).ConfigureAwait(true);
	}

	/// <summary>Sends a prompt and, after each complete reply, the session's next waiting message.</summary>
	async Task RunAsync(string? prompt)
	{
		var provider = SelectedProvider?.Provider;
		var session = SelectedSession;
		if (provider == null || session == null || runningSessionId != null)
			return;
		string id = session.Reference.SessionId;
		// Before anything is awaited, so that a second message meanwhile does not start a reply of its own.
		runningSessionId = id;
		RaiseRunningChanged();
		try {
			if (canUseProviders != null && !await canUseProviders().ConfigureAwait(true)) {
				SetStatus(() => ChatStrings.Text("Status.Restricted"));
				if (prompt != null)
					GiveBack(id, prompt);
				return;
			}
			while (prompt != null) {
				goOnAfterStop = false;
				bool complete = lastReplyComplete = await RunReplyAsync(provider, session, prompt).ConfigureAwait(true);
				bool goOn = complete || goOnAfterStop;
				if (!goOn || SelectedSession?.Reference.SessionId != id)
					return;
				ResetLiveResponse();
				await RefreshAsync().ConfigureAwait(true);
				prompt = SelectedSession?.Reference.SessionId == id ? TakePending(id) : null;
			}
		} finally {
			runningSessionId = null;
			RaiseRunningChanged();
		}
	}

	/// <summary>Returns a message that was not sent to the prompt box or, when the user has gone on typing, to the queue.</summary>
	void GiveBack(string sessionId, string text)
	{
		if (PromptText.Length == 0 && SelectedSession?.Reference.SessionId == sessionId)
			PromptText = text;
		else
			AddPending(new ChatPendingRow(sessionId, text), first: true);
	}

	void RaiseRunningChanged()
	{
		OnPropertyChanged(nameof(IsRunning));
		OnPropertyChanged(nameof(PromptHint));
		OnPropertyChanged(nameof(SendToolTip));
		UpdateCommands();
	}

	void AddPending(ChatPendingRow row, bool first)
	{
		lock (pendingRows)
			pendingRows.Insert(first ? 0 : pendingRows.Count, row);
		ShowPending();
	}

	internal bool RemovePending(ChatPendingRow row)
	{
		bool removed;
		lock (pendingRows)
			removed = pendingRows.Remove(row);
		ShowPending();
		return removed;
	}

	bool ReplacePending(ChatPendingRow row, ChatPendingRow with)
	{
		int index;
		lock (pendingRows) {
			index = pendingRows.IndexOf(row);
			if (index >= 0)
				pendingRows[index] = with;
		}
		ShowPending();
		return index >= 0;
	}

	string? TakePending(string sessionId)
	{
		ChatPendingRow? row;
		lock (pendingRows)
			row = pendingRows.FirstOrDefault(item => item.SessionId == sessionId && item.IsQueued);
		return row != null && RemovePending(row) ? row.Text : null;
	}

	void ShowPending()
	{
		lock (pendingRows)
			Pending = new ObservableCollection<ChatPendingRow>(pendingRows.Where(row => row.SessionId == shownSessionId));
	}

	/// <summary>Shows a message that was just sent, until the transcript is read again.</summary>
	void ShowSentMessage(string text)
	{
		allMessages = allMessages.Append(new ChatTranscriptMessage(ChatMessageRole.User, text, DateTimeOffset.Now)).ToArray();
		visibleMessageCount = Math.Min(allMessages.Count, visibleMessageCount + 1);
		UpdateVisibleMessages();
	}

	/// <returns>Whether the reply is complete, not stopped or failed.</returns>
	async Task<bool> RunReplyAsync(IChatSessionProvider provider, ChatSessionSummary session, string prompt)
	{
		var version = BeginOperation();
		IsBusy = true;
		var before = allMessages;
		ShowSentMessage(prompt);
		bool complete = false;
		try {
			if (provider is IChatStreamingSessionProvider streaming) {
				await StreamPromptAsync(streaming, session, prompt, version).ConfigureAwait(true);
			} else {
				SetStatus(() => ChatStrings.Text("Status.Sending"));
				await provider.SendPromptAsync(session.Reference, prompt, operationSource!.Token).ConfigureAwait(true);
			}
			complete = version == requestVersion;
			if (complete)
				SetStatus(() => ChatStrings.Text("Status.ReplyComplete"));
		} catch (OperationCanceledException) {
			if (version == requestVersion)
				SetStatus(() => ChatStrings.Text("Status.PromptCancelled"));
		} catch (Exception ex) {
			if (version == requestVersion)
				StatusText = ex.Message;
		} finally {
			if (version == requestVersion) {
				IsStreaming = false;
				IsBusy = false;
			}
		}
		// Nothing came back: the prompt is the user's again.
		if (!complete && !goOnAfterStop && version == requestVersion && !HasLiveResponse) {
			GiveBack(session.Reference.SessionId, prompt);
			allMessages = before;
			visibleMessageCount = Math.Min(visibleMessageCount, before.Count);
			UpdateVisibleMessages();
		}
		return complete;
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
		SetStatus(() => ChatStrings.Text("Status.WaitingFirstReply"));
		separateText = false;
		await foreach (var item in provider.StreamPromptAsync(session.Reference, prompt, HandlePermissionRequestAsync, operationSource!.Token).ConfigureAwait(true)) {
			if (version != requestVersion)
				return;
			switch (item.Kind) {
				case ChatStreamEventKind.AssistantDelta:
					if (!string.IsNullOrEmpty(item.Text)) {
						// What answers an added message starts a paragraph of its own.
						if (separateText && StreamingText.Length > 0)
							StreamingText += Environment.NewLine + Environment.NewLine;
						separateText = false;
						StreamingText += item.Text;
						SetStatus(() => ChatStrings.Text("Status.Receiving"));
					}
					break;
				case ChatStreamEventKind.ReasoningDelta:
					if (!string.IsNullOrEmpty(item.Text)) {
						StreamingReasoning += item.Text;
						SetStatus(() => ChatStrings.Text("Status.Thinking"));
					}
					break;
				case ChatStreamEventKind.ToolCall:
					if (item.ToolCall is { } tool) {
						var key = string.IsNullOrEmpty(tool.Id) ? tool.Name : tool.Id;
						liveTools[key] = tool;
						StreamingActivity = string.Join(
							Environment.NewLine,
							liveTools.Values.Select(value => value.Name + " — " + value.Status));
						SetStatus(() => ChatStrings.Format("Status.RunningTool", tool.Name, tool.Status));
					}
					break;
				case ChatStreamEventKind.Completed:
					SetStatus(() => ChatStrings.Text("Status.ReplyComplete"));
					break;
			}
			if (item.Kind == ChatStreamEventKind.Completed)
				break;
		}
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

		int round = permissionRound;
		try {
			await permissionTurn.WaitAsync(cancellationToken).ConfigureAwait(true);
		} catch (OperationCanceledException) {
			return ChatPermissionDecision.Deny;
		}
		try {
			// The reply may have ended meanwhile.
			return round != permissionRound || cancellationToken.IsCancellationRequested
				? ChatPermissionDecision.Deny
				: await AskPermissionAsync(request, cancellationToken).ConfigureAwait(true);
		} finally {
			permissionTurn.Release();
		}
	}

	async Task<ChatPermissionDecision> AskPermissionAsync(ChatPermissionRequest request, CancellationToken cancellationToken)
	{
		var completion = new TaskCompletionSource<ChatPermissionDecision>();
		permissionCompletion = completion;
		PendingPermission = new ChatPermissionRow(request);
		SetStatus(() => request.Kind == ChatPermissionKind.Command
			? ChatStrings.Text("Status.PermissionCommand")
			: ChatStrings.Text("Status.PermissionFiles"));
		try {
			using var registration = cancellationToken.Register(() => completion.TrySetResult(ChatPermissionDecision.Deny));
			var decision = await completion.Task.ConfigureAwait(true);
			SetStatus(() => decision == ChatPermissionDecision.Allow
				? ChatStrings.Text("Status.PermissionGranted")
				: ChatStrings.Text("Status.PermissionDenied"));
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
		permissionRound++;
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
		permissionRound++;
		permissionCompletion?.TrySetResult(ChatPermissionDecision.Deny);
		operationSource?.Cancel();
		SetStatus(() => ChatStrings.Text("Status.Cancelling"));
		return Task.CompletedTask;
	}

	internal Task CopyTranscriptAsync()
	{
		copyText(FormatTranscript(allMessages));
		SetStatus(() => ChatStrings.Text("Status.TranscriptCopied"));
		return Task.CompletedTask;
	}

	internal Task CopyMessageAsync(ChatMessageRow message)
	{
		if (message == null)
			return Task.CompletedTask;
		copyText(FormatTranscript(new[] { message.Message }));
		SetStatus(() => ChatStrings.Text("Status.MessageCopied"));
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
		SetStatus(() => MessageStatus());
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
			return ChatStrings.Format("Status.MatchingMessages", messages.Count);
		return visibleMessageCount >= allMessages.Count
			? ChatStrings.Format("Status.MessageCount", allMessages.Count)
			: ChatStrings.Format("Status.ShowingLatest", visibleMessageCount, allMessages.Count);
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
			SetStatus(() => ChatStrings.Format("Status.FolderError", ex.Message));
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
			SetStatus(() => ChatStrings.Text("Status.SelectProvider"));
			return;
		}
		if (!provider.Capabilities.HasFlag(ChatProviderCapabilities.NewSession)) {
			SetStatus(() => ChatStrings.Format("Status.CannotStart", provider.DisplayName));
			return;
		}
		if (provider is IChatSessionCreator creator) {
			try {
				var created = await creator.CreateSessionAsync(workspaceDirectory).ConfigureAwait(true);
				var project = ChatProjectKey.From(created.Reference);
				var item = new ChatSessionListItemViewModel(created,
					Sessions.Select(existing => existing.Project).FirstOrDefault(shared => shared.Id == project.Id) ?? project);
				Sessions.Insert(0, item);
				UpdateVisibleSessions();
				SelectedSessionItem = item;
				SetStatus(() => ChatStrings.Format("Status.Started", provider.DisplayName, workspaceDirectory));
			} catch (Exception ex) {
				StatusText = ex.Message;
			}
			return;
		}
		try {
			var launch = provider.CreateNewSessionLaunchInfo(workspaceDirectory);
			await openInTerminal(launch).ConfigureAwait(true);
			SetStatus(() => ChatStrings.Format("Status.Started", provider.DisplayName, workspaceDirectory));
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
		permissionRound++;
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
