using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.WpfDesign.SurfaceHost;

public enum WpfSurfaceHostBackend { LibreWpf, MicrosoftWpf }

/// <summary>Host-side DDP client for the WPF out-of-process design host, alongside
/// FormsDesignerHostClient/UnoDesignClient (see doc/technotes/designer-common.md's adapter
/// seam). Lives in its own WPF-free Remote project, mirroring FormsDesigner.Remote/
/// WinUIXamlDesigner.UnoDesignHost.Remote, so it can be referenced by both tests and
/// WpfDesign.AddIn without pulling in the child's own WPF/designer-engine dependencies.</summary>
public sealed class WpfSurfaceHostClient : RecoverableDesignerDocumentHostClient, IDesignHostClient, IDesignHostBounds, IDesignHostHitTesting, IDesignHostPropertyReset, IDesignHostEventBinding, IDesignHostBindingPath
{
	/// <summary>IDE-owned sink for a child's stdout/stderr. The Remote assembly deliberately does
	/// not reference the workbench, so WpfViewContent supplies the Output-pad implementation.</summary>
	public static Action<string>? OutputLineSink { get; set; }

	static readonly SharedDesignerHostPool<CompatibilityKey, Connection> sharedPool = new(
		(_, connection) => connection.IsAlive,
		async (key, token) => {
			var connection = new Connection(key.HostDllPath, key.OperationTimeout, key.ManagedRenderer);
			RouteOutput(connection);
			// AcquireSharedAsync is also called synchronously by WpfViewContent.LoadInternal on the
			// dispatcher. Never capture that SynchronizationContext here or the handshake continuation
			// deadlocks against LoadInternal's GetResult().
			await connection.StartConnectionAsync(token).ConfigureAwait(false);
			return connection;
		});
	static readonly object clientsGate = new();
	static readonly HashSet<WpfSurfaceHostClient> clients = new();
	static readonly Dictionary<CompatibilityKey, SharedDesignerHostRecovery<WpfSurfaceHostClient, Connection>> recoveries = new();
	Connection connection;
	readonly CompatibilityKey? poolKey;
	// Themes are process-local dictionaries.  The source snapshot alone therefore cannot restore
	// what the user was looking at when a shared child is replaced.
	string? recoveryTheme;
	bool disposed;

	WpfSurfaceHostClient(Connection connection, CompatibilityKey? poolKey) : base(connection)
	{
		this.connection = connection;
		this.poolKey = poolKey;
		if (poolKey != null) {
			connection.HostExited += OnConnectionExited;
			lock (clientsGate) clients.Add(this);
		}
	}

	public int RecoveryCount { get; private set; }
	volatile bool recovering;
	/// <summary>True from the host's exit until its replacement has reopened this document. The
	/// replacement can already be alive in that window, but a request sent to it waits behind the
	/// reopen, so a caller that must not block skips optional round-trips while this is set.</summary>
	public bool IsRecovering => recovering;
	public event EventHandler<DesignerSessionState>? Recovered;
	/// <summary>Raised when this document cannot be reopened while sibling documents recover.</summary>
	public event EventHandler<Exception>? RecoveryFailed;

	/// <summary>Finds the deployed child under this assembly's own "Host"/"MicrosoftHost" subfolder,
	/// matching <c>FormsDesignerHostClient.LocateChildDll</c>'s general shape - each host project's
	/// own <c>DeployToAddIns</c> target copies its build output next to the deployed
	/// <c>WpfDesign.AddIn</c>/this Remote assembly.
	///
	/// That assembly-relative lookup is correct for the LibreWpf host, which deploys to exactly one
	/// place. It is NOT reliable for the Microsoft host: this very assembly
	/// (<c>WpfDesign.SurfaceHost.Remote.dll</c>) is a shared dependency that ends up copied into
	/// every addin folder that transitively references <c>ICSharpCode.WpfDesign.AddIn</c> - not
	/// just <c>DisplayBindings/WpfDesign</c>, but also XamlBinding, AvalonEdit, Decompiler,
	/// XmlEditor, PackageManagement and CodeCoverage's own addin folders (confirmed: seven identical
	/// copies on disk). <c>MicrosoftWpfDesign.SurfaceHost.csproj</c>'s <c>DeployToAddIns</c> only
	/// populates the one under <c>DisplayBindings/WpfDesign</c>, so whichever of those seven copies
	/// the .NET assembly resolver happens to load this type from determines whether the sibling
	/// "MicrosoftHost" folder is found - a fresh build failed this exact way after rebuilding only
	/// the Microsoft host (build order changed which copy loaded first), producing "Could not
	/// locate the WPF design host" for a host that was right there, one addin folder over. Probe
	/// the one true deployed location directly as a fallback, exactly like
	/// XamlLanguageServers.FindDeployedServer does for the XAML language servers, so this is correct regardless of
	/// assembly-load order.</summary>
	public static WpfSurfaceHostBackend ResolveBackend(bool useMicrosoftWpf)
		=> useMicrosoftWpf ? WpfSurfaceHostBackend.MicrosoftWpf : WpfSurfaceHostBackend.LibreWpf;

