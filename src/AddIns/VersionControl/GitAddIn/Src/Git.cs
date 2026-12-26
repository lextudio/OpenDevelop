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
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui;

namespace ICSharpCode.GitAddIn
{
	/// <summary>
	/// Description of Git.
	/// </summary>
	public class Git
	{
		public static bool IsInWorkingCopy(string fileName)
		{
			return FindWorkingCopyRoot(fileName) != null;
		}
		
		public static string FindWorkingCopyRoot(string fileName)
		{
			try {
				if (!Path.IsPathRooted(fileName))
					return null;
			} catch (ArgumentException) {
				return null;
			}
			if (!Directory.Exists(fileName))
				fileName = Path.GetDirectoryName(fileName);
			DirectoryInfo info = new DirectoryInfo(fileName);
			while (info != null) {
				var gitEntry = Path.Combine(info.FullName, ".git");
				// Normal working copies use a .git directory. Submodules and linked worktrees
				// use a .git text file that points at the real repository metadata directory.
				if (Directory.Exists(gitEntry) || File.Exists(gitEntry))
					return info.FullName;
				info = info.Parent;
			}
			return null;
		}
		
		public static Task AddAsync(string fileName)
		{
			string wcRoot = FindWorkingCopyRoot(fileName);
			if (wcRoot == null)
				return Task.FromResult(false);
			return RunGitAsync(wcRoot, "add", "--intent-to-add", AdaptFileName(wcRoot, fileName));
		}
		
		public static Task RemoveAsync(string fileName, bool indexOnly)
		{
			string wcRoot = FindWorkingCopyRoot(fileName);
			if (wcRoot == null)
				return Task.FromResult(false);
			if (indexOnly)
				return RunGitAsync(wcRoot, "rm", "--cached", AdaptFileName(wcRoot, fileName));
			else
				return RunGitAsync(wcRoot, "rm", AdaptFileName(wcRoot, fileName));
		}
		
		/// <summary>Lets the index say about the file what the last commit does: nothing when that does not have it.</summary>
		public static Task ResetAsync(string fileName)
		{
			string wcRoot = FindWorkingCopyRoot(fileName);
			if (wcRoot == null)
				return Task.FromResult(false);
			return RunGitAsync(wcRoot, "reset", "-q", "--", AdaptFileName(wcRoot, fileName));
		}

		public static string AdaptFileName(string wcRoot, string fileName)
		{
			string relFileName = FileUtility.GetRelativePath(wcRoot, fileName);
			return relFileName.Replace('\\', '/');
		}
		
		public static string AdaptFileNameForWorkingCopy(string fileName)
		{
			string wcRoot = FindWorkingCopyRoot(fileName);
			return wcRoot != null ? AdaptFileName(wcRoot, fileName) : fileName;
		}
		
		static SemaphoreSlim gitMutex = new SemaphoreSlim(1);
		
		public static async Task<int> RunGitAsync(string workingDir, params string[] arguments)
		{
			string git = FindGit();
			if (git == null)
				return 9009;
			// Wait until other git calls have finished running
			// This prevents git from failing due to a locked index when several files
			// are added concurrently
			await gitMutex.WaitAsync();
			try {
				// core.fsmonitor in a cloned repository's config names a command git runs (see workspace-trust.md).
				string[] hardened = new[] { "-c", "core.fsmonitor=false" }.Concat(arguments).ToArray();
				return await GitMessageView.RunAsync(workingDir, git, hardened);
			} finally {
				gitMutex.Release();
			}
		}
		
		/// <summary>
		/// Finds 'git.exe'
		/// </summary>
		public static string FindGit()
		{
			if (AddInOptions.PathToGit != null) {
				if (File.Exists(AddInOptions.PathToGit))
					return AddInOptions.PathToGit;
				return null;
			}
			
			string pathVariable = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
			string[] paths = pathVariable.Split(new[] { Path.PathSeparator }, StringSplitOptions.RemoveEmptyEntries);
			foreach (string path in paths) {
				try {
					foreach (string candidate in GetGitExecutableNames()) {
						string exe = Path.Combine(path, candidate);
						if (File.Exists(exe))
							return exe;
					}
					if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
						string cmd = Path.Combine(path, "git.cmd");
						if (File.Exists(cmd)) {
							string exe = Path.Combine(path, "..\\bin\\git.exe");
							if (File.Exists(exe))
								return exe;
						}
					}
				} catch (ArgumentException) {
					// ignore invalid entries in PATH
				}
			}
			if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
				string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolderOption.DoNotVerify);
				string gitExe = Path.Combine(programFiles, @"git\bin\git.exe");
				if (File.Exists(gitExe))
					return gitExe;
			}
			return null;
		}
		
		static string[] GetGitExecutableNames()
		{
			return RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
				? new[] { "git.exe", "git.cmd", "git.bat" }
				: new[] { "git" };
		}
		
		/// <summary>
		/// Checks whether 'git.exe' is available at the given path.
		/// </summary>
		public static bool IsGitPath(string path)
		{
			foreach (string candidate in GetGitExecutableNames()) {
				if (File.Exists(Path.Combine(path, candidate)))
					return true;
			}
			return false;
		}
		
		public static bool IsGitExecutable(string path)
		{
			if (string.IsNullOrEmpty(path) || !File.Exists(path))
				return false;
			string fileName = Path.GetFileName(path);
			foreach (string candidate in GetGitExecutableNames()) {
				if (string.Equals(fileName, candidate, RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
					return true;
			}
			return false;
		}
		
		/*
		/// <summary>
		/// Runs git and returns the output if successful (exit code 0).
		/// If not successful, returns null and displays output to message view.
		/// </summary>
		public static string RunGit(string workingDir, string arguments)
		{
			return RunGit(workingDir, arguments, false);
		}
		
		public static string RunGit(string workingDir, string arguments, bool ignoreNothingToCommitError)
		{
			using (AsynchronousWaitDialog dlg = AsynchronousWaitDialog.ShowWaitDialog("git " + arguments, true)) {
				ProcessRunner runner = new ProcessRunner();
				dlg.Cancelled += delegate {
					runner.Kill();
				};
				runner.WorkingDirectory = workingDir;
				string git = FindGit();
				if (git == null) ...
				runner.Start(git, arguments);
				runner.WaitForExit();
				if (runner.ExitCode == 0) {
					return runner.StandardOutput;
				} else {
					GitMessageView.Category.ClearText();
					GitMessageView.AppendLine("$ git " + arguments);
					GitMessageView.AppendLine(runner.StandardOutput);
					GitMessageView.AppendLine(runner.StandardError);
					GitMessageView.AppendLine("Failed with exit code " + runner.ExitCode);
					return null;
				}
			}
		}
		 */
	}
}
