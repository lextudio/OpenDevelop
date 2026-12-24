using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Hosting;
using StreamJsonRpc;

namespace OpenDevelop.Extensibility.Remoting
{
	/// <summary>What the IDE calls in an extension process.</summary>
	public interface IExtensionProcessRpc
	{
		/// <summary>
		/// Runs the command whose full type name is <paramref name="commandType"/>, with the client context the IDE
		/// captured when it was invoked. The command's exception, if any, is the call's error.
		/// </summary>
		Task ExecuteCommandAsync(string commandType, string? activeDocumentPath, string? selectedPath, CancellationToken cancellationToken);

		/// <summary>
		/// Runs the command <paramref name="id"/> of the dynamic command anchor whose full type name is
		/// <paramref name="anchorType"/>, as <see cref="ExecuteCommandAsync"/> runs a declared command.
		/// </summary>
		Task ExecuteDynamicCommandAsync(string anchorType, string id, string? activeDocumentPath, string? selectedPath, CancellationToken cancellationToken);

		/// <summary>
		/// Creates the tool window <paramref name="toolWindowType"/> and returns its content; its data context's
		/// changes come back as the <see cref="ExtensibilityRpcNames.DataContextChanged"/> notification for the id.
		/// </summary>
		Task<RemoteToolWindowContent> CreateToolWindowAsync(string toolWindowType, CancellationToken cancellationToken);

		/// <summary>
		/// Creates the content of one window of the debugger visualizer <paramref name="providerType"/> for a value; like a
		/// tool window's, its data context's changes come back for the id, and <see cref="CloseToolWindow"/> disposes it.
		/// </summary>
		/// <param name="moduleName">The value's type's module file name (VisualizerTarget.TargetTypeModuleName); null when unknown.</param>
		/// <param name="moduleVersion">Its assembly version as text (VisualizerTarget.TargetTypeModuleVersion); null when unknown.</param>
		Task<RemoteToolWindowContent> CreateDebuggerVisualizerAsync(string providerType, string name, string typeName, string value, int objectSourceId, string? moduleName, string? moduleVersion, CancellationToken cancellationToken);
		/// <summary>
		/// Creates the preview of the setting category <paramref name="categoryId"/> (a full id) that the static setting
		/// <paramref name="declaringType"/>.<paramref name="property"/> belongs to; <see cref="CloseToolWindow"/> disposes it.
		/// </summary>
		Task<RemoteToolWindowContent> CreateSettingPreviewAsync(string declaringType, string property, string categoryId, CancellationToken cancellationToken);

		/// <summary>Creates the content of the text view margin <paramref name="providerType"/> for the editor of <paramref name="filePath"/>; as a tool window's.</summary>
		Task<RemoteToolWindowContent> CreateTextViewMarginAsync(string providerType, string filePath, CancellationToken cancellationToken);

		/// <summary>The marker tags the tagger <paramref name="providerType"/> gives the document at <paramref name="filePath"/> with <paramref name="text"/>.</summary>
		Task<RemoteTextMarkerTag[]> GetTextViewTagsAsync(string providerType, string filePath, string text, CancellationToken cancellationToken);

		/// <summary>The completions the source <paramref name="sourceType"/> offers at <paramref name="position"/>; null for none.</summary>
		Task<CompletionListResult?> GetCompletionsAsync(string sourceType, string filePath, string text, int position, char? typedCharacter, CancellationToken cancellationToken);

		/// <summary>The text to insert for an item of the source's latest list, which the user chose; null for nothing.</summary>
		Task<string?> GetCompletionInsertTextAsync(string sourceType, int listId, int index, CancellationToken cancellationToken);

		/// <summary>The tooltip the source <paramref name="sourceType"/> gives the text at <paramref name="position"/>; null for none.</summary>
		Task<string?> GetQuickInfoAsync(string sourceType, string filePath, string text, int position, CancellationToken cancellationToken);

		/// <summary>The text the inline completion source <paramref name="sourceType"/> suggests at <paramref name="position"/>; null for none.</summary>
		Task<string?> GetInlineCompletionAsync(string sourceType, string filePath, string text, int position, CancellationToken cancellationToken);

		/// <summary>
		/// Creates a tagger of the provider <paramref name="providerType"/> for the editor showing <paramref name="view"/>; the
		/// call ends when it was created. Its updates come back as <see cref="ExtensibilityRpcNames.TextViewTagsUpdated"/> for the id.
		/// </summary>
		Task OpenTextViewTaggerAsync(int id, string providerType, Editor.TextViewSnapshot view);

		/// <summary>The tagged text became <paramref name="version"/> through <paramref name="edits"/>, each an edit of the text the one before it left.</summary>
		void ChangeTaggedText(int id, int version, RemoteTextEdit[] edits, Editor.TextRange selection, int caretOffset);

		/// <summary>The editor closed: its tagger is disposed.</summary>
		void CloseTextViewTagger(int id);

		/// <summary>
		/// Creates an instance of the service <paramref name="implementationType"/> and serves it, as the interface
		/// <paramref name="contract"/>, to the client that connects to the pipe whose name is returned.
		/// </summary>
		Task<string> ServeBrokeredServiceAsync(string implementationType, string contract, CancellationToken cancellationToken);

		/// <summary>
		/// The CodeLenses the provider <paramref name="providerType"/> gives the code elements of the document at
		/// <paramref name="filePath"/>; the document's previous lenses of that provider are disposed, except, with
		/// <paramref name="keepOthers"/>, those of the elements not asked for.
		/// </summary>
		Task<CodeLensResult[]> ProvideCodeLensesAsync(string providerType, string filePath, string text, CodeLensElement[] elements, bool keepOthers, CancellationToken cancellationToken);

		/// <summary>The user clicked the lens <paramref name="lensId"/>, or the item <paramref name="menuItem"/> of its menu (-1 for none); false when it is gone or not invokable.</summary>
		Task<bool> ExecuteCodeLensAsync(string providerType, int lensId, int menuItem, CancellationToken cancellationToken);

