using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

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
	/// Phase 1: at most one project is debugged by the managed debugger; every other project runs without it.
	/// </summary>
	public static class StartupRun
	{
		/// <summary>
		/// Orders the entries for starting. Projects that run without the debugger go first because the debugger service
		/// refuses a run-without-debugging start while it is debugging; the single debugged project (the first
		/// entry that asks for debugging) goes last. Entries with <see cref="StartupAction.None"/> are skipped.
		/// <paramref name="forceWithoutDebugging"/> (Ctrl+F5) runs everything without the debugger.
		/// </summary>
		public static IReadOnlyList<StartupStep> Plan(IEnumerable<StartupEntry> entries, bool forceWithoutDebugging)
		{
			var steps = new List<StartupStep>();
			StartupStep debugged = null;
			foreach (var entry in entries) {
				if (entry.Action == StartupAction.None)
					continue;
				bool wantsDebugging = entry.Action == StartupAction.Start && !forceWithoutDebugging;
				if (wantsDebugging && debugged == null)
					debugged = new StartupStep(entry.Project, true);
				else
					steps.Add(new StartupStep(entry.Project, false));
			}
			if (debugged != null)
				steps.Add(debugged);
			return steps;
		}

		static readonly object gate = new object();
		static readonly List<Process> processes = new List<Process>();
		static bool active;

		/// <summary>True while a multi-project run is starting; processes started without debugging are then tracked for Stop.</summary>
		public static bool IsActive {
			get { lock (gate) return active; }
		}

		/// <summary>Ends tracking without stopping anything (a single-project start does not use the run).</summary>
		public static void End()
		{
			lock (gate) active = false;
		}

		public static void Begin()
		{
			lock (gate) {
				active = true;
				processes.RemoveAll(p => p.HasExited);
			}
		}

		/// <summary>Called by the debugger service for a process it started without debugging.</summary>
		public static void Track(Process process)
		{
			if (process == null)
				return;
			lock (gate) {
				if (active)
					processes.Add(process);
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
			Process[] toStop;
			lock (gate) {
				toStop = processes.ToArray();
				processes.Clear();
				active = false;
			}
			foreach (var p in toStop) {
				try { p.Kill(entireProcessTree: true); }
				catch (InvalidOperationException) { }
				catch (System.ComponentModel.Win32Exception) { }
				finally { p.Dispose(); }
			}
		}

		static bool HasExited(Process p)
		{
			try { return p.HasExited; } catch (InvalidOperationException) { return true; }
		}
	}
}
