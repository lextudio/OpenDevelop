using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using ICSharpCode.AspNetCore;
using ICSharpCode.AspNetCore.AddIn;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace AspNetCore.Tests;

public sealed class BlazorWasmDebugSessionTests : IDisposable
{
	readonly string directory = Path.Combine(Path.GetTempPath(), "od-wasm-session-" + Guid.NewGuid().ToString("N"));

	public BlazorWasmDebugSessionTests() => Directory.CreateDirectory(Path.Combine(directory, "Properties"));

	public void Dispose()
	{
		BlazorWasmDebugSession.StopCurrentAsync().GetAwaiter().GetResult();
		try { Directory.Delete(directory, recursive: true); } catch { }
	}

	/// <summary>Stands in for the IDE's project service: only the SolutionClosing subscription is tracked.</summary>
	public class ProjectServiceProxy : DispatchProxy
	{
		public int Subscribers;
		public EventHandler<SolutionClosingEventArgs> Handler;

		protected override object Invoke(MethodInfo targetMethod, object[] args)
		{
			switch (targetMethod.Name) {
				case "add_SolutionClosing": Subscribers++; Handler = (EventHandler<SolutionClosingEventArgs>)args[0]; break;
				case "remove_SolutionClosing": Subscribers--; break;
				default: throw new NotSupportedException(targetMethod.Name);
			}
			return null;
		}
	}

	AspNetCoreLaunchProfile Profile()
	{
		// An unreachable URL: the browser half keeps waiting for the server, so only the server half is under test.
		File.WriteAllText(Path.Combine(directory, "Properties", "launchSettings.json"), """{ "profiles": { "P": { "commandName": "Project", "applicationUrl": "http://127.0.0.1:1" } } }""");
		var provider = new AspNetCoreLaunchProfileProvider(directory, "P");
		provider.LoadLaunchSettings();
		return provider.GetProfile()!;
	}

	static ProcessStartInfo Sleeper()
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "Uses /bin/sh and sleep as the stand-in server.");
		var info = new ProcessStartInfo("/bin/sh");
		info.ArgumentList.Add("-c");
		info.ArgumentList.Add("echo ready; exec sleep 300");
		return info;
	}

	static bool IsRunning(int pid)
	{
		try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
		catch (ArgumentException) { return false; }
	}

	[Fact]
	public async Task StopKillsTheServerIsIdempotentAndUnsubscribes()
	{
		var service = DispatchProxy.Create<IProjectService, ProjectServiceProxy>();
		var tracker = (ProjectServiceProxy)(object)service;
		var output = new System.Collections.Concurrent.ConcurrentQueue<string>();
		var session = BlazorWasmDebugSession.Start(Sleeper(), Profile(), "/nonexistent-browser", output.Enqueue, service);
		var pid = session.ServerProcessId;
		Assert.True(IsRunning(pid));
		Assert.Equal(1, tracker.Subscribers);

		await Task.WhenAll(session.StopAsync(), session.StopAsync());
		await session.StopAsync();

		Assert.True(session.Stopped.IsCompletedSuccessfully);
		Assert.False(IsRunning(pid));
		Assert.Equal(0, tracker.Subscribers);
		Assert.Contains(output, line => line.Contains("without a managed debugger"));
	}

	[Fact]
	public async Task TheServerExitingEndsTheSession()
	{
		var service = DispatchProxy.Create<IProjectService, ProjectServiceProxy>();
		var session = BlazorWasmDebugSession.Start(Sleeper(), Profile(), "/nonexistent-browser", _ => { }, service);
		using (var server = Process.GetProcessById(session.ServerProcessId))
			server.Kill();
		await session.Stopped.WaitAsync(TimeSpan.FromSeconds(15));
		Assert.Equal(0, ((ProjectServiceProxy)(object)service).Subscribers);
	}

	[Fact]
	public async Task ClosingTheSolutionEndsTheSession()
	{
		var service = DispatchProxy.Create<IProjectService, ProjectServiceProxy>();
		var tracker = (ProjectServiceProxy)(object)service;
		var session = BlazorWasmDebugSession.Start(Sleeper(), Profile(), "/nonexistent-browser", _ => { }, service);
		var pid = session.ServerProcessId;

		tracker.Handler(service, null!);

		Assert.True(session.Stopped.IsCompleted);
		Assert.False(IsRunning(pid));
		await Task.CompletedTask;
	}

	[Fact]
	public async Task AStartReplacesTheSessionStillRunning()
	{
		var service = DispatchProxy.Create<IProjectService, ProjectServiceProxy>();
		var first = BlazorWasmDebugSession.Start(Sleeper(), Profile(), "/nonexistent-browser", _ => { }, service);
		var second = BlazorWasmDebugSession.Start(Sleeper(), Profile(), "/nonexistent-browser", _ => { }, service);

		await first.Stopped.WaitAsync(TimeSpan.FromSeconds(15));
		Assert.False(IsRunning(first.ServerProcessId));
		Assert.True(IsRunning(second.ServerProcessId));
		await BlazorWasmDebugSession.StopCurrentAsync();
		Assert.True(second.Stopped.IsCompleted);
	}

	[Fact]
	public void TheIdeExitHookStopsTheWholeSession()
	{
		var service = DispatchProxy.Create<IProjectService, ProjectServiceProxy>();
		var session = BlazorWasmDebugSession.Start(Sleeper(), Profile(), "/nonexistent-browser", _ => { }, service);
		var pid = session.ServerProcessId;

		session.OnProcessExit(null!, EventArgs.Empty);

		Assert.True(session.Stopped.IsCompleted);
		Assert.False(IsRunning(pid));
		Assert.Equal(0, ((ProjectServiceProxy)(object)service).Subscribers);
	}
}
