using System.Threading;
using Nerdbank.Streams;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Remoting;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.ToolWindows;
using OpenDevelop.Extensibility.Workspaces;
using Xunit;

namespace OpenDevelop.Base.Tests;

// Phase 3 transport: the API areas run over RemoteExtensibilityHost, which talks JSON-RPC to an ExtensibilityHostServer
// wrapping the real host, here across an in-memory duplex stream. Calls, snapshots, output, events and the documented
// exceptions must arrive as they do in process.
public class ExtensibilityRemotingTests
{
	sealed class Host : IExtensibilityHost, IOutputChannelSink
	{
		public readonly List<string> IdeCalls = new();
		public readonly List<string> Written = new();
		public readonly Dictionary<string, string> Settings = new();
		public readonly List<DocumentEdit> Applied = new();
		public readonly List<ProjectChange> Changes = new();
		public readonly List<Exception> Errors = new();
		public Action<DocumentEventKind, string>? Sink;
		public int Disposals;
		public Exception? NextFault;

		Task Fault() => NextFault is { } fault ? Task.FromException(fault) : Task.CompletedTask;

		// Echoes the request; a message naming a choice ("pick:Discard") picks it, "dismiss" closes the prompt.
		public Task<int> ShowPromptAsync(PromptRequest request, CancellationToken cancellationToken)
		{
			lock (Calls) Calls.Add($"prompt:{request.Message}:{string.Join("/", request.Choices)}:{request.DefaultChoiceIndex}:{request.CancelChoiceIndex}:{request.Title ?? "-"}" + (request.Icon is { } icon ? ":" + icon : ""));
			if (request.Message == "fail")
				return Task.FromException<int>(new InvalidOperationException("no main window"));
			if (request.Message == "dismiss")
				return Task.FromResult(-1);
			int picked = request.Message.StartsWith("pick:", StringComparison.Ordinal) ? request.Choices.ToList().IndexOf(request.Message.Substring(5)) : 0;
			return Task.FromResult(picked);
		}
		public Task<string?> ShowInputPromptAsync(InputPromptRequest request, CancellationToken cancellationToken)
		{
			lock (Calls) Calls.Add($"input:{request.Message}{(request.Error == null ? "" : "|" + request.Error)}:{request.Title ?? "-"}:{request.DefaultText ?? "-"}");
			return Task.FromResult(request.Message == "dismiss" ? null : (request.DefaultText ?? "") + "!");
		}

		public Task OpenDocumentAsync(string path, CancellationToken cancellationToken)
		{
			lock (Calls) Calls.Add("open:" + path);
			return Fault();
		}

		public Task OpenDocumentAsync(string path, OpenDocumentOptions options, CancellationToken cancellationToken)
		{
			lock (Calls) Calls.Add($"openWith:{path}:{options.Selection}:{options.EnsureVisible}:{options.Activate}");
			return Task.CompletedTask;
		}

		public Task SaveDocumentAsync(string path, CancellationToken cancellationToken)
		{
			lock (Calls) Calls.Add("save:" + path);
			return Task.CompletedTask;
		}

		public Task<bool> SaveDocumentAsAsync(string path, string newPath, CancellationToken cancellationToken)
		{
			lock (Calls) Calls.Add("saveas:" + path + ">" + newPath);
			return Task.FromResult(true);
		}

		public Task<bool> SaveDocumentCopyAsync(string path, string newPath, CancellationToken cancellationToken)
		{
			lock (Calls) Calls.Add("savecopy:" + path + ">" + newPath);
			return Task.FromResult(true);
		}

		public Task<bool> RenameDocumentAsync(string path, string newPath, CancellationToken cancellationToken)
		{
			lock (Calls) Calls.Add("rename:" + path + ">" + newPath);
			return Task.FromResult(false);
		}

		public Task ReloadDocumentAsync(string path, CancellationToken cancellationToken)
		{
			lock (Calls) Calls.Add("reload:" + path);
			return Task.CompletedTask;
		}

		public Task SaveAllDocumentsAsync(CancellationToken cancellationToken)
		{
			lock (Calls) Calls.Add("saveAll");
			return Task.CompletedTask;
		}

		public Task<bool> CloseDocumentAsync(string path, SaveDocumentOption saveOption, CancellationToken cancellationToken)
		{
			lock (Calls) Calls.Add($"close:{path}:{saveOption}");
			return Task.FromResult(saveOption != SaveDocumentOption.PromptSave);
		}

		public Task<string> GetDocumentTextAsync(string path, CancellationToken cancellationToken) => Task.FromResult("text of " + path);

		public Task<IReadOnlyList<string>> GetOpenDocumentsAsync(CancellationToken cancellationToken) =>
			Task.FromResult<IReadOnlyList<string>>(new[] { Full("a.cs"), Full("b.cs") });

		public Task<IOutputChannelSink> CreateOutputChannelAsync(string displayName, CancellationToken cancellationToken)
		{
			lock (Calls) Calls.Add("channel:" + displayName);
			return Task.FromResult<IOutputChannelSink>(this);
		}

		public void Write(string text)
		{
			lock (Written) Written.Add(text);
		}

		public Task SetSelectionAsync(string path, string expectedText, IReadOnlyList<TextRange> selections, CancellationToken cancellationToken)
		{
			lock (Calls) Calls.Add("select:" + path + ":" + expectedText.Length + ":" + string.Join(",", selections));
			return Task.CompletedTask;
		}

		public Task<IReadOnlyDictionary<string, string>?> GetEditorOptionsAsync(string path, CancellationToken cancellationToken) =>
			Task.FromResult<IReadOnlyDictionary<string, string>?>(path == Full("a.cs") ? new Dictionary<string, string> { ["Tabs/TabSize"] = TabSize } : null);

		public volatile string TabSize = "8";
		public Action? OptionSink;

		public Task<IDisposable> SubscribeEditorOptionChangesAsync(Action sink, CancellationToken cancellationToken)
		{
			OptionSink = sink;
			return Task.FromResult<IDisposable>(new Disposal(() => { OptionSink = null; Interlocked.Increment(ref Disposals); }));
		}

		public Task<TextViewSnapshot?> GetTextViewAsync(string path, CancellationToken cancellationToken) =>
			Task.FromResult<TextViewSnapshot?>(path == Full("a.cs") ? new TextViewSnapshot(new TextDocumentSnapshot(path, "0123456789") { IsDirty = true }, new TextRange(2, 3), 5,
				new[] { new TextRange(2, 1), new TextRange(4, 1) }) : null);

		public async Task ApplyEditsAsync(IReadOnlyList<DocumentEdit> edits, CancellationToken cancellationToken)
		{
			await Fault();
			Applied.AddRange(edits);
		}

		public Task<string?> ReadSettingAsync(string id, CancellationToken cancellationToken)
		{
			lock (Settings)
				return Task.FromResult(Settings.TryGetValue(id, out string? value) ? value : null);
		}

		public Task WriteSettingAsync(string id, string value, CancellationToken cancellationToken)
		{
			lock (Settings) Settings[id] = value;
			SettingSink?.Invoke(id);
			return Task.CompletedTask;
		}

		public Action<string>? SettingSink;

		public Task<byte[]> RequestVisualizerDataAsync(int objectSourceId, byte[]? message, CancellationToken cancellationToken)
			=> ICSharpCode.SharpDevelop.Extensibility.VisualizerObjectSources.Get(objectSourceId).TransferAsync(message!, cancellationToken);

		public Task ReplaceVisualizerTargetAsync(int objectSourceId, byte[] message, CancellationToken cancellationToken)
			=> ICSharpCode.SharpDevelop.Extensibility.VisualizerObjectSources.Get(objectSourceId).ReplaceAsync(message, cancellationToken);

		public Task<IDisposable> SubscribeSettingChangesAsync(Action<string> sink, CancellationToken cancellationToken)
		{
			SettingSink = sink;
			return Task.FromResult<IDisposable>(new Disposal(() => { SettingSink = null; Interlocked.Increment(ref Disposals); }));
		}

		public static readonly Guid PGuid = new("6c0f3a52-1b0e-4e83-9a53-0a4b9a8d6f11");

		// The narrowed lookups tell the host which projects they need; it still answers with all of them, which is allowed.
		public (string[]? Paths, Guid[]? Guids, string? Capabilities, bool IncludeItems) LastProjectLookup;

		public Task<SolutionSnapshot?> GetSolutionProjectsAsync(string[]? projectPaths, Guid[]? projectGuids, string? capabilities, bool includeItems, CancellationToken cancellationToken)
		{
			LastProjectLookup = (projectPaths, projectGuids, capabilities, includeItems);
			return GetSolutionAsync(cancellationToken);
		}

		public Task<SolutionSnapshot?> GetSolutionAsync(CancellationToken cancellationToken) =>
			Task.FromResult<SolutionSnapshot?>(new SolutionSnapshot(Full("s.sln"), new[] {
				new ProjectSnapshot("P", Full("P.csproj"), "C#", "PAssembly", new[] { new ProjectFileSnapshot(Full("a.cs"), "Compile") { Metadata = new Dictionary<string, string> { ["link"] = "Shared/a.cs", ["Visible"] = "False" } } }) {
					AssemblyReferences = new[] { new AssemblyReferenceSnapshot("System.Xml, Version=4.0.0.0, Culture=neutral", null) { Aliases = "xml", CopyLocal = false } },
					TargetFrameworks = new[] { "net10.0", "net11.0" },
					ProjectReferences = new[] { Full("Q.csproj") },
					Guid = PGuid,
					Capabilities = new[] { "CSharp", "Managed" },
				},
				new ProjectSnapshot("Q", Full("Q.csproj"), "VB", "QAssembly", Array.Empty<ProjectFileSnapshot>()) {
					Capabilities = new[] { "VB", "Managed", "TestContainer" },
				},
			}) {
				SolutionConfigurations = new[] { new SolutionConfigurationSnapshot("Release", "Any CPU", new[] { new ProjectContextSnapshot(Full("P.csproj"), "Release", "AnyCPU", true) }) },
			});

		public Task<ProjectConfigurationSnapshot> GetProjectConfigurationAsync(string projectPath, string? configuration, string? platform, string? targetFramework, IReadOnlyList<string> propertyNames, CancellationToken cancellationToken) =>
			Task.FromResult(new ProjectConfigurationSnapshot(configuration!, platform ?? "AnyCPU", targetFramework) {
				Properties = propertyNames.ToDictionary(name => name, name => name == "Missing" ? null : "value of " + name),
				OutputGroups = new[] { new OutputGroupSnapshot("Built", new[] { Full("P.dll") }) },
			});

		public Task<IDisposable> SubscribeDocumentEventsAsync(Action<DocumentEventKind, string> sink, CancellationToken cancellationToken)
		{
			Sink = sink;
			// An event raised before the subscription call returns must still reach the extension.
			sink(DocumentEventKind.Opened, Full("early.cs"));
			return Task.FromResult<IDisposable>(new Disposal(() => Interlocked.Increment(ref Disposals)));
		}

		// The server subscribes through the overload with the old path, as the IDE's host implements it.
		public Action<DocumentEventKind, string, string?>? RenameSink;
		public Task<IDisposable> SubscribeDocumentEventsAsync(Action<DocumentEventKind, string, string?> sink, CancellationToken cancellationToken)
		{
			RenameSink = sink;
			return SubscribeDocumentEventsAsync((kind, path) => sink(kind, path, null), cancellationToken);
		}

		public Action<SolutionEventKind, string, string?>? SolutionSink;
		public Action<FileOperationKind, string, string?, bool>? FileOperationSink;
		public Action<string>? TextSink;
		public readonly List<string> Opened = new();

		public Task<IReadOnlyList<string>> GetRecentSolutionsAsync(CancellationToken cancellationToken) =>
			Task.FromResult<IReadOnlyList<string>>(new[] { Full("recent.sln"), Full("older.csproj") });

		public Task<bool> OpenSolutionAsync(string path, CancellationToken cancellationToken)
		{
			lock (Opened) Opened.Add(path);
			return Task.FromResult(path == Full("recent.sln"));
		}

		public Task<IDisposable> SubscribeTextChangesAsync(Action<string> sink, CancellationToken cancellationToken)
		{
			TextSink = sink;
			return Task.FromResult<IDisposable>(new Disposal(() => Interlocked.Increment(ref Disposals)));
		}

		public Task<IDisposable> SubscribeFileOperationsAsync(Action<FileOperationKind, string, string?, bool> sink, CancellationToken cancellationToken)
		{
			FileOperationSink = sink;
			return Task.FromResult<IDisposable>(new Disposal(() => Interlocked.Increment(ref Disposals)));
		}

		public Task<IDisposable> SubscribeSolutionEventsAsync(Action<SolutionEventKind, string, string?> sink, CancellationToken cancellationToken)
		{
			SolutionSink = sink;
			return Task.FromResult<IDisposable>(new Disposal(() => Interlocked.Increment(ref Disposals)));
		}

		public async Task UpdateWorkspaceAsync(IReadOnlyList<ProjectChange> changes, CancellationToken cancellationToken)
		{
			await Fault();
			Changes.AddRange(changes);
		}

		public readonly List<string> ShownToolWindows = new();
		public readonly List<string> Calls = new();
		public Task ExecuteIdeCommandAsync(OpenDevelop.Extensibility.Shell.IdeCommand command, CancellationToken cancellationToken) { lock (IdeCalls) IdeCalls.Add("command " + command); return Task.CompletedTask; }
		public Task CloseToolWindowAsync(string toolWindowType, CancellationToken cancellationToken) { lock (IdeCalls) IdeCalls.Add("close " + toolWindowType); return Task.CompletedTask; }
		public Task HideToolWindowAsync(string toolWindowType, CancellationToken cancellationToken) { lock (IdeCalls) IdeCalls.Add("hide " + toolWindowType); return Task.CompletedTask; }
		public Task RemoveRecentSolutionAsync(string path, CancellationToken cancellationToken) { lock (IdeCalls) IdeCalls.Add("forget " + path); return Task.CompletedTask; }
		public Task SetClipboardTextAsync(string text, CancellationToken cancellationToken) { lock (IdeCalls) IdeCalls.Add("clip " + text); return Task.CompletedTask; }
		public Task SetDynamicCommandsAsync(string anchorType, IReadOnlyList<DynamicCommandInfo> commands, CancellationToken cancellationToken)
		{
			lock (IdeCalls) IdeCalls.Add($"dynamic {anchorType} " + string.Join(",", commands.Select(c => $"{c.Id}:{c.DisplayName}:{c.Flags}")));
			return Task.CompletedTask;
		}

