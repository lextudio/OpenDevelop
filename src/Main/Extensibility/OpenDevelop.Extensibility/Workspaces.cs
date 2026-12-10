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

		IReadOnlyList<IProjectSnapshot> Projects { get; }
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
	}

	/// <summary>An immutable copy of the open solution: its file and its projects.</summary>
	public sealed class SolutionSnapshot : ISolutionSnapshot
	{
		public SolutionSnapshot(string filePath, IReadOnlyList<ProjectSnapshot> projects)
		{
			FilePath = filePath ?? throw new ArgumentNullException(nameof(filePath));
			Projects = projects ?? throw new ArgumentNullException(nameof(projects));
		}

		public string FilePath { get; }
		public IReadOnlyList<ProjectSnapshot> Projects { get; }

		/// <summary>The solution file's full path (VS's ISolutionSnapshot.Path).</summary>
		public string Path => FilePath;

		IReadOnlyList<IProjectSnapshot> ISolutionSnapshot.Projects => Projects;
	}

	/// <summary>An immutable copy of one project.</summary>
	public sealed class ProjectSnapshot : IProjectSnapshot
	{
		public ProjectSnapshot(string name, string filePath, string language, string assemblyName, IReadOnlyList<ProjectFileSnapshot> files)
		{
			Name = name ?? throw new ArgumentNullException(nameof(name));
			FilePath = filePath ?? throw new ArgumentNullException(nameof(filePath));
			Language = language ?? string.Empty;
			AssemblyName = assemblyName ?? string.Empty;
			Files = files ?? throw new ArgumentNullException(nameof(files));
		}

		public string Name { get; }
		public string FilePath { get; }

		/// <summary>The project's language, such as "C#"; empty when unknown.</summary>
		public string Language { get; }

		public string AssemblyName { get; }

		/// <summary>The project's file items (Compile, None, Content, ...).</summary>
		public IReadOnlyList<ProjectFileSnapshot> Files { get; }

		/// <summary>The target frameworks it builds for, such as <c>net11.0</c>; empty when it declares none.</summary>
		public IReadOnlyList<string> TargetFrameworks { get; init; } = Array.Empty<string>();

		/// <summary>The full paths of the projects it references.</summary>
		public IReadOnlyList<string> ProjectReferences { get; init; } = Array.Empty<string>();

		/// <summary>The project's GUID in the solution; empty when the IDE does not know it.</summary>
		public Guid ProjectGuid { get; init; }

		/// <summary>Its capabilities (<see cref="ProjectCapability"/>), as <c>ActiveProjectCapability</c> tests them.</summary>
		public IReadOnlyList<string> Capabilities { get; init; } = Array.Empty<string>();

		/// <summary>The project file's full path (VS's IProjectSnapshot.Path).</summary>
		public string Path => FilePath;

		/// <summary>The project's GUID (VS's IProjectSnapshot.Guid).</summary>
		public Guid Guid => ProjectGuid;
	}

	/// <summary>One file item of a project: its full path and MSBuild item type.</summary>
	public sealed record ProjectFileSnapshot(string FilePath, string ItemType);

	/// <summary>
	/// The workspaces area: snapshots of the solution and its projects. A snapshot is a copy taken on the IDE's main
	/// thread; it does not change when the solution does.
	/// </summary>
	public sealed class WorkspacesExtensibility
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
			return QueryAsync(projects => query(projects.Where(p => projectPaths.Any(path => SamePath(p.FilePath, path)))), projectPaths, null, null, cancellationToken);
		}

		/// <summary><see cref="QueryProjectsAsync{T}"/> over the project with this GUID, as VS's QueryProjectByGuidAsync.</summary>
		public Task<IReadOnlyList<T>> QueryProjectByGuidAsync<T>(Func<IQueryable<ProjectSnapshot>, IEnumerable<T>> query, Guid projectGuid, CancellationToken cancellationToken)
			=> QueryProjectsByGuidAsync(query, new[] { projectGuid }, cancellationToken);

		/// <summary><see cref="QueryProjectsAsync{T}"/> over the projects with these GUIDs.</summary>
		public Task<IReadOnlyList<T>> QueryProjectsByGuidAsync<T>(Func<IQueryable<ProjectSnapshot>, IEnumerable<T>> query, Guid[] projectGuids, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(query);
			ArgumentNullException.ThrowIfNull(projectGuids);
			return QueryAsync(projects => query(projects.Where(p => p.ProjectGuid != Guid.Empty && projectGuids.Contains(p.ProjectGuid))), null, projectGuids, null, cancellationToken);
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
			var solution = await GetSolutionAsync(cancellationToken).ConfigureAwait(false);
			if (solution == null)
				return null;
			return solution.Projects.FirstOrDefault(p => SamePath(p.FilePath, path))
				?? solution.Projects.FirstOrDefault(p => p.Files.Any(f => SamePath(f.FilePath, path)))
				?? solution.Projects.Where(p => IsUnder(path, p.FilePath)).OrderByDescending(p => p.FilePath.Length).FirstOrDefault();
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
		public Task<IReadOnlyList<string>> GetRecentSolutionsAsync(CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.GetRecentSolutionsAsync(cancellationToken);
		}

		/// <summary>Removes a solution or project from the recent list (the file is not touched).</summary>
		public Task RemoveRecentSolutionAsync(string path, CancellationToken cancellationToken)
		{
			if (string.IsNullOrEmpty(path) || !System.IO.Path.IsPathFullyQualified(path))
				throw new ArgumentException("The solution path must be fully qualified: " + path, nameof(path));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.RemoveRecentSolutionAsync(path, cancellationToken);
		}

		/// <summary>Whether the open workspace is trusted for <paramref name="capability"/>; true with no workspace trust service.</summary>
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
		public Task<bool> OpenSolutionAsync(string path, CancellationToken cancellationToken)
		{
			if (string.IsNullOrEmpty(path) || !System.IO.Path.IsPathFullyQualified(path))
				throw new ArgumentException("The solution path must be fully qualified: " + path, nameof(path));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.OpenSolutionAsync(path, cancellationToken);
		}

		/// <summary>
		/// Subscribes <paramref name="listener"/> to solution events: a solution opened or closed, a project added to or
		/// removed from the open solution. Dispose the result to stop. Take a new snapshot to see the solution as it is.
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
		/// Tracks a query's results, after VisualStudio.Extensibility's tracked queries (<c>TrackUpdatesAsync</c>):
		/// <paramref name="onChanged"/> receives the results of <see cref="QueryProjectsAsync{T}"/> now, and again each time
		/// a solution event (a solution opened or closed, a project added or removed) changes them. Dispose the result to
		/// stop. Edits inside a project (its files or properties) raise no event, so they are seen at the next one.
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
		}

		/// <summary>
		/// Applies the project changes <paramref name="buildBatch"/> adds, all or none: every change is checked before the
		/// first is made, and each changed project is saved once.
		/// </summary>
		/// <exception cref="ArgumentException">A project of the batch is not in the open solution.</exception>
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
	}

	/// <summary>
	/// A solution event: the solution's file and, for a project added or removed, the project's file (else null).
	/// </summary>
	public sealed record SolutionEventArgs(SolutionEventKind Kind, string SolutionPath, string? ProjectPath);

	/// <summary>Things the user's workspace trust decision allows or blocks (Workspace Trust, doc/technotes/workspace-trust.md).</summary>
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
	}

	/// <summary>One change of a batch. <see cref="ItemType"/> is null for the project's default item type.</summary>
	public sealed record ProjectChange(ProjectChangeKind Kind, string ProjectPath, string FilePath, string? ItemType);

	/// <summary>
	/// VS's project query operators over OpenDevelop's snapshots, so a query written as
	/// <c>projects.With(p => p.Name).Where(...)</c> reads the same. A snapshot already holds every property, so
	/// <see cref="With"/> selects nothing; <see cref="Get"/> moves to child items (a project's files, say).
	/// </summary>
	/// <summary>Reads a project query before it runs, to tell the host what the snapshot must hold.</summary>
	static class ProjectQueryReader
	{
		/// <summary>
		/// Whether the query reads a project's <see cref="ProjectSnapshot.Files"/> or <see cref="ProjectSnapshot.ProjectReferences"/>,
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
					&& node.Member.Name is nameof(ProjectSnapshot.Files) or nameof(ProjectSnapshot.ProjectReferences))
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
	public sealed class WorkspaceUpdateBatch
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
