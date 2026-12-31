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
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Dom;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Parser;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.ILSpyX.TreeView;

namespace ICSharpCode.UnitTesting
{
	/// <summary>
	/// What the <see cref="UnitTestsPad"/> tool window shows: the tree of tests and the state of the test run. There is one,
	/// created on the UI thread when it is first needed and kept as long as the IDE runs.
	/// </summary>
	public sealed class UnitTestsPadContent
	{
		static UnitTestsPadContent instance;

		/// <summary>The one pad content, created for <paramref name="testService"/> the first time.</summary>
		public static UnitTestsPadContent For(ITestService testService) => instance ??= new UnitTestsPadContent(testService);

		/// <summary>The one pad content, for the IDE's test service. Kept for add-ins built against v6.0.0-rc1.</summary>
		[System.Obsolete("Use UnitTestsPadContent.For(ITestService) with the test service from Extensibility.Services().GetServiceAsync<ITestService>().")]
		public static UnitTestsPadContent Instance => For(SD.GetRequiredService<ITestService>());

		ITestService testService;
		TestTreeView treeView;
		UnitTestsPadView view;
		UnitTestsPadViewModel viewModel;
		DispatcherTimer initialLoadTimer;
		bool initialLoadPending;
		IModelCollection<ITest> observedTests;

		UnitTestsPadContent(ITestService testService)
		{
			this.testService = testService;
			viewModel = new UnitTestsPadViewModel { IsLoading = true };
			// The pad lives as long as the workbench, so the handler needs no removal.
			SD.ResourceService.LanguageChanged += (_, _) => SD.MainThread.InvokeAsyncAndForget(viewModel.Relocalize);
			view = new UnitTestsPadView { DataContext = viewModel };
			treeView = view.TreeView; // must exist before CreateToolBar: commands use it as owner
			view.Toolbar = CreateToolBar("/SharpDevelop/Pads/UnitTestsPad/Toolbar");

			treeView.ContextMenu = CreateContextMenu(UnitTestingExtension.TestsPadMenu.AddInTreePath);

			testService.OpenSolutionChanged += testService_OpenSolutionChanged;
			// Scheduling from the constructor is too early: the dispatcher can reach ContextIdle
			// before AvalonDock has attached the view to the visual tree, so the loading state is
			// never actually painted. Wait for the first Loaded event, then yield through render
			// priority before materializing and expanding the lazy test nodes.
			initialLoadPending = true;
			view.TreeHost.Loaded += TreeHostLoaded;
		}

		void TreeHostLoaded(object sender, RoutedEventArgs e)
		{
			view.TreeHost.Loaded -= TreeHostLoaded;
			// A low-priority dispatcher callback can still run before macOS presents WPF's first
			// composed frame. A one-shot timer forces the dispatcher to return to the native event
			// loop first, so AvalonDock visibly activates the pad before tree materialization starts.
			initialLoadTimer = new DispatcherTimer(DispatcherPriority.Background) {
				Interval = TimeSpan.FromMilliseconds(100)
			};
			initialLoadTimer.Tick += InitialLoadTimerTick;
			initialLoadTimer.Start();
		}

		void InitialLoadTimerTick(object sender, EventArgs e)
		{
			initialLoadTimer.Stop();
			initialLoadTimer.Tick -= InitialLoadTimerTick;
			initialLoadTimer = null;
			initialLoadPending = false;
			LoadOpenSolution();
		}

		public FrameworkElement Control => view;

		public ITestTreeView TreeView {
			get { return treeView; }
		}

		public void StartRunStatus(int total)
		{
			viewModel.StartRun(total);
		}

		/// <summary>Corrects the total of the run under way; the results it has so far stay.</summary>
		internal void UpdateRunTotal(int total)
		{
			viewModel.UpdateTotal(total);
		}

		public void RecordRunResult(TestResult result)
		{
			viewModel.RecordResult(result);
		}

		void testService_OpenSolutionChanged(object sender, EventArgs e)
		{
			if (!initialLoadPending) {
				LoadOpenSolution();
			}
		}