		/// <summary>The document closed: the provider's lenses of it are disposed.</summary>
		Task ReleaseCodeLensesAsync(string providerType, string filePath, CancellationToken cancellationToken);

		/// <summary>The values the external settings provider <paramref name="providerType"/> reports for its options page.</summary>
		Task<Hosting.ExternalSettingValue[]> ReadExternalSettingsAsync(string providerType, CancellationToken cancellationToken);

		/// <summary>Stores changed values (setting id to invariant text) through the provider; those it refused.</summary>
		Task<Hosting.ExternalSettingWriteResult[]> WriteExternalSettingsAsync(string providerType, Dictionary<string, string> values, CancellationToken cancellationToken);

		/// <summary>Opens an external settings provider's backing store, with the client context the IDE captured.</summary>
		Task OpenExternalBackingStoreAsync(string providerType, string? activeDocumentPath, string? selectedPath, CancellationToken cancellationToken);

		/// <summary>Runs an item action of an external list setting on one item (a one-item list as invariant text).</summary>
		Task RunExternalItemActionAsync(string providerType, string settingId, int actionIndex, string itemListText, string? activeDocumentPath, string? selectedPath, CancellationToken cancellationToken);

		/// <summary>Whether an item action of an external list setting is available for one item (a one-item list as invariant text).</summary>
		Task<bool> IsExternalItemActionEnabledAsync(string providerType, string settingId, int actionIndex, string itemListText, CancellationToken cancellationToken);

		/// <summary>
		/// Runs action <paramref name="index"/> of the setting in the static property <paramref name="property"/> of
		/// <paramref name="declaringType"/> (its full name), with the client context the IDE captured.
		/// </summary>
		Task InvokeSettingActionAsync(string declaringType, string property, string? categoryId, int index, string? activeDocumentPath, string? selectedPath, CancellationToken cancellationToken);

		/// <summary>
		/// Creates the contributed text view listener <paramref name="listenerType"/> once and starts telling it about text
		/// views; activating it again does nothing.
		/// </summary>
		Task ActivateTextViewListenerAsync(string listenerType, CancellationToken cancellationToken);

		/// <summary>Runs the custom tool <paramref name="customToolType"/> (its full type name) on one input file.</summary>
		Task<Workspaces.CustomToolOutput> RunCustomToolAsync(string customToolType, Workspaces.CustomToolInput input, CancellationToken cancellationToken);

		/// <summary>Offers a project start to the launcher <paramref name="launcherType"/> (its full type name); whether it took it over.</summary>
		Task<bool> LaunchProjectWithAsync(string launcherType, Workspaces.ProjectLaunchContext context, CancellationToken cancellationToken);

		/// <summary>Asks the test provider <paramref name="providerType"/> (its full type name) for a project's tests.</summary>
		Task<IReadOnlyList<Testing.TestItem>> DiscoverTestsWithAsync(string providerType, string projectPath, CancellationToken cancellationToken);

		/// <summary>Has the test provider <paramref name="providerType"/> run tests, reporting them to the host as events of <paramref name="runId"/>.</summary>
		Task RunTestsWithAsync(string providerType, string runId, string projectPath, IReadOnlyList<string> testIds, bool debug, CancellationToken cancellationToken);

		/// <summary>Has the debug configuration provider <paramref name="providerType"/> (its full type name) debug a launch.json configuration.</summary>
		Task LaunchDebugConfigurationWithAsync(string providerType, Shell.DebugConfigurationContext context, CancellationToken cancellationToken);

		/// <summary>Has the file runner <paramref name="runnerType"/> (its full type name) run or debug a file.</summary>
		Task StartFileWithAsync(string runnerType, Shell.FileRunContext context, CancellationToken cancellationToken);

		/// <summary>A two-way binding in the IDE wrote a value property of an object of the data context.</summary>
		Task SetDataContextValueAsync(int id, int objectId, string name, object? value, CancellationToken cancellationToken);

		/// <summary>A two-way binding in the IDE set an object property to another object of the data context (by id) or null.</summary>
		Task SetDataContextReferenceAsync(int id, int objectId, string name, int? targetObjectId, CancellationToken cancellationToken);

		/// <summary>The IDE invoked a command of an object of the data context; the call ends when the command does.</summary>
		Task InvokeDataContextCommandAsync(int id, int objectId, string name, RemoteValue? parameter, CancellationToken cancellationToken);

		/// <summary>The IDE closed the tool window: its part and content are disposed.</summary>
		void CloseToolWindow(int id);

		/// <summary>The tool window's content became visible or not: its OnShowAsync or OnHideAsync runs.</summary>
		void SetToolWindowVisible(int id, bool visible);

		/// <summary>
		/// The value of the debugger visualizer whose content is <paramref name="id"/> changed state (a
		/// <see cref="DebuggerVisualizers.VisualizerTargetStateNotification"/>): its target raises StateChanged.
		/// </summary>
		void NotifyVisualizerTargetState(int id, int state);
	}

	/// <summary>
	/// Runs in the add-in host process: serves one extension assembly to the IDE over one connection, which also
	/// carries the extension's calls back to the IDE (<see cref="RemoteExtensibilityHost"/>). Like the in-process
	/// factory, it builds one service provider from the assembly's single <see cref="Extension"/>, creates each command
	/// through it once, and initializes it before its first run.
	/// </summary>
	public sealed class ExtensionProcess : IExtensionProcessRpc
	{
		readonly Assembly assembly;
		readonly OpenDevelopExtensibility extensibility;
		readonly IExtensibilityHost host;
		readonly Lazy<IServiceProvider> provider;
		// The assembly's extension, once its provider has been built.
		Extension? extension;
		readonly ConcurrentDictionary<string, Lazy<Task<Command>>> commands = new(StringComparer.Ordinal);
		readonly ConcurrentDictionary<string, Lazy<Task<Workspaces.CustomTool>>> customTools = new(StringComparer.Ordinal);
		readonly ConcurrentDictionary<string, Lazy<Task<IDisposable>>> textViewListeners = new(StringComparer.Ordinal);

