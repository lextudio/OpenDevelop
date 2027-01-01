using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.Workspaces;

namespace OpenDevelop.Extensibility.Remoting
{
	/// <summary>
	/// The wire contract of <see cref="IExtensibilityHost"/>: the same members, with the live objects (output channel
	/// sinks, event subscriptions) replaced by ids. Output text and unsubscribes are notifications; document events
	/// travel back as the <see cref="ExtensibilityRpcNames.DocumentEvent"/> notification.
	/// </summary>
	public interface IExtensibilityHostRpc
	{
		Task<int> ShowPromptAsync(PromptRequest request, CancellationToken cancellationToken);
		Task<string?> ShowInputPromptAsync(InputPromptRequest request, CancellationToken cancellationToken);
		/// <summary>
		/// The extension shows a dialog; its data context stays in the extension process under <c>content.Id</c> (as a tool
		/// window's does), and the call ends when the dialog closes.
		/// </summary>
		Task<DialogResult> ShowDialogAsync(RemoteToolWindowContent content, string title, DialogOption options, CancellationToken cancellationToken);
		Task OpenDocumentAsync(string path, CancellationToken cancellationToken);
		Task OpenDocumentWithOptionsAsync(string path, OpenDevelop.Extensibility.Documents.OpenDocumentOptions options, CancellationToken cancellationToken);
		Task SaveDocumentAsync(string path, CancellationToken cancellationToken);
		Task ReloadDocumentAsync(string path, CancellationToken cancellationToken);
		Task<bool> SaveDocumentAsAsync(string path, string newPath, CancellationToken cancellationToken);
		Task<bool> SaveDocumentCopyAsync(string path, string newPath, CancellationToken cancellationToken);
		Task<bool> RenameDocumentAsync(string path, string newPath, CancellationToken cancellationToken);
		Task SaveAllDocumentsAsync(CancellationToken cancellationToken);
		Task<bool> CloseDocumentAsync(string path, OpenDevelop.Extensibility.Documents.SaveDocumentOption saveOption, CancellationToken cancellationToken);
		Task<string> GetDocumentTextAsync(string path, CancellationToken cancellationToken);
		Task<IReadOnlyList<string>> GetOpenDocumentsAsync(CancellationToken cancellationToken);
		Task<int> CreateOutputChannelAsync(string displayName, CancellationToken cancellationToken);
		void WriteOutput(int channelId, string text);
		Task<TextViewSnapshot?> GetTextViewAsync(string path, CancellationToken cancellationToken);
		Task<IReadOnlyDictionary<string, string>?> GetEditorOptionsAsync(string path, CancellationToken cancellationToken);
		Task SetSelectionAsync(string path, string expectedText, IReadOnlyList<TextRange> selections, CancellationToken cancellationToken);
		Task ApplyEditsAsync(IReadOnlyList<DocumentEdit> edits, CancellationToken cancellationToken);
		Task<string?> ReadSettingAsync(string id, CancellationToken cancellationToken);
		/// <summary>As <see cref="IExtensibilityHost.RequestVisualizerDataAsync"/>, with the bytes as base64 text.</summary>
		Task<string> RequestVisualizerDataAsync(int objectSourceId, string? message, CancellationToken cancellationToken);
		/// <summary>As <see cref="IExtensibilityHost.ReplaceVisualizerTargetAsync"/>, with the bytes as base64 text.</summary>
		Task ReplaceVisualizerTargetAsync(int objectSourceId, string message, CancellationToken cancellationToken);
		Task WriteSettingAsync(string id, string value, CancellationToken cancellationToken);
		Task<IReadOnlyList<string>> GetRecentSolutionsAsync(CancellationToken cancellationToken);
		Task<bool> OpenSolutionAsync(string path, CancellationToken cancellationToken);
		Task<SolutionSnapshot?> GetSolutionAsync(CancellationToken cancellationToken);
		Task<DotNetSdkSnapshot?> GetDotNetSdkAsync(CancellationToken cancellationToken);
		Task<SolutionSnapshot?> GetSolutionProjectsAsync(string[]? projectPaths, Guid[]? projectGuids, string? capabilities, bool includeItems, CancellationToken cancellationToken);
		/// <summary>The extension chooses <paramref name="subscriptionId"/> and registers its sink first, so no event is lost.</summary>
		Task SubscribeDocumentEventsAsync(int subscriptionId, CancellationToken cancellationToken);
		/// <summary>As <see cref="SubscribeDocumentEventsAsync"/>; events come back as <see cref="ExtensibilityRpcNames.SolutionEvent"/>.</summary>
		Task SubscribeSolutionEventsAsync(int subscriptionId, CancellationToken cancellationToken);
		/// <summary>As <see cref="SubscribeDocumentEventsAsync"/>; events come back as <see cref="ExtensibilityRpcNames.FileOperation"/>.</summary>
		Task SubscribeFileOperationsAsync(int subscriptionId, CancellationToken cancellationToken);
		/// <summary>As <see cref="SubscribeDocumentEventsAsync"/>; changes come back as <see cref="ExtensibilityRpcNames.TextChanged"/>.</summary>
		Task SubscribeTextChangesAsync(int subscriptionId, CancellationToken cancellationToken);
		/// <summary>As <see cref="SubscribeDocumentEventsAsync"/>; changed setting ids come back as <see cref="ExtensibilityRpcNames.SettingChanged"/>.</summary>
		Task SubscribeSettingChangesAsync(int subscriptionId, CancellationToken cancellationToken);
		/// <summary>As <see cref="SubscribeDocumentEventsAsync"/>; changes come back as <see cref="ExtensibilityRpcNames.EditorOptionsChanged"/>.</summary>
		Task SubscribeEditorOptionChangesAsync(int subscriptionId, CancellationToken cancellationToken);
		void Unsubscribe(int subscriptionId);
		Task UpdateWorkspaceAsync(IReadOnlyList<ProjectChange> changes, CancellationToken cancellationToken);
		Task<WorkspaceBuildResult> BuildWorkspaceAsync(WorkspaceBuildAction action, IReadOnlyList<string>? projectPaths, IReadOnlyDictionary<string, string>? properties, CancellationToken cancellationToken);
		Task<bool> LaunchProjectAsync(string? projectPath, bool debug, CancellationToken cancellationToken);
		/// <summary>
		/// The extension chooses <paramref name="sessionId"/> and registers its sink first; the process id. What happens comes
		/// back as <see cref="ExtensibilityRpcNames.ProjectSessionEvent"/>.
		/// </summary>
		Task<int> StartProjectSessionAsync(int sessionId, ProjectSessionRequest request, CancellationToken cancellationToken);
		Task StopProjectSessionAsync(int sessionId, CancellationToken cancellationToken);
		Task<bool> SetProjectLoadedAsync(string projectPath, bool loaded, CancellationToken cancellationToken);
		Task<IReadOnlyDictionary<string, string?>> GetProjectPropertiesAsync(string projectPath, IReadOnlyList<string> names, CancellationToken cancellationToken);
		Task<ProjectConfigurationSnapshot> GetProjectConfigurationAsync(string projectPath, string? configuration, string? platform, string? targetFramework, IReadOnlyList<string> propertyNames, CancellationToken cancellationToken);
		Task ShowToolWindowAsync(string toolWindowType, bool activate, CancellationToken cancellationToken);
		Task<Shell.ProductInfo> GetProductInfoAsync(CancellationToken cancellationToken);
		Task<string> LocalizeAsync(string text, CancellationToken cancellationToken);
		Task SetClipboardTextAsync(string text, CancellationToken cancellationToken);
		Task OpenTerminalAsync(Shell.TerminalRequest request, CancellationToken cancellationToken);
		Task<bool> SendTerminalTextAsync(string sessionKey, string text, CancellationToken cancellationToken);
		Task SetLanguageServerSettingsAsync(string languageId, string settings, CancellationToken cancellationToken);
		Task SetStatusBarItemAsync(StatusBarItemInfo item, CancellationToken cancellationToken);
		Task RemoveStatusBarItemAsync(string id, CancellationToken cancellationToken);
		Task ReportTestRunEventAsync(TestRunEventInfo runEvent, CancellationToken cancellationToken);
		Task InvalidateTestsAsync(string projectPath, CancellationToken cancellationToken);
		Task AttachDebuggerAsync(int processId, CancellationToken cancellationToken);
		Task StartDebugAdapterAsync(Shell.DebugAdapterLaunch launch, CancellationToken cancellationToken);
		Task<int?> RunDebugAdapterAsync(Shell.DebugAdapterLaunch launch, CancellationToken cancellationToken);
		Task StartFileAsync(string filePath, bool debug, CancellationToken cancellationToken);
		Task StartDotNetDebuggingAsync(Shell.DotNetDebugLaunch launch, CancellationToken cancellationToken);
		Task AttachDotNetDebuggerAsync(Shell.DotNetDebugAttach attach, CancellationToken cancellationToken);
		Task<Shell.DotNetDebugAdapter> PrepareDotNetDebugAdapterAsync(string architecture, CancellationToken cancellationToken);
		Task<string?> ShowFolderPickerAsync(string title, string? initialDirectory, CancellationToken cancellationToken);
		Task<IReadOnlyList<string>?> ShowFileDialogAsync(FileDialogRequest request, CancellationToken cancellationToken);
		Task SetCommandStateAsync(string commandType, CommandState state, bool? value, CancellationToken cancellationToken);
		Task SetDynamicCommandsAsync(string anchorType, IReadOnlyList<DynamicCommandInfo> commands, CancellationToken cancellationToken);
		/// <summary>
		/// The extension chooses <paramref name="progressId"/> and registers its cancel handler first; a user's cancel comes
		/// back as <see cref="ExtensibilityRpcNames.ProgressCanceled"/>.
		/// </summary>
		Task StartProgressAsync(int progressId, string workDisplayName, bool cancellable, CancellationToken cancellationToken);
		void ReportProgress(int progressId, int? percentComplete, string? description);
		void EndProgress(int progressId);
		/// <summary>The extension chooses <paramref name="resultsId"/>; a stop comes back as <see cref="ExtensibilityRpcNames.SearchResultsStopped"/>.</summary>
		Task ShowSearchResultsAsync(int resultsId, string title, CancellationToken cancellationToken);
		void AddSearchResults(int resultsId, IReadOnlyList<Shell.SearchMatch> matches);
		void EndSearchResults(int resultsId);
		Task<bool> IsWorkspaceTrustedForAsync(Workspaces.WorkspaceCapability capability, CancellationToken cancellationToken);
		Task ExecuteIdeCommandAsync(Shell.IdeCommand command, CancellationToken cancellationToken);
		Task CloseToolWindowAsync(string toolWindowType, CancellationToken cancellationToken);
		Task HideToolWindowAsync(string toolWindowType, CancellationToken cancellationToken);
		Task RemoveRecentSolutionAsync(string path, CancellationToken cancellationToken);
		Task RegisterLanguageServerAsync(Languages.LanguageServerRegistration registration, CancellationToken cancellationToken);
		/// <summary>A server whose client methods go to the extension's client <paramref name="clientId"/> (<see cref="ExtensibilityRpcNames.LanguageServerClientRequest"/>).</summary>
		Task RegisterLanguageServerWithClientAsync(Languages.LanguageServerRegistration registration, int clientId, CancellationToken cancellationToken);
		Task<string?> SendLanguageServerDocumentRequestAsync(string filePath, string text, string method, string parametersJson, CancellationToken cancellationToken);
		Task CloseLanguageServerDocumentAsync(string filePath, CancellationToken cancellationToken);
		Task SubscribeLanguageServerNotificationsAsync(int subscriptionId, string extension, CancellationToken cancellationToken);
		Task SetLanguageServerDiagnosticsAsync(string filePath, string? publishDiagnosticsJson, CancellationToken cancellationToken);
		Task ShowLanguageServiceLensesAsync(string providerId, string extension, CancellationToken cancellationToken);
		Task SetDiagnosticsAsync(string reporterName, string filePath, IReadOnlyList<Languages.DocumentDiagnostic> diagnostics, CancellationToken cancellationToken);
		void ReportError(string exceptionText);
		void InvalidateCodeLens(string providerType);
		Task<string?> OpenBrokeredServiceAsync(string name, Version version, CancellationToken cancellationToken);
		Task<IReadOnlyList<string>> OpenBrokeredServicesAsync(string name, Version version, CancellationToken cancellationToken);
	}

