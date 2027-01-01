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
using System.Threading;
using System.Threading.Tasks;
using Debugger.AddIn;
using Debugger.AddIn.Breakpoints;
using Debugger.AddIn.HotReload;
using Debugger.AddIn.Service;
using Debugger.AddIn.Service.Dap;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.HotReload;
using ICSharpCode.SharpDevelop.LanguageServices.Protocol;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility;

namespace ICSharpCode.SharpDevelop.Services
{
	/// <summary>
	/// Debugger service backed by the Debug Adapter Protocol (SharpDbg.Cli), replacing the former
	/// ICorDebug-based engine in Debugger.Core. The class name/namespace and most of the static
	/// surface (Instance, CurrentXxx, RefreshingPads) are kept so the existing Pads/TreeModel/
	/// Visualizers code only has to change how it reads data, not who it talks to.
	/// </summary>
	public class WindowsDebugger : BaseDebuggerService
	{
		public static WindowsDebugger Instance { get; private set; }

		// Every program being debugged, each with an adapter process of its own, and the one the pads show.
		static readonly DebugFocus<DebugTarget> focus = new();

		/// <summary>The program the pads and the Continue and Step commands belong to.</summary>
		public static DebugTarget CurrentTarget => focus.Current;

		public static IReadOnlyList<DebugTarget> Targets => focus.Items;

		/// <summary>Programs were added or ended, run on or stopped, or another became the current one. On the main thread.</summary>
		public static event Action TargetsChanged;

		public static DapSession CurrentSession => focus.Current?.Session;

		public static DapThreadInfo CurrentThread {
			get { return focus.Current?.Thread; }
			set { if (focus.Current is { } target) target.Thread = value; }
		}

		public static DapStackFrameInfo CurrentStackFrame {
			get { return focus.Current?.Frame; }
			set { if (focus.Current is { } target) target.Frame = value; }
		}

		static int currentStopSequence;
		Debugger.AddIn.IDeviceDebugSession deviceSessionInUse;

		/// <summary>Ends once the app of the last device session is stopped.</summary>
		volatile Task deviceReleased = Task.CompletedTask;

		public static Action RefreshingPads;

		// Instance-level inspection surface used by DevFlow test actions (tests/OpenDevelop.IntegrationTests,
		// src/Main/SharpDevelop/DevFlow/OpenDevelopDevFlowActions.cs), which drive/inspect the debugger
		// through reflection over whatever IDebuggerService is currently registered, without depending on
		// a concrete engine type. These simply expose the static Current* state as instance members.
		public int CurrentThreadId {
			get { return CurrentThread != null ? CurrentThread.Id : 0; }
		}

		public string CurrentFile {
			get { return CurrentStackFrame != null ? CurrentStackFrame.FilePath : null; }
		}

		public int CurrentLine {
			get { return CurrentStackFrame != null ? CurrentStackFrame.Line : 0; }
		}

		public int CurrentStopSequence {
			get { return currentStopSequence; }
		}

		public Task<IReadOnlyList<DapStackFrameInfo>> GetStackFramesAsync(int threadId)
		{
			if (CurrentSession == null) {
				return Task.FromResult<IReadOnlyList<DapStackFrameInfo>>(Array.Empty<DapStackFrameInfo>());
			}
			return CurrentSession.GetStackFramesAsync(threadId);
		}

		public async Task<IReadOnlyList<DapVariableInfo>> GetLocalsAsync(int frameId)
		{
			if (CurrentSession == null) {
				return Array.Empty<DapVariableInfo>();
			}
			var scopes = await CurrentSession.GetScopesAsync(frameId).ConfigureAwait(false);
			var result = new List<DapVariableInfo>();
			foreach (var scope in scopes) {
				if (scope.Expensive) {
					continue;
				}
				result.AddRange(await CurrentSession.GetVariablesAsync(scope.VariablesReference).ConfigureAwait(false));
			}
			return result;
		}

		public async Task<object> EvaluateAsync(string expression, int frameId)
		{
			if (CurrentSession == null) {
				throw new InvalidOperationException("Debugger is not running");
			}
			var result = await CurrentSession.EvaluateAsync(expression, frameId, "watch").ConfigureAwait(false);
			return new { Name = expression, Value = result.Value, Type = result.Type, result.VariablesReference };
		}

		public Task<IReadOnlyList<DapThreadInfo>> GetThreadsAsync()
		{
			if (CurrentSession == null) {
				return Task.FromResult<IReadOnlyList<DapThreadInfo>>(Array.Empty<DapThreadInfo>());
			}
			return CurrentSession.GetThreadsAsync();
		}

		public async Task<IReadOnlyList<DapModuleInfo>> GetModulesAsync()
		{
			if (CurrentSession == null) {
				return Array.Empty<DapModuleInfo>();
			}
			try {
				// Prefer the "modules" request: it carries symbolStatus, which the module events do not.
				return await CurrentSession.GetModulesRequestAsync().ConfigureAwait(false);
			} catch {
				return await CurrentSession.GetModulesAsync().ConfigureAwait(false);
			}
		}

		/// <summary>What the running session was started with, so that a restart can start it again (only for a session this IDE started itself).</summary>
		sealed class SessionStart
		{
			public ProcessStartInfo StartInfo;
			public bool BreakAtBeginning;
		}
		SessionStart currentSessionStart;
		DebugTarget currentSessionStartTarget;

		/// <summary>
		/// Restart the current debug session (relaunch or re-attach). A debuggee the IDE started itself is stopped and
		/// started again with the same start info: the adapter did not launch it, so its own restart could only detach
		/// and try to attach to the same running process again, which never completes.
		/// </summary>
		public async Task RestartAsync()
		{
			var target = CurrentTarget;
			if (target == null) {
				return;
			}
			if (target.IsOwned || target.IsInStartupRun) {
				// Started for an extension, which knows what else belongs to the run, or one of several startup projects.
				await ProjectSessions.RestartAsync();
				return;
			}
			if (target.StartAgain is { } startAgain) {
				StopTarget(target);
				ReleaseDeviceSession();
				// The app has to be gone from the device before the next one starts, or ending the old one ends the new one.
				await deviceReleased;
				await SD.MainThread.InvokeAsync(startAgain);
				return;
			}
			var start = currentSessionStart;
			if (target.Session.OwnsDebuggeeProcess && start != null && ReferenceEquals(target, currentSessionStartTarget)) {
				StopTarget(target);
				BreakAtBeginning = start.BreakAtBeginning;
				if (focus.Current == null)
					OnDebugStarting(EventArgs.Empty);
				await StartAsync(start.StartInfo).ConfigureAwait(false);
				return;
			}
			await target.Session.RestartAsync().ConfigureAwait(false);
		}

		/// <summary>"Set Next Statement": move the instruction pointer to the first goto target on
		/// <paramref name="file"/>:<paramref name="line"/>.</summary>
		public async Task<bool> SetNextStatementAsync(string file, int line, int? column = null)
		{
			if (CurrentSession == null) {
				return false;
			}
			var targets = await CurrentSession.GetGotoTargetsAsync(file, line, column).ConfigureAwait(false);
			if (targets.Count == 0) {
				return false;
			}
			await CurrentSession.GotoAsync(CurrentThreadId, targets[0].Id).ConfigureAwait(false);
			return true;
		}

		public Task<IReadOnlyList<string>> GetLoadedSourcesAsync()
		{
			if (CurrentSession == null) {
				return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
			}
			return CurrentSession.GetLoadedSourcesAsync();
		}

		public Task<IReadOnlyList<DapBreakpointLocation>> GetBreakpointLocationsAsync(string file, int line, int? endLine = null)
		{
			if (CurrentSession == null) {
				return Task.FromResult<IReadOnlyList<DapBreakpointLocation>>(Array.Empty<DapBreakpointLocation>());
			}
			return CurrentSession.GetBreakpointLocationsAsync(file, line, endLine);
		}

		public static void RefreshPads()
		{
			RefreshingPads?.Invoke();
		}

		public override bool BreakAtBeginning { get; set; }

		public WindowsDebugger()
		{
			Instance = this;
			DebugAdapters.Starter = ExtensionDebugAdapterSession.StartAsync;
			DebugAdapters.Runner = ExtensionDebugAdapterSession.RunAsync;
			DebugAdapters.DotNetStarter = StartElsewhereAsync;
			DebugAdapters.DotNetAttacher = AttachElsewhereAsync;
			DebugAdapters.DotNetAdapterPreparer = PrepareAdapterForLinuxAsync;
			ICSharpCode.SharpDevelop.Gui.Pads.HotReloadBadgeButtons.Install();
			HotReloadService.DebuggerDeltaApplierFactory = () => new SharpDbgDeltaApplier(() => Targets.FirstOrDefault(t => t.Session.EnableEditAndContinue)?.Session ?? CurrentSession);
			if (SD.GetService<IPropertyService>() is { } properties)
				properties.PropertyChanged += OnPropertyChanged;
			// The windows read again what they show, with the states and notes in the new language.
			if (SD.GetService<IResourceService>() is { } resources)
				resources.LanguageChanged += (_, _) => SD.MainThread.InvokeAsyncAndForget(() => {
					TargetsChanged?.Invoke();
					RefreshPads();
				});
			// A change of the function breakpoints reaches the running programs at once.
			FunctionBreakpoints.Changed += (_, _) => SyncFunctionBreakpointsAsync().FireAndForget();
			// However a breakpoint was removed (a pad, its line deleted, ...), the running programs must not stop at it any more, and
			// those that waited for it do not any more.
			if (SD.GetService<ICSharpCode.SharpDevelop.Editor.Bookmarks.IBookmarkManager>() is { } bookmarks)
				bookmarks.BookmarkRemoved += (_, e) => {
					if (e.Bookmark is not BreakpointBookmark removed || !IsDebugging) return;
					SyncBreakpointsSoon(removed.FileName);
					if (removed.Key is { } key) {
						foreach (var waiting in bookmarks.Bookmarks.OfType<BreakpointBookmark>().Where(b => b.WaitFor == key))
							SyncBreakpointsSoon(waiting.FileName);
					}
				};
		}

		// Of the main thread
		readonly HashSet<string> filesToSync = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		/// <summary>Sends the breakpoints of a file once, however many of them the current action removes.</summary>
		void SyncBreakpointsSoon(FileName fileName)
		{
			if (fileName == null || !filesToSync.Add(fileName.ToString()) || filesToSync.Count > 1) return;
			SD.MainThread.InvokeAsyncAndForget(() => {
				var files = filesToSync.ToList();
				filesToSync.Clear();
				foreach (string file in files)
					SyncBreakpointsForFileAsync(file).FireAndForget();
			});
		}

		/// <summary>A change of the exception or stepping settings reaches the running programs at once.</summary>
		void OnPropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
		{
			if (e.PropertyName == DebuggingOptions.StepOnlyCurrentThreadProperty) {
				bool stepOnlyCurrentThread = DebuggingOptions.Instance.StepOnlyCurrentThread;
				foreach (var target in Targets)
					target.Session.StepOnlyCurrentThread = stepOnlyCurrentThread;
				return;
			}
			if (e.PropertyName is not (DebuggingOptions.PauseOnHandledExceptionsProperty or DebuggingOptions.ExceptionFilterListProperty))
				return;
			foreach (var target in Targets.Where(t => !t.IsNoDebug && t.Session.IsRunning))
				ResendExceptionSettingsAsync(target.Session).FireAndForget();
		}

		static async Task ResendExceptionSettingsAsync(DapSession session)
		{
			try {
				await SendExceptionSettingsAsync(session).ConfigureAwait(false);
			} catch (Exception ex) when (!session.IsRunning) {
				LoggingService.Debug("The program ended before it got the exception settings: " + ex.Message);
			}
		}

		static Task SendExceptionSettingsAsync(DapSession session)
		{
			var options = DebuggingOptions.Instance;
			var settings = ExceptionBreakpointFilters.Create(options.PauseOnHandledExceptions, options.ExceptionFilterList,
				session.Capabilities.Supports("supportsExceptionFilterOptions"));
			if (settings.ConditionIgnored)
				PrintDebugMessage("This debugger cannot limit handled exceptions to the chosen types: it stops at every exception.\n");
			if (settings.ModuleOptions.Count > 0 && !session.SupportsBreakpointRules)
				PrintDebugMessage("This debugger cannot limit exceptions to the modules that throw them: the modules are ignored.\n");
			return session.SetExceptionBreakpointsAsync(settings.Filters, settings.AllCondition, session.SupportsBreakpointRules ? settings.ModuleOptions : null);
		}

		string errorDebugging = "${res:XML.MainMenu.DebugMenu.Error.Debugging}";
		string errorNotDebugging = "${res:XML.MainMenu.DebugMenu.Error.NotDebugging}";

		public override bool IsDebugging {
			get { return Targets.Any(t => t.Session.IsRunning); }
		}

		public override bool IsAttached {
			get { return false; }
		}

		public override int? DebuggedProcessId {
			get { return CurrentSession?.DebuggeeProcessId; }
		}

		public override bool IsProcessRunning {
			get { return IsDebugging && CurrentSession is not { IsPaused: true }; }
		}

		public override IDebuggerOptions Options {
			get { return DebuggingOptions.Instance; }
		}

		public override bool CanDebug(IProject project)
		{
			return true;
		}

		public override bool Supports(DebuggerFeatures feature)
		{
			return true;
		}

		public override void Start(ProcessStartInfo processStartInfo)
		{
			if (AnnounceStart())
				StartAsync(processStartInfo).FireAndForget();
		}

		/// <summary>
		/// Whether a program may be started now: the first one, or another project of the same run of several startup projects,
		/// which joins those being debugged. Tells the user when not.
		/// </summary>
		bool AnnounceStart()
		{
			if (focus.Current != null && StartupRun.IsStarting) {
				StartupRun.NoteJoined();
				return true;
			}
			if (IsDebugging) {
				SD.MessageService.ShowMessage(errorDebugging);
				return false;
			}
			OnDebugStarting(EventArgs.Empty);
			return true;
		}

		internal static bool ShouldEnableEditAndContinue(ProcessStartInfo processStartInfo) =>
			(processStartInfo.Environment.ContainsKey("WPF_HOTRELOAD_PIPE")
			|| processStartInfo.Environment.ContainsKey("OD_HOTRELOAD_ENC"))
			// The runtime cannot change code while its native code is debugged
			&& !processStartInfo.Environment.ContainsKey(DotNetStartBehavior.NativeDebuggingVariable);

		static DapSession CreateSession()
		{
			var folders = SD.MainThread.InvokeIfRequired(() => {
				var solution = SD.ProjectService?.CurrentSolution;
				return solution == null ? new List<string>()
					: solution.Projects.Select(p => p.Directory.ToString()).Prepend(solution.Directory.ToString()).ToList();
			});
			return new DapSession { SourcePaths = new SourcePathMap(folders), JustMyCode = DebuggingOptions.Instance.EnableJustMyCode,
				SuppressJitOptimization = DebuggingOptions.Instance.SuppressJITOptimization,
				StepOnlyCurrentThread = DebuggingOptions.Instance.StepOnlyCurrentThread };
		}