		// One instance per part type, as in VisualStudio.Extensibility: a margin provider that is also a text view listener
		// creates its margins and hears about their views on the same object. Created and initialized once.
		readonly ConcurrentDictionary<Type, Lazy<Task<ExtensionPart>>> sharedParts = new();

		async Task<ExtensionPart> GetSharedPartAsync(Type type)
		{
			Lazy<Task<ExtensionPart>> entry = sharedParts.GetOrAdd(type, t => new Lazy<Task<ExtensionPart>>(async () => {
				var part = (ExtensionPart)ActivatorUtilities.CreateInstance(provider.Value, t);
				ExtensibilityHosting.AttachPart(part, extensibility);
				await part.InitializeAsync(CancellationToken.None).ConfigureAwait(false);
				return part;
			}));
			try {
				return await entry.Value.ConfigureAwait(false);
			} catch {
				// A failed creation or initialization is retried on the next use.
				sharedParts.TryRemove(new(type, entry));
				throw;
			}
		}
		readonly ConcurrentDictionary<string, Lazy<Task<Editor.TextViewTaggerProvider>>> taggers = new(StringComparer.Ordinal);
		// Tool windows, and dialogs (without a window or content of their own: the extension owns a dialog's content).
		readonly ConcurrentDictionary<int, (ToolWindows.ToolWindow? Window, ToolWindows.RemoteUserControl? Content, DataContextMirror Mirror)> toolWindows = new();
		// Debugger visualizers' targets by content id, with the tail of their StateChanged deliveries (kept in order).
		readonly ConcurrentDictionary<int, (DebuggerVisualizers.VisualizerTarget Target, Task Tail)> visualizerTargets = new();
		JsonRpc? rpc;
		int nextToolWindowId;

		ExtensionProcess(Assembly assembly, IExtensibilityHost host)
		{
			this.assembly = assembly;
			this.host = host;
			extensibility = ExtensibilityHosting.CreateExtensibility(host);
			provider = new Lazy<IServiceProvider>(BuildProvider);
		}

		/// <summary>Serves <paramref name="assembly"/> over <paramref name="stream"/> until the IDE disconnects.</summary>
		public static Task RunAsync(Stream stream, Assembly assembly)
		{
			ArgumentNullException.ThrowIfNull(stream);
			ArgumentNullException.ThrowIfNull(assembly);
			ExtensionLog.Listener ??= new System.Diagnostics.TextWriterTraceListener(Console.Error);
			var rpc = new JsonRpc(stream);
			var host = new RemoteExtensibilityHost(rpc);
			var process = new ExtensionProcess(assembly, host) { rpc = rpc };
			host.RegisterDialog = process.RegisterDialog;
			host.CloseDialog = process.CloseToolWindow;
			rpc.AddLocalRpcTarget<IExtensionProcessRpc>(process, null);
			rpc.Disconnected += (sender, e) => process.DisposeParts();
			rpc.StartListening();
			return rpc.Completion;
		}

		/// <summary>The IDE disconnected: every part created so far is disposed (ExtensionPart.Dispose), tool windows first.</summary>
		internal void DisposeParts()
		{
			Extension? running = Volatile.Read(ref extension);
			if (running != null)
				Guard(() => ExtensibilityHosting.SignalShutdown(running));
			foreach (int id in toolWindows.Keys.ToArray())
				Guard(() => CloseToolWindow(id));
			foreach (var session in taggerSessions.Values)
				Guard(session.Dispose);
			foreach (var lenses in codeLensHosts.Values)
				DisposeCreated(lenses);
			foreach (var listener in textViewListeners.Values)
				DisposeCreated(listener);
			foreach (var part in commands.Values)
				DisposeCreated(part);
			foreach (var part in customTools.Values)
				DisposeCreated(part);
			foreach (var part in taggers.Values)
				DisposeCreated(part);
			foreach (var part in sharedParts.Values)
				DisposeCreated(part);
			// The extension last, as VS does, and then the services it registered.
			if (running != null)
				Guard(running.Dispose);
			if (provider.IsValueCreated && provider.Value is IDisposable services)
				Guard(services.Dispose);
		}

		static void DisposeCreated<T>(Lazy<Task<T>> entry) where T : IDisposable
		{
			if (entry.IsValueCreated && entry.Value.Status == TaskStatus.RanToCompletion)
				Guard(entry.Value.Result.Dispose);
		}

		// An extension's Dispose failing must not stop the others from being disposed.
		static void Guard(Action action)
		{
			try {
				action();
			} catch {
			}
		}

		public async Task ExecuteCommandAsync(string commandType, string? activeDocumentPath, string? selectedPath, CancellationToken cancellationToken)
		{
			Lazy<Task<Command>> entry = commands.GetOrAdd(commandType, type => new Lazy<Task<Command>>(() => CreateAsync(type)));
			Command command;
			try {
				command = await entry.Value.ConfigureAwait(false);
			} catch {
				// A failed creation or initialization is retried on the next invocation, as a menu click would.
				commands.TryRemove(new(commandType, entry));
				throw;
			}
			await command.ExecuteCommandAsync(new ClientContext(activeDocumentPath, selectedPath, extensibility), cancellationToken).ConfigureAwait(false);
		}

		public Task ExecuteDynamicCommandAsync(string anchorType, string id, string? activeDocumentPath, string? selectedPath, CancellationToken cancellationToken)
		{
			DynamicCommand command = ExtensibilityHosting.FindDynamicCommand(provider.Value, assembly, anchorType, id);
			return command.ExecuteCommandAsync(new ClientContext(activeDocumentPath, selectedPath, extensibility), cancellationToken);
		}

