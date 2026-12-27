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

using OpenDevelop.Extensibility;
using System.Threading;
using OpenDevelop.Extensibility.Workspaces;
using ICSharpCode.Core;
using ICSharpCode.GitAddIn.Workbench;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Services;
using System.Threading.Tasks;

namespace ICSharpCode.GitAddIn
{
	/// <summary>
	/// Adds files the IDE creates, copies or renames to the index and
	/// takes the ones it deletes out of it (see <see cref="AddInOptions"/>), through the new API's file system events.
	/// </summary>
	public class RegisterEventsCommand : IFileOperationListener
	{
		public void Run()
		{
			FileUtility.FileSaved += (sender, e) => {
				ClearStatusCacheAndInvalidate(e.FileName);
			};
		}

		Task IFileOperationListener.CreatedAsync(FileOperationEventArgs e, CancellationToken cancellationToken) => AddFileAsync(e.Path);

		Task IFileOperationListener.CopiedAsync(FileOperationEventArgs e, CancellationToken cancellationToken) => AddFileAsync(e.Path);

		Task IFileOperationListener.DeletedAsync(FileOperationEventArgs e, CancellationToken cancellationToken) => RemoveFileAsync(e.Path);

		Task IFileOperationListener.RenamedAsync(FileOperationEventArgs e, CancellationToken cancellationToken) => RenameFileAsync(e.SourcePath ?? e.Path, e.Path);

		async Task AddFileAsync(string fileName)
		{
			if (AddInOptions.AutomaticallyAddFiles)
				await Git.AddAsync(fileName);
			ClearStatusCacheAndInvalidate(fileName);
		}
		
		async Task RemoveFileAsync(string fileName)
		{
			if (!AddInOptions.AutomaticallyDeleteFiles) {
				RepositorySession.FilesChanged();
				return;
			}
			var status = GitStatusService.GetStatus(fileName);
			if (status == GitFileStatus.Added) {
				await Git.RemoveAsync(fileName, true);
			} else if (status == GitFileStatus.Deleted) {
				// Also what git says about a file that AddFileAsync named in the index and that is gone.
				await Git.ResetAsync(fileName);
			}
			ClearStatusCacheAndInvalidate(fileName);
		}
		
		async Task RenameFileAsync(string sourceFileName, string targetFileName)
		{
			if (AddInOptions.AutomaticallyAddFiles)
				await Git.AddAsync(targetFileName);
			ClearStatusCacheAndInvalidate(targetFileName);
			await RemoveFileAsync(sourceFileName);
		}
		
		static void ClearStatusCacheAndInvalidate(string fileName)
		{
			OverlayIconManager.Invalidate(fileName);
			RepositorySession.FilesChanged();
		}
	}
}
