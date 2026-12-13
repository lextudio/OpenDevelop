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
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Services;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.GitAddIn
{
	/// <summary>A Git command of the Solution Explorer's context menus: runs on the node's path, after saving what it affects.</summary>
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

		protected abstract void Run(string filename, Action callback);

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			string nodeFileName = await context.GetSelectedPathAsync(cancellationToken);
			if (string.IsNullOrEmpty(nodeFileName))
				return;
			var shell = Extensibility.Shell();
			if (!Git.IsInWorkingCopy(nodeFileName)) {
				await shell.ShowPromptAsync(nodeFileName + " is not in a Git working copy.", PromptOptions.InformationConfirm with { Title = "Git" }, cancellationToken);
				return;
			}
			var documents = Extensibility.Documents();
			List<string> unsavedFiles = await UnsavedFilesAsync(documents, nodeFileName, cancellationToken);
			if (unsavedFiles.Count > 0) {
				var saveOrCancel = new PromptOptions<bool> { Choices = { { "Save files", true }, { "Cancel", false } }, DismissedReturns = false };
				if (!await shell.ShowPromptAsync("The version control operation would affect files with unsaved modifications.\n" +
					"You have to save those files before running the operation.", saveOrCancel, cancellationToken))
					return;
				foreach (string file in unsavedFiles)
					await documents.SaveDocumentAsync(file, cancellationToken);
			}
			// The wrapper runs the callback on the IDE's main thread once git exits successfully.
			Run(nodeFileName, () => GitStatusService.ClearCachedStatus(nodeFileName));
		}

		/// <summary>The open files under <paramref name="nodeFileName"/> with unsaved changes.</summary>
		static async Task<List<string>> UnsavedFilesAsync(OpenDevelop.Extensibility.Documents.DocumentsExtensibility documents, string nodeFileName, CancellationToken cancellationToken)
		{
			var unsavedFiles = new List<string>();
			foreach (string file in await documents.GetOpenDocumentPathsAsync(cancellationToken)) {
				if (FileUtility.IsUrl(file) || !FileUtility.IsBaseDirectory(nodeFileName, file))
					continue;
				var snapshot = await documents.GetOpenDocumentAsync(file, cancellationToken);
				if (snapshot != null && snapshot.IsDirty)
					unsavedFiles.Add(file);
			}
			return unsavedFiles;
		}
	}

	[Contribution]
	public sealed class GitCommitCommand : GitCommand
	{
		public override CommandConfiguration CommandConfiguration => Configure("Git ${res:AddIns.Subversion.Commit}...", "Svn.Commit");

		protected override void Run(string filename, Action callback) => GitGuiWrapper.Commit(filename, callback);
	}

	[Contribution]
	public sealed class GitDiffCommand : GitCommand
	{
		public override CommandConfiguration CommandConfiguration => Configure("Git ${res:AddIns.Subversion.Diff}...", "Svn.Diff");

		protected override void Run(string filename, Action callback) => GitGuiWrapper.Diff(filename, callback);
	}

	[Contribution]
	public sealed class GitLogCommand : GitCommand
	{
		public override CommandConfiguration CommandConfiguration => Configure("Git ${res:AddIns.Subversion.ShowLog}...", null);

		protected override void Run(string filename, Action callback) => GitGuiWrapper.Log(filename, callback);
	}
}