		public async Task<Workspaces.CustomToolOutput> RunCustomToolAsync(string customToolType, Workspaces.CustomToolInput input, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(input);
			Lazy<Task<Workspaces.CustomTool>> entry = customTools.GetOrAdd(customToolType, type => new Lazy<Task<Workspaces.CustomTool>>(() => CreateCustomToolAsync(type)));
			Workspaces.CustomTool tool;
			try {
				tool = await entry.Value.ConfigureAwait(false);
			} catch {
				customTools.TryRemove(new(customToolType, entry));
				throw;
			}
			Workspaces.CustomToolOutput output = await tool.GenerateAsync(input, cancellationToken).ConfigureAwait(false)
				?? throw new InvalidOperationException(customToolType + " returned no output.");
			output.Validate();
			return output;
		}

		public async Task<RemoteTextMarkerTag[]> GetTextViewTagsAsync(string providerType, string filePath, string text, CancellationToken cancellationToken)
		{
			Editor.TextViewTaggerProvider tagger = await GetTaggerProviderAsync(providerType).ConfigureAwait(false);
			var tags = await tagger.GetTagsAsync(new Editor.TextViewTaggerTarget(filePath, text), cancellationToken).ConfigureAwait(false);
			return (tags ?? Array.Empty<Editor.TextMarkerTag>()).Select(RemoteTextMarkerTag.From).ToArray();
		}

		// One host per source: it keeps the list an item is chosen from.
		readonly ConcurrentDictionary<Editor.CompletionSource, CompletionSourceHost> completionSources = new();

		async Task<T> GetSourceAsync<T>(string sourceType) where T : ExtensionPart
		{
			Type type = assembly.GetType(sourceType, throwOnError: true)!;
			if (!typeof(T).IsAssignableFrom(type))
				throw new ArgumentException(sourceType + " is not a " + typeof(T).Name + ".", nameof(sourceType));
			return (T)await GetSharedPartAsync(type).ConfigureAwait(false);
		}

		public async Task<CompletionListResult?> GetCompletionsAsync(string sourceType, string filePath, string text, int position, char? typedCharacter, CancellationToken cancellationToken)
		{
			var source = await GetSourceAsync<Editor.CompletionSource>(sourceType).ConfigureAwait(false);
			return await completionSources.GetOrAdd(source, s => new CompletionSourceHost(s))
				.GetCompletionsAsync(new Editor.CompletionRequest(new Editor.TextDocumentSnapshot(filePath, text), position, typedCharacter), cancellationToken).ConfigureAwait(false);
		}

		public async Task<string?> GetCompletionInsertTextAsync(string sourceType, int listId, int index, CancellationToken cancellationToken)
		{
			var source = await GetSourceAsync<Editor.CompletionSource>(sourceType).ConfigureAwait(false);
			return completionSources.TryGetValue(source, out CompletionSourceHost? host)
				? await host.GetInsertTextAsync(listId, index, cancellationToken).ConfigureAwait(false) : null;
		}

		public async Task<string?> GetQuickInfoAsync(string sourceType, string filePath, string text, int position, CancellationToken cancellationToken)
		{
			var source = await GetSourceAsync<Editor.QuickInfoSource>(sourceType).ConfigureAwait(false);
			return await source.GetQuickInfoAsync(new Editor.TextDocumentSnapshot(filePath, text), position, cancellationToken).ConfigureAwait(false);
		}

		public async Task<string?> GetInlineCompletionAsync(string sourceType, string filePath, string text, int position, CancellationToken cancellationToken)
		{
			var source = await GetSourceAsync<Editor.InlineCompletionSource>(sourceType).ConfigureAwait(false);
			return await source.GetInlineCompletionAsync(new Editor.TextDocumentSnapshot(filePath, text), position, cancellationToken).ConfigureAwait(false);
		}

		// One provider per type, created and initialized on first use; a failed creation is retried next time.
		async Task<Editor.TextViewTaggerProvider> GetTaggerProviderAsync(string providerType)
		{
			Lazy<Task<Editor.TextViewTaggerProvider>> entry = taggers.GetOrAdd(providerType, type => new Lazy<Task<Editor.TextViewTaggerProvider>>(() => CreateTaggerAsync(type)));
			try {
				return await entry.Value.ConfigureAwait(false);
			} catch {
				taggers.TryRemove(new(providerType, entry));
				throw;
			}
		}

		readonly ConcurrentDictionary<int, TextViewTaggerSession> taggerSessions = new();

		// Registered before the first await, so the edits that follow find the session.
		public async Task OpenTextViewTaggerAsync(int id, string providerType, Editor.TextViewSnapshot view)
		{
			TextViewTaggerSession session = taggerSessions[id] = new TextViewTaggerSession(() => GetTaggerProviderAsync(providerType), view,
				update => Notify(ExtensibilityRpcNames.TextViewTagsUpdated, id, update.Version, update.Ranges, update.Tags.Select(RemoteTextMarkerTag.From).ToArray()),
				host.ReportError);
			try {
				await session.Opened.ConfigureAwait(false);
			} catch {
				taggerSessions.TryRemove(id, out _);
				throw;
			}
		}

		public void ChangeTaggedText(int id, int version, RemoteTextEdit[] edits, Editor.TextRange selection, int caretOffset)
		{
			if (taggerSessions.TryGetValue(id, out TextViewTaggerSession? session))
				session.Change(version, Array.ConvertAll(edits, e => new Editor.TextEdit(new Editor.TextRange(e.Start, e.Length), e.Text)), selection, caretOffset);
		}

		public void CloseTextViewTagger(int id)
		{
			if (taggerSessions.TryRemove(id, out TextViewTaggerSession? session))
				session.Dispose();
		}

