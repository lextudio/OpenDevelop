using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.Threading;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Remoting;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// Creates the AddInTree command for a <see cref="Command"/> of the OpenDevelop.Extensibility API
	/// (doc/technotes/extensibility-v2-design.md, phases 1 and 3). An extension whose configuration does not ask for
	/// in-process hosting runs in an add-in host process when the factory can start one and it is not being debugged; otherwise each extension
	/// assembly gets one service provider here, built from its single <see cref="Extension"/> class, and its commands
	/// are created through it, so they get constructor injection.
	/// </summary>
	public sealed class ExtensionCommandFactory
	{
		readonly IExtensibilityHost host;
		readonly OpenDevelopExtensibility extensibility;
		readonly Func<object, IClientContext> clientContextFactory;
		readonly Func<Func<Task>, Task> runInBackground;
		readonly Action<Exception> reportError;
		readonly Func<Assembly, IExtensibilityHost, CancellationToken, Task<ExtensionProcessHost>> startExtensionProcess;
		readonly Func<IDisposable> joinRemoteHostCalls;
		readonly Action<Action> postToMainThread;
		readonly ConcurrentDictionary<Assembly, Lazy<IServiceProvider>> providers = new ConcurrentDictionary<Assembly, Lazy<IServiceProvider>>();
		readonly ConcurrentDictionary<Assembly, RemoteExtension> remotes = new ConcurrentDictionary<Assembly, RemoteExtension>();
		readonly ConcurrentDictionary<Assembly, bool> activatedAssemblies = new ConcurrentDictionary<Assembly, bool>();
		readonly ConcurrentDictionary<Type, Lazy<(Command, AsyncLazy<bool>)>> inProcessCommands = new ConcurrentDictionary<Type, Lazy<(Command, AsyncLazy<bool>)>>();

		/// <param name="host">The IDE services the API is built on.</param>
		/// <param name="clientContextFactory">Captures the context of one command invocation (on the UI thread) from the menu's caller.</param>
		/// <param name="runInBackground">Starts a command's work; the IDE passes a joinable task on the thread pool.</param>
		/// <param name="reportError">Reports an exception thrown by a command.</param>
		/// <param name="startExtensionProcess">
		/// Starts the add-in host process for an extension assembly; null runs every extension in process.
		/// </param>
		/// <param name="joinRemoteHostCalls">
		/// Called while a remote command runs; disposed when it ends. The IDE joins the joinable tasks of the host calls
		/// the add-in host process makes (<see cref="JoinedExtensibilityHost"/>).
		/// </param>
		public ExtensionCommandFactory(IExtensibilityHost host, Func<object, IClientContext> clientContextFactory, Func<Func<Task>, Task> runInBackground, Action<Exception> reportError,
			Func<Assembly, IExtensibilityHost, CancellationToken, Task<ExtensionProcessHost>> startExtensionProcess = null, Func<IDisposable> joinRemoteHostCalls = null,
			Action<Action> postToMainThread = null)
		{
			this.host = host ?? throw new ArgumentNullException(nameof(host));
			this.extensibility = ExtensibilityHosting.CreateExtensibility(host);
			this.clientContextFactory = clientContextFactory ?? throw new ArgumentNullException(nameof(clientContextFactory));
			this.runInBackground = runInBackground ?? throw new ArgumentNullException(nameof(runInBackground));
			this.reportError = reportError ?? throw new ArgumentNullException(nameof(reportError));
			this.startExtensionProcess = startExtensionProcess;
			this.joinRemoteHostCalls = joinRemoteHostCalls;
			this.postToMainThread = postToMainThread ?? (action => action());
		}

		/// <summary>Whether <paramref name="type"/> is an extension command this factory creates.</summary>
		public static bool IsCommand(Type type)
			=> type != null && typeof(Command).IsAssignableFrom(type) && !type.IsAbstract;

		/// <summary>True when <paramref name="type"/> is an extension's dynamic command anchor.</summary>
		public static bool IsDynamicCommandAnchor(Type type)
			=> type != null && typeof(DynamicCommandAnchor).IsAssignableFrom(type) && !type.IsAbstract;

		/// <summary>The menu builder of the anchor <paramref name="type"/>: its items run the anchor's commands.</summary>
		public ExtensionDynamicCommandBuilder CreateDynamicCommandBuilder(Type type)
		{
			if (!IsDynamicCommandAnchor(type))
				throw new ArgumentException(type + " is not a dynamic command anchor.", nameof(type));
			return new ExtensionDynamicCommandBuilder(type.FullName, (id, parameter) => _ = ExecuteDynamicCommandAsync(type, id, parameter),
				ExtensibilityHosting.CreatesMenuItems(type) ? parameter => CreateMenuItems(type, parameter) : null,
				(command, parameter) => _ = ExecuteMenuCommandAsync(command, parameter));
		}

		/// <summary>
		/// The items the anchor <paramref name="anchorType"/> of an in-process extension creates for a menu opening for
		/// <paramref name="parameter"/>. An exception is reported and the anchor shows nothing.
		/// </summary>
		IReadOnlyList<DynamicMenuItem> CreateMenuItems(Type anchorType, object parameter)
		{
			try {
				if (!RequiresInProcessHosting(anchorType.Assembly))
					throw new InvalidOperationException(anchorType + " creates menu items, which needs an extension with RequiresInProcessHosting.");
				IServiceProvider provider = providers.GetOrAdd(anchorType.Assembly, a => new Lazy<IServiceProvider>(() => BuildProvider(a))).Value;
				return ExtensibilityHosting.CreateMenuItems(provider, anchorType, clientContextFactory(parameter)) ?? Array.Empty<DynamicMenuItem>();
			} catch (Exception ex) {
				reportError(ex);
				return Array.Empty<DynamicMenuItem>();
			}
		}

		/// <summary>Runs a menu item an anchor created, off the UI thread; exceptions are reported, as from a menu click.</summary>
		Task ExecuteMenuCommandAsync(DynamicMenuCommand command, object parameter)
		{
			IClientContext context = clientContextFactory(parameter);
			return runInBackground(async () => {
				try {
					await command.Callback(context, CancellationToken.None).ConfigureAwait(false);
				} catch (Exception ex) {
					reportError(ex);
				}
			});
		}

		/// <summary>
		/// Runs the command <paramref name="id"/> of the anchor <paramref name="anchorType"/> off the UI thread, in process or
		/// in the extension's add-in host process. Exceptions are reported, not thrown, as from a menu click.
		/// </summary>
		public Task ExecuteDynamicCommandAsync(Type anchorType, string id, object parameter)
		{
			IClientContext context = clientContextFactory(parameter);
			return runInBackground(async () => {
				try {
					if (startExtensionProcess != null && !RequiresInProcessHosting(anchorType.Assembly)) {
						RemoteExtension remote = remotes.GetOrAdd(anchorType.Assembly, a => new RemoteExtension(this, a));
						await remote.ExecuteDynamicAsync(anchorType.FullName, id, context).ConfigureAwait(false);
					} else {
						IServiceProvider provider = providers.GetOrAdd(anchorType.Assembly, a => new Lazy<IServiceProvider>(() => BuildProvider(a))).Value;
						DynamicCommand command = ExtensibilityHosting.FindDynamicCommand(provider, anchorType.Assembly, anchorType.FullName, id);
						await command.ExecuteCommandAsync(context, CancellationToken.None).ConfigureAwait(false);
					}
				} catch (Exception ex) {
					reportError(ex);
				}
			});
		}

		/// <summary>True when <paramref name="type"/> is an extension tool window.</summary>
		public static bool IsToolWindow(Type type)
			=> type != null && typeof(OpenDevelop.Extensibility.ToolWindows.ToolWindow).IsAssignableFrom(type) && !type.IsAbstract;

		/// <summary>
		/// Creates a new instance of the tool window <paramref name="type"/> and its content: in process, the extension's
		/// own data context; out of process, a <see cref="RemoteDataContext"/> bound to the add-in host's copy.
		/// </summary>
		public async Task<ToolWindowSession> CreateToolWindowAsync(Type type, CancellationToken cancellationToken)
		{
			if (!IsToolWindow(type))
				throw new ArgumentException(type + " is not an extension tool window.", nameof(type));
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				ExtensionProcessHost process;
				RemoteToolWindowContent content;
				using (joinRemoteHostCalls?.Invoke()) {
					process = await remote.GetProcessAsync().ConfigureAwait(false);
					content = await process.CreateToolWindowAsync(type.FullName, cancellationToken).ConfigureAwait(false);
				}
				var dataContext = new RemoteDataContext(process, content, postToMainThread, reportError);
				ToolWindowSession remoteSession = null;
				Action<int, string> titleChanged = (id, title) => {
					if (id == content.Id)
						remoteSession?.SetTitle(title);
				};
				process.ToolWindowTitleChanged += titleChanged;
				remoteSession = new ToolWindowSession(content.Xaml, dataContext.Object, () => {
					process.ToolWindowTitleChanged -= titleChanged;
					dataContext.Dispose();
				}, process.Completion, visible => process.SetToolWindowVisible(content.Id, visible));
				if (content.Title != null)
					remoteSession.SetTitle(content.Title);
				return remoteSession;
			}
			IServiceProvider provider = providers.GetOrAdd(type.Assembly, a => new Lazy<IServiceProvider>(() => BuildProvider(a))).Value;
			var window = (OpenDevelop.Extensibility.ToolWindows.ToolWindow)ActivatorUtilities.CreateInstance(provider, type);
			ExtensibilityHosting.AttachPart(window, extensibility);
			try {
				await window.InitializeAsync(cancellationToken).ConfigureAwait(false);
				var control = await window.GetContentAsync(cancellationToken).ConfigureAwait(false);
				ToolWindowSession session = null;
				System.ComponentModel.PropertyChangedEventHandler titleChanged = (sender, e) => {
					if (e.PropertyName == nameof(OpenDevelop.Extensibility.ToolWindows.ToolWindow.Title))
						session?.SetTitle(window.Title);
				};
				window.PropertyChanged += titleChanged;
				session = new ToolWindowSession(control.Xaml, control.DataContext, () => {
					window.PropertyChanged -= titleChanged;
					control.Dispose();
					ExtensibilityHosting.ReleaseToolWindow(window, extensibility);
					window.Dispose();
				}, visibilityChanged: visible => _ = ExtensibilityHosting.NotifyToolWindowVisibilityAsync(window, visible)) {
					ControlLoaded = () => ReportFailure(ExtensibilityHosting.NotifyControlLoadedAsync(control)),
				};
				if (window.Title != window.ToolWindowConfiguration.Title)
					session.SetTitle(window.Title);
				return session;
			} catch {
				ExtensibilityHosting.ReleaseToolWindow(window, extensibility);
				window.Dispose();
				throw;
			}
		}

		/// <summary>True when <paramref name="type"/> is an extension debugger visualizer.</summary>
		public static bool IsDebuggerVisualizer(Type type)
			=> type != null && typeof(OpenDevelop.Extensibility.DebuggerVisualizers.DebuggerVisualizerProvider).IsAssignableFrom(type) && !type.IsAbstract;

		/// <summary>
		/// Creates the content of one window of the debugger visualizer <paramref name="type"/> for <paramref name="target"/>:
		/// in process with the extension's own data context, out of process bound to the add-in host's copy.
		/// </summary>
		public Task<ToolWindowSession> CreateDebuggerVisualizerAsync(Type type, OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerTarget target, CancellationToken cancellationToken)
			=> CreateDebuggerVisualizerAsync(type, target, 0, cancellationToken);

		/// <summary>
		/// As <see cref="CreateDebuggerVisualizerAsync(Type, OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerTarget, CancellationToken)"/>,
		/// with the target's object source registered under <paramref name="objectSourceId"/> (0 for none) in
		/// <see cref="VisualizerObjectSources"/>.
		/// </summary>
		public async Task<ToolWindowSession> CreateDebuggerVisualizerAsync(Type type, OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerTarget target, int objectSourceId, CancellationToken cancellationToken)
		{
			if (!IsDebuggerVisualizer(type))
				throw new ArgumentException(type + " is not an extension debugger visualizer.", nameof(type));
			if (target == null)
				throw new ArgumentNullException(nameof(target));
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				ExtensionProcessHost process;
				RemoteToolWindowContent content;
				using (joinRemoteHostCalls?.Invoke()) {
					process = await remote.GetProcessAsync().ConfigureAwait(false);
					content = await process.CreateDebuggerVisualizerAsync(type.FullName, target.Name, target.TypeName, target.Value, objectSourceId,
						target.TargetTypeModuleName, target.TargetTypeModuleVersion?.ToString(), cancellationToken).ConfigureAwait(false);
				}
				var dataContext = new RemoteDataContext(process, content, postToMainThread, reportError);
				return new ToolWindowSession(content.Xaml, dataContext.Object, dataContext.Dispose, process.Completion, visible => process.SetToolWindowVisible(content.Id, visible)) {
					NotifyTargetState = state => process.NotifyVisualizerTargetState(content.Id, (int)state),
				};
			}
			IServiceProvider provider = providers.GetOrAdd(type.Assembly, a => new Lazy<IServiceProvider>(() => BuildProvider(a))).Value;
			var visualizer = (OpenDevelop.Extensibility.DebuggerVisualizers.DebuggerVisualizerProvider)ActivatorUtilities.CreateInstance(provider, type);
			ExtensibilityHosting.AttachPart(visualizer, extensibility);
			await visualizer.InitializeAsync(cancellationToken).ConfigureAwait(false);
			var control = await visualizer.CreateVisualizerAsync(OpenDevelop.Extensibility.Hosting.ExtensibilityHosting.ConnectObjectSource(target, extensibility, objectSourceId), cancellationToken).ConfigureAwait(false);
			Task tail = Task.CompletedTask;
			return new ToolWindowSession(control.Xaml, control.DataContext, () => { control.Dispose(); target.Dispose(); }) {
				ControlLoaded = () => ReportFailure(ExtensibilityHosting.NotifyControlLoadedAsync(control)),
				// In order, as out of process; a failing handler is reported, not thrown at the debugger.
				NotifyTargetState = state => {
					Task delivery;
					lock (target)
						tail = delivery = tail.ContinueWith(_ => target.RaiseStateChangedAsync(state), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
					_ = delivery.ContinueWith(t => reportError?.Invoke(t.Exception.GetBaseException()), CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
				},
			};
		}

		/// <summary>
		/// Creates the preview of the setting category <paramref name="categoryId"/> that the setting
		/// <paramref name="declaringType"/>.<paramref name="property"/> belongs to, in process or in the add-in host.
		/// </summary>
		public async Task<ToolWindowSession> CreateSettingPreviewAsync(Type declaringType, string property, string categoryId, CancellationToken cancellationToken)
		{
			if (declaringType == null)
				throw new ArgumentNullException(nameof(declaringType));
			if (startExtensionProcess != null && !RequiresInProcessHosting(declaringType.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(declaringType.Assembly, a => new RemoteExtension(this, a));
				ExtensionProcessHost process;
				RemoteToolWindowContent content;
				using (joinRemoteHostCalls?.Invoke()) {
					process = await remote.GetProcessAsync().ConfigureAwait(false);
					content = await process.CreateSettingPreviewAsync(declaringType.FullName, property, categoryId, cancellationToken).ConfigureAwait(false);
				}
				var dataContext = new RemoteDataContext(process, content, postToMainThread, reportError);
				return new ToolWindowSession(content.Xaml, dataContext.Object, dataContext.Dispose, process.Completion, visible => process.SetToolWindowVisible(content.Id, visible));
			}
			var control = await OpenDevelop.Extensibility.Hosting.SettingPreviewHost.CreateAsync(declaringType, property, categoryId, extensibility, cancellationToken).ConfigureAwait(false);
			return new ToolWindowSession(control.Xaml, control.DataContext, control.Dispose) { ControlLoaded = () => ReportFailure(ExtensibilityHosting.NotifyControlLoadedAsync(control)) };
		}

		// A part's own asynchronous work (ControlLoadedAsync) reports its failure instead of losing it.
		void ReportFailure(Task task)
			=> _ = task.ContinueWith(t => reportError?.Invoke(t.Exception.GetBaseException()), CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

		/// <summary>True when <paramref name="type"/> is an extension text view margin provider.</summary>
		public static bool IsTextViewMargin(Type type)
			=> type != null && typeof(OpenDevelop.Extensibility.Editor.TextViewMarginProvider).IsAssignableFrom(type) && !type.IsAbstract;

		/// <summary>Creates the content of the text view margin <paramref name="type"/> for one editor, in process or in the add-in host.</summary>
		public async Task<ToolWindowSession> CreateTextViewMarginAsync(Type type, OpenDevelop.Extensibility.Editor.TextViewMarginTarget target, CancellationToken cancellationToken)
		{
			if (!IsTextViewMargin(type))
				throw new ArgumentException(type + " is not an extension text view margin.", nameof(type));
			if (target == null)
				throw new ArgumentNullException(nameof(target));
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				ExtensionProcessHost process;
				RemoteToolWindowContent content;
				using (joinRemoteHostCalls?.Invoke()) {
					process = await remote.GetProcessAsync().ConfigureAwait(false);
					content = await process.CreateTextViewMarginAsync(type.FullName, target.FilePath, cancellationToken).ConfigureAwait(false);
				}
				var dataContext = new RemoteDataContext(process, content, postToMainThread, reportError);
				return new ToolWindowSession(content.Xaml, dataContext.Object, dataContext.Dispose, process.Completion, visible => process.SetToolWindowVisible(content.Id, visible));
			}
			var margin = (OpenDevelop.Extensibility.Editor.TextViewMarginProvider)await GetSharedPartAsync(type, cancellationToken).ConfigureAwait(false);
			var control = await margin.CreateVisualElementAsync(target, cancellationToken).ConfigureAwait(false);
			return new ToolWindowSession(control.Xaml, control.DataContext, control.Dispose) { ControlLoaded = () => ReportFailure(ExtensibilityHosting.NotifyControlLoadedAsync(control)) };
		}

		/// <summary>True when <paramref name="type"/> is an extension tagger provider.</summary>
		public static bool IsTextViewTagger(Type type)
			=> type != null && typeof(OpenDevelop.Extensibility.Editor.TextViewTaggerProvider).IsAssignableFrom(type) && !type.IsAbstract;

		readonly ConcurrentDictionary<Type, AsyncLazy<OpenDevelop.Extensibility.Editor.TextViewTaggerProvider>> taggers = new ConcurrentDictionary<Type, AsyncLazy<OpenDevelop.Extensibility.Editor.TextViewTaggerProvider>>();

		/// <summary>
		/// The marker tags the tagger <paramref name="type"/> gives <paramref name="target"/>: from one provider instance per
		/// type, in process or in the extension's add-in host process.
		/// </summary>
		public async Task<IReadOnlyList<OpenDevelop.Extensibility.Editor.TextMarkerTag>> GetTextViewTagsAsync(Type type, OpenDevelop.Extensibility.Editor.TextViewTaggerTarget target, CancellationToken cancellationToken)
		{
			if (!IsTextViewTagger(type))
				throw new ArgumentException(type + " is not an extension tagger provider.", nameof(type));
			if (target == null)
				throw new ArgumentNullException(nameof(target));
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				RemoteTextMarkerTag[] remoteTags;
				using (joinRemoteHostCalls?.Invoke()) {
					ExtensionProcessHost process = await remote.GetProcessAsync().ConfigureAwait(false);
					remoteTags = await process.GetTextViewTagsAsync(type.FullName, target.FilePath, target.Text, cancellationToken).ConfigureAwait(false);
				}
				return (remoteTags ?? Array.Empty<RemoteTextMarkerTag>()).Select(t => t.ToTag()).ToList();
			}
			OpenDevelop.Extensibility.Editor.TextViewTaggerProvider created = await GetTaggerProviderAsync(type, cancellationToken).ConfigureAwait(false);
			var tags = await created.GetTagsAsync(target, cancellationToken).ConfigureAwait(false);
			return (tags ?? Array.Empty<OpenDevelop.Extensibility.Editor.TextMarkerTag>()).ToList();
		}

		readonly ConcurrentDictionary<ExtensionPart, CompletionSourceHost> completionSources = new ConcurrentDictionary<ExtensionPart, CompletionSourceHost>();

		/// <summary>The completions of the source <paramref name="type"/>, in process or from the extension's add-in host; null for none.</summary>
		public async Task<CompletionListResult> GetCompletionsAsync(Type type, OpenDevelop.Extensibility.Editor.CompletionRequest request, CancellationToken cancellationToken)
		{
			CheckSource(type, typeof(OpenDevelop.Extensibility.Editor.CompletionSource));
			if (request == null)
				throw new ArgumentNullException(nameof(request));
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				ExtensionProcessHost process = await remote.GetProcessAsync().ConfigureAwait(false);
				return await process.GetCompletionsAsync(type.FullName, request.Document.FilePath, request.Document.Text, request.Position, request.TypedCharacter, cancellationToken).ConfigureAwait(false);
			}
			ExtensionPart source = await GetSharedPartAsync(type, cancellationToken).ConfigureAwait(false);
			return await completionSources.GetOrAdd(source, s => new CompletionSourceHost((OpenDevelop.Extensibility.Editor.CompletionSource)s))
				.GetCompletionsAsync(request, cancellationToken).ConfigureAwait(false);
		}

		/// <summary>The text to insert for an item of the latest list of the source <paramref name="type"/>; null for nothing.</summary>
		public async Task<string> GetCompletionInsertTextAsync(Type type, int listId, int index, CancellationToken cancellationToken)
		{
			CheckSource(type, typeof(OpenDevelop.Extensibility.Editor.CompletionSource));
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				ExtensionProcessHost process = await remote.GetProcessAsync().ConfigureAwait(false);
				return await process.GetCompletionInsertTextAsync(type.FullName, listId, index, cancellationToken).ConfigureAwait(false);
			}
			ExtensionPart source = await GetSharedPartAsync(type, cancellationToken).ConfigureAwait(false);
			return completionSources.TryGetValue(source, out CompletionSourceHost list)
				? await list.GetInsertTextAsync(listId, index, cancellationToken).ConfigureAwait(false) : null;
		}

		/// <summary>The tooltip the quick info source <paramref name="type"/> gives the text at <paramref name="position"/>; null for none.</summary>
		public async Task<string> GetQuickInfoAsync(Type type, OpenDevelop.Extensibility.Editor.TextDocumentSnapshot document, int position, CancellationToken cancellationToken)
		{
			CheckSource(type, typeof(OpenDevelop.Extensibility.Editor.QuickInfoSource));
			if (document == null)
				throw new ArgumentNullException(nameof(document));
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				ExtensionProcessHost process = await remote.GetProcessAsync().ConfigureAwait(false);
				return await process.GetQuickInfoAsync(type.FullName, document.FilePath, document.Text, position, cancellationToken).ConfigureAwait(false);
			}
			var source = (OpenDevelop.Extensibility.Editor.QuickInfoSource)await GetSharedPartAsync(type, cancellationToken).ConfigureAwait(false);
			return await source.GetQuickInfoAsync(document, position, cancellationToken).ConfigureAwait(false);
		}

		/// <summary>The text the inline completion source <paramref name="type"/> suggests at <paramref name="position"/>; null for none.</summary>
		public async Task<string> GetInlineCompletionAsync(Type type, OpenDevelop.Extensibility.Editor.TextDocumentSnapshot document, int position, CancellationToken cancellationToken)
		{
			CheckSource(type, typeof(OpenDevelop.Extensibility.Editor.InlineCompletionSource));
			if (document == null)
				throw new ArgumentNullException(nameof(document));
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				ExtensionProcessHost process = await remote.GetProcessAsync().ConfigureAwait(false);
				return await process.GetInlineCompletionAsync(type.FullName, document.FilePath, document.Text, position, cancellationToken).ConfigureAwait(false);
			}
			var source = (OpenDevelop.Extensibility.Editor.InlineCompletionSource)await GetSharedPartAsync(type, cancellationToken).ConfigureAwait(false);
			return await source.GetInlineCompletionAsync(document, position, cancellationToken).ConfigureAwait(false);
		}

		/// <summary>Offers a project start to the launcher <paramref name="type"/>, in process or in the extension's add-in host process; whether it took it over.</summary>
		public async Task<bool> LaunchProjectAsync(Type type, OpenDevelop.Extensibility.Workspaces.ProjectLaunchContext context, CancellationToken cancellationToken)
		{
			CheckSource(type, typeof(OpenDevelop.Extensibility.Workspaces.ProjectLauncher));
			if (context == null)
				throw new ArgumentNullException(nameof(context));
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				ExtensionProcessHost process = await remote.GetProcessAsync().ConfigureAwait(false);
				return await process.LaunchProjectWithAsync(type.FullName, context, cancellationToken).ConfigureAwait(false);
			}
			var launcher = (OpenDevelop.Extensibility.Workspaces.ProjectLauncher)await GetSharedPartAsync(type, cancellationToken).ConfigureAwait(false);
			return await launcher.LaunchAsync(context, cancellationToken).ConfigureAwait(false);
		}

		/// <summary>Has the debug configuration provider <paramref name="type"/> debug a launch.json configuration, in process or in the extension's add-in host process.</summary>
		public async Task LaunchDebugConfigurationAsync(Type type, OpenDevelop.Extensibility.Shell.DebugConfigurationContext context, CancellationToken cancellationToken)
		{
			CheckSource(type, typeof(OpenDevelop.Extensibility.Shell.DebugConfigurationProvider));
			if (context == null)
				throw new ArgumentNullException(nameof(context));
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				ExtensionProcessHost process = await remote.GetProcessAsync().ConfigureAwait(false);
				await process.LaunchDebugConfigurationWithAsync(type.FullName, context, cancellationToken).ConfigureAwait(false);
				return;
			}
			var provider = (OpenDevelop.Extensibility.Shell.DebugConfigurationProvider)await GetSharedPartAsync(type, cancellationToken).ConfigureAwait(false);
			await provider.LaunchAsync(context, cancellationToken).ConfigureAwait(false);
		}

		/// <summary>Has the file runner <paramref name="type"/> run or debug a file, in process or in the extension's add-in host process.</summary>
		public async Task StartFileAsync(Type type, OpenDevelop.Extensibility.Shell.FileRunContext context, CancellationToken cancellationToken)
		{
			CheckSource(type, typeof(OpenDevelop.Extensibility.Shell.FileRunner));
			ArgumentNullException.ThrowIfNull(context);
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				ExtensionProcessHost process = await remote.GetProcessAsync().ConfigureAwait(false);
				await process.StartFileWithAsync(type.FullName, context, cancellationToken).ConfigureAwait(false);
				return;
			}
			var runner = (OpenDevelop.Extensibility.Shell.FileRunner)await GetSharedPartAsync(type, cancellationToken).ConfigureAwait(false);
			await runner.StartAsync(context, cancellationToken).ConfigureAwait(false);
		}

		/// <summary>Asks the test provider <paramref name="type"/> for a project's tests, in process or in the extension's add-in host process.</summary>
		public async Task<IReadOnlyList<OpenDevelop.Extensibility.Testing.TestItem>> DiscoverTestsAsync(Type type, OpenDevelop.Extensibility.Testing.TestDiscoveryContext context, CancellationToken cancellationToken)
		{
			CheckSource(type, typeof(OpenDevelop.Extensibility.Testing.TestProvider));
			ArgumentNullException.ThrowIfNull(context);
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				ExtensionProcessHost process = await remote.GetProcessAsync().ConfigureAwait(false);
				return await process.DiscoverTestsWithAsync(type.FullName, context.ProjectPath, cancellationToken).ConfigureAwait(false);
			}
			var provider = await GetSharedPartAsync(type, cancellationToken).ConfigureAwait(false);
			return await OpenDevelop.Extensibility.Hosting.ExtensibilityHosting.DiscoverTestsAsync(provider, context.ProjectPath, cancellationToken).ConfigureAwait(false);
		}

		/// <summary>
		/// Has the test provider <paramref name="type"/> run tests, in process or in the extension's add-in host process; its reports
		/// come back through the host as events of <paramref name="runId"/>.
		/// </summary>
		public async Task RunTestsAsync(Type type, string runId, string projectPath, IReadOnlyList<string> testIds, bool debug, CancellationToken cancellationToken)
		{
			CheckSource(type, typeof(OpenDevelop.Extensibility.Testing.TestProvider));
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				ExtensionProcessHost process = await remote.GetProcessAsync().ConfigureAwait(false);
				await process.RunTestsWithAsync(type.FullName, runId, projectPath, testIds, debug, cancellationToken).ConfigureAwait(false);
				return;
			}
			var provider = await GetSharedPartAsync(type, cancellationToken).ConfigureAwait(false);
			await OpenDevelop.Extensibility.Hosting.ExtensibilityHosting.RunTestsAsync(provider, runId, projectPath, testIds, debug, cancellationToken).ConfigureAwait(false);
		}

		static void CheckSource(Type type, Type kind)
		{
			if (type == null || !kind.IsAssignableFrom(type) || type.IsAbstract)
				throw new ArgumentException(type + " is not a " + kind.Name + ".", nameof(type));
		}

		/// <summary>
		/// Creates a tagger of the provider <paramref name="type"/> (one that <see cref="TextViewTaggerSession.CreatesTaggers"/>)
		/// for the editor showing <paramref name="view"/>, in process or in the extension's add-in host process.
		/// </summary>
		/// <param name="update">Receives the tagger's updates, on any thread.</param>
		public async Task<ITextViewTaggerSession> OpenTextViewTaggerAsync(Type type, OpenDevelop.Extensibility.Editor.TextViewSnapshot view, Action<TextViewTagsUpdate> update)
		{
			if (!IsTextViewTagger(type))
				throw new ArgumentException(type + " is not an extension tagger provider.", nameof(type));
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				return (await remote.GetProcessAsync().ConfigureAwait(false)).OpenTextViewTagger(type.FullName, view, update);
			}
			return new TextViewTaggerSession(() => GetTaggerProviderAsync(type, CancellationToken.None), view, update, host.ReportError);
		}

		/// <summary>
		/// Creates an instance of the service <paramref name="service"/> for one client, in process or in the extension's add-in
		/// host process, and returns the name of the pipe it waits for that client on.
		/// </summary>
		public async Task<string> ServeBrokeredServiceAsync(BrokeredServiceDescriptor service, CancellationToken cancellationToken)
		{
			if (service == null)
				throw new ArgumentNullException(nameof(service));
			Type type = service.ImplementationType;
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				using (joinRemoteHostCalls?.Invoke()) {
					ExtensionProcessHost process = await remote.GetProcessAsync().ConfigureAwait(false);
					return await process.ServeBrokeredServiceAsync(type.FullName, service.Contract, cancellationToken).ConfigureAwait(false);
				}
			}
			Type contract = type.GetInterfaces().FirstOrDefault(i => i.FullName == service.Contract)
				?? throw new InvalidOperationException(type + " does not implement " + service.Contract + ".");
			IServiceProvider provider = providers.GetOrAdd(type.Assembly, a => new Lazy<IServiceProvider>(() => BuildProvider(a))).Value;
			return BrokeredServicePipe.Serve(contract, ActivatorUtilities.CreateInstance(provider, type));
		}

		async Task<OpenDevelop.Extensibility.Editor.TextViewTaggerProvider> GetTaggerProviderAsync(Type type, CancellationToken cancellationToken)
		{
			var entry = taggers.GetOrAdd(type, t => new AsyncLazy<OpenDevelop.Extensibility.Editor.TextViewTaggerProvider>(async () => {
				IServiceProvider provider = providers.GetOrAdd(t.Assembly, a => new Lazy<IServiceProvider>(() => BuildProvider(a))).Value;
				var tagger = (OpenDevelop.Extensibility.Editor.TextViewTaggerProvider)ActivatorUtilities.CreateInstance(provider, t);
				ExtensibilityHosting.AttachPart(tagger, extensibility);
				await tagger.InitializeAsync(CancellationToken.None).ConfigureAwait(false);
				return tagger;
			}, null));
			try {
				return await entry.GetValueAsync(cancellationToken).ConfigureAwait(false);
			} catch {
				taggers.TryRemove(new KeyValuePair<Type, AsyncLazy<OpenDevelop.Extensibility.Editor.TextViewTaggerProvider>>(type, entry));
				throw;
			}
		}

		/// <summary>An external settings provider, in process or in its add-in host, called a Notify* method; raised on any thread.</summary>
		public event Action<Type> ExternalSettingsChanged;

		/// <summary>True when <paramref name="type"/> is an extension's external settings provider.</summary>
		public static bool IsExternalSettingsProvider(Type type)
			=> type != null && typeof(OpenDevelop.Extensibility.Settings.ExternalSettingsProvider).IsAssignableFrom(type) && !type.IsAbstract;

		readonly ConcurrentDictionary<Type, AsyncLazy<OpenDevelop.Extensibility.Hosting.ExternalSettingsHost>> externalSettingsHosts
			= new ConcurrentDictionary<Type, AsyncLazy<OpenDevelop.Extensibility.Hosting.ExternalSettingsHost>>();

		async Task<OpenDevelop.Extensibility.Hosting.ExternalSettingsHost> GetExternalSettingsHostAsync(Type type, CancellationToken cancellationToken)
		{
			var entry = externalSettingsHosts.GetOrAdd(type, t => new AsyncLazy<OpenDevelop.Extensibility.Hosting.ExternalSettingsHost>(async () => {
				var created = new OpenDevelop.Extensibility.Hosting.ExternalSettingsHost((OpenDevelop.Extensibility.Settings.ExternalSettingsProvider)await GetSharedPartAsync(t, CancellationToken.None).ConfigureAwait(false));
				created.Changed += () => ExternalSettingsChanged?.Invoke(t);
				return created;
			}, null));
			try {
				return await entry.GetValueAsync(cancellationToken).ConfigureAwait(false);
			} catch {
				externalSettingsHosts.TryRemove(new KeyValuePair<Type, AsyncLazy<OpenDevelop.Extensibility.Hosting.ExternalSettingsHost>>(type, entry));
				throw;
			}
		}

		/// <summary>The values the external settings provider <paramref name="type"/> reports, in process or in its add-in host.</summary>
		public async Task<IReadOnlyList<OpenDevelop.Extensibility.Hosting.ExternalSettingValue>> ReadExternalSettingsAsync(Type type, CancellationToken cancellationToken)
		{
			if (!IsExternalSettingsProvider(type))
				throw new ArgumentException(type + " is not an extension external settings provider.", nameof(type));
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				using (joinRemoteHostCalls?.Invoke()) {
					ExtensionProcessHost process = await remote.GetProcessAsync().ConfigureAwait(false);
					return await process.ReadExternalSettingsAsync(type.FullName, cancellationToken).ConfigureAwait(false)
						?? Array.Empty<OpenDevelop.Extensibility.Hosting.ExternalSettingValue>();
				}
			}
			var host = await GetExternalSettingsHostAsync(type, cancellationToken).ConfigureAwait(false);
			return await host.ReadAsync(cancellationToken).ConfigureAwait(false);
		}

		/// <summary>Stores changed values through the external settings provider <paramref name="type"/>; those it refused.</summary>
		public async Task<IReadOnlyList<OpenDevelop.Extensibility.Hosting.ExternalSettingWriteResult>> WriteExternalSettingsAsync(Type type, IReadOnlyDictionary<string, string> values, CancellationToken cancellationToken)
		{
			if (!IsExternalSettingsProvider(type))
				throw new ArgumentException(type + " is not an extension external settings provider.", nameof(type));
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				using (joinRemoteHostCalls?.Invoke()) {
					ExtensionProcessHost process = await remote.GetProcessAsync().ConfigureAwait(false);
					return await process.WriteExternalSettingsAsync(type.FullName, values.ToDictionary(p => p.Key, p => p.Value), cancellationToken).ConfigureAwait(false)
						?? Array.Empty<OpenDevelop.Extensibility.Hosting.ExternalSettingWriteResult>();
				}
			}
			var host = await GetExternalSettingsHostAsync(type, cancellationToken).ConfigureAwait(false);
			return await host.WriteAsync(values, cancellationToken).ConfigureAwait(false);
		}

		/// <summary>
		/// Runs action <paramref name="index"/> of the setting in the static property <paramref name="property"/> of
		/// <paramref name="declaringType"/>, in process or in its add-in host. Call it on the UI thread: the client context
		/// is captured before the first wait. Exceptions are the caller's to report.
		/// </summary>
		public async Task InvokeSettingActionAsync(Type declaringType, string property, string categoryId, int index, CancellationToken cancellationToken)
		{
			if (declaringType == null)
				throw new ArgumentNullException(nameof(declaringType));
			IClientContext context = clientContextFactory(null);
			if (startExtensionProcess != null && !RequiresInProcessHosting(declaringType.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(declaringType.Assembly, a => new RemoteExtension(this, a));
				string activeDocument = await context.GetActiveDocumentPathAsync(cancellationToken).ConfigureAwait(false);
				string selectedPath = await context.GetSelectedPathAsync(cancellationToken).ConfigureAwait(false);
				using (joinRemoteHostCalls?.Invoke()) {
					ExtensionProcessHost process = await remote.GetProcessAsync().ConfigureAwait(false);
					await process.InvokeSettingActionAsync(declaringType.FullName, property, categoryId, index, activeDocument, selectedPath, cancellationToken).ConfigureAwait(false);
				}
				return;
			}
			await OpenDevelop.Extensibility.Hosting.SettingActionHost.InvokeAsync(declaringType, property, categoryId, index, context, cancellationToken).ConfigureAwait(false);
		}

		/// <summary>Opens the backing store of the external settings provider <paramref name="type"/>, in process or in its
		/// add-in host. Call it on the UI thread: the client context is captured before the first wait.</summary>
		public async Task OpenExternalBackingStoreAsync(Type type, CancellationToken cancellationToken)
		{
			if (!IsExternalSettingsProvider(type))
				throw new ArgumentException(type + " is not an extension external settings provider.", nameof(type));
			IClientContext context = clientContextFactory(null);
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				string activeDocument = await context.GetActiveDocumentPathAsync(cancellationToken).ConfigureAwait(false);
				string selectedPath = await context.GetSelectedPathAsync(cancellationToken).ConfigureAwait(false);
				using (joinRemoteHostCalls?.Invoke()) {
					ExtensionProcessHost process = await remote.GetProcessAsync().ConfigureAwait(false);
					await process.OpenExternalBackingStoreAsync(type.FullName, activeDocument, selectedPath, cancellationToken).ConfigureAwait(false);
				}
				return;
			}
			var host = await GetExternalSettingsHostAsync(type, cancellationToken).ConfigureAwait(false);
			await host.OpenBackingStoreAsync(context, cancellationToken).ConfigureAwait(false);
		}

		/// <summary>
		/// Runs item action <paramref name="actionIndex"/> of the list <paramref name="settingId"/> of the external settings
		/// provider <paramref name="type"/> on the one item <paramref name="itemListText"/> holds, in process or in its add-in
		/// host. Call it on the UI thread: the client context is captured before the first wait.
		/// </summary>
		public async Task RunExternalItemActionAsync(Type type, string settingId, int actionIndex, string itemListText, CancellationToken cancellationToken)
		{
			if (!IsExternalSettingsProvider(type))
				throw new ArgumentException(type + " is not an extension external settings provider.", nameof(type));
			IClientContext context = clientContextFactory(null);
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				string activeDocument = await context.GetActiveDocumentPathAsync(cancellationToken).ConfigureAwait(false);
				string selectedPath = await context.GetSelectedPathAsync(cancellationToken).ConfigureAwait(false);
				using (joinRemoteHostCalls?.Invoke()) {
					ExtensionProcessHost process = await remote.GetProcessAsync().ConfigureAwait(false);
					await process.RunExternalItemActionAsync(type.FullName, settingId, actionIndex, itemListText, activeDocument, selectedPath, cancellationToken).ConfigureAwait(false);
				}
				return;
			}
			var host = await GetExternalSettingsHostAsync(type, cancellationToken).ConfigureAwait(false);
			await host.RunItemActionAsync(settingId, actionIndex, itemListText, context, cancellationToken).ConfigureAwait(false);
		}

		/// <summary>Whether an item action of an external list setting is available for one item, asked in process or in the add-in host.</summary>
		public async Task<bool> IsExternalItemActionEnabledAsync(Type type, string settingId, int actionIndex, string itemListText, CancellationToken cancellationToken)
		{
			if (!IsExternalSettingsProvider(type))
				throw new ArgumentException(type + " is not an extension external settings provider.", nameof(type));
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				using (joinRemoteHostCalls?.Invoke()) {
					ExtensionProcessHost process = await remote.GetProcessAsync().ConfigureAwait(false);
					return await process.IsExternalItemActionEnabledAsync(type.FullName, settingId, actionIndex, itemListText, cancellationToken).ConfigureAwait(false);
				}
			}
			var host = await GetExternalSettingsHostAsync(type, cancellationToken).ConfigureAwait(false);
			return await host.IsItemActionEnabledAsync(settingId, actionIndex, itemListText, cancellationToken).ConfigureAwait(false);
		}

		/// <summary>True when <paramref name="type"/> is an extension CodeLens provider: an <see cref="ExtensionPart"/> implementing ICodeLensProvider.</summary>
		public static bool IsCodeLensProvider(Type type)
			=> type != null && typeof(OpenDevelop.Extensibility.Editor.ICodeLensProvider).IsAssignableFrom(type) && typeof(ExtensionPart).IsAssignableFrom(type) && !type.IsAbstract;

		readonly ConcurrentDictionary<Type, AsyncLazy<CodeLensHost>> codeLensHosts = new ConcurrentDictionary<Type, AsyncLazy<CodeLensHost>>();

		async Task<CodeLensHost> GetCodeLensHostAsync(Type type, CancellationToken cancellationToken)
		{
			var entry = codeLensHosts.GetOrAdd(type, t => new AsyncLazy<CodeLensHost>(async () => {
				// The type's shared instance, so a provider that is also a text view listener is one object.
				var part = (OpenDevelop.Extensibility.Editor.ICodeLensProvider)await GetSharedPartAsync(t, CancellationToken.None).ConfigureAwait(false);
				return new CodeLensHost(part, () => ExtensionCodeLensProvider.RequestRefresh(t.FullName));
			}, null));
			try {
				return await entry.GetValueAsync(cancellationToken).ConfigureAwait(false);
			} catch {
				codeLensHosts.TryRemove(new KeyValuePair<Type, AsyncLazy<CodeLensHost>>(type, entry));
				throw;
			}
		}

		/// <summary>
		/// The CodeLenses the provider <paramref name="type"/> gives <paramref name="elements"/> of a document, in process or in
		/// the extension's add-in host process; the document's previous lenses of that provider are disposed, except, with
		/// <paramref name="keepOthers"/>, those of the elements not asked for.
		/// </summary>
		public async Task<IReadOnlyList<CodeLensResult>> ProvideCodeLensesAsync(Type type, string filePath, string text, IReadOnlyList<CodeLensElement> elements, CancellationToken cancellationToken, bool keepOthers = false)
		{
			if (!IsCodeLensProvider(type))
				throw new ArgumentException(type + " is not an extension CodeLens provider.", nameof(type));
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				using (joinRemoteHostCalls?.Invoke()) {
					ExtensionProcessHost process = await remote.GetProcessAsync().ConfigureAwait(false);
					return await process.ProvideCodeLensesAsync(type.FullName, filePath, text, elements.ToArray(), cancellationToken, keepOthers).ConfigureAwait(false)
						?? Array.Empty<CodeLensResult>();
				}
			}
			CodeLensHost host = await GetCodeLensHostAsync(type, cancellationToken).ConfigureAwait(false);
			return await host.ProvideAsync(filePath, text, elements, cancellationToken, keepOthers).ConfigureAwait(false);
		}

		/// <summary>Runs the lens <paramref name="lensId"/> of the provider <paramref name="type"/>, or an item of its menu; false when it is gone.</summary>
		public async Task<bool> ExecuteCodeLensAsync(Type type, int lensId, CancellationToken cancellationToken, int menuItem = -1)
		{
			if (!IsCodeLensProvider(type))
				throw new ArgumentException(type + " is not an extension CodeLens provider.", nameof(type));
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				using (joinRemoteHostCalls?.Invoke()) {
					ExtensionProcessHost process = await remote.GetProcessAsync().ConfigureAwait(false);
					return await process.ExecuteCodeLensAsync(type.FullName, lensId, cancellationToken, menuItem).ConfigureAwait(false);
				}
			}
			CodeLensHost host = await GetCodeLensHostAsync(type, cancellationToken).ConfigureAwait(false);
			return await host.ExecuteAsync(lensId, cancellationToken, menuItem).ConfigureAwait(false);
		}

		/// <summary>The document closed: the provider's lenses of it are disposed (a provider never asked has none).</summary>
		public async Task ReleaseCodeLensesAsync(Type type, string filePath)
		{
			if (!IsCodeLensProvider(type))
				throw new ArgumentException(type + " is not an extension CodeLens provider.", nameof(type));
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				if (!remotes.TryGetValue(type.Assembly, out RemoteExtension remote))
					return;
				using (joinRemoteHostCalls?.Invoke()) {
					ExtensionProcessHost process = await remote.GetProcessAsync().ConfigureAwait(false);
					await process.ReleaseCodeLensesAsync(type.FullName, filePath, CancellationToken.None).ConfigureAwait(false);
				}
				return;
			}
			// A host whose creation failed was removed, so a completed one here was created.
			if (codeLensHosts.TryGetValue(type, out var entry) && entry.IsValueFactoryCompleted)
				(await entry.GetValueAsync(CancellationToken.None).ConfigureAwait(false)).Release(filePath);
		}

		readonly ConcurrentDictionary<Type, AsyncLazy<IDisposable>> textViewListeners = new ConcurrentDictionary<Type, AsyncLazy<IDisposable>>();

		// One in-process instance per part type, as in VisualStudio.Extensibility: a margin provider that is also a text view
		// listener creates its margins and hears about their views on the same object. Created and initialized once.
		readonly ConcurrentDictionary<Type, AsyncLazy<ExtensionPart>> sharedParts = new ConcurrentDictionary<Type, AsyncLazy<ExtensionPart>>();

		async Task<ExtensionPart> GetSharedPartAsync(Type type, CancellationToken cancellationToken)
		{
			var entry = sharedParts.GetOrAdd(type, t => new AsyncLazy<ExtensionPart>(async () => {
				IServiceProvider provider = providers.GetOrAdd(t.Assembly, a => new Lazy<IServiceProvider>(() => BuildProvider(a))).Value;
				var part = (ExtensionPart)ActivatorUtilities.CreateInstance(provider, t);
				ExtensibilityHosting.AttachPart(part, extensibility);
				await part.InitializeAsync(CancellationToken.None).ConfigureAwait(false);
				return part;
			}, null));
			try {
				return await entry.GetValueAsync(cancellationToken).ConfigureAwait(false);
			} catch (Exception ex) when (!(ex is OperationCanceledException && cancellationToken.IsCancellationRequested)) {
				// A failed creation or initialization is retried on the next use; a caller that stopped waiting is not one.
				sharedParts.TryRemove(new KeyValuePair<Type, AsyncLazy<ExtensionPart>>(type, entry));
				throw;
			}
		}

		/// <summary>
		/// Creates the contributed text view listener <paramref name="type"/> once, in process or in the extension's add-in
		/// host process, and starts telling it about text views; activating it again does nothing.
		/// </summary>
		public async Task ActivateTextViewListenerAsync(Type type, CancellationToken cancellationToken)
		{
			if (!ExtensibilityHosting.IsActivatedAtStartup(type))
				throw new ArgumentException(type + " is not an extension text view listener or language server provider.", nameof(type));
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				using (joinRemoteHostCalls?.Invoke())
					await remote.ActivateTextViewListenerAsync(type.FullName, cancellationToken).ConfigureAwait(false);
				return;
			}
			var entry = textViewListeners.GetOrAdd(type, t => new AsyncLazy<IDisposable>(async () => {
				ExtensionPart listener = await GetSharedPartAsync(t, CancellationToken.None).ConfigureAwait(false);
				if (InMemoryLanguageServers.Enabled && listener is OpenDevelop.Extensibility.Languages.LanguageServerProvider provider)
					return await InMemoryLanguageServers.StartAsync(provider, host, CancellationToken.None).ConfigureAwait(false);
				return await ExtensibilityHosting.ActivateTextViewListenerAsync(listener, CancellationToken.None).ConfigureAwait(false);
			}, null));
			try {
				await entry.GetValueAsync(cancellationToken).ConfigureAwait(false);
			} catch {
				textViewListeners.TryRemove(new KeyValuePair<Type, AsyncLazy<IDisposable>>(type, entry));
				throw;
			}
		}

		/// <summary>True when <paramref name="type"/> is an extension custom tool.</summary>
		public static bool IsCustomTool(Type type)
			=> type != null && typeof(OpenDevelop.Extensibility.Workspaces.CustomTool).IsAssignableFrom(type) && !type.IsAbstract;

		readonly ConcurrentDictionary<Type, AsyncLazy<OpenDevelop.Extensibility.Workspaces.CustomTool>> customTools = new ConcurrentDictionary<Type, AsyncLazy<OpenDevelop.Extensibility.Workspaces.CustomTool>>();

		/// <summary>
		/// Runs the custom tool <paramref name="type"/> on one input, in process (one instance, initialized once) or in the
		/// extension's add-in host process, and returns its validated output.
		/// </summary>
		public async Task<OpenDevelop.Extensibility.Workspaces.CustomToolOutput> RunCustomToolAsync(Type type, OpenDevelop.Extensibility.Workspaces.CustomToolInput input, CancellationToken cancellationToken)
		{
			if (!IsCustomTool(type))
				throw new ArgumentException(type + " is not an extension custom tool.", nameof(type));
			if (input == null)
				throw new ArgumentNullException(nameof(input));
			OpenDevelop.Extensibility.Workspaces.CustomToolOutput output;
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				using (joinRemoteHostCalls?.Invoke()) {
					ExtensionProcessHost process = await remote.GetProcessAsync().ConfigureAwait(false);
					output = await process.RunCustomToolAsync(type.FullName, input, cancellationToken).ConfigureAwait(false);
				}
			} else {
				var entry = customTools.GetOrAdd(type, t => new AsyncLazy<OpenDevelop.Extensibility.Workspaces.CustomTool>(() => CreateCustomToolAsync(t), null));
				OpenDevelop.Extensibility.Workspaces.CustomTool tool;
				try {
					tool = await entry.GetValueAsync().ConfigureAwait(false);
				} catch {
					// A failed creation or initialization is retried on the next run.
					customTools.TryRemove(new System.Collections.Generic.KeyValuePair<Type, AsyncLazy<OpenDevelop.Extensibility.Workspaces.CustomTool>>(type, entry));
					throw;
				}
				output = await tool.GenerateAsync(input, cancellationToken).ConfigureAwait(false);
			}
			if (output == null)
				throw new InvalidOperationException(type.FullName + " returned no output.");
			output.Validate();
			return output;
		}

		async Task<OpenDevelop.Extensibility.Workspaces.CustomTool> CreateCustomToolAsync(Type type)
		{
			IServiceProvider provider = providers.GetOrAdd(type.Assembly, a => new Lazy<IServiceProvider>(() => BuildProvider(a))).Value;
			var tool = (OpenDevelop.Extensibility.Workspaces.CustomTool)ActivatorUtilities.CreateInstance(provider, type);
			ExtensibilityHosting.AttachPart(tool, extensibility);
			await tool.InitializeAsync(CancellationToken.None).ConfigureAwait(false);
			return tool;
		}

		/// <summary>
		/// Returns the command for <paramref name="type"/>, or null when it is not an extension <see cref="Command"/>.
		/// </summary>
		public ExtensionCommandAdapter Create(Type type)
		{
			if (type == null)
				throw new ArgumentNullException(nameof(type));
			// A text view listener's or language server provider's startup codon activates it (once); it is not a command.
			if (ExtensibilityHosting.IsActivatedAtStartup(type))
				return new ExtensionCommandAdapter(type, null, clientContextFactory, runInBackground, reportError,
					(context, cancellationToken) => ActivateTextViewListenerAsync(type, cancellationToken));
			if (!IsCommand(type))
				return null;
			// The configuration is read the way the manifest generator reads it, without running a constructor.
			bool disableDuringExecution = ((Command)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type)).CommandConfiguration?.DisableDuringExecution == true;
			if (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)) {
				RemoteExtension remote = remotes.GetOrAdd(type.Assembly, a => new RemoteExtension(this, a));
				return new ExtensionCommandAdapter(type, null, clientContextFactory, runInBackground, reportError,
					(context, cancellationToken) => remote.ExecuteAsync(type.FullName, context, cancellationToken)) { DisableDuringExecution = disableDuringExecution };
			}
			var (command, initialization) = InProcessCommand(type);
			ActivateExtension(type.Assembly);
			return new ExtensionCommandAdapter(type, command, clientContextFactory, runInBackground, reportError, async (context, cancellationToken) => {
				await initialization.GetValueAsync().ConfigureAwait(false);
				cancellationToken.ThrowIfCancellationRequested();
				await command.ExecuteCommandAsync(context, cancellationToken).ConfigureAwait(false);
			}) { DisableDuringExecution = disableDuringExecution };
		}

		/// <summary>
		/// Loads the in-process extension that contributes <paramref name="type"/>, as <see cref="Create"/> does for its first
		/// command: a menu calls it when it first shows the command's item (its state condition), which creates the command
		/// only when clicked, so a command that sets its own state (<see cref="Command.SetEnabledState"/>) has done so before
		/// then. Nothing happens for a type that is not a command or whose extension runs in an add-in host process.
		/// </summary>
		public void ActivateInProcess(Type type)
		{
			if (type == null || !IsCommand(type) || (startExtensionProcess != null && !RequiresInProcessHosting(type.Assembly)))
				return;
			try {
				InProcessCommand(type);
			} catch (Exception ex) {
				reportError(ex);
				return;
			}
			ActivateExtension(type.Assembly);
		}

		/// <summary>
		/// The first command asked for loads the extension; as VS does then, every command it contributes is created and
		/// initialized, so a command that sets its own state (one a menu item creates only when clicked) has done so.
		/// </summary>
		void ActivateExtension(Assembly assembly)
		{
			if (!activatedAssemblies.TryAdd(assembly, true))
				return;
			foreach (Type other in ContributedCommands(assembly)) {
				try {
					InProcessCommand(other);
				} catch (Exception ex) {
					// One command that cannot be created must not keep the one asked for from its menu.
					reportError(ex);
				}
			}
		}

		(Command Command, AsyncLazy<bool> Initialization) InProcessCommand(Type type)
			=> inProcessCommands.GetOrAdd(type, t => new Lazy<(Command, AsyncLazy<bool>)>(() => CreateInProcessCommand(t))).Value;

		/// <summary>
		/// The types of an extension assembly that load. A type that needs an assembly the application does not ship (a Keystone
		/// Shell product leaves out Roslyn and MSBuild) must not keep the extension's other types from being found.
		/// </summary>
		static Type[] LoadableTypes(Assembly assembly) => loadableTypes.GetValue(assembly, FindLoadableTypes);

		// Weak, for add-ins that are unloaded: the host's own assemblies are asked for many times.
		static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Assembly, Type[]> loadableTypes = new();

		static Type[] FindLoadableTypes(Assembly assembly)
		{
			try {
				return assembly.GetTypes();
			} catch (ReflectionTypeLoadException ex) {
				ICSharpCode.Core.LoggingService.Info("Some types of " + assembly.GetName().Name + " do not load: "
					+ string.Join(" ", ex.LoaderExceptions.Where(e => e != null).Select(e => e.Message).Distinct().Take(3)));
				return ex.Types.Where(t => t != null).ToArray();
			}
		}

		/// <summary>The [Contribution] commands of an extension assembly.</summary>
		static IEnumerable<Type> ContributedCommands(Assembly assembly)
		{
			return LoadableTypes(assembly).Where(t => IsCommand(t) && t.IsDefined(typeof(ContributionAttribute), false));
		}

		/// <summary>
		/// Creates the one instance of an in-process command, shared by every menu, toolbar and shortcut that shows it (as
		/// VS has one per command), and starts its <see cref="ExtensionPart.InitializeAsync"/> at once rather than on its first
		/// run, so a command can set its state there (<see cref="Command.SetEnabledState"/>) before it is first used.
		/// </summary>
		(Command, AsyncLazy<bool>) CreateInProcessCommand(Type type)
		{
			IServiceProvider provider = providers.GetOrAdd(type.Assembly, a => new Lazy<IServiceProvider>(() => BuildProvider(a))).Value;
			var command = (Command)ActivatorUtilities.CreateInstance(provider, type);
			ExtensibilityHosting.AttachPart(command, extensibility);
			// No JoinableTaskFactory: initialization runs on the thread pool and never needs the UI thread.
			var initialization = new AsyncLazy<bool>(async () => {
				await command.InitializeAsync(CancellationToken.None).ConfigureAwait(false);
				return true;
			}, null);
			// A failure is reported now; each run awaits the same result and reports it again.
			_ = Task.Run(() => initialization.GetValueAsync()).ContinueWith(t => reportError(t.Exception!.GetBaseException()),
				CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
			return (command, initialization);
		}

		static Type ExtensionType(Assembly assembly)
		{
			var extensionTypes = LoadableTypes(assembly).Where(t => typeof(Extension).IsAssignableFrom(t) && !t.IsAbstract).ToArray();
			if (extensionTypes.Length != 1)
				throw new InvalidOperationException($"Extension assembly '{assembly.GetName().Name}' must contain exactly one class deriving from {typeof(Extension).FullName}; found {extensionTypes.Length}.");
			return extensionTypes[0];
		}

		// Read like the manifest generator reads it: from an uninitialized instance, so deciding where to run the
		// extension runs none of its code in the IDE.
		static bool RequiresInProcessHosting(Assembly assembly)
			=> IsIn(debuggedAddIns, assembly.Location)
				|| ((Extension)RuntimeHelpers.GetUninitializedObject(ExtensionType(assembly))).ExtensionConfiguration?.RequiresInProcessHosting == true;

		// F5 on an add-in project debugs a second IDE that gets the add-in with -addindir. The debugger is attached to that IDE
		// only, so breakpoints in the add-in are hit only when it runs there and not in the add-in host. Read once: where an
		// extension runs must not change when the debugger is detached.
		static readonly string[] debuggedAddIns = System.Diagnostics.Debugger.IsAttached ? AddInDirectories(Environment.GetCommandLineArgs()) : Array.Empty<string>();

		/// <summary>The folders of the arguments <c>-addindir:folder</c>.</summary>
		internal static string[] AddInDirectories(IEnumerable<string> arguments)
		{
			const string option = "addindir:";
			return arguments.Where(a => a.Length > option.Length + 1 && a[0] is ('-' or '/') && a.IndexOf(option, StringComparison.OrdinalIgnoreCase) == 1)
				.Select(a => Path.GetFullPath(a.Substring(option.Length + 1).Trim('"'))).ToArray();
		}

		/// <summary>Whether the file is in one of the folders or below it.</summary>
		internal static bool IsIn(IEnumerable<string> directories, string file)
			=> !string.IsNullOrEmpty(file) && directories.Any(d => file.StartsWith(Path.TrimEndingDirectorySeparator(d) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

		IServiceProvider BuildProvider(Assembly assembly)
		{
			var extension = (Extension)Activator.CreateInstance(ExtensionType(assembly));
			var services = new ServiceCollection();
			services.AddSingleton(extensibility);
			ExtensibilityHosting.InitializeServices(extension, services);
			IServiceProvider provider = services.BuildServiceProvider();
			lock (runningExtensions) {
				if (shutDown)
					return provider; // loaded while the IDE exits: there is nothing left to start for
				runningExtensions.Add(extension);
			}
			_ = ExtensibilityHosting.StartExtensionAsync(extension, provider).ContinueWith(t => reportError(t.Exception!.GetBaseException()),
				CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
			return provider;
		}

		// The in-process extensions started so far, in order.
		readonly List<Extension> runningExtensions = new List<Extension>();
		bool shutDown;

		/// <summary>
		/// The IDE exits: every in-process extension's <c>ShutdownToken</c> is cancelled, then each is disposed, the last
		/// started first. Their parts are left to the process's end, since the workbench may still hold some. An extension in
		/// its own process is shut down there when the IDE disconnects.
		/// </summary>
		public void ShutDown()
		{
			Extension[] extensions;
			lock (runningExtensions) {
				if (shutDown)
					return;
				shutDown = true;
				extensions = runningExtensions.AsEnumerable().Reverse().ToArray();
			}
			foreach (Extension extension in extensions)
				Guard(() => ExtensibilityHosting.SignalShutdown(extension));
			foreach (Extension extension in extensions)
				Guard(extension.Dispose);

			// Logged, not shown: the IDE is on its way out, and one extension must not keep the others from ending.
			static void Guard(Action action)
			{
				try {
					action();
				} catch (Exception ex) {
					ICSharpCode.Core.LoggingService.Warn("An extension failed to shut down: " + ex);
				}
			}
		}

		/// <summary>
		/// The add-in host process of one extension assembly: started on the first command, started again on the next
		/// command after it exits or crashes.
		/// </summary>
		sealed class RemoteExtension
		{
			readonly ExtensionCommandFactory factory;
			readonly Assembly assembly;
			readonly object gate = new object();
			Task<ExtensionProcessHost> process;

			public RemoteExtension(ExtensionCommandFactory factory, Assembly assembly)
			{
				this.factory = factory;
				this.assembly = assembly;
			}

			public Task<ExtensionProcessHost> GetProcessAsync()
			{
				lock (gate) {
					bool usable = process != null && !process.IsFaulted && !process.IsCanceled
						&& !(process.IsCompletedSuccessfully && process.Result.Completion.IsCompleted);
					if (!usable) {
						if (process is { IsCompletedSuccessfully: true })
							process.Result.Dispose();
						process = StartAsync();
					}
					return process;
				}
			}

			/// <summary>How many times in a row a process that held listeners is started again after ending quickly.</summary>
			public const int MaxListenerRestarts = 3;

			// The text view listeners activated in this extension's process: a lost process takes them with it, so a new
			// process is started for them at once and each is activated again.
			readonly HashSet<string> listeners = new HashSet<string>(StringComparer.Ordinal);
			int listenerRestarts;

			public async Task ActivateTextViewListenerAsync(string listenerType, CancellationToken cancellationToken)
			{
				lock (gate)
					listeners.Add(listenerType);
				ExtensionProcessHost process = await GetProcessAsync().ConfigureAwait(false);
				await process.ActivateTextViewListenerAsync(listenerType, cancellationToken).ConfigureAwait(false);
			}

			// The commands an anchor added live in the process: when it ends, its anchors show none until a new one adds them.
			async Task ClearDynamicCommandsWhenLostAsync(ExtensionProcessHost started)
			{
				try {
					await started.Completion.ConfigureAwait(false);
				} catch {
				}
				foreach (Type anchor in ExtensibilityHosting.DynamicCommandAnchorTypes(assembly))
					ExtensionDynamicCommands.Set(anchor.FullName, Array.Empty<DynamicCommandInfo>());
			}

			async Task RestartListenersWhenLostAsync(ExtensionProcessHost started)
			{
				var uptime = System.Diagnostics.Stopwatch.StartNew();
				try {
					await started.Completion.ConfigureAwait(false);
				} catch {
					// A crash faults the completion; either way the process is gone.
				}
				string[] types;
				lock (gate) {
					if (started.EndedOnPurpose || listeners.Count == 0)
						return;
					listenerRestarts = uptime.Elapsed >= TimeSpan.FromSeconds(30) ? 1 : listenerRestarts + 1;
					if (listenerRestarts > MaxListenerRestarts) {
						factory.reportError(new InvalidOperationException("The add-in host of " + assembly.GetName().Name
							+ " ended " + listenerRestarts + " times in a row; its text view listeners stay inactive."));
						return;
					}
					types = listeners.ToArray();
				}
				ICSharpCode.Core.LoggingService.Warn("The add-in host of " + assembly.GetName().Name + " ended; activating its text view listeners again.");
				foreach (string type in types) {
					try {
						ExtensionProcessHost process = await GetProcessAsync().ConfigureAwait(false);
						await process.ActivateTextViewListenerAsync(type, CancellationToken.None).ConfigureAwait(false);
					} catch (Exception ex) {
						factory.reportError(ex);
					}
				}
			}

			async Task<ExtensionProcessHost> StartAsync()
			{
				ExtensionProcessHost started = await factory.startExtensionProcess(assembly, factory.host, CancellationToken.None).ConfigureAwait(false);
				_ = RestartListenersWhenLostAsync(started);
				_ = ClearDynamicCommandsWhenLostAsync(started);
				started.ExternalSettingsChanged += typeName => {
					if (assembly.GetType(typeName, throwOnError: false) is { } providerType)
						factory.ExternalSettingsChanged?.Invoke(providerType);
				};
				// A dialog's data context is mirrored like a tool window's; the dialog's end releases it. Bindings need the
				// main thread, so without postToMainThread the connection shows no dialogs.
				if (factory.postToMainThread != null)
					started.DialogDataContextFactory = content => {
						var dataContext = new RemoteDataContext(started, content, factory.postToMainThread, factory.reportError);
						return (dataContext.Object, dataContext);
					};
				return started;
			}

			public async Task ExecuteDynamicAsync(string anchorType, string id, IClientContext context)
			{
				string activeDocument = await context.GetActiveDocumentPathAsync(CancellationToken.None).ConfigureAwait(false);
				string selectedPath = await context.GetSelectedPathAsync(CancellationToken.None).ConfigureAwait(false);
				using (factory.joinRemoteHostCalls?.Invoke()) {
					ExtensionProcessHost host = await GetProcessAsync().ConfigureAwait(false);
					await host.ExecuteDynamicCommandAsync(anchorType, id, activeDocument, selectedPath, CancellationToken.None).ConfigureAwait(false);
				}
			}

			public async Task ExecuteAsync(string commandType, IClientContext context, CancellationToken cancellationToken)
			{
				string activeDocument = await context.GetActiveDocumentPathAsync(CancellationToken.None).ConfigureAwait(false);
				string selectedPath = await context.GetSelectedPathAsync(CancellationToken.None).ConfigureAwait(false);
				using (factory.joinRemoteHostCalls?.Invoke()) {
					ExtensionProcessHost host = await GetProcessAsync().ConfigureAwait(false);
					// The process is kept either way; only the command is not run any more.
					cancellationToken.ThrowIfCancellationRequested();
					await host.ExecuteCommandAsync(commandType, activeDocument, selectedPath, cancellationToken).ConfigureAwait(false);
				}
			}
		}
	}

	/// <summary>
	/// The AddInTree side of an extension <see cref="Command"/>: a WPF command whose execution captures the client
	/// context and runs the command off the UI thread, in process or in the extension's add-in host process.
	/// </summary>
#pragma warning disable OD0001 // The IDE's own AddIn tree: the generated manifests are read through it.
	public sealed class ExtensionCommandAdapter : ICSharpCode.Core.ICheckableMenuCommand, System.ComponentModel.INotifyPropertyChanged
#pragma warning restore OD0001
	{
		readonly Func<object, IClientContext> clientContextFactory;
		readonly Func<Func<Task>, Task> runInBackground;
		readonly Action<Exception> reportError;
		readonly Func<IClientContext, CancellationToken, Task> execute;

		internal ExtensionCommandAdapter(Type commandType, Command command, Func<object, IClientContext> clientContextFactory, Func<Func<Task>, Task> runInBackground, Action<Exception> reportError,
			Func<IClientContext, CancellationToken, Task> execute)
		{
			this.CommandType = commandType;
			this.Command = command;
			this.clientContextFactory = clientContextFactory;
			this.runInBackground = runInBackground;
			this.reportError = reportError;
			this.execute = execute;
			if (commandType != null)
				ExtensionCommandStates.Changed += OnStateChanged;
		}

		/// <summary>
		/// Whether the command is checked: the last <c>ToggleCommand.IsChecked</c> it set (false until then). Toolbar check
		/// boxes bind to it; menu check boxes listen to <see cref="ICSharpCode.Core.ICheckableMenuCommand.IsCheckedChanged"/>.
		/// </summary>
		public bool IsChecked => CommandType != null && ExtensionCommandStates.Get(CommandType.FullName, OpenDevelop.Extensibility.Hosting.CommandState.Checked) == true;

		bool ICSharpCode.Core.ICheckableMenuCommand.IsChecked(object parameter)
			=> Command is MainThreadToggleCommand toggle ? toggle.GetIsChecked(parameter) : IsChecked;

		public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;

		// A weak event, as ICheckableMenuCommand asks: a menu check box keeps its own handler alive.
		readonly System.Collections.Generic.List<WeakReference<EventHandler>> isCheckedChanged = new System.Collections.Generic.List<WeakReference<EventHandler>>();

		event EventHandler ICSharpCode.Core.ICheckableMenuCommand.IsCheckedChanged {
			add {
				lock (isCheckedChanged) {
					isCheckedChanged.RemoveAll(r => !r.TryGetTarget(out _));
					isCheckedChanged.Add(new WeakReference<EventHandler>(value));
				}
			}
			remove {
				lock (isCheckedChanged)
					isCheckedChanged.RemoveAll(r => !r.TryGetTarget(out EventHandler h) || h == value);
			}
		}

		void OnStateChanged(string commandType)
		{
			if (!string.Equals(commandType, CommandType.FullName, StringComparison.Ordinal))
				return;
			EventHandler[] handlers;
			lock (isCheckedChanged)
				handlers = isCheckedChanged.Select(r => r.TryGetTarget(out EventHandler h) ? h : null).Where(h => h != null).ToArray();
			foreach (EventHandler handler in handlers)
				handler(this, EventArgs.Empty);
			PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsChecked)));
		}

		/// <summary>The extension command's type.</summary>
		public Type CommandType { get; }

		/// <summary>
		/// The extension command this adapter runs in process; null when it runs in an add-in host process, or when the
		/// adapter activates a text view listener.
		/// </summary>
		public Command Command { get; }

		public bool IsOutOfProcess => Command == null;

		/// <summary>Whether the command's configuration sets <c>DisableDuringExecution</c>.</summary>
		public bool DisableDuringExecution { get; init; }

		int running;

		/// <summary>Whether a run is in progress (counted only for a command that is disabled during execution).</summary>
		public bool IsRunning => Volatile.Read(ref running) != 0;

		// Menus and toolbars ask CanExecute when they update their status; nothing raises this event.
		event EventHandler System.Windows.Input.ICommand.CanExecuteChanged { add { } remove { } }

		public bool CanExecute(object parameter) => !(DisableDuringExecution && IsRunning);

		public void Execute(object parameter) => _ = ExecuteAsync(parameter);

		/// <summary>
		/// Runs the command once. Exceptions are reported, not thrown, as they would be from a menu click.
		/// </summary>
		/// <param name="parameter">The menu's caller (the Solution Explorer node, the text editor, ...), or null.</param>
		/// <param name="cancellationToken">
		/// Cancels the run, also while its extension is still starting. A run that ends because of it is not an error.
		/// </param>
		public Task ExecuteAsync(object parameter = null, CancellationToken cancellationToken = default)
		{
			// A command disabled during execution ignores an invocation (a shortcut, say) while its previous run is going.
			if (DisableDuringExecution && Interlocked.CompareExchange(ref running, 1, 0) != 0)
				return Task.CompletedTask;
			IClientContext context;
			try {
				context = clientContextFactory(parameter);
			} catch {
				if (DisableDuringExecution)
					Volatile.Write(ref running, 0);
				throw;
			}
			return runInBackground(async () => {
				try {
					await execute(context, cancellationToken).ConfigureAwait(false);
				} catch (Exception ex) when (cancellationToken.IsCancellationRequested) {
					// Over the RPC a cancellation can also arrive as a failed call, hence any exception.
					ICSharpCode.Core.LoggingService.Info("The command " + CommandType + " was cancelled: " + ex.Message);
				} catch (Exception ex) {
					reportError(ex);
				} finally {
					if (DisableDuringExecution)
						Volatile.Write(ref running, 0);
				}
			});
		}
	}
}
