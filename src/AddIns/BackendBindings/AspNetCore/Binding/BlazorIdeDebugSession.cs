using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Editor.Bookmarks;
using OpenDevelop.Extensibility;

namespace ICSharpCode.AspNetCore.AddIn;

/// <summary>
/// The IDE side of debugging a Blazor WebAssembly app in the browser: keeps the browser's breakpoints equal to the IDE's breakpoint
/// bookmarks for files of the project, shows where the debuggee stops, and lets the Continue, Step and Stop commands drive it.
/// </summary>
internal sealed class BlazorIdeDebugSession : IExternalDebugSession, IExternalDebugInspection, IAsyncDisposable
{
	readonly BlazorDebugClient client;
	readonly string[] projectDirectories;
	readonly Action stop;
	// One sync at a time, and each reads the bookmarks only once it holds the gate: the last sync to run always sends the newest state.
	readonly SemaphoreSlim syncGate = new(1, 1);
	int disposed;

	BlazorIdeDebugSession(BlazorDebugClient client, IEnumerable<string> projectDirectories, Action stop)
	{
		this.client = client;
		this.projectDirectories = projectDirectories.Select(Path.GetFullPath).ToArray();
		this.stop = stop;
	}

	/// <summary>Registers the session with the IDE and binds the breakpoints that already exist.</summary>
	public static async Task<BlazorIdeDebugSession> StartAsync(BlazorDebugClient client, string projectDirectory, Action stop)
		=> await StartAsync(client, new[] { projectDirectory }, stop).ConfigureAwait(false);

	public static async Task<BlazorIdeDebugSession> StartAsync(BlazorDebugClient client, IEnumerable<string> projectDirectories, Action stop)
	{
		var session = new BlazorIdeDebugSession(client, projectDirectories, stop);
		client.UrlToFile = url => BlazorDebugClient.LocalPathOf(url) ?? session.WebUrlToProjectFile(url);
		client.Paused += session.OnPaused;
		client.PauseStateChanged += session.OnPauseStateChanged;
		client.Resumed += session.OnResumed;
		SD.MainThread.InvokeIfRequired(() => {
			SD.BookmarkManager.BookmarkAdded += session.OnBookmarkAdded;
			SD.BookmarkManager.BookmarkRemoved += session.OnBookmarkRemoved;
			foreach (var bookmark in SD.BookmarkManager.Bookmarks.Where(b => b is IBreakpointBookmark))
				((IBreakpointBookmark)bookmark).IsEnabledChanged += session.OnEnabledChanged;
		});
		try {
			foreach (var file in session.BreakpointFiles())
				await session.SyncFileAsync(file).ConfigureAwait(false);
			// Registration notifies debugger pads, which must be refreshed on the UI thread.
			SD.MainThread.InvokeIfRequired(() => ExternalDebugSessions.Register(session));
			if (client.IsPaused) session.OnPauseStateChanged();
			return session;
		} catch {
			await session.DisposeAsync().ConfigureAwait(false);
			throw;
		}
	}

	public bool IsPaused => client.IsPaused;
	public long PauseVersion => client.PauseVersion;
	public void ShowSelectedFrame()
	{
		var frames = GetStackFrames();
		var frame = frames.FirstOrDefault(item => item.Id == ExternalDebugSessions.SelectedFrameId) ?? frames.FirstOrDefault(item => !string.IsNullOrEmpty(item.FilePath));
		if (frame != null && !string.IsNullOrEmpty(frame.FilePath)) SD.Debugger.JumpToCurrentLine(frame.FilePath, frame.Line, frame.Column, frame.Line, frame.Column + 1);
	}
	public IReadOnlyList<ExternalStackFrame> GetStackFrames() => client.GetPausedCallFrames().EnumerateArray()
		.Select(frame => {
			var location = frame.TryGetProperty("location", out var value) ? value : default;
			return new ExternalStackFrame(ReadString(frame, "callFrameId"), ReadString(frame, "functionName"),
				client.UrlToFile(client.UrlOf(frame)), ReadNumber(location, "lineNumber") + 1, ReadNumber(location, "columnNumber") + 1);
		}).ToArray();

