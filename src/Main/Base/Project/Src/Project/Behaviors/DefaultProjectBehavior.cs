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
using System.IO;
using System.Linq;
using System.Xml.Linq;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Workbench;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Gui.OptionPanels;
using ICSharpCode.SharpDevelop.Project.Converter;
using ICSharpCode.SharpDevelop.Project.HotReload;

namespace ICSharpCode.SharpDevelop.Project
{
	public sealed class DefaultProjectBehavior : ProjectBehavior
	{
		public DefaultProjectBehavior(AbstractProject project)
			: base(project)
		{
		}
		
		new AbstractProject Project {
			get {
				return (AbstractProject)base.Project;
			}
		}
		
		public override bool IsStartable {
			get { return false; }
		}
		
		public override void Start(bool withDebugging)
		{
			StartCore(withDebugging, enableHotReload: false);
		}

		public override void StartWithHotReload(bool withDebugging)
		{
			StartCore(withDebugging, enableHotReload: true);
		}

		void StartCore(bool withDebugging, bool enableHotReload)
		{
			if (!WorkspaceTrust.Demand(TrustCapability.RunProgram)) {
				SD.MessageService.ShowWarning(WorkspaceTrust.DescribeDenial(TrustCapability.RunProgram));
				return;
			}
			ProcessStartInfo psi;
			try {
				// we have to call CreateStartInfo through IProject, because otherwise the
				// project behavior chain would not be processed!
				psi = Project.CreateStartInfo();
			} catch (ProjectStartException ex) {
				if (withDebugging) {
					// A failure here (e.g. the build output is missing/stale) happens BEFORE
					// SD.Debugger.Start() is ever called, so none of WindowsDebugger.StartAsync's
					// own error handling (printing to the Debug output channel, activating it,
					// clearing a stale paused-line marker) runs - the message box below was the
					// ONLY feedback, and it left the Debug output channel looking untouched/empty
					// as if nothing had even been attempted. Route through the same reporting path
					// a debugger-level failure uses, so "debug failed" always looks the same to the
					// user regardless of which layer the failure came from.
					BaseDebuggerService.PrintDebugMessage("ERROR: " + ex.Message + "\n");
					BaseDebuggerService.ActivateDebugCategory();
				} else {
					SD.MessageService.ShowError(ex.Message);
				}
				return;
			}
			if (enableHotReload && !HotReloadService.TryConfigureLaunch(Project, psi, withDebugging)) {
				SD.MessageService.ShowError("Hot Reload could not be enabled for the selected project. See the application log for details.");
				return;
			}
			if (withDebugging) {
				SD.Debugger.Start(psi);
			} else {
				SD.Debugger.StartWithoutDebugging(psi);
			}
		}
		
		public override ProcessStartInfo CreateStartInfo()
		{
			throw new NotSupportedException();
		}
		
		public override ItemType GetDefaultItemType(string fileName)
		{
			return ItemType.None;
		}
		
		public override ProjectItem CreateProjectItem(IProjectItemBackendStore item)
		{
			// Also of a project without .NET, such as a Node project: only file items lead from an open file to its project.
			return Project.AvailableFileItemTypes.Contains(item.ItemType) ? new FileProjectItem(Project, item) : new UnknownProjectItem(Project, item);
		}
		
		public override IEnumerable<CompilerVersion> GetAvailableCompilerVersions()
		{
			return Enumerable.Empty<CompilerVersion>();
		}
		
		public override void UpgradeProject(CompilerVersion newVersion, TargetFramework newFramework)
		{
			throw new NotSupportedException();
		}
		
		public override void SavePreferences(Properties preferences)
		{
			SD.MainThread.VerifyAccess();
			
			// breakpoints and files
			preferences.SetList("bookmarks", SD.BookmarkManager.GetProjectBookmarks(Project));
			List<string> files = new List<string>();
			foreach (var fileName in SD.FileService.OpenPrimaryFiles) {
				if (fileName != null && Project.IsFileInProject(fileName)) {
					files.Add(fileName);
				}
			}
			preferences.SetList("openFiles", files);
			// Pinned tabs come back pinned. Their order among themselves is not saved: they are pinned again in the
			// order the files are reopened.
			List<string> pinnedFiles = new List<string>();
			foreach (var window in SD.Workbench.WorkbenchWindowCollection) {
				if (!window.IsPinned)
					continue;
				foreach (var viewContent in window.ViewContents) {
					var fileName = viewContent.PrimaryFileName;
					if (fileName != null && Project.IsFileInProject(fileName) && !pinnedFiles.Contains(fileName))
						pinnedFiles.Add(fileName);
				}
			}
			preferences.SetList("pinnedFiles", pinnedFiles);
		}
		
		// The window that the last project's files left active; the next project of the solution may take the focus from it.
		static readonly WeakReference<IWorkbenchWindow> restoredWindow = new WeakReference<IWorkbenchWindow>(null);

		public override void ProjectLoaded()
		{
			SD.MainThread.VerifyAccess();
			
			var memento = Project.Preferences;
			foreach (var mark in memento.GetList<ICSharpCode.SharpDevelop.Editor.Bookmarks.SDBookmark>("bookmarks")) {
				SD.BookmarkManager.AddMark(mark);
			}
			List<string> filesToOpen = new List<string>();
			foreach (string fileName in memento.GetList<string>("openFiles")) {
				if (File.Exists(fileName)) {
					filesToOpen.Add(fileName);
				}
			}
			var pinnedFiles = new HashSet<string>(memento.GetList<string>("pinnedFiles"), StringComparer.OrdinalIgnoreCase);
			var activeAtLoad = SD.Workbench.ActiveWorkbenchWindow;
			_ = System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
				System.Windows.Threading.DispatcherPriority.Loaded,
				new Action(
					delegate {
						// The solution may be closed again by now: its files do not belong into the next one.
						if (filesToOpen.Count == 0 || Project.IsDisposed)
							return;
						// A document opened since the project was loaded is what the user is looking at: restore behind it.
						var active = SD.Workbench.ActiveWorkbenchWindow;
						bool keepActive = active != null && active != activeAtLoad
							&& !(restoredWindow.TryGetTarget(out var restored) && restored == active);
						NavigationService.SuspendLogging();
						foreach (string file in filesToOpen) {
							// The default for the file may have changed since it was open here.
							if (OtherProgramFiles.Contains(FileName.Create(file)))
								continue;
							var viewContent = SD.FileService.OpenFile(FileName.Create(file), switchToOpenedView: !keepActive);
							if (pinnedFiles.Contains(file) && viewContent != null && viewContent.WorkbenchWindow != null)
								viewContent.WorkbenchWindow.IsPinned = true;
						}
						if (!keepActive)
							restoredWindow.SetTarget(SD.Workbench.ActiveWorkbenchWindow);
						NavigationService.ResumeLogging();
					}));
			// HAS_UNO: file reopening deferred — no workbench file service available at startup
		}
	}
}
