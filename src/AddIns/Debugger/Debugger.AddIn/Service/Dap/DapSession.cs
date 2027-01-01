// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Reflection.PortableExecutable;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.LanguageServices.Protocol;
using Microsoft.Diagnostics.NETCore.Client;
using OpenDevelop.Extensibility;

namespace Debugger.AddIn.Service.Dap
{
	/// <summary>
	/// How <see cref="DapSession.StartAsync"/> hands the debuggee to the adapter.
	/// </summary>
	public enum DapLaunchMode
	{
		/// <summary>
		/// The adapter itself spawns the debuggee via the DAP "launch" request. Simplest, and what
		/// every DAP adapter is required to support - the default.
		/// </summary>
		Launch,

		/// <summary>
		/// The session spawns the debuggee itself, suspended (via
		/// DOTNET_DefaultDiagnosticPortSuspend), and hands the adapter its process id via "attach"
		/// instead of "launch". <see cref="DapSession.ConfigurationDoneAsync"/> resumes the runtime
		/// (<see cref="DiagnosticsClient.ResumeRuntime"/>) once the DAP configuration window closes.
		/// Matches SharpDbg's own out-of-process test practice more closely than a plain "launch".
		/// </summary>
		AttachToSuspendedProcess,

		/// <summary>
		/// Attach to an already-running process by id (the extra argument on
		/// <see cref="DapSession.StartAsync"/>). The session does not spawn or suspend the debuggee.
		/// </summary>
		AttachToProcess,

		/// <summary>Open a dump, given as the target: a session that is stopped from the start and can neither run nor change anything.</summary>
		OpenDump
	}

	/// <summary>
	/// A single Debug Adapter Protocol debugging session against the bundled SharpDbg.Cli adapter.
	/// Replaces Debugger.Core's ICorDebug-based NDebugger/Process/Thread/StackFrame/Value engine.
	/// </summary>
	public sealed class DapSession : IDisposable
	{
		IProgramProcess adapterProcess;
		Process debuggeeProcess;
		TcpClient remoteAdapter;
		CancellationTokenSource adapterStderrReading;
		int remoteConnected;
		readonly object cleanupLock = new object();

		/// <summary>The operating system id of the program being debugged, once known; null before that.</summary>
		public int? DebuggeeProcessId { get; private set; }

		/// <summary>The exit code of the program that has ended by itself, before <see cref="Exited"/> is raised; null when it is not known.</summary>
		public int? DebuggeeExitCode { get; private set; }

		/// <summary>
		/// Whether the adapter and the program run in another environment (<see cref="StartElsewhereAsync"/>, <see cref="AttachElsewhereAsync"/>): process ids and
		/// module paths it reports are not this machine's, so <see cref="DebuggeeProcessId"/> stays null.
		/// </summary>
		public bool RunsElsewhere { get; private set; }

		/// <summary>Starts the adapter; the IDE's starter unless set.</summary>
		public IProgramProcessStarter AdapterStarter { get; set; }

		/// <summary>Whether <see cref="Stop"/>, and the loss of this IDE, leave the program running: one that the IDE did not start. Set before the session starts.</summary>
		public bool DetachesOnStop { get; set; }

		/// <summary>The program loaded or unloaded a module, or its symbols changed. Raised on the thread that reads the adapter's messages.</summary>
		public event Action ModulesChanged;

		/// <summary>Relates the source paths of a program built elsewhere to the IDE's; null when it was built on this machine.</summary>
		public ElsewhereSourceMap ElsewhereSources { get; set; }

		/// <summary>Requests SharpDbg's opt-in Edit-and-Continue module flags for a launch.</summary>
		public bool EnableEditAndContinue { get; set; }

		/// <summary>
		/// Tools > Options > Debugging "Just My Code": sent as <c>justMyCode</c> with launch and attach, so stepping skips code without
		/// symbols when on and steps into it when off. An adapter treats a missing value as on.
		/// </summary>
		public bool JustMyCode { get; set; } = true;

		/// <summary>
		/// Tools > Options > Debugging "Suppress JIT optimization": sent as <c>suppressJitOptimization</c> with launch and attach. Without it
		/// a statement of a library may have no place for a breakpoint, and variables are gone. Does not reach code compiled ahead of time.
		/// </summary>
		public bool SuppressJitOptimization { get; set; }

		/// <summary>
		/// The project's option to debug its native (C++) code too: sent as <c>nativeDebugging</c> with launch and attach. The adapter does so
		/// on Windows x64 only, and the program then ends with the session.
		/// </summary>
		public bool NativeDebugging { get; set; }

		/// <summary>
		/// Whether a step keeps the program's other threads suspended (DAP "singleThread"), so they do not run on and hit
		/// breakpoints while one thread is stepped. Sent only to an adapter that supports single-thread execution.
		/// </summary>
		public bool StepOnlyCurrentThread { get; set; }
		DapLaunchMode launchMode;

		/// <summary>
		/// True when this session started the debuggee itself (suspended, then attached) instead of the adapter
		/// launching it. The adapter's own <c>restart</c> then can neither terminate that process nor attach to it
		/// again, so only the owner can restart it: stop the session and start it anew.
		/// </summary>
		public bool OwnsDebuggeeProcess { get { return launchMode == DapLaunchMode.AttachToSuspendedProcess; } }
		DapClient client;
		CancellationTokenSource cancellationTokenSource;
		readonly string clientId;
		readonly Action<string> log;
		readonly string[] sharpDbgArtifactsSegments;

		// SharpDbg (and DAP adapters generally) report loaded modules by pushing "module" *events*
		// as assemblies load, and does NOT answer a "modules" *request* - issuing that request hung
		// GetModulesAsync forever (no response ever came), freezing the Loaded Modules pad and any
		// caller. Accumulate modules from the events instead, keyed by id, honoring the event's
		// reason (new/changed/removed). Ordered so first-seen order is preserved for display.
		readonly object modulesLock = new object();
		readonly List<DapModuleInfo> modules = new List<DapModuleInfo>();

		// Last few stderr lines of the adapter, quoted when it dies so the failure names its cause
		readonly Queue<string> adapterStderrTail = new Queue<string>();
		const int AdapterStderrTailLines = 20;
		readonly TaskCompletionSource adapterStderrEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		// SharpDbg's own diagnostics, requested per session with --engineLogging. It writes nothing
		// unless asked, which is why a session that hangs can otherwise only report "the request
		// timed out" - the evidence is in the adapter, nobody is reading it. The file is deleted when
		// the session ends without incident, so the steady state is no leftover.
		string adapterLogPath;
		// Several sessions can start within a millisecond
		static int adapterLogNumber;
		bool adapterLogReported;

		string launchTarget;
		static readonly TimeSpan RuntimeLoadNoticeDelay = TimeSpan.FromSeconds(30);
		static readonly string TestLogDirectory = Environment.GetEnvironmentVariable("OD_TEST_LOG_DIR");
		const int AdapterLogTailLines = 30;

		public bool IsRunning { get { return Volatile.Read(ref remoteConnected) != 0 || (adapterProcess is { } adapter && !adapter.WaitForExit(0)); } }
		public bool IsPaused { get; private set; }
		public int ActiveThreadId { get; private set; }

		/// <summary>Makes the steps from here on those of another thread, while the program is stopped.</summary>
		public void SelectThread(int threadId)
		{
			if (IsPaused)
				ActiveThreadId = threadId;
		}
		public int ActiveFrameId { get; set; }

		/// <summary>
		/// Capabilities reported by the debug adapter's "initialize" response. Defaults to all-false
		/// until <see cref="StartAsync"/> completes. Not every adapter this engine talks to (or will
		/// talk to in the future) supports every optional DAP feature, so callers should check this
		/// rather than assume support.
		/// </summary>
		public DapCapabilities Capabilities { get; private set; } = new DapCapabilities();

		public event Action Started;
		public event Action<DapStoppedEventArgs> Stopped;
		public event Action Continued;
		public event Action Exited;
		public event Action<string> OutputReceived;
		/// <summary>A line of a program this session started itself, and whether it came from standard error; also reported as <see cref="OutputReceived"/>.</summary>
		public event Action<string, bool> DebuggeeOutputReceived;
		/// <summary>
		/// The adapter (started with decompileExternalCode=false) needs symbols for a module without a PDB and is waiting for
		/// <see cref="LoadSymbolsAsync"/>. Raised on the adapter's reader thread: do not block in a handler.
		/// </summary>
		public event Action<DapSession, DapSymbolsNeededEventArgs> SymbolsNeeded;
		/// <summary>A breakpoint recorded a snapshot; the program runs on.</summary>
		public event Action<DapSnapshot> SnapshotTaken;
		/// <summary>
		/// The adapter changed a breakpoint after answering <c>setBreakpoints</c>, typically binding it once its module
		/// loaded. Raised on the adapter's reader thread.
		/// </summary>
		public event Action<DapBreakpointVerification> BreakpointChanged;

		/// <summary>Turns reported source paths into the IDE's own; null leaves them as the adapter sends them.</summary>
		public SourcePathMap SourcePaths { get; set; }

		string ToIdePath(string reportedPath) => ElsewhereSources?.ToHere(reportedPath) ?? (SourcePaths != null ? SourcePaths.ToIdePath(reportedPath) : reportedPath);

		readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> breakpointsSentAsHere = new();
		int modulesGeneration, learnedGeneration;

		/// <summary>
		/// Reads the source paths of a program built elsewhere if it loaded modules since; else a stop before that would show its paths.
		/// Does nothing for a program of this machine.
		/// </summary>
		async Task LearnElsewhereSourcesAsync()
		{
			int generation = Volatile.Read(ref modulesGeneration);
			if (ElsewhereSources == null || generation == Volatile.Read(ref learnedGeneration))
				return;
			ElsewhereSources.Learn(await GetProgramSourcesAsync().ConfigureAwait(false));
			Volatile.Write(ref learnedGeneration, generation);
		}

		/// <summary>As <see cref="LearnElsewhereSourcesAsync"/>; whether breakpoints were sent under this machine's path of a file whose own is known now.</summary>
		internal async Task<bool> MustResendBreakpointsAsync()
		{
			await LearnElsewhereSourcesAsync().ConfigureAwait(false);
			return ElsewhereSources != null && breakpointsSentAsHere.Keys.Any(f => ElsewhereSources.ToThere(f) != null);
		}

		string ToAdapterPath(string fileName) => ElsewhereSources?.ToThere(fileName) ?? fileName;

		/// <param name="clientId">Sent as the DAP "clientID"/"clientName" - purely informational
		/// (shows up in adapter logs), but distinguishes which host started the session.</param>
		/// <param name="log">Optional SEND/RECV/error trace sink, forwarded to the underlying
		/// <see cref="DapClient"/>. No-op by default.</param>
		/// <param name="sharpDbgArtifactsPathFromRepoRoot">Path segments from the repo root
		/// (found by walking up from <see cref="AppContext.BaseDirectory"/> looking for
		/// ".gitmodules") down to the sibling sharpdbg checkout's "artifacts" dir, used as a
		/// fallback when no bundled adapter is found. The default points at "../sharpdbg"; hosts
		/// with another layout pass their own segments.</param>
		public DapSession(string clientId = "OpenDevelop", Action<string> log = null,
			string[] sharpDbgArtifactsPathFromRepoRoot = null)
		{
			this.clientId = clientId;
			this.log = log ?? (_ => { });
			sharpDbgArtifactsSegments = sharpDbgArtifactsPathFromRepoRoot ?? new[] { "..", "sharpdbg" };
		}

		/// <summary>Connects to an already running DAP adapter. The caller owns the remote debuggee's lifecycle.</summary>
		public async Task StartRemoteAsync(string host, int port, JsonObject attachOptions, CancellationToken cancellationToken = default)
		{
			if (client != null || adapterProcess != null || remoteAdapter != null)
				throw new InvalidOperationException("The debug session has already started.");
			launchMode = DapLaunchMode.AttachToProcess;
			cancellationTokenSource = new CancellationTokenSource();
			var socket = new TcpClient();
			remoteAdapter = socket;
			try {
				await socket.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
				var stream = socket.GetStream();
				var connection = new DapClient(stream, stream, log);
				client = connection;
				connection.EventReceived += OnDapEvent;
				Volatile.Write(ref remoteConnected, 1);
				connection.Disconnected += () => {
					connection.FailPendingRequests(new IOException("The remote debug adapter closed the connection."));
					if (Interlocked.Exchange(ref remoteConnected, 0) != 0) {
						_ = Task.Run(() => { CleanupSession(); Exited?.Invoke(); });
					}
				};
				connection.Start();
				var initialize = await connection.SendRequestAsync("initialize", new JsonObject {
					["clientID"] = clientId, ["clientName"] = clientId, ["adapterID"] = "sharpdbg",
					["linesStartAt1"] = true, ["columnsStartAt1"] = true, ["supportsRunInTerminalRequest"] = false
				}, cancellationToken).ConfigureAwait(false);
				EnsureRemoteSuccess(initialize, "initialize");
				Capabilities = ParseCapabilities(initialize);
				var response = await connection.SendRequestAsync("attach", (JsonObject)(attachOptions?.DeepClone() ?? new JsonObject()), cancellationToken).ConfigureAwait(false);
				EnsureRemoteSuccess(response, "attach");
			} catch {
				Interlocked.Exchange(ref remoteConnected, 0);
				CleanupSession();
				throw;
			}
		}

		/// <summary>The adapter told that the program ended; the request that still waits then fails with it.</summary>
		volatile bool programEnded;

		static void EnsureRemoteSuccess(JsonObject response, string command)
		{
			if (response?["success"]?.GetValue<bool>() == false)
				throw new InvalidOperationException("Remote adapter " + command + " failed: " + (response["message"]?.GetValue<string>() ?? "unknown error"));
		}