	/// <summary>The name shown to the user.</summary>
	public static string GetBackendName(WpfSurfaceHostBackend backend)
		=> backend == WpfSurfaceHostBackend.MicrosoftWpf ? "WPF" : "OpenAvalon";

	public static string? LocateChildDll(WpfSurfaceHostBackend backend)
	{
		var subfolder = backend == WpfSurfaceHostBackend.MicrosoftWpf ? "MicrosoftHost" : "Host";
		var fileName = backend == WpfSurfaceHostBackend.MicrosoftWpf
			? "MicrosoftWpfDesign.SurfaceHost.dll"
			: "WpfDesign.SurfaceHost.dll";

		var directory = Path.GetDirectoryName(typeof(WpfSurfaceHostClient).Assembly.Location);
		if (!string.IsNullOrEmpty(directory)) {
			var path = Path.Combine(directory, subfolder, fileName);
			if (File.Exists(path))
				return path;
		}

		// AppContext.BaseDirectory is the deployed AddIns/DisplayBindings/WpfDesign folder itself
		// only in a packaged distribution, where OpenDevelop.exe sits next to AddIns/. In a dev/test
		// run (dotnet run/exec from src/Main/SharpDevelop/bin/...), it is several levels below the
		// checkout root that actually holds AddIns/ - SharpDevelopMain.FindApplicationRootPath walks
		// up from the exe's own directory to find it, so the fallback here must do the same, not
		// treat AppContext.BaseDirectory as if it already were that root (confirmed the hard way: a
		// full integration test run still failed every Microsoft-backend WPF test with "Could not
		// locate the WPF design host" after this fallback was deployed everywhere, because
		// AppContext.BaseDirectory/AddIns never existed in that layout).
		var root = FindOpenDevelopRoot(AppContext.BaseDirectory) ?? FindOpenDevelopRoot(Environment.CurrentDirectory);
		if (root == null)
			return null;

		var wellKnown = Path.Combine(root, "AddIns", "DisplayBindings", "WpfDesign", subfolder, fileName);
		return File.Exists(wellKnown) ? wellKnown : null;
	}

	static string? FindOpenDevelopRoot(string startDirectory)
	{
		if (string.IsNullOrEmpty(startDirectory))
			return null;

		var directory = new DirectoryInfo(startDirectory);
		while (directory != null) {
			if (Directory.Exists(Path.Combine(directory.FullName, "externals", "WpfDesigner")) &&
				Directory.Exists(Path.Combine(directory.FullName, "src", "Main", "Base")))
				return directory.FullName;
			directory = directory.Parent;
		}
		return null;
	}

	/// <summary>Requires an explicit, already-resolved host path. There is deliberately no
	/// fallback to a different backend here - a caller that cannot locate its requested
	/// backend's host must fail loudly (see <see cref="LocateChildDll"/>), never silently run
	/// a WPF project's design surface under the LibreWPF host or vice versa.</summary>
	public static async Task<WpfSurfaceHostClient> StartAsync(string hostDllPath, CancellationToken cancellationToken, TimeSpan? operationTimeout = null)
	{
		if (string.IsNullOrEmpty(hostDllPath))
			throw new ArgumentException("A resolved host DLL path is required.", nameof(hostDllPath));
		var connection = new Connection(hostDllPath, operationTimeout);
		RouteOutput(connection);
		await connection.StartConnectionAsync(cancellationToken).ConfigureAwait(false);
		return new WpfSurfaceHostClient(connection, null);
	}

	/// <summary>The variable that an OpenAvalon program reads at its start, 1 or 0. It wins over the project's property.</summary>
	const string ManagedRendererVariable = "OPENAVALON_WINDOWS_MANAGED_RENDERER";

	/// <summary>Whether a program with this value of the project property OpenAvalonWindowsManagedRenderer draws with the managed renderer
	/// on Windows, by the same rule as OpenAvalon's start code. Other systems have no other renderer.</summary>
	public static bool UsesManagedRenderer(string? projectValue)
		=> OperatingSystem.IsWindows() && UsesManagedRenderer(projectValue, Environment.GetEnvironmentVariable(ManagedRendererVariable));

	/// <summary>The rule itself; <paramref name="variable"/> is null when it is not set.</summary>
	public static bool UsesManagedRenderer(string? projectValue, string? variable)
		=> variable switch { "1" => true, "0" => false, _ => bool.TryParse(projectValue, out var managed) && managed };

	/// <summary>Requires an explicit, already-resolved host path - see the <see cref="StartAsync"/> remarks.</summary>
	/// <param name="managedRenderer">See <see cref="UsesManagedRenderer(string?)"/>. The choice is made once for a process, so projects
	/// that differ in it get different hosts.</param>
	public static async Task<WpfSurfaceHostClient> AcquireSharedAsync(string hostDllPath, CancellationToken cancellationToken, TimeSpan? operationTimeout = null, bool managedRenderer = false)
	{
		if (string.IsNullOrEmpty(hostDllPath))
			throw new ArgumentException("A resolved host DLL path is required.", nameof(hostDllPath));
		var key = new CompatibilityKey(Path.GetFullPath(hostDllPath), operationTimeout ?? TimeSpan.FromSeconds(30), RuntimeInformation.ProcessArchitecture, DesignerProtocol.Version, managedRenderer);
		return new WpfSurfaceHostClient(await sharedPool.AcquireAsync(key, cancellationToken).ConfigureAwait(false), key);
	}

