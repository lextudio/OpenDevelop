using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.AspNetCore;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Editor.Bookmarks;
using ICSharpCode.SharpDevelop.Project;
using OpenDevelop.Extensibility;

namespace TypeScriptBinding;

/// <summary>What a script debug session runs: a Node process or a browser. It ends when the target exits.</summary>
internal interface IDebugTarget
{
	Task Exited { get; }
	string ExitText { get; }
	void Kill();
	ValueTask DisposeAsync();
}

sealed class NodeTarget(NodeInspectorProcess process) : IDebugTarget
{
	public Task Exited => process.Exited;
	public string ExitText => "Exited with code " + (process.Exited.IsCompleted ? process.Exited.Result.ToString() : "?");
	public void Kill() => process.Kill();
	public ValueTask DisposeAsync() => process.DisposeAsync();
}

sealed class BrowserTarget(BlazorBrowserDebugRuntime runtime, string profile) : IDebugTarget
{
	public Task Exited => runtime.Closed;
	public string ExitText => "Browser closed.";
	public void Kill() => _ = DisposeAsync().AsTask();

	public async ValueTask DisposeAsync()
	{
		try { await runtime.DisposeAsync().ConfigureAwait(false); }
		finally { await DeleteProfileAsync(profile).ConfigureAwait(false); }
	}

	public static async Task DeleteProfileAsync(string profile)
	{
		if (!await BrowserProfileDirectory.DeleteAsync(profile).ConfigureAwait(false))
			LoggingService.Warn("The profile of the debug browser could not be deleted: " + profile);
	}
}

/// <summary>
/// Debugs a script program over CDP: a Node program started under <c>--inspect-brk</c>, or a page in an isolated browser. It keeps the
/// inspector's breakpoints equal to the IDE's breakpoint bookmarks for files of the workspace, shows where the program stops and
/// lets the Continue, Step and Stop commands drive it. It uses the same CDP client and pause model as the Blazor browser session.
/// </summary>
internal sealed class ScriptDebugSession : IExternalDebugSession, IExternalDebugInspection, IAsyncDisposable
{
	readonly IDebugTarget process;
	readonly bool isNode;
	readonly BrowserDebugSession cdp;
	readonly BlazorDebugClient client;
	readonly string root;
	readonly List<NodeSourceMap> maps;
	readonly object mapsGate = new();
	readonly string webRoot;
	readonly Dictionary<string, Task> loadingMaps = new();

	IReadOnlyList<NodeSourceMap> Maps { get { lock (mapsGate) return maps.ToArray(); } }
	readonly long trustEpoch;
	readonly SemaphoreSlim syncGate = new(1, 1);
	int ended;
	// --inspect-brk stops before the program's first statement. That pause is how the IDE gets to set its breakpoints, not
	// something to show: the first pause is resumed silently.
	int entryPending;
	bool suppressEntryLocation;

	ScriptDebugSession(IDebugTarget process, bool isNode, BrowserDebugSession cdp, BlazorDebugClient client, string root, long trustEpoch, string webRoot = null)
	{
		this.process = process;
		this.isNode = isNode;
		entryPending = isNode ? 1 : 0;
		this.cdp = cdp;
		this.client = client;
		this.root = Path.GetFullPath(root);
		// Compiled TypeScript carries .js.map files: breakpoints and stops are translated through them.
		maps = new List<NodeSourceMap>(NodeSourceMap.Discover(this.root));
		this.webRoot = webRoot;
		this.trustEpoch = trustEpoch;
	}

