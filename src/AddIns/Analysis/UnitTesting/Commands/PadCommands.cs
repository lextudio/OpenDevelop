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
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.ILSpyX.TreeView;
using ICSharpCode.ILSpy.Controls.TreeView;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.UnitTesting
{
	public class AddNUnitReferenceCommand : AbstractMenuCommand
	{
		public void Run(IProject project)
		{
			if (project != null) {
				ReferenceProjectItem nunitRef = new ReferenceProjectItem(project, "nunit.framework");
				ProjectService.AddProjectItem(project, nunitRef);
				project.Save();
			}
		}
		
		public override void Run()
		{
			Run(ProjectService.CurrentProject);
		}
	}
	
	/// <summary>
	/// Goes to the definition of the test selected in the Unit Tests pad. Enabled while the pad's selection has a test
	/// that can go to its definition: the command follows the tree view's selection (it used to read the menu's owner,
	/// but an extension command's state is global), and runs on the tree view the menu belongs to.
	/// </summary>
	[Contribution]
	public sealed class GotoDefinitionCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:NUnitPad.NUnitPadContent.GotoDefinitionContextMenuLabel}") {
			Placements = [UnitTestingExtension.TestsPadMenu],
			Order = 40,
		};

		public override Task InitializeAsync(CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => {
				TestTreeView.SelectedTestsChanged += SelectedTestsChanged;
				SetEnabledState(false); // nothing is selected yet as far as the command knows
			});

		void SelectedTestsChanged(TestTreeView treeView) => SetEnabledState(TestOf(treeView) != null);

		/// <summary>The tree view's first selected test when it can go to its definition, else null.</summary>
		static ITest TestOf(ITestTreeView treeView)
		{
			ITest test = treeView?.SelectedTests.FirstOrDefault();
			return test != null && test.GoToDefinition.CanExecute(null) ? test : null;
		}

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var treeView = SDExtensibilityHost.CallerOf(context) as ITestTreeView;
			return SD.MainThread.InvokeAsync(() => TestOf(treeView)?.GoToDefinition.Execute(null));
		}

		protected override void Dispose(bool isDisposing)
		{
			if (isDisposing)
				TestTreeView.SelectedTestsChanged -= SelectedTestsChanged;
			base.Dispose(isDisposing);
		}
	}
	
	/// <summary>Expand All, on the Unit Tests pad's toolbar: expands every node of the pad's tree.</summary>
	[Contribution]
	public sealed class ExpandAllTestsCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.SearchResultPanel.ExpandAll.ToolTip}") {
			Placements = [UnitTestingExtension.PadToolBar],
			Icon = "Icons.16x16.OpenCollection",
			SeparatorBefore = true,
			Order = 40,
			EnabledWhen = UnitTestingExtension.SolutionOpen,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> TreeNodes.SetExpanded(context, true);
	}

	/// <summary>Collapse All, on the Unit Tests pad's toolbar.</summary>
	[Contribution]
	public sealed class CollapseAllTestsCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.SearchResultPanel.CollapseAll.ToolTip}") {
			Placements = [UnitTestingExtension.PadToolBar],
			Icon = "Icons.16x16.Collection",
			Order = 50,
			EnabledWhen = UnitTestingExtension.SolutionOpen,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> TreeNodes.SetExpanded(context, false);
	}

	static class TreeNodes
	{
		/// <summary>Expands or collapses every node of the tree the toolbar belongs to (the command's caller).</summary>
		public static Task SetExpanded(IClientContext context, bool expanded)
			=> SD.MainThread.InvokeAsync(() => {
				if (SDExtensibilityHost.CallerOf(context) is SharpTreeView treeView && treeView.Root != null) {
					foreach (var n in treeView.Root.Descendants())
						n.IsExpanded = expanded;
				}
			});
	}

	/// <summary>Refresh Tests, on the Unit Tests pad's toolbar: discovers the open solution's tests again.</summary>
	[Contribution]
	public sealed class RefreshTestsCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Refresh Tests") {
			Placements = [UnitTestingExtension.PadToolBar],
			Icon = "Icons.16x16.Refresh",
			SeparatorBefore = true,
			Order = 60,
			EnabledWhen = UnitTestingExtension.SolutionOpen,
		};

		// The refresh starts on the main thread, as it did from the menu, since it updates the pad's test tree.
		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => RefreshAsync(cancellationToken)).Unwrap();

		static async Task RefreshAsync(CancellationToken cancellationToken)
		{
			var testService = SD.Services.GetService(typeof(ITestService)) as ITestService;
			if (testService?.OpenSolution == null)
				return;
			foreach (var test in testService.OpenSolution.NestedTests)
			{
				if (test is MtpTestProject mtpProject)
					await mtpProject.RefreshAsync(cancellationToken);
			}
		}
	}
}
