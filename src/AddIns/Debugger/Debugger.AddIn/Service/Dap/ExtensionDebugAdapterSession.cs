// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Editor.Bookmarks;
using Microsoft.VisualStudio.Threading;

namespace Debugger.AddIn.Service.Dap
{
	/// <summary>
	/// A debug session through an extension's Debug Adapter Protocol adapter (<c>Shell().StartDebugAdapterAsync</c>), such as
	/// debugpy: it runs as the current <see cref="ExternalDebugSessions"/> session, so Continue, Step and Stop drive it and
	/// the Call Stack, Locals, Watch and Console pads show it. Breakpoints are the IDE's own, sent per file.
	/// </summary>
	sealed class ExtensionDebugAdapterSession : IExternalDebugSession, IExternalDebugInspection
	{
		static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);
		// One start at a time: the Current check alone lets two starts that overlap both pass before either registers.
		static int starting;
		readonly DebugAdapterRequest request;
		readonly Process adapter;
		readonly DapClient client;
		readonly long trustEpoch;
		readonly TaskCompletionSource<bool> initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);
		readonly SemaphoreSlim syncGate = new(1, 1);
		readonly object stateGate = new();
		IReadOnlyList<ExternalStackFrame> frames = Array.Empty<ExternalStackFrame>();
		bool paused;
		long pauseVersion;
		int threadId;
		int ended;
		int? exitCode;
		readonly TaskCompletionSource<int?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

		ExtensionDebugAdapterSession(DebugAdapterRequest request, Process adapter, long trustEpoch)
		{
			this.request = request;
			this.adapter = adapter;
			this.trustEpoch = trustEpoch;
			client = new DapClient(adapter.StandardOutput.BaseStream, adapter.StandardInput.BaseStream);
		}

		/// <summary>Registered with <see cref="DebugAdapters.Starter"/>. Demands RunProgram before the adapter starts.</summary>
		public static Task StartAsync(DebugAdapterRequest request) => StartSessionAsync(request);

		/// <summary>Registered with <see cref="DebugAdapters.Runner"/>.</summary>
		public static async Task<int?> RunAsync(DebugAdapterRequest request, CancellationToken cancellationToken)
		{
			var session = await StartSessionAsync(request).ConfigureAwait(false);
			int? code;
			using (cancellationToken.Register(session.Stop))
				code = await session.completion.Task.ConfigureAwait(false);
			cancellationToken.ThrowIfCancellationRequested();
			return code;
		}

		static async Task<ExtensionDebugAdapterSession> StartSessionAsync(DebugAdapterRequest request)
		{
			ArgumentNullException.ThrowIfNull(request);
			request.Validate();
			WorkspaceTrust.ThrowIfDenied(TrustCapability.RunProgram);
			if (ExternalDebugSessions.Current != null)
				throw new InvalidOperationException("A debug session is already running. Stop it first.");
			if (Interlocked.Exchange(ref starting, 1) != 0)
				throw new InvalidOperationException("A debug session is already starting.");
			try {
				return await StartCoreAsync(request).ConfigureAwait(false);
			} finally {
				Volatile.Write(ref starting, 0);
			}
		}

		static async Task<ExtensionDebugAdapterSession> StartCoreAsync(DebugAdapterRequest request)
		{
			long epoch = WorkspaceTrust.CaptureEpoch();
			var start = new ProcessStartInfo(request.Executable) {
				UseShellExecute = false,
				RedirectStandardInput = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				CreateNoWindow = true,
			};
			foreach (string argument in request.Arguments)
				start.ArgumentList.Add(argument);
			if (!string.IsNullOrEmpty(request.WorkingDirectory))
				start.WorkingDirectory = request.WorkingDirectory;
			foreach (var (name, value) in request.Environment ?? new Dictionary<string, string>())
				start.Environment[name] = value;
			TaskService.BuildMessageViewCategory.AppendLine("> " + request.Name + " (debugging)");
			var adapter = Process.Start(start) ?? throw new InvalidOperationException("Could not start " + request.Executable + ".");
			var session = new ExtensionDebugAdapterSession(request, adapter, epoch);
			try {
				await session.ConnectAsync().ConfigureAwait(false);
				return session;
			} catch {
				await session.EndAsync().ConfigureAwait(false);
				throw;
			}
		}

		async Task ConnectAsync()
		{
			adapter.ErrorDataReceived += (_, e) => { if (e.Data != null) LoggingService.Debug("[" + request.AdapterId + " adapter] " + e.Data); };
			adapter.BeginErrorReadLine();
			client.EventReceived += OnEvent;
			client.ReverseRequestHandler = OnReverseRequestAsync;
			client.Disconnected += () => _ = EndAsync();
			client.Start();
			Check(await client.SendConcurrentRequestAsync("initialize", new JsonObject {
				["clientID"] = "opendevelop", ["clientName"] = "OpenDevelop", ["adapterID"] = request.AdapterId,
				["linesStartAt1"] = true, ["columnsStartAt1"] = true, ["pathFormat"] = "path",
				["supportsVariableType"] = true, ["supportsRunInTerminalRequest"] = HasTerminal,
			}).ConfigureAwait(false), "initialize");
			// Some adapters (debugpy) answer launch only after configurationDone: the configuration goes out while it is open.
			var configuration = JsonNode.Parse(request.Configuration) as JsonObject ?? new JsonObject();
			var launch = client.SendConcurrentRequestAsync(request.Request, configuration, default, StartTimeout);
			var first = await Task.WhenAny(initialized.Task, launch, Task.Delay(StartTimeout)).ConfigureAwait(false);
			if (first == launch)
				Check(await launch.ConfigureAwait(false), request.Request);
			else if (first != initialized.Task)
				throw new TimeoutException("The debug adapter did not get ready in " + StartTimeout.TotalSeconds + " seconds.");
			if (!initialized.Task.IsCompleted)
				await initialized.Task.WaitAsync(StartTimeout).ConfigureAwait(false);
			await HookAsync().ConfigureAwait(false);
			foreach (string file in await BreakpointFilesAsync().ConfigureAwait(false))
				await SyncFileAsync(file).ConfigureAwait(false);
			await client.SendConcurrentRequestAsync("setExceptionBreakpoints", new JsonObject { ["filters"] = new JsonArray() }).ConfigureAwait(false);
			Check(await client.SendConcurrentRequestAsync("configurationDone", new JsonObject()).ConfigureAwait(false), "configurationDone");
			Check(await launch.ConfigureAwait(false), request.Request);
			// The joinable factory, not a blocking dispatcher call: a caller may wait for the start on the main thread.
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync();
			// On the main thread: an end that comes after this check queues its Unregister behind the Register.
			if (WorkspaceTrust.CaptureEpoch() != trustEpoch)
				throw new OperationCanceledException("The workspace changed while the debugger was starting.");
			if (Volatile.Read(ref ended) != 0)
				throw new InvalidOperationException("The debug adapter ended before the session started" + (exitCode is { } code ? " (the program's exit code was " + code + ")." : "."));
			ExternalDebugSessions.Register(this);
		}

		static bool HasTerminal => SD.Services.GetService(typeof(ICSharpCode.SharpDevelop.Gui.ITerminalHost)) != null;

		/// <summary>
		/// runInTerminal: the adapter's launcher (debugpy's, with <c>"console": "integratedTerminal"</c>) runs in a new tab of the
		/// integrated terminal, so the program's output and input are there. Other reverse requests get an empty success.
		/// </summary>
		async Task<JsonObject> OnReverseRequestAsync(string command, JsonObject arguments)
		{
			if (command != "runInTerminal")
				return new JsonObject();
			var launch = RunInTerminalRequest(arguments, request.Name, request.WorkingDirectory);
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync();
			var terminal = SD.Services.GetService(typeof(ICSharpCode.SharpDevelop.Gui.ITerminalHost)) as ICSharpCode.SharpDevelop.Gui.ITerminalHost
				?? throw new InvalidOperationException("The integrated terminal is unavailable.");
			await terminal.OpenTerminalAsync(launch);
			return new JsonObject();
		}

		/// <summary>
		/// The terminal program of a runInTerminal request: <c>args[0]</c> with the rest as its arguments, in <c>cwd</c>, with
		/// <c>env</c>'s values added (a null value, meaning "unset", is left out). Each request gets its own tab.
		/// </summary>
		internal static ICSharpCode.SharpDevelop.Gui.TerminalLaunchRequest RunInTerminalRequest(JsonObject arguments, string sessionName, string fallbackDirectory)
		{
			var args = (arguments?["args"] as JsonArray ?? new JsonArray()).Select(a => a?.GetValue<string>()).ToList();
			if (args.Count == 0 || string.IsNullOrEmpty(args[0]))
				throw new InvalidOperationException("runInTerminal named no program.");
			var environment = new Dictionary<string, string>();
			if (arguments["env"] is JsonObject env) {
				foreach (var (name, value) in env)
					if (value is JsonValue text && text.TryGetValue(out string s))
						environment[name] = s;
			}
			string cwd = arguments["cwd"]?.GetValue<string>();
			return new ICSharpCode.SharpDevelop.Gui.TerminalLaunchRequest {
				Executable = args[0],
				Arguments = args.Skip(1).Select(a => a ?? "").ToArray(),
				WorkingDirectory = !string.IsNullOrEmpty(cwd) ? cwd
					: !string.IsNullOrEmpty(fallbackDirectory) ? fallbackDirectory
					: System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile),
				Title = arguments["title"]?.GetValue<string>() ?? sessionName,
				SessionKey = "debug-adapter:" + Guid.NewGuid().ToString("N"),
				Environment = environment,
			};
		}

		/// <summary>A failed response becomes an exception with the adapter's own message.</summary>
		static JsonObject Check(JsonObject response, string command)
		{
			if (response?["success"]?.GetValue<bool>() == true)
				return response;
			string message = response?["body"]?["error"]?["format"]?.GetValue<string>() ?? response?["message"]?.GetValue<string>() ?? "no answer";
			throw new InvalidOperationException("The debug adapter refused " + command + ": " + message);
		}

		async Task HookAsync()
		{
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync();
			SD.BookmarkManager.BookmarkAdded += OnBookmarkAdded;
			SD.BookmarkManager.BookmarkRemoved += OnBookmarkRemoved;
			foreach (var bookmark in SD.BookmarkManager.Bookmarks.OfType<IBreakpointBookmark>())
				bookmark.IsEnabledChanged += OnEnabledChanged;
			if (SD.GetService<IWorkspaceTrustService>() is { } trust)
				trust.TrustChanged += OnTrustChanged;
		}

		void OnEvent(string name, JsonObject body)
		{
			switch (name) {
				case "initialized":
					initialized.TrySetResult(true);
					break;
				case "stopped":
					_ = OnStoppedAsync(body);
					break;
				case "continued":
					OnResumed(Interlocked.Read(ref pauseVersion));
					break;
				case "output":
					string category = body?["category"]?.GetValue<string>();
					string output = body?["output"]?.GetValue<string>();
					if (!string.IsNullOrEmpty(output) && category != "telemetry")
						TaskService.BuildMessageViewCategory.AppendText(output);
					break;
				case "exited":
					exitCode = body?["exitCode"]?.GetValue<int>();
					break;
				case "terminated":
					_ = EndAsync();
					break;
			}
		}

		async Task OnStoppedAsync(JsonObject body)
		{
			try {
				int thread = body?["threadId"]?.GetValue<int>() ?? 0;
				if (thread == 0) {
					var threads = await client.SendConcurrentRequestAsync("threads", new JsonObject()).ConfigureAwait(false);
					thread = threads?["body"]?["threads"]?.AsArray().FirstOrDefault()?["id"]?.GetValue<int>() ?? 0;
				}
				var trace = await client.SendConcurrentRequestAsync("stackTrace", new JsonObject { ["threadId"] = thread, ["startFrame"] = 0, ["levels"] = 100 }).ConfigureAwait(false);
				var stack = (trace?["body"]?["stackFrames"]?.AsArray() ?? new JsonArray()).OfType<JsonObject>().Select(frame => new ExternalStackFrame(
					frame["id"]?.GetValue<int>().ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
					frame["name"]?.GetValue<string>() ?? "",
					frame["source"]?["path"]?.GetValue<string>(),
					frame["line"]?.GetValue<int>() ?? 0,
					frame["column"]?.GetValue<int>() ?? 0)).ToArray();
				lock (stateGate) {
					threadId = thread;
					frames = stack;
					paused = true;
					pauseVersion++;
				}
			} catch (Exception ex) {
				LoggingService.Warn("The debug adapter's stopped state could not be read: " + ex.Message);
				return;
			}
			SD.MainThread.InvokeAsyncAndForget(() => {
				if (!ReferenceEquals(ExternalDebugSessions.Current, this) || !IsPaused)
					return;
				// The Call Stack, Locals, Watch and Console pads read an external session only while it has the focus.
				ExternalDebugSessions.FocusBrowser();
				var top = GetStackFrames().FirstOrDefault(frame => !string.IsNullOrEmpty(frame.FilePath));
				ExternalDebugSessions.SelectedFrameId = top?.Id;
				if (top != null)
					SD.Debugger.JumpToCurrentLine(top.FilePath, top.Line, 1, top.Line, 0);
				ExternalDebugSessions.NotifyChanged();
			});
		}

		// Resumed, unless the program stopped again since the command was sent.
		void OnResumed(long versionWhenSent)
		{
			lock (stateGate) {
				if (pauseVersion != versionWhenSent || !paused)
					return;
				paused = false;
				frames = Array.Empty<ExternalStackFrame>();
			}
			SD.MainThread.InvokeAsyncAndForget(() => {
				if (!ReferenceEquals(ExternalDebugSessions.Current, this) || IsPaused)
					return;
				ExternalDebugSessions.SelectedFrameId = null;
				SD.Debugger.RemoveCurrentLineMarker();
				ExternalDebugSessions.NotifyChanged();
			});
		}

		public bool IsPaused { get { lock (stateGate) return paused; } }
		public long PauseVersion { get { lock (stateGate) return pauseVersion; } }

		public void Continue() => Run("continue");
		public void StepInto() => Run("stepIn");
		public void StepOver() => Run("next");
		public void StepOut() => Run("stepOut");

		void Run(string command)
		{
			int thread;
			long version;
			lock (stateGate) {
				if (!paused)
					return;
				thread = threadId;
				version = pauseVersion;
			}
			_ = Task.Run(async () => {
				try {
					Check(await client.SendConcurrentRequestAsync(command, new JsonObject { ["threadId"] = thread }).ConfigureAwait(false), command);
					OnResumed(version);
				} catch (Exception ex) {
					LoggingService.Warn("Debug adapter command " + command + " failed: " + ex.Message);
				}
			});
		}

		public void Stop() => _ = Task.Run(async () => {
			try {
				await client.SendConcurrentRequestAsync("disconnect", new JsonObject { ["terminateDebuggee"] = request.Request == "launch" }, default, TimeSpan.FromSeconds(3)).ConfigureAwait(false);
			} catch (Exception ex) {
				LoggingService.Debug("The debug adapter did not answer disconnect: " + ex.Message);
			}
			await EndAsync().ConfigureAwait(false);
		});

		public IReadOnlyList<ExternalStackFrame> GetStackFrames() { lock (stateGate) return frames; }

		public void ShowSelectedFrame()
		{
			var all = GetStackFrames();
			var frame = all.FirstOrDefault(item => item.Id == ExternalDebugSessions.SelectedFrameId) ?? all.FirstOrDefault(item => !string.IsNullOrEmpty(item.FilePath));
			if (frame != null && !string.IsNullOrEmpty(frame.FilePath))
				SD.Debugger.JumpToCurrentLine(frame.FilePath, frame.Line, 1, frame.Line, 0);
		}

		public async Task<IReadOnlyList<ExternalDebugValue>> GetLocalsAsync(string frameId, CancellationToken cancellationToken)
		{
			if (!int.TryParse(frameId, out int frame))
				return Array.Empty<ExternalDebugValue>();
			var response = await client.SendConcurrentRequestAsync("scopes", new JsonObject { ["frameId"] = frame }, cancellationToken).ConfigureAwait(false);
			var scopes = (response?["body"]?["scopes"]?.AsArray() ?? new JsonArray()).OfType<JsonObject>()
				.Where(scope => scope["expensive"]?.GetValue<bool>() != true).ToArray();
			// The function's own variables: its "locals" and "arguments" scopes; else, for an adapter that gives no hints (PowerShell
			// Editor Services, whose first scope is its "Auto" selection), the one named Locals; else the first one (not the
			// globals that follow).
			var chosen = scopes.Where(scope => scope["presentationHint"]?.GetValue<string>() is "locals" or "arguments").ToArray();
			if (chosen.Length == 0)
				chosen = scopes.Where(scope => scope["presentationHint"] == null
					&& scope["name"]?.GetValue<string>() is { } name && (name.Equals("Locals", StringComparison.OrdinalIgnoreCase) || name.Equals("Local", StringComparison.OrdinalIgnoreCase))).Take(1).ToArray();
			if (chosen.Length == 0)
				chosen = scopes.Take(1).ToArray();
			var values = new List<ExternalDebugValue>();
			foreach (var scope in chosen)
				values.AddRange(await VariablesAsync(scope["variablesReference"]?.GetValue<int>() ?? 0, cancellationToken).ConfigureAwait(false));
			return values;
		}

		public Task<IReadOnlyList<ExternalDebugValue>> GetChildrenAsync(string objectId, CancellationToken cancellationToken)
			=> int.TryParse(objectId, out int reference) ? VariablesAsync(reference, cancellationToken) : Task.FromResult<IReadOnlyList<ExternalDebugValue>>(Array.Empty<ExternalDebugValue>());

		async Task<IReadOnlyList<ExternalDebugValue>> VariablesAsync(int reference, CancellationToken cancellationToken)
		{
			if (reference <= 0)
				return Array.Empty<ExternalDebugValue>();
			var response = await client.SendConcurrentRequestAsync("variables", new JsonObject { ["variablesReference"] = reference }, cancellationToken).ConfigureAwait(false);
			return (response?["body"]?["variables"]?.AsArray() ?? new JsonArray()).OfType<JsonObject>()
				.Select(v => Value(v["name"]?.GetValue<string>() ?? "", v["value"]?.GetValue<string>(), v["type"]?.GetValue<string>(), v["variablesReference"]?.GetValue<int>() ?? 0))
				.ToArray();
		}

		static ExternalDebugValue Value(string name, string value, string type, int reference)
			=> new(name, value ?? "", type ?? "", reference > 0 ? reference.ToString(System.Globalization.CultureInfo.InvariantCulture) : null);

		public async Task<ExternalDebugValue> EvaluateAsync(string frameId, string expression, CancellationToken cancellationToken)
		{
			var arguments = new JsonObject { ["expression"] = expression, ["context"] = "watch" };
			if (int.TryParse(frameId, out int frame))
				arguments["frameId"] = frame;
			var response = await client.SendConcurrentRequestAsync("evaluate", arguments, cancellationToken).ConfigureAwait(false);
			if (response?["success"]?.GetValue<bool>() != true)
				return Value(expression, response?["message"]?.GetValue<string>() ?? "", "", 0);
			var body = response["body"];
			return Value(expression, body?["result"]?.GetValue<string>(), body?["type"]?.GetValue<string>(), body?["variablesReference"]?.GetValue<int>() ?? 0);
		}

		bool HasBreakpointExtension(string file)
			=> !string.IsNullOrEmpty(file) && (request.BreakpointExtensions == null
				|| request.BreakpointExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase));

		async Task<List<string>> BreakpointFilesAsync()
		{
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync();
			return SD.BookmarkManager.Bookmarks
				.Where(b => b is IBreakpointBookmark && b.FileName != null && HasBreakpointExtension(b.FileName.ToString()))
				.Select(b => b.FileName.ToString())
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToList();
		}

		async Task SyncFileAsync(string file)
		{
			await syncGate.WaitAsync().ConfigureAwait(false);
			try {
				await SD.JoinableTaskFactory.SwitchToMainThreadAsync();
				var lines = SD.BookmarkManager.Bookmarks
					.Where(b => b is IBreakpointBookmark { IsEnabled: true } && b.FileName != null && string.Equals(b.FileName.ToString(), file, StringComparison.OrdinalIgnoreCase))
					.Select(b => b.LineNumber)
					.Distinct()
					.ToList();
				await TaskScheduler.Default;
				var breakpoints = new JsonArray();
				foreach (int line in lines)
					breakpoints.Add(new JsonObject { ["line"] = line });
				await client.SendConcurrentRequestAsync("setBreakpoints", new JsonObject {
					["source"] = new JsonObject { ["path"] = file, ["name"] = Path.GetFileName(file) },
					["breakpoints"] = breakpoints,
				}).ConfigureAwait(false);
			} finally {
				syncGate.Release();
			}
		}

		void SyncSoon(string file)
		{
			if (!HasBreakpointExtension(file) || Volatile.Read(ref ended) != 0)
				return;
			_ = Task.Run(async () => {
				try { await SyncFileAsync(file).ConfigureAwait(false); }
				catch (Exception ex) { LoggingService.Warn("Unable to update the breakpoints of '" + file + "': " + ex.Message); }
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

		// The program belongs to the workspace it was started for: closing it, opening another or changing its trust ends it.
		void OnTrustChanged(object sender, EventArgs e)
		{
			if (WorkspaceTrust.CaptureEpoch() != trustEpoch || !WorkspaceTrust.IsAllowed(TrustCapability.RunProgram))
				Stop();
		}

		/// <summary>Ends the session once: unregisters it, closes the connection and stops an adapter still running.</summary>
		async Task EndAsync()
		{
			if (Interlocked.Exchange(ref ended, 1) != 0)
				return;
			// Not paused from here on, so a reader that raced the end (od.debug.external) sees an ended session at once,
			// before the main thread unregisters it.
			lock (stateGate) {
				paused = false;
				frames = Array.Empty<ExternalStackFrame>();
			}
			initialized.TrySetCanceled();
			client.EventReceived -= OnEvent;
			SD.MainThread.InvokeAsyncAndForget(() => {
				ExternalDebugSessions.Unregister(this);
				// Only now can another session start.
				completion.TrySetResult(exitCode);
				SD.BookmarkManager.BookmarkAdded -= OnBookmarkAdded;
				SD.BookmarkManager.BookmarkRemoved -= OnBookmarkRemoved;
				foreach (var bookmark in SD.BookmarkManager.Bookmarks.OfType<IBreakpointBookmark>())
					bookmark.IsEnabledChanged -= OnEnabledChanged;
				if (SD.GetService<IWorkspaceTrustService>() is { } trust)
					trust.TrustChanged -= OnTrustChanged;
				if (ExternalDebugSessions.Current == null)
					SD.Debugger.RemoveCurrentLineMarker();
			});
			client.Dispose();
			try {
				if (!adapter.HasExited && !adapter.WaitForExit(3000))
					adapter.Kill(entireProcessTree: true);
			} catch (InvalidOperationException) {
			}
			TaskService.BuildMessageViewCategory.AppendLine(request.Name + " ended" + (exitCode is { } code ? " with code " + code : "") + ".");
			adapter.Dispose();
		}
	}
}