		public Task<string> ServeBrokeredServiceAsync(string implementationType, string contract, CancellationToken cancellationToken)
		{
			Type type = assembly.GetType(implementationType, throwOnError: false)
				?? throw new ArgumentException($"{assembly.GetName().Name} has no type {implementationType}.");
			Type contractType = type.GetInterfaces().FirstOrDefault(i => i.FullName == contract)
				?? throw new ArgumentException($"{implementationType} does not implement {contract}.");
			return Task.FromResult(BrokeredServicePipe.Serve(contractType, ActivatorUtilities.CreateInstance(provider.Value, type)));
		}

		readonly ConcurrentDictionary<string, Lazy<Task<CodeLensHost>>> codeLensHosts = new(StringComparer.Ordinal);

		async Task<CodeLensHost> GetCodeLensHostAsync(string providerType)
		{
			Lazy<Task<CodeLensHost>> entry = codeLensHosts.GetOrAdd(providerType, typeName => new Lazy<Task<CodeLensHost>>(async () => {
				Type type = assembly.GetType(typeName, throwOnError: false)
					?? throw new ArgumentException($"{assembly.GetName().Name} has no type {typeName}.");
				if (!typeof(Editor.ICodeLensProvider).IsAssignableFrom(type) || !typeof(ExtensionPart).IsAssignableFrom(type) || type.IsAbstract)
					throw new ArgumentException(typeName + " is not an extension CodeLens provider.");
				// The same instance as the type's other roles (a text view listener, say), as in VisualStudio.Extensibility.
				var part = (Editor.ICodeLensProvider)await GetSharedPartAsync(type).ConfigureAwait(false);
				return new CodeLensHost(part, () => host.InvalidateCodeLens(typeName));
			}));
			try {
				return await entry.Value.ConfigureAwait(false);
			} catch {
				codeLensHosts.TryRemove(new(providerType, entry));
				throw;
			}
		}

		public async Task<CodeLensResult[]> ProvideCodeLensesAsync(string providerType, string filePath, string text, CodeLensElement[] elements, bool keepOthers, CancellationToken cancellationToken)
		{
			CodeLensHost lenses = await GetCodeLensHostAsync(providerType).ConfigureAwait(false);
			return await lenses.ProvideAsync(filePath, text, elements ?? Array.Empty<CodeLensElement>(), cancellationToken, keepOthers).ConfigureAwait(false);
		}

		public async Task<bool> ExecuteCodeLensAsync(string providerType, int lensId, int menuItem, CancellationToken cancellationToken)
		{
			CodeLensHost lenses = await GetCodeLensHostAsync(providerType).ConfigureAwait(false);
			return await lenses.ExecuteAsync(lensId, cancellationToken, menuItem).ConfigureAwait(false);
		}

		readonly ConcurrentDictionary<string, Lazy<Task<Hosting.ExternalSettingsHost>>> externalSettingsHosts = new(StringComparer.Ordinal);

		async Task<Hosting.ExternalSettingsHost> GetExternalSettingsHostAsync(string providerType)
		{
			Lazy<Task<Hosting.ExternalSettingsHost>> entry = externalSettingsHosts.GetOrAdd(providerType, typeName => new Lazy<Task<Hosting.ExternalSettingsHost>>(async () => {
				Type type = assembly.GetType(typeName, throwOnError: false)
					?? throw new ArgumentException($"{assembly.GetName().Name} has no type {typeName}.");
				if (!typeof(Settings.ExternalSettingsProvider).IsAssignableFrom(type) || type.IsAbstract)
					throw new ArgumentException(typeName + " is not an extension external settings provider.");
				var host = new Hosting.ExternalSettingsHost((Settings.ExternalSettingsProvider)await GetSharedPartAsync(type).ConfigureAwait(false));
				// The provider's Notify* calls reach the IDE, whose open pages read again.
				host.Changed += () => Notify(ExtensibilityRpcNames.ExternalSettingsChanged, typeName);
				return host;
			}));
			try {
				return await entry.Value.ConfigureAwait(false);
			} catch {
				externalSettingsHosts.TryRemove(new(providerType, entry));
				throw;
			}
		}

		public async Task<Hosting.ExternalSettingValue[]> ReadExternalSettingsAsync(string providerType, CancellationToken cancellationToken)
			=> await (await GetExternalSettingsHostAsync(providerType).ConfigureAwait(false)).ReadAsync(cancellationToken).ConfigureAwait(false);

		public async Task OpenExternalBackingStoreAsync(string providerType, string? activeDocumentPath, string? selectedPath, CancellationToken cancellationToken)
			=> await (await GetExternalSettingsHostAsync(providerType).ConfigureAwait(false))
				.OpenBackingStoreAsync(new ClientContext(activeDocumentPath, selectedPath, extensibility), cancellationToken).ConfigureAwait(false);

		public async Task RunExternalItemActionAsync(string providerType, string settingId, int actionIndex, string itemListText, string? activeDocumentPath, string? selectedPath, CancellationToken cancellationToken)
			=> await (await GetExternalSettingsHostAsync(providerType).ConfigureAwait(false))
				.RunItemActionAsync(settingId, actionIndex, itemListText, new ClientContext(activeDocumentPath, selectedPath, extensibility), cancellationToken).ConfigureAwait(false);

		public async Task<bool> IsExternalItemActionEnabledAsync(string providerType, string settingId, int actionIndex, string itemListText, CancellationToken cancellationToken)
			=> await (await GetExternalSettingsHostAsync(providerType).ConfigureAwait(false))
				.IsItemActionEnabledAsync(settingId, actionIndex, itemListText, cancellationToken).ConfigureAwait(false);

		public Task InvokeSettingActionAsync(string declaringType, string property, string? categoryId, int index, string? activeDocumentPath, string? selectedPath, CancellationToken cancellationToken)
		{
			Type type = assembly.GetType(declaringType, throwOnError: false)
				?? throw new InvalidOperationException($"{assembly.GetName().Name} has no type {declaringType}.");
			return Hosting.SettingActionHost.InvokeAsync(type, property, categoryId, index, new ClientContext(activeDocumentPath, selectedPath, extensibility), cancellationToken);
		}

