using System.Reflection;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class StartupRunTests
{
	// Plan never calls into a project, so an inert proxy is enough to tell projects apart.
	public class InertProject : DispatchProxy
	{
		protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => null;
	}

	static IProject Project() => DispatchProxy.Create<IProject, InertProject>();

	[Fact]
	public void Plan_SkipsNone_AndKeepsTheOrder()
	{
		IProject api = Project(), client = Project(), tools = Project(), off = Project();
		var steps = StartupRun.Plan(new[] {
			new StartupEntry(api, StartupAction.Start),
			new StartupEntry(client, StartupAction.StartWithoutDebugging),
			new StartupEntry(off, StartupAction.None),
			new StartupEntry(tools, StartupAction.Start),
		}, forceWithoutDebugging: false);

		Assert.Equal(new[] { api, client, tools }, steps.Select(s => s.Project));
		Assert.Equal(new[] { true, false, true }, steps.Select(s => s.WithDebugging));
	}

	[Fact]
	public void Plan_DebugsEveryProjectSetToStart()
	{
		var steps = StartupRun.Plan(new[] {
			new StartupEntry(Project(), StartupAction.Start),
			new StartupEntry(Project(), StartupAction.Start),
		}, forceWithoutDebugging: false);
		Assert.Equal(2, steps.Count(s => s.WithDebugging));
	}

	[Fact]
	public void Plan_CtrlF5_RunsEverythingWithoutDebugging()
	{
		var steps = StartupRun.Plan(new[] {
			new StartupEntry(Project(), StartupAction.Start),
			new StartupEntry(Project(), StartupAction.StartWithoutDebugging),
		}, forceWithoutDebugging: true);
		Assert.Equal(2, steps.Count);
		Assert.DoesNotContain(steps, s => s.WithDebugging);
	}

	[Fact]
	public void HotReloadGoesToTheFirstDebuggedProjectThatSupportsIt()
	{
		IProject plain = Project(), undebugged = Project(), debugged = Project();
		var steps = new[] { new StartupStep(undebugged, false), new StartupStep(plain, true), new StartupStep(debugged, true) };
		Assert.Same(debugged, StartupRun.ChooseHotReloadProject(steps, s => s.Project != plain));
		Assert.Same(undebugged, StartupRun.ChooseHotReloadProject(steps, s => s.Project == undebugged));
		Assert.Null(StartupRun.ChooseHotReloadProject(steps, _ => false));
	}

	[Fact]
	public void AProjectAnExtensionStarts_GetsHotReloadOnlyAsTheRunsChoice()
	{
		IProject chosen = Project(), other = Project();
		StartupRun.End();
		Assert.Null(StartupRun.GetsHotReload(chosen));
		using (StartupRun.Begin(chosen)) { }
		// Also after the start itself: a launcher may take a while.
		Assert.True(StartupRun.GetsHotReload(chosen));
		Assert.False(StartupRun.GetsHotReload(other));
		using (StartupRun.Begin()) { }
		Assert.False(StartupRun.GetsHotReload(chosen));
		StartupRun.End();
		Assert.Null(StartupRun.GetsHotReload(chosen));
	}

	[Fact]
	public async Task OnlyWhatTheRunStartsBelongsToIt()
	{
		StartupRun.End();
		Assert.False(StartupRun.IsStarting);
		Assert.True(StartupRun.TryTakePageDebugger());
		Assert.True(StartupRun.TryTakePageDebugger());

		var proceed = new TaskCompletionSource();
		async Task<bool> StartLaterAsync()
		{
			await proceed.Task.ConfigureAwait(false);
			return StartupRun.IsStarting;
		}
		Task<bool> later;
		using (StartupRun.Begin()) {
			Assert.True(StartupRun.IsStarting);
			Assert.True(StartupRun.TryTakePageDebugger());
			Assert.False(StartupRun.TryTakePageDebugger());
			StartupRun.NoteJoined();
			Assert.Equal(1, StartupRun.JoinedCount);
			later = StartLaterAsync();
		}
		Assert.False(StartupRun.IsStarting);
		Assert.True(StartupRun.IsActive);
		proceed.SetResult();
		Assert.True(await later); // an extension's launcher starts its project after a while

		// One that comes after the run was stopped, or after the next one began, does not join that.
		proceed = new TaskCompletionSource();
		using (StartupRun.Begin())
			later = StartLaterAsync();
		StartupRun.StopAll();
		using (StartupRun.Begin()) { }
		proceed.SetResult();
		Assert.False(await later);
		StartupRun.End();
	}

	[Fact]
	public void StopAll_KillsTrackedProcessesOnlyWhileRunIsActive()
	{
		StartupRun.End();
		var psi = OperatingSystem.IsWindows()
			? new System.Diagnostics.ProcessStartInfo("ping", "-n 30 127.0.0.1")
			: new System.Diagnostics.ProcessStartInfo("sleep", "30");
		psi.UseShellExecute = false;
		using var ignored = System.Diagnostics.Process.Start(psi)!;
		StartupRun.Track(ignored);
		Assert.False(StartupRun.HasRunningProcesses); // not tracked: no run active

		using var run = StartupRun.Begin();
		var tracked = System.Diagnostics.Process.Start(psi)!;
		int pid = tracked.Id;
		StartupRun.Track(tracked);
		Assert.True(StartupRun.HasRunningProcesses);
		StartupRun.StopAll();
		// StopAll disposes the process object, so observe the exit by id.
		Assert.True(SpinWait.SpinUntil(() => {
			try { using var p = System.Diagnostics.Process.GetProcessById(pid); return p.HasExited; }
			catch (ArgumentException) { return true; }
		}, 10000));
		Assert.False(StartupRun.HasRunningProcesses);
		Assert.False(StartupRun.IsActive);
		try { ignored.Kill(); } catch { }
	}

	/// <summary>A program that is no process of the operating system.</summary>
	sealed class PageProgram : ICSharpCode.SharpDevelop.IProgramProcess
	{
		readonly TaskCompletionSource<int> exit = new();
		public bool? KilledTree;
		public bool Disposed;
		public int? ProcessId => null;
		public Task<int> Exit => exit.Task;
		public bool WaitForExit(int millisecondsTimeout) => exit.Task.IsCompleted;
		public void Kill(bool entireProcessTree) { KilledTree = entireProcessTree; End(); }
		public void End() => exit.TrySetResult(0);
		public Stream? StandardInput => null;
		public Stream? StandardOutput => null;
		public Stream? StandardError => null;
		public void Dispose() => Disposed = true;
	}

	[Fact]
	public void StopAll_EndsAProgramThatAStarterStarted()
	{
		StartupRun.End();
		var untracked = new PageProgram();
		StartupRun.Track(untracked);
		Assert.False(StartupRun.HasRunningProcesses); // no run active

		using var run = StartupRun.Begin();
		PageProgram ended = new(), running = new();
		StartupRun.Track(ended);
		ended.End();
		Assert.False(StartupRun.HasRunningProcesses);
		StartupRun.Track(running);
		Assert.True(StartupRun.HasRunningProcesses);
		StartupRun.StopAll();
		Assert.True(running.KilledTree);
		Assert.True(running.Disposed);
		Assert.Null(ended.KilledTree);
		Assert.Null(untracked.KilledTree);
		Assert.False(StartupRun.HasRunningProcesses);
	}
}
