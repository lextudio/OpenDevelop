using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.Workspaces;
using StreamJsonRpc;

namespace OpenDevelop.Extensibility.Remoting
{
	/// <summary>
	/// Runs in the extension process: the <see cref="IExtensibilityHost"/> that forwards every call to the IDE's
	/// <see cref="ExtensibilityHostServer"/>, so the API areas work unchanged out of process.
	/// </summary>
	public sealed class RemoteExtensibilityHost : IExtensibilityHost, IDisposable
	{
		readonly JsonRpc rpc;
		readonly IExtensibilityHostRpc server;
		readonly ConcurrentDictionary<int, Action<DocumentEventKind, string, string?>> sinks = new();
		readonly ConcurrentDictionary<int, Action<SolutionEventKind, string, string?>> solutionSinks = new();
		readonly ConcurrentDictionary<int, Action<ProjectSessionEvent>> projectSessionSinks = new();
		readonly ConcurrentDictionary<int, Action<FileOperationKind, string, string?, bool>> fileOperationSinks = new();
		readonly ConcurrentDictionary<int, Action<string>> textSinks = new();
		readonly ConcurrentDictionary<int, Action<string>> settingSinks = new();
		readonly ConcurrentDictionary<int, Action> optionSinks = new();
		readonly ConcurrentDictionary<int, Action> progressCancels = new();
		readonly ConcurrentDictionary<int, Action> searchStops = new();
		readonly ConcurrentDictionary<int, Action<string, string>> languageServerSinks = new();
		readonly ConcurrentDictionary<int, Languages.ILanguageServerClient> languageServerClients = new();
		int nextLanguageServerClientId;
		int nextProgressId;
		int nextSubscriptionId;

		/// <summary>Uses <paramref name="rpc"/>, which the caller starts listening on (after adding its own targets).</summary>
		internal RemoteExtensibilityHost(JsonRpc rpc)
		{
			this.rpc = rpc;
			rpc.AddLocalRpcMethod(ExtensibilityRpcNames.DocumentEvent, new Action<int, DocumentEventKind, string, string?>(OnDocumentEvent));
			rpc.AddLocalRpcMethod(ExtensibilityRpcNames.TextChanged, new Action<int, string>(OnTextChanged));
			rpc.AddLocalRpcMethod(ExtensibilityRpcNames.SettingChanged, new Action<int, string>(OnSettingChanged));
			rpc.AddLocalRpcMethod(ExtensibilityRpcNames.EditorOptionsChanged, new Action<int>(OnEditorOptionsChanged));
			rpc.AddLocalRpcMethod(ExtensibilityRpcNames.SolutionEvent, new Action<int, SolutionEventKind, string, string?>(OnSolutionEvent));
			rpc.AddLocalRpcMethod(ExtensibilityRpcNames.ProjectSessionEvent, new Action<int, ProjectSessionEvent>(OnProjectSessionEvent));
			rpc.AddLocalRpcMethod(ExtensibilityRpcNames.FileOperation, new Action<int, FileOperationKind, string, string?, bool>(OnFileOperation));
			rpc.AddLocalRpcMethod(ExtensibilityRpcNames.ProgressCanceled, new Action<int>(OnProgressCanceled));
			rpc.AddLocalRpcMethod(ExtensibilityRpcNames.SearchResultsStopped, new Action<int>(OnSearchResultsStopped));
			rpc.AddLocalRpcMethod(ExtensibilityRpcNames.LanguageServerClientRequest, new Func<int, string, string, CancellationToken, Task<string?>>(OnLanguageServerClientRequest));
			rpc.AddLocalRpcMethod(ExtensibilityRpcNames.LanguageServerClientNotification, new Action<int, string, string>(OnLanguageServerClientNotification));
			rpc.AddLocalRpcMethod(ExtensibilityRpcNames.LanguageServerNotification, new Action<int, string, string>(OnLanguageServerNotification));
			server = rpc.Attach<IExtensibilityHostRpc>();
		}