		public Task SetCommandStateAsync(string commandType, OpenDevelop.Extensibility.Hosting.CommandState state, bool? value, CancellationToken cancellationToken)
		{
			lock (IdeCalls) IdeCalls.Add($"state {commandType} {state} {(value?.ToString() ?? "null")}");
			return Task.CompletedTask;
		}
		public Task SetDiagnosticsAsync(string reporterName, string filePath, IReadOnlyList<OpenDevelop.Extensibility.Languages.DocumentDiagnostic> diagnostics, CancellationToken cancellationToken)
		{
			lock (IdeCalls) IdeCalls.Add($"diagnostics {reporterName} {filePath}: " + string.Join("; ", diagnostics.Select(d => $"{d.Line}:{d.Column} {d.Severity} {d.ErrorCode} {d.ProviderName} {d.Message}" + (d.HelpLink == null ? "" : " <" + d.HelpLink + ">"))));
			return Task.CompletedTask;
		}
		public Task RegisterLanguageServerAsync(OpenDevelop.Extensibility.Languages.LanguageServerRegistration registration, CancellationToken cancellationToken)
		{
			lock (IdeCalls) IdeCalls.Add($"lsp {registration.LanguageId} {string.Join(",", registration.Extensions)} {registration.Executable} {string.Join(" ", registration.Arguments)}"
				+ (registration.WorkingDirectory == null ? "" : " in " + registration.WorkingDirectory) + (registration.InitializationOptions == null ? "" : " " + registration.InitializationOptions)
				+ (registration.Settings == null ? "" : " settings " + registration.Settings)
				+ (registration.XamlRuntime == null ? "" : " for " + registration.XamlRuntime)
				+ (registration.FileNamePatterns == null ? "" : " named " + string.Join(",", registration.FileNamePatterns))
				+ (registration.CompanionFeatures == null ? "" : " beside " + registration.CompanionFeatures));
			return Task.CompletedTask;
		}
		public OpenDevelop.Extensibility.Languages.ILanguageServerClient? LanguageClient;
		public Action<string, string>? LanguageNotifications;
		public readonly List<string> LanguageCalls = new();
		public Task RegisterLanguageServerAsync(OpenDevelop.Extensibility.Languages.LanguageServerRegistration registration, OpenDevelop.Extensibility.Languages.ILanguageServerClient client, CancellationToken cancellationToken)
		{
			LanguageClient = client;
			lock (LanguageCalls) LanguageCalls.Add($"lsp {registration.LanguageId} requests {string.Join(",", registration.ClientRequests ?? Array.Empty<string>())} notifications {string.Join(",", registration.ClientNotifications ?? Array.Empty<string>())} env {string.Join(",", registration.EnvironmentVariablesToRemove ?? Array.Empty<string>())} set {string.Join(",", (registration.Environment ?? new Dictionary<string, string>()).Select(v => v.Key + "=" + v.Value))} workspace {registration.StartsInWorkspace} snippets {registration.SupportsCompletionSnippets}");
			return Task.CompletedTask;
		}
		public Task<string?> SendLanguageServerDocumentRequestAsync(string filePath, string text, string method, string parametersJson, CancellationToken cancellationToken)
		{
			lock (LanguageCalls) LanguageCalls.Add($"request {filePath} {text} {method} {parametersJson}");
			return Task.FromResult<string?>(method == "none" ? null : "{\"items\":[]}");
		}
		public Task CloseLanguageServerDocumentAsync(string filePath, CancellationToken cancellationToken)
		{
			lock (LanguageCalls) LanguageCalls.Add("close " + filePath);
			return Task.CompletedTask;
		}
		public Task<IDisposable> SubscribeLanguageServerNotificationsAsync(string extension, Action<string, string> sink, CancellationToken cancellationToken)
		{
			lock (LanguageCalls) LanguageCalls.Add("subscribe " + extension);
			LanguageNotifications = sink;
			return Task.FromResult<IDisposable>(new Unsubscriber(() => { lock (LanguageCalls) LanguageCalls.Add("unsubscribe " + extension); }));
		}
		public Task SetLanguageServerDiagnosticsAsync(string filePath, string? publishDiagnosticsJson, CancellationToken cancellationToken)
		{
			lock (LanguageCalls) LanguageCalls.Add($"diagnostics {filePath} {publishDiagnosticsJson ?? "clear"}");
			return Task.CompletedTask;
		}
		public Task ShowLanguageServiceLensesAsync(string providerId, string extension, CancellationToken cancellationToken)
		{
			lock (LanguageCalls) LanguageCalls.Add($"lenses {providerId} {extension}");
			return Task.CompletedTask;
		}
		sealed class Unsubscriber(Action action) : IDisposable { public void Dispose() => action(); }
		public Task<OpenDevelop.Extensibility.Workspaces.DotNetSdkSnapshot?> GetDotNetSdkAsync(CancellationToken cancellationToken)
			=> Task.FromResult<OpenDevelop.Extensibility.Workspaces.DotNetSdkSnapshot?>(new("/sdk", "/sdk/dotnet", "11.0.100"));
		public FakeProjectSession? Session;
		public ProjectSessionRequest? SessionRequest;
		public async Task<IProjectSessionHandle> StartProjectSessionAsync(ProjectSessionRequest request, Action<ProjectSessionEvent> sink, CancellationToken cancellationToken)
		{
			await Fault();
			SessionRequest = request;
			// A program may write before the start has returned.
			sink(new ProjectSessionEvent("first", false, false, null));
			return Session = new FakeProjectSession(sink);
		}
		public Task AttachDebuggerAsync(int processId, CancellationToken cancellationToken)
		{
			lock (IdeCalls) IdeCalls.Add("attach " + processId);
			return Task.CompletedTask;
		}
		public Task StartDebugAdapterAsync(OpenDevelop.Extensibility.Shell.DebugAdapterLaunch launch, CancellationToken cancellationToken)
		{
			lock (IdeCalls) IdeCalls.Add($"dap {launch.Name} {launch.Executable} {string.Join(" ", launch.Arguments)} {launch.Request} {launch.AdapterId} {launch.Configuration} {launch.WorkingDirectory} "
				+ string.Join(",", (launch.Environment ?? new Dictionary<string, string>()).Select(e => e.Key + "=" + e.Value)) + " " + string.Join(",", launch.BreakpointExtensions ?? Array.Empty<string>()));
			return Task.CompletedTask;
		}
		public async Task<int?> RunDebugAdapterAsync(OpenDevelop.Extensibility.Shell.DebugAdapterLaunch launch, CancellationToken cancellationToken)
		{
			if (launch.Name == "endless")
				await Task.Delay(Timeout.Infinite, cancellationToken);
			return launch.Name == "killed" ? null : 3;
		}
		public Task StartFileAsync(string filePath, bool debug, CancellationToken cancellationToken)
		{
			lock (IdeCalls) IdeCalls.Add($"file {filePath} {debug}");
			return Task.CompletedTask;
		}
		public OpenDevelop.Extensibility.Shell.DotNetDebugLaunch? DotNetLaunch;
		public Task StartDotNetDebuggingAsync(OpenDevelop.Extensibility.Shell.DotNetDebugLaunch launch, CancellationToken cancellationToken)
		{
			DotNetLaunch = launch;
			return launch.Program == "/app/missing.dll" ? throw new InvalidOperationException("It did not start.") : Task.CompletedTask;
		}
		public OpenDevelop.Extensibility.Shell.DotNetDebugAttach? DotNetAttach;
		public Task AttachDotNetDebuggerAsync(OpenDevelop.Extensibility.Shell.DotNetDebugAttach attach, CancellationToken cancellationToken)
		{
			DotNetAttach = attach;
			return attach.ProcessId == 404 ? throw new InvalidOperationException("It does not answer.") : Task.CompletedTask;
		}
		public Task<OpenDevelop.Extensibility.Shell.DotNetDebugAdapter> PrepareDotNetDebugAdapterAsync(string architecture, CancellationToken cancellationToken)
			=> Task.FromResult(new OpenDevelop.Extensibility.Shell.DotNetDebugAdapter("/ide/" + architecture, "v1"));
		public Task OpenTerminalAsync(OpenDevelop.Extensibility.Shell.TerminalRequest request, CancellationToken cancellationToken)
		{
			lock (IdeCalls) IdeCalls.Add($"terminal {request.Executable} {string.Join(",", request.Arguments)} {request.WorkingDirectory} {request.Title} {request.SessionKey} {string.Join(",", (request.Environment ?? new Dictionary<string, string>()).Select(e => e.Key + "=" + e.Value))}");
			return Task.CompletedTask;
		}
		public Task<bool> SendTerminalTextAsync(string sessionKey, string text, CancellationToken cancellationToken)
		{
			lock (IdeCalls) IdeCalls.Add($"terminal-text {sessionKey} {text.Replace("\r", "\\r")}");
			return Task.FromResult(sessionKey == "agent:s1");
		}
		public Task SetLanguageServerSettingsAsync(string languageId, string settings, CancellationToken cancellationToken)
		{
			lock (IdeCalls) IdeCalls.Add($"lsp-settings {languageId} {settings}");
			return Task.CompletedTask;
		}
		public Task<string?> ShowFolderPickerAsync(string title, string? initialDirectory, CancellationToken cancellationToken) => Task.FromResult<string?>(title == "cancel" ? null : initialDirectory + "/picked");
		// Records progress as lines; Cancel simulates the user canceling the entry.
		public readonly List<string> Progress = new();
		public Action? CancelProgress;
		public Task<OpenDevelop.Extensibility.Hosting.IProgressSink> StartProgressAsync(string workDisplayName, bool cancellable, Action onCanceled, CancellationToken cancellationToken)
		{
			lock (Progress) Progress.Add($"start {workDisplayName} {cancellable}");
			if (cancellable)
				CancelProgress = onCanceled;
			return Task.FromResult<OpenDevelop.Extensibility.Hosting.IProgressSink>(new RecordingProgress(Progress));
		}
		sealed class RecordingProgress(List<string> lines) : OpenDevelop.Extensibility.Hosting.IProgressSink
		{
			public void Report(int? percentComplete, string? description) { lock (lines) lines.Add($"report {percentComplete?.ToString() ?? "-"} {description ?? "-"}"); }
			public void Dispose() { lock (lines) lines.Add("end"); }
		}
		// Records search results as lines; StopSearch simulates the user's stop button.
		public readonly List<string> Searches = new();
		public Action? StopSearch;
		public Task<OpenDevelop.Extensibility.Hosting.ISearchResultsSink> ShowSearchResultsAsync(string title, Action onStopped, CancellationToken cancellationToken)
		{
			lock (Searches) Searches.Add("show " + title);
			StopSearch = onStopped;
			return Task.FromResult<OpenDevelop.Extensibility.Hosting.ISearchResultsSink>(new RecordingSearch(Searches));
		}
		sealed class RecordingSearch(List<string> lines) : OpenDevelop.Extensibility.Hosting.ISearchResultsSink
		{
			public void Add(IReadOnlyList<SearchMatch> matches) { lock (lines) lines.AddRange(matches.Select(m => $"{Path.GetFileName(m.FilePath)} {m.Offset} {m.Length}")); }
			public void Dispose() { lock (lines) lines.Add("end"); }
		}
		// Echoes the request across the wire: each "path" is one field, so the test can check what the IDE was asked.
		public Task<IReadOnlyList<string>?> ShowFileDialogAsync(OpenDevelop.Extensibility.Hosting.FileDialogRequest request, CancellationToken cancellationToken)
			=> Task.FromResult<IReadOnlyList<string>?>(request.Title == "cancel" ? null
				: new[] { request.Kind.ToString(), request.Title, request.InitialDirectory ?? "-", request.InitialFileName ?? "-", request.Filter, request.FilterIndex.ToString() });
		public Task<bool> IsWorkspaceTrustedForAsync(OpenDevelop.Extensibility.Workspaces.WorkspaceCapability capability, CancellationToken cancellationToken) => Task.FromResult(capability != OpenDevelop.Extensibility.Workspaces.WorkspaceCapability.RunProgram);
		public Task<string> LocalizeAsync(string text, CancellationToken cancellationToken) => Task.FromResult(text.Replace("${res:Greeting}", "Bonjour"));

		public Task<OpenDevelop.Extensibility.Shell.ProductInfo> GetProductInfoAsync(CancellationToken cancellationToken) => Task.FromResult(new OpenDevelop.Extensibility.Shell.ProductInfo("TestIDE", "1.2.3", "(c) test"));
		public Task ShowToolWindowAsync(string toolWindowType, bool activate, CancellationToken cancellationToken)
		{
			lock (ShownToolWindows) ShownToolWindows.Add(toolWindowType);
			return Task.CompletedTask;
		}

		public void ReportError(Exception exception)
		{
			lock (Errors) Errors.Add(exception);
		}

		sealed class Disposal(Action action) : IDisposable
		{
			public void Dispose() => action();
		}
	}

	sealed class Listener : IDocumentEventsListener
	{
		public readonly List<string> Events = new();
		public readonly TaskCompletionSource<bool> Saw = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public int Expected;

		Task Add(string e)
		{
			lock (Events) {
				Events.Add(e);
				if (Events.Count == Expected)
					Saw.TrySetResult(true);
			}
			return Task.CompletedTask;
		}

		public Task OpenedAsync(DocumentEventArgs e, CancellationToken cancellationToken) => Add("Opened " + e.FilePath);
		public Task SavedAsync(DocumentEventArgs e, CancellationToken cancellationToken) => Add("Saved " + e.FilePath);
		public Task SavingAsync(DocumentEventArgs e, CancellationToken cancellationToken) => Add("Saving " + e.FilePath);
		public Task RenamedAsync(RenamedDocumentEventArgs e, CancellationToken cancellationToken) => Add("Renamed " + e.OldFilePath + " -> " + e.FilePath);
		public Task ShownAsync(DocumentEventArgs e, CancellationToken cancellationToken) => Add("Shown " + e.FilePath);
		public Task HiddenAsync(DocumentEventArgs e, CancellationToken cancellationToken) => Add("Hidden " + e.FilePath);
	}

	sealed class SolutionListener : ISolutionEventsListener
	{
		public readonly List<string> Events = new();
		public readonly TaskCompletionSource<bool> Saw = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public int Expected;

		Task Add(string e)
		{
			lock (Events) {
				Events.Add(e);
				if (Events.Count == Expected)
					Saw.TrySetResult(true);
			}
			return Task.CompletedTask;
		}

