#nullable enable
// IProjectBrowserService implementation for OpenDevelop, using SharpDevelop's own native
// IProject/MSBuildBasedProject APIs (project.Items.Add/Remove + project.Save()) rather than raw
// .csproj XML manipulation. It calls SharpDevelop's own IProjectService (SDProjectService) and
// real MSBuildBasedProject directly. See doc/technotes/solution-explorer.md.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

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

		public string CreateFile(string targetDirectory, string baseName = "NewFile", string extension = ".cs", string? initialContent = "// New file\n")
		{
			var path = ResolveUniquePath(targetDirectory, baseName, extension, isDirectory: false);
			File.WriteAllText(path, initialContent ?? string.Empty);
			AddFilesToOwningProject([new NewFile(path)]);
			return path;
		}

		public IReadOnlyList<string> ImportExistingFiles(string targetDirectory, IEnumerable<string> sourcePaths)
		{
			var imported = new List<string>();
			var added = new List<NewFile>();
			var sources = sourcePaths.Where(File.Exists).Distinct().Select(path => (Path: path, Dependents: GetDependentFiles(path))).ToArray();
			foreach (var (sourcePath, dependents) in sources) {
				if (sources.Any(other => other.Dependents.Any(path => FileUtility.IsEqualFileName(path, sourcePath))))
					continue; // comes along with the file it depends on

				var name = Path.GetFileName(sourcePath);
				Directory.CreateDirectory(targetDirectory);
				string newName;
				for (int number = 0; ; number++) {
					newName = Path.GetFileNameWithoutExtension(name) + (number == 0 ? "" : number.ToString()) + Path.GetExtension(name);
					if (!File.Exists(Path.Combine(targetDirectory, newName)) && !dependents.Select(Path.GetFileName)
						.Any(dependent => DependentFiles.HasNameOf(dependent!, name) && File.Exists(Path.Combine(targetDirectory, DependentFiles.Rename(dependent!, name, newName)))))
						break;
				}
				var destination = Path.Combine(targetDirectory, newName);
				Copy(sourcePath, destination, null);
				imported.Add(destination);
				foreach (var dependent in dependents) {
					var dependentName = Path.GetFileName(dependent);
					Copy(dependent, DependentFiles.HasNameOf(dependentName, name)
						? Path.Combine(targetDirectory, DependentFiles.Rename(dependentName, name, newName))
						: ResolveUniquePath(targetDirectory, Path.GetFileNameWithoutExtension(dependentName), Path.GetExtension(dependentName), isDirectory: false), newName);
				}
			}
			AddFilesToOwningProject(added);
			return imported;

			void Copy(string source, string destination, string? dependentUpon)
			{
				var fileName = FileName.Create(source);
				var item = SD.ProjectService.FindProjectContainingFile(fileName)?.FindFile(fileName);
				// Read now: the items are created again when the project is evaluated.
				var metadata = item?.MetadataNames.Where(name => name is not ("DependentUpon" or "Link")).Select(name => (name, item.GetEvaluatedMetadata(name))).ToArray();
				File.Copy(source, destination);
				added.Add(new NewFile(destination, item?.ItemType, metadata, dependentUpon));
			}
		}

		/// <summary>A file to add to a project, with what the project it was copied from says about it.</summary>
		private sealed record NewFile(string Path, ItemType? ItemType = null, IReadOnlyList<(string Name, string Value)>? Metadata = null, string? DependentUpon = null);

		public IReadOnlyList<string> GetDependentFiles(string path)
		{
			var project = SD.ProjectService.FindProjectContainingFile(FileName.Create(path));
			return project == null ? [] : DependentFiles.Of(path, ProjectDisplayItems.GetProjectDisplayItems(project)
				.Where(item => !item.IsLinked && item.Exists).Select(item => (item.PhysicalPath, item.DependentUpon)));
		}

		public void CopyFilesInto(string targetDirectory, IEnumerable<string> sourcePaths, Func<string, bool> mayReplace)
		{
			var copied = new List<string>();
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
			CopyDirectoryRecursive(sourceDirectory, destination);
			AddFilesToOwningProject(Directory.GetFiles(destination, "*", SearchOption.AllDirectories).Select(path => new NewFile(path)));
			return destination;
		}

		public string RenameItem(string sourcePath, bool isDirectory, string newName)
		{
			var directory = Path.GetDirectoryName(sourcePath) ?? throw new ArgumentException("sourcePath has no parent directory", nameof(sourcePath));
			var targetPath = Path.Combine(directory, newName);
			var solution = SD.ProjectService.CurrentSolution;
			var projects = solution?.Projects.Where(project => FileUtility.IsBaseDirectory(project.Directory, sourcePath)).ToArray() ?? [];

			var dependents = isDirectory ? [] : GetDependentFiles(sourcePath);
			// Open documents follow, and the solution renames the items of every project that has them.
			if (!SD.FileService.RenameFile(sourcePath, targetPath, isDirectory))
				return sourcePath; // which said why
			if (!isDirectory) {
				var oldName = Path.GetFileName(sourcePath);
				var renamed = new List<(string OldPath, string NewPath)> { (sourcePath, targetPath) };
				foreach (var dependent in dependents) {
					var name = Path.GetFileName(dependent);
					var newPath = Path.Combine(directory, DependentFiles.Rename(name, oldName, newName));
					if (DependentFiles.HasNameOf(name, oldName) && SD.FileService.RenameFile(dependent, newPath, false))
						renamed.Add((dependent, newPath));
				}
				foreach (var project in projects)
					FollowRenamedFiles(project, renamed);
			}
			SaveChanges(projects);
			return targetPath;
		}

		/// <summary>What a project says about the files by name: which file one depends on, and the Update elements of an SDK-style project.</summary>
		private static void FollowRenamedFiles(IProject project, IReadOnlyList<(string OldPath, string NewPath)> files)
		{
			if (project is MSBuildBasedProject msbuildProject) {
				msbuildProject.FollowRenamedFiles(files);
				return;
			}
			foreach (var item in project.Items.CreateSnapshot().OfType<FileProjectItem>()) {
				if (string.IsNullOrEmpty(item.DependentUpon))
					continue;
				var parent = DependentFiles.GetParentPath(item.FileName, item.DependentUpon);
				foreach (var (oldPath, newPath) in files) {
					if (FileUtility.IsEqualFileName(parent, oldPath))
						item.DependentUpon = Path.GetFileName(newPath);
				}
			}
		}

		public void DeleteItem(string sourcePath, bool isDirectory, bool wasMoved = false)
		{
			// First, as the recycle bin can refuse: then the file stays in the project too.
			if (isDirectory ? Directory.Exists(sourcePath) : File.Exists(sourcePath)) {
				if (!wasMoved)
					RecycleBin.Delete(sourcePath, isDirectory);
				else if (isDirectory)
					Directory.Delete(sourcePath, recursive: true);
				else
					File.Delete(sourcePath);
			}

			var project = SD.ProjectService.FindProjectContainingFile(FileName.Create(sourcePath)) ?? (isDirectory ? FindProjectOfFolder(sourcePath) : null);
			if (project != null) {
				foreach (var item in project.Items.CreateSnapshot().OfType<FileProjectItem>().ToList()) {
					var itemPath = item.FileName.ToString();
					var matches = isDirectory
						? FileUtility.IsBaseDirectory(sourcePath, itemPath)
						: string.Equals(itemPath, sourcePath, StringComparison.OrdinalIgnoreCase);
					if (matches)
						project.Items.Remove(item);
				}
				KeepEmptiedFolder(project, sourcePath);
				SaveChanges([project]);
			}
		}

		/// <summary>The project whose folder the folder is in; that of the innermost one, as projects can lie in each other.</summary>
		private static IProject? FindProjectOfFolder(string folder)
		{
			return SD.ProjectService.CurrentSolution?.Projects
				.Where(project => FileUtility.IsBaseDirectory(project.Directory, folder))
				.MaxBy(project => project.Directory.ToString().Length);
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

			AddFiles(project, [new NewFile(itemPath)]);
			return true;
		}

		public bool TryExcludeItemFromProject(string itemPath, bool isDirectory, out string excludedItemName)
		{
			excludedItemName = Path.GetFileName(itemPath);
			var project = SD.ProjectService.FindProjectContainingFile(FileName.Create(itemPath));
			if (project == null)
				return false;

			var removedAny = false;
			foreach (var item in project.Items.CreateSnapshot().OfType<FileProjectItem>().ToList()) {
				var itemFullPath = item.FileName.ToString();
				var matches = isDirectory
					? FileUtility.IsBaseDirectory(itemPath, itemFullPath)
					: string.Equals(itemFullPath, itemPath, StringComparison.OrdinalIgnoreCase);
				if (matches) {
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
			// The wildcards of an SDK-style project find new files by themselves: naming one again would include it twice.
			if (project is MSBuildBasedProject { IsSdkStyleProject: true } sdkProject)
				sdkProject.PerformUpdateOnProjectFile(() => { });
			foreach (var file in files) {
				var path = file.Path;
				if (project.Items.OfType<FileProjectItem>().Any(item => string.Equals(item.FileName.ToString(), path, StringComparison.OrdinalIgnoreCase)))
					continue;
				// By FileName, which makes the path relative to the project.
				var newItem = new FileProjectItem(project, file.ItemType ?? ResolveItemTypeForExtension(Path.GetExtension(path))) { FileName = FileName.Create(path) };
				foreach (var (name, value) in file.Metadata ?? [])
					newItem.SetEvaluatedMetadata(name, value);
				if (file.DependentUpon != null)
					newItem.DependentUpon = file.DependentUpon;
				project.Items.Add(newItem);
			}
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

		private static ItemType ResolveItemTypeForExtension(string extension)
		{
			return extension.ToLowerInvariant() switch {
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
