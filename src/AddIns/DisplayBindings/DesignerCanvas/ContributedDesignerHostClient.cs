// The document lease of a designer an extension declared (OpenDevelop.Extensibility.Designers.Designer): the
// generic counterpart of each designer's own host client. It speaks only the shared document verbs of the designer
// protocol (DesignerDocumentRpcClient) and leaves process pooling and recovery to the shared broker and recovery
// helpers, one broker per pool key. See doc/technotes/designer-extensibility.md.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

/// <summary>How to start one designer's host: the resolved host .dll (or program, see <see cref="IsExecutable"/>), and the project runtime graph when it runs on one.</summary>
public sealed record ContributedDesignerLaunch(string DesignerId, string HostDll, string PoolKey, string? RuntimeConfigPath, string? DepsFilePath)
{
	/// <summary>The extension's preparation of the host process (Designer.HostLauncher), if any.</summary>
	public DesignerHostLauncher? Launcher { get; init; }

	/// <summary>The host is a native program, started without <c>dotnet</c>.</summary>
	public bool IsExecutable { get; init; }

	/// <summary>What the launcher says this document's host needs (<see cref="DesignerHostLauncher.GetVariantAsync"/>).</summary>
	public string Variant { get; init; } = "";

	/// <summary>Documents with equal keys share one host process.</summary>
	public string BrokerKey => (RuntimeConfigPath == null
		? $"{PoolKey}|{HostDll}"
		: $"{PoolKey}|{HostDll}|{Path.GetFullPath(RuntimeConfigPath)}|{Path.GetFullPath(DepsFilePath ?? "")}")
		+ (Variant.Length > 0 ? "|" + Variant : "");
}

public sealed class ContributedDesignerHostClient : RecoverableDesignerDocumentHostClient
{
	sealed class Pool
	{
		public Pool(ContributedDesignerLaunch launch)
		{
			Broker = new SharedDesignerHostBroker<Connection>(connection => connection.IsAlive, token => StartConnectionAsync(launch, token));
			Recovery = new SharedDesignerHostRecovery<ContributedDesignerHostClient, Connection>(
				Broker, GetAffectedClients, client => client.RecoverySnapshot != null,
				(client, token) => client.CaptureRecoverySnapshotAsync(client.RecoverySnapshot!.Version, token),
				(client, replacement, token) => client.RestoreAsync(replacement, token),
				(client, exception) => client.RecoveryFailed?.Invoke(client, exception));
		}

		public SharedDesignerHostBroker<Connection> Broker { get; }
		public SharedDesignerHostRecovery<ContributedDesignerHostClient, Connection> Recovery { get; }
	}

	static readonly ConcurrentDictionary<string, Pool> pools = new(StringComparer.Ordinal);
	static readonly object clientsGate = new();
	static readonly HashSet<ContributedDesignerHostClient> clients = new();

	readonly Pool pool;
	Connection connection;
	DesignerSessionState? recoveredState;
	bool disposed;

	ContributedDesignerHostClient(Pool pool, Connection connection, ContributedDesignerLaunch launch) : base(connection)
	{
		this.pool = pool;
		this.connection = connection;
		Launch = launch;
		connection.HostExited += OnHostExited;
		lock (clientsGate) clients.Add(this);
	}

	/// <summary>The preview theme the user last chose for this document, reapplied when its host is replaced.</summary>
	string requestedTheme = "";

	public ContributedDesignerLaunch Launch { get; }

	/// <summary>The controls the host offered in its handshake.</summary>
	public IReadOnlyList<DesignerToolboxItemInfo> Toolbox => connection.HandshakeCapabilities?.Toolbox ?? (IReadOnlyList<DesignerToolboxItemInfo>)Array.Empty<DesignerToolboxItemInfo>();

	public string Runtime => connection.HandshakeCapabilities?.Runtime ?? "";

