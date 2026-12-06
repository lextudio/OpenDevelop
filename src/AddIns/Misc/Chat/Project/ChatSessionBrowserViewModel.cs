using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Data;
using System.Windows.Input;
using OpenDevelop.Chat.Sessions;

namespace OpenDevelop.Chat.ViewModels;

public sealed record ChatProjectKey(string Id, string DisplayName, string WorkspaceDirectory)
{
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

public sealed class ChatSessionListItemViewModel
{
	public ChatSessionListItemViewModel(ChatSessionSummary session)
	{
		Session = session ?? throw new ArgumentNullException(nameof(session));
		Project = ChatProjectKey.From(session.Reference);
	}

	public ChatSessionSummary Session { get; }
	public ChatProjectKey Project { get; }
	public string Title => Session.Title;
}

public sealed class ChatProviderItemViewModel : INotifyPropertyChanged
{
	bool? isAvailable;

	public ChatProviderItemViewModel(IChatSessionProvider provider)
	{
		Provider = provider ?? throw new ArgumentNullException(nameof(provider));
	}

	public event PropertyChangedEventHandler? PropertyChanged;

	public IChatSessionProvider Provider { get; }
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
	readonly Func<bool>? canUseProviders;
	readonly Func<ChatSessionLaunchInfo, Task> openInTerminal;
	readonly Func<string?>? chooseFolder;
	readonly SynchronizationContext? uiContext = SynchronizationContext.Current;
	CancellationTokenSource? operationSource;
	TaskCompletionSource<ChatPermissionDecision>? permissionCompletion;
	ChatPermissionRequest? pendingPermission;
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
	int visibleMessageCount;
	string? resumeCommandText;