		public override async Task<IDebuggedProcess> StartProcessAsync(ProcessStartInfo processStartInfo, Action<string, bool> output, System.Threading.CancellationToken cancellationToken)
		{
			SD.MainThread.VerifyAccess();
			if (focus.Current == null)
				OnDebugStarting(EventArgs.Empty);
			DebugTarget target = null;
			StartAsync(processStartInfo, created: created => {
				target = created;
				target.IsOwned = true;
				target.Session.DebuggeeOutputReceived += output;
			}).FireAndForget();
			if (target == null)
				throw new InvalidOperationException("The debugger could not start the program; see the Debug output.");
			// The program starts in the background, after its adapter.
			for (var waited = Stopwatch.StartNew(); target.ProcessId == null && !target.HasEnded; await Task.Delay(50)) {
				if (cancellationToken.IsCancellationRequested || waited.Elapsed > ProcessStartTimeout) {
					StopTarget(target);
					cancellationToken.ThrowIfCancellationRequested();
					throw new InvalidOperationException("The debugger did not start the program in time.");
				}
			}
			if (target.Failure != null)
				throw new InvalidOperationException("The debugger could not start the program: " + target.Failure.Message, target.Failure);
			if (target.ProcessId == null)
				throw new InvalidOperationException("Debugging ended before the program ran; see the Debug output.");
			return target;
		}

		static readonly TimeSpan ProcessStartTimeout = TimeSpan.FromMinutes(1);

		/// <summary>Adds a program to those being debugged and listens to its session.</summary>
		DebugTarget AddTarget(DapSession session, string name, bool noDebug = false)
		{
			var target = new DebugTarget(session, name, noDebug, StopTarget) { IsInStartupRun = StartupRun.IsStarting };
			session.Started += () => SessionStarted(target);
			session.Stopped += e => SessionStopped(target, e);
			session.Continued += () => SessionContinued(target);
			session.Exited += () => SessionExited(target);
			session.SymbolsNeeded += SessionSymbolsNeeded;
			session.SnapshotTaken += snapshot => SD.MainThread.InvokeAsyncAndForget(() => Snapshots.Add(snapshot));
			session.BreakpointChanged += verification => SessionBreakpointChanged(target, verification);
			session.OutputReceived += message => {
				// The late words of a program that was restarted do not belong in the new one's output.
				if (target.HasEnded)
					return;
				DebuggeeOutput.Report(name, message);
				PrintDebugMessage(message);
			};
			focus.Add(target);
			return target;
		}

		async Task StartAsync(ProcessStartInfo processStartInfo, bool noDebug = false, Action<DebugTarget> created = null)
		{
			DebugTarget target = null;
			try {
				// Lowest launch point for run/debug/run-without-debugging; every project behavior ends here.
				// Thrown inside the try so the failure path below runs SessionExited and the debugger leaves
				// the "starting" state that Start() already announced.
				WorkspaceTrust.ThrowIfDenied(TrustCapability.RunProgram);
				PrintDebugMessage("> Starting debug adapter...\n");

				var session = CreateSession();
				if (!DotNetStartBehavior.CanDebugNativeCode)
					processStartInfo.Environment.Remove(DotNetStartBehavior.NativeDebuggingVariable);
				// The WPF Hot Reload adapter marks its configured launch with this private pipe endpoint.
				// Only that explicit path needs SharpDbg's opt-in EnC module flags; normal debugging does not.
				session.EnableEditAndContinue = ShouldEnableEditAndContinue(processStartInfo);
				session.NativeDebugging = processStartInfo.Environment.ContainsKey(DotNetStartBehavior.NativeDebuggingVariable);
				if (session.NativeDebugging && HotReloadService.IsEnabled && !noDebug)
					PrintDebugMessage("> No Hot Reload: the program's native code is debugged too.\n");
				target = AddTarget(session, Path.GetFileNameWithoutExtension(ResolveManagedAssemblyPath(processStartInfo.FileName ?? string.Empty)), noDebug);
				created?.Invoke(target);

				string targetPath = processStartInfo.FileName;
				if (string.IsNullOrEmpty(targetPath) || !File.Exists(targetPath)) {
					throw new FileNotFoundException("Debug target not found.", targetPath);
				}
				// The DAP adapter (SharpDbg) launches the debuggee as `dotnet <program>`, which only
				// works when <program> is a managed .dll. Project.CreateStartInfo() hands us the
				// native apphost path instead (e.g. .../DebugTestApp with no extension, or .exe on
				// Windows); passing that made the dotnet muxer treat the path as a command name and
				// throw CommandUnknownException ("Could not execute because the specified command or
				// file was not found"), so the debuggee died immediately after the first stop and
				// every subsequent IsDebugging/call-stack query correctly reported "not debugging".
					// Send the sibling managed .dll when the target is an apphost.
					targetPath = ResolveManagedAssemblyPath(targetPath);
					var arguments = GetDebuggeeArguments(processStartInfo);

					bool breakAtBeginning = BreakAtBeginning;
					BreakAtBeginning = false;
					if (!target.IsOwned) {
						currentSessionStart = noDebug ? null : new SessionStart { StartInfo = processStartInfo, BreakAtBeginning = breakAtBeginning };
						currentSessionStartTarget = target;
					}
					// Forward every variable the start info sets on top of what the IDE inherited: the
					// project's launch profile (launchSettings.json, e.g. DYLD_LIBRARY_PATH for a GTK
					// app) and Hot Reload's (UNO_DEV_SERVER_*, DOTNET_STARTUP_HOOKS, WPF_HOTRELOAD_*...).
					// The IDE's own environment is not repeated: the debuggee inherits it anyway.
					var hotReloadEnvironment = GetExplicitEnvironment(processStartInfo);
					if (!noDebug && DebuggingOptions.Instance.SuppressNGENOptimization)
						hotReloadEnvironment = WithoutPrecompiledCode(hotReloadEnvironment);
					// A start program that is not a managed assembly is a native host (e.g. EXCEL.EXE
					// loading a class library add-in via Excel-DNA). `dotnet <exe>` cannot run it, so
					// let SharpDbg launch it directly; it attaches once the host loads the .NET runtime.
					bool nativeHost = !IsManagedAssembly(targetPath);
					if (nativeHost)
						PrintDebugMessage("> " + Path.GetFileName(targetPath) + " is a native program; debugging starts once it loads the .NET runtime.\n");
					// DotNetStartBehavior clears the DOTNET_ROOT the IDE inherited and sets one only for a
					// project built with another SDK's runtime (a pre-release SDK 11 for net11.0); its
					// host is the one that can run the debuggee. Absent, the session picks the host as before.
					string debuggeeRuntimeHost = null;
					if (processStartInfo.Environment.TryGetValue("DOTNET_ROOT", out var projectDotnetRoot) && !string.IsNullOrEmpty(projectDotnetRoot))
						debuggeeRuntimeHost = Path.Combine(projectDotnetRoot, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
					// Run Without Debugging must use "launch": only that request carries noDebug, and
					// SharpDbg then starts the program with no debugger at all. The suspended-process
					// shape always sends "attach", which has no noDebug, so a managed program ran under
					// a full debugger and an unhandled exception raised the debugger's exception prompt.
					// A caller that redirects the output reads it from the debug messages, as the unit tests do for their results.
					if (!noDebug && !nativeHost && !target.IsOwned && !processStartInfo.RedirectStandardOutput && DebuggingOptions.Instance.RunConsoleProgramsInTerminal && IsConsoleProgram(targetPath))
						session.TerminalLauncher = TerminalLauncherFor(target.Name);
					await session.StartAsync(targetPath, processStartInfo.WorkingDirectory, breakAtBeginning, arguments,
						GetLaunchMode(nativeHost, noDebug), default, hotReloadEnvironment, noDebug,
						debuggeeRuntimeHost: debuggeeRuntimeHost).ConfigureAwait(false);

				// Breakpoints must be sent after "launch" but before "configurationDone" -
				// most DAP adapters (including SharpDbg) ignore breakpoints set any later. Run
				// Without Debugging has no debugger, so neither breakpoints nor filters apply.
				if (!noDebug) {
					await SyncAllBreakpointsBeforeLaunchAsync(target);
					await SendExceptionSettingsAsync(session).ConfigureAwait(false);
				}

				await session.ConfigurationDoneAsync().ConfigureAwait(false);

				PrintDebugMessage("> Debugging: " + Path.GetFileName(targetPath) + "\n");
			} catch (Exception ex) {
				// The user pressed Stop while the session was still starting (e.g. waiting for a
				// native host to load .NET) - that already tore it down; the failure is expected.
				// Checked against an explicit Stop, not "CurrentSession changed": an adapter that dies
				// during startup also tears the session down, and its error must still be shown.
				if (EndedWhileStarting(target, ex))
					return;
				PrintDebugMessage("ERROR: " + (ex is DapSession.DapStartFailedException ? ex.Message : ex) + "\n");
				// Not Stop(): once the adapter has died IsDebugging is already false, and Stop()
				// then pops "Can not perform action because no process is debugged" on top of the error.
				SessionFailed(target, ex);
			}
		}

		/// <summary>The assembly of a program to start: off Windows an SDK project starts its native launcher, which has no header that says
		/// whether it is a console program; the .dll beside it has. Any other program is its own.</summary>
		public static string ManagedAssemblyOf(string program)
		{
			string dll = ICSharpCode.SharpDevelop.Project.CompilableProject.GetFileBesideOutput(program, ".dll");
			return !string.IsNullOrEmpty(dll) && File.Exists(dll) ? dll : program;
		}

		/// <summary>Whether a managed program is a console one (its PE header says so), whose input the Terminal window can take.</summary>
		internal static bool IsConsoleProgram(string assemblyPath)
		{
			try {
				using var stream = File.OpenRead(assemblyPath);
				using var reader = new System.Reflection.PortableExecutable.PEReader(stream);
				return reader.PEHeaders.PEHeader?.Subsystem == System.Reflection.PortableExecutable.Subsystem.WindowsCui;
			} catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException) {
				return false;
			}
		}

		/// <summary>Starts a debuggee in a new tab of the Terminal window, named after the program; null without a terminal.</summary>
		static Func<string, IReadOnlyList<string>, string, IReadOnlyDictionary<string, string>, ICSharpCode.SharpDevelop.Gui.ITerminalProcessStarter, Task<int?>> TerminalLauncherFor(string name)
		{
			if (SD.Services.GetService(typeof(ICSharpCode.SharpDevelop.Gui.ITerminalHost)) is not ICSharpCode.SharpDevelop.Gui.ITerminalHost terminal)
				return null;
			return async (program, arguments, folder, environment, starter) => {
				await SD.JoinableTaskFactory.SwitchToMainThreadAsync();
				return await terminal.StartProgramAsync(new ICSharpCode.SharpDevelop.Gui.TerminalLaunchRequest {
					Executable = program, Arguments = arguments, WorkingDirectory = folder, Environment = environment,
					Title = name + " [Debug]", SessionKey = "debuggee:" + Guid.NewGuid().ToString("N"), Starter = starter,
					OutputReceived = text => DebuggeeOutput.Report(name, text),
				});
			};
		}

		/// <summary>
		/// Maps a project's start-target path to the managed assembly the DAP adapter should launch
		/// via `dotnet`. A .dll is returned unchanged; a native apphost (no extension, or ".exe" on
		/// Windows) is mapped to its sibling "&lt;name&gt;.dll" when that exists, falling back to the
		/// original path if no such assembly is found.
		/// </summary>
		/// <summary>
		/// How a session starts its debuggee. A managed program being debugged is started suspended by
		/// the IDE and attached to, so breakpoints land before Main; a native host is launched by the
		/// adapter. Run Without Debugging is always a launch, since "attach" cannot carry noDebug.
		/// </summary>
		internal static DapLaunchMode GetLaunchMode(bool nativeHost, bool noDebug)
		{
			return nativeHost || noDebug ? DapLaunchMode.Launch : DapLaunchMode.AttachToSuspendedProcess;
		}

