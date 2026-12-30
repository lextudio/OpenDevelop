using System.Diagnostics.CodeAnalysis;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility.Workspaces
{
	/// <summary>
	/// The open solution as a query sees it, after VS's project query <c>ISolutionSnapshot</c>; implemented by
	/// <see cref="SolutionSnapshot"/>.
	/// </summary>
	public interface ISolutionSnapshot
	{
		string Path { get; }

		/// <summary>The <c>SolutionGuid</c> of the solution's <c>ExtensibilityGlobals</c> section; empty when it has none.</summary>
		Guid Guid { get; }

		/// <summary>The solution file's name without its extension.</summary>
		string Name { get; }

		IReadOnlyList<IProjectSnapshot> Projects { get; }

		IReadOnlyList<string> StartupProjects { get; }

		string ActiveConfiguration { get; }

		string ActivePlatform { get; }

		IReadOnlyList<string> Configurations { get; }

		IReadOnlyList<string> Platforms { get; }

		IReadOnlyList<SolutionFolderSnapshot> SolutionFolders { get; }

		IReadOnlyList<SolutionConfigurationSnapshot> SolutionConfigurations { get; }

		IReadOnlyDictionary<string, string> Properties { get; }
	}

	/// <summary>
	/// A project as a query sees it, after VS's project query <c>IProjectSnapshot</c>; implemented by
	/// <see cref="ProjectSnapshot"/>.
	/// </summary>
	public interface IProjectSnapshot
	{
		string Name { get; }

		string Path { get; }

		Guid Guid { get; }

		string Language { get; }

		IReadOnlyList<string> Capabilities { get; }

		IReadOnlyList<string> TargetFrameworks { get; }

		IReadOnlyList<ProjectFileSnapshot> Files { get; }

		Guid TypeGuid { get; }

		string DefaultNamespace { get; }

		bool IsLoaded { get; }

		bool IsRunnable { get; }

		string? SolutionFolder { get; }

		string ActiveConfiguration { get; }

		string ActivePlatform { get; }

		IReadOnlyList<string> Configurations { get; }

		IReadOnlyList<string> Platforms { get; }

		IReadOnlyList<string> ProjectReferences { get; }

		IReadOnlyList<ProjectReferenceSnapshot> ProjectReferenceDetails { get; }

		IReadOnlyList<string> SharedProjectReferences { get; }

		IReadOnlyList<PackageReferenceSnapshot> PackageReferences { get; }

		IReadOnlyList<AssemblyReferenceSnapshot> AssemblyReferences { get; }

		IReadOnlyList<string> Folders { get; }

		IReadOnlyList<ProjectFolderSnapshot> FolderDetails { get; }

		bool IsProjectFileSearchable { get; }

		IReadOnlyList<LaunchProfileSnapshot> LaunchProfiles { get; }

		IReadOnlyList<LaunchProfileTypeSnapshot> LaunchProfileTypes { get; }

		IReadOnlyList<string> ExternalFiles { get; }

		IReadOnlyList<PropertyPageSnapshot> PropertyPages { get; }

		IReadOnlyList<OutputGroupSnapshot> OutputGroups { get; }
	}

	/// <summary>A .NET SDK: its root folder, its <c>dotnet</c> program and its newest SDK version.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record DotNetSdkSnapshot(string RootPath, string DotNetPath, string Version);

	/// <summary>An immutable copy of the open solution: its file and its projects.</summary>
	public sealed class SolutionSnapshot : ISolutionSnapshot
	{
		public SolutionSnapshot(string path, IReadOnlyList<ProjectSnapshot> projects)
		{
			Path = path ?? throw new ArgumentNullException(nameof(path));
			Projects = projects ?? throw new ArgumentNullException(nameof(projects));
		}

		/// <summary>The solution file's full path.</summary>
		public string Path { get; }

		public IReadOnlyList<ProjectSnapshot> Projects { get; }

		IReadOnlyList<IProjectSnapshot> ISolutionSnapshot.Projects => Projects;

		public Guid Guid { get; init; }

		public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);

		/// <summary>The full paths of the projects F5 starts, in the order it starts them.</summary>
		public IReadOnlyList<string> StartupProjects { get; init; } = Array.Empty<string>();

		/// <summary>The active solution configuration, such as <c>Debug</c>.</summary>
		public string ActiveConfiguration { get; init; } = string.Empty;

		/// <summary>The active solution platform, such as <c>Any CPU</c>.</summary>
		public string ActivePlatform { get; init; } = string.Empty;

		public IReadOnlyList<string> Configurations { get; init; } = Array.Empty<string>();

		public IReadOnlyList<string> Platforms { get; init; } = Array.Empty<string>();

		/// <summary>Every solution folder, the ones inside another included.</summary>
		public IReadOnlyList<SolutionFolderSnapshot> SolutionFolders { get; init; } = Array.Empty<SolutionFolderSnapshot>();

		/// <summary>Every combination of <see cref="Configurations"/> and <see cref="Platforms"/>.</summary>
		public IReadOnlyList<SolutionConfigurationSnapshot> SolutionConfigurations { get; init; } = Array.Empty<SolutionConfigurationSnapshot>();

		/// <summary>
		/// The solution's own settings: the entries of its <c>SolutionProperties</c> and <c>ExtensibilityGlobals</c> sections,
		/// such as <c>HideSolutionNode</c> and <c>SolutionGuid</c>. Look one up by name with the dictionary.
		/// </summary>
		public IReadOnlyDictionary<string, string> Properties { get; init; } = new Dictionary<string, string>();
	}

	/// <summary>An immutable copy of one project.</summary>
	public sealed class ProjectSnapshot : IProjectSnapshot
	{
		public ProjectSnapshot(string name, string path, string language, string assemblyName, IReadOnlyList<ProjectFileSnapshot> files)
		{
			Name = name ?? throw new ArgumentNullException(nameof(name));
			Path = path ?? throw new ArgumentNullException(nameof(path));
			Language = language ?? string.Empty;
			AssemblyName = assemblyName ?? string.Empty;
			Files = files ?? throw new ArgumentNullException(nameof(files));
		}

		public string Name { get; }

		/// <summary>The project file's full path.</summary>
		public string Path { get; }

		/// <summary>The project's language, such as "C#"; empty when unknown.</summary>
		public string Language { get; }

		public string AssemblyName { get; }

		/// <summary>The project's file items (Compile, None, Content, ...).</summary>
		public IReadOnlyList<ProjectFileSnapshot> Files { get; }

		/// <summary>The target frameworks it builds for, such as <c>net11.0</c>; empty when it declares none.</summary>
		public IReadOnlyList<string> TargetFrameworks { get; init; } = Array.Empty<string>();

		/// <summary>The full paths of the projects it references.</summary>
		public IReadOnlyList<string> ProjectReferences { get; init; } = Array.Empty<string>();

		/// <summary>The same references with what the project says about each.</summary>
		public IReadOnlyList<ProjectReferenceSnapshot> ProjectReferenceDetails { get; init; } = Array.Empty<ProjectReferenceSnapshot>();

		/// <summary>The full paths of the <c>.projitems</c> files of the shared projects it references.</summary>
		public IReadOnlyList<string> SharedProjectReferences { get; init; } = Array.Empty<string>();

		/// <summary>The project's GUID in the solution; empty when the IDE does not know it.</summary>
		public Guid Guid { get; init; }

		/// <summary>Its capabilities (<see cref="ProjectCapability"/>), as <c>ActiveProjectCapability</c> tests them.</summary>
		public IReadOnlyList<string> Capabilities { get; init; } = Array.Empty<string>();

		/// <summary>The GUID of the project's type in the solution file.</summary>
		public Guid TypeGuid { get; init; }

		/// <summary>The namespace new files of the project get.</summary>
		public string DefaultNamespace { get; init; } = string.Empty;

		/// <summary>False for a project that is unloaded, missing or failed to load: only its name and path are known.</summary>
		public bool IsLoaded { get; init; } = true;

		/// <summary>Whether it can be a startup project.</summary>
		public bool IsRunnable { get; init; }

		/// <summary>The path of the solution folder it is in (<see cref="SolutionFolderSnapshot.Path"/>), or null at the top.</summary>
		public string? SolutionFolder { get; init; }

		/// <summary>The project's own active configuration, which the solution's maps to.</summary>
		public string ActiveConfiguration { get; init; } = string.Empty;

		public string ActivePlatform { get; init; } = string.Empty;

		public IReadOnlyList<string> Configurations { get; init; } = Array.Empty<string>();

		public IReadOnlyList<string> Platforms { get; init; } = Array.Empty<string>();

		public IReadOnlyList<PackageReferenceSnapshot> PackageReferences { get; init; } = Array.Empty<PackageReferenceSnapshot>();

		public IReadOnlyList<AssemblyReferenceSnapshot> AssemblyReferences { get; init; } = Array.Empty<AssemblyReferenceSnapshot>();

		/// <summary>The full paths of the folders that hold the project's files, and of the empty ones it lists.</summary>
		public IReadOnlyList<string> Folders { get; init; } = Array.Empty<string>();

		/// <summary><see cref="Folders"/> with the shared project each comes from.</summary>
		public IReadOnlyList<ProjectFolderSnapshot> FolderDetails { get; init; } = Array.Empty<ProjectFolderSnapshot>();

		/// <summary>Always true: a search of the solution finds the project file, which can be opened.</summary>
		public bool IsProjectFileSearchable => true;

		/// <summary>The profiles of its <c>launchSettings.json</c>, in file order.</summary>
		public IReadOnlyList<LaunchProfileSnapshot> LaunchProfiles { get; init; } = Array.Empty<LaunchProfileSnapshot>();

		/// <summary>The kinds of launch profile the IDE can start for the project: <c>Project</c> for a project that runs; none otherwise.</summary>
		public IReadOnlyList<LaunchProfileTypeSnapshot> LaunchProfileTypes { get; init; } = Array.Empty<LaunchProfileTypeSnapshot>();

		/// <summary>The full paths of the project's files that are outside its directory, such as linked files.</summary>
		public IReadOnlyList<string> ExternalFiles { get; init; } = Array.Empty<string>();

		/// <summary>The pages that describe the project's properties; their values are read and set through the other members.</summary>
		public IReadOnlyList<PropertyPageSnapshot> PropertyPages { get; init; } = Array.Empty<PropertyPageSnapshot>();

		public IReadOnlyList<OutputGroupSnapshot> OutputGroups { get; init; } = Array.Empty<OutputGroupSnapshot>();
	}

	/// <summary>A folder of a project, after VS's project query <c>IFolderSnapshot</c>.</summary>
	public sealed record ProjectFolderSnapshot(string Path)
	{
		/// <summary>The <c>.projitems</c> file of the shared project that every file in the folder comes from; null otherwise.</summary>
		public string? SharedProjectPath { get; init; }
	}

	/// <summary>One file item of a project: its full path and MSBuild item type.</summary>
	public sealed record ProjectFileSnapshot(string FilePath, string ItemType)
	{
		/// <summary>
		/// The item's own metadata, evaluated, such as <c>CopyToOutputDirectory</c> or <c>DependentUpon</c>.
		/// Values that only an item definition gives are not included.
		/// </summary>
		public IReadOnlyDictionary<string, string> Metadata { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

		/// <summary>The <c>.projitems</c> file of the shared project the file belongs to; null for the project's own files.</summary>
		public string? SharedProjectPath { get; init; }

		/// <summary>The item's include as the project writes it, such as <c>Views\Main.xaml</c> or a wildcard's match.</summary>
		public string? ItemName { get; init; }

		/// <summary>Whether a search of the solution should find it: false when the project hides it (<see cref="IsHidden"/>).</summary>
		public bool IsSearchable => !IsHidden;

		/// <summary>Where the project shows a file linked from elsewhere, relative to the project; null when it gives no link path.</summary>
		public string? LinkPath => Get("Link");

		/// <summary>Whether the project asks not to show it (<c>Visible</c> is false).</summary>
		public bool IsHidden => string.Equals(Get("Visible"), "false", StringComparison.OrdinalIgnoreCase);

		// A snapshot from another process has a dictionary that compares names exactly.
		string? Get(string name) => Metadata.FirstOrDefault(m => m.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value is { Length: > 0 } value ? value : null;

		/// <summary>Files are equal when their paths, item types and metadata are.</summary>
		public bool Equals(ProjectFileSnapshot? other) => other is not null && FilePath == other.FilePath && ItemType == other.ItemType && ItemName == other.ItemName && SharedProjectPath == other.SharedProjectPath
			&& Metadata.Count == other.Metadata.Count && Metadata.All(m => other.Metadata.TryGetValue(m.Key, out string? value) && value == m.Value);

		public override int GetHashCode() => HashCode.Combine(FilePath, ItemType, Metadata.Count);
	}

	/// <summary>
	/// The workspaces area: snapshots of the solution and its projects. A snapshot is a copy taken on the IDE's main
	/// thread; it does not change when the solution does.
	/// </summary>
	public sealed partial class WorkspacesExtensibility
	{
		readonly OpenDevelopExtensibility extensibility;

		internal WorkspacesExtensibility(OpenDevelopExtensibility extensibility)
		{
			this.extensibility = extensibility;
		}

		/// <summary>A snapshot of the open solution, or null when no solution is open.</summary>
		public Task<SolutionSnapshot?> GetSolutionAsync(CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.GetSolutionAsync(cancellationToken);
		}

		/// <summary>
		/// The .NET SDK the IDE builds with: the one chosen in Tools &gt; Options &gt; .NET SDK, else the one the IDE
		/// started with; null when there is no usable SDK. Run <see cref="DotNetSdkSnapshot.DotNetPath"/> to use it, never
		/// a <c>dotnet</c> found on the PATH.
		/// </summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task<DotNetSdkSnapshot?> GetDotNetSdkAsync(CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.GetDotNetSdkAsync(cancellationToken);
		}

		/// <summary>
		/// Queries the open solution's projects, after VisualStudio.Extensibility's <c>Workspaces().QueryProjectsAsync</c>:
		/// <paramref name="query"/> filters and projects them with LINQ, and an empty list is the answer when no solution
		/// is open. Like VS's query, it is read before it runs: the host leaves each project's files and project references
		/// out of the snapshot unless the query uses them (or the projects themselves), so the query is called twice, the
		/// first time over no projects, and should have no side effects.
		/// </summary>
		public Task<IReadOnlyList<T>> QueryProjectsAsync<T>(Func<IQueryable<ProjectSnapshot>, IEnumerable<T>> query, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(query);
			return QueryAsync(query, null, null, null, cancellationToken);
		}

		/// <summary>
		/// <see cref="QueryProjectsAsync{T}"/> over the project with this full path (none when it is not in the solution),
		/// as VisualStudio.Extensibility's QueryProjectByPathAsync.
		/// </summary>
		public Task<IReadOnlyList<T>> QueryProjectByPathAsync<T>(Func<IQueryable<ProjectSnapshot>, IEnumerable<T>> query, string projectPath, CancellationToken cancellationToken)
		{
			CheckProjectPath(projectPath);
			return QueryProjectsByPathAsync(query, new[] { projectPath }, cancellationToken);
		}

		/// <summary><see cref="QueryProjectsAsync{T}"/> over the projects with these full paths.</summary>
		public Task<IReadOnlyList<T>> QueryProjectsByPathAsync<T>(Func<IQueryable<ProjectSnapshot>, IEnumerable<T>> query, string[] projectPaths, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(query);
			ArgumentNullException.ThrowIfNull(projectPaths);
			foreach (string path in projectPaths)
				CheckProjectPath(path);
			return QueryAsync(projects => query(projects.Where(p => projectPaths.Any(path => SamePath(p.Path, path)))), projectPaths, null, null, cancellationToken);
		}

		/// <summary><see cref="QueryProjectsAsync{T}"/> over the project with this GUID, as VS's QueryProjectByGuidAsync.</summary>
		public Task<IReadOnlyList<T>> QueryProjectByGuidAsync<T>(Func<IQueryable<ProjectSnapshot>, IEnumerable<T>> query, Guid projectGuid, CancellationToken cancellationToken)
			=> QueryProjectsByGuidAsync(query, new[] { projectGuid }, cancellationToken);

		/// <summary><see cref="QueryProjectsAsync{T}"/> over the projects with these GUIDs.</summary>
		public Task<IReadOnlyList<T>> QueryProjectsByGuidAsync<T>(Func<IQueryable<ProjectSnapshot>, IEnumerable<T>> query, Guid[] projectGuids, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(query);
			ArgumentNullException.ThrowIfNull(projectGuids);
			return QueryAsync(projects => query(projects.Where(p => p.Guid != Guid.Empty && projectGuids.Contains(p.Guid))), null, projectGuids, null, cancellationToken);
		}

		// The host copies only the named projects (all of them without a key), and their items only when the query reads
		// them; the query still filters, as a host may send everything.
		async Task<IReadOnlyList<T>> QueryAsync<T>(Func<IQueryable<ProjectSnapshot>, IEnumerable<T>> query, string[]? projectPaths, Guid[]? projectGuids, string? capabilities, CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			bool includeItems = ProjectQueryReader.NeedsItems(query);
			var solution = await extensibility.Host.GetSolutionProjectsAsync(projectPaths, projectGuids, capabilities, includeItems, cancellationToken).ConfigureAwait(false);
			return solution == null ? Array.Empty<T>() : new List<T>(query(solution.Projects.AsQueryable()));
		}

		/// <summary>
		/// <see cref="QueryProjectsAsync{T}"/> over the projects whose capabilities satisfy <paramref name="capabilities"/>,
		/// an expression as <c>ActivationConstraint.ActiveProjectCapability</c> takes (<c>CSharp &amp; !TestContainer</c>).
		/// </summary>
		/// <exception cref="ArgumentException">The expression is not valid.</exception>
		public Task<IReadOnlyList<T>> QueryProjectsByCapabilitiesAsync<T>(Func<IQueryable<ProjectSnapshot>, IEnumerable<T>> query, string capabilities, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(query);
			ActivationConstraint expression = ActivationConstraint.ActiveProjectCapability(capabilities);
			return QueryAsync(projects => query(projects.Where(p => CapabilityExpression.Matches(expression, p.Capabilities))), null, null, capabilities, cancellationToken);
		}

		/// <summary>
		/// The project of the item a command was invoked on (its selected path, else the active document), or null: the
		/// project whose file that is, else the one that lists it as a file, else the one whose folder holds it. Mirrors
		/// VisualStudio.Extensibility's <c>GetActiveProjectAsync(IClientContext)</c>.
		/// </summary>
		public async Task<ProjectSnapshot?> GetActiveProjectAsync(Commands.IClientContext context, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(context);
			string? path = await context.GetSelectedPathAsync(cancellationToken).ConfigureAwait(false)
				?? await context.GetActiveDocumentPathAsync(cancellationToken).ConfigureAwait(false);
			if (string.IsNullOrEmpty(path))
				return null;
			// The files of one project after the other, the nearest folder first: a copy of the whole solution blocks the IDE.
			var projectPaths = (await QueryProjectsAsync(projects => projects.Select(p => p.Path), cancellationToken).ConfigureAwait(false))
				.Where(p => !string.IsNullOrEmpty(p) && System.IO.Path.IsPathFullyQualified(p)).ToList();
			if (projectPaths.Find(p => SamePath(p, path)) is { } selected)
				return await GetProjectAsync(selected).ConfigureAwait(false);
			ProjectSnapshot? holder = null;
			foreach (string projectPath in projectPaths.OrderByDescending(p => IsUnder(path, p) ? p.Length : 0)) {
				var project = await GetProjectAsync(projectPath).ConfigureAwait(false);
				if (project?.Files.Any(f => SamePath(f.FilePath, path)) == true)
					return project;
				if (holder == null && IsUnder(path, projectPath))
					holder = project;
			}
			return holder;

			async Task<ProjectSnapshot?> GetProjectAsync(string projectPath)
				=> (await QueryProjectByPathAsync(projects => projects, projectPath, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
		}

		static void CheckProjectPath(string path)
		{
			if (string.IsNullOrEmpty(path) || !System.IO.Path.IsPathFullyQualified(path))
				throw new ArgumentException("The project path must be fully qualified: " + path, nameof(path));
		}

		// File systems on Windows and macOS ignore case by default.
		internal static bool SamePath(string a, string b) => string.Equals(
			System.IO.Path.GetFullPath(a).TrimEnd('/', '\\'), System.IO.Path.GetFullPath(b).TrimEnd('/', '\\'),
			OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

		static bool IsUnder(string path, string projectFile)
		{
			string? folder = System.IO.Path.GetDirectoryName(projectFile);
			if (string.IsNullOrEmpty(folder))
				return false;
			string prefix = System.IO.Path.GetFullPath(folder).TrimEnd('/', '\\') + System.IO.Path.DirectorySeparatorChar;
			return System.IO.Path.GetFullPath(path).StartsWith(prefix, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>The solutions and projects the user opened recently, most recent first (full paths; a file may be gone).</summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task<IReadOnlyList<string>> GetRecentSolutionsAsync(CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.GetRecentSolutionsAsync(cancellationToken);
		}

		/// <summary>Removes a solution or project from the recent list (the file is not touched).</summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task RemoveRecentSolutionAsync(string path, CancellationToken cancellationToken)
		{
			if (string.IsNullOrEmpty(path) || !System.IO.Path.IsPathFullyQualified(path))
				throw new ArgumentException("The solution path must be fully qualified: " + path, nameof(path));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.RemoveRecentSolutionAsync(path, cancellationToken);
		}

		/// <summary>Whether the open workspace is trusted for <paramref name="capability"/>; true with no workspace trust service.</summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task<bool> IsTrustedForAsync(WorkspaceCapability capability, CancellationToken cancellationToken)
		{
			if (!Enum.IsDefined(capability))
				throw new ArgumentOutOfRangeException(nameof(capability));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.IsWorkspaceTrustedForAsync(capability, cancellationToken);
		}

		/// <summary>
		/// Opens a solution or project file in place of the open solution, as File &gt; Open &gt; Solution does (the IDE
		/// may ask the user to save first). Returns whether it opened.
		/// </summary>
		/// <exception cref="ArgumentException">The path is not fully qualified.</exception>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task<bool> OpenSolutionAsync(string path, CancellationToken cancellationToken)
		{
			if (string.IsNullOrEmpty(path) || !System.IO.Path.IsPathFullyQualified(path))
				throw new ArgumentException("The solution path must be fully qualified: " + path, nameof(path));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.OpenSolutionAsync(path, cancellationToken);
		}

		/// <summary>
		/// Subscribes <paramref name="listener"/> to solution events: a solution opened or closed, a project added to or
		/// removed from the open solution, a project's files, references or properties changed. Dispose the result to stop. Take a new snapshot to see the solution as it is.
		/// </summary>
		public async Task<IDisposable> SubscribeAsync(ISolutionEventsListener listener, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(listener);
			cancellationToken.ThrowIfCancellationRequested();
			var subscription = new SolutionEventsSubscription(extensibility.Host, listener);
			subscription.Attach(await extensibility.Host.SubscribeSolutionEventsAsync(subscription.Post, cancellationToken).ConfigureAwait(false));
			return subscription;
		}

		/// <summary>
		/// Shows <paramref name="provider"/>'s badges, such as a version control status, on the Solution Explorer's files and
		/// folders until the registration is disposed; <see cref="ItemBadgeRegistration.Invalidate"/> asks for them again.
		/// The tree calls the provider as it draws, so only an extension with <c>RequiresInProcessHosting</c> can register one.
		/// </summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public async Task<ItemBadgeRegistration> RegisterItemBadgeProviderAsync(IItemBadgeProvider provider, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(provider);
			cancellationToken.ThrowIfCancellationRequested();
			IDisposable registration = await extensibility.Host.RegisterItemBadgeProviderAsync(provider, cancellationToken).ConfigureAwait(false);
			return new ItemBadgeRegistration(extensibility.Host, registration);
		}

		/// <summary>
		/// Subscribes <paramref name="listener"/> to the files and folders the IDE creates, copies, deletes or renames, in
		/// a project, the file browser or a refactoring (not changes other programs make on disk). Dispose the result to stop.
		/// </summary>
		public async Task<IDisposable> SubscribeAsync(IFileOperationListener listener, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(listener);
			cancellationToken.ThrowIfCancellationRequested();
			var subscription = new FileOperationSubscription(extensibility.Host, listener);
			subscription.Attach(await extensibility.Host.SubscribeFileOperationsAsync(subscription.Post, cancellationToken).ConfigureAwait(false));
			return subscription;
		}

		/// <summary>
		/// Tracks a query's results, after VisualStudio.Extensibility's tracked queries (<c>TrackUpdatesAsync</c>):
		/// <paramref name="onChanged"/> receives the results of <see cref="QueryProjectsAsync{T}"/> now, and again each time
		/// a solution event (a solution opened or closed, a project added, removed or changed) changes them. Dispose the result
		/// to stop.
		/// </summary>
		public async Task<IDisposable> TrackProjectsAsync<T>(Func<IQueryable<ProjectSnapshot>, IEnumerable<T>> query, Func<IReadOnlyList<T>, Task> onChanged, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(query);
			ArgumentNullException.ThrowIfNull(onChanged);
			var tracker = new QueryTracker<T>(this, query, onChanged);
			IDisposable subscription = await SubscribeAsync(tracker, cancellationToken).ConfigureAwait(false);
			try {
				await tracker.RefreshAsync(cancellationToken).ConfigureAwait(false);
			} catch {
				subscription.Dispose();
				throw;
			}
			return subscription;
		}

		sealed class QueryTracker<T> : ISolutionEventsListener
		{
			readonly WorkspacesExtensibility workspaces;
			readonly Func<IQueryable<ProjectSnapshot>, IEnumerable<T>> query;
			readonly Func<IReadOnlyList<T>, Task> onChanged;
			readonly SemaphoreSlim gate = new(1, 1);
			IReadOnlyList<T>? last;

			internal QueryTracker(WorkspacesExtensibility workspaces, Func<IQueryable<ProjectSnapshot>, IEnumerable<T>> query, Func<IReadOnlyList<T>, Task> onChanged)
			{
				this.workspaces = workspaces;
				this.query = query;
				this.onChanged = onChanged;
			}

			/// <summary>Runs the query and reports its results when they differ from the last ones reported.</summary>
			internal async Task RefreshAsync(CancellationToken cancellationToken)
			{
				await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
				try {
					IReadOnlyList<T> results = await workspaces.QueryProjectsAsync(query, cancellationToken).ConfigureAwait(false);
					if (last != null && last.SequenceEqual(results))
						return;
					last = results;
					await onChanged(results).ConfigureAwait(false);
				} finally {
					gate.Release();
				}
			}

			public Task OpenedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => RefreshAsync(cancellationToken);
			public Task ClosedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => RefreshAsync(cancellationToken);
			public Task ProjectAddedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => RefreshAsync(cancellationToken);
			public Task ProjectRemovedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => RefreshAsync(cancellationToken);
			public Task ProjectChangedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => RefreshAsync(cancellationToken);
		}

		/// <summary>
		/// Applies the changes <paramref name="buildBatch"/> adds, all or none: every change is checked before the
		/// first is made, and each changed project is saved once. Changes are checked against the solution as it is before the
		/// batch, so use what one change creates (a project, a solution folder, a launch profile) in a later batch. A disk
		/// error while the changes are made can still leave the first ones done.
		/// </summary>
		/// <exception cref="ArgumentException">
		/// A project of the batch is not in the open solution, or a change names something that is not there, or is there already.
		/// </exception>
		/// <exception cref="System.IO.FileNotFoundException">A file to add does not exist.</exception>
		/// <exception cref="NotSupportedException">
		/// A file is to be removed that an SDK-style project's implicit globs include (a file under its directory): the globs
		/// would keep including it. Explicit items outside the directory can be removed.
		/// </exception>
		public Task UpdateAsync(Action<WorkspaceUpdateBatch> buildBatch, CancellationToken cancellationToken)
		{
			if (buildBatch == null)
				throw new ArgumentNullException(nameof(buildBatch));
			cancellationToken.ThrowIfCancellationRequested();
			var batch = new WorkspaceUpdateBatch();
			buildBatch(batch);
			return batch.Changes.Count == 0 ? Task.CompletedTask : extensibility.Host.UpdateWorkspaceAsync(batch.Changes, cancellationToken);
		}
	}

	/// <summary>The kinds of solution event a listener receives.</summary>
	public enum SolutionEventKind
	{
		Opened,
		Closed,
		ProjectAdded,
		ProjectRemoved,
		/// <summary>The IDE starts loading a solution in the background; <see cref="Opened"/> follows unless the load fails or is cancelled.</summary>
		Opening,
		/// <summary>Files, references or properties of a project changed; several changes at once are one event.</summary>
		ProjectChanged,
		/// <summary>Other startup projects were chosen.</summary>
		StartupProjectsChanged,
		/// <summary>A folder was opened as a workspace (File &gt; Open &gt; Folder); <see cref="SolutionEventArgs.SolutionPath"/> is the folder.</summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		FolderOpened,
		/// <summary>The folder workspace was closed; <see cref="SolutionEventArgs.SolutionPath"/> is the folder.</summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		FolderClosed,
	}

	/// <summary>
	/// A solution event: the solution's file and, for a project added, removed or changed, the project's file (else null).
	/// </summary>
	public sealed record SolutionEventArgs(SolutionEventKind Kind, string SolutionPath, string? ProjectPath);

	/// <summary>Things the user's workspace trust decision allows or blocks (Workspace Trust, doc/technotes/workspace-trust.md).</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public enum WorkspaceCapability
	{
		/// <summary>Running MSBuild targets: restore, build, clean.</summary>
		ExecuteBuild,
		/// <summary>Running, debugging or testing the project's output, or other programs on its behalf.</summary>
		RunProgram,
		/// <summary>Starting a shell in the workspace folder.</summary>
		LaunchTerminal,
	}

	/// <summary>
	/// Receives solution events. Implement the members you need; the others do nothing. Calls arrive on a background
	/// thread, one at a time per subscription, in the order the IDE raised the events.
	/// </summary>
	public interface ISolutionEventsListener
	{
		/// <summary>
		/// The IDE starts loading a solution, or was loading one when the listener subscribed. <see cref="OpenedAsync"/>
		/// follows unless the load fails or is cancelled. A solution the IDE opens without a background load, such as the one
		/// it makes for a project file, is only reported when it is open.
		/// </summary>
		Task OpeningAsync(SolutionEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
		Task OpenedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
		Task ClosedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
		Task ProjectAddedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
		Task ProjectRemovedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
		/// <summary>Files, references or properties of a project changed; several changes at once are one call.</summary>
		Task ProjectChangedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
		/// <summary>Other startup projects were chosen (<see cref="SolutionSnapshot.StartupProjects"/>).</summary>
		Task StartupProjectsChangedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
		/// <summary>
		/// A folder was opened as a workspace (File &gt; Open &gt; Folder), or was open when the listener subscribed; the folder's
		/// full path is <see cref="SolutionEventArgs.SolutionPath"/>. A folder workspace has no solution: the IDE closes the solution
		/// before it opens one, and <see cref="FolderClosedAsync"/> comes before another folder opens.
		/// </summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		Task FolderOpenedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
		/// <summary>The folder workspace <see cref="SolutionEventArgs.SolutionPath"/> was closed.</summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		Task FolderClosedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
	}

	internal sealed class SolutionEventsSubscription : OrderedEventSubscription<SolutionEventArgs>
	{
		readonly ISolutionEventsListener listener;

		internal SolutionEventsSubscription(Hosting.IExtensibilityHost host, ISolutionEventsListener listener)
			: base(host)
		{
			this.listener = listener;
		}

		/// <summary>Called by the host, on any thread, for every event; returns at once.</summary>
		internal void Post(SolutionEventKind kind, string solutionPath, string? projectPath)
		{
			if (solutionPath != null)
				Enqueue(new SolutionEventArgs(kind, solutionPath, projectPath));
		}

		protected override Task DeliverAsync(SolutionEventArgs e, CancellationToken cancellationToken) => e.Kind switch {
			SolutionEventKind.Opening => listener.OpeningAsync(e, cancellationToken),
			SolutionEventKind.Opened => listener.OpenedAsync(e, cancellationToken),
			SolutionEventKind.Closed => listener.ClosedAsync(e, cancellationToken),
			SolutionEventKind.ProjectAdded => listener.ProjectAddedAsync(e, cancellationToken),
			SolutionEventKind.ProjectRemoved => listener.ProjectRemovedAsync(e, cancellationToken),
			SolutionEventKind.ProjectChanged => listener.ProjectChangedAsync(e, cancellationToken),
			SolutionEventKind.StartupProjectsChanged => listener.StartupProjectsChangedAsync(e, cancellationToken),
			SolutionEventKind.FolderOpened => listener.FolderOpenedAsync(e, cancellationToken),
			SolutionEventKind.FolderClosed => listener.FolderClosedAsync(e, cancellationToken),
			_ => Task.CompletedTask,
		};
	}

	/// <summary>
	/// A badge on a Solution Explorer node: <see cref="Glyph"/>, a path in WPF's geometry mini-language on a 16x16 grid,
	/// drawn in white on a circle of <see cref="Background"/> (a color such as <c>#2E7D32</c>). Badges with the same
	/// <see cref="Key"/> must look the same: the IDE draws each key once.
	/// </summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record ItemBadge(string Key, string Glyph, string Background)
	{
		/// <summary>Shown when the pointer rests on the node, if the tree shows tooltips.</summary>
		public string? ToolTip { get; init; }
	}

	/// <summary>Gives the badges of Solution Explorer nodes; see <see cref="WorkspacesExtensibility.RegisterItemBadgeProviderAsync"/>.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public interface IItemBadgeProvider
	{
		/// <summary>
		/// The badge of <paramref name="path"/>, or null for none. Called on the IDE's main thread as the tree draws, so it
		/// must return at once: answer from a cache and call <see cref="ItemBadgeRegistration.Invalidate"/> when it changes.
		/// </summary>
		ItemBadge? GetBadge(string path, bool isDirectory);
	}

	/// <summary>A registered <see cref="IItemBadgeProvider"/>. Dispose it to take the badges away.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class ItemBadgeRegistration : IDisposable
	{
		readonly Hosting.IExtensibilityHost host;
		readonly IDisposable registration;

		internal ItemBadgeRegistration(Hosting.IExtensibilityHost host, IDisposable registration)
		{
			this.host = host;
			this.registration = registration;
		}

		/// <summary>Asks for the badge of <paramref name="path"/> again, or of every node when it is null. Any thread.</summary>
		public void Invalidate(string? path = null) => host.InvalidateItemBadges(path);

		public void Dispose() => registration.Dispose();
	}

	/// <summary>The kinds of event an <see cref="IFileOperationListener"/> receives.</summary>
	public enum FileOperationKind
	{
		Created,
		Copied,
		Deleted,
		Renamed,
	}

	/// <summary>
	/// A file or folder the IDE created, copied, deleted or renamed: its full path, and for a copy or rename the path it
	/// came from.
	/// </summary>
	public sealed record FileOperationEventArgs(FileOperationKind Kind, string Path, string? SourcePath, bool IsDirectory);

	/// <summary>
	/// Receives the IDE's file operations. Implement the members you need; the others do nothing. Calls arrive on a
	/// background thread, one at a time per subscription, in the order the IDE made the changes.
	/// </summary>
	public interface IFileOperationListener
	{
		Task CreatedAsync(FileOperationEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
		Task CopiedAsync(FileOperationEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
		Task DeletedAsync(FileOperationEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
		Task RenamedAsync(FileOperationEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
	}

	internal sealed class FileOperationSubscription : OrderedEventSubscription<FileOperationEventArgs>
	{
		readonly IFileOperationListener listener;

		internal FileOperationSubscription(Hosting.IExtensibilityHost host, IFileOperationListener listener)
			: base(host)
		{
			this.listener = listener;
		}

		internal void Post(FileOperationKind kind, string path, string? sourcePath, bool isDirectory)
		{
			if (path != null)
				Enqueue(new FileOperationEventArgs(kind, path, sourcePath, isDirectory));
		}

		protected override Task DeliverAsync(FileOperationEventArgs e, CancellationToken cancellationToken) => e.Kind switch {
			FileOperationKind.Created => listener.CreatedAsync(e, cancellationToken),
			FileOperationKind.Copied => listener.CopiedAsync(e, cancellationToken),
			FileOperationKind.Deleted => listener.DeletedAsync(e, cancellationToken),
			FileOperationKind.Renamed => listener.RenamedAsync(e, cancellationToken),
			_ => Task.CompletedTask,
		};
	}

	/// <summary>The kinds of change in a <see cref="WorkspaceUpdateBatch"/>.</summary>
	public enum ProjectChangeKind
	{
		AddFile,
		RemoveFile,
		/// <summary>Runs the custom tool the item's <c>Generator</c> metadata names, as "Run custom tool" does.</summary>
		RunCustomTool,
		CreateFile,
		CreateFolder,
		RenameFile,
		RenameFolder,
		AddProjectReference,
		RemoveProjectReference,
		AddAssemblyReference,
		RemoveAssemblyReference,
		SetPackageReference,
		RemovePackageReference,
		SetProperty,
		SetUserProperty,
		AddProject,
		RemoveProject,
		RenameProject,
		SetStartupProjects,
		CreateSolutionFolder,
		RenameSolutionFolder,
		AddSolutionConfiguration,
		RemoveSolutionConfiguration,
		AddLaunchProfile,
		RemoveLaunchProfile,
		RenameLaunchProfile,
		DuplicateLaunchProfile,
		SetLaunchProfileProperty,
		SetFileMetadata,
		SetAssemblyReferenceCopyLocal,
		SetProjectReferenceCopyLocal,
		AddSharedProjectReference,
		RemoveSharedProjectReference,
		AddProjectConfiguration,
		RemoveProjectConfiguration,
		AddProjectPlatform,
		RemoveProjectPlatform,
		AddComReference,
		AddNativeReference,
	}

	/// <summary>
	/// One change of a batch. <see cref="ItemType"/> is null for the project's default item type; a path that does not
	/// apply to the kind is empty, and so is the project path of a change to the solution itself.
	/// </summary>
	public sealed record ProjectChange(ProjectChangeKind Kind, string ProjectPath, string FilePath, string? ItemType)
	{
		/// <summary>What the change names: a package, assembly, property, launch profile, solution folder or configuration.</summary>
		public string? Name { get; init; }

		/// <summary>The new name, value, version or text; for an added file, the path a link is shown at.</summary>
		public string? Value { get; init; }

		/// <summary>The launch profile's property to set.</summary>
		public string? PropertyName { get; init; }

		/// <summary>The project configuration a property is set for; null for every one.</summary>
		public string? Configuration { get; init; }

		/// <summary>The project platform a property is set for; null for every one.</summary>
		public string? Platform { get; init; }

		/// <summary>Whether the property's value is an MSBuild expression rather than literal text.</summary>
		public bool IsExpression { get; init; }

		/// <summary>The startup projects.</summary>
		public IReadOnlyList<string>? Paths { get; init; }
	}

	/// <summary>
	/// VS's project query operators over OpenDevelop's snapshots, so a query written as
	/// <c>projects.With(p => p.Name).Where(...)</c> reads the same. A snapshot already holds every property, so
	/// <see cref="With"/> selects nothing; <see cref="Get"/> moves to child items (a project's files, say).
	/// </summary>
	/// <summary>Reads a project query before it runs, to tell the host what the snapshot must hold.</summary>
	static class ProjectQueryReader
	{
		/// <summary>
		/// Whether the query reads a list of the project that has to be collected, such as <see cref="ProjectSnapshot.Files"/>,
		/// or hands project snapshots on (as results, or to code it cannot see into). When in doubt, true.
		/// </summary>
		public static bool NeedsItems<T>(Func<IQueryable<ProjectSnapshot>, IEnumerable<T>> query)
		{
			if (typeof(T) == typeof(ProjectSnapshot) || typeof(T) == typeof(IProjectSnapshot) || typeof(T) == typeof(object))
				return true;
			IEnumerable<T> result;
			try {
				result = query(Array.Empty<ProjectSnapshot>().AsQueryable());
			} catch (Exception) {
				return true;
			}
			if (result is not IQueryable queryable)
				return true;
			var visitor = new Visitor();
			visitor.Visit(queryable.Expression);
			return visitor.NeedsItems;
		}

		static bool IsProject(Type type) => typeof(IProjectSnapshot).IsAssignableFrom(type);

		sealed class Visitor : System.Linq.Expressions.ExpressionVisitor
		{
			public bool NeedsItems { get; private set; }

			protected override System.Linq.Expressions.Expression VisitMember(System.Linq.Expressions.MemberExpression node)
			{
				if (node.Expression != null && IsProject(node.Expression.Type)
					&& node.Member.Name is nameof(ProjectSnapshot.Files) or nameof(ProjectSnapshot.ProjectReferences)
						or nameof(ProjectSnapshot.ProjectReferenceDetails) or nameof(ProjectSnapshot.SharedProjectReferences)
						or nameof(ProjectSnapshot.PackageReferences) or nameof(ProjectSnapshot.AssemblyReferences)
						or nameof(ProjectSnapshot.Folders) or nameof(ProjectSnapshot.LaunchProfiles) or nameof(ProjectSnapshot.OutputGroups)
						or nameof(ProjectSnapshot.ExternalFiles) or nameof(ProjectSnapshot.PropertyPages) or nameof(ProjectSnapshot.FolderDetails))
					NeedsItems = true;
				return base.VisitMember(node);
			}

			protected override System.Linq.Expressions.Expression VisitMethodCall(System.Linq.Expressions.MethodCallExpression node)
			{
				// A project passed to a method outside LINQ itself could read anything.
				if (node.Method.DeclaringType != typeof(Queryable) && node.Method.DeclaringType != typeof(Enumerable)
					&& (node.Arguments.Any(a => IsProject(a.Type)) || (node.Object != null && IsProject(node.Object.Type))))
					NeedsItems = true;
				return base.VisitMethodCall(node);
			}

			protected override System.Linq.Expressions.Expression VisitLambda<TDelegate>(System.Linq.Expressions.Expression<TDelegate> node)
			{
				// A selector that returns a project (or a sequence of them) hands snapshots to the results.
				if (IsProject(node.Body.Type) || node.Body.Type.GetInterfaces().Concat(new[] { node.Body.Type })
						.Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>) && IsProject(i.GetGenericArguments()[0])))
					NeedsItems = NeedsItems || !IsFilter(node);
				return base.VisitLambda(node);
			}

			static bool IsFilter<TDelegate>(System.Linq.Expressions.Expression<TDelegate> node) => node.Body.Type == typeof(bool);

			protected override System.Linq.Expressions.Expression VisitNew(System.Linq.Expressions.NewExpression node)
			{
				if (node.Arguments.Any(a => IsProject(a.Type)))
					NeedsItems = true;
				return base.VisitNew(node);
			}

			protected override System.Linq.Expressions.MemberAssignment VisitMemberAssignment(System.Linq.Expressions.MemberAssignment node)
			{
				if (IsProject(node.Expression.Type))
					NeedsItems = true;
				return base.VisitMemberAssignment(node);
			}
		}
	}

	public static class ProjectQueryExtensions
	{
		/// <summary>Asks for a property (VS's With); OpenDevelop's snapshots carry them all, so the query is unchanged.</summary>
		public static IEnumerable<T> With<T, TProperty>(this IEnumerable<T> source, Func<T, TProperty> property)
		{
			ArgumentNullException.ThrowIfNull(source);
			ArgumentNullException.ThrowIfNull(property);
			return source;
		}

		/// <summary>The child items of each item (VS's Get), such as <c>projects.Get(p => p.Files)</c>.</summary>
		public static IEnumerable<TChild> Get<T, TChild>(this IEnumerable<T> source, Func<T, IEnumerable<TChild>> children)
		{
			ArgumentNullException.ThrowIfNull(source);
			ArgumentNullException.ThrowIfNull(children);
			return source.SelectMany(children);
		}
	}

	/// <summary>Collects the changes of one <see cref="WorkspacesExtensibility.UpdateAsync"/> call.</summary>
	public sealed partial class WorkspaceUpdateBatch
	{
		readonly List<ProjectChange> changes = new();

		internal WorkspaceUpdateBatch()
		{
		}

		internal IReadOnlyList<ProjectChange> Changes => changes;

		/// <summary>
		/// Adds an existing file to the project as an item of <paramref name="itemType"/> (null: the project's default
		/// for the file). A file the project already contains, explicitly or through a glob, is left as it is.
		/// </summary>
		public WorkspaceUpdateBatch AddFile(string projectPath, string filePath, string? itemType = null)
		{
			Add(ProjectChangeKind.AddFile, projectPath, filePath, itemType);
			return this;
		}

		/// <summary>Removes a file's item from the project (the file stays on disk). A file not in the project is ignored.</summary>
		public WorkspaceUpdateBatch RemoveFile(string projectPath, string filePath)
		{
			Add(ProjectChangeKind.RemoveFile, projectPath, filePath, null);
			return this;
		}

		/// <summary>
		/// Runs the custom tool (single-file generator) the file's item names in its <c>Generator</c> metadata, as the
		/// project browser's "Run custom tool" does; the tool writes its output on its own time. A file that is not in the
		/// project, or whose item names no tool, is ignored.
		/// </summary>
		public WorkspaceUpdateBatch RunCustomTool(string projectPath, string filePath)
		{
			Add(ProjectChangeKind.RunCustomTool, projectPath, filePath, null);
			return this;
		}

		void Add(ProjectChangeKind kind, string projectPath, string filePath, string? itemType)
		{
			CheckPath(projectPath, nameof(projectPath));
			CheckPath(filePath, nameof(filePath));
			if (itemType != null && itemType.Length == 0)
				throw new ArgumentException("An item type cannot be empty; pass null for the default.", nameof(itemType));
			changes.Add(new ProjectChange(kind, projectPath, filePath, itemType));
		}

		static void CheckPath(string path, string name)
		{
			if (path == null)
				throw new ArgumentNullException(name);
			if (!System.IO.Path.IsPathFullyQualified(path))
				throw new ArgumentException("A full path is required: " + path, name);
		}
	}
}

namespace OpenDevelop.Extensibility
{
	using OpenDevelop.Extensibility.Workspaces;

	public static class WorkspacesExtensibilityExtensions
	{
		/// <summary>The workspaces area of the IDE API.</summary>
		public static WorkspacesExtensibility Workspaces(this OpenDevelopExtensibility extensibility)
		{
			if (extensibility == null)
				throw new ArgumentNullException(nameof(extensibility));
			return new WorkspacesExtensibility(extensibility);
		}
	}
}
