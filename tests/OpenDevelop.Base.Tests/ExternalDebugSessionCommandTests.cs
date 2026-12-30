using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Gui.Pads;
using ICSharpCode.SharpDevelop.Project.Commands;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The debug commands drive a registered external (browser) debug session instead of SD.Debugger.</summary>
[Collection(ProcessWideStateCollection.Name)]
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

	/// <summary>A managed debugger that is not debugging: every member returns its default.</summary>
	public class IdleDebugger : System.Reflection.DispatchProxy
	{
		protected override object Invoke(System.Reflection.MethodInfo targetMethod, object[] args)
			=> targetMethod.ReturnType.IsValueType && targetMethod.ReturnType != typeof(void) ? System.Activator.CreateInstance(targetMethod.ReturnType) : null;
	}

	readonly FakeSession session = new();

	public ExternalDebugSessionCommandTests()
	{
		SD.InitializeForUnitTests();
		SD.Services.AddService(typeof(IDebuggerService), System.Reflection.DispatchProxy.Create<IDebuggerService, IdleDebugger>());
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

	sealed class InspectedSession : IExternalDebugSession, IExternalDebugInspection
	{
		public int Shown;
		public bool IsPaused { get; set; } = true;
		public long PauseVersion => 1;
		public IReadOnlyList<ExternalStackFrame> GetStackFrames() => new[] { new ExternalStackFrame("0", "total", "/p/index.js", 4, 9), new ExternalStackFrame("1", "", "/p/index.js", 9, 16) };
		public void ShowSelectedFrame() => Shown++;
		public Task<IReadOnlyList<ExternalDebugValue>> GetLocalsAsync(string frameId, CancellationToken cancellationToken) => throw new System.NotSupportedException();
		public Task<IReadOnlyList<ExternalDebugValue>> GetChildrenAsync(string objectId, CancellationToken cancellationToken) => throw new System.NotSupportedException();
		public Task<ExternalDebugValue> EvaluateAsync(string frameId, string expression, CancellationToken cancellationToken) => throw new System.NotSupportedException();
		public void Continue() { }
		public void StepInto() { }
		public void StepOver() { }
		public void StepOut() { }
		public void Stop() { }
	}

	[UIFact]
	public void TheListOfStackFramesShowsAndSwitchesThoseOfAStoppedExternalSession()
	{
		var node = new InspectedSession();
		ExternalDebugSessions.Register(node);
		var list = new StackFrameComboBox();
		list.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
		try {
			Assert.Equal(Visibility.Collapsed, list.Visibility);
			ExternalDebugSessions.FocusBrowser();
			Assert.Equal(new[] { "total", "index.js:9" }, list.Items.Cast<FrameChoice>().Select(frame => frame.Label));
			Assert.Equal((0, Visibility.Visible), (list.SelectedIndex, list.Visibility));

			list.SelectedIndex = 1;
			Assert.Equal(("1", 1), (ExternalDebugSessions.SelectedFrameId, node.Shown));

			node.IsPaused = false;
			ExternalDebugSessions.NotifyChanged();
			Assert.Equal(Visibility.Collapsed, list.Visibility);
		} finally {
			list.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
			ExternalDebugSessions.Unregister(node);
		}
	}

	[Fact]
	public void RunningBrowserDoesNotConsumeManagedDebuggerCommands()
	{
		ExternalDebugSessions.FocusManaged();
		Assert.False(ExternalDebugSessions.HandlesExecutionCommands(session, true));
		Assert.True(ExternalDebugSessions.HandlesExecutionCommands(session, false));
		session.IsPaused = true;
		Assert.False(ExternalDebugSessions.HandlesExecutionCommands(session, true));
		ExternalDebugSessions.FocusBrowser();
		Assert.True(ExternalDebugSessions.HandlesExecutionCommands(session, true));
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