		static string ResolveManagedAssemblyPath(string targetPath)
		{
			if (targetPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
				return targetPath;
			string directory = Path.GetDirectoryName(targetPath);
			string fileName = Path.GetFileName(targetPath);
			// An apphost is "<AssemblyName>.exe" on Windows but EXTENSIONLESS "<AssemblyName>"
			// elsewhere, so only ".exe" may be stripped. Path.GetFileNameWithoutExtension was wrong
			// for the extensionless shape whenever AssemblyName itself contains a dot - a very
			// ordinary name like "FirstPersonShooter.Desktop" had ".Desktop" stripped as if it were
			// an extension, so this probed for a nonexistent "FirstPersonShooter.dll", found
			// nothing, and returned the apphost unchanged. `dotnet <apphost>` then made the muxer
			// treat the path as a command name: "Could not execute because the specified command or
			// file was not found ... dotnet-<path> does not exist" - i.e. F5 was broken for every
			// dotted-assembly-name project on macOS/Linux.
			string baseName = fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
				? fileName.Substring(0, fileName.Length - ".exe".Length)
				: fileName;
			string candidate = Path.Combine(directory ?? string.Empty, baseName + ".dll");
			return IsManagedAssembly(candidate) ? candidate : targetPath;
		}

		internal static bool IsManagedAssembly(string path)
		{
			if (!File.Exists(path))
				return false;
			try {
				using (var stream = File.OpenRead(path))
				using (var peReader = new System.Reflection.PortableExecutable.PEReader(stream))
					return peReader.HasMetadata;
			} catch (BadImageFormatException) {
				return false;
			} catch (IOException) {
				return false;
			} catch (UnauthorizedAccessException) {
				return false;
			}
		}

		/// <summary>
		/// The variables a start info sets or changes relative to the IDE's own environment.
		/// DOTNET_ROOT is left out: it selects the debuggee's runtime host (see debuggeeRuntimeHost)
		/// and the session sets up that host's environment itself.
		/// </summary>
		public static KeyValuePair<string, string>[] GetExplicitEnvironment(ProcessStartInfo processStartInfo)
		{
			return processStartInfo.Environment
				.Where(variable => !string.Equals(variable.Key, "DOTNET_ROOT", StringComparison.Ordinal)
					&& variable.Value != null
					&& !string.Equals(Environment.GetEnvironmentVariable(variable.Key), variable.Value, StringComparison.Ordinal))
				.Select(variable => new KeyValuePair<string, string>(variable.Key, variable.Value))
				.ToArray();
		}

		/// <summary>
		/// Makes the runtime compile the framework's methods itself instead of using their optimized code that was compiled ahead of
		/// time (ReadyToRun, once NGEN), which <see cref="DapSession.SuppressJitOptimization"/> does not reach. A program that sets the variable keeps its value.
		/// </summary>
		public static KeyValuePair<string, string>[] WithoutPrecompiledCode(KeyValuePair<string, string>[] environment)
		{
			const string variable = "DOTNET_ReadyToRun";
			return environment.Any(v => string.Equals(v.Key, variable, StringComparison.OrdinalIgnoreCase)) ? environment
				: [.. environment, new KeyValuePair<string, string>(variable, "0")];
		}

		static IReadOnlyList<string> GetDebuggeeArguments(ProcessStartInfo processStartInfo)
		{
			if (processStartInfo.ArgumentList.Count > 0)
				return processStartInfo.ArgumentList.ToArray();
			if (string.IsNullOrWhiteSpace(processStartInfo.Arguments))
				return Array.Empty<string>();
			return SplitCommandLine(processStartInfo.Arguments).ToArray();
		}

		static IEnumerable<string> SplitCommandLine(string commandLine)
		{
			var current = new System.Text.StringBuilder();
			bool inQuotes = false;
			for (int i = 0; i < commandLine.Length; i++) {
				char ch = commandLine[i];
				if (ch == '"') {
					inQuotes = !inQuotes;
				} else if (char.IsWhiteSpace(ch) && !inQuotes) {
					if (current.Length > 0) {
						yield return current.ToString();
						current.Length = 0;
					}
				} else {
					current.Append(ch);
				}
			}
			if (current.Length > 0)
				yield return current.ToString();
		}

		/// <summary>The user stopped the program while it was starting, or it ended by itself: neither is a failure to tell about.</summary>
		static bool EndedWhileStarting(DebugTarget target, Exception ex)
			=> target is { StopRequested: true } || ex is DapSession.DapProgramEndedException;

		void SessionFailed(DebugTarget target, Exception ex)
		{
			if (target == null) {
				// It never came to a session, but a first one was announced.
				if (focus.Current == null)
					DebuggingEnded();
				return;
			}
			target.Failure = ex;
			target.Session.Stop();
			SessionExited(target);
		}

		void SessionStarted(DebugTarget target)
		{
			SD.MainThread.InvokeAsyncAndForget(() => {
				TargetsChanged?.Invoke();
				if (target.HasEnded || IsDebuggerStarted)
					return;
				Snapshots.All.Clear();
				OnDebugStarted(EventArgs.Empty);
				OnIsProcessRunningChanged(EventArgs.Empty);
				// Surface the Output pad's Debug channel while the session is live, not just when
				// it ends (SessionExited). The debugger's text output (PrintDebugMessage) is only
				// visible to the user if the pad is actually showing, and the DAP session's stdout/
				// stderr is the primary way to see what the debuggee is doing.
				ShowOutputOf(target, activate: true);
			});
		}

		void SessionStopped(DebugTarget target, DapStoppedEventArgs e)
		{
			if (target.IsNoDebug) {
				// Run Without Debugging has no debugger to pause in. A stop here means the adapter
				// attached after all; resume rather than show debugger UI the user did not ask for.
				AddInLog.Log.Warn("Run Without Debugging session reported a '" + e.Reason + "' stop; resuming.");
				target.Session.Continue();
				return;
			}
			HandleStoppedAsync(target, e).FireAndForget();
		}

		async Task HandleStoppedAsync(DebugTarget target, DapStoppedEventArgs e)
		{
			var session = target.Session;
			var threads = await session.GetThreadsAsync().ConfigureAwait(false);
			var thread = threads.FirstOrDefault(t => t.Id == e.ThreadId) ?? threads.FirstOrDefault();

			// An exception thrown inside framework code (int.Parse, a collection indexer...) has a top
			// frame without source, so look at the whole stack and show the first frame that has one:
			// the user's own line (issue #27). Other stops keep the cheap one-frame request.
			bool isExceptionStop = e.Reason == "exception";
			bool isCodeDeltaSession = HotReloadService.CurrentSession is ICodeDeltaHotReloadSession codeDeltaSession
				&& codeDeltaSession.State is HotReloadSessionState.Ready or HotReloadSessionState.Applying
				&& (session.EnableEditAndContinue || Targets.Count == 1);
			var frames = thread != null
				? await (isExceptionStop || isCodeDeltaSession
					? session.GetStackFramesAsync(thread.Id)
					: session.GetStackFramesAsync(thread.Id, 0, 1)).ConfigureAwait(false)
				: Array.Empty<DapStackFrameInfo>();
			var frame = isExceptionStop ? SelectExceptionStopFrame(frames) : frames.FirstOrDefault();
			await UseSourceLinkAsync(session, frame).ConfigureAwait(false);
			target.ActiveStatements = isCodeDeltaSession ? frames
				.Where(f => f != null && !string.IsNullOrEmpty(f.FilePath) && f.Line > 0)
				.Select(f => new ActiveStatement(FileName.Create(f.FilePath), f.Line, f.EndLine > 0 ? f.EndLine : f.Line))
				.ToArray() : null;
			if (frame != null) {
				session.ActiveFrameId = frame.Id;
			}

			target.PendingException = isExceptionStop
				? await session.GetExceptionInfoAsync(e.ThreadId).ConfigureAwait(false)
				: null;
			target.IsExceptionStop = isExceptionStop;
			target.StopReason = e.Reason;
			target.Elapsed = e.Elapsed;
			target.Thread = thread;
			target.Frame = frame;
			target.IsStopped = true;
			if (e.HitBreakpointIds is { Count: > 0 } hit)
				SD.MainThread.InvokeAsyncAndForget(() => RemoveTemporaryBreakpoints(target, hit));
			// Let run on before all of this was known.
			if (!session.IsPaused)
				return;

			// Stopped because another one did: it waits for that one, and is not shown
			bool withOthers = target.BreakAllRequested && e.Reason == "pause";
			target.BreakAllRequested = false;
			target.PausedWithOthers = withOthers;
			if (withOthers) {
				SD.MainThread.InvokeAsyncAndForget(() => TargetsChanged?.Invoke());
				return;
			}
			PauseOthers(target);

			if (focus.Stopped(target)) {
				System.Threading.Interlocked.Increment(ref currentStopSequence);
				SD.MainThread.InvokeAsyncAndForget(() => ShowStop(target));
			} else {
				SD.MainThread.InvokeAsyncAndForget(() => {
					PrintDebugMessage("> " + target.Name + " stopped" + (frame != null && frame.Line > 0 ? " in " + frame.Name + ":" + frame.Line : string.Empty)
						+ ". It is shown when " + CurrentTarget?.Name + " runs on, or when you choose it in the Processes window.\n");
					SD.Workbench?.GetPad(typeof(ICSharpCode.SharpDevelop.Gui.Pads.ProcessesPad))?.BringPadToFront();
					TargetsChanged?.Invoke();
					// The one that was in use may have run on in the meantime.
					ShowWaitingTarget();
				});
			}
		}

		/// <summary>Shows where the current program is stopped, after asking about its exception.</summary>
		void ShowStop(DebugTarget target)
		{
			SD.MainThread.VerifyAccess();
			// Ended, or left for another one, before this came to run.
			if (!ReferenceEquals(CurrentTarget, target))
				return;
			// A card or a PerfTip from an earlier stop, or another program's, is not about this one (a quick step reports no running state).
			ExceptionHelperCard.Close();
			PerfTip.Close();
			if (target.IsStopped)
				ExternalDebugSessions.FocusManaged();
			if (target.ActiveStatements != null)
				ActiveStatementReadOnly.SetStatements(target.ActiveStatements);
			else
				ActiveStatementReadOnly.Clear();
			OnIsProcessRunningChanged(EventArgs.Empty);

			var exceptionInfo = target.PendingException;
			target.PendingException = null;
			// Showing the source takes the focus, and with it the steps by instruction, from the Disassembly window.
			bool isInDisassembly = ICSharpCode.SharpDevelop.Gui.Pads.DisassemblyPadViewModel.IsInUse;
			if (ShouldShowFrameDecompiled(target.IsExceptionStop, target.Frame)) {
				// No frame of the stack has source (the exception stayed inside framework code):
				// show the throw site decompiled, as double-clicking the frame in the Call Stack does.
				OpenFrameAsync(target.Frame).FireAndForget();
			} else {
				JumpToCurrentLine();
			}
			if (isInDisassembly)
				ICSharpCode.SharpDevelop.Gui.Pads.DisassemblyPadViewModel.Activate();
			// The program stays stopped at the exception; the card says what was thrown, as Visual Studio's exception helper.
			if (exceptionInfo != null)
				ExceptionHelperCard.Show(exceptionInfo, HasSourceFile(target.Frame) ? target.Frame.Line : 0, target.Frame?.Column ?? 0);
			// How long the step or the run here took, at the end of the line (shown once; not over an exception's card).
			var elapsed = target.Elapsed;
			target.Elapsed = null;
			if (exceptionInfo == null && elapsed != null && HasSourceFile(target.Frame))
				PerfTip.Show(target.Frame.FilePath, target.Frame.Line, elapsed.Value);
			TargetsChanged?.Invoke();
			InlineDebugInfo.EnsureHooks();
			RefreshPads();
			RunToClick.Update();
			Debugger.AddIn.Tooltips.PinnedDataTipView.Update();
		}

		/// <summary>Moves on to a program that stopped while another was in use, if that one is not any more.</summary>
		void ShowWaitingTarget()
		{
			if (focus.MoveToWaiting() is { } next) {
				System.Threading.Interlocked.Increment(ref currentStopSequence);
				ShowStop(next);
			}
		}

		/// <summary>Makes the pads and commands follow <paramref name="target"/>, as chosen in the Processes window.</summary>
		public void SelectTarget(DebugTarget target)
		{
			SD.MainThread.VerifyAccess();
			if (focus.Select(target))
				ShowCurrentTarget();
		}

		void ShowCurrentTarget()
		{
			ExceptionHelperCard.Close();
			PerfTip.Close();
			RemoveCurrentLineMarker();
			ClearBreakpointCandidates(null);
			if (CurrentTarget is { IsStopped: true } stopped) {
				System.Threading.Interlocked.Increment(ref currentStopSequence);
				ShowStop(stopped);
				return;
			}
			ActiveStatementReadOnly.Clear();
			OnIsProcessRunningChanged(EventArgs.Empty);
			TargetsChanged?.Invoke();
			RefreshPads();
		}

		/// <summary>
		/// The frame to show when the debuggee stops on an exception: the first frame that has real source,
		/// before that of a library (the throw site in the user's code, or the user's call into the framework); failing that the
		/// first managed frame with a method token, which the ILSpy engine can show decompiled (a native
		/// transition frame has none); failing that the top frame.
		/// </summary>
		public static DapStackFrameInfo SelectExceptionStopFrame(IReadOnlyList<DapStackFrameInfo> frames)
		{
			if (frames == null || frames.Count == 0)
				return null;
			return frames.FirstOrDefault(f => !f.IsExternalCode && IsInUsersSource(f))
				?? frames.FirstOrDefault(IsInUsersSource)
				?? frames.FirstOrDefault(f => f.MethodToken != 0)
				?? frames[0];
		}

		/// <summary>
		/// Whether Break on a stop should show the frame through <see cref="OpenFrameAsync"/> (decompiled)
		/// instead of opening a file. Decided from the stop reason and the frame only: the exception
		/// details can be missing (the adapter answered with an error) and must not change it.
		/// </summary>
		public static bool ShouldShowFrameDecompiled(bool isExceptionStop, DapStackFrameInfo frame)
		{
			return isExceptionStop && frame != null && !HasSourceFile(frame);
		}

		/// <summary>
		/// True when the frame's <see cref="DapStackFrameInfo.FilePath"/> is a file on disk. A frame the
		/// adapter has already decompiled keeps reporting its virtual "decompiled/..." path (with
		/// <see cref="DapStackFrameInfo.IsResolved"/> true and no <see cref="DapStackFrameInfo.DecompiledSource"/>),
		/// which must never be opened as a file. The file the decompiler AddIn wrote for the debugger is a real one.
		/// A library's symbols name the files of the machine it was built on (/_/src/...): a source only when one is here too.
		/// </summary>
		public static bool HasSourceFile(DapStackFrameInfo frame)
		{
			return frame != null && !string.IsNullOrEmpty(frame.FilePath)
				&& !IsDecompiledPath(frame.FilePath) && (frame.DecompiledSource == null && !frame.IsExternalCode || File.Exists(frame.FilePath));
		}

		/// <summary>A library whose symbols came from a folder, a server or the decompiler has source too, but is not where the user is taken to.</summary>
		static bool IsInUsersSource(DapStackFrameInfo frame) => HasSourceFile(frame) && frame.OriginalPdb == null && frame.DecompiledSource == null;

		/// <summary>
		/// A frame in a package built elsewhere reports a source path from the build machine, which does not exist here.
		/// When the PDB embeds that source, the adapter serves it under a reference: store it and point the frame at the copy.
		/// Otherwise, when the module's SourceLink maps that path to a URL, download the file and point the frame at that copy.
		/// So stopping or stepping into it shows the real source. Leaves the frame alone when neither is available; never throws.
		/// </summary>
		static async Task UseSourceLinkAsync(DapSession session, DapStackFrameInfo frame)
		{
			if (session == null || frame == null || string.IsNullOrEmpty(frame.FilePath) || IsDecompiledPath(frame.FilePath)
				|| frame.DecompiledSource != null || File.Exists(frame.FilePath))
				return;
			if (frame.SourceReference > 0) {
				try {
					string local = SourceLinkCache.Default.StoreText(await session.GetSourceAsync(frame.SourceReference, frame.FilePath).ConfigureAwait(false), frame.FilePath);
					if (local != null) {
						AddInLog.Log.Info("Debugger: showing " + frame.FilePath + " from the source its PDB embeds");
						frame.FilePath = local;
						return;
					}
				} catch (Exception ex) {
					AddInLog.Log.Warn("Debugger: could not get the embedded source of " + frame.FilePath, ex);
				}
			}
			try {
				// The adapter asks every module, and packages of different repositories can have the same paths; a PDB found by the IDE is the frame's own.
				string url = frame.OriginalPdb != null ? SymbolStore.GetSourceLinkUrl(frame.OriginalPdb, frame.FilePath)
					: await session.GetSourceLinkUrlAsync(frame.FilePath).ConfigureAwait(false);
				string local = url == null ? null : await SourceLinkCache.Default.GetFileAsync(url, frame.FilePath).ConfigureAwait(false);
				if (local != null) {
					AddInLog.Log.Info("Debugger: showing " + frame.FilePath + " from SourceLink " + url);
					frame.FilePath = local;
				}
			} catch (Exception ex) {
				AddInLog.Log.Warn("Debugger: could not get SourceLink source for " + frame.FilePath, ex);
			}
			// Without the source, the original PDB alone would show nothing.
			if (frame.DecompiledFallback != null && !File.Exists(frame.FilePath))
				frame.DecompiledSource = frame.DecompiledFallback;
		}

		static bool IsDecompiledPath(string path)
		{
			return path != null && path.StartsWith("decompiled/", StringComparison.Ordinal);
		}

		/// <summary>
		/// The adapter waits for symbols of a module without a PDB (it was started with decompileExternalCode=false, so it never
		/// decompiles by itself). Always answered, even with nothing, or the adapter would wait for its timeout.
		/// </summary>
		void SessionSymbolsNeeded(DapSession session, DapSymbolsNeededEventArgs e)
		{
			AnswerSymbolsNeededAsync(session, e).FireAndForget();
		}

		async Task AnswerSymbolsNeededAsync(DapSession session, DapSymbolsNeededEventArgs e)
		{
			if (session.RunsElsewhere) {
				// The module's file is not on this machine to be read, nor could the adapter read a PDB that is.
				try {
					await session.LoadSymbolsAsync(e.Mvid, null).ConfigureAwait(false);
				} catch (Exception ex) {
					AddInLog.Log.Warn("Debugger: could not answer symbolsNeeded for " + e.ModuleName, ex);
				}
				return;
			}
			string pdbPath = null;
			try {
				string original = await FindOriginalSymbolsAsync(e).ConfigureAwait(false);
				if (original != null) {
					await session.LoadOriginalSymbolsAsync(e, original).ConfigureAwait(false);
					return;
				}
			} catch (Exception ex) {
				AddInLog.Log.Warn("Debugger: could not look for the symbols of " + e.ModuleName, ex);
			}
			try {
				pdbPath = await GetDecompiledSymbolsAsync(e).ConfigureAwait(false);
			} catch (Exception ex) {
				AddInLog.Log.Warn("Debugger: could not produce symbols for " + e.ModuleName, ex);
				PrintDebugMessage("> Could not decompile " + e.ModuleName + " for debugging: " + ex.Message + "\n");
			} finally {
				try {
					await session.LoadSymbolsAsync(e.Mvid, pdbPath).ConfigureAwait(false);
				} catch (Exception ex) {
					AddInLog.Log.Warn("Debugger: could not answer symbolsNeeded for " + e.ModuleName, ex);
				}
			}
		}

		/// <summary>The PDB the module was built with, from the folders and servers of Tools > Options > Debugging > Symbols; null without one.</summary>
		static async Task<string> FindOriginalSymbolsAsync(DapSymbolsNeededEventArgs e)
		{
			if (string.IsNullOrEmpty(e.ModulePath))
				return null;
			var options = DebuggingOptions.Instance;
			var progress = new Progress<string>(message => PrintDebugMessage("> " + message + "\n"));
			string pdb = await SymbolStore.Default.FindAsync(e.ModulePath, options.SymbolsSearchPaths, options.UseSymbolServers ? options.SymbolServers : Array.Empty<string>(), progress).ConfigureAwait(false);
			if (pdb != null)
				PrintDebugMessage("> Loaded the symbols of " + e.ModuleName + " from " + pdb + "\n");
			return pdb;
		}

		/// <summary>Null when the decompiler AddIn is disabled, or its option for debugging is off: then nothing is decompiled.</summary>
		static IDecompiledSymbolProvider FindDecompiledSymbolProvider()
			=> AddInTree.BuildItems<IDecompiledSymbolProvider>(IDecompiledSymbolProvider.AddInTreePath, null, false).FirstOrDefault(provider => provider.IsEnabled);

		/// <summary>
		/// Asks the decompiler AddIn for the module's symbols.
		/// </summary>
		static async Task<string> GetDecompiledSymbolsAsync(DapSymbolsNeededEventArgs e)
		{
			var provider = FindDecompiledSymbolProvider();
			if (provider == null || string.IsNullOrEmpty(e.ModulePath))
				return null;
			var progress = new Progress<string>(message => PrintDebugMessage("> " + message + "\n"));
			return await provider.GetSymbolsAsync(e.ModulePath, e.Mvid, progress, System.Threading.CancellationToken.None).ConfigureAwait(false);
		}

		void SessionContinued(DebugTarget target)
		{
			target.IsStopped = false;
			target.PausedWithOthers = false;
			SD.MainThread.InvokeAsyncAndForget(() => {
				// The next stop can follow within milliseconds (a breakpoint on the next statement of the line) and be
				// handled before this runs: clearing the frame then would leave a stopped session looking like a running one
				if (target.Session.IsPaused)
					return;
				target.Thread = null;
				target.Frame = null;
				TargetsChanged?.Invoke();
				if (!ReferenceEquals(CurrentTarget, target)) {
					focus.RanOn(target);
					return;
				}
				OnIsProcessRunningChanged(EventArgs.Empty);
				RemoveCurrentLineMarker();
				if (ExternalDebugSessions.Current is IExternalDebugSession { IsPaused: true } external) {
					ExternalDebugSessions.FocusBrowser();
					(external as IExternalDebugInspection)?.ShowSelectedFrame();
				}
				ActiveStatementReadOnly.Clear();
				RefreshPads();
				var (next, chosenAgain) = focus.RanOn(target);
				if (next != null) {
					System.Threading.Interlocked.Increment(ref currentStopSequence);
					ShowStop(next);
				}
				// Chosen again by the user: what was left for it must not take its place a moment later either.
				if (Targets.Count > 1 && !chosenAgain)
					ShowWaitingTargetLaterAsync().FireAndForget();
			});
		}

		/// <summary>A step that does not end soon, such as one out of the last user code, does not hold the others up.</summary>
		async Task ShowWaitingTargetLaterAsync()
		{
			await Task.Delay(DebugFocus<DebugTarget>.StepGrace + TimeSpan.FromMilliseconds(50)).ConfigureAwait(false);
			SD.MainThread.InvokeAsyncAndForget(ShowWaitingTarget);
		}

		void SessionExited(DebugTarget target)
		{
			if (!target.TryEnd())
				return;
			if (target.Session.DebuggeeExitCode is { } exitCode)
				PrintDebugMessage("> " + target.Name + " has exited with code " + exitCode + " (0x" + exitCode.ToString("x") + ").\n");
			var (wasCurrent, wasLast) = focus.Remove(target);
			if (wasLast) {
				DebuggingEnded(target);
			} else {
				SD.MainThread.InvokeAsyncAndForget(() => {
					PrintDebugMessage("> Debugging of " + target.Name + " stopped.\n");
					if (target.Session.EnableEditAndContinue)
						HotReloadService.DisposeCurrentSession();
					var breakpoints = target.Breakpoints.Keys.ToArray();
					target.Breakpoints.Clear();
					foreach (var bookmark in breakpoints)
						UpdateHealth(bookmark);
					if (wasCurrent)
						ShowCurrentTarget();
					else
						TargetsChanged?.Invoke();
				});
			}
			target.CompleteEnd();
		}

		/// <summary>
		/// Brings the window with the program's own output to the front: the Terminal for one that runs there, or else the Debug
		/// output, where also the reason is when it could not be started.
		/// </summary>
		/// <param name="activate">Whether the window gets the keyboard, as for the input of a program that starts.</param>
		static void ShowOutputOf(DebugTarget target, bool activate)
		{
			if (target is { Session.TerminalLauncher: not null, Failure: null } && SD.Workbench.GetPad(TerminalPadClass) is { } terminal)
				terminal.BringPadToFront(activate);
			else if (activate)
				ActivateDebugCategory();
			else
				ShowDebugCategory();
		}

		const string TerminalPadClass = "OpenDevelop.Terminal.TerminalPad";

		/// <summary>The last program ended.</summary>
		/// <param name="target">The program; null when it never came to a session.</param>
		void DebuggingEnded(DebugTarget target = null)
		{
			ReleaseDeviceSession();
			SD.MainThread.InvokeAsyncAndForget(() => {
				// Another project of the same run was started meanwhile: the debugging goes on.
				if (StartupRun.IsActive && focus.Current != null) {
					ShowCurrentTarget();
					return;
				}
				// Clear the paused-line highlight: the session is over, so leaving the marker (as
				// happened before) made a dead session look like it was still stopped at a line.
				RemoveCurrentLineMarker();
				ActiveStatementReadOnly.Clear();
				ClearBreakpointCandidates(null);
				ShowNoSourceMessage(null);
				OnDebugStopped(EventArgs.Empty);
				TargetsChanged?.Invoke();
				RefreshPads();
				// Make sure the reason is visible. If the adapter/debuggee died unexpectedly its
				// stderr was already routed here via OutputReceived; surface the channel so the
				// user sees it instead of the session silently vanishing.
				// The Terminal, which another layout than Debug may not show, is opened again: its program's last words are there.
				PrintDebugMessage("> Debugging stopped.\n");
				// The change back to the first layout has given the keyboard to the document that had it.
				ShowOutputOf(target, activate: false);
			});
		}

		void StopTarget(DebugTarget target) => StopTarget(target, detach: false);

		void StopTarget(DebugTarget target, bool detach)
		{
			target.StopRequested = true;
			if (target.HasEnded)
				return;
			if (detach)
				target.Session.Detach();
			else
				target.Session.Stop();
			// DapSession.Stop() tears the session down via CleanupSession(), which never raises
			// Exited (Exited only fires from the DAP "terminated"/"exited" events or the adapter
			// process exiting) - an explicit user stop would otherwise skip SessionExited entirely
			// and leave the workbench stuck on the "Debug" layout, since
			// BaseDebuggerService.OnDebugStopped (called from SessionExited) is what switches back
			// to "Default". Reuse SessionExited so the explicit stop path gets the same main-thread
			// cleanup (layout switch, line-marker removal, pad refresh, session removal).
			SessionExited(target);
		}

		public override void ShowAttachDialog()
		{
			// A WPF process picker (the WinForms AttachToProcessForm is not built in this
			// configuration). Attaching is otherwise available via od.debug.attach / Attach(Process).
			var window = new AttachToProcessWindow();
			var mainWindow = SD.Workbench?.MainWindow;
			if (mainWindow != null && mainWindow != window)
				window.Owner = mainWindow;
			if (window.ShowDialog() != true || window.SelectedProcessId is not int processId)
				return;
			try {
				// Re-open by id (the picker keeps only metadata) and dispose it once Attach has read it.
				using (var process = Process.GetProcessById(processId))
					Attach(process);
			} catch (ArgumentException) {
				SD.MessageService.ShowMessage("${res:Debugger.Attach.ProcessEnded}");
			}
		}

		/// <summary>
		/// The adapter resumes the thread itself, after it has registered for the runtime's start-up, so
		/// nothing at startup is lost.
		/// </summary>
		public override void AttachToStoppedProcess(Process existingProcess, int resumeThreadId)
		{
			if (!AnnounceStart())
				return;
			AttachWithOptionsAsync(existingProcess.Id, new System.Text.Json.Nodes.JsonObject { ["resumeThreadId"] = resumeThreadId }, null).FireAndForget();
		}

		/// <summary>Also beside programs that are being debugged already.</summary>
		public override void Attach(Process existingProcess)
		{
			if (Targets.Any(t => t.ProcessId == existingProcess.Id)) {
				SD.MessageService.ShowMessage(errorDebugging);
				return;
			}
			if (focus.Current == null)
				OnDebugStarting(EventArgs.Empty);
			AttachAsync(existingProcess.Id).FireAndForget();
		}

		/// <summary>
		/// Debugs an app the iOS Simulator started stopped (simctl launch --wait-for-debugger): the
		/// adapter registers for its runtime start-up, then lets the process continue.
		/// </summary>
		/// <returns>False when a session is already running; the caller then owns the stopped app.</returns>
		public bool StartIosSimulatorDebugging(int processId, string debuggerLibraryDirectory, string containerTempDirectory, Action startAgain)
		{
			if (!AnnounceStart())
				return false;
			var attachOptions = new System.Text.Json.Nodes.JsonObject {
				["debuggerLibraryDirectory"] = debuggerLibraryDirectory,
				["continueStoppedProcess"] = true
			};
			var adapterEnvironment = new[] {
				new KeyValuePair<string, string>("TMPDIR", containerTempDirectory.EndsWith("/", StringComparison.Ordinal) ? containerTempDirectory : containerTempDirectory + "/")
			};
			AttachWithOptionsAsync(processId, attachOptions, adapterEnvironment, startAgain).FireAndForget();
			return true;
		}

		/// <summary>Attaches the IDE to the DAP adapter inside an app on an Android or iOS device.</summary>
		/// <param name="startAgain">Builds and starts the app once more, for Restart; called on the main thread.</param>
		public bool StartDeviceDebugging(Debugger.AddIn.IDeviceDebugSession deviceSession, Action startAgain)
		{
			ArgumentNullException.ThrowIfNull(deviceSession);
			if (deviceSessionInUse != null || !AnnounceStart()) return false;
			deviceSessionInUse = deviceSession;
			AttachDeviceAsync(deviceSession, startAgain).FireAndForget();
			return true;
		}

		async Task AttachDeviceAsync(Debugger.AddIn.IDeviceDebugSession deviceSession, Action startAgain)
		{
			DapSession session = null;
			DebugTarget target = null;
			try {
				PrintDebugMessage("> Connecting to " + deviceSession.Platform + " debug adapter...\n");
				using (var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(20))) {
					while (true) {
						session = CreateSession();
						try {
							await session.StartRemoteAsync("127.0.0.1", deviceSession.HostPort, new System.Text.Json.Nodes.JsonObject {
								["processId"] = 0, ["justMyCode"] = session.JustMyCode, ["sessionToken"] = deviceSession.Token
							}, timeout.Token).ConfigureAwait(false);
							break;
						} catch (Exception ex) when (ex is System.IO.IOException or System.Net.Sockets.SocketException or ObjectDisposedException) {
							session.Stop();
							await Task.Delay(200, timeout.Token).ConfigureAwait(false);
						}
					}
				}
				target = AddTarget(session, deviceSession.Platform);
				target.StartAgain = startAgain;
				// The other programs of the run may go on without it.
				target.Completion.ContinueWith(_ => ReleaseDeviceSession(), TaskScheduler.Default).FireAndForget();
				if (!session.IsRunning) throw new IOException("The " + deviceSession.Platform + " debug adapter disconnected during startup.");
				await SyncAllBreakpointsBeforeLaunchAsync(target).ConfigureAwait(false);
				await SendExceptionSettingsAsync(session).ConfigureAwait(false);
				await session.ConfigurationDoneAsync().ConfigureAwait(false);
				PrintDebugMessage("> Connected to " + deviceSession.Platform + " debug adapter.\n");
			} catch (Exception ex) {
				if (EndedWhileStarting(target, ex)) return;
				PrintDebugMessage("ERROR: " + deviceSession.Platform + " debugging could not start: " + ex.Message + "\n");
				if (target == null) {
					session?.Stop();
					ReleaseDeviceSession();
				}
				SessionFailed(target, ex);
			}
		}