		public static RemoteExtensibilityHost Connect(Stream stream)
		{
			var host = new RemoteExtensibilityHost(new JsonRpc(stream ?? throw new ArgumentNullException(nameof(stream))));
			host.rpc.StartListening();
			return host;
		}

		/// <summary>Completes when the IDE disconnects.</summary>
		public Task Completion => rpc.Completion;

		void OnDocumentEvent(int subscriptionId, DocumentEventKind kind, string path, string? oldPath)
		{
			if (sinks.TryGetValue(subscriptionId, out var sink))
				sink(kind, path, oldPath);
		}

		void OnTextChanged(int subscriptionId, string path)
		{
			if (textSinks.TryGetValue(subscriptionId, out var sink))
				sink(path);
		}

		void OnSettingChanged(int subscriptionId, string settingId)
		{
			if (settingSinks.TryGetValue(subscriptionId, out var sink))
				sink(settingId);
		}

		void OnEditorOptionsChanged(int subscriptionId)
		{
			if (optionSinks.TryGetValue(subscriptionId, out var sink))
				sink();
		}

		Task<string?> OnLanguageServerClientRequest(int clientId, string method, string parametersJson, CancellationToken cancellationToken)
			=> languageServerClients.TryGetValue(clientId, out var client)
				? client.HandleRequestAsync(method, parametersJson, cancellationToken)
				: Task.FromResult<string?>(null);

		void OnLanguageServerClientNotification(int clientId, string method, string parametersJson)
		{
			if (languageServerClients.TryGetValue(clientId, out var client))
				client.HandleNotification(method, parametersJson);
		}

		void OnLanguageServerNotification(int subscriptionId, string method, string parametersJson)
		{
			if (languageServerSinks.TryGetValue(subscriptionId, out var sink))
				sink(method, parametersJson);
		}

		void OnSolutionEvent(int subscriptionId, SolutionEventKind kind, string solutionPath, string? projectPath)
		{
			if (solutionSinks.TryGetValue(subscriptionId, out var sink))
				sink(kind, solutionPath, projectPath);
		}

		void OnFileOperation(int subscriptionId, FileOperationKind kind, string path, string? sourcePath, bool isDirectory)
		{
			if (fileOperationSinks.TryGetValue(subscriptionId, out var sink))
				sink(kind, path, sourcePath, isDirectory);
		}

		static async Task<T> Call<T>(Func<Task<T>> call)
		{
			try {
				return await call().ConfigureAwait(false);
			} catch (RemoteInvocationException ex) when (ex.ErrorCode == ExtensibilityRpcFault.ErrorCode && ex.ErrorData is JToken data
				&& data.ToObject<ExtensibilityRpcFault>() is { } fault) {
				throw fault.ToException();
			}
		}

		static Task Call(Func<Task> call) => Call(async () => { await call().ConfigureAwait(false); return true; });

		public Task<int> ShowPromptAsync(PromptRequest request, CancellationToken cancellationToken)
			=> Call(() => server.ShowPromptAsync(request, cancellationToken));

		public Task<string?> ShowInputPromptAsync(InputPromptRequest request, CancellationToken cancellationToken)
			=> Call(() => server.ShowInputPromptAsync(request, cancellationToken));

		/// <summary>Set by <see cref="ExtensionProcess"/>: mirrors a dialog's data context and returns its description.</summary>
		internal Func<object, string, RemoteToolWindowContent>? RegisterDialog;
		/// <summary>Set by <see cref="ExtensionProcess"/>: releases what <see cref="RegisterDialog"/> created.</summary>
		internal Action<int>? CloseDialog;

		public async Task<DialogResult> ShowDialogAsync(object dataContext, string xaml, string title, DialogOption options, CancellationToken cancellationToken)
		{
			if (RegisterDialog is null || CloseDialog is null)
				throw new NotSupportedException("This connection cannot show dialogs.");
			RemoteToolWindowContent content = RegisterDialog(dataContext, xaml);
			try {
				return await Call(() => server.ShowDialogAsync(content, title, options, cancellationToken)).ConfigureAwait(false);
			} finally {
				CloseDialog(content.Id);
			}
		}