		public Task OpeningAsync(SolutionEventArgs e, CancellationToken cancellationToken) => Add("Opening " + e.SolutionPath);
		public Task OpenedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => Add("Opened " + e.SolutionPath);
		public Task ClosedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => Add("Closed " + e.SolutionPath);
		public Task ProjectAddedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => Add("Added " + e.ProjectPath + " to " + e.SolutionPath);
		public Task FolderOpenedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => Add("Folder opened " + e.SolutionPath);
		public Task FolderClosedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => Add("Folder closed " + e.SolutionPath);
		// ProjectRemovedAsync keeps its default: the event is delivered and ignored.
	}

	static string Full(string name) => Path.Combine(Path.GetTempPath(), name);

	[Fact]
	public async Task ExtensionProcess_DisposesItsPartsOnce_WhenTheIdeDisconnects()
	{
		var ct = TestContext.Current.CancellationToken;
		var (ide, extension) = FullDuplexStream.CreatePair();
		Task served = ExtensionProcess.RunAsync(extension, typeof(ExtensionCommandFactoryTests.DisposeCountingCommand).Assembly);
		var rpc = StreamJsonRpc.JsonRpc.Attach(ide);
		var process = rpc.Attach<IExtensionProcessRpc>();
		int before = Volatile.Read(ref ExtensionCommandFactoryTests.DisposeCountingCommand.Disposed);
		await process.ExecuteCommandAsync(typeof(ExtensionCommandFactoryTests.DisposeCountingCommand).FullName!, null, null, ct);
		Assert.Equal(before, Volatile.Read(ref ExtensionCommandFactoryTests.DisposeCountingCommand.Disposed));
		rpc.Dispose();
		ide.Dispose();
		await Eventually(() => Volatile.Read(ref ExtensionCommandFactoryTests.DisposeCountingCommand.Disposed) == before + 1);
		await served.WaitAsync(TimeSpan.FromSeconds(10), ct);
	}

	[Fact]
	public async Task DynamicCommandAnchor_SendsItsCommands_InDisplayOrder_AndTheirStates()
	{
		var (host, server, remote, extensibility) = Connect();
		var anchor = new ExtensionCommandFactoryTests.TestAnchor();
		ExtensibilityHosting.AttachPart(anchor, extensibility);
		OpenDevelop.Extensibility.Commands.CommandCallbackAsync none = (command, context, ct) => Task.CompletedTask;
		anchor.AddCommand(new OpenDevelop.Extensibility.Commands.DynamicCommandMetadata("b", "B") { RelativeDisplayOrder = 2 }, none);
		var a = anchor.AddCommand(new OpenDevelop.Extensibility.Commands.DynamicCommandMetadata("a", "A") {
			RelativeDisplayOrder = 1, Flags = OpenDevelop.Extensibility.Commands.CommandFlags.CanToggle }, none);
		Assert.Throws<ArgumentException>(() => anchor.AddCommand(new OpenDevelop.Extensibility.Commands.DynamicCommandMetadata("a", "again"), none));
		a.IsChecked = true;
		anchor.RemoveCommand("b");
		Assert.Throws<ArgumentException>(() => anchor.RemoveCommand("b"));
		string type = typeof(ExtensionCommandFactoryTests.TestAnchor).FullName!;
		string[] Calls(string prefix) { lock (host.IdeCalls) return host.IdeCalls.Where(c => c.StartsWith(prefix, StringComparison.Ordinal)).ToArray(); }
		// The list goes in order after each change; a command's state goes on its own queue, under anchor/id.
		await Eventually(() => Calls("dynamic ").Length == 3 && Calls("state ").Length == 1);
		Assert.Equal(new[] {
			$"dynamic {type} b:B:None",
			$"dynamic {type} a:A:CanToggle,b:B:None",
			$"dynamic {type} a:A:CanToggle",
		}, Calls("dynamic "));
		Assert.Equal($"state {type}/a Checked True", Assert.Single(Calls("state ")));
		remote.Dispose();
		server.Dispose();
	}

	[Fact]
	public async Task ExtensionProcess_RunsADynamicCommand_ItsAnchorGotFromACommand()
	{
		var ct = TestContext.Current.CancellationToken;
		var (ide, extension) = FullDuplexStream.CreatePair();
		Task served = ExtensionProcess.RunAsync(extension, typeof(ExtensionCommandFactoryTests.AnchorFillingCommand).Assembly);
		var rpc = StreamJsonRpc.JsonRpc.Attach(ide);
		var process = rpc.Attach<IExtensionProcessRpc>();
		int before;
		lock (ExtensionCommandFactoryTests.AnchorFillingCommand.Log) before = ExtensionCommandFactoryTests.AnchorFillingCommand.Log.Count;
		await process.ExecuteCommandAsync(typeof(ExtensionCommandFactoryTests.AnchorFillingCommand).FullName!, null, null, ct);
		string anchorType = typeof(ExtensionCommandFactoryTests.TestAnchor).FullName!;
		string ran;
		lock (ExtensionCommandFactoryTests.AnchorFillingCommand.Log)
			ran = ExtensionCommandFactoryTests.AnchorFillingCommand.Log.Skip(before).Single(l => l.StartsWith("added ", StringComparison.Ordinal)).Substring("added ".Length);
		await process.ExecuteDynamicCommandAsync(anchorType, ran, "/x/active.cs", null, ct);
		lock (ExtensionCommandFactoryTests.AnchorFillingCommand.Log)
			Assert.Contains($"{ran} /x/active.cs", ExtensionCommandFactoryTests.AnchorFillingCommand.Log.Skip(before));
		await Assert.ThrowsAsync<StreamJsonRpc.RemoteInvocationException>(() => process.ExecuteDynamicCommandAsync("No.Such.Anchor", "x", null, null, ct));
		rpc.Dispose();
		ide.Dispose();
		await served.WaitAsync(TimeSpan.FromSeconds(10), ct);
	}

	[Fact]
	public void ExtensionPart_Dispose_RunsDisposeBoolOnce()
	{
		var command = new ExtensionCommandFactoryTests.DisposeCountingCommand();
		int before = Volatile.Read(ref ExtensionCommandFactoryTests.DisposeCountingCommand.Disposed);
		Assert.False(command.WasDisposed);
		command.Dispose();
		command.Dispose();
		Assert.True(command.WasDisposed);
		Assert.Equal(before + 1, Volatile.Read(ref ExtensionCommandFactoryTests.DisposeCountingCommand.Disposed));
	}

	static (Host Host, ExtensibilityHostServer Server, RemoteExtensibilityHost Remote, OpenDevelopExtensibility Extensibility) Connect()
	{
		var (ide, extension) = FullDuplexStream.CreatePair();
		var host = new Host();
		var server = ExtensibilityHostServer.Start(host, ide);
		var remote = RemoteExtensibilityHost.Connect(extension);
		return (host, server, remote, ExtensibilityHosting.CreateExtensibility(remote));
	}

	static async Task Eventually(Func<bool> condition)
	{
		for (int i = 0; i < 200 && !condition(); i++)
			await Task.Delay(25, TestContext.Current.CancellationToken);
		Assert.True(condition());
	}

	[Fact]
	public async Task Areas_WorkOverTheWire()
	{
		var (host, server, remote, extensibility) = Connect();
		using var _ = server;
		using var __ = remote;
		var ct = TestContext.Current.CancellationToken;

		Assert.True(await extensibility.Shell().ShowPromptAsync("Go?", PromptOptions.OKCancel, ct));
		await extensibility.Documents().OpenDocumentAsync(Full("a.cs"), ct);
		Assert.Equal("text of " + Full("a.cs"), await extensibility.Documents().GetDocumentTextAsync(Full("a.cs"), ct));
		Assert.Equal(new[] { Full("a.cs"), Full("b.cs") }, await extensibility.Documents().GetOpenDocumentPathsAsync(ct));
		Assert.Contains("prompt:Go?:OK/Cancel:0:1:-", host.Calls);
		Assert.Contains("open:" + Full("a.cs"), host.Calls);

		// Snapshots arrive whole; an edit batch made against one goes back intact.
		var view = await remote.GetTextViewAsync(Full("a.cs"), ct);
		Assert.NotNull(view);
		Assert.Equal("0123456789", view!.Document.Text);
		Assert.True(view.Document.IsDirty);
		// Lines are derived from the text, not sent (a line refers back to its document).
		Assert.Equal("0123456789", Assert.Single(view.Document.Lines).Text);
		Assert.Equal(new TextRange(2, 3), view.Selection);
		Assert.Equal(new[] { new TextRange(2, 1), new TextRange(4, 1) }, view.Selections);
		Assert.Equal(5, view.CaretOffset);
		Assert.Null(await remote.GetTextViewAsync(Full("none.cs"), ct));
		Assert.Equal(8, (await extensibility.Editor().GetEditorOptionValueAsync(view.Document, KnownDocumentOptions.TabSizeOption, ct)).Value);
		Assert.Null(await remote.GetEditorOptionsAsync(Full("none.cs"), ct));
		await extensibility.Editor().EditAsync(batch => batch.SetSelections(view, new[] { new TextRange(1, 2), new TextRange(6, 1) }), ct);
		Assert.Contains("select:" + Full("a.cs") + ":10:" + new TextRange(1, 2) + "," + new TextRange(6, 1), host.Calls);
		await extensibility.Editor().EditAsync(batch => batch.Replace(view.Document, new TextRange(0, 1), "X"), ct);
		var edit = Assert.Single(host.Applied);
		Assert.Equal(Full("a.cs"), edit.Document.FilePath);
		Assert.Equal("0123456789", edit.Document.Text);
		Assert.Equal((new TextRange(0, 1), "X"), (edit.Range, edit.NewText));

		var solution = await extensibility.Workspaces().GetSolutionAsync(ct);
		Assert.Equal(2, solution!.Projects.Count);
		var project = solution.Projects[0];
		Assert.Equal(("P", "C#", "PAssembly"), (project.Name, project.Language, project.AssemblyName));
		var file = Assert.Single(project.Files);
		Assert.Equal((Full("a.cs"), "Compile", "Shared/a.cs", true), (file.FilePath, file.ItemType, file.LinkPath, file.IsHidden));
		Assert.Equal(file with { Metadata = new Dictionary<string, string> { ["Visible"] = "False", ["link"] = "Shared/a.cs" } }, file);
		Assert.NotEqual(new ProjectFileSnapshot(Full("a.cs"), "Compile"), file);
		var assembly = Assert.Single(project.AssemblyReferences);
		Assert.Equal(("4.0.0.0", "neutral", "xml", false, null), (assembly.Version, assembly.Culture, assembly.Aliases, assembly.CopyLocal, assembly.SpecificVersion));
		Assert.Equal(new ProjectContextSnapshot(Full("P.csproj"), "Release", "AnyCPU", true), Assert.Single(Assert.Single(solution.SolutionConfigurations).ProjectContexts));
		var release = await extensibility.Workspaces().GetProjectConfigurationAsync(Full("P.csproj"), "Release", null, "net11.0", new[] { "Optimize", "Missing" }, ct);
		Assert.Equal(("Release", "AnyCPU", "net11.0"), (release.Configuration, release.Platform, release.TargetFramework));
		Assert.Equal(("value of Optimize", null), (release.Properties["Optimize"], release.Properties["Missing"]));
		Assert.Equal(Full("P.dll"), Assert.Single(Assert.Single(release.OutputGroups).Outputs));
		// The init-only members cross the connection too; Q set none.
		Assert.Equal(new[] { "net10.0", "net11.0" }, project.TargetFrameworks);
		Assert.Equal(new[] { Full("Q.csproj") }, project.ProjectReferences);
		Assert.Empty(solution.Projects[1].TargetFrameworks);
		Assert.Empty(solution.Projects[1].ProjectReferences);
		// Project queries run over that snapshot.
		Assert.Equal(new[] { "P" }, await extensibility.Workspaces().QueryProjectsAsync(
			projects => projects.Where(p => p.Language == "C#" && p.TargetFrameworks.Contains("net11.0")).Select(p => p.Name), ct));
		Assert.False(host.LastProjectLookup.IncludeItems); // the query reads no files or references, so the host may leave them out
		Assert.Equal(new[] { "Q.csproj" }, await extensibility.Workspaces().QueryProjectsAsync(
			projects => projects.SelectMany(p => p.ProjectReferences).Select(r => System.IO.Path.GetFileName(r)), ct));
		Assert.True(host.LastProjectLookup.IncludeItems);
		Assert.Equal(2, (await extensibility.Workspaces().QueryProjectsAsync(projects => projects.Where(p => p.Name != ""), ct)).Count);
		Assert.True(host.LastProjectLookup.IncludeItems); // whole snapshots are results
		// The lookups by path, GUID and capabilities filter the same snapshot.
		var workspaces = extensibility.Workspaces();
		Func<IQueryable<ProjectSnapshot>, IEnumerable<string>> names = projects => projects.Select(p => p.Name);
		Assert.Equal(Host.PGuid, project.Guid);
		Assert.Equal(new[] { "CSharp", "Managed" }, project.Capabilities);
		Assert.Equal(new[] { "Q" }, await workspaces.QueryProjectByPathAsync(names, Full("Q.csproj"), ct));
		Assert.Equal(new[] { Full("Q.csproj") }, host.LastProjectLookup.Paths);
		Assert.Null(host.LastProjectLookup.Guids);
		Assert.Equal(new[] { "P", "Q" }, await workspaces.QueryProjectsByPathAsync(names, new[] { Full("Q.csproj"), Full("P.csproj"), Full("none.csproj") }, ct));
		Assert.Equal(new[] { "P" }, await workspaces.QueryProjectByGuidAsync(names, Host.PGuid, ct));
		Assert.Null(host.LastProjectLookup.Paths);
		Assert.Equal(new[] { Host.PGuid }, host.LastProjectLookup.Guids);
		Assert.Empty(await workspaces.QueryProjectsByGuidAsync(names, new[] { Guid.Empty }, ct)); // Q's unknown GUID matches nothing
		Assert.Equal(new[] { "Q" }, await workspaces.QueryProjectsByCapabilitiesAsync(names, "managed & !CSharp", ct));
		Assert.Equal("managed & !CSharp", host.LastProjectLookup.Capabilities);
		Assert.Equal(new[] { "P", "Q" }, await workspaces.QueryProjectsByCapabilitiesAsync(names, "CSharp | TestContainer", ct));
		Assert.Throws<ArgumentException>(() => { var t = workspaces.QueryProjectsByCapabilitiesAsync(names, "CSharp &", ct); });
		Assert.Throws<ArgumentException>(() => { var t = workspaces.QueryProjectByPathAsync(names, "relative.csproj", ct); });
		// The active project: the one whose file is selected, else the one listing the file, else the one whose folder holds it.
		Assert.Equal("Q", (await workspaces.GetActiveProjectAsync(new Context(Full("Q.csproj"), null), ct))?.Name);
		Assert.Equal(new[] { Full("Q.csproj") }, host.LastProjectLookup.Paths); // the files of one project, not of the solution
		Assert.Equal("P", (await workspaces.GetActiveProjectAsync(new Context(null, Full("a.cs")), ct))?.Name);
		Assert.NotNull(await workspaces.GetActiveProjectAsync(new Context(Full("new.txt"), null), ct));
		Assert.Null(await workspaces.GetActiveProjectAsync(new Context(null, null), ct));
		Assert.Equal(new Uri(Full("a.cs")), await OpenDevelop.Extensibility.Commands.ClientContextExtensions.GetActiveDocumentUriAsync(new Context(null, Full("a.cs")), ct));
		Assert.Null(await OpenDevelop.Extensibility.Commands.ClientContextExtensions.GetActiveDocumentUriAsync(new Context(null, null), ct));

		// An open document's snapshot, by path or file URI; null for a file that is not open.
		var open = await extensibility.Documents().GetOpenDocumentAsync(new Uri(Full("b.cs")), ct);
		Assert.Equal((Full("b.cs"), "text of " + Full("b.cs"), false), (open!.FilePath, open.Text, open.IsDirty));
		open = await extensibility.Documents().GetOpenDocumentAsync(Full("a.cs"), ct);
		Assert.Equal(("text of " + Full("a.cs"), true), (open!.Text, open.IsDirty));
		var edited = await extensibility.Editor().EditAsync(batch => batch.Insert(open, 0, "x"), ct);
		Assert.True(edited.DocumentEditResults[open].After!.IsDirty);
		host.Applied.Clear();
		Assert.Null(await extensibility.Documents().GetOpenDocumentAsync(Full("c.cs"), ct));
		Assert.Throws<ArgumentException>(() => { var t = extensibility.Documents().GetOpenDocumentAsync(new Uri("https://example.com/a.cs"), ct); });

		await extensibility.Workspaces().UpdateAsync(batch => batch.AddFile(Full("P.csproj"), Full("n.cs"), "None"), ct);
		Assert.Equal(new ProjectChange(ProjectChangeKind.AddFile, Full("P.csproj"), Full("n.cs"), "None"), Assert.Single(host.Changes));
		host.Changes.Clear();
		await extensibility.Workspaces().UpdateAsync(batch => batch
			.AddLinkedFile(Full("P.csproj"), Full("n.cs"))
			.SetConfigurationProperty(Full("P.csproj"), "Optimize", "$(X)", "Release", null, ProjectPropertyStorage.UserFile, isExpression: true)
			.SetAssemblyReferenceCopyLocal(Full("P.csproj"), "A", false), ct);
		Assert.Equal(new[] {
			new ProjectChange(ProjectChangeKind.AddFile, Full("P.csproj"), Full("n.cs"), null) { Value = "n.cs" },
			new ProjectChange(ProjectChangeKind.SetUserProperty, Full("P.csproj"), "", null) { Name = "Optimize", Value = "$(X)", Configuration = "Release", IsExpression = true },
			new ProjectChange(ProjectChangeKind.SetAssemblyReferenceCopyLocal, Full("P.csproj"), "", null) { Name = "A", Value = "false" },
		}, host.Changes);
		await Assert.ThrowsAsync<ArgumentException>(() => extensibility.Workspaces().UpdateAsync(batch => batch.AddLinkedFile(Full("P.csproj"), Full("n.cs"), "../n.cs"), ct));
		await Assert.ThrowsAsync<ArgumentException>(() => extensibility.Workspaces().UpdateAsync(batch => batch.SetConfigurationProperty(Full("P.csproj"), "A", "b", null, null), ct));

		await remote.WriteSettingAsync("k", "v", ct);
		Assert.Equal("v", await remote.ReadSettingAsync("k", ct));
		Assert.Null(await remote.ReadSettingAsync("missing", ct));

		// Output is one-way and ordered.
		using (var channel = await extensibility.Views().Output.CreateOutputChannelAsync("Remote", ct)) {
			await channel.Writer.WriteLineAsync("one");
			await channel.Writer.WriteLineAsync("two");
		}
		Assert.Contains("channel:Remote", host.Calls);
		await Eventually(() => { lock (host.Written) return string.Concat(host.Written).Contains("two"); });
		string written;
		lock (host.Written) written = string.Concat(host.Written);
		Assert.True(written.IndexOf("one", StringComparison.Ordinal) < written.IndexOf("two", StringComparison.Ordinal), written);

		remote.ReportError(new InvalidOperationException("listener broke"));
		await Eventually(() => { lock (host.Errors) return host.Errors.Count == 1; });
		Assert.Contains("listener broke", host.Errors[0].Message);
	}

