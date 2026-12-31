using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Xml;
using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.NuGet;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Commands;
using ICSharpCode.SharpDevelop.Workbench;
using NuGet.Versioning;
using ICSharpCode.SharpDevelop.Debugging;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	// The workspaces area: snapshots of the solution, builds and launches, and changes to the solution and its projects.
	public sealed partial class SDExtensibilityHost
	{
		#region Snapshots
		Task<SolutionSnapshot> SnapshotAsync(Func<IProject, bool> include, bool includeItems, CancellationToken cancellationToken)
		{
			// The project model belongs to the main thread; the snapshot is a copy that is safe anywhere.
			return SD.MainThread.InvokeAsync(() => {
				ISolution solution = SD.ProjectService.CurrentSolution;
				if (solution == null)
					return null;
				return new SolutionSnapshot(solution.FileName.ToString(), solution.Projects.Where(include).Select(p => Snapshot(p, includeItems)).ToArray()) {
					StartupProjects = solution.StartupEntries.Where(e => e.Action != StartupAction.None && e.Project.FileName != null).Select(e => e.Project.FileName.ToString()).ToArray(),
					Guid = solution.GlobalSections.FirstOrDefault(s => s.SectionName == "ExtensibilityGlobals") is { } globals
						&& globals.TryGetValue("SolutionGuid", out string solutionGuid) && Guid.TryParse(solutionGuid, out Guid id) ? id : Guid.Empty,
					ActiveConfiguration = solution.ActiveConfiguration.Configuration ?? string.Empty,
					ActivePlatform = solution.ActiveConfiguration.Platform ?? string.Empty,
					Configurations = solution.ConfigurationNames.ToArray(),
					Platforms = solution.PlatformNames.ToArray(),
					SolutionFolders = solution.AllItems.OfType<ISolutionFolder>().Where(f => f != solution).Select(f => new SolutionFolderSnapshot(FolderPath(f),
						f.Items.OfType<IProject>().Where(p => p.FileName != null).Select(p => p.FileName.ToString()).ToArray(),
						f.Items.OfType<ISolutionFileItem>().Select(i => i.FileName.ToString()).ToArray()) { Guid = f.IdGuid }).ToArray(),
					SolutionConfigurations = !includeItems ? Array.Empty<SolutionConfigurationSnapshot>() : SolutionConfigurationsOf(solution),
					Properties = solution.GlobalSections.Where(s => s.SectionName is "SolutionProperties" or "ExtensibilityGlobals")
						.SelectMany(s => s).GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.OrdinalIgnoreCase),
				};
			}, DispatcherPriority.Normal, cancellationToken);
		}

		static SolutionConfigurationSnapshot[] SolutionConfigurationsOf(ISolution solution)
		{
			var projects = solution.Projects.Where(p => p.FileName != null).ToArray();
			return solution.ConfigurationNames.SelectMany(_ => solution.PlatformNames, (configuration, platform) => {
				var current = new ConfigurationAndPlatform(configuration, platform);
				return new SolutionConfigurationSnapshot(configuration, platform, projects.Select(p => {
					var mapped = p.ConfigurationMapping.GetProjectConfiguration(current);
					return new ProjectContextSnapshot(p.FileName.ToString(), mapped.Configuration, mapped.Platform, p.ConfigurationMapping.IsBuildEnabled(current));
				}).ToArray());
			}).ToArray();
		}

		static ProjectSnapshot Snapshot(IProject project, bool includeItems)
		{
			bool loaded = IsLoaded(project);
			bool items = includeItems && loaded;
			// An evaluated MSBuild project also has items that only serve the build (analyzers, the assets file, outputs).
			var fileTypes = project is MSBuildBasedProject ? project.AvailableFileItemTypes : null;
			var shared = items && project is MSBuildBasedProject sharing ? sharing.GetSharedProjects() : Array.Empty<string>();
			var files = !items ? Array.Empty<ProjectFileSnapshot>() : project.Items.OfType<FileProjectItem>()
				.Where(item => item.FileName != null && (fileTypes == null || fileTypes.Contains(item.ItemType)))
				.Select(item => new ProjectFileSnapshot(item.FileName.ToString(), item.ItemType.ItemName) {
					ItemName = item.Include,
					Metadata = MetadataOf(item),
					SharedProjectPath = shared.Count == 0 ? null : shared.FirstOrDefault(s => FileUtility.IsEqualFileName(s, MSBuildBasedProject.GetDefiningFile(item))),
				})
				.ToArray();
			var folders = !items ? Array.Empty<string>() : FoldersOf(project.Directory, project.Items.Where(i => i.ItemType == ItemType.Folder && i.FileName != null).Select(i => i.FileName.ToString()), files.Select(f => f.FilePath));
			var sharedFolders = shared.Count == 0 ? new Dictionary<string, string>() : SharedProjectsOfFolders(files);
			return new ProjectSnapshot(project.Name, project.FileName?.ToString() ?? string.Empty, project.Language, project.AssemblyName, files) {
				TargetFrameworks = TargetFrameworksOf(project),
				ProjectReferences = !items ? Array.Empty<string>() : project.Items.OfType<ProjectReferenceProjectItem>()
					.Select(ReferencedPath)
					.ToArray(),
				ProjectReferenceDetails = !items ? Array.Empty<ProjectReferenceSnapshot>() : project.Items.OfType<ProjectReferenceProjectItem>()
					.Select(r => new ProjectReferenceSnapshot(ReferencedPath(r)) {
						Aliases = r.GetEvaluatedMetadata("Aliases") is { Length: > 0 } aliases ? aliases : null,
						CopyLocal = bool.TryParse(r.GetEvaluatedMetadata(ReferenceProjectItem.CopyLocalMetadataName), out bool copy) ? copy : null,
						ReferencesOutput = !string.Equals(r.GetEvaluatedMetadata("ReferenceOutputAssembly"), "false", StringComparison.OrdinalIgnoreCase),
					})
					.ToArray(),
				SharedProjectReferences = shared,
				Guid = project.IdGuid,
				TypeGuid = project.TypeGuid,
				Capabilities = ProjectFileFacts.CapabilitiesOf(project),
				DefaultNamespace = project.RootNamespace ?? string.Empty,
				IsLoaded = loaded,
				IsRunnable = loaded && project.IsStartable,
				SolutionFolder = project.ParentFolder == null || project.ParentFolder is ISolution ? null : FolderPath(project.ParentFolder),
				ActiveConfiguration = project.ActiveConfiguration.Configuration ?? string.Empty,
				ActivePlatform = project.ActiveConfiguration.Platform ?? string.Empty,
				Configurations = project.ConfigurationNames.ToArray(),
				Platforms = project.PlatformNames.ToArray(),
				PackageReferences = !items || project is not MSBuildBasedProject packages ? Array.Empty<PackageReferenceSnapshot>()
					: ProjectPackageReferences.Read(packages).Select(p => new PackageReferenceSnapshot(p.Id, p.Version)).ToArray(),
				AssemblyReferences = !items ? Array.Empty<AssemblyReferenceSnapshot>() : project.Items
					.Where(r => r.ItemType == ItemType.Reference || r.ItemType == ItemType.COMReference || r.ItemType.ItemName == NativeReference)
					.Select(AssemblyReferenceOf)
					.ToArray(),
				FolderDetails = folders.Select(folder => new ProjectFolderSnapshot(folder) { SharedProjectPath = sharedFolders.GetValueOrDefault(folder) }).ToArray(),
				Folders = folders,
				LaunchProfiles = !items ? Array.Empty<LaunchProfileSnapshot>() : ReadLaunchProfiles(LaunchSettingsProfile.GetPath(project.Directory)),
				// The IDE starts the profiles whose commandName is Project (LaunchSettingsProfile.LoadAll), extensions those of other kinds.
				LaunchProfileTypes = loaded && project.IsStartable ? ExtensionProjectLauncher.LaunchProfileKinds.Prepend(LaunchSettingsProfile.ProjectCommandName)
					.Select(kind => new LaunchProfileTypeSnapshot(kind, kind)).ToArray() : Array.Empty<LaunchProfileTypeSnapshot>(),
				PropertyPages = !items ? Array.Empty<PropertyPageSnapshot>() : PropertyPageRules.For(project),
				ExternalFiles = files.Select(f => f.FilePath).Where(f => !FileUtility.IsBaseDirectory(project.Directory.ToString(), f)).ToArray(),
				OutputGroups = !items ? Array.Empty<OutputGroupSnapshot>() : OutputGroupsOf(project, files),
			};
		}

		static Dictionary<string, string> MetadataOf(ProjectItem item)
		{
			var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (string name in item.MetadataNames)
				metadata[name] = item.GetEvaluatedMetadata(name) ?? string.Empty;
			return metadata;
		}

		const string NativeReference = "NativeReference";

		static AssemblyReferenceSnapshot AssemblyReferenceOf(ProjectItem item)
		{
			string hintPath = item.GetEvaluatedMetadata("HintPath");
			string fullHintPath = string.IsNullOrEmpty(hintPath) ? null : Path.GetFullPath(Path.Combine(item.Project.Directory, hintPath));
			string resolved = (item as ReferenceProjectItem)?.FileName is { } file && File.Exists(file) ? file.ToString()
				: fullHintPath != null && File.Exists(fullHintPath) ? fullHintPath : null;
			var type = item.ItemType == ItemType.COMReference ? ReferenceType.COMReference
				: item.ItemType.ItemName == NativeReference ? ReferenceType.NativeReference : ReferenceType.Reference;
			return new AssemblyReferenceSnapshot(item.Include, fullHintPath) {
				Type = type,
				// Read from the metadata: a reference added in this session is a plain item until the project is loaded again.
				TypeLibrary = type == ReferenceType.COMReference && Guid.TryParse(item.GetEvaluatedMetadata("Guid"), out Guid library)
					? new ComTypeLibrarySnapshot(library, int.TryParse(item.GetEvaluatedMetadata("VersionMajor"), out int major) ? major : 1,
						int.TryParse(item.GetEvaluatedMetadata("VersionMinor"), out int minor) ? minor : 0,
						item.GetEvaluatedMetadata("Lcid") is { Length: > 0 } lcid ? lcid : "0",
						item.GetEvaluatedMetadata("WrapperTool") is { Length: > 0 } wrapper ? wrapper : "tlbimp") : null,
				Aliases = item.GetEvaluatedMetadata("Aliases") is { Length: > 0 } aliases ? aliases : null,
				CopyLocal = bool.TryParse(item.GetEvaluatedMetadata(ReferenceProjectItem.CopyLocalMetadataName), out bool copy) ? copy : null,
				SpecificVersion = bool.TryParse(item.GetEvaluatedMetadata("SpecificVersion"), out bool specific) ? specific : null,
				ResolvedPath = resolved,
				FullName = type == ReferenceType.Reference ? AssemblyFullName(resolved) ?? (item.Include.Contains("Version=", StringComparison.OrdinalIgnoreCase) ? item.Include : null) : null,
				Description = resolved == null ? null : System.Diagnostics.FileVersionInfo.GetVersionInfo(resolved).FileDescription is { Length: > 0 } description ? description : null,
			};
		}

		static string AssemblyFullName(string path)
		{
			if (path == null)
				return null;
			try {
				return System.Reflection.AssemblyName.GetAssemblyName(path).FullName;
			} catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException or ArgumentException) {
				return null; // not a .NET assembly
			}
		}

		/// <summary>
		/// For each folder that holds a file, directly or further below, the shared project that all these files come from; null when
		/// one does not. One way up from every file: a project of icons has thousands of folders and files, too many to compare
		/// each with each on the UI thread.
		/// </summary>
		internal static Dictionary<string, string> SharedProjectsOfFolders(IReadOnlyList<ProjectFileSnapshot> files)
		{
			var shared = new Dictionary<string, string>(FileNameComparer);
			foreach (var file in files) {
				for (string folder = Path.GetDirectoryName(file.FilePath); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder)) {
					if (!shared.TryAdd(folder, file.SharedProjectPath) && !string.Equals(shared[folder], file.SharedProjectPath, StringComparison.OrdinalIgnoreCase))
						shared[folder] = null;
				}
			}
			return shared;
		}

		static bool IsLoaded(IProject project) => project is not (UnloadedProject or ErrorProject or MissingProject);

		static string FolderPath(ISolutionFolder folder)
			=> folder.ParentFolder == null || folder.ParentFolder is ISolution ? folder.Name : FolderPath(folder.ParentFolder) + "/" + folder.Name;

		static string[] TargetFrameworksOf(IProject project)
		{
			if (project is not MSBuildBasedProject msbuild)
				return Array.Empty<string>();
			string frameworks = msbuild.GetEvaluatedProperty("TargetFrameworks");
			if (string.IsNullOrWhiteSpace(frameworks))
				frameworks = msbuild.GetEvaluatedProperty("TargetFramework");
			return (frameworks ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		}

		/// <summary>The folders below <paramref name="projectDirectory"/> that are listed or hold a file, the ones between included.</summary>
		public static string[] FoldersOf(string projectDirectory, IEnumerable<string> listed, IEnumerable<string> files)
		{
			string root = Path.GetFullPath(projectDirectory).TrimEnd('/', '\\');
			var folders = new SortedSet<string>(FileNameComparer);
			foreach (string folder in listed.Select(f => Path.GetFullPath(f).TrimEnd('/', '\\')).Concat(files.Select(Path.GetDirectoryName))) {
				for (string current = folder; current != null && current.Length > root.Length && FileUtility.IsBaseDirectory(root, current); current = Path.GetDirectoryName(current)) {
					if (!folders.Add(current))
						break;
				}
			}
			return folders.ToArray();
		}

		static StringComparer FileNameComparer => OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

		/// <summary>Every profile of a launchSettings.json, whatever its kind; none when the file is missing or is not valid.</summary>
		public static LaunchProfileSnapshot[] ReadLaunchProfiles(string path)
		{
			try {
				if (!File.Exists(path))
					return Array.Empty<LaunchProfileSnapshot>();
				using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
				if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("profiles", out var profiles) || profiles.ValueKind != JsonValueKind.Object)
					return Array.Empty<LaunchProfileSnapshot>();
				return profiles.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object).Select(p => {
					var properties = Scalars(p.Value);
					var rule = PropertyPageRules.ForLaunchProfile(properties.GetValueOrDefault("commandName"));
					return new LaunchProfileSnapshot(p.Name, properties.GetValueOrDefault("commandName")) {
						CommandLineArguments = properties.GetValueOrDefault("commandLineArgs"),
						WorkingDirectory = properties.GetValueOrDefault("workingDirectory"),
						ApplicationUrl = properties.GetValueOrDefault("applicationUrl"),
						EnvironmentVariables = p.Value.TryGetProperty("environmentVariables", out var variables) && variables.ValueKind == JsonValueKind.Object ? Scalars(variables) : new Dictionary<string, string>(),
						Properties = properties,
						Categories = rule?.Categories ?? Array.Empty<PropertyCategorySnapshot>(),
						PropertyDescriptions = rule?.Properties ?? Array.Empty<UIPropertySnapshot>(),
					};
				}).ToArray();
			} catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) {
				LoggingService.Warn("Cannot read the launch profiles of " + path, ex);
				return Array.Empty<LaunchProfileSnapshot>();
			}
		}

		static Dictionary<string, string> Scalars(JsonElement element)
		{
			var values = new Dictionary<string, string>(StringComparer.Ordinal);
			foreach (var property in element.EnumerateObject()) {
				if (property.Value.ValueKind == JsonValueKind.String)
					values[property.Name] = property.Value.GetString();
				else if (property.Value.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
					values[property.Name] = property.Value.GetRawText();
			}
			return values;
		}

		/// <summary>The assembly, where <see cref="IProject.OutputAssemblyFullPath"/> is what starts (a .NET program's native launcher).</summary>
		internal static string OutputAssemblyOf(IProject project)
		{
			if (project is MSBuildBasedProject msbuild) {
				string framework = ProjectTargetFrameworkService.GetActiveTargetFramework(project);
				string path = string.IsNullOrEmpty(framework) ? msbuild.GetEvaluatedProperty("TargetPath") : msbuild.GetEvaluatedProperty("TargetPath", framework);
				if (!string.IsNullOrEmpty(path))
					return project.Directory.CombineFile(path).ToString();
			}
			return project.OutputAssemblyFullPath?.ToString();
		}

		// FileProjectItem.FileName of a reference is only a full path while the file exists.
		static string ReferencedPath(ProjectReferenceProjectItem reference) => reference.Project.Directory.CombineFile(reference.Include).ToString();

		/// <summary>
		/// Moves a project file to <paramref name="newPath"/> and loads it from there; references, configurations and startup
		/// projects follow. Saves the referencing projects, not the solution. Returns whether the solution preferences need saving.
		/// </summary>
		internal static bool RenameProject(ISolution solution, IProject project, string newPath)
		{
			string oldPath = project.FileName.ToString();
			var startup = solution.StartupEntries.Select(e => (Path: e.Project.FileName.ToString(), e.Action)).ToArray();
			bool multiple = solution.HasMultipleStartupProjects;
			var referencing = solution.Projects.Where(p => p != project && IsLoaded(p) && p.Items.OfType<ProjectReferenceProjectItem>().Any(r => FileUtility.IsEqualFileName(ReferencedPath(r), oldPath))).ToArray();
			SD.FileService.GetOpenFile(project.FileName)?.WorkbenchWindow?.CloseWindow(force: true);
			ISolutionFolder folder = project.ParentFolder;
			bool isCurrent = ReferenceEquals(SD.ProjectService.CurrentProject, project);
			// Out of the solution first: the project must not be loaded from a path that is about to disappear, and adding
			// it back is what writes the new path into the solution file.
			folder.Items.Remove(project);
			try {
				File.Move(oldPath, newPath);
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				IProject restored = folder.AddExistingProject(FileName.Create(oldPath));
				if (isCurrent)
					SD.ProjectService.CurrentProject = restored;
				throw;
			}
			if (File.Exists(oldPath + ".user"))
				File.Move(oldPath + ".user", newPath + ".user", overwrite: true);
			IProject renamed = folder.AddExistingProject(FileName.Create(newPath));
			renamed.ConfigurationMapping.CopyFrom(project.ConfigurationMapping);
			renamed.ActiveConfiguration = renamed.ConfigurationMapping.GetProjectConfiguration(solution.ActiveConfiguration);
			// The old one is disposed: the next save would ask it for its files.
			if (isCurrent)
				SD.ProjectService.CurrentProject = renamed;
			foreach (IProject other in referencing) {
				foreach (var reference in other.Items.OfType<ProjectReferenceProjectItem>().Where(r => FileUtility.IsEqualFileName(ReferencedPath(r), oldPath)).ToArray()) {
					reference.Include = FileUtility.GetRelativePath(other.Directory, newPath);
					if (reference.HasMetadata("Name"))
						reference.ProjectName = renamed.Name;
				}
				other.Save();
			}
			string Current(string path) => FileUtility.IsEqualFileName(path, oldPath) ? newPath : path;
			if (startup.Any(s => FileUtility.IsEqualFileName(s.Path, oldPath))) {
				if (multiple)
					solution.SetStartupEntries(startup.Select(s => new StartupEntry(FindProject(Current(s.Path)), s.Action)).Where(e => e.Project != null));
				else if (renamed.IsStartable)
					solution.StartupProject = renamed;
				return true;
			}
			return false;
		}

		static OutputGroupSnapshot[] OutputGroupsOf(IProject project, ProjectFileSnapshot[] files)
		{
			var groups = new List<OutputGroupSnapshot>();
			string output = OutputAssemblyOf(project);
			if (!string.IsNullOrEmpty(output)) {
				if (project is MSBuildBasedProject msbuild)
					AddBuiltGroups(groups, output, msbuild.GetEvaluatedProperty("DebugType"), msbuild.GetEvaluatedProperty("DocumentationFile"));
				else
					groups.Add(new OutputGroupSnapshot("Built", new[] { output }) { KeyOutput = output, RootDirectory = Path.GetDirectoryName(output) });
			}
			string projectDirectory = project.Directory.ToString();
			groups.Add(new OutputGroupSnapshot("SourceFiles", files.Where(f => f.ItemType == ItemType.Compile.ItemName).Select(f => f.FilePath).ToArray()) { RootDirectory = projectDirectory });
			groups.Add(new OutputGroupSnapshot("ContentFiles", files.Where(f => f.ItemType == ItemType.Content.ItemName).Select(f => f.FilePath).ToArray()) { RootDirectory = projectDirectory });
			return groups.ToArray();
		}

		static void AddBuiltGroups(List<OutputGroupSnapshot> groups, string output, string debugType, string documentation)
		{
			string directory = Path.GetDirectoryName(output);
			groups.Add(new OutputGroupSnapshot("Built", new[] { output }) { KeyOutput = output, RootDirectory = directory });
			if (!string.Equals(debugType, "none", StringComparison.OrdinalIgnoreCase) && !string.Equals(debugType, "embedded", StringComparison.OrdinalIgnoreCase))
				groups.Add(new OutputGroupSnapshot("Symbols", new[] { CompilableProject.GetFileBesideOutput(output, ".pdb") }) { RootDirectory = directory });
			if (!string.IsNullOrEmpty(documentation)) // the build copies it beside the assembly
				groups.Add(new OutputGroupSnapshot("Documentation", new[] { Path.Combine(directory, Path.GetFileName(documentation)) }) { RootDirectory = directory });
		}

		public Task<ProjectConfigurationSnapshot> GetProjectConfigurationAsync(string projectPath, string configuration, string platform, string targetFramework, IReadOnlyList<string> propertyNames, CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync(() => {
				if (RequireProject(projectPath) is not MSBuildBasedProject project)
					throw new ArgumentException("The project has no MSBuild properties: " + projectPath, nameof(projectPath));
				// The project's own spelling, or the one asked for is refused: MSBuild evaluates any name.
				static string Choose(string asked, string active, IEnumerable<string> known, string what)
					=> asked == null ? active : known.FirstOrDefault(name => string.Equals(name, asked, StringComparison.OrdinalIgnoreCase))
						?? throw new ArgumentException($"The project has no {what} '{asked}'.");
				configuration = Choose(configuration, project.ActiveConfiguration.Configuration, project.ConfigurationNames, "configuration");
				platform = Choose(platform, project.ActiveConfiguration.Platform, project.PlatformNames, "platform");
				targetFramework = Choose(targetFramework, ProjectTargetFrameworkService.GetActiveTargetFramework(project), TargetFrameworksOf(project), "target framework");
				if (string.IsNullOrEmpty(targetFramework))
					targetFramework = null;
				var values = project.GetEvaluatedProperties(configuration, platform, targetFramework, propertyNames.Concat(new[] { "TargetPath", "DebugType", "DocumentationFile" }));
				var groups = new List<OutputGroupSnapshot>();
				if (values["TargetPath"].Value is { Length: > 0 } target)
					AddBuiltGroups(groups, project.Directory.CombineFile(target).ToString(), values["DebugType"].Value, values["DocumentationFile"].Value);
				var names = propertyNames.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
				return new ProjectConfigurationSnapshot(configuration, platform, targetFramework) {
					Properties = names.ToDictionary(name => name, name => values[name].Value is { Length: > 0 } value ? value : null, StringComparer.OrdinalIgnoreCase),
					PropertyDetails = names.Select(name => Details(project, name, values[name])).ToArray(),
					OutputGroups = groups.ToArray(),
					RuleResults = RuleResultsOf(project, configuration, platform, targetFramework),
				};
			}, DispatcherPriority.Normal, cancellationToken);
		}

		static RuleResultSnapshot[] RuleResultsOf(MSBuildBasedProject project, string configuration, string platform, string targetFramework)
		{
			var rules = PropertyPageRules.For(project).Where(page => !string.IsNullOrEmpty(page.ItemType)).ToArray();
			if (rules.Length == 0)
				return Array.Empty<RuleResultSnapshot>();
			var items = project.GetEvaluatedItemIncludes(configuration, platform, targetFramework, rules.Select(r => r.ItemType));
			return rules.Select(rule => new RuleResultSnapshot(rule.Name,
				items.TryGetValue(rule.ItemType, out var includes) ? includes.Select(i => new RuleResultItemSnapshot(i)).ToArray() : Array.Empty<RuleResultItemSnapshot>())).ToArray();
		}

		static ProjectPropertySnapshot Details(IProject project, string name, MSBuildBasedProject.EvaluatedProjectProperty property)
		{
			string projectFile = project.FileName.ToString();
			var source = property.Value == null ? ProjectPropertySource.Undefined
				: property.IsGlobal ? ProjectPropertySource.Global
				: property.File == null ? (property.IsEnvironment ? ProjectPropertySource.Environment : ProjectPropertySource.BuiltIn)
				: FileUtility.IsEqualFileName(property.File, projectFile) ? ProjectPropertySource.ProjectFile
				: FileUtility.IsEqualFileName(property.File, projectFile + ".user") ? ProjectPropertySource.UserFile
				: ProjectPropertySource.Imported;
			return new ProjectPropertySnapshot(name, string.IsNullOrEmpty(property.Value) ? null : property.Value,
				string.IsNullOrEmpty(property.UnevaluatedValue) ? null : property.UnevaluatedValue, source, property.IsGlobal ? null : property.File);
		}

		public Task<IReadOnlyDictionary<string, string>> GetProjectPropertiesAsync(string projectPath, IReadOnlyList<string> names, CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync<IReadOnlyDictionary<string, string>>(() => {
				if (RequireProject(projectPath) is not MSBuildBasedProject project)
					throw new ArgumentException("The project has no MSBuild properties: " + projectPath, nameof(projectPath));
				// MSBuild does not tell an empty property from one that is not defined.
				return names.Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(name => name, name => project.GetEvaluatedProperty(name) is { Length: > 0 } value ? value : null, StringComparer.OrdinalIgnoreCase);
			}, DispatcherPriority.Normal, cancellationToken);
		}
		#endregion

		#region Build, run, load
		static ISolution RequireSolution() => SD.ProjectService.CurrentSolution ?? throw new ArgumentException("No solution is open.");

		static IProject FindProject(string path)
			=> SD.ProjectService.CurrentSolution?.Projects.FirstOrDefault(p => p.FileName != null && FileUtility.IsEqualFileName(p.FileName.ToString(), path));

		static IProject RequireProject(string path, bool loaded = true)
		{
			IProject project = FindProject(path) ?? throw new ArgumentException("The project is not in the open solution: " + path);
			if (loaded && !IsLoaded(project))
				throw new ArgumentException("The project is not loaded: " + path);
			return project;
		}

		static void RequireIdle()
		{
			if (SD.BuildService.IsBuilding)
				throw new InvalidOperationException("A build is running already.");
			if (SD.Debugger.IsDebuggerLoaded && SD.Debugger.IsDebugging)
				throw new InvalidOperationException("The IDE is debugging.");
		}

		static void RequireTrust(TrustCapability capability)
		{
			if (!WorkspaceTrust.Demand(capability))
				throw new UnauthorizedAccessException(WorkspaceTrust.DescribeDenial(capability));
		}

		public async Task<WorkspaceBuildResult> BuildWorkspaceAsync(WorkspaceBuildAction action, IReadOnlyList<string> projectPaths, IReadOnlyDictionary<string, string> properties, CancellationToken cancellationToken)
		{
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
			await StartAfterDesignerBuild.Instance.WaitForEndAsync(cancellationToken);
			ISolution solution = RequireSolution();
			var projects = projectPaths?.Select(path => RequireProject(path)).Distinct().ToArray();
			RequireTrust(TrustCapability.ExecuteBuild);
			RequireIdle();
			var options = new BuildOptions(action switch {
				WorkspaceBuildAction.Build => BuildTarget.Build,
				WorkspaceBuildAction.Rebuild => BuildTarget.Rebuild,
				WorkspaceBuildAction.Clean => BuildTarget.Clean,
				_ => throw new ArgumentOutOfRangeException(nameof(action)),
			});
			if (projects != null && action == WorkspaceBuildAction.Rebuild)
				options.TargetForDependencies = BuildTarget.Build; // only the projects asked for, as Rebuild Project does
			foreach (var (name, value) in properties ?? new Dictionary<string, string>())
				options.ProjectAdditionalProperties[name] = value;
			BuildResults results = await BuildAsync(solution, projects, options, cancellationToken);
			return new WorkspaceBuildResult(results.Result == BuildResultCode.Success, results.Result == BuildResultCode.Cancelled, results.ErrorCount, results.WarningCount) {
				Messages = results.Errors.Where(e => !e.IsMessage).Select(e => new BuildMessage(string.IsNullOrEmpty(e.FileName) ? null : e.FileName, e.Line, e.Column, e.ErrorCode, e.ErrorText ?? string.Empty, e.IsWarning)).ToArray(),
			};
		}

		// As the Build menu's commands do; projects is null for the solution.
		static async Task<BuildResults> BuildAsync(ISolution solution, IProject[] projects, BuildOptions options, CancellationToken cancellationToken)
		{
			TaskService.BuildMessageViewCategory.ClearText();
			TaskService.ClearExceptCommentTasks();
			ICSharpCode.SharpDevelop.Commands.SaveAllFiles.SaveAll();
			Task<BuildResults> build = projects == null ? SD.BuildService.BuildAsync(solution, options)
				: projects.Length == 1 ? SD.BuildService.BuildAsync(projects[0], options) : SD.BuildService.BuildAsync(projects, options);
			using (cancellationToken.Register(() => SD.MainThread.InvokeAsyncAndForget(() => {
				if (!build.IsCompleted) // another build may run by now
					SD.BuildService.CancelBuild();
			})))
				return await build;
		}

		public async Task<bool> LaunchProjectAsync(string projectPath, bool debug, CancellationToken cancellationToken)
		{
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
			await StartAfterDesignerBuild.Instance.WaitForEndAsync(cancellationToken);
			ISolution solution = RequireSolution();
			bool multiple = projectPath == null && solution.HasMultipleStartupProjects;
			IProject project = projectPath != null ? RequireProject(projectPath) : multiple ? null
				: solution.StartupProject ?? throw new InvalidOperationException("The solution has no startup project.");
			if (project != null && !project.IsStartable)
				throw new InvalidOperationException("The project cannot be started: " + project.FileName);
			if (multiple && StartupRun.Plan(solution.StartupEntries, !debug).Count == 0)
				throw new InvalidOperationException("No startup project is set to start.");
			RequireTrust(TrustCapability.ExecuteBuild);
			RequireTrust(TrustCapability.RunProgram);
			RequireIdle();
			if (BuildOptions.BuildOnExecute != BuildDetection.DoNotBuild) {
				BuildResults results = await BuildAsync(solution, projectPath == null ? null : new[] { project }, new BuildOptions(BuildTarget.Build) { BuildDetection = BuildOptions.BuildOnExecute }, cancellationToken);
				if (results.Result != BuildResultCode.Success || results.ErrorCount != 0)
					return false;
				cancellationToken.ThrowIfCancellationRequested();
				if (SD.ProjectService.CurrentSolution != solution || (project != null && !solution.Projects.Contains(project)))
					throw new InvalidOperationException("The solution was closed or changed during the build.");
			}
#pragma warning disable OD0001 // The IDE's own start: this is what the replacement runs.
			if (multiple) {
				Execute.StartMultiple(solution, debug);
			} else {
				StartupRun.End();
				Execute.StartProject(project, debug);
			}
#pragma warning restore OD0001
			return true;
		}

		public async Task<IProjectSessionHandle> StartProjectSessionAsync(ProjectSessionRequest request, Action<ProjectSessionEvent> sink, CancellationToken cancellationToken)
		{
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
			RequireSolution();
			IProject project = RequireProject(request.ProjectPath);
			RequireTrust(TrustCapability.RunProgram);
			return await ProjectSessions.StartAsync(project, request, sink, cancellationToken);
		}

		public Task<bool> SetProjectLoadedAsync(string projectPath, bool loaded, CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync(() => {
				IProject project = RequireProject(projectPath, loaded: false);
				// Unloading stops a debug session, which is not for an extension to do unasked.
				RequireIdle();
				// Read again from disk, so it must not hide what is only in memory.
				bool done = loaded ? SD.ProjectService.ReloadProject(project) : SD.ProjectService.UnloadProject(project, UnloadDocumentPolicy.Cancel);
				if (done)
					ProjectBrowserPad.RefreshView();
				return loaded ? done && FindProject(projectPath) is { } now && IsLoaded(now) : done;
			}, DispatcherPriority.Normal, cancellationToken);
		}
		#endregion

		#region Events
		/// <summary>
		/// Gathers the changes of projects: however many come at once, <c>report</c> runs once per project, on the main thread
		/// when it is idle again.
		/// </summary>
		sealed class ProjectChangeCollector : IDisposable
		{
			readonly Action<string> report;
			readonly HashSet<string> pending = new HashSet<string>(FileNameComparer);
			readonly List<IDisposable> subscriptions = new List<IDisposable>();

			public ProjectChangeCollector(Action<string> report)
			{
				this.report = report;
			}

			/// <summary>Main thread.</summary>
			public void Start()
			{
				SD.ProjectService.ProjectItemAdded += ItemChanged;
				SD.ProjectService.ProjectItemRemoved += ItemChanged;
				// A project's own save: its properties, references and packages among others.
				FileUtility.FileSaved += FileSaved;
				subscriptions.Add(MessageBus<ProjectTreeChangedMessageEventArgs>.Subscribe((sender, e) => Changed(e.Project?.FileName)));
				subscriptions.Add(MessageBus<ProjectReloadedMessageEventArgs>.Subscribe((sender, e) => Changed(e.Project.FileName)));
			}

			public void Dispose()
			{
				SD.ProjectService.ProjectItemAdded -= ItemChanged;
				SD.ProjectService.ProjectItemRemoved -= ItemChanged;
				FileUtility.FileSaved -= FileSaved;
				subscriptions.ForEach(s => s.Dispose());
			}

			void ItemChanged(object sender, ProjectItemEventArgs e) => Changed(e.Project?.FileName);

			void FileSaved(object sender, FileNameEventArgs e) => Changed(e.FileName);

			void Changed(FileName file)
			{
				// Documents are saved too: only a project file's path ends in "proj".
				if (file == null || !Path.GetExtension(file.ToString()).EndsWith("proj", StringComparison.OrdinalIgnoreCase))
					return;
				string path = file.ToString();
				lock (pending) {
					if (!pending.Add(path))
						return;
				}
				SD.MainThread.InvokeAsyncAndForget(() => {
					lock (pending)
						pending.Remove(path);
					report(path);
				}, DispatcherPriority.Background);
			}
		}
		#endregion

		#region Changes
		public Task UpdateWorkspaceAsync(IReadOnlyList<ProjectChange> changes, CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync(() => {
				// Check every change first, so the batch is applied whole or not at all.
				var update = new WorkspaceUpdate(SD.ProjectService.CurrentSolution);
				var plan = PlanWorkspaceChanges(changes, FindProject, (project, file) => project.FindFile(FileName.Create(file)) != null, File.Exists, update.Check);
				// The IDE's own writes must not look like changes from outside.
				FileChangeWatcher.DisableAllChangeWatchers();
				try {
					// A renamed or removed project is another object afterwards, so those come last.
					foreach (var (project, change) in plan.OrderBy(p => p.Change.Kind is ProjectChangeKind.RenameProject or ProjectChangeKind.RemoveProject))
						update.Apply(project, change);
					update.Save();
				} finally {
					FileChangeWatcher.EnableAllChangeWatchers();
				}
			}, DispatcherPriority.Normal, cancellationToken);
		}

		/// <summary>One batch of workspace changes: checks all, applies each, then saves what was touched.</summary>
		sealed class WorkspaceUpdate
		{
			readonly ISolution solution;
			readonly List<IProject> touched = new List<IProject>();
			readonly List<IProject> restore = new List<IProject>();
			/// <summary>Files to add once their project has been evaluated again: a wildcard may include them by then.</summary>
			readonly List<(IProject Project, string File, string ItemType, string Link)> created = new List<(IProject, string, string, string)>();
			/// <summary>Each launchSettings.json as the changes checked so far leave it.</summary>
			readonly Dictionary<IProject, string> launchSettings = new Dictionary<IProject, string>();
			bool saveSolution, saveSolutionPreferences;

			public WorkspaceUpdate(ISolution solution)
			{
				this.solution = solution;
			}

			static Exception Invalid(string message) => new ArgumentException(message);

			#region Check
			public void Check(IProject project, ProjectChange change)
			{
				if (solution == null)
					throw Invalid("No solution is open.");
				if (project != null && !IsLoaded(project) && change.Kind != ProjectChangeKind.RemoveProject)
					throw Invalid("The project is not loaded: " + change.ProjectPath);
				switch (change.Kind) {
					case ProjectChangeKind.CreateFile:
					case ProjectChangeKind.CreateFolder:
						CheckFree(change.FilePath);
						break;
					case ProjectChangeKind.RenameFile:
					case ProjectChangeKind.RenameFolder:
						bool folder = change.Kind == ProjectChangeKind.RenameFolder;
						if (folder ? !Directory.Exists(change.FilePath) : !File.Exists(change.FilePath))
							throw new FileNotFoundException("The " + (folder ? "folder" : "file") + " to rename does not exist.", change.FilePath);
						string path = Path.GetFullPath(change.FilePath).TrimEnd('/', '\\');
						if (FileUtility.IsEqualFileName(path, project.Directory.ToString()) || !FileUtility.IsBaseDirectory(project.Directory, path))
							throw Invalid("Not in the project's folder: " + change.FilePath);
						if (FileUtility.IsEqualFileName(path, project.FileName))
							throw Invalid("Use RenameProject to rename a project file.");
						string target = RenamedPath(change);
						if (!FileUtility.IsEqualFileName(target, path)) // else only the case changes
							CheckFree(target);
						break;
					case ProjectChangeKind.AddProjectReference:
						IProject referenced = FindProject(change.FilePath) ?? throw Invalid("The project to reference is not in the open solution: " + change.FilePath);
						if (ProjectReferences.ClosesCircle(project, referenced))
							throw Invalid("A project cannot reference itself, directly or through others: " + change.FilePath);
						break;
					case ProjectChangeKind.RemoveProjectReference:
					case ProjectChangeKind.AddAssemblyReference:
					case ProjectChangeKind.RemoveAssemblyReference:
						break;
					case ProjectChangeKind.AddComReference:
					case ProjectChangeKind.AddNativeReference:
						MSBuild(project);
						if (string.IsNullOrWhiteSpace(change.Name))
							throw Invalid("A reference needs a name.");
						// The batch checks these too, but the RPC takes a change from any client, and Apply must not fail halfway.
						if (change.Kind == ProjectChangeKind.AddComReference) {
							string[] library = (change.Value ?? string.Empty).Split(';');
							if (library.Length != 5 || !Guid.TryParse(library[0], out Guid guid) || guid == Guid.Empty
								|| !int.TryParse(library[1], NumberStyles.None, CultureInfo.InvariantCulture, out _)
								|| !int.TryParse(library[2], NumberStyles.None, CultureInfo.InvariantCulture, out _)
								|| string.IsNullOrWhiteSpace(library[3])
								|| library[4] is not ("tlbimp" or "aximp" or "primary" or "primaryortlbimp"))
								throw Invalid("Not a type library: " + change.Value);
						} else if (string.IsNullOrEmpty(change.FilePath) || !string.Equals(Path.GetExtension(change.FilePath), ".manifest", StringComparison.OrdinalIgnoreCase)) {
							throw Invalid("A native reference names a .manifest file: " + change.FilePath);
						}
						if (Assembly(project, change.Name) is { } otherReference && otherReference.ItemType.ItemName != (change.Kind == ProjectChangeKind.AddComReference ? ItemType.COMReference.ItemName : NativeReference))
							throw Invalid("The project already has another kind of reference named " + change.Name);
						break;
					case ProjectChangeKind.SetPackageReference:
						if (!VersionRange.TryParse(change.Value, out _))
							throw Invalid("Not a package version: " + change.Value);
						if (ProjectPackageReferences.HasConditionalCentralVersion(MSBuild(project), change.Name))
							throw Invalid("The version of " + change.Name + " depends on a condition in Directory.Packages.props; change it there.");
						break;
					case ProjectChangeKind.RemovePackageReference:
						MSBuild(project);
						break;
					case ProjectChangeKind.SetProperty:
					case ProjectChangeKind.SetUserProperty:
						MSBuild(project);
						try {
							XmlConvert.VerifyNCName(change.Name);
						} catch (XmlException) {
							throw Invalid("Not a property name: " + change.Name);
						}
						if (change.Configuration != null && !Has(project.ConfigurationNames, change.Configuration))
							throw Invalid("The project has no configuration " + change.Configuration);
						if (change.Platform != null && !Has(project.PlatformNames, change.Platform))
							throw Invalid("The project has no platform " + change.Platform);
						break;
					case ProjectChangeKind.SetFileMetadata:
						MSBuild(project);
						if (project.FindFile(FileName.Create(change.FilePath)) == null)
							throw Invalid("The file is not in the project: " + change.FilePath);
						try {
							XmlConvert.VerifyNCName(change.Name);
						} catch (XmlException) {
							throw Invalid("Not a metadata name: " + change.Name);
						}
						if (BuiltInMetadata.Contains(change.Name))
							throw Invalid("MSBuild itself defines this metadata: " + change.Name);
						break;
					case ProjectChangeKind.SetAssemblyReferenceCopyLocal:
						MSBuild(project);
						if (Assembly(project, change.Name) == null)
							throw Invalid("The project does not reference the assembly " + change.Name);
						break;
					case ProjectChangeKind.SetProjectReferenceCopyLocal:
						MSBuild(project);
						if (ReferenceTo(project, change.FilePath) == null)
							throw Invalid("The project does not reference the project " + change.FilePath);
						break;
					case ProjectChangeKind.AddSharedProjectReference:
						MSBuild(project);
						if (!File.Exists(change.FilePath))
							throw new FileNotFoundException("The shared project does not exist.", change.FilePath);
						if (!File.Exists(SharedItemsFile(change.FilePath)))
							throw new FileNotFoundException("The shared project's items file does not exist.", SharedItemsFile(change.FilePath));
						break;
					case ProjectChangeKind.RemoveSharedProjectReference:
						MSBuild(project);
						break;
					case ProjectChangeKind.AddProjectConfiguration:
					case ProjectChangeKind.AddProjectPlatform:
						var existing = NamesOf(MSBuild(project), change.Kind == ProjectChangeKind.AddProjectPlatform);
						// The names go into a list that semicolons separate.
						if (existing.ValidateName(change.Name) is not { } added || added.IndexOfAny(new[] { ';', '$', '|' }) >= 0)
							throw Invalid("Not a configuration or platform name: " + change.Name);
						if (Has(existing, added))
							throw Invalid("The project has it already: " + added);
						if (change.Value != null && !Has(existing, change.Value))
							throw Invalid("The project has no configuration or platform " + change.Value);
						break;
					case ProjectChangeKind.RemoveProjectConfiguration:
					case ProjectChangeKind.RemoveProjectPlatform:
						var present = NamesOf(MSBuild(project), change.Kind == ProjectChangeKind.RemoveProjectPlatform);
						if (!Has(present, change.Name))
							throw Invalid("The project has no configuration or platform " + change.Name);
						if (present.Count == 1)
							throw Invalid("The last configuration or platform cannot be removed: " + change.Name);
						break;
					case ProjectChangeKind.AddProject:
						if (!File.Exists(change.ProjectPath))
							throw new FileNotFoundException("The project to add does not exist.", change.ProjectPath);
						if (FindProject(change.ProjectPath) != null)
							throw Invalid("The project is in the solution already: " + change.ProjectPath);
						break;
					case ProjectChangeKind.RemoveProject:
						break;
					case ProjectChangeKind.RenameProject:
						string renamed = RenamedProjectPath(change);
						if (!FileUtility.IsEqualFileName(renamed, change.ProjectPath))
							CheckFree(renamed);
						if (SD.FileService.GetOpenedFile(project.FileName)?.IsDirty == true)
							throw Invalid("The project file has unsaved changes: " + change.ProjectPath);
						break;
					case ProjectChangeKind.SetStartupProjects:
						foreach (string startup in change.Paths ?? Array.Empty<string>()) {
							if (!RequireProject(startup).IsStartable)
								throw Invalid("The project cannot be started: " + startup);
						}
						if (change.Paths == null || change.Paths.Count == 0)
							throw Invalid("At least one startup project is required.");
						break;
					case ProjectChangeKind.CreateSolutionFolder:
						if (FindFolder(change.Name) != null)
							throw Invalid("The solution folder exists already: " + change.Name);
						break;
					case ProjectChangeKind.RenameSolutionFolder:
						ISolutionFolder renamedFolder = FindFolder(change.Name) ?? throw Invalid("The solution has no folder " + change.Name);
						if (renamedFolder.ParentFolder.Items.OfType<ISolutionFolder>().Any(f => f != renamedFolder && string.Equals(f.Name, change.Value, StringComparison.OrdinalIgnoreCase)))
							throw Invalid("The solution folder exists already: " + change.Value);
						break;
					case ProjectChangeKind.AddSolutionConfiguration:
						if (solution.ConfigurationNames.ValidateName(change.Name) is not { } name)
							throw Invalid("Not a configuration name: " + change.Name);
						if (HasConfiguration(name))
							throw Invalid("The solution has the configuration already: " + name);
						if (change.Value != null && !HasConfiguration(change.Value))
							throw Invalid("The solution has no configuration " + change.Value);
						break;
					case ProjectChangeKind.RemoveSolutionConfiguration:
						if (!HasConfiguration(change.Name))
							throw Invalid("The solution has no configuration " + change.Name);
						if (ConfigurationAndPlatform.ConfigurationNameComparer.Equals(solution.ActiveConfiguration.Configuration, change.Name))
							throw Invalid("The active configuration cannot be removed: " + change.Name);
						break;
					case ProjectChangeKind.AddLaunchProfile:
					case ProjectChangeKind.RemoveLaunchProfile:
					case ProjectChangeKind.RenameLaunchProfile:
					case ProjectChangeKind.DuplicateLaunchProfile:
					case ProjectChangeKind.SetLaunchProfileProperty:
						try {
							if (!launchSettings.TryGetValue(project, out string text))
								text = LaunchSettingsEditor.ReadFile(LaunchSettingsProfile.GetPath(project.Directory));
							launchSettings[project] = EditLaunchSettings(text, change);
						} catch (LaunchSettingsEditException ex) {
							throw Invalid(ex.Message);
						}
						break;
					default:
						throw Invalid("Unknown change: " + change.Kind);
				}
			}

			static void CheckFree(string path)
			{
				if (File.Exists(path) || Directory.Exists(path))
					throw Invalid("It exists already: " + path);
			}

			static MSBuildBasedProject MSBuild(IProject project) => project as MSBuildBasedProject ?? throw Invalid("Not an MSBuild project: " + project.FileName);

			static readonly HashSet<string> BuiltInMetadata = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
				"FullPath", "RootDir", "Filename", "Extension", "RelativeDir", "Directory", "RecursiveDir", "Identity", "ModifiedTime", "CreatedTime", "AccessedTime",
				"DefiningProjectFullPath", "DefiningProjectDirectory", "DefiningProjectName", "DefiningProjectExtension",
			};

			static bool Has(IEnumerable<string> names, string name) => names.Contains(name, ConfigurationAndPlatform.ConfigurationNameComparer);

			static IConfigurationOrPlatformNameCollection NamesOf(IProject project, bool platforms) => platforms ? project.PlatformNames : project.ConfigurationNames;

			/// <summary>The .projitems of a shared project, which its .shproj imports; by convention it has the same name.</summary>
			static string SharedItemsFile(string path)
			{
				try {
					return SharedProjectItemsFile.Locate(path);
				} catch (XmlException ex) {
					throw Invalid("Cannot read the shared project " + path + ": " + ex.Message);
				}
			}

			static string RenamedPath(ProjectChange change) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(change.FilePath).TrimEnd('/', '\\')), change.Value);

			static string RenamedProjectPath(ProjectChange change) => Path.Combine(Path.GetDirectoryName(change.ProjectPath), change.Value + Path.GetExtension(change.ProjectPath));

			bool HasConfiguration(string name) => solution.ConfigurationNames.Contains(name, ConfigurationAndPlatform.ConfigurationNameComparer);

			ISolutionFolder FindFolder(string path)
			{
				ISolutionFolder folder = solution;
				foreach (string name in path.Split('/')) {
					folder = folder.Items.OfType<ISolutionFolder>().FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
					if (folder == null)
						return null;
				}
				return folder;
			}

			static string EditLaunchSettings(string text, ProjectChange change)
			{
				switch (change.Kind) {
					case ProjectChangeKind.AddLaunchProfile:
						text = LaunchSettingsEditor.AddProfile(text, change.Name, null);
						return change.Value is null or "Project" ? text : LaunchSettingsEditor.SetProfileProperty(text, change.Name, "commandName", change.Value);
					case ProjectChangeKind.RemoveLaunchProfile:
						return LaunchSettingsEditor.RemoveProfile(text, change.Name);
					case ProjectChangeKind.RenameLaunchProfile:
						return LaunchSettingsEditor.RenameProfile(text, change.Name, change.Value);
					case ProjectChangeKind.DuplicateLaunchProfile:
						return LaunchSettingsEditor.DuplicateProfile(text, change.Name, change.Value);
					default:
						return LaunchSettingsEditor.SetProfileProperty(text, change.Name, change.PropertyName, change.Value);
				}
			}
			#endregion

			/// <summary>What the Output pad says about a file whose custom tool should run but that has none.</summary>
			internal static string SkippedCustomTool(string file) =>
				"Skipped " + file + ": it has no custom tool. Set Custom Tool in the Properties pad, such as TextTemplatingFileGenerator for a T4 template.";

			#region Apply
			public void Apply(IProject project, ProjectChange change)
			{
				switch (change.Kind) {
					case ProjectChangeKind.AddFile:
						created.Add((project, change.FilePath, change.ItemType, change.Value));
						Touch(project);
						break;
					case ProjectChangeKind.RemoveFile:
						if (created.RemoveAll(c => c.Project == project && FileUtility.IsEqualFileName(c.File, change.FilePath)) == 0)
							project.Items.Remove(project.FindFile(FileName.Create(change.FilePath)));
						Touch(project);
						break;
					case ProjectChangeKind.RunCustomTool:
						// The tool runs off the main thread and adds its own output; the project is saved then.
						if (project.FindFile(FileName.Create(change.FilePath)) is FileProjectItem item && !string.IsNullOrEmpty(item.CustomTool)) {
							CustomToolsService.RunCustomTool(item, showMessageBoxOnErrors: false);
						} else {
							IOutputCategory output = CustomToolContext.StaticMessageView;
							output.AppendLine(SkippedCustomTool(change.FilePath));
							output.Activate(bringPadToFront: true);
						}
						break;
					case ProjectChangeKind.CreateFile:
						Directory.CreateDirectory(Path.GetDirectoryName(change.FilePath));
						File.WriteAllText(change.FilePath, change.Value, new UTF8Encoding(false));
						created.Add((project, change.FilePath, null, null));
						Touch(project);
						break;
					case ProjectChangeKind.CreateFolder:
						Directory.CreateDirectory(change.FilePath);
						break;
					case ProjectChangeKind.RenameFile:
					case ProjectChangeKind.RenameFolder:
						// Open documents follow, and the solution renames the items of every project that has them.
						string source = Path.GetFullPath(change.FilePath).TrimEnd('/', '\\');
						if (!SD.FileService.RenameFile(source, RenamedPath(change), change.Kind == ProjectChangeKind.RenameFolder) && source != RenamedPath(change))
							throw new IOException("Could not rename " + change.FilePath);
						foreach (IProject other in solution.Projects.Where(p => IsLoaded(p) && FileUtility.IsBaseDirectory(p.Directory, source)))
							Touch(other);
						break;
					case ProjectChangeKind.AddProjectReference:
						if (ReferenceTo(project, change.FilePath) == null) {
							var reference = new ProjectReferenceProjectItem(project, FindProject(change.FilePath));
							if (project is MSBuildBasedProject { IsSdkStyleProject: true }) {
								// An SDK-style project finds it by its path alone.
								reference.RemoveMetadata("Project");
								reference.RemoveMetadata("Name");
							}
							project.Items.Add(reference);
							Touch(project);
							Restore(project);
						}
						break;
					case ProjectChangeKind.RemoveProjectReference:
						if (ReferenceTo(project, change.FilePath) is { } removedReference) {
							project.Items.Remove(removedReference);
							Touch(project);
							Restore(project);
						}
						break;
					case ProjectChangeKind.AddAssemblyReference:
						if (Assembly(project, change.Name) == null) {
							var assembly = new ReferenceProjectItem(project, change.Name);
							if (change.FilePath.Length > 0)
								assembly.HintPath = FileUtility.GetRelativePath(project.Directory, change.FilePath);
							project.Items.Add(assembly);
							Touch(project);
						}
						break;
					case ProjectChangeKind.AddComReference:
						if (Assembly(project, change.Name) == null) {
							string[] library = change.Value.Split(';');
							var com = new UnknownProjectItem(project, ItemType.COMReference.ItemName, change.Name);
							foreach (var (metadata, value) in new[] { ("Guid", library[0]), ("VersionMajor", library[1]), ("VersionMinor", library[2]), ("Lcid", library[3]), ("WrapperTool", library[4]), ("Isolated", "False") })
								com.SetEvaluatedMetadata(metadata, value);
							project.Items.Add(com);
							Touch(project);
						}
						break;
					case ProjectChangeKind.AddNativeReference:
						if (Assembly(project, change.Name) == null) {
							var native = new UnknownProjectItem(project, NativeReference, change.Name);
							native.SetEvaluatedMetadata("HintPath", FileUtility.GetRelativePath(project.Directory, change.FilePath));
							project.Items.Add(native);
							Touch(project);
						}
						break;
					case ProjectChangeKind.RemoveAssemblyReference:
						if (Assembly(project, change.Name) is { } removedAssembly) {
							project.Items.Remove(removedAssembly);
							Touch(project);
						}
						break;
					case ProjectChangeKind.SetPackageReference:
						ProjectPackageReferences.AddOrUpdate(MSBuild(project), change.Name, change.Value);
						Touch(project);
						Restore(project);
						break;
					case ProjectChangeKind.RemovePackageReference:
						if (ProjectPackageReferences.Remove(MSBuild(project), change.Name)) {
							Touch(project);
							Restore(project);
						}
						break;
					case ProjectChangeKind.SetProperty:
					case ProjectChangeKind.SetUserProperty:
						if (change.Configuration != null || change.Platform != null)
							MSBuild(project).SetPropertyIn(change.Configuration, change.Platform, change.Name, change.Value, change.Kind == ProjectChangeKind.SetUserProperty, !change.IsExpression);
						else
							MSBuild(project).SetProperty(null, null, change.Name, change.Value,
								change.Kind == ProjectChangeKind.SetUserProperty ? PropertyStorageLocations.Base | PropertyStorageLocations.UserFile : PropertyStorageLocations.Base, !change.IsExpression);
						Touch(project);
						break;
					case ProjectChangeKind.SetFileMetadata:
						if (project.FindFile(FileName.Create(change.FilePath)) is { } file) { // else an earlier change removed it
							MSBuild(project).SetItemMetadata(file, change.Name, change.Value);
							Touch(project);
						}
						break;
					case ProjectChangeKind.SetAssemblyReferenceCopyLocal:
					case ProjectChangeKind.SetProjectReferenceCopyLocal:
						ProjectItem copied = change.Kind == ProjectChangeKind.SetAssemblyReferenceCopyLocal ? Assembly(project, change.Name) : ReferenceTo(project, change.FilePath);
						if (copied != null) {
							MSBuild(project).SetItemMetadata(copied, ReferenceProjectItem.CopyLocalMetadataName, change.Value);
							Touch(project);
						}
						break;
					case ProjectChangeKind.AddSharedProjectReference:
						string itemsFile = SharedItemsFile(change.FilePath);
						if (!MSBuild(project).GetSharedProjects().Any(s => FileUtility.IsEqualFileName(s, itemsFile))) {
							MSBuild(project).AddSharedProject(itemsFile);
							Touch(project);
						}
						break;
					case ProjectChangeKind.RemoveSharedProjectReference:
						if (MSBuild(project).RemoveSharedProject(File.Exists(change.FilePath) ? SharedItemsFile(change.FilePath) : Path.ChangeExtension(change.FilePath, ".projitems")))
							Touch(project);
						break;
					case ProjectChangeKind.AddProjectConfiguration:
					case ProjectChangeKind.AddProjectPlatform:
						NamesOf(project, change.Kind == ProjectChangeKind.AddProjectPlatform).Add(change.Name, change.Value);
						Touch(project);
						saveSolution = true; // what the solution's configurations map to may have changed
						break;
					case ProjectChangeKind.RemoveProjectConfiguration:
					case ProjectChangeKind.RemoveProjectPlatform:
						NamesOf(project, change.Kind == ProjectChangeKind.RemoveProjectPlatform).Remove(change.Name);
						Touch(project);
						saveSolution = true;
						break;
					case ProjectChangeKind.AddProject:
						(change.Name == null ? solution : EnsureFolder(change.Name)).AddExistingProject(FileName.Create(change.ProjectPath));
						saveSolution = true;
						break;
					case ProjectChangeKind.RemoveProject:
						touched.Remove(project);
						project.ParentFolder.Items.Remove(project);
						saveSolution = true;
						break;
					case ProjectChangeKind.RenameProject:
						RenameProject(project, RenamedProjectPath(change));
						break;
					case ProjectChangeKind.SetStartupProjects:
						if (change.Paths.Count == 1)
							solution.StartupProject = FindProject(change.Paths[0]);
						else
							solution.SetStartupEntries(change.Paths.Select(p => new StartupEntry(FindProject(p), StartupAction.Start)));
						saveSolutionPreferences = true;
						break;
					case ProjectChangeKind.CreateSolutionFolder:
						EnsureFolder(change.Name);
						saveSolution = true;
						break;
					case ProjectChangeKind.RenameSolutionFolder:
						FindFolder(change.Name).Name = change.Value;
						saveSolution = true;
						break;
					case ProjectChangeKind.AddSolutionConfiguration:
						solution.ConfigurationNames.Add(change.Name, change.Value ?? solution.ActiveConfiguration.Configuration);
						saveSolution = true;
						break;
					case ProjectChangeKind.RemoveSolutionConfiguration:
						solution.ConfigurationNames.Remove(change.Name);
						saveSolution = true;
						break;
					case ProjectChangeKind.RenameLaunchProfile when project.Preferences.Get(LaunchSettingsProfile.SelectedProfilePreferenceKey, string.Empty) == change.Name:
						project.Preferences.Set(LaunchSettingsProfile.SelectedProfilePreferenceKey, change.Value);
						project.SavePreferences();
						break;
				}
			}

			void Touch(IProject project)
			{
				if (!touched.Contains(project))
					touched.Add(project);
			}

			void Restore(IProject project)
			{
				if (!restore.Contains(project))
					restore.Add(project);
			}

			static ProjectReferenceProjectItem ReferenceTo(IProject project, string path)
				=> project.Items.OfType<ProjectReferenceProjectItem>().FirstOrDefault(r => FileUtility.IsEqualFileName(ReferencedPath(r), path));

			// "Name, Version=..." is the assembly too.
			static ProjectItem Assembly(IProject project, string name)
				=> project.Items.FirstOrDefault(r => (r.ItemType == ItemType.Reference || r.ItemType == ItemType.COMReference || r.ItemType.ItemName == NativeReference)
					&& string.Equals(r.Include.Split(',')[0].Trim(), name.Split(',')[0].Trim(), StringComparison.OrdinalIgnoreCase));

			ISolutionFolder EnsureFolder(string path)
			{
				ISolutionFolder folder = solution;
				foreach (string name in path.Split('/'))
					folder = folder.Items.OfType<ISolutionFolder>().FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)) ?? folder.CreateFolder(name);
				return folder;
			}

			void RenameProject(IProject project, string newPath)
			{
				SaveProjects();
				saveSolutionPreferences |= SDExtensibilityHost.RenameProject(solution, project, newPath);
				saveSolution = true;
			}

			void SaveProjects()
			{
				foreach (var group in created.GroupBy(c => c.Project).ToArray()) {
					// The new files are on disk now: the project's wildcards may include them.
					(group.Key as MSBuildBasedProject)?.PerformUpdateOnProjectFile(() => { });
					foreach (var (project, file, itemType, link) in group) {
						var fileName = FileName.Create(file);
						if (project.FindFile(fileName) != null)
							continue;
						var item = new FileProjectItem(project, itemType != null ? new ItemType(itemType) : project.GetDefaultItemType(file)) { FileName = fileName };
						if (link != null)
							item.SetEvaluatedMetadata("Link", link);
						project.Items.Add(item);
					}
				}
				created.Clear();
				foreach (IProject project in touched)
					project.Save();
				touched.Clear();
			}

			public void Save()
			{
				SaveProjects();
				foreach (var (project, text) in launchSettings) {
					string path = LaunchSettingsProfile.GetPath(project.Directory);
					try {
						LaunchSettingsEditor.WriteFile(path, text);
					} catch (LaunchSettingsEditException ex) {
						throw new IOException(ex.Message);
					}
				}
				if (saveSolution)
					solution.Save();
				if (saveSolutionPreferences)
					solution.SavePreferences();
				foreach (IProject project in restore.Where(p => !p.IsDisposed))
					SD.GetService<IWorkspaceRestoreService>()?.RestoreProject(project);
				ProjectBrowserPad.RefreshView();
				System.Windows.Input.CommandManager.InvalidateRequerySuggested();
			}
			#endregion
		}
		#endregion
	}
}