		public async Task<Hosting.ExternalSettingWriteResult[]> WriteExternalSettingsAsync(string providerType, Dictionary<string, string> values, CancellationToken cancellationToken)
			=> await (await GetExternalSettingsHostAsync(providerType).ConfigureAwait(false)).WriteAsync(values ?? new Dictionary<string, string>(), cancellationToken).ConfigureAwait(false);

		public Task ReleaseCodeLensesAsync(string providerType, string filePath, CancellationToken cancellationToken)
		{
			// Nothing to release for a provider that was never asked.
			if (codeLensHosts.TryGetValue(providerType, out var entry) && entry.IsValueCreated && entry.Value.Status == TaskStatus.RanToCompletion)
				entry.Value.Result.Release(filePath);
			return Task.CompletedTask;
		}

		async Task<Editor.TextViewTaggerProvider> CreateTaggerAsync(string providerType)
		{
			Type type = assembly.GetType(providerType, throwOnError: false)
				?? throw new ArgumentException($"{assembly.GetName().Name} has no type {providerType}.");
			if (!typeof(Editor.TextViewTaggerProvider).IsAssignableFrom(type) || type.IsAbstract)
				throw new ArgumentException(providerType + " is not an extension tagger provider.");
			var tagger = (Editor.TextViewTaggerProvider)ActivatorUtilities.CreateInstance(provider.Value, type);
			ExtensibilityHosting.AttachPart(tagger, extensibility);
			await tagger.InitializeAsync(CancellationToken.None).ConfigureAwait(false);
			return tagger;
		}

		public async Task ActivateTextViewListenerAsync(string listenerType, CancellationToken cancellationToken)
		{
			Lazy<Task<IDisposable>> entry = textViewListeners.GetOrAdd(listenerType, type => new Lazy<Task<IDisposable>>(() => StartTextViewListenerAsync(type)));
			try {
				await entry.Value.ConfigureAwait(false);
			} catch {
				// A failed creation, initialization or subscription is retried on the next activation.
				textViewListeners.TryRemove(new(listenerType, entry));
				throw;
			}
		}

		async Task<IDisposable> StartTextViewListenerAsync(string listenerType)
		{
			Type type = assembly.GetType(listenerType, throwOnError: false)
				?? throw new ArgumentException($"{assembly.GetName().Name} has no type {listenerType}.");
			if (!ExtensibilityHosting.IsActivatedAtStartup(type))
				throw new ArgumentException(listenerType + " is not a text view listener or language server provider.");
			ExtensionPart listener = await GetSharedPartAsync(type).ConfigureAwait(false);
			return await ExtensibilityHosting.ActivateTextViewListenerAsync(listener, CancellationToken.None).ConfigureAwait(false);
		}

		public async Task<bool> LaunchProjectWithAsync(string launcherType, Workspaces.ProjectLaunchContext context, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(context);
			Type type = assembly.GetType(launcherType, throwOnError: false)
				?? throw new ArgumentException($"{assembly.GetName().Name} has no type {launcherType}.");
			if (!typeof(Workspaces.ProjectLauncher).IsAssignableFrom(type) || type.IsAbstract)
				throw new ArgumentException(launcherType + " is not an extension project launcher.");
			var launcher = (Workspaces.ProjectLauncher)await GetSharedPartAsync(type).ConfigureAwait(false);
			return await launcher.LaunchAsync(context, cancellationToken).ConfigureAwait(false);
		}

		public async Task<IReadOnlyList<Testing.TestItem>> DiscoverTestsWithAsync(string providerType, string projectPath, CancellationToken cancellationToken)
			=> await ExtensibilityHosting.DiscoverTestsAsync(await GetTestProviderAsync(providerType).ConfigureAwait(false), projectPath, cancellationToken).ConfigureAwait(false);

		public async Task RunTestsWithAsync(string providerType, string runId, string projectPath, IReadOnlyList<string> testIds, bool debug, CancellationToken cancellationToken)
			=> await ExtensibilityHosting.RunTestsAsync(await GetTestProviderAsync(providerType).ConfigureAwait(false), runId, projectPath, testIds, debug, cancellationToken).ConfigureAwait(false);

		async Task<ExtensionPart> GetTestProviderAsync(string providerType)
		{
			Type type = assembly.GetType(providerType, throwOnError: false)
				?? throw new ArgumentException($"{assembly.GetName().Name} has no type {providerType}.");
			if (!typeof(Testing.TestProvider).IsAssignableFrom(type) || type.IsAbstract)
				throw new ArgumentException(providerType + " is not an extension test provider.");
			return await GetSharedPartAsync(type).ConfigureAwait(false);
		}

		public async Task LaunchDebugConfigurationWithAsync(string providerType, Shell.DebugConfigurationContext context, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(context);
			Type type = assembly.GetType(providerType, throwOnError: false)
				?? throw new ArgumentException($"{assembly.GetName().Name} has no type {providerType}.");
			if (!typeof(Shell.DebugConfigurationProvider).IsAssignableFrom(type) || type.IsAbstract)
				throw new ArgumentException(providerType + " is not an extension debug configuration provider.");
			var provider = (Shell.DebugConfigurationProvider)await GetSharedPartAsync(type).ConfigureAwait(false);
			await provider.LaunchAsync(context, cancellationToken).ConfigureAwait(false);
		}

		public async Task StartFileWithAsync(string runnerType, Shell.FileRunContext context, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(context);
			Type type = assembly.GetType(runnerType, throwOnError: false)
				?? throw new ArgumentException($"{assembly.GetName().Name} has no type {runnerType}.");
			if (!typeof(Shell.FileRunner).IsAssignableFrom(type) || type.IsAbstract)
				throw new ArgumentException(runnerType + " is not an extension file runner.");
			var runner = (Shell.FileRunner)await GetSharedPartAsync(type).ConfigureAwait(false);
			await runner.StartAsync(context, cancellationToken).ConfigureAwait(false);
		}