	[Fact]
	public async Task DocumentedExceptions_AreThrownAgainOnTheExtensionSide()
	{
		var (host, server, remote, extensibility) = Connect();
		using var _ = server;
		using var __ = remote;
		var ct = TestContext.Current.CancellationToken;
		var document = new TextDocumentSnapshot(Full("a.cs"), "abc");

		host.NextFault = new DocumentChangedException(Full("a.cs"));
		// The host's DocumentChangedException crosses the wire; EditAsync reports it as a failed response.
		var changed = await extensibility.Editor().EditAsync(b => b.Insert(document, 0, "x"), ct);
		Assert.False(changed.Succeeded);
		Assert.Contains(Full("a.cs"), changed.Message);
		Assert.Equal(EditResult.Failed, changed.DocumentEditResults[document].EditResult);

		host.NextFault = new FileNotFoundException("gone", Full("n.cs"));
		var missing = await Assert.ThrowsAsync<FileNotFoundException>(() => extensibility.Workspaces().UpdateAsync(b => b.AddFile(Full("P.csproj"), Full("n.cs")), ct));
		Assert.Equal(Full("n.cs"), missing.FileName);

		host.NextFault = new NotSupportedException("globbed");
		Assert.Equal("globbed", (await Assert.ThrowsAsync<NotSupportedException>(() => extensibility.Workspaces().UpdateAsync(b => b.RemoveFile(Full("P.csproj"), Full("a.cs")), ct))).Message);

		host.NextFault = new ArgumentException("unknown project");
		await Assert.ThrowsAsync<ArgumentException>(() => extensibility.Documents().OpenDocumentAsync(Full("a.cs"), ct));

		Assert.Empty(host.Applied);
		Assert.Empty(host.Changes);
	}

	[Fact]
	public async Task DocumentEvents_ArriveInOrder_AndStopOnDisposeOrDisconnect()
	{
		var (host, server, remote, extensibility) = Connect();
		var ct = TestContext.Current.CancellationToken;

		var listener = new Listener { Expected = 6 };
		var subscription = await extensibility.Documents().SubscribeAsync(listener, null, ct);
		host.RenameSink!(DocumentEventKind.Saving, Full("a.cs"), null);
		host.Sink!(DocumentEventKind.Saved, Full("a.cs"));
		host.RenameSink!(DocumentEventKind.Renamed, Full("b.cs"), Full("a.cs")); // the old path crosses the wire
		host.RenameSink!(DocumentEventKind.Hidden, Full("b.cs"), null);
		host.RenameSink!(DocumentEventKind.Shown, Full("c.cs"), null);
		Assert.True(await listener.Saw.Task.WaitAsync(TimeSpan.FromSeconds(10), ct));
		lock (listener.Events)
			Assert.Equal(new[] { "Opened " + Full("early.cs"), "Saving " + Full("a.cs"), "Saved " + Full("a.cs"),
				"Renamed " + Full("a.cs") + " -> " + Full("b.cs"), "Hidden " + Full("b.cs"), "Shown " + Full("c.cs") }, listener.Events);

		subscription.Dispose();
		await Eventually(() => Volatile.Read(ref host.Disposals) == 1);

		// A second subscription is closed by the IDE side when the extension process goes away.
		var host2Listener = new Listener { Expected = 1 };
		await extensibility.Documents().SubscribeAsync(host2Listener, null, ct);
		remote.Dispose();
		await Eventually(() => Volatile.Read(ref host.Disposals) == 2);
		server.Dispose();
		Assert.Equal(2, Volatile.Read(ref host.Disposals));
	}

	[Fact]
	public async Task ProjectSession_ReportsItsOutputAndEnd_AndIsStopped_OverTheWire()
	{
		var (host, server, remote, extensibility) = Connect();
		var ct = TestContext.Current.CancellationToken;
		var lines = new Lines();
		var request = new ProjectSessionRequest(Full("p.csproj")) {
			Debug = true, LaunchProfile = "https", Arguments = new[] { "a b", "" }, Environment = new Dictionary<string, string> { ["A"] = "1" },
		};
		var session = await extensibility.Workspaces().StartProjectSessionAsync(request, lines, ct);
		Assert.Equal(FakeProjectSession.Id, session.ProcessId);
		Assert.Equal((request.ProjectPath, true, true, "https"), (host.SessionRequest!.ProjectPath, host.SessionRequest.Debug, host.SessionRequest.UseLaunchProfile, host.SessionRequest.LaunchProfile));
		Assert.Equal(request.Arguments, host.SessionRequest.Arguments);
		Assert.Equal("1", host.SessionRequest.Environment!["A"]);
		for (int i = 0; i < 100; i++)
			host.Session!.Sink(new ProjectSessionEvent("line " + i, i % 2 == 1, false, null));
		Assert.False(session.Completion.IsCompleted);
		await session.StopAsync(ct);
		Assert.Equal(1, host.Session!.Stops);
		Assert.Equal(143, await session.Completion.WaitAsync(TimeSpan.FromSeconds(10), ct));
		// All output, in order, before the end.
		Assert.Equal(new[] { "first False" }.Concat(Enumerable.Range(0, 100).Select(i => $"line {i} {i % 2 == 1}")), lines.Items);
		await session.StopAsync(ct);
		Assert.Equal(1, host.Session.Stops);
		await Assert.ThrowsAsync<ArgumentException>(() => extensibility.Workspaces().StartProjectSessionAsync(new("relative.csproj"), null, ct));
		remote.Dispose();
		server.Dispose();
	}