		public Task OpenDocumentAsync(string path, CancellationToken cancellationToken)
			=> Call(() => server.OpenDocumentAsync(path, cancellationToken));

		public Task OpenDocumentAsync(string path, OpenDevelop.Extensibility.Documents.OpenDocumentOptions options, CancellationToken cancellationToken)
			=> Call(() => server.OpenDocumentWithOptionsAsync(path, options, cancellationToken));

		public Task SaveDocumentAsync(string path, CancellationToken cancellationToken)
			=> Call(() => server.SaveDocumentAsync(path, cancellationToken));

		public Task ReloadDocumentAsync(string path, CancellationToken cancellationToken)
			=> Call(() => server.ReloadDocumentAsync(path, cancellationToken));

		public Task<bool> SaveDocumentAsAsync(string path, string newPath, CancellationToken cancellationToken)
			=> Call(() => server.SaveDocumentAsAsync(path, newPath, cancellationToken));

		public Task<bool> SaveDocumentCopyAsync(string path, string newPath, CancellationToken cancellationToken)
			=> Call(() => server.SaveDocumentCopyAsync(path, newPath, cancellationToken));

		public Task<bool> RenameDocumentAsync(string path, string newPath, CancellationToken cancellationToken)
			=> Call(() => server.RenameDocumentAsync(path, newPath, cancellationToken));

		public Task SaveAllDocumentsAsync(CancellationToken cancellationToken)
			=> Call(() => server.SaveAllDocumentsAsync(cancellationToken));

		public Task<bool> CloseDocumentAsync(string path, OpenDevelop.Extensibility.Documents.SaveDocumentOption saveOption, CancellationToken cancellationToken)
			=> Call(() => server.CloseDocumentAsync(path, saveOption, cancellationToken));

		public Task<string> GetDocumentTextAsync(string path, CancellationToken cancellationToken)
			=> Call(() => server.GetDocumentTextAsync(path, cancellationToken));

		public Task<IReadOnlyList<string>> GetOpenDocumentsAsync(CancellationToken cancellationToken)
			=> Call(() => server.GetOpenDocumentsAsync(cancellationToken));

		public async Task<IOutputChannelSink> CreateOutputChannelAsync(string displayName, CancellationToken cancellationToken)
		{
			int id = await Call(() => server.CreateOutputChannelAsync(displayName, cancellationToken)).ConfigureAwait(false);
			return new ChannelSink(this, id);
		}

		public Task<TextViewSnapshot?> GetTextViewAsync(string path, CancellationToken cancellationToken)
			=> Call(() => server.GetTextViewAsync(path, cancellationToken));

		public Task<IReadOnlyDictionary<string, string>?> GetEditorOptionsAsync(string path, CancellationToken cancellationToken)
			=> Call(() => server.GetEditorOptionsAsync(path, cancellationToken));

		public Task SetSelectionAsync(string path, string expectedText, IReadOnlyList<TextRange> selections, CancellationToken cancellationToken)
			=> Call(() => server.SetSelectionAsync(path, expectedText, selections, cancellationToken));

		public Task ApplyEditsAsync(IReadOnlyList<DocumentEdit> edits, CancellationToken cancellationToken)
			=> Call(() => server.ApplyEditsAsync(edits, cancellationToken));

		public Task<string?> ReadSettingAsync(string id, CancellationToken cancellationToken)
			=> Call(() => server.ReadSettingAsync(id, cancellationToken));

		public async Task<byte[]> RequestVisualizerDataAsync(int objectSourceId, byte[]? message, CancellationToken cancellationToken)
			=> Convert.FromBase64String(await Call(() => server.RequestVisualizerDataAsync(objectSourceId, message == null ? null : Convert.ToBase64String(message), cancellationToken)).ConfigureAwait(false));

		public Task ReplaceVisualizerTargetAsync(int objectSourceId, byte[] message, CancellationToken cancellationToken)
			=> Call(() => server.ReplaceVisualizerTargetAsync(objectSourceId, Convert.ToBase64String(message ?? throw new ArgumentNullException(nameof(message))), cancellationToken));

