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
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop;
using ICSharpCode.TypeSystem;
using ICSharpCode.SharpDevelop.Parser;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.UnitTesting
{
	/// <summary>
	/// Manages the collection of TestProjects.
	/// </summary>
	sealed class TestSolution : TestBase, ITestSolution, IDisposable
	{
		readonly IResourceService resourceService;
		readonly ITestService testService;
		readonly List<ProjectChangeListener> changeListeners = new List<ProjectChangeListener>();
		
		public TestSolution(ITestService testService, IResourceService resourceService)
		{
			if (testService == null)
				throw new ArgumentNullException("testService");
			if (resourceService == null)
				throw new ArgumentNullException("resourceService");
			this.testService = testService;
			this.resourceService = resourceService;
			// The root "All Tests" node must reflect the composite result of its projects, exactly
			// as every other container node does (TestProjectBase, TestNamespace, MtpTestClass all
			// bind in their own constructors). Without this the top node stayed TestResultType.None
			// (no colour) even when a test below it failed - the failure colour propagated up the
			// class/namespace/project chain but stopped at the project level and never reached the
			// solution root. Binding tolerates being called before any project is added (it
			// re-subscribes via OnNestedTestsInitialized once the nested collection exists).
			BindResultToCompositeResultOfNestedTests();
			SD.ProjectService.AllProjects.CollectionChanged += OnProjectsCollectionChanged;
			SD.ParserService.LoadSolutionProjectsThread.Finished += SD_ParserService_LoadSolutionProjectsThread_Finished;
			MessageBus<ProjectReloadedMessageEventArgs>.Subscribers += OnProjectReloaded;
			SD.BuildService.BuildFinished += OnBuildFinished;
			foreach (var project in SD.ProjectService.AllProjects) {
				AddProject(project);
			}
			SD_ParserService_LoadSolutionProjectsThread_Finished(null, null);
			// A folder workspace has no project: an extension's test provider for the folder gives it a root of its own.
			if (FolderWorkspace.Root is { } folder && ICSharpCode.SharpDevelop.Extensibility.ExtensionTestProvider.FindForFolder(folder) is { } provider) {
				folderTests = new Providers.ExtensionTestProject(folder, provider);
				NestedTestCollection.Add(folderTests);
			}
		}

		/// <summary>The tests of the open folder workspace, or null.</summary>
		Providers.ExtensionTestProject folderTests;
		
		public override string DisplayName {
			get { return resourceService.GetString("ICSharpCode.UnitTesting.AllTestsTreeNode.Text"); }
		}
		
		public override event EventHandler DisplayNameChanged {
			add { resourceService.LanguageChanged += value; }
			remove { resourceService.LanguageChanged -= value; }
		}
		
		public override ITestProject ParentProject {
			get { return null; }
		}
		
		public ITestProject GetTestProject(IProject project)
		{
			for (int i = 0; i < changeListeners.Count; i++) {
				if (changeListeners[i].project == project) {
					return changeListeners[i].testProject;
				}
			}
			return null;
		}

		public void Dispose()
		{
			SD.ProjectService.AllProjects.CollectionChanged -= OnProjectsCollectionChanged;
			SD.ParserService.LoadSolutionProjectsThread.Finished -= SD_ParserService_LoadSolutionProjectsThread_Finished;
			MessageBus<ProjectReloadedMessageEventArgs>.Subscribers -= OnProjectReloaded;
			SD.BuildService.BuildFinished -= OnBuildFinished;
			foreach (var listener in changeListeners)
				listener.Stop();
			changeListeners.Clear();
			folderTests?.Dispose();
			folderTests = null;
		}
		
		public IEnumerable<ITest> GetTestsForEntity(IEntity entity)
		{
			if (entity == null)
				return Enumerable.Empty<ITest>();
			IProject project = entity.ParentAssembly != null ? entity.ParentAssembly.GetProject() : null;
			ITestProject testProject = project != null ? GetTestProject(project) : null;
			if (testProject != null)
				return testProject.GetTestsForEntity(entity);
			else
				return Enumerable.Empty<ITest>();
		}
		
		/// <summary>
		/// Creates a TestProject for an IProject.
		/// This class takes care of changes in the test framework and will recreate the testProject
		/// if the test framework changes.
		/// </summary>
		class ProjectChangeListener
		{
			readonly TestSolution testSolution;
			ITestFramework oldTestFramework;
			internal readonly IProject project;
			internal ITestProject testProject;
			
			public ProjectChangeListener(TestSolution testSolution, IProject project)
			{
				this.testSolution = testSolution;
				this.project = project;
			}
			
			public void Start()
			{
				project.ParseInformationUpdated += project_ParseInformationUpdated;
				CheckTestFramework();
			}
			
			public void Stop()
			{
				project.ParseInformationUpdated -= project_ParseInformationUpdated;
				// Remove old testProject
				if (testProject != null) {
					testSolution.NestedTestCollection.Remove(testProject);
					(testProject as IDisposable)?.Dispose();
					testProject = null;
				}
			}
			
			void project_ParseInformationUpdated(object sender, ParseInformationEventArgs e)
			{
				if (testProject != null) {
					testProject.NotifyParseInformationChanged(e.OldUnresolvedFile, e.NewUnresolvedFile);
				}
			}
			
			internal void CheckTestFramework()
			{
				ITestFramework newTestFramework = testSolution.testService.GetTestFrameworkForProject(project);
				if (newTestFramework == oldTestFramework
				    && !(testProject is MtpTestProject mtpProject && mtpProject.UsesVsTest != MtpTestFramework.UsesVsTest(project)))
					return; // test framework is unchanged
				
				// Remove old testProject
				if (testProject != null) {
					testSolution.NestedTestCollection.Remove(testProject);
					(testProject as IDisposable)?.Dispose();
					testProject = null;
				}
				// Create new testProject
				if (newTestFramework != null) {
					testProject = newTestFramework.CreateTestProject(testSolution, project);
					if (testProject == null)
						throw new InvalidOperationException("CreateTestProject() returned null");
					testSolution.NestedTestCollection.Add(testProject);
				}
				oldTestFramework = newTestFramework;
			}
		}
		
		void OnProjectsCollectionChanged(IReadOnlyCollection<IProject> removedItems, IReadOnlyCollection<IProject> addedItems)
		{
			for (int i = 0; i < changeListeners.Count; i++) {
				if (removedItems.Contains(changeListeners[i].project)) {
					changeListeners[i].Stop();
					changeListeners.RemoveAt(i--);
				}
			}
			foreach (var project in addedItems) {
				AddProject(project);
			}
		}
		
		void AddProject(IProject project)
		{
			ProjectChangeListener listener = new ProjectChangeListener(this, project);
			changeListeners.Add(listener);
			listener.Start();
		}
		
		/// <summary>
		/// The project was evaluated again, after an edit of its file or after its packages were restored. Both can
		/// make it a test project: in the SDK's templates it is the packages that set IsTestProject.
		/// </summary>
		void OnProjectReloaded(object sender, ProjectReloadedMessageEventArgs e)
		{
			changeListeners.Find(listener => listener.project == e.Project)?.CheckTestFramework();
		}

		/// <summary>A build restores packages too, without reloading the project.</summary>
		void OnBuildFinished(object sender, BuildEventArgs e)
		{
			foreach (var listener in changeListeners) {
				if (e.Projects.Contains(listener.project))
					listener.CheckTestFramework();
			}
		}

		void SD_ParserService_LoadSolutionProjectsThread_Finished(object sender, EventArgs e)
		{
			for (int i = 0; i < changeListeners.Count; i++) {
				changeListeners[i].CheckTestFramework();
			}
		}
	}
}
