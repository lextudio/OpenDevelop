using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop.Project;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.SharpDevelop.Debugging
{
	/// <summary>
	/// The projects extensions started with <c>StartProjectSessionAsync</c>. Together they are one run: while one of them
	/// lives it is the <see cref="ExternalDebugSessions.Current">external session</see>, so that F5 does not start a second
	/// run and Stop is available, and Stop ends all of them.
	/// </summary>
	public static class ProjectSessions
	{
		static readonly object gate = new();
		static readonly List<Session> sessions = new();
		static readonly RunningSessions running = new();
		static bool solutionFollowed;

		/// <summary>Whether a session's program runs.</summary>
		public static bool HasRunning {
			get { lock (gate) return sessions.Count > 0; }
		}

		/// <summary>Starts a project as it was built. On the main thread; <paramref name="sink"/> is called on any.</summary>
		internal static async Task<IProjectSessionHandle> StartAsync(IProject project, ProjectSessionRequest request, Action<ProjectSessionEvent> sink, CancellationToken cancellationToken)
		{
			SD.MainThread.VerifyAccess();
			if (!solutionFollowed) {
				solutionFollowed = true;
				MessageBus<SolutionClosedMessageEventArgs>.Subscribers += delegate { StopAll(); };
			}
			if (project is not CompilableProject compilable || !project.IsStartable)
				throw new InvalidOperationException("The project cannot be started: " + project.FileName);
			ProcessStartInfo info;
			try {
				info = DotNetStartBehavior.CreateSessionStartInfo(compilable, request);
			} catch (ProjectStartException ex) {
				throw new InvalidOperationException(ex.Message, ex);
			}
			Session session = request.Debug ? new DebuggedSession(sink) : new ProcessSession(sink);
			Add(session);
			try {
				await session.StartAsync(info, cancellationToken);
			} catch {
				session.End(null, report: false);
				throw;
			}
			return session;
		}

		/// <summary>Ends every session. Returns without waiting for programs that take their time to end.</summary>
		public static void StopAll()
		{
			Session[] all;
			lock (gate)
				all = sessions.ToArray();
			foreach (Session session in all)
				session.StopAsync(CancellationToken.None).FireAndForget();
		}

		static void Add(Session session)
		{
			lock (gate)
				sessions.Add(session);
			// A page that is being debugged keeps the place; Stop then ends it and these sessions.
			if (ExternalDebugSessions.Current == null)
				ExternalDebugSessions.Register(running);
		}

		static void Remove(Session session)
		{
			bool last;
			lock (gate)
				last = sessions.Remove(session) && sessions.Count == 0;
			if (last)
				ExternalDebugSessions.Unregister(running);
		}

		sealed class RunningSessions : IExternalDebugSession
		{
			public bool IsPaused => false;
			public void Continue() { }
			public void StepInto() { }
			public void StepOver() { }
			public void StepOut() { }
			public void Stop() => StopAll();
		}

		abstract class Session(Action<ProjectSessionEvent> sink) : IProjectSessionHandle
		{
			int ended;

			public int ProcessId { get; protected set; }
			public bool HasExited => Volatile.Read(ref ended) != 0;

			public abstract Task StartAsync(ProcessStartInfo info, CancellationToken cancellationToken);
			public abstract Task StopAsync(CancellationToken cancellationToken);

			protected void Report(string line, bool isError)
			{
				if (!HasExited)
					sink(new ProjectSessionEvent(line, isError, false, null));
			}

			public void End(int? exitCode, bool report = true)
			{
				if (Interlocked.Exchange(ref ended, 1) != 0)
					return;
				OnEnded();
				Remove(this);
				if (report)
					sink(new ProjectSessionEvent(null, false, true, exitCode));
			}

			protected virtual void OnEnded() { }
		}

		/// <summary>A program without the debugger, which the IDE's debugger service would start and forget.</summary>
		sealed class ProcessSession(Action<ProjectSessionEvent> sink) : Session(sink)
		{
			static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);
			readonly Process process = new();
			readonly object stopGate = new();
			Task stopping;

			public override Task StartAsync(ProcessStartInfo info, CancellationToken cancellationToken)
			{
				info = DotNetStartBehavior.CreateRunStartInfo(info);
				info.RedirectStandardOutput = info.RedirectStandardError = true;
				info.CreateNoWindow = true;
				process.StartInfo = info;
				process.OutputDataReceived += (_, e) => { if (e.Data != null) Report(e.Data, false); };
				process.ErrorDataReceived += (_, e) => { if (e.Data != null) Report(e.Data, true); };
				try {
					process.Start();
				} catch (System.ComponentModel.Win32Exception ex) {
					throw new InvalidOperationException("Could not start " + info.FileName + ": " + ex.Message, ex);
				}
				ProcessId = process.Id;
				process.BeginOutputReadLine();
				process.BeginErrorReadLine();
				WaitForEndAsync().FireAndForget();
				return Task.CompletedTask;
			}

			async Task WaitForEndAsync()
			{
				// Also waits for the rest of the output.
				await process.WaitForExitAsync().ConfigureAwait(false);
				End(process.ExitCode);
			}

			/// <summary>Asks the program to end, where the system has a way to, and ends it when it does not. Only the program: what it started may have to clean up after it.</summary>
			public override Task StopAsync(CancellationToken cancellationToken)
			{
				// Asked once: a program may take a second request as an order to give up its orderly end.
				lock (stopGate)
					stopping ??= StopAsync();
				return stopping.WaitAsync(cancellationToken);
			}

			async Task StopAsync()
			{
				try {
					if (HasExited || process.HasExited)
						return;
					if (!OperatingSystem.IsWindows() && Kill(process.Id, SigTerm) == 0) {
						using var timeout = new CancellationTokenSource(StopTimeout);
						try {
							await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
							return;
						} catch (OperationCanceledException) {
						}
					}
					process.Kill();
				} catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) {
					// It ended by itself.
				}
			}

			const int SigTerm = 15;

			[DllImport("libc", EntryPoint = "kill")]
			static extern int Kill(int processId, int signal);
		}

		/// <summary>The program under the IDE's debugger. Its life is the debug session's.</summary>
		sealed class DebuggedSession(Action<ProjectSessionEvent> sink) : Session(sink)
		{
			static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(1);
			readonly TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
			Process process;

			public override async Task StartAsync(ProcessStartInfo info, CancellationToken cancellationToken)
			{
				if (SD.Debugger.IsDebugging)
					throw new InvalidOperationException("The IDE is already debugging.");
				SD.Debugger.DebugStopped += OnDebugStopped;
				BaseDebuggerService.DebuggeeOutput += Report;
				SD.Debugger.Start(info);
				// The debugger starts the program in the background, and only tells when it is ready for use.
				for (var waited = Stopwatch.StartNew(); SD.Debugger.DebuggedProcessId == null; await Task.Delay(50, cancellationToken)) {
					if (stopped.Task.IsCompleted)
						throw new InvalidOperationException("The debugger could not start the program; see the Debug output.");
					if (waited.Elapsed > StartTimeout) {
						await StopAsync(cancellationToken);
						throw new InvalidOperationException("The debugger did not start the program in time.");
					}
				}
				ProcessId = SD.Debugger.DebuggedProcessId.Value;
				try {
					process = Process.GetProcessById(ProcessId);
				} catch (ArgumentException) {
					// Over already; OnDebugStopped follows.
				}
				if (stopped.Task.IsCompleted)
					End(GetExitCode());
			}

			void OnDebugStopped(object sender, EventArgs e)
			{
				stopped.TrySetResult();
				if (ProcessId != 0)
					End(GetExitCode());
			}

			int? GetExitCode()
			{
				try {
					return process is { HasExited: true } ? process.ExitCode : null;
				} catch (InvalidOperationException) {
					return null;
				}
			}

			protected override void OnEnded()
			{
				SD.Debugger.DebugStopped -= OnDebugStopped;
				BaseDebuggerService.DebuggeeOutput -= Report;
			}

			public override async Task StopAsync(CancellationToken cancellationToken)
			{
				await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
				if (!HasExited && SD.Debugger.IsDebugging && (ProcessId == 0 || SD.Debugger.DebuggedProcessId == ProcessId))
					SD.Debugger.Stop();
			}
		}
	}
}