	/// <summary>Registered with <see cref="NodeDebug.Starter"/>. Demands RunProgram before a process exists.</summary>
	public static async Task StartAsync(NodeDebugRequest request)
	{
		WorkspaceTrust.ThrowIfDenied(TrustCapability.RunProgram);
		if (ExternalDebugSessions.Current != null)
			throw new InvalidOperationException("A debug session is already running. Stop it first.");
		long epoch = WorkspaceTrust.CaptureEpoch();
		TaskService.BuildMessageViewCategory.AppendLine("> " + request.Description + " (debugging)");
		var launched = await NodeInspectorLauncher.LaunchAsync(request.NodeExecutable, request.Arguments, request.WorkingDirectory,
			line => TaskService.BuildMessageViewCategory.AppendLine(line), environment: request.Environment).ConfigureAwait(false);
		BrowserDebugSession cdp = null;
		BlazorDebugClient client = null;
		ScriptDebugSession session = null;
		try {
			cdp = await BrowserDebugSession.ConnectAsync(launched.InspectUri).ConfigureAwait(false);
			client = await BlazorDebugClient.AttachAsync(cdp).ConfigureAwait(false);
			client.UrlPatternFactory = BlazorDebugClient.V8SourceUrlPattern;
			session = new ScriptDebugSession(new NodeTarget(launched), true, cdp, client, request.Root, epoch);
			session.Hook();
			foreach (var file in session.BreakpointFiles())
				await session.SyncFileAsync(file).ConfigureAwait(false);
			// A workspace switch while the program was starting: do not release it into the new one.
			if (WorkspaceTrust.CaptureEpoch() != epoch)
				throw new OperationCanceledException("The workspace changed while the debugger was starting.");
			SD.MainThread.InvokeIfRequired(() => ExternalDebugSessions.Register(session));
			await cdp.Domains.RunIfWaitingForDebuggerAsync().ConfigureAwait(false);
		} catch {
			if (session != null)
				await session.EndAsync().ConfigureAwait(false);
			else {
				if (client != null) await client.DisposeAsync().ConfigureAwait(false);
				if (cdp != null) await cdp.DisposeAsync().ConfigureAwait(false);
				await launched.DisposeAsync().ConfigureAwait(false);
			}
			throw;
		}
	}

	/// <summary>Registered with <see cref="BrowserDebug.Starter"/>: opens the configuration's page in an isolated Chromium and debugs it.</summary>
	public static async Task StartBrowserAsync(LaunchConfiguration configuration, string workspaceRoot)
	{
		WorkspaceTrust.ThrowIfDenied(TrustCapability.RunProgram);
		if (ExternalDebugSessions.Current != null)
			throw new InvalidOperationException("A debug session is already running. Stop it first.");
		string url = configuration.Url;
		if (string.IsNullOrEmpty(url) && !string.IsNullOrEmpty(configuration.File))
			url = new Uri(Path.GetFullPath(configuration.File, workspaceRoot)).AbsoluteUri;
		if (string.IsNullOrEmpty(url))
			throw new InvalidOperationException("The configuration needs a \"url\" or a \"file\".");
		string browser = ChromiumExecutableLocator.FindInstalled();
		if (browser == null)
			throw new InvalidOperationException("No Chrome, Edge or Chromium was found.");
		long epoch = WorkspaceTrust.CaptureEpoch();
		int port = BrowserDebugPortAllocator.FindFreePort();
		string profile = Path.Combine(Path.GetTempPath(), "OpenDevelop-js-debug-" + Guid.NewGuid().ToString("N"));
		// Start on a blank page: breakpoints are set first, then the page is opened, so its first scripts can stop.
		if (!BlazorBrowserDebugLauncher.TryCreate(browser, "about:blank", profile, port, out var startInfo))
			throw new InvalidOperationException("Could not start the browser.");
		TaskService.BuildMessageViewCategory.AppendLine("> " + configuration.Name + " (debugging " + url + ")");
		string webRoot = string.IsNullOrEmpty(configuration.WebRoot) ? workspaceRoot : Path.GetFullPath(configuration.WebRoot, workspaceRoot);
		BlazorBrowserDebugRuntime runtime;
		try {
			runtime = await BlazorBrowserDebugRuntime.StartPageAsync(startInfo, new Uri("http://127.0.0.1:" + port), TimeSpan.FromSeconds(30)).ConfigureAwait(false);
		} catch {
			await BrowserTarget.DeleteProfileAsync(profile).ConfigureAwait(false);
			throw;
		}
		var target = new BrowserTarget(runtime, profile);
		BlazorDebugClient client = null;
		ScriptDebugSession session = null;
		try {
			client = await BlazorDebugClient.AttachAsync(runtime.Session).ConfigureAwait(false);
			client.UrlPatternFactory = file => file.Contains("://") ? BlazorDebugClient.ExactUrlPattern(file) : BlazorDebugClient.WebSourceUrlPattern(file, webRoot);
			session = new ScriptDebugSession(target, false, runtime.Session, client, workspaceRoot, epoch, webRoot);
			client.UrlToFile = session.ScriptFile;
			session.Hook();
			client.ScriptAboutToRun += session.OnScriptAboutToRun;
			foreach (var file in session.BreakpointFiles())
				await session.SyncFileAsync(file).ConfigureAwait(false);
			if (WorkspaceTrust.CaptureEpoch() != epoch)
				throw new OperationCanceledException("The workspace changed while the debugger was starting.");
			SD.MainThread.InvokeIfRequired(() => ExternalDebugSessions.Register(session));
			await runtime.Session.Domains.SetScriptInstrumentationBreakpointAsync().ConfigureAwait(false);
			await runtime.Session.Domains.NavigateAsync(url).ConfigureAwait(false);
		} catch {
			if (session != null)
				await session.EndAsync().ConfigureAwait(false);
			else {
				if (client != null) await client.DisposeAsync().ConfigureAwait(false);
				await target.DisposeAsync().ConfigureAwait(false);
			}
			throw;
		}
	}