		public async Task StartAsync(string targetPath, string workingDirectory, bool breakAtBeginning,
			IEnumerable<string> arguments = null,
			DapLaunchMode launchMode = DapLaunchMode.Launch, CancellationToken cancellationToken = default,
			IEnumerable<KeyValuePair<string, string>> launchEnvironment = null,
			bool noDebug = false,
			int? attachProcessId = null,
			string debuggeeRuntimeHost = null,
			JsonObject attachOptions = null,
			IEnumerable<KeyValuePair<string, string>> adapterEnvironment = null)
		{
			var argumentList = arguments != null ? arguments.ToList() : new List<string>();
			string adapterDll = ResolveAdapterDll();
			if (adapterDll == null) {
				throw new FileNotFoundException("SharpDbg.Cli.dll was not found. Restore the LeXtudio.SharpDbg.Cli package from GitHub Packages (lextudio_github) and rebuild the debugger add-in.");
			}

			this.launchMode = launchMode;
			launchTarget = targetPath;
			cancellationTokenSource = new CancellationTokenSource();
			string debuggeeHost = launchMode switch {
				DapLaunchMode.OpenDump => ResolveDotNetHost(),
				// Its program file is native: the application's launcher or a dotnet host, of the architecture the process runs as
				DapLaunchMode.AttachToProcess => ResolveDebuggeeHost(attachProcessId is { } id ? GetProgramFile(id) : null),
				_ => ResolveDebuggeeHost(targetPath)
			};
			// The adapter stays on debuggeeHost (it needs that root's runtime, and the dbgshim of its own
			// architecture). The DEBUGGEE may need another root's runtime: a net11.0 program built with a
			// pre-release SDK 11 runs only on the .NET 11 runtime in that SDK's root (see
			// DotNetStartBehavior.UseRuntimeOfProjectSdk). Use that host for the debuggee when it is of
			// the same architecture as the adapter's, so the adapter can still debug it.
			string debuggeeLaunchHost = debuggeeHost;
			if (!string.IsNullOrEmpty(debuggeeRuntimeHost) && File.Exists(debuggeeRuntimeHost)) {
				var adapterMachine = ReadMachine(debuggeeHost);
				if (adapterMachine == null || adapterMachine == ReadMachine(debuggeeRuntimeHost))
					debuggeeLaunchHost = debuggeeRuntimeHost;
			}
			adapterLogPath = CreateAdapterLogPath();
			adapterProcess = LaunchAdapter(adapterDll, debuggeeHost, adapterLogPath, adapterEnvironment);
			await ConnectAdapterProcessAsync(cancellationToken).ConfigureAwait(false);
			if (launchMode == DapLaunchMode.AttachToSuspendedProcess && adapterProcess.ProcessId == null) {
				// Without processes there is nothing to start here and to attach to: the adapter runs the program itself.
				this.launchMode = launchMode = DapLaunchMode.Launch;
				if (adapterProcess is not ITerminalProcessStarter terminal)
					TerminalLauncher = null;
				else if (TerminalLauncher != null)
					await TerminalLauncher(debuggeeLaunchHost, argumentList.Prepend(targetPath).ToList(), workingDirectory ?? Path.GetDirectoryName(targetPath),
						(launchEnvironment ?? []).ToDictionary(variable => variable.Key, variable => variable.Value), terminal).ConfigureAwait(false);
			}

			if (launchMode == DapLaunchMode.AttachToProcess) {
				DebuggeeProcessId = attachProcessId;
				var attachArguments = new JsonObject {
					["processId"] = attachProcessId,
					["console"] = "internalConsole",
					["justMyCode"] = JustMyCode,
					["enableEditAndContinue"] = EnableEditAndContinue,
					// The IDE (its decompiler add-in) decides whether and how a module without a PDB gets symbols; with no provider nothing is
					// decompiled. An adapter that does not know the argument keeps decompiling by itself.
					["decompileExternalCode"] = false,
					["suppressJitOptimization"] = SuppressJitOptimization
				};
				if (DetachesOnStop)
					attachArguments["detachOnClientLoss"] = true;
				// Adapter-specific attach settings, e.g. where an iOS simulator target's debugger libraries are
				foreach (var option in attachOptions ?? new JsonObject())
					attachArguments[option.Key] = option.Value?.DeepClone();
				await client.SendRequestAsync("attach", attachArguments, cancellationToken).ConfigureAwait(false);
			} else if (launchMode == DapLaunchMode.OpenDump) {
				await client.SendRequestAsync("launch", CreateDumpArguments(targetPath, DumpModuleFolders, JustMyCode), cancellationToken).ConfigureAwait(false);
			} else if (launchMode == DapLaunchMode.AttachToSuspendedProcess) {
				debuggeeProcess = TerminalLauncher != null
					? await LaunchDebuggeeInTerminalAsync(debuggeeLaunchHost, targetPath, workingDirectory, argumentList, launchEnvironment).ConfigureAwait(false)
					: LaunchDebuggeeSuspended(debuggeeLaunchHost, targetPath, workingDirectory, argumentList, launchEnvironment);
				DebuggeeProcessId = debuggeeProcess.Id;
				await client.SendRequestAsync("attach", WithJitOptimization(CreateSuspendedAttachArguments(debuggeeProcess.Id, EnableEditAndContinue, JustMyCode, breakAtBeginning)), cancellationToken).ConfigureAwait(false);
			} else {
				string program = targetPath;
				var args = new JsonArray();
				var env = new JsonObject();
				// Run Without Debugging: SharpDbg starts "program" as is, with no debugger attached. A
				// managed .dll is not executable, so run it the way the debug path's suspended launch
				// does: under the debuggee's own dotnet host, pointed at that host's install.
				if (noDebug && targetPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) {
					program = debuggeeLaunchHost;
					args.Add(targetPath);
					if (Path.IsPathRooted(debuggeeLaunchHost)) {
						env["DOTNET_ROOT"] = Path.GetDirectoryName(debuggeeLaunchHost);
						env["DOTNET_HOST_PATH"] = debuggeeLaunchHost;
					}
				}
				foreach (var argument in argumentList) {
					args.Add(argument);
				}
				foreach (var variable in launchEnvironment ?? Enumerable.Empty<KeyValuePair<string, string>>()) {
					env[variable.Key] = variable.Value;
				}
				await client.SendRequestAsync("launch", WithJitOptimization(CreateLaunchArguments(program, args, workingDirectory ?? Path.GetDirectoryName(targetPath),
					env, breakAtBeginning, noDebug, EnableEditAndContinue, JustMyCode)), cancellationToken).ConfigureAwait(false);
			}
		}