		/// <summary>
		/// Debugs a program where a command runs the adapter, such as in a container, also beside programs that are being debugged
		/// already. Fails with the reason when it does not come to run.
		/// </summary>
		async Task StartElsewhereAsync(DotNetDebugRequest request)
		{
			ArgumentNullException.ThrowIfNull(request);
			SD.MainThread.VerifyAccess();
			request.Validate();
			WorkspaceTrust.ThrowIfDenied(TrustCapability.RunProgram);
			if (focus.Current == null)
				OnDebugStarting(EventArgs.Empty);
			DebugTarget target = null;
			try {
				PrintDebugMessage("> Starting debug adapter for " + request.Name + "...\n");
				bool breakAtBeginning = BreakAtBeginning;
				BreakAtBeginning = false;
				var session = CreateSession();
				session.EnableEditAndContinue = TryStartHotReloadElsewhere(request.ProjectPath);
				session.ToolEnvironment = request.ToolEnvironment;
				target = AddTarget(session, request.Name);
				await session.StartElsewhereAsync(request.Executable, request.AdapterCommand, request.DotNetHost, request.Program,
					request.ProgramArguments, request.WorkingDirectory, request.Environment, breakAtBeginning).ConfigureAwait(false);
				await SyncAllBreakpointsBeforeLaunchAsync(target).ConfigureAwait(false);
				await SendExceptionSettingsAsync(session).ConfigureAwait(false);
				await session.ConfigurationDoneAsync().ConfigureAwait(false);
				PrintDebugMessage("> Debugging: " + request.Name + "\n");
			} catch (Exception ex) {
				// Stopped by the user while it was starting: not a failure to tell about.
				if (EndedWhileStarting(target, ex))
					return;
				PrintDebugMessage("ERROR: " + request.Name + " could not be debugged: " + ex.Message + "\n");
				SessionFailed(target, ex);
				throw new InvalidOperationException(ex.Message, ex);
			}
		}

		/// <summary>
		/// Reads the program's own source paths once the modules it loads have settled, at first and whenever it loads more. A breakpoint
		/// sent under this machine's path bound to nothing in a project whose folder was not known, so they are sent again.
		/// </summary>
		void FollowElsewhereSources(DebugTarget target)
		{
			int generation = 0;
			target.Session.ModulesChanged += async () => {
				int current = Interlocked.Increment(ref generation);
				await Task.Delay(ModulesSettleTime).ConfigureAwait(false);
				if (current != Volatile.Read(ref generation) || target.HasEnded)
					return;
				try {
					if (await target.Session.MustResendBreakpointsAsync().ConfigureAwait(false))
						await SyncAllBreakpointsBeforeLaunchAsync(target).ConfigureAwait(false);
				} catch (Exception ex) {
					if (!target.HasEnded)
						LoggingService.Warn("The source paths of " + target.Name + " could not be read", ex);
				}
			};
		}

		static readonly TimeSpan ModulesSettleTime = TimeSpan.FromMilliseconds(200);

		static Task<(string Folder, string Version)> PrepareAdapterForLinuxAsync(string architecture)
		{
			string adapter = DapSession.FindAdapter() ?? throw new FileNotFoundException("SharpDbg.Cli.dll was not found beside the debugger add-in.");
			string root = Path.Combine(SD.PropertyService.ConfigDirectory, "LinuxDebugAdapter");
			return Task.Run(() => LinuxAdapterFiles.Prepare(adapter, architecture, root));
		}