	void Hook()
	{
		client.Paused += OnPaused;
		client.PauseStateChanged += OnPauseStateChanged;
		client.Resumed += OnResumed;
		// Node stays alive while a debugger is attached and says it is done with this event: end the connection so it can exit.
		cdp.EventReceived += OnCdpEvent;
		_ = process.Exited.ContinueWith(_ => EndAsync(), TaskScheduler.Default);
		_ = cdp.Closed.ContinueWith(_ => EndAsync(), TaskScheduler.Default);
		SD.MainThread.InvokeIfRequired(() => {
			SD.BookmarkManager.BookmarkAdded += OnBookmarkAdded;
			SD.BookmarkManager.BookmarkRemoved += OnBookmarkRemoved;
			foreach (var bookmark in SD.BookmarkManager.Bookmarks.Where(b => b is IBreakpointBookmark))
				((IBreakpointBookmark)bookmark).IsEnabledChanged += OnEnabledChanged;
			var trust = SD.GetService<IWorkspaceTrustService>();
			if (trust != null)
				trust.TrustChanged += OnTrustChanged;
		});
	}

	// The local file a page's script URL stands for: a file URL's own path, or the URL path below the web root.
	string ScriptFile(string url)
	{
		if (BlazorDebugClient.LocalPathOf(url) is { } local)
			return local;
		return BlazorDebugClient.WebUrlToFile(url, webRoot);
	}

	// A page script announces its source map (a data: URL of a dev server, or a .map next to it): load it so breakpoints and stops translate.
	void OnScriptParsed(JsonElement parameters)
	{
		string url = parameters.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
		string mapUrl = parameters.TryGetProperty("sourceMapURL", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
		if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(mapUrl) || ScriptFile(url) is not { } generated)
			return;
		lock (mapsGate) {
			if (loadingMaps.ContainsKey(url))
				return;
			loadingMaps[url] = null;
		}
		var loading = Task.Run(async () => {
			try {
				string json = await ReadMapAsync(url, mapUrl).ConfigureAwait(false);
				if (json == null)
					return;
				var map = NodeSourceMap.Parse(json, (sourceRoot, source) => ResolveWebSource(url, sourceRoot, source), generated);
				if (map == null)
					return;
				lock (mapsGate) {
					maps.RemoveAll(existing => NodeSourceMap.SamePath(existing.GeneratedFile, generated));
					maps.Add(map);
				}
				// Breakpoints already set in the original files move to this script.
				foreach (string source in map.Sources.Where(File.Exists))
					await SyncFileAsync(source).ConfigureAwait(false);
			} catch (Exception ex) {
				AddInLog.Log.Warn("Unable to load the source map of '" + url + "': " + ex.Message);
			}
		});
		// Kept after it finishes: a script that runs again (a reload) must not wait for, or reload, a map it already has.
		lock (mapsGate) loadingMaps[url] = loading;
	}

