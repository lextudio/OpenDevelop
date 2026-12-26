using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Hosting;

namespace OpenDevelop.Extensibility.Remoting
{
	/// <summary>
	/// The IDE's handle on one add-in host process: starts it for an extension assembly, connects it to the IDE's
	/// <see cref="IExtensibilityHost"/> over a named pipe, and runs the extension's commands there. A crash of the
	/// process ends <see cref="Completion"/> and fails pending calls; it does not take the IDE with it.
	/// A platform that cannot start processes connects a host of its own with <see cref="Connect"/>.
	/// </summary>
	public sealed class ExtensionProcessHost : IDisposable
	{
		readonly IDisposable? owner;
		readonly ExtensibilityHostServer server;

		ExtensionProcessHost(ExtensibilityHostServer server, IDisposable? owner, int processId)
		{
			this.server = server;
			this.owner = owner;
			ProcessId = processId;
		}

		/// <summary>Uses a host that is already running and speaks the protocol of <see cref="ExtensionProcess.RunAsync"/>.</summary>
		/// <param name="stream">The channel to the host, in both directions; closed when this is disposed.</param>
		/// <param name="owner">Ends the host; disposed after the channel was closed. The host may also end by itself then.</param>
		/// <param name="processId">The host's process, or 0 when it is not one.</param>
		public static ExtensionProcessHost Connect(Stream stream, IExtensibilityHost host, IDisposable? owner = null, int processId = 0)
			=> new ExtensionProcessHost(ExtensibilityHostServer.Start(host, stream), owner, processId);

		/// <summary>The <c>dotnet</c> muxer of the runtime this process runs on, which starts the add-in host.</summary>
		public static string DotnetOfRunningRuntime()
		{
			// <root>/shared/Microsoft.NETCore.App/<version>/
			string runtimeDirectory = System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory();
			string root = Path.GetFullPath(Path.Combine(runtimeDirectory, "..", "..", ".."));
			string dotnet = Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
			if (!File.Exists(dotnet))
				throw new FileNotFoundException("No dotnet host next to the running runtime " + runtimeDirectory, dotnet);
			return dotnet;
		}

		/// <param name="dotnet">The <c>dotnet</c> muxer that runs the add-in host (see <see cref="DotnetOfRunningRuntime"/>).</param>
		/// <param name="hostAssembly">OpenDevelop.Extensibility.AddInHost.dll.</param>
		/// <param name="extensionAssembly">The full path of the extension assembly to load.</param>
		public static async Task<ExtensionProcessHost> StartAsync(string dotnet, string hostAssembly, string extensionAssembly, IExtensibilityHost host, CancellationToken cancellationToken)
		{
			ArgumentException.ThrowIfNullOrEmpty(dotnet);
			ArgumentException.ThrowIfNullOrEmpty(hostAssembly);
			ArgumentException.ThrowIfNullOrEmpty(extensionAssembly);
			ArgumentNullException.ThrowIfNull(host);
			// Short: on Unix the name becomes a socket path in the temporary folder, limited to about 100 characters.
			string pipeName = "od-ext-" + Guid.NewGuid().ToString("N")[..16];
			var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
			Process? process = null;
			try {
				// Without CreateNoWindow Windows opens a console window for it, since the IDE has no console to share.
				var startInfo = new ProcessStartInfo(dotnet) { UseShellExecute = false, CreateNoWindow = true };
				startInfo.ArgumentList.Add("exec");
				startInfo.ArgumentList.Add(hostAssembly);
				startInfo.ArgumentList.Add("--pipe");
				startInfo.ArgumentList.Add(pipeName);
				startInfo.ArgumentList.Add("--assembly");
				startInfo.ArgumentList.Add(extensionAssembly);
				process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start " + hostAssembly);
				process.EnableRaisingEvents = true;

				// Stop waiting when the process exits before it connects (a bad assembly path, a missing runtime).
				using var exited = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
				Process started = process;
				// Unsubscribed before the token source is disposed: the process may exit long after the wait.
				EventHandler onExited = (_, _) => exited.Cancel();
				started.Exited += onExited;
				try {
					if (started.HasExited)
						exited.Cancel();
					await pipe.WaitForConnectionAsync(exited.Token).ConfigureAwait(false);
				} catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
					started.WaitForExit();
					throw new InvalidOperationException($"The add-in host exited with code {started.ExitCode} before it connected.");
				} finally {
					started.Exited -= onExited;
				}
				return Connect(pipe, host, new ProcessOwner(started), started.Id);
			} catch {
				pipe.Dispose();
				if (process is { HasExited: false })
					process.Kill(entireProcessTree: true);
				process?.Dispose();
				throw;
			}
		}

