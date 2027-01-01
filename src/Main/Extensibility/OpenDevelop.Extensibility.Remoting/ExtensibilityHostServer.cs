using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.Workspaces;
using StreamJsonRpc;

namespace OpenDevelop.Extensibility.Remoting
{
	/// <summary>
	/// Runs in the IDE: serves the real <see cref="IExtensibilityHost"/> to one extension process over
	/// <paramref name="stream"/>. Disposing it (or the connection ending) closes the extension's output channels and
	/// event subscriptions.
	/// </summary>
	public sealed class ExtensibilityHostServer : IExtensibilityHostRpc, IDisposable
	{
		readonly IExtensibilityHost host;
		readonly JsonRpc rpc;
		readonly ConcurrentDictionary<int, IOutputChannelSink> channels = new();
		readonly ConcurrentDictionary<int, IDisposable> subscriptions = new();
		readonly ConcurrentDictionary<int, IProgressSink> progresses = new();
		readonly ConcurrentDictionary<int, IProjectSessionHandle> projectSessions = new();
		readonly ConcurrentDictionary<int, ISearchResultsSink> searchResults = new();
		int nextId;
		bool disconnected;

		ExtensibilityHostServer(IExtensibilityHost host, Stream stream)
		{
			this.host = host;
			rpc = new JsonRpc(stream);
			rpc.AddLocalRpcTarget<IExtensibilityHostRpc>(this, null);
			rpc.AddLocalRpcMethod(ExtensibilityRpcNames.DataContextChanged, new Action<int, int, string, RemoteValue>(OnDataContextChanged));
			rpc.AddLocalRpcMethod(ExtensibilityRpcNames.DataContextCollectionChanged, new Action<int, int, RemoteCollectionChange>(OnDataContextCollectionChanged));
			rpc.AddLocalRpcMethod(ExtensibilityRpcNames.DataContextCommandChanged, new Action<int, int, string, bool>(OnDataContextCommandChanged));
			rpc.AddLocalRpcMethod(ExtensibilityRpcNames.ToolWindowTitleChanged, new Action<int, string>(OnToolWindowTitleChanged));
			rpc.AddLocalRpcMethod(ExtensibilityRpcNames.ExternalSettingsChanged, new Action<string>(providerType => ExternalSettingsChanged?.Invoke(providerType)));
			rpc.AddLocalRpcMethod(ExtensibilityRpcNames.TextViewTagsUpdated, new Action<int, int, TextRange[], RemoteTextMarkerTag[]>(OnTextViewTagsUpdated));
			rpc.Disconnected += (_, _) => DisposeResources();
		}

		public static ExtensibilityHostServer Start(IExtensibilityHost host, Stream stream)
		{
			var server = new ExtensibilityHostServer(host ?? throw new ArgumentNullException(nameof(host)), stream ?? throw new ArgumentNullException(nameof(stream)));
			server.rpc.StartListening();
			return server;
		}

