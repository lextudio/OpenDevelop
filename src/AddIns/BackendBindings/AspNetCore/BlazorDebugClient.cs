using System;
using System.IO;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.AspNetCore;

/// <summary>Where the debuggee stopped, in the IDE's one-based lines and columns.</summary>
public sealed record BlazorPauseLocation(string File, int Line, int Column);

/// <summary>
/// Debugs managed Blazor WebAssembly code through a <see cref="BrowserDebugSession"/> connected to the Blazor debug proxy:
/// binds source-file breakpoints, reports where the debuggee stops and resumes or steps it.
/// </summary>
public sealed class BlazorDebugClient : IAsyncDisposable
{
	readonly BrowserDebugSession session;
	readonly Dictionary<string, List<string>> breakpointIdsByFile = new(StringComparer.OrdinalIgnoreCase);
	readonly SemaphoreSlim breakpointGate = new(1, 1);
	int paused;
	long pauseVersion;
	public long PauseVersion => Interlocked.Read(ref pauseVersion);

	/// <summary>
	/// Builds the URL pattern for a source file. Blazor forwards breakpoint expressions to Chromium as well as matching them
	/// against managed sources, so the pattern must be accepted by both regex engines.
	/// </summary>
	public Func<string, string> UrlPatternFactory { get; set; } = SourceUrlPattern;
	JsonElement pausedFrames;
	readonly object pauseGate = new();

	BlazorDebugClient(BrowserDebugSession session)
	{
		this.session = session;
	}

	/// <summary>True between a pause of the debuggee (whether or not it is in a source file) and the next resume.</summary>
	public bool IsPaused => Volatile.Read(ref paused) != 0;

	/// <summary>Returns the call frames received from the proxy for the current pause.</summary>
	public JsonElement GetPausedCallFrames()
	{
		lock (pauseGate) return pausedFrames.ValueKind == JsonValueKind.Array ? pausedFrames.Clone() : JsonSerializer.SerializeToElement(Array.Empty<object>());
	}

	public Task<JsonElement> EvaluateOnCallFrameAsync(string callFrameId, string expression, CancellationToken cancellationToken = default)
	{
		if (!IsPaused) throw new InvalidOperationException("The browser is not paused.");
		return session.Domains.EvaluateOnCallFrameAsync(callFrameId, expression, cancellationToken);
	}

	public Task<JsonElement> GetPropertiesAsync(string objectId, CancellationToken cancellationToken = default)
	{
		if (!IsPaused) throw new InvalidOperationException("The browser is not paused.");
		return session.Domains.GetPropertiesAsync(objectId, cancellationToken);
	}

	/// <summary>Raised when the debuggee stops in a source file the IDE can show.</summary>
	public event Action<BlazorPauseLocation> Paused;
	public event Action PauseStateChanged;

	/// <summary>Raised when the debuggee runs again after a pause.</summary>
	public event Action Resumed;

	/// <summary>Enables the Runtime and Debugger domains and starts listening for pauses.</summary>
	public static async Task<BlazorDebugClient> AttachAsync(BrowserDebugSession session, CancellationToken cancellationToken = default)
	{
		if (session is null)
			throw new ArgumentNullException(nameof(session));
		var client = new BlazorDebugClient(session);
		session.EventReceived += client.OnEvent;
		try {
			await session.Domains.EnableRuntimeAsync(cancellationToken).ConfigureAwait(false);
			await session.Domains.EnableDebuggerAsync(cancellationToken).ConfigureAwait(false);
			return client;
		} catch {
			session.EventReceived -= client.OnEvent;
			throw;
		}
	}