		public Task WriteSettingAsync(string id, string value, CancellationToken cancellationToken)
			=> Call(() => server.WriteSettingAsync(id, value, cancellationToken));

		public Task<IReadOnlyList<string>> GetRecentSolutionsAsync(CancellationToken cancellationToken)
			=> Call(() => server.GetRecentSolutionsAsync(cancellationToken));

		public Task<bool> OpenSolutionAsync(string path, CancellationToken cancellationToken)
			=> Call(() => server.OpenSolutionAsync(path, cancellationToken));

		public Task<SolutionSnapshot?> GetSolutionAsync(CancellationToken cancellationToken)
			=> Call(() => server.GetSolutionAsync(cancellationToken));

		public Task<DotNetSdkSnapshot?> GetDotNetSdkAsync(CancellationToken cancellationToken)
			=> Call(() => server.GetDotNetSdkAsync(cancellationToken));

		public Task<SolutionSnapshot?> GetSolutionProjectsAsync(string[]? projectPaths, Guid[]? projectGuids, string? capabilities, bool includeItems, CancellationToken cancellationToken)
			=> Call(() => server.GetSolutionProjectsAsync(projectPaths, projectGuids, capabilities, includeItems, cancellationToken));

		public Task<IDisposable> SubscribeDocumentEventsAsync(Action<DocumentEventKind, string> sink, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(sink);
			return SubscribeDocumentEventsAsync((kind, path, oldPath) => sink(kind, path), cancellationToken);
		}

		public async Task<IDisposable> SubscribeDocumentEventsAsync(Action<DocumentEventKind, string, string?> sink, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(sink);
			// Register before asking, so an event the server sends right away finds its sink.
			int id = Interlocked.Increment(ref nextSubscriptionId);
			sinks[id] = sink;
			try {
				await Call(() => server.SubscribeDocumentEventsAsync(id, cancellationToken)).ConfigureAwait(false);
			} catch {
				sinks.TryRemove(id, out _);
				throw;
			}
			return new Subscription(this, id);
		}

		public async Task<IDisposable> SubscribeTextChangesAsync(Action<string> sink, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(sink);
			int id = Interlocked.Increment(ref nextSubscriptionId);
			textSinks[id] = sink;
			try {
				await Call(() => server.SubscribeTextChangesAsync(id, cancellationToken)).ConfigureAwait(false);
			} catch {
				textSinks.TryRemove(id, out _);
				throw;
			}
			return new Subscription(this, id);
		}

		public async Task<IDisposable> SubscribeSettingChangesAsync(Action<string> sink, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(sink);
			int id = Interlocked.Increment(ref nextSubscriptionId);
			settingSinks[id] = sink;
			try {
				await Call(() => server.SubscribeSettingChangesAsync(id, cancellationToken)).ConfigureAwait(false);
			} catch {
				settingSinks.TryRemove(id, out _);
				throw;
			}
			return new Subscription(this, id);
		}

		public async Task<IDisposable> SubscribeEditorOptionChangesAsync(Action sink, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(sink);
			int id = Interlocked.Increment(ref nextSubscriptionId);
			optionSinks[id] = sink;
			try {
				await Call(() => server.SubscribeEditorOptionChangesAsync(id, cancellationToken)).ConfigureAwait(false);
			} catch {
				optionSinks.TryRemove(id, out _);
				throw;
			}
			return new Subscription(this, id);
		}

		public async Task<IDisposable> SubscribeSolutionEventsAsync(Action<SolutionEventKind, string, string?> sink, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(sink);
			// One id space with the document subscriptions, so Unsubscribe needs no kind.
			int id = Interlocked.Increment(ref nextSubscriptionId);
			solutionSinks[id] = sink;
			try {
				await Call(() => server.SubscribeSolutionEventsAsync(id, cancellationToken)).ConfigureAwait(false);
			} catch {
				solutionSinks.TryRemove(id, out _);
				throw;
			}
			return new Subscription(this, id);
		}