		/// <summary>The host's process, or 0 when it is not one.</summary>
		public int ProcessId { get; }

		/// <summary>Completes when the process disconnects (it exited, crashed, or was disposed).</summary>
		public Task Completion => server.Completion;

		/// <inheritdoc cref="IExtensionProcessRpc.ActivateTextViewListenerAsync"/>
		public Task ActivateTextViewListenerAsync(string listenerType, CancellationToken cancellationToken)
			=> server.ActivateTextViewListenerAsync(listenerType, cancellationToken);

		/// <inheritdoc cref="ExtensibilityHostServer.RunCustomToolAsync"/>
		public Task<Workspaces.CustomToolOutput> RunCustomToolAsync(string customToolType, Workspaces.CustomToolInput input, CancellationToken cancellationToken)
			=> server.RunCustomToolAsync(customToolType, input, cancellationToken);

		/// <inheritdoc cref="ExtensibilityHostServer.LaunchProjectWithAsync"/>
		public Task<bool> LaunchProjectWithAsync(string launcherType, Workspaces.ProjectLaunchContext context, CancellationToken cancellationToken)
			=> server.LaunchProjectWithAsync(launcherType, context, cancellationToken);

		/// <inheritdoc cref="ExtensibilityHostServer.DiscoverTestsWithAsync"/>
		public Task<IReadOnlyList<Testing.TestItem>> DiscoverTestsWithAsync(string providerType, string projectPath, CancellationToken cancellationToken)
			=> server.DiscoverTestsWithAsync(providerType, projectPath, cancellationToken);

		/// <inheritdoc cref="ExtensibilityHostServer.RunTestsWithAsync"/>
		public Task RunTestsWithAsync(string providerType, string runId, string projectPath, IReadOnlyList<string> testIds, bool debug, CancellationToken cancellationToken)
			=> server.RunTestsWithAsync(providerType, runId, projectPath, testIds, debug, cancellationToken);

		/// <inheritdoc cref="ExtensibilityHostServer.LaunchDebugConfigurationWithAsync"/>
		public Task LaunchDebugConfigurationWithAsync(string providerType, Shell.DebugConfigurationContext context, CancellationToken cancellationToken)
			=> server.LaunchDebugConfigurationWithAsync(providerType, context, cancellationToken);

		/// <inheritdoc cref="ExtensibilityHostServer.StartFileWithAsync"/>
		public Task StartFileWithAsync(string runnerType, Shell.FileRunContext context, CancellationToken cancellationToken)
			=> server.StartFileWithAsync(runnerType, context, cancellationToken);

		/// <inheritdoc cref="ExtensibilityHostServer.ExecuteCommandAsync"/>
		public Task ExecuteCommandAsync(string commandType, string? activeDocumentPath, string? selectedPath, CancellationToken cancellationToken)
			=> server.ExecuteCommandAsync(commandType, activeDocumentPath, selectedPath, cancellationToken);

		/// <inheritdoc cref="ExtensibilityHostServer.ExecuteDynamicCommandAsync"/>
		public Task ExecuteDynamicCommandAsync(string anchorType, string id, string? activeDocumentPath, string? selectedPath, CancellationToken cancellationToken)
			=> server.ExecuteDynamicCommandAsync(anchorType, id, activeDocumentPath, selectedPath, cancellationToken);

		/// <inheritdoc cref="ExtensibilityHostServer.DataContextChanged"/>
		public event Action<int, int, string, RemoteValue>? DataContextChanged {
			add => server.DataContextChanged += value;
			remove => server.DataContextChanged -= value;
		}

		/// <inheritdoc cref="ExtensibilityHostServer.DataContextCollectionChanged"/>
		public event Action<int, int, RemoteCollectionChange>? DataContextCollectionChanged {
			add => server.DataContextCollectionChanged += value;
			remove => server.DataContextCollectionChanged -= value;
		}

		/// <inheritdoc cref="ExtensibilityHostServer.DialogDataContextFactory"/>
		public Func<RemoteToolWindowContent, (object DataContext, IDisposable Lifetime)>? DialogDataContextFactory {
			get => server.DialogDataContextFactory;
			set => server.DialogDataContextFactory = value;
		}