	public IReadOnlyDictionary<string, string>? ControlConcepts => connection.HandshakeCapabilities?.ControlConcepts;

	public int RecoveryCount { get; private set; }

	public static int ActiveLeaseCount { get { lock (clientsGate) return clients.Count; } }

	public event EventHandler<DesignerSessionState>? Recovered;

	public event EventHandler<Exception>? RecoveryFailed;

	/// <param name="documentPath">The document to design; its launcher may choose a host by it.</param>
	public static async Task<ContributedDesignerHostClient> CreateAsync(ContributedDesignerLaunch launch, string documentPath = "", CancellationToken token = default)
	{
		ArgumentNullException.ThrowIfNull(launch);
		if (launch.Launcher != null && documentPath.Length > 0)
			launch = launch with { Variant = await launch.Launcher.GetVariantAsync(documentPath, token).ConfigureAwait(false) };
		var pool = pools.GetOrAdd(launch.BrokerKey, _ => new Pool(launch));
		var connection = await pool.Broker.AcquireAsync(token).ConfigureAwait(false);
		return new ContributedDesignerHostClient(pool, connection, launch);
	}

	static async Task<Connection> StartConnectionAsync(ContributedDesignerLaunch launch, CancellationToken token)
	{
		// Restricted Mode attaches no design view. One that was open when the trust was revoked would still build a native
		// host, and start another one after a crash.
		if (launch.IsExecutable)
			WorkspaceTrust.ThrowIfDenied(TrustCapability.LoadProjectAssemblies);
		if (launch.Launcher != null)
			launch = launch with { HostDll = await launch.Launcher.PrepareAsync(launch.HostDll, launch.Variant, token).ConfigureAwait(false) };
		if (launch.IsExecutable) {
			// An add-in may have programs for some platforms only.
			if (!File.Exists(launch.HostDll))
				throw new FileNotFoundException($"The designer {launch.DesignerId} has no design host for this machine ({RuntimeInformation.RuntimeIdentifier}). Expected {launch.HostDll}, or the same file in the folder {ContributedDesignerDescriptor.PortableIdentifier(RuntimeInformation.RuntimeIdentifier)} beside it.", launch.HostDll);
			MakeExecutable(launch.HostDll);
		}
		var connection = new Connection(launch);
		try {
			await connection.StartConnectionAsync(token).ConfigureAwait(false);
		} catch (Exception exception) when (exception is not OperationCanceledException && launch.Launcher?.DescribeStartFailure(exception) is { } described) {
			throw described;
		}
		return connection;
	}

	/// <summary>An add-in package is a zip file, which may have lost the permission to run the program.</summary>
	static void MakeExecutable(string program)
	{
		if (OperatingSystem.IsWindows() || !File.Exists(program))
			return;
		var mode = File.GetUnixFileMode(program);
		if ((mode & UnixFileMode.UserExecute) == 0)
			File.SetUnixFileMode(program, mode | UnixFileMode.UserExecute);
	}

	public Task<DesignerSessionState> OpenAsync(DesignerDocumentSnapshot snapshot, CancellationToken token = default) => OpenRecoverableAsync(snapshot, token);
	public Task<DesignerSessionState> UpdateAsync(DesignerDocumentSnapshot snapshot, CancellationToken token = default) => UpdateRecoverableAsync(snapshot, token);
	public Task<DesignerEditSet> FlushAsync(long version, CancellationToken token = default) => Document.FlushAsync(version, token);
	public Task<DesignerSessionState> SetPropertyAsync(long v, string id, string name, string value, CancellationToken t = default) => TrackMutationAsync(Document.SetPropertyAsync(v, id, name, value, t), t);
	public Task<DesignerSessionState> ResetPropertyAsync(long v, string id, string name, CancellationToken t = default) => TrackMutationAsync(Document.ResetPropertyAsync(v, id, name, t), t);
	public Task<DesignerSessionState> SetEventAsync(long v, string id, string eventName, string handler, CancellationToken t = default) => TrackMutationAsync(Document.SetEventAsync(v, id, eventName, handler, t), t);
	public Task<DesignerSessionState> AddElementAsync(long v, string parent, DesignerToolboxItemInfo item, string name, double x, double y, DesignerDropTarget? dropTarget = null, CancellationToken t = default) => TrackMutationAsync(Document.AddElementAsync(v, parent, item, name, x, y, dropTarget, t), t);
	public Task<DesignerSessionState> SetBoundsAsync(long v, string id, double x, double y, double width, double height, CancellationToken t = default) => TrackMutationAsync(Document.SetBoundsAsync(v, id, x, y, width, height, t), t);

