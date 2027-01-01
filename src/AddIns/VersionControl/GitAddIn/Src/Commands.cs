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
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.Core;
using ICSharpCode.GitAddIn.Repositories;
using ICSharpCode.GitAddIn.Workbench;
using ICSharpCode.GitAddIn.Workbench.Views;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Services;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.GitAddIn
{
	/// <summary>
	/// A Git command of the Solution Explorer's context menus: runs on the node's path, after saving what it affects. With a git
	/// that is not <see cref="Git.IsComplete"/>, the views are not there and git's own output is shown.
	/// </summary>
	public abstract class GitCommand : Command
	{
		protected static CommandConfiguration Configure(string label, string icon) => new(label) {
			Icon = icon,
			Placements = [
				CommandPlacement.KnownPlacements.SolutionExplorerFileContextMenu,
				CommandPlacement.KnownPlacements.SolutionExplorerFolderContextMenu,
				CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu,
				CommandPlacement.KnownPlacements.SolutionExplorerSolutionContextMenu,
			],
		};

		protected abstract Task RunAsync(string filename, CancellationToken cancellationToken);

		/// <summary>Whether unsaved files matter to the command, so that they are saved first.</summary>
		protected virtual bool UsesFiles => true;

		/// <summary>Whether the command on a project or solution is about the files in its folder, not only about its own file.</summary>
		protected virtual bool TakesWholeProject => false;

		/// <summary>For <see cref="GitGuiWrapper"/>, which runs it on the main thread once git exits successfully.</summary>
		protected static Action ForgetStatus(string filename) => () => GitStatusService.ClearCachedStatus(filename);

		/// <summary>Shows the repository of the file or folder in the Git Changes window.</summary>
		protected static Task ShowChangesAsync(string filename) => SD.MainThread.InvokeAsync(() => {
			RepositorySession.Current.Start(filename);
			ChangesToolWindow.Show(true);
		});

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			string nodeFileName = await context.GetSelectedPathAsync(cancellationToken);
			if (string.IsNullOrEmpty(nodeFileName))
				return;
			var shell = Extensibility.Shell();
			if (!Git.IsInWorkingCopy(nodeFileName)) {
				await shell.ShowPromptAsync(Texts.L("NotInWorkingCopy", nodeFileName), PromptOptions.InformationConfirm with { Title = "Git" }, cancellationToken);
				return;
			}
			var documents = Extensibility.Documents();
			List<string> unsavedFiles = UsesFiles ? await SD.MainThread.InvokeAsync(() => UnsavedFiles.Under(nodeFileName, TakesWholeProject)) : [];
			if (unsavedFiles.Count > 0) {
				var saveOrCancel = new PromptOptions<bool> { Choices = { { Texts.L("Unsaved"), true }, { Texts.L("Cancel"), false } }, DismissedReturns = false };
				if (!await shell.ShowPromptAsync(Texts.L("UnsavedQuestion") + "\n\n"
					+ string.Join("\n", unsavedFiles.Take(10).Select(Path.GetFileName)) + (unsavedFiles.Count > 10 ? "\n…" : ""), saveOrCancel, cancellationToken))
					return;
				foreach (string file in unsavedFiles)
					await documents.SaveDocumentAsync(file, cancellationToken);
			}
			await RunAsync(nodeFileName, cancellationToken);
		}
	}

	static class UnsavedFiles
	{
		/// <summary>The open files at or below the path of a node with unsaved changes, whatever they are open in. On the main thread.</summary>
		/// <param name="wholeProject">Whether the node of a project or solution stands for its folder, not only for its file.</param>
		public static List<string> Under(string nodeFileName, bool wholeProject)
		{
			if (wholeProject && SD.ProjectService.CurrentSolution is { } solution)
				nodeFileName = AffectedFiles.FolderOf(nodeFileName, solution.Projects.Select(project => project.FileName.ToString()).Append(solution.FileName.ToString()));
			return AffectedFiles.Under(nodeFileName, SD.FileService.OpenedFiles.Where(file => file.IsDirty && !file.IsUntitled).Select(file => file.FileName.ToString()));
		}
	}

	[Contribution]
	public sealed class GitCommitCommand : GitCommand
	{
		public override CommandConfiguration CommandConfiguration => Configure("Git ${res:AddIns.Subversion.Commit}...", "Svn.Commit");

		protected override bool TakesWholeProject => true;

		protected override Task RunAsync(string filename, CancellationToken cancellationToken)
		{
			if (Git.IsComplete)
				return ShowChangesAsync(filename);
			GitGuiWrapper.Commit(filename, ForgetStatus(filename));
			return Task.CompletedTask;
		}
	}

	[Contribution]
	public sealed class GitDiffCommand : GitCommand
	{
		public override CommandConfiguration CommandConfiguration => Configure("Git ${res:AddIns.Subversion.Diff}...", "Svn.Diff");

		protected override async Task RunAsync(string filename, CancellationToken cancellationToken)
		{
			if (!Git.IsComplete) {
				GitGuiWrapper.Diff(filename, ForgetStatus(filename));
				return;
			}
			if (Directory.Exists(filename)) {
				await ShowChangesAsync(filename);
				return;
			}
			string message;
			try {
				message = await await SD.MainThread.InvokeAsync(() => RepositorySession.Current.ShowDiffAsync(filename)) ? null : Texts.L("FileUnchanged", Path.GetFileName(filename));
			} catch (GitException ex) {
				message = ex.Message;
			}
			if (message != null)
				await Extensibility.Shell().ShowPromptAsync(message, PromptOptions.InformationConfirm with { Title = "Git" }, cancellationToken);
		}
	}

	[Contribution]
	public sealed class GitLogCommand : GitCommand
	{
		public override CommandConfiguration CommandConfiguration => Configure("Git ${res:AddIns.Subversion.ShowLog}...", null);

		protected override Task RunAsync(string filename, CancellationToken cancellationToken)
		{
			GitGuiWrapper.Log(filename, ForgetStatus(filename));
			return Task.CompletedTask;
		}
	}

	/// <summary>The repository that holds the node, which may be a submodule, in the graph.</summary>
	[Contribution]
	public sealed class ShowInGitWorkbenchCommand : GitCommand
	{
		public override CommandConfiguration CommandConfiguration => Configure("${res:AddIns.Git.ShowInWorkbench}", null);

		protected override bool UsesFiles => false;

		protected override Task RunAsync(string filename, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => { WorkbenchViewContent.Show(filename); });
	}

	/// <summary>View &gt; Git Workbench: the repository of the open solution.</summary>
	[Contribution]
	public sealed class ShowGitWorkbenchCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Git Workbench") {
			ItemId = "GitWorkbench",
			Placements = [CommandPlacement.KnownPlacements.ViewMenu],
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => { WorkbenchViewContent.Show(null); });
	}
}
