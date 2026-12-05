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
	public void Plan_SkipsNone_AndStartsDebuggedProjectLast()
	{
		IProject api = Project(), client = Project(), tools = Project(), off = Project();
		var steps = StartupRun.Plan(new[] {
			new StartupEntry(api, StartupAction.Start),
			new StartupEntry(client, StartupAction.StartWithoutDebugging),
			new StartupEntry(off, StartupAction.None),
			new StartupEntry(tools, StartupAction.Start),
		}, forceWithoutDebugging: false);

		Assert.Equal(new[] { client, tools, api }, steps.Select(s => s.Project));
		Assert.Equal(new[] { false, false, true }, steps.Select(s => s.WithDebugging));
	}

	[Fact]
	public void Plan_OnlyOneProjectIsDebugged()
	{
		var steps = StartupRun.Plan(new[] {
			new StartupEntry(Project(), StartupAction.Start),
			new StartupEntry(Project(), StartupAction.Start),
		}, forceWithoutDebugging: false);
		Assert.Single(steps, s => s.WithDebugging);
		Assert.Equal(2, steps.Count);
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

		StartupRun.Begin();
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
}