		/// <summary>
		/// Runs the extension's command <paramref name="commandType"/> (its full type name) in the extension process with
		/// a client context captured by the IDE. The command's own exception comes back as a
		/// <see cref="RemoteInvocationException"/>.
		/// </summary>
		public Task ExecuteCommandAsync(string commandType, string? activeDocumentPath, string? selectedPath, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync(nameof(IExtensionProcessRpc.ExecuteCommandAsync), new object?[] { commandType, activeDocumentPath, selectedPath }, cancellationToken);

		/// <summary>Runs a dynamic command of an anchor in the extension process, as <see cref="ExecuteCommandAsync"/>.</summary>
		public Task ExecuteDynamicCommandAsync(string anchorType, string id, string? activeDocumentPath, string? selectedPath, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync(nameof(IExtensionProcessRpc.ExecuteDynamicCommandAsync), new object?[] { anchorType, id, activeDocumentPath, selectedPath }, cancellationToken);

		/// <summary>Activates the extension's text view listener <paramref name="listenerType"/> (its full type name) in the extension process.</summary>
		public Task ActivateTextViewListenerAsync(string listenerType, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync(nameof(IExtensionProcessRpc.ActivateTextViewListenerAsync), new object?[] { listenerType }, cancellationToken);

		/// <summary>Runs the extension's custom tool <paramref name="customToolType"/> (its full type name) in the extension process.</summary>
		public Task<Workspaces.CustomToolOutput> RunCustomToolAsync(string customToolType, Workspaces.CustomToolInput input, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync<Workspaces.CustomToolOutput>(nameof(IExtensionProcessRpc.RunCustomToolAsync), new object?[] { customToolType, input }, cancellationToken);

		/// <summary>Offers a project start to the extension's launcher <paramref name="launcherType"/> (its full type name); whether it took it over.</summary>
		public Task<bool> LaunchProjectWithAsync(string launcherType, ProjectLaunchContext context, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync<bool>(nameof(IExtensionProcessRpc.LaunchProjectWithAsync), new object?[] { launcherType, context }, cancellationToken);

		/// <summary>Asks the extension's test provider <paramref name="providerType"/> (its full type name) for a project's tests.</summary>
		public Task<IReadOnlyList<Testing.TestItem>> DiscoverTestsWithAsync(string providerType, string projectPath, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync<IReadOnlyList<Testing.TestItem>>(nameof(IExtensionProcessRpc.DiscoverTestsWithAsync), new object?[] { providerType, projectPath }, cancellationToken);

		/// <summary>Has the extension's test provider <paramref name="providerType"/> run tests, reporting them as events of <paramref name="runId"/>.</summary>
		public Task RunTestsWithAsync(string providerType, string runId, string projectPath, IReadOnlyList<string> testIds, bool debug, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync(nameof(IExtensionProcessRpc.RunTestsWithAsync), new object?[] { providerType, runId, projectPath, testIds, debug }, cancellationToken);

		/// <summary>Has the extension's provider <paramref name="providerType"/> (its full type name) debug a launch.json configuration.</summary>
		public Task LaunchDebugConfigurationWithAsync(string providerType, DebugConfigurationContext context, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync(nameof(IExtensionProcessRpc.LaunchDebugConfigurationWithAsync), new object?[] { providerType, context }, cancellationToken);

		/// <summary>Has the extension's file runner <paramref name="runnerType"/> (its full type name) run or debug a file.</summary>
		public Task StartFileWithAsync(string runnerType, FileRunContext context, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync(nameof(IExtensionProcessRpc.StartFileWithAsync), new object?[] { runnerType, context }, cancellationToken);

		/// <summary>Completes when the extension process disconnects.</summary>
		public Task Completion => rpc.Completion;

		static async Task<T> Call<T>(Func<Task<T>> call)
		{
			try {
				return await call().ConfigureAwait(false);
			} catch (Exception ex) when (ex is not OperationCanceledException && ExtensibilityRpcFault.From(ex) is { } fault) {
				throw new LocalRpcException(ex.Message, ex) { ErrorCode = ExtensibilityRpcFault.ErrorCode, ErrorData = fault };
			}
		}

		static Task Call(Func<Task> call) => Call(async () => { await call().ConfigureAwait(false); return true; });

		public Task<int> ShowPromptAsync(PromptRequest request, CancellationToken cancellationToken)
			=> Call(() => host.ShowPromptAsync(request, cancellationToken));

		public Task<string?> ShowInputPromptAsync(InputPromptRequest request, CancellationToken cancellationToken)
			=> Call(() => host.ShowInputPromptAsync(request, cancellationToken));

		/// <summary>
		/// Turns a dialog's described data context into the object its XAML binds to in the IDE, and something that
		/// releases it when the dialog closes. Without it, dialogs are not supported on this connection.
		/// </summary>
		public Func<RemoteToolWindowContent, (object DataContext, IDisposable Lifetime)>? DialogDataContextFactory { get; set; }

		public Task<DialogResult> ShowDialogAsync(RemoteToolWindowContent content, string title, DialogOption options, CancellationToken cancellationToken)
			=> Call(async () => {
				var factory = DialogDataContextFactory ?? throw new NotSupportedException("This IDE connection cannot show dialogs.");
				var (dataContext, lifetime) = factory(content);
				try {
					return await host.ShowDialogAsync(dataContext, content.Xaml, title, options, cancellationToken).ConfigureAwait(false);
				} finally {
					lifetime.Dispose();
				}
			});

		public Task OpenDocumentAsync(string path, CancellationToken cancellationToken)
			=> Call(() => host.OpenDocumentAsync(path, cancellationToken));

		public Task OpenDocumentWithOptionsAsync(string path, OpenDevelop.Extensibility.Documents.OpenDocumentOptions options, CancellationToken cancellationToken)
			=> Call(() => host.OpenDocumentAsync(path, options, cancellationToken));

		public Task SaveDocumentAsync(string path, CancellationToken cancellationToken)
			=> Call(() => host.SaveDocumentAsync(path, cancellationToken));

		public Task ReloadDocumentAsync(string path, CancellationToken cancellationToken)
			=> Call(() => host.ReloadDocumentAsync(path, cancellationToken));

		public Task<bool> SaveDocumentAsAsync(string path, string newPath, CancellationToken cancellationToken)
			=> Call(() => host.SaveDocumentAsAsync(path, newPath, cancellationToken));

		public Task<bool> SaveDocumentCopyAsync(string path, string newPath, CancellationToken cancellationToken)
			=> Call(() => host.SaveDocumentCopyAsync(path, newPath, cancellationToken));

		public Task<bool> RenameDocumentAsync(string path, string newPath, CancellationToken cancellationToken)
			=> Call(() => host.RenameDocumentAsync(path, newPath, cancellationToken));

		public Task SaveAllDocumentsAsync(CancellationToken cancellationToken)
			=> Call(() => host.SaveAllDocumentsAsync(cancellationToken));

		public Task<bool> CloseDocumentAsync(string path, OpenDevelop.Extensibility.Documents.SaveDocumentOption saveOption, CancellationToken cancellationToken)
			=> Call(() => host.CloseDocumentAsync(path, saveOption, cancellationToken));

		public Task<string> GetDocumentTextAsync(string path, CancellationToken cancellationToken)
			=> Call(() => host.GetDocumentTextAsync(path, cancellationToken));

		public Task<IReadOnlyList<string>> GetOpenDocumentsAsync(CancellationToken cancellationToken)
			=> Call(() => host.GetOpenDocumentsAsync(cancellationToken));

		public Task<int> CreateOutputChannelAsync(string displayName, CancellationToken cancellationToken)
			=> Call(async () => {
				IOutputChannelSink sink = await host.CreateOutputChannelAsync(displayName, cancellationToken).ConfigureAwait(false);
				int id = Interlocked.Increment(ref nextId);
				channels[id] = sink;
				return id;
			});

		public void WriteOutput(int channelId, string text)
		{
			if (channels.TryGetValue(channelId, out IOutputChannelSink? sink))
				sink.Write(text);
		}

		public Task<TextViewSnapshot?> GetTextViewAsync(string path, CancellationToken cancellationToken)
			=> Call(() => host.GetTextViewAsync(path, cancellationToken));

		public Task<IReadOnlyDictionary<string, string>?> GetEditorOptionsAsync(string path, CancellationToken cancellationToken)
			=> Call(() => host.GetEditorOptionsAsync(path, cancellationToken));

		public Task SetSelectionAsync(string path, string expectedText, IReadOnlyList<TextRange> selections, CancellationToken cancellationToken)
			=> Call(() => host.SetSelectionAsync(path, expectedText, selections, cancellationToken));

		public Task ApplyEditsAsync(IReadOnlyList<DocumentEdit> edits, CancellationToken cancellationToken)
			=> Call(() => host.ApplyEditsAsync(edits, cancellationToken));

		public Task<string?> ReadSettingAsync(string id, CancellationToken cancellationToken)
			=> Call(() => host.ReadSettingAsync(id, cancellationToken));

		public Task<string> RequestVisualizerDataAsync(int objectSourceId, string? message, CancellationToken cancellationToken)
			=> Call(async () => Convert.ToBase64String(await host.RequestVisualizerDataAsync(objectSourceId, message == null ? null : Convert.FromBase64String(message), cancellationToken).ConfigureAwait(false)));

		public Task ReplaceVisualizerTargetAsync(int objectSourceId, string message, CancellationToken cancellationToken)
			=> Call(() => host.ReplaceVisualizerTargetAsync(objectSourceId, Convert.FromBase64String(message ?? throw new ArgumentNullException(nameof(message))), cancellationToken));

		public Task WriteSettingAsync(string id, string value, CancellationToken cancellationToken)
			=> Call(() => host.WriteSettingAsync(id, value, cancellationToken));

		public Task<IReadOnlyList<string>> GetRecentSolutionsAsync(CancellationToken cancellationToken)
			=> Call(() => host.GetRecentSolutionsAsync(cancellationToken));

		public Task<bool> OpenSolutionAsync(string path, CancellationToken cancellationToken)
			=> Call(() => host.OpenSolutionAsync(path, cancellationToken));

		public Task<SolutionSnapshot?> GetSolutionAsync(CancellationToken cancellationToken)
			=> Call(() => host.GetSolutionAsync(cancellationToken));

		public Task<DotNetSdkSnapshot?> GetDotNetSdkAsync(CancellationToken cancellationToken)
			=> Call(() => host.GetDotNetSdkAsync(cancellationToken));

		public Task<SolutionSnapshot?> GetSolutionProjectsAsync(string[]? projectPaths, Guid[]? projectGuids, string? capabilities, bool includeItems, CancellationToken cancellationToken)
			=> Call(() => host.GetSolutionProjectsAsync(projectPaths, projectGuids, capabilities, includeItems, cancellationToken));

		public Task SubscribeDocumentEventsAsync(int subscriptionId, CancellationToken cancellationToken)
			=> Call(async () => {
				IDisposable subscription = await host.SubscribeDocumentEventsAsync(
					(kind, path, oldPath) => _ = NotifyAsync(subscriptionId, kind, path, oldPath), cancellationToken).ConfigureAwait(false);
				if (!subscriptions.TryAdd(subscriptionId, subscription)) {
					subscription.Dispose();
					throw new ArgumentException("Subscription id " + subscriptionId + " is already in use.");
				}
				// The connection may have dropped while the host subscribed; DisposeResources has run by then.
				if (Volatile.Read(ref disconnected))
					Unsubscribe(subscriptionId);
			});

		public Task SubscribeSolutionEventsAsync(int subscriptionId, CancellationToken cancellationToken)
			=> Call(async () => {
				IDisposable subscription = await host.SubscribeSolutionEventsAsync(
					(kind, solution, project) => _ = NotifySolutionAsync(subscriptionId, kind, solution, project), cancellationToken).ConfigureAwait(false);
				if (!subscriptions.TryAdd(subscriptionId, subscription)) {
					subscription.Dispose();
					throw new ArgumentException("Subscription id " + subscriptionId + " is already in use.");
				}
				if (Volatile.Read(ref disconnected))
					Unsubscribe(subscriptionId);
			});

		public Task SubscribeFileOperationsAsync(int subscriptionId, CancellationToken cancellationToken)
			=> Call(async () => {
				IDisposable subscription = await host.SubscribeFileOperationsAsync(
					(kind, path, sourcePath, isDirectory) => _ = NotifyFileOperationAsync(subscriptionId, kind, path, sourcePath, isDirectory), cancellationToken).ConfigureAwait(false);
				if (!subscriptions.TryAdd(subscriptionId, subscription)) {
					subscription.Dispose();
					throw new ArgumentException("Subscription id " + subscriptionId + " is already in use.");
				}
				if (Volatile.Read(ref disconnected))
					Unsubscribe(subscriptionId);
			});

		public Task SubscribeTextChangesAsync(int subscriptionId, CancellationToken cancellationToken)
			=> Call(async () => {
				IDisposable subscription = await host.SubscribeTextChangesAsync(
					path => _ = NotifyTextChangedAsync(subscriptionId, path), cancellationToken).ConfigureAwait(false);
				if (!subscriptions.TryAdd(subscriptionId, subscription)) {
					subscription.Dispose();
					throw new ArgumentException("Subscription id " + subscriptionId + " is already in use.");
				}
				if (Volatile.Read(ref disconnected))
					Unsubscribe(subscriptionId);
			});

		public Task SubscribeSettingChangesAsync(int subscriptionId, CancellationToken cancellationToken)
			=> Call(async () => {
				IDisposable subscription = await host.SubscribeSettingChangesAsync(
					settingId => _ = NotifySettingChangedAsync(subscriptionId, settingId), cancellationToken).ConfigureAwait(false);
				if (!subscriptions.TryAdd(subscriptionId, subscription)) {
					subscription.Dispose();
					throw new ArgumentException("Subscription id " + subscriptionId + " is already in use.");
				}
				if (Volatile.Read(ref disconnected))
					Unsubscribe(subscriptionId);
			});

		public Task SubscribeEditorOptionChangesAsync(int subscriptionId, CancellationToken cancellationToken)
			=> Call(async () => {
				IDisposable subscription = await host.SubscribeEditorOptionChangesAsync(
					() => _ = NotifyEditorOptionsChangedAsync(subscriptionId), cancellationToken).ConfigureAwait(false);
				if (!subscriptions.TryAdd(subscriptionId, subscription)) {
					subscription.Dispose();
					throw new ArgumentException("Subscription id " + subscriptionId + " is already in use.");
				}
				if (Volatile.Read(ref disconnected))
					Unsubscribe(subscriptionId);
			});

		async Task NotifyEditorOptionsChangedAsync(int id)
		{
			try {
				await rpc.NotifyAsync(ExtensibilityRpcNames.EditorOptionsChanged, id).ConfigureAwait(false);
			} catch (Exception ex) when (ex is ObjectDisposedException or ConnectionLostException) {
			}
		}

		async Task NotifySettingChangedAsync(int id, string settingId)
		{
			try {
				await rpc.NotifyAsync(ExtensibilityRpcNames.SettingChanged, id, settingId).ConfigureAwait(false);
			} catch (Exception ex) when (ex is ObjectDisposedException or ConnectionLostException) {
			}
		}

		async Task NotifyTextChangedAsync(int id, string path)
		{
			try {
				await rpc.NotifyAsync(ExtensibilityRpcNames.TextChanged, id, path).ConfigureAwait(false);
			} catch (Exception ex) when (ex is ObjectDisposedException or ConnectionLostException) {
			}
		}

		async Task NotifySolutionAsync(int id, Workspaces.SolutionEventKind kind, string solutionPath, string? projectPath)
		{
			try {
				await rpc.NotifyAsync(ExtensibilityRpcNames.SolutionEvent, id, kind, solutionPath, projectPath).ConfigureAwait(false);
			} catch (Exception ex) when (ex is ObjectDisposedException or ConnectionLostException) {
			}
		}

		async Task NotifyFileOperationAsync(int id, Workspaces.FileOperationKind kind, string path, string? sourcePath, bool isDirectory)
		{
			try {
				await rpc.NotifyAsync(ExtensibilityRpcNames.FileOperation, id, kind, path, sourcePath, isDirectory).ConfigureAwait(false);
			} catch (Exception ex) when (ex is ObjectDisposedException or ConnectionLostException) {
			}
		}

		async Task NotifyAsync(int id, Documents.DocumentEventKind kind, string path, string? oldPath)
		{
			try {
				await rpc.NotifyAsync(ExtensibilityRpcNames.DocumentEvent, id, kind, path, oldPath).ConfigureAwait(false);
			} catch (Exception ex) when (ex is ObjectDisposedException or ConnectionLostException) {
				// The extension process went away; Disconnected disposes the subscription.
			}
		}

		public void Unsubscribe(int subscriptionId)
		{
			if (subscriptions.TryRemove(subscriptionId, out IDisposable? subscription))
				subscription.Dispose();
		}

		public Task UpdateWorkspaceAsync(IReadOnlyList<ProjectChange> changes, CancellationToken cancellationToken)
			=> Call(() => host.UpdateWorkspaceAsync(changes, cancellationToken));

		public Task<WorkspaceBuildResult> BuildWorkspaceAsync(WorkspaceBuildAction action, IReadOnlyList<string>? projectPaths, IReadOnlyDictionary<string, string>? properties, CancellationToken cancellationToken)
			=> Call(() => host.BuildWorkspaceAsync(action, projectPaths, properties, cancellationToken));

		public Task<bool> LaunchProjectAsync(string? projectPath, bool debug, CancellationToken cancellationToken)
			=> Call(() => host.LaunchProjectAsync(projectPath, debug, cancellationToken));

		public Task<int> StartProjectSessionAsync(int sessionId, ProjectSessionRequest request, CancellationToken cancellationToken)
			=> Call(async () => {
				IProjectSessionHandle session = await host.StartProjectSessionAsync(request, e => {
					if (e.HasExited)
						projectSessions.TryRemove(sessionId, out _);
					_ = NotifyProjectSessionAsync(sessionId, e);
				}, cancellationToken).ConfigureAwait(false);
				projectSessions[sessionId] = session;
				// It may have ended, and the connection may have dropped, while the host started it.
				if (session.HasExited)
					projectSessions.TryRemove(sessionId, out _);
				if (Volatile.Read(ref disconnected))
					StopProjectSession(sessionId);
				return session.ProcessId;
			});

		public Task StopProjectSessionAsync(int sessionId, CancellationToken cancellationToken)
			=> Call(() => projectSessions.TryGetValue(sessionId, out var session) ? session.StopAsync(cancellationToken) : Task.CompletedTask);

		// Whoever looked after the program is gone, so it must not stay behind.
		void StopProjectSession(int sessionId)
		{
			if (projectSessions.TryRemove(sessionId, out var session))
				_ = session.StopAsync(CancellationToken.None);
		}

		async Task NotifyProjectSessionAsync(int sessionId, ProjectSessionEvent e)
		{
			try {
				await rpc.NotifyAsync(ExtensibilityRpcNames.ProjectSessionEvent, sessionId, e).ConfigureAwait(false);
			} catch (Exception ex) when (ex is ObjectDisposedException or ConnectionLostException) {
			}
		}

		public Task<bool> SetProjectLoadedAsync(string projectPath, bool loaded, CancellationToken cancellationToken)
			=> Call(() => host.SetProjectLoadedAsync(projectPath, loaded, cancellationToken));

		public Task<IReadOnlyDictionary<string, string?>> GetProjectPropertiesAsync(string projectPath, IReadOnlyList<string> names, CancellationToken cancellationToken)
			=> Call(() => host.GetProjectPropertiesAsync(projectPath, names, cancellationToken));

		public Task<ProjectConfigurationSnapshot> GetProjectConfigurationAsync(string projectPath, string? configuration, string? platform, string? targetFramework, IReadOnlyList<string> propertyNames, CancellationToken cancellationToken)
			=> Call(() => host.GetProjectConfigurationAsync(projectPath, configuration, platform, targetFramework, propertyNames, cancellationToken));

		public Task ExecuteIdeCommandAsync(Shell.IdeCommand command, CancellationToken cancellationToken)
			=> Call(() => host.ExecuteIdeCommandAsync(command, cancellationToken));

		public Task CloseToolWindowAsync(string toolWindowType, CancellationToken cancellationToken)
			=> Call(() => host.CloseToolWindowAsync(toolWindowType, cancellationToken));

		public Task HideToolWindowAsync(string toolWindowType, CancellationToken cancellationToken)
			=> Call(() => host.HideToolWindowAsync(toolWindowType, cancellationToken));

		public Task RemoveRecentSolutionAsync(string path, CancellationToken cancellationToken)
			=> Call(() => host.RemoveRecentSolutionAsync(path, cancellationToken));

		public Task SetClipboardTextAsync(string text, CancellationToken cancellationToken)
			=> Call(() => host.SetClipboardTextAsync(text, cancellationToken));

		public Task RegisterLanguageServerAsync(Languages.LanguageServerRegistration registration, CancellationToken cancellationToken)
			=> Call(() => host.RegisterLanguageServerAsync(registration, cancellationToken));

		public Task RegisterLanguageServerWithClientAsync(Languages.LanguageServerRegistration registration, int clientId, CancellationToken cancellationToken)
			=> Call(() => host.RegisterLanguageServerAsync(registration, new RemoteLanguageServerClient(rpc, clientId), cancellationToken));

		public Task<string?> SendLanguageServerDocumentRequestAsync(string filePath, string text, string method, string parametersJson, CancellationToken cancellationToken)
			=> Call(() => host.SendLanguageServerDocumentRequestAsync(filePath, text, method, parametersJson, cancellationToken));

		public Task CloseLanguageServerDocumentAsync(string filePath, CancellationToken cancellationToken)
			=> Call(() => host.CloseLanguageServerDocumentAsync(filePath, cancellationToken));

		public Task SubscribeLanguageServerNotificationsAsync(int subscriptionId, string extension, CancellationToken cancellationToken)
			=> Call(async () => {
				IDisposable subscription = await host.SubscribeLanguageServerNotificationsAsync(extension,
					(method, parameters) => _ = NotifyLanguageServerAsync(subscriptionId, method, parameters), cancellationToken).ConfigureAwait(false);
				if (!subscriptions.TryAdd(subscriptionId, subscription)) {
					subscription.Dispose();
					throw new ArgumentException("Subscription id " + subscriptionId + " is already in use.");
				}
				if (Volatile.Read(ref disconnected))
					Unsubscribe(subscriptionId);
			});

		public Task SetLanguageServerDiagnosticsAsync(string filePath, string? publishDiagnosticsJson, CancellationToken cancellationToken)
			=> Call(() => host.SetLanguageServerDiagnosticsAsync(filePath, publishDiagnosticsJson, cancellationToken));

		public Task ShowLanguageServiceLensesAsync(string providerId, string extension, CancellationToken cancellationToken)
			=> Call(() => host.ShowLanguageServiceLensesAsync(providerId, extension, cancellationToken));

		async Task NotifyLanguageServerAsync(int id, string method, string parameters)
		{
			try {
				await rpc.NotifyAsync(ExtensibilityRpcNames.LanguageServerNotification, id, method, parameters).ConfigureAwait(false);
			} catch (Exception ex) when (ex is ConnectionLostException or ObjectDisposedException) {
			}
		}

		/// <summary>The IDE's side of an extension's <see cref="Languages.ILanguageServerClient"/>: each call crosses the connection.</summary>
		sealed class RemoteLanguageServerClient(JsonRpc rpc, int clientId) : Languages.ILanguageServerClient
		{
			public Task<string?> HandleRequestAsync(string method, string parametersJson, CancellationToken cancellationToken)
				=> rpc.InvokeWithCancellationAsync<string?>(ExtensibilityRpcNames.LanguageServerClientRequest, new object?[] { clientId, method, parametersJson }, cancellationToken);

			public void HandleNotification(string method, string parametersJson)
				=> _ = NotifyAsync(method, parametersJson);

			async Task NotifyAsync(string method, string parametersJson)
			{
				try {
					await rpc.NotifyAsync(ExtensibilityRpcNames.LanguageServerClientNotification, clientId, method, parametersJson).ConfigureAwait(false);
				} catch (Exception ex) when (ex is ConnectionLostException or ObjectDisposedException) {
				}
			}
		}

		public Task SetDiagnosticsAsync(string reporterName, string filePath, IReadOnlyList<Languages.DocumentDiagnostic> diagnostics, CancellationToken cancellationToken)
			=> Call(() => host.SetDiagnosticsAsync(reporterName, filePath, diagnostics, cancellationToken));

		public Task OpenTerminalAsync(Shell.TerminalRequest request, CancellationToken cancellationToken)
			=> Call(() => host.OpenTerminalAsync(request, cancellationToken));

		public Task<bool> SendTerminalTextAsync(string sessionKey, string text, CancellationToken cancellationToken)
			=> Call(() => host.SendTerminalTextAsync(sessionKey, text, cancellationToken));

		public Task SetLanguageServerSettingsAsync(string languageId, string settings, CancellationToken cancellationToken)
			=> Call(() => host.SetLanguageServerSettingsAsync(languageId, settings, cancellationToken));

		public Task SetStatusBarItemAsync(StatusBarItemInfo item, CancellationToken cancellationToken)
			=> Call(() => host.SetStatusBarItemAsync(item, cancellationToken));

		public Task RemoveStatusBarItemAsync(string id, CancellationToken cancellationToken)
			=> Call(() => host.RemoveStatusBarItemAsync(id, cancellationToken));

		public Task ReportTestRunEventAsync(TestRunEventInfo runEvent, CancellationToken cancellationToken)
			=> Call(() => host.ReportTestRunEventAsync(runEvent, cancellationToken));

		public Task InvalidateTestsAsync(string projectPath, CancellationToken cancellationToken)
			=> Call(() => host.InvalidateTestsAsync(projectPath, cancellationToken));

		public Task AttachDebuggerAsync(int processId, CancellationToken cancellationToken)
			=> Call(() => host.AttachDebuggerAsync(processId, cancellationToken));

		public Task StartDebugAdapterAsync(Shell.DebugAdapterLaunch launch, CancellationToken cancellationToken)
			=> Call(() => host.StartDebugAdapterAsync(launch, cancellationToken));

		public Task<int?> RunDebugAdapterAsync(Shell.DebugAdapterLaunch launch, CancellationToken cancellationToken)
			=> Call(() => host.RunDebugAdapterAsync(launch, cancellationToken));

		public Task StartFileAsync(string filePath, bool debug, CancellationToken cancellationToken)
			=> Call(() => host.StartFileAsync(filePath, debug, cancellationToken));

		public Task StartDotNetDebuggingAsync(Shell.DotNetDebugLaunch launch, CancellationToken cancellationToken)
			=> Call(() => host.StartDotNetDebuggingAsync(launch, cancellationToken));

		public Task AttachDotNetDebuggerAsync(Shell.DotNetDebugAttach attach, CancellationToken cancellationToken)
			=> Call(() => host.AttachDotNetDebuggerAsync(attach, cancellationToken));

		public Task<Shell.DotNetDebugAdapter> PrepareDotNetDebugAdapterAsync(string architecture, CancellationToken cancellationToken)
			=> Call(() => host.PrepareDotNetDebugAdapterAsync(architecture, cancellationToken));

		public Task<string?> ShowFolderPickerAsync(string title, string? initialDirectory, CancellationToken cancellationToken)
			=> Call(() => host.ShowFolderPickerAsync(title, initialDirectory, cancellationToken));

		public Task<IReadOnlyList<string>?> ShowFileDialogAsync(FileDialogRequest request, CancellationToken cancellationToken)
			=> Call(() => host.ShowFileDialogAsync(request, cancellationToken));

		public Task SetCommandStateAsync(string commandType, CommandState state, bool? value, CancellationToken cancellationToken)
			=> Call(() => host.SetCommandStateAsync(commandType, state, value, cancellationToken));

		public Task SetDynamicCommandsAsync(string anchorType, IReadOnlyList<DynamicCommandInfo> commands, CancellationToken cancellationToken)
			=> Call(() => host.SetDynamicCommandsAsync(anchorType, commands, cancellationToken));

		public Task StartProgressAsync(int progressId, string workDisplayName, bool cancellable, CancellationToken cancellationToken)
			=> Call(async () => {
				IProgressSink sink = await host.StartProgressAsync(workDisplayName, cancellable,
					() => _ = NotifyProgressCanceledAsync(progressId), cancellationToken).ConfigureAwait(false);
				if (!progresses.TryAdd(progressId, sink)) {
					sink.Dispose();
					return;
				}
				// An entry started as the extension process went away must not stay in the status bar: checked after
				// adding, so either this or DisposeResources (which sets the flag first) ends it.
				if (Volatile.Read(ref disconnected))
					EndProgress(progressId);
			});

		public void ReportProgress(int progressId, int? percentComplete, string? description)
		{
			if (progresses.TryGetValue(progressId, out IProgressSink? sink))
				sink.Report(percentComplete, description);
		}

		public void EndProgress(int progressId)
		{
			if (progresses.TryRemove(progressId, out IProgressSink? sink))
				sink.Dispose();
		}

		public Task ShowSearchResultsAsync(int resultsId, string title, CancellationToken cancellationToken)
			=> Call(async () => {
				ISearchResultsSink sink = await host.ShowSearchResultsAsync(title,
					() => _ = NotifySearchResultsStoppedAsync(resultsId), cancellationToken).ConfigureAwait(false);
				if (!searchResults.TryAdd(resultsId, sink)) {
					sink.Dispose();
					return;
				}
				if (Volatile.Read(ref disconnected))
					EndSearchResults(resultsId);
			});

		public void AddSearchResults(int resultsId, IReadOnlyList<Shell.SearchMatch> matches)
		{
			if (searchResults.TryGetValue(resultsId, out ISearchResultsSink? sink))
				sink.Add(matches);
		}

		public void EndSearchResults(int resultsId)
		{
			if (searchResults.TryRemove(resultsId, out ISearchResultsSink? sink))
				sink.Dispose();
		}

		async Task NotifySearchResultsStoppedAsync(int id)
		{
			try {
				await rpc.NotifyAsync(ExtensibilityRpcNames.SearchResultsStopped, id).ConfigureAwait(false);
			} catch (Exception ex) when (ex is ObjectDisposedException or ConnectionLostException) {
			}
		}

		async Task NotifyProgressCanceledAsync(int id)
		{
			try {
				await rpc.NotifyAsync(ExtensibilityRpcNames.ProgressCanceled, id).ConfigureAwait(false);
			} catch (Exception ex) when (ex is ObjectDisposedException or ConnectionLostException) {
			}
		}

		public Task<bool> IsWorkspaceTrustedForAsync(Workspaces.WorkspaceCapability capability, CancellationToken cancellationToken)
			=> Call(() => host.IsWorkspaceTrustedForAsync(capability, cancellationToken));

		public Task<Shell.ProductInfo> GetProductInfoAsync(CancellationToken cancellationToken)
			=> Call(() => host.GetProductInfoAsync(cancellationToken));

		public Task<string> LocalizeAsync(string text, CancellationToken cancellationToken)
			=> Call(() => host.LocalizeAsync(text, cancellationToken));

		public Task ShowToolWindowAsync(string toolWindowType, bool activate, CancellationToken cancellationToken)
			=> Call(() => host.ShowToolWindowAsync(toolWindowType, activate, cancellationToken));

		/// <summary>Raised (on an RPC thread): (tool window id, object id, property, value).</summary>
		public event Action<int, int, string, RemoteValue>? DataContextChanged;

		/// <summary>Raised (on an RPC thread): (tool window id, collection id, change).</summary>
		public event Action<int, int, RemoteCollectionChange>? DataContextCollectionChanged;

		void OnDataContextChanged(int id, int objectId, string name, RemoteValue value) => DataContextChanged?.Invoke(id, objectId, name, value);

		void OnDataContextCollectionChanged(int id, int collectionId, RemoteCollectionChange change) => DataContextCollectionChanged?.Invoke(id, collectionId, change);

		/// <summary>Raised (on an RPC thread): (tool window id, object id, command name, can execute).</summary>
		public event Action<int, int, string, bool>? DataContextCommandChanged;

		void OnDataContextCommandChanged(int id, int objectId, string name, bool canExecute) => DataContextCommandChanged?.Invoke(id, objectId, name, canExecute);

		/// <summary>Raised (on an RPC thread): (tool window id, title), a tool window set its title.</summary>
		public event Action<int, string>? ToolWindowTitleChanged;

		/// <summary>An external settings provider (its full type name) called a Notify* method.</summary>
		public event Action<string>? ExternalSettingsChanged;

		void OnToolWindowTitleChanged(int id, string title) => ToolWindowTitleChanged?.Invoke(id, title);

		/// <summary>Tells the extension a debugger visualizer's value changed state (a notification).</summary>
		public void NotifyVisualizerTargetState(int id, int state)
		{
			try {
				_ = rpc.NotifyAsync(nameof(IExtensionProcessRpc.NotifyVisualizerTargetState), id, state);
			} catch (Exception ex) when (ex is ObjectDisposedException or ConnectionLostException) {
			}
		}

		/// <summary>Tells the extension a tool window's content became visible or not (a notification).</summary>
		public void SetToolWindowVisible(int id, bool visible)
		{
			try {
				_ = rpc.NotifyAsync(nameof(IExtensionProcessRpc.SetToolWindowVisible), id, visible);
			} catch (Exception ex) when (ex is ObjectDisposedException or ConnectionLostException) {
			}
		}

		public Task<RemoteToolWindowContent> CreateToolWindowAsync(string toolWindowType, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync<RemoteToolWindowContent>(nameof(IExtensionProcessRpc.CreateToolWindowAsync), new object?[] { toolWindowType }, cancellationToken);

		public Task<RemoteToolWindowContent> CreateTextViewMarginAsync(string providerType, string filePath, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync<RemoteToolWindowContent>(nameof(IExtensionProcessRpc.CreateTextViewMarginAsync), new object?[] { providerType, filePath }, cancellationToken);

		public Task<RemoteTextMarkerTag[]> GetTextViewTagsAsync(string providerType, string filePath, string text, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync<RemoteTextMarkerTag[]>(nameof(IExtensionProcessRpc.GetTextViewTagsAsync), new object?[] { providerType, filePath, text }, cancellationToken);

		public Task<CompletionListResult?> GetCompletionsAsync(string sourceType, string filePath, string text, int position, char? typedCharacter, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync<CompletionListResult?>(nameof(IExtensionProcessRpc.GetCompletionsAsync), new object?[] { sourceType, filePath, text, position, typedCharacter }, cancellationToken);

		public Task<string?> GetCompletionInsertTextAsync(string sourceType, int listId, int index, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync<string?>(nameof(IExtensionProcessRpc.GetCompletionInsertTextAsync), new object?[] { sourceType, listId, index }, cancellationToken);

		public Task<string?> GetQuickInfoAsync(string sourceType, string filePath, string text, int position, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync<string?>(nameof(IExtensionProcessRpc.GetQuickInfoAsync), new object?[] { sourceType, filePath, text, position }, cancellationToken);

		public Task<string?> GetInlineCompletionAsync(string sourceType, string filePath, string text, int position, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync<string?>(nameof(IExtensionProcessRpc.GetInlineCompletionAsync), new object?[] { sourceType, filePath, text, position }, cancellationToken);

		public Task<CodeLensResult[]> ProvideCodeLensesAsync(string providerType, string filePath, string text, CodeLensElement[] elements, bool keepOthers, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync<CodeLensResult[]>(nameof(IExtensionProcessRpc.ProvideCodeLensesAsync), new object?[] { providerType, filePath, text, elements, keepOthers }, cancellationToken);

		public Task<bool> ExecuteCodeLensAsync(string providerType, int lensId, int menuItem, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync<bool>(nameof(IExtensionProcessRpc.ExecuteCodeLensAsync), new object?[] { providerType, lensId, menuItem }, cancellationToken);

		public Task ReleaseCodeLensesAsync(string providerType, string filePath, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync(nameof(IExtensionProcessRpc.ReleaseCodeLensesAsync), new object?[] { providerType, filePath }, cancellationToken);

		public Task<Hosting.ExternalSettingValue[]> ReadExternalSettingsAsync(string providerType, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync<Hosting.ExternalSettingValue[]>(nameof(IExtensionProcessRpc.ReadExternalSettingsAsync), new object?[] { providerType }, cancellationToken);

		public Task OpenExternalBackingStoreAsync(string providerType, string? activeDocumentPath, string? selectedPath, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync(nameof(IExtensionProcessRpc.OpenExternalBackingStoreAsync), new object?[] { providerType, activeDocumentPath, selectedPath }, cancellationToken);

		public Task RunExternalItemActionAsync(string providerType, string settingId, int actionIndex, string itemListText, string? activeDocumentPath, string? selectedPath, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync(nameof(IExtensionProcessRpc.RunExternalItemActionAsync), new object?[] { providerType, settingId, actionIndex, itemListText, activeDocumentPath, selectedPath }, cancellationToken);

		public Task<bool> IsExternalItemActionEnabledAsync(string providerType, string settingId, int actionIndex, string itemListText, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync<bool>(nameof(IExtensionProcessRpc.IsExternalItemActionEnabledAsync), new object?[] { providerType, settingId, actionIndex, itemListText }, cancellationToken);

		public Task InvokeSettingActionAsync(string declaringType, string property, string? categoryId, int index, string? activeDocumentPath, string? selectedPath, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync(nameof(IExtensionProcessRpc.InvokeSettingActionAsync), new object?[] { declaringType, property, categoryId, index, activeDocumentPath, selectedPath }, cancellationToken);

		public Task<Hosting.ExternalSettingWriteResult[]> WriteExternalSettingsAsync(string providerType, Dictionary<string, string> values, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync<Hosting.ExternalSettingWriteResult[]>(nameof(IExtensionProcessRpc.WriteExternalSettingsAsync), new object?[] { providerType, values }, cancellationToken);

		public Task<RemoteToolWindowContent> CreateSettingPreviewAsync(string declaringType, string property, string categoryId, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync<RemoteToolWindowContent>(nameof(IExtensionProcessRpc.CreateSettingPreviewAsync), new object?[] { declaringType, property, categoryId }, cancellationToken);

		public Task<RemoteToolWindowContent> CreateDebuggerVisualizerAsync(string providerType, string name, string typeName, string value, int objectSourceId, CancellationToken cancellationToken)
			=> CreateDebuggerVisualizerAsync(providerType, name, typeName, value, objectSourceId, null, null, cancellationToken);

		public Task<RemoteToolWindowContent> CreateDebuggerVisualizerAsync(string providerType, string name, string typeName, string value, int objectSourceId, string? moduleName, string? moduleVersion, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync<RemoteToolWindowContent>(nameof(IExtensionProcessRpc.CreateDebuggerVisualizerAsync), new object?[] { providerType, name, typeName, value, objectSourceId, moduleName, moduleVersion }, cancellationToken);

		public Task SetDataContextValueAsync(int id, int objectId, string name, object? value, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync(nameof(IExtensionProcessRpc.SetDataContextValueAsync), new object?[] { id, objectId, name, value }, cancellationToken);

		public Task SetDataContextReferenceAsync(int id, int objectId, string name, int? targetObjectId, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync(nameof(IExtensionProcessRpc.SetDataContextReferenceAsync), new object?[] { id, objectId, name, targetObjectId }, cancellationToken);

		public Task InvokeDataContextCommandAsync(int id, int objectId, string name, RemoteValue? parameter, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync(nameof(IExtensionProcessRpc.InvokeDataContextCommandAsync), new object?[] { id, objectId, name, parameter }, cancellationToken);

		public void CloseToolWindow(int id)
		{
			try {
				_ = rpc.NotifyAsync(nameof(IExtensionProcessRpc.CloseToolWindow), id);
			} catch (Exception ex) when (ex is ObjectDisposedException or ConnectionLostException) {
			}
		}

		public void ReportError(string exceptionText) => host.ReportError(new RemoteExtensionException(exceptionText));

		public void InvalidateCodeLens(string providerType) => host.InvalidateCodeLens(providerType);

		public Task<string?> OpenBrokeredServiceAsync(string name, Version version, CancellationToken cancellationToken)
			=> Call(() => host.OpenBrokeredServiceAsync(name, version, cancellationToken));

		public Task<IReadOnlyList<string>> OpenBrokeredServicesAsync(string name, Version version, CancellationToken cancellationToken)
			=> Call(() => host.OpenBrokeredServicesAsync(name, version, cancellationToken));

		/// <inheritdoc cref="IExtensionProcessRpc.ServeBrokeredServiceAsync"/>
		public Task<string> ServeBrokeredServiceAsync(string implementationType, string contract, CancellationToken cancellationToken)
			=> rpc.InvokeWithCancellationAsync<string>(nameof(IExtensionProcessRpc.ServeBrokeredServiceAsync), new object?[] { implementationType, contract }, cancellationToken);

		readonly ConcurrentDictionary<int, Action<TextViewTagsUpdate>> taggers = new();
		int nextTaggerId;

		/// <summary>
		/// Creates a tagger of the provider <paramref name="providerType"/> in the extension process for the editor showing
		/// <paramref name="view"/>; its updates go to <paramref name="update"/>, on any thread.
		/// </summary>
		public ITextViewTaggerSession OpenTextViewTagger(string providerType, TextViewSnapshot view, Action<TextViewTagsUpdate> update)
		{
			int id = Interlocked.Increment(ref nextTaggerId);
			taggers[id] = update ?? throw new ArgumentNullException(nameof(update));
			return new TaggerSession(this, id, rpc.InvokeAsync(nameof(IExtensionProcessRpc.OpenTextViewTaggerAsync), id, providerType, view));
		}

		void OnTextViewTagsUpdated(int id, int version, TextRange[] ranges, RemoteTextMarkerTag[] tags)
		{
			if (taggers.TryGetValue(id, out var update))
				update(new TextViewTagsUpdate(version, ranges, Array.ConvertAll(tags, t => t.ToTag())));
		}

		sealed class TaggerSession : ITextViewTaggerSession
		{
			readonly ExtensibilityHostServer owner;
			readonly int id;
			readonly TaskCompletionSource disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);

			public TaggerSession(ExtensibilityHostServer owner, int id, Task opened)
			{
				this.owner = owner;
				this.id = id;
				Completion = CompleteAsync(opened);
			}

			async Task CompleteAsync(Task opened)
			{
				try {
					await opened.ConfigureAwait(false);
					await Task.WhenAny(owner.Completion, disposed.Task).ConfigureAwait(false);
				} finally {
					owner.taggers.TryRemove(id, out _);
				}
			}

			public Task Completion { get; }

			public void Change(int version, IReadOnlyList<TextEdit> edits, TextRange selection, int caretOffset)
				=> Notify(nameof(IExtensionProcessRpc.ChangeTaggedText), id, version, edits.Select(e => new RemoteTextEdit { Start = e.Range.Start, Length = e.Range.Length, Text = e.Text }).ToArray(), selection, caretOffset);

			public void Dispose()
			{
				if (disposed.TrySetResult())
					Notify(nameof(IExtensionProcessRpc.CloseTextViewTagger), id);
			}

			// Calls reach the process in this order, after the one that opened the tagger.
			void Notify(string method, params object?[] arguments)
			{
				try {
					_ = owner.rpc.NotifyAsync(method, arguments);
				} catch (Exception ex) when (ex is ObjectDisposedException or ConnectionLostException) {
				}
			}
		}

		void DisposeResources()
		{
			Volatile.Write(ref disconnected, true);
			foreach (int id in subscriptions.Keys)
				Unsubscribe(id);
			foreach (int id in progresses.Keys)
				EndProgress(id);
			foreach (int id in searchResults.Keys)
				EndSearchResults(id);
			foreach (int id in projectSessions.Keys)
				StopProjectSession(id);
			channels.Clear();
		}

		public void Dispose()
		{
			rpc.Dispose();
			DisposeResources();
		}
	}

	/// <summary>An exception an extension process reported; <see cref="Exception.Message"/> is its full text.</summary>
	public sealed class RemoteExtensionException : Exception
	{
		public RemoteExtensionException(string text) : base(text) { }
	}
}
