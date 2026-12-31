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
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using ProjectService = ICSharpCode.SharpDevelop.Project.ProjectService;

namespace ICSharpCode.UnitTesting
{
	/// <summary>
	/// A test command that is enabled only while tests run (<see cref="EnabledWhileRunning"/>) or only while they do not:
	/// as a VisualStudio.Extensibility command does with its own state, it follows the test service's
	/// <see cref="ITestService.RunningTestsChanged"/> with <see cref="Command.SetEnabledState"/>; otherwise its
	/// <see cref="CommandConfiguration.EnabledWhen"/> decides.
	/// </summary>
	public abstract class TestRunStateCommand : Command
	{
		ITestService testService;

		/// <summary>The test service the unit testing extension offers to others (and to itself).</summary>
		protected ITestService TestService => testService;

		/// <summary>True for a command that only makes sense while tests run (Stop).</summary>
		protected virtual bool EnabledWhileRunning => false;

		public override async Task InitializeAsync(CancellationToken cancellationToken)
		{
			testService = await Extensibility.Services().GetServiceAsync<ITestService>(cancellationToken).ConfigureAwait(false)
				?? throw new InvalidOperationException("The test service is not available.");
			testService.RunningTestsChanged += OnRunningTestsChanged;
			UpdateState();
		}

		void OnRunningTestsChanged(object sender, EventArgs e) => UpdateState();

		private protected void UpdateState() => SetEnabledState(testService.IsRunningTests == EnabledWhileRunning && MayRun ? null : false);

		/// <summary>What a derived command asks for besides.</summary>
		private protected virtual bool MayRun => true;

		protected override void Dispose(bool isDisposing)
		{
			if (isDisposing && testService != null)
				testService.RunningTestsChanged -= OnRunningTestsChanged;
			base.Dispose(isDisposing);
		}

		/// <summary>Runs <paramref name="action"/> on the IDE's main thread, where the test service is used.</summary>
		protected static Task OnMainThread(Action action) => SD.MainThread.InvokeAsync(action);

		/// <summary>The tests a menu's caller selects: the Unit Tests pad's selection, or the tests of a code entity.</summary>
		protected static IEnumerable<ITest> SelectedTests(ITestService testService, IClientContext context)
			=> TestableCondition.GetTests(testService.OpenSolution, SDExtensibilityHost.CallerOf(context));
	}