		public async Task<IDisposable> SubscribeFileOperationsAsync(Action<FileOperationKind, string, string?, bool> sink, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(sink);
			int id = Interlocked.Increment(ref nextSubscriptionId);
			fileOperationSinks[id] = sink;
			try {
				await Call(() => server.SubscribeFileOperationsAsync(id, cancellationToken)).ConfigureAwait(false);
			} catch {
				fileOperationSinks.TryRemove(id, out _);
				throw;
			}
			return new Subscription(this, id);
		}

		public Task UpdateWorkspaceAsync(IReadOnlyList<ProjectChange> changes, CancellationToken cancellationToken)
			=> Call(() => server.UpdateWorkspaceAsync(changes, cancellationToken));

		public Task<WorkspaceBuildResult> BuildWorkspaceAsync(WorkspaceBuildAction action, IReadOnlyList<string>? projectPaths, IReadOnlyDictionary<string, string>? properties, CancellationToken cancellationToken)
			=> Call(() => server.BuildWorkspaceAsync(action, projectPaths, properties, cancellationToken));

		public Task<bool> LaunchProjectAsync(string? projectPath, bool debug, CancellationToken cancellationToken)
			=> Call(() => server.LaunchProjectAsync(projectPath, debug, cancellationToken));

		public async Task<IProjectSessionHandle> StartProjectSessionAsync(ProjectSessionRequest request, Action<ProjectSessionEvent> sink, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(sink);
			int id = Interlocked.Increment(ref nextSubscriptionId);
			projectSessionSinks[id] = sink;
			try {
				int processId = await Call(() => server.StartProjectSessionAsync(id, request, cancellationToken)).ConfigureAwait(false);
				return new RemoteProjectSession(this, id, processId);
			} catch {
				projectSessionSinks.TryRemove(id, out _);
				throw;
			}
		}

		void OnProjectSessionEvent(int sessionId, ProjectSessionEvent e)
		{
			if (projectSessionSinks.TryGetValue(sessionId, out var sink))
				sink(e);
			if (e.HasExited)
				projectSessionSinks.TryRemove(sessionId, out _);
		}

		sealed class RemoteProjectSession(RemoteExtensibilityHost owner, int id, int processId) : IProjectSessionHandle
		{
			public int ProcessId => processId;
			public bool HasExited => !owner.projectSessionSinks.ContainsKey(id);
			public Task StopAsync(CancellationToken cancellationToken) => Call(() => owner.server.StopProjectSessionAsync(id, cancellationToken));
		}

		public Task<bool> SetProjectLoadedAsync(string projectPath, bool loaded, CancellationToken cancellationToken)
			=> Call(() => server.SetProjectLoadedAsync(projectPath, loaded, cancellationToken));

		public Task<IReadOnlyDictionary<string, string?>> GetProjectPropertiesAsync(string projectPath, IReadOnlyList<string> names, CancellationToken cancellationToken)
			=> Call(() => server.GetProjectPropertiesAsync(projectPath, names, cancellationToken));

		public Task<ProjectConfigurationSnapshot> GetProjectConfigurationAsync(string projectPath, string? configuration, string? platform, string? targetFramework, IReadOnlyList<string> propertyNames, CancellationToken cancellationToken)
			=> Call(() => server.GetProjectConfigurationAsync(projectPath, configuration, platform, targetFramework, propertyNames, cancellationToken));

		public Task ExecuteIdeCommandAsync(Shell.IdeCommand command, CancellationToken cancellationToken)
			=> Call(() => server.ExecuteIdeCommandAsync(command, cancellationToken));

		public Task CloseToolWindowAsync(string toolWindowType, CancellationToken cancellationToken)
			=> Call(() => server.CloseToolWindowAsync(toolWindowType, cancellationToken));

		public Task HideToolWindowAsync(string toolWindowType, CancellationToken cancellationToken)
			=> Call(() => server.HideToolWindowAsync(toolWindowType, cancellationToken));

		public Task RemoveRecentSolutionAsync(string path, CancellationToken cancellationToken)
			=> Call(() => server.RemoveRecentSolutionAsync(path, cancellationToken));

		public Task SetClipboardTextAsync(string text, CancellationToken cancellationToken)
			=> Call(() => server.SetClipboardTextAsync(text, cancellationToken));