	/// <summary>Moves or resizes several elements as one undoable edit (<c>design/set-bounds-batch</c>); a width and height of
	/// -1 only moves. Optional for a host: null when it does not implement the call.</summary>
	public async Task<DesignerSessionState?> SetBoundsBatchAsync(long v, DesignerBoundsEdit[] edits, CancellationToken t = default)
	{
		try {
			return await TrackMutationAsync(InvokeHostAsync<DesignerSessionState>("design/set-bounds-batch",
				new Dictionary<string, object?> { ["baseVersion"] = v, ["edits"] = edits }, t), t).ConfigureAwait(false);
		} catch (StreamJsonRpc.RemoteMethodNotFoundException) {
			return null;
		}
	}

	public Task<DesignerSessionState> DeleteElementsAsync(long v, string[] ids, CancellationToken t = default) => TrackMutationAsync(Document.DeleteElementsAsync(v, ids, t), t);
	public Task<DesignerSessionState> RenameAsync(long v, string id, string name, CancellationToken t = default) => TrackMutationAsync(Document.RenameAsync(v, id, name, t), t);
	public Task<DesignerSessionState> UndoAsync(long v, CancellationToken t = default) => TrackMutationAsync(Document.UndoAsync(v, t), t);
	public Task<DesignerSessionState> RedoAsync(long v, CancellationToken t = default) => TrackMutationAsync(Document.RedoAsync(v, t), t);
	public Task<DesignerSessionState> ReorderAsync(long v, string id, int delta, CancellationToken t = default) => TrackMutationAsync(Document.ReorderAsync(v, id, delta, t), t);
	public Task<DesignerCopyResult> CopyElementsAsync(long v, string[] ids, CancellationToken t = default) => Document.CopyElementsAsync(v, ids, t);
	public Task<DesignerSessionState> PasteElementsAsync(long v, string targetId, string[] snippets, string? afterId = null, CancellationToken t = default) => TrackMutationAsync(Document.PasteElementsAsync(v, targetId, snippets, afterId, t), t);
	/// <summary>Commits an edited list. "$items" is the element's one list and is not named, so a host with no other list
	/// needs no <c>propertyName</c> parameter; any other list row is.</summary>
	public Task<DesignerSessionState> SetItemsAsync(long v, string id, IReadOnlyList<DesignerCollectionItemEdit> items, string propertyName = "$items", CancellationToken t = default)
		=> TrackMutationAsync(propertyName == "$items" ? Document.SetItemsAsync(v, id, items, t)
			: InvokeHostAsync<DesignerSessionState>("design/set-items", new Dictionary<string, object?> { ["baseVersion"] = v, ["elementId"] = id, ["items"] = items, ["propertyName"] = propertyName }, t), t);
	public async Task<DesignerSessionState> SetThemeAsync(long v, string theme, CancellationToken t = default)
	{
		var state = await TrackMutationAsync(Document.SetThemeAsync(v, theme, t), t).ConfigureAwait(false);
		if (state.Accepted) requestedTheme = theme;
		return state;
	}