		async Task<Workspaces.CustomTool> CreateCustomToolAsync(string customToolType)
		{
			Type type = assembly.GetType(customToolType, throwOnError: false)
				?? throw new ArgumentException($"{assembly.GetName().Name} has no type {customToolType}.");
			if (!typeof(Workspaces.CustomTool).IsAssignableFrom(type) || type.IsAbstract)
				throw new ArgumentException(customToolType + " is not an extension custom tool.");
			var tool = (Workspaces.CustomTool)ActivatorUtilities.CreateInstance(provider.Value, type);
			ExtensibilityHosting.AttachPart(tool, extensibility);
			await tool.InitializeAsync(CancellationToken.None).ConfigureAwait(false);
			return tool;
		}

		public async Task<RemoteToolWindowContent> CreateToolWindowAsync(string toolWindowType, CancellationToken cancellationToken)
		{
			Type type = assembly.GetType(toolWindowType, throwOnError: false)
				?? throw new ArgumentException($"{assembly.GetName().Name} has no type {toolWindowType}.");
			if (!typeof(ToolWindows.ToolWindow).IsAssignableFrom(type) || type.IsAbstract)
				throw new ArgumentException(toolWindowType + " is not an extension tool window.");
			var window = (ToolWindows.ToolWindow)ActivatorUtilities.CreateInstance(provider.Value, type);
			ExtensibilityHosting.AttachPart(window, extensibility);
			try {
				await window.InitializeAsync(cancellationToken).ConfigureAwait(false);
				ToolWindows.RemoteUserControl content = await window.GetContentAsync(cancellationToken).ConfigureAwait(false);
				int id = Interlocked.Increment(ref nextToolWindowId);
				var mirror = new DataContextMirror(content.DataContext, new Sink(this, id));
				toolWindows[id] = (window, content, mirror);
				window.PropertyChanged += (sender, e) => {
					if (e.PropertyName == nameof(ToolWindows.ToolWindow.Title) && toolWindows.ContainsKey(id))
						Notify(ExtensibilityRpcNames.ToolWindowTitleChanged, id, window.Title);
				};
				RemoteToolWindowContent description = mirror.Describe(id, content.Xaml);
				if (window.Title != window.ToolWindowConfiguration.Title)
					description.Title = window.Title;
				return description;
			} catch {
				ExtensibilityHosting.ReleaseToolWindow(window, extensibility);
				window.Dispose();
				throw;
			}
		}

		public async Task<RemoteToolWindowContent> CreateDebuggerVisualizerAsync(string providerType, string name, string typeName, string value, int objectSourceId, string? moduleName, string? moduleVersion, CancellationToken cancellationToken)
		{
			Type type = assembly.GetType(providerType, throwOnError: false)
				?? throw new ArgumentException($"{assembly.GetName().Name} has no type {providerType}.");
			if (!typeof(DebuggerVisualizers.DebuggerVisualizerProvider).IsAssignableFrom(type) || type.IsAbstract)
				throw new ArgumentException(providerType + " is not an extension debugger visualizer.");
			var provider = (DebuggerVisualizers.DebuggerVisualizerProvider)ActivatorUtilities.CreateInstance(this.provider.Value, type);
			ExtensibilityHosting.AttachPart(provider, extensibility);
			await provider.InitializeAsync(cancellationToken).ConfigureAwait(false);
			var target = Hosting.ExtensibilityHosting.ConnectObjectSource(new DebuggerVisualizers.VisualizerTarget(name, typeName, value) {
				TargetTypeModuleName = moduleName, TargetTypeModuleVersion = Version.TryParse(moduleVersion, out Version? version) ? version : null,
			}, extensibility, objectSourceId);
			ToolWindows.RemoteUserControl content = await provider.CreateVisualizerAsync(target, cancellationToken).ConfigureAwait(false);
			RemoteToolWindowContent registered = Register(content);
			visualizerTargets[registered.Id] = (target, Task.CompletedTask);
			return registered;
		}

		public async Task<RemoteToolWindowContent> CreateSettingPreviewAsync(string declaringType, string property, string categoryId, CancellationToken cancellationToken)
		{
			Type type = assembly.GetType(declaringType, throwOnError: false)
				?? throw new ArgumentException($"{assembly.GetName().Name} has no type {declaringType}.");
			ToolWindows.RemoteUserControl content = await Hosting.SettingPreviewHost.CreateAsync(type, property, categoryId, extensibility, cancellationToken).ConfigureAwait(false);
			return Register(content);
		}

		// Content without a tool window of its own (a visualizer's, a margin's): CloseToolWindow disposes it.
		RemoteToolWindowContent Register(ToolWindows.RemoteUserControl content)
		{
			int id = Interlocked.Increment(ref nextToolWindowId);
			DataContextMirror mirror;
			try {
				mirror = new DataContextMirror(content.DataContext, new Sink(this, id));
			} catch {
				content.Dispose();
				throw;
			}
			toolWindows[id] = (null, content, mirror);
			return mirror.Describe(id, content.Xaml);
		}

		public async Task<RemoteToolWindowContent> CreateTextViewMarginAsync(string providerType, string filePath, CancellationToken cancellationToken)
		{
			Type type = assembly.GetType(providerType, throwOnError: false)
				?? throw new ArgumentException($"{assembly.GetName().Name} has no type {providerType}.");
			if (!typeof(Editor.TextViewMarginProvider).IsAssignableFrom(type) || type.IsAbstract)
				throw new ArgumentException(providerType + " is not an extension text view margin.");
			var provider = (Editor.TextViewMarginProvider)await GetSharedPartAsync(type).ConfigureAwait(false);
			ToolWindows.RemoteUserControl content = await provider.CreateVisualElementAsync(new Editor.TextViewMarginTarget(filePath), cancellationToken).ConfigureAwait(false);
			return Register(content);
		}