	public static class ExtensibilityRpcNames
	{
		/// <summary>Server to client: <c>(int subscriptionId, DocumentEventKind kind, string path, string? oldPath)</c>; oldPath only for a rename.</summary>
		public const string DocumentEvent = "documentEvent";

		/// <summary>Server to client: <c>(int subscriptionId, SolutionEventKind kind, string solutionPath, string? projectPath)</c>.</summary>
		public const string SolutionEvent = "solutionEvent";

		/// <summary>Server to client: <c>(int sessionId, ProjectSessionEvent e)</c>, a project session's output or end.</summary>
		public const string ProjectSessionEvent = "projectSessionEvent";

		/// <summary>Server to client: <c>(int subscriptionId, FileOperationKind kind, string path, string? sourcePath, bool isDirectory)</c>.</summary>
		public const string FileOperation = "fileOperation";

		/// <summary>Server to client: <c>(int subscriptionId, string path)</c>, an open text editor's file changed.</summary>
		public const string TextChanged = "textChanged";
		/// <summary>IDE to extension: (subscription id, setting id).</summary>
		public const string SettingChanged = "settingChanged";
		/// <summary>IDE to extension: (subscription id), editor options may have changed.</summary>
		public const string EditorOptionsChanged = "editorOptionsChanged";

		/// <summary>Extension to IDE: <c>(int toolWindowId, string title)</c>, a tool window set its title.</summary>
		public const string ToolWindowTitleChanged = "toolWindowTitleChanged";