		public Task RegisterLanguageServerAsync(Languages.LanguageServerRegistration registration, CancellationToken cancellationToken)
			=> Call(() => server.RegisterLanguageServerAsync(registration, cancellationToken));

		public async Task RegisterLanguageServerAsync(Languages.LanguageServerRegistration registration, Languages.ILanguageServerClient client, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(client);
			// The server lives for the IDE session, and so does its client.
			int id = Interlocked.Increment(ref nextLanguageServerClientId);
			languageServerClients[id] = client;
			try {
				await Call(() => server.RegisterLanguageServerWithClientAsync(registration, id, cancellationToken)).ConfigureAwait(false);
			} catch {
				languageServerClients.TryRemove(id, out _);
				throw;
			}
		}

		public Task<string?> SendLanguageServerDocumentRequestAsync(string filePath, string text, string method, string parametersJson, CancellationToken cancellationToken)
			=> Call(() => server.SendLanguageServerDocumentRequestAsync(filePath, text, method, parametersJson, cancellationToken));

		public Task CloseLanguageServerDocumentAsync(string filePath, CancellationToken cancellationToken)
			=> Call(() => server.CloseLanguageServerDocumentAsync(filePath, cancellationToken));

		public async Task<IDisposable> SubscribeLanguageServerNotificationsAsync(string extension, Action<string, string> sink, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(sink);
			int id = Interlocked.Increment(ref nextSubscriptionId);
			languageServerSinks[id] = sink;
			try {
				await Call(() => server.SubscribeLanguageServerNotificationsAsync(id, extension, cancellationToken)).ConfigureAwait(false);
			} catch {
				languageServerSinks.TryRemove(id, out _);
				throw;
			}
			return new Subscription(this, id);
		}

		public Task SetLanguageServerDiagnosticsAsync(string filePath, string? publishDiagnosticsJson, CancellationToken cancellationToken)
			=> Call(() => server.SetLanguageServerDiagnosticsAsync(filePath, publishDiagnosticsJson, cancellationToken));

		public Task ShowLanguageServiceLensesAsync(string providerId, string extension, CancellationToken cancellationToken)
			=> Call(() => server.ShowLanguageServiceLensesAsync(providerId, extension, cancellationToken));

		public Task SetDiagnosticsAsync(string reporterName, string filePath, IReadOnlyList<Languages.DocumentDiagnostic> diagnostics, CancellationToken cancellationToken)
			=> Call(() => server.SetDiagnosticsAsync(reporterName, filePath, diagnostics, cancellationToken));

		public Task OpenTerminalAsync(Shell.TerminalRequest request, CancellationToken cancellationToken)
			=> Call(() => server.OpenTerminalAsync(request, cancellationToken));

		public Task<bool> SendTerminalTextAsync(string sessionKey, string text, CancellationToken cancellationToken)
			=> Call(() => server.SendTerminalTextAsync(sessionKey, text, cancellationToken));

		public Task SetLanguageServerSettingsAsync(string languageId, string settings, CancellationToken cancellationToken)
			=> Call(() => server.SetLanguageServerSettingsAsync(languageId, settings, cancellationToken));

		public Task SetStatusBarItemAsync(StatusBarItemInfo item, CancellationToken cancellationToken)
			=> Call(() => server.SetStatusBarItemAsync(item, cancellationToken));

		public Task RemoveStatusBarItemAsync(string id, CancellationToken cancellationToken)
			=> Call(() => server.RemoveStatusBarItemAsync(id, cancellationToken));

		public Task ReportTestRunEventAsync(TestRunEventInfo runEvent, CancellationToken cancellationToken)
			=> Call(() => server.ReportTestRunEventAsync(runEvent, cancellationToken));

		public Task InvalidateTestsAsync(string projectPath, CancellationToken cancellationToken)
			=> Call(() => server.InvalidateTestsAsync(projectPath, cancellationToken));

		public Task AttachDebuggerAsync(int processId, CancellationToken cancellationToken)
			=> Call(() => server.AttachDebuggerAsync(processId, cancellationToken));

