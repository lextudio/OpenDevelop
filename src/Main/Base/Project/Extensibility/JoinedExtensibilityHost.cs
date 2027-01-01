using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Threading;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// The host an add-in host process talks to. Its calls arrive on JSON-RPC threads, outside the joinable task of the
	/// command that caused them, so each one runs as a joinable task of <see cref="Collection"/>; the IDE joins that
	/// collection while it waits for a remote command. A caller that blocks the main thread on the command
	/// (<c>SD.JoinableTaskFactory.Run</c>, as DevFlow's od.menu.invoke-path does) then still lets these calls switch to
	/// the main thread instead of deadlocking.
	/// </summary>
	public sealed class JoinedExtensibilityHost : IExtensibilityHost
	{
		readonly IExtensibilityHost inner;
		readonly JoinableTaskFactory factory;

		public JoinedExtensibilityHost(IExtensibilityHost inner, JoinableTaskContext context)
		{
			this.inner = inner ?? throw new ArgumentNullException(nameof(inner));
			Collection = (context ?? throw new ArgumentNullException(nameof(context))).CreateCollection();
			factory = context.CreateFactory(Collection);
		}

		/// <summary>The joinable tasks of the calls in flight; join it while waiting for a remote command.</summary>
		public JoinableTaskCollection Collection { get; }

		Task Run(Func<Task> call) => factory.RunAsync(call).Task;
		Task<T> Run<T>(Func<Task<T>> call) => factory.RunAsync(call).Task;

		public Task<int> ShowPromptAsync(PromptRequest request, CancellationToken cancellationToken) => Run(() => inner.ShowPromptAsync(request, cancellationToken));
		public Task<string> ShowInputPromptAsync(InputPromptRequest request, CancellationToken cancellationToken) => Run(() => inner.ShowInputPromptAsync(request, cancellationToken));
		public Task<DialogResult> ShowDialogAsync(object dataContext, string xaml, string title, DialogOption options, CancellationToken cancellationToken) => Run(() => inner.ShowDialogAsync(dataContext, xaml, title, options, cancellationToken));
		public Task OpenDocumentAsync(string path, CancellationToken cancellationToken) => Run(() => inner.OpenDocumentAsync(path, cancellationToken));
		public Task OpenDocumentAsync(string path, OpenDevelop.Extensibility.Documents.OpenDocumentOptions options, CancellationToken cancellationToken) => Run(() => inner.OpenDocumentAsync(path, options, cancellationToken));
		public Task SaveDocumentAsync(string path, CancellationToken cancellationToken) => Run(() => inner.SaveDocumentAsync(path, cancellationToken));
		public Task ReloadDocumentAsync(string path, CancellationToken cancellationToken) => Run(() => inner.ReloadDocumentAsync(path, cancellationToken));
		public Task<bool> SaveDocumentAsAsync(string path, string newPath, CancellationToken cancellationToken) => Run(() => inner.SaveDocumentAsAsync(path, newPath, cancellationToken));
		public Task<bool> SaveDocumentCopyAsync(string path, string newPath, CancellationToken cancellationToken) => Run(() => inner.SaveDocumentCopyAsync(path, newPath, cancellationToken));
		public Task<bool> RenameDocumentAsync(string path, string newPath, CancellationToken cancellationToken) => Run(() => inner.RenameDocumentAsync(path, newPath, cancellationToken));
		public Task SaveAllDocumentsAsync(CancellationToken cancellationToken) => Run(() => inner.SaveAllDocumentsAsync(cancellationToken));
		public Task<bool> CloseDocumentAsync(string path, OpenDevelop.Extensibility.Documents.SaveDocumentOption saveOption, CancellationToken cancellationToken) => Run(() => inner.CloseDocumentAsync(path, saveOption, cancellationToken));
		public Task<string> GetDocumentTextAsync(string path, CancellationToken cancellationToken) => Run(() => inner.GetDocumentTextAsync(path, cancellationToken));
		public Task<IReadOnlyList<string>> GetOpenDocumentsAsync(CancellationToken cancellationToken) => Run(() => inner.GetOpenDocumentsAsync(cancellationToken));
		public Task<IOutputChannelSink> CreateOutputChannelAsync(string displayName, CancellationToken cancellationToken) => Run(() => inner.CreateOutputChannelAsync(displayName, cancellationToken));
		public Task<TextViewSnapshot> GetTextViewAsync(string path, CancellationToken cancellationToken) => Run(() => inner.GetTextViewAsync(path, cancellationToken));
		public Task SetSelectionAsync(string path, string expectedText, IReadOnlyList<TextRange> selections, CancellationToken cancellationToken) => Run(() => inner.SetSelectionAsync(path, expectedText, selections, cancellationToken));
		public Task<IReadOnlyDictionary<string, string>> GetEditorOptionsAsync(string path, CancellationToken cancellationToken) => Run(() => inner.GetEditorOptionsAsync(path, cancellationToken));
		public Task<IDisposable> SubscribeEditorOptionChangesAsync(Action sink, CancellationToken cancellationToken) => Run(() => inner.SubscribeEditorOptionChangesAsync(sink, cancellationToken));
		public Task ApplyEditsAsync(IReadOnlyList<DocumentEdit> edits, CancellationToken cancellationToken) => Run(() => inner.ApplyEditsAsync(edits, cancellationToken));
		public Task<string> ReadSettingAsync(string id, CancellationToken cancellationToken) => Run(() => inner.ReadSettingAsync(id, cancellationToken));
		public Task<byte[]> RequestVisualizerDataAsync(int objectSourceId, byte[] message, CancellationToken cancellationToken) => Run(() => inner.RequestVisualizerDataAsync(objectSourceId, message, cancellationToken));
		public Task ReplaceVisualizerTargetAsync(int objectSourceId, byte[] message, CancellationToken cancellationToken) => Run(() => inner.ReplaceVisualizerTargetAsync(objectSourceId, message, cancellationToken));
		public Task<IDisposable> SubscribeSettingChangesAsync(Action<string> sink, CancellationToken cancellationToken) => Run(() => inner.SubscribeSettingChangesAsync(sink, cancellationToken));
		public Task WriteSettingsAsync(IReadOnlyList<KeyValuePair<string, string>> values, CancellationToken cancellationToken) => Run(() => inner.WriteSettingsAsync(values, cancellationToken));
		public Task WriteSettingAsync(string id, string value, CancellationToken cancellationToken) => Run(() => inner.WriteSettingAsync(id, value, cancellationToken));
		public Task<IReadOnlyList<string>> GetRecentSolutionsAsync(CancellationToken cancellationToken) => Run(() => inner.GetRecentSolutionsAsync(cancellationToken));
		public Task<bool> OpenSolutionAsync(string path, CancellationToken cancellationToken) => Run(() => inner.OpenSolutionAsync(path, cancellationToken));
		public Task<SolutionSnapshot> GetSolutionAsync(CancellationToken cancellationToken) => Run(() => inner.GetSolutionAsync(cancellationToken));
		public Task<DotNetSdkSnapshot> GetDotNetSdkAsync(CancellationToken cancellationToken) => Run(() => inner.GetDotNetSdkAsync(cancellationToken));
		public Task<SolutionSnapshot> GetSolutionProjectsAsync(string[] projectPaths, Guid[] projectGuids, string capabilities, bool includeItems, CancellationToken cancellationToken) => Run(() => inner.GetSolutionProjectsAsync(projectPaths, projectGuids, capabilities, includeItems, cancellationToken));
		public Task<IDisposable> SubscribeDocumentEventsAsync(Action<DocumentEventKind, string> sink, CancellationToken cancellationToken) => Run(() => inner.SubscribeDocumentEventsAsync(sink, cancellationToken));
		public Task<IDisposable> SubscribeDocumentEventsAsync(Action<DocumentEventKind, string, string> sink, CancellationToken cancellationToken) => Run(() => inner.SubscribeDocumentEventsAsync(sink, cancellationToken));
		public Task<IDisposable> SubscribeTextChangesAsync(Action<string> sink, CancellationToken cancellationToken) => Run(() => inner.SubscribeTextChangesAsync(sink, cancellationToken));
		public Task<IDisposable> SubscribeSolutionEventsAsync(Action<SolutionEventKind, string, string> sink, CancellationToken cancellationToken) => Run(() => inner.SubscribeSolutionEventsAsync(sink, cancellationToken));
		public Task<IDisposable> SubscribeFileOperationsAsync(Action<FileOperationKind, string, string, bool> sink, CancellationToken cancellationToken) => Run(() => inner.SubscribeFileOperationsAsync(sink, cancellationToken));
		public Task<IDisposable> RegisterItemBadgeProviderAsync(IItemBadgeProvider provider, CancellationToken cancellationToken) => Run(() => inner.RegisterItemBadgeProviderAsync(provider, cancellationToken));
		public void InvalidateItemBadges(string path) => inner.InvalidateItemBadges(path);
		public Task UpdateWorkspaceAsync(IReadOnlyList<ProjectChange> changes, CancellationToken cancellationToken) => Run(() => inner.UpdateWorkspaceAsync(changes, cancellationToken));
		public Task<WorkspaceBuildResult> BuildWorkspaceAsync(WorkspaceBuildAction action, IReadOnlyList<string> projectPaths, IReadOnlyDictionary<string, string> properties, CancellationToken cancellationToken) => Run(() => inner.BuildWorkspaceAsync(action, projectPaths, properties, cancellationToken));
		public Task<IProjectSessionHandle> StartProjectSessionAsync(ProjectSessionRequest request, Action<ProjectSessionEvent> sink, CancellationToken cancellationToken) => Run(() => inner.StartProjectSessionAsync(request, sink, cancellationToken));
		public Task<bool> LaunchProjectAsync(string projectPath, bool debug, CancellationToken cancellationToken) => Run(() => inner.LaunchProjectAsync(projectPath, debug, cancellationToken));
		public Task<bool> SetProjectLoadedAsync(string projectPath, bool loaded, CancellationToken cancellationToken) => Run(() => inner.SetProjectLoadedAsync(projectPath, loaded, cancellationToken));
		public Task<IReadOnlyDictionary<string, string>> GetProjectPropertiesAsync(string projectPath, IReadOnlyList<string> names, CancellationToken cancellationToken) => Run(() => inner.GetProjectPropertiesAsync(projectPath, names, cancellationToken));
		public Task<ProjectConfigurationSnapshot> GetProjectConfigurationAsync(string projectPath, string configuration, string platform, string targetFramework, IReadOnlyList<string> propertyNames, CancellationToken cancellationToken) => Run(() => inner.GetProjectConfigurationAsync(projectPath, configuration, platform, targetFramework, propertyNames, cancellationToken));
		public Task ExecuteIdeCommandAsync(IdeCommand command, CancellationToken cancellationToken) => Run(() => inner.ExecuteIdeCommandAsync(command, cancellationToken));
		public Task CloseToolWindowAsync(string toolWindowType, CancellationToken cancellationToken) => Run(() => inner.CloseToolWindowAsync(toolWindowType, cancellationToken));
		public Task HideToolWindowAsync(string toolWindowType, CancellationToken cancellationToken) => Run(() => inner.HideToolWindowAsync(toolWindowType, cancellationToken));
		public Task RemoveRecentSolutionAsync(string path, CancellationToken cancellationToken) => Run(() => inner.RemoveRecentSolutionAsync(path, cancellationToken));
		public Task SetClipboardTextAsync(string text, CancellationToken cancellationToken) => Run(() => inner.SetClipboardTextAsync(text, cancellationToken));
		public Task RegisterLanguageServerAsync(OpenDevelop.Extensibility.Languages.LanguageServerRegistration registration, CancellationToken cancellationToken) => Run(() => inner.RegisterLanguageServerAsync(registration, cancellationToken));
		public Task RegisterLanguageServerAsync(OpenDevelop.Extensibility.Languages.LanguageServerRegistration registration, OpenDevelop.Extensibility.Languages.ILanguageServerClient client, CancellationToken cancellationToken) => Run(() => inner.RegisterLanguageServerAsync(registration, client, cancellationToken));
		public Task<string> SendLanguageServerDocumentRequestAsync(string filePath, string text, string method, string parametersJson, CancellationToken cancellationToken) => Run(() => inner.SendLanguageServerDocumentRequestAsync(filePath, text, method, parametersJson, cancellationToken));
		public Task CloseLanguageServerDocumentAsync(string filePath, CancellationToken cancellationToken) => Run(() => inner.CloseLanguageServerDocumentAsync(filePath, cancellationToken));
		public Task<IDisposable> SubscribeLanguageServerNotificationsAsync(string extension, Action<string, string> sink, CancellationToken cancellationToken) => Run(() => inner.SubscribeLanguageServerNotificationsAsync(extension, sink, cancellationToken));
		public Task ShowLanguageServiceLensesAsync(string providerId, string extension, CancellationToken cancellationToken) => Run(() => inner.ShowLanguageServiceLensesAsync(providerId, extension, cancellationToken));
		public Task SetLanguageServerDiagnosticsAsync(string filePath, string publishDiagnosticsJson, CancellationToken cancellationToken) => Run(() => inner.SetLanguageServerDiagnosticsAsync(filePath, publishDiagnosticsJson, cancellationToken));
		public Task SetDiagnosticsAsync(string reporterName, string filePath, IReadOnlyList<OpenDevelop.Extensibility.Languages.DocumentDiagnostic> diagnostics, CancellationToken cancellationToken) => Run(() => inner.SetDiagnosticsAsync(reporterName, filePath, diagnostics, cancellationToken));
		public Task OpenTerminalAsync(TerminalRequest request, CancellationToken cancellationToken) => Run(() => inner.OpenTerminalAsync(request, cancellationToken));
		public Task<bool> SendTerminalTextAsync(string sessionKey, string text, CancellationToken cancellationToken) => Run(() => inner.SendTerminalTextAsync(sessionKey, text, cancellationToken));
		public Task SetLanguageServerSettingsAsync(string languageId, string settings, CancellationToken cancellationToken) => Run(() => inner.SetLanguageServerSettingsAsync(languageId, settings, cancellationToken));
		public Task SetStatusBarItemAsync(StatusBarItemInfo item, CancellationToken cancellationToken) => Run(() => inner.SetStatusBarItemAsync(item, cancellationToken));
		public Task RemoveStatusBarItemAsync(string id, CancellationToken cancellationToken) => Run(() => inner.RemoveStatusBarItemAsync(id, cancellationToken));
		public Task ReportTestRunEventAsync(TestRunEventInfo runEvent, CancellationToken cancellationToken) => Run(() => inner.ReportTestRunEventAsync(runEvent, cancellationToken));
		public Task InvalidateTestsAsync(string projectPath, CancellationToken cancellationToken) => Run(() => inner.InvalidateTestsAsync(projectPath, cancellationToken));
		public Task AttachDebuggerAsync(int processId, CancellationToken cancellationToken) => Run(() => inner.AttachDebuggerAsync(processId, cancellationToken));
		public Task StartDebugAdapterAsync(OpenDevelop.Extensibility.Shell.DebugAdapterLaunch launch, CancellationToken cancellationToken) => Run(() => inner.StartDebugAdapterAsync(launch, cancellationToken));
		public Task<int?> RunDebugAdapterAsync(OpenDevelop.Extensibility.Shell.DebugAdapterLaunch launch, CancellationToken cancellationToken) => Run(() => inner.RunDebugAdapterAsync(launch, cancellationToken));
		public Task StartFileAsync(string filePath, bool debug, CancellationToken cancellationToken) => Run(() => inner.StartFileAsync(filePath, debug, cancellationToken));
		public Task StartDotNetDebuggingAsync(OpenDevelop.Extensibility.Shell.DotNetDebugLaunch launch, CancellationToken cancellationToken) => Run(() => inner.StartDotNetDebuggingAsync(launch, cancellationToken));
		public Task AttachDotNetDebuggerAsync(OpenDevelop.Extensibility.Shell.DotNetDebugAttach attach, CancellationToken cancellationToken) => Run(() => inner.AttachDotNetDebuggerAsync(attach, cancellationToken));
		public Task<OpenDevelop.Extensibility.Shell.DotNetDebugAdapter> PrepareDotNetDebugAdapterAsync(string architecture, CancellationToken cancellationToken) => Run(() => inner.PrepareDotNetDebugAdapterAsync(architecture, cancellationToken));
		public Task<string> ShowFolderPickerAsync(string title, string initialDirectory, CancellationToken cancellationToken) => Run(() => inner.ShowFolderPickerAsync(title, initialDirectory, cancellationToken));
		public Task<IProgressSink> StartProgressAsync(string workDisplayName, bool cancellable, Action onCanceled, CancellationToken cancellationToken) => Run(() => inner.StartProgressAsync(workDisplayName, cancellable, onCanceled, cancellationToken));
		public Task<IReadOnlyList<string>> ShowFileDialogAsync(FileDialogRequest request, CancellationToken cancellationToken) => Run(() => inner.ShowFileDialogAsync(request, cancellationToken));
		public Task SetCommandStateAsync(string commandType, CommandState state, bool? value, CancellationToken cancellationToken) => inner.SetCommandStateAsync(commandType, state, value, cancellationToken);
		public Task SetDynamicCommandsAsync(string anchorType, IReadOnlyList<DynamicCommandInfo> commands, CancellationToken cancellationToken) => inner.SetDynamicCommandsAsync(anchorType, commands, cancellationToken);
		public Task<bool> IsWorkspaceTrustedForAsync(OpenDevelop.Extensibility.Workspaces.WorkspaceCapability capability, CancellationToken cancellationToken) => Run(() => inner.IsWorkspaceTrustedForAsync(capability, cancellationToken));
		public Task<ProductInfo> GetProductInfoAsync(CancellationToken cancellationToken) => inner.GetProductInfoAsync(cancellationToken);
		public Task<ISearchResultsSink> ShowSearchResultsAsync(string title, Action onStopped, CancellationToken cancellationToken) => Run(() => inner.ShowSearchResultsAsync(title, onStopped, cancellationToken));
		public Task<string> LocalizeAsync(string text, CancellationToken cancellationToken) => inner.LocalizeAsync(text, cancellationToken);
		public Task ShowToolWindowAsync(string toolWindowType, bool activate, CancellationToken cancellationToken) => Run(() => inner.ShowToolWindowAsync(toolWindowType, activate, cancellationToken));
		public void ReportError(Exception exception) => inner.ReportError(exception);
		public void InvalidateCodeLens(string providerType) => inner.InvalidateCodeLens(providerType);
		public Task<string> OpenBrokeredServiceAsync(string name, Version version, CancellationToken cancellationToken) => Run(() => inner.OpenBrokeredServiceAsync(name, version, cancellationToken));
		public Task<IReadOnlyList<string>> OpenBrokeredServicesAsync(string name, Version version, CancellationToken cancellationToken) => Run(() => inner.OpenBrokeredServicesAsync(name, version, cancellationToken));
		public Task<IReadOnlyList<object>> GetBrokeredServicesAsync(Type contract, string name, Version version, CancellationToken cancellationToken) => Run(() => inner.GetBrokeredServicesAsync(contract, name, version, cancellationToken));
		public Task<object> GetInProcessServiceAsync(Type contract, CancellationToken cancellationToken) => inner.GetInProcessServiceAsync(contract, cancellationToken);
		public Task<object> GetBrokeredServiceAsync(Type contract, string name, Version version, CancellationToken cancellationToken) => Run(() => inner.GetBrokeredServiceAsync(contract, name, version, cancellationToken));
	}
}