		/// <summary>Extension to IDE: <c>(int sessionId, int version, TextRange[] ranges, RemoteTextMarkerTag[] tags)</c>, a tagger updated its tags.</summary>
		public const string TextViewTagsUpdated = "textViewTagsUpdated";

		/// <summary>Extension to IDE: <c>(string providerType)</c>, an external settings provider called a Notify* method.</summary>
		public const string ExternalSettingsChanged = "externalSettingsChanged";

		/// <summary>Server to client: <c>(int progressId)</c>, the user canceled cancellable work.</summary>
		public const string ProgressCanceled = "progressCanceled";

		/// <summary>IDE to extension, a request: <c>(int clientId, string method, string parametersJson)</c>, answered with the JSON result or null.</summary>
		public const string LanguageServerClientRequest = "languageServerClientRequest";

		/// <summary>IDE to extension: <c>(int clientId, string method, string parametersJson)</c>, a server notification for the client.</summary>
		public const string LanguageServerClientNotification = "languageServerClientNotification";

		/// <summary>IDE to extension: <c>(int subscriptionId, string method, string parametersJson)</c>, a subscribed server notification.</summary>
		public const string LanguageServerNotification = "languageServerNotification";

		/// <summary>IDE to extension: (results id), the user stopped the search.</summary>
		public const string SearchResultsStopped = "searchResultsStopped";