	public ChatSessionBrowserViewModel(
		IChatProviderRegistry registry,
		Action<string> copyText,
		Func<ChatSessionLaunchInfo, Task> openInTerminal,
		Func<bool>? canUseProviders = null,
		Func<string?>? chooseFolder = null)
	{
		this.registry = registry ?? throw new ArgumentNullException(nameof(registry));
		this.copyText = copyText ?? throw new ArgumentNullException(nameof(copyText));
		this.openInTerminal = openInTerminal ?? throw new ArgumentNullException(nameof(openInTerminal));
		this.canUseProviders = canUseProviders;
		this.chooseFolder = chooseFolder;
		registry.ProvidersChanged += RegistryProvidersChanged;
		RefreshCommand = new AsyncCommand(RefreshAsync, () => !IsBusy && SelectedProvider != null);
		OpenInTerminalCommand = new AsyncCommand(OpenInTerminalAsync, () => !IsBusy && SelectedSession != null);
		CopyResumeCommand = new AsyncCommand(CopyResumeCommandAsync, () => !IsBusy && SelectedSession != null);
		NewConversationCommand = new AsyncCommand(NewConversationAsync, CanCreateConversation);
		NewProjectCommand = new AsyncCommand(NewProjectAsync, CanCreateProject);
		NewConversationInProjectCommand = new AsyncCommand<ChatProjectKey>(
			project => StartNewConversationAsync(project.WorkspaceDirectory),
			_ => CanCreateConversation());
		SendPromptCommand = new AsyncCommand(SendPromptAsync, CanSendPrompt);
		CancelCommand = new AsyncCommand(CancelAsync, () => IsBusy);
		ShowEarlierCommand = new AsyncCommand(ShowEarlierAsync, () => !IsBusy && HasEarlierMessages);
		CopyTranscriptCommand = new AsyncCommand(CopyTranscriptAsync, () => allMessages.Count > 0);
		CopyMessageCommand = new AsyncCommand<ChatTranscriptMessage>(CopyMessageAsync);
		OpenFolderCommand = new AsyncCommand(OpenFolderAsync, CanOpenFolder);
		AllowPermissionCommand = new AsyncCommand(
			() => DecidePermissionAsync(ChatPermissionDecision.Allow),
			() => HasPendingPermission);
		DenyPermissionCommand = new AsyncCommand(
			() => DecidePermissionAsync(ChatPermissionDecision.Deny),
			() => HasPendingPermission);
		GroupedSessions = CollectionViewSource.GetDefaultView(Sessions);
		GroupedSessions.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ChatSessionListItemViewModel.Project)));
		GroupedSessions.Filter = MatchesSearch;
		LoadProviders();
	}

	public event PropertyChangedEventHandler? PropertyChanged;

	public ObservableCollection<ChatProviderItemViewModel> Providers { get; } = new();
	public ObservableCollection<ChatSessionListItemViewModel> Sessions { get; } = new();
	public IReadOnlyList<ChatTranscriptMessage> Messages {
		get => messages;
		private set {
			if (ReferenceEquals(messages, value))
				return;
			messages = value;
			OnPropertyChanged(nameof(Messages));
			OnPropertyChanged(nameof(HasEarlierMessages));
			((AsyncCommand)ShowEarlierCommand).RaiseCanExecuteChanged();
			((AsyncCommand)CopyTranscriptCommand).RaiseCanExecuteChanged();
		}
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
	public ICollectionView GroupedSessions { get; }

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

	public ICommand RefreshCommand { get; }
	public ICommand OpenInTerminalCommand { get; }
	public ICommand CopyResumeCommand { get; }
	public ICommand NewConversationCommand { get; }
	public ICommand NewProjectCommand { get; }
	public ICommand NewConversationInProjectCommand { get; }
	public ICommand SendPromptCommand { get; }
	public ICommand CancelCommand { get; }
	public ICommand ShowEarlierCommand { get; }
	public ICommand CopyTranscriptCommand { get; }
	public ICommand CopyMessageCommand { get; }
	public ICommand OpenFolderCommand { get; }
	public ICommand AllowPermissionCommand { get; }
	public ICommand DenyPermissionCommand { get; }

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
			((AsyncCommand)RefreshCommand).RaiseCanExecuteChanged();
			((AsyncCommand)NewConversationCommand).RaiseCanExecuteChanged();
			((AsyncCommand)NewProjectCommand).RaiseCanExecuteChanged();
			((AsyncCommand<ChatProjectKey>)NewConversationInProjectCommand).RaiseCanExecuteChanged();
			((AsyncCommand)SendPromptCommand).RaiseCanExecuteChanged();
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
			GroupedSessions.Refresh();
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
			((AsyncCommand)SendPromptCommand).RaiseCanExecuteChanged();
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
	public ChatPermissionRequest? PendingPermission {
		get => pendingPermission;
		private set {
			if (ReferenceEquals(pendingPermission, value))
				return;
			pendingPermission = value;
			OnPropertyChanged(nameof(PendingPermission));
			OnPropertyChanged(nameof(HasPendingPermission));
			((AsyncCommand)AllowPermissionCommand).RaiseCanExecuteChanged();
			((AsyncCommand)DenyPermissionCommand).RaiseCanExecuteChanged();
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

	public ChatSessionSummary? SelectedSession {
		get => selectedSession;
		private set {
			if (ReferenceEquals(selectedSession, value))
				return;
			selectedSession = value;
			OnPropertyChanged(nameof(SelectedSession));
			ResetLiveResponse();
			PromptText = string.Empty;
			((AsyncCommand)OpenInTerminalCommand).RaiseCanExecuteChanged();
			((AsyncCommand)CopyResumeCommand).RaiseCanExecuteChanged();
			((AsyncCommand)SendPromptCommand).RaiseCanExecuteChanged();
			((AsyncCommand)OpenFolderCommand).RaiseCanExecuteChanged();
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
			((AsyncCommand)RefreshCommand).RaiseCanExecuteChanged();
			((AsyncCommand)OpenInTerminalCommand).RaiseCanExecuteChanged();
			((AsyncCommand)CopyResumeCommand).RaiseCanExecuteChanged();
			((AsyncCommand)NewConversationCommand).RaiseCanExecuteChanged();
			((AsyncCommand)NewProjectCommand).RaiseCanExecuteChanged();
			((AsyncCommand<ChatProjectKey>)NewConversationInProjectCommand).RaiseCanExecuteChanged();
			((AsyncCommand)SendPromptCommand).RaiseCanExecuteChanged();
			((AsyncCommand)CancelCommand).RaiseCanExecuteChanged();
			((AsyncCommand)ShowEarlierCommand).RaiseCanExecuteChanged();
			((AsyncCommand)OpenFolderCommand).RaiseCanExecuteChanged();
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
		if (canUseProviders?.Invoke() == false) {
			StatusText = "Chat providers are disabled in Restricted Mode. Use Tools > Workspace Trust to trust this workspace.";
			return;
		}

		var previousSessionId = SelectedSession?.Reference.SessionId;
		var version = BeginOperation();
		IsBusy = true;
		Sessions.Clear();
		allMessages = Array.Empty<ChatTranscriptMessage>();
		visibleMessageCount = 0;
		Messages = Array.Empty<ChatTranscriptMessage>();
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
			foreach (var session in sessions)
				Sessions.Add(new ChatSessionListItemViewModel(session));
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
		Messages = Array.Empty<ChatTranscriptMessage>();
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
		if (canUseProviders?.Invoke() == false) {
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
		PendingPermission = request;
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

	internal Task CopyMessageAsync(ChatTranscriptMessage message)
	{
		if (message == null)
			return Task.CompletedTask;
		copyText(FormatTranscript(new[] { message }));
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
			Messages = allMessages.Where(MatchesTranscriptSearch).ToArray();
			TranscriptScrollIndex = messages.Count > 0 ? 0 : -1;
			return;
		}
		Messages = visibleMessageCount >= allMessages.Count
			? allMessages
			: allMessages.Skip(allMessages.Count - visibleMessageCount).ToArray();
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
			return $"{Messages.Count} matching message(s).";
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
		var directory = chooseFolder();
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

	bool MatchesSearch(object item)
	{
		if (item is not ChatSessionListItemViewModel session || string.IsNullOrWhiteSpace(SearchText))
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

	void OnPropertyChanged(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