	public async Task<IReadOnlyList<ExternalDebugValue>> GetLocalsAsync(string frameId, CancellationToken cancellationToken)
	{
		var frames = client.GetPausedCallFrames();
		foreach (var frame in frames.EnumerateArray()) {
			if (ReadString(frame, "callFrameId") != frameId || !frame.TryGetProperty("scopeChain", out var scopes) || scopes.ValueKind != JsonValueKind.Array) continue;
			var values = new List<ExternalDebugValue>();
			foreach (var scope in scopes.EnumerateArray()) {
				if (ReadString(scope, "type") != "local" || !scope.TryGetProperty("object", out var obj)) continue;
				var objectId = ReadString(obj, "objectId");
				if (string.IsNullOrEmpty(objectId)) continue;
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
				if (property.TryGetProperty("value", out var propertyValue)) values.Add(ToValue(ReadString(property, "name"), propertyValue));
		return values;
	}

	public async Task<ExternalDebugValue> EvaluateAsync(string frameId, string expression, CancellationToken cancellationToken)
	{
		var response = await client.EvaluateOnCallFrameAsync(frameId, expression, cancellationToken).ConfigureAwait(false);
		if (response.TryGetProperty("exceptionDetails", out var error)) throw new InvalidOperationException(error.GetRawText());
		return ToValue(expression, response.GetProperty("result"));
	}

	static ExternalDebugValue ToValue(string name, JsonElement value) => new(name,
		value.TryGetProperty("value", out var scalar) ? FormatScalar(scalar) : ReadString(value, "description"),
		ReadString(value, "type"), ReadString(value, "objectId"));
	/// <summary>The proxy writes every JavaScript number as a double (<c>41.0</c>); show a whole one the way the managed debugger does.</summary>
	internal static string FormatScalar(JsonElement scalar) =>
		scalar.ValueKind == JsonValueKind.Number && scalar.TryGetDouble(out var number) && number == Math.Floor(number) && Math.Abs(number) < 1e15
			? ((long)number).ToString(System.Globalization.CultureInfo.InvariantCulture)
			: scalar.ToString();
	static string ReadString(JsonElement value, string property) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;
	static int ReadNumber(JsonElement value, string property) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var item) && item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var number) ? number : 0;
	public void Continue() => Run(client.ResumeAsync);
	public void StepInto() => Run(client.StepIntoAsync);
	public void StepOver() => Run(client.StepOverAsync);
	public void StepOut() => Run(client.StepOutAsync);
	public void Stop() => stop();

	static void Run(Func<System.Threading.CancellationToken, Task> command)
	{
		Task.Run(async () => {
			try { await command(default).ConfigureAwait(false); }
			catch (Exception ex) { AddInLog.Log.Warn("Blazor debug command failed: " + ex.Message); }
		});
	}