		/// <inheritdoc cref="ExtensibilityHostServer.DataContextCommandChanged"/>
		public event Action<int, int, string, bool>? DataContextCommandChanged {
			add => server.DataContextCommandChanged += value;
			remove => server.DataContextCommandChanged -= value;
		}

		public Task<RemoteToolWindowContent> CreateToolWindowAsync(string toolWindowType, CancellationToken cancellationToken)
			=> server.CreateToolWindowAsync(toolWindowType, cancellationToken);

		public Task<RemoteToolWindowContent> CreateTextViewMarginAsync(string providerType, string filePath, CancellationToken cancellationToken)
			=> server.CreateTextViewMarginAsync(providerType, filePath, cancellationToken);

		public Task<RemoteTextMarkerTag[]> GetTextViewTagsAsync(string providerType, string filePath, string text, CancellationToken cancellationToken)
			=> server.GetTextViewTagsAsync(providerType, filePath, text, cancellationToken);

		/// <inheritdoc cref="IExtensionProcessRpc.GetCompletionsAsync"/>
		public Task<CompletionListResult?> GetCompletionsAsync(string sourceType, string filePath, string text, int position, char? typedCharacter, CancellationToken cancellationToken)
			=> server.GetCompletionsAsync(sourceType, filePath, text, position, typedCharacter, cancellationToken);

		/// <inheritdoc cref="IExtensionProcessRpc.GetCompletionInsertTextAsync"/>
		public Task<string?> GetCompletionInsertTextAsync(string sourceType, int listId, int index, CancellationToken cancellationToken)
			=> server.GetCompletionInsertTextAsync(sourceType, listId, index, cancellationToken);

		/// <inheritdoc cref="IExtensionProcessRpc.GetQuickInfoAsync"/>
		public Task<string?> GetQuickInfoAsync(string sourceType, string filePath, string text, int position, CancellationToken cancellationToken)
			=> server.GetQuickInfoAsync(sourceType, filePath, text, position, cancellationToken);

		/// <inheritdoc cref="IExtensionProcessRpc.GetInlineCompletionAsync"/>
		public Task<string?> GetInlineCompletionAsync(string sourceType, string filePath, string text, int position, CancellationToken cancellationToken)
			=> server.GetInlineCompletionAsync(sourceType, filePath, text, position, cancellationToken);

		/// <inheritdoc cref="ExtensibilityHostServer.OpenTextViewTagger"/>
		public ITextViewTaggerSession OpenTextViewTagger(string providerType, Editor.TextViewSnapshot view, Action<TextViewTagsUpdate> update)
			=> server.OpenTextViewTagger(providerType, view, update);

		/// <inheritdoc cref="IExtensionProcessRpc.ServeBrokeredServiceAsync"/>
		public Task<string> ServeBrokeredServiceAsync(string implementationType, string contract, CancellationToken cancellationToken)
			=> server.ServeBrokeredServiceAsync(implementationType, contract, cancellationToken);

		public Task<CodeLensResult[]> ProvideCodeLensesAsync(string providerType, string filePath, string text, CodeLensElement[] elements, CancellationToken cancellationToken, bool keepOthers = false)
			=> server.ProvideCodeLensesAsync(providerType, filePath, text, elements, keepOthers, cancellationToken);

		public Task<bool> ExecuteCodeLensAsync(string providerType, int lensId, CancellationToken cancellationToken, int menuItem = -1)
			=> server.ExecuteCodeLensAsync(providerType, lensId, menuItem, cancellationToken);

		public Task ReleaseCodeLensesAsync(string providerType, string filePath, CancellationToken cancellationToken)
			=> server.ReleaseCodeLensesAsync(providerType, filePath, cancellationToken);

		public Task<Hosting.ExternalSettingValue[]> ReadExternalSettingsAsync(string providerType, CancellationToken cancellationToken)
			=> server.ReadExternalSettingsAsync(providerType, cancellationToken);

		public Task OpenExternalBackingStoreAsync(string providerType, string? activeDocumentPath, string? selectedPath, CancellationToken cancellationToken)
			=> server.OpenExternalBackingStoreAsync(providerType, activeDocumentPath, selectedPath, cancellationToken);

		public Task RunExternalItemActionAsync(string providerType, string settingId, int actionIndex, string itemListText, string? activeDocumentPath, string? selectedPath, CancellationToken cancellationToken)
			=> server.RunExternalItemActionAsync(providerType, settingId, actionIndex, itemListText, activeDocumentPath, selectedPath, cancellationToken);