	/// <summary>
	/// Makes <paramref name="oneBasedLines"/> the breakpoints of <paramref name="file"/>, replacing the ones set before for that file.
	/// </summary>
	/// <param name="urlRegex">A ready pattern for the script URL, instead of the one the factory builds (a page script of the app, served over http).</param>
	/// <param name="scriptFile">The file the breakpoints are set in when it is not <paramref name="file"/>: the generated script of a source-mapped original.</param>
	public async Task SetBreakpointsAsync(string file, IEnumerable<int> oneBasedLines, CancellationToken cancellationToken = default, string scriptFile = null, string urlRegex = null)
	{
		if (string.IsNullOrWhiteSpace(file))
			throw new ArgumentException("A source file is required.", nameof(file));
		var lines = oneBasedLines.Where(line => line >= 1).Distinct().ToList();
		await breakpointGate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try {
			if (breakpointIdsByFile.Remove(file, out var previous)) {
				foreach (var id in previous)
					await session.Domains.RemoveBreakpointAsync(id, cancellationToken).ConfigureAwait(false);
			}
			var regex = urlRegex ?? UrlPatternFactory(scriptFile ?? file);
			var ids = new List<string>();
			foreach (var line in lines) {
				var result = await session.Domains.SetBreakpointByUrlRegexAsync(regex, line - 1, cancellationToken).ConfigureAwait(false);
				if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("breakpointId", out var id) && id.GetString() is { Length: > 0 } breakpointId)
					ids.Add(breakpointId);
			}
			if (ids.Count > 0)
				breakpointIdsByFile[file] = ids;
		} finally {
			breakpointGate.Release();
		}
	}

	public Task ResumeAsync(CancellationToken cancellationToken = default) => session.Domains.ResumeAsync(cancellationToken);
	public Task StepOverAsync(CancellationToken cancellationToken = default) => session.Domains.StepOverAsync(cancellationToken);
	public Task StepIntoAsync(CancellationToken cancellationToken = default) => session.Domains.StepIntoAsync(cancellationToken);
	public Task StepOutAsync(CancellationToken cancellationToken = default) => session.Domains.StepOutAsync(cancellationToken);

	/// <summary>
	/// The URL pattern the proxy matches against the source documents' <c>file://</c> URLs. It is anchored on the whole path, not the
	/// file name, so two files of one name do not share a breakpoint, and is case-insensitive for Windows paths.
	/// </summary>
	public static string SourceUrlPattern(string file)
	{
		bool ignoreCase = OperatingSystem.IsWindows() || (file.Length > 1 && char.IsLetter(file[0]) && file[1] == ':');
		var segments = file.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
		var path = string.Join("/", segments.Select(segment => string.Concat(segment.Select(c =>
			ignoreCase && char.IsLetter(c) && char.ToLowerInvariant(c) != char.ToUpperInvariant(c)
				? "[" + char.ToLowerInvariant(c) + char.ToUpperInvariant(c) + "]" : EscapeForV8(c))).Replace(" ", "(?: |%20)")));
		return ".*/" + path + "$";
	}

	/// <summary>
	/// <see cref="SourceUrlPattern"/> for V8's JavaScript regular expressions: anchored on the whole path too, with letters written as
	/// <c>[aA]</c> classes on Windows, where paths are case-insensitive, instead of the unsupported <c>(?i)</c>.
	/// </summary>
	public static string V8SourceUrlPattern(string file)
	{
		var segments = file.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
		var path = string.Join("/", segments.Select(segment => string.Concat(segment.Select(EscapeForV8)).Replace(" ", "(?: |%20)")));
		return ".*/" + path + "$";
	}

	/// <summary>
	/// A source URL pattern for a page: the script URL ends with the file's path below <paramref name="webRoot"/>, whatever the
	/// origin (a dev server, file://). A file outside the web root matches by its name alone.
	/// </summary>
	public static string WebSourceUrlPattern(string file, string webRoot)
	{
		string relative = Path.GetRelativePath(webRoot, file);
		if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
			relative = Path.GetFileName(file);
		relative = relative.Replace('\\', '/');
		// ASP.NET Core static web assets serve "site.js" as "site.<fingerprint>.js": the fingerprint is optional in the match.
		string extension = Path.GetExtension(relative);
		string stem = relative.Substring(0, relative.Length - extension.Length);
		var pattern = new System.Text.StringBuilder(".*/");
		foreach (char c in stem)
			pattern.Append(EscapeForV8(c));
		if (extension.Length > 0)
			pattern.Append("(\\.[a-z0-9]{8,16})?");
		foreach (char c in extension)
			pattern.Append(EscapeForV8(c));
		return pattern.Append("(\\?.*)?$").ToString();
	}

	static string EscapeForV8(char c)
	{
		if (OperatingSystem.IsWindows() && char.IsLetter(c) && char.ToLowerInvariant(c) != char.ToUpperInvariant(c))
			return "[" + char.ToLowerInvariant(c) + char.ToUpperInvariant(c) + "]";
		return "\\^$.*+?()[]{}|/-".Contains(c) ? "\\" + c : c.ToString();
	}

	/// <summary>The local file path of a <c>file://</c> source URL, or null for anything else (JavaScript, WebAssembly, dotnet:// modules).</summary>
	public Func<string, string> UrlToFile { get; set; } = LocalPathOf;

	/// <summary>A pattern matching exactly one script URL.</summary>
	public static string ExactUrlPattern(string url)
	{
		var pattern = new System.Text.StringBuilder("^");
		foreach (char c in url)
			pattern.Append(EscapeForV8(c));
		return pattern.Append('$').ToString();
	}

	public static string LocalPathOf(string url) =>
		Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath : null;

	readonly ConcurrentDictionary<string, string> scriptUrls = new();

	/// <summary>Raised with the script id when an instrumentation pause (see SetScriptInstrumentationBreakpointAsync) stops before a script runs.</summary>
	public event Action<string> ScriptAboutToRun;

	/// <summary>
	/// The file below <paramref name="webRoot"/> that an http(s) script URL serves (the file without its static-web-asset
	/// fingerprint when only that exists), or null for another URL. The returned path may not exist.
	/// </summary>
	public static string WebUrlToFile(string url, string webRoot)
	{
		if (webRoot == null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
			return null;
		string path = Path.GetFullPath(Path.Combine(webRoot, Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/')));
		if (File.Exists(path))
			return path;
		string unfingerprinted = System.Text.RegularExpressions.Regex.Replace(path, @"\.[a-z0-9]{8,16}(?=\.[^./\\]+$)", "");
		return File.Exists(unfingerprinted) ? unfingerprinted : path;
	}

	public string UrlOfScript(string scriptId) => scriptId != null && scriptUrls.TryGetValue(scriptId, out var url) ? url : null;

	/// <summary>The script URL of a paused call frame: its own url, else the one its location's script was announced with.</summary>
	public string UrlOf(JsonElement frame)
	{
		if (frame.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String && url.GetString() is { Length: > 0 } own)
			return own;
		return frame.TryGetProperty("location", out var location) && location.TryGetProperty("scriptId", out var id)
			&& id.GetString() is { } scriptId && scriptUrls.TryGetValue(scriptId, out var known) ? known : null;
	}

	void OnEvent(string method, JsonElement parameters)
	{
		if (method == "Debugger.scriptParsed") {
			// A call frame's own url is deprecated and empty in current V8 (Node 22): scripts are resolved by their id.
			if (parameters.TryGetProperty("scriptId", out var parsedId) && parsedId.GetString() is { Length: > 0 } scriptId
				&& parameters.TryGetProperty("url", out var parsedUrl) && parsedUrl.ValueKind == JsonValueKind.String)
				scriptUrls[scriptId] = parsedUrl.GetString();
		} else if (method == "Debugger.paused" && parameters.TryGetProperty("reason", out var reason) && reason.GetString() == "instrumentation") {
			// Not a stop for the user: the script is about to run. The owner of the instrumentation breakpoint resumes it.
			string scriptId = parameters.TryGetProperty("callFrames", out var instrumented) && instrumented.ValueKind == JsonValueKind.Array && instrumented.GetArrayLength() > 0
				&& instrumented[0].TryGetProperty("location", out var where) && where.TryGetProperty("scriptId", out var id) ? id.GetString() : null;
			ScriptAboutToRun?.Invoke(scriptId);
		} else if (method == "Debugger.paused") {
			// Any pause stops the app, even one with no managed frame (a JavaScript debugger statement, a WebAssembly trap): the IDE
			// must offer Continue for it. Only a pause in a source file the IDE can show also raises Paused.
			lock (pauseGate) pausedFrames = parameters.TryGetProperty("callFrames", out var snapshot) && snapshot.ValueKind == JsonValueKind.Array ? snapshot.Clone() : default;
			Volatile.Write(ref paused, 1);
			// The version moves last: a reader polling IsPaused and PauseVersion must find this pause's frames already in place.
			Interlocked.Increment(ref pauseVersion);
			PauseStateChanged?.Invoke();
			// The top frames can be WebAssembly or JavaScript; the first frame with a source file is the managed one to show.
			if (parameters.TryGetProperty("callFrames", out var frames) && frames.ValueKind == JsonValueKind.Array) {
				foreach (var frame in frames.EnumerateArray()) {
					var file = UrlToFile(UrlOf(frame));
					if (file is null || !frame.TryGetProperty("location", out var location))
						continue;
					var line = location.TryGetProperty("lineNumber", out var l) ? l.GetInt32() + 1 : 1;
					var column = location.TryGetProperty("columnNumber", out var c) ? c.GetInt32() + 1 : 1;
					Paused?.Invoke(new BlazorPauseLocation(file, line, column));
					return;
				}
			}
		} else if (method == "Debugger.resumed") {
			// Leave the paused state before the version moves: otherwise a reader sees "paused, at a newer version" for a
			// moment, with the frames of the pause that has just ended already gone.
			bool wasPaused = Interlocked.Exchange(ref paused, 0) != 0;
			lock (pauseGate) pausedFrames = default;
			Interlocked.Increment(ref pauseVersion);
			if (wasPaused)
				Resumed?.Invoke();
		}
	}

	public ValueTask DisposeAsync()
	{
		session.EventReceived -= OnEvent;
		return ValueTask.CompletedTask;
	}
}
