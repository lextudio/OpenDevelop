#nullable enable
// IProjectBrowserService implementation for OpenDevelop, using SharpDevelop's own native
// IProject/MSBuildBasedProject APIs (project.Items.Add/Remove + project.Save()) rather than raw
// .csproj XML manipulation. It calls SharpDevelop's own IProjectService (SDProjectService) and
// real MSBuildBasedProject directly. See doc/technotes/solution-explorer.md.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;

using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.SharpDevelop.Services
{
	internal sealed class SharpDevelopProjectBrowserService : IProjectBrowserService
	{
		public string CreateFolder(string targetDirectory, string baseName = "NewFolder")
		{
			var path = ResolveUniquePath(targetDirectory, baseName, extension: null, isDirectory: true);
			Directory.CreateDirectory(path);
			// The tree shows the folders of the files a project has, so the project names this one, as Visual Studio does.
			if (FindProjectOfFolder(path) is MSBuildBasedProject project && ProjectFolders.IncludeOf(project.Directory.ToString(), path) is { } include) {
				project.Items.Add(new FileProjectItem(project, ItemType.Folder, include));
				SaveChanges([project]);
			}
			return path;
		}

		public string CreateFile(string targetDirectory, string? name = null)
		{
			if (name != null)
				return WriteNewFile(Path.Combine(targetDirectory, name));
			var projectExtension = (FindProjectOfFolder(Path.Combine(targetDirectory, "NewFile")) ?? SD.ProjectService.CurrentProject)?.FileName.GetExtension();
			var language = SD.ProjectService.ProjectBindings.FirstOrDefault(binding => string.Equals(binding.ProjectFileExtension, projectExtension, StringComparison.OrdinalIgnoreCase));
			var extension = language?.CodeFileExtensions.FirstOrDefault() ?? ".cs";
			return WriteNewFile(ResolveUniquePath(targetDirectory, "NewFile", extension, isDirectory: false));
		}

		private static string WriteNewFile(string path)
		{
			using (var file = new StreamWriter(new FileStream(path, FileMode.CreateNew))) {
				// The F# compiler refuses a file without a module or namespace.
				if (string.Equals(Path.GetExtension(path), ".fs", StringComparison.OrdinalIgnoreCase))
					file.Write("module " + NewFileName.ModuleOf(path) + "\n");
			}
			AddFilesToOwningProject([new NewFile(path)]);
			return path;
		}

		public void DiscardNewFile(string path)
		{
			var project = SD.ProjectService.FindProjectContainingFile(FileName.Create(path));
			CheckCanSave(project, [path]);
			File.Delete(path);
			if (project == null)
				return;
			foreach (var item in project.Items.CreateSnapshot().OfType<FileProjectItem>().Where(item => IsAt(item, path, isDirectory: false)).ToList())
				project.Items.Remove(item);
			KeepEmptiedFolder(project, path);
			SaveChanges([project]);
		}

		public void AddCreatedFiles(IEnumerable<string> paths) => AddFilesToOwningProject(paths.Select(path => new NewFile(path)));

		public IReadOnlyList<string> ImportExistingFiles(string targetDirectory, IEnumerable<string> sourcePaths)
		{
			var added = new List<NewFile>();
			var sources = sourcePaths.Where(File.Exists).Distinct().Select(path => (Path: path, Dependents: GetDependentFiles(path))).ToArray();
			CheckCanSave(FindProjectOfFolder(targetDirectory), sources.Select(source => source.Path));
			try {
				foreach (var (sourcePath, dependents) in sources) {
					if (sources.Any(other => other.Dependents.Any(path => FileUtility.IsEqualFileName(path, sourcePath))))
						continue; // comes along with the file it depends on

					Directory.CreateDirectory(targetDirectory);
					var copies = GetFreePaths(targetDirectory, sourcePath, dependents);
					var newName = Path.GetFileName(copies[0].NewPath);
					foreach (var (oldPath, newPath) in copies) {
						added.Add(DescribeAt(oldPath, newPath, oldPath != sourcePath ? newName : null));
						File.Copy(oldPath, newPath);
					}
				}
			} catch {
				foreach (var file in added) // nothing was there before
					File.Delete(file.Path);
				throw;
			}
			AddFilesToOwningProject(added);
			return added.Where(file => file.DependentUpon == null).Select(file => file.Path).ToArray();
		}

		/// <summary>Where a file and those that depend on it go in the folder: under their names, or all with the same number behind the name when one of them is there already.</summary>
		private static IReadOnlyList<(string OldPath, string NewPath)> GetFreePaths(string targetDirectory, string path, IReadOnlyList<string> dependents)
		{
			var name = Path.GetFileName(path);
			for (int number = 0; ; number++) {
				var newName = Path.GetFileNameWithoutExtension(name) + (number == 0 ? "" : number.ToString()) + Path.GetExtension(name);
				var paths = new List<(string OldPath, string NewPath)> { (path, Path.Combine(targetDirectory, newName)) };
				paths.AddRange(dependents.Where(dependent => DependentFiles.HasNameOf(Path.GetFileName(dependent), name))
					.Select(dependent => (dependent, Path.Combine(targetDirectory, DependentFiles.Rename(Path.GetFileName(dependent), name, newName)))));
				if (paths.Any(file => File.Exists(file.NewPath)))
					continue;
				paths.AddRange(dependents.Where(dependent => !DependentFiles.HasNameOf(Path.GetFileName(dependent), name))
					.Select(dependent => (dependent, ResolveUniquePath(targetDirectory, Path.GetFileNameWithoutExtension(dependent), Path.GetExtension(dependent), isDirectory: false))));
				return paths;
			}
		}

		/// <summary>A file to add to a project, with what the project it comes from says about it.</summary>
		/// <param name="IsListed">That project lists its files, so what it does not say about this one is meant.</param>
		private sealed record NewFile(string Path, ItemType? ItemType = null, IReadOnlyList<(string Name, string Value)>? Metadata = null, string? DependentUpon = null, bool IsListed = false);

		/// <summary>Read before the file moves or its project changes: then the items are created again.</summary>
		private static NewFile DescribeAt(string path, string newPath, string? dependentUpon)
		{
			var fileName = FileName.Create(path);
			var item = SD.ProjectService.FindProjectContainingFile(fileName)?.FindFile(fileName);
			return new NewFile(newPath, item?.ItemType,
				item?.MetadataNames.Where(name => name is not ("DependentUpon" or "Link")).Select(name => (name, item.GetEvaluatedMetadata(name))).ToArray(), dependentUpon,
				IsListed: item?.Project is MSBuildBasedProject { IsSdkStyleProject: false });
		}

		/// <summary>For a project that lists its files: what neither the user nor the project the file comes from says about it, told from its name and content.</summary>
		private static NewFile Complete(IProject project, NewFile file, ILookup<string, string> parents)
		{
			if (file.IsListed)
				return file;
			var path = file.Path;
			if (string.IsNullOrEmpty(file.DependentUpon) && parents[path].FirstOrDefault() is { } parent)
				file = file with { DependentUpon = Path.GetFileName(parent) };
			var itemType = file.ItemType ?? GetItemType(project, path);
			if (itemType != ItemType.Compile && itemType != ItemType.Page)
				return file;
			try {
				var designerPath = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".Designer" + Path.GetExtension(path));
				var (name, metadata) = DependentFiles.Describe(path, File.ReadAllText(path), File.Exists(designerPath) ? File.ReadAllText(designerPath) : null);
				var known = file.Metadata ?? [];
				return file with {
					ItemType = file.ItemType ?? (name == null ? itemType : new ItemType(name)),
					Metadata = [.. known, .. metadata.Where(entry => !known.Any(other => other.Name == entry.Name))],
				};
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				LoggingService.Warn("Could not read " + path + " to describe it in the project.", ex);
				return file; // another program holds it: the project can have it all the same
			}
		}

		/// <summary>The files that others among them belong to by their names, under the path of each of those.</summary>
		private static ILookup<string, string> GetParentsByName(IEnumerable<string> paths)
			=> paths.GroupBy(path => Path.GetDirectoryName(path), StringComparer.OrdinalIgnoreCase)
				.SelectMany(folder => folder.SelectMany(path => DependentFiles.ByName(path, folder).Select(child => (Child: child, Parent: path))))
				.ToLookup(link => link.Child, link => link.Parent, StringComparer.OrdinalIgnoreCase);

		public string? MoveInto(string targetDirectory, string sourcePath, bool isDirectory)
		{
			var source = SD.ProjectService.FindProjectContainingFile(FileName.Create(sourcePath)) ?? (isDirectory ? FindProjectOfFolder(sourcePath) : null);
			var target = FindProjectOfFolder(targetDirectory);
			CheckCanSave(source, [sourcePath]);
			CheckCanSave(target, [sourcePath]);

			Directory.CreateDirectory(targetDirectory);
			var moves = isDirectory
				? [(OldPath: sourcePath, NewPath: ResolveUniquePath(targetDirectory, Path.GetFileName(Path.TrimEndingDirectorySeparator(sourcePath)), extension: null, isDirectory: true))]
				: GetFreePaths(targetDirectory, sourcePath, GetDependentFiles(sourcePath));
			var newName = Path.GetFileName(moves[0].NewPath);
			NewFile[] files = source == target ? [] : isDirectory
				? GetFilesInOrder(sourcePath).Where(path => source == null || source.FindFile(FileName.Create(path)) != null)
					.Select(path => DescribeAt(path, Path.Combine(moves[0].NewPath, Path.GetRelativePath(sourcePath, path)), source?.FindFile(FileName.Create(path))?.DependentUpon)).ToArray()
				: moves.Select((move, index) => DescribeAt(move.OldPath, move.NewPath, index == 0 ? null : newName)).ToArray();

			if (!MoveTogether(moves, isDirectory, source == null ? [] : [source]))
				return null;
			if (source != null) {
				if (source != target) {
					// The items of the old project followed the files.
					foreach (var item in source.Items.CreateSnapshot().OfType<FileProjectItem>().ToList()) {
						if (moves.Any(move => IsAt(item, move.NewPath, isDirectory) || IsAt(item, move.OldPath, isDirectory)))
							source.Items.Remove(item);
					}
				} else if (!isDirectory) {
					FollowRenamedFiles(source, moves!);
				}
				KeepEmptiedFolder(source, sourcePath);
				SaveChanges([source]);
			}
			if (target != null && source != target)
				AddFiles(target, files);
			return moves[0].NewPath;
		}

		public bool MakeRoom(string targetDirectory, string sourcePath, Func<string, bool> mayReplace, Action<string> deleted)
		{
			var moving = GetDependentFiles(sourcePath).Where(path => DependentFiles.HasNameOf(Path.GetFileName(path), Path.GetFileName(sourcePath))).Prepend(sourcePath).ToArray();
			var inTheWay = moving.Select(path => Path.Combine(targetDirectory, Path.GetFileName(path))).Where(File.Exists).ToArray();
			if (inTheWay.Length == 0)
				return true;
			if (!inTheWay.All(path => SD.FileService.FireFileReplacing(path, false)) || !mayReplace(inTheWay[0]))
				return false;

			// Before the old files go, the new ones must be able to come.
			var target = FindProjectOfFolder(targetDirectory);
			CheckCanSave(SD.ProjectService.FindProjectContainingFile(FileName.Create(sourcePath)), [sourcePath]);
			CheckCanSave(target, inTheWay);
			CheckCanDelete([.. moving, .. inTheWay]);
			foreach (var path in inTheWay) {
				RecycleBin.Delete(path, isDirectory: false);
				deleted(path);
			}
			if (target != null) {
				foreach (var item in target.Items.CreateSnapshot().OfType<FileProjectItem>().Where(item => inTheWay.Any(path => IsAt(item, path, isDirectory: false))).ToList())
					target.Items.Remove(item);
			}
			return true;
		}

		public void LinkInto(string targetDirectory, string path, string? projectPathHint)
		{
			var source = ResolveProjectByPathHint(projectPathHint);
			var target = FindProjectOfFolder(targetDirectory);
			if (target == null || source?.FindFile(FileName.Create(path)) is not { } item)
				return;
			var link = FileUtility.GetRelativePath(target.Directory, Path.Combine(targetDirectory, Path.GetFileName(path)));
			CheckCanSave(target, [path]);
			if (source == target) {
				SetItemMetadata(item, "Link", link);
			} else {
				var file = new NewFile(path, item.ItemType, item.MetadataNames.Where(name => name is not ("DependentUpon" or "Link"))
					.Select(name => (name, item.GetEvaluatedMetadata(name))).Append(("Link", link)).ToArray());
				AddFiles(target, [file]);
			}
		}

		public bool HasParentFile(string path)
			=> FindItem(path) is { DependentUpon.Length: > 0 };

		public void SetParentFile(string path, string? parentName)
		{
			if (FindItem(path) is not { } item)
				return;
			CheckCanSave(item.Project, [path]);
			SetItemMetadata(item, "DependentUpon", parentName);
		}

		public bool HasCompileOrder(string path)
			=> FindItem(path) is { Project: MSBuildBasedProject { Language: "F#" } } item && item.ItemType == ItemType.Compile;

		public void MoveInOrder(string path, bool up)
		{
			if (FindItem(path)?.Project is not MSBuildBasedProject project)
				return;
			CheckCanSave(project, [path]);
			project.MoveFileInOrder(path, up);
			SaveChanges([project]);
		}

		private static FileProjectItem? FindItem(string path)
			=> SD.ProjectService.FindProjectContainingFile(FileName.Create(path))?.FindFile(FileName.Create(path));

		private static void SetItemMetadata(FileProjectItem item, string name, string? value)
		{
			var project = item.Project;
			if (project is MSBuildBasedProject msbuildProject)
				msbuildProject.SetItemMetadata(item, name, value);
			else
				item.SetEvaluatedMetadata(name, value);
			SaveChanges([project]);
		}

		internal static void SetBuildAction(FileProjectItem item, ItemType buildAction)
		{
			var project = item.Project;
			CheckCanWrite(project);
			if (project is MSBuildBasedProject msbuildProject)
				msbuildProject.SetItemType(item, buildAction);
			else
				item.ItemType = buildAction;
			SaveChanges([project]);
		}

		/// <summary>Sets metadata of a file; the project file does not name a value that the file has anyway.</summary>
		internal static void SetMetadata(FileProjectItem item, string name, string? value, string defaultValue)
		{
			var project = item.Project;
			CheckCanWrite(project);
			if (project is MSBuildBasedProject msbuildProject)
				msbuildProject.SetItemMetadata(item, name, value, defaultValue);
			else if (string.IsNullOrEmpty(value) || value == defaultValue)
				item.RemoveMetadata(name);
			else
				item.SetEvaluatedMetadata(name, value);
			SaveChanges([project]);
		}

		private static bool IsAt(FileProjectItem item, string path, bool isDirectory)
			=> isDirectory ? FileUtility.IsBaseDirectory(path, item.FileName) : FileUtility.IsEqualFileName(item.FileName, path);

		/// <summary>Moves all the files or none. Open documents follow, and so do the items of the projects.</summary>
		/// <returns>False when one could not be moved, which the user has seen; those before it are back at their places.</returns>
		private static bool MoveTogether(IReadOnlyList<(string OldPath, string NewPath)> files, bool isDirectory, IReadOnlyList<IProject> projects)
		{
			int moved = 0;
			bool done = false;
			try {
				while (moved < files.Count && SD.FileService.RenameFile(files[moved].OldPath, files[moved].NewPath, isDirectory))
					moved++;
				done = moved == files.Count;
			} finally {
				if (!done && moved > 0) {
					while (moved-- > 0) {
						var (oldPath, newPath) = files[moved];
						SD.FileService.RenameFile(newPath, oldPath, isDirectory);
						// The solution renames only items of the project whose folder the file comes from.
						foreach (var item in projects.SelectMany(project => project.Items.CreateSnapshot()).OfType<FileProjectItem>().Where(item => IsAt(item, newPath, isDirectory)).ToList())
							item.FileName = FileName.Create(oldPath);
					}
					SaveChanges(projects);
				}
			}
			return done;
		}

		/// <summary>Before anything happens to files the project names: a project file that cannot be written would go on naming the old ones.</summary>
		private static void CheckCanSave(IProject? project, IEnumerable<string> paths)
		{
			if (project == null || !File.Exists(project.FileName))
				return;
			if (project is MSBuildBasedProject { IsSdkStyleProject: true } sdkProject
				&& !string.Equals(sdkProject.GetEvaluatedProperty("EnableDefaultCompileItems"), "false", StringComparison.OrdinalIgnoreCase)) {
				var text = File.ReadAllText(project.FileName);
				if (!paths.Any(path => text.Contains(Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase)))
					return; // its wildcards find the files
			}
			CheckCanWrite(project);
		}

		private static void CheckCanWrite(IProject project)
			=> SharingViolationRetry.Run(() => new FileStream(project.FileName, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete).Dispose());

		/// <summary>Before the first of several files is deleted: a form without its resources is of no use, so all of them go or none.</summary>
		private static void CheckCanDelete(IEnumerable<string> paths)
		{
			foreach (var path in paths.Where(File.Exists)) {
				try {
					// Changes nothing, but Windows refuses it when another program holds the file, as it does with deleting.
					SharingViolationRetry.Run(() => File.Move(path, path, overwrite: !OperatingSystem.IsWindows()));
				} catch (IOException ex) {
					throw new IOException(ex.Message + Environment.NewLine + path, ex); // the system's message does not name the file
				}
				if (OperatingSystem.IsWindows() && RecycleBin.Choice != true && File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
					throw new UnauthorizedAccessException(new UnauthorizedAccessException().Message + Environment.NewLine + path);
			}
		}

		public IReadOnlyList<string> GetDependentFiles(string path)
		{
			var project = SD.ProjectService.FindProjectContainingFile(FileName.Create(path));
			return project == null ? [] : DependentFiles.Of(path, ProjectDisplayItems.GetProjectDisplayItems(project)
				.Where(item => !item.IsLinked && item.Exists).Select(item => (item.PhysicalPath, item.DependentUpon)));
		}

		public void CopyFilesInto(string targetDirectory, IEnumerable<string> sourcePaths, Func<string, bool> mayReplace)
		{
			var copied = new List<string>();
			sourcePaths = sourcePaths.ToArray();
			CheckCanSave(FindProjectOfFolder(targetDirectory), sourcePaths);
			foreach (var sourcePath in sourcePaths) {
				var destination = Path.Combine(targetDirectory, Path.GetFileName(sourcePath));
				if (!FileUtility.IsEqualFileName(sourcePath, destination)) {
					bool replaces = File.Exists(destination);
					if (replaces && !(SD.FileService.FireFileReplacing(destination, false) && mayReplace(destination)))
						continue;
					if (!SD.FileService.CopyFile(sourcePath, destination, isDirectory: false, overwrite: replaces))
						continue; // which said why
					if (replaces)
						SD.FileService.FireFileReplaced(destination, false); // closes the old content
				}
				copied.Add(destination);
			}
			AddFilesToOwningProject(copied.Select(path => new NewFile(path)));
		}

		public string ImportExistingFolder(string targetDirectory, string sourceDirectory)
		{
			var destination = ResolveUniquePath(targetDirectory, Path.GetFileName(sourceDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), extension: null, isDirectory: true);
			var files = GetFilesInOrder(sourceDirectory).Select(path => Path.GetRelativePath(sourceDirectory, path)).ToArray();
			CheckCanSave(FindProjectOfFolder(targetDirectory), [sourceDirectory]);
			try {
				CopyDirectoryRecursive(sourceDirectory, destination);
			} catch {
				if (Directory.Exists(destination)) // it was not there before
					Directory.Delete(destination, recursive: true);
				throw;
			}
			AddFilesToOwningProject(files.Select(path => new NewFile(Path.Combine(destination, path))));
			return destination;
		}

		/// <summary>The files of a folder and its subfolders, those of a project in the project's order, which is that of compiling for F#.</summary>
		private static IEnumerable<string> GetFilesInOrder(string directory)
		{
			var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
			foreach (var item in FindProjectOfFolder(directory)?.Items.CreateSnapshot().OfType<FileProjectItem>() ?? [])
				order.TryAdd(item.FileName, order.Count);
			return Directory.GetFiles(directory, "*", SearchOption.AllDirectories).OrderBy(path => order.GetValueOrDefault(FileName.Create(path), int.MaxValue));
		}

		public string RenameItem(string sourcePath, bool isDirectory, string newName)
		{
			var directory = Path.GetDirectoryName(sourcePath) ?? throw new ArgumentException("sourcePath has no parent directory", nameof(sourcePath));
			var targetPath = Path.Combine(directory, newName);
			var solution = SD.ProjectService.CurrentSolution;
			var projects = solution?.Projects.Where(project => FileUtility.IsBaseDirectory(project.Directory, sourcePath)).ToArray() ?? [];

			foreach (var project in projects)
				CheckCanSave(project, [sourcePath]);
			var renamed = new List<(string OldPath, string NewPath)> { (sourcePath, targetPath) };
			if (!isDirectory) {
				var oldName = Path.GetFileName(sourcePath);
				renamed.AddRange(GetDependentFiles(sourcePath).Where(dependent => DependentFiles.HasNameOf(Path.GetFileName(dependent), oldName))
					.Select(dependent => (dependent, Path.Combine(directory, DependentFiles.Rename(Path.GetFileName(dependent), oldName, newName))))
					.Where(file => file.Item1 != file.Item2)); // only the extension of the file itself changes
			}
			if (!MoveTogether(renamed, isDirectory, projects))
				return sourcePath;
			foreach (var project in projects) {
				if (!isDirectory) {
					FollowRenamedFiles(project, renamed!);
					CustomToolsService.SetDefaultCustomTools(project, renamed.Select(file => file.NewPath));
				} else {
					// The items followed as those of files, without the backslash at the end.
					foreach (var item in project.Items.CreateSnapshot().Where(item => item.ItemType == ItemType.Folder && FileUtility.IsBaseDirectory(targetPath, item.FileName)))
						item.Include = ProjectFolders.IncludeOf(project.Directory, item.FileName) ?? item.Include;
				}
			}
			SaveChanges(projects);
			return targetPath;
		}

		/// <summary>What a project says about the files by name: which file one depends on, and the Update elements of an SDK-style project.</summary>
		private static void FollowRenamedFiles(IProject project, IReadOnlyList<(string OldPath, string? NewPath)> files)
		{
			(project as MSBuildBasedProject)?.FollowRenamedFiles(files);
		}

		public void DeleteItem(string sourcePath, bool isDirectory, Action<string> deleted)
		{
			var project = SD.ProjectService.FindProjectContainingFile(FileName.Create(sourcePath)) ?? (isDirectory ? FindProjectOfFolder(sourcePath) : null);
			var paths = isDirectory ? [sourcePath] : GetDependentFiles(sourcePath).Prepend(sourcePath).ToArray();
			CheckCanSave(project, [sourcePath]);
			if (!isDirectory)
				CheckCanDelete(paths);
			ExceptionDispatchInfo? failure = null;
			foreach (var path in paths) {
				try {
					if (Exists(path))
						RecycleBin.Delete(path, isDirectory);
					deleted(path);
				} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException) {
					failure ??= ExceptionDispatchInfo.Capture(ex);
					if (path == sourcePath)
						break; // the others stay too
				}
			}

			// What is gone, which can also be a part of a folder that could not be deleted.
			if (project != null && (failure == null || isDirectory || !Exists(sourcePath))) {
				foreach (var item in project.Items.CreateSnapshot().OfType<FileProjectItem>().ToList()) {
					if (paths.Any(path => IsAt(item, path, isDirectory)) && !Exists(item.FileName))
						project.Items.Remove(item);
				}
				if (failure != null && !isDirectory)
					FollowRenamedFiles(project, [(sourcePath, null)]);
				KeepEmptiedFolder(project, sourcePath);
				SaveChanges([project]);
			}
			failure?.Throw();

			static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
		}

		/// <summary>The project whose folder the folder is in; that of the innermost one, as projects can lie in each other. Null outside all of them.</summary>
		internal static IProject? FindProjectOfFolder(string folder)
		{
			return SD.ProjectService.CurrentSolution?.Projects
				.Where(project => FileUtility.IsBaseDirectory(project.Directory, folder))
				.OrderByDescending(project => project.Directory.ToString().Length).FirstOrDefault();
		}

		/// <summary>The tree shows the folders of the files a project has. One that lost its last file is named in the project, as Visual Studio does.</summary>
		private static void KeepEmptiedFolder(IProject project, string deletedPath)
		{
			var directory = project.Directory.ToString();
			var shown = ProjectDisplayItems.GetProjectDisplayItems(project).Where(item => item.Exists).Select(item => item.PhysicalPath)
				.Concat(ProjectDisplayItems.GetFolders(project).Select(folder => Path.Combine(directory, folder)));
			if (ProjectFolders.IncludeOfEmptied(directory, deletedPath, shown) is { } include)
				project.Items.Add(new FileProjectItem(project, ItemType.Folder, include));
		}

		public bool TryIncludeItemInProject(string itemPath, out string includedItemName)
		{
			includedItemName = Path.GetFileName(itemPath);
			// No project has the file yet: it goes to the one whose folder it is in.
			var project = SD.ProjectService.FindProjectContainingFile(FileName.Create(itemPath)) ?? FindProjectOfFolder(itemPath);
			if (project == null)
				return false;

			// Exclude took the files along that depend on this one. The project says nothing about them any more, but their names do.
			var name = Path.GetFileName(itemPath);
			var dependents = DependentFiles.ByName(itemPath, Directory.GetFiles(Path.GetDirectoryName(itemPath)!))
				.Where(path => project.FindFile(FileName.Create(path)) == null).Select(path => new NewFile(path, DependentUpon: name));
			AddFiles(project, [new NewFile(itemPath), .. dependents]);
			return true;
		}

		public bool TryExcludeItemFromProject(string itemPath, bool isDirectory, out string excludedItemName)
		{
			excludedItemName = Path.GetFileName(itemPath);
			var project = SD.ProjectService.FindProjectContainingFile(FileName.Create(itemPath));
			if (project == null)
				return false;

			// The files that depend on it go too, those missing on disk included.
			var paths = isDirectory ? [itemPath] : DependentFiles.Of(itemPath, ProjectDisplayItems.GetProjectDisplayItems(project)
				.Select(item => (item.PhysicalPath, item.DependentUpon))).Prepend(itemPath).ToArray();
			var removedAny = false;
			foreach (var item in project.Items.CreateSnapshot().OfType<FileProjectItem>().ToList()) {
				if (paths.Any(path => IsAt(item, path, isDirectory))) {
					project.Items.Remove(item);
					removedAny = true;
				}
			}

			if (removedAny)
				SaveChanges([project]);
			return removedAny;
		}

		public bool TryRemoveItemFromProject(string itemPath, bool isDirectory, out string removedItemName, string? projectPathHint = null, string? includeHint = null)
		{
			// For a plain file/folder node, "Remove from project" and "Exclude from project" mean
			// the same thing (the physical item stays on disk) - MVP does not yet distinguish them.
			return TryExcludeItemFromProject(itemPath, isDirectory, out removedItemName);
		}

		public bool TryRemoveReference(string? projectPathHint, string include, ProjectBrowserNodeKind kind, out string removedName)
		{
			removedName = include;
			var project = ResolveProjectByPathHint(projectPathHint);
			if (project == null)
				return false;

			var itemTypeName = kind switch {
				ProjectBrowserNodeKind.PackageReference => "PackageReference",
				ProjectBrowserNodeKind.ProjectReference => "ProjectReference",
				_ => "Reference",
			};

			var toRemove = project.Items
				.Where(item => string.Equals(item.ItemType.ItemName, itemTypeName, StringComparison.OrdinalIgnoreCase))
				.Where(item => IsNamed(item.Include) || IsNamed(item.GetEvaluatedMetadata("HintPath")))
				.ToList();

			if (toRemove.Count == 0)
				return false;

			foreach (var item in toRemove)
				project.Items.Remove(item);
			project.Save();
			return true;

			bool IsNamed(string name) => !string.IsNullOrEmpty(name) && string.Equals(name.Replace('\\', '/'), include.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
		}

		public bool TryRemoveProject(string projectPath, out string removedProjectName)
		{
			removedProjectName = Path.GetFileNameWithoutExtension(projectPath);
			var solution = SD.ProjectService.CurrentSolution;
			var project = solution?.Projects.FirstOrDefault(p => string.Equals(p.FileName.ToString(), projectPath, StringComparison.OrdinalIgnoreCase));
			if (project == null)
				return false;

			project.ParentFolder.Items.Remove(project);
			return true;
		}

		public bool TrySetStartupProject(string projectPath, out IProject? project)
		{
			var solution = SD.ProjectService.CurrentSolution;
			project = solution?.Projects.FirstOrDefault(p => string.Equals(p.FileName.ToString(), projectPath, StringComparison.OrdinalIgnoreCase));
			if (project == null || solution == null)
				return false;

			solution.StartupProject = project;
			return true;
		}

		private static IProject? ResolveProjectByPathHint(string? projectPathHint)
		{
			var solution = SD.ProjectService.CurrentSolution;
			if (solution == null)
				return null;
			if (string.IsNullOrEmpty(projectPathHint))
				return SD.ProjectService.CurrentProject;
			return solution.Projects.FirstOrDefault(p => string.Equals(p.FileName.ToString(), projectPathHint, StringComparison.OrdinalIgnoreCase));
		}

		private static void AddFilesToOwningProject(IEnumerable<NewFile> files)
		{
			foreach (var group in files.GroupBy(file => SD.ProjectService.FindProjectContainingFile(FileName.Create(file.Path)) ?? FindProjectOfFolder(file.Path) ?? SD.ProjectService.CurrentProject)) {
				if (group.Key is { } project) // else no open project - the file exists on disk but isn't tracked yet.
					AddFiles(project, group);
			}
		}

		private static void AddFiles(IProject project, IEnumerable<NewFile> files)
		{
			files = files.ToArray();
			// The wildcards of an SDK-style project find new files by themselves: naming one again would include it twice.
			if (project is MSBuildBasedProject { IsSdkStyleProject: true } sdkProject)
				sdkProject.FindFilesAgain(files.Select(file => file.Path));
			var added = new List<string>();
			ILookup<string, string>? parents = null;
			foreach (var newFile in files) {
				var path = newFile.Path;
				if (project.Items.OfType<FileProjectItem>().Any(item => string.Equals(item.FileName.ToString(), path, StringComparison.OrdinalIgnoreCase)))
					continue;
				var file = Complete(project, newFile, parents ??= GetParentsByName(files.Select(other => other.Path)));
				// By FileName, which makes the path relative to the project.
				var newItem = new FileProjectItem(project, file.ItemType ?? GetItemType(project, path)) { FileName = FileName.Create(path) };
				foreach (var (name, value) in file.Metadata ?? [])
					newItem.SetEvaluatedMetadata(name, value);
				if (file.DependentUpon != null)
					newItem.DependentUpon = file.DependentUpon;
				project.Items.Add(newItem);
				added.Add(path);
			}
			if (project is MSBuildBasedProject { Language: "F#" } orderedProject && added.Count > 0)
				orderedProject.PlaceAddedFiles(added);
			CustomToolsService.SetDefaultCustomTools(project, files.Select(file => file.Path));
			SaveChanges([project]);
		}

		/// <summary>
		/// Writes the project files that changed; the wildcards of an SDK-style project need no change, and writing its file would
		/// still replace the line endings. Then tells the language service about the files, as the monitor of the project folders
		/// reports only what the project does not know yet.
		/// </summary>
		private static void SaveChanges(IReadOnlyList<IProject> projects)
		{
			foreach (var project in projects) {
				if (project is not MSBuildBasedProject { HasUnsavedChanges: false })
					project.Save();
			}
			if (projects.Count > 0)
				MessageBus.Send(typeof(SharpDevelopProjectBrowserService), new ProjectFilesChangedMessageEventArgs(projects));
		}

		private static ItemType GetItemType(IProject project, string path)
		{
			var itemType = project.GetDefaultItemType(path);
			return itemType != ItemType.None ? itemType : Path.GetExtension(path).ToLowerInvariant() switch {
				".cs" or ".vb" => ItemType.Compile,
				".xaml" => ItemType.Page,
				".resx" => ItemType.EmbeddedResource,
				_ => ItemType.None,
			};
		}

		private static void CopyDirectoryRecursive(string sourceDirectory, string destinationDirectory)
		{
			Directory.CreateDirectory(destinationDirectory);
			foreach (var file in Directory.EnumerateFiles(sourceDirectory)) {
				File.Copy(file, Path.Combine(destinationDirectory, Path.GetFileName(file)));
			}
			foreach (var subDirectory in Directory.EnumerateDirectories(sourceDirectory)) {
				CopyDirectoryRecursive(subDirectory, Path.Combine(destinationDirectory, Path.GetFileName(subDirectory)));
			}
		}

		private static string ResolveUniquePath(string targetDirectory, string baseName, string? extension, bool isDirectory)
		{
			Directory.CreateDirectory(targetDirectory);
			var suffix = 0;
			while (true) {
				var candidateName = suffix == 0 ? baseName : $"{baseName}{suffix}";
				var candidatePath = Path.Combine(targetDirectory, extension is null ? candidateName : candidateName + extension);
				var exists = isDirectory ? Directory.Exists(candidatePath) : File.Exists(candidatePath);
				if (!exists)
					return candidatePath;
				suffix++;
			}
		}
	}
}