	// The page is stopped before a script runs: let its source map arrive and its breakpoints be set, then run it.
	void OnScriptAboutToRun(string scriptId)
	{
		Task.Run(async () => {
			try {
				string url = client.UrlOfScript(scriptId);
				Task loading;
				lock (mapsGate) loading = url != null && loadingMaps.TryGetValue(url, out var task) ? task : null;
				if (loading != null)
					await Task.WhenAny(loading, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
			} catch (Exception ex) {
				AddInLog.Log.Warn("Waiting for a source map failed: " + ex.Message);
			}
			try { await client.ResumeAsync().ConfigureAwait(false); }
			catch (Exception) { /* the page went away */ }
		});
	}

	static async Task<string> ReadMapAsync(string scriptUrl, string mapUrl)
	{
		if (mapUrl.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) {
			int comma = mapUrl.IndexOf(',');
			if (comma < 0)
				return null;
			string payload = mapUrl.Substring(comma + 1);
			return mapUrl.Substring(0, comma).EndsWith(";base64", StringComparison.OrdinalIgnoreCase)
				? System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(payload))
				: Uri.UnescapeDataString(payload);
		}
		if (!Uri.TryCreate(new Uri(scriptUrl), mapUrl, out var resolved))
			return null;
		if (resolved.IsFile)
			return File.Exists(resolved.LocalPath) ? File.ReadAllText(resolved.LocalPath) : null;
		using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(5) };
		return await http.GetStringAsync(resolved).ConfigureAwait(false);
	}

	// A source entry of a page's map is a URL below the page, an absolute file path or a path relative to the script.
	string ResolveWebSource(string scriptUrl, string sourceRoot, string source)
	{
		string combined = string.IsNullOrEmpty(sourceRoot) ? source : sourceRoot.TrimEnd('/') + "/" + source;
		if (Path.IsPathRooted(combined) && File.Exists(combined))
			return combined;
		if (Uri.TryCreate(new Uri(scriptUrl), combined, out var uri))
			return uri.IsFile ? uri.LocalPath : ScriptFile(uri.AbsoluteUri) ?? combined;
		return combined;
	}

	void OnCdpEvent(string method, JsonElement parameters)
	{
		if (!isNode && method == "Debugger.scriptParsed")
			OnScriptParsed(parameters);
		if (isNode && method == "Runtime.executionContextDestroyed")
			_ = EndAsync();
	}

	// The program belongs to the workspace it was started for: closing it, opening another or changing its trust ends the session.
	void OnTrustChanged(object sender, EventArgs e)
	{
		if (WorkspaceTrust.CaptureEpoch() != trustEpoch || !WorkspaceTrust.IsAllowed(TrustCapability.RunProgram))
			Stop();
	}

	public bool IsPaused => client.IsPaused;
	public long PauseVersion => client.PauseVersion;

	public void ShowSelectedFrame()
	{
		var frames = GetStackFrames();
		var frame = frames.FirstOrDefault(item => item.Id == ExternalDebugSessions.SelectedFrameId) ?? frames.FirstOrDefault(item => !string.IsNullOrEmpty(item.FilePath));
		if (frame != null && !string.IsNullOrEmpty(frame.FilePath))
			SD.Debugger.JumpToCurrentLine(frame.FilePath, frame.Line, frame.Column, frame.Line, frame.Column + 1);
	}

	public IReadOnlyList<ExternalStackFrame> GetStackFrames() => client.GetPausedCallFrames().EnumerateArray()
		.Select(frame => {
			var location = frame.TryGetProperty("location", out var value) ? value : default;
			string file = client.UrlToFile(client.UrlOf(frame));
			int line = ReadNumber(location, "lineNumber"), column = ReadNumber(location, "columnNumber");
			var shown = ToOriginal(file, line, column);
			return new ExternalStackFrame(ReadString(frame, "callFrameId"), ReadString(frame, "functionName"), shown.File, shown.Line + 1, shown.Column + 1);
		}).ToArray();

	public async Task<IReadOnlyList<ExternalDebugValue>> GetLocalsAsync(string frameId, CancellationToken cancellationToken)
	{
		foreach (var frame in client.GetPausedCallFrames().EnumerateArray()) {
			if (ReadString(frame, "callFrameId") != frameId || !frame.TryGetProperty("scopeChain", out var scopes) || scopes.ValueKind != JsonValueKind.Array)
				continue;
			var values = new List<ExternalDebugValue>();
			foreach (var scope in scopes.EnumerateArray()) {
				// "local" holds the variables and arguments of the function, "block" those of an enclosing block.
				var type = ReadString(scope, "type");
				if (type != "local" && type != "block" || !scope.TryGetProperty("object", out var obj))
					continue;
				var objectId = ReadString(obj, "objectId");
				if (!string.IsNullOrEmpty(objectId))
					values.AddRange(await GetChildrenAsync(objectId, cancellationToken).ConfigureAwait(false));
			}
			return values;
		}
		return Array.Empty<ExternalDebugValue>();
	}

	public async Task<IReadOnlyList<ExternalDebugValue>> GetChildrenAsync(string objectId, CancellationToken cancellationToken)
	{
		var response = await client.GetPropertiesAsync(objectId, cancellationToken).ConfigureAwait(false);
		var values = new List<ExternalDebugValue>();
		if (response.TryGetProperty("result", out var properties) && properties.ValueKind == JsonValueKind.Array)
			foreach (var property in properties.EnumerateArray())
				if (property.TryGetProperty("value", out var propertyValue))
					values.Add(ToValue(ReadString(property, "name"), propertyValue));
		return values;
	}

	public async Task<ExternalDebugValue> EvaluateAsync(string frameId, string expression, CancellationToken cancellationToken)
	{
		var response = await client.EvaluateOnCallFrameAsync(frameId, expression, cancellationToken).ConfigureAwait(false);
		if (response.TryGetProperty("exceptionDetails", out var error))
			throw new InvalidOperationException(error.TryGetProperty("exception", out var exception) && ReadString(exception, "description") is { } text ? text : error.GetRawText());
		return ToValue(expression, response.GetProperty("result"));
	}

	static ExternalDebugValue ToValue(string name, JsonElement value) => new(name,
		value.TryGetProperty("value", out var scalar) ? scalar.ToString() : ReadString(value, "description"),
		ReadString(value, "type"), ReadString(value, "objectId"));

	static string ReadString(JsonElement value, string property) =>
		value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;

	static int ReadNumber(JsonElement value, string property) =>
		value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var item) && item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var number) ? number : 0;

	public void Continue() => Run(client.ResumeAsync);
	public void StepInto() => Run(client.StepIntoAsync);
	public void StepOver() => Run(client.StepOverAsync);
	public void StepOut() => Run(client.StepOutAsync);

	public void Stop()
	{
		process.Kill();
		_ = EndAsync();
	}

	static void Run(Func<CancellationToken, Task> command)
	{
		Task.Run(async () => {
			try { await command(default).ConfigureAwait(false); }
			catch (Exception ex) { AddInLog.Log.Warn("Node debug command failed: " + ex.Message); }
		});
	}

	bool InWorkspace(string file) =>
		file != null && Path.GetFullPath(file).StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

	List<string> BreakpointFiles() =>
		SD.MainThread.InvokeIfRequired(() => SD.BookmarkManager.Bookmarks
			.Where(b => b is IBreakpointBookmark && b.FileName != null && InWorkspace(b.FileName.ToString()))
			.Select(b => b.FileName.ToString())
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList());

	async Task SyncFileAsync(string file)
	{
		await syncGate.WaitAsync().ConfigureAwait(false);
		try {
			var lines = SD.MainThread.InvokeIfRequired(() => SD.BookmarkManager.Bookmarks
				.Where(b => b is IBreakpointBookmark { IsEnabled: true } && b.FileName != null && string.Equals(b.FileName.ToString(), file, StringComparison.OrdinalIgnoreCase))
				.Select(b => b.LineNumber)
				.ToList());
			// An original TypeScript file: its lines move to the generated script a source map names.
			var map = Maps.FirstOrDefault(m => m.HasSource(file));
			if (map == null) {
				await client.SetBreakpointsAsync(file, lines).ConfigureAwait(false);
				return;
			}
			var generated = new List<int>();
			foreach (int line in lines)
				if (map.TryGetGeneratedLine(file, line - 1, out int generatedLine, out _))
					generated.Add(generatedLine + 1);
			await client.SetBreakpointsAsync(file, generated, default, map.GeneratedFile).ConfigureAwait(false);
		} finally {
			syncGate.Release();
		}
	}

	void SyncSoon(string file)
	{
		if (!InWorkspace(file) || Volatile.Read(ref ended) != 0)
			return;
		Task.Run(async () => {
			try { await SyncFileAsync(file).ConfigureAwait(false); }
			catch (Exception ex) { AddInLog.Log.Warn("Unable to update the Node breakpoints of '" + file + "': " + ex.Message); }
		});
	}

	void OnBookmarkAdded(object sender, BookmarkEventArgs e)
	{
		if (e.Bookmark is IBreakpointBookmark breakpoint) {
			breakpoint.IsEnabledChanged -= OnEnabledChanged;
			breakpoint.IsEnabledChanged += OnEnabledChanged;
			SyncSoon(e.Bookmark.FileName?.ToString());
		}
	}

	void OnBookmarkRemoved(object sender, BookmarkEventArgs e)
	{
		if (e.Bookmark is IBreakpointBookmark breakpoint) {
			breakpoint.IsEnabledChanged -= OnEnabledChanged;
			SyncSoon(e.Bookmark.FileName?.ToString());
		}
	}

	void OnEnabledChanged(object sender, EventArgs e) => SyncSoon((sender as SDBookmark)?.FileName?.ToString());

	// A position in a generated script becomes the TypeScript position its map names; anything unmapped stays as it is.
	(string File, int Line, int Column) ToOriginal(string file, int line, int column)
	{
		if (file == null)
			return (file, line, column);
		var map = Maps.FirstOrDefault(m => NodeSourceMap.SamePath(m.GeneratedFile, file));
		return map != null && map.TryGetOriginal(line, column, out string original, out int originalLine, out int originalColumn)
			? (original, originalLine, originalColumn)
			: (file, line, column);
	}

	void OnPaused(BlazorPauseLocation location)
	{
		var shown = ToOriginal(location.File, location.Line - 1, location.Column - 1);
		location = new BlazorPauseLocation(shown.File, shown.Line + 1, shown.Column + 1);
		if (suppressEntryLocation) {
			suppressEntryLocation = false;
			return;
		}
		SD.MainThread.InvokeAsyncAndForget(() => {
			if (!ReferenceEquals(ExternalDebugSessions.Current, this) || !client.IsPaused)
				return;
			ExternalDebugSessions.FocusBrowser();
			ExternalDebugSessions.SelectedFrameId = GetStackFrames().FirstOrDefault(frame => !string.IsNullOrEmpty(frame.FilePath))?.Id;
			SD.Debugger.JumpToCurrentLine(location.File, location.Line, location.Column, location.Line, location.Column + 1);
			ExternalDebugSessions.NotifyChanged();
		});
	}

	void OnPauseStateChanged()
	{
		if (Interlocked.Exchange(ref entryPending, 0) == 1) {
			suppressEntryLocation = true;
			Continue();
			return;
		}
		ShowPauseState();
	}

	void ShowPauseState() => SD.MainThread.InvokeAsyncAndForget(() => {
		if (!ReferenceEquals(ExternalDebugSessions.Current, this) || !client.IsPaused)
			return;
		// The Callstack, Locals, Watch and Console pads read an external session only while it has the focus.
		ExternalDebugSessions.FocusBrowser();
		ExternalDebugSessions.SelectedFrameId = GetStackFrames().FirstOrDefault(frame => !string.IsNullOrEmpty(frame.FilePath))?.Id;
		ExternalDebugSessions.NotifyChanged();
	});

	void OnResumed() => SD.MainThread.InvokeAsyncAndForget(() => {
		if (!ReferenceEquals(ExternalDebugSessions.Current, this) || client.IsPaused)
			return;
		ExternalDebugSessions.SelectedFrameId = null;
		SD.Debugger.RemoveCurrentLineMarker();
		ExternalDebugSessions.NotifyChanged();
	});

	/// <summary>Ends the session once: disconnects (which lets Node exit), kills a program that is still running, and unregisters.</summary>
	async Task EndAsync()
	{
		if (Interlocked.Exchange(ref ended, 1) != 0)
			return;
		client.Paused -= OnPaused;
		client.PauseStateChanged -= OnPauseStateChanged;
		client.Resumed -= OnResumed;
		cdp.EventReceived -= OnCdpEvent;
		SD.MainThread.InvokeAsyncAndForget(() => {
			ExternalDebugSessions.Unregister(this);
			SD.BookmarkManager.BookmarkAdded -= OnBookmarkAdded;
			SD.BookmarkManager.BookmarkRemoved -= OnBookmarkRemoved;
			foreach (var bookmark in SD.BookmarkManager.Bookmarks.Where(b => b is IBreakpointBookmark))
				((IBreakpointBookmark)bookmark).IsEnabledChanged -= OnEnabledChanged;
			var trust = SD.GetService<IWorkspaceTrustService>();
			if (trust != null)
				trust.TrustChanged -= OnTrustChanged;
			if (ExternalDebugSessions.Current == null)
				SD.Debugger.RemoveCurrentLineMarker();
		});
		await client.DisposeAsync().ConfigureAwait(false);
		await cdp.DisposeAsync().ConfigureAwait(false);
		// Disconnected, a finished program exits by itself; one still running (Stop, a workspace switch) is killed.
		if (!process.Exited.IsCompleted) {
			var finished = await Task.WhenAny(process.Exited, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
			if (finished != process.Exited)
				process.Kill();
		}
		TaskService.BuildMessageViewCategory.AppendLine(process.ExitText);
		await process.DisposeAsync().ConfigureAwait(false);
	}

	public ValueTask DisposeAsync() => new(EndAsync());
}