	/// <summary>The host's own context-menu verbs for the selection (<c>design/list-verbs</c>). Optional for a host: one
	/// that does not implement the call answers <see langword="null"/>, and the view stops asking. A multi-element
	/// selection also sends <c>elementIds</c> (v72); a host that only takes one element answers for the first.</summary>
	public async Task<DesignerVerbs?> ListVerbsAsync(long v, IReadOnlyList<string> elementIds, CancellationToken t = default)
	{
		try {
			return await InvokeHostAsync<DesignerVerbs>("design/list-verbs", VerbArguments(v, elementIds, null, null), t).ConfigureAwait(false);
		} catch (StreamJsonRpc.RemoteMethodNotFoundException) {
			return null;
		}
	}

	/// <summary>Runs a verb by the index the latest <see cref="ListVerbsAsync"/> for the same selection gave, with the text
	/// it asked for when it has an <see cref="DesignerVerbInfo.Input"/>.</summary>
	public Task<DesignerSessionState> InvokeVerbAsync(long v, IReadOnlyList<string> elementIds, int verbIndex, string? argument, CancellationToken t = default)
		=> TrackMutationAsync(InvokeHostAsync<DesignerSessionState>("design/invoke-verb", VerbArguments(v, elementIds, verbIndex, argument), t), t);

	// Optional arguments are sent only when used, so a host written before v72 still binds the call.
	static Dictionary<string, object?> VerbArguments(long v, IReadOnlyList<string> elementIds, int? verbIndex, string? argument)
	{
		var arguments = new Dictionary<string, object?> { ["baseVersion"] = v, ["elementId"] = elementIds.Count > 0 ? elementIds[0] : "" };
		if (elementIds.Count > 1) arguments["elementIds"] = elementIds.ToArray();
		if (verbIndex is { } index) arguments["verbIndex"] = index;
		if (argument != null) arguments["argument"] = argument;
		return arguments;
	}

	/// <summary>The frame for <paramref name="v"/> when the state said <see cref="DesignerSessionState.RenderPending"/>.</summary>
	public Task<DesignerSessionState> RenderAsync(long v, CancellationToken t = default)
		=> InvokeHostAsync<DesignerSessionState>("design/render", new Dictionary<string, object?> { ["baseVersion"] = v }, t);

	/// <summary>Where a toolbox item dropped at a design point would go, with the indicator to draw; null when the host
	/// has no drop planning (the view then appends to the selected container).</summary>
	public async Task<DesignerDropTarget?> PlanDropAsync(long v, string typeName, double x, double y, CancellationToken t = default)
	{
		try {
			return await InvokeHostAsync<DesignerDropTarget?>("design/plan-drop", new Dictionary<string, object?> { ["baseVersion"] = v, ["typeName"] = typeName, ["x"] = x, ["y"] = y }, t).ConfigureAwait(false);
		} catch (StreamJsonRpc.RemoteMethodNotFoundException) {
			return null;
		}
	}

	/// <summary>The source text after inserting a toolbox item at an offset of the text beside the designer (the source
	/// editor's own text, which may hold edits the host has not seen); null when the host cannot place it there.</summary>
	public async Task<string?> PlanSourceDropAsync(string text, int offset, string typeName, CancellationToken t = default)
	{
		try {
			return await InvokeHostAsync<string?>("design/plan-source-drop", new Dictionary<string, object?> { ["text"] = text, ["offset"] = offset, ["typeName"] = typeName }, t).ConfigureAwait(false);
		} catch (StreamJsonRpc.RemoteMethodNotFoundException) {
			return null;
		}
	}

	/// <summary>The suggestions for a property row whose <c>EditorKind</c> is "Suggestions", as they are now.</summary>
	public async Task<IReadOnlyList<string>> ListSuggestionsAsync(string elementId, string propertyName, CancellationToken t = default)
		=> await InvokeHostAsync<List<string>>("design/list-suggestions", new Dictionary<string, object?> { ["elementId"] = elementId, ["propertyName"] = propertyName }, t).ConfigureAwait(false);