		/// <summary>
		/// Attaches to a program where a command runs the adapter, such as in a running container. Stop leaves the program running.
		/// Fails with the reason when the program does not answer.
		/// </summary>
		async Task AttachElsewhereAsync(DotNetAttachRequest request)
		{
			ArgumentNullException.ThrowIfNull(request);
			SD.MainThread.VerifyAccess();
			request.Validate();
			WorkspaceTrust.ThrowIfDenied(TrustCapability.RunProgram);
			if (focus.Current == null)
				OnDebugStarting(EventArgs.Empty);
			DebugTarget target = null;
			try {
				PrintDebugMessage("> Attaching to " + request.Name + "...\n");
				var session = CreateSession();
				var projects = SD.ProjectService?.CurrentSolution?.Projects.Select(p => p.FileName.ToString()).ToList() ?? new List<string>();
				session.ElsewhereSources = new ElsewhereSourceMap(projects);
				// Hot Reload follows one program.
				var outputs = !HotReloadService.IsEnabled || Targets.Count > 0 ? null : SD.ProjectService?.CurrentSolution?.Projects
					.Select(p => (Project: p, Output: p.OutputAssemblyFullPath?.ToString())).Where(p => !string.IsNullOrEmpty(p.Output)).ToList();
				target = AddTarget(session, request.Name);
				FollowElsewhereSources(target);
				var (hotReloadProject, hotReloadOutput) = await FindHotReloadProjectElsewhereAsync(request, outputs).ConfigureAwait(false);
				if (target.StopRequested)
					return;
				session.EnableEditAndContinue = hotReloadProject != null;
				session.ToolEnvironment = request.ToolEnvironment;
				await session.AttachElsewhereAsync(request.Executable, request.AdapterCommand, request.ProcessId).ConfigureAwait(false);
				await SyncAllBreakpointsBeforeLaunchAsync(target).ConfigureAwait(false);
				await SendExceptionSettingsAsync(session).ConfigureAwait(false);
				await session.ConfigurationDoneAsync().ConfigureAwait(false);
				await session.WaitForAttachedProgramAsync().ConfigureAwait(false);
				if (hotReloadProject != null)
					await StartAttachedHotReloadAsync(hotReloadProject, hotReloadOutput, target).ConfigureAwait(false);
				PrintDebugMessage("> Attached to " + request.Name + ". Stop leaves it running.\n");
			} catch (Exception ex) {
				if (EndedWhileStarting(target, ex))
					return;
				PrintDebugMessage("ERROR: " + request.Name + " could not be attached to: " + ex.Message + "\n");
				SessionFailed(target, ex);
				throw new InvalidOperationException(ex.Message, ex);
			}
		}

		/// <summary>The project whose build the program is, when edits can be applied to it; otherwise says why not. Never fails the attach.</summary>
		async Task<(IProject Project, string Output)> FindHotReloadProjectElsewhereAsync(DotNetAttachRequest request, List<(IProject Project, string Output)> outputs)
		{
			if (outputs == null)
				return default;
			string reason;
			try {
				var program = await ElsewhereProgram.ReadAsync(ChildProcessStarter.Current, request.Executable, request.Arguments, request.ProcessId,
					toolEnvironment: request.ToolEnvironment).ConfigureAwait(false);
				// The output of a program is its executable; the assembly is beside it.
				var assemblies = outputs.Select(o => (o.Project, Output: HotReloadLaunchBaseline.ManagedModuleFor(o.Output) ?? o.Output)).ToList();
				if (program.FindOutput(assemblies.Select(a => a.Output), out reason) is { } output) {
					var project = assemblies.First(a => a.Output == output).Project;
					reason = await SD.MainThread.InvokeAsync(() => new CSharpApplicationHotReloadAdapter().CanHandle(
						new HotReloadLaunchContext(project, withDebugger: true), out string refusal) ? null : refusal);
					if (reason == null)
						return (project, output);
				}
			} catch (Exception ex) {
				AddInLog.Log.Info("Hot Reload: the attached program's state could not be read: " + ex);
				reason = "the program's state there could not be read (" + ex.Message.TrimEnd('.') + ").";
			}
			PrintDebugMessage("> No Hot Reload: " + reason + "\n");
			return default;
		}

		static async Task StartAttachedHotReloadAsync(IProject project, string modulePath, DebugTarget target)
		{
			var adapter = new CSharpApplicationHotReloadAdapter();
			var session = new CSharpHotReloadSession(adapter, adapter.GetCapabilities(new HotReloadLaunchContext(project, withDebugger: true)));
			if (await HotReloadService.StartAttachedSessionAsync(session, project, modulePath, target.Completion).ConfigureAwait(false))
				PrintDebugMessage("> Hot Reload enabled for " + project.Name + ".\n");
			else
				await session.DisposeAsync().ConfigureAwait(false);
		}

		/// <summary>
		/// Starts Hot Reload for a program that runs elsewhere from this machine's build of <paramref name="projectPath"/>: the edits come
		/// from the files here, and only the debug adapter is there to apply them. A framework's own agent cannot be reached there.
		/// </summary>
		bool TryStartHotReloadElsewhere(string projectPath)
		{
			var project = projectPath == null ? null : SD.ProjectService.CurrentSolution?.Projects.FirstOrDefault(p => p.FileName == FileName.Create(projectPath));
			// Hot Reload follows one program.
			if (project?.OutputAssemblyFullPath == null || !(StartupRun.GetsHotReload(project) ?? Targets.Count == 0)
				|| HotReloadService.FindAdapter(project, withDebugger: true, out _) is not CSharpApplicationHotReloadAdapter)
				return false;
			// Never started: it names the assembly for the baseline and takes the adapter's marker.
			var launch = new ProcessStartInfo(project.OutputAssemblyFullPath);
			return HotReloadService.TryConfigureLaunch(project, launch, withDebugger: true) && ShouldEnableEditAndContinue(launch);
		}

		void ReleaseDeviceSession()
		{
			var device = System.Threading.Interlocked.Exchange(ref deviceSessionInUse, null);
			if (device != null)
				deviceReleased = ReleaseAsync();

			async Task ReleaseAsync()
			{
				try {
					await Task.Run(async () => await device.DisposeAsync().ConfigureAwait(false)).ConfigureAwait(false);
				} catch (Exception ex) {
					AddInLog.Log.Warn("The app on the " + device.Platform + " device could not be ended", ex);
				}
			}
		}

		/// <summary>
		/// Best-effort project association for attach-time Hot Reload: the process's main module must
		/// be a project output in the open solution. A process started through the shared `dotnet`
		/// host has that host as its main module and is therefore not associated here.
		/// </summary>
		static (IProject Project, string ModulePath) FindAttachedProject(int processId)
		{
			try {
				using var process = Process.GetProcessById(processId);
				var launchPath = process.MainModule?.FileName;
				if (string.IsNullOrEmpty(launchPath))
					return (null, null);
				// An apphost launch runs MyApp, while the project output (and the EnC baseline)
				// is MyApp.dll beside it.
				var modulePath = HotReloadLaunchBaseline.ManagedModuleFor(launchPath) ?? launchPath;
				var solution = SD.ProjectService?.CurrentSolution;
				if (solution == null)
					return (null, null);
				foreach (var project in solution.Projects) {
					var output = project.OutputAssemblyFullPath?.ToString();
					if (string.IsNullOrEmpty(output))
						continue;
					// The output of a program is its executable; the assembly is beside it.
					output = HotReloadLaunchBaseline.ManagedModuleFor(output) ?? output;
					if (string.Equals(Path.GetFullPath(output), Path.GetFullPath(modulePath), StringComparison.OrdinalIgnoreCase))
						return (project, modulePath);
				}
			} catch (Exception ex) when (ex is ArgumentException or InvalidOperationException
				or System.ComponentModel.Win32Exception or NotSupportedException or IOException) {
				AddInLog.Log.Info("Hot Reload: could not associate the attached process: " + ex.Message);
			}
			return (null, null);
		}

		// Kept with this exact signature: od.debug.attach reflects on it by name with one argument
		public Task AttachAsync(int processId)
		{
			if (Targets.Any(t => t.ProcessId == processId))
				throw new InvalidOperationException("Process " + processId + " is already being debugged.");
			RememberAttach(processId);
			return AttachWithOptionsAsync(processId, null, null, detachesOnStop: true);
		}

		const string LastAttachProperty = "Debugger.LastAttachedProcess";

		/// <summary>The id, name and, where it can be read, the program file of the last process attached to, for Reattach to Process.</summary>
		internal static (int Id, string Name, string Path)? LastAttach {
			get {
				var parts = (SD.PropertyService?.Get(LastAttachProperty, string.Empty) ?? string.Empty).Split('\n');
				if (parts.Length < 3 || parts[1].Length == 0 || !int.TryParse(parts[0], out int id))
					return null;
				return (id, parts[1], parts[2].Length > 0 ? parts[2] : null);
			}
		}

		static void RememberAttach(int processId)
		{
			try {
				using var process = Process.GetProcessById(processId);
				SD.PropertyService?.Set(LastAttachProperty, processId + "\n" + process.ProcessName + "\n" + MainModuleOf(process));
			} catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) {
				// It has ended already: the attach fails on its own
			}
		}