	[Fact]
	public async Task ProjectSession_IsStopped_WhenItsExtensionGoesAway()
	{
		var (host, server, remote, extensibility) = Connect();
		await extensibility.Workspaces().StartProjectSessionAsync(new(Full("p.csproj")), null, TestContext.Current.CancellationToken);
		remote.Dispose();
		Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref host.Session!.Stops) == 1, TimeSpan.FromSeconds(10)));
		server.Dispose();
	}

	sealed class Lines : IProgress<ProjectSessionOutput>
	{
		public readonly List<string> Items = new();
		public void Report(ProjectSessionOutput value) => Items.Add(value.Line + " " + value.IsError);
	}

	[Fact]
	public async Task SolutionEvents_ArriveInOrder_OverTheWire_AndStopOnDispose()
	{
		var (host, server, remote, extensibility) = Connect();
		var ct = TestContext.Current.CancellationToken;

		var listener = new SolutionListener { Expected = 4 };
		var subscription = await extensibility.Workspaces().SubscribeAsync(listener, ct);
		host.SolutionSink!(SolutionEventKind.Opening, Full("a.sln"), null);
		host.SolutionSink!(SolutionEventKind.Opened, Full("a.sln"), null);
		host.SolutionSink!(SolutionEventKind.ProjectRemoved, Full("a.sln"), Full("old.csproj")); // default member: ignored
		host.SolutionSink!(SolutionEventKind.ProjectAdded, Full("a.sln"), Full("p.csproj"));
		host.SolutionSink!(SolutionEventKind.Closed, Full("a.sln"), null);
		Assert.True(await listener.Saw.Task.WaitAsync(TimeSpan.FromSeconds(10), ct));
		lock (listener.Events)
			Assert.Equal(new[] { "Opening " + Full("a.sln"), "Opened " + Full("a.sln"), "Added " + Full("p.csproj") + " to " + Full("a.sln"), "Closed " + Full("a.sln") }, listener.Events);

		subscription.Dispose();
		await Eventually(() => Volatile.Read(ref host.Disposals) == 1);
		host.SolutionSink!(SolutionEventKind.Opened, Full("late.sln"), null);
		await Task.Delay(200, ct);
		lock (listener.Events)
			Assert.Equal(4, listener.Events.Count);
		remote.Dispose();
		server.Dispose();
	}

	[Fact]
	public async Task FolderWorkspaceEvents_ReachTheirListenerMembers_OverTheWire()
	{
		var (host, server, remote, extensibility) = Connect();
		var ct = TestContext.Current.CancellationToken;

		var listener = new SolutionListener { Expected = 3 };
		using (await extensibility.Workspaces().SubscribeAsync(listener, ct)) {
			host.SolutionSink!(SolutionEventKind.FolderOpened, Full("app"), null);
			host.SolutionSink!(SolutionEventKind.FolderClosed, Full("app"), null);
			host.SolutionSink!(SolutionEventKind.Opened, Full("a.sln"), null);
			Assert.True(await listener.Saw.Task.WaitAsync(TimeSpan.FromSeconds(10), ct));
			lock (listener.Events)
				Assert.Equal(new[] { "Folder opened " + Full("app"), "Folder closed " + Full("app"), "Opened " + Full("a.sln") }, listener.Events);
		}
		remote.Dispose();
		server.Dispose();
	}

	sealed class FileOperationListener : IFileOperationListener
	{
		public readonly List<string> Events = new();
		public readonly TaskCompletionSource<bool> Saw = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public int Expected;

		Task Add(string e)
		{
			lock (Events) {
				Events.Add(e);
				if (Events.Count == Expected)
					Saw.TrySetResult(true);
			}
			return Task.CompletedTask;
		}

		public Task CreatedAsync(FileOperationEventArgs e, CancellationToken cancellationToken) => Add("Created " + e.Path + (e.IsDirectory ? " (folder)" : ""));
		public Task CopiedAsync(FileOperationEventArgs e, CancellationToken cancellationToken) => Add("Copied " + e.SourcePath + " to " + e.Path);
		public Task RenamedAsync(FileOperationEventArgs e, CancellationToken cancellationToken) => Add("Renamed " + e.SourcePath + " to " + e.Path);
	}

	[Fact]
	public async Task FileOperations_ArriveInOrder_OverTheWire_AndStopOnDispose()
	{
		var (host, server, remote, extensibility) = Connect();
		var ct = TestContext.Current.CancellationToken;

		var listener = new FileOperationListener { Expected = 3 };
		var subscription = await extensibility.Workspaces().SubscribeAsync(listener, ct);
		host.FileOperationSink!(FileOperationKind.Created, Full("src"), null, true);
		host.FileOperationSink!(FileOperationKind.Deleted, Full("gone.cs"), null, false); // default member: ignored
		host.FileOperationSink!(FileOperationKind.Copied, Full("b.cs"), Full("a.cs"), false);
		host.FileOperationSink!(FileOperationKind.Renamed, Full("c.cs"), Full("b.cs"), false);
		Assert.True(await listener.Saw.Task.WaitAsync(TimeSpan.FromSeconds(10), ct));
		lock (listener.Events)
			Assert.Equal(new[] { "Created " + Full("src") + " (folder)", "Copied " + Full("a.cs") + " to " + Full("b.cs"), "Renamed " + Full("b.cs") + " to " + Full("c.cs") }, listener.Events);

		subscription.Dispose();
		await Eventually(() => Volatile.Read(ref host.Disposals) == 1);
		host.FileOperationSink!(FileOperationKind.Created, Full("late.cs"), null, false);
		await Task.Delay(200, ct);
		lock (listener.Events)
			Assert.Equal(3, listener.Events.Count);
		remote.Dispose();
		server.Dispose();
	}

	sealed class TextListener : ITextViewChangedListener
	{
		public readonly List<string> Events = new();
		public readonly TaskCompletionSource<bool> Saw = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public int Expected;

		public Task TextViewChangedAsync(TextViewChangedArgs e, CancellationToken cancellationToken)
		{
			lock (Events) {
				Events.Add(Path.GetFileName(e.FilePath) + ":" + (e.After?.Document.Text ?? "closed"));
				if (Events.Count == Expected)
					Saw.TrySetResult(true);
			}
			return Task.CompletedTask;
		}
	}

	[Fact]
	public async Task TextChanges_CrossAsPaths_AndArriveWithASnapshotTakenOnDelivery()
	{
		var (host, server, remote, extensibility) = Connect();
		var ct = TestContext.Current.CancellationToken;

		var listener = new TextListener { Expected = 2 };
		var subscription = await extensibility.Editor().SubscribeAsync(listener, @"\.cs$", ct);
		host.TextSink!(Full("a.cs"));
		host.TextSink!(Full("notes.txt")); // filtered out
		host.TextSink!(Full("gone.cs"));   // no longer open: the snapshot is null
		Assert.True(await listener.Saw.Task.WaitAsync(TimeSpan.FromSeconds(10), ct));
		lock (listener.Events)
			Assert.Equal(new[] { "a.cs:0123456789", "gone.cs:closed" }, listener.Events);

		subscription.Dispose();
		await Eventually(() => Volatile.Read(ref host.Disposals) == 1);
		remote.Dispose();
		server.Dispose();
	}

	[Fact]
	public async Task EditorOptionSubscriptions_ReportChangedValues_OverTheWire()
	{
		var (host, server, remote, extensibility) = Connect();
		using var serverScope = server;
		using var remoteScope = remote;
		var ct = TestContext.Current.CancellationToken;
		var seen = new List<int>();
		var arrived = new SemaphoreSlim(0);
		var document = new TextDocumentSnapshot(Full("a.cs"), "");
		IDisposable subscription = await extensibility.Editor().SubscribeToOptionChangesAsync(document, KnownDocumentOptions.TabSizeOption, ct,
			value => { lock (seen) seen.Add(value); arrived.Release(); return Task.CompletedTask; });
		await Eventually(() => host.OptionSink != null);

		host.OptionSink!(); // nothing changed: not reported
		host.TabSize = "2";
		host.OptionSink!();
		Assert.True(await arrived.WaitAsync(TimeSpan.FromSeconds(10), ct));
		host.OptionSink!(); // still 2
		host.TabSize = "4";
		host.OptionSink!();
		Assert.True(await arrived.WaitAsync(TimeSpan.FromSeconds(10), ct));
		lock (seen)
			Assert.Equal(new[] { 2, 4 }, seen);

		subscription.Dispose();
		await Eventually(() => host.OptionSink == null);
	}

	[Fact]
	public async Task SettingSubscriptions_DeliverTheCurrentValueThenChanges_OverTheWire()
	{
		var (host, server, remote, extensibility) = Connect();
		using var serverScope = server;
		using var remoteScope = remote;
		var ct = TestContext.Current.CancellationToken;
		var settings = extensibility.Settings();
		var level = OpenDevelop.Extensibility.Settings.Setting.Integer("sample.level", "Level", 5, minimum: 1, maximum: 9);
		var other = OpenDevelop.Extensibility.Settings.Setting.Boolean("sample.other", "Other", false);

		var seen = new List<int>();
		var arrived = new SemaphoreSlim(0);
		IDisposable subscription = await settings.SubscribeAsync(level, ct, value => { lock (seen) seen.Add(value); arrived.Release(); });
		Assert.True(await arrived.WaitAsync(TimeSpan.FromSeconds(10), ct)); // the current value, at once
		await settings.WriteValueAsync(level, 7, ct);
		Assert.True(await arrived.WaitAsync(TimeSpan.FromSeconds(10), ct));
		await settings.WriteValueAsync(other, true, ct); // another setting: not delivered
		await settings.WriteAsync(b => b.WriteSetting(level, 2), "Batch", ct);
		Assert.True(await arrived.WaitAsync(TimeSpan.FromSeconds(10), ct));
		lock (seen)
			Assert.Equal(new[] { 5, 7, 2 }, seen);

		subscription.Dispose();
		await Eventually(() => Volatile.Read(ref host.SettingSink) == null);
		await settings.WriteValueAsync(level, 3, ct);
		Assert.False(await arrived.WaitAsync(TimeSpan.FromMilliseconds(300), ct));
		await Assert.ThrowsAsync<ArgumentNullException>(() => settings.SubscribeAsync(level, ct, null!));
	}

	sealed class EchoChannel : ICSharpCode.SharpDevelop.Extensibility.IVisualizerObjectSourceChannel
	{
		public byte[]? Replaced;

		public Task<byte[]> TransferAsync(byte[] message, CancellationToken cancellationToken)
			=> Task.FromResult(message == null ? new byte[] { 1, 2, 3 } : message.Reverse().ToArray());

		public Task ReplaceAsync(byte[] message, CancellationToken cancellationToken)
		{
			Replaced = message;
			return Task.CompletedTask;
		}
	}

	[Fact]
	public async Task VisualizerObjectSource_CarriesBytes_OverTheWire()
	{
		var (_, server, remote, extensibility) = Connect();
		using var serverScope = server;
		using var remoteScope = remote;
		var ct = TestContext.Current.CancellationToken;
		var channel = new EchoChannel();
		int id = ICSharpCode.SharpDevelop.Extensibility.VisualizerObjectSources.Register(channel);
		try {
			var target = OpenDevelop.Extensibility.Hosting.ExtensibilityHosting.ConnectObjectSource(
				new OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerTarget("b", "T", "v"), extensibility, id);
			var source = Assert.IsType<OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerObjectSourceClient>(target.ObjectSource);
			Assert.Equal(new byte[] { 1, 2, 3 }, System.Buffers.BuffersExtensions.ToArray((await source.RequestDataAsync(null, ct))!.Value));
			Assert.Equal(new byte[] { 9, 8 }, System.Buffers.BuffersExtensions.ToArray((await source.RequestDataAsync(new System.Buffers.ReadOnlySequence<byte>(new byte[] { 8, 9 }), ct))!.Value));
			await source.ReplaceTargetObjectAsync(new System.Buffers.ReadOnlySequence<byte>(new byte[] { 7 }), ct);
			Assert.Equal(new byte[] { 7 }, channel.Replaced);
		} finally {
			ICSharpCode.SharpDevelop.Extensibility.VisualizerObjectSources.Unregister(id);
		}
		// Once the window closes, the extension's call fails in the IDE and the failure comes back.
		var gone = OpenDevelop.Extensibility.Hosting.ExtensibilityHosting.ConnectObjectSource(
			new OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerTarget("b", "T", "v"), extensibility, id);
		await Assert.ThrowsAnyAsync<Exception>(() => gone.ObjectSource!.RequestDataAsync(null, ct));
		Assert.Null(OpenDevelop.Extensibility.Hosting.ExtensibilityHosting.ConnectObjectSource(
			new OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerTarget("b", "T", "v"), extensibility, 0).ObjectSource);
	}

	sealed record LevelSnapshot(int Level, bool Other, int Updates);

	sealed class LevelObserver : OpenDevelop.Extensibility.Settings.SettingCategoryObserver<LevelSnapshot>
	{
		public LevelObserver(OpenDevelop.Extensibility.OpenDevelopExtensibility extensibility, params OpenDevelop.Extensibility.Settings.Setting[] settings)
			: base(extensibility, "sample", settings, new LevelSnapshot(0, false, 0)) { }

		protected override LevelSnapshot HandleUpdate(LevelSnapshot snapshot, IReadOnlyDictionary<string, object?> values)
			=> new((int)values["sample.level"]!, (bool)values["sample.other"]!, snapshot.Updates + 1);
	}

	[Fact]
	public async Task SettingCategoryObserver_KeepsASnapshot_OverTheWire()
	{
		var (host, server, remote, extensibility) = Connect();
		using var serverScope = server;
		using var remoteScope = remote;
		var ct = TestContext.Current.CancellationToken;
		var settings = extensibility.Settings();
		var level = OpenDevelop.Extensibility.Settings.Setting.Integer("sample.level", "Level", 5, minimum: 1, maximum: 9);
		var other = OpenDevelop.Extensibility.Settings.Setting.Boolean("sample.other", "Other", false);
		var unrelated = OpenDevelop.Extensibility.Settings.Setting.Boolean("sample.unrelated", "Unrelated", false);

		var observer = new LevelObserver(extensibility, level, other);
		Assert.Equal("sample", observer.CategoryId);
		Assert.Equal(new LevelSnapshot(5, false, 1), await observer.GetSnapshotAsync(ct)); // built from the current values
		var changed = new List<LevelSnapshot>();
		var arrived = new SemaphoreSlim(0);
		observer.Changed += snapshot => { lock (changed) changed.Add(snapshot); arrived.Release(); return Task.CompletedTask; };

		await settings.WriteValueAsync(level, 7, ct);
		Assert.True(await arrived.WaitAsync(TimeSpan.FromSeconds(10), ct));
		await settings.WriteValueAsync(unrelated, true, ct); // not observed
		await settings.WriteValueAsync(other, true, ct);
		Assert.True(await arrived.WaitAsync(TimeSpan.FromSeconds(10), ct));
		lock (changed)
			Assert.Equal(new[] { new LevelSnapshot(7, false, 2), new LevelSnapshot(7, true, 3) }, changed);
		Assert.Equal(new LevelSnapshot(7, true, 3), await observer.GetSnapshotAsync(ct));

		observer.Dispose();
		await Eventually(() => Volatile.Read(ref host.SettingSink) == null);
		await settings.WriteValueAsync(level, 3, ct);
		Assert.False(await arrived.WaitAsync(TimeSpan.FromMilliseconds(300), ct));
	}

	sealed class SampleWindow : OpenDevelop.Extensibility.ToolWindows.ToolWindow
	{
		public override OpenDevelop.Extensibility.ToolWindows.ToolWindowConfiguration ToolWindowConfiguration => new("Sample");
		public override Task<OpenDevelop.Extensibility.ToolWindows.RemoteUserControl> GetContentAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
	}

	[Fact]
	public async Task ToolWindow_ShowsAndHidesItself_OverTheWire()
	{
		var (host, server, remote, extensibility) = Connect();
		using var serverScope = server;
		using var remoteScope = remote;
		var ct = TestContext.Current.CancellationToken;
		var window = new SampleWindow();
		await Assert.ThrowsAsync<InvalidOperationException>(() => window.ShowAsync(true, ct)); // not attached yet
		ExtensibilityHosting.AttachPart(window, extensibility);

		await window.ShowAsync(false, ct);
		await window.HideAsync(ct);
		await extensibility.Shell().HideToolWindowAsync<SampleWindow>(ct);
		lock (host.ShownToolWindows)
			Assert.Equal(new[] { typeof(SampleWindow).FullName }, host.ShownToolWindows);
		lock (host.IdeCalls)
			Assert.Equal(new[] { "hide " + typeof(SampleWindow).FullName, "hide " + typeof(SampleWindow).FullName }, host.IdeCalls.Where(c => c.StartsWith("hide ", StringComparison.Ordinal)));
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Shell().HideToolWindowAsync("", ct); });
	}

	enum SaveChoice { Save, Discard, Cancel }

	[Fact]
	public async Task DocumentSaveAndClose_WorkOverTheWire()
	{
		var (host, server, remote, extensibility) = Connect();
		using var serverScope = server;
		using var remoteScope = remote;
		var ct = TestContext.Current.CancellationToken;
		var documents = extensibility.Documents();

		await documents.SaveDocumentAsync(Full("a.cs"), ct);
		await documents.SaveAllAsync(ct);
		Assert.True(await documents.CloseDocumentAsync(Full("a.cs"), SaveDocumentOption.SaveIfDirty, ct));
		Assert.False(await documents.CloseDocumentAsync(Full("b.cs"), SaveDocumentOption.PromptSave, ct));
		Assert.Equal(new[] { "save:" + Full("a.cs"), "saveAll", "close:" + Full("a.cs") + ":SaveIfDirty", "close:" + Full("b.cs") + ":PromptSave" },
			host.Calls.Where(c => c.StartsWith("save", StringComparison.Ordinal) || c.StartsWith("close:", StringComparison.Ordinal)).ToArray());

		await documents.OpenDocumentAsync(Full("a.cs"), new OpenDocumentOptions(new TextRange(3, 2), Activate: false), ct);
		await documents.OpenDocumentAsync(Full("b.cs"), new OpenDocumentOptions(EnsureVisible: new TextRange(9, 0)), ct);
		Assert.Contains($"openWith:{Full("a.cs")}:{new TextRange(3, 2)}::False", host.Calls);
		Assert.Contains($"openWith:{Full("b.cs")}::{new TextRange(9, 0)}:", host.Calls);
		Assert.Throws<ArgumentOutOfRangeException>(() => { _ = documents.OpenDocumentAsync(Full("a.cs"), new OpenDocumentOptions(new TextRange(-1, 0)), ct); });
		Assert.Throws<ArgumentNullException>(() => { _ = documents.OpenDocumentAsync(Full("a.cs"), null!, ct); });

		await documents.ReloadDocumentAsync(Full("a.cs"), ct);
		Assert.Contains("reload:" + Full("a.cs"), host.Calls);
		Assert.Throws<ArgumentException>(() => { _ = documents.ReloadDocumentAsync("a.cs", ct); });
		Assert.True(await documents.SaveDocumentAsAsync(Full("a.cs"), Full("b.cs"), ct));
		Assert.Contains("saveas:" + Full("a.cs") + ">" + Full("b.cs"), host.Calls);
		Assert.True(await documents.SaveDocumentCopyAsync(Full("a.cs"), Full("copy.cs"), ct));
		Assert.Contains("savecopy:" + Full("a.cs") + ">" + Full("copy.cs"), host.Calls);
		Assert.False(await documents.RenameDocumentAsync(Full("b.cs"), Full("c.cs"), ct));
		Assert.Contains("rename:" + Full("b.cs") + ">" + Full("c.cs"), host.Calls);
		Assert.Throws<ArgumentException>(() => { _ = documents.RenameDocumentAsync(Full("b.cs"), "c.cs", ct); });
		Assert.Throws<ArgumentException>(() => { _ = documents.SaveDocumentAsync("a.cs", ct); });
		Assert.Throws<ArgumentOutOfRangeException>(() => { _ = documents.CloseDocumentAsync(Full("a.cs"), (SaveDocumentOption)7, ct); });

		// A file URI names the same workspace path; other schemes are refused before anything is sent.
		host.Calls.Clear();
		await documents.OpenDocumentAsync(new Uri(Full("u.cs")), ct);
		await documents.OpenDocumentAsync(new Uri(Full("v.cs")), new OpenDocumentOptions(Activate: false), ct);
		await documents.SaveDocumentAsync(new Uri(Full("u.cs")), ct);
		Assert.True(await documents.CloseDocumentAsync(new Uri(Full("u.cs")), SaveDocumentOption.SaveIfDirty, ct));
		Assert.Contains("open:" + Full("u.cs"), host.Calls);
		Assert.Contains($"openWith:{Full("v.cs")}:::False", host.Calls);
		Assert.Contains("save:" + Full("u.cs"), host.Calls);
		Assert.Contains("close:" + Full("u.cs") + ":SaveIfDirty", host.Calls);
		var remoteUri = new Uri("vscode-remote://box/home/u.cs");
		Assert.Throws<ArgumentException>(() => { _ = documents.OpenDocumentAsync(remoteUri, ct); });
		Assert.Throws<ArgumentException>(() => { _ = documents.SaveDocumentAsync(remoteUri, ct); });
		Assert.Throws<ArgumentException>(() => { _ = documents.CloseDocumentAsync(remoteUri, SaveDocumentOption.NoSave, ct); });
	}

	[Fact]
	public async Task Prompts_MapChoicesDismissalAndText_OverTheWire()
	{
		var (host, server, remote, extensibility) = Connect();
		using var serverScope = server;
		using var remoteScope = remote;
		var ct = TestContext.Current.CancellationToken;
		var shell = extensibility.Shell();
		string[] Calls() { lock (host.Calls) return host.Calls.Where(c => c.StartsWith("prompt:") || c.StartsWith("input:")).ToArray(); }

		var save = new PromptOptions<SaveChoice> {
			Title = "Unsaved",
			Choices = { { "Save", SaveChoice.Save }, { "Discard", SaveChoice.Discard } },
			DismissedReturns = SaveChoice.Cancel,
			DefaultChoiceIndex = 1,
		};
		Assert.Equal(SaveChoice.Discard, await shell.ShowPromptAsync("pick:Discard", save, ct));
		Assert.Equal(SaveChoice.Cancel, await shell.ShowPromptAsync("dismiss", save, ct));
		Assert.Equal(SaveChoice.Save, await shell.ShowPromptAsync("pick:Save", save, ct));
		var withCancel = save.WithCancel(SaveChoice.Cancel, isDefault: true);
		Assert.Equal(SaveChoice.Cancel, await shell.ShowPromptAsync("pick:Cancel", withCancel, ct));
		Assert.Equal(2, save.Choices.Count); // WithCancel copies

		Assert.True(await shell.ShowPromptAsync("ok", PromptOptions.OK, ct));
		Assert.False(await shell.ShowPromptAsync("dismiss", PromptOptions.OK, ct));
		Assert.False(await shell.ShowPromptAsync("pick:Cancel", PromptOptions.RetryCancel, ct));
		Assert.Equal(PromptOptions.OKCancel, PromptOptions.OKCancel); // value equality, choices by sequence

		Assert.Equal("draft!", await shell.ShowPromptAsync("Name?", InputPromptOptions.Default with { DefaultText = "draft", Title = "New" }, ct));
		Assert.Null(await shell.ShowPromptAsync("dismiss", InputPromptOptions.Default, ct));

		Assert.Equal(new[] {
			"prompt:pick:Discard:Save/Discard:1:-1:Unsaved",
			"prompt:dismiss:Save/Discard:1:-1:Unsaved",
			"prompt:pick:Save:Save/Discard:1:-1:Unsaved",
			"prompt:pick:Cancel:Save/Discard/Cancel:2:2:Unsaved",
			"prompt:ok:OK:0:-1:-",
			"prompt:dismiss:OK:0:-1:-",
			"prompt:pick:Cancel:Retry/Cancel:0:1:-",
			"input:Name?:New:draft",
			"input:dismiss:-:-",
		}, Calls());

		Assert.Throws<ArgumentException>(() => { _ = shell.ShowPromptAsync("none", new PromptOptions<SaveChoice>(), ct); });
		Assert.Throws<ArgumentOutOfRangeException>(() => { _ = shell.ShowPromptAsync("bad", save with { DefaultChoiceIndex = 5 }, ct); });
		Assert.Throws<ArgumentException>(() => new ChoiceDescription(" "));
	}

	[Fact]
	public async Task Prompts_IconPresetsValidationAndFailures_OverTheWire()
	{
		var (host, server, remote, extensibility) = Connect();
		var ct = TestContext.Current.CancellationToken;
		var shell = extensibility.Shell();
		string[] Calls() { lock (host.Calls) return host.Calls.Where(c => c.StartsWith("prompt:") || c.StartsWith("input:")).ToArray(); }

		Assert.True(await shell.ShowPromptAsync("a", PromptOptions.AlertConfirm, ct));
		Assert.True(await shell.ShowPromptAsync("e", PromptOptions.ErrorConfirm, ct));
		Assert.True(await shell.ShowPromptAsync("h", PromptOptions.HelpConfirm, ct));
		Assert.True(await shell.ShowPromptAsync("i", PromptOptions.InformationConfirm, ct));
		Assert.False(await shell.ShowPromptAsync("dismiss", PromptOptions.WarningConfirm, ct));
		Assert.True(await shell.ShowPromptAsync("custom", PromptOptions.OKCancel with { Icon = PromptIcon.Warning }, ct));
		Assert.Throws<ArgumentOutOfRangeException>(() => { _ = shell.ShowPromptAsync("bad", PromptOptions.OK with { Icon = (PromptIcon)42 }, ct); });

		// The fake answers the previous text plus "!": "x!" fails the pattern, so the prompt reopens with the text and the
		// error, which travels apart from the message so that the IDE can localize each; "x!!" passes. The callback then rejects anything shorter than five characters.
		var validated = InputPromptOptions.Default with { DefaultText = "x", Validation = new InputValidation("x!!+", "Needs two marks.") };
		Assert.Equal("x!!", await shell.ShowPromptAsync("Name?", validated, ct));
		var checkedText = InputPromptOptions.Default with {
			DefaultText = "y",
			ValidationCallback = (text, token) => Task.FromResult(text.Length < 5 ? "Too short: " + text : null),
		};
		Assert.Equal("y!!!!", await shell.ShowPromptAsync("Id?", checkedText, ct));
		Assert.Null(await shell.ShowPromptAsync("dismiss", validated, ct));
		Assert.Throws<ArgumentException>(() => { _ = shell.ShowPromptAsync("bad", InputPromptOptions.Default with { Validation = new InputValidation("(", "x") }, ct); });
		Assert.Throws<ArgumentException>(() => { _ = shell.ShowPromptAsync("bad", InputPromptOptions.Default with { Validation = new InputValidation("a", "") }, ct); });

		// A prompt the IDE fails to show surfaces as PromptException.
		var failed = await Assert.ThrowsAsync<PromptException>(() => shell.ShowPromptAsync("fail", PromptOptions.OK, ct));
		Assert.NotNull(failed.InnerException);

		Assert.Equal(new[] {
			"prompt:a:OK:0:-1:-:Alert",
			"prompt:e:OK:0:-1:-:Error",
			"prompt:h:OK:0:-1:-:Help",
			"prompt:i:OK:0:-1:-:Information",
			"prompt:dismiss:OK:0:-1:-:Warning",
			"prompt:custom:OK/Cancel:0:1:-:Warning",
			"input:Name?:-:x",
			"input:Name?|Needs two marks.:-:x!",
			"input:Id?:-:y",
			"input:Id?|Too short: y!:-:y!",
			"input:Id?|Too short: y!!:-:y!!",
			"input:Id?|Too short: y!!!:-:y!!!",
			"input:dismiss:-:x",
			"prompt:fail:OK:0:-1:-",
		}, Calls());
		remote.Dispose();
		server.Dispose();
	}

	[Fact]
	public async Task ProgressReporting_StartsReportsCancelsAndEnds_OverTheWire()
	{
		var (host, server, remote, extensibility) = Connect();
		var ct = TestContext.Current.CancellationToken;
		var shell = extensibility.Shell();
		string[] Lines() { lock (host.Progress) return host.Progress.ToArray(); }

		using (ProgressReporter quiet = await shell.StartProgressReportingAsync("Indexing", ct)) {
			quiet.Report(new ProgressStatus(40, "half way"));
			quiet.Report(new ProgressStatus(null));
		}
		await Eventually(() => Lines().Length == 4);
		Assert.Equal(new[] { "start Indexing False", "report 40 half way", "report - -", "end" }, Lines());

		ProgressReporter work = await shell.StartProgressReportingAsync("Build", new ProgressReporterOptions(isWorkCancellable: true), ct);
		Assert.False(work.CancellationToken.IsCancellationRequested);
		host.CancelProgress!(); // the user cancels in the IDE
		await Eventually(() => work.CancellationToken.IsCancellationRequested);
		work.Dispose();
		work.Dispose();
		work.Report(new ProgressStatus(100)); // ignored after the end
		await Eventually(() => Lines().Length == 6);
		Assert.Equal(new[] { "start Build True", "end" }, Lines()[4..]);

		Assert.Throws<ArgumentOutOfRangeException>(() => new ProgressStatus(101));
		Assert.Throws<ArgumentException>(() => { _ = shell.StartProgressReportingAsync(" ", ct); });

		// An entry the extension never ended is ended when its process goes away.
		await shell.StartProgressReportingAsync("Orphan", ct);
		await Eventually(() => Lines().Length == 7);
		remote.Dispose();
		await Eventually(() => Lines().Length == 8);
		Assert.Equal("end", Lines()[7]);
		server.Dispose();
	}

	[Fact]
	public async Task SearchResults_AddStopAndEnd_OverTheWire()
	{
		var (host, server, remote, extensibility) = Connect();
		var ct = TestContext.Current.CancellationToken;
		var shell = extensibility.Shell();
		string[] Lines() { lock (host.Searches) return host.Searches.ToArray(); }

		SearchResultsWriter writer = await shell.ShowSearchResultsAsync("Occurrences of 'x'", ct);
		writer.Add(new[] { new SearchMatch(Full("a.cs"), 10, 1), new SearchMatch(Full("b.cs"), 0, 3) });
		writer.Add(Array.Empty<SearchMatch>()); // nothing to send
		Assert.Throws<ArgumentException>(() => writer.Add(new[] { new SearchMatch("relative.cs", 0, 1) }));
		Assert.Throws<ArgumentOutOfRangeException>(() => writer.Add(new[] { new SearchMatch(Full("a.cs"), -1, 1) }));
		Assert.False(writer.StopRequested.IsCancellationRequested);
		host.StopSearch!(); // the user presses the window's stop button
		await Eventually(() => writer.StopRequested.IsCancellationRequested);
		writer.Dispose();
		writer.Dispose();
		writer.Add(new[] { new SearchMatch(Full("c.cs"), 0, 1) }); // dropped after the end
		Assert.True(writer.StopRequested.IsCancellationRequested); // readable after the end
		await Eventually(() => Lines().Length == 4);
		Assert.Equal(new[] { "show Occurrences of 'x'", "a.cs 10 1", "b.cs 0 3", "end" }, Lines());

		// Results the extension never ended are ended when its process goes away.
		await shell.ShowSearchResultsAsync("Orphan", ct);
		remote.Dispose();
		await Eventually(() => Lines().Length == 6);
		Assert.Equal("end", Lines()[5]);
		server.Dispose();
	}

	sealed class RecordingLanguageClient : OpenDevelop.Extensibility.Languages.ILanguageServerClient
	{
		public readonly List<string> Calls = new();
		public Task<string?> HandleRequestAsync(string method, string parametersJson, CancellationToken cancellationToken)
		{
			lock (Calls) Calls.Add($"request {method} {parametersJson}");
			return Task.FromResult<string?>(method == "razor/closeHtml" ? "null" : "{\"accepted\":true}");
		}
		public void HandleNotification(string method, string parametersJson)
		{
			lock (Calls) Calls.Add($"notification {method} {parametersJson}");
		}
	}

	[Fact]
	public async Task LanguageServerClient_RequestsNotificationsAndDocuments_OverTheWire()
	{
		var (host, server, remote, extensibility) = Connect();
		var ct = TestContext.Current.CancellationToken;
		var languages = extensibility.Languages();
		var client = new RecordingLanguageClient();
		var registration = new OpenDevelop.Extensibility.Languages.LanguageServerRegistration("razor", new[] { ".razor", ".cshtml" }, Full("bin") + "/dotnet", new[] { "exec", "rzls.dll" }) {
			StartsInWorkspace = true, SupportsCompletionSnippets = true, EnvironmentVariablesToRemove = new[] { "DOTNET_ROOT" },
			Environment = new Dictionary<string, string> { ["RAZOR_HOME"] = "/opt/razor tools" },
			ClientRequests = new[] { "razor/updateHtml", "razor/closeHtml" }, ClientNotifications = new[] { "textDocument/publishDiagnostics" } };
		// Client methods need a client, and a client needs client methods; a workspace start excludes a working directory.
		Assert.Throws<ArgumentException>(() => { _ = languages.RegisterLanguageServerAsync(registration, ct); });
		Assert.Throws<ArgumentException>(() => { _ = languages.RegisterLanguageServerAsync(registration with { ClientRequests = null, ClientNotifications = null }, client, ct); });
		Assert.Throws<ArgumentException>(() => { _ = languages.RegisterLanguageServerAsync(registration with { WorkingDirectory = Full("work") }, client, ct); });
		await languages.RegisterLanguageServerAsync(registration, client, ct);

		// The IDE asks the extension's client, across the connection, and gets its JSON back.
		Assert.Equal("{\"accepted\":true}", await host.LanguageClient!.HandleRequestAsync("razor/updateHtml", "{\"version\":2}", ct));
		Assert.Equal("null", await host.LanguageClient.HandleRequestAsync("razor/closeHtml", "{}", ct));
		host.LanguageClient.HandleNotification("textDocument/publishDiagnostics", "{\"uri\":\"x\"}");
		await Eventually(() => { lock (client.Calls) return client.Calls.Count == 3; });

		// The extension asks the IDE's servers about documents, and hears their notifications.
		Assert.Equal("{\"items\":[]}", await languages.SendDocumentRequestAsync(Full("p.__razor.html"), "<p>", "textDocument/completion", "{\"position\":{}}", ct));
		Assert.Null(await languages.SendDocumentRequestAsync(Full("p.__razor.html"), "<p>", "none", "{}", ct));
		Assert.Throws<ArgumentException>(() => { _ = languages.SendDocumentRequestAsync("relative.html", "", "m", "{}", ct); });
		Assert.Throws<ArgumentException>(() => { _ = languages.SendDocumentRequestAsync(Full("p.html"), "", "m", "[1]", ct); });
		await languages.CloseServerDocumentAsync(Full("p.__razor.html"), ct);
		var heard = new List<string>();
		var subscription = await languages.SubscribeServerNotificationsAsync(".html", (method, parameters) => { lock (heard) heard.Add(method + " " + parameters); }, ct);
		Assert.Throws<ArgumentException>(() => { _ = languages.SubscribeServerNotificationsAsync("html", (_, _) => { }, ct); });
		host.LanguageNotifications!("textDocument/publishDiagnostics", "{\"uri\":\"y\"}");
		await Eventually(() => { lock (heard) return heard.Count == 1; });
		subscription.Dispose();
		await languages.SetServerDiagnosticsAsync(Full("p.razor"), "{\"diagnostics\":[]}", ct);
		await languages.SetServerDiagnosticsAsync(Full("p.razor"), null, ct);
		await languages.ShowLanguageServiceLensesAsync("Razor", ".razor", ct);
		Assert.Throws<ArgumentException>(() => { _ = languages.ShowLanguageServiceLensesAsync("A,B", ".razor", ct); });
		Assert.Throws<ArgumentException>(() => { _ = languages.ShowLanguageServiceLensesAsync("Razor", "razor", ct); });
		await Eventually(() => { lock (host.LanguageCalls) return host.LanguageCalls.Count == 9; });

		lock (client.Calls)
			Assert.Equal(new[] { "request razor/updateHtml {\"version\":2}", "request razor/closeHtml {}", "notification textDocument/publishDiagnostics {\"uri\":\"x\"}" }, client.Calls);
		Assert.Equal(new[] { "textDocument/publishDiagnostics {\"uri\":\"y\"}" }, heard);
		lock (host.LanguageCalls)
			Assert.Equal(new[] {
				"lsp razor requests razor/updateHtml,razor/closeHtml notifications textDocument/publishDiagnostics env DOTNET_ROOT set RAZOR_HOME=/opt/razor tools workspace True snippets True",
				"request " + Full("p.__razor.html") + " <p> textDocument/completion {\"position\":{}}",
				"request " + Full("p.__razor.html") + " <p> none {}",
				"close " + Full("p.__razor.html"),
				"subscribe .html",
				"unsubscribe .html",
				"diagnostics " + Full("p.razor") + " {\"diagnostics\":[]}",
				"diagnostics " + Full("p.razor") + " clear",
				"lenses Razor .razor" }, host.LanguageCalls);
		remote.Dispose();
		server.Dispose();
	}

	sealed class StatefulCommand : OpenDevelop.Extensibility.Commands.ToggleCommand
	{
		public override OpenDevelop.Extensibility.Commands.CommandConfiguration CommandConfiguration => new("Stateful");
		public override Task ExecuteCommandAsync(OpenDevelop.Extensibility.Commands.IClientContext context, CancellationToken cancellationToken) => Task.CompletedTask;
	}

	[Fact]
	public async Task CommandStates_ReachTheIde_InOrder()
	{
		var (host, server, remote, extensibility) = Connect();
		var command = new StatefulCommand();
		// Before the host attaches it, a command keeps its state to itself.
		command.SetEnabledState(false);
		Assert.False(command.IsEnabled);
		OpenDevelop.Extensibility.Hosting.ExtensibilityHosting.AttachPart(command, extensibility);
		command.SetEnabledState(true);
		command.SetVisibilityState(false);
		command.IsChecked = true;
		command.SetVisibilityState(null);
		command.SetEnabledState(null);
		Assert.True(command.IsEnabled && command.IsVisible && command.IsChecked);
		string type = typeof(StatefulCommand).FullName!;
		string[] States() { lock (host.IdeCalls) return host.IdeCalls.Where(c => c.StartsWith("state ", StringComparison.Ordinal)).ToArray(); }
		await Eventually(() => States().Length == 5);
		Assert.Equal(new[] {
			$"state {type} Enabled True", $"state {type} Visible False", $"state {type} Checked True",
			$"state {type} Visible null", $"state {type} Enabled null",
		}, States());
		remote.Dispose();
		server.Dispose();
	}

	[Fact]
	public async Task RecentSolutions_AndOpeningOne_WorkOverTheWire()
	{
		var (host, server, remote, extensibility) = Connect();
		var ct = TestContext.Current.CancellationToken;
		Assert.Equal(new[] { Full("recent.sln"), Full("older.csproj") }, await extensibility.Workspaces().GetRecentSolutionsAsync(ct));
		Assert.True(await extensibility.Workspaces().OpenSolutionAsync(Full("recent.sln"), ct));
		Assert.False(await extensibility.Workspaces().OpenSolutionAsync(Full("other.sln"), ct));
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Workspaces().OpenSolutionAsync("relative.sln", ct); });
		lock (host.Opened)
			Assert.Equal(new[] { Full("recent.sln"), Full("other.sln") }, host.Opened);
		Assert.Equal(new OpenDevelop.Extensibility.Shell.ProductInfo("TestIDE", "1.2.3", "(c) test"), await extensibility.Shell().GetProductInfoAsync(ct));
		Assert.Equal("Bonjour, world", await extensibility.Shell().LocalizeAsync("${res:Greeting}, world", ct));
		Assert.Equal("no tags", await extensibility.Shell().LocalizeAsync("no tags", ct));
		await extensibility.Shell().ExecuteCommandAsync(OpenDevelop.Extensibility.Shell.IdeCommand.NewSolution, ct);
		await extensibility.Shell().CloseToolWindowAsync("A.Page", ct);
		await extensibility.Workspaces().RemoveRecentSolutionAsync(Full("older.csproj"), ct);
		Assert.Throws<ArgumentOutOfRangeException>(() => { _ = extensibility.Shell().ExecuteCommandAsync((OpenDevelop.Extensibility.Shell.IdeCommand)42, ct); });
		await extensibility.Shell().SetClipboardTextAsync("copied", ct);
		await extensibility.Shell().AttachDebuggerAsync(4242, ct);
		Assert.Throws<ArgumentOutOfRangeException>(() => { _ = extensibility.Shell().AttachDebuggerAsync(0, ct); });
		await extensibility.Shell().StartFileAsync(Full("build.ps1"), true, ct);
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Shell().StartFileAsync("build.ps1", false, ct); });
		var python = new OpenDevelop.Extensibility.Shell.DebugAdapterLaunch("Python: app.py", Full("bin") + "/python", new[] { "-m", "debugpy.adapter" }, "{\"program\":\"app.py\"}") {
			AdapterId = "python", WorkingDirectory = Full("work"), Environment = new Dictionary<string, string> { ["PYTHONUTF8"] = "1" }, BreakpointExtensions = new[] { ".py" } };
		await extensibility.Shell().StartDebugAdapterAsync(python, ct);
		Assert.Equal(3, await extensibility.Shell().RunDebugAdapterAsync(python, ct));
		Assert.Null(await extensibility.Shell().RunDebugAdapterAsync(python with { Name = "killed" }, ct));
		using (var stop = new CancellationTokenSource()) {
			var endless = extensibility.Shell().RunDebugAdapterAsync(python with { Name = "endless" }, stop.Token);
			stop.Cancel();
			await Assert.ThrowsAnyAsync<OperationCanceledException>(() => endless);
		}
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Shell().RunDebugAdapterAsync(python with { Executable = "python" }, ct); });
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Shell().StartDebugAdapterAsync(python with { Executable = "python" }, ct); });
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Shell().StartDebugAdapterAsync(python with { Configuration = "[1]" }, ct); });
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Shell().StartDebugAdapterAsync(python with { Configuration = "{" }, ct); });
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Shell().StartDebugAdapterAsync(python with { Request = "run" }, ct); });
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Shell().StartDebugAdapterAsync(python with { BreakpointExtensions = new[] { "py" } }, ct); });
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Shell().StartDebugAdapterAsync(python with { WorkingDirectory = "relative" }, ct); });
		var elsewhere = new OpenDevelop.Extensibility.Shell.DotNetDebugLaunch("App", Full("bin") + "/container", new[] { "run", "-i", "image" }, "/dbg", "/app/App.dll") {
			ProgramArguments = new[] { "a b" }, WorkingDirectory = "/work", Environment = new Dictionary<string, string> { ["A"] = "1" }, ProjectPath = Full("App.csproj"),
			ToolEnvironment = new Dictionary<string, string> { ["DOCKER_HOST"] = "ssh://build" } };
		await extensibility.Shell().StartDotNetDebuggingAsync(elsewhere, ct);
		var sent = host.DotNetLaunch!;
		Assert.Equal((elsewhere.Name, elsewhere.Executable, "/dbg", "/app/App.dll", "dotnet", "/work"), (sent.Name, sent.Executable, sent.AdapterFolder, sent.Program, sent.DotNetHost, sent.WorkingDirectory));
		Assert.Equal(elsewhere.Arguments, sent.Arguments);
		Assert.Equal(elsewhere.ProgramArguments, sent.ProgramArguments);
		Assert.Equal("1", sent.Environment!["A"]);
		Assert.Equal(elsewhere.ProjectPath, sent.ProjectPath);
		Assert.Equal(elsewhere.ToolEnvironment, sent.ToolEnvironment);
		Assert.Contains("It did not start.", (await Assert.ThrowsAnyAsync<Exception>(() => extensibility.Shell().StartDotNetDebuggingAsync(elsewhere with { Program = "/app/missing.dll" }, ct))).Message);
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Shell().StartDotNetDebuggingAsync(elsewhere with { Executable = "container" }, ct); });
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Shell().StartDotNetDebuggingAsync(elsewhere with { Program = "" }, ct); });
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Shell().StartDotNetDebuggingAsync(elsewhere with { ProjectPath = "App.csproj" }, ct); });
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Shell().StartDotNetDebuggingAsync(elsewhere with { Environment = new Dictionary<string, string> { [""] = "1" } }, ct); });
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Shell().StartDotNetDebuggingAsync(elsewhere with { ToolEnvironment = new Dictionary<string, string> { ["A=B"] = "1" } }, ct); });
		var running = new OpenDevelop.Extensibility.Shell.DotNetDebugAttach("App", Full("bin") + "/container", new[] { "exec", "-i", "-u", "1654", "app" }, "/opt/dbg", 7) { DotNetHost = "/usr/bin/dotnet", ToolEnvironment = elsewhere.ToolEnvironment };
		await extensibility.Shell().AttachDotNetDebuggerAsync(running, ct);
		Assert.Equal((running.Name, running.Executable, "/opt/dbg", 7, "/usr/bin/dotnet"),
			(host.DotNetAttach!.Name, host.DotNetAttach.Executable, host.DotNetAttach.AdapterFolder, host.DotNetAttach.ProcessId, host.DotNetAttach.DotNetHost));
		Assert.Equal(running.Arguments, host.DotNetAttach.Arguments);
		Assert.Equal(running.ToolEnvironment, host.DotNetAttach.ToolEnvironment);
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Shell().AttachDotNetDebuggerAsync(running with { ToolEnvironment = new Dictionary<string, string> { [""] = "1" } }, ct); });
		Assert.Contains("It does not answer.", (await Assert.ThrowsAnyAsync<Exception>(() => extensibility.Shell().AttachDotNetDebuggerAsync(running with { ProcessId = 404 }, ct))).Message);
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Shell().AttachDotNetDebuggerAsync(running with { ProcessId = 0 }, ct); });
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Shell().AttachDotNetDebuggerAsync(running with { Executable = "container" }, ct); });
		Assert.Equal(new OpenDevelop.Extensibility.Shell.DotNetDebugAdapter("/ide/arm64", "v1"), await extensibility.Shell().PrepareDotNetDebugAdapterAsync("arm64", ct));
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Shell().PrepareDotNetDebugAdapterAsync("mips", ct); });
		await extensibility.Shell().OpenTerminalAsync(new OpenDevelop.Extensibility.Shell.TerminalRequest("agent", new[] { "--resume", "s1" }, Full("work"), "Agent", "agent:s1") { Environment = new Dictionary<string, string> { ["A"] = "1" } }, ct);
		Assert.Equal(Full("work") + "/picked", await extensibility.Shell().ShowOpenFolderDialogAsync(new OpenDevelop.Extensibility.Shell.FolderDialogOptions { Title = "New Project", InitialDirectory = Full("work") }, ct));
		Assert.Null(await extensibility.Shell().ShowOpenFolderDialogAsync(new OpenDevelop.Extensibility.Shell.FolderDialogOptions { Title = "cancel" }, ct));
		var shell = extensibility.Shell();
		var options = new OpenDevelop.Extensibility.Shell.FileDialogOptions {
			Title = "Export",
			InitialDirectory = Full("work"),
			InitialFileName = "report",
			Filters = new OpenDevelop.Extensibility.Shell.DialogFilters(
				new OpenDevelop.Extensibility.Shell.DialogFilter("Reports", ".md", "txt"),
				new OpenDevelop.Extensibility.Shell.DialogFilter("All files", "*.*")) { DefaultFilterIndex = 1 },
		};
		Assert.Equal("Save", await shell.ShowSaveAsFileDialogAsync(options, ct));
		Assert.Equal("Open", await shell.ShowOpenFileDialogAsync(options, ct));
		Assert.Equal(new[] { "OpenMultiple", "Export", Full("work"), "report", "Reports|*.md;*.txt|All files|*.*", "1" },
			await shell.ShowOpenMultipleFilesDialogAsync(options, ct));
		Assert.Equal(new[] { "OpenMultiple", "", "-", "-", "", "0" }, await shell.ShowOpenMultipleFilesDialogAsync(new OpenDevelop.Extensibility.Shell.FileDialogOptions(), ct));
		Assert.Null(await shell.ShowOpenFileDialogAsync(new OpenDevelop.Extensibility.Shell.FileDialogOptions { Title = "cancel" }, ct));
		Assert.Equal(Full("work") + "/picked", await shell.ShowOpenFolderDialogAsync(new OpenDevelop.Extensibility.Shell.FolderDialogOptions { Title = "Pick", InitialDirectory = Full("work") }, ct));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Shell.DialogFilter("Bad", "a|b"));
		Assert.Throws<ArgumentOutOfRangeException>(() => { _ = shell.ShowOpenFileDialogAsync(new OpenDevelop.Extensibility.Shell.FileDialogOptions {
			Filters = new OpenDevelop.Extensibility.Shell.DialogFilters(new OpenDevelop.Extensibility.Shell.DialogFilter("A", "a")) { DefaultFilterIndex = 3 } }, ct); });
		Assert.False(await extensibility.Workspaces().IsTrustedForAsync(OpenDevelop.Extensibility.Workspaces.WorkspaceCapability.RunProgram, ct));
		Assert.True(await extensibility.Workspaces().IsTrustedForAsync(OpenDevelop.Extensibility.Workspaces.WorkspaceCapability.LaunchTerminal, ct));
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Shell().OpenTerminalAsync(new OpenDevelop.Extensibility.Shell.TerminalRequest("agent", Array.Empty<string>(), "relative"), ct); });
		Assert.True(await extensibility.Shell().SendTerminalTextAsync("agent:s1", "exit\r", ct));
		Assert.False(await extensibility.Shell().SendTerminalTextAsync("gone", "\u00a0", ct));
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Shell().SendTerminalTextAsync("", "x", ct); });
		// The registration crosses the connection as data; invalid ones fail in the extension before any call.
		await extensibility.Languages().RegisterLanguageServerAsync(new OpenDevelop.Extensibility.Languages.LanguageServerRegistration(
			"blueprint", new[] { ".blp" }, Full("bin") + "/blueprint-compiler", new[] { "lsp" }), ct);
		await extensibility.Languages().RegisterLanguageServerAsync(new OpenDevelop.Extensibility.Languages.LanguageServerRegistration(
			"fsharp", new[] { ".fs" }, Full("bin") + "/dotnet", new[] { "fsautocomplete" }) {
			WorkingDirectory = Full("work"), InitializationOptions = "{\"AutomaticWorkspaceInit\":true}",
			Settings = "{\"FSharp\":{\"Linter\":false}}" }, ct);
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Languages().RegisterLanguageServerAsync(new OpenDevelop.Extensibility.Languages.LanguageServerRegistration(
			"fsharp", new[] { ".fs" }, Full("bin") + "/dotnet", Array.Empty<string>()) { WorkingDirectory = "relative" }, ct); });
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Languages().RegisterLanguageServerAsync(new OpenDevelop.Extensibility.Languages.LanguageServerRegistration(
			"fsharp", new[] { ".fs" }, Full("bin") + "/dotnet", Array.Empty<string>()) { InitializationOptions = "[1]" }, ct); });
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Languages().RegisterLanguageServerAsync(new OpenDevelop.Extensibility.Languages.LanguageServerRegistration(
			"fsharp", new[] { ".fs" }, Full("bin") + "/dotnet", Array.Empty<string>()) { InitializationOptions = "{" }, ct); });
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Languages().RegisterLanguageServerAsync(new OpenDevelop.Extensibility.Languages.LanguageServerRegistration(
			"fsharp", new[] { ".fs" }, Full("bin") + "/dotnet", Array.Empty<string>()) { Settings = "true" }, ct); });
		await extensibility.Languages().SetLanguageServerSettingsAsync("fsharp", "{\"FSharp\":{\"Linter\":true}}", ct);
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Languages().SetLanguageServerSettingsAsync("fsharp", "[]", ct); });
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Languages().SetLanguageServerSettingsAsync(" ", "{}", ct); });
		await extensibility.Languages().RegisterLanguageServerAsync(new OpenDevelop.Extensibility.Languages.LanguageServerRegistration(
			"xaml", new[] { ".xaml" }, Full("bin") + "/dotnet", new[] { "exec", "ls.dll" }) { XamlRuntime = "LibreWpf" }, ct);
		var docker = new OpenDevelop.Extensibility.Languages.LanguageServerRegistration(
			"dockerfile", new[] { ".dockerfile" }, Full("bin") + "/docker-langserver", new[] { "--stdio" }) { FileNamePatterns = new[] { "Dockerfile", "Dockerfile.*" } };
		await extensibility.Languages().RegisterLanguageServerAsync(docker, ct);
		// A name that is none, a missing value, and the servers the IDE does not start with this environment.
		foreach (string name in new[] { " ", "A=B", "A\0B" })
			Assert.Throws<ArgumentException>(() => { _ = extensibility.Languages().RegisterLanguageServerAsync(docker with { Environment = new Dictionary<string, string> { [name] = "x" } }, ct); });
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Languages().RegisterLanguageServerAsync(docker with { Environment = new Dictionary<string, string> { ["A"] = null! } }, ct); });
		var variables = new Dictionary<string, string> { ["A"] = "x" };
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Languages().RegisterLanguageServerAsync(docker with { Executable = "", PipeName = "pipe", Environment = variables }, ct); });
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Languages().RegisterLanguageServerAsync(new OpenDevelop.Extensibility.Languages.LanguageServerRegistration(
			"xaml", new[] { ".xaml" }, Full("bin") + "/dotnet", Array.Empty<string>()) { XamlRuntime = "LibreWpf", Environment = variables }, ct); });
		await extensibility.Languages().RegisterLanguageServerAsync(new OpenDevelop.Extensibility.Languages.LanguageServerRegistration(
			"python", new[] { ".py" }, Full("bin") + "/ruff", new[] { "server" }) {
			CompanionFeatures = OpenDevelop.Extensibility.Languages.LanguageServerCompanionFeatures.Diagnostics | OpenDevelop.Extensibility.Languages.LanguageServerCompanionFeatures.Formatting }, ct);
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Languages().RegisterLanguageServerAsync(new OpenDevelop.Extensibility.Languages.LanguageServerRegistration(
			"xaml", new[] { ".xaml" }, Full("bin") + "/dotnet", Array.Empty<string>()) { XamlRuntime = "LibreWpf", CompanionFeatures = OpenDevelop.Extensibility.Languages.LanguageServerCompanionFeatures.All }, ct); });
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Languages().RegisterLanguageServerAsync(new OpenDevelop.Extensibility.Languages.LanguageServerRegistration(
			"python", new[] { ".py" }, Full("bin") + "/ruff", Array.Empty<string>()) { CompanionFeatures = (OpenDevelop.Extensibility.Languages.LanguageServerCompanionFeatures)8 }, ct); });
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Languages().RegisterLanguageServerAsync(docker with { FileNamePatterns = new[] { " " } }, ct); });
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Languages().RegisterLanguageServerAsync(new OpenDevelop.Extensibility.Languages.LanguageServerRegistration(
			"xaml", new[] { ".xaml", ".axaml" }, Full("bin") + "/dotnet", Array.Empty<string>()) { XamlRuntime = "LibreWpf" }, ct); });
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Languages().RegisterLanguageServerAsync(new OpenDevelop.Extensibility.Languages.LanguageServerRegistration(
			"xaml", new[] { ".xaml" }, Full("bin") + "/dotnet", Array.Empty<string>()) { XamlRuntime = " " }, ct); });
		Assert.Equal(new OpenDevelop.Extensibility.Workspaces.DotNetSdkSnapshot("/sdk", "/sdk/dotnet", "11.0.100"), await extensibility.Workspaces().GetDotNetSdkAsync(ct));
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Languages().RegisterLanguageServerAsync(new OpenDevelop.Extensibility.Languages.LanguageServerRegistration(
			"blueprint", new[] { "blp" }, Full("bin") + "/blueprint-compiler", Array.Empty<string>()), ct); });
		Assert.Throws<ArgumentException>(() => { _ = extensibility.Languages().RegisterLanguageServerAsync(new OpenDevelop.Extensibility.Languages.LanguageServerRegistration(
			"blueprint", new[] { ".blp" }, "blueprint-compiler", Array.Empty<string>()), ct); });
		lock (host.IdeCalls)
			Assert.Equal(new[] { "command NewSolution", "close A.Page", "forget " + Full("older.csproj"), "clip copied", "attach 4242",
				$"file {Full("build.ps1")} True", "dap Python: app.py " + Full("bin") + "/python -m debugpy.adapter launch python {\"program\":\"app.py\"} " + Full("work") + " PYTHONUTF8=1 .py",
				"terminal agent --resume,s1 " + Full("work") + " Agent agent:s1 A=1",
				"terminal-text agent:s1 exit\\r",
				"terminal-text gone \u00a0",
				"lsp blueprint .blp " + Full("bin") + "/blueprint-compiler lsp",
				"lsp fsharp .fs " + Full("bin") + "/dotnet fsautocomplete in " + Full("work") + " {\"AutomaticWorkspaceInit\":true} settings {\"FSharp\":{\"Linter\":false}}",
				"lsp-settings fsharp {\"FSharp\":{\"Linter\":true}}",
				"lsp xaml .xaml " + Full("bin") + "/dotnet exec ls.dll for LibreWpf",
				"lsp dockerfile .dockerfile " + Full("bin") + "/docker-langserver --stdio named Dockerfile,Dockerfile.*",
				"lsp python .py " + Full("bin") + "/ruff server beside Diagnostics, Formatting" }, host.IdeCalls);
		remote.Dispose();
		server.Dispose();
	}

	[Fact]
	public async Task DiagnosticsReporter_AddsReplacesAndClears_OverTheWire()
	{
		var (host, server, remote, extensibility) = Connect();
		var ct = TestContext.Current.CancellationToken;
		string a = Full("a.md"), b = Full("b.md");
		var reporter = extensibility.Languages().GetDiagnosticsReporter("lint");
		var document = new OpenDevelop.Extensibility.Editor.TextDocumentSnapshot(a, "one\r\ntwo TODO\rthree\nTODO");
		await reporter.ReportDiagnosticsAsync(new[] {
			OpenDevelop.Extensibility.Languages.DocumentDiagnostic.Create(document, new OpenDevelop.Extensibility.Editor.TextRange(9, 4), "first") with {
				ErrorCode = "L1", ProviderName = "tool", Severity = OpenDevelop.Extensibility.Languages.DiagnosticSeverity.Error },
			OpenDevelop.Extensibility.Languages.DocumentDiagnostic.Create(document, new OpenDevelop.Extensibility.Editor.TextRange(20, 4), "second"),
			new OpenDevelop.Extensibility.Languages.DocumentDiagnostic(b, 0, 0, "other file"),
		}, ct);
		// A second report adds to what the file shows; clearing a file or the reporter sends an empty set.
		await reporter.ReportDiagnosticAsync(new OpenDevelop.Extensibility.Languages.DocumentDiagnostic(a, 5, 1, "third") { HelpLink = "https://example.com/rules/third" }, ct);
		await reporter.ClearDiagnosticsAsync(document, ct);
		await reporter.ClearDiagnosticsAsync(ct);
		await reporter.ClearDiagnosticsAsync(ct);
		Assert.Throws<ArgumentException>(() => extensibility.Languages().GetDiagnosticsReporter(" "));
		await Assert.ThrowsAsync<ArgumentException>(() => reporter.ReportDiagnosticsAsync(new[] { new OpenDevelop.Extensibility.Languages.DocumentDiagnostic("relative.md", 0, 0, "x") }, ct));
		await Assert.ThrowsAsync<ArgumentException>(() => reporter.ReportDiagnosticsAsync(new[] { new OpenDevelop.Extensibility.Languages.DocumentDiagnostic(a, -1, 0, "x") }, ct));
		await Assert.ThrowsAsync<ArgumentException>(() => reporter.ReportDiagnosticAsync(new OpenDevelop.Extensibility.Languages.DocumentDiagnostic(a, 0, 0, "x") { HelpLink = "file:///etc/passwd" }, ct));
		await Assert.ThrowsAsync<ArgumentException>(() => reporter.ReportDiagnosticAsync(new OpenDevelop.Extensibility.Languages.DocumentDiagnostic(a, 0, 0, "x") { HelpLink = "rules/x" }, ct));
		await Assert.ThrowsAsync<ArgumentNullException>(() => reporter.ReportDiagnosticAsync(null!, ct));
		reporter.Dispose();
		await Assert.ThrowsAsync<ObjectDisposedException>(() => reporter.ClearDiagnosticsAsync(ct));
		lock (host.IdeCalls)
			Assert.Equal(new[] {
				$"diagnostics lint {a}: 1:4 Error L1 tool first; 3:0 Warning   second",
				$"diagnostics lint {b}: 0:0 Warning   other file",
				$"diagnostics lint {a}: 1:4 Error L1 tool first; 3:0 Warning   second; 5:1 Warning   third <https://example.com/rules/third>",
				$"diagnostics lint {a}: ",
				$"diagnostics lint {b}: ",
			}, host.IdeCalls);
		remote.Dispose();
		server.Dispose();
	}

	sealed class Context(string? selected, string? active) : OpenDevelop.Extensibility.Commands.IClientContext
	{
		public Task<string?> GetActiveDocumentPathAsync(CancellationToken cancellationToken) => Task.FromResult(active);
		public Task<string?> GetSelectedPathAsync(CancellationToken cancellationToken) => Task.FromResult(selected);
	}
}
