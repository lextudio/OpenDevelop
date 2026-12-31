using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Protocol;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.SharpDevelop.LanguageServices
{
	/// <summary>
	/// The IDE's built-in C# and Visual Basic language service: .cs and .vb files are served by the Roslyn host process (RoslynHost/, deployed with
	/// the application) through <see cref="RemoteLanguageService"/>, with the open solution's MSBuild projects pushed to it
	/// as they open, reload, change output type and build. Started once by the workbench, before the extensions' startup.
	/// </summary>
	public sealed class CSharpLanguageServiceHost : IDisposable
	{
		ICSharpCode.SharpDevelop.LanguageServices.ILanguageService service;
		IDisposable registration;
		IDisposable visualBasicRegistration;
		IDisposable solutionOpenedSubscription;
		IDisposable solutionClosedSubscription;
		IDisposable projectReloadedSubscription;
		IDisposable outputTypeChangedSubscription;
		IDisposable filesChangedSubscription;
		IDisposable contentsChangedSubscription;
		IDisposable documentClosedSubscription;
		IDisposable configurationChangedSubscription;
		IProjectService projectService;
		IBuildService buildService;
		LanguageServiceRegistry registry;
		long solutionGeneration;
		Task solutionSync = Task.CompletedTask;
		// What the host last received for each project (SnapshotKey -> Signature), so a build that changed nothing
		// pushes nothing. An entry may be missing; that only costs one push.
		readonly ConcurrentDictionary<string, string> pushedSignatures = new(StringComparer.Ordinal);

		public void Run()
		{
			registry = SD.GetRequiredService<LanguageServiceRegistry>();
			projectService = SD.GetRequiredService<IProjectService>();
			// The IDE never owns a Roslyn workspace. The application project (and test projects that
			// host this add-in) deploy RoslynHost/ through a project reference; failing this lookup is
			// a packaging error, not a reason to silently instantiate an in-process fallback.
			var path = RoslynHostProcessTransport.TryResolveDefaultHostPath()
				?? throw new InvalidOperationException("Roslyn host was not deployed. Rebuild the OpenDevelop application.");
			var protocol = new RemoteRoslynLanguageProtocol(new RecoveringRoslynTransport(() => {
				var host = new RoslynHostProcessTransport(path);
				// What the host reports (an analyzer it could not load, an unhandled exception) is otherwise lost with the process.
				host.OutputLineReceived += (_, line) => LoggingService.Info("Roslyn host: " + line);
				return host;
			}));
			service = new RemoteLanguageService(protocol, async (document, token) => {
				var project = projectService.FindProjectContainingFile(FileName.Create(document.FileName));
				if (project != null)
					// The class browser asks on the UI thread, and resolving references waits for a dotnet process.
					foreach (var snapshot in await Task.Run(() => LanguageServiceProjectSnapshotFactory.FromProjectAllTargetFrameworks(project).ToArray(), token))
						await ((RemoteLanguageService)service).LoadProjectAsync(snapshot, token);
			});
			registration = registry.RegisterExtension(".cs", service);
			OpenLens.LanguageOpenLensProvider.Register("CSharp", ".cs");
			// The same Roslyn host serves Visual Basic; the VB binding shows its own lenses.
			visualBasicRegistration = registry.RegisterExtension(".vb", service);
			solutionOpenedSubscription = MessageBus<SolutionOpenedMessageEventArgs>.Subscribe(OnSolutionOpened);
			solutionClosedSubscription = MessageBus<SolutionClosedMessageEventArgs>.Subscribe(OnSolutionClosed);
			projectReloadedSubscription = MessageBus<ProjectReloadedMessageEventArgs>.Subscribe(OnProjectReloaded);
			outputTypeChangedSubscription = MessageBus<ProjectOutputTypeChangedMessageEventArgs>.Subscribe(OnProjectOutputTypeChanged);
			filesChangedSubscription = MessageBus<ProjectFilesChangedMessageEventArgs>.Subscribe((_, e) => {
				if (e.Projects.Count > 0)
					PushProjects(e.Projects, onlyChanged: true);
			});
			contentsChangedSubscription = MessageBus<SourceFilesChangedMessageEventArgs>.Subscribe((_, e) => ReadAgain(e.FileNames));
			// Its text may be one that was never saved.
			documentClosedSubscription = MessageBus<DocumentClosedMessageEventArgs>.Subscribe((_, e) => {
				if (service is RemoteLanguageService remote && remote.HasEditorText(e.FileName))
					ReadAgain([e.FileName]);
			});
			// Another configuration has other conditional-compilation symbols, and may have other files and references.
			configurationChangedSubscription = MessageBus<SolutionConfigurationChangedMessageEventArgs>.Subscribe((_, e) => {
				var projects = e.Solution.Projects.ToArray();
				if (projects.Length > 0 && e.Solution == projectService.CurrentSolution)
					PushProjects(projects, onlyChanged: true);
			});
			ReadOnlyProjects.Loaded += OnReadOnlyProjectLoaded;
			ReadOnlyProjects.Closed += OnReadOnlyProjectClosed;
			// This starts some seconds after the window: an assembly opened before would never reach the language service.
			foreach (var project in ReadOnlyProjects.Items)
				OnReadOnlyProjectLoaded(project);
			buildService = SD.GetService<IBuildService>();
			if (buildService != null)
				buildService.BuildFinished += OnBuildFinished;
			if (projectService.CurrentSolution != null) {
				ObserveProjects(projectService.CurrentSolution);
				QueueSolution(projectService.CurrentSolution);
				HoldBackUntilRestored(projectService.CurrentSolution.Projects);
			}
		}

		void OnSolutionOpened(object sender, SolutionOpenedMessageEventArgs e)
		{
			ObserveProjects(e.Solution);
			QueueSolution(e.Solution);
			HoldBackUntilRestored(e.Solution.Projects);
		}

		/// <summary>
		/// Lets the editors wait with the errors of projects that were never restored. A failed restore, or none in a workspace that
		/// may not build, ends that too: then the errors are what the user has to see.
		/// </summary>
		async void HoldBackUntilRestored(IEnumerable<IProject> projects)
		{
			try {
				if (SD.GetService<IWorkspaceRestoreService>() is not { } restoreService)
					return;
				var unrestored = projects.OfType<MSBuildBasedProject>().Where(project => project.IsBuiltByDotNet && !project.WasRestored)
					.Select(project => project.FileName.ToString()).ToArray();
				if (unrestored.Length > 0 && await UnrestoredProjects.WaitAsync(unrestored, () => solutionSync, () => restoreService.WaitForRestoreAsync(CancellationToken.None)))
					MessageBus.Send(this, new LanguageWorkspaceChangedMessageEventArgs());
			} catch (Exception ex) {
				LoggingService.Warn("Unable to wait for the first restore of the projects", ex);
			}
		}

		// Main thread.
		ISolution observedSolution;
		bool projectSetChanged;
		readonly List<IProject> addedProjects = new();

		void ObserveProjects(ISolution solution)
		{
			if (observedSolution != null)
				observedSolution.Projects.CollectionChanged -= OnProjectSetChanged;
			observedSolution = solution;
			if (observedSolution != null)
				observedSolution.Projects.CollectionChanged += OnProjectSetChanged;
		}

		/// <summary>
		/// A project was added, removed, loaded or unloaded. The projects that refer to it now get its source instead of its built
		/// assembly, or the other way round. Several changes of one operation are one push.
		/// </summary>
		void OnProjectSetChanged(IReadOnlyCollection<IProject> removed, IReadOnlyCollection<IProject> added)
		{
			addedProjects.AddRange(added);
			if (projectSetChanged)
				return;
			projectSetChanged = true;
			SD.MainThread.InvokeAsyncAndForget(() => {
				projectSetChanged = false;
				var newProjects = addedProjects.ToArray();
				addedProjects.Clear();
				var projects = observedSolution?.Projects.ToArray();
				if (projects?.Length > 0 && observedSolution == projectService.CurrentSolution) {
					PushProjects(projects, onlyChanged: true);
					HoldBackUntilRestored(newProjects.Where(projects.Contains));
				}
			});
		}

		// A project re-read in place (its file changed outside the IDE): push just that project,
		// chained behind any solution push still running so the two cannot interleave.
		void OnProjectReloaded(object sender, ProjectReloadedMessageEventArgs e) => PushProject(e.Project);

		// A project still being created is saved before its solution is the current one; opening it pushes it.
		void OnProjectOutputTypeChanged(object sender, ProjectOutputTypeChangedMessageEventArgs e)
		{
			if (e.Project.ParentSolution != null && e.Project.ParentSolution == projectService.CurrentSolution)
				PushProject(e.Project);
		}

		// Main thread.
		readonly HashSet<string> filesToRead = new(StringComparer.Ordinal);
		bool readsFiles;
		const int ReadAttempts = 5;

		/// <summary>The host reads these files from disk again, unless an editor has them open. Main thread.</summary>
		void ReadAgain(IEnumerable<string> fileNames)
		{
			filesToRead.UnionWith(fileNames);
			if (!readsFiles && filesToRead.Count > 0)
				ReadFilesAsync().FireAndForget();
		}

		async Task ReadFilesAsync()
		{
			if (service is not RemoteLanguageService remote || !WorkspaceTrust.IsAllowed(TrustCapability.SemanticAnalysis)) {
				filesToRead.Clear();
				return;
			}
			readsFiles = true;
			try {
				for (int attempt = 1; filesToRead.Count > 0; attempt++) {
					var generation = Volatile.Read(ref solutionGeneration);
					var files = filesToRead.ToArray();
					filesToRead.Clear();
					bool lastAttempt = attempt >= ReadAttempts;
					var unfinished = await Task.Run(() => files.Where(file => IsBeingWritten(file, orEmpty: !lastAttempt)).ToHashSet());
					if (generation != Volatile.Read(ref solutionGeneration))
						continue;
					if (await remote.ReadFilesAgainAsync(files.Where(file => !unfinished.Contains(file)), file => SD.FileService.IsOpen(FileName.Create(file)), CancellationToken.None))
						MessageBus.Send(this, new LanguageWorkspaceChangedMessageEventArgs());
					if (unfinished.Count == 0 || generation != Volatile.Read(ref solutionGeneration))
						continue;
					// The next message about any file asks for these again.
					filesToRead.UnionWith(unfinished);
					if (lastAttempt)
						return;
					await Task.Delay(1000);
				}
			} catch (Exception ex) {
				LoggingService.Warn("Unable to read changed files again in the Roslyn host: " + ex.Message);
			} finally {
				readsFiles = false;
			}
		}

		/// <summary>Whether another program keeps the file from being read or, with <paramref name="orEmpty"/>, has perhaps only just begun to write it.</summary>
		static bool IsBeingWritten(string fileName, bool orEmpty)
		{
			try {
				using var stream = new FileStream(fileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
				return orEmpty && stream.Length == 0;
			} catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) {
				return false;
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				return true;
			}
		}

		// A build restores packages and writes generated code, both of which the analysis depends on and neither of
		// which touches a project file: after an SDK change the references resolve only now, and WPF's
		// InitializeComponent exists only now. A failed or cancelled build may have done either already.
		void OnBuildFinished(object sender, BuildEventArgs e)
		{
			var solution = projectService.CurrentSolution;
			if (solution == null)
				return;
			var projects = ChangedByBuild(e.Projects, solution).Where(project => project.ParentSolution == solution).ToArray();
			if (projects.Length > 0)
				PushProjects(projects, onlyChanged: true);
		}

		/// <summary>
		/// The built projects with those they reference. After a C++ project also what refers to it, built or not: the host has only
		/// its assembly, where it follows the source of a .NET project by itself.
		/// </summary>
		internal static IEnumerable<IProject> ChangedByBuild(IEnumerable<IProject> built, ISolution solution)
		{
			var projects = WithReferencedProjects(built).ToList();
			return projects.Any(project => project is MSBuildBasedProject { IsBuiltByDotNet: false })
				? projects.Union(solution.Projects.Where(project => project is MSBuildBasedProject { ToolsetProject: not null }))
				: projects;
		}

		/// <summary>The projects and, as a build also builds them, every project they reference.</summary>
		static IEnumerable<IProject> WithReferencedProjects(IEnumerable<IProject> projects)
		{
			var seen = new HashSet<IProject>();
			var pending = new Queue<IProject>(projects);
			while (pending.Count > 0) {
				var project = pending.Dequeue();
				if (project == null || !seen.Add(project))
					continue;
				foreach (var reference in project.GetItemsOfType(ItemType.ProjectReference).OfType<ProjectReferenceProjectItem>())
					pending.Enqueue(reference.ReferencedProject);
			}
			return seen;
		}

		void PushProject(IProject project) => PushProjects(new[] { project }, onlyChanged: false);

		void PushProjects(IReadOnlyList<IProject> projects, bool onlyChanged)
		{
			if (!(service is RemoteLanguageService remote))
				return;
			var generation = Volatile.Read(ref solutionGeneration);
			var epoch = remote.WorkspaceEpoch;
			solutionSync = PushProjectsAsync(solutionSync, remote, projects, onlyChanged, generation, epoch);
		}

		async Task PushProjectsAsync(Task previous, RemoteLanguageService remote, IReadOnlyList<IProject> projects, bool onlyChanged, long generation, long epoch)
		{
			try { await previous; } catch { }
			if (generation != Volatile.Read(ref solutionGeneration))
				return;
			if (!WorkspaceTrust.IsAllowed(TrustCapability.SemanticAnalysis))
				return;
			try {
				var solutionDirectory = projects[0].ParentSolution?.Directory.ToString();
				var pushed = await Task.Run(async () => {
					// The signature is taken before the host reads the files, so a later change is never missed.
					bool withAssemblies = SignsAssemblies();
					var changed = LanguageServiceProjectSnapshotFactory.FromProjects(projects, solutionDirectory)
						.Select(snapshot => (Snapshot: snapshot, Key: LanguageServiceProjectSnapshotFactory.SnapshotKey(snapshot), Signature: Signature(snapshot, withAssemblies)))
						.Where(item => !onlyChanged || !pushedSignatures.TryGetValue(item.Key, out var known) || known != item.Signature)
						.ToArray();
					foreach (var chunk in changed.Chunk(PushChunkSize)) {
						if (generation != Volatile.Read(ref solutionGeneration)
						    || !await remote.TryLoadProjectsAsync(chunk.Select(item => item.Snapshot).ToArray(), epoch, CancellationToken.None).ConfigureAwait(false))
							return false;
						foreach (var item in chunk)
							pushedSignatures[item.Key] = item.Signature;
					}
					return changed.Length > 0;
				});
				if (pushed)
					MessageBus.Send(this, new LanguageWorkspaceChangedMessageEventArgs());
			} catch (Exception ex) {
				LoggingService.Warn("Unable to push " + string.Join(", ", projects.Select(project => project.Name)) + " to the Roslyn host: " + ex.Message);
			}
		}

		/// <summary>
		/// The snapshot plus the state of the files it names that change without it: a build rewrites the generated files under
		/// the same paths, and no editor sends the host a Razor file. With <paramref name="withAssemblies"/> also the referenced
		/// assemblies.
		/// </summary>
		internal static string Signature(LanguageServiceProjectSnapshot snapshot, bool withAssemblies) =>
			SerializeSnapshot(snapshot) + string.Concat(snapshot.GeneratedFileNames.Concat(snapshot.AnalyzerConfigFileNames)
				.Concat(snapshot.AdditionalFileNames.Where(LanguageServiceProjectSnapshot.IsRazorFile))
				.Concat(withAssemblies ? snapshot.MetadataReferenceFileNames : []).Select(path => {
				var file = new FileInfo(path);
				return "|" + (file.Exists ? file.LastWriteTimeUtc.Ticks + ":" + file.Length : "-");
			}));

		/// <summary>Whether a referenced assembly may be the output of a project the host does not get, which a build replaces under the same path.</summary>
		bool SignsAssemblies() =>
			projectService.CurrentSolution is { } solution && LanguageServiceProjectSnapshotFactory.RefersToBuiltAssemblies(solution);

		void QueueSolution(ISolution solution)
		{
			var generation = Interlocked.Increment(ref solutionGeneration);
			// Recorded now, on the UI thread in message order: the previous solution's close has already
			// advanced the epoch (OnSolutionClosed queues it at once), and this solution's own close will
			// advance it again, which is what refuses any of this push's loads not yet queued by then.
			// Read later (when the push actually starts) it could be the NEXT solution's epoch.
			var epoch = (service as RemoteLanguageService)?.WorkspaceEpoch ?? 0;
			// Solution-wide queries (find references, rename) wait for this: until the push has loaded every project, the
			// workspace holds only the open documents' projects, and a reference from a project not loaded yet is missed.
			var projectsQueued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			(service as RemoteLanguageService)?.BeginSolutionLoad(projectsQueued.Task);
			solutionSync = PushSolutionAsync(solutionSync, solution, generation, epoch, projectsQueued);
		}

		async Task PushSolutionAsync(Task previous, ISolution solution, long generation, long epoch, TaskCompletionSource projectsQueued)
		{
			try {
				await PushSolutionCoreAsync(previous, solution, generation, epoch, projectsQueued);
			} finally {
				projectsQueued.TrySetResult();
			}
		}

		async Task PushSolutionCoreAsync(Task previous, ISolution solution, long generation, long epoch, TaskCompletionSource projectsQueued)
		{
			await previous;
			if (generation != Volatile.Read(ref solutionGeneration))
				return;
			if (solution == null || !registry.TryGetProtocol(".cs", out var protocol))
				return;
			try {
				// Task.Run, because building the snapshots is seconds of blocking work and this
				// method would otherwise do all of it on the UI thread.
				//
				// PushSolutionAsync is async, but `await previous` completes synchronously whenever
				// the previous push has already finished - which it has, on the first solution open
				// of a session - so everything up to the first real await runs inline on whatever
				// thread called QueueSolution. That caller is SolutionOpened, raised from
				// SDProjectService.OpenSolutionInternal on the dispatcher. FromSolution then runs
				// MSBuild's ResolveReferences target in a child dotnet process, once per project
				// (MinimalMSBuildEngine.RunResolveReferences), and blocks reading its output.
				//
				// Measured on tests/fixtures/DebugTestApp: ~9s of a completely frozen window per
				// project, long enough that macOS filed a spin report and the app looked like it
				// had crashed. A project whose reference resolution fails is the slow case, so the
				// freeze is worst exactly when there is least to show for it. See
				// doc/technotes/msbuild.md.
				//
				// Only the snapshot construction moves off the dispatcher; there is deliberately no
				// ConfigureAwait(false), so the loop below resumes on the UI thread as before.
				// Warm start: push what the last open of this solution produced right away, so the
				// language service works before the fresh snapshots (tens of seconds on a large
				// solution) exist. Only when the cached project set is exactly the current one: the
				// host has no "remove project", and closing its workspace would drop unsaved buffers.
				// The fresh snapshots below then replace whichever cached ones differ.
				PerfTimeline.Mark(PerfTimeline.SolutionOpen, "roslyn-push-started");
				Dictionary<string, string> warm = null;
				if (Environment.GetEnvironmentVariable("OD_WARM_START") != "0") {
					var currentKeys = LanguageServiceProjectSnapshotFactory.CurrentSnapshotKeys(solution);
					var cached = await Task.Run(() => LanguageServiceProjectSnapshotFactory.TryLoadSolutionSnapshots(solution));
					if (cached != null && cached.Count > 0
					    && currentKeys.SetEquals(cached.Select(LanguageServiceProjectSnapshotFactory.SnapshotKey))) {
						var orderedCache = PrioritizeOpenDocuments(cached, out var cachedPriority);
						if (!await PushSnapshotsAsync(protocol, orderedCache, cachedPriority, generation, epoch, "roslyn-cached-open-documents-ready", "roslyn-cached-projects-pushed"))
							return;
						// The cache covers exactly the current project set, so every project is loaded now; the fresh
						// snapshots below only refine them.
						projectsQueued.TrySetResult();
						MessageBus.Send(this, new LanguageWorkspaceChangedMessageEventArgs());
						warm = cached.ToDictionary(LanguageServiceProjectSnapshotFactory.SnapshotKey, SerializeSnapshot);
					} else {
						PerfTimeline.Mark(PerfTimeline.SolutionOpen, "roslyn-warm-start-skipped",
							cached == null ? "no cache" : "project set changed");
					}
				}

				// Built only after the cached push: building them alongside it (four
				// ResolveReferences children against the host loading metadata) made the cached push
				// itself twice as slow (20.6 s -> 40.6 s on OpenDevelop.Mvp), and being usable early
				// is the point of the warm start; verifying it can come later.
				PerfTimeline.Mark(PerfTimeline.SolutionOpen, "roslyn-snapshots-started");
				var snapshots = await Task.Run(() => LanguageServiceProjectSnapshotFactory.FromSolution(solution));
				PerfTimeline.Mark(PerfTimeline.SolutionOpen, "roslyn-snapshots-built",
					snapshots.Count + " snapshots, " + LanguageServiceProjectSnapshotFactory.ReferenceCacheStatistics);
				var fresh = snapshots;
				_ = Task.Run(() => LanguageServiceProjectSnapshotFactory.SaveSolutionSnapshots(solution, fresh));
				if (warm != null)
					snapshots = snapshots
						.Where(snapshot => !warm.TryGetValue(LanguageServiceProjectSnapshotFactory.SnapshotKey(snapshot), out var json) || json != SerializeSnapshot(snapshot))
						.ToList();
				// Active document first (C# Dev Kit's "the active file is ready at once"): the
				// projects of open documents, the active one leading, and everything they reference
				// go first; the rest follow in solution order. Read on the UI thread, which this
				// continuation is on.
				snapshots = PrioritizeOpenDocuments(snapshots, out var priorityCount);
				// Documents opened before their project was loaded were analysed without its symbols and references.
				if (await PushSnapshotsAsync(protocol, snapshots, priorityCount, generation, epoch, "roslyn-open-documents-ready", "roslyn-projects-pushed",
					warm != null ? snapshots.Count + " changed since the cache" : null) && snapshots.Count > 0)
					MessageBus.Send(this, new LanguageWorkspaceChangedMessageEventArgs());
			} catch (Exception ex) {
				LoggingService.Warn("Unable to synchronise the Roslyn host project graph: " + ex.Message);
			}
		}

		static string SerializeSnapshot(LanguageServiceProjectSnapshot snapshot) =>
			System.Text.Json.JsonSerializer.Serialize(snapshot);

		/// <summary>Pushes <paramref name="snapshots"/> to the host in order; false if a newer
		/// solution open superseded this one meanwhile.</summary>
		const int PushChunkSize = 16;

		async Task<bool> PushSnapshotsAsync(IRoslynLanguageProtocol protocol, IReadOnlyList<LanguageServiceProjectSnapshot> snapshots,
			int priorityCount, long generation, long epoch, string priorityMark, string doneMark, string detail = null)
		{
			var remote = service as RemoteLanguageService;
			remote?.ResetLoadTimings();
			int pushedCount = 0;
			var pushTimes = new List<(string Project, long Milliseconds)>();
			// The pushes run on the thread pool: resuming each of them on the UI thread queued every
			// project behind whatever the dispatcher was doing right after a solution open
			// (doc/technotes/fast-mode.md). Nothing here touches the UI; RemoteLanguageService
			// serializes its own updates under a lock.
			// In chunks, one roslyn/projects/load each: one round trip per project was most of a warm
			// push (89 projects: 4.3 s of RPCs for 2.1 s of host work, plus the IDE's side of each
			// trip). The open documents' projects form the first chunk of their own, so they are
			// usable before the rest arrive.
			var chunks = new List<IReadOnlyList<LanguageServiceProjectSnapshot>>();
			if (priorityCount > 0)
				chunks.Add(snapshots.Take(priorityCount).ToList());
			foreach (var chunk in snapshots.Skip(priorityCount).Chunk(PushChunkSize))
				chunks.Add(chunk);
			var refused = false;
			await Task.Run(async () => {
				bool withAssemblies = SignsAssemblies();
				foreach (var chunk in chunks) {
					if (generation != Volatile.Read(ref solutionGeneration))
						return;
					var pushing = System.Diagnostics.Stopwatch.StartNew();
					var signatures = chunk.Select(snapshot => Signature(snapshot, withAssemblies)).ToArray();
					if (remote != null) {
						// The generation check above is not atomic with queueing the load; the epoch check
						// inside TryLoadProjectsAsync is, so a close that lands in between refuses this chunk.
						if (!await remote.TryLoadProjectsAsync(chunk, epoch, CancellationToken.None).ConfigureAwait(false)) {
							refused = true;
							return;
						}
					} else
						await protocol.RoslynProjectsLoadAsync(chunk, CancellationToken.None).ConfigureAwait(false);
					for (int i = 0; i < signatures.Length; i++)
						pushedSignatures[LanguageServiceProjectSnapshotFactory.SnapshotKey(chunk[i])] = signatures[i];
					pushTimes.Add((System.IO.Path.GetFileNameWithoutExtension(chunk[0].ProjectFileName) + (chunk.Count > 1 ? " +" + (chunk.Count - 1) : ""), pushing.ElapsedMilliseconds));
					pushedCount += chunk.Count;
					if (priorityCount > 0 && pushedCount == priorityCount)
						PerfTimeline.Mark(PerfTimeline.SolutionOpen, priorityMark, priorityCount + " snapshot(s)");
				}
			});
			if (refused || generation != Volatile.Read(ref solutionGeneration))
				return false;
			var timings = remote?.GetLoadTimings() ?? (WaitTicks: 0L, RpcTicks: 0L);
			PerfTimeline.Mark(PerfTimeline.SolutionOpen, doneMark,
				(detail != null ? detail + "; " : "") + snapshots.Count + " pushed (load rpc "
				+ (timings.RpcTicks * 1000 / System.Diagnostics.Stopwatch.Frequency) + "ms, waiting "
				+ (timings.WaitTicks * 1000 / System.Diagnostics.Stopwatch.Frequency) + "ms), slowest: "
				+ string.Join(", ", pushTimes.OrderByDescending(t => t.Milliseconds).Take(5).Select(t => t.Project + " " + t.Milliseconds + "ms")));
			return true;
		}

		IReadOnlyList<LanguageServiceProjectSnapshot> PrioritizeOpenDocuments(IReadOnlyList<LanguageServiceProjectSnapshot> snapshots, out int priorityCount)
		{
			priorityCount = 0;
			var workbench = SD.Services.GetService(typeof(ICSharpCode.SharpDevelop.Workbench.IWorkbench)) as ICSharpCode.SharpDevelop.Workbench.IWorkbench;
			if (workbench == null)
				return snapshots;
			var openFiles = new List<string>();
			if (workbench.ActiveViewContent?.PrimaryFileName != null)
				openFiles.Add(workbench.ActiveViewContent.PrimaryFileName.ToString());
			openFiles.AddRange(workbench.ViewContentCollection
				.Select(view => view.PrimaryFileName?.ToString())
				.Where(fileName => fileName != null));
			var roots = openFiles
				.Select(fileName => projectService.FindProjectContainingFile(FileName.Create(fileName))?.FileName.ToString())
				.Where(projectFile => projectFile != null)
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToList();
			if (roots.Count == 0)
				return snapshots;

			// Everything the open documents' projects reference, transitively: they cannot compile
			// without it.
			var byProject = snapshots.ToLookup(snapshot => snapshot.ProjectFileName, StringComparer.OrdinalIgnoreCase);
			var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
			var pending = new Queue<string>(roots);
			while (pending.Count > 0) {
				var projectFile = pending.Dequeue();
				if (rank.ContainsKey(projectFile))
					continue;
				rank[projectFile] = rank.Count;
				foreach (var reference in byProject[projectFile].SelectMany(snapshot => snapshot.ProjectReferenceFileNames))
					pending.Enqueue(reference);
			}
			var prioritized = snapshots
				.Where(snapshot => rank.ContainsKey(snapshot.ProjectFileName))
				.OrderBy(snapshot => rank[snapshot.ProjectFileName])
				.ToList();
			priorityCount = prioritized.Count;
			return prioritized.Concat(snapshots.Where(snapshot => !rank.ContainsKey(snapshot.ProjectFileName))).ToList();
		}

		void OnSolutionClosed(object sender, SolutionClosedMessageEventArgs e)
		{
			ObserveProjects(null);
			UnrestoredProjects.Clear();
			Interlocked.Increment(ref solutionGeneration);
			pushedSignatures.Clear();
			filesToRead.Clear();
			if (service is RemoteLanguageService remote) {
				// Queue the close now, ahead of anything the next solution sends. It used to wait for the
				// previous solution's push to finish, which takes seconds on a large solution; by then the
				// next solution's open documents had already been sent and were requesting outlines, and the
				// late close disposed the host under those requests and cleared their buffers (the folding
				// of a freshly opened file stayed empty). Waiting existed so that an old load could not land
				// after the close; TryLoadProjectsAsync now refuses those, because the close advances the
				// epoch the push recorded. The next push still waits for the previous one to wind down.
				var closing = remote.CloseSolutionAsync(CancellationToken.None);
				solutionSync = AfterCloseAsync(solutionSync, closing);
				// The close empties the whole workspace; the projects to read do not belong to the solution.
				foreach (var project in ReadOnlyProjects.Items)
					OnReadOnlyProjectLoaded(project);
			} else
				solutionSync = CloseSolutionAsync(solutionSync, e.Solution?.Directory.ToString());
		}

		void OnReadOnlyProjectLoaded(ReadOnlyProject project)
		{
			if (project.Snapshot != null)
				LoadReadOnly(project.Snapshot);
		}

		// A snapshot without files takes the old ones out of the workspace.
		void OnReadOnlyProjectClosed(ReadOnlyProject project)
		{
			if (project.Snapshot is { } snapshot)
				LoadReadOnly(new LanguageServiceProjectSnapshot(snapshot.ProjectFileName, snapshot.Language, Array.Empty<string>(), Array.Empty<string>(),
					Array.Empty<string>(), Array.Empty<string>(), snapshot.LanguageVersion, snapshot.NullableContext, snapshot.TargetFramework));
		}

		void LoadReadOnly(LanguageServiceProjectSnapshot snapshot)
		{
			if (service is RemoteLanguageService remote)
				_ = remote.LoadProjectAsync(snapshot, CancellationToken.None).ContinueWith(
					load => LoggingService.Warn("Could not load " + snapshot.ProjectFileName + " into the language service", load.Exception),
					CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
		}

		static async Task AfterCloseAsync(Task previous, Task closing)
		{
			try { await previous; } catch { }
			try {
				await closing;
			} catch (Exception ex) {
				LoggingService.Warn("Unable to clear the Roslyn host workspace: " + ex.Message);
			}
		}

		async Task CloseSolutionAsync(Task previous, string solutionDirectory)
		{
			// Without a RemoteLanguageService there is no epoch to refuse a late load, so an
			// already-issued project load must finish before closing. The next solution load awaits
			// this task in turn, so a delayed close cannot clear its new workspace.
			await previous;
			if (!registry.TryGetProtocol(".cs", out var protocol))
				return;
			try {
				if (service is RemoteLanguageService remote)
					await remote.CloseSolutionAsync(CancellationToken.None);
				else
					await protocol.RoslynSolutionClosedAsync(CancellationToken.None);
			} catch (Exception ex) {
				LoggingService.Warn("Unable to clear the Roslyn host workspace: " + ex.Message);
			}
		}

		public void Dispose()
		{
			Interlocked.Increment(ref solutionGeneration);
			ObserveProjects(null);
			solutionOpenedSubscription?.Dispose();
			solutionClosedSubscription?.Dispose();
			projectReloadedSubscription?.Dispose();
			outputTypeChangedSubscription?.Dispose();
			filesChangedSubscription?.Dispose();
			contentsChangedSubscription?.Dispose();
			documentClosedSubscription?.Dispose();
			configurationChangedSubscription?.Dispose();
			ReadOnlyProjects.Loaded -= OnReadOnlyProjectLoaded;
			ReadOnlyProjects.Closed -= OnReadOnlyProjectClosed;
			if (buildService != null)
				buildService.BuildFinished -= OnBuildFinished;
			registration?.Dispose();
			visualBasicRegistration?.Dispose();
			(service as IDisposable)?.Dispose();
		}
	}
}
