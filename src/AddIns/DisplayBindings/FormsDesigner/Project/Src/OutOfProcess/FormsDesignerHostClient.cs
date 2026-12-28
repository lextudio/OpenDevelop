using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.FormsDesigner.OutOfProcess
{
	/// <summary>The WinForms implementation required by a design project.</summary>
	public enum FormsDesignerBackend
	{
		LibreWinForms,
		MicrosoftWinForms
	}

	/// <summary>Owns one isolated WinForms designer child process.</summary>
	public sealed class FormsDesignerHostClient : RecoverableDesignerDocumentHostClient, IDesignHostClient,
		IDesignHostPropertyReset, IDesignHostEventBinding, IDesignHostBounds, IDesignHostHitTesting,
		IDesignHostDefaultEvent, IDesignHostLayout
	{
		static readonly SharedDesignerHostPool<CompatibilityKey, Connection> sharedPool = new(
			(_, connection) => connection.IsAlive,
			async (key, token) => {
				var connection = new Connection(key.RuntimeConfigPath, key.DepsFilePath, key.HostDllPath, key.OperationTimeout);
				await connection.StartConnectionAsync(token).ConfigureAwait(false);
				return connection;
			});
		static readonly object clientsGate = new();
		static readonly HashSet<FormsDesignerHostClient> clients = new();
		static readonly Dictionary<CompatibilityKey, SharedDesignerHostRecovery<FormsDesignerHostClient, Connection>> recoveries = new();
		Connection connection;
		readonly CompatibilityKey poolKey;
		readonly bool shared;
		bool disposed;

		FormsDesignerHostClient(Connection connection, CompatibilityKey poolKey, bool shared) : base(connection)
		{
			this.connection = connection;
			this.poolKey = poolKey;
			this.shared = shared;
			if (shared) {
				connection.HostExited += OnConnectionExited;
				lock (clientsGate) clients.Add(this);
			}
		}

		public int RecoveryCount { get; private set; }
		public event EventHandler<DesignerSessionState>? Recovered;
		/// <summary>Raised when this document cannot be reopened while sibling documents recover.</summary>
		public event EventHandler<Exception>? RecoveryFailed;

		/// <summary>
		/// Selects the child runtime from the evaluated project property. A process-wide
		/// override is retained solely for diagnostics and explicit test runs; it must not
		/// decide the normal project route because Microsoft and Libre projects can be open
		/// in the same IDE process.
		/// </summary>
		/// <param name="targetFramework">
		/// The project's evaluated TargetFramework (e.g. "net9.0-windows10.0.17763.0"), used only
		/// when neither an explicit override nor <paramref name="useMicrosoftDesktopRuntime"/> picks
		/// a backend. Per doc/technotes/winforms-designer.md ("host selection is explicit by target
		/// framework and platform"), a project whose TFM targets Windows specifically is an ordinary
		/// desktop app - virtually every real-world WinForms project a user opens, including ones
		/// with no idea OpenDevelop's bespoke UseMicrosoftDesktopRuntime property exists - and is
		/// served ONLY by the real Microsoft WinForms backend. It is never re-routed through the
		/// portable LibreWinForms fork merely because Microsoft WinForms cannot run on this
		/// platform; LibreWinForms serves projects that explicitly select it (the
		/// UseMicrosoftDesktopRuntime=false property or the "libre" runtime override), which is what
		/// makes WinForms design possible at all on macOS. When the selected backend's child host is
		/// not deployed the designer reports that backend as unavailable rather than substituting
		/// the other one.
		/// </param>
		public static FormsDesignerBackend ResolveBackend(string useMicrosoftDesktopRuntime, string runtimeOverride = null, string targetFramework = null)
		{
			// No process-wide override (such as an environment variable): Microsoft WinForms and
			// LibreWinForms are fully isolated, so only the project - or an explicit caller argument,
			// which the unit tests use - selects the backend.
			var selectedOverride = runtimeOverride;
			if (string.Equals(selectedOverride, "microsoft", StringComparison.OrdinalIgnoreCase))
				return FormsDesignerBackend.MicrosoftWinForms;
			if (string.Equals(selectedOverride, "libre", StringComparison.OrdinalIgnoreCase))
				return FormsDesignerBackend.LibreWinForms;
			if (bool.TryParse(useMicrosoftDesktopRuntime, out var useMicrosoft))
				return useMicrosoft ? FormsDesignerBackend.MicrosoftWinForms : FormsDesignerBackend.LibreWinForms;
			if (TargetsWindowsPlatform(targetFramework))
				return FormsDesignerBackend.MicrosoftWinForms;
			return FormsDesignerBackend.LibreWinForms;
		}

		/// <summary>Whether the project's SDK brings its own Windows Forms, read from the evaluated properties each SDK sets:
		/// OpenAvalon.Sdk sets IsOpenAvalonDesktop; its predecessors LibreWPF.Sdk and LibreWinForms.Sdk set the other two.</summary>
		public static bool UsesLibreWinFormsSdk(Func<string, string> evaluatedProperty)
			=> new[] { "IsOpenAvalonDesktop", "ProGpuWpfUseLibreWinForms", "LibreWinFormsUseSystemWindowsForms" }
				.Any(name => string.Equals(evaluatedProperty(name)?.Trim(), "true", StringComparison.OrdinalIgnoreCase));

		static bool TargetsWindowsPlatform(string targetFramework)
			=> !string.IsNullOrEmpty(targetFramework) &&
			   targetFramework.IndexOf("-windows", StringComparison.OrdinalIgnoreCase) >= 0;

		/// <summary>The name shown to the user.</summary>
		public static string GetBackendName(FormsDesignerBackend backend)
			=> backend == FormsDesignerBackend.MicrosoftWinForms ? "WinForms" : "OpenAvalon";

		public static string LocateChildDll()
		{
			return LocateChildDll(ResolveBackend(""));
		}

		public static string LocateChildDll(FormsDesignerBackend backend)
		{
			var directory = Path.GetDirectoryName(typeof(FormsDesignerHostClient).Assembly.Location);
			if (String.IsNullOrEmpty(directory))
				return null;
			var useMicrosoft = backend == FormsDesignerBackend.MicrosoftWinForms;
			var path = useMicrosoft
				? Path.Combine(directory, "MicrosoftHost", "MicrosoftFormsDesigner.Host.dll")
				: Path.Combine(directory, "Host", "FormsDesigner.Host.dll");
			var resolved = File.Exists(path) ? path : null;
			WriteHostDiagnostic($"LocateChildDll backend={(useMicrosoft ? "microsoft" : "libre")} assemblyDirectory={directory} candidate={path} exists={resolved != null}");
			return resolved;
		}

		internal static void WriteHostDiagnostic(string message)
		{
			try {
				File.AppendAllText(Path.Combine(Path.GetTempPath(), "OpenDevelop.FormsDesigner.host.log"),
					$"{DateTimeOffset.Now:O} pid={Environment.ProcessId} {message}{Environment.NewLine}");
			} catch {
				// Diagnostics must never make the designer unavailable.
			}
		}

		public static string SelectedBackend => GetBackendName(ResolveBackend(""));

		public static async Task<FormsDesignerHostClient> StartAsync(
			string runtimeConfigPath,
			string depsFilePath,
			CancellationToken cancellationToken,
			string hostDllPath = null,
			TimeSpan? operationTimeout = null)
		{
			var connection = new Connection(runtimeConfigPath, depsFilePath, hostDllPath ?? LocateChildDll(), operationTimeout);
			await connection.StartConnectionAsync(cancellationToken).ConfigureAwait(false);
			return new FormsDesignerHostClient(connection, null, false);
		}

		public static async Task<FormsDesignerHostClient> AcquireSharedAsync(string runtimeConfigPath,
			string depsFilePath, CancellationToken cancellationToken, string hostDllPath = null,
			TimeSpan? operationTimeout = null)
		{
			var host = Path.GetFullPath(hostDllPath ?? LocateChildDll());
			var key = new CompatibilityKey(Normalize(runtimeConfigPath), Normalize(depsFilePath), host,
				operationTimeout ?? TimeSpan.FromSeconds(30), RuntimeInformation.ProcessArchitecture, DesignerProtocol.Version);
			return new FormsDesignerHostClient(await sharedPool.AcquireAsync(key, cancellationToken).ConfigureAwait(false), key, true);
		}

		static string Normalize(string path) => String.IsNullOrEmpty(path) ? "" : Path.GetFullPath(path);

		public Task<DesignerSessionState> OpenAsync(DesignerDocumentSnapshot snapshot, CancellationToken cancellationToken = default, DesignerViewport? viewport = null)
			=> OpenRecoverableAsync(snapshot, cancellationToken, viewport);

		public Task<DesignerSessionState> UpdateAsync(DesignerDocumentSnapshot snapshot, CancellationToken cancellationToken = default, DesignerViewport? viewport = null)
			=> UpdateRecoverableAsync(snapshot, cancellationToken, viewport);

		public Task<DesignerEditSet> FlushAsync(long baseVersion, CancellationToken cancellationToken)
			=> Document.FlushAsync(baseVersion, cancellationToken);

		public Task<DesignerHitTestResult> HitTestAsync(long baseVersion, double x, double y, CancellationToken cancellationToken)
			=> Document.HitTestAsync(baseVersion, Round(x), Round(y), cancellationToken);

		/// <summary>Pushes the selection into the child's real ISelectionService, which is what
		/// makes the genuine design-time chrome (ToolStrip template nodes, an expanded menu
		/// dropdown with its own per-level "Type Here" node) appear in the next rendered frame -
		/// see DesignerHostService.SetSelection for why that chrome is selection-driven.</summary>
		public Task<DesignerSessionState> SetSelectionAsync(long baseVersion, string[] elementIds, CancellationToken cancellationToken)
			=> connection.InvokeAsync<DesignerSessionState>("design/set-selection",
				new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementIds = elementIds ?? [] }, cancellationToken);

		/// <summary>Draws the design as it is, with <paramref name="scale"/> pixels for each of its units, and the frames after edits
		/// with <paramref name="editScale"/>. The answer has only the pictures, or none from a host that cannot do that.</summary>
		public Task<DesignerSessionState> RenderAsync(long baseVersion, int scale, int editScale, CancellationToken cancellationToken)
			=> connection.InvokeAsync<DesignerSessionState>("design/render",
				new { sessionId = SessionId, documentId = DocumentId, baseVersion, scale, editScale }, cancellationToken);

		/// <summary>Switches a TabControl's real SelectedIndex - pure view state, like
		/// SetSelectionAsync above: no undo step, no designer-source line (real VS's own
		/// tab-header click does not persist which tab was active either).</summary>
		public Task<DesignerSessionState> SelectTabAsync(long baseVersion, string elementId, int tabIndex, CancellationToken cancellationToken)
			=> connection.InvokeAsync<DesignerSessionState>("design/select-tab",
				new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, tabIndex }, cancellationToken);

		/// <summary>Hit-tests a point inside one popup overlay's own local space (see
		/// DesignerSessionState.Popups) and selects whatever item is under it.</summary>
		public Task<DesignerSessionState> HitTestPopupAsync(long baseVersion, string ownerElementId, double x, double y, CancellationToken cancellationToken)
			=> connection.InvokeAsync<DesignerSessionState>("design/hit-test-popup",
				new { sessionId = SessionId, documentId = DocumentId, baseVersion, ownerElementId, x = Round(x), y = Round(y) }, cancellationToken);

		/// <summary>The WinForms child lays out in integer device units; design-unit coordinates
		/// round here so the wire contract stays unchanged.</summary>
		static int Round(double value) => (int)Math.Round(value);

		public Task<DesignerSessionState> SetPropertyAsync(long baseVersion, string elementId, string propertyName, string value, CancellationToken cancellationToken)
			=> TrackMutationAsync(Document.SetPropertyAsync(baseVersion, elementId, propertyName, value, cancellationToken), cancellationToken);

		/// <summary>Replaces a list control's string Items (<c>design/set-items</c>). A ListView has two
		/// editable collections, so <paramref name="propertyName"/> ("Items" or "Columns") says which.</summary>
		public Task<DesignerSessionState> SetItemsAsync(long baseVersion, string elementId, IReadOnlyList<DesignerCollectionItemEdit> items, CancellationToken cancellationToken, string? propertyName = null)
			=> TrackMutationAsync(connection.InvokeAsync<DesignerSessionState>("design/set-items", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, items, propertyName }, cancellationToken), cancellationToken);

		/// <summary>Builds the resx data entry for an ImageList holding <paramref name="images"/> (<c>design/build-image-list-resource</c>). The
		/// child only returns the entry; the IDE writes it into the .resx as part of its own source/resource transaction.</summary>
		public Task<DesignerImageListResource> BuildImageListResourceAsync(IReadOnlyList<DesignerImageListEntry> images, int width, int height, string colorDepth, CancellationToken cancellationToken)
			=> connection.InvokeAsync<DesignerImageListResource>("design/build-image-list-resource", new { sessionId = SessionId, documentId = DocumentId, images, width, height, colorDepth }, cancellationToken);

		/// <summary>Assigns a writable string[] property such as TextBox.Lines (<c>design/set-string-array</c>).</summary>
		public Task<DesignerSessionState> SetStringArrayAsync(long baseVersion, string elementId, string propertyName, IReadOnlyList<string> values, CancellationToken cancellationToken)
			=> TrackMutationAsync(connection.InvokeAsync<DesignerSessionState>("design/set-string-array", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, propertyName, values }, cancellationToken), cancellationToken);

		/// <summary>Sets one authored TableLayoutPanel row/column style (<c>design/set-table-layout-track</c>).</summary>
		public Task<DesignerSessionState> SetTableLayoutTrackAsync(long baseVersion, string elementId, bool isRow, int index, string sizeType, double value, CancellationToken cancellationToken)
			=> TrackMutationAsync(connection.InvokeAsync<DesignerSessionState>("design/set-table-layout-track", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, isRow, index, sizeType, value }, cancellationToken), cancellationToken);

		public Task<DesignerTableLayoutTracks> GetTableLayoutTracksAsync(long baseVersion, string elementId, CancellationToken cancellationToken)
			=> connection.InvokeAsync<DesignerTableLayoutTracks>("design/get-table-layout-tracks", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId }, cancellationToken);

		public Task<DesignerSessionState> ApplyTableLayoutTracksAsync(long baseVersion, string elementId,
			IReadOnlyList<DesignerTableLayoutTrackEdit> rows, IReadOnlyList<DesignerTableLayoutTrackEdit> columns, CancellationToken cancellationToken)
			=> TrackMutationAsync(connection.InvokeAsync<DesignerSessionState>("design/apply-table-layout-tracks", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, rows, columns }, cancellationToken), cancellationToken);

		/// <summary>Resizes a TableLayoutPanel track from a divider drag (<c>design/resize-table-layout-track</c>).</summary>
		public Task<DesignerSessionState> ResizeTableLayoutTrackAsync(long baseVersion, string elementId, bool isRow, int index, double size, CancellationToken cancellationToken)
			=> TrackMutationAsync(connection.InvokeAsync<DesignerSessionState>("design/resize-table-layout-track", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, isRow, index, size }, cancellationToken), cancellationToken);

		/// <summary>Appends a TableLayoutPanel row/column (<c>design/add-table-layout-track</c>).</summary>
		public Task<DesignerSessionState> AddTableLayoutTrackAsync(long baseVersion, string elementId, bool isRow, CancellationToken cancellationToken)
			=> TrackMutationAsync(connection.InvokeAsync<DesignerSessionState>("design/add-table-layout-track", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, isRow }, cancellationToken), cancellationToken);

		/// <summary>Removes an empty last TableLayoutPanel row/column (<c>design/remove-table-layout-track</c>).</summary>
		public Task<DesignerSessionState> RemoveTableLayoutTrackAsync(long baseVersion, string elementId, bool isRow, CancellationToken cancellationToken)
			=> TrackMutationAsync(connection.InvokeAsync<DesignerSessionState>("design/remove-table-layout-track", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, isRow }, cancellationToken), cancellationToken);

		/// <summary>Inserts a TableLayoutPanel row/column before a track (<c>design/insert-table-layout-track</c>).</summary>
		public Task<DesignerSessionState> InsertTableLayoutTrackAsync(long baseVersion, string elementId, bool isRow, int index, CancellationToken cancellationToken)
			=> TrackMutationAsync(connection.InvokeAsync<DesignerSessionState>("design/insert-table-layout-track", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, isRow, index }, cancellationToken), cancellationToken);

		/// <summary>Removes an empty TableLayoutPanel row/column (<c>design/remove-table-layout-track-at</c>).</summary>
		public Task<DesignerSessionState> RemoveTableLayoutTrackAtAsync(long baseVersion, string elementId, bool isRow, int index, CancellationToken cancellationToken)
			=> TrackMutationAsync(connection.InvokeAsync<DesignerSessionState>("design/remove-table-layout-track-at", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, isRow, index }, cancellationToken), cancellationToken);

		/// <summary>Changes a TableLayoutPanel row/column's SizeType (<c>design/set-table-layout-track-unit</c>).</summary>
		public Task<DesignerSessionState> SetTableLayoutTrackUnitAsync(long baseVersion, string elementId, bool isRow, int index, string sizeType, CancellationToken cancellationToken)
			=> TrackMutationAsync(connection.InvokeAsync<DesignerSessionState>("design/set-table-layout-track-unit", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, isRow, index, sizeType }, cancellationToken), cancellationToken);

		public Task<DesignerSessionState> ResetPropertyAsync(long baseVersion, string elementId, string propertyName, CancellationToken cancellationToken)
			=> TrackMutationAsync(Document.ResetPropertyAsync(baseVersion, elementId, propertyName, cancellationToken), cancellationToken);

		public Task<DesignerSessionState> RenameAsync(long baseVersion, string elementId, string newName, CancellationToken cancellationToken)
			=> TrackMutationAsync(Document.RenameAsync(baseVersion, elementId, newName, cancellationToken), cancellationToken);

		public Task<DesignerSessionState> SetEventAsync(long baseVersion, string elementId, string eventName, string handlerName, CancellationToken cancellationToken)
			=> TrackMutationAsync(Document.SetEventAsync(baseVersion, elementId, eventName, handlerName, cancellationToken), cancellationToken);

		public Task<DesignerSessionState> ActivateDefaultEventAsync(long baseVersion, string elementId, CancellationToken cancellationToken)
			=> TrackMutationAsync(connection.InvokeAsync<DesignerSessionState>("design/activate-default-event", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId }, cancellationToken), cancellationToken);

		/// <summary>Inserts a control; the WinForms backend needs only the toolbox item's CLR type
		/// name plus the proposed component name.</summary>
		public Task<DesignerSessionState> AddElementAsync(long baseVersion, string parentId, DesignerToolboxItemInfo item, string elementId, double x, double y, DesignerDropTarget? dropTarget = null, CancellationToken cancellationToken = default)
			=> TrackMutationAsync(Document.AddElementAsync(baseVersion, parentId, item, elementId, Round(x), Round(y), dropTarget, cancellationToken), cancellationToken);

		public Task<DesignerSessionState> SetBoundsAsync(long baseVersion, string elementId, double x, double y, double width, double height, CancellationToken cancellationToken)
			=> TrackMutationAsync(Document.SetBoundsAsync(baseVersion, elementId, Round(x), Round(y), Round(width), Round(height), cancellationToken), cancellationToken);

		/// <summary>Deletes the complete logical selection in one child mutation. The child
		/// prevalidates every requested component before changing its live design surface and
		/// restores that surface from the authoritative source snapshot if a later model/source
		/// step fails, so a rejected multi-delete cannot leave the parent and child disagreeing.</summary>
		public Task<DesignerSessionState> DeleteElementsAsync(long baseVersion, string[] elementIds, CancellationToken cancellationToken)
			=> TrackMutationAsync(Document.DeleteElementsAsync(baseVersion, elementIds, cancellationToken), cancellationToken);

		public Task<DesignerSessionState> SetZOrderAsync(long baseVersion, string elementId, bool bringToFront, CancellationToken cancellationToken)
			=> TrackMutationAsync(connection.InvokeAsync<DesignerSessionState>("design/set-z-order", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, bringToFront }, cancellationToken), cancellationToken);

		public Task<DesignerSessionState> ApplyLayoutAsync(long baseVersion, string operation, string[] elementIds, double deltaX, double deltaY, CancellationToken cancellationToken)
			=> TrackMutationAsync(connection.InvokeAsync<DesignerSessionState>("design/apply-layout", new { sessionId = SessionId, documentId = DocumentId, baseVersion, operation, elementIds, deltaX = Round(deltaX), deltaY = Round(deltaY) }, cancellationToken), cancellationToken);

		/// <summary>Moves the components, dragged by a distance, into the container <paramref name="parentId"/>.</summary>
		/// <param name="mouse">Where the mouse let go, on the surface: a table takes the cell there. Without it, the cell at the corner of
		/// the control.</param>
		public Task<DesignerSessionState> MoveToContainerAsync(long baseVersion, string[] elementIds, string parentId, double deltaX, double deltaY, CancellationToken cancellationToken,
			(double X, double Y)? mouse = null)
			=> TrackMutationAsync(connection.InvokeAsync<DesignerSessionState>("design/move-to-container", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementIds, parentId, deltaX = Round(deltaX), deltaY = Round(deltaY),
				mouseX = mouse is { } atX ? Round(atX.X) : (int?)null, mouseY = mouse is { } atY ? Round(atY.Y) : (int?)null }, cancellationToken), cancellationToken);

		public Task DelayAsync(int milliseconds, CancellationToken cancellationToken)
			=> connection.InvokeAsync<object>("diagnostics/delay", new { milliseconds }, cancellationToken, TimeSpan.FromMilliseconds(250));

		/// <summary>Lists the smart-tag (DesignerActionList) items for a component - the popup
		/// shown from the chevron button VS draws at a selected component's top-right corner.
		/// Microsoft backend only; the Libre host returns <c>Accepted=false</c>.</summary>
		public Task<DesignerSmartTagActions> ListSmartTagActionsAsync(long baseVersion, string elementId, CancellationToken cancellationToken)
			=> connection.InvokeAsync<DesignerSmartTagActions>("design/list-smart-tag-actions", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId }, cancellationToken);

		/// <summary>Invokes a <c>DesignerActionMethodItem</c> found by (listIndex, itemIndex) from
		/// the most recent <see cref="ListSmartTagActionsAsync"/> call for the same element.</summary>
		public Task<DesignerSessionState> InvokeSmartTagMethodAsync(long baseVersion, string elementId, int listIndex, int itemIndex, CancellationToken cancellationToken, string value = null)
			=> TrackMutationAsync(connection.InvokeAsync<DesignerSessionState>("design/invoke-smart-tag-method", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, listIndex, itemIndex, value }, cancellationToken), cancellationToken);

		/// <summary>Lists the designer verbs (VS's right-click context-menu items) for a component -
		/// e.g. <c>TabControlDesigner</c>'s "Add Tab"/"Remove Tab". Distinct from a smart-tag action
		/// (<see cref="ListSmartTagActionsAsync"/>) - <c>ComponentDesigner.Verbs</c>, not
		/// <c>ActionLists</c>. Microsoft backend only; the Libre host returns <c>Accepted=false</c>.</summary>
		public Task<DesignerVerbs> ListVerbsAsync(long baseVersion, string elementId, CancellationToken cancellationToken)
			=> connection.InvokeAsync<DesignerVerbs>("design/list-verbs", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId }, cancellationToken);

		/// <summary>Invokes a <c>DesignerVerb</c> found by index from the most recent
		/// <see cref="ListVerbsAsync"/> call for the same element (never cached server-side between
		/// calls).</summary>
		public Task<DesignerSessionState> InvokeVerbAsync(long baseVersion, string elementId, int verbIndex, CancellationToken cancellationToken)
			=> TrackMutationAsync(connection.InvokeAsync<DesignerSessionState>("design/invoke-verb", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, verbIndex }, cancellationToken), cancellationToken);

		/// <summary>Runs a <c>System.ComponentModel.Design.CommandID</c> through the child
		/// designer's own <c>IMenuCommandService</c>.</summary>
		/// <remarks>
		/// The generic route for the whole StandardCommands surface (align, size-to-grid, z-order,
		/// lock, tab order, ...). Passing the GUID and int rather than a name means a command this
		/// side has never heard of still reaches whichever designer registered it, so a new
		/// StandardCommand needs no protocol change - only a menu entry.
		/// </remarks>
		public Task<DesignerSessionState> InvokeMenuCommandAsync(long baseVersion, Guid commandGuid, int commandId, CancellationToken cancellationToken)
			=> TrackMutationAsync(connection.InvokeAsync<DesignerSessionState>("design/invoke-menu-command", new { sessionId = SessionId, documentId = DocumentId, baseVersion, commandGuid = commandGuid.ToString(), commandId }, cancellationToken), cancellationToken);

		/// <summary>Creates and appends a new ToolStripItem to a ToolStrip/StatusStrip/MenuStrip
		/// (or to a submenu's DropDownItems when <paramref name="parentItemId"/> is non-empty) -
		/// the "insert new item" chevron VS draws past a selected strip's last item.</summary>
		public Task<DesignerSessionState> AddToolStripItemAsync(long baseVersion, string elementId, string itemTypeName, string parentItemId, string newItemId, CancellationToken cancellationToken)
			=> TrackMutationAsync(connection.InvokeAsync<DesignerSessionState>("design/add-toolstrip-item", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, itemTypeName, parentItemId = parentItemId ?? "", newItemId }, cancellationToken), cancellationToken);

		/// <summary>Drag-to-reorder: moves a ToolStrip/StatusStrip/MenuStrip item to targetIndex
		/// within whatever collection it is currently in (its strip's own Items, or a submenu's
		/// DropDownItems) - the same "drag items to reorder" gesture real VS supports for any
		/// strip's items.</summary>
		public Task<DesignerSessionState> ReorderToolStripItemAsync(long baseVersion, string elementId, int targetIndex, CancellationToken cancellationToken)
			=> TrackMutationAsync(connection.InvokeAsync<DesignerSessionState>("design/reorder-toolstrip-item", new { sessionId = SessionId, documentId = DocumentId, baseVersion, elementId, targetIndex }, cancellationToken), cancellationToken);

		readonly Dictionary<string, string> typeIconCache = new(StringComparer.Ordinal);

		/// <summary>The real WinForms toolbox icon (16x16 PNG, base64) for a CLR type name - the
		/// same embedded-resource lookup (System.Drawing.ToolboxBitmapAttribute.GetImageFromResource)
		/// real Visual Studio's Toolbox/smart-tag/insert-item UI uses, not a VS chrome icon.
		/// Cached client-side per type name (in addition to the host's own per-session cache) so
		/// popups with many rows of the same handful of types (Button/Label/Separator/...) make
		/// one round trip per type, not one per row. Read-only - never goes through
		/// TrackMutationAsync/ExecuteRemoteEditAsync.</summary>
		public async Task<string> GetTypeIconAsync(string typeName, CancellationToken cancellationToken)
		{
			if (typeIconCache.TryGetValue(typeName, out var cached)) return cached;
			var result = await connection.InvokeAsync<DesignerTypeIconResult>("design/get-type-icon",
				new { sessionId = SessionId, documentId = DocumentId, typeName }, cancellationToken).ConfigureAwait(false);
			var png = result.Accepted ? result.PngBase64 : "";
			typeIconCache[typeName] = png;
			return png;
		}

		static SharedDesignerHostRecovery<FormsDesignerHostClient, Connection> RecoveryFor(CompatibilityKey key)
		{
			lock (clientsGate) {
				if (!recoveries.TryGetValue(key, out var recovery)) {
					recovery = new SharedDesignerHostRecovery<FormsDesignerHostClient, Connection>(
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

		static FormsDesignerHostClient[] GetAffectedClients(CompatibilityKey key, Connection failed)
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
			RecoveryCount++;
			Recovered?.Invoke(this, state);
		}

		void OnConnectionExited(object? sender, EventArgs e)
		{
			if (shared && !disposed)
				_ = RecoveryFor(poolKey).RecoverAllAsync(connection, false, CancellationToken.None);
		}

		void OnRecoveryFailed(Exception exception)
		{
			WriteHostDiagnostic($"Document recovery failed document={DocumentId} exception={exception}");
			RecoveryFailed?.Invoke(this, exception);
		}

		public void Dispose()
		{
			if (disposed) return;
			disposed = true;
			if (shared) {
				connection.HostExited -= OnConnectionExited;
				DetachHostConnection();
				lock (clientsGate) clients.Remove(this);
			}
			_ = EndSessionAsync(connection);
		}

		/// <summary>Tells the host to forget the document, then gives the connection back. Nobody waits for it: the view is
		/// gone, and a host that does not answer is given up after a moment.</summary>
		async Task EndSessionAsync(Connection ending)
		{
			try { await ShutdownAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); } catch { }
			if (shared) sharedPool.Release(poolKey, ending); else await ending.DisposeAsync().ConfigureAwait(false);
		}

		sealed record CompatibilityKey(string RuntimeConfigPath, string DepsFilePath,
			string HostDllPath, TimeSpan OperationTimeout, Architecture Architecture, int ProtocolVersion);

		sealed class Connection : DesignerHostProcessClient
		{
			readonly string runtimeConfigPath;
			readonly string depsFilePath;
			readonly string hostDllPath;
			public Connection(string runtimeConfigPath, string depsFilePath, string hostDllPath, TimeSpan? operationTimeout) : base(operationTimeout)
			{
				this.runtimeConfigPath = runtimeConfigPath;
				this.depsFilePath = depsFilePath;
				this.hostDllPath = hostDllPath;
			}
			public async Task StartConnectionAsync(CancellationToken token)
			{
				WriteHostDiagnostic($"Starting child host dll={hostDllPath ?? "<null>"} runtimeconfig={runtimeConfigPath} deps={depsFilePath}");
				try {
					await StartAsync(token).ConfigureAwait(false);
					WriteHostDiagnostic($"Child host connected dll={hostDllPath ?? "<null>"}");
				} catch (Exception ex) {
					WriteHostDiagnostic($"Child host failed dll={hostDllPath ?? "<null>"} exception={ex}");
					throw;
				}
			}
			protected override string GetChildDllPath() => hostDllPath;
			// The first form can take minutes on a slow machine: everything it needs is compiled then, for the processor and for the GPU.
			protected override TimeSpan BusyLimit => TimeSpan.FromMinutes(5);
			// A host that ends while it starts is noticed at once in any case.
			protected override TimeSpan ConnectTimeout => TimeSpan.FromSeconds(60);
			protected override TimeSpan HandshakeTimeout => TimeSpan.FromSeconds(60);
			protected override string BuildCommandLine(string childDll, int port, string token)
				=> new DesignerHostLaunchSpec { RuntimeConfigPath = runtimeConfigPath, DepsFilePath = depsFilePath }
					.BuildCommandLine(childDll, port, token);
		}
	}
}
