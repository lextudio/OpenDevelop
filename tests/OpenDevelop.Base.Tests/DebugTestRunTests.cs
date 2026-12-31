using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.UnitTesting;
using ICSharpCode.UnitTesting.Mtp;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Run with debugger of the Unit Tests pad always comes to an end, also when there is nothing to start.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class DebugTestRunTests : IDisposable
{
	readonly List<string> debuggerCalls = [];
	bool isDebugging, stopsDebugging;

	public DebugTestRunTests()
	{
		SD.InitializeForUnitTests();
		SD.Services.AddService(typeof(IDebuggerService), StartKeyTests.Fake<IDebuggerService>.Make(name => {
			debuggerCalls.Add(name);
			return name is "get_IsDebugging" or "get_IsDebuggerLoaded" ? isDebugging : null;
		}));
		SD.Services.AddService(typeof(ICSharpCode.Core.IMessageService),
			StartKeyTests.Fake<ICSharpCode.Core.IMessageService>.Make(name => name == "AskQuestion" ? stopsDebugging : null));
	}

	public void Dispose() => SD.TearDownForUnitTests();

	static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

	static void Set(MtpTestProject project, string name, object value)
		=> typeof(MtpTestProject).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(project, value);

	/// <summary>A project whose own discovery finds nothing.</summary>
	static MtpTestProject Project()
	{
		var project = (MtpTestProject)RuntimeHelpers.GetUninitializedObject(typeof(MtpTestProject));
		Set(project, "<UsesVsTest>k__BackingField", true);
		return project;
	}

	[Fact]
	public async Task AClassWithoutTests_EndsTheRun_AndSaysSo()
	{
		var project = Project();
		var output = new StringWriter();
		using var debugger = new MtpTestDebugger(project, new TestExecutionOptions { UseDebugger = true });

		await debugger.RunAsync([new MtpTestClass(project, "Empty")], new Progress<double>(), output, CancellationToken.None).WaitAsync(Limit, TestContext.Current.CancellationToken);

		Assert.Equal("No tests to run.", output.ToString().Trim());
		Assert.DoesNotContain("Start", debuggerCalls);
	}

	// The tree was never opened, or the project is a Visual Basic or F# one: the discovery is still under way.
	[Fact]
	public async Task TestsThatAreStillBeingDiscovered_AreFound()
	{
		var project = Project();
		var selected = new MtpTestClass(project, "PriceTests");
		var discovery = new TaskCompletionSource();
		Set(project, "<UsesVsTest>k__BackingField", false);
		Set(project, "discoveryInProgress", true);
		Set(project, "discoveryTask", discovery.Task);

		var found = project.FindTestMethodsAsync([selected], CancellationToken.None);
		Assert.False(found.IsCompleted);
		var node = MtpTestNode.FromJson(JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["uid"] = "1", ["display-name"] = "PriceTests.AddsTheTax", ["node-type"] = "action" }));
		selected.NestedTests.Add(new MtpTestMethod(project, node, "net11.0"));
		discovery.SetResult();

		Assert.Equal("PriceTests.AddsTheTax", Assert.Single(await found.WaitAsync(Limit, TestContext.Current.CancellationToken)).DisplayName);
	}

	sealed class Debugged : TestDebuggerBase
	{
		public override int GetExpectedNumberOfTestResults(IEnumerable<ITest> selectedTests) => 1;
		protected override ProcessStartInfo GetProcessStartInfo(IEnumerable<ITest> selectedTests) => new("tests");
	}

	[Fact]
	public async Task KeepingTheProgramThatIsDebugged_EndsTheRun()
	{
		isDebugging = true;
		stopsDebugging = false;

		await new Debugged().RunAsync([], new Progress<double>(), TextWriter.Null, CancellationToken.None).WaitAsync(Limit, TestContext.Current.CancellationToken);

		Assert.DoesNotContain("Stop", debuggerCalls);
		Assert.DoesNotContain("Start", debuggerCalls);
	}
}

/// <summary>The totals below the test tree.</summary>
public sealed class TestRunTotalTests
{
	[Fact]
	public void AHostCountsTheSelectedTestsOnly()
	{
		static MtpTestNode Node(string uid, string type) => MtpTestNode.FromJson(JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["uid"] = uid, ["display-name"] = uid, ["node-type"] = type }));
		MtpTestNode[] discovered = [Node("class", "group"), Node("a", "action"), Node("b", "action"), Node("c", "action")];

		Assert.Equal(3, MtpTestRunner.CountTests(discovered, null));
		Assert.Equal(1, MtpTestRunner.CountTests(discovered, new HashSet<string> { "b", "gone" }));
	}

	// As when the next target framework or project of the run starts.
	[Fact]
	public void AnotherTotalKeepsTheResultsOfTheRun()
	{
		var status = new UnitTestsPadViewModel();
		status.StartRun(2);
		status.RecordResult(new ICSharpCode.UnitTesting.TestResult("a") { ResultType = TestResultType.Success });
		int version = status.RunVersion;

		status.UpdateTotal(3);
		status.RecordResult(new ICSharpCode.UnitTesting.TestResult("a") { ResultType = TestResultType.Failure });

		Assert.Equal(("1", "1", "1", version), (status.PassedText, status.FailedText, status.NotRunText, status.RunVersion));
	}
}

/// <summary>In a child process, as for <see cref="BoxValueEditorTests"/>.</summary>
public sealed class SelectedTestsCommandTests
{
	[Fact]
	public void TheRunCommandsOfTheMenuFollowTheSelection()
		=> WpfTestChild.Run("-method", "*SelectedTestsCommandChildTests.TheRunCommandsOfTheMenuFollowTheSelection");
}

public sealed class SelectedTestsCommandChildTests
{
	[UIFact]
	public void TheRunCommandsOfTheMenuFollowTheSelection()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by SelectedTestsCommandTests in a fresh process.");
		SD.InitializeForUnitTests();
		bool running = false;
		var service = StartKeyTests.Fake<ITestService>.Make(name => name == "get_IsRunningTests" ? running : null);
		SelectedTestsCommand[] commands = [new RunSelectedTestCommand(), new RunSelectedTestWithDebuggerCommand()];
		var update = typeof(TestRunStateCommand).GetMethod("UpdateState", BindingFlags.Instance | BindingFlags.NonPublic)!;
		foreach (var command in commands)
			typeof(TestRunStateCommand).GetField("testService", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(command, service);
		void Expect(bool enabled)
		{
			foreach (var command in commands) {
				update.Invoke(command, null);
				Assert.Equal(enabled, command.IsEnabled);
			}
		}

		var node = new UnitTestNode(new MtpTestClass(null!, "PriceTests"));
		var tree = new TestTreeView { ShowRoot = true, Root = node };
		Expect(false);
		tree.SelectedItems.Add(node);
		Expect(true);
		running = true;
		Expect(false);
		running = false;
		tree.SelectedItems.Clear();
		Expect(false);
	}
}
