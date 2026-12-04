using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.LanguageServices.Lsp;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>A folder-backed JavaScript/TypeScript workspace, independent of MSBuild solutions.</summary>
	public static class JavaScriptFolderWorkspace
	{
		public sealed class Session
		{
			readonly object scanGate = new();
			volatile bool closed;

			internal Session(string root) => Root = root;
			public string Root { get; }

			public T Scan<T>(Func<Func<bool>, T> scan)
			{
				lock (scanGate) {
					if (closed)
						throw new OperationCanceledException();
					return scan(() => closed);
				}
			}

			internal void Close()
			{
				closed = true;
				// A running filesystem walk observes closed between entries. Drain it before
				// announcing closure, including when the next folder has the same path.
				lock (scanGate) { }
			}
		}

		public static Session Current => LspServiceManager.Folder;
		public static string Root => Current?.Root;
		public static event EventHandler Changed = delegate { };

		/// <summary>Returns a root-level manifest used to identify and establish trust for the workspace.</summary>
		public static string FindManifest(string directory)
		{
			if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
				return null;
			foreach (var name in new[] { "package.json", "tsconfig.json" }) {
				string path = Path.Combine(directory, name);
				if (File.Exists(path))
					return path;
			}
			return null;
		}

		public static bool ContainsFile(string directory, string path)
		{
			if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(path))
				return false;
			var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
			// A lexical path inside the workspace remains a workspace document even when its
			// final component is a symlink to an external file. Also compare filesystem identity
			// for case aliases and links that resolve into the workspace.
			return IsUnder(Path.GetFullPath(directory), Path.GetFullPath(path), comparison)
				|| IsUnder(CanonicalPath(directory), CanonicalPath(path), comparison);
		}

		static bool IsUnder(string directory, string path, StringComparison comparison)
		{
			string root = Path.TrimEndingDirectorySeparator(directory);
			string prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
			return path.StartsWith(prefix, comparison);
		}

		// macOS volumes can be either case-sensitive or case-insensitive. realpath returns the
		// filesystem's actual spelling rather than guessing from the OS. Resolve the nearest
		// existing ancestor as well, so a not-yet-saved file still has the right directory identity.
		static string CanonicalPath(string path)
		{
			string full = Path.GetFullPath(path);
			if (!OperatingSystem.IsMacOS())
				return full;
			var missing = new Stack<string>();
			string probe = full;
			while (probe != null) {
				IntPtr resolved = RealPath(probe, IntPtr.Zero);
				if (resolved != IntPtr.Zero) {
					try {
						string result = Marshal.PtrToStringUTF8(resolved);
						foreach (string part in missing)
							result = Path.Combine(result, part);
						return result;
					} finally { Free(resolved); }
				}
				string parent = Path.GetDirectoryName(probe);
				if (parent == null || parent == probe)
					break;
				missing.Push(Path.GetFileName(probe));
				probe = parent;
			}
			return full;
		}

		[DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "realpath")]
		static extern IntPtr RealPath(string path, IntPtr resolved);
		[DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "free")]
		static extern void Free(IntPtr pointer);

		/// <summary>Opens a folder after the existing workspace has agreed to close.</summary>
		public static bool Open(string directory)
		{
			SD.MainThread.VerifyAccess();
			string manifest = FindManifest(directory);
			if (manifest == null)
				return false;
			string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
			// An editor may already have opened this folder's files as loose documents, before
			// there was a workspace. Close those views before changing trust or the LSP root.
			foreach (var window in SD.Workbench.WorkbenchWindowCollection.ToArray()) {
				if (window.ViewContents.Any(view => ContainsFile(fullRoot, view.PrimaryFileName?.ToString()))
				    && !window.CloseWindow(force: false))
					return false;
			}
			if (!SD.ProjectService.CloseSolution())
				return false;
			WorkspaceTrustPrompt.Establish(SD.GetService<IWorkspaceTrustService>(), Path.GetFullPath(manifest));
			LspServiceManager.ChangeFolder(new Session(fullRoot));
			Changed(null, EventArgs.Empty);
			return true;
		}

		/// <summary>Closes workspace documents, preserving the workspace if a user cancels a save prompt.</summary>
		public static bool Close(bool allowCancel = true)
		{
			SD.MainThread.VerifyAccess();
			string oldRoot = Root;
			if (oldRoot == null)
				return true;
			foreach (var window in SD.Workbench.WorkbenchWindowCollection.ToArray()) {
				if (window.ViewContents.Any(view => ContainsFile(oldRoot, view.PrimaryFileName?.ToString()))
				    && !window.CloseWindow(force: !allowCancel))
					return false;
			}
			LspServiceManager.ChangeFolder(null);
			SD.GetService<IWorkspaceTrustService>()?.SetCurrentWorkspace(null);
			Changed(null, EventArgs.Empty);
			return true;
		}
	}
}