		void LoadOpenSolution()
		{
			if (observedTests != null)
				observedTests.CollectionChanged -= OnTestProjectsChanged;
			treeView.TestSolution = testService.OpenSolution;
			observedTests = testService.OpenSolution?.NestedTests;
			if (observedTests != null)
				observedTests.CollectionChanged += OnTestProjectsChanged;
			UpdateVsTestNotice();
			viewModel.IsLoading = false;
			viewModel.StartRun(0);
			CountDiscoveredTestsAsync(testService.OpenSolution, viewModel.RunVersion);
		}

		void OnTestProjectsChanged(IReadOnlyCollection<ITest> removedItems, IReadOnlyCollection<ITest> addedItems)
		{
			UpdateVsTestNotice();
		}

		void UpdateVsTestNotice()
		{
			var projects = (observedTests ?? Enumerable.Empty<ITest>()).OfType<MtpTestProject>();
			viewModel.VsTestNotice = VsTestNotice.GetText(projects.Where(p => p.UsesVsTest).Select(p => p.Project.Name).ToArray());
		}

		/// <summary>
		/// The status bar's Total reflects the discovered test count (doc/technotes/ilspy.md,
		/// "Total: 0" fix, 2026-08-09): a pad showing test classes while reading "Total: 0" reads as
		/// broken. Counting initializes every test project's nested tests, each an MSBuild
		/// evaluation plus a source scan; done in one go on SolutionOpened it held the UI thread for
		/// 3.4 s on OpenDevelop.Mvp (doc/technotes/fast-mode.md step 3). Count one project per
		/// dispatcher turn instead, waiting for each project's background source scan, so the window
		/// stays responsive, and publish the total only if no test run has started meanwhile (a run's
		/// own StartRun owns the status bar from then on).
		/// </summary>
		async void CountDiscoveredTestsAsync(ITest solution, int runVersion)
		{
			if (solution == null)
				return;
			int count = 0;
			// A snapshot: the collection can change while this method is suspended.
			var projects = ((IEnumerable<ITest>)solution.NestedTests ?? Array.Empty<ITest>()).ToArray();
			foreach (var project in projects) {
				await Dispatcher.Yield(DispatcherPriority.Background);
				if (testService.OpenSolution != solution || viewModel.RunVersion != runVersion)
					return;
				// Initializing a test project starts its source scan in the background; count once it is in.
				if (project is MtpTestProject mtpProject) {
					mtpProject.EnsureNestedTestsInitialized();
					await mtpProject.ApproximateScanCompletion;
					if (testService.OpenSolution != solution || viewModel.RunVersion != runVersion)
						return;
				} else if (project is ICSharpCode.UnitTesting.Providers.ExtensionTestProject extensionProject) {
					extensionProject.EnsureNestedTestsInitialized();
					await Dispatcher.Yield(DispatcherPriority.Background); // the first discovery starts on the next turn
					await extensionProject.DiscoveryCompletion;
					if (testService.OpenSolution != solution || viewModel.RunVersion != runVersion)
						return;
				}
				count += CountLeafTests(project);
			}
			if (testService.OpenSolution == solution && viewModel.RunVersion == runVersion)
				viewModel.StartRun(count);
		}

		static int CountLeafTests(ITest test)
		{
			if (test == null)
				return 0;
			var nestedTests = test.NestedTests;
			if (nestedTests == null || nestedTests.Count == 0)
			{
				// A container node that currently has no loaded children is an empty grouping, not
				// a test - e.g. an empty "All Tests" root when no solution is open. Only a real
				// test-method leaf (MtpTestMethod & friends) counts as 1 here.
				return test is TestSolution or TestNamespace or TestProjectBase or ICSharpCode.UnitTesting.Mtp.MtpTestClass
					or ICSharpCode.UnitTesting.Providers.ExtensionTestProject or ICSharpCode.UnitTesting.Providers.ExtensionTestNamespace or ICSharpCode.UnitTesting.Providers.ExtensionTestClass ? 0 : 1;
			}
			int count = 0;
			foreach (var nestedTest in nestedTests) {
				count += CountLeafTests(nestedTest);
			}
			return count;
		}

		ToolBar CreateToolBar(string name)
		{
			Debug.Assert(treeView != null);
			return ToolBarService.CreateToolBar(treeView, treeView, name);
		}

		ContextMenu CreateContextMenu(string name)
		{
			Debug.Assert(treeView != null);
			return MenuService.CreateContextMenu(treeView, name);
		}

	}
}