	bool InProject(string file) =>
		file != null && projectDirectories.Any(directory => Path.GetFullPath(file).StartsWith(directory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

	/// <summary>The files of the project that have a breakpoint bookmark, enabled or not (a disabled one must still clear its line).</summary>
	List<string> BreakpointFiles() =>
		SD.MainThread.InvokeIfRequired(() => SD.BookmarkManager.Bookmarks
			.Where(b => b is IBreakpointBookmark && b.FileName != null && InProject(b.FileName.ToString()))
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
			// A script of the app (JS interop) is served over http: the proxy knows .NET sources by their full path, the page's scripts by URL.
			string urlRegex = IsPageScript(file) ? BlazorDebugClient.WebSourceUrlPattern(file, WebRootOf(file)) : null;
			await client.SetBreakpointsAsync(file, lines, default, null, urlRegex).ConfigureAwait(false);
		} finally {
			syncGate.Release();
		}
	}

	// The file of the project's wwwroot that a page script URL serves, or null when no project holds it.
	string WebUrlToProjectFile(string url)
	{
		foreach (string directory in projectDirectories) {
			string file = BlazorDebugClient.WebUrlToFile(url, Path.Combine(directory, "wwwroot"));
			if (file != null && File.Exists(file))
				return file;
		}
		return null;
	}

	internal static bool IsPageScript(string file) =>
		file != null && (file.EndsWith(".js", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase));

	// The folder a page's URLs start at: wwwroot of the project that holds the file, else the project folder.
	string WebRootOf(string file)
	{
		foreach (string directory in projectDirectories) {
			string wwwroot = Path.Combine(directory, "wwwroot");
			if (file.StartsWith(wwwroot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
				return wwwroot;
		}
		return projectDirectories.FirstOrDefault(directory => file.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) ?? Path.GetDirectoryName(file);
	}

	void SyncSoon(string file)
	{
		if (!InProject(file) || Volatile.Read(ref disposed) != 0)
			return;
		// Bookmark events fire inside the UI-thread change; read the settled state from the thread pool.
		Task.Run(async () => {
			try { await SyncFileAsync(file).ConfigureAwait(false); }
			catch (Exception ex) { AddInLog.Log.Warn("Unable to update the Blazor breakpoints of '" + file + "': " + ex.Message); }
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

	void OnPaused(BlazorPauseLocation location)
	{
		SD.MainThread.InvokeAsyncAndForget(() => {
			if (!ReferenceEquals(ExternalDebugSessions.Current, this) || !client.IsPaused) return;
			ExternalDebugSessions.SelectedFrameId = GetStackFrames().FirstOrDefault(frame => !string.IsNullOrEmpty(frame.FilePath))?.Id;
			SD.Debugger.JumpToCurrentLine(location.File, location.Line, location.Column, location.Line, location.Column + 1);
			ExternalDebugSessions.NotifyChanged();
		});
	}

	void OnPauseStateChanged() => SD.MainThread.InvokeAsyncAndForget(() => {
		if (!ReferenceEquals(ExternalDebugSessions.Current, this) || !client.IsPaused) return;
		ExternalDebugSessions.FocusBrowser();
		ExternalDebugSessions.SelectedFrameId = GetStackFrames().FirstOrDefault(frame => !string.IsNullOrEmpty(frame.FilePath))?.Id;
		ExternalDebugSessions.NotifyChanged();
	});

	void OnResumed() => SD.MainThread.InvokeAsyncAndForget(() => { if (!ReferenceEquals(ExternalDebugSessions.Current, this) || client.IsPaused) return; ExternalDebugSessions.SelectedFrameId = null; SD.Debugger.RemoveCurrentLineMarker(); ExternalDebugSessions.NotifyChanged(); });

	public async ValueTask DisposeAsync()
	{
		if (System.Threading.Interlocked.Exchange(ref disposed, 1) != 0)
			return;
		client.Paused -= OnPaused;
		client.PauseStateChanged -= OnPauseStateChanged;
		client.Resumed -= OnResumed;
		// Disposal also runs while the IDE exits, when the UI thread may no longer pump: never wait for it here.
		// Registry notifications and bookmark cleanup belong on the UI thread; they are no longer needed after process exit.
		SD.MainThread.InvokeAsyncAndForget(() => {
			ExternalDebugSessions.Unregister(this);
			SD.BookmarkManager.BookmarkAdded -= OnBookmarkAdded;
			SD.BookmarkManager.BookmarkRemoved -= OnBookmarkRemoved;
			foreach (var bookmark in SD.BookmarkManager.Bookmarks.Where(b => b is IBreakpointBookmark))
				((IBreakpointBookmark)bookmark).IsEnabledChanged -= OnEnabledChanged;
			if (ExternalDebugSessions.Current == null) SD.Debugger.RemoveCurrentLineMarker();
		});
		await client.DisposeAsync().ConfigureAwait(false);
	}
}