	/// <summary>Run All Tests, in Analysis &gt; Test and on the Unit Tests pad's toolbar.</summary>
	[Contribution]
	public sealed class RunAllTestsInSolutionCommand : TestRunStateCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:NUnitPad.NUnitPadContent.RunAllTests}") {
			Placements = [UnitTestingExtension.TestMenu, UnitTestingExtension.PadToolBar],
			Icon = "Icons.16x16.RunAllIcon",
			Order = 10,
			EnabledWhen = UnitTestingExtension.SolutionOpen,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> OnMainThread(() => {
				ITestService testService = TestService;
				if (testService.OpenSolution != null)
					testService.RunTestsAsync(new [] { testService.OpenSolution }, new TestExecutionOptions()).FireAndForget();
			});
	}

	/// <summary>Run the current project's tests, in Analysis &gt; Test.</summary>
	[Contribution]
	public sealed class RunAllTestsInProjectCommand : TestRunStateCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ICSharpCode.UnitTesting.RunProjectTests}") {
			Placements = [UnitTestingExtension.TestMenu],
			Icon = UnitTestingExtension.RunIcon,
			Order = 20,
			EnabledWhen = UnitTestingExtension.SolutionOpen & UnitTestingExtension.ProjectCurrent,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> OnMainThread(() => {
				ITestService testService = TestService;
				if (testService.OpenSolution != null) {
					ITestProject project = testService.OpenSolution.GetTestProject(ProjectService.CurrentProject);
					if (project != null)
						testService.RunTestsAsync(new [] { project }, new TestExecutionOptions()).FireAndForget();
				}
			});
	}

	/// <summary>A command of the pad's context menu for the selected tests: disabled while none is selected, as over the empty area below the rows.</summary>
	public abstract class SelectedTestsCommand : TestRunStateCommand
	{
		private protected override bool MayRun => TestTreeView.HasSelectedTests;

		public override async Task InitializeAsync(CancellationToken cancellationToken)
		{
			await base.InitializeAsync(cancellationToken).ConfigureAwait(false);
			await SD.MainThread.InvokeAsync(() => {
				TestTreeView.SelectedTestsChanged += OnSelectedTestsChanged;
				UpdateState();
			});
		}

		void OnSelectedTestsChanged(TestTreeView treeView) => UpdateState();

		protected override void Dispose(bool isDisposing)
		{
			if (isDisposing)
				TestTreeView.SelectedTestsChanged -= OnSelectedTestsChanged;
			base.Dispose(isDisposing);
		}
	}

	/// <summary>Run Tests, for the selected tests: the pad's context menu and a code entity's Unit Tests submenu.</summary>
	[Contribution]
	public sealed class RunSelectedTestCommand : SelectedTestsCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:NUnitPad.NUnitPadContent.RunTestsContextMenuLabel}") {
			Placements = [UnitTestingExtension.CommonTestCommands],
			Icon = UnitTestingExtension.RunIcon,
			Order = 10,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> OnMainThread(() => {
				ITestService testService = TestService;
				testService.RunTestsAsync(SelectedTests(testService, context), new TestExecutionOptions()).FireAndForget();
			});
	}

	/// <summary>Run, on the Unit Tests pad's toolbar: the pad's selected tests, or all while none is selected.</summary>
	[Contribution]
	public sealed class RunSelectedTestToolBarCommand : TestRunStateCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:NUnitPad.NUnitPadContent.RunItem}") {
			Placements = [UnitTestingExtension.PadToolBar],
			Icon = UnitTestingExtension.RunIcon,
			Order = 20,
			EnabledWhen = UnitTestingExtension.SolutionOpen,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> OnMainThread(() => {
				ITestService testService = TestService;
				testService.RunTestsAsync(TestsToRun(testService.OpenSolution, SelectedTests(testService, context)), new TestExecutionOptions()).FireAndForget();
			});

		/// <summary>The selected tests, or the whole solution, whose projects wait for their discovery, as Run All Tests does.</summary>
		internal static IReadOnlyList<ITest> TestsToRun(ITestSolution solution, IEnumerable<ITest> selected)
		{
			var tests = selected.ToList();
			return tests.Count == 0 && solution != null ? [solution] : tests;
		}
	}

	/// <summary>Run with Debugger, for the selected tests.</summary>
	[Contribution]
	public sealed class RunSelectedTestWithDebuggerCommand : SelectedTestsCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ICSharpCode.UnitTesting.RunWithDebugger}") {
			Placements = [UnitTestingExtension.CommonTestCommands],
			Icon = "Icons.16x16.Debug.Bug",
			Order = 20,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> OnMainThread(() => {
				ITestService testService = TestService;
				testService.RunTestsAsync(SelectedTests(testService, context), new TestExecutionOptions { UseDebugger = true }).FireAndForget();
			});
	}

	/// <summary>Stop Tests, while tests run: Analysis &gt; Test, the pad's context menu and its toolbar.</summary>
	[Contribution]
	public sealed class StopTestsCommand : TestRunStateCommand
	{
		protected override bool EnabledWhileRunning => true;

		public override CommandConfiguration CommandConfiguration => new("${res:NUnitPad.NUnitPadContent.StopTests}") {
			Placements = [UnitTestingExtension.TestMenu, UnitTestingExtension.TestsPadMenu, UnitTestingExtension.PadToolBar],
			Icon = "Icons.16x16.Debug.StopProcess",
			Order = 30,
			EnabledWhen = UnitTestingExtension.SolutionOpen,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> OnMainThread(() => TestService.CancelRunningTests());
	}
}
