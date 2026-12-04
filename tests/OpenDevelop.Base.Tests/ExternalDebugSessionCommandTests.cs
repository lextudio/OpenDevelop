using System.Collections.Generic;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Project.Commands;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The debug commands drive a registered external (browser) debug session instead of SD.Debugger.</summary>
public sealed class ExternalDebugSessionCommandTests : System.IDisposable
{
	sealed class FakeSession : IExternalDebugSession
	{
		public bool IsPaused { get; set; }
		public List<string> Calls { get; } = new();
		public void Continue() => Calls.Add("continue");
		public void StepInto() => Calls.Add("stepinto");
		public void StepOver() => Calls.Add("stepover");
		public void StepOut() => Calls.Add("stepout");
		public void Stop() => Calls.Add("stop");
	}

	readonly FakeSession session = new();

	public ExternalDebugSessionCommandTests()
	{
		SD.InitializeForUnitTests();
		ExternalDebugSessions.Register(session);
	}

	public void Dispose()
	{
		ExternalDebugSessions.Unregister(session);
		SD.TearDownForUnitTests();
	}

	[Fact]
	public void ContinueAndStepsActOnlyWhileThePausedSessionIsStopped()
	{
		// Running: the commands must neither act nor fall through to start a second session (that would build the project, which
		// needs services this test does not provide and so would throw).
		new ContinueDebuggingCommand().Run();
		new StepDebuggingCommand().Run();
		new StepIntoDebuggingCommand().Run();
		new StepOutDebuggingCommand().Run();
		Assert.Empty(session.Calls);

		session.IsPaused = true;
		new ContinueDebuggingCommand().Run();
		new StepDebuggingCommand().Run();
		new StepIntoDebuggingCommand().Run();
		new StepOutDebuggingCommand().Run();
		Assert.Equal(new[] { "continue", "stepover", "stepinto", "stepout" }, session.Calls);
	}

	[Fact]
	public void StopEndsTheSessionWhetherOrNotItIsPaused()
	{
		new StopDebuggingCommand().Run();
		session.IsPaused = true;
		new StopDebuggingCommand().Run();
		Assert.Equal(new[] { "stop", "stop" }, session.Calls);
	}

	[Fact]
	public void ContinueStaysEnabledWhileASessionIsRegistered()
	{
		Assert.True(new ContinueDebuggingCommand().IsEnabled);
	}

	[Fact]
	public void AnOlderSessionCannotUnregisterANewerOne()
	{
		var newer = new FakeSession();
		ExternalDebugSessions.Register(newer);

		ExternalDebugSessions.Unregister(session);
		Assert.Same(newer, ExternalDebugSessions.Current);

		ExternalDebugSessions.Unregister(newer);
		Assert.Null(ExternalDebugSessions.Current);
	}
}