		/// <summary>
		/// Extension to IDE: <c>(int toolWindowId, int objectId, string property, RemoteValue value)</c>, a property of an
		/// object of a tool window's data context changed.
		/// </summary>
		public const string DataContextChanged = "dataContextChanged";

		/// <summary>Extension to IDE: <c>(int toolWindowId, int collectionId, RemoteCollectionChange change)</c>.</summary>
		public const string DataContextCollectionChanged = "dataContextCollectionChanged";

		/// <summary>
		/// Extension to IDE: <c>(int toolWindowId, int objectId, string command, bool canExecute)</c>, the extension set a
		/// command's <c>AsyncCommand.CanExecute</c>.
		/// </summary>
		public const string DataContextCommandChanged = "dataContextCommandChanged";
	}

	/// <summary>
	/// The exceptions the host documents (<see cref="DocumentChangedException"/>, <see cref="FileNotFoundException"/>,
	/// <see cref="NotSupportedException"/>, <see cref="ArgumentException"/>, <see cref="InvalidOperationException"/>,
	/// <see cref="UnauthorizedAccessException"/>, <see cref="IOException"/>, <see cref="OperationCanceledException"/>)
	/// cross the wire as an error code plus data and are thrown again, as the same type, on the extension side.
	/// </summary>
	public sealed class ExtensibilityRpcFault
	{
		public string Kind { get; set; } = "";
		public string Message { get; set; } = "";
		/// <summary>The file of a <see cref="DocumentChangedException"/> or <see cref="FileNotFoundException"/>.</summary>
		public string? FilePath { get; set; }

		public const int ErrorCode = -32050;

		public static ExtensibilityRpcFault? From(Exception exception) => exception switch {
			DocumentChangedException e => new() { Kind = nameof(DocumentChangedException), Message = e.Message, FilePath = e.FilePath },
			FileNotFoundException e => new() { Kind = nameof(FileNotFoundException), Message = e.Message, FilePath = e.FileName },
			NotSupportedException e => new() { Kind = nameof(NotSupportedException), Message = e.Message },
			ArgumentException e => new() { Kind = nameof(ArgumentException), Message = e.Message },
			InvalidOperationException e => new() { Kind = nameof(InvalidOperationException), Message = e.Message },
			UnauthorizedAccessException e => new() { Kind = nameof(UnauthorizedAccessException), Message = e.Message },
			IOException e => new() { Kind = nameof(IOException), Message = e.Message },
			_ => null,
		};

		public Exception ToException() => Kind switch {
			nameof(DocumentChangedException) => new DocumentChangedException(FilePath ?? ""),
			nameof(FileNotFoundException) => new FileNotFoundException(Message, FilePath),
			nameof(NotSupportedException) => new NotSupportedException(Message),
			nameof(ArgumentException) => new ArgumentException(Message),
			nameof(UnauthorizedAccessException) => new UnauthorizedAccessException(Message),
			nameof(IOException) => new IOException(Message),
			_ => new InvalidOperationException(Message),
		};
	}
}