		public Task<bool> IsExternalItemActionEnabledAsync(string providerType, string settingId, int actionIndex, string itemListText, CancellationToken cancellationToken)
			=> server.IsExternalItemActionEnabledAsync(providerType, settingId, actionIndex, itemListText, cancellationToken);

		public Task InvokeSettingActionAsync(string declaringType, string property, string? categoryId, int index, string? activeDocumentPath, string? selectedPath, CancellationToken cancellationToken)
			=> server.InvokeSettingActionAsync(declaringType, property, categoryId, index, activeDocumentPath, selectedPath, cancellationToken);

		public Task<Hosting.ExternalSettingWriteResult[]> WriteExternalSettingsAsync(string providerType, Dictionary<string, string> values, CancellationToken cancellationToken)
			=> server.WriteExternalSettingsAsync(providerType, values, cancellationToken);

		public Task<RemoteToolWindowContent> CreateSettingPreviewAsync(string declaringType, string property, string categoryId, CancellationToken cancellationToken)
			=> server.CreateSettingPreviewAsync(declaringType, property, categoryId, cancellationToken);

		public Task<RemoteToolWindowContent> CreateDebuggerVisualizerAsync(string providerType, string name, string typeName, string value, int objectSourceId, CancellationToken cancellationToken)
			=> server.CreateDebuggerVisualizerAsync(providerType, name, typeName, value, objectSourceId, cancellationToken);

		public Task<RemoteToolWindowContent> CreateDebuggerVisualizerAsync(string providerType, string name, string typeName, string value, int objectSourceId, string? moduleName, string? moduleVersion, CancellationToken cancellationToken)
			=> server.CreateDebuggerVisualizerAsync(providerType, name, typeName, value, objectSourceId, moduleName, moduleVersion, cancellationToken);

		public Task SetDataContextValueAsync(int id, int objectId, string name, object? value, CancellationToken cancellationToken)
			=> server.SetDataContextValueAsync(id, objectId, name, value, cancellationToken);

		public Task SetDataContextReferenceAsync(int id, int objectId, string name, int? targetObjectId, CancellationToken cancellationToken)
			=> server.SetDataContextReferenceAsync(id, objectId, name, targetObjectId, cancellationToken);

		public Task InvokeDataContextCommandAsync(int id, int objectId, string name, RemoteValue? parameter, CancellationToken cancellationToken)
			=> server.InvokeDataContextCommandAsync(id, objectId, name, parameter, cancellationToken);

		public void CloseToolWindow(int id) => server.CloseToolWindow(id);

		/// <inheritdoc cref="ExtensibilityHostServer.SetToolWindowVisible"/>
		public void SetToolWindowVisible(int id, bool visible) => server.SetToolWindowVisible(id, visible);

		/// <inheritdoc cref="ExtensibilityHostServer.NotifyVisualizerTargetState"/>
		public void NotifyVisualizerTargetState(int id, int state) => server.NotifyVisualizerTargetState(id, state);

		/// <inheritdoc cref="ExtensibilityHostServer.ExternalSettingsChanged"/>
		public event Action<string>? ExternalSettingsChanged {
			add => server.ExternalSettingsChanged += value;
			remove => server.ExternalSettingsChanged -= value;
		}

		/// <inheritdoc cref="ExtensibilityHostServer.ToolWindowTitleChanged"/>
		public event Action<int, string>? ToolWindowTitleChanged {
			add => server.ToolWindowTitleChanged += value;
			remove => server.ToolWindowTitleChanged -= value;
		}

		/// <summary>
		/// True when <see cref="Dispose"/> ended the connection while it was still running: the process was ended on
		/// purpose, not lost. Disposing a process that had already ended does not set it.
		/// </summary>
		public bool EndedOnPurpose => Volatile.Read(ref endedOnPurpose) != 0;

		int endedOnPurpose;

		public void Dispose()
		{
			if (!server.Completion.IsCompleted)
				Interlocked.Exchange(ref endedOnPurpose, 1);
			server.Dispose();
			owner?.Dispose();
		}

		/// <summary>The host ends by itself when the pipe closes; one that does not is killed.</summary>
		sealed class ProcessOwner(Process process) : IDisposable
		{
			public void Dispose()
			{
				try {
					if (!process.HasExited && !process.WaitForExit(TimeSpan.FromSeconds(5)))
						process.Kill(entireProcessTree: true);
				} catch (InvalidOperationException) {
				}
				process.Dispose();
			}
		}
	}
}
