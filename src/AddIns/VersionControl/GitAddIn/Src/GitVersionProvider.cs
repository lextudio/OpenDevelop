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
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;

using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;

namespace ICSharpCode.GitAddIn
{
	public class GitVersionProvider : IDocumentVersionProvider
	{
		public async Task<Stream> OpenBaseVersionAsync(FileName fileName)
		{
			if (!Git.IsInWorkingCopy(fileName))
				return null;
			
			string git = Git.FindGit();
			if (git == null)
				return null;
			
			string blobHash = await GetBlobHashAsync(git, fileName).ConfigureAwait(false);
			if (blobHash == null)
				return null;
			return await ReadOutputAsync(git, fileName, "cat-file", "blob", blobHash).ConfigureAwait(false);
		}
		
		internal static async Task<string> GetBlobHashAsync(string gitExe, FileName fileName)
		{
			using Stream output = await ReadOutputAsync(gitExe, fileName, "ls-tree", "HEAD", fileName.GetFileName()).ConfigureAwait(false);
			if (output == null)
				return null;
			using var reader = new StreamReader(output);
			string[] parts = reader.ReadLine()?.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
			return parts?.Length >= 3 && parts[2].Length == 40 ? parts[2] : null;
		}
		
		// Change markers are decoration: after this long the file simply has none.
		static readonly TimeSpan gitTimeout = TimeSpan.FromSeconds(30);

		/// <summary>The whole output of a git command run beside the file, or null when the file is gone or git does not finish.</summary>
		static async Task<Stream> ReadOutputAsync(string gitExe, FileName fileName, params string[] arguments)
		{
			if (!File.Exists(fileName))
				return null;
			
			using var runner = new ProcessRunner();
			runner.WorkingDirectory = fileName.GetParentDirectory();
			runner.RedirectStandardOutput = true;
			runner.Start(gitExe, arguments);
			var output = new MemoryStream();
			try {
				await runner.StandardOutput.CopyToAsync(output).WaitAsync(gitTimeout).ConfigureAwait(false);
			} catch (TimeoutException) {
				GitLog.Log.Warn($"git {arguments[0]} did not finish within {gitTimeout.TotalSeconds:0} s for {fileName}");
				runner.Kill();
				return null;
			}
			output.Position = 0;
			return output;
		}
		
		public IDisposable WatchBaseVersionChanges(FileName fileName, EventHandler callback)
		{
			if (!File.Exists(fileName))
				return null;
			if (!Git.IsInWorkingCopy(fileName))
				return null;
			
			string git = Git.FindGit();
			if (git == null)
				return null;
			
			return new BaseVersionChangeWatcher(fileName, Task.Run(() => GetBlobHashAsync(git, fileName)), callback);
		}
	}
	
	class BaseVersionChangeWatcher : IDisposable
	{
		EventHandler callback;
		FileName fileName;
		Task<string> hash;
		bool disposed;
		RepoChangeWatcher watcher;
		
		public BaseVersionChangeWatcher(FileName fileName, Task<string> hash, EventHandler callback)
		{
			string root = Git.FindWorkingCopyRoot(fileName);
			if (root == null)
				throw new InvalidOperationException(fileName + " must be under version control!");
			
			this.callback = callback;
			this.fileName = fileName;
			this.hash = hash;
			
			// .git can be a directory (normal clone) or a file (submodule / linked worktree).
			string gitDir = Path.Combine(root, ".git");
			if (File.Exists(gitDir))
			{
				// Resolve submodule .git file: "gitdir: ../../.git/modules/externals/OpenDevelop"
				string line = File.ReadAllText(gitDir).Trim();
				const string prefix = "gitdir: ";
				if (line.StartsWith(prefix, StringComparison.Ordinal))
					gitDir = Path.GetFullPath(Path.Combine(root, line.Substring(prefix.Length)));
			}
			
			watcher = RepoChangeWatcher.AddWatch(gitDir, HandleChanges);
		}
		
		// Runs on the UI thread, which must never wait for git.
		async void HandleChanges()
		{
			try {
				string git = Git.FindGit();
				if (git == null)
					return;
				Task<string> oldHash = hash;
				Task<string> newHash = hash = Task.Run(() => GitVersionProvider.GetBlobHashAsync(git, fileName));
				if (await newHash != await oldHash && !disposed) {
					GitLog.Log.Info(fileName + " was changed!");
					callback(this, EventArgs.Empty);
				}
			} catch (Exception ex) {
				GitLog.Log.Warn("Could not check the committed version of " + fileName, ex);
			}
		}
		
		public void Dispose()
		{
			disposed = true;
			watcher.ReleaseWatch(HandleChanges);
		}
	}
}
