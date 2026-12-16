using System;
using System.Diagnostics.CodeAnalysis;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility.Workspaces
{
	/// <summary>A NuGet package a project references directly; the version is null when the project gives none.</summary>
	public sealed record PackageReferenceSnapshot(string Name, string? Version);

	/// <summary>The kind of a reference, after VS's project query <c>ReferenceType</c>.</summary>
	public enum ReferenceType
	{
		/// <summary>An assembly, by name or path (<c>Reference</c>).</summary>
		Reference,
		/// <summary>Another project (<c>ProjectReference</c>); these are listed in <see cref="IProjectSnapshot.ProjectReferenceDetails"/>.</summary>
		ProjectReference,
		/// <summary>A COM type library (<c>COMReference</c>).</summary>
		COMReference,
		/// <summary>A native assembly through its manifest (<c>NativeReference</c>), for registration-free COM.</summary>
		NativeReference,
	}

	/// <summary>The type library a COM reference names.</summary>
	public sealed record ComTypeLibrarySnapshot(Guid Guid, int VersionMajor, int VersionMinor, string Lcid, string WrapperTool);

	/// <summary>
	/// An assembly a project references by name, or a COM or native reference (<see cref="Type"/>); the path is its hint
	/// path in full, or null.
	/// </summary>
	public sealed record AssemblyReferenceSnapshot(string Name, string? HintPath)
	{
		public ReferenceType Type { get; init; } = ReferenceType.Reference;

		/// <summary>The type library of a <see cref="ReferenceType.COMReference"/>; null for the others.</summary>
		public ComTypeLibrarySnapshot? TypeLibrary { get; init; }

		/// <summary>
		/// The assembly's full name, read from <see cref="ResolvedPath"/>; otherwise <see cref="Name"/> when it is a full name
		/// (it has a version); otherwise null.
		/// </summary>
		public string? FullName { get; init; }

		/// <summary>The file description of <see cref="ResolvedPath"/>, from its version resource; null when it has none.</summary>
		public string? Description { get; init; }

		/// <summary>The <c>extern alias</c> names the project gives it, separated by commas; null when it gives none.</summary>
		public string? Aliases { get; init; }

		/// <summary>Whether the build copies it beside the output; null when the project does not say, so that the build decides.</summary>
		public bool? CopyLocal { get; init; }

		/// <summary>The file the reference stands for, found from its hint path or beside the project; null when it is not found there.</summary>
		public string? ResolvedPath { get; init; }

		/// <summary>Whether <see cref="ResolvedPath"/> names a file that exists. A framework assembly that the build resolves is not found this way.</summary>
		public bool Resolved => ResolvedPath != null;

		/// <summary>Whether only the version in <see cref="Name"/> will do; null when the project does not say.</summary>
		public bool? SpecificVersion { get; init; }

		/// <summary>The version that <see cref="Name"/> gives, or null.</summary>
		public string? Version => NamePart("Version");

		/// <summary>The culture that <see cref="Name"/> gives, or null.</summary>
		public string? Culture => NamePart("Culture");

		// "System.Xml, Version=4.0.0.0, Culture=neutral"
		string? NamePart(string key) => Name.Split(',').Skip(1).Select(part => part.Split('=', 2))
			.FirstOrDefault(part => part.Length == 2 && part[0].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))?[1].Trim();
	}

	/// <summary>A project's reference to another project of the solution, by the full path of that project's file.</summary>
	public sealed record ProjectReferenceSnapshot(string Path)
	{
		/// <summary>The <c>extern alias</c> names the project gives it, separated by commas; null when it gives none.</summary>
		public string? Aliases { get; init; }

		/// <summary>Whether the build copies its output beside the project's own; null when the project does not say, which means yes.</summary>
		public bool? CopyLocal { get; init; }

		/// <summary>False when the other project is only built first, and its assembly is not referenced.</summary>
		public bool ReferencesOutput { get; init; } = true;
	}

	/// <summary>Where the value of an MSBuild property comes from.</summary>
	public enum ProjectPropertySource
	{
		/// <summary>Nothing defines the property.</summary>
		Undefined,
		/// <summary>The project file.</summary>
		ProjectFile,
		/// <summary>The <c>.user</c> file beside the project file.</summary>
		UserFile,
		/// <summary>A file the project imports: the SDK, a <c>Directory.Build.props</c>, a package.</summary>
		Imported,
		/// <summary>The IDE, which sets it for the whole evaluation, as it does <c>Configuration</c>.</summary>
		Global,
		/// <summary>An environment variable.</summary>
		Environment,
		/// <summary>MSBuild itself, such as <c>MSBuildProjectName</c>.</summary>
		BuiltIn,
	}

	/// <summary>
	/// An MSBuild property of a project: its evaluated value (null when it is empty or not defined), that value as it is
	/// written, with <c>$(...)</c> not expanded, and where it was set last. <see cref="FilePath"/> is the file that
	/// sets it, or null when no file does.
	/// </summary>
	public sealed record ProjectPropertySnapshot(string Name, string? Value, string? UnevaluatedValue, ProjectPropertySource Source, string? FilePath);

	/// <summary>
	/// Whether and how a solution configuration builds one project (its full path): the project configuration and platform it
	/// maps to.
	/// </summary>
	public sealed record ProjectContextSnapshot(string ProjectPath, string Configuration, string Platform, bool IsBuilt);

	/// <summary>A configuration of the solution, such as <c>Debug|Any CPU</c>, and what it means for each project.</summary>
	public sealed record SolutionConfigurationSnapshot(string Configuration, string Platform, IReadOnlyList<ProjectContextSnapshot> ProjectContexts);

	/// <summary>A project as one of its configurations evaluates it, active or not.</summary>
	public sealed record ProjectConfigurationSnapshot(string Configuration, string Platform, string? TargetFramework)
	{
		/// <summary>The properties that were asked for, evaluated; null for one that is empty or not defined.</summary>
		public IReadOnlyDictionary<string, string?> Properties { get; init; } = new Dictionary<string, string?>();

		/// <summary>The same properties with the text they are written as and the file that sets them.</summary>
		public IReadOnlyList<ProjectPropertySnapshot> PropertyDetails { get; init; } = Array.Empty<ProjectPropertySnapshot>();

		/// <summary>What this configuration produces: the groups <c>Built</c>, <c>Symbols</c> and <c>Documentation</c>.</summary>
		public IReadOnlyList<OutputGroupSnapshot> OutputGroups { get; init; } = Array.Empty<OutputGroupSnapshot>();

		/// <summary>Always false: OpenDevelop has no deploy step.</summary>
		public bool IsDeployable => false;

		/// <summary>
		/// For each rule of the project's <see cref="IProjectSnapshot.PropertyPages"/> that reads items rather than
		/// properties (its data source names an item type), the items of that type in this configuration. Items that only
		/// a design-time build produces are not included: the project is evaluated, not built.
		/// </summary>
		public IReadOnlyList<RuleResultSnapshot> RuleResults { get; init; } = Array.Empty<RuleResultSnapshot>();
	}

	/// <summary>The items a rule reads, after VS's project query <c>IRuleResultSnapshot</c>.</summary>
	public sealed record RuleResultSnapshot(string RuleName, IReadOnlyList<RuleResultItemSnapshot> Items);

	/// <summary>One item of a <see cref="RuleResultSnapshot"/>: its evaluated include.</summary>
	public sealed record RuleResultItemSnapshot(string Name);

	/// <summary>A kind of launch profile, by the <c>commandName</c> its profiles carry.</summary>
	public sealed record LaunchProfileTypeSnapshot(string CommandName, string DisplayName);

	/// <summary>One profile of a project's <c>launchSettings.json</c>.</summary>
	public sealed record LaunchProfileSnapshot(string Name, string? CommandName)
	{
		/// <summary>The groups of <see cref="PropertyDescriptions"/>.</summary>
		public IReadOnlyList<PropertyCategorySnapshot> Categories { get; init; } = Array.Empty<PropertyCategorySnapshot>();

		/// <summary>
		/// The properties a profile of its <see cref="CommandName"/> has, described as a page describes them, from the IDE's
		/// rule for that kind; empty for a kind the IDE has no rule for. The values are in <see cref="Properties"/>.
		/// </summary>
		public IReadOnlyList<UIPropertySnapshot> PropertyDescriptions { get; init; } = Array.Empty<UIPropertySnapshot>();

		public string? CommandLineArguments { get; init; }

		public string? WorkingDirectory { get; init; }

		public string? ApplicationUrl { get; init; }

		public IReadOnlyDictionary<string, string> EnvironmentVariables { get; init; } = new Dictionary<string, string>();

		/// <summary>Every property of the profile that is a string, a number or a boolean, by its JSON name.</summary>
		public IReadOnlyDictionary<string, string> Properties { get; init; } = new Dictionary<string, string>();
	}

	/// <summary>
	/// The files of one kind a project produces or ships, after VS's output groups. <see cref="Name"/> is <c>Built</c>,
	/// <c>Symbols</c>, <c>Documentation</c>, <c>SourceFiles</c> or <c>ContentFiles</c>. Files not built yet are listed too.
	/// </summary>
	public sealed record OutputGroupSnapshot(string Name, IReadOnlyList<string> Outputs)
	{
		/// <summary>The output the group is about, such as the assembly of <c>Built</c>; null for a group of equals.</summary>
		public string? KeyOutput { get; init; }

		/// <summary>The folder the outputs are named relative to in <see cref="OutputSnapshot.RootRelativeURL"/>: the output folder, or the project's for source and content files.</summary>
		public string? RootDirectory { get; init; }

		/// <summary>Each output with what VS's project query gives for it.</summary>
		public IReadOnlyList<OutputSnapshot> Details => Outputs.Select(path => new OutputSnapshot(path) {
			IsKeyOutput = KeyOutput != null && string.Equals(path, KeyOutput, StringComparison.OrdinalIgnoreCase),
			RootRelativeURL = RootDirectory == null ? System.IO.Path.GetFileName(path) : System.IO.Path.GetRelativePath(RootDirectory, path).Replace('\\', '/'),
		}).ToArray();
	}

	/// <summary>One file of an output group, after VS's project query <c>IOutputSnapshot</c>.</summary>
	public sealed record OutputSnapshot(string FinalOutputPath)
	{
		public string Name => System.IO.Path.GetFileName(FinalOutputPath);

		public bool IsKeyOutput { get; init; }

		/// <summary>The path below the group's <see cref="OutputGroupSnapshot.RootDirectory"/>, with forward slashes.</summary>
		public string RootRelativeURL { get; init; } = string.Empty;

		/// <summary>The file as a <c>file:</c> URL.</summary>
		public string DeploySourceURL => new Uri(System.IO.Path.GetFullPath(FinalOutputPath)).AbsoluteUri;
	}

	/// <summary>
	/// A solution folder. <see cref="Path"/> names it from the solution down with slashes (<c>src/tools</c>);
	/// <see cref="Projects"/> and <see cref="Files"/> are the full paths of what is directly in it.
	/// </summary>
	public sealed record SolutionFolderSnapshot(string Path, IReadOnlyList<string> Projects, IReadOnlyList<string> Files)
	{
		/// <summary>The folder's GUID in the solution file.</summary>
		public Guid Guid { get; init; }

		/// <summary>Always false: OpenDevelop keeps loose files in solution folders, not in a Miscellaneous Files project.</summary>
		public bool IsMiscellaneousFilesProject => false;

		/// <summary>The folder's own name, the last part of <see cref="Path"/>.</summary>
		public string Name => Path.Substring(Path.LastIndexOf('/') + 1);
	}

	/// <summary>One error or warning of a build.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record BuildMessage(string? FilePath, int Line, int Column, string? Code, string Text, bool IsWarning);

	/// <summary>How a build, rebuild or clean ended.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record WorkspaceBuildResult(bool Succeeded, bool Canceled, int ErrorCount, int WarningCount)
	{
		/// <summary>The errors and warnings, as the Error List shows them.</summary>
		public IReadOnlyList<BuildMessage> Messages { get; init; } = Array.Empty<BuildMessage>();
	}

	/// <summary>What a build does.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public enum WorkspaceBuildAction
	{
		Build,
		Rebuild,
		Clean,
	}

	/// <summary>The file a project property is written to.</summary>
	public enum ProjectPropertyStorage
	{
		/// <summary>The project file, which is shared with the team.</summary>
		ProjectFile,
		/// <summary>The <c>.user</c> file beside it, which belongs to this user.</summary>
		UserFile,
	}

	public sealed partial class WorkspacesExtensibility
	{
		/// <summary>
		/// Builds projects (full paths; null for the whole solution) as Build &gt; Build Solution does: open documents are
		/// saved first and the output appears in the Build output. Fails without building when a build already runs, when
		/// the IDE is debugging, or when the workspace is not trusted to build (<see cref="WorkspaceCapability.ExecuteBuild"/>).
		/// </summary>
		/// <exception cref="ArgumentException">A project is not in the open solution, or no solution is open.</exception>
		/// <exception cref="InvalidOperationException">A build cannot start now.</exception>
		/// <exception cref="UnauthorizedAccessException">The workspace is not trusted to build.</exception>
		public Task<WorkspaceBuildResult> BuildAsync(IReadOnlyList<string>? projectPaths, CancellationToken cancellationToken)
			=> RunBuildAsync(WorkspaceBuildAction.Build, projectPaths, null, cancellationToken);

		/// <summary>
		/// The same with MSBuild global <paramref name="properties"/> for the projects built, as <c>dotnet build -p:name=value</c>
		/// sets them. The projects they depend on are built without them.
		/// </summary>
		public Task<WorkspaceBuildResult> BuildAsync(IReadOnlyList<string>? projectPaths, IReadOnlyDictionary<string, string> properties, CancellationToken cancellationToken)
			=> RunBuildAsync(WorkspaceBuildAction.Build, projectPaths, properties ?? throw new ArgumentNullException(nameof(properties)), cancellationToken);

		/// <summary>As <see cref="BuildAsync(IReadOnlyList{string}, CancellationToken)"/>, cleaning first.</summary>
		public Task<WorkspaceBuildResult> RebuildAsync(IReadOnlyList<string>? projectPaths, CancellationToken cancellationToken)
			=> RunBuildAsync(WorkspaceBuildAction.Rebuild, projectPaths, null, cancellationToken);

		/// <summary>
		/// The same with MSBuild global <paramref name="properties"/> for the projects built, as <c>dotnet build -p:name=value</c>
		/// sets them. The projects they depend on are built without them.
		/// </summary>
		public Task<WorkspaceBuildResult> RebuildAsync(IReadOnlyList<string>? projectPaths, IReadOnlyDictionary<string, string> properties, CancellationToken cancellationToken)
			=> RunBuildAsync(WorkspaceBuildAction.Rebuild, projectPaths, properties ?? throw new ArgumentNullException(nameof(properties)), cancellationToken);

		/// <summary>As <see cref="BuildAsync(IReadOnlyList{string}, CancellationToken)"/>, deleting the build's output instead.</summary>
		public Task<WorkspaceBuildResult> CleanAsync(IReadOnlyList<string>? projectPaths, CancellationToken cancellationToken)
			=> RunBuildAsync(WorkspaceBuildAction.Clean, projectPaths, null, cancellationToken);

		Task<WorkspaceBuildResult> RunBuildAsync(WorkspaceBuildAction action, IReadOnlyList<string>? projectPaths, IReadOnlyDictionary<string, string>? properties, CancellationToken cancellationToken)
		{
			foreach (string path in projectPaths ?? Array.Empty<string>())
				CheckProjectPath(path);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.BuildWorkspaceAsync(action, projectPaths, properties, cancellationToken);
		}

		/// <summary>
		/// Builds and starts a project (a full path; null for the startup projects) under the debugger, as F5 does.
		/// Completes when the project was started, not when it ends.
		/// </summary>
		/// <returns>Whether it was started; false when the build failed.</returns>
		/// <exception cref="ArgumentException">The project is not in the open solution, or no solution is open.</exception>
		/// <exception cref="InvalidOperationException">The project cannot be started, or the IDE is building or debugging.</exception>
		/// <exception cref="UnauthorizedAccessException">The workspace is not trusted to build or run programs.</exception>
		public Task<bool> DebugAsync(string? projectPath, CancellationToken cancellationToken) => LaunchAsync(projectPath, true, cancellationToken);

		/// <summary>As <see cref="DebugAsync"/>, without the debugger (Ctrl+F5).</summary>
		public Task<bool> RunAsync(string? projectPath, CancellationToken cancellationToken) => LaunchAsync(projectPath, false, cancellationToken);

		Task<bool> LaunchAsync(string? projectPath, bool debug, CancellationToken cancellationToken)
		{
			if (projectPath != null)
				CheckProjectPath(projectPath);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.LaunchProjectAsync(projectPath, debug, cancellationToken);
		}

		/// <summary>
		/// Starts a project of the open solution as it was built, with its launch profile, and follows it until it ends.
		/// For a <see cref="ProjectLauncher"/>, and for anything else that decides itself how a project is run.
		/// </summary>
		/// <param name="output">Receives what the program writes, line by line and in order.</param>
		/// <exception cref="ArgumentException">The project is not in the open solution, or is not loaded.</exception>
		/// <exception cref="InvalidOperationException">The project cannot be started, or is to be debugged while the IDE is debugging.</exception>
		/// <exception cref="UnauthorizedAccessException">The workspace is not trusted to run programs.</exception>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public async Task<ProjectSession> StartProjectSessionAsync(ProjectSessionRequest request, IProgress<ProjectSessionOutput>? output, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(request);
			CheckProjectPath(request.ProjectPath);
			cancellationToken.ThrowIfCancellationRequested();
			var session = new ProjectSession(output);
			session.Attach(await extensibility.Host.StartProjectSessionAsync(request, session.OnEvent, cancellationToken).ConfigureAwait(false));
			return session;
		}

		/// <summary>
		/// Unloads a project: it stays in the solution, but is neither read nor built until it is reloaded. False when it
		/// is unloaded already or has unsaved documents.
		/// </summary>
		/// <exception cref="ArgumentException">The project is not in the open solution.</exception>
		public Task<bool> UnloadProjectAsync(string projectPath, CancellationToken cancellationToken)
		{
			CheckProjectPath(projectPath);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.SetProjectLoadedAsync(projectPath, false, cancellationToken);
		}

		/// <summary>
		/// Reads a project's file again, loading the project when it was unloaded. Returns whether it is loaded now; false
		/// also when the change needs the whole solution to be opened again.
		/// </summary>
		/// <exception cref="ArgumentException">The project is not in the open solution.</exception>
		public Task<bool> ReloadProjectAsync(string projectPath, CancellationToken cancellationToken)
		{
			CheckProjectPath(projectPath);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.SetProjectLoadedAsync(projectPath, true, cancellationToken);
		}

		/// <summary>
		/// The evaluated values of MSBuild properties of a project in its active configuration, by name; a property that
		/// is empty or not defined is null. Change one with <see cref="WorkspaceUpdateBatch.SetProperty"/>.
		/// </summary>
		/// <exception cref="ArgumentException">The project is not in the open solution, or has no MSBuild properties.</exception>
		public Task<IReadOnlyDictionary<string, string?>> GetProjectPropertiesAsync(string projectPath, IReadOnlyList<string> names, CancellationToken cancellationToken)
		{
			CheckProjectPath(projectPath);
			ArgumentNullException.ThrowIfNull(names);
			if (names.Any(string.IsNullOrWhiteSpace))
				throw new ArgumentException("A property name cannot be empty.", nameof(names));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.GetProjectPropertiesAsync(projectPath, names, cancellationToken);
		}

		/// <summary>
		/// Evaluates a project in one of its configurations, which need not be the active one: its outputs and the values of
		/// <paramref name="propertyNames"/>. Evaluating takes time, so ask for every property at once.
		/// </summary>
		/// <param name="projectPath">The project's full path.</param>
		/// <param name="configuration">One of <see cref="ProjectSnapshot.Configurations"/>, or null for the active one.</param>
		/// <param name="platform">One of <see cref="ProjectSnapshot.Platforms"/>, or null for the active one.</param>
		/// <param name="targetFramework">One of <see cref="ProjectSnapshot.TargetFrameworks"/>, or null for the one the IDE works with.</param>
		/// <param name="propertyNames">The MSBuild properties to read; may be empty.</param>
		/// <param name="cancellationToken">Cancels the call.</param>
		/// <exception cref="ArgumentException">
		/// The project is not in the open solution, has no MSBuild properties, or lacks the configuration, platform or target framework.
		/// </exception>
		public Task<ProjectConfigurationSnapshot> GetProjectConfigurationAsync(string projectPath, string? configuration, string? platform, string? targetFramework, IReadOnlyList<string> propertyNames, CancellationToken cancellationToken)
		{
			CheckProjectPath(projectPath);
			ArgumentNullException.ThrowIfNull(propertyNames);
			if (propertyNames.Any(string.IsNullOrWhiteSpace))
				throw new ArgumentException("A property name cannot be empty.", nameof(propertyNames));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.GetProjectConfigurationAsync(projectPath, configuration, platform, targetFramework, propertyNames, cancellationToken);
		}
	}

	public sealed partial class WorkspaceUpdateBatch
	{
		/// <summary>
		/// Creates a file with this text (and its folder when needed) and adds it to the project, unless the project
		/// includes it through a wildcard already.
		/// </summary>
		public WorkspaceUpdateBatch CreateFile(string projectPath, string filePath, string contents)
		{
			ArgumentNullException.ThrowIfNull(contents);
			return AddChange(ProjectChangeKind.CreateFile, projectPath, filePath, contents: contents);
		}

		/// <summary>Creates a folder on disk for the project.</summary>
		public WorkspaceUpdateBatch CreateFolder(string projectPath, string folderPath)
			=> AddChange(ProjectChangeKind.CreateFolder, projectPath, folderPath);

		/// <summary>Renames a file of the project on disk and in the project; <paramref name="newName"/> is a name, not a path.</summary>
		public WorkspaceUpdateBatch RenameFile(string projectPath, string filePath, string newName)
			=> AddChange(ProjectChangeKind.RenameFile, projectPath, filePath, value: CheckFileName(newName));

		/// <summary>Renames a folder of the project on disk, with the files the project has in it.</summary>
		public WorkspaceUpdateBatch RenameFolder(string projectPath, string folderPath, string newName)
			=> AddChange(ProjectChangeKind.RenameFolder, projectPath, folderPath, value: CheckFileName(newName));

		/// <summary>Makes the project reference another project of the solution.</summary>
		public WorkspaceUpdateBatch AddProjectReference(string projectPath, string referencedProjectPath)
			=> AddChange(ProjectChangeKind.AddProjectReference, projectPath, referencedProjectPath);

		public WorkspaceUpdateBatch RemoveProjectReference(string projectPath, string referencedProjectPath)
			=> AddChange(ProjectChangeKind.RemoveProjectReference, projectPath, referencedProjectPath);

		/// <summary>Makes the project reference an assembly by name; <paramref name="hintPath"/> is where its file is, or null.</summary>
		public WorkspaceUpdateBatch AddAssemblyReference(string projectPath, string assemblyName, string? hintPath)
			=> AddChange(ProjectChangeKind.AddAssemblyReference, projectPath, hintPath, name: CheckName(assemblyName, nameof(assemblyName)));

		/// <summary>
		/// References a COM type library, which the build wraps with <paramref name="wrapperTool"/> (<c>tlbimp</c>, <c>aximp</c>,
		/// <c>primary</c> or <c>primaryortlbimp</c>). Building it needs Windows with the library registered. Remove it with
		/// <see cref="RemoveAssemblyReference"/>.
		/// </summary>
		public WorkspaceUpdateBatch AddComReference(string projectPath, string name, Guid typeLibrary, int versionMajor, int versionMinor, string lcid = "0", string wrapperTool = "tlbimp")
		{
			if (typeLibrary == Guid.Empty)
				throw new ArgumentException("A type library needs its GUID.", nameof(typeLibrary));
			if (versionMajor < 0 || versionMinor < 0)
				throw new ArgumentOutOfRangeException(versionMajor < 0 ? nameof(versionMajor) : nameof(versionMinor));
			if (!new[] { "tlbimp", "aximp", "primary", "primaryortlbimp" }.Contains(wrapperTool, StringComparer.OrdinalIgnoreCase))
				throw new ArgumentException("Not a wrapper tool: " + wrapperTool, nameof(wrapperTool));
			if (string.IsNullOrWhiteSpace(lcid) || lcid.Contains(';'))
				throw new ArgumentException("Not a locale ID: " + lcid, nameof(lcid));
			return AddChange(ProjectChangeKind.AddComReference, projectPath, null, name: CheckName(name, nameof(name)),
				value: string.Join(";", typeLibrary.ToString("B"), versionMajor, versionMinor, lcid, wrapperTool.ToLowerInvariant()));
		}

		/// <summary>
		/// References a native assembly through its <c>.manifest</c> file, for registration-free COM. The reference is named
		/// after the manifest. Remove it with <see cref="RemoveAssemblyReference"/>.
		/// </summary>
		public WorkspaceUpdateBatch AddNativeReference(string projectPath, string manifestPath)
		{
			if (!string.Equals(System.IO.Path.GetExtension(manifestPath), ".manifest", StringComparison.OrdinalIgnoreCase))
				throw new ArgumentException("A native reference names a .manifest file: " + manifestPath, nameof(manifestPath));
			return AddChange(ProjectChangeKind.AddNativeReference, projectPath, manifestPath, name: System.IO.Path.GetFileNameWithoutExtension(manifestPath));
		}

		/// <summary>Removes an assembly, COM or native reference by its name.</summary>
		public WorkspaceUpdateBatch RemoveAssemblyReference(string projectPath, string assemblyName)
			=> AddChange(ProjectChangeKind.RemoveAssemblyReference, projectPath, null, name: CheckName(assemblyName, nameof(assemblyName)));

		/// <summary>
		/// References a NuGet package in this version, or changes the version of the reference that is there. With central
		/// package management the version goes into <c>Directory.Packages.props</c>. The IDE restores the project afterwards
		/// when the workspace is trusted to build.
		/// </summary>
		public WorkspaceUpdateBatch SetPackageReference(string projectPath, string packageName, string version)
			=> AddChange(ProjectChangeKind.SetPackageReference, projectPath, null, name: CheckName(packageName, nameof(packageName)), value: CheckName(version, nameof(version)));

		public WorkspaceUpdateBatch RemovePackageReference(string projectPath, string packageName)
			=> AddChange(ProjectChangeKind.RemovePackageReference, projectPath, null, name: CheckName(packageName, nameof(packageName)));

		/// <summary>
		/// Sets an MSBuild property for every configuration and platform, or removes it (<paramref name="value"/> null).
		/// The value is literal text, unless <paramref name="isExpression"/> says that <c>$(...)</c> in it is to be expanded.
		/// </summary>
		public WorkspaceUpdateBatch SetProperty(string projectPath, string propertyName, string? value, ProjectPropertyStorage storage = ProjectPropertyStorage.ProjectFile, bool isExpression = false)
		{
			AddChange(KindFor(storage), projectPath, null, name: CheckName(propertyName, nameof(propertyName)), value: value);
			changes[^1] = changes[^1] with { IsExpression = isExpression };
			return this;
		}

		/// <summary>
		/// Sets an MSBuild property for one configuration, one platform or one combination of them, or removes what the
		/// file says about it there (<paramref name="value"/> null). What it says for the others, or for all, stays.
		/// </summary>
		/// <param name="projectPath">The project's full path.</param>
		/// <param name="propertyName">The property.</param>
		/// <param name="value">Its new value, or null.</param>
		/// <param name="configuration">One of <see cref="ProjectSnapshot.Configurations"/>, or null for every one.</param>
		/// <param name="platform">One of <see cref="ProjectSnapshot.Platforms"/>, or null for every one.</param>
		/// <param name="storage">The file to write.</param>
		/// <param name="isExpression">Whether <c>$(...)</c> in the value is to be expanded.</param>
		public WorkspaceUpdateBatch SetConfigurationProperty(string projectPath, string propertyName, string? value, string? configuration, string? platform,
			ProjectPropertyStorage storage = ProjectPropertyStorage.ProjectFile, bool isExpression = false)
		{
			if (configuration == null && platform == null)
				throw new ArgumentException("Name a configuration or a platform; SetProperty sets a property for all of them.", nameof(configuration));
			if (configuration != null)
				CheckName(configuration, nameof(configuration));
			if (platform != null)
				CheckName(platform, nameof(platform));
			AddChange(KindFor(storage), projectPath, null, name: CheckName(propertyName, nameof(propertyName)), value: value);
			changes[^1] = changes[^1] with { Configuration = configuration, Platform = platform, IsExpression = isExpression };
			return this;
		}

		static ProjectChangeKind KindFor(ProjectPropertyStorage storage) => storage switch {
			ProjectPropertyStorage.ProjectFile => ProjectChangeKind.SetProperty,
			ProjectPropertyStorage.UserFile => ProjectChangeKind.SetUserProperty,
			_ => throw new ArgumentOutOfRangeException(nameof(storage)),
		};

		/// <summary>
		/// Adds an existing file from outside the project's folder as a link: it stays where it is, and the project shows it
		/// at <paramref name="linkPath"/>, relative to the project (null: at the top, under its own name).
		/// A file the project already contains is left as it is.
		/// </summary>
		public WorkspaceUpdateBatch AddLinkedFile(string projectPath, string filePath, string? linkPath = null, string? itemType = null)
		{
			Add(ProjectChangeKind.AddFile, projectPath, filePath, itemType);
			string link = linkPath ?? System.IO.Path.GetFileName(filePath);
			if (string.IsNullOrWhiteSpace(link) || System.IO.Path.IsPathRooted(link) || link.Split('/', '\\').Any(part => part.Length == 0 || part is "." or ".."))
				throw new ArgumentException("Not a path inside the project: " + linkPath, nameof(linkPath));
			changes[^1] = changes[^1] with { Value = link };
			return this;
		}

		/// <summary>
		/// Sets metadata of a file's item, such as <c>CopyToOutputDirectory</c>, or removes what the project file says about
		/// it (<paramref name="value"/> null). For a file that a wildcard includes the project file gets an <c>Update</c>
		/// item. The value is literal text.
		/// </summary>
		public WorkspaceUpdateBatch SetFileMetadata(string projectPath, string filePath, string metadataName, string? value)
			=> AddChange(ProjectChangeKind.SetFileMetadata, projectPath, filePath, name: CheckName(metadataName, nameof(metadataName)), value: value);

		/// <summary>Says whether the build copies a referenced assembly beside the output; null leaves it to the build.</summary>
		public WorkspaceUpdateBatch SetAssemblyReferenceCopyLocal(string projectPath, string assemblyName, bool? copyLocal)
			=> AddChange(ProjectChangeKind.SetAssemblyReferenceCopyLocal, projectPath, null, name: CheckName(assemblyName, nameof(assemblyName)), value: Text(copyLocal));

		/// <summary>Says whether the build copies a referenced project's output beside the project's own; null is the default, which is to copy it.</summary>
		public WorkspaceUpdateBatch SetProjectReferenceCopyLocal(string projectPath, string referencedProjectPath, bool? copyLocal)
			=> AddChange(ProjectChangeKind.SetProjectReferenceCopyLocal, projectPath, referencedProjectPath, value: Text(copyLocal));

		static string? Text(bool? value) => value switch { true => "true", false => "false", null => null };

		/// <summary>
		/// Makes the project compile a shared project's files. <paramref name="sharedProjectPath"/> is its <c>.shproj</c> or
		/// <c>.projitems</c> file, which need not be in the solution. A shared project it references already is left as it is.
		/// </summary>
		public WorkspaceUpdateBatch AddSharedProjectReference(string projectPath, string sharedProjectPath)
			=> AddChange(ProjectChangeKind.AddSharedProjectReference, projectPath, CheckShared(sharedProjectPath));

		public WorkspaceUpdateBatch RemoveSharedProjectReference(string projectPath, string sharedProjectPath)
			=> AddChange(ProjectChangeKind.RemoveSharedProjectReference, projectPath, CheckShared(sharedProjectPath));

		static string CheckShared(string path)
		{
			CheckPath(path, "sharedProjectPath");
			if (!path.EndsWith(".shproj", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".projitems", StringComparison.OrdinalIgnoreCase))
				throw new ArgumentException("Not a .shproj or .projitems file: " + path, "sharedProjectPath");
			return path;
		}

		/// <summary>
		/// Adds a configuration to a project, with what the project says about <paramref name="copyFrom"/> (null: with
		/// nothing). A solution configuration of the same name maps to it from then on.
		/// </summary>
		public WorkspaceUpdateBatch AddProjectConfiguration(string projectPath, string name, string? copyFrom)
			=> AddChange(ProjectChangeKind.AddProjectConfiguration, projectPath, null, name: CheckName(name, nameof(name)), value: copyFrom);

		/// <summary>Removes a configuration from a project, and what the project says about it. The last one cannot be removed.</summary>
		public WorkspaceUpdateBatch RemoveProjectConfiguration(string projectPath, string name)
			=> AddChange(ProjectChangeKind.RemoveProjectConfiguration, projectPath, null, name: CheckName(name, nameof(name)));

		/// <summary>As <see cref="AddProjectConfiguration"/>, for a platform such as <c>x64</c>.</summary>
		public WorkspaceUpdateBatch AddProjectPlatform(string projectPath, string name, string? copyFrom)
			=> AddChange(ProjectChangeKind.AddProjectPlatform, projectPath, null, name: CheckName(name, nameof(name)), value: copyFrom);

		/// <summary>As <see cref="RemoveProjectConfiguration"/>, for a platform.</summary>
		public WorkspaceUpdateBatch RemoveProjectPlatform(string projectPath, string name)
			=> AddChange(ProjectChangeKind.RemoveProjectPlatform, projectPath, null, name: CheckName(name, nameof(name)));

		/// <summary>Adds an existing project file to the solution, in the solution folder with this path (created when needed) or at the top.</summary>
		public WorkspaceUpdateBatch AddProject(string projectPath, string? solutionFolder)
			=> AddChange(ProjectChangeKind.AddProject, projectPath, null, name: solutionFolder == null ? null : CheckFolder(solutionFolder));

		/// <summary>Removes a project from the solution; its files stay on disk.</summary>
		public WorkspaceUpdateBatch RemoveProject(string projectPath)
			=> AddChange(ProjectChangeKind.RemoveProject, projectPath, null);

		/// <summary>
		/// Renames a project's file, in the solution and in the projects that reference it; <paramref name="newName"/> has no
		/// extension. The project's open documents are closed, so it fails when one of them has unsaved changes.
		/// </summary>
		public WorkspaceUpdateBatch RenameProject(string projectPath, string newName)
			=> AddChange(ProjectChangeKind.RenameProject, projectPath, null, value: CheckFileName(newName));

		/// <summary>The projects F5 starts: one, or several for multiple startup projects.</summary>
		public WorkspaceUpdateBatch SetStartupProjects(params string[] projectPaths)
		{
			ArgumentNullException.ThrowIfNull(projectPaths);
			if (projectPaths.Length == 0)
				throw new ArgumentException("At least one project is required.", nameof(projectPaths));
			foreach (string path in projectPaths)
				CheckPath(path, nameof(projectPaths));
			changes.Add(new ProjectChange(ProjectChangeKind.SetStartupProjects, string.Empty, string.Empty, null) { Paths = projectPaths.ToArray() });
			return this;
		}

		/// <summary>Creates a solution folder and the folders above it: <c>src/tools</c>.</summary>
		public WorkspaceUpdateBatch CreateSolutionFolder(string folder)
			=> AddSolutionChange(ProjectChangeKind.CreateSolutionFolder, CheckFolder(folder), null);

		public WorkspaceUpdateBatch RenameSolutionFolder(string folder, string newName)
			=> AddSolutionChange(ProjectChangeKind.RenameSolutionFolder, CheckFolder(folder), CheckFileName(newName));

		/// <summary>Adds a configuration to the solution, mapped to the projects as <paramref name="copyFrom"/> is (null: as the active one).</summary>
		public WorkspaceUpdateBatch AddSolutionConfiguration(string name, string? copyFrom)
			=> AddSolutionChange(ProjectChangeKind.AddSolutionConfiguration, CheckName(name, nameof(name)), copyFrom);

		/// <summary>Removes a configuration from the solution. The active one and the last one cannot be removed.</summary>
		public WorkspaceUpdateBatch RemoveSolutionConfiguration(string name)
			=> AddSolutionChange(ProjectChangeKind.RemoveSolutionConfiguration, CheckName(name, nameof(name)), null);

		/// <summary>Adds a launch profile; <paramref name="commandName"/> is its kind, <c>Project</c> for one that starts the project.</summary>
		public WorkspaceUpdateBatch AddLaunchProfile(string projectPath, string profileName, string commandName = "Project")
			=> AddChange(ProjectChangeKind.AddLaunchProfile, projectPath, null, name: CheckName(profileName, nameof(profileName)), value: CheckName(commandName, nameof(commandName)));

		public WorkspaceUpdateBatch RemoveLaunchProfile(string projectPath, string profileName)
			=> AddChange(ProjectChangeKind.RemoveLaunchProfile, projectPath, null, name: CheckName(profileName, nameof(profileName)));

		public WorkspaceUpdateBatch RenameLaunchProfile(string projectPath, string profileName, string newName)
			=> AddChange(ProjectChangeKind.RenameLaunchProfile, projectPath, null, name: CheckName(profileName, nameof(profileName)), value: CheckName(newName, nameof(newName)));

		public WorkspaceUpdateBatch DuplicateLaunchProfile(string projectPath, string profileName, string newName)
			=> AddChange(ProjectChangeKind.DuplicateLaunchProfile, projectPath, null, name: CheckName(profileName, nameof(profileName)), value: CheckName(newName, nameof(newName)));

		/// <summary>Sets a text property of a launch profile by its JSON name, such as <c>commandLineArgs</c>, or removes it (null).</summary>
		public WorkspaceUpdateBatch SetLaunchProfileProperty(string projectPath, string profileName, string propertyName, string? value)
		{
			CheckName(propertyName, nameof(propertyName));
			CheckPath(projectPath, nameof(projectPath));
			changes.Add(new ProjectChange(ProjectChangeKind.SetLaunchProfileProperty, projectPath, string.Empty, null) {
				Name = CheckName(profileName, nameof(profileName)), PropertyName = propertyName, Value = value,
			});
			return this;
		}

		WorkspaceUpdateBatch AddChange(ProjectChangeKind kind, string projectPath, string? filePath, string? name = null, string? value = null, string? contents = null)
		{
			CheckPath(projectPath, nameof(projectPath));
			if (filePath != null || kind is ProjectChangeKind.CreateFile or ProjectChangeKind.CreateFolder or ProjectChangeKind.RenameFile
					or ProjectChangeKind.RenameFolder or ProjectChangeKind.AddProjectReference or ProjectChangeKind.RemoveProjectReference)
				CheckPath(filePath!, nameof(filePath));
			changes.Add(new ProjectChange(kind, projectPath, filePath ?? string.Empty, null) { Name = name, Value = contents ?? value });
			return this;
		}

		WorkspaceUpdateBatch AddSolutionChange(ProjectChangeKind kind, string name, string? value)
		{
			changes.Add(new ProjectChange(kind, string.Empty, string.Empty, null) { Name = name, Value = value });
			return this;
		}

		static string CheckName(string name, string parameter)
		{
			if (string.IsNullOrWhiteSpace(name))
				throw new ArgumentException("A name is required.", parameter);
			return name;
		}

		static string CheckFileName(string newName)
		{
			CheckName(newName, nameof(newName));
			if (newName is "." or ".." || newName.IndexOfAny(new[] { '/', '\\' }) >= 0 || newName.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
				throw new ArgumentException("Not a name without a path: " + newName, nameof(newName));
			return newName;
		}

		static string CheckFolder(string folder)
		{
			string path = CheckName(folder, nameof(folder)).Trim('/');
			if (path.Length == 0 || path.Split('/').Any(string.IsNullOrWhiteSpace))
				throw new ArgumentException("Not a solution folder path: " + folder, nameof(folder));
			return path;
		}
	}
}