	static void RouteOutput(Connection connection)
		=> connection.OutputLineReceived += (_, line) => OutputLineSink?.Invoke(line);

	public Task<DesignerSessionState> OpenAsync(DesignerDocumentSnapshot snapshot, CancellationToken cancellationToken = default, DesignerViewport? viewport = null)
		=> OpenRecoverableAsync(snapshot, cancellationToken, viewport);

	public Task<DesignerSessionState> UpdateAsync(DesignerDocumentSnapshot snapshot, CancellationToken cancellationToken = default, DesignerViewport? viewport = null)
		=> UpdateRecoverableAsync(snapshot, cancellationToken, viewport);

	public Task<DesignerEditSet> FlushAsync(long baseVersion, CancellationToken cancellationToken = default)
		=> Document.FlushAsync(baseVersion, cancellationToken);

	public Task<DesignerSessionState> SetPropertyAsync(long baseVersion, string elementId, string propertyName, string value, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(Document.SetPropertyAsync(baseVersion, elementId, propertyName, value, cancellationToken), cancellationToken);

	/// <summary>Removes an explicitly authored WPF property value, letting the design model restore
	/// its normal default. The child records this as its native undoable property transaction.</summary>
	public Task<DesignerSessionState> ResetPropertyAsync(long baseVersion, string elementId, string propertyName, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(Document.ResetPropertyAsync(baseVersion, elementId, propertyName, cancellationToken), cancellationToken);

	/// <summary>Writes an already-known handler name to a WPF XAML event attribute. This does not
	/// execute project code or synthesize code-behind; the editor remains source-authoritative.</summary>
	public Task<DesignerSessionState> SetEventAsync(long baseVersion, string elementId, string eventName, string handlerName, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(Document.SetEventAsync(baseVersion, elementId, eventName, handlerName, cancellationToken), cancellationToken);

	/// <summary>Updates an existing WPF Binding through the child's design model. The RPC accepts
	/// only a property path, never arbitrary markup, so a Properties-pad edit cannot replace a
	/// Binding object with a literal <c>{Binding ...}</c> string.</summary>
	public Task<DesignerSessionState> SetBindingPathAsync(long baseVersion, string elementId, string propertyName, string path, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-binding-path",
			new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, propertyName, path, childIndex = -1 }, cancellationToken), cancellationToken);

	/// <summary>Updates one direct, already-authored child Binding in a MultiBinding or
	/// PriorityBinding. The host rejects an invalid index or a non-Binding child, so this cannot
	/// reshape or replace the binding graph.</summary>
	public Task<DesignerSessionState> SetBindingChildPathAsync(long baseVersion, string elementId, string propertyName, int childIndex, string path, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-binding-path",
			new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, propertyName, path, childIndex }, cancellationToken), cancellationToken);

	/// <summary>Replaces the ordered direct Binding children of a proven MultiBinding or
	/// PriorityBinding. Existing source indices retain their complete Binding objects; only a
	/// <c>-1</c> entry creates a new blank Binding.</summary>
	public Task<DesignerSessionState> SetBindingItemsAsync(long baseVersion, string elementId, string propertyName, DesignerCollectionItemEdit[] items, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-binding-items",
			new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, propertyName, items }, cancellationToken), cancellationToken);

	public Task<DesignerSessionState> SetBindingModeAsync(long baseVersion, string elementId, string propertyName, string mode, CancellationToken cancellationToken = default)
		=> SetBindingModeAsync(baseVersion, elementId, propertyName, mode, -1, cancellationToken);

	/// <summary>Edits a direct child Binding of a proven composite.</summary>
	public Task<DesignerSessionState> SetBindingModeAsync(long baseVersion, string elementId, string propertyName, string mode, int childIndex, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-binding-mode",
			new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, propertyName, mode, childIndex }, cancellationToken), cancellationToken);

	public Task<DesignerSessionState> SetBindingUpdateSourceTriggerAsync(long baseVersion, string elementId, string propertyName, string trigger, CancellationToken cancellationToken = default)
		=> SetBindingUpdateSourceTriggerAsync(baseVersion, elementId, propertyName, trigger, -1, cancellationToken);

	public Task<DesignerSessionState> SetBindingUpdateSourceTriggerAsync(long baseVersion, string elementId, string propertyName, string trigger, int childIndex, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-binding-update-source-trigger",
			new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, propertyName, trigger, childIndex }, cancellationToken), cancellationToken);

	public Task<DesignerSessionState> SetBindingElementNameAsync(long baseVersion, string elementId, string propertyName, string elementName, CancellationToken cancellationToken = default)
		=> SetBindingElementNameAsync(baseVersion, elementId, propertyName, elementName, -1, cancellationToken);

	public Task<DesignerSessionState> SetBindingElementNameAsync(long baseVersion, string elementId, string propertyName, string elementName, int childIndex, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-binding-element-name",
			new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, propertyName, elementName, childIndex }, cancellationToken), cancellationToken);

	public Task<DesignerSessionState> SetBindingRelativeSourceAsync(long baseVersion, string elementId, string propertyName, string relativeSource, CancellationToken cancellationToken = default)
		=> SetBindingRelativeSourceAsync(baseVersion, elementId, propertyName, relativeSource, -1, cancellationToken);

	public Task<DesignerSessionState> SetBindingRelativeSourceAsync(long baseVersion, string elementId, string propertyName, string relativeSource, int childIndex, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-binding-relative-source",
			new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, propertyName, relativeSource, childIndex }, cancellationToken), cancellationToken);

	/// <summary>Changes the level of an already-authored <c>RelativeSource FindAncestor</c> Binding.
	/// The host refuses a Binding without a proven ancestor type, so this never creates an incomplete
	/// RelativeSource expression.</summary>
	public Task<DesignerSessionState> SetBindingAncestorLevelAsync(long baseVersion, string elementId, string propertyName, int level, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-binding-ancestor-level",
			new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, propertyName, level }, cancellationToken), cancellationToken);

	/// <summary>Sets an existing Binding's Source to a resource key that the child proved is an
	/// authored <c>{StaticResource}</c> reference. This cannot carry arbitrary source markup.</summary>
	public Task<DesignerSessionState> SetBindingSourceAsync(long baseVersion, string elementId, string propertyName, string resourceKey, CancellationToken cancellationToken = default)
		=> SetBindingSourceAsync(baseVersion, elementId, propertyName, resourceKey, -1, cancellationToken);

	public Task<DesignerSessionState> SetBindingSourceAsync(long baseVersion, string elementId, string propertyName, string resourceKey, int childIndex, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-binding-source",
			new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, propertyName, resourceKey, childIndex }, cancellationToken), cancellationToken);

	public Task<DesignerSessionState> SetBindingNotifyOnValidationErrorAsync(long baseVersion, string elementId, string propertyName, bool notify, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-binding-notify-on-validation-error",
			new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, propertyName, notify }, cancellationToken), cancellationToken);

	public Task<DesignerSessionState> SetBindingValidationOptionAsync(long baseVersion, string elementId, string propertyName, string optionName, bool enabled, CancellationToken cancellationToken = default)
		=> SetBindingValidationOptionAsync(baseVersion, elementId, propertyName, optionName, enabled, -1, cancellationToken);

	public Task<DesignerSessionState> SetBindingValidationOptionAsync(long baseVersion, string elementId, string propertyName, string optionName, bool enabled, int childIndex, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-binding-validation-option",
			new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, propertyName, optionName, enabled, childIndex }, cancellationToken), cancellationToken);

	public Task<DesignerSessionState> SetBindingTextOptionAsync(long baseVersion, string elementId, string propertyName, string optionName, string value, CancellationToken cancellationToken = default)
		=> SetBindingTextOptionAsync(baseVersion, elementId, propertyName, optionName, value, -1, cancellationToken);

	public Task<DesignerSessionState> SetBindingTextOptionAsync(long baseVersion, string elementId, string propertyName, string optionName, string value, int childIndex, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-binding-text-option",
			new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, propertyName, optionName, value, childIndex }, cancellationToken), cancellationToken);

	public Task<DesignerSessionState> SetBindingConverterAsync(long baseVersion, string elementId, string propertyName, string resourceKey, CancellationToken cancellationToken = default)
		=> SetBindingConverterAsync(baseVersion, elementId, propertyName, resourceKey, -1, cancellationToken);

	public Task<DesignerSessionState> SetBindingConverterAsync(long baseVersion, string elementId, string propertyName, string resourceKey, int childIndex, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-binding-converter",
			new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, propertyName, resourceKey, childIndex }, cancellationToken), cancellationToken);

	public Task<DesignerSessionState> SetBindingDelayAsync(long baseVersion, string elementId, string propertyName, int delay, CancellationToken cancellationToken = default)
		=> SetBindingDelayAsync(baseVersion, elementId, propertyName, delay, -1, cancellationToken);

	public Task<DesignerSessionState> SetBindingDelayAsync(long baseVersion, string elementId, string propertyName, int delay, int childIndex, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-binding-delay",
			new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, propertyName, delay, childIndex }, cancellationToken), cancellationToken);

	public Task<DesignerSessionState> AddElementAsync(long baseVersion, string parentId, DesignerToolboxItemInfo item, string proposedName, double x, double y, DesignerDropTarget? dropTarget = null, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(Document.AddElementAsync(baseVersion, parentId, item, proposedName, x, y, dropTarget, cancellationToken), cancellationToken);

	public Task<DesignerSessionState> SetBoundsAsync(long baseVersion, string elementId, double x, double y, double width, double height, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(Document.SetBoundsAsync(baseVersion, elementId, x, y, width, height, cancellationToken), cancellationToken);

	/// <summary>Commits a multi-element placement as one host transaction and one recovery-tracked
	/// mutation. This is deliberately WPF-specific until other hosts can make the same atomic
	/// source/model guarantee.</summary>
	public Task<DesignerSessionState> SetBoundsBatchAsync(long baseVersion, DesignerBoundsEdit[] edits, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-bounds-batch",
			new { sessionId = SessionId, documentId = DocumentId, baseVersion, edits }, cancellationToken), cancellationToken);

	/// <summary>Sets one visible Margin/Canvas edge while preserving the source's existing layout
	/// anchor. WPF-specific: other runtimes do not share the same Margin/attached-property model.</summary>
	public Task<DesignerSessionState> SetLayoutInsetAsync(long baseVersion, string elementId, string kind, string edge, double value, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-layout-inset",
			new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, kind, edge, value }, cancellationToken), cancellationToken);

	public Task<DesignerSessionState> ToggleLayoutInsetAnchorAsync(long baseVersion, string elementId, string edge, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/toggle-layout-inset-anchor",
			new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, edge }, cancellationToken), cancellationToken);

	/// <summary>Appends one more MenuItem sibling under an existing Menu/ContextMenu/MenuItem - the
	/// WPF-specific "Type Here" insertion slot's commit action (see WpfSurfaceDesignerControl and
	/// StripTypeHereCommit.Resolve, which the caller runs on the typed text before calling this).
	/// Not part of IDesignHostClient, matching QueryGridGuidesAsync/SetGridTrackSizeAsync above:
	/// WinForms/WinUI have no equivalent RPC shape to share it with.</summary>
	public Task<DesignerSessionState> AddMenuItemAsync(long baseVersion, string parentId, string header, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/add-menu-item", new { sessionId = SessionId, documentId = DocumentId, baseVersion, parentId, header }, cancellationToken), cancellationToken);

	/// <summary>Appends one more item under an existing StatusBar or ToolBar - the "Type Here"
	/// insertion-node commit action for those two strip types, mirroring
	/// <see cref="AddMenuItemAsync"/> for Menu/ContextMenu/MenuItem.</summary>
	public Task<DesignerSessionState> AddStripItemAsync(long baseVersion, string parentId, string text, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/add-strip-item", new { sessionId = SessionId, documentId = DocumentId, baseVersion, parentId, text }, cancellationToken), cancellationToken);

	/// <summary>Replaces a ListBox/ComboBox/ListView's plain items or a TabControl's page headers (<c>design/set-items</c>).</summary>
	public Task<DesignerSessionState> SetItemsAsync(long baseVersion, string elementId, IReadOnlyList<DesignerCollectionItemEdit> items, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(Document.SetItemsAsync(baseVersion, elementId, items, cancellationToken), cancellationToken);

	public Task<DesignerSessionState> SetGridViewColumnsAsync(long baseVersion, string elementId, IReadOnlyList<DesignerCollectionItemEdit> items, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-grid-view-columns",
			new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, items }, cancellationToken), cancellationToken);

	/// <summary>Replaces the row heights or column widths of a Grid (<c>design/set-grid-tracks</c>). A SourceIndex is the track a
	/// length belongs to, -1 for a new one; the tracks that are left keep their order, and the children move with their tracks.</summary>
	public Task<DesignerSessionState> SetGridTracksAsync(long baseVersion, string elementId, bool isRow, IReadOnlyList<DesignerCollectionItemEdit> tracks, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-grid-tracks",
			new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, isRow, tracks }, cancellationToken), cancellationToken);

	/// <summary>Replaces a proven explicit WPF TreeViewItem hierarchy in one source-model change.
	/// Source indices are local to each sibling list; the host rejects arbitrary data items, bindings
	/// and a cross-parent move rather than attempting a lossy rewrite.</summary>
	public Task<DesignerSessionState> SetTreeItemsAsync(long baseVersion, string elementId, IReadOnlyList<DesignerTreeItemEdit> items, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-tree-items",
			new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, items }, cancellationToken), cancellationToken);
	public Task<DesignerSessionState> SetMenuItemsAsync(long baseVersion, string elementId, IReadOnlyList<DesignerTreeItemEdit> items, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-menu-items", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, items }, cancellationToken), cancellationToken);
	public Task<DesignerSessionState> SetStripItemsAsync(long baseVersion, string elementId, IReadOnlyList<DesignerCollectionItemEdit> items, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-strip-items", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, items }, cancellationToken), cancellationToken);

	/// <summary>Wraps sibling elements in a new Canvas/Grid/Viewbox (<c>design/wrap-elements</c>).</summary>
	public Task<DesignerSessionState> WrapElementsAsync(long baseVersion, IReadOnlyList<string> elementIds, string containerType, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(Document.WrapElementsAsync(baseVersion, elementIds, containerType, cancellationToken), cancellationToken);

	/// <summary>Removes a Grid/Canvas, keeping its children in place (<c>design/unwrap-element</c>).</summary>
	public Task<DesignerSessionState> UnwrapElementAsync(long baseVersion, string elementId, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(Document.UnwrapElementAsync(baseVersion, elementId, cancellationToken), cancellationToken);

	/// <summary>Moves an element to the front/back or one step forward/backward in its parent's
	/// collection (<c>design/set-z-order</c>) - the designer context menu's Order commands.</summary>
	public Task<DesignerSessionState> SetZOrderAsync(long baseVersion, string elementId, string placement, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-z-order",
			new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, placement }, cancellationToken), cancellationToken);

	/// <summary>Moves an element by <paramref name="delta"/> positions among its siblings (e.g. -1 to
	/// swap with the previous one, +1 with the next) - the tray's reorder-arrow UI's commit action.
	/// Not part of IDesignHostClient, matching AddMenuItemAsync above.</summary>
	public Task<DesignerSessionState> MoveElementAsync(long baseVersion, string elementId, int delta, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/move-element", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, delta }, cancellationToken), cancellationToken);

	/// <summary>Grid row/column drag guides (WPF-specific - not part of <see cref="IDesignHostClient"/>,
	/// since Uno/WinUI implements the same user-facing feature off its own live XAML text editor
	/// instead, and WinForms has no equivalent Grid concept at all). Read-only; see
	/// <see cref="SetGridTrackSizeAsync"/> for committing a completed drag.</summary>
	public Task<DesignerGridGuides> QueryGridGuidesAsync(long baseVersion, string elementId, CancellationToken cancellationToken = default)
		=> HostConnection.InvokeAsync<DesignerGridGuides>("design/query-grid-guides", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId }, cancellationToken);

	/// <summary>Commits one Grid row's/column's new pixel size (a completed divider drag).</summary>
	public Task<DesignerSessionState> SetGridTrackSizeAsync(long baseVersion, string elementId, bool isRow, int index, double pixels, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-grid-track-size", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, isRow, index, pixels }, cancellationToken), cancellationToken);

	/// <summary>Serializes elements to XAML snippets for the clipboard (read-only).</summary>
	public Task<DesignerCopyResult> CopyElementsAsync(long baseVersion, string[] elementIds, CancellationToken cancellationToken = default)
		=> Document.CopyElementsAsync(baseVersion, elementIds, cancellationToken);

	/// <summary>Pastes XAML snippets into the target or its nearest accepting ancestor.</summary>
	public Task<DesignerSessionState> PasteElementsAsync(long baseVersion, string targetId, string[] snippets, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(Document.PasteElementsAsync(baseVersion, targetId, snippets, null, cancellationToken), cancellationToken);

	/// <summary>Pastes snippets into one exact Canvas, anchoring their bounds at its local pointer coordinate.</summary>
	public Task<DesignerSessionState> PasteElementsAtAsync(long baseVersion, string canvasId, string[] snippets, double x, double y, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/paste-elements-at", new { sessionId = SessionId, documentId = DocumentId, baseVersion, canvasId, snippets, x, y }, cancellationToken), cancellationToken);

	/// <summary>Pastes snippets into one exact Grid, in the measured cell under its local pointer coordinate.</summary>
	public Task<DesignerSessionState> PasteElementsIntoCellAsync(long baseVersion, string gridId, string[] snippets, double x, double y, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/paste-elements-into-cell", new { sessionId = SessionId, documentId = DocumentId, baseVersion, gridId, snippets, x, y }, cancellationToken), cancellationToken);

	/// <summary>Edit Style → Create Empty: a new keyed Style in the root's Resources, applied to the element.</summary>
	public Task<DesignerSessionState> CreateEmptyStyleAsync(long baseVersion, string elementId, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/create-empty-style", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId }, cancellationToken), cancellationToken);

	public Task<DesignerSessionState> CreateBasedOnStyleAsync(long baseVersion, string elementId, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/create-based-on-style", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId }, cancellationToken), cancellationToken);

	public Task<DesignerSessionState> CopyThemeStyleAsync(long baseVersion, string elementId, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/copy-theme-style", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId }, cancellationToken), cancellationToken);

	public Task<DesignerSessionState> CreateEmptyTemplateAsync(long baseVersion, string elementId, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/create-empty-template", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId }, cancellationToken), cancellationToken);

	/// <summary>Moves elements into a container after one of its children (null = first).</summary>
	public Task<DesignerSessionState> MoveIntoAsync(long baseVersion, string[] elementIds, string targetId, string? afterId, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/move-into", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementIds, targetId, afterId }, cancellationToken), cancellationToken);

	/// <summary>Clones one element into an exact Outline drop target after one of its children.</summary>
	public Task<DesignerSessionState> CloneIntoAsync(long baseVersion, string elementId, string targetId, string? afterId, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/clone-into", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, targetId, afterId }, cancellationToken), cancellationToken);

	/// <summary>Sets or clears an element's design-time <c>Hidden</c> or <c>Locked</c> flag.</summary>
	public Task<DesignerSessionState> SetDesignTimeFlagAsync(long baseVersion, string elementId, string flag, bool value, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-design-time-flag", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, flag, value }, cancellationToken), cancellationToken);

	/// <summary>Replaces a Brush property with a solid, linear-gradient or radial-gradient brush.</summary>
	public Task<DesignerSessionState> SetBrushAsync(long baseVersion, string elementId, string propertyName, DesignerBrushInfo brush, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-brush", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, propertyName, brush }, cancellationToken), cancellationToken);

	/// <summary>Replaces a Transform property (RenderTransform, LayoutTransform) with the given simple transforms: none clears
	/// it, one is written as that transform, several as a TransformGroup (<c>design/set-transform</c>).</summary>
	public Task<DesignerSessionState> SetTransformAsync(long baseVersion, string elementId, string propertyName, IReadOnlyList<DesignerTransformOp> ops, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-transform", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, propertyName, ops }, cancellationToken), cancellationToken);

	/// <summary>Replaces a TextBlock's losslessly-editable Inline run collection in one host undo transaction.</summary>
	public Task<DesignerSessionState> SetRichTextAsync(long baseVersion, string elementId, IReadOnlyList<DesignerRichTextRun> runs, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-rich-text", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, runs }, cancellationToken), cancellationToken);

	/// <summary>Points a property at a resource (<c>kind</c> "Static" or "Dynamic" with a key from the property's
	/// <see cref="DesignerPropertyInfo.ResourceReferenceKeys"/>), or clears the reference (empty kind) (<c>design/set-resource-reference</c>).</summary>
	public Task<DesignerSessionState> SetResourceReferenceAsync(long baseVersion, string elementId, string propertyName, string kind, string key, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-resource-reference", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, propertyName, kind, key }, cancellationToken), cancellationToken);

	/// <summary>Puts a copy of the control's present template into the root's Resources and points the control at it (<c>design/copy-template</c>).</summary>
	public Task<DesignerSessionState> CopyTemplateAsync(long baseVersion, string elementId, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/copy-template", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId }, cancellationToken), cancellationToken);

	/// <summary>Moves a property's value into the root's Resources under a new key and points the property at it (<c>design/convert-to-resource</c>).</summary>
	public Task<DesignerSessionState> ConvertToResourceAsync(long baseVersion, string elementId, string propertyName, string key, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/convert-to-resource", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, propertyName, key }, cancellationToken), cancellationToken);

	/// <summary>Changes one Grid row's/column's unit to <c>Pixel</c>, <c>Star</c> or <c>Auto</c>.</summary>
	public Task<DesignerSessionState> SetGridTrackUnitAsync(long baseVersion, string elementId, bool isRow, int index, string unit, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/set-grid-track-unit", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, isRow, index, unit }, cancellationToken), cancellationToken);

	/// <summary>Splits the row/column containing a local Grid coordinate. The host adjusts attached
	/// row/column indices atomically, so a client never has to reconstruct layout semantics from a
	/// bitmap snapshot.</summary>
	public Task<DesignerSessionState> SplitGridTrackAsync(long baseVersion, string elementId, bool isRow, double position, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/split-grid-track", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, isRow, position }, cancellationToken), cancellationToken);

	public Task<DesignerSessionState> DeleteElementsAsync(long baseVersion, string[] elementIds, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(Document.DeleteElementsAsync(baseVersion, elementIds, cancellationToken), cancellationToken);

	public Task<DesignerSessionState> RenameAsync(long baseVersion, string elementId, string newName, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(Document.RenameAsync(baseVersion, elementId, newName, cancellationToken), cancellationToken);

	/// <summary>Switches the design-time theme by name - only has an effect for a project that
	/// embeds <c>themes/*.xaml</c> resources; the response's <c>DesignThemes</c> tells the caller
	/// which themes the project has at all, so the IDE can show exactly those in its combo.</summary>
	public async Task<DesignerSessionState> SetThemeAsync(long baseVersion, string theme, CancellationToken cancellationToken = default)
	{
		var state = await Document.SetThemeAsync(baseVersion, theme, cancellationToken).ConfigureAwait(false);
		if (state.Accepted)
			recoveryTheme = theme;
		return state;
	}

	public Task<DesignerHitTestResult> HitTestAsync(long baseVersion, double x, double y, CancellationToken cancellationToken = default)
		=> Document.HitTestAsync(baseVersion, x, y, cancellationToken);

	/// <summary>Tells the child which element is now selected (null to clear), so it can
	/// temporarily expand a collapsed <c>Expander</c> ancestor of the selection - see
	/// <c>WpfSurfaceHostService.Select</c>'s own doc comment for the full behavior. Deliberately
	/// NOT part of <see cref="IDesignHostClient"/>: WinForms/WinUI have no equivalent concept, and
	/// unlike every other call through <see cref="TrackMutationAsync{T}"/>, a rejected/no-op
	/// response here is completely ordinary (most selections touch no Expander at all), not a sign
	/// of anything wrong.</summary>
	public Task<DesignerSessionState> SelectAsync(long baseVersion, string? elementId, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(HostConnection.InvokeAsync<DesignerSessionState>("design/select", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId }, cancellationToken), cancellationToken);

	/// <summary>Draws the design as it is, with <paramref name="scale"/> pixels for each of its units, and the frames after it with
	/// <paramref name="editScale"/>. The answer has only the picture.</summary>
	public Task<DesignerSessionState> RenderAsync(long baseVersion, int scale, int editScale, CancellationToken cancellationToken = default)
		=> HostConnection.InvokeAsync<DesignerSessionState>("design/render", new { sessionId = SessionId, documentId = DocumentId, baseVersion, scale, editScale }, cancellationToken);

	static SharedDesignerHostRecovery<WpfSurfaceHostClient, Connection> RecoveryFor(CompatibilityKey key)
	{
		lock (clientsGate) {
			if (!recoveries.TryGetValue(key, out var recovery)) {
				recovery = new SharedDesignerHostRecovery<WpfSurfaceHostClient, Connection>(
					sharedPool.GetBroker(key), failed => GetAffectedClients(key, failed),
					client => client.RecoverySnapshot != null,
					(client, token) => client.CaptureRecoverySnapshotAsync(client.RecoverySnapshot!.Version, token),
					(client, replacement, token) => client.RestoreAsync(replacement, token),
					(client, exception) => client.OnRecoveryFailed(exception));
				recoveries.Add(key, recovery);
			}
			return recovery;
		}
	}

	static WpfSurfaceHostClient[] GetAffectedClients(CompatibilityKey key, Connection failed)
	{
		lock (clientsGate) return clients.Where(client => !client.disposed && Equals(client.poolKey, key)
			&& ReferenceEquals(client.connection, failed)).ToArray();
	}

	async Task RestoreAsync(Connection replacement, CancellationToken cancellationToken)
	{
		connection.HostExited -= OnConnectionExited;
		connection = replacement;
		RebindConnection(replacement);
		replacement.HostExited += OnConnectionExited;
		var state = await Document.OpenAsync(RecoverySnapshot!, RecoveryViewport, cancellationToken).ConfigureAwait(false);
		if (state.Accepted && recoveryTheme != null)
		{
			// The fresh session starts with no merged project theme.  Replay only a theme which was
			// successfully applied before the crash; an unavailable theme in newly rebuilt project
			// output must not turn an otherwise usable document recovery into a failure.
			var themed = await SetThemeAsync(state.Version, recoveryTheme, cancellationToken).ConfigureAwait(false);
			if (themed.Accepted)
				state = themed;
		}
		RecoveryCount++;
		Recovered?.Invoke(this, state);
	}

	void OnConnectionExited(object? sender, EventArgs e)
	{
		if (!disposed && poolKey != null)
			_ = RecoverAsync(connection);
	}

	async Task RecoverAsync(Connection failed)
	{
		recovering = true;
		try { await RecoveryFor(poolKey!).RecoverAllAsync(failed, false, CancellationToken.None).ConfigureAwait(false); }
		finally { recovering = false; }
	}

	void OnRecoveryFailed(Exception exception) => RecoveryFailed?.Invoke(this, exception);

	public void Dispose()
	{
		if (disposed) return;
		disposed = true;
		if (poolKey != null) {
			connection.HostExited -= OnConnectionExited;
			DetachHostConnection();
			lock (clientsGate) clients.Remove(this);
		}
		_ = EndSessionAsync(connection);
	}

	/// <summary>Tells the host to forget the document, then gives the connection back. Nobody waits for it: the view is gone, and
	/// a host that does not answer is given up after a moment.</summary>
	async Task EndSessionAsync(Connection ending)
	{
		try { await ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); } catch { }
		if (poolKey != null) sharedPool.Release(poolKey, ending); else await ending.DisposeAsync().ConfigureAwait(false);
	}

	// The protocol belongs in the pool partition: an already-running v27 child may otherwise be
	// reused after an IDE update and serialize a tree that lacks a newly required node field.
	sealed record CompatibilityKey(string HostDllPath, TimeSpan OperationTimeout, Architecture Architecture, int ProtocolVersion, bool ManagedRenderer);
	sealed class Connection : DesignerHostProcessClient
	{
		readonly string hostDllPath;
		readonly bool? managedRenderer;
		/// <summary>The first document of a host loads the framework and the project's assemblies and brings up the GPU. That
		/// took up to 28 s on a machine with two processors, so the limit of an ordinary operation ended hosts that worked.</summary>
		public override TimeSpan OpenTimeout => TimeSpan.FromMinutes(2);
		/// <summary>A host that is still computing on a slow machine is waited for beyond those limits, as in the Forms designer.</summary>
		protected override TimeSpan BusyLimit => TimeSpan.FromMinutes(5);

		/// <param name="managedRenderer">Null: as the environment says.</param>
		public Connection(string hostDllPath, TimeSpan? operationTimeout, bool? managedRenderer = null) : base(operationTimeout)
		{
			this.hostDllPath = hostDllPath;
			this.managedRenderer = managedRenderer;
		}
		public Task StartConnectionAsync(CancellationToken token) => StartAsync(token);
		protected override string GetChildDllPath() => hostDllPath;
		protected override string BuildCommandLine(string childDll, int port, string token)
			=> new DesignerHostLaunchSpec().BuildCommandLine(childDll, port, token);
		protected override void ConfigureStart(DesignerHostStart start)
		{
			// The two WPF implementations must never probe each other's payload.  dotnet resolves
			// managed assemblies from this host's deps/runtimeconfig, while this working directory
			// keeps relative pack/resource probing confined to its deployed runtime folder too.
			// MicrosoftHost and Host are deliberately disjoint sibling directories.
			var hostDirectory = Path.GetDirectoryName(hostDllPath);
			if (!string.IsNullOrEmpty(hostDirectory) && Directory.Exists(hostDirectory))
				start.WorkingDirectory = hostDirectory;
			start.Environment["OPENDEVELOP_WPF_HOST_RUNTIME"] = hostDllPath.Contains(
				Path.DirectorySeparatorChar + "MicrosoftHost" + Path.DirectorySeparatorChar,
				StringComparison.OrdinalIgnoreCase) ? "microsoft" : "librewpf";
			if (managedRenderer is { } managed && OperatingSystem.IsWindows())
				start.Environment[ManagedRendererVariable] = managed ? "1" : "0";
		}
		protected override TimeSpan HandshakeTimeout => TimeSpan.FromSeconds(60);
	}
}
