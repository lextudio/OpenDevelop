using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Shell;
using System.Diagnostics.CodeAnalysis;

namespace OpenDevelop.Extensibility.Hosting
{
	/// <summary>A run-time state of an extension command (see <see cref="IExtensibilityHost.SetCommandStateAsync"/>).</summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public enum CommandState
	{
		Enabled,
		Visible,
		Checked,
	}

	/// <summary>What a project session reports: a line the program wrote, or (at last) that it has ended.</summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record ProjectSessionEvent(string? Line, bool IsError, bool HasExited, int? ExitCode);

	/// <summary>A running project session as the host holds it.</summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public interface IProjectSessionHandle
	{
		int ProcessId { get; }

		/// <summary>True before the event that says so is sent.</summary>
		bool HasExited { get; }

		Task StopAsync(CancellationToken cancellationToken);
	}

	/// <summary>
	/// Implemented by the IDE, not by extensions: the services the API areas are built on. Every member may be called
	/// on any thread.
	/// </summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public interface IExtensibilityHost
	{
		/// <summary>
		/// Shows a modal prompt with the request's choices as buttons; the index of the one picked, or -1 when the prompt
		/// is closed without a choice. A token cancelled before the prompt is shown cancels the call; a host need not
		/// close a prompt already shown.
		/// </summary>
		Task<int> ShowPromptAsync(PromptRequest request, CancellationToken cancellationToken);

		/// <summary>Asks for a line of text; null when the user cancels.</summary>
		Task<string?> ShowInputPromptAsync(InputPromptRequest request, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host cannot ask for text.");

		/// <summary>
		/// Shows a modal dialog whose body is <paramref name="xaml"/> bound to <paramref name="dataContext"/> and returns
		/// how the user closed it; cancelling the token closes it.
		/// </summary>
		Task<DialogResult> ShowDialogAsync(object dataContext, string xaml, string title, DialogOption options, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host cannot show dialogs.");

		/// <summary>Opens a file (full path) in its default editor and activates it.</summary>
		Task OpenDocumentAsync(string path, CancellationToken cancellationToken);

		/// <summary>Opens a file (full path) as the options say; see <see cref="OpenDevelop.Extensibility.Documents.OpenDocumentOptions"/>.</summary>
		Task OpenDocumentAsync(string path, OpenDevelop.Extensibility.Documents.OpenDocumentOptions options, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host cannot open documents with options.");

		/// <summary>Saves the file if it is open.</summary>
		Task SaveDocumentAsync(string path, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host cannot save documents.");

		/// <summary>Saves the open file under <paramref name="newPath"/>, which it then has; false when it is not open or was not saved.</summary>
		Task<bool> SaveDocumentAsAsync(string path, string newPath, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host cannot save documents.");

		/// <summary>Writes the open file's content to <paramref name="newPath"/>, leaving the document as it is; false when it is not open or was not saved.</summary>
		Task<bool> SaveDocumentCopyAsync(string path, string newPath, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host cannot save documents.");

		/// <summary>Renames the file on disk (and any open document of it); false when it was not renamed.</summary>
		Task<bool> RenameDocumentAsync(string path, string newPath, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host cannot rename documents.");

		/// <summary>Reloads the file from disk if it is open, dropping unsaved changes.</summary>
		Task ReloadDocumentAsync(string path, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host cannot reload documents.");

		/// <summary>Saves every open file with unsaved changes.</summary>
		Task SaveAllDocumentsAsync(CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host cannot save documents.");

		/// <summary>Closes every view of the file; whether it is no longer open.</summary>
		Task<bool> CloseDocumentAsync(string path, OpenDevelop.Extensibility.Documents.SaveDocumentOption saveOption, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host cannot close documents.");

		/// <summary>The editor text of an open file, otherwise the file on disk.</summary>
		Task<string> GetDocumentTextAsync(string path, CancellationToken cancellationToken);

		/// <summary>The full paths of the open files, untitled ones excluded.</summary>
		Task<IReadOnlyList<string>> GetOpenDocumentsAsync(CancellationToken cancellationToken);

		/// <summary>Gets or creates the Output pad category <paramref name="displayName"/>.</summary>
		Task<IOutputChannelSink> CreateOutputChannelAsync(string displayName, CancellationToken cancellationToken);

		/// <summary>A snapshot of the text editor showing the file (full path), or null when none does.</summary>
		Task<TextViewSnapshot?> GetTextViewAsync(string path, CancellationToken cancellationToken);

		/// <summary>
		/// Applies non-overlapping edits made against snapshots: all of them, one undo step per document, or none,
		/// throwing <see cref="DocumentChangedException"/> when a document no longer has its snapshot's text.
		/// </summary>
		Task ApplyEditsAsync(IReadOnlyList<DocumentEdit> edits, CancellationToken cancellationToken);

		/// <summary>The stored text of an extension setting, or null when none is stored.</summary>
		Task<string?> ReadSettingAsync(string id, CancellationToken cancellationToken);

		/// <summary>Stores the text of an extension setting.</summary>
		Task WriteSettingAsync(string id, string value, CancellationToken cancellationToken);

		/// <summary>
		/// The id <see cref="SubscribeSettingChangesAsync"/> reports after the user switched the IDE's UI language; no
		/// extension setting has it (setting ids do not start with <c>$</c>).
		/// </summary>
		public const string UILanguageChangedId = "$OpenDevelop.UILanguage";

		/// <summary>
		/// Calls <paramref name="sink"/> (from any thread, without waiting) with the id of an extension setting after its
		/// stored value changed, and with <see cref="UILanguageChangedId"/> after the UI language changed, until the
		/// result is disposed.
		/// </summary>
		Task<IDisposable> SubscribeSettingChangesAsync(Action<string> sink, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host cannot report setting changes.");

		/// <summary>Stores several settings (ids distinct), in order; a host may store them in one step.</summary>
		async Task WriteSettingsAsync(IReadOnlyList<KeyValuePair<string, string>> values, CancellationToken cancellationToken)
		{
			foreach (KeyValuePair<string, string> value in values)
				await WriteSettingAsync(value.Key, value.Value, cancellationToken).ConfigureAwait(false);
		}

		/// <summary>
		/// Runs the debugger visualizer object source registered under <paramref name="objectSourceId"/> on its value in the
		/// program being debugged: its GetData output when <paramref name="message"/> is null, otherwise its answer.
		/// </summary>
		Task<byte[]> RequestVisualizerDataAsync(int objectSourceId, byte[]? message, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host has no debugger visualizer object sources.");

		/// <summary>Replaces the value of the object source <paramref name="objectSourceId"/> with the one it creates from <paramref name="message"/>.</summary>
		Task ReplaceVisualizerTargetAsync(int objectSourceId, byte[] message, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host has no debugger visualizer object sources.");

		/// <summary>The recently opened solutions and projects, most recent first.</summary>
		Task<IReadOnlyList<string>> GetRecentSolutionsAsync(CancellationToken cancellationToken);

		/// <summary>Opens a solution or project file (a full path) in place of the open one; whether it opened.</summary>
		Task<bool> OpenSolutionAsync(string path, CancellationToken cancellationToken);

		/// <summary>A snapshot of the open solution, or null when none is open.</summary>
		Task<OpenDevelop.Extensibility.Workspaces.SolutionSnapshot?> GetSolutionAsync(CancellationToken cancellationToken);

		/// <summary>The .NET SDK the IDE builds with, or null.</summary>
		Task<OpenDevelop.Extensibility.Workspaces.DotNetSdkSnapshot?> GetDotNetSdkAsync(CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host does not report its .NET SDK.");

		/// <summary>
		/// A snapshot of the open solution that needs to hold only the projects with one of these full paths or GUIDs, or
		/// whose capabilities satisfy <paramref name="capabilities"/> (<see cref="OpenDevelop.Extensibility.ProjectCapability.Satisfies"/>);
		/// a null key matches nothing, and with no key at all every project is wanted. Without <paramref name="includeItems"/>
		/// the projects' Files, references, folders, launch profiles and output groups may be left empty. The host can skip copying the rest; callers still
		/// filter, so the default, the whole solution, is correct too. Null when no solution is open.
		/// </summary>
		Task<OpenDevelop.Extensibility.Workspaces.SolutionSnapshot?> GetSolutionProjectsAsync(string[]? projectPaths, Guid[]? projectGuids, string? capabilities, bool includeItems, CancellationToken cancellationToken)
			=> GetSolutionAsync(cancellationToken);

		/// <summary>
		/// Calls <paramref name="sink"/> (from any thread, without waiting) for each document event until the result is
		/// disposed. A host that implements the overload with the old path should forward this one to it.
		/// </summary>
		Task<IDisposable> SubscribeDocumentEventsAsync(Action<OpenDevelop.Extensibility.Documents.DocumentEventKind, string> sink, CancellationToken cancellationToken);

		/// <summary>
		/// As the overload above, with the previous path of a renamed document (null for every other event). By default
		/// it subscribes through that overload, so renames carry no old path.
		/// </summary>
		Task<IDisposable> SubscribeDocumentEventsAsync(Action<OpenDevelop.Extensibility.Documents.DocumentEventKind, string, string?> sink, CancellationToken cancellationToken)
			=> SubscribeDocumentEventsAsync((kind, path) => sink(kind, path, null), cancellationToken);

		/// <summary>
		/// Calls <paramref name="sink"/> (from any thread, without waiting) with the full path of an open text editor's
		/// file after its text changed, once per burst of changes, until the result is disposed.
		/// </summary>
		Task<IDisposable> SubscribeTextChangesAsync(Action<string> sink, CancellationToken cancellationToken);

		/// <summary>
		/// Calls <paramref name="sink"/> (from any thread, without waiting) with the solution path and, for a project
		/// event, the project path, for each event of <c>SolutionEventKind</c>, until the result is disposed.
		/// </summary>
		Task<IDisposable> SubscribeSolutionEventsAsync(Action<OpenDevelop.Extensibility.Workspaces.SolutionEventKind, string, string?> sink, CancellationToken cancellationToken);

		/// <summary>
		/// Calls <paramref name="sink"/> (from any thread, without waiting) for each file or folder the IDE creates, copies,
		/// deletes or renames: the kind, the path, the source path of a copy or rename, and whether it is a folder.
		/// </summary>
		Task<IDisposable> SubscribeFileOperationsAsync(Action<OpenDevelop.Extensibility.Workspaces.FileOperationKind, string, string?, bool> sink, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host does not report file operations.");

		/// <summary>
		/// Shows <paramref name="provider"/>'s badges on the Solution Explorer's nodes until the result is disposed. Only the
		/// IDE's own process can call a provider as the tree draws, so a host for out-of-process extensions does not offer it.
		/// </summary>
		Task<IDisposable> RegisterItemBadgeProviderAsync(OpenDevelop.Extensibility.Workspaces.IItemBadgeProvider provider, CancellationToken cancellationToken)
			=> throw new NotSupportedException("Item badges need RequiresInProcessHosting.");

		/// <summary>Asks the Solution Explorer for the badges of <paramref name="path"/> again, or of every node when it is null.</summary>
		void InvalidateItemBadges(string? path)
			=> throw new NotSupportedException("Item badges need RequiresInProcessHosting.");

		/// <summary>Applies project changes all or none (see <c>WorkspacesExtensibility.UpdateAsync</c>).</summary>
		Task UpdateWorkspaceAsync(IReadOnlyList<OpenDevelop.Extensibility.Workspaces.ProjectChange> changes, CancellationToken cancellationToken);

		/// <summary>Builds the projects, or the solution for null, as <c>WorkspacesExtensibility.BuildAsync</c> says.</summary>
		Task<OpenDevelop.Extensibility.Workspaces.WorkspaceBuildResult> BuildWorkspaceAsync(OpenDevelop.Extensibility.Workspaces.WorkspaceBuildAction action, IReadOnlyList<string>? projectPaths, IReadOnlyDictionary<string, string>? properties, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host does not build.");

		/// <summary>Builds and starts a project, or the startup projects for null; whether it was started.</summary>
		Task<bool> LaunchProjectAsync(string? projectPath, bool debug, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host does not start projects.");

		/// <summary>
		/// Starts a project as it was built. <paramref name="sink"/> is called in order, from any thread and without waiting,
		/// with each line of output and at last with the end of the program; it may be called before this returns.
		/// </summary>
		Task<IProjectSessionHandle> StartProjectSessionAsync(OpenDevelop.Extensibility.Workspaces.ProjectSessionRequest request, Action<ProjectSessionEvent> sink, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host does not start projects.");

		/// <summary>Reloads or unloads a project; whether that was done.</summary>
		Task<bool> SetProjectLoadedAsync(string projectPath, bool loaded, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host does not load projects.");

		/// <summary>The evaluated MSBuild properties of a project, null for the undefined ones.</summary>
		Task<IReadOnlyDictionary<string, string?>> GetProjectPropertiesAsync(string projectPath, IReadOnlyList<string> names, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host does not read project properties.");

		/// <summary>A project evaluated in a configuration (see <c>WorkspacesExtensibility.GetProjectConfigurationAsync</c>).</summary>
		Task<OpenDevelop.Extensibility.Workspaces.ProjectConfigurationSnapshot> GetProjectConfigurationAsync(string projectPath, string? configuration, string? platform, string? targetFramework, IReadOnlyList<string> propertyNames, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host does not read project configurations.");

		/// <summary>Shows (creating it the first time) the tool window whose type has this full name.</summary>
		Task ShowToolWindowAsync(string toolWindowType, bool activate, CancellationToken cancellationToken);

		Task SetClipboardTextAsync(string text, CancellationToken cancellationToken);
		Task OpenTerminalAsync(OpenDevelop.Extensibility.Shell.TerminalRequest request, CancellationToken cancellationToken);

		/// <summary>Types text into the running terminal started with this session key; false when there is none.</summary>
		Task<bool> SendTerminalTextAsync(string sessionKey, string text, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host has no integrated terminal.");
		Task AttachDebuggerAsync(int processId, CancellationToken cancellationToken);

		/// <summary>Starts a debug session through a Debug Adapter Protocol adapter.</summary>
		Task StartDebugAdapterAsync(OpenDevelop.Extensibility.Shell.DebugAdapterLaunch launch, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host has no debugger for debug adapters.");

		/// <summary>Runs a debug session through a Debug Adapter Protocol adapter to its end; the exit code, or null when unknown.</summary>
		Task<int?> RunDebugAdapterAsync(OpenDevelop.Extensibility.Shell.DebugAdapterLaunch launch, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host has no debugger for debug adapters.");

		/// <summary>Runs or debugs one file that needs no project, as Ctrl+F5 and F5 do in a folder workspace.</summary>
		Task StartFileAsync(string filePath, bool debug, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host cannot run files.");

		/// <summary>Debugs a .NET program in another environment, where the IDE's .NET debug adapter runs too.</summary>
		Task StartDotNetDebuggingAsync(OpenDevelop.Extensibility.Shell.DotNetDebugLaunch launch, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host has no .NET debugger.");

		/// <summary>Attaches to a .NET program in another environment, where the IDE's .NET debug adapter runs too.</summary>
		Task AttachDotNetDebuggerAsync(OpenDevelop.Extensibility.Shell.DotNetDebugAttach attach, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host has no .NET debugger.");

		/// <summary>Makes a folder with the .NET debug adapter's files for Linux.</summary>
		Task<OpenDevelop.Extensibility.Shell.DotNetDebugAdapter> PrepareDotNetDebugAdapterAsync(string architecture, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host has no .NET debugger.");
		Task<string?> ShowFolderPickerAsync(string title, string? initialDirectory, CancellationToken cancellationToken);

		/// <summary>Shows an open or save file dialog; the chosen full paths, or null when the user cancels.</summary>
		Task<IReadOnlyList<string>?> ShowFileDialogAsync(FileDialogRequest request, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host cannot show file dialogs.");

		/// <summary>
		/// Records a state an extension command set at run time (see <c>Command.SetEnabledState</c>,
		/// <c>SetVisibilityState</c> and <c>ToggleCommand.IsChecked</c>) for the command whose type has this full name, and
		/// updates its menu items, toolbar buttons and shortcuts. Null clears an enabled or visible override.
		/// </summary>
		Task SetCommandStateAsync(string commandType, CommandState state, bool? value, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host does not track command states.");

		/// <summary>
		/// Replaces the commands shown at the dynamic command anchor whose type has this full name (see
		/// <c>DynamicCommandAnchor.AddCommand</c>), in display order.
		/// </summary>
		Task SetDynamicCommandsAsync(string anchorType, IReadOnlyList<DynamicCommandInfo> commands, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host does not show dynamic commands.");

		/// <summary>
		/// Starts a progress entry for background work. For cancellable work, <paramref name="onCanceled"/> is called
		/// (from any thread) when the user cancels it.
		/// </summary>
		Task<IProgressSink> StartProgressAsync(string workDisplayName, bool cancellable, Action onCanceled, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host cannot report progress.");

		/// <summary>
		/// Shows a new set of results titled <paramref name="title"/> in the Search Results window; the matches added to
		/// the result appear as they come. <paramref name="onStopped"/> is called (from any thread) when the user stops it.
		/// </summary>
		Task<ISearchResultsSink> ShowSearchResultsAsync(string title, Action onStopped, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host has no Search Results window.");

		Task<bool> IsWorkspaceTrustedForAsync(OpenDevelop.Extensibility.Workspaces.WorkspaceCapability capability, CancellationToken cancellationToken);

		/// <summary>Runs an IDE command; completes when it is done.</summary>
		Task ExecuteIdeCommandAsync(OpenDevelop.Extensibility.Shell.IdeCommand command, CancellationToken cancellationToken);

		/// <summary>Hides an extension tool window: a pad is hidden, a document-area one closed; nothing when not shown.</summary>
		Task HideToolWindowAsync(string toolWindowType, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host cannot hide tool windows.");

		/// <summary>Closes a document-area extension tool window if it is open.</summary>
		Task CloseToolWindowAsync(string toolWindowType, CancellationToken cancellationToken);

		/// <summary>Removes a path from the recent solutions.</summary>
		Task RemoveRecentSolutionAsync(string path, CancellationToken cancellationToken);

		/// <summary>The IDE's name, version and copyright notice.</summary>
		Task<OpenDevelop.Extensibility.Shell.ProductInfo> GetProductInfoAsync(CancellationToken cancellationToken);

		/// <summary>Replaces the <c>${res:Name}</c> tags of <paramref name="text"/> with the IDE's string resources.</summary>
		Task<string> LocalizeAsync(string text, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host has no string resources.");

		/// <summary>Serves files with the registration's extensions from its language server for the rest of the session.</summary>
		Task RegisterLanguageServerAsync(OpenDevelop.Extensibility.Languages.LanguageServerRegistration registration, CancellationToken cancellationToken);

		/// <summary>Shows or updates the extension's status bar entry with <see cref="StatusBarItemInfo.Id"/>.</summary>
		Task SetStatusBarItemAsync(StatusBarItemInfo item, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host has no status bar.");

		/// <summary>Removes the status bar entry with this id; nothing happens when there is none.</summary>
		Task RemoveStatusBarItemAsync(string id, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host has no status bar.");

		/// <summary>New settings (a JSON object) for the language servers of a language id, told to the running ones.</summary>
		Task SetLanguageServerSettingsAsync(string languageId, string settings, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host does not run language servers.");

		/// <summary>A language server whose client requests and notifications <paramref name="client"/> answers.</summary>
		Task RegisterLanguageServerAsync(OpenDevelop.Extensibility.Languages.LanguageServerRegistration registration, OpenDevelop.Extensibility.Languages.ILanguageServerClient client, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host does not pass language server requests to extensions.");

		/// <summary>A test provider's report of the run <see cref="TestRunEventInfo.RunId"/> the IDE started.</summary>
		Task ReportTestRunEventAsync(TestRunEventInfo runEvent, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host runs no tests.");

		/// <summary>The tests of a project changed: the IDE discovers them again.</summary>
		Task InvalidateTestsAsync(string projectPath, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host runs no tests.");

		/// <summary>An LSP request about a document with the given content to the server of its extension; the JSON result or null.</summary>
		Task<string?> SendLanguageServerDocumentRequestAsync(string filePath, string text, string method, string parametersJson, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host does not send language server requests for extensions.");

		/// <summary>Closes a document a document request opened.</summary>
		Task CloseLanguageServerDocumentAsync(string filePath, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host does not send language server requests for extensions.");

		/// <summary>The notifications (method, JSON parameters) of the servers for an extension that document requests reached.</summary>
		Task<IDisposable> SubscribeLanguageServerNotificationsAsync(string extension, Action<string, string> sink, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host does not pass language server notifications to extensions.");

		/// <summary>Shows the IDE's language-service lenses for an extension under a provider id.</summary>
		Task ShowLanguageServiceLensesAsync(string providerId, string extension, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host does not show language service lenses.");

		/// <summary>Adds publishDiagnostics-shaped diagnostics to a file's language server's; null clears them.</summary>
		Task SetLanguageServerDiagnosticsAsync(string filePath, string? publishDiagnosticsJson, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host does not take language server diagnostics from extensions.");

		/// <summary>
		/// Replaces the diagnostics a reporter shows for one file (in the Error List and as editor squiggles); an empty
		/// list removes them. <paramref name="reporterName"/> keeps one reporter's diagnostics apart from another's.
		/// </summary>
		Task SetDiagnosticsAsync(string reporterName, string filePath, IReadOnlyList<OpenDevelop.Extensibility.Languages.DocumentDiagnostic> diagnostics, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host cannot show diagnostics.");

		/// <summary>
		/// Selects <paramref name="selections"/> in the text editor open on <paramref name="path"/>, if its text is still
		/// <paramref name="expectedText"/>; otherwise throws <see cref="DocumentChangedException"/>. The last range is the
		/// primary selection; a host whose editor cannot show all of them selects what it can and always the primary one.
		/// </summary>
		Task SetSelectionAsync(string path, string expectedText, IReadOnlyList<TextRange> selections, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host cannot set selections.");

		/// <summary>
		/// The editor options of the text editor open on <paramref name="path"/>, by option name (such as
		/// <c>Tabs/TabSize</c>), as invariant-culture text; null when the file is not open in a text editor.
		/// </summary>
		Task<IReadOnlyDictionary<string, string>?> GetEditorOptionsAsync(string path, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host cannot report editor options.");

		/// <summary>
		/// Calls <paramref name="sink"/> (from any thread, without waiting) after editor options may have changed, until the
		/// result is disposed. The host does not say which options or files; a subscriber reads the options again.
		/// </summary>
		Task<IDisposable> SubscribeEditorOptionChangesAsync(Action sink, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host cannot report editor option changes.");

		/// <summary>
		/// A CodeLens of the provider <paramref name="providerType"/> (its full type name) asked for its labels to be shown
		/// again (<see cref="Editor.CodeLens.Invalidate"/>). One-way; a host without CodeLens support ignores it.
		/// </summary>
		void InvalidateCodeLens(string providerType)
		{
		}

		/// <summary>
		/// Starts an instance of the service <paramref name="name"/> an extension shares (<see cref="BrokeredServiceConfiguration"/>)
		/// for one client, and returns the name of the pipe it waits for that client on; null when no extension offers it.
		/// </summary>
		Task<string?> OpenBrokeredServiceAsync(string name, Version version, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host has no services of other extensions.");

		/// <summary>A proxy implementing <paramref name="contract"/> for the service <paramref name="name"/>; null when no extension offers it.</summary>
		Task<object?> GetBrokeredServiceAsync(Type contract, string name, Version version, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host has no services of other extensions.");

		/// <summary>As <see cref="OpenBrokeredServiceAsync"/>, for every service of that name and version that starts.</summary>
		Task<IReadOnlyList<string>> OpenBrokeredServicesAsync(string name, Version version, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host has no services of other extensions.");

		/// <summary>As <see cref="GetBrokeredServiceAsync"/>, for every service of that name and version that starts.</summary>
		Task<IReadOnlyList<object>> GetBrokeredServicesAsync(Type contract, string name, Version version, CancellationToken cancellationToken)
			=> throw new NotSupportedException("This host has no services of other extensions.");

		/// <summary>
		/// The object in the IDE process that an in-process extension offers as <paramref name="contract"/>
		/// (<see cref="BrokeredServiceConfiguration(Type, Type)"/>); null when none does or the caller is in a process of its own.
		/// </summary>
		Task<object?> GetInProcessServiceAsync(Type contract, CancellationToken cancellationToken)
			=> Task.FromResult<object?>(null);

		/// <summary>Reports an exception an extension threw outside a command (in an event listener, say).</summary>
		void ReportError(Exception exception);
	}

	/// <summary>
	/// A choice prompt as the host shows it: a null <see cref="Title"/> is the IDE's; <see cref="CancelChoiceIndex"/> is
	/// the choice Escape picks, or -1.
	/// </summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record PromptRequest(string Message, string? Title, IReadOnlyList<string> Choices, int DefaultChoiceIndex, int CancelChoiceIndex)
	{
		/// <summary>The icon beside the message; none when null.</summary>
		public OpenDevelop.Extensibility.Shell.PromptIcon? Icon { get; init; }
	}

	/// <summary>A text prompt as the host shows it.</summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record InputPromptRequest(string Message, string? Title, string? DefaultText)
	{
		/// <summary>Why the previous text was rejected, shown under <see cref="Message"/>; null on the first prompt.</summary>
		public string? Error { get; init; }
	}

	/// <summary>What a <see cref="TestRunEventInfo"/> reports.</summary>
	public enum TestRunEventKind
	{
		Started,
		Result,
		Output,
	}

	/// <summary>One report of a test run as it crosses to the IDE (see <c>ITestResultSink</c>): a test started or ended, or output.</summary>
	public sealed record TestRunEventInfo(string RunId, TestRunEventKind Kind)
	{
		public string? TestId { get; init; }
		public OpenDevelop.Extensibility.Testing.TestOutcome Outcome { get; init; }
		public double? DurationMilliseconds { get; init; }
		public string? Message { get; init; }
		public string? StackTrace { get; init; }
		public string? FilePath { get; init; }
		public int Line { get; init; }
		public string? Text { get; init; }
	}

	/// <summary>
	/// A status bar entry as the IDE shows it: its text, tooltip, and the full name of the extension command a click runs
	/// (see <c>ShellExtensibility.SetStatusBarItemAsync</c>).
	/// </summary>
	public sealed record StatusBarItemInfo(string Id, string Text, string? Tooltip, string? CommandType)
	{
		/// <summary>The IDE image resource drawn before the text (an <see cref="ImageMoniker.Name"/>); null for none.</summary>
		public string? IconName { get; init; }
	}

	/// <summary>A dynamic command as the IDE shows it; its states are kept under <c>DynamicCommand.DynamicStateKey</c>.</summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record DynamicCommandInfo(string Id, string DisplayName, string? TooltipText, string? IconName, Commands.CommandFlags Flags);

	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public enum FileDialogKind
	{
		Open,
		OpenMultiple,
		Save,
	}

	/// <summary>
	/// A file dialog as the host shows it: <see cref="Filter"/> is in the WPF/WinForms form (<c>C# files|*.cs|All|*.*</c>,
	/// empty for every file) and <see cref="FilterIndex"/> is 0-based.
	/// </summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record FileDialogRequest(FileDialogKind Kind, string Title, string? InitialDirectory, string? InitialFileName, string Filter, int FilterIndex)
	{
		public static FileDialogRequest Create(FileDialogKind kind, FileDialogOptions options)
		{
			ArgumentNullException.ThrowIfNull(options);
			string filter = "";
			int index = 0;
			if (options.Filters != null) {
				var parts = new List<string>();
				foreach (DialogFilter entry in options.Filters.Filters)
					parts.Add(entry.Name + "|" + string.Join(";", entry.Extensions));
				filter = string.Join("|", parts);
				index = options.Filters.DefaultFilterIndex;
				if (index < 0 || index >= options.Filters.Filters.Count)
					throw new ArgumentOutOfRangeException(nameof(options), "DefaultFilterIndex is outside the filter list.");
			}
			return new FileDialogRequest(kind, options.Title ?? "", options.InitialDirectory, options.InitialFileName, filter, index);
		}
	}

	/// <summary>One edit of a batch: <see cref="Range"/> of <see cref="Document"/>'s snapshot text becomes <see cref="NewText"/>.</summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record DocumentEdit(TextDocumentSnapshot Document, TextRange Range, string NewText);

	/// <summary>Implemented by the IDE: where an output channel's text goes. <see cref="Write"/> is called from any thread.</summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public interface IOutputChannelSink
	{
		void Write(string text);
	}

	/// <summary>Implemented by the IDE: one progress entry. Called from any thread; disposing ends the entry.</summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public interface IProgressSink : IDisposable
	{
		/// <summary><paramref name="percentComplete"/> is 0 to 100 or null (unknown); <paramref name="description"/> is optional.</summary>
		void Report(int? percentComplete, string? description);
	}

	/// <summary>Implemented by the IDE: one set of search results. Called from any thread; disposing marks it complete.</summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public interface ISearchResultsSink : IDisposable
	{
		void Add(IReadOnlyList<OpenDevelop.Extensibility.Shell.SearchMatch> matches);
	}

	/// <summary>For the IDE: creates the objects extensions see.</summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public static class ExtensibilityHosting
	{
		public static OpenDevelopExtensibility CreateExtensibility(IExtensibilityHost host) => new OpenDevelopExtensibility(host);

		/// <summary>Asks the attached test provider <paramref name="provider"/> for the tests of <paramref name="projectPath"/>.</summary>
		public static Task<IReadOnlyList<OpenDevelop.Extensibility.Testing.TestItem>> DiscoverTestsAsync(ExtensionPart provider, string projectPath, CancellationToken cancellationToken)
		{
			if (provider is not OpenDevelop.Extensibility.Testing.TestProvider testProvider)
				throw new ArgumentException("Not a test provider: " + provider?.GetType().FullName, nameof(provider));
			ArgumentException.ThrowIfNullOrEmpty(projectPath);
			return testProvider.DiscoverTestsAsync(new OpenDevelop.Extensibility.Testing.TestDiscoveryContext(projectPath), cancellationToken);
		}

		/// <summary>
		/// Has the attached test provider <paramref name="provider"/> run tests; its reports go to the host as events of
		/// <paramref name="runId"/> (<see cref="IExtensibilityHost.ReportTestRunEventAsync"/>).
		/// </summary>
		public static Task RunTestsAsync(ExtensionPart provider, string runId, string projectPath, IReadOnlyList<string> testIds, bool debug, CancellationToken cancellationToken)
		{
			if (provider is not OpenDevelop.Extensibility.Testing.TestProvider testProvider)
				throw new ArgumentException("Not a test provider: " + provider?.GetType().FullName, nameof(provider));
			ArgumentException.ThrowIfNullOrEmpty(runId);
			ArgumentException.ThrowIfNullOrEmpty(projectPath);
			var sink = OpenDevelop.Extensibility.Testing.TestingExtensibility.CreateSink(provider.Extensibility.Host, runId);
			return testProvider.RunTestsAsync(new OpenDevelop.Extensibility.Testing.TestRunContext(projectPath, testIds?.ToArray() ?? Array.Empty<string>(), debug, sink), cancellationToken);
		}

		/// <summary>
		/// Connects <paramref name="target"/> to the object source the host registered under <paramref name="objectSourceId"/>
		/// (0 for none), so its <see cref="DebuggerVisualizers.VisualizerTarget.ObjectSource"/> reaches the debugger.
		/// </summary>
		public static DebuggerVisualizers.VisualizerTarget ConnectObjectSource(DebuggerVisualizers.VisualizerTarget target, OpenDevelopExtensibility extensibility, int objectSourceId)
		{
			ArgumentNullException.ThrowIfNull(target);
			ArgumentNullException.ThrowIfNull(extensibility);
			if (objectSourceId != 0) {
				IExtensibilityHost host = extensibility.Host;
				target.ObjectSource = new DebuggerVisualizers.VisualizerObjectSourceClient(
					(message, ct) => host.RequestVisualizerDataAsync(objectSourceId, message, ct),
					(message, ct) => host.ReplaceVisualizerTargetAsync(objectSourceId, message, ct));
			}
			return target;
		}

		public static void AttachPart(ExtensionPart part, OpenDevelopExtensibility extensibility)
		{
			if (part == null)
				throw new ArgumentNullException(nameof(part));
			ExtensionPart.Attach(part, extensibility ?? throw new ArgumentNullException(nameof(extensibility)));
			if (part is OpenDevelop.Extensibility.ToolWindows.ToolWindow window)
				extensibility.LiveToolWindows[window.GetType()] = window;
		}

		/// <summary>
		/// Forgets a tool window the host closed (call before disposing it), so <c>Shell().GetToolWindow&lt;T&gt;()</c> no
		/// longer returns it. A newer instance of the same type is kept.
		/// </summary>
		public static void ReleaseToolWindow(OpenDevelop.Extensibility.ToolWindows.ToolWindow window, OpenDevelopExtensibility extensibility)
		{
			ArgumentNullException.ThrowIfNull(window);
			ArgumentNullException.ThrowIfNull(extensibility);
			((System.Collections.Generic.ICollection<System.Collections.Generic.KeyValuePair<Type, OpenDevelop.Extensibility.ToolWindows.ToolWindow>>)extensibility.LiveToolWindows)
				.Remove(new System.Collections.Generic.KeyValuePair<Type, OpenDevelop.Extensibility.ToolWindows.ToolWindow>(window.GetType(), window));
		}

		/// <summary>Tells <paramref name="control"/> the IDE showed it: its ControlLoadedAsync runs the first time only.</summary>
		public static Task NotifyControlLoadedAsync(OpenDevelop.Extensibility.ToolWindows.RemoteUserControl control)
		{
			if (control == null)
				throw new ArgumentNullException(nameof(control));
			return control.LoadOnceAsync(CancellationToken.None);
		}

		/// <summary>
		/// Tells a tool window its content became visible (true) or not: calls OnShowAsync or OnHideAsync once per change,
		/// in order, on the thread pool. The task completes when that call has.
		/// </summary>
		public static Task NotifyToolWindowVisibilityAsync(OpenDevelop.Extensibility.ToolWindows.ToolWindow window, bool visible)
		{
			if (window == null)
				throw new ArgumentNullException(nameof(window));
			return window.NotifyVisibilityAsync(visible);
		}

		/// <summary>
		/// True for a contributed text view listener: an <see cref="ExtensionPart"/> (not a command or a tool window) that
		/// implements <see cref="ITextViewOpenClosedListener"/> or <see cref="ITextViewChangedListener"/>.
		/// </summary>
		public static bool IsTextViewListener(Type type)
			=> type != null && type.IsClass && !type.IsAbstract && typeof(ExtensionPart).IsAssignableFrom(type)
				&& !typeof(OpenDevelop.Extensibility.Commands.Command).IsAssignableFrom(type)
				&& !typeof(OpenDevelop.Extensibility.ToolWindows.ToolWindow).IsAssignableFrom(type)
				&& (typeof(ITextViewOpenClosedListener).IsAssignableFrom(type) || typeof(ITextViewChangedListener).IsAssignableFrom(type));

		/// <summary>True for a contributed <see cref="Languages.LanguageServerProvider"/>.</summary>
		public static bool IsLanguageServerProvider(Type type)
			=> type != null && type.IsClass && !type.IsAbstract && typeof(Languages.LanguageServerProvider).IsAssignableFrom(type);

		/// <summary>
		/// True for a part the IDE activates once at startup instead of running it: a text view listener or a language
		/// server provider (see <see cref="ActivateTextViewListenerAsync"/>).
		/// </summary>
		public static bool IsActivatedAtStartup(Type type) => IsTextViewListener(type) || IsLanguageServerProvider(type);

		/// <summary>
		/// Activates an attached and initialized part of <see cref="IsActivatedAtStartup"/> until the returned object is
		/// disposed: a text view listener is told about the views it applies to (the ones open now, then each one opened,
		/// edited or closed); a language server provider registers its documents and serves its server sessions.
		/// </summary>
		public static async Task<IDisposable> ActivateTextViewListenerAsync(ExtensionPart listener, CancellationToken cancellationToken)
		{
			if (listener == null)
				throw new ArgumentNullException(nameof(listener));
			if (listener is Languages.LanguageServerProvider provider)
				return await Languages.LanguageServerProvider.StartAsync(provider, cancellationToken).ConfigureAwait(false);
			if (!IsTextViewListener(listener.GetType()))
				throw new ArgumentException(listener.GetType() + " is not a text view listener.", nameof(listener));
			var activation = new TextViewListenerActivation(listener.Extensibility.Host, listener);
			try {
				await activation.StartAsync(cancellationToken).ConfigureAwait(false);
			} catch {
				activation.Dispose();
				throw;
			}
			return activation;
		}

		/// <summary>The assembly's [Contribution] dynamic command anchors.</summary>
		public static IEnumerable<Type> DynamicCommandAnchorTypes(System.Reflection.Assembly assembly)
		{
			Type[] types;
			try {
				types = assembly.GetTypes();
			} catch (System.Reflection.ReflectionTypeLoadException ex) {
				types = ex.Types.Where(t => t != null).ToArray()!;
			}
			return types.Where(t => typeof(Commands.DynamicCommandAnchor).IsAssignableFrom(t) && !t.IsAbstract
				&& t.IsDefined(typeof(ContributionAttribute), inherit: false));
		}

		/// <summary>Whether the anchor creates its items when its menu opens (it overrides <c>CreateMenuItems</c>).</summary>
		public static bool CreatesMenuItems(Type anchorType)
			=> anchorType.GetMethod(nameof(Commands.DynamicCommandAnchor.CreateMenuItems),
				System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
				new[] { typeof(Commands.IClientContext) })!.DeclaringType != typeof(Commands.DynamicCommandAnchor);

		/// <summary>The items the anchor shows for a menu opening for <paramref name="context"/>.</summary>
		public static IReadOnlyList<Commands.DynamicMenuItem> CreateMenuItems(IServiceProvider provider, Type anchorType, Commands.IClientContext context)
			=> ((Commands.DynamicCommandAnchor)provider.GetService(anchorType)!).CreateMenuItems(context);

		/// <summary>
		/// The command <paramref name="id"/> of the anchor whose full type name is <paramref name="anchorType"/>, from the
		/// extension's service provider (built with <see cref="InitializeServices"/>).
		/// </summary>
		/// <exception cref="ArgumentException">The assembly has no such anchor, or the anchor no such command.</exception>
		public static Commands.DynamicCommand FindDynamicCommand(IServiceProvider provider, System.Reflection.Assembly assembly, string anchorType, string id)
		{
			if (provider == null)
				throw new ArgumentNullException(nameof(provider));
			Type type = DynamicCommandAnchorTypes(assembly).FirstOrDefault(t => t.FullName == anchorType)
				?? throw new ArgumentException("No dynamic command anchor " + anchorType, nameof(anchorType));
			var anchor = (Commands.DynamicCommandAnchor)provider.GetService(type)!;
			return anchor.FindCommand(id) ?? throw new ArgumentException($"{anchorType} has no command '{id}'.", nameof(id));
		}

		public static void InitializeServices(Extension extension, Microsoft.Extensions.DependencyInjection.IServiceCollection services)
		{
			if (extension == null)
				throw new ArgumentNullException(nameof(extension));
			// One instance of each [Contribution] dynamic command anchor, attached to the extensibility object the host
			// registered: commands receive it by constructor injection, and the IDE finds it to run its commands.
			foreach (Type anchorType in DynamicCommandAnchorTypes(extension.GetType().Assembly))
				Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(services, anchorType, provider => {
					var anchor = (ExtensionPart)Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance(provider, anchorType);
					ExtensionPart.Attach(anchor, (OpenDevelopExtensibility)provider.GetService(typeof(OpenDevelopExtensibility))!);
					return anchor;
				});
			Editor.ClassificationTypeConfiguration.RegisterContributions(extension.GetType().Assembly);
			extension.InitializeServices(services);
		}

		/// <summary>
		/// Starts the extension once its services are built: its <c>OnInitializedAsync</c> runs on the thread pool, and the
		/// task is its outcome, which the host reports and no contribution waits for.
		/// </summary>
		public static Task StartExtensionAsync(Extension extension, IServiceProvider provider)
			=> (extension ?? throw new ArgumentNullException(nameof(extension))).StartAsync(provider ?? throw new ArgumentNullException(nameof(provider)));

		/// <summary>The feature flag and the default (as stored text) of a setting's <c>AlternateDefault</c>, for the manifest; nulls when it has none.</summary>
		public static (string? FlagName, string? Default) AlternateDefaultOf(Settings.Setting setting)
			=> (setting ?? throw new ArgumentNullException(nameof(setting))) is { AlternateDefaultFlag: { } flag } ? (flag, setting.FormatAlternateDefault()) : (null, null);

		/// <summary>Cancels the extension's <c>ShutdownToken</c>: called before its parts, and then the extension itself, are disposed.</summary>
		public static void SignalShutdown(Extension extension)
			=> (extension ?? throw new ArgumentNullException(nameof(extension))).SignalShutdown();
	}
}