		RemoteToolWindowContent RegisterDialog(object dataContext, string xaml)
		{
			int id = Interlocked.Increment(ref nextToolWindowId);
			var mirror = new DataContextMirror(dataContext, new Sink(this, id));
			try {
				RemoteToolWindowContent content = mirror.Describe(id, xaml);
				toolWindows[id] = (null, null, mirror);
				return content;
			} catch {
				mirror.Dispose();
				throw;
			}
		}

		void Notify(string method, params object?[] arguments)
		{
			try {
				_ = rpc!.NotifyAsync(method, arguments);
			} catch (Exception ex) when (ex is ObjectDisposedException or ConnectionLostException) {
			}
		}

		sealed class Sink(ExtensionProcess owner, int toolWindowId) : IDataContextChangeSink
		{
			public void PropertyChanged(int objectId, string name, RemoteValue value)
				=> owner.Notify(ExtensibilityRpcNames.DataContextChanged, toolWindowId, objectId, name, value);

			public void CollectionChanged(int collectionId, RemoteCollectionChange change)
				=> owner.Notify(ExtensibilityRpcNames.DataContextCollectionChanged, toolWindowId, collectionId, change);

			public void CommandChanged(int objectId, string name, bool canExecute)
				=> owner.Notify(ExtensibilityRpcNames.DataContextCommandChanged, toolWindowId, objectId, name, canExecute);
		}

		DataContextMirror Mirror(int id) => toolWindows.TryGetValue(id, out var entry) ? entry.Mirror : throw new ArgumentException("No tool window " + id + ".");

		public Task SetDataContextValueAsync(int id, int objectId, string name, object? value, CancellationToken cancellationToken)
		{
			Mirror(id).SetValue(objectId, name, value);
			return Task.CompletedTask;
		}

		public Task SetDataContextReferenceAsync(int id, int objectId, string name, int? targetObjectId, CancellationToken cancellationToken)
		{
			Mirror(id).SetReference(objectId, name, targetObjectId);
			return Task.CompletedTask;
		}

		public Task InvokeDataContextCommandAsync(int id, int objectId, string name, RemoteValue? parameter, CancellationToken cancellationToken)
			=> Mirror(id).InvokeCommandAsync(objectId, name, parameter, cancellationToken);

		public void SetToolWindowVisible(int id, bool visible)
		{
			if (!toolWindows.TryGetValue(id, out var entry))
				return;
			if (visible && entry.Content != null)
				_ = ExtensibilityHosting.NotifyControlLoadedAsync(entry.Content).ContinueWith(
					t => Console.Error.WriteLine("A control's ControlLoadedAsync failed: " + t.Exception!.GetBaseException()),
					CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
			if (entry.Window != null)
				_ = ExtensibilityHosting.NotifyToolWindowVisibilityAsync(entry.Window, visible);
		}

		public void NotifyVisualizerTargetState(int id, int state)
		{
			lock (visualizerTargets) {
				if (!visualizerTargets.TryGetValue(id, out var entry))
					return;
				var notification = (DebuggerVisualizers.VisualizerTargetStateNotification)state;
				Task tail = entry.Tail.ContinueWith(_ => entry.Target.RaiseStateChangedAsync(notification), CancellationToken.None,
					TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
				_ = tail.ContinueWith(t => Console.Error.WriteLine("A visualizer's StateChanged handler failed: " + t.Exception!.GetBaseException()),
					CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
				visualizerTargets[id] = (entry.Target, tail);
			}
		}

		public void CloseToolWindow(int id)
		{
			lock (visualizerTargets) {
				if (visualizerTargets.TryRemove(id, out var visualizer))
					visualizer.Target.Dispose();
			}
			if (toolWindows.TryRemove(id, out var entry)) {
				entry.Mirror.Dispose();
				entry.Content?.Dispose();
				if (entry.Window != null)
					ExtensibilityHosting.ReleaseToolWindow(entry.Window, extensibility);
				entry.Window?.Dispose();
			}
		}

		async Task<Command> CreateAsync(string commandType)
		{
			Type type = assembly.GetType(commandType, throwOnError: false)
				?? throw new ArgumentException($"{assembly.GetName().Name} has no type {commandType}.");
			if (!typeof(Command).IsAssignableFrom(type) || type.IsAbstract)
				throw new ArgumentException(commandType + " is not an extension command.");
			var command = (Command)ActivatorUtilities.CreateInstance(provider.Value, type);
			ExtensibilityHosting.AttachPart(command, extensibility);
			await command.InitializeAsync(CancellationToken.None).ConfigureAwait(false);
			return command;
		}

		IServiceProvider BuildProvider()
		{
			Type[] extensionTypes = assembly.GetTypes().Where(t => typeof(Extension).IsAssignableFrom(t) && !t.IsAbstract).ToArray();
			if (extensionTypes.Length != 1)
				throw new InvalidOperationException($"Extension assembly '{assembly.GetName().Name}' must contain exactly one class deriving from {typeof(Extension).FullName}; found {extensionTypes.Length}.");
			var created = (Extension)Activator.CreateInstance(extensionTypes[0])!;
			var services = new ServiceCollection();
			services.AddSingleton(extensibility);
			ExtensibilityHosting.InitializeServices(created, services);
			ServiceProvider built = services.BuildServiceProvider();
			Volatile.Write(ref extension, created);
			_ = ExtensibilityHosting.StartExtensionAsync(created, built).ContinueWith(
				t => Console.Error.WriteLine(created.GetType().FullName + ".OnInitializedAsync failed: " + t.Exception!.GetBaseException()),
				CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
			return built;
		}
	}
}
