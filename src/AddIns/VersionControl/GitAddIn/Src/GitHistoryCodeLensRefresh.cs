// Copyright (c) 2025 AlphaSierraPapa for the SharpDevelop Team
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
using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Editor;

namespace ICSharpCode.GitAddIn
{
	/// <summary>
	/// Asks for the lenses of <see cref="GitHistoryCodeLensProvider"/> again when the history changes, on the triggers
	/// doc/technotes/openlens.md §10.4 calls for: HEAD/index change (<see cref="GitHeadWatcher"/>, re-created per solution
	/// since the working copy root can change) and a file save (<see cref="FileUtility.FileSaved"/>,
	/// already used for the overlay-icon cache elsewhere in this AddIn).
	/// </summary>
	public sealed class GitHistoryCodeLensRefresh : IDisposable
	{
		readonly OpenDevelopExtensibility extensibility;
		IDisposable solutionOpenedSubscription;
		IDisposable solutionClosedSubscription;
		GitHeadWatcher headWatcher;

		public GitHistoryCodeLensRefresh(OpenDevelopExtensibility extensibility)
		{
			this.extensibility = extensibility ?? throw new ArgumentNullException(nameof(extensibility));
		}

		public void Run()
		{
			solutionOpenedSubscription = MessageBus<SolutionOpenedMessageEventArgs>.Subscribe(OnSolutionOpened);
			solutionClosedSubscription = MessageBus<SolutionClosedMessageEventArgs>.Subscribe(OnSolutionClosed);
			FileUtility.FileSaved += OnFileSaved;
			ICSharpCode.GitAddIn.Workbench.RepositorySession.RepositoryCreated += OnRepositoryCreated;
			if (SD.ProjectService.CurrentSolution != null)
				CreateWatcherFor(SD.ProjectService.CurrentSolution.Directory);
		}

		void OnSolutionOpened(object sender, SolutionOpenedMessageEventArgs e) => CreateWatcherFor(e.Solution.Directory);

		void OnRepositoryCreated(string folder) => CreateWatcherFor(DirectoryName.Create(folder));

		void OnSolutionClosed(object sender, SolutionClosedMessageEventArgs e) => DisposeWatcher();

		void CreateWatcherFor(DirectoryName solutionDirectory)
		{
			DisposeWatcher();
			string wcRoot = Git.FindWorkingCopyRoot(solutionDirectory);
			if (wcRoot == null)
				return;
			try {
				headWatcher = new GitHeadWatcher(wcRoot);
				headWatcher.Changed += OnHeadChanged;
			} catch (Exception ex) {
				// A submodule/linked worktree's ".git" is a file, not a directory
				// (GitHeadWatcher's own doc comment) - FileSystemWatcher throws for that. No HEAD-
				// change refresh in that case; the file-saved trigger below still works.
				GitLog.Log.Warn("Git history lens: couldn't watch '" + wcRoot + "/.git' for HEAD changes. " + ex.Message);
			}
		}

		void DisposeWatcher()
		{
			if (headWatcher != null) {
				headWatcher.Changed -= OnHeadChanged;
				headWatcher.Dispose();
				headWatcher = null;
			}
		}

		void OnHeadChanged(object sender, EventArgs e) => Refresh();

		void OnFileSaved(object sender, FileNameEventArgs e) => Refresh();

		void Refresh()
		{
			GitBlame.ClearCache();
			extensibility.Editor().InvalidateCodeLenses<GitHistoryCodeLensProvider>();
		}

		public void Dispose()
		{
			solutionOpenedSubscription?.Dispose();
			solutionClosedSubscription?.Dispose();
			FileUtility.FileSaved -= OnFileSaved;
			ICSharpCode.GitAddIn.Workbench.RepositorySession.RepositoryCreated -= OnRepositoryCreated;
			DisposeWatcher();
		}
	}
}