	/// <summary>Any method of the host for this document: the session and document ids are added to the arguments.
	/// Extension code (a designer's code-behind provider) reaches its own host-specific calls through this.</summary>
	public Task<T> InvokeHostAsync<T>(string method, IReadOnlyDictionary<string, object?> arguments, CancellationToken t = default)
	{
		var all = new Dictionary<string, object?>(arguments) { ["sessionId"] = SessionId, ["documentId"] = DocumentId };
		return HostConnection.InvokeAsync<T>(method, all, t);
	}

	/// <summary>Replaces the pool's process and reopens every document it served from its last snapshot.</summary>
	public async Task<DesignerSessionState> RestartPoolAsync(CancellationToken token = default)
	{
		await pool.Recovery.RecoverAllAsync(connection, true, token).ConfigureAwait(false);
		return recoveredState ?? throw new IOException($"The {Launch.DesignerId} designer document was not recovered.");
	}

	static ContributedDesignerHostClient[] GetAffectedClients(Connection failed)
	{
		lock (clientsGate) return clients.Where(c => !c.disposed && ReferenceEquals(c.connection, failed)).ToArray();
	}

	async Task RestoreAsync(Connection replacement, CancellationToken token)
	{
		connection.HostExited -= OnHostExited;
		connection = replacement;
		RebindConnection(replacement);
		replacement.HostExited += OnHostExited;
		recoveredState = await Document.OpenAsync(RecoverySnapshot!, RecoveryViewport, token).ConfigureAwait(false);
		// The preview theme is not part of the source snapshot: a new process starts with its default one.
		if (recoveredState.Accepted && requestedTheme.Length > 0 && !string.Equals(recoveredState.DesignTheme, requestedTheme, StringComparison.OrdinalIgnoreCase))
			recoveredState = await Document.SetThemeAsync(recoveredState.Version, requestedTheme, token).ConfigureAwait(false);
		RecoveryCount++;
		Recovered?.Invoke(this, recoveredState);
	}

	void OnHostExited(object? sender, EventArgs e) => _ = pool.Recovery.RecoverAllAsync(connection, false, CancellationToken.None);

	public void Dispose()
	{
		if (disposed) return;
		disposed = true;
		connection.HostExited -= OnHostExited;
		DetachHostConnection();
		lock (clientsGate) clients.Remove(this);
		_ = EndSessionAsync(connection);
	}

	/// <summary>Tells the host to forget the document, then gives the connection back. Nobody waits for it: the view is gone, and
	/// a host that does not answer is given up after a moment.</summary>
	async Task EndSessionAsync(Connection ending)
	{
		try { await ShutdownAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); } catch { }
		pool.Broker.Release(ending);
	}

	sealed class Connection : DesignerHostProcessClient
	{
		readonly ContributedDesignerLaunch launch;

		public Connection(ContributedDesignerLaunch launch) => this.launch = launch;

		public Task StartConnectionAsync(CancellationToken token) => StartAsync(token);

		protected override string GetChildDllPath() => launch.HostDll;

		protected override void ConfigureStart(DesignerHostStart start)
		{
			if (!launch.IsExecutable)
				return;
			start.Program = launch.HostDll;
			start.CommandLine = port => $"--port {port} --token {start.Token}";
		}

		protected override void ConfigureChildProcess(ProcessStartInfo startInfo) => launch.Launcher?.ConfigureProcess(startInfo);

		protected override string BuildCommandLine(string childDll, int port, string token)
			=> launch.RuntimeConfigPath == null
				? base.BuildCommandLine(childDll, port, token)
				: new DesignerHostLaunchSpec {
					RuntimeConfigPath = launch.RuntimeConfigPath,
					DepsFilePath = launch.DepsFilePath ?? "",
					AppBinPath = Path.GetDirectoryName(launch.RuntimeConfigPath),
					IncludeAppBin = true,
				}.BuildCommandLine(childDll, port, token);
	}
}
