using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.LanguageServices.Lsp;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// A folder opened instead of a solution, independent of MSBuild. Two kinds of folder are recognised, and one folder can
	/// be both: a JavaScript/TypeScript folder (a root-level package.json or tsconfig.json, run through
	/// <see cref="NodeScriptRunner"/>) and a folder of C# file-based apps (<see cref="FileBasedApps.IsEntryPoint"/>, a .cs
	/// file that runs by itself, and no project or solution beside it, run through <see cref="FileBasedAppRunner"/>). A language can also
	/// register root-level marker files (<see cref="FolderMarkersPath"/>, such as Python's pyproject.toml): such a folder opens
	/// for its language servers and its files' own Run commands.
	/// </summary>
	public static class FolderWorkspace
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

		/// <summary>
		/// The file that identifies <paramref name="directory"/> as a folder workspace and establishes trust for it: its
		/// JavaScript/TypeScript manifest, else its first C# file-based app; null when the folder is neither.
		/// </summary>
		public static string FindTrustFile(string directory)
			=> FindManifest(directory) ?? FindLanguageMarker(directory) ?? FileBasedApps.FindEntryPoints(directory).FirstOrDefault();

		/// <summary>
		/// Whether the Folder View leaves out a folder of this name, with everything in it: Git's own data and the installed
		/// packages. Every other folder, hidden ones and build output included, is shown, and watched for changes.
		/// </summary>
		public static bool IsLeftOutOfFolderView(string directoryName)
			=> directoryName is ".git" or "node_modules";

		/// <summary>Every file the Folder View shows under <paramref name="directory"/>. Links to folders are not followed, and what cannot be read is left out.</summary>
		public static IEnumerable<string> EnumerateFiles(string directory)
			=> new System.IO.Enumeration.FileSystemEnumerable<string>(directory, (ref System.IO.Enumeration.FileSystemEntry entry) => entry.ToFullPath(),
				new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System }) {
				ShouldIncludePredicate = (ref System.IO.Enumeration.FileSystemEntry entry) => !entry.IsDirectory,
				ShouldRecursePredicate = (ref System.IO.Enumeration.FileSystemEntry entry) => !IsLeftOutOfFolderView(entry.FileName.ToString())
					&& (entry.Attributes & FileAttributes.ReparsePoint) == 0,
			};

		/// <summary>The add-in tree path of the root-level file names languages register as folder markers.</summary>
		public const string FolderMarkersPath = "/Workspace/FolderMarkers";

		/// <summary>
		/// Returns a root-level file whose name a language registers under <see cref="FolderMarkersPath"/> (an extension's
		/// <c>ProjectLanguage.FolderMarkers</c>, such as Python's pyproject.toml), or null.
		/// </summary>
		public static string FindLanguageMarker(string directory)
		{
			if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
				return null;
			// No add-in tree outside the running IDE (unit tests of the folder rules): no language registered a marker.
			if (ServiceSingleton.ServiceProvider.GetService(typeof(IAddInTree)) == null)
				return null;
			IEnumerable<string> names;
			try {
				names = AddInTree.BuildItems<string>(FolderMarkersPath, null, false);
			} catch (TreePathNotFoundException) {
				return null;
			}
			return FindMarker(directory, names);
		}

		/// <summary>
		/// The first of <paramref name="names"/> that is a plain file name and names a file in <paramref name="directory"/>, or that is
		/// <c>*.ext</c> and one of its files has that extension.
		/// </summary>
		public static string FindMarker(string directory, IEnumerable<string> names)
		{
			foreach (string name in names ?? Enumerable.Empty<string>()) {
				if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || name is "." or "..")
					continue;
				if (name.StartsWith("*.", StringComparison.Ordinal)) {
					if (FirstWithExtension(directory, name.Substring(1)) is { } found)
						return found;
					continue;
				}
				string path = Path.Combine(directory, name);
				if (File.Exists(path))
					return path;
			}
			return null;
		}

		static string FirstWithExtension(string directory, string extension)
		{
			try {
				return Directory.EnumerateFiles(directory)
					.Where(file => string.Equals(Path.GetExtension(file), extension, StringComparison.OrdinalIgnoreCase))
					.OrderBy(file => file, StringComparer.Ordinal).FirstOrDefault();
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				return null;
			}
		}

		/// <summary>One entry of the Projects pad's Switch Views button: a solution, or the Folder View when <see cref="SolutionFile"/> is null.</summary>
		/// <param name="NewProjectSdk">
		/// Set when <see cref="SolutionFile"/> is a project file still to be created (<see cref="CreateProjectFile"/>) with this
		/// MSBuild SDK before it opens.
		/// </param>
		public sealed record View(string SolutionFile, bool IsCurrent, string NewProjectSdk = null);

		/// <summary>A language that can give a folder a project file: <see cref="Sdk"/> once one of <see cref="Markers"/> is at its top level.</summary>
		public sealed record ProjectFileKind(string Extension, string Sdk, IReadOnlyList<string> Markers);

		/// <summary>
		/// What the Projects pad's Switch Views button offers, current view first, like Visual Studio's Solution Explorer: the
		/// Folder View of the open folder and the solutions at its top level; or, with a solution open, that solution, the
		/// other solutions beside it and the Folder View of its directory when that is a folder workspace. Empty when neither
		/// is open. With <paramref name="projectExtensions"/> (such as ".pyproj"), the project files at the same top level follow
		/// the solutions, so a folder with a pyproject.toml and a .pyproj opens either way. Left out: a project file with a
		/// solution of the same name beside it (the solution is its view, and opening the project alone saves one), and
		/// <paramref name="openProjects"/> (full paths), as the open solution shows them already.
		/// </summary>
		/// <remarks>
		/// A folder with no solution at its top level ends its views with the project files <paramref name="newProjectFiles"/>
		/// can give it: one per kind whose marker the folder has and whose extension no file at its top level has, named after
		/// the folder. A folder with a solution has a project system already, and the entries would only be noise.
		/// </remarks>
		public static IReadOnlyList<View> Views(string solutionFile, string folderRoot, IEnumerable<string> projectExtensions = null,
			IEnumerable<string> openProjects = null, IEnumerable<ProjectFileKind> newProjectFiles = null)
		{
			var views = new List<View>();
			var extensions = (projectExtensions ?? Enumerable.Empty<string>()).Where(e => !string.IsNullOrEmpty(e)).ToArray();
			var open = new HashSet<string>((openProjects ?? Enumerable.Empty<string>()).Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase);
			if (!string.IsNullOrEmpty(folderRoot)) {
				views.Add(new View(null, true));
				views.AddRange(FindSolutions(folderRoot).Concat(ProjectViews(folderRoot, extensions)).Select(file => new View(file, false)));
				string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderRoot));
				foreach (var kind in FindSolutions(root).Count > 0 ? Enumerable.Empty<ProjectFileKind>() : newProjectFiles ?? Enumerable.Empty<ProjectFileKind>()) {
					if (string.IsNullOrEmpty(kind.Extension) || string.IsNullOrEmpty(kind.Sdk) || FindMarker(root, kind.Markers) == null
						|| FindProjectFiles(root, new[] { kind.Extension }).Count > 0)
						continue;
					string file = Path.Combine(root, Path.GetFileName(root) + kind.Extension);
					if (!views.Any(v => string.Equals(v.SolutionFile, file, StringComparison.OrdinalIgnoreCase)))
						views.Add(new View(file, false, kind.Sdk));
				}
			} else if (!string.IsNullOrEmpty(solutionFile)) {
				views.Add(new View(solutionFile, true));
				string directory = Path.GetDirectoryName(solutionFile);
				views.AddRange(FindSolutions(directory).Concat(ProjectViews(directory, extensions))
					.Where(file => !string.Equals(Path.GetFullPath(file), Path.GetFullPath(solutionFile), StringComparison.OrdinalIgnoreCase)
						&& !open.Contains(Path.GetFullPath(file)))
					.Select(file => new View(file, false)));
				if (FindTrustFile(directory) != null)
					views.Add(new View(null, false));
			}
			return views;
		}

		/// <summary>
		/// Writes the project file of a <see cref="View.NewProjectSdk"/> view: only the SDK, whose defaults take every file
		/// of the folder. Fails when the file exists, so nothing is overwritten.
		/// </summary>
		public static void CreateProjectFile(string path, string sdk)
		{
			ArgumentException.ThrowIfNullOrEmpty(path);
			if (string.IsNullOrEmpty(sdk) || sdk.IndexOfAny(new[] { '"', '<', '>', '&' }) >= 0)
				throw new ArgumentException("Not an MSBuild SDK name: " + sdk, nameof(sdk));
			using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
			using var writer = new StreamWriter(stream);
			writer.Write("<Project Sdk=\"" + sdk + "\" />\n");
		}

		static IEnumerable<string> ProjectViews(string directory, IReadOnlyCollection<string> extensions)
		{
			var solutions = new HashSet<string>(FindSolutions(directory).Select(Path.GetFileNameWithoutExtension), StringComparer.OrdinalIgnoreCase);
			return FindProjectFiles(directory, extensions).Where(file => !solutions.Contains(Path.GetFileNameWithoutExtension(file)));
		}

		/// <summary>The files with one of <paramref name="extensions"/> at the top level of <paramref name="directory"/>, in ordinal order.</summary>
		public static IReadOnlyList<string> FindProjectFiles(string directory, IReadOnlyCollection<string> extensions)
		{
			if (extensions == null || extensions.Count == 0 || string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
				return Array.Empty<string>();
			try {
				return Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
					.Where(path => extensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
					.OrderBy(path => path, StringComparer.Ordinal)
					.ToList();
			} catch (IOException) {
				return Array.Empty<string>();
			} catch (UnauthorizedAccessException) {
				return Array.Empty<string>();
			}
		}

		/// <summary>The .sln and .slnx files at the top level of <paramref name="directory"/>, in ordinal order.</summary>
		public static IReadOnlyList<string> FindSolutions(string directory)
		{
			if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
				return Array.Empty<string>();
			try {
				return Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
					.Where(path => path.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
					.OrderBy(path => path, StringComparer.Ordinal)
					.ToList();
			} catch (IOException) {
				return Array.Empty<string>();
			} catch (UnauthorizedAccessException) {
				return Array.Empty<string>();
			}
		}

		/// <summary>Returns a root-level JavaScript/TypeScript manifest, package.json or tsconfig.json.</summary>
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

		/// <summary>
		/// Whether <paramref name="directory"/> can be opened as a folder workspace: any existing folder, as in Visual Studio Code,
		/// except the root of a drive and the user's home folder, which are too broad to scan or to trust.
		/// </summary>
		public static bool CanOpen(string directory)
		{
			if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
				return false;
			string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
			var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
			if (Path.GetPathRoot(full) is { } root && string.Equals(Path.TrimEndingDirectorySeparator(root), full, comparison))
				return false;
			string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			return string.IsNullOrEmpty(home) || !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(home)), full, comparison);
		}

		/// <summary>
		/// The path workspace trust is established from: the folder's trust file (<see cref="FindTrustFile"/>), else the folder
		/// itself with a trailing separator, whose directory is the folder (WorkspaceTrust takes the directory of the path it is given).
		/// </summary>
		public static string TrustAnchor(string directory)
			=> FindTrustFile(directory) is { } file
				? Path.GetFullPath(file)
				: Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;

		/// <summary>Opens a folder after the existing workspace has agreed to close.</summary>
		public static bool Open(string directory)
		{
			SD.MainThread.VerifyAccess();
			if (!CanOpen(directory))
				return false;
			string anchor = TrustAnchor(directory);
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
			WorkspaceTrustPrompt.Establish(SD.GetService<IWorkspaceTrustService>(), anchor);
			LspServiceManager.ChangeFolder(new Session(fullRoot));
			Changed(null, EventArgs.Empty);
			return true;
		}

		/// <summary>
		/// F5 (<paramref name="withDebugger"/>) and Ctrl+F5 for the open folder. The file in the active editor starts when it runs
		/// by itself (<see cref="FileRunners"/>); otherwise F5 debugs the folder's launch.json configuration when a debugger
		/// handles one, a JavaScript/TypeScript folder runs its start script or main file, and any other folder starts the only
		/// file at its top that runs by itself. Tells the user why when nothing can run; returns false then.
		/// </summary>
		public static bool Start(string root, string activeFile, bool withDebugger)
		{
			string file = ChooseFile(root, activeFile, FindManifest(root) != null, FileRunners.All(), out string problem);
			bool active = file != null && string.Equals(file, activeFile, StringComparison.Ordinal);
			if (withDebugger && !active && ICSharpCode.SharpDevelop.Debugging.LaunchJsonDebugging.TryStart(root))
				return true;
			if (file != null)
				return FileRunners.Start(file, withDebugger);
			if (problem != null) {
				SD.MessageService.ShowError(problem);
				return false;
			}
			return withDebugger ? NodeScriptRunner.TryDebug(root) : NodeScriptRunner.TryRun(root);
		}

		/// <summary>
		/// The file F5 starts in <paramref name="root"/>: the active file when it runs by itself, as a C# file-based app or with one
		/// of <paramref name="runners"/>; else, unless the folder is a JavaScript/TypeScript folder (<paramref name="hasManifest"/>),
		/// the only such file at its top. Null with <paramref name="problem"/> set when the choice is the user's; null without it
		/// when the folder's Node scripts run instead.
		/// </summary>
		public static string ChooseFile(string root, string activeFile, bool hasManifest, IReadOnlyCollection<ExtensionFileRunner> runners, out string problem)
		{
			problem = null;
			if (activeFile != null && ContainsFile(root, activeFile) && FileRunners.CanRun(activeFile, runners))
				return activeFile;
			if (hasManifest)
				return null;
			var files = FileRunners.Find(root, runners);
			if (files.Count == 1)
				return files[0];
			problem = files.Count == 0
				? "This folder has no file F5 can start: open a .cs file with top-level statements or a Main method, or run a file with its language's own Run command."
				: "This folder has several files F5 can start: open the one to run, then start it again.";
			return null;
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