		async Task ReadAdapterStderrAsync(Stream stderr, CancellationToken cancellationToken)
		{
			await Task.Yield();
			try {
				// On Windows a program writes in the code page of the console; elsewhere in UTF-8.
				using var reader = new StreamReader(stderr, OperatingSystem.IsWindows() ? Console.OutputEncoding : System.Text.Encoding.UTF8);
				while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line) {
					if (line.Length == 0)
						continue;
					lock (adapterStderrTail) {
						adapterStderrTail.Enqueue(line);
						while (adapterStderrTail.Count > AdapterStderrTailLines)
							adapterStderrTail.Dequeue();
					}
					OutputReceived?.Invoke(line + Environment.NewLine);
				}
			} catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) {
				// The session is being cleaned up; a program that has the adapter's stderr may still hold it open.
			} finally {
				adapterStderrEnded.TrySetResult();
			}
		}

		/// <summary>Connects to the started <see cref="adapterProcess"/> and initializes it.</summary>
		async Task ConnectAdapterProcessAsync(CancellationToken cancellationToken)
		{
			// Surface the adapter's (and, since the debuggee inherits it, the debuggee's) stderr to
			// the caller so it can be shown in the Debug output channel. Without this an adapter
			// crash or a debuggee launch failure (e.g. "the specified framework was not found")
			// was completely invisible - the session just died and the UI kept stale markers.
			var adapter = adapterProcess;
			adapterStderrReading = new CancellationTokenSource();
			_ = ReadAdapterStderrAsync(adapter.StandardError, adapterStderrReading.Token);
			var connection = new DapClient(adapter.StandardOutput, adapter.StandardInput, log);
			client = connection;
			connection.EventReceived += OnDapEvent;
			connection.Disconnected += () => connection.FailPendingRequests(DescribeAdapterExit(adapter));
			connection.Start();

			var initialize = connection.SendRequestAsync("initialize", new JsonObject {
				["clientID"] = clientId,
				["clientName"] = clientId,
				["adapterID"] = "sharpdbg",
				["linesStartAt1"] = true,
				["columnsStartAt1"] = true,
				["supportsRunInTerminalRequest"] = false
			}, cancellationToken);
			// After the request was sent: this also sees an adapter that has ended already, and fails the request with what it said.
			_ = adapter.Exit.ContinueWith(_ => AdapterProcessExited(adapter), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
			JsonObject initializeResponse = await initialize.ConfigureAwait(false);
			Capabilities = ParseCapabilities(initializeResponse);
		}

		/// <summary>
		/// Debugs a program in another environment, such as a container: <paramref name="command"/> (the program, then its arguments)
		/// runs this machine's adapter there and passes its standard streams on, and the adapter starts <paramref name="program"/>
		/// itself. Every path but the command's own is the other environment's.
		/// </summary>
		/// <param name="command">What to run for a given folder of the adapter and file name of its assembly.</param>
		public async Task StartElsewhereAsync(string executable, Func<string, string, IReadOnlyList<string>> command, string dotnetHost, string program,
			IEnumerable<string> arguments, string workingDirectory, IEnumerable<KeyValuePair<string, string>> environment, bool breakAtBeginning, CancellationToken cancellationToken = default)
		{
			launchMode = DapLaunchMode.Launch;
			launchTarget = program;
			await StartAdapterElsewhereAsync(executable, command, cancellationToken).ConfigureAwait(false);

			var args = new JsonArray { program };
			foreach (string argument in arguments ?? Enumerable.Empty<string>())
				args.Add(argument);
			var env = new JsonObject();
			foreach (var variable in environment ?? Enumerable.Empty<KeyValuePair<string, string>>())
				env[variable.Key] = variable.Value;
			int slash = program.LastIndexOf('/');
			await client.SendRequestAsync("launch", WithJitOptimization(CreateLaunchArguments(dotnetHost, args,
				string.IsNullOrEmpty(workingDirectory) ? (slash > 0 ? program.Substring(0, slash) : "/") : workingDirectory,
				env, breakAtBeginning, noDebug: false, EnableEditAndContinue, JustMyCode)), cancellationToken).ConfigureAwait(false);
		}

		/// <summary>How long a program attached to elsewhere may take to answer.</summary>
		static readonly TimeSpan ElsewhereAttachTimeout = TimeSpan.FromSeconds(15);

		/// <summary>
		/// Debugs a program that already runs in another environment; <see cref="Stop"/>, and the loss of this IDE, leave it running.
		/// Call <see cref="WaitForAttachedProgramAsync"/> after <see cref="ConfigurationDoneAsync"/>.
		/// </summary>
		/// <param name="processId">The program's process id there.</param>
		public async Task AttachElsewhereAsync(string executable, Func<string, string, IReadOnlyList<string>> command, int processId, CancellationToken cancellationToken = default)
		{
			launchMode = DapLaunchMode.AttachToProcess;
			DetachesOnStop = true;
			await StartAdapterElsewhereAsync(executable, command, cancellationToken).ConfigureAwait(false);
			await client.SendRequestAsync("attach", WithJitOptimization(CreateElsewhereAttachArguments(processId, EnableEditAndContinue, JustMyCode)), cancellationToken).ConfigureAwait(false);
		}

		internal static JsonObject CreateElsewhereAttachArguments(int processId, bool enableEditAndContinue, bool justMyCode)
		{
			return new JsonObject {
				["processId"] = processId,
				["console"] = "internalConsole",
				["enableEditAndContinue"] = enableEditAndContinue,
				["justMyCode"] = justMyCode,
				["decompileExternalCode"] = false,
				// Ending the program with a lost client would freeze it for good when it is process 1 of a container, which
				// cannot be killed from inside.
				["detachOnClientLoss"] = true
			};
		}

		/// <summary>
		/// Waits until the program's runtime has answered. The adapter says nothing when it never does: the adapter has to run as the
		/// program's user, and the program must not have turned its diagnostics off.
		/// </summary>
		public async Task WaitForAttachedProgramAsync(CancellationToken cancellationToken = default)
		{
			for (var waited = Stopwatch.StartNew(); ; await Task.Delay(100, cancellationToken).ConfigureAwait(false)) {
				lock (modulesLock) {
					if (modules.Count > 0)
						return;
				}
				if (client == null)
					throw new InvalidOperationException("The debug session ended before the program answered.");
				if (waited.Elapsed > ElsewhereAttachTimeout)
					throw new InvalidOperationException("The program's .NET runtime does not answer. The debugger must run as the program's user, and the program must have its diagnostics on (DOTNET_EnableDiagnostics) and a temporary folder it can write to.");
			}
		}

		async Task StartAdapterElsewhereAsync(string executable, Func<string, string, IReadOnlyList<string>> command, CancellationToken cancellationToken)
		{
			if (client != null || adapterProcess != null || remoteAdapter != null)
				throw new InvalidOperationException("The debug session has already started.");
			string adapterDll = ResolveAdapterDll()
				?? throw new FileNotFoundException("SharpDbg.Cli.dll was not found beside the debugger add-in.");
			RunsElsewhere = true;
			cancellationTokenSource = new CancellationTokenSource();
			adapterProcess = StartAdapter(executable, command(Path.GetDirectoryName(adapterDll), Path.GetFileName(adapterDll)), WithToolEnvironment(ToolEnvironment));
			await ConnectAdapterProcessAsync(cancellationToken).ConfigureAwait(false);
		}

		/// <summary>
		/// Variables for the command that runs the adapter elsewhere, on top of the IDE's; set before <see cref="StartElsewhereAsync"/> or
		/// <see cref="AttachElsewhereAsync"/>. Null or empty for none.
		/// </summary>
		public IReadOnlyDictionary<string, string> ToolEnvironment { get; set; }

		/// <summary>The complete environment of a tool: the IDE's with <paramref name="additions"/>; null, which means the IDE's, without any.</summary>
		internal static IReadOnlyDictionary<string, string> WithToolEnvironment(IReadOnlyDictionary<string, string> additions)
		{
			if (additions is not { Count: > 0 })
				return null;
			var environment = InheritedEnvironment();
			foreach (var variable in additions)
				environment[variable.Key] = variable.Value;
			return environment;
		}

		static Dictionary<string, string> InheritedEnvironment()
		{
			var environment = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
			foreach (System.Collections.DictionaryEntry variable in Environment.GetEnvironmentVariables())
				environment[(string)variable.Key] = (string)variable.Value;
			return environment;
		}

		/// <summary>The debug adapter this machine has; null when none was found.</summary>
		public static string FindAdapter() => new DapSession().ResolveAdapterDll();

		JsonObject WithJitOptimization(JsonObject arguments)
		{
			arguments["suppressJitOptimization"] = SuppressJitOptimization;
			if (NativeDebugging)
				arguments["nativeDebugging"] = true;
			return arguments;
		}

		internal static JsonObject CreateLaunchArguments(string program, JsonArray args, string workingDirectory, JsonObject env,
			bool breakAtBeginning, bool noDebug, bool enableEditAndContinue, bool justMyCode = true)
		{
			var result = new JsonObject {
			["program"] = program,
			["args"] = args,
			["cwd"] = workingDirectory,
			["env"] = env,
			["decompileExternalCode"] = false,
			["stopAtEntry"] = breakAtBeginning,
			["console"] = "internalConsole",
			["justMyCode"] = justMyCode,
				["noDebug"] = noDebug
			};
			if (enableEditAndContinue)
				result["enableEditAndContinue"] = true;
			return result;
		}

		/// <summary>Where the assemblies of a dump may be when they are no longer where its process had them.</summary>
		public IReadOnlyList<string> DumpModuleFolders { get; set; } = Array.Empty<string>();

		internal static JsonObject CreateDumpArguments(string path, IEnumerable<string> moduleFolders, bool justMyCode)
		{
			return new JsonObject {
				["dumpPath"] = path,
				["moduleSearchPaths"] = new JsonArray(moduleFolders.Select(folder => (JsonNode)folder).ToArray()),
				["justMyCode"] = justMyCode,
				["decompileExternalCode"] = false
			};
		}

		/// <param name="stopAtEntry">
		/// Break at the program's first line (the Break at Beginning option, Step Into New Instance): the process waits suspended before its
		/// runtime has loaded the program, so the adapter can stop at its entry as a launch does.
		/// </param>
		internal static JsonObject CreateSuspendedAttachArguments(int processId, bool enableEditAndContinue, bool justMyCode, bool stopAtEntry)
		{
			return new JsonObject {
				["processId"] = processId,
				["stopAtEntry"] = stopAtEntry,
				["console"] = "internalConsole",
				["justMyCode"] = justMyCode,
				["enableEditAndContinue"] = enableEditAndContinue,
				// The IDE (its decompiler add-in) decides whether and how a module without a PDB gets symbols; with no provider nothing is
				// decompiled. An adapter that does not know the argument keeps decompiling by itself.
				["decompileExternalCode"] = false
			};
		}

		/// <summary>Applies a Roslyn EnC metadata/IL delta to a stopped SharpDbg debuggee.</summary>
		/// <remarks>
		/// <paramref name="lineMaps"/> (the lines the edit kept, per document) let SharpDbg move a frame that is executing an
		/// updated method onto the new version; an adapter that does not know the argument ignores it, and the frame then
		/// finishes its old code.
		/// </remarks>
		public async Task ApplyDeltasAsync(Guid mvid, byte[] metadata, byte[] il, byte[] pdb = null, int[]? updatedMethodTokens = null,
			CancellationToken cancellationToken = default, HotReloadSourceLineMap[]? lineMaps = null)
		{
			if (client == null) throw new InvalidOperationException("The debug session has not started.");
			var response = await client.SendRequestAsync("sharpdbg/applyDeltas", new JsonObject {
				["mvid"] = mvid.ToString("D"), ["metadata"] = Convert.ToBase64String(metadata),
				["il"] = Convert.ToBase64String(il), ["pdb"] = Convert.ToBase64String(pdb ?? Array.Empty<byte>()),
				["updatedMethodTokens"] = updatedMethodTokens is { Length: > 0 }
					? new JsonArray(updatedMethodTokens.Select(token => (JsonNode?)token).ToArray()) : null,
				["lineMaps"] = LineMapsJson(lineMaps)
			}, cancellationToken).ConfigureAwait(false);
			if (response?["success"]?.GetValue<bool>() == false)
				throw new InvalidOperationException(response["message"]?.GetValue<string>() ?? "sharpdbg/applyDeltas failed.");
		}

		/// <summary>The <c>lineMaps</c> argument of <c>sharpdbg/applyDeltas</c>, or null when there are none.</summary>
		public static JsonArray? LineMapsJson(HotReloadSourceLineMap[]? lineMaps)
		{
			if (lineMaps is not { Length: > 0 })
				return null;
			return new JsonArray(lineMaps.Select(map => (JsonNode?)new JsonObject {
				["documentPath"] = map.DocumentPath,
				["unchangedLines"] = new JsonArray(map.UnchangedLines.Select(range => (JsonNode?)new JsonObject {
					["oldStartLine"] = range.OldStartLine, ["newStartLine"] = range.NewStartLine, ["lineCount"] = range.LineCount
				}).ToArray())
			}).ToArray());
		}

		/// <summary>
		/// Sends the DAP "configurationDone" request, telling the adapter the IDE is done
		/// configuring the session (setting breakpoints, exception filters, etc.) and the
		/// debuggee may now actually start running. Must be called after <see cref="StartAsync"/>
		/// and after any breakpoints have been sent via <see cref="SetBreakpointsAsync"/> -
		/// most adapters (including SharpDbg) silently ignore breakpoints set afterwards.
		/// </summary>
		public async Task ConfigurationDoneAsync(CancellationToken cancellationToken = default)
		{
			// In Launch mode SharpDbg answers "configurationDone" only once the debuggee's .NET runtime
			// has started - for a native host (EXCEL.EXE loading an add-in) that can take arbitrarily
			// long. An adapter that dies instead still fails this promptly via DapClient.Disconnected.
			Task<JsonObject> configurationDone = client.SendRequestAsync("configurationDone", null, cancellationToken,
				launchMode == DapLaunchMode.Launch ? Timeout.InfiniteTimeSpan : (TimeSpan?)null);
			// No timeout, but no silence either: say once what the session is waiting on
			if (launchMode == DapLaunchMode.Launch) {
				using (var noticeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)) {
					var notice = Task.Delay(RuntimeLoadNoticeDelay, noticeCts.Token);
					if (await Task.WhenAny(configurationDone, notice).ConfigureAwait(false) == notice && notice.Status == TaskStatus.RanToCompletion) {
						OutputReceived?.Invoke(string.Format(ICSharpCode.Core.StringParser.Parse("${res:Debugger.WaitingForRuntime}"), Path.GetFileName(launchTarget)) + Environment.NewLine);
						// Nothing above says WHY it has not happened. The adapter knows - it is the one
						// that launched the host and is waiting on its runtime - so quote it here rather
						// than let the session sit silent until someone guesses.
						string logTail = ReadAdapterLogTail();
						if (logTail != null) {
							OutputReceived?.Invoke("Adapter log (last " + AdapterLogTailLines + " lines):" + Environment.NewLine +
								logTail + Environment.NewLine);
						}
					}
					noticeCts.Cancel();
				}
			}
			JsonObject response;
			try {
				response = await configurationDone.ConfigureAwait(false);
			} catch (ObjectDisposedException) when (programEnded) {
				throw new DapProgramEndedException();
			}
			if (ErrorMessage(response) is { } error)
				throw new DapStartFailedException(error);

			// DapLaunchMode.AttachToSuspendedProcess left the debuggee's runtime suspended at
			// startup precisely so breakpoints/configuration land before any of its code runs -
			// resume it now that configuration is done, the same point a plain "launch" adapter
			// would start the debuggee at.
			if (launchMode == DapLaunchMode.AttachToSuspendedProcess && debuggeeProcess != null) {
				await ResumeDebuggeeRuntimeAsync().ConfigureAwait(false);
			}

			Started?.Invoke();
		}

		/// <summary>
		/// Resumes the runtime the debuggee was started suspended. The diagnostic socket is created by
		/// the runtime, so a debuggee that is still starting has none yet, and one that already died
		/// never will; the two need different answers, so wait only while the process is alive and
		/// name the exit code when it is not (its own stderr has already gone to the Debug output).
		/// </summary>
		async Task ResumeDebuggeeRuntimeAsync()
		{
			var process = debuggeeProcess;
			var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
			while (true) {
				try {
					new DiagnosticsClient(process.Id).ResumeRuntime();
					return;
				} catch (ServerNotAvailableException) {
					if (process.HasExited) {
						// What it wrote, such as why the host found no runtime, comes before the error.
						await WaitForEndAsync(process).ConfigureAwait(false);
						// A program the terminal started is not this process's child: its exit code cannot be read
						throw new DapStartFailedException(TerminalLauncher == null
							? string.Format(ICSharpCode.Core.StringParser.Parse("${res:Debugger.ProgramEndedWithCode}"), process.ExitCode) : EndedInTerminal);
					}
					if (DateTime.UtcNow >= deadline)
						throw;
					await Task.Delay(100).ConfigureAwait(false);
				}
			}
		}

		/// <summary>Waits until a program that is ending is gone and its output is read. A child of it can keep the output open: not for long.</summary>
		/// <returns>The exit code, if it can be read: not that of a program which the terminal started.</returns>
		static async Task<int?> WaitForEndAsync(Process process)
		{
			using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
			try {
				await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
			} catch (OperationCanceledException) {
			}
			try {
				return process.HasExited ? process.ExitCode : null;
			} catch (InvalidOperationException) {
				return null;
			}
		}

		void ProgramEnded(int? exitCode)
		{
			// "exited" and "terminated" both come.
			if (programEnded)
				return;
			programEnded = true;
			var process = Interlocked.Exchange(ref debuggeeProcess, null);
			CleanupSession();
			if (process == null) {
				// SharpDbg says 0 also when it does not know the code.
				DebuggeeExitCode = exitCode != 0 ? exitCode : null;
				Exited?.Invoke();
				return;
			}
			Task.Run(async () => {
				using (process)
					DebuggeeExitCode = await WaitForEndAsync(process).ConfigureAwait(false);
				Exited?.Invoke();
			}).FireAndForget();
		}

		/// <param name="allCondition">The exception types the "all" filter is limited to (DAP's filterOptions); null sends no such filter.</param>
		/// <param name="moduleOptions">Further options of the "all" filter, each for exception types thrown in some modules.</param>
		public async Task SetExceptionBreakpointsAsync(IEnumerable<string> filters, string allCondition = null, IReadOnlyList<(string Condition, string Modules)> moduleOptions = null, CancellationToken cancellationToken = default)
		{
			var filterArray = new JsonArray();
			foreach (var filter in filters ?? Array.Empty<string>()) {
				filterArray.Add(filter);
			}
			var arguments = new JsonObject { ["filters"] = filterArray };
			var options = new JsonArray();
			if (allCondition != null)
				options.Add(new JsonObject { ["filterId"] = "all", ["condition"] = allCondition });
			foreach (var (condition, modules) in moduleOptions ?? Array.Empty<(string, string)>())
				options.Add(new JsonObject { ["filterId"] = "all", ["condition"] = condition, ["modules"] = modules });
			if (options.Count > 0)
				arguments["filterOptions"] = options;
			await client.SendRequestAsync("setExceptionBreakpoints", arguments, cancellationToken).ConfigureAwait(false);
		}

		const string StartupHooksVariable = "DOTNET_STARTUP_HOOKS";

		/// <summary>The hook that clears the suspend variable in a debuggee (Debugger.StartupHook), deployed beside this add-in.</summary>
		public static string StartupHookPath =>
			Path.Combine(Path.GetDirectoryName(typeof(DapSession).Assembly.Location) ?? string.Empty, "OpenDevelop.Debugger.StartupHook.dll");

		/// <summary>The startup hook list <paramref name="hooks"/> with <paramref name="hookPath"/> first, added once.</summary>
		public static string WithStartupHook(string hooks, string hookPath)
		{
			var entries = (hooks ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
				.Where(entry => !string.Equals(entry, hookPath, StringComparison.OrdinalIgnoreCase));
			return string.Join(Path.PathSeparator, new[] { hookPath }.Concat(entries));
		}

		/// <summary>
		/// Starts the debuggee in a terminal of the IDE, where the user can type its input, instead of with its output in the Debug
		/// window: the program, its arguments, its folder and the variables to set (an empty value unsets one), and the answer is
		/// the started program's process id. Null starts it as before.
		/// An adapter that is no process of the operating system runs the program itself. When its <see cref="IProgramProcess"/> is also an
		/// <see cref="ITerminalProcessStarter"/>, that one is passed on and gives the terminal its end of the program, which the
		/// "launch" request that follows then starts; the answer is not used.
		/// </summary>
		public Func<string, IReadOnlyList<string>, string, IReadOnlyDictionary<string, string>, ITerminalProcessStarter, Task<int?>> TerminalLauncher { get; set; }

		static string EndedInTerminal => ICSharpCode.Core.StringParser.Parse("${res:Debugger.ProgramEndedInTerminal}");

		/// <summary>As <see cref="LaunchDebuggeeSuspended"/>, but in the terminal of <see cref="TerminalLauncher"/>.</summary>
		async Task<Process> LaunchDebuggeeInTerminalAsync(string dotnetHost, string targetDll, string workingDirectory, IEnumerable<string> arguments,
			IEnumerable<KeyValuePair<string, string>> launchEnvironment)
		{
			var startInfo = CreateSuspendedStartInfo(dotnetHost, targetDll, workingDirectory, arguments, launchEnvironment);
			var processId = await TerminalLauncher(startInfo.FileName, startInfo.ArgumentList.ToList(), startInfo.WorkingDirectory,
				TerminalEnvironment(startInfo.Environment, Environment.GetEnvironmentVariables()), null).ConfigureAwait(false)
				?? throw new InvalidOperationException("The Terminal window did not tell the process id of the program it started.");
			Process process;
			try {
				process = Process.GetProcessById(processId);
				process.EnableRaisingEvents = true;
			} catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) {
				// Gone already, as the host is that finds no runtime for the program
				throw new DapStartFailedException(EndedInTerminal);
			}
			OutputReceived?.Invoke("> " + Path.GetFileName(targetDll) + " runs in the Terminal window, which takes its input." + Environment.NewLine);
			return process;
		}

		/// <summary>
		/// What a terminal, which starts with the IDE's own variables, must set to give the program <paramref name="wanted"/>: those
		/// that differ, and an empty value for those it must not have.
		/// </summary>
		internal static IReadOnlyDictionary<string, string> TerminalEnvironment(IDictionary<string, string> wanted, System.Collections.IDictionary inherited)
		{
			var result = new Dictionary<string, string>();
			foreach (var (name, value) in wanted)
				if (!Equals(inherited[name] as string, value))
					result[name] = value ?? string.Empty;
			foreach (System.Collections.DictionaryEntry entry in inherited)
				if (!wanted.ContainsKey((string)entry.Key))
					result[(string)entry.Key] = string.Empty;
			return result;
		}

		Process LaunchDebuggeeSuspended(string dotnetHost, string targetDll, string workingDirectory, IEnumerable<string> arguments,
			IEnumerable<KeyValuePair<string, string>> launchEnvironment)
		{
			var processStartInfo = CreateSuspendedStartInfo(dotnetHost, targetDll, workingDirectory, arguments, launchEnvironment);
			processStartInfo.RedirectStandardOutput = true;
			processStartInfo.RedirectStandardError = true;
			var process = new Process { StartInfo = processStartInfo, EnableRaisingEvents = true };
			process.Start();
			process.OutputDataReceived += (s, e) => {
				if (!string.IsNullOrEmpty(e.Data)) {
					OutputReceived?.Invoke(e.Data + Environment.NewLine);
					DebuggeeOutputReceived?.Invoke(e.Data, false);
				}
			};
			process.ErrorDataReceived += (s, e) => {
				if (!string.IsNullOrEmpty(e.Data)) {
					OutputReceived?.Invoke(e.Data + Environment.NewLine);
					DebuggeeOutputReceived?.Invoke(e.Data, true);
				}
			};
			process.BeginOutputReadLine();
			process.BeginErrorReadLine();
			return process;
		}

		/// <summary>The debuggee's start, suspended at the runtime's start-up, with the variables a debugged program gets.</summary>
		ProcessStartInfo CreateSuspendedStartInfo(string dotnetHost, string targetDll, string workingDirectory, IEnumerable<string> arguments,
			IEnumerable<KeyValuePair<string, string>> launchEnvironment)
		{
			var processStartInfo = new ProcessStartInfo {
				FileName = dotnetHost,
				RedirectStandardInput = false,
				UseShellExecute = false,
				CreateNoWindow = true,
				WorkingDirectory = workingDirectory ?? Path.GetDirectoryName(targetDll) ?? Environment.CurrentDirectory
			};
			processStartInfo.ArgumentList.Add(targetDll);
			foreach (var argument in arguments) {
				processStartInfo.ArgumentList.Add(argument);
			}
			// Suspends the runtime immediately at startup (before Main runs) so the DAP session
			// can attach and land breakpoints before any debuggee code executes; resumed by
			// ConfigurationDoneAsync above once the DAP configuration window closes.
			processStartInfo.Environment["DOTNET_DefaultDiagnosticPortSuspend"] = "1";
			UseDotNetHost(processStartInfo.Environment, dotnetHost);
			// Diagnostic/telemetry env vars that can interfere with a suspended-attach session
			// (forced tiering/GC modes, ReadyToRun disabling) if inherited from the IDE's own process.
			foreach (string envVar in new[] {
				"COMPLUS_FORCEENC", "COMPLUS_ReadyToRun", "COMPLUS_ZapDisable",
				"DOTNET_GCConserveMemory", "DOTNET_GCHeapCount", "DOTNET_GCNoAffinitize",
				"DOTNET_MODIFIABLE_ASSEMBLIES", "DOTNET_MULTILEVEL_LOOKUP", "DOTNET_TieredPGO",
				"DOTNET_gcServer", "_NO_DEBUG_HEAP"
			}) {
				processStartInfo.Environment.Remove(envVar);
			}
			// Apply explicit per-launch values after debugger sanitisation. In particular,
			// Uno Hot Reload requires DOTNET_MODIFIABLE_ASSEMBLIES=debug, which is otherwise
			// intentionally removed above to avoid leaking an IDE-wide setting into debuggees.
			if (launchEnvironment != null) {
				foreach (var variable in launchEnvironment) {
					processStartInfo.Environment[variable.Key] = variable.Value;
				}
			}
			// The suspend variable is for this process alone, but children inherit it and then wait forever at startup (the Blazor
			// debug proxy an ASP.NET Core server starts, worker processes, tools it runs). A startup hook removes it before Main.
			// Added after the per-launch values so a Hot Reload agent's hook list is kept, not replaced.
			if (File.Exists(StartupHookPath)) {
				processStartInfo.Environment.TryGetValue(StartupHooksVariable, out var hooks);
				processStartInfo.Environment[StartupHooksVariable] = WithStartupHook(hooks, StartupHookPath);
			}
			return processStartInfo;
		}

		/// <summary>How long <see cref="Stop"/> waits for the teardown before it hands it to the pool and returns.</summary>
		static readonly TimeSpan StopTeardownTimeout = TimeSpan.FromSeconds(5);
		static readonly TimeSpan ElsewhereExitTimeout = TimeSpan.FromSeconds(3);

		/// <summary>Ends the session and the program, which goes on when <see cref="DetachesOnStop"/> is set.</summary>
		public void Stop() => End(terminate: !DetachesOnStop);

		/// <summary>Ends the session and lets the program go on, also one that the IDE started.</summary>
		public void Detach() => End(terminate: false);

		void End(bool terminate)
		{
			Interlocked.Exchange(ref remoteConnected, 0);
			try {
				cancellationTokenSource?.Cancel();
			} catch (ObjectDisposedException) {
				// The connection was lost at the same moment, and CleanupSession runs on another thread.
			}
			try {
				client?.SendRequestAsync("disconnect", new JsonObject { ["terminateDebuggee"] = remoteAdapter == null && terminate }).Wait(1000);
			} catch {
			}
			// Stop runs on the UI thread (the Stop command, od.debug.stop), and the teardown can block without bound:
			// closing the adapter's pipes waits for a read still pending on them, and it takes cleanupLock, which the
			// adapter-exit handler may hold on a pool thread. A hosted Windows x64 run sat 4 minutes in od.debug.stop
			// although SharpDbg had answered the disconnect and exited within 40 ms. Do it on the pool and give it a
			// bounded time; whatever is left unfinished is only handle cleanup, not session state.
			var teardown = Task.Run(() => {
				try {
					// Killing the command that runs it elsewhere may leave the environment behind, so the adapter, which was
					// asked to disconnect, gets the time to end it. So does one that lets the program go: killed before that, it takes
					// the program along or leaves it suspended.
					if (adapterProcess is { } adapter && !adapter.WaitForExit(RunsElsewhere || !terminate ? (int)ElsewhereExitTimeout.TotalMilliseconds : 0)) {
						// A program that the adapter started is its child.
						adapter.Kill(entireProcessTree: RunsElsewhere || terminate);
					}
				} catch {
				}
				try {
					// In DapLaunchMode.AttachToSuspendedProcess the session owns the debuggee process
					// directly (it isn't the adapter's child) - "disconnect terminateDebuggee" above only
					// reaches a process the adapter itself launched via "launch", so it must be killed
					// here too or a stopped/paused debuggee is orphaned running forever.
					if (debuggeeProcess != null && !debuggeeProcess.HasExited) {
						if (terminate)
							debuggeeProcess.Kill(true);
						else
							// Let go before the configuration was done, its runtime still waits to be resumed; one that runs ignores it.
							new DiagnosticsClient(debuggeeProcess.Id).ResumeRuntime();
					}
				} catch {
				}
				CleanupSession();
			});
			try {
				if (!teardown.Wait(StopTeardownTimeout))
					AddInLog.Log.Warn("Debugger: the debug session's teardown is still running after " + StopTeardownTimeout.TotalSeconds + " s; Stop returns without waiting for it.");
			} catch (AggregateException) {
			}
		}

		public void Break()
		{
			if (client != null && ActiveThreadId == 0) {
				// A program attached to that has not stopped yet has no thread of its own here; "pause" needs one, and stops them all
				_ = PauseAnyThreadAsync();
				return;
			}
			SendControlRequest("pause");
		}

		async Task PauseAnyThreadAsync()
		{
			try {
				// Right after an attach the adapter knows no thread yet
				var wait = Stopwatch.StartNew();
				while (client is { } current && ActiveThreadId == 0) {
					if ((await GetThreadsAsync().ConfigureAwait(false)).FirstOrDefault() is { } thread) {
						Interlocked.Exchange(ref resumedAt, 0);
						if (ErrorMessage(await current.SendRequestAsync("pause", CreateControlArguments(thread.Id, false)).ConfigureAwait(false)) is { } message)
							OutputReceived?.Invoke(message + Environment.NewLine);
						return;
					}
					if (wait.Elapsed > TimeSpan.FromSeconds(20)) {
						log("Control request 'pause' was not sent: the debug adapter reports no thread.");
						return;
					}
					await Task.Delay(50).ConfigureAwait(false);
				}
			} catch (Exception ex) {
				log("Control request 'pause' failed: " + ex);
			}
		}

		public void Continue()
		{
			SendControlRequest("continue");
		}

		/// <param name="byInstruction">Whether to go to the next machine instruction instead of the next statement, when the adapter can.</param>
		public void StepInto(bool byInstruction = false)
		{
			SendControlRequest("stepIn", StepOnlyCurrentThread, byInstruction: byInstruction);
		}

		/// <summary>Steps into the call <paramref name="stepInTargetId"/> of <see cref="GetStepInTargetsAsync"/>, over the ones made before it.</summary>
		public void StepInto(int stepInTargetId)
		{
			SendControlRequest("stepIn", StepOnlyCurrentThread, stepInTargetId);
		}

		/// <summary>
		/// The calls left to make in the statement the current thread is stopped at, in the order they are made. Empty when the adapter cannot
		/// tell them. The targets are valid until the program runs.
		/// </summary>
		public async Task<IReadOnlyList<DapStepInTarget>> GetStepInTargetsAsync()
		{
			if (client == null || ActiveThreadId == 0 || !Capabilities.Supports("supportsStepInTargetsRequest")) {
				return Array.Empty<DapStepInTarget>();
			}
			// Whatever frame the user looks at, a step goes on from the top one.
			var frames = await GetStackFramesAsync(ActiveThreadId, 0, 1).ConfigureAwait(false);
			if (frames.Count == 0) {
				return Array.Empty<DapStepInTarget>();
			}
			JsonObject response = await client.SendRequestAsync("stepInTargets", new JsonObject { ["frameId"] = frames[0].Id }).ConfigureAwait(false);
			return ParseStepInTargets(response);
		}

		internal static IReadOnlyList<DapStepInTarget> ParseStepInTargets(JsonObject response)
		{
			if ((response?["body"] as JsonObject)?["targets"] is not JsonArray targets) {
				return Array.Empty<DapStepInTarget>();
			}
			return targets.OfType<JsonObject>().Where(target => target["id"] != null)
				.Select(target => new DapStepInTarget(target["id"].GetValue<int>(), target["label"]?.GetValue<string>() ?? string.Empty)).ToList();
		}

		/// <inheritdoc cref="StepInto(bool)"/>
		public void StepOver(bool byInstruction = false)
		{
			SendControlRequest("next", StepOnlyCurrentThread, byInstruction: byInstruction);
		}

		public void StepOut()
		{
			SendControlRequest("stepOut", StepOnlyCurrentThread);
		}

		/// <summary>The arguments of a step or continue request: the thread, whether only that thread runs, the call a step into is for, and whether a step goes to the next instruction.</summary>
		internal static JsonObject CreateControlArguments(int threadId, bool singleThread, int? stepInTargetId = null, bool byInstruction = false)
		{
			var arguments = new JsonObject { ["threadId"] = threadId };
			if (singleThread) {
				arguments["singleThread"] = true;
			}
			if (stepInTargetId is int targetId) {
				arguments["targetId"] = targetId;
			}
			if (byInstruction) {
				arguments["granularity"] = "instruction";
			}
			return arguments;
		}

		/// <summary>The <see cref="Stopwatch"/> timestamp of the last continue or step, 0 when the program was not resumed by one.</summary>
		long resumedAt;

		/// <summary>The time from a resume at <paramref name="resumedAt"/> to now, or null without one (for PerfTips).</summary>
		internal static TimeSpan? ElapsedSince(long resumedAt) => resumedAt == 0 ? null : Stopwatch.GetElapsedTime(resumedAt);

		void SendControlRequest(string command, bool singleThread = false, int? stepInTargetId = null, bool byInstruction = false)
		{
			if (client == null || ActiveThreadId == 0) {
				return;
			}
			Interlocked.Exchange(ref resumedAt, command == "pause" ? 0 : Stopwatch.GetTimestamp());
			var arguments = CreateControlArguments(ActiveThreadId, singleThread && Capabilities.Supports("supportsSingleThreadExecutionRequests"), stepInTargetId,
				byInstruction && Capabilities.Supports("supportsSteppingGranularity"));
			// Fire-and-forget: the caller (Break/Continue/StepInto/StepOver/StepOut) is a void method
			// on this class's own public API, and the DAP "continued"/"stopped" event that actually
			// follows is what callers observe, not this request's response. Not
			// ICSharpCode.SharpDevelop.SharpDevelopExtensions.FireAndForget() - this class's Dap/
			// subtree does not depend on that extension, so surface a fault the same way inline.
			_ = client.SendRequestAsync(command, arguments).ContinueWith(t => {
				if (t.IsFaulted) {
					log("Control request '" + command + "' failed: " + t.Exception);
				} else if (t.IsCompletedSuccessfully && ErrorMessage(t.Result) is { } message) {
					// Such as a step of a frozen thread: the program stays where it is, and only this says why.
					OutputReceived?.Invoke(message + Environment.NewLine);
				}
			}, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
		}

		/// <summary>The program ended while it was being started, as a native one does that never loads .NET: not a failure to tell about.</summary>
		public sealed class DapProgramEndedException() : InvalidOperationException("The program ended before debugging began.");

		/// <summary>The start did not succeed; the message is the reason, in words for the user.</summary>
		public sealed class DapStartFailedException(string message) : InvalidOperationException(message);

		/// <summary>The message of an error answer; null for any other.</summary>
		internal static string ErrorMessage(JsonObject response)
			=> response?["success"] is { } success && !success.GetValue<bool>() ? response["message"]?.GetValue<string>() ?? ICSharpCode.Core.StringParser.Parse("${res:Debugger.RequestRefused}") : null;

		/// <summary>
		/// Replaces the full set of breakpoints for a single source file (DAP semantics: this is
		/// not incremental - the whole list for the file is sent every time). Disabled breakpoints
		/// should simply be omitted from <paramref name="breakpoints"/> by the caller. Conditions
		/// and hit conditions are evaluated by the adapter itself, not by the IDE - and only sent
		/// at all if <see cref="Capabilities"/> says the connected adapter supports them.
		/// </summary>
		public Task<IReadOnlyList<DapBreakpointVerification>> SetBreakpointsAsync(string fileName, IReadOnlyList<(int Line, string Condition, string HitCondition, string LogMessage)> breakpoints)
		{
			return SetBreakpointsAsync(fileName, breakpoints.Select(bp => new DapSourceBreakpoint {
				Line = bp.Line, Condition = bp.Condition, HitCondition = bp.HitCondition, LogMessage = bp.LogMessage
			}).ToList());
		}

		/// <summary>
		/// As above, with an optional column per breakpoint: several statements of one line can each have their own
		/// breakpoint. The result has one entry per requested breakpoint, in the same order.
		/// </summary>
		public async Task<IReadOnlyList<DapBreakpointVerification>> SetBreakpointsAsync(string fileName, IReadOnlyList<DapSourceBreakpoint> breakpoints)
		{
			if (client == null) {
				return Array.Empty<DapBreakpointVerification>();
			}

			bool wantsCondition = breakpoints.Any(bp => !string.IsNullOrEmpty(bp.Condition));
			bool wantsHitCondition = breakpoints.Any(bp => !string.IsNullOrEmpty(bp.HitCondition));
			if (wantsCondition && !Capabilities.SupportsConditionalBreakpoints) {
				OutputReceived?.Invoke("> Warning: the connected debug adapter does not support conditional breakpoints; conditions will be ignored.\n");
			}
			if (wantsHitCondition && !Capabilities.SupportsHitConditionalBreakpoints) {
				OutputReceived?.Invoke("> Warning: the connected debug adapter does not support hit-count breakpoints; hit conditions will be ignored.\n");
			}

			if (breakpoints.Any(bp => bp.Filter != null || bp.WaitFor != null) && !SupportsBreakpointRules) {
				OutputReceived?.Invoke("> Warning: the connected debug adapter does not support breakpoint filters or dependencies; they will be ignored.\n");
			}
			if (breakpoints.Any(bp => bp.Snapshot) && !SupportsSnapshots) {
				OutputReceived?.Invoke("> Warning: the connected debug adapter does not support snapshots; these breakpoints will stop.\n");
			}

			SourcePaths?.AddFile(fileName);
			string adapterPath = ToAdapterPath(fileName);
			// Sent before the program's own path was known: the adapter would keep those beside the new ones.
			if (adapterPath != fileName && breakpointsSentAsHere.TryRemove(fileName, out _)) {
				await client.SendRequestAsync("setBreakpoints", new JsonObject {
					["source"] = new JsonObject { ["path"] = fileName },
					["breakpoints"] = new JsonArray()
				}).ConfigureAwait(false);
			} else if (adapterPath == fileName && ElsewhereSources != null) {
				breakpointsSentAsHere[fileName] = true;
			}
			var breakpointsArray = new JsonArray();
			foreach (var bp in breakpoints) {
				var entry = new JsonObject { ["line"] = bp.Line };
				if (bp.Column > 0) {
					entry["column"] = bp.Column;
				}
				if (!string.IsNullOrEmpty(bp.Condition) && Capabilities.SupportsConditionalBreakpoints) {
					entry["condition"] = bp.Condition;
				}
				if (!string.IsNullOrEmpty(bp.HitCondition) && Capabilities.SupportsHitConditionalBreakpoints) {
					entry["hitCondition"] = bp.HitCondition;
				}
				if (!string.IsNullOrEmpty(bp.LogMessage)) {
					entry["logMessage"] = bp.LogMessage;
				}
				if (bp.Snapshot && SupportsSnapshots) {
					entry["snapshot"] = true;
					if (bp.SnapshotLimit > 0 && SupportsBreakpointRules)
						entry["snapshotLimit"] = bp.SnapshotLimit;
					if (bp.SnapshotExpressions.Count > 0 && SupportsBreakpointRules)
						entry["snapshotExpressions"] = new JsonArray(bp.SnapshotExpressions.Select(e => (JsonNode)e).ToArray());
				}
				if (SupportsBreakpointRules) {
					if (bp.Key != null) entry["key"] = bp.Key;
					if (bp.WaitFor != null) entry["waitFor"] = bp.WaitFor;
					if (bp.Filter != null) entry["filter"] = bp.Filter;
				}
				breakpointsArray.Add(entry);
			}

			JsonObject response = await client.SendRequestAsync("setBreakpoints", new JsonObject {
				["source"] = new JsonObject { ["path"] = adapterPath },
				["breakpoints"] = breakpointsArray
			}).ConfigureAwait(false);

			var result = new List<DapBreakpointVerification>();
			JsonArray verified = response?["body"]?["breakpoints"] as JsonArray;
			if (verified != null) {
				foreach (var node in verified) {
					var obj = node as JsonObject;
					if (obj == null) continue;
					result.Add(ReadBreakpoint(obj));
				}
			}
			return result;
		}

		/// <summary>
		/// Replaces the function breakpoints (DAP "setFunctionBreakpoints"; the whole list each time, enabled ones only). The
		/// result has one entry per requested breakpoint, in the same order. An adapter without the capability gets nothing.
		/// </summary>
		public async Task<IReadOnlyList<DapBreakpointVerification>> SetFunctionBreakpointsAsync(IReadOnlyList<(string Name, string Condition)> breakpoints)
		{
			if (client == null || !Capabilities.SupportsFunctionBreakpoints) {
				return Array.Empty<DapBreakpointVerification>();
			}
			var array = new JsonArray();
			foreach (var bp in breakpoints) {
				var entry = new JsonObject { ["name"] = bp.Name };
				if (!string.IsNullOrEmpty(bp.Condition) && Capabilities.SupportsConditionalBreakpoints) {
					entry["condition"] = bp.Condition;
				}
				array.Add(entry);
			}
			JsonObject response = await client.SendRequestAsync("setFunctionBreakpoints", new JsonObject { ["breakpoints"] = array }).ConfigureAwait(false);
			var result = new List<DapBreakpointVerification>();
			if (response?["body"]?["breakpoints"] is JsonArray verified) {
				foreach (var node in verified) {
					if (node is JsonObject obj) result.Add(ReadBreakpoint(obj));
				}
			}
			return result;
		}

		readonly List<string> instructionBreakpoints = new();

		/// <summary>The addresses of the instructions with a breakpoint, as <see cref="DisassembleAsync"/> gives them. They are only valid in this run of the program.</summary>
		public IReadOnlyCollection<string> InstructionBreakpoints => instructionBreakpoints;

		public bool SupportsInstructionBreakpoints => Capabilities.Supports("supportsInstructionBreakpoints");

		/// <summary>Sets a breakpoint on the instruction at the address, or removes the one there. The program has to be stopped to set one.</summary>
		/// <returns>Why it could not be set or removed; null when it was.</returns>
		public async Task<string> ToggleInstructionBreakpointAsync(string address)
		{
			if (client == null || !SupportsInstructionBreakpoints)
				return ICSharpCode.Core.StringParser.Parse("${res:Debugger.NoInstructionBreakpoints}");
			bool added = !instructionBreakpoints.Remove(address);
			if (added)
				instructionBreakpoints.Add(address);
			int index = instructionBreakpoints.Count - 1;
			string problem = null;
			try {
				var body = await SendCustomRequestAsync("setInstructionBreakpoints", new JsonObject {
					["breakpoints"] = new JsonArray(instructionBreakpoints.Select(a => (JsonNode)new JsonObject { ["instructionReference"] = a }).ToArray())
				}).ConfigureAwait(true);
				if (added && ((body?["breakpoints"] as JsonArray)?.ElementAtOrDefault(index) is not JsonObject answer || !ReadBreakpoint(answer).Verified))
					problem = ((body?["breakpoints"] as JsonArray)?.ElementAtOrDefault(index) as JsonObject)?["message"]?.GetValue<string>() ?? ICSharpCode.Core.StringParser.Parse("${res:Debugger.BreakpointNotSet}");
			} catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) {
				problem = ex.Message;
			}
			if (problem != null) {
				if (added)
					instructionBreakpoints.Remove(address);
				else
					instructionBreakpoints.Add(address);
			}
			return problem;
		}

		static DapBreakpointVerification ReadBreakpoint(JsonObject obj)
		{
			return new DapBreakpointVerification {
				Id = obj["id"] != null ? obj["id"].GetValue<int>() : (int?)null,
				Line = obj["line"] != null ? obj["line"].GetValue<int>() : 0,
				Column = obj["column"] != null ? obj["column"].GetValue<int>() : 0,
				EndLine = obj["endLine"] != null ? obj["endLine"].GetValue<int>() : 0,
				EndColumn = obj["endColumn"] != null ? obj["endColumn"].GetValue<int>() : 0,
				Verified = obj["verified"] != null && obj["verified"].GetValue<bool>(),
				Message = obj["message"] != null ? obj["message"].GetValue<string>() : null
			};
		}

		public async Task<IReadOnlyList<DapThreadInfo>> GetThreadsAsync()
		{
			if (client == null) {
				return Array.Empty<DapThreadInfo>();
			}
			JsonObject response = await client.SendRequestAsync("threads").ConfigureAwait(false);
			var threads = new List<DapThreadInfo>();
			JsonArray items = response?["body"]?["threads"] as JsonArray;
			if (items != null) {
				foreach (var node in items) {
					var obj = node as JsonObject;
					if (obj == null) continue;
					threads.Add(new DapThreadInfo {
						Id = obj["id"] != null ? obj["id"].GetValue<int>() : 0,
						Name = obj["name"] != null ? obj["name"].GetValue<string>() : string.Empty
					});
				}
			}
			return threads;
		}

		public async Task<IReadOnlyList<DapStackFrameInfo>> GetStackFramesAsync(int threadId, int startFrame = 0, int levels = 200)
		{
			if (client == null || threadId == 0) {
				return Array.Empty<DapStackFrameInfo>();
			}
			await LearnElsewhereSourcesAsync().ConfigureAwait(false);
			JsonObject response = await client.SendRequestAsync("stackTrace", new JsonObject {
				["threadId"] = threadId,
				["startFrame"] = startFrame,
				["levels"] = levels
			}).ConfigureAwait(false);

			var frames = new List<DapStackFrameInfo>();
			JsonArray items = response?["body"]?["stackFrames"] as JsonArray;
			if (items != null) {
				foreach (var node in items) {
					var obj = node as JsonObject;
					if (obj == null) continue;
					frames.Add(ParseStackFrame(obj, threadId));
				}
			}
			return frames;
		}

		/// <summary>
		/// SharpDbg's custom <c>resolveStackFrame</c>: asks the adapter to produce symbols for an
		/// external frame (decompiling its module) and returns the frame again with
		/// <see cref="DapStackFrameInfo.DecompiledSource"/> when the code is only available decompiled.
		/// Throws <see cref="InvalidOperationException"/> when the adapter answers with an error.
		/// </summary>
		static readonly TimeSpan ResolveStackFrameTimeout = TimeSpan.FromMinutes(4);

		/// <summary>
		/// SharpDbg's custom <c>sourceLink</c>: the URL that the module's SourceLink document maps <paramref name="path"/> to,
		/// or null when there is none (no SourceLink, no match, an error answer, or no adapter).
		/// </summary>
		public async Task<string> GetSourceLinkUrlAsync(string path)
		{
			if (client == null || string.IsNullOrEmpty(path))
				return null;
			JsonObject response = await client.SendRequestAsync("sourceLink", new JsonObject { ["path"] = path }).ConfigureAwait(false);
			bool success = response?["success"] == null || response["success"].GetValue<bool>();
			return success && response?["body"]?["url"] is JsonValue url && url.TryGetValue<string>(out var text) && !string.IsNullOrEmpty(text) ? text : null;
		}

		/// <summary>
		/// The text of a source the adapter serves under a reference (DAP "source"), such as the source a PDB embeds; null when the
		/// adapter has none.
		/// </summary>
		public async Task<string> GetSourceAsync(int sourceReference, string path)
		{
			if (client == null || sourceReference <= 0)
				return null;
			var source = new JsonObject { ["sourceReference"] = sourceReference };
			if (!string.IsNullOrEmpty(path))
				source["path"] = path;
			JsonObject response = await client.SendRequestAsync("source", new JsonObject { ["source"] = source, ["sourceReference"] = sourceReference }).ConfigureAwait(false);
			bool success = response?["success"] == null || response["success"].GetValue<bool>();
			return success && response?["body"]?["content"] is JsonValue content && content.TryGetValue<string>(out var text) ? text : null;
		}

		public async Task<DapStackFrameInfo> ResolveStackFrameAsync(DapStackFrameInfo frame)
		{
			if (client == null)
				return frame;
			// The adapter may wait for this IDE's decompiler to produce the module's symbols (symbolsNeeded -> loadSymbols), which for a
			// large module such as System.Private.CoreLib takes tens of seconds: longer than the default request timeout, and shorter than
			// the adapter's own limit (3 minutes) plus the time to answer.
			JsonObject response = await client.SendRequestAsync("resolveStackFrame", new JsonObject { ["stackFrameId"] = frame.Id }, default, ResolveStackFrameTimeout).ConfigureAwait(false);
			// SendRequestAsync returns an error response instead of throwing (see EvaluateAsync).
			bool success = response?["success"] == null || response["success"].GetValue<bool>();
			if (!success) {
				string message = response?["message"] != null ? response["message"].GetValue<string>() : ICSharpCode.Core.StringParser.Parse("${res:Debugger.StackFrameNotResolved}");
				throw new InvalidOperationException(message);
			}
			JsonObject resolved = response?["body"]?["stackFrame"] as JsonObject;
			return resolved != null ? ParseStackFrame(resolved, frame.ThreadId) : frame;
		}

		DapStackFrameInfo ParseStackFrame(JsonObject obj, int threadId)
		{
			JsonObject source = obj["source"] as JsonObject;
			var frame = new DapStackFrameInfo {
				Id = obj["id"] != null ? obj["id"].GetValue<int>() : 0,
				ThreadId = threadId,
				Name = obj["name"] != null ? obj["name"].GetValue<string>() : string.Empty,
				FilePath = ToIdePath(source?["path"] != null ? source["path"].GetValue<string>() : null),
				SourceReference = source?["sourceReference"] is JsonValue reference && reference.TryGetValue<int>(out var referenceValue) ? referenceValue : 0,
				Line = obj["line"] != null ? obj["line"].GetValue<int>() : 0,
				Column = obj["column"] != null ? obj["column"].GetValue<int>() : 0,
				EndLine = obj["endLine"] != null ? obj["endLine"].GetValue<int>() : 0,
				EndColumn = obj["endColumn"] != null ? obj["endColumn"].GetValue<int>() : 0,
				IsExternalCode = IsSubtleFrame(obj["presentationHint"]),
				IsResolved = !(obj["isResolved"] is JsonValue r && r.TryGetValue<bool>(out var resolvedValue) && !resolvedValue),
				InstructionPointerReference = obj["instructionPointerReference"] is JsonValue ip && ip.TryGetValue<string>(out var ipText) ? ipText : null
			};
			if (obj["methodToken"] is JsonValue method && method.TryGetValue<int>(out int methodToken)) {
				frame.MethodToken = methodToken;
				frame.ILOffset = obj["ilOffset"] is JsonValue il && il.TryGetValue<int>(out int ilOffset) ? ilOffset : -1;
			} else {
				ParseInstructionPointer(frame);
			}
			// The adapter attaches the info with Newtonsoft's default (PascalCase) member names, nested
			// under a camelCase "decompiledSourceInfo"; read both spellings.
			if (GetIgnoreCase(obj, "decompiledSourceInfo") is JsonObject info) {
				frame.DecompiledSource = new DapDecompiledSourceInfo {
					TypeFullName = (GetIgnoreCase(info, "typeFullName") as JsonValue)?.GetValue<string>(),
					AssemblyPath = (GetIgnoreCase(GetIgnoreCase(info, "assembly") as JsonObject, "assemblyPath") as JsonValue)?.GetValue<string>()
				};
				// To the adapter all symbols from the IDE are decompiled ones.
				if (!string.IsNullOrEmpty(frame.FilePath) && frame.DecompiledSource.AssemblyPath is { } assembly && originalPdbs.TryGetValue(assembly, out string pdb)) {
					frame.OriginalPdb = pdb;
					frame.DecompiledFallback = frame.DecompiledSource;
					frame.DecompiledSource = null;
				}
			}
			return frame;
		}

		static JsonNode GetIgnoreCase(JsonObject obj, string name)
		{
			if (obj == null)
				return null;
			foreach (var pair in obj) {
				if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
					return pair.Value;
			}
			return null;
		}

		// SharpDbg formats the reference as "0x" + <methodDef token> + "+0x" + <ilOffset>, but the token is
		// an ICorDebugSharp mdMethodDef whose ToString() is "mdMethodDef { Rid = 702, ..., Value = 100663998, ... }",
		// so the reference reads "0xmdMethodDef { ... Value = 100663998, ... }+0x4" (offset is decimal). Accept that
		// and the plain "0x<decimal token>+0x<decimal offset>" shape, so a fixed adapter keeps working.
		static readonly System.Text.RegularExpressions.Regex instructionPointerPattern = new System.Text.RegularExpressions.Regex(
			@"^0x(?:mdMethodDef\s*\{.*?\bValue\s*=\s*(?<token>\d+).*?\}|(?<token>\d+))\+0x(?<offset>\d+)$",
			System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.Singleline);

		static void ParseInstructionPointer(DapStackFrameInfo frame)
		{
			string text = frame.InstructionPointerReference;
			if (string.IsNullOrEmpty(text))
				return;
			var match = instructionPointerPattern.Match(text);
			if (match.Success && int.TryParse(match.Groups["token"].Value, out int token) && int.TryParse(match.Groups["offset"].Value, out int offset)) {
				frame.MethodToken = token;
				frame.ILOffset = offset;
			}
		}

		public Task<IReadOnlyList<DapScopeInfo>> GetScopesAsync(int frameId) => GetScopesAsync(new JsonObject { ["frameId"] = frameId });

		/// <summary>A source breakpoint takes <c>filter</c>, <c>key</c>, <c>waitFor</c>, <c>snapshotLimit</c> and <c>snapshotExpressions</c>, and an
		/// exception filter option <c>modules</c>.</summary>
		public bool SupportsBreakpointRules => Capabilities.Supports("supportsBreakpointRules");

		/// <summary>A breakpoint can record a snapshot instead of stopping.</summary>
		public bool SupportsSnapshots => Capabilities.Supports("supportsSnapshots");

		void HandleSnapshotTakenEvent(JsonObject body)
		{
			SnapshotTaken?.Invoke(new DapSnapshot {
				HitCount = body?["hitCount"]?.GetValue<int>() ?? 0,
				ThreadId = body?["threadId"]?.GetValue<int>() ?? 0,
				Frames = (body?["stackFrames"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Select(frame => new DapSnapshotFrame {
					Name = frame["name"]?.GetValue<string>() ?? string.Empty,
					Path = ToIdePath(frame["path"]?.GetValue<string>()),
					Line = frame["line"]?.GetValue<int>() ?? 0
				}).ToList(),
				Variables = ReadVariables(body?["variables"]),
				Expressions = ReadVariables(body?["expressions"])
			});

			static IReadOnlyList<DapSnapshotVariable> ReadVariables(JsonNode variables)
				=> (variables as JsonArray ?? new JsonArray()).OfType<JsonObject>().Select(variable => new DapSnapshotVariable {
					Name = variable["name"]?.GetValue<string>() ?? string.Empty,
					Value = variable["value"]?.GetValue<string>() ?? string.Empty,
					Type = variable["type"]?.GetValue<string>(),
					Variables = ReadVariables(variable["variables"]),
					IsIncomplete = variable["incomplete"]?.GetValue<bool>() ?? false
				}).ToList();
		}

		/// <summary>The adapter gives a frame's registers to a client that asks.</summary>
		public bool SupportsRegisters => Capabilities.Supports("supportsRegisters");

		/// <summary>The registers of a frame, in SharpDbg's own scope for them.</summary>
		public async Task<IReadOnlyList<DapVariableInfo>> GetRegistersAsync(int frameId)
		{
			var scopes = await GetScopesAsync(new JsonObject { ["frameId"] = frameId, ["registers"] = true }).ConfigureAwait(false);
			return scopes.FirstOrDefault(s => s.IsRegisters) is { } registers ? await GetVariablesAsync(registers.VariablesReference).ConfigureAwait(false) : Array.Empty<DapVariableInfo>();
		}

		/// <summary>What can be read from the address on; it ends where the memory cannot be read.</summary>
		public async Task<(ulong Address, byte[] Data)> ReadMemoryAsync(string memoryReference, long offset, int count)
		{
			if (!Capabilities.Supports("supportsReadMemoryRequest"))
				throw new InvalidOperationException("The debug adapter does not support reading memory.");
			var body = await SendCustomRequestAsync("readMemory", new JsonObject { ["memoryReference"] = memoryReference, ["offset"] = offset, ["count"] = count }).ConfigureAwait(false);
			string address = body?["address"]?.GetValue<string>() ?? "0x0";
			return (address.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.ToUInt64(address.Substring(2), 16) : ulong.Parse(address, System.Globalization.CultureInfo.InvariantCulture),
				Convert.FromBase64String(body?["data"]?.GetValue<string>() ?? ""));
		}

		/// <summary>The instructions from <paramref name="instructionOffset"/> on before or after the one at a frame's address, without those outside its method.</summary>
		public async Task<IReadOnlyList<DapInstruction>> DisassembleAsync(string memoryReference, int instructionOffset, int count)
		{
			if (!Capabilities.Supports("supportsDisassembleRequest"))
				throw new InvalidOperationException("The debug adapter does not support disassembling.");
			var body = await SendCustomRequestAsync("disassemble", new JsonObject { ["memoryReference"] = memoryReference, ["instructionOffset"] = instructionOffset, ["instructionCount"] = count }).ConfigureAwait(false);
			return (body?["instructions"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
				.Where(i => i["presentationHint"]?.GetValue<string>() != "invalid" || !string.IsNullOrEmpty(i["instructionBytes"]?.GetValue<string>()))
				.Select(i => new DapInstruction {
					Address = i["address"]?.GetValue<string>(),
					Text = i["instruction"]?.GetValue<string>() is { Length: > 0 } text ? text : "?? " + i["instructionBytes"]?.GetValue<string>(),
					Symbol = i["symbol"]?.GetValue<string>(),
					FilePath = ToIdePath(i["location"]?["path"]?.GetValue<string>()),
					Line = i["line"]?.GetValue<int>() ?? 0,
					EndLine = i["endLine"]?.GetValue<int>() ?? 0,
				}).ToList();
		}

		public Task WriteMemoryAsync(string memoryReference, long offset, byte[] data)
			=> SendCustomRequestAsync("writeMemory", new JsonObject { ["memoryReference"] = memoryReference, ["offset"] = offset, ["data"] = Convert.ToBase64String(data) });

		async Task<IReadOnlyList<DapScopeInfo>> GetScopesAsync(JsonObject arguments)
		{
			if (client == null) {
				return Array.Empty<DapScopeInfo>();
			}
			JsonObject response = await client.SendRequestAsync("scopes", arguments).ConfigureAwait(false);
			var scopes = new List<DapScopeInfo>();
			JsonArray items = response?["body"]?["scopes"] as JsonArray;
			if (items != null) {
				foreach (var node in items) {
					var obj = node as JsonObject;
					if (obj == null) continue;
					scopes.Add(new DapScopeInfo {
						Name = obj["name"] != null ? obj["name"].GetValue<string>() : string.Empty,
						VariablesReference = obj["variablesReference"] != null ? obj["variablesReference"].GetValue<int>() : 0,
						Expensive = obj["expensive"] != null && obj["expensive"].GetValue<bool>(),
						IsReturnValue = obj["presentationHint"]?.GetValue<string>() == "returnValue",
						IsRegisters = obj["presentationHint"]?.GetValue<string>() == "registers"
					});
				}
			}
			return scopes;
		}

		/// <summary>Asks for integers in hexadecimal while "Hexadecimal Display" is on, if the adapter can format them.</summary>
		void AddValueFormat(JsonObject arguments)
		{
			if (DebuggerValueFormat.Hex && Capabilities?.Raw?["supportsValueFormattingOptions"]?.GetValue<bool>() == true)
				arguments["format"] = new JsonObject { ["hex"] = true };
		}

		public async Task<IReadOnlyList<DapVariableInfo>> GetVariablesAsync(int variablesReference)
		{
			if (client == null || variablesReference == 0) {
				return Array.Empty<DapVariableInfo>();
			}
			var variablesArguments = new JsonObject { ["variablesReference"] = variablesReference };
			AddValueFormat(variablesArguments);
			JsonObject response = await client.SendRequestAsync("variables", variablesArguments).ConfigureAwait(false);
			var variables = new List<DapVariableInfo>();
			JsonArray items = response?["body"]?["variables"] as JsonArray;
			if (items != null) {
				foreach (var node in items) {
					var obj = node as JsonObject;
					if (obj == null) continue;
					variables.Add(new DapVariableInfo {
						Name = obj["name"] != null ? obj["name"].GetValue<string>() : string.Empty,
						Value = obj["value"] != null ? obj["value"].GetValue<string>() : string.Empty,
						Type = obj["type"] != null ? obj["type"].GetValue<string>() : null,
						VariablesReference = obj["variablesReference"] != null ? obj["variablesReference"].GetValue<int>() : 0,
						EvaluateName = obj["evaluateName"] != null ? obj["evaluateName"].GetValue<string>() : null
					});
				}
			}
			return variables;
		}

		/// <summary>
		/// Sends "setVariable": gives the variable <paramref name="name"/> of the container <paramref name="variablesReference"/> (a scope
		/// or an expanded value) the value of the expression <paramref name="value"/>, and returns the new value as the adapter shows it.
		/// </summary>
		public async Task<DapEvaluateResult> SetVariableAsync(int variablesReference, string name, string value)
		{
			if (client == null) {
				throw new InvalidOperationException("Not connected to a debug adapter.");
			}
			JsonObject response = await client.SendRequestAsync("setVariable", new JsonObject {
				["variablesReference"] = variablesReference,
				["name"] = name,
				["value"] = value
			}).ConfigureAwait(false);
			bool success = response?["success"] == null || response["success"].GetValue<bool>();
			if (!success) {
				string message = response?["message"] != null ? response["message"].GetValue<string>() : ICSharpCode.Core.StringParser.Parse("${res:Debugger.SetValueFailed}");
				throw new DapEvaluationException(message);
			}
			JsonObject body = response?["body"] as JsonObject;
			return new DapEvaluateResult {
				Value = body?["value"] != null ? body["value"].GetValue<string>() : value,
				Type = body?["type"] != null ? body["type"].GetValue<string>() : null,
				VariablesReference = body?["variablesReference"] != null ? body["variablesReference"].GetValue<int>() : 0
			};
		}

		/// <summary>The adapter gives objects names such as <c>$1</c>, which expressions can use wherever the program stops.</summary>
		public bool SupportsObjectIds => Capabilities.Supports("supportsObjectIds");

		/// <summary>
		/// SharpDbg's custom "createObjectId" and "deleteObjectId": gives the object behind <paramref name="variablesReference"/> a name, or
		/// takes it away. Returns the name; null when there was none to take away.
		/// </summary>
		public async Task<string> SetObjectIdAsync(int variablesReference, bool create)
		{
			var body = await SendCustomRequestAsync(create ? "createObjectId" : "deleteObjectId", new JsonObject { ["variablesReference"] = variablesReference }).ConfigureAwait(false);
			return body?["name"]?.GetValue<string>();
		}

		/// <summary>The adapter can keep threads suspended while the others run.</summary>
		public bool SupportsFreezeThreads => Capabilities.Supports("supportsFreezeThreads");

		/// <summary>The threads the user has frozen.</summary>
		public IReadOnlyCollection<int> FrozenThreadIds { get; private set; } = Array.Empty<int>();

		/// <summary>SharpDbg's custom "setThreadsFrozen": freezes or thaws threads, while the program is stopped.</summary>
		public async Task SetThreadsFrozenAsync(IEnumerable<int> threadIds, bool frozen)
		{
			var body = await SendCustomRequestAsync("setThreadsFrozen", new JsonObject {
				["threadIds"] = new JsonArray(threadIds.Select(id => (JsonNode)id).ToArray()),
				["frozen"] = frozen
			}).ConfigureAwait(false);
			FrozenThreadIds = ParseFrozenThreads(body);
		}

		internal static IReadOnlyCollection<int> ParseFrozenThreads(JsonObject body)
			=> body?["frozenThreadIds"] is JsonArray ids ? ids.Select(id => id.GetValue<int>()).ToHashSet() : Array.Empty<int>();

		/// <summary>The adapter can list the program's tasks.</summary>
		public bool SupportsTasks => Capabilities.Supports("supportsTasks");

		/// <summary>SharpDbg's custom "tasks": the program's tasks that have not finished, while it is stopped.</summary>
		public async Task<IReadOnlyList<DapTaskInfo>> GetTasksAsync()
		{
			if (!SupportsTasks)
				return Array.Empty<DapTaskInfo>();
			var body = await SendCustomRequestAsync("tasks", new JsonObject()).ConfigureAwait(false);
			await LearnElsewhereSourcesAsync().ConfigureAwait(false);
			return ParseTasks(body, ElsewhereSources);
		}

		static string Here(string path, ElsewhereSourceMap elsewhere) => elsewhere?.ToHere(path) ?? path;

		internal static IReadOnlyList<DapTaskInfo> ParseTasks(JsonObject body, ElsewhereSourceMap elsewhere = null)
			=> body?["tasks"] is JsonArray tasks
				? tasks.OfType<JsonObject>().Select(task => new DapTaskInfo {
					Id = task["id"]?.GetValue<int>(),
					Status = task["status"]?.GetValue<string>() ?? string.Empty,
					Name = task["name"]?.GetValue<string>() ?? string.Empty,
					ThreadId = task["threadId"]?.GetValue<int>(),
					FilePath = Here(task["source"]?["path"]?.GetValue<string>(), elsewhere),
					Line = task["line"]?.GetValue<int>() ?? 0,
					Frames = task["frames"] is JsonArray frames
						? frames.OfType<JsonObject>().Select(frame => new DapStackFrameInfo {
							Name = frame["name"]?.GetValue<string>() ?? string.Empty,
							FilePath = Here(frame["source"]?["path"]?.GetValue<string>(), elsewhere),
							Line = frame["line"]?.GetValue<int>() ?? 0,
							Column = frame["column"]?.GetValue<int>() ?? 0,
						}).ToList()
						: Array.Empty<DapStackFrameInfo>(),
					Awaited = task["awaited"]?.GetValue<bool>() ?? false,
				}).ToList()
				: Array.Empty<DapTaskInfo>();

		/// <summary>Sends a request and returns the body of its answer; an error answer throws its message.</summary>
		async Task<JsonObject> SendCustomRequestAsync(string command, JsonObject arguments)
		{
			if (client == null) {
				throw new InvalidOperationException("Not connected to a debug adapter.");
			}
			JsonObject response = await client.SendRequestAsync(command, arguments).ConfigureAwait(false);
			if (ErrorMessage(response) is { } message) {
				throw new InvalidOperationException(message);
			}
			return response?["body"] as JsonObject;
		}

		public async Task<DapEvaluateResult> EvaluateAsync(string expression, int? frameId, string context)
		{
			if (client == null) {
				throw new InvalidOperationException("Not connected to a debug adapter.");
			}
			var arguments = new JsonObject {
				["expression"] = expression,
				["context"] = context ?? "watch"
			};
			if (frameId.HasValue) {
				arguments["frameId"] = frameId.Value;
			}
			AddValueFormat(arguments);
			JsonObject response = await client.SendRequestAsync("evaluate", arguments).ConfigureAwait(false);
			bool success = response?["success"] == null || response["success"].GetValue<bool>();
			if (!success) {
				string message = response?["message"] != null ? response["message"].GetValue<string>() : ICSharpCode.Core.StringParser.Parse("${res:Debugger.EvaluationFailed}");
				throw new DapEvaluationException(message);
			}
			JsonObject body = response?["body"] as JsonObject;
			return new DapEvaluateResult {
				Value = body?["result"] != null ? body["result"].GetValue<string>() : string.Empty,
				MemoryReference = body?["memoryReference"]?.GetValue<string>(),
				Type = body?["type"] != null ? body["type"].GetValue<string>() : null,
				VariablesReference = body?["variablesReference"] != null ? body["variablesReference"].GetValue<int>() : 0,
				Failed = body?["presentationHint"]?["attributes"] is JsonArray attributes
					&& attributes.Any(a => a is JsonValue v && v.TryGetValue<string>(out var text) && text == "failedEvaluation")
			};
		}

		/// <summary>Sends the "modules" request and returns the modules with their symbol status.</summary>
		public async Task<IReadOnlyList<DapModuleInfo>> GetModulesRequestAsync()
		{
			if (client == null) {
				return Array.Empty<DapModuleInfo>();
			}
			JsonObject response = await client.SendRequestAsync("modules", new JsonObject()).ConfigureAwait(false);
			var result = new List<DapModuleInfo>();
			JsonArray modules = response?["body"]?["modules"] as JsonArray;
			if (modules != null) {
				foreach (var node in modules) {
					if (node is JsonObject obj)
						result.Add(ParseModule(obj));
				}
			}
			return result;
		}

		public Task<IReadOnlyList<DapModuleInfo>> GetModulesAsync()
		{
			// issuing a "modules" request - SharpDbg never answers that request, so awaiting it hung
			// forever. No round-trip needed, so this completes synchronously.
			lock (modulesLock) {
				return Task.FromResult<IReadOnlyList<DapModuleInfo>>(modules.ToList());
			}
		}

		// The Microsoft DAP library serializes a stack frame's presentation hint as the bare string
		// "subtle" (StackFrame.PresentationHintValue), but a spec-shaped adapter may send
		// {"attributes":["subtle"]}; accept either.
		static bool IsSubtleFrame(JsonNode presentationHint)
		{
			if (presentationHint is JsonValue value) {
				return value.TryGetValue<string>(out var text)
					&& string.Equals(text, "subtle", StringComparison.OrdinalIgnoreCase);
			}
			if (presentationHint is JsonObject obj && obj["attributes"] is JsonArray attributes) {
				return attributes.Any(a => a != null && string.Equals(a.GetValue<string>(), "subtle", StringComparison.OrdinalIgnoreCase));
			}
			return false;
		}

		static DapModuleInfo ParseModule(JsonObject module)
		{
			if (module == null)
				return null;
			return new DapModuleInfo {
				Id = module["id"]?.ToString(),
				Name = module["name"] != null ? module["name"].GetValue<string>() : string.Empty,
				Path = module["path"] != null ? module["path"].GetValue<string>() : null,
				IsOptimized = module["isOptimized"] != null && module["isOptimized"].GetValue<bool>(),
				SymbolStatus = module["symbolStatus"] != null ? module["symbolStatus"].GetValue<string>() : null
			};
		}

		void HandleModuleEvent(JsonObject body)
		{
			var module = ParseModule(body?["module"] as JsonObject);
			if (module == null)
				return;
			string reason = body?["reason"] != null ? body["reason"].GetValue<string>() : "new";
			lock (modulesLock) {
				int existing = modules.FindIndex(m => m.Id == module.Id);
				if (reason == "removed") {
					if (existing >= 0)
						modules.RemoveAt(existing);
				} else if (existing >= 0) {
					modules[existing] = module; // "changed"
				} else {
					modules.Add(module); // "new"
				}
			}
		}

		/// <summary>Restart the debug session (relaunch or re-attach).</summary>
		public async Task RestartAsync()
		{
			if (client == null) return;
			instructionBreakpoints.Clear();
			await client.SendRequestAsync("restart", new JsonObject()).ConfigureAwait(false);
		}

		/// <summary>Candidate positions ("Set Next Statement" targets) on a source line.</summary>
		public async Task<IReadOnlyList<DapGotoTarget>> GetGotoTargetsAsync(string fileName, int line, int? column = null)
		{
			if (client == null) return Array.Empty<DapGotoTarget>();
			var args = new JsonObject { ["source"] = new JsonObject { ["path"] = ToAdapterPath(fileName) }, ["line"] = line };
			if (column is int c) args["column"] = c;
			JsonObject response = await client.SendRequestAsync("gotoTargets", args).ConfigureAwait(false);
			var body = response?["body"] as JsonObject;
			var targets = body?["targets"] as JsonArray;
			var result = new List<DapGotoTarget>();
			if (targets != null) {
				foreach (var t in targets.OfType<JsonObject>()) {
					result.Add(new DapGotoTarget {
						Id = t["id"] != null ? t["id"].GetValue<int>() : 0,
						Label = t["label"] != null ? t["label"].GetValue<string>() : null,
						Line = t["line"] != null ? t["line"].GetValue<int>() : 0,
						Column = t["column"] != null ? t["column"].GetValue<int>() : 0
					});
				}
			}
			return result;
		}

		/// <summary>Move the instruction pointer to a goto target ("Set Next Statement").</summary>
		public async Task GotoAsync(int threadId, int targetId)
		{
			if (client == null) return;
			await client.SendRequestAsync("goto", new JsonObject { ["threadId"] = threadId, ["targetId"] = targetId }).ConfigureAwait(false);
		}

		/// <summary>Source files known to the debuggee (from loaded symbols).</summary>
		public async Task<IReadOnlyList<string>> GetLoadedSourcesAsync()
			=> (await GetProgramSourcesAsync().ConfigureAwait(false)).Select(ToIdePath).ToList();

		/// <summary>The same files under the paths the program's symbols have for them.</summary>
		internal async Task<IReadOnlyList<string>> GetProgramSourcesAsync()
		{
			if (client == null) return Array.Empty<string>();
			JsonObject response = await client.SendRequestAsync("loadedSources", new JsonObject()).ConfigureAwait(false);
			var body = response?["body"] as JsonObject;
			var sources = body?["sources"] as JsonArray;
			var result = new List<string>();
			if (sources != null) {
				foreach (var s in sources.OfType<JsonObject>()) {
					var path = s["path"] != null ? s["path"].GetValue<string>() : null;
					if (!string.IsNullOrEmpty(path)) result.Add(path);
				}
			}
			return result;
		}

		/// <summary>Valid breakpoint positions in a source range.</summary>
		public async Task<IReadOnlyList<DapBreakpointLocation>> GetBreakpointLocationsAsync(string fileName, int line, int? endLine = null)
		{
			if (client == null) return Array.Empty<DapBreakpointLocation>();
			var args = new JsonObject { ["source"] = new JsonObject { ["path"] = ToAdapterPath(fileName) }, ["line"] = line };
			if (endLine is int el) args["endLine"] = el;
			JsonObject response = await client.SendRequestAsync("breakpointLocations", args).ConfigureAwait(false);
			var body = response?["body"] as JsonObject;
			var locations = body?["breakpoints"] as JsonArray;
			var result = new List<DapBreakpointLocation>();
			if (locations != null) {
				foreach (var l in locations.OfType<JsonObject>()) {
					result.Add(new DapBreakpointLocation {
						Line = l["line"] != null ? l["line"].GetValue<int>() : 0,
						Column = l["column"] != null ? l["column"].GetValue<int>() : 0,
						EndLine = l["endLine"] != null ? l["endLine"].GetValue<int>() : 0,
						EndColumn = l["endColumn"] != null ? l["endColumn"].GetValue<int>() : 0
					});
				}
			}
			return result;
		}

		static string Text(JsonNode node) => node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;

		/// <summary>The chain of DAP <c>innerException</c> details below <paramref name="details"/>, outermost first, as "type: message".</summary>
		internal static IReadOnlyList<string> InnerExceptions(JsonObject details)
		{
			var result = new List<string>();
			for (var inner = (details?["innerException"] as JsonArray)?.FirstOrDefault() as JsonObject; inner != null && result.Count < 16;
			     inner = (inner["innerException"] as JsonArray)?.FirstOrDefault() as JsonObject) {
				string type = Text(inner["fullTypeName"]) ?? Text(inner["typeName"]) ?? "Exception";
				string message = Text(inner["message"]);
				result.Add(message == null ? type : type + ": " + message);
			}
			return result;
		}

		public async Task<DapExceptionInfo> GetExceptionInfoAsync(int threadId)
		{
			if (client == null) {
				return null;
			}
			try {
				JsonObject response = await client.SendRequestAsync("exceptionInfo", new JsonObject { ["threadId"] = threadId }).ConfigureAwait(false);
				JsonObject body = response?["body"] as JsonObject;
				if (body == null) {
					return null;
				}
				JsonObject details = body["details"] as JsonObject;
				return new DapExceptionInfo {
					ExceptionId = body["exceptionId"] != null ? body["exceptionId"].GetValue<string>() : null,
					Description = body["description"] != null ? body["description"].GetValue<string>() : null,
					StackTrace = details?["stackTrace"] != null ? details["stackTrace"].GetValue<string>() : null,
					IsUnhandled = body["breakMode"] != null && body["breakMode"].GetValue<string>() == "unhandled",
					FullTypeName = Text(details?["fullTypeName"]),
					Message = Text(details?["message"]),
					InnerExceptions = InnerExceptions(details)
				};
			} catch {
				return null;
			}
		}

		void HandleSymbolsNeededEvent(JsonObject body)
		{
			string mvidText = body?["mvid"] != null ? body["mvid"].GetValue<string>() : null;
			if (!Guid.TryParse(mvidText, out Guid mvid)) {
				return;
			}
			var args = new DapSymbolsNeededEventArgs {
				ModuleName = body["moduleName"] != null ? body["moduleName"].GetValue<string>() : null,
				ModulePath = body["modulePath"] != null ? body["modulePath"].GetValue<string>() : null,
				Mvid = mvid
			};
			// Another build can be loaded from the same path.
			if (args.ModulePath != null)
				originalPdbs.TryRemove(args.ModulePath, out _);
			var handler = SymbolsNeeded;
			if (handler == null) {
				// Nobody to answer: do not leave the adapter waiting for its timeout
				_ = LoadSymbolsAsync(mvid, null);
				return;
			}
			handler(this, args);
		}

		/// <summary>The PDBs of <see cref="LoadOriginalSymbolsAsync"/> by the path of their module.</summary>
		readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> originalPdbs = new(StringComparer.Ordinal);

		/// <summary>Answers a <c>symbolsNeeded</c> event with the PDB the module was built with, which names its original source.</summary>
		public async Task LoadOriginalSymbolsAsync(DapSymbolsNeededEventArgs module, string pdbPath)
		{
			// First, since the answer lets the adapter go on.
			originalPdbs[module.ModulePath] = pdbPath;
			try {
				await LoadSymbolsAsync(module.Mvid, pdbPath).ConfigureAwait(false);
			} catch {
				// The module gets decompiled symbols instead.
				originalPdbs.TryRemove(module.ModulePath, out _);
				throw;
			}
		}

		/// <summary>
		/// Answers a <c>symbolsNeeded</c> event (or provides symbols up front) for the module with this MVID. A null or empty
		/// <paramref name="pdbPath"/> tells the adapter the client has none; it must always be answered, or the adapter waits.
		/// </summary>
		public async Task LoadSymbolsAsync(Guid mvid, string pdbPath)
		{
			if (client == null)
				return;
			var arguments = new JsonObject { ["mvid"] = mvid.ToString() };
			if (!string.IsNullOrEmpty(pdbPath))
				arguments["pdbPath"] = pdbPath;
			// An answer to a request the adapter is still holding (resolveStackFrame...): it must not queue behind it
			await client.SendAnswerAsync("loadSymbols", arguments).ConfigureAwait(false);
		}

		void OnDapEvent(string eventName, JsonObject body)
		{
			switch (eventName) {
				case "output":
					string output = body?["output"] != null ? body["output"].GetValue<string>() : string.Empty;
					if (!string.IsNullOrEmpty(output)) {
						OutputReceived?.Invoke(output);
					}
					break;
				case "stopped": {
					int threadId = body?["threadId"] != null ? body["threadId"].GetValue<int>() : ActiveThreadId;
					ActiveThreadId = threadId;
					IsPaused = true;
					string reason = body?["reason"] != null ? body["reason"].GetValue<string>() : null;
					var elapsed = ElapsedSince(Interlocked.Exchange(ref resumedAt, 0));
					var hit = (body?["hitBreakpointIds"] as JsonArray)?.Select(id => id?.GetValue<int>() ?? 0).ToList();
					Stopped?.Invoke(new DapStoppedEventArgs { ThreadId = threadId, Reason = reason, Elapsed = elapsed, HitBreakpointIds = hit ?? (IReadOnlyList<int>)Array.Empty<int>() });
					break;
				}
				case "continued":
					IsPaused = false;
					Continued?.Invoke();
					break;
				case "module":
					HandleModuleEvent(body);
					Interlocked.Increment(ref modulesGeneration);
					ModulesChanged?.Invoke();
					break;
				case "breakpoint":
					if (body?["breakpoint"] is JsonObject changed && body["reason"]?.GetValue<string>() != "removed") {
						BreakpointChanged?.Invoke(ReadBreakpoint(changed));
					}
					break;
				case "snapshotTaken":
					HandleSnapshotTakenEvent(body);
					break;
				case "symbolsNeeded":
					HandleSymbolsNeededEvent(body);
					break;
				case "process":
					// The adapter reports the program it launched; the attach modes already know theirs.
					if (body?["systemProcessId"] != null && !RunsElsewhere) {
						DebuggeeProcessId = body["systemProcessId"].GetValue<int>();
					}
					break;
				case "terminated":
				case "exited":
					ProgramEnded(body?["exitCode"]?.GetValue<int>());
					break;
			}
		}

		void AdapterProcessExited(IProgramProcess adapter)
		{
			if (!ReferenceEquals(adapterProcess, adapter))
				return; // cleaned up already
			// The exit may be seen before the end of the adapter's output; the cleanup would then fail the request that waits
			// for it with "the session ended" instead of what the adapter, or the command that runs it, said.
			var connection = client;
			if (connection?.HasPendingRequests == true && cancellationTokenSource?.IsCancellationRequested == false)
				connection.FailPendingRequests(DescribeAdapterExit(adapter));
			CleanupSession();
			Exited?.Invoke();
		}

		void CleanupSession()
		{
			lock (cleanupLock) {
				Interlocked.Exchange(ref remoteConnected, 0);
				IsPaused = false;
				ActiveThreadId = 0;
				ActiveFrameId = 0;
				lock (modulesLock) {
					modules.Clear();
				}
				client?.Dispose();
				client = null;
				remoteAdapter?.Dispose();
				remoteAdapter = null;
				cancellationTokenSource?.Dispose();
				cancellationTokenSource = null;
				adapterStderrReading?.Cancel();
				adapterStderrReading?.Dispose();
				adapterStderrReading = null;
				adapterProcess?.Dispose();
				adapterProcess = null;
				debuggeeProcess?.Dispose();
				debuggeeProcess = null;
				// A session that never surfaced its adapter log leaves nothing behind; one that did keeps
				// the file, because that log is the only post-mortem left of a session that went quiet.
				if (!adapterLogReported && string.IsNullOrEmpty(TestLogDirectory) && !string.IsNullOrEmpty(adapterLogPath)) {
					try {
						File.Delete(adapterLogPath);
					} catch (IOException) {
					} catch (UnauthorizedAccessException) {
					}
				}
			}
		}

		/// <param name="debuggeeHost">The dotnet host matching the debuggee's architecture. SharpDbg loads
		/// the dbgshim build matching its own process, and dbgshim cannot debug a process of another
		/// architecture, so the adapter's bitness follows the debuggee, never the IDE's.</param>
		/// <param name="logPath">Where to ask SharpDbg to write its own diagnostics. It logs nothing
		/// unless told to, so this is the only record of what the adapter was doing while a session
		/// was making no progress.</param>
		IProgramProcess LaunchAdapter(string adapterDll, string debuggeeHost, string logPath,
			IEnumerable<KeyValuePair<string, string>> adapterEnvironment)
		{
			var environment = InheritedEnvironment();
			UseDotNetHost(environment, debuggeeHost);
			// mscordbi finds the debuggee's transport pipes under TMPDIR, which an iOS simulator app has in its container
			foreach (var variable in adapterEnvironment ?? Enumerable.Empty<KeyValuePair<string, string>>())
				environment[variable.Key] = variable.Value;
			return StartAdapter(debuggeeHost, new[] { adapterDll, "--interpreter=vscode", "--engineLogging=" + logPath }, environment);
		}

		/// <param name="environment">The complete environment; null: that of the IDE.</param>
		IProgramProcess StartAdapter(string executable, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment)
			=> (AdapterStarter ?? ChildProcessStarter.Current).Start(new ProgramProcessStart {
				Executable = executable,
				Arguments = arguments,
				Environment = environment,
				RedirectInput = true,
				Output = ProgramOutput.Separate
			});

		static string CreateAdapterLogPath()
		{
			try {
				// Test runs name a log directory that CI uploads; keep the adapter logs there.
				string directory = string.IsNullOrEmpty(TestLogDirectory)
					? Path.Combine(ICSharpCode.SharpDevelop.Util.UserTempFolder.Location, "OpenDevelop-DebugAdapter")
					: TestLogDirectory;
				Directory.CreateDirectory(directory);
				// CleanupSession only runs when the session is disposed, and a hard kill of the IDE
				// (which is how a test run ends) skips it. Sweep the stale ones so a crash cannot
				// accumulate them; a live session's file is seconds old, so nothing in flight matches.
				foreach (string stale in Directory.GetFiles(directory, "sharpdbg-*.log")) {
					try {
						if (DateTime.Now - File.GetLastWriteTime(stale) > TimeSpan.FromDays(1))
							File.Delete(stale);
					} catch (IOException) {
					} catch (UnauthorizedAccessException) {
					}
				}
				return Path.Combine(directory, $"sharpdbg-{DateTime.Now:yyyyMMdd-HHmmssfff}-pid{Environment.ProcessId}-{Interlocked.Increment(ref adapterLogNumber)}.log");
			} catch (IOException) {
				return null;
			} catch (UnauthorizedAccessException) {
				return null;
			}
		}

		/// <summary>The tail of the adapter's own log, or null if it wrote none. Marks the log as
		/// reported so it survives for post-mortem instead of being deleted with the session.</summary>
		string ReadAdapterLogTail()
		{
			if (string.IsNullOrEmpty(adapterLogPath) || !File.Exists(adapterLogPath))
				return null;
			string[] lines;
			try {
				lines = File.ReadAllLines(adapterLogPath);
			} catch (IOException) {
				return null;
			} catch (UnauthorizedAccessException) {
				return null;
			}
			if (lines.Length == 0)
				return null;
			adapterLogReported = true;
			return string.Join(Environment.NewLine, lines, Math.Max(0, lines.Length - AdapterLogTailLines), Math.Min(lines.Length, AdapterLogTailLines));
		}

		Exception DescribeAdapterExit(IProgramProcess adapter)
		{
			string message = "The debug adapter (SharpDbg) closed the connection";
			try {
				// stdout ends slightly before the process is reaped; give it a moment for the exit code.
				// Bounded only: a debuggee that inherited the adapter's stderr pipe keeps it open, so an
				// unbounded WaitForExit() (which waits for that stream's EOF) could never return.
				if (adapter.WaitForExit(2000))
					message += " and exited with code " + adapter.Exit.Result;
			} catch (InvalidOperationException) {
			} catch (System.ComponentModel.Win32Exception) {
			}
			// Its last lines may still be on their way; bounded for the same reason.
			adapterStderrEnded.Task.Wait(500);
			string[] stderr;
			lock (adapterStderrTail) {
				stderr = adapterStderrTail.ToArray();
			}
			message += stderr.Length > 0
				? "." + Environment.NewLine + string.Join(Environment.NewLine, stderr)
				: ". It wrote nothing to stderr.";
			// The adapter's own log is the only place its internal steps are recorded, and a dead
			// adapter's last words there are what the stderr tail above usually just truncates.
			string logTail = ReadAdapterLogTail();
			if (logTail != null)
				message += Environment.NewLine + "Adapter log (last " + AdapterLogTailLines + " lines):" + Environment.NewLine + logTail;
			return new IOException(message);
		}

		static string ResolveDotNetHost()
		{
			// DOTNET_HOST_PATH remains a supported explicit override (e.g. for scripted/CI runs
			// that set it directly), but the primary source is now the same DotNetSdkService that
			// MinimalMSBuildEngine and MtpServerProcess use - so build, debug, and test always agree
			// on which SDK's dotnet host to run under, instead of the debugger silently reading a
			// leftover process-inherited env var while the others use a different resolution.
			string host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
			if (!string.IsNullOrEmpty(host))
				return host;
			// This can run on a background thread (called from WindowsDebugger's fire-and-forget
			// StartAsync), but PropertyService (which DotNetSdkService reads through) is
			// UI-thread-affinitized - marshal over instead of throwing
			// "different thread owns it".
			// No supported (.NET 10+) SDK means ResolveEffectiveSdk() is null. Fall back to the bare
			// "dotnet" on PATH (not rooted, so UseDotNetHost leaves the environment alone) instead of
			// naming an older SDK's host; the adapter's own launch error then reports the cause.
			return SD.MainThread.InvokeIfRequired(() =>
				ICSharpCode.SharpDevelop.Project.Sdk.DotNetSdkService.ResolveEffectiveSdk()?.DotnetExecutablePath)
				?? "dotnet";
		}

		/// <summary>
		/// Points a child process at <paramref name="host"/>'s install. Processes inherit this
		/// environment, and a DOTNET_ROOT left pointing at the IDE's install would make a debuggee's
		/// runtime resolve from the IDE's architecture instead of its own.
		/// </summary>
		static void UseDotNetHost(IDictionary<string, string> environment, string host)
		{
			if (!Path.IsPathRooted(host))
				return;
			foreach (string name in new[] { "DOTNET_ROOT", "DOTNET_ROOT(x86)", "DOTNET_ROOT_X86", "DOTNET_ROOT_X64", "DOTNET_ROOT_ARM64" })
				environment.Remove(name);
			environment["DOTNET_ROOT"] = Path.GetDirectoryName(host);
			environment["DOTNET_HOST_PATH"] = host;
		}

		/// <summary>
		/// The dotnet host whose architecture matches <paramref name="target"/>: a native program's
		/// machine, or a managed assembly's platform target. Only an AnyCPU assembly (or a target that
		/// cannot be read) runs under the configured SDK's host.
		/// </summary>
		static string ResolveDebuggeeHost(string target)
		{
			string defaultHost = ResolveDotNetHost();
			// Linux keeps the configured host: no multi-architecture install layout is probed there.
			if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())
				return defaultHost;
			// An AnyCPU app.dll runs as whatever its app.exe launcher is - the SDK that built it picks
			// that, not the IDE (an x64 OpenDevelop on ARM64 still sees ARM64 apphosts from CLI builds)
			Machine? required = ReadTargetMachine(target) ?? ReadApphostMachine(target);
			if (required == null || required == ReadMachine(defaultHost))
				return defaultHost;
			string archName;
			switch (required.Value) {
				case Machine.I386: archName = "x86"; break;
				case Machine.Amd64: archName = "x64"; break;
				case Machine.Arm64: archName = "arm64"; break;
				default: return defaultHost;
			}
			// A program the OS cannot run at all deserves that answer, not "install a runtime".
			// OSArchitecture is the real OS even from a WOW64 or x64-emulated IDE process.
			var os = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture;
			if (!CanRunOn(required.Value, os)) {
				throw new InvalidOperationException(
					Path.GetFileName(target) + " is an " + archName + " program and cannot run on this " +
					os + " machine. Build it for AnyCPU or this machine's architecture to debug it here.");
			}
			foreach (string root in CandidateDotNetRoots(archName)) {
				string candidate = Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
				if (ReadMachine(candidate) == required && HasRuntime(root))
					return candidate;
			}
			throw new InvalidOperationException(
				Path.GetFileName(target) + " is a " + archName + " program, but no " + archName +
				" .NET runtime is installed. Install the " + archName + " .NET runtime to debug it.");
		}

		/// <summary>The program file of a running process, or null where it cannot be read (it has ended, or belongs to another user).</summary>
		static string GetProgramFile(int processId)
		{
			try {
				using (var process = Process.GetProcessById(processId))
					return process.MainModule?.FileName;
			} catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) {
				return null;
			}
		}

		/// <summary>
		/// Whether <paramref name="root"/> holds a .NET runtime, not just the dotnet muxer. Measured on
		/// macOS: /usr/local/share/dotnet/x64 can contain an x86_64 dotnet with empty host/fxr and
		/// shared folders, and an adapter started under it dies before it can say why.
		/// </summary>
		static bool HasRuntime(string root)
		{
			try {
				string runtimes = Path.Combine(root, "shared", "Microsoft.NETCore.App");
				return Directory.Exists(runtimes) && Directory.EnumerateDirectories(runtimes).Any();
			} catch (IOException) {
				return false;
			} catch (UnauthorizedAccessException) {
				return false;
			}
		}

		/// <summary>x86 runs on any Windows (WOW64) and never on macOS, x64 on x64 and ARM64 (Windows
		/// emulation, Rosetta 2), ARM64 only on ARM64.</summary>
		static bool CanRunOn(Machine program, System.Runtime.InteropServices.Architecture os)
		{
			switch (program) {
				case Machine.I386: return OperatingSystem.IsWindows();
				case Machine.Amd64: return os == System.Runtime.InteropServices.Architecture.X64 || os == System.Runtime.InteropServices.Architecture.Arm64;
				case Machine.Arm64: return os == System.Runtime.InteropServices.Architecture.Arm64;
				default: return false;
			}
		}

		static IEnumerable<string> CandidateDotNetRoots(string archName)
		{
			if (OperatingSystem.IsMacOS()) {
				// The installer puts the native runtime in /usr/local/share/dotnet and an x64 one on
				// Apple Silicon in its x64 subfolder; DOTNET_ROOT_<ARCH> is the documented override.
				string overridden = Environment.GetEnvironmentVariable("DOTNET_ROOT_" + archName.ToUpperInvariant());
				if (!string.IsNullOrEmpty(overridden))
					yield return overridden;
				yield return Path.Combine("/usr/local/share/dotnet", archName);
				yield return "/usr/local/share/dotnet";
				yield break;
			}
			// The installer records each architecture's location in the 32-bit registry view
			string registered = null;
			try {
				using (var baseKey = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry32))
				using (var key = baseKey.OpenSubKey(@"SOFTWARE\dotnet\Setup\InstalledVersions\" + archName))
					registered = key?.GetValue("InstallLocation") as string;
			} catch (System.Security.SecurityException) {
			} catch (UnauthorizedAccessException) {
			}
			if (!string.IsNullOrEmpty(registered))
				yield return registered;
			string programFiles = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
			string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
			if (archName == "x86") {
				yield return Path.Combine(programFilesX86, "dotnet");
			} else {
				yield return Path.Combine(programFiles, "dotnet", archName); // emulated x64 on ARM64
				yield return Path.Combine(programFiles, "dotnet");
			}
		}

		/// <summary>The architecture <paramref name="path"/> must run as, or null for AnyCPU / unreadable.</summary>
		static Machine? ReadTargetMachine(string path)
		{
			try {
				if (!File.Exists(path))
					return null;
				// A native host on macOS (the counterpart of EXCEL.EXE) is a Mach-O image
				if (ReadMachOMachine(path, out var machO))
					return machO;
				using (var stream = File.OpenRead(path))
				using (var peReader = new PEReader(stream)) {
					var headers = peReader.PEHeaders;
					if (headers.CorHeader == null)
						return headers.CoffHeader.Machine;
					var flags = headers.CorHeader.Flags;
					if (headers.CoffHeader.Machine != Machine.I386)
						return headers.CoffHeader.Machine; // PlatformTarget x64 / ARM64
					// x86 sets 32BITREQUIRED; AnyCPU "Prefer 32-bit" adds 32BITPREFERRED and still
					// runs 64-bit on a 64-bit OS, so only the former pins the bitness.
					bool requires32Bit = (flags & CorFlags.Requires32Bit) != 0 && (flags & CorFlags.Prefers32Bit) == 0;
					return requires32Bit ? Machine.I386 : (Machine?)null;
				}
			} catch (BadImageFormatException) {
				return null;
			} catch (IOException) {
				return null;
			} catch (UnauthorizedAccessException) {
				return null;
			}
		}

		/// <summary>The machine of the native launcher next to a managed app.dll, or null if there is none.</summary>
		static Machine? ReadApphostMachine(string target)
		{
			if (!string.Equals(Path.GetExtension(target), ".dll", StringComparison.OrdinalIgnoreCase))
				return null;
			// The apphost has no extension outside Windows
			string apphost = OperatingSystem.IsWindows() ? Path.ChangeExtension(target, ".exe") : Path.ChangeExtension(target, null);
			// A managed .exe (net48-style) is not an apphost and says nothing about the bitness
			return File.Exists(apphost) && !ICSharpCode.SharpDevelop.Services.WindowsDebugger.IsManagedAssembly(apphost) ? ReadMachine(apphost) : null;
		}

		/// <summary>The machine of an executable: a PE image's COFF machine, or a thin Mach-O image's CPU
		/// type (a native host or apphost on macOS). Null for a universal binary, which runs natively.</summary>
		static Machine? ReadMachine(string path)
		{
			try {
				if (!File.Exists(path))
					return null;
				if (ReadMachOMachine(path, out var machO))
					return machO;
				using (var stream = File.OpenRead(path))
				using (var peReader = new PEReader(stream))
					return peReader.PEHeaders.CoffHeader.Machine;
			} catch (BadImageFormatException) {
				return null;
			} catch (IOException) {
				return null;
			} catch (UnauthorizedAccessException) {
				return null;
			}
		}

		/// <summary>True when <paramref name="path"/> is a Mach-O image; <paramref name="machine"/> is then its
		/// CPU (null for a fat/universal binary or a CPU this does not map).</summary>
		static bool ReadMachOMachine(string path, out Machine? machine)
		{
			const uint MachO64 = 0xFEEDFACF, MachO32 = 0xFEEDFACE, FatMagic = 0xCAFEBABE, FatMagic64 = 0xCAFEBABF;
			const uint CpuX86 = 7, CpuX64 = 0x01000007, CpuArm64 = 0x0100000C;
			machine = null;
			using (var reader = new BinaryReader(File.OpenRead(path))) {
				if (reader.BaseStream.Length < 8)
					return false;
				uint magic = reader.ReadUInt32();
				// Fat headers are big-endian, so read as little-endian their magic comes out byte-swapped
				if (magic == FatMagic || magic == FatMagic64 || magic == 0xBEBAFECA || magic == 0xBFBAFECA)
					return true;
				if (magic != MachO64 && magic != MachO32)
					return false;
				switch (reader.ReadUInt32()) {
					case CpuX64: machine = Machine.Amd64; break;
					case CpuArm64: machine = Machine.Arm64; break;
					case CpuX86: machine = Machine.I386; break;
				}
				return true;
			}
		}

		string ResolveAdapterDll()
		{
			string addInDirectory = Path.GetDirectoryName(typeof(DapSession).Assembly.Location);
			if (!string.IsNullOrEmpty(addInDirectory)) {
				string addInBundled = Path.Combine(addInDirectory, "SharpDbg.Cli.dll");
				if (File.Exists(addInBundled)) {
					return addInBundled;
				}
			}

			string bundled = Path.Combine(AppContext.BaseDirectory, "Debugger", "SharpDbg.Cli.dll");
			if (File.Exists(bundled)) {
				return bundled;
			}

			string repoRoot = FindRepoRoot(AppContext.BaseDirectory);
			if (repoRoot != null) {
				string artifactsDir = Path.Combine(new[] { repoRoot }.Concat(sharpDbgArtifactsSegments).ToArray());
				foreach (string configuration in new[] { "debug", "release" }) {
					string devPath = Path.Combine(artifactsDir, "artifacts", "bin", "SharpDbg.Cli", configuration, "SharpDbg.Cli.dll");
					if (File.Exists(devPath)) {
						return devPath;
					}
				}
			}

			return null;
		}

		static DapCapabilities ParseCapabilities(JsonObject initializeResponse)
		{
			JsonObject body = initializeResponse?["body"] as JsonObject;
			var capabilities = new DapCapabilities { Raw = body };
			if (body != null) {
				capabilities.SupportsConditionalBreakpoints = body["supportsConditionalBreakpoints"] != null && body["supportsConditionalBreakpoints"].GetValue<bool>();
				capabilities.SupportsHitConditionalBreakpoints = body["supportsHitConditionalBreakpoints"] != null && body["supportsHitConditionalBreakpoints"].GetValue<bool>();
				capabilities.SupportsFunctionBreakpoints = body["supportsFunctionBreakpoints"] != null && body["supportsFunctionBreakpoints"].GetValue<bool>();
				capabilities.SupportsLogPoints = body["supportsLogPoints"] != null && body["supportsLogPoints"].GetValue<bool>();
				capabilities.SupportsSetVariable = body["supportsSetVariable"] != null && body["supportsSetVariable"].GetValue<bool>();
			}
			return capabilities;
		}

		static string FindRepoRoot(string startDirectory)
		{
			string directory = startDirectory;
			while (!string.IsNullOrEmpty(directory)) {
				if (File.Exists(Path.Combine(directory, ".gitmodules"))) {
					return directory;
				}
				directory = Path.GetDirectoryName(directory);
			}
			return null;
		}

		public void Dispose()
		{
			Stop();
		}
	}

	public sealed class DapEvaluationException : Exception
	{
		public DapEvaluationException(string message) : base(message)
		{
		}
	}
}
