using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>What F5 does with one project when several startup projects are configured.</summary>
	public enum StartupAction
	{
		None,
		Start,
		StartWithoutDebugging
	}

	/// <summary>One project of a multiple-startup-projects configuration.</summary>
	public sealed record StartupEntry(IProject Project, StartupAction Action);

	/// <summary>One project of a startup run together with whether it is started under the debugger.</summary>
	public sealed record StartupStep(IProject Project, bool WithDebugging);

	/// <summary>
	/// Plans and tracks one start of several startup projects (Visual Studio "Multiple startup projects").
	/// Every project that asks for it is debugged, each with a session of its own, next to those that run without the debugger.
	/// </summary>
	public static class StartupRun
	{
		/// <summary>
		/// What to start, in the order of the entries. Entries with <see cref="StartupAction.None"/> are skipped.
		/// <paramref name="forceWithoutDebugging"/> (Ctrl+F5) runs everything without the debugger.
		/// </summary>
		public static IReadOnlyList<StartupStep> Plan(IEnumerable<StartupEntry> entries, bool forceWithoutDebugging)
		{
			return entries.Where(entry => entry.Action != StartupAction.None)
				.Select(entry => new StartupStep(entry.Project, entry.Action == StartupAction.Start && !forceWithoutDebugging)).ToList();
		}

		/// <summary>
		/// The project of a run that gets Hot Reload, of which there is one session: the first debugged one that supports it,
		/// else the first that does. Null when none does.
		/// </summary>
		public static IProject ChooseHotReloadProject(IReadOnlyList<StartupStep> steps, Func<StartupStep, bool> supportsHotReload)
			=> steps.OrderByDescending(step => step.WithDebugging).FirstOrDefault(supportsHotReload)?.Project;

		/// <summary>One start of several projects.</summary>
		sealed class Run
		{
			public int PageDebuggerTaken;
			public int Joined;
			public IProject HotReloadProject;
		}

		static Run currentRun;

		// Flows into what the start of a project does later (an extension's launcher, a device build), and into nothing else:
		// only these may add a program to those being debugged.
		static readonly AsyncLocal<Run> starting = new AsyncLocal<Run>();

		/// <summary>
		/// Whether the caller starts a project of the current run. The debugger service then adds the program to those it debugs
		/// instead of refusing a second one.
		/// </summary>
		public static bool IsStarting => starting.Value is { } run && ReferenceEquals(run, Volatile.Read(ref currentRun));

		/// <summary>Called by the debugger service when it adds a program to those it debugs, for which it raises no <c>DebugStarting</c>.</summary>
		public static void NoteJoined()
		{
			if (starting.Value is { } run)
				Interlocked.Increment(ref run.Joined);
		}

		/// <summary>How many programs of the run the caller belongs to joined a debugged one.</summary>
		public static int JoinedCount => starting.Value is { } run ? Volatile.Read(ref run.Joined) : 0;

		/// <summary>
		/// The IDE debugs one page at a time. True for the first project of a run that wants to debug its page, and always outside a run.
		/// </summary>
		public static bool TryTakePageDebugger()
			=> !IsStarting || Interlocked.Exchange(ref starting.Value.PageDebuggerTaken, 1) == 0;

		static readonly object gate = new object();
		static readonly List<TrackedProgram> processes = new List<TrackedProgram>();

		sealed record TrackedProgram(IDisposable Program, Func<bool> HasExited, Action KillTree);

		static bool active;

		/// <summary>True from the start of a multi-project run until it is stopped; processes started without debugging are then tracked for Stop.</summary>
		public static bool IsActive {
			get { lock (gate) return active; }
		}

		/// <summary>Ends tracking without stopping anything (a single-project start does not use the run).</summary>
		public static void End()
		{
			lock (gate) {
				active = false;
				Volatile.Write(ref currentRun, null);
			}
		}

		/// <summary>
		/// Whether <paramref name="project"/> is the one of the current run that gets Hot Reload; null outside a run. For a project an
		/// extension starts, which the IDE does not start with Hot Reload itself.
		/// </summary>
		public static bool? GetsHotReload(IProject project)
			=> Volatile.Read(ref currentRun) is { } run ? ReferenceEquals(run.HotReloadProject, project) : null;

		/// <summary>Begins a run. What is started until the result is disposed, also later on behalf of it, belongs to the run.</summary>
		/// <param name="hotReloadProject">The project of <see cref="ChooseHotReloadProject"/>.</param>
		public static IDisposable Begin(IProject hotReloadProject = null)
		{
			var run = new Run { HotReloadProject = hotReloadProject };
			lock (gate) {
				active = true;
				processes.RemoveAll(HasExited);
				Volatile.Write(ref currentRun, run);
			}
			starting.Value = run;
			return new StartingScope();
		}

		sealed class StartingScope : IDisposable
		{
			public void Dispose() => starting.Value = null;
		}

		/// <summary>Called by the debugger service for a process it started without debugging.</summary>
		public static void Track(Process process)
		{
			if (process != null)
				Track(new TrackedProgram(process, () => process.HasExited, () => process.Kill(entireProcessTree: true)));
		}

		/// <summary>As <see cref="Track(Process)"/>, for a program that an <see cref="IProgramProcessStarter"/> started.</summary>
		public static void Track(IProgramProcess program)
		{
			if (program != null)
				Track(new TrackedProgram(program, () => program.WaitForExit(0), () => program.Kill(entireProcessTree: true)));
		}

		static void Track(TrackedProgram program)
		{
			lock (gate) {
				if (active)
					processes.Add(program);
			}
		}

		public static bool HasRunningProcesses {
			get {
				lock (gate) {
					processes.RemoveAll(p => HasExited(p));
					return processes.Count > 0;
				}
			}
		}

		/// <summary>Kills every tracked process tree and ends the run. Stopping something already stopped is success.</summary>
		public static void StopAll()
		{
			TrackedProgram[] toStop;
			lock (gate) {
				toStop = processes.ToArray();
				processes.Clear();
				active = false;
				Volatile.Write(ref currentRun, null);
			}
			foreach (var p in toStop) {
				try { p.KillTree(); }
				catch (InvalidOperationException) { }
				catch (System.ComponentModel.Win32Exception) { }
				finally { p.Program.Dispose(); }
			}
		}

		static bool HasExited(TrackedProgram p)
		{
			try { return p.HasExited(); } catch (InvalidOperationException) { return true; }
		}
	}
}