		static string MainModuleOf(Process process)
		{
			try {
				return process.MainModule?.FileName;
			} catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) {
				return null;
			}
		}

		/// <summary>
		/// The running processes that Reattach to Process may mean, as Visual Studio finds them: the very process when it still runs,
		/// otherwise those with its name (and program file, where both are known), but neither the IDE nor those being debugged.
		/// Programs run by the dotnet host all share its name: then there may be several.
		/// </summary>
		internal IReadOnlyList<int> FindReattachCandidates()
		{
			if (LastAttach is not { } last)
				return Array.Empty<int>();
			int self = Environment.ProcessId;
			bool Fits(Process process)
			{
				if (process.Id == self || Targets.Any(t => t.ProcessId == process.Id) || process.HasExited)
					return false;
				string path = MainModuleOf(process);
				return string.Equals(process.ProcessName, last.Name, StringComparison.OrdinalIgnoreCase)
					&& (last.Path == null || path == null || string.Equals(path, last.Path, StringComparison.OrdinalIgnoreCase));
			}
			try {
				using var same = Process.GetProcessById(last.Id);
				if (Fits(same))
					return new[] { last.Id };
			} catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) {
				// Gone: look for it by name
			}
			var found = new List<int>();
			foreach (var process in Process.GetProcessesByName(last.Name)) {
				using (process) {
					try {
						if (Fits(process))
							found.Add(process.Id);
					} catch (InvalidOperationException) {
						// It ended meanwhile
					}
				}
			}
			return found;
		}

		/// <summary>
		/// Debug &gt; Reattach to Process: attaches again to the process last attached to, or to the one that has taken its place
		/// (same name and program); the Attach dialog when there are several, a message when there is none.
		/// </summary>
		public void Reattach()
		{
			if (LastAttach is not { } last) {
				ShowAttachDialog();
				return;
			}
			var candidates = FindReattachCandidates();
			if (candidates.Count == 0) {
				SD.MessageService.ShowMessage(StringParser.Parse("${res:MainWindow.Windows.Debug.Reattach.NotRunning}", new StringTagPair("Name", last.Name)));
				return;
			}
			if (candidates.Count > 1) {
				ShowAttachDialog();
				return;
			}
			if (focus.Current == null)
				OnDebugStarting(EventArgs.Empty);
			AttachAsync(candidates[0]).FireAndForget();
		}

		/// <param name="detachesOnStop">For a program that somebody else started: Stop lets it go on. One that the IDE started in order to debug it ends.</param>
		async Task AttachWithOptionsAsync(int processId, System.Text.Json.Nodes.JsonObject attachOptions,
			IEnumerable<KeyValuePair<string, string>> adapterEnvironment, Action startAgain = null, bool detachesOnStop = false)
		{
			DebugTarget target = null;
			try {
				PrintDebugMessage("> Attaching to process " + processId + "...\n");
				var attachHotReload = FindAttachedProject(processId);
				bool enableAttachHotReload = attachHotReload.Project != null
					&& HotReloadService.IsEnabled
					&& new CSharpApplicationHotReloadAdapter().CanHandle(
						new HotReloadLaunchContext(attachHotReload.Project, withDebugger: true), out _);
				// Hot Reload follows one program.
				enableAttachHotReload &= Targets.Count == 0;
				var session = CreateSession();
				session.EnableEditAndContinue = enableAttachHotReload;
				session.DetachesOnStop = detachesOnStop;
				target = AddTarget(session, attachHotReload.Project?.Name ?? GetProcessName(processId));
				target.StartAgain = startAgain;
				// An app that waits for the debugger has no runtime yet that could answer
				if (enableAttachHotReload && attachOptions?["continueStoppedProcess"] == null && !await AcceptsEditsAsync(processId).ConfigureAwait(false)) {
					session.EnableEditAndContinue = enableAttachHotReload = false;
					PrintDebugMessage("> No Hot Reload: " + ElsewhereProgram.NotStartedForEdits + "\n");
				}

				await session.StartAsync(null, null, false, null, DapLaunchMode.AttachToProcess, default, null, false, processId,
					attachOptions: attachOptions, adapterEnvironment: adapterEnvironment).ConfigureAwait(false);
				await SyncAllBreakpointsBeforeLaunchAsync(target);
				await SendExceptionSettingsAsync(session).ConfigureAwait(false);
				await session.ConfigurationDoneAsync().ConfigureAwait(false);
				if (enableAttachHotReload)
					await StartAttachedHotReloadAsync(attachHotReload.Project, attachHotReload.ModulePath, target).ConfigureAwait(false);
				PrintDebugMessage("> Attached to process " + processId + "\n");
			} catch (Exception ex) {
				if (EndedWhileStarting(target, ex))
					return;
				PrintDebugMessage("ERROR: " + (ex is DapSession.DapStartFailedException ? ex.Message : ex) + "\n");
				SessionFailed(target, ex);
			}
		}

		/// <summary>Whether a program on this machine was started for changed code, as far as its runtime tells: true when it does not answer.</summary>
		static async Task<bool> AcceptsEditsAsync(int processId)
		{
			try {
				var client = new Microsoft.Diagnostics.NETCore.Client.DiagnosticsClient(processId);
				var environment = await Task.Run(client.GetProcessEnvironment).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
				return ElsewhereProgram.AreEditsAllowed(environment.GetValueOrDefault("DOTNET_MODIFIABLE_ASSEMBLIES"));
			} catch (Exception ex) when (ex is TimeoutException or IOException or InvalidOperationException or UnauthorizedAccessException
				or Microsoft.Diagnostics.NETCore.Client.DiagnosticsClientException) {
				AddInLog.Log.Info("Hot Reload: the attached program's environment could not be read: " + ex.Message);
				return true;
			}
		}

		/// <summary>
		/// Debug &gt; Save Dump As: writes a dump of the current program, with its heap, through the runtime's diagnostic port (the runtime
		/// writes it, so it works on every operating system it runs on, while the program is stopped too). Debug Memory Dump opens it.
		/// </summary>
		public async Task SaveDumpAsync(string path)
		{
			if (CurrentTarget is not { ProcessId: int processId, HasEnded: false } target || target.IsNoDebug)
				throw new InvalidOperationException("No program is being debugged.");
			PrintDebugMessage("> Saving a dump of " + target.Name + " to " + path + "...\n");
			await new Microsoft.Diagnostics.NETCore.Client.DiagnosticsClient(processId)
				.WriteDumpAsync(Microsoft.Diagnostics.NETCore.Client.DumpType.WithHeap, path, logDumpGeneration: false, default).ConfigureAwait(false);
			PrintDebugMessage("> Saved the dump (" + (new FileInfo(path).Length / (1024 * 1024)) + " MB).\n");
		}

		/// <summary>Debugs a dump: its session stops at the thread with the exception, and nothing in it can run.</summary>
		public async Task OpenDumpAsync(string path)
		{
			DebugTarget target = null;
			try {
				if (focus.Current == null)
					OnDebugStarting(EventArgs.Empty);
				PrintDebugMessage("> Opening dump " + path + "...\n");
				var session = CreateSession();
				var solution = SD.ProjectService?.CurrentSolution;
				session.DumpModuleFolders = (solution?.Projects.Select(p => p.OutputAssemblyFullPath?.ToString()) ?? [])
					.Append(path).Where(file => !string.IsNullOrEmpty(file)).Select(Path.GetDirectoryName).Distinct().ToList();
				target = AddTarget(session, Path.GetFileName(path));
				await session.StartAsync(path, null, false, null, DapLaunchMode.OpenDump).ConfigureAwait(false);
				await session.ConfigurationDoneAsync().ConfigureAwait(false);
			} catch (Exception ex) {
				if (EndedWhileStarting(target, ex))
					return;
				PrintDebugMessage("ERROR: " + ex.Message + "\n");
				SessionFailed(target, ex);
			}
		}

		static string GetProcessName(int processId)
		{
			try {
				using var process = Process.GetProcessById(processId);
				return process.ProcessName;
			} catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) {
				return processId.ToString(System.Globalization.CultureInfo.InvariantCulture);
			}
		}

		/// <summary>Debug &gt; Detach: stops debugging every program and lets them all go on, also those that the IDE started.</summary>
		public override void Detach()
		{
			var debugged = Targets.Where(t => !t.IsNoDebug).ToArray();
			if (debugged.Length == 0) {
				SD.MessageService.ShowMessage(errorNotDebugging, "${res:XML.MainMenu.DebugMenu.Detach}");
				return;
			}
			foreach (var target in debugged)
				StopTarget(target, detach: true);
		}

		public override void StartWithoutDebugging(ProcessStartInfo processStartInfo)
		{
			if (IsDebugging && !StartupRun.IsStarting) {
				HotReloadService.EndSessionOf(processStartInfo);
				SD.MessageService.ShowMessage(errorDebugging);
				return;
			}
			// As SharpDevelop did: start the program and forget it. No debug session, so the
			// workbench never enters the debugging state for a program the user did not ask to
			// debug, and closing the program leaves nothing behind to tear down.
			LastProcessStartedWithoutDebugging = null;
			// The lowest launch point, as in StartAsync: a caller may have forgotten to ask.
			if (!WorkspaceTrust.Demand(TrustCapability.RunProgram)) {
				HotReloadService.EndSessionOf(processStartInfo);
				SD.MessageService.ShowWarning(WorkspaceTrust.DescribeDenial(TrustCapability.RunProgram));
				return;
			}
			try {
				string program = processStartInfo.FileName;
				var start = CreateStartWithoutDebuggingInfo(processStartInfo);
				if (!start.UseShellExecute && SD.GetService<IProgramProcessStarter>() is { } starter) {
					var started = starter.Start(CreateProgramStart(start));
					HotReloadService.EndSessionWith(processStartInfo, started.Exit);
					StartupRun.Track(started);
					return;
				}
				if (start.UseShellExecute && ShellOpener.Registered is { } opener && Uri.TryCreate(start.FileName, UriKind.Absolute, out var url) && !url.IsFile) {
					opener.OpenLink(start.FileName);
					return;
				}
				// Off Windows a program gets no console window of its own: without this its output went to the IDE's own, which nobody sees.
				if (!OperatingSystem.IsWindows() && !start.UseShellExecute && !start.CreateNoWindow && !start.RedirectStandardOutput
					&& DebuggingOptions.Instance.RunConsoleProgramsInTerminal && ManagedAssemblyOf(program) is var assembly && IsConsoleProgram(assembly)
					&& SD.GetService<ICSharpCode.SharpDevelop.Gui.ITerminalHost>() is { } terminal) {
					StartInTerminalAsync(terminal, CreateTerminalRequest(start, Path.GetFileNameWithoutExtension(assembly)), processStartInfo).FireAndForget();
					return;
				}
				// A test has nobody to press the key.
				if (OperatingSystem.IsWindows() && !TestMode.IsActive && !start.UseShellExecute && !start.CreateNoWindow && IsConsoleProgram(program))
					start = KeepConsoleOpen(start);
				LastProcessStartedWithoutDebugging = Process.Start(start);
				// Null when the shell opened something in a program that ran already
				if (LastProcessStartedWithoutDebugging != null)
					HotReloadService.EndSessionWith(processStartInfo, LastProcessStartedWithoutDebugging);
				StartupRun.Track(LastProcessStartedWithoutDebugging);
			} catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException || ex is FileNotFoundException) {
				HotReloadService.EndSessionOf(processStartInfo);
				SD.MessageService.ShowErrorFormatted("${res:FileBasedApp.RunError}", processStartInfo.FileName, ex.Message);
			}
		}

		async Task StartInTerminalAsync(ICSharpCode.SharpDevelop.Gui.ITerminalHost terminal, ICSharpCode.SharpDevelop.Gui.TerminalLaunchRequest request,
			ProcessStartInfo launch)
		{
			try {
				if (await terminal.StartProgramAsync(request) is not { } processId) {
					HotReloadService.EndSessionOf(launch);
					return;
				}
				var process = Process.GetProcessById(processId);
				LastProcessStartedWithoutDebugging = process;
				HotReloadService.EndSessionWith(launch, process);
				StartupRun.Track(process);
			} catch (ArgumentException) {
				// It has ended already.
				HotReloadService.EndSessionOf(launch);
			} catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException || ex is IOException) {
				HotReloadService.EndSessionOf(launch);
				SD.MessageService.ShowErrorFormatted("${res:FileBasedApp.RunError}", request.Executable, ex.Message);
			}
		}

		/// <summary>The same start in a new tab of the Terminal window, named after the program. The terminal has the IDE's environment, so only what differs is passed.</summary>
		public static ICSharpCode.SharpDevelop.Gui.TerminalLaunchRequest CreateTerminalRequest(ProcessStartInfo start, string name)
		{
			var program = CreateProgramStart(start);
			return new() {
				Executable = program.Executable,
				Arguments = program.Arguments,
				WorkingDirectory = program.WorkingDirectory,
				Environment = DapSession.TerminalEnvironment(start.Environment, Environment.GetEnvironmentVariables()),
				Title = name,
				SessionKey = "program:" + Guid.NewGuid().ToString("N")
			};
		}

		/// <summary>
		/// The program Run Without Debugging started last. The IDE does not track it; this is only
		/// for DevFlow callers (od.debug.run-without-debugging), which need to see it exit.
		/// Null when a registered <see cref="IProgramProcessStarter"/> started it.
		/// </summary>
		public Process LastProcessStartedWithoutDebugging { get; private set; }

		/// <summary>
		/// The same start in the Windows command prompt, which waits for a key before its window closes, as in Visual Studio.
		/// Program and arguments come from variables that are expanded only after the command line was read, so that
		/// characters such as &amp; and % in them mean nothing to the command prompt.
		/// </summary>
		public static ProcessStartInfo KeepConsoleOpen(ProcessStartInfo start)
		{
			// The command prompt cannot stay in a network folder: the program would run in another one.
			string folder = string.IsNullOrEmpty(start.WorkingDirectory) ? Environment.CurrentDirectory : start.WorkingDirectory;
			if (folder.StartsWith(@"\\", StringComparison.Ordinal))
				return start;
			string arguments = start.ArgumentList.Count > 0 ? ProcessRunner.ArgumentArrayToCommandLine(start.ArgumentList.ToArray()) : start.Arguments;
			var result = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe")) {
				Arguments = "/d /v:on /s /c \"\"!OD_PROGRAM!\"" + (string.IsNullOrEmpty(arguments) ? "" : " !OD_ARGUMENTS!") + " & echo. & pause\"",
				WorkingDirectory = start.WorkingDirectory,
				UseShellExecute = false
			};
			result.Environment.Clear();
			foreach (var pair in start.Environment)
				result.Environment[pair.Key] = pair.Value;
			result.Environment["OD_PROGRAM"] = start.FileName;
			result.Environment["OD_ARGUMENTS"] = arguments;
			return result;
		}

		/// <summary>The same start for a registered <see cref="IProgramProcessStarter"/>; nothing is redirected, the program's output is its own.</summary>
		public static ProgramProcessStart CreateProgramStart(ProcessStartInfo start)
		{
			// Only one of the two can be set (Process refuses both).
			bool isList = start.ArgumentList.Count > 0;
			return new ProgramProcessStart {
				Executable = start.FileName,
				// Windows reads the first word of a command line by other rules than its arguments, so give it one.
				Arguments = isList ? start.ArgumentList.ToArray() : ProcessRunner.CommandLineToArgumentArray("program " + start.Arguments).Skip(1).ToArray(),
				WindowsArguments = isList ? null : start.Arguments,
				WorkingDirectory = start.WorkingDirectory,
				Environment = start.Environment,
				CreateNoWindow = start.CreateNoWindow
			};
		}

		/// <summary>
		/// A project's start info names its output assembly, which for an SDK-style project is the
		/// managed .dll. Run the apphost beside it when there is one (what `dotnet run` runs), or
		/// else the .dll under a dotnet host: the project SDK's root when DotNetStartBehavior chose
		/// one (DOTNET_ROOT in the start info), otherwise the host the IDE runs on.
		/// A program file is started with UseShellExecute false so the launch profile's environment
		/// reaches it; anything else (a StartAction.StartURL project's URL) goes to the shell, which
		/// is what opens it in the browser.
		/// </summary>
		public static ProcessStartInfo CreateStartWithoutDebuggingInfo(ProcessStartInfo processStartInfo)
			=> DotNetStartBehavior.CreateRunStartInfo(processStartInfo);

		public override void Stop()
		{
			if (!IsDebugging) {
				SD.MessageService.ShowMessage(errorNotDebugging, "${res:XML.MainMenu.DebugMenu.Stop}");
				return;
			}
			var targets = Targets;
			foreach (var target in targets)
				target.StopRequested = true;
			if (targets.Count == 1) {
				StopTarget(targets[0]);
				return;
			}
			// Each waits for its adapter's answer: not one after the other.
			Task.WaitAll(targets.Select(target => Task.Run(() => target.Session.Stop())).ToArray());
			foreach (var target in targets)
				SessionExited(target);
		}

		public override void Break()
		{
			CurrentSession?.Break();
		}

		/// <summary>
		/// Break All Processes (Tools &gt; Options &gt; Debugging, on by default): when one program being debugged stops, the others
		/// are paused too, and Continue runs them all on. A step goes on in its own program alone.
		/// </summary>
		void PauseOthers(DebugTarget stopped)
		{
			if (!DebuggingOptions.Instance.BreakAllProcesses)
				return;
			foreach (var other in Targets.Where(t => t != stopped && !t.IsNoDebug && !t.HasEnded && t.Session.IsRunning && !t.Session.IsPaused && !t.BreakAllRequested)) {
				other.BreakAllRequested = true;
				other.Session.Break();
			}
		}

		public override void Continue()
		{
			if (!ApplyPendingHotReloadBeforeResume())
				return;
			var current = CurrentTarget;
			// Those that stood still for it run on with it
			var others = Targets.Where(t => t != current && t.PausedWithOthers && !t.HasEnded && t.Session.IsPaused).ToArray();
			var next = focus.Continuing(others);
			current?.Session.Continue();
			foreach (var other in others) {
				other.PausedWithOthers = false;
				other.Session.Continue();
			}
			if (next != null)
				ShowCurrentTarget();
		}

		public override void StepInto()
		{
			if (!ApplyPendingHotReloadBeforeResume())
				return;
			focus.Stepping();
			CurrentSession?.StepInto(ICSharpCode.SharpDevelop.Gui.Pads.DisassemblyPadViewModel.IsInUse);
		}

		/// <summary>The calls Step Into Specific offers. Edits are applied first, as they can change the statement's calls.</summary>
		internal async Task<IReadOnlyList<DapStepInTarget>> GetStepInTargetsAsync()
		{
			if (!ApplyPendingHotReloadBeforeResume() || CurrentSession is not { } session)
				return null;
			return await session.GetStepInTargetsAsync().ConfigureAwait(false);
		}

		/// <summary>Steps into a call of <see cref="GetStepInTargetsAsync"/>.</summary>
		internal void StepInto(DapStepInTarget target)
		{
			focus.Stepping();
			CurrentSession?.StepInto(target.Id);
		}

		public override void StepOver()
		{
			if (!ApplyPendingHotReloadBeforeResume())
				return;
			focus.Stepping();
			CurrentSession?.StepOver(ICSharpCode.SharpDevelop.Gui.Pads.DisassemblyPadViewModel.IsInUse);
		}

		public override void StepOut()
		{
			if (!ApplyPendingHotReloadBeforeResume())
				return;
			focus.Stepping();
			CurrentSession?.StepOut();
		}

		/// <summary>
		/// Visual Studio applies pending Hot Reload edits when the debugger resumes (Continue,
		/// Step, Set Next Statement). The same gesture here: produce one code delta, apply it
		/// through SharpDbg, and stop the resume only when the edit cannot be applied.
		/// </summary>
		bool ApplyPendingHotReloadBeforeResume()
		{
			var result = HotReloadService.ApplyPendingChangesBeforeResume();
			if (result is null)
				return true;
			if (result.Outcome is HotReloadOutcome.NoChanges or HotReloadOutcome.Applied or HotReloadOutcome.Degraded)
				return true;

			HotReloadOutput.Write("C#", result.Message);
			// Only an edit the user can resolve (rude edit or compilation error) may keep the
			// debuggee stopped. Availability and apply failures continue with the old code.
			var blocking = result.Outcome is HotReloadOutcome.RestartRequired or HotReloadOutcome.BuildRequired;
			if (blocking)
				SD.MainThread.InvokeAsyncAndForget(() => SD.MessageService.ShowWarning(result.Message));
			return !blocking;
		}

		/// <summary>Waits for the answer. The IDE's own commands use <see cref="SetInstructionPointerAsync"/>, which does not.</summary>
		public override bool SetInstructionPointer(string filename, int line, int column, bool dryRun)
			=> SetInstructionPointerAsync(filename, line, column, dryRun).GetAwaiter().GetResult();

		internal Task<bool> SetInstructionPointerAsync(string filename, int line, int column, bool dryRun)
		{
			if (CurrentSession == null) return Task.FromResult(false);
			int? targetColumn = column > 0 ? column : (int?)null;
			// On the thread pool, where there is no synchronization context to return to: a caller of the method above blocks its thread.
			return Task.Run(async () => {
				if (!dryRun && !ApplyPendingHotReloadBeforeResume())
					return false;
				return dryRun
					? await CanSetNextStatementAsync(filename, line, targetColumn).ConfigureAwait(false)
					: await SetNextStatementAsync(filename, line, targetColumn).ConfigureAwait(false);
			});
		}

		/// <summary>Whether "Set Next Statement" has a target on the given line (used for the menu's dry run).</summary>
		public async Task<bool> CanSetNextStatementAsync(string file, int line, int? column = null)
		{
			if (CurrentSession == null) return false;
			var targets = await CurrentSession.GetGotoTargetsAsync(file, line, column).ConfigureAwait(false);
			return targets.Count > 0;
		}

		public override void ToggleBreakpointAt(ITextEditor editor, int lineNumber)
		{
			if (editor == null)
				throw new ArgumentNullException("editor");

			if (!SD.BookmarkManager.RemoveBookmarkAt(editor.FileName, lineNumber, b => b is BreakpointBookmark)) {
				if (!BreakpointUtil.CheckCanSetBreakpoint(editor, lineNumber)) return;
				SD.BookmarkManager.AddMark(new BreakpointBookmark(), editor.Document, lineNumber);
			}
			BreakpointsOfLineChanged(editor, lineNumber);
		}

		/// <summary>
		/// Toggles the breakpoint of the statement the position is in. The first statement of a line keeps the plain
		/// line breakpoint; a later one (or a lambda body) gets a column breakpoint of its own.
		/// </summary>
		public override void ToggleBreakpointAt(ITextEditor editor, int lineNumber, int column)
		{
			// The command's key, with the focus in the Disassembly window: the breakpoint is for the instruction selected there.
			if (ICSharpCode.SharpDevelop.Gui.Pads.DisassemblyPadViewModel.IsInUse) {
				ICSharpCode.SharpDevelop.Gui.Pads.DisassemblyPadViewModel.Instance.ToggleBreakpointAsync().FireAndForget();
				return;
			}
			if (editor == null)
				throw new ArgumentNullException("editor");
			string fileName = editor.FileName != null ? editor.FileName.ToString() : null;
			if (!BreakpointStatementLocator.SupportsColumnBreakpoints(fileName)) {
				ToggleBreakpointAt(editor, lineNumber);
				return;
			}

			// A breakpoint whose line was emptied later can still be removed
			if (!SD.BookmarkManager.GetBookmarks(editor.FileName).Any(b => b is BreakpointBookmark && b.LineNumber == lineNumber)
			    && !BreakpointUtil.CheckCanSetBreakpoint(editor, lineNumber)) {
				return;
			}

			var document = editor.Document;
			var fromText = BreakpointStatementLocator.FromLineText(document.GetText(document.GetLineByNumber(lineNumber)), column);
			var target = GetTargetForFile(editor.FileName);
			if (target == null || target.RefusesBreakpointLocations) {
				ToggleStatementBreakpoint(editor, lineNumber, fromText);
				return;
			}
			// The adapter knows the real statements of the line, lambda bodies included
			ToggleStatementBreakpointFromAdapterAsync(target, editor, fileName, lineNumber, column, fromText).FireAndForget();
		}

		async Task ToggleStatementBreakpointFromAdapterAsync(DebugTarget target, ITextEditor editor, string fileName, int lineNumber, int column, BreakpointStatement fromText)
		{
			BreakpointStatement statement = fromText;
			var locations = await GetBreakpointLocationsOrNullAsync(target, fileName, lineNumber).ConfigureAwait(false);
			if (locations != null) {
				statement = BreakpointStatementLocator.FromAdapterLocations(
					locations.Select(l => (l.Line, l.Column, l.EndLine, l.EndColumn)), lineNumber, column) ?? fromText;
			}
			SD.MainThread.InvokeAsyncAndForget(() => {
				if (lineNumber <= editor.Document.LineCount) ToggleStatementBreakpoint(editor, lineNumber, statement);
			});
		}

		/// <summary>The program whose adapter bound a breakpoint of the file, and so has loaded its module; else the current one.</summary>
		static DebugTarget GetTargetForFile(FileName fileName)
		{
			var current = CurrentTarget;
			return current == null || HasBound(current, fileName) ? current : Targets.FirstOrDefault(t => HasBound(t, fileName)) ?? current;
		}

		static bool HasBound(DebugTarget target, FileName fileName)
			=> target.Breakpoints.Any(b => b.Value.Verified && b.Key.FileName == fileName);

		/// <summary>The positions the adapter offers on a line, or null when it does not answer such requests.</summary>
		async Task<IReadOnlyList<DapBreakpointLocation>> GetBreakpointLocationsOrNullAsync(DebugTarget target, string fileName, int lineNumber)
		{
			if (target.RefusesBreakpointLocations) return null;
			try {
				return await target.Session.GetBreakpointLocationsAsync(fileName, lineNumber, lineNumber).ConfigureAwait(false);
			} catch (Exception ex) {
				if (target.Session.IsRunning) target.RefusesBreakpointLocations = true;
				AddInLog.Log.Info("breakpointLocations is not available: " + ex.Message);
				return null;
			}
		}

		void ToggleStatementBreakpoint(ITextEditor editor, int lineNumber, BreakpointStatement statement)
		{
			var onLine = SD.BookmarkManager.GetBookmarks(editor.FileName).OfType<BreakpointBookmark>().Where(b => b.LineNumber == lineNumber).ToList();
			// A column breakpoint is this statement's when it starts inside it: the adapter may have moved it off the requested column
			BreakpointBookmark existing = onLine.FirstOrDefault(b => b.IsColumnBreakpoint
				&& (statement.EndColumn > 0 && !statement.IsFirst ? b.ColumnNumber >= statement.Column && b.ColumnNumber < statement.EndColumn : b.ColumnNumber == statement.Column));
			if (existing == null && statement.IsFirst) {
				existing = onLine.FirstOrDefault(b => !b.IsColumnBreakpoint);
			}

			if (existing != null) {
				SD.BookmarkManager.RemoveMark(existing);
			} else if (statement.IsFirst) {
				SD.BookmarkManager.AddMark(new BreakpointBookmark(), editor.Document, lineNumber);
			} else {
				SD.BookmarkManager.AddMark(new BreakpointBookmark(editor.FileName, new ICSharpCode.AvalonEdit.Document.TextLocation(lineNumber, statement.Column)) { IsColumnBreakpoint = true });
			}
			BreakpointsOfLineChanged(editor, lineNumber);
		}

		void BreakpointsOfLineChanged(ITextEditor editor, int lineNumber)
		{
			BreakpointsChanged(editor.FileName, lineNumber);
		}

		/// <summary>
		/// To be called after the breakpoints of a line were added, removed or changed outside
		/// <see cref="ToggleBreakpointAt(ITextEditor, int)"/>: redraws the line's breakpoints and updates a running session.
		/// </summary>
		public static void BreakpointsChanged(FileName fileName, int lineNumber)
		{
			if (fileName == null) return;
			BreakpointBookmark.RefreshMarkers(fileName, lineNumber);
			var debugger = SD.Debugger as WindowsDebugger;
			if (debugger != null && debugger.IsDebugging) {
				debugger.SyncBreakpointsForFileAsync(fileName.ToString()).FireAndForget();
			}
		}

		/// <summary>
		/// Takes over what the adapter says about a breakpoint: whether it is bound and, for a column breakpoint, the
		/// statement it was bound to, which may start elsewhere than the requested column.
		/// </summary>
		static void ApplyVerification(DebugTarget target, BreakpointBookmark bookmark, DapBreakpointVerification verification)
		{
			target.Breakpoints[bookmark] = verification;
			UpdateHealth(bookmark);
			if (!verification.Verified || !bookmark.IsColumnBreakpoint || verification.Line <= 0 || verification.Column <= 0)
				return;

			int oldLine = bookmark.LineNumber;
			if (verification.Line != oldLine || verification.Column != bookmark.ColumnNumber) {
				bool taken = SD.BookmarkManager.GetBookmarks(bookmark.FileName).OfType<BreakpointBookmark>()
					.Any(b => b != bookmark && b.IsColumnBreakpoint && b.LineNumber == verification.Line && b.ColumnNumber == verification.Column);
				if (taken) {
					// Two requests bound to one statement: keep the breakpoint that is already there
					SD.BookmarkManager.RemoveMark(bookmark);
					BreakpointBookmark.RefreshMarkers(bookmark.FileName, oldLine);
					return;
				}
				bookmark.Location = new ICSharpCode.AvalonEdit.Document.TextLocation(verification.Line, verification.Column);
			}
			bookmark.SetResolvedEnd(verification.EndLine, verification.EndColumn);
			BreakpointBookmark.RefreshMarkers(bookmark.FileName, oldLine);
			if (verification.Line != oldLine) BreakpointBookmark.RefreshMarkers(bookmark.FileName, verification.Line);
		}

		/// <summary>A temporary breakpoint goes once it has stopped the program.</summary>
		void RemoveTemporaryBreakpoints(DebugTarget target, IReadOnlyList<int> hitIds)
		{
			if (target.HasEnded) return;
			var hit = target.Breakpoints.Where(b => b.Key.IsTemporary && b.Value.Id is { } id && hitIds.Contains(id)).Select(b => b.Key).ToList();
			foreach (var bookmark in hit)
				bookmark.Remove();
		}

		/// <summary>A breakpoint is bound when one of the programs has bound it: most are in the code of one only.</summary>
		static void UpdateHealth(BreakpointBookmark bookmark)
			=> bookmark.IsHealthy = IsBound(bookmark);

		/// <summary>Whether a running program has answered that it stops at the breakpoint. IsHealthy is also true before any answer.</summary>
		internal static bool IsBound(BreakpointBookmark bookmark)
			=> Targets.Any(t => t.Breakpoints.TryGetValue(bookmark, out var said) && said.Verified);

		void SessionBreakpointChanged(DebugTarget target, DapBreakpointVerification verification)
		{
			if (verification.Id == null) return;
			SD.MainThread.InvokeAsyncAndForget(() => {
				if (target.HasEnded) return;
				// A method of the name can turn up in a module loaded later.
				if (target.FunctionBreakpointIds.TryGetValue(verification.Id.Value, out var function)) {
					ApplyVerification(function, verification);
					return;
				}
				var bookmark = target.Breakpoints.FirstOrDefault(b => b.Value.Id == verification.Id).Key;
				if (bookmark != null) {
					ApplyVerification(target, bookmark, verification);
					// Bound now: its module is loaded, so the adapter can tell the line's other statements
					if (bookmark.FileName != null) RefreshBreakpointCandidatesAsync(target, bookmark.FileName).FireAndForget();
				}
			});
		}

		#region Breakpoint candidates
		// While a session runs, a line that has a breakpoint shows the other positions the adapter offers on it
		readonly List<(ICSharpCode.SharpDevelop.Editor.Bookmarks.IBookmarkMargin Margin, FileName File, BreakpointCandidateBookmark Candidate)> breakpointCandidates
			= new List<(ICSharpCode.SharpDevelop.Editor.Bookmarks.IBookmarkMargin, FileName, BreakpointCandidateBookmark)>();
		int breakpointCandidateGeneration;
		const int MaxCandidateLines = 50;

		void ClearBreakpointCandidates(FileName fileName)
		{
			SD.MainThread.VerifyAccess();
			foreach (var entry in breakpointCandidates.Where(c => fileName == null || c.File == fileName).ToList()) {
				entry.Margin.Bookmarks.Remove(entry.Candidate);
				entry.Candidate.Document = null;
				breakpointCandidates.Remove(entry);
			}
		}

		async Task RefreshBreakpointCandidatesAsync(DebugTarget target, FileName fileName)
		{
			if (!BreakpointStatementLocator.SupportsColumnBreakpoints(fileName.ToString()) || target.RefusesBreakpointLocations) {
				return;
			}
			// Breakpoints bind one by one when a module loads: ask once they have settled
			int generation = System.Threading.Interlocked.Increment(ref breakpointCandidateGeneration);
			await Task.Delay(200).ConfigureAwait(false);
			if (generation != breakpointCandidateGeneration) return;

			var lines = SD.MainThread.InvokeIfRequired(() => SD.BookmarkManager.GetBookmarks(fileName).OfType<BreakpointBookmark>()
				.Where(b => b.Document != null).Select(b => b.LineNumber).Distinct().Take(MaxCandidateLines).ToList());
			var offered = new Dictionary<int, IReadOnlyList<DapBreakpointLocation>>();
			foreach (int line in lines) {
				var locations = await GetBreakpointLocationsOrNullAsync(target, fileName.ToString(), line).ConfigureAwait(false);
				if (locations == null) break;
				offered[line] = locations;
			}

			SD.MainThread.InvokeAsyncAndForget(() => {
				if (generation != breakpointCandidateGeneration || target.HasEnded) return;
				ClearBreakpointCandidates(fileName);
				foreach (var pair in offered) {
					int line = pair.Key;
					var breakpoints = SD.BookmarkManager.GetBookmarks(fileName).OfType<BreakpointBookmark>().Where(b => b.LineNumber == line && b.Document != null).ToList();
					var columns = pair.Value.Where(l => l.Line == line && l.Column > 0).Select(l => l.Column).Distinct().OrderBy(c => c).ToList();
					if (breakpoints.Count == 0 || columns.Count < 2) continue;
					var document = breakpoints[0].Document;
					var margin = document.GetService(typeof(ICSharpCode.SharpDevelop.Editor.Bookmarks.IBookmarkMargin)) as ICSharpCode.SharpDevelop.Editor.Bookmarks.IBookmarkMargin;
					if (margin == null) continue;
					foreach (int column in columns) {
						bool isFirst = column == columns[0];
						bool taken = isFirst
							? breakpoints.Any(b => !b.IsColumnBreakpoint || b.ColumnNumber == column)
							: breakpoints.Any(b => b.IsColumnBreakpoint && b.ColumnNumber == column);
						if (taken) continue;
						var candidate = new BreakpointCandidateBookmark(new ICSharpCode.AvalonEdit.Document.TextLocation(line, column), isFirst,
							c => SetBreakpointCandidate(fileName, c));
						candidate.Document = document;
						breakpointCandidates.Add((margin, fileName, candidate));
						margin.Bookmarks.Add(candidate);
					}
				}
			});
		}

		void SetBreakpointCandidate(FileName fileName, BreakpointCandidateBookmark candidate)
		{
			var document = candidate.Document;
			int line = candidate.LineNumber;
			if (document == null) return;
			if (candidate.IsFirstOfLine) {
				SD.BookmarkManager.AddMark(new BreakpointBookmark(), document, line);
			} else {
				SD.BookmarkManager.AddMark(new BreakpointBookmark(fileName, new ICSharpCode.AvalonEdit.Document.TextLocation(line, candidate.ColumnNumber)) { IsColumnBreakpoint = true });
			}
			BreakpointsChanged(fileName, line);
		}
		#endregion

		async Task SyncAllBreakpointsBeforeLaunchAsync(DebugTarget target)
		{
			// This runs on a background thread (StartAsync's caller never touches the UI thread),
			// but BookmarkManager.Bookmarks is UI-thread-affinitized - unlike
			// SyncBreakpointsForFileAsync below (which already guards its own Bookmarks access
			// the same way), this direct access threw "The calling thread cannot access this
			// object because a different thread owns it." on every debug start that had any
			// breakpoints set.
			var byFile = SD.MainThread.InvokeIfRequired(() => SD.BookmarkManager.Bookmarks
				.OfType<BreakpointBookmark>()
				.Where(b => b.FileName != null)
				.GroupBy(b => b.FileName.ToString(), StringComparer.OrdinalIgnoreCase)
				.ToList());

			foreach (var group in byFile) {
				await SyncBreakpointsForFileAsync(target, group.Key).ConfigureAwait(false);
			}
			await SyncFunctionBreakpointsAsync(target).ConfigureAwait(false);
		}

		/// <summary>Sends the function breakpoints to every program being debugged.</summary>
		internal Task SyncFunctionBreakpointsAsync()
			=> Task.WhenAll(Targets.Where(t => !t.IsNoDebug && t.Session.IsRunning).Select(SyncFunctionBreakpointsAsync));

		async Task SyncFunctionBreakpointsAsync(DebugTarget target)
		{
			var breakpoints = SD.MainThread.InvokeIfRequired(() => {
				FunctionBreakpoints.EnsureLoaded();
				return FunctionBreakpoints.All.Where(b => b.IsEnabled).ToList();
			});
			if (breakpoints.Count == 0 && !target.SentFunctionBreakpoints)
				return;
			target.SentFunctionBreakpoints = breakpoints.Count > 0;
			IReadOnlyList<DapBreakpointVerification> verified;
			if (target.Session.Capabilities.SupportsFunctionBreakpoints) {
				verified = await target.Session.SetFunctionBreakpointsAsync(breakpoints.Select(b => (b.FunctionName, b.Condition)).ToList()).ConfigureAwait(false);
			} else {
				string unsupported = StringParser.Parse("${res:MainWindow.Windows.Debug.FunctionBreakpointsUnsupported}");
				verified = breakpoints.Select(_ => new DapBreakpointVerification { Verified = false, Message = unsupported }).ToList();
			}
			SD.MainThread.InvokeAsyncAndForget(() => {
				if (target.HasEnded) return;
				target.FunctionBreakpointIds.Clear();
				for (int i = 0; i < breakpoints.Count; i++) {
					var match = i < verified.Count ? verified[i] : null;
					if (match?.Id is int id)
						target.FunctionBreakpointIds[id] = breakpoints[i];
					// With several programs, the last answer decides.
					ApplyVerification(breakpoints[i], match);
				}
			});
		}

		static void ApplyVerification(FunctionBreakpoint breakpoint, DapBreakpointVerification verification)
		{
			breakpoint.IsHealthy = verification == null || verification.Verified;
			breakpoint.StatementText = verification == null || verification.Verified ? null : verification.Message;
		}

		/// <summary>Sends the breakpoints of a file to every program: a file can belong to several, such as a shared library's.</summary>
		internal Task SyncBreakpointsForFileAsync(string fileName)
			=> Task.WhenAll(Targets.Where(t => !t.IsNoDebug && t.Session.IsRunning).Select(t => SyncBreakpointsForFileAsync(t, fileName)));

		async Task SyncBreakpointsForFileAsync(DebugTarget target, string fileName)
		{
			var bookmarks = SD.MainThread.InvokeIfRequired(() =>
				SD.BookmarkManager.Bookmarks
					.OfType<BreakpointBookmark>()
					.Where(b => b.FileName != null && string.Equals(b.FileName.ToString(), fileName, StringComparison.OrdinalIgnoreCase) && b.IsEnabled)
					.ToList());

			// b.LineNumber resolves through a TextAnchor into the (UI-thread-affinitized)
			// TextDocument - same class of bug as the Bookmarks access above, just one property
			// access further down: LINQ's Select/ToList here are evaluated on whatever thread
			// calls .ToList(), not inside the InvokeIfRequired lambda that only protected the
			// Bookmarks collection access itself.
			var requested = SD.MainThread.InvokeIfRequired(() =>
				bookmarks.Select(b => new DapSourceBreakpoint {
					Line = b.LineNumber, Column = b.IsColumnBreakpoint ? b.ColumnNumber : 0,
					Condition = b.Condition, HitCondition = b.HitCondition, LogMessage = b.LogMessage, Snapshot = b.TakesSnapshot,
					Filter = b.Filter, Key = b.EnsureKey(), WaitFor = b.WaitForBreakpoint?.EnsureKey(),
					SnapshotLimit = b.SnapshotLimit, SnapshotExpressions = b.SnapshotExpressionList
				}).ToList());
			if (requested.Count > 0 && !target.Session.RunsElsewhere)
				await ProvideDecompiledSymbolsAsync(target.Session, fileName).ConfigureAwait(false);
			var verified = await target.Session.SetBreakpointsAsync(fileName, requested).ConfigureAwait(false);

			SD.MainThread.InvokeAsyncAndForget(() => {
				if (target.HasEnded) return;
				foreach (var old in target.Breakpoints.Keys.Where(b => b.FileName == null || string.Equals(b.FileName.ToString(), fileName, StringComparison.OrdinalIgnoreCase)).ToList())
					target.Breakpoints.Remove(old);
				// The answer lists the breakpoints in the order they were sent. Several can share a line now, so a line
				// identifies one only when the adapter answered with a different number of them.
				bool inOrder = verified.Count == bookmarks.Count;
				for (int i = 0; i < bookmarks.Count; i++) {
					var bookmark = bookmarks[i];
					var match = inOrder ? verified[i] : verified.FirstOrDefault(v => v.Line == bookmark.LineNumber);
					if (match == null) {
						bookmark.IsHealthy = true;
					} else {
						ApplyVerification(target, bookmark, match);
					}
				}
				// Of several programs, only one that has bound a breakpoint here knows the file's statements.
				if (Targets.Count == 1 || HasBound(target, FileName.Create(fileName)))
					RefreshBreakpointCandidatesAsync(target, FileName.Create(fileName)).FireAndForget();
			});
		}

		/// <summary>
		/// A breakpoint in a file the decompiler wrote binds only once its module has the symbols that name the file, and nothing asks for
		/// them before the program stops in that module: hand them over with the breakpoint.
		/// </summary>
		static async Task ProvideDecompiledSymbolsAsync(DapSession session, string fileName)
		{
			var provider = FindDecompiledSymbolProvider();
			if (provider == null)
				return;
			try {
				var progress = new Progress<string>(message => PrintDebugMessage("> " + message + "\n"));
				if (await provider.GetSymbolsOfSourceAsync(fileName, progress, System.Threading.CancellationToken.None).ConfigureAwait(false) is not { } symbols)
					return;
				await session.LoadSymbolsAsync(symbols.Mvid, symbols.PdbPath).ConfigureAwait(false);
			} catch (Exception ex) {
				AddInLog.Log.Warn("Debugger: could not provide the symbols of " + fileName, ex);
			}
		}

		public event EventHandler Initialize;

		public void InitializeService()
		{
			if (Initialize != null) {
				Initialize(this, null);
			}
		}

		public static async Task<DapEvaluateResult> EvaluateAsync(string expression, string context = "watch")
		{
			if (CurrentSession == null) {
				throw new InvalidOperationException("Debugger is not running");
			}
			int? frameId = CurrentStackFrame != null ? CurrentStackFrame.Id : (int?)null;
			return await CurrentSession.EvaluateAsync(expression, frameId, context).ConfigureAwait(false);
		}

		/// <summary>
		/// The frame whose source file and position give the language service a context to resolve
		/// completion in. The current frame when it has real source; otherwise (an opened external or
		/// decompiled frame) the nearest user-code frame among its callers, so dot-completion in the
		/// Eval console keeps working there. Null when the stack has no user-code frame.
		/// </summary>
		public static async Task<DapStackFrameInfo> GetCompletionContextFrameAsync()
		{
			var current = CurrentStackFrame;
			if (current != null && !current.IsExternalCode && current.DecompiledSource == null && !string.IsNullOrEmpty(current.FilePath))
				return current;

			var session = CurrentSession;
			var thread = CurrentThread;
			if (session == null || thread == null || !session.IsPaused)
				return null;
			var frames = await session.GetStackFramesAsync(thread.Id).ConfigureAwait(true);
			int start = current != null ? Math.Max(0, frames.ToList().FindIndex(f => f.Id == current.Id)) : 0;
			return frames.Skip(start).FirstOrDefault(f => !f.IsExternalCode && !string.IsNullOrEmpty(f.FilePath));
		}

		/// <summary>
		/// Makes <paramref name="thread"/> the one the windows show and the steps go on in. Shows <paramref name="frame"/>, or without
		/// one the innermost frame that has source.
		/// </summary>
		public static async Task SwitchToThreadAsync(DapThreadInfo thread, DapStackFrameInfo frame = null)
		{
			var session = CurrentSession;
			if (session is not { IsPaused: true })
				return;
			var opened = frame;
			if (frame == null) {
				var frames = await session.GetStackFramesAsync(thread.Id).ConfigureAwait(true);
				if (!ReferenceEquals(session, CurrentSession) || !session.IsPaused)
					return;
				opened = frames.FirstOrDefault(f => !f.IsExternalCode && IsInUsersSource(f));
				frame = opened ?? frames.FirstOrDefault();
			}
			CurrentThread = thread;
			session.SelectThread(thread.Id);
			if (opened != null) {
				await OpenFrameAsync(opened).ConfigureAwait(true);
				return;
			}
			// Nothing but framework code: no need to decompile it before the user asks to see it.
			CurrentStackFrame = frame;
			session.ActiveFrameId = frame?.Id ?? 0;
			RefreshPads();
		}

		/// <summary>Outcome of <see cref="OpenFrameAsync"/>.</summary>
		public sealed class OpenFrameResult
		{
			public DapStackFrameInfo Frame { get; set; }
			/// <summary>True when the frame had no source and was resolved through the adapter.</summary>
			public bool Resolved { get; set; }
			/// <summary>The decompiled document that was opened (an ilspy:// name); null for a real source file.</summary>
			public string DecompiledDocument { get; set; }
		}

		/// <summary>
		/// Makes <paramref name="frame"/> the active frame and shows its code: the source file when
		/// it has one, otherwise the decompiled type (the frame is resolved through the adapter and
		/// opened by the <see cref="IDecompiledSourceNavigator"/>). Shared by the call-stack
		/// double-click and the DevFlow test action. doc/technotes/debugging.md.
		/// </summary>
		public static async Task<OpenFrameResult> OpenFrameAsync(DapStackFrameInfo frame)
		{
			var result = new OpenFrameResult { Frame = frame };
			var session = CurrentSession;
			if (session == null || frame == null)
				return result;
			ShowNoSourceMessage(null);
			await UseSourceLinkAsync(session, frame).ConfigureAwait(true);

			if (frame.DecompiledSource == null && ((!HasSourceFile(frame) && !frame.IsResolved) || IsDecompiledPath(frame.FilePath))) {
				try {
					frame = await session.ResolveStackFrameAsync(frame).ConfigureAwait(true);
					// Its module may have got the original symbols by this.
					await UseSourceLinkAsync(session, frame).ConfigureAwait(true);
					result.Frame = frame;
					result.Resolved = true;
				} catch (Exception ex) {
					// Still make the frame active (Locals/Watch can evaluate in it); there is just no code to show.
					AddInLog.Log.Warn("Debugger: could not resolve stack frame " + frame.Id, ex);
				}
			}

			CurrentStackFrame = frame;
			session.ActiveFrameId = frame.Id;

			// The file the decompiler wrote for the debugger comes first: breakpoints and the current statement are in it. A decompiled
			// frame can also carry the adapter's virtual "decompiled/..." path, which only the decompiler's own view can show.
			if (HasSourceFile(frame)) {
				Instance.JumpToCurrentLine();
			} else if (frame.DecompiledSource != null) {
				var navigator = AddInTree.BuildItems<IDecompiledSourceNavigator>(IDecompiledSourceNavigator.AddInTreePath, null, false).FirstOrDefault();
				if (navigator != null) {
					try {
						result.DecompiledDocument = await navigator.NavigateAsync(
							frame.DecompiledSource.AssemblyPath, frame.DecompiledSource.TypeFullName,
							frame.MethodToken, frame.ILOffset).ConfigureAwait(true);
					} catch (Exception ex) {
						AddInLog.Log.Warn("Debugger: could not show decompiled code of " + frame.Name, ex);
					}
				}
			}
			// The adapter names no assembly then, so nobody can show the code; a click that does nothing would look like a defect.
			if (!HasSourceFile(frame) && result.DecompiledDocument == null && frame.MethodToken != 0) {
				if (FindDecompiledSymbolProvider() == null)
					ShowNoSourceMessage(StringParser.Parse("${res:MainWindow.Windows.Debug.CallStack.DecompiledSymbolsOff}"));
				else if (!session.RunsElsewhere) // nothing is decompiled for a program on another machine
					ShowNoSourceMessage(StringParser.Parse("${res:MainWindow.Windows.Debug.CallStack.NotDecompiled}",
						new StringTagPair("Category", StringParser.Parse("${res:MainWindow.Windows.OutputWindow.DebugCategory}"))));
			}
			RefreshPads();
			return result;
		}

		static string noSourceMessage;

		/// <summary>Says in the status bar why a frame has no code; null takes it back, unless something else is shown by now.</summary>
		static void ShowNoSourceMessage(string message)
		{
			if (message != null)
				SD.StatusBar.SetMessage(message, highlighted: true);
			else if (noSourceMessage != null && SD.StatusBar.CurrentMessage == noSourceMessage)
				SD.StatusBar.SetMessage("${res:MainWindow.StatusBar.ReadyMessage}");
			noSourceMessage = message;
		}

		public void JumpToCurrentLine()
		{
			// Never open the adapter's virtual "decompiled/..." path as a file (modal error dialog).
			if (!HasSourceFile(CurrentStackFrame))
				return;

			SD.Workbench.MainWindow.Activate();
			RemoveCurrentLineMarker();
			JumpToCurrentLine(CurrentStackFrame.FilePath, CurrentStackFrame.Line, CurrentStackFrame.Column,
				CurrentStackFrame.EndLine > 0 ? CurrentStackFrame.EndLine : CurrentStackFrame.Line,
				CurrentStackFrame.EndColumn);
		}

		public override void HandleToolTipRequest(ToolTipRequestEventArgs e)
		{
			// ValueNode asks a stopped session outside this debugger (Node, a browser, Python) when that is the one shown.
			bool external = ExternalDebugSessions.BrowserFocused && ExternalDebugSessions.Current is { IsPaused: true } and IExternalDebugInspection;
			if (!external && (CurrentSession is not { IsPaused: true } || CurrentStackFrame == null))
				return;
			if (!e.InDocument)
				return;

			int offset = e.Editor.Document.PositionToOffset(e.LogicalPosition.Line, e.LogicalPosition.Column);
			// No NRefactory/Roslyn semantic resolution here (batch 3 territory) - just evaluate the
			// identifier text under the cursor as a raw DAP expression. Works for simple locals/
			// fields/properties; member-chain expressions ("a.b.c") are not resolved this way.
			string word = e.Editor.Document.GetWordAt(offset);
			if (string.IsNullOrEmpty(word))
				return;

			e.SetAsyncToolTip(async cancellationToken => {
				var node = new Debugger.AddIn.TreeModel.ValueNode(null, word, word);
				if (!await node.Evaluated.ConfigureAwait(true) || cancellationToken.IsCancellationRequested || node.ErrorMessage != null)
					return null;
				// Not a value, such as a type or a method: the language service knows what it is.
				if (node.EvaluationFailed && string.IsNullOrEmpty(node.Type) || external && node.Type == "function")
					return null;
				return new Debugger.AddIn.Tooltips.DebuggerTooltipControl(node) {
					PinTarget = e.Editor.FileName == null ? null : (e.Editor.FileName.ToString(), e.LogicalPosition.Line, word),
				};
			});
		}

		public override void RemoveCurrentLineMarker()
		{
			CurrentLineBookmark.Remove();
		}

		public override void JumpToCurrentLine(string sourceFullFilename, int startLine, int startColumn, int endLine, int endColumn)
		{
			if (string.IsNullOrEmpty(sourceFullFilename))
				return;
			// Stepping into a file that is not open shows it in the preview tab, so a debugging session does not
			// leave a tab behind for every file it passed through.
			IViewContent viewContent = SD.FileService.OpenFileInPreview(FileName.Create(sourceFullFilename));
			if (viewContent != null) {
				IPositionable positionable = viewContent.GetService<IPositionable>();
				if (positionable != null) {
					positionable.JumpTo(startLine, startColumn);
				}
			}
			CurrentLineBookmark.SetPosition(viewContent, startLine, startColumn, endLine, endColumn);
			ActiveStatementReadOnly.ApplyToActiveView();
		}
	}
}