		public Task StartDebugAdapterAsync(Shell.DebugAdapterLaunch launch, CancellationToken cancellationToken)
			=> Call(() => server.StartDebugAdapterAsync(launch, cancellationToken));

		public Task<int?> RunDebugAdapterAsync(Shell.DebugAdapterLaunch launch, CancellationToken cancellationToken)
			=> Call(() => server.RunDebugAdapterAsync(launch, cancellationToken));

		public Task StartFileAsync(string filePath, bool debug, CancellationToken cancellationToken)
			=> Call(() => server.StartFileAsync(filePath, debug, cancellationToken));

		public Task StartDotNetDebuggingAsync(Shell.DotNetDebugLaunch launch, CancellationToken cancellationToken)
			=> Call(() => server.StartDotNetDebuggingAsync(launch, cancellationToken));

		public Task AttachDotNetDebuggerAsync(Shell.DotNetDebugAttach attach, CancellationToken cancellationToken)
			=> Call(() => server.AttachDotNetDebuggerAsync(attach, cancellationToken));

		public Task<Shell.DotNetDebugAdapter> PrepareDotNetDebugAdapterAsync(string architecture, CancellationToken cancellationToken)
			=> Call(() => server.PrepareDotNetDebugAdapterAsync(architecture, cancellationToken));

		public Task<string?> ShowFolderPickerAsync(string title, string? initialDirectory, CancellationToken cancellationToken)
			=> Call(() => server.ShowFolderPickerAsync(title, initialDirectory, cancellationToken));

		public Task<IReadOnlyList<string>?> ShowFileDialogAsync(FileDialogRequest request, CancellationToken cancellationToken)
			=> Call(() => server.ShowFileDialogAsync(request, cancellationToken));

		public Task SetCommandStateAsync(string commandType, CommandState state, bool? value, CancellationToken cancellationToken)
			=> Call(() => server.SetCommandStateAsync(commandType, state, value, cancellationToken));

		public Task SetDynamicCommandsAsync(string anchorType, IReadOnlyList<DynamicCommandInfo> commands, CancellationToken cancellationToken)
			=> Call(() => server.SetDynamicCommandsAsync(anchorType, commands, cancellationToken));

		public async Task<IProgressSink> StartProgressAsync(string workDisplayName, bool cancellable, Action onCanceled, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(onCanceled);
			int id = Interlocked.Increment(ref nextProgressId);
			progressCancels[id] = onCanceled;
			try {
				await Call(() => server.StartProgressAsync(id, workDisplayName, cancellable, cancellationToken)).ConfigureAwait(false);
			} catch {
				progressCancels.TryRemove(id, out _);
				throw;
			}
			return new ProgressSink(this, id);
		}

		public async Task<ISearchResultsSink> ShowSearchResultsAsync(string title, Action onStopped, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(onStopped);
			int id = Interlocked.Increment(ref nextProgressId);
			searchStops[id] = onStopped;
			try {
				await Call(() => server.ShowSearchResultsAsync(id, title, cancellationToken)).ConfigureAwait(false);
			} catch {
				searchStops.TryRemove(id, out _);
				throw;
			}
			return new SearchResultsSink(this, id);
		}

		void OnSearchResultsStopped(int resultsId)
		{
			if (searchStops.TryGetValue(resultsId, out Action? onStopped))
				_ = Task.Run(onStopped);
		}

		sealed class SearchResultsSink(RemoteExtensibilityHost owner, int id) : ISearchResultsSink
		{
			int disposed;

			public void Add(IReadOnlyList<Shell.SearchMatch> matches)
			{
				if (Volatile.Read(ref disposed) == 0)
					Notify(() => owner.server.AddSearchResults(id, matches));
			}

			public void Dispose()
			{
				if (Interlocked.Exchange(ref disposed, 1) != 0)
					return;
				owner.searchStops.TryRemove(id, out _);
				Notify(() => owner.server.EndSearchResults(id));
			}
		}

		void OnProgressCanceled(int progressId)
		{
			// Off the RPC dispatch: the extension's token callbacks run inside onCanceled.
			if (progressCancels.TryGetValue(progressId, out Action? onCanceled))
				_ = Task.Run(onCanceled);
		}

		public Task<bool> IsWorkspaceTrustedForAsync(Workspaces.WorkspaceCapability capability, CancellationToken cancellationToken)
			=> Call(() => server.IsWorkspaceTrustedForAsync(capability, cancellationToken));

		public Task<Shell.ProductInfo> GetProductInfoAsync(CancellationToken cancellationToken)
			=> Call(() => server.GetProductInfoAsync(cancellationToken));

		public Task<string> LocalizeAsync(string text, CancellationToken cancellationToken)
			=> Call(() => server.LocalizeAsync(text, cancellationToken));

		public Task ShowToolWindowAsync(string toolWindowType, bool activate, CancellationToken cancellationToken)
			=> Call(() => server.ShowToolWindowAsync(toolWindowType, activate, cancellationToken));

		public void ReportError(Exception exception)
		{
			ArgumentNullException.ThrowIfNull(exception);
			Notify(() => server.ReportError(exception.ToString()));
		}

		public void InvalidateCodeLens(string providerType)
		{
			ArgumentNullException.ThrowIfNull(providerType);
			Notify(() => server.InvalidateCodeLens(providerType));
		}

		public Task<string?> OpenBrokeredServiceAsync(string name, Version version, CancellationToken cancellationToken)
			=> Call(() => server.OpenBrokeredServiceAsync(name, version, cancellationToken));

		public async Task<object?> GetBrokeredServiceAsync(Type contract, string name, Version version, CancellationToken cancellationToken)
			=> await OpenBrokeredServiceAsync(name, version, cancellationToken).ConfigureAwait(false) is { } pipe
				? await BrokeredServicePipe.ConnectAsync(contract, pipe, cancellationToken).ConfigureAwait(false) : null;

		public Task<IReadOnlyList<string>> OpenBrokeredServicesAsync(string name, Version version, CancellationToken cancellationToken)
			=> Call(() => server.OpenBrokeredServicesAsync(name, version, cancellationToken));

		public async Task<IReadOnlyList<object>> GetBrokeredServicesAsync(Type contract, string name, Version version, CancellationToken cancellationToken)
			=> await BrokeredServicePipe.ConnectAllAsync(contract, await OpenBrokeredServicesAsync(name, version, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

		// One-way calls: a lost connection must not surface in an extension's output write or Dispose.
		static void Notify(Action send)
		{
			try {
				send();
			} catch (Exception ex) when (ex is ObjectDisposedException or ConnectionLostException) {
			}
		}

		public void Dispose() => rpc.Dispose();

		sealed class ChannelSink(RemoteExtensibilityHost owner, int id) : IOutputChannelSink
		{
			public void Write(string text) => Notify(() => owner.server.WriteOutput(id, text));
		}

		sealed class ProgressSink(RemoteExtensibilityHost owner, int id) : IProgressSink
		{
			int disposed;

			public void Report(int? percentComplete, string? description)
			{
				if (Volatile.Read(ref disposed) == 0)
					Notify(() => owner.server.ReportProgress(id, percentComplete, description));
			}

			public void Dispose()
			{
				if (Interlocked.Exchange(ref disposed, 1) != 0)
					return;
				owner.progressCancels.TryRemove(id, out _);
				Notify(() => owner.server.EndProgress(id));
			}
		}

		sealed class Subscription(RemoteExtensibilityHost owner, int id) : IDisposable
		{
			int disposed;

			public void Dispose()
			{
				if (Interlocked.Exchange(ref disposed, 1) != 0)
					return;
				owner.sinks.TryRemove(id, out _);
				owner.solutionSinks.TryRemove(id, out _);
				owner.fileOperationSinks.TryRemove(id, out _);
				owner.textSinks.TryRemove(id, out _);
				owner.settingSinks.TryRemove(id, out _);
				owner.optionSinks.TryRemove(id, out _);
				owner.languageServerSinks.TryRemove(id, out _);
				Notify(() => owner.server.Unsubscribe(id));
			}
		}
	}
}
