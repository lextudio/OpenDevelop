#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.Completion;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Host.Mef;
using Microsoft.CodeAnalysis.QuickInfo;
using Microsoft.CodeAnalysis.Rename;
using Microsoft.CodeAnalysis.Text;
using ICSharpCode.SharpDevelop.LanguageServices.Protocol;
using RoslynCompletionItem = Microsoft.CodeAnalysis.Completion.CompletionItem;
// Disambiguates against the COM interop "Accessibility" namespace (Accessibility.dll), now visible
// transitively now that this project sets UseWindowsForms=true for the resurrected WinForms<->WPF
// bridge (see ICSharpCode.SharpDevelop.csproj's WinForms\I*.cs re-include comment).
using RoslynAccessibility = Microsoft.CodeAnalysis.Accessibility;
using RoslynDiagnostic = Microsoft.CodeAnalysis.Diagnostic;
using RoslynDocumentId = Microsoft.CodeAnalysis.DocumentId;
using RoslynProjectId = Microsoft.CodeAnalysis.ProjectId;
using RoslynTextSpan = Microsoft.CodeAnalysis.Text.TextSpan;

namespace ICSharpCode.SharpDevelop.LanguageServices.Roslyn
{
    public sealed partial class CSharpVBLanguageService : ILanguageService, IDisposable
    {
        const string NoTargetFrameworkKey = "";

        readonly AdhocWorkspace _workspace;
        // Multi-targeted projects (externals/OpenDevelop/doc/technotes/language-services.md §4 slice 4) get one Roslyn project
        // per TFM slice, so a document that's shared across TFMs has one RoslynDocumentId per
        // TFM here, keyed by TFM (NoTargetFrameworkKey for single-targeted/loose files).
        readonly Dictionary<DocumentId, Dictionary<string, RoslynDocumentId>> _documentVariantsByTfm;
        readonly Dictionary<DocumentId, string> _documentProjectFileNames;
        readonly Dictionary<string, RoslynProjectId> _projectsByLanguage;
        readonly Dictionary<string, RoslynProjectId> _projectsByKey;
        readonly Dictionary<string, LanguageServiceProjectSnapshot> _projectSnapshots = new(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> _loadedProjectSnapshots = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, PersistentSyntaxIndex> _syntaxIndexes = new(StringComparer.Ordinal);
        readonly Dictionary<string, List<string>> _targetFrameworksByProjectFileName;
        readonly Dictionary<string, string> _activeTargetFrameworkByProjectFileName;

        // Projects already re-loaded once by AdoptIntoContainingProject, so a file opened before its
        // project's documents are in the workspace triggers that load exactly once.
        readonly HashSet<string> _adoptedProjectFileNames;
        readonly IAnalyzerAssemblyLoader _analyzerAssemblyLoader = new DirectAnalyzerAssemblyLoader();
        // Serializes access to the dictionaries above (and the variants-check-then-add sequences
        // built on them). LoadProjectDocuments (background project load) and
        // UpsertDocumentAsync (file opened) run concurrently and both add documents; without a
        // lock, a concurrent Dictionary mutation corrupts state and one of the two documents ends
        // up orphaned - doubling every OpenLens reference count (and raising "concurrent update
        // performed on this collection" failures). No await happens while holding this lock.
        readonly object _documentLock = new();
        long _workspaceRevision;

        // Last computed code-action list per document (externals/OpenDevelop/doc/technotes/language-services.md §8), keyed by
        // the opaque CodeActionInfo.Id GetCodeActionsAsync handed out. See
        // CSharpVBLanguageService.CodeActions.cs.

        readonly Func<string, IReadOnlyList<LanguageServiceProjectSnapshot>>? snapshotProvider;

        public CSharpVBLanguageService() : this(null) { }

        public CSharpVBLanguageService(Func<string, IReadOnlyList<LanguageServiceProjectSnapshot>>? snapshotProvider)
        {
            this.snapshotProvider = snapshotProvider;
            _workspace = new AdhocWorkspace(RoslynHostServices.Default);
            _documentVariantsByTfm = new Dictionary<DocumentId, Dictionary<string, RoslynDocumentId>>();
            _documentProjectFileNames = new Dictionary<DocumentId, string>();
            _projectsByLanguage = new Dictionary<string, RoslynProjectId>(StringComparer.OrdinalIgnoreCase);
            _projectsByKey = new Dictionary<string, RoslynProjectId>(StringComparer.OrdinalIgnoreCase);
            _targetFrameworksByProjectFileName = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            _activeTargetFrameworkByProjectFileName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            _adoptedProjectFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Optional, so this service can be constructed outside the IDE.
            //
            // In the out-of-process host there is no SD service locator at all, and subscribing
            // unconditionally made the constructor throw - which killed the child before its
            // handshake and surfaced to the parent only as "the JSON-RPC connection was lost"
            // (doc/technotes/roslyn-host-process.md §3a). The host is told when a solution closes
            // over roslyn/solution/closed instead, so the event is an IDE convenience rather than
            // something this service depends on.
		}


        public void Dispose()
        {
            _codeFixHost?.Dispose();
            _workspace.Dispose();
        }

        public bool ContainsDocument(DocumentId documentId)
        {
            if (documentId is null)
                throw new ArgumentNullException(nameof(documentId));

            lock (_documentLock)
            {
                return ResolveActiveRoslynDocumentId(documentId) != null;
            }
        }

        public long GetWorkspaceRevision() => Interlocked.Read(ref _workspaceRevision);

        void AdvanceWorkspaceRevision() => Interlocked.Increment(ref _workspaceRevision);

        /// <summary>
        /// All TFMs known for a multi-targeted project (empty for a single-targeted project —
        /// there's nothing to pick between, so no UI should be shown).
        /// </summary>
        public IReadOnlyList<string> GetTargetFrameworks(string projectFileName)
        {
            lock (_documentLock)
            {
                return _targetFrameworksByProjectFileName.TryGetValue(projectFileName, out var targetFrameworks) && targetFrameworks.Count > 1
                    ? targetFrameworks.ToArray()
                    : Array.Empty<string>();
            }
        }

        /// <summary>
        /// The TFM slice currently used for completion/diagnostics/etc. for this project's
        /// documents (the "active target framework" a VS-style navigation bar lets you switch).
        /// </summary>
        public string? GetActiveTargetFramework(string projectFileName)
        {
            lock (_documentLock)
            {
                return _activeTargetFrameworkByProjectFileName.TryGetValue(projectFileName, out var targetFramework) ? targetFramework : null;
            }
        }

		/// <summary>
		/// Gets the compilation owned by this host for one evaluated project slice. Consumers that
		/// need an EnC delta must use this rather than reconstructing a second workspace in the IDE:
		/// source generators, unsaved buffers and project references are already represented here.
		/// </summary>
		public async Task<Compilation?> GetProjectCompilationAsync(string projectFileName, string? targetFramework,
			CancellationToken cancellationToken)
		{
			RoslynProjectId? projectId;
			lock (_documentLock)
			{
				var effectiveTargetFramework = targetFramework ?? GetActiveTargetFramework(projectFileName);
				if (!_projectsByKey.TryGetValue(ProjectKey(projectFileName, effectiveTargetFramework), out var id)
					&& !_projectsByKey.TryGetValue(ProjectKey(projectFileName, null), out id))
					return null;
				projectId = id;
			}
			var project = _workspace.CurrentSolution.GetProject(projectId);
			return project is null ? null : await GetAnalysisCompilationAsync(WithBuiltXaml(project), cancellationToken).ConfigureAwait(false);
		}

        public void SetActiveTargetFramework(string projectFileName, string targetFramework)
        {
            if (string.IsNullOrWhiteSpace(projectFileName))
                throw new ArgumentException("A project file name is required.", nameof(projectFileName));
            if (string.IsNullOrWhiteSpace(targetFramework))
                throw new ArgumentException("A target framework is required.", nameof(targetFramework));

            lock (_documentLock)
            {
                _activeTargetFrameworkByProjectFileName[projectFileName] = targetFramework;
            }
        }

        /// <summary>
        /// Targeted add for a single new <c>Compile</c> item (externals/OpenDevelop/doc/technotes/language-services.md §2.1/§4
        /// slice 3) — adds one document to each of the project's already-known TFM slices
        /// (`Workspace.OnDocumentAdded` under the hood via <see cref="AddDocument"/>) instead of
        /// re-snapshotting and diffing the whole project's file list. Assumes the new file is
        /// included under every TFM the project already has projects for — true for the common
        /// case (implicit globbing, no per-TFM `Condition` on the `Compile` item); a project with
        /// genuinely per-TFM-conditional individual file inclusion needs a full reload
        /// (<see cref="LoadProjectsAsync"/>) to pick that up correctly.
        /// No-ops if the project hasn't been loaded yet (nothing to add to).
        /// </summary>
        public async Task AddCompileDocumentAsync(string projectFileName, string fileName, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(projectFileName))
                throw new ArgumentException("A project file name is required.", nameof(projectFileName));
            if (string.IsNullOrWhiteSpace(fileName))
                throw new ArgumentException("A file name is required.", nameof(fileName));

            var documentId = new DocumentId(fileName);
            bool alreadyTracked;
            lock (_documentLock)
            {
                alreadyTracked = _documentVariantsByTfm.ContainsKey(documentId);
            }
            if (alreadyTracked || !File.Exists(fileName))
                return;

            cancellationToken.ThrowIfCancellationRequested();
            var text = await File.ReadAllTextAsync(fileName, cancellationToken);
            var targetFrameworks = GetTargetFrameworks(projectFileName);
            if (targetFrameworks.Count == 0)
            {
                RoslynProjectId? projectId = null;
                lock (_documentLock)
                {
                    projectId = _projectsByKey.TryGetValue(ProjectKey(projectFileName, null), out var id) ? id : null;
                }
                if (projectId is not null)
                    AddDocument(projectId, projectFileName, documentId, text, NoTargetFrameworkKey);
                return;
            }

            foreach (var targetFramework in targetFrameworks)
            {
                RoslynProjectId? projectId = null;
                lock (_documentLock)
                {
                    projectId = _projectsByKey.TryGetValue(ProjectKey(projectFileName, targetFramework), out var id) ? id : null;
                }
                if (projectId is not null)
                    AddDocument(projectId, projectFileName, documentId, text, targetFramework);
            }
        }

        /// <summary>
        /// Targeted removal for a single deleted/excluded <c>Compile</c> item — removes every TFM
        /// variant of this document directly by id, the counterpart to
        /// <see cref="AddCompileDocumentAsync"/>. No-ops if the document isn't tracked.
        /// </summary>
        public void RemoveDocument(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                throw new ArgumentException("A file name is required.", nameof(fileName));

            var documentId = new DocumentId(fileName);
            lock (_documentLock)
            {
                if (!_documentVariantsByTfm.TryGetValue(documentId, out var variants))
                    return;

                foreach (var tfmKey in variants.Keys.ToArray())
                    RemoveDocumentVariant(documentId, tfmKey);
                // A file-based app's project holds that app alone.
                RemoveFileBasedProgramProject(fileName);
            }
        }


        public async Task LoadProjectAsync(LanguageServiceProjectSnapshot projectSnapshot, CancellationToken cancellationToken)
        {
            await LoadProjectsAsync(new[] { projectSnapshot }, cancellationToken);
        }

        public async Task LoadProjectsAsync(IReadOnlyList<LanguageServiceProjectSnapshot> projectSnapshots, CancellationToken cancellationToken)
        {
            if (projectSnapshots is null)
                throw new ArgumentNullException(nameof(projectSnapshots));

            cancellationToken.ThrowIfCancellationRequested();

            AdvanceWorkspaceRevision();

            foreach (var projectSnapshot in projectSnapshots)
            {
                lock (_documentLock)
                {
                    var key = ProjectKey(projectSnapshot.ProjectFileName, projectSnapshot.TargetFramework);
                    _projectSnapshots[key] = projectSnapshot;
                    _loadedProjectSnapshots.Remove(key);
                    EnsureProject(projectSnapshot);
                }
            }

            lock (_documentLock)
            {
                // A previous load may have arrived before its referenced projects. Reconcile
                // every declared edge whenever the graph grows, not only the incoming node.
                foreach (var snapshot in _projectSnapshots.Values)
                    ApplyProjectReferences(snapshot);
            }

            foreach (var projectSnapshot in projectSnapshots)
            {
                LoadProjectDocuments(projectSnapshot, cancellationToken);
                lock (_documentLock)
                {
                    var key = ProjectKey(projectSnapshot.ProjectFileName, projectSnapshot.TargetFramework);
                    if (_projectSnapshots.TryGetValue(key, out var current) && ReferenceEquals(current, projectSnapshot))
                        _loadedProjectSnapshots.Add(key);
                }
            }
        }

        /// <summary>
        /// Drops every project snapshot received from a remote parent. Loose editor buffers are
        /// deliberately retained: they have no solution owner and continue to be useful after a
        /// solution closes. This is the host-side counterpart of the IDE's SolutionClosed event.
        /// </summary>
        public Task CloseSolutionAsync(CancellationToken cancellationToken)
            => CloseSolutionAsync(null, cancellationToken);

        public Task CloseSolutionAsync(string? solutionDirectory, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AdvanceWorkspaceRevision();
            lock (_documentLock)
            {
                // The IDE supplies only a path, not an IProjectService. Preserve unrelated loose
                // editors, but do not retain loose fixture/files owned by the closing solution.
                if (solutionDirectory != null)
                    foreach (var file in _documentProjectFileNames
                        .Where(pair => string.IsNullOrEmpty(pair.Value) && IsUnderDirectory(pair.Key.FileName, solutionDirectory))
                        .Select(pair => pair.Key.FileName).ToArray())
                        RemoveDocument(file);
                var projectIds = _projectsByKey.Values.ToArray();
                var solution = _workspace.CurrentSolution;
                foreach (var projectId in projectIds)
                    solution = solution.RemoveProject(projectId);
                _workspace.TryApplyChanges(solution);

                var projectDocuments = _documentProjectFileNames
                    .Where(pair => !string.IsNullOrEmpty(pair.Value))
                    .Select(pair => pair.Key)
                    .ToArray();
                foreach (var documentId in projectDocuments)
                {
                    _documentVariantsByTfm.Remove(documentId);
                    _documentProjectFileNames.Remove(documentId);
                }
                _projectsByKey.Clear();
                _buildGeneratedDocuments.Clear();
                _openXaml.Clear();
                _projectSnapshots.Clear();
                _loadedProjectSnapshots.Clear();
                _syntaxIndexes.Clear();
                _targetFrameworksByProjectFileName.Clear();
                _activeTargetFrameworkByProjectFileName.Clear();
                _adoptedProjectFileNames.Clear();
            }
            return Task.CompletedTask;
        }

        /// <summary>Reports the readiness of each project currently supplied to this workspace.</summary>
        public WorkspaceStatus GetWorkspaceStatus()
        {
            lock (_documentLock)
            {
                var statuses = _projectSnapshots
                    .GroupBy(pair => pair.Value.ProjectFileName, StringComparer.OrdinalIgnoreCase)
                    .Select(group => new ProjectStatus(
                        group.Key,
                        group.All(pair => IsProjectReady(pair.Key, new HashSet<string>(StringComparer.OrdinalIgnoreCase)))
                            ? DocumentReadiness.Ready
                            : DocumentReadiness.Loading))
                    .ToArray();
                return new WorkspaceStatus(statuses) {
                    SyntaxIndexDiskHits = _syntaxIndexes.Values.Sum(index => index.DiskHits),
                    SyntaxIndexBuilds = _syntaxIndexes.Values.Sum(index => index.Builds)
                };
            }
        }

        void LoadProjectDocuments(LanguageServiceProjectSnapshot projectSnapshot, CancellationToken cancellationToken)
        {
            if (projectSnapshot is null)
                throw new ArgumentNullException(nameof(projectSnapshot));

            cancellationToken.ThrowIfCancellationRequested();

            var projectId = EnsureProject(projectSnapshot);
            var tfmKey = TfmKey(projectSnapshot.TargetFramework);
            RemoveProjectDocumentVariantsMissingFromSnapshot(projectSnapshot, tfmKey);
            var pending = new List<(DocumentId Id, string FileName)>();
            foreach (var fileName in projectSnapshot.DocumentFileNames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var documentId = new DocumentId(fileName);
                // "Already tracked" has to mean "already tracked FOR THIS PROJECT". A file that was
                // opened before its project was loaded has been upserted into the loose ad-hoc
                // project (UpsertDocumentAsync passes an empty project file name), and a bare
                // is-it-registered check treats that as done - stranding the file in a different
                // Roslyn project from the rest of its own project forever. Nothing later moves it,
                // because this is the only code path that would: every subsequent load skips it
                // again. Cross-file symbol work then silently finds nothing, since the reference
                // and the declaration live in unrelated projects with no compilation in common -
                // which is exactly why go-to-definition/find-references only appeared to work when
                // every file involved happened to be open before the first request.
                bool alreadyTrackedForThisProject;
                bool trackedForAnotherProject;
                bool trackedAsLooseFile;
                lock (_documentLock)
                {
                    var hasAnyVariant = _documentVariantsByTfm.TryGetValue(documentId, out var variants);
                    var hasVariant = hasAnyVariant && variants is not null && variants.ContainsKey(tfmKey);
                    _documentProjectFileNames.TryGetValue(documentId, out var registeredProjectFileName);
                    alreadyTrackedForThisProject = hasVariant
                        && string.Equals(registeredProjectFileName ?? string.Empty, projectSnapshot.ProjectFileName ?? string.Empty, StringComparison.OrdinalIgnoreCase);
                    trackedForAnotherProject = hasVariant && !alreadyTrackedForThisProject;
                    // The loose variant is keyed by TFM just like the project ones, and
                    // UpsertDocumentAsync registers it under the NO-target-framework key. So for a
                    // project WITH a target framework, tfmKey is e.g. "net10.0" and the checks above
                    // never even see the loose variant: hasVariant is false, so it is neither
                    // treated as done nor removed, and AddDocument then adds the project-backed
                    // variant ALONGSIDE it. Active-document resolution then returned the first
                    // and the loose one was inserted first, so every lookup kept resolving to the
                    // stranded ad-hoc copy - reported as projectFile=null by
                    // od.language-workspace.status while trackedProjectCount showed a fully loaded
                    // workspace, and observed as OpenLens rendering "0 references" for symbols with
                    // real callers.
                    trackedAsLooseFile = hasAnyVariant && string.IsNullOrEmpty(registeredProjectFileName);
                }
                if (alreadyTrackedForThisProject)
                    continue;
                // Re-register under the real project. Removing what is already there first is what
                // makes AddDocument create a project-backed document instead of updating the stale
                // one: its "does it already exist" probe is scoped to the target projectId, so the
                // old copy would otherwise be left behind as a duplicate of the same file.
                if (trackedAsLooseFile)
                {
                    // Every variant, whatever key it used - see the note above on why the loose one
                    // is invisible to the tfmKey-scoped check. RemoveDocument takes _documentLock
                    // itself, hence outside the lock above.
                    RemoveDocument(fileName);
                }
                else if (trackedForAnotherProject)
                {
                    RemoveDocumentVariant(documentId, tfmKey);
                }

                pending.Add((documentId, fileName));
            }

            // Add each document with a loader that reads the file when Roslyn first needs it - through
            // AdhocWorkspace.AddDocument, not TryApplyChanges, which reads every added document's
            // text right away to hand it to ApplyDocumentAdded. Reading every file up front cost ~4.4 ms a file
            // even in parallel on a machine with on-access malware scanning - 16.7 s of the 20.9 s
            // OpenDevelop.Mvp's 3,800 documents took to push (doc/technotes/fast-mode.md).

            lock (_documentLock)
            {

                var solution = _workspace.CurrentSolution;
                var added = new List<(DocumentId Id, RoslynDocumentId RoslynId)>();
                var newDocuments = new List<DocumentInfo>();
                for (int i = 0; i < pending.Count; i++)
                {
                    var (documentId, fileName) = pending[i];
                    var loader = new FileTextLoader(fileName, defaultEncoding: null);
                    // Idempotent like AddDocumentCore: a file already in this project gets the text.
                    var existing = solution.GetDocumentIdsWithFilePath(fileName).FirstOrDefault(id => id.ProjectId == projectId);
                    if (existing != null)
                    {
                        solution = solution.WithDocumentTextLoader(existing, loader, PreservationMode.PreserveValue);
                        added.Add((documentId, existing));
                        continue;
                    }
                    var roslynId = RoslynDocumentId.CreateNewId(projectId, fileName + "|" + tfmKey);
                    newDocuments.Add(DocumentInfo.Create(roslynId, Path.GetFileName(fileName), filePath: fileName, loader: loader));
                    added.Add((documentId, roslynId));
                }
                if (solution != _workspace.CurrentSolution)
                    _workspace.TryApplyChanges(solution); // only text-loader changes of existing documents
                foreach (var info in newDocuments)
                    _workspace.AddDocument(info);
                foreach (var (documentId, roslynId) in added)
                {
                    if (!_documentVariantsByTfm.TryGetValue(documentId, out var variants))
                    {
                        variants = new Dictionary<string, RoslynDocumentId>();
                        _documentVariantsByTfm[documentId] = variants;
                    }
                    variants[tfmKey] = roslynId;
                    _documentProjectFileNames[documentId] = projectSnapshot.ProjectFileName ?? string.Empty;
                }
                // Last, so a type's first declaration is the user's file and not the generated half.
                SyncBuildGeneratedDocuments(projectId, projectSnapshot);
            }
        }

        // The documents read from LanguageServiceProjectSnapshot.GeneratedFileNames, by path, per project.
        readonly Dictionary<RoslynProjectId, Dictionary<string, RoslynDocumentId>> _buildGeneratedDocuments = new();

        /// <summary>
        /// Makes the project's build-generated documents (WPF's MainWindow.g.cs) match the files on disk now. Every
        /// build can rewrite them under the same path, so their text is read again on each call; a file that does not
        /// exist (no build yet, or a clean) has no document, unless its XAML is there. Callers hold _documentLock.
        /// </summary>
        void SyncBuildGeneratedDocuments(RoslynProjectId projectId, LanguageServiceProjectSnapshot projectSnapshot)
        {
            var solution = _workspace.CurrentSolution;
            if (!solution.ContainsProject(projectId))
                return;
            var own = new HashSet<string>(projectSnapshot.DocumentFileNames, StringComparer.OrdinalIgnoreCase);
            var wanted = new HashSet<string>(projectSnapshot.GeneratedFileNames.Where(path => !own.Contains(path)), StringComparer.OrdinalIgnoreCase);
            _buildGeneratedDocuments.TryGetValue(projectId, out var previous);
            var current = new Dictionary<string, RoslynDocumentId>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in wanted)
            {
                RoslynDocumentId? id = null;
                var document = previous is not null && previous.TryGetValue(path, out id) ? solution.GetDocument(id) : null;
                SourceText text;
                try
                {
                    if (ReadGeneratedCode(path, projectSnapshot) is not { } code)
                        continue;
                    text = SourceText.From(code, Encoding.UTF8);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A build is writing it: keep what is known until the push that follows the build.
                    if (document is not null)
                        current[path] = document.Id;
                    continue;
                }
                if (document is null)
                {
                    id = RoslynDocumentId.CreateNewId(projectId, path);
                    solution = solution.AddDocument(DocumentInfo.Create(id, Path.GetFileName(path), filePath: path, isGenerated: true,
                        loader: TextLoader.From(TextAndVersion.Create(text, VersionStamp.Create()))));
                }
                else if (!document.TryGetText(out var known) || !known.ContentEquals(text))
                    solution = solution.WithDocumentText(document.Id, text);
                current[path] = id!;
            }
            if (previous is not null)
                foreach (var (path, id) in previous)
                    if (!current.ContainsKey(path) && solution.ContainsDocument(id))
                        solution = solution.RemoveDocument(id);
            if (current.Count == 0)
                _buildGeneratedDocuments.Remove(projectId);
            else
                _buildGeneratedDocuments[projectId] = current;
            if (solution != _workspace.CurrentSolution)
                _workspace.TryApplyChanges(solution);
        }

        /// <summary>
        /// Reads a project's build-generated documents again. A launch captures its Hot Reload baseline right after
        /// a build, possibly before the push that follows the build; compared with stale generated code, the first
        /// edit would produce a delta for changes the running module already holds. The same goes for a Razor project's
        /// files and the options the build wrote for their generator.
        /// </summary>
        public void RefreshBuildGeneratedDocuments(string projectFileName, string? targetFramework)
        {
            lock (_documentLock)
            {
                var key = ProjectKey(projectFileName, targetFramework ?? GetActiveTargetFramework(projectFileName));
                if (!_projectsByKey.ContainsKey(key))
                    key = ProjectKey(projectFileName, null);
                if (_projectsByKey.TryGetValue(key, out var projectId) && _projectSnapshots.TryGetValue(key, out var snapshot))
                {
                    SyncAdditionalDocuments(projectId, snapshot.AdditionalFileNames);
                    SyncEditorConfigDocuments(projectId, snapshot);
                    SyncBuildGeneratedDocuments(projectId, snapshot);
                }
            }
        }

        bool IsBuildGenerated(RoslynDocumentId? documentId)
        {
            if (documentId is null)
                return false;
            lock (_documentLock)
                return _buildGeneratedDocuments.TryGetValue(documentId.ProjectId, out var documents) && documents.ContainsValue(documentId);
        }

        public Task UpsertDocumentAsync(DocumentId documentId, string text, CancellationToken cancellationToken)
        {
            if (documentId is null)
                throw new ArgumentNullException(nameof(documentId));
            if (text is null)
                throw new ArgumentNullException(nameof(text));

            // Editor buffers belong to a file; every framework slice sees the same text.
            documentId = new DocumentId(documentId.FileName);

            cancellationToken.ThrowIfCancellationRequested();
            if (IsXaml(documentId.FileName))
            {
                UpsertXaml(documentId.FileName, text);
                return Task.CompletedTask;
            }
			// EnC emits a PDB delta, which requires an encoding on changed source text.
			var sourceText = SourceText.From(text, Encoding.UTF8);
            bool hasVariants;
            lock (_documentLock)
            {
                if (RemoveReclassifiedLooseDocument(documentId, text))
                    AdvanceWorkspaceRevision();
                hasVariants = _documentVariantsByTfm.TryGetValue(documentId, out var variants) && variants.Count > 0;
                if (hasVariants)
                {
                    // Multiple editor features ask to synchronize the same settled buffer (for
                    // example, code actions and the NuGet missing-package provider). Applying an
                    // identical SourceText invalidates Roslyn's caches and advances the workspace
                    // revision even though there is no edit, so leave every TFM slice alone.
                    bool alreadyCurrent = variants!.Values.All(roslynDocumentId => {
                        var document = _workspace.CurrentSolution.GetDocument(roslynDocumentId);
                        if (document == null)
                            return false;
                        var currentText = document.GetTextAsync(CancellationToken.None);
                        return currentText.IsCompletedSuccessfully && currentText.Result.ContentEquals(sourceText);
                    });
                    if (alreadyCurrent)
                        return Task.CompletedTask;

                    AdvanceWorkspaceRevision();
                    // Every TFM slice shares the same buffer — keep them all in sync so whichever
                    // one becomes active later reflects the latest edit, not a stale snapshot.
                    foreach (var roslynDocumentId in variants.Values)
                    {
                        _workspace.TryApplyChanges(_workspace.CurrentSolution.WithDocumentText(roslynDocumentId, sourceText));
                    }
                }
            }

            if (hasVariants)
                return Task.CompletedTask;

            AdvanceWorkspaceRevision();

            // Refuse what this service cannot compile. Loose documents all share ONE ad-hoc project
            // per language, so a single unparsable document poisons the compilation for every other
            // loose file in it - and the failure is invisible, because Roslyn still answers, just
            // with nothing. Measured in the integration suite: the shared "OpenDevelop C#" project
            // had collected Calc.fs/CalcService.fs (F# parsed as C# -> CS1003) alongside the real
            // fixture, and OpenLens then rendered "0 references" for symbols with obvious callers.
            if (!CanHostLooseDocument(documentId.FileName))
                return Task.CompletedTask;

            RoslynProjectId projectId;
            lock (_documentLock)
                projectId = IsFileBasedProgram(documentId.FileName, text)
                    ? EnsureFileBasedProgramProject(documentId.FileName)
                    : EnsureLooseProject(GetLanguage(documentId.FileName), documentId.FileName);
            AddDocument(projectId, string.Empty, documentId, text, NoTargetFrameworkKey);
            AdoptIntoContainingProject(documentId);
            return Task.CompletedTask;
        }

        /// <summary>
        /// If the file just registered as loose actually belongs to a project, load that project in
        /// the background so the document is re-registered where it belongs (see the
        /// trackedAsLooseFile branch in LoadProjectDocuments, which replaces the loose copy
        /// rather than duplicating it).
        ///
        /// Without this, a file opened at a moment when its project's documents are NOT in the
        /// workspace stays loose forever: nothing else re-triggers a load, and a caller asking the
        /// project service to "ensure the solution is open" gets a no-op when it already is. The
        /// documents can be absent while the solution is open because OnSolutionClosed evicts them
        /// when the solution is closed, and the integration suite opens and closes the same shared
        /// fixture solution from several tests. Symptom: cross-file symbol work silently found
        /// nothing (OpenLens showing "0 references") for a file whose own compilation was clean.
        ///
        /// Deliberately fire-and-forget: UpsertDocumentAsync is called synchronously from UI-thread
        /// code paths (CodeEditorView, snippets, context actions) with GetAwaiter().GetResult(), so
        /// awaiting a load here would block the thread the continuation needs and deadlock. The
        /// loose registration above already makes the editor usable immediately; this only upgrades
        /// it.
        /// </summary>
        void AdoptIntoContainingProject(DocumentId documentId)
        {
            var snapshots = snapshotProvider?.Invoke(documentId.FileName);
            if (snapshots == null || snapshots.Count == 0) return;
            lock (_documentLock)
                if (!_adoptedProjectFileNames.Add(snapshots[0].ProjectFileName)) return;
            _ = Task.Run(async () => {
                try { await LoadProjectsAsync(snapshots, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Roslyn project adoption failed: " + ex.Message); }
            });

        }

        public Task<CompletionResult> GetCompletionsAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
            => GetCompletionsAsync(documentId, offset, null, cancellationToken);

        /// <summary>A letter or a dot asks as Ctrl+Space does; after another typed character Roslyn decides whether a list opens.</summary>
        async Task<CompletionResult> GetCompletionsAsync(DocumentId documentId, int offset, char? typedCharacter, CancellationToken cancellationToken)
        {
            using var interaction = _interactive.Enter();
            var document = await GetOrLoadDocumentAsync(documentId, cancellationToken);
            // Another feature can have handed over a shorter text since, such as the one without the characters typed last.
            if (document is null || offset > (await document.GetTextAsync(cancellationToken)).Length)
                return CompletionResult.Empty;

            var completionService = CompletionService.GetService(document);
            if (completionService is null)
                return CompletionResult.Empty;

            if (typedCharacter is { } letter && char.IsLetter(letter) && await IsInNumberAsync(document, offset, cancellationToken))
                return CompletionResult.Empty;

            var trigger = typedCharacter is { } typed && !char.IsLetter(typed) && typed is not ('_' or '.') ? CompletionTrigger.CreateInsertionTrigger(typed) : CompletionTrigger.Invoke;
            var completions = await completionService.GetCompletionsAsync(document, offset, trigger, cancellationToken: cancellationToken);
            if (completions is null)
            {
                var resourceItems = new List<CompletionItem>();
                await AddResourceKeyCompletionsAsync(document, offset, resourceItems, cancellationToken);
                return new CompletionResult(resourceItems, null);
            }

            var items = new List<CompletionItem>(completions.ItemsList.Count);
            var details = await CompletionSymbolDetails.CreateAsync(document, completions.Span.Start, completions.ItemsList, cancellationToken);
            int listId = RememberCompletions(document, completions.ItemsList);
            foreach (var item in completions.ItemsList)
            {
                items.Add(ConvertCompletionItem(item, $"{listId}:{items.Count}", completions.Rules.DefaultCommitCharacters, details));
            }

            await AddResourceKeyCompletionsAsync(document, offset, items, cancellationToken);

            return new CompletionResult(items, await ConvertSpanAsync(document, completions.Span, cancellationToken))
            {
                CommitCharacters = string.Concat(completions.Rules.DefaultCommitCharacters),
                IsSuggestion = completions.SuggestionModeItem is not null,
                EnterMakesNewLine = document.Project.Language == LanguageNames.VisualBasic,
            };
        }

        /// <summary>Whether the letter before <paramref name="offset"/> belongs to a number, as in 10L, 1e5 and &amp;HFF. Roslyn offers names there in VB.</summary>
        static async Task<bool> IsInNumberAsync(Document document, int offset, CancellationToken cancellationToken)
        {
            if (offset <= 0 || await document.GetSyntaxRootAsync(cancellationToken) is not { } root)
                return false;
            var token = root.FindToken(offset - 1);
            // "1e" is no number yet, but a number and a name without a space.
            return IsNumber(token) || token.GetPreviousToken() is var previous && previous.Span.End == token.SpanStart && IsNumber(previous);

            static bool IsNumber(SyntaxToken token) => token.Value is int or uint or long or ulong or short or ushort or float or double or decimal;
        }

        /// <summary>
        /// Appends .resx-key completion items when the cursor is inside the key-string-literal
        /// argument of a BCL-style resource-access call (X.GetString/GetObject/GetStream("|"),
        /// X.ApplyResources(_, "|"), X("|")/X["|"]) - the code-completion piece of OpenDevelop's
        /// Hornung.ResourceToolkit. Shared by both C# and VB documents via
        /// ResourceReferenceResolver's language dispatch (document.Project.Language already
        /// distinguishes them for everything else in this class).
        /// ICSharpCode.Core.ResourceService.GetString("|") is intentionally not offered here -
        /// IResourceService has no "list all registered keys" API to complete against.
        /// </summary>
        static async Task AddResourceKeyCompletionsAsync(Document document, int offset, List<CompletionItem> items, CancellationToken cancellationToken)
        {
            var text = await document.GetTextAsync(cancellationToken);
            var reference = ResourceReferenceResolver.FindResourceKeyAtCursor(document.Project.Language, text.ToString(), offset);
            if (reference?.Kind != ResourceReferenceResolver.ResourceReferenceKind.BclResourceManager)
                return;

            // Prefer the real project's directory; fall back to the document's own directory for
            // loose/ad-hoc single-file "projects" (UpsertDocumentAsync's EnsureProject bootstrap
            // path for a file never added via AddCompileDocumentAsync has no FilePath at all).
            var projectFilePath = document.Project.FilePath;
            var projectDirectory = string.IsNullOrEmpty(projectFilePath) ? null : Path.GetDirectoryName(projectFilePath);
            if (string.IsNullOrEmpty(projectDirectory))
                projectDirectory = Path.GetDirectoryName(document.FilePath);
            if (string.IsNullOrEmpty(projectDirectory) || !Directory.Exists(projectDirectory))
                return;

            foreach (var resxFile in Directory.EnumerateFiles(projectDirectory, "*.resx", SearchOption.AllDirectories))
            {
                IReadOnlyList<LeXtudio.OpenDevelop.ResourceFiles.ResourceEntry> entries;
                try
                {
                    entries = LeXtudio.OpenDevelop.ResourceFiles.ResourceFileReader.Read(resxFile);
                }
                catch
                {
                    continue;
                }

                foreach (var entry in entries)
                {
                    if (entry.IsEditable && entry.Type.Equals("string", StringComparison.OrdinalIgnoreCase))
                    {
                        items.Add(new CompletionItem(entry.Name, entry.Name, entry.Value, glyph: "Resource"));
                    }
                }
            }
        }

        public async Task<QuickInfo?> GetQuickInfoAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
        {
            var document = await GetOrLoadDocumentAsync(documentId, cancellationToken);
            if (document is null)
                return null;

            var quickInfoService = QuickInfoService.GetService(document);
            if (quickInfoService is null)
                return null;

            var info = await quickInfoService.GetQuickInfoAsync(document, offset, cancellationToken);
            if (info is null)
                return null;

            var text = string.Join(Environment.NewLine, info.Sections.Select(section => section.Text));
            var sections = info.Sections
                .Select(section => new QuickInfoSection(section.Kind, section.TaggedParts.Select(part => new QuickInfoPart(part.Tag, part.Text)).ToArray()))
                .ToArray();
            return string.IsNullOrWhiteSpace(text)
                ? null
                : new QuickInfo(text, await ConvertSpanAsync(document, info.Span, cancellationToken), sections);
        }

        public async Task<IReadOnlyList<LanguageDiagnostic>> GetDiagnosticsAsync(DocumentId documentId, CancellationToken cancellationToken)
        {
            // The errors come first, the counts of the lenses after them.
            using var interaction = _interactive.Enter();
            var document = await GetOrLoadDocumentAsync(documentId, cancellationToken);
            if (document is null)
                return Array.Empty<LanguageDiagnostic>();

            var diagnostics = await ComputeRoslynDiagnosticsAsync(document, cancellationToken);
            // Roslyn loads only analyzer assemblies that hold analyzers, and an assembly of fixers (Roslynator's code fixes, StyleCop's) holds
            // none, so reading the project's providers here is what loads those and records a clash; the result is cached per assembly.
            GetProjectAnalyzerProviders(document.Project);
            return diagnostics.Select(ConvertDiagnostic).Concat(AnalyzerLoadFailureDiagnostics(document.Project)).ToArray();
        }

        /// <summary>
        /// Symbol-kind classifications for the four groups doc/technotes/csharp-vb-binding.md §8.4/§14
        /// call out for phase 1 (ReferenceTypes/ValueTypes/MethodCall/FieldAccess) - everything
        /// Roslyn's classifier also reports for keywords/strings/comments/numbers/operators/
        /// punctuation/plain identifiers is intentionally left unmapped and dropped, since AvalonEdit's
        /// own .xshd lexical highlighter already colors those and this must not double-paint them.
        /// </summary>
        public async Task<IReadOnlyList<SemanticToken>> GetSemanticTokensAsync(DocumentId documentId, CancellationToken cancellationToken)
        {
            var document = await GetOrLoadDocumentAsync(documentId, cancellationToken);
            if (document is null)
                return Array.Empty<SemanticToken>();

            var text = await document.GetTextAsync(cancellationToken);
            var classifiedSpans = await Microsoft.CodeAnalysis.Classification.Classifier.GetClassifiedSpansAsync(
                document, new RoslynTextSpan(0, text.Length), cancellationToken);

            var tokens = new List<SemanticToken>();
            foreach (var classifiedSpan in classifiedSpans)
            {
                var type = ConvertClassificationType(classifiedSpan.ClassificationType);
                if (type is null)
                    continue;
                tokens.Add(new SemanticToken(ConvertLineSpan(text.Lines.GetLinePositionSpan(classifiedSpan.TextSpan)), type));
            }
            return tokens;
        }

        /// <summary>
        /// The semantic token type of a Roslyn classification: the LSP name where LSP has one (class, method, parameter...),
        /// otherwise a C# one (delegate, extensionMethod, constant, label, excludedCode). Keywords, strings, comments and the other
        /// lexical classifications stay with TextMate and give null.
        /// </summary>
        internal static string? ConvertClassificationType(string roslynClassificationType)
        {
            switch (roslynClassificationType)
            {
                case Microsoft.CodeAnalysis.Classification.ClassificationTypeNames.ClassName:
                case Microsoft.CodeAnalysis.Classification.ClassificationTypeNames.RecordClassName:
                    return "class";
                case Microsoft.CodeAnalysis.Classification.ClassificationTypeNames.ModuleName:
                    return "module";
                case Microsoft.CodeAnalysis.Classification.ClassificationTypeNames.InterfaceName:
                    return "interface";
                case Microsoft.CodeAnalysis.Classification.ClassificationTypeNames.DelegateName:
                    return "delegate";
                case Microsoft.CodeAnalysis.Classification.ClassificationTypeNames.StructName:
                case Microsoft.CodeAnalysis.Classification.ClassificationTypeNames.RecordStructName:
                    return "struct";
                case Microsoft.CodeAnalysis.Classification.ClassificationTypeNames.EnumName:
                    return "enum";
                case Microsoft.CodeAnalysis.Classification.ClassificationTypeNames.TypeParameterName:
                    return "typeParameter";
                case Microsoft.CodeAnalysis.Classification.ClassificationTypeNames.NamespaceName:
                    return "namespace";
                case Microsoft.CodeAnalysis.Classification.ClassificationTypeNames.MethodName:
                    return "method";
                case Microsoft.CodeAnalysis.Classification.ClassificationTypeNames.ExtensionMethodName:
                    return "extensionMethod";
                case Microsoft.CodeAnalysis.Classification.ClassificationTypeNames.PropertyName:
                    return "property";
                case Microsoft.CodeAnalysis.Classification.ClassificationTypeNames.FieldName:
                    return "field";
                case Microsoft.CodeAnalysis.Classification.ClassificationTypeNames.EventName:
                    return "event";
                case Microsoft.CodeAnalysis.Classification.ClassificationTypeNames.EnumMemberName:
                    return "enumMember";
                case Microsoft.CodeAnalysis.Classification.ClassificationTypeNames.ConstantName:
                    return "constant";
                case Microsoft.CodeAnalysis.Classification.ClassificationTypeNames.ParameterName:
                    return "parameter";
                case Microsoft.CodeAnalysis.Classification.ClassificationTypeNames.LocalName:
                    return "variable";
                case Microsoft.CodeAnalysis.Classification.ClassificationTypeNames.LabelName:
                    return "label";
                // Lexical, but only the compiler knows which branch of an #if is off.
                case Microsoft.CodeAnalysis.Classification.ClassificationTypeNames.ExcludedCode:
                    return "excludedCode";
                default:
                    return null;
            }
        }

        /// <summary>
        /// Compiler + analyzer diagnostics for <paramref name="document"/>, as raw Roslyn
        /// <see cref="RoslynDiagnostic"/>s rather than our <see cref="LanguageDiagnostic"/> DTO —
        /// shared by <see cref="GetDiagnosticsAsync"/> and <see cref="GetCodeActionsAsync"/>
        /// (externals/OpenDevelop/doc/technotes/language-services.md §8.3), which needs the raw diagnostics to match against
        /// each <c>CodeFixProvider.FixableDiagnosticIds</c>.
        /// </summary>
        async Task<ImmutableArray<RoslynDiagnostic>> ComputeRoslynDiagnosticsAsync(Document document, CancellationToken cancellationToken)
        {
            var compilation = await GetAnalysisCompilationAsync(document.Project, cancellationToken);
            var syntaxTree = await document.GetSyntaxTreeAsync(cancellationToken);
            if (compilation is null || syntaxTree is null)
                return ImmutableArray<RoslynDiagnostic>.Empty;

            var analyzers = document.Project.AnalyzerReferences
                .SelectMany(reference => reference.GetAnalyzers(document.Project.Language))
                .ToImmutableArray();

            // Compiler-only diagnostics is the common (no third-party analyzer) case — cheaper
            // than always going through CompilationWithAnalyzers.
            var diagnostics = analyzers.IsEmpty
                ? compilation.GetDiagnostics(cancellationToken)
                : (IReadOnlyList<RoslynDiagnostic>)await compilation
                    .WithAnalyzers(analyzers, document.Project.AnalyzerOptions)
                    .GetAllDiagnosticsAsync(cancellationToken);

            return diagnostics
                .Where(diagnostic => diagnostic.Location.SourceTree == syntaxTree || diagnostic.Location == Location.None)
                .ToImmutableArray();
        }

        public async Task<IReadOnlyList<NavigationTarget>> GoToDefinitionAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
        {
            var document = await GetOrLoadDocumentAsync(documentId, cancellationToken);
            if (document is null)
                return Array.Empty<NavigationTarget>();

            var sourceText = await document.GetTextAsync(cancellationToken);
            if (offset < 0 || offset > sourceText.Length)
                return Array.Empty<NavigationTarget>();

            var semanticModel = await document.GetSemanticModelAsync(cancellationToken);
            if (semanticModel is null)
                return Array.Empty<NavigationTarget>();

            var symbol = await SymbolFinder.FindSymbolAtPositionAsync(semanticModel, offset, _workspace, cancellationToken);
            if (symbol is null)
                return Array.Empty<NavigationTarget>();

            var sourceSymbol = await SymbolFinder.FindSourceDefinitionAsync(symbol, document.Project.Solution, cancellationToken)
                ?? symbol;

            var locations = sourceSymbol.Locations
                .Where(location => location.IsInSource && location.SourceTree is not null)
                .ToArray();
            // A window's class is also declared in the .g.cs its XAML generates: go there only for what no user file declares.
            var written = locations.Where(location => !IsBuildGenerated(document.Project.Solution.GetDocumentId(location.SourceTree)) && RazorFileOf(location) is null).ToArray();
            return (written.Length > 0 ? written : locations)
                .Select(ConvertLocationToNavigationTarget)
                .Where(target => !string.IsNullOrEmpty(target.FileName))
                .ToArray();
        }

        public async Task<SymbolReferencesResult?> FindReferencesAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
        {
            var document = await GetOrLoadDocumentAsync(documentId, cancellationToken);
            if (document is null)
                return null;

            var sourceText = await document.GetTextAsync(cancellationToken);
            if (offset < 0 || offset > sourceText.Length)
                return null;

            var semanticModel = await document.GetSemanticModelAsync(cancellationToken);
            if (semanticModel is null)
                return null;

            var symbol = await SymbolFinder.FindSymbolAtPositionAsync(semanticModel, offset, _workspace, cancellationToken);
            if (symbol is null)
                return null;

            var referencedSymbols = await FindReferencesInSolutionAsync(symbol, document.Project.Solution, cancellationToken);
            var references = referencedSymbols
                .SelectMany(result => result.Locations)
                .Where(reference => reference.Location.IsInSource && reference.Location.SourceTree is not null)
                .Select(reference => ConvertLocationToNavigationTarget(reference.Location))
                .Where(target => !string.IsNullOrEmpty(target.FileName))
                // A type used via 'new' shows up as both the NamedType reference and the implicit
                // .ctor reference at the same location; a duplicate workspace document (see
                // AddDocument) doubles it again. The lens count must be unique locations, like
                // Visual Studio's CodeLens - not ReferencedSymbol entries.
                .DistinctBy(target => (target.FileName, target.Span))
                .ToArray();
            return new SymbolReferencesResult(symbol.Name, references);
        }

        public Task<IReadOnlyList<TextEdit>> FormatAsync(DocumentId documentId, TextSpan? span, CancellationToken cancellationToken)
            => FormatAsync(documentId, span, null, cancellationToken);

        public async Task<IReadOnlyList<TextEdit>> FormatAsync(DocumentId documentId, TextSpan? span, TypingOptions? editor, CancellationToken cancellationToken)
        {
            var document = await GetOrLoadDocumentAsync(documentId, cancellationToken);
            if (document is null)
                return Array.Empty<TextEdit>();

            var sourceText = await document.GetTextAsync(cancellationToken);
            var options = await GetFormattingOptionsAsync(document, sourceText, editor, cancellationToken);
            var formattedDocument = span is null
                ? await Formatter.FormatAsync(document, options, cancellationToken)
                : await Formatter.FormatAsync(document, ToRoslynSpan(sourceText, span.Value), options, cancellationToken);
            var formattedText = await formattedDocument.GetTextAsync(cancellationToken);

            return formattedText.GetTextChanges(sourceText)
                .Select(change => ConvertTextChange(sourceText, change))
                .ToArray();
        }

        public async Task<IReadOnlyList<DocumentOutlineNode>> GetDocumentOutlineAsync(DocumentId documentId, CancellationToken cancellationToken)
        {
            var document = await GetOrLoadDocumentAsync(documentId, cancellationToken);
            if (document is null)
                return Array.Empty<DocumentOutlineNode>();

            var compilation = await document.Project.GetCompilationAsync(cancellationToken);
            var syntaxTree = await document.GetSyntaxTreeAsync(cancellationToken);
            if (compilation is null || syntaxTree is null)
                return Array.Empty<DocumentOutlineNode>();

            var types = new List<DocumentOutlineNode>();
            CollectTypes(compilation.GlobalNamespace, syntaxTree, types);
            return types.OrderBy(type => type.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        public async Task<SymbolHierarchyResult?> GetBaseSymbolsAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
        {
            var symbol = await FindSymbolAsync(documentId, offset, cancellationToken);
            if (symbol is null)
                return null;

            var nodes = new List<SymbolNavigationNode>();
            if (symbol is INamedTypeSymbol type)
            {
                for (var baseType = type.BaseType; baseType is not null; baseType = baseType.BaseType)
                    AddNavigationNode(nodes, baseType);
                foreach (var interfaceType in type.AllInterfaces)
                    AddNavigationNode(nodes, interfaceType);
            }
            else
            {
                for (var current = symbol; current is not null; current = GetBaseMember(current))
                {
                    var baseMember = GetBaseMember(current);
                    if (baseMember is null)
                        break;
                    AddNavigationNode(nodes, baseMember);
                }
            }
            return new SymbolHierarchyResult(FormatHierarchyName(symbol), nodes);
        }

        public async Task<SymbolHierarchyResult?> GetDerivedSymbolsAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
        {
            var symbol = await FindSymbolAsync(documentId, offset, cancellationToken);
            if (symbol is null)
                return null;

            if (symbol is INamedTypeSymbol type)
            {
                var derived = (type.TypeKind == TypeKind.Interface
                    ? await SymbolFinder.FindImplementationsAsync(type, _workspace.CurrentSolution, cancellationToken: cancellationToken)
                    : await SymbolFinder.FindDerivedClassesAsync(type, _workspace.CurrentSolution, cancellationToken: cancellationToken))
                    .OfType<INamedTypeSymbol>().ToList();
                return new SymbolHierarchyResult(FormatHierarchyName(type), BuildDerivedTypeNodes(type, derived));
            }

            if (symbol is IMethodSymbol or IPropertySymbol or IEventSymbol)
            {
                var overrides = await SymbolFinder.FindOverridesAsync(symbol, _workspace.CurrentSolution, cancellationToken: cancellationToken);
                var nodes = new List<SymbolNavigationNode>();
                foreach (var item in overrides)
                    AddNavigationNode(nodes, item);
                return new SymbolHierarchyResult(FormatHierarchyName(symbol), nodes);
            }

            return null;
        }

        async Task<ISymbol?> FindSymbolAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
        {
            var document = await GetOrLoadDocumentAsync(documentId, cancellationToken);
            if (document is null)
                return null;
            var model = await document.GetSemanticModelAsync(cancellationToken);
            return model is null ? null : await SymbolFinder.FindSymbolAtPositionAsync(model, offset, _workspace, cancellationToken);
        }

        static IReadOnlyList<SymbolNavigationNode> BuildDerivedTypeNodes(INamedTypeSymbol parent, List<INamedTypeSymbol> allDerived)
        {
            var nodes = new List<SymbolNavigationNode>();
            foreach (var child in allDerived.Where(candidate =>
                SymbolEqualityComparer.Default.Equals(candidate.BaseType, parent)
                || candidate.Interfaces.Contains(parent, SymbolEqualityComparer.Default)))
            {
                AddNavigationNode(nodes, child, BuildDerivedTypeNodes(child, allDerived));
            }
            return nodes;
        }

        static void AddNavigationNode(List<SymbolNavigationNode> nodes, ISymbol symbol, IReadOnlyList<SymbolNavigationNode>? children = null)
        {
            var location = symbol.Locations.FirstOrDefault(candidate => candidate.IsInSource && RazorFileOf(candidate) != "");
            if (location is null)
                return;
            nodes.Add(new SymbolNavigationNode(
                FormatHierarchyName(symbol), symbol.Kind.ToString(), ConvertLocationToNavigationTarget(location), children,
                symbol.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() : null));
        }

        static string FormatHierarchyName(ISymbol symbol) => symbol.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

        static readonly SymbolDisplayFormat HelpKeywordFormat = new(
            typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces);

        public async Task<string?> GetHelpKeywordAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
        {
            var symbol = await FindSymbolAsync(documentId, offset, cancellationToken);
            if (symbol is null)
                return null;
            if (symbol is IFieldSymbol { ContainingType.TypeKind: TypeKind.Enum } enumField)
                symbol = enumField.ContainingType;
            return symbol.ToDisplayString(HelpKeywordFormat);
        }

        public async Task<MetadataSymbol?> GetMetadataSymbolAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
        {
            var document = await GetOrLoadDocumentAsync(documentId, cancellationToken);
            if (document is null || offset < 0 || offset > (await document.GetTextAsync(cancellationToken)).Length
                || await document.GetSemanticModelAsync(cancellationToken) is not { } model)
                return null;
            var symbol = await SymbolFinder.FindSymbolAtPositionAsync(model, offset, _workspace, cancellationToken);
            if (symbol is IAliasSymbol alias)
                symbol = alias.Target;
            if (symbol is IMethodSymbol { ReducedFrom: { } extensionMethod })
                symbol = extensionMethod;
            symbol = symbol?.OriginalDefinition;
            if (symbol is not (INamedTypeSymbol or IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol) || symbol.Locations.Any(location => location.IsInSource)
                || symbol.ContainingAssembly is not { } assembly
                || model.Compilation.GetMetadataReference(assembly) is not PortableExecutableReference { FilePath: { Length: > 0 } file })
                return null;
            return symbol.GetDocumentationCommentId() is { } id ? new MetadataSymbol(file, id) : null;
        }

        public async Task<string?> GetContainingTypeNameAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
        {
            var document = await GetOrLoadDocumentAsync(documentId, cancellationToken);
            if (document == null) return null;
            var text = await document.GetTextAsync(cancellationToken);
            if (offset < 0 || offset > text.Length) return null;
            var model = await document.GetSemanticModelAsync(cancellationToken);
            // Snippet triggers are usually unresolved tokens (e.g. "ctor") or whitespace.
            // Their containing lexical scope, not the symbol under the caret, owns ClassName.
            var symbol = model?.GetEnclosingSymbol(offset, cancellationToken);
            return (symbol as INamedTypeSymbol ?? symbol?.ContainingType)?.Name;
        }

        public Task RefreshProjectAsync(DocumentId documentId, CancellationToken cancellationToken)
        {
            var snapshots = snapshotProvider?.Invoke(documentId.FileName);
            return snapshots == null ? Task.CompletedTask : LoadProjectsAsync(snapshots, cancellationToken);

        }

        static ISymbol? GetBaseMember(ISymbol member)
        {
            if (member is IMethodSymbol method)
            {
                if (method.ExplicitInterfaceImplementations.Length > 0) return method.ExplicitInterfaceImplementations[0];
                if (method.OverriddenMethod is not null) return method.OverriddenMethod;
            }
            if (member is IPropertySymbol property)
            {
                if (property.ExplicitInterfaceImplementations.Length > 0) return property.ExplicitInterfaceImplementations[0];
                if (property.OverriddenProperty is not null) return property.OverriddenProperty;
            }
            if (member is IEventSymbol eventSymbol)
            {
                if (eventSymbol.ExplicitInterfaceImplementations.Length > 0) return eventSymbol.ExplicitInterfaceImplementations[0];
                if (eventSymbol.OverriddenEvent is not null) return eventSymbol.OverriddenEvent;
            }
            var containingType = member.ContainingType;
            if (containingType is null) return null;
            foreach (var interfaceType in containingType.AllInterfaces)
                foreach (var interfaceMember in interfaceType.GetMembers())
                    if (SymbolEqualityComparer.Default.Equals(containingType.FindImplementationForInterfaceMember(interfaceMember), member))
                        return interfaceMember;
            return null;
        }

        public async Task<IReadOnlyDictionary<string, IReadOnlyList<TextEdit>>> RenameSymbolAsync(
            DocumentId documentId, int offset, string newName, CancellationToken cancellationToken,
            bool renameOverloads = false, bool renameInStrings = false, bool renameInComments = false)
        {
            var noEdits = new Dictionary<string, IReadOnlyList<TextEdit>>();
            if (string.IsNullOrWhiteSpace(newName))
                return noEdits;

            var symbol = await FindSymbolAtAsync(documentId, offset, cancellationToken);
            if (symbol is null)
                return noEdits;

            var originalSolution = symbol.Value.Document.Project.Solution;
            var options = new SymbolRenameOptions(
                RenameOverloads: renameOverloads, RenameInStrings: renameInStrings, RenameInComments: renameInComments, RenameFile: false);
            Solution renamedSolution;
            try
            {
                renamedSolution = await Renamer.RenameSymbolAsync(originalSolution, symbol.Value.Symbol, options, newName, cancellationToken);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"Rename failed for '{symbol.Value.Symbol.Name}' -> '{newName}': {ex.Message}");
                return noEdits;
            }

            return await DiffSolutionsToTextEditsAsync(originalSolution, renamedSolution, cancellationToken);
        }

        public async Task<string?> GetSymbolNameAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
        {
            var symbol = await FindSymbolAtAsync(documentId, offset, cancellationToken);
            return symbol?.Symbol.Name;
        }

        public async Task<SymbolKindInfo?> GetSymbolKindAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
        {
            var found = await FindSymbolAtAsync(documentId, offset, cancellationToken);
            if (found is null)
                return null;

            var symbol = found.Value.Symbol;
            bool isMember = symbol is IMethodSymbol or IFieldSymbol or IPropertySymbol or IEventSymbol;
            bool isType = symbol is INamedTypeSymbol;
            bool isNamespace = symbol is INamespaceSymbol;
            bool isLocal = symbol is ILocalSymbol or IParameterSymbol;
            // A symbol of a project in the other language comes from metadata here, and has its source there.
            bool hasSourceLocation = !symbol.Locations.IsEmpty && symbol.Locations[0].IsInSource
                || await SymbolFinder.FindSourceDefinitionAsync(symbol, found.Value.Document.Project.Solution, cancellationToken) != null;
            return new SymbolKindInfo(isMember, isType, isNamespace, isLocal, hasSourceLocation)
            {
                ContainingTypeName = isMember ? symbol.ContainingType?.Name : null
            };
        }

        /// <summary>
        /// Looks up the document's Roslyn project language once (cached from the last successful
        /// load/sync - see <see cref="_projectsByLanguage"/>/<see cref="GetOrLoadDocumentAsync"/>)
        /// rather than requiring a fresh document round trip just to know C# vs. VB.
        /// </summary>
        public async Task<bool> IsValidIdentifierAsync(DocumentId documentId, string name, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(name))
                return false;

            var document = await GetOrLoadDocumentAsync(documentId, cancellationToken);
            if (document is null)
                return false;

            return document.Project.Language == LanguageNames.VisualBasic
                ? Microsoft.CodeAnalysis.VisualBasic.SyntaxFacts.IsValidIdentifier(name)
                : Microsoft.CodeAnalysis.CSharp.SyntaxFacts.IsValidIdentifier(name);
        }

        /// <summary>
        /// Shared by <see cref="RenameSymbolAsync"/> and <see cref="GetSymbolNameAsync"/> - both
        /// need "the symbol at this offset, plus the document it came from" (the latter for its
        /// containing solution, used as the rename's before-state).
        /// </summary>
        async Task<(ISymbol Symbol, Document Document)?> FindSymbolAtAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
        {
            var document = await GetOrLoadDocumentAsync(documentId, cancellationToken);
            if (document is null)
                return null;

            var sourceText = await document.GetTextAsync(cancellationToken);
            if (offset < 0 || offset > sourceText.Length)
                return null;

            // Deliberately the Document overload (no `workspace` argument): the Workspace overloads
            // re-bind the resolved symbol to an equivalent symbol in that workspace's solution, and
            // with several documents of the same file name in the shared AdhocWorkspace (e.g. two
            // tests' temp copies of Widget.cs) that rebinding can land on the WRONG document's
            // syntax tree - which then leaks into DeclaringSyntaxReferences and made ExtractInterface
            // write its class edit to a stale file path. The Document overload resolves against the
            // semantic model alone, keeping the symbol rooted in this document; callers that need a
            // solution-wide symbol (Rename) already navigate via symbol.Document.Project.Solution.
            var symbol = await SymbolFinder.FindSymbolAtPositionAsync(document, offset, cancellationToken);
            return symbol is null ? null : (symbol, document);
        }

        /// <summary>
        /// Diffs every document present in both solutions and returns the resulting
        /// <see cref="TextEdit"/>s per absolute file path — shared by <see cref="RenameSymbolAsync"/>
        /// and <see cref="ApplyCodeActionAsync"/> (externals/OpenDevelop/doc/technotes/language-services.md §8.3), since both
        /// end up needing "what changed across the whole solution" from a before/after
        /// <see cref="Solution"/> pair. Every TFM slice of a multi-targeted project is a separate
        /// Roslyn <see cref="Document"/> pointing at the same real file — only the first slice's
        /// edits per file path are kept so the caller doesn't see (and try to apply) the same
        /// text change twice.
        /// </summary>
        async Task<IReadOnlyDictionary<string, IReadOnlyList<TextEdit>>> DiffSolutionsToTextEditsAsync(
            Solution originalSolution, Solution changedSolution, CancellationToken cancellationToken)
        {
            var editsByFile = new Dictionary<string, IReadOnlyList<TextEdit>>(StringComparer.OrdinalIgnoreCase);
            foreach (var project in originalSolution.Projects)
            {
                foreach (var originalDocument in project.Documents)
                {
                    if (originalDocument.FilePath is not { } filePath || editsByFile.ContainsKey(filePath))
                        continue;
                    // The next build writes these again from the XAML; an edit to them would be lost.
                    if (IsBuildGenerated(originalDocument.Id))
                        continue;

                    var changedDocument = changedSolution.GetDocument(originalDocument.Id);
                    if (changedDocument is null)
                        continue;

                    var originalText = await originalDocument.GetTextAsync(cancellationToken);
                    var changedText = await changedDocument.GetTextAsync(cancellationToken);
                    var changes = changedText.GetTextChanges(originalText);
                    if (changes.Count == 0)
                        continue;
                    // An edit can hold the whole file, so a file that already mixes line ends is left as Roslyn wrote it.
                    if (GetLineEndToKeep(originalDocument, await originalDocument.GetSyntaxTreeAsync(cancellationToken), originalText, uniformOnly: true) is { } lineEnd)
                        changes = changes.Select(change => WithWholeLineEnds(originalText, change))
                            .Select(change => new Microsoft.CodeAnalysis.Text.TextChange(change.Span, WithLineEnd(change.NewText ?? string.Empty, null, lineEnd).Text)).ToArray();
                    editsByFile[filePath] = changes.Select(change => ConvertTextChange(originalText, change)).ToArray();
                }
            }

            return editsByFile;
        }

        public async Task<IReadOnlyList<NavigationTarget>> FindMemberAsync(
            string typeFullName, string methodName, int? parameterCount, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(typeFullName) || string.IsNullOrWhiteSpace(methodName))
                return Array.Empty<NavigationTarget>();

            // The type can live in any project in the solution (a test project references the
            // production project, but the class-under-test's own declaration is what we want) -
            // GetTypeByMetadataName only searches one compilation, so try every project's.
            foreach (var project in _workspace.CurrentSolution.Projects)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!await MayDeclareTypeAsync(project, typeFullName, cancellationToken).ConfigureAwait(false))
                    continue;
                var compilation = await project.GetCompilationAsync(cancellationToken);
                var type = compilation?.GetTypeByMetadataName(typeFullName);
                if (type is null)
                    continue;

                var candidates = type.GetMembers(methodName)
                    .OfType<IMethodSymbol>()
                    .Where(method => parameterCount is null || method.Parameters.Length == parameterCount.Value)
                    .ToArray();
                if (candidates.Length == 0)
                    continue;

                var targets = new List<NavigationTarget>();
                foreach (var candidate in candidates)
                {
                    var sourceSymbol = await SymbolFinder.FindSourceDefinitionAsync(candidate, project.Solution, cancellationToken)
                        ?? candidate;
                    targets.AddRange(sourceSymbol.Locations
                        .Where(location => location.IsInSource && location.SourceTree is not null)
                        .Select(ConvertLocationToNavigationTarget));
                }

                if (targets.Count > 0)
                    return targets;
            }

            return Array.Empty<NavigationTarget>();
        }

        async Task<bool> MayDeclareTypeAsync(Microsoft.CodeAnalysis.Project project, string fullName, CancellationToken token)
        {
            // A generator can declare a type absent from all source identifiers. Likewise,
            // synthesized metadata names are not safe to rule out using a source-name index.
            if (project.AnalyzerReferences.Count > 0) return true;
            var simpleName = fullName.Split('.', '+').Last().Split('`')[0];
            if (simpleName.Length == 0 || simpleName.Any(c => !char.IsLetterOrDigit(c) && c != '_')) return true;
            PersistentSyntaxIndex index;
            lock (_documentLock)
            {
                var key = _projectsByKey.FirstOrDefault(pair => pair.Value == project.Id).Key;
                if (key == null || !_projectSnapshots.TryGetValue(key, out var snapshot) || snapshot.SolutionDirectory == null)
                    return true;
                var directory = Path.Combine(snapshot.SolutionDirectory, ".od", "roslyn-index", "v1");
                if (!_syntaxIndexes.TryGetValue(directory, out index!))
                    _syntaxIndexes[directory] = index = new PersistentSyntaxIndex(directory);
            }
            foreach (var document in project.Documents)
                if (await index.MayContainAsync(document, simpleName, token).ConfigureAwait(false)) return true;
            return false;
        }

        // GetCodeActionsAsync/ApplyCodeActionAsync (externals/OpenDevelop/doc/technotes/language-services.md §8.3) are
        // implemented in CSharpVBLanguageService.CodeActions.cs.

        public void OnTextChanged(DocumentId documentId, TextChange change)
        {
            documentId = new DocumentId(documentId.FileName);
            lock (_documentLock)
            {
                if (!_documentVariantsByTfm.TryGetValue(documentId, out var variants))
                    return;

                AdvanceWorkspaceRevision();

                foreach (var roslynDocumentId in variants.Values.ToArray())
                {
                    var document = _workspace.CurrentSolution.GetDocument(roslynDocumentId);
                    if (document is null)
                        continue;

                    var sourceText = document.GetTextAsync().GetAwaiter().GetResult();
                    var roslynSpan = ToRoslynSpan(sourceText, change.Span);
                    var changedText = sourceText.Replace(roslynSpan, change.NewText);
                    _workspace.TryApplyChanges(_workspace.CurrentSolution.WithDocumentText(roslynDocumentId, changedText));
                }
            }
        }

        async Task<Document?> GetOrLoadDocumentAsync(DocumentId documentId, CancellationToken cancellationToken)
        {
            if (documentId is null)
                throw new ArgumentNullException(nameof(documentId));

            // A file-based app built since its project last looked takes that build's references (#:package and the like).
            RefreshFileBasedProgramBuild(documentId.FileName);
            var roslynDocumentId = ResolveActiveRoslynDocumentId(documentId);
            if (roslynDocumentId is not null)
                return _workspace.CurrentSolution.GetDocument(roslynDocumentId);

            // An explicit, unavailable framework is not the active framework and must not
            // reload disk text over a tracked unsaved buffer while trying to resolve it.
            if (documentId.TargetFramework != null)
                return null;

            if (!File.Exists(documentId.FileName))
                return null;

            var text = await File.ReadAllTextAsync(documentId.FileName, cancellationToken);
            await UpsertDocumentAsync(documentId, text, cancellationToken);
            roslynDocumentId = ResolveActiveRoslynDocumentId(documentId);
            return roslynDocumentId is null ? null : _workspace.CurrentSolution.GetDocument(roslynDocumentId);
        }

		/// <inheritdoc/>
		public WorkspaceDocumentInfo? GetWorkspaceDocumentInfo(DocumentId documentId)
		{
			var id = ResolveActiveRoslynDocumentId(documentId);
			var document = id == null ? null : _workspace.CurrentSolution.GetDocument(id);
			if (document == null)
				return null;
			return new WorkspaceDocumentInfo(
				GetDocumentReadiness(documentId),
				document.Project.FilePath,
				document.Project.Documents.Select(d => d.FilePath).Where(f => f != null).ToArray()!) {
				MetadataReferenceCount = document.Project.MetadataReferences.Count,
				TrackedProjectCount = document.Project.Solution.ProjectIds.Count
			};
		}

        public async Task<WorkspaceDocumentInfo?> GetWorkspaceDocumentDiagnosticsAsync(DocumentId documentId, CancellationToken cancellationToken)
        {
            var id = ResolveActiveRoslynDocumentId(documentId);
            var document = id == null ? null : _workspace.CurrentSolution.GetDocument(id);
            if (document == null) return null;
            var compilation = await GetAnalysisCompilationAsync(document.Project, cancellationToken).ConfigureAwait(false);
            return new WorkspaceDocumentInfo(GetDocumentReadiness(documentId), document.Project.FilePath,
                document.Project.Documents.Select(d => d.FilePath).Where(f => f != null).ToArray()!) {
                MetadataReferenceCount = document.Project.MetadataReferences.Count,
                TrackedProjectCount = document.Project.Solution.ProjectIds.Count,
                DiagnosticSample = compilation?.GetDiagnostics(cancellationToken)
                    .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Take(20).Select(d => d.ToString()).ToArray() ?? Array.Empty<string>()
            };
        }

		/// <inheritdoc/>
		public DocumentReadiness GetDocumentReadiness(DocumentId documentId)
		{
			var id = ResolveActiveRoslynDocumentId(documentId);
			if (id == null)
				return DocumentReadiness.Unknown;
			var document = _workspace.CurrentSolution.GetDocument(id);
			if (document == null)
				return DocumentReadiness.Unknown;
			// A document registered by UpsertDocumentAsync before its project finished loading
			// lives in the shared loose bootstrap project, which has no FilePath. Cross-file
			// answers (references, rename, derived symbols) are silently incomplete until it is
			// adopted into its real project, so that state is Loading, not Ready.
			lock (_documentLock)
			{
				var key = _projectsByKey.FirstOrDefault(pair => pair.Value == document.Project.Id).Key;
				return key != null && IsProjectReady(key, new HashSet<string>(StringComparer.OrdinalIgnoreCase))
					? DocumentReadiness.Ready : DocumentReadiness.Loading;
			}
		}

        // Caller holds _documentLock. Readiness includes the transitive project graph: a
        // complete source project with an unresolved dependency cannot certify an empty answer.
        bool IsProjectReady(string key, HashSet<string> visited)
        {
            if (!_loadedProjectSnapshots.Contains(key) || !_projectSnapshots.TryGetValue(key, out var snapshot))
                return false;
            if (!visited.Add(key)) return true;
            foreach (var reference in snapshot.ProjectReferenceFileNames)
            {
                var id = ResolveReferencedProjectId(reference, snapshot.TargetFramework);
                if (id == null) return false;
                var referenceKey = _projectsByKey.FirstOrDefault(pair => pair.Value == id).Key;
                if (referenceKey == null || !IsProjectReady(referenceKey, visited)) return false;
            }
            return true;
        }

		/// <summary>
		/// Readiness probe for headless callers (DevFlow tests): reports whether
		/// <paramref name="fileName"/> is tracked in this workspace AND backed by a real project
		/// snapshot (Project.FilePath set), not just <see cref="UpsertDocumentAsync"/>'s loose
		/// bootstrap project. Cross-file features - FindReferences, RenameSymbol,
		/// ExtractInterface - only see the OTHER files of a solution once that real snapshot has
		/// been loaded, so callers should poll this instead of asserting immediately after
		/// od.open-solution.
		/// </summary>
		public LanguageWorkspaceStatus GetWorkspaceStatus(string fileName)
		{
			var document = GetWorkspaceDocumentInfo(new DocumentId(fileName));
			return new LanguageWorkspaceStatus(
				HasRealProject: document?.ProjectFilePath is not null,
				ProjectFileName: document?.ProjectFilePath,
				TrackedProjectCount: _workspace.CurrentSolution.Projects.Count());
		}

        /// <summary>
        /// Picks which TFM slice's <see cref="RoslynDocumentId"/> to use for a document that may
        /// have one variant per TFM — the project's "active target framework"
        /// (<see cref="GetActiveTargetFramework"/>), falling back to whichever variant exists if
        /// no active TFM has been recorded yet.
        /// </summary>
        RoslynDocumentId? ResolveActiveRoslynDocumentId(DocumentId documentId)
        {
            lock (_documentLock)
            {
                var requestedTargetFramework = documentId.TargetFramework;
                documentId = new DocumentId(documentId.FileName);
                if (!_documentVariantsByTfm.TryGetValue(documentId, out var variants) || variants.Count == 0)
                    return null;

                if (requestedTargetFramework != null)
                    return variants.TryGetValue(requestedTargetFramework, out var requestedId) ? requestedId : null;

                var projectFileName = _documentProjectFileNames.TryGetValue(documentId, out var pf) ? pf : null;
                var activeTargetFramework = projectFileName is not null ? GetActiveTargetFramework(projectFileName) : null;
                if (activeTargetFramework is not null && variants.TryGetValue(activeTargetFramework, out var activeId))
                    return activeId;

                return variants.Values.First();
            }
        }

        /// <summary>
        /// Forgets only the bookkeeping for the projects of a solution that is closing. Callers hold
        /// _documentLock.
        ///
        /// _projectsByKey is keyed by ProjectKey (the project file name, optionally suffixed with
        /// "|targetFramework"), so the closing solution's entries are the ones whose file-name part
        /// is in <paramref name="closingProjectFileNames"/>.
        ///
        /// _projectsByLanguage is deliberately left alone: it holds the ad-hoc project that backs
        /// LOOSE files opened outside any solution, which no solution owns. Clearing it on every
        /// close (as this used to) orphaned exactly the documents OnSolutionClosed's own contract
        /// promises to keep - the loose documents stayed registered against a project the map no
        /// longer knew, so the next loose file created a second ad-hoc project instead of joining
        /// them, and nothing in the first one resolved against anything in the second.
        /// </summary>
        static bool IsUnderDirectory(string fileName, string directory)
        {
            if (string.IsNullOrEmpty(fileName) || string.IsNullOrEmpty(directory))
                return false;
            var prefix = directory.EndsWith(Path.DirectorySeparatorChar) ? directory : directory + Path.DirectorySeparatorChar;
            return fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        void RemoveClosedSolutionProjects(HashSet<string> closingProjectFileNames)
        {
            foreach (var key in _projectsByKey.Keys.ToList())
            {
                var separator = key.LastIndexOf('|');
                var projectFileName = separator < 0 ? key : key.Substring(0, separator);
                if (closingProjectFileNames.Contains(projectFileName))
                {
                    _projectsByKey.Remove(key);
                    _projectSnapshots.Remove(key);
                    _loadedProjectSnapshots.Remove(key);
                }
            }
            foreach (var projectFileName in closingProjectFileNames)
            {
                _targetFrameworksByProjectFileName.Remove(projectFileName);
                _activeTargetFrameworkByProjectFileName.Remove(projectFileName);
            }
        }

        RoslynProjectId EnsureProject(string language)
        {
            return EnsureProject(language, language);
        }

        /// <summary>
        /// The ad-hoc project for loose documents. <paramref name="language"/> is the Roslyn
        /// language name and must stay one of the real ones; <paramref name="projectKey"/> is what
        /// separates DISTINCT ad-hoc projects of the same language (see EnsureLooseProject, which
        /// keeps synthetic decompiler documents out of the compilation real sources share).
        /// </summary>
        RoslynProjectId EnsureProject(string language, string projectKey)
        {
            lock (_documentLock)
            {
                if (_projectsByLanguage.TryGetValue(projectKey, out var projectId))
                    return projectId;

                projectId = RoslynProjectId.CreateNewId("OpenDevelop " + projectKey);
                var projectInfo = ProjectInfo.Create(
                    projectId,
                    VersionStamp.Create(),
                    "OpenDevelop " + projectKey,
                    "OpenDevelop." + projectKey.Replace(' ', '_').Replace('(', '_').Replace(')', '_'),
                    language,
                    metadataReferences: CreateDefaultMetadataReferences(),
                    compilationOptions: CreateCompilationOptions(language),
                    parseOptions: CreateParseOptions(language));

                _workspace.AddProject(projectInfo);
                _projectsByLanguage[projectKey] = projectId;
                return projectId;
            }
        }

        RoslynProjectId EnsureProject(LanguageServiceProjectSnapshot projectSnapshot)
        {
            lock (_documentLock)
            {
                var key = ProjectKey(projectSnapshot.ProjectFileName, projectSnapshot.TargetFramework);
                if (_projectsByKey.TryGetValue(key, out var projectId))
                {
                    UpdateProject(projectId, projectSnapshot);
                    return projectId;
                }

            var language = ToRoslynLanguageName(projectSnapshot.Language);
            var assemblyName = Path.GetFileNameWithoutExtension(projectSnapshot.ProjectFileName);
            var displayName = projectSnapshot.TargetFramework is null
                ? assemblyName
                : $"{assemblyName} ({projectSnapshot.TargetFramework})";
            projectId = RoslynProjectId.CreateNewId(key);
            var projectInfo = ProjectInfo.Create(
                projectId,
                VersionStamp.Create(),
                displayName,
                // Must be a valid assembly identity, not a path — the project's full file path
                // (previously passed here) trips CS8203 "invalid assembly name" on every
                // compilation.
                assemblyName,
                language,
                filePath: projectSnapshot.ProjectFileName,
                metadataReferences: CreateMetadataReferences(projectSnapshot.MetadataReferenceFileNames),
                compilationOptions: CreateCompilationOptions(language, projectSnapshot.NullableContext, projectSnapshot),
                parseOptions: CreateParseOptions(language, projectSnapshot.LanguageVersion, projectSnapshot.PreprocessorSymbols, projectSnapshot.CompilerFeatures, projectSnapshot.VisualBasicOptions),
                analyzerReferences: CreateAnalyzerReferences(projectSnapshot.AnalyzerAssemblyFileNames))
                .WithCompilationOutputInfo(new CompilationOutputInfo().WithAssemblyPath(projectSnapshot.IntermediateAssemblyFileName));

            _workspace.AddProject(projectInfo);
            _projectsByKey[key] = projectId;
            SyncAdditionalDocuments(projectId, projectSnapshot.AdditionalFileNames);
            SyncEditorConfigDocuments(projectId, projectSnapshot);
            SyncGlobalUsingsDocument(projectId, projectSnapshot);
            RegisterTargetFramework(projectSnapshot.ProjectFileName, projectSnapshot.TargetFramework);
                return projectId;
            }
        }

        void RegisterTargetFramework(string projectFileName, string? targetFramework)
        {
            if (targetFramework is null)
                return;

            if (!_targetFrameworksByProjectFileName.TryGetValue(projectFileName, out var targetFrameworks))
            {
                targetFrameworks = new List<string>();
                _targetFrameworksByProjectFileName[projectFileName] = targetFrameworks;
            }

            if (!targetFrameworks.Contains(targetFramework, StringComparer.OrdinalIgnoreCase))
                targetFrameworks.Add(targetFramework);

            // First TFM seen becomes the default active one; a later UI selection
            // (SetActiveTargetFramework) overrides it.
            if (!_activeTargetFrameworkByProjectFileName.ContainsKey(projectFileName))
                _activeTargetFrameworkByProjectFileName[projectFileName] = targetFramework;
        }

        static string ProjectKey(string projectFileName, string? targetFramework)
        {
            return targetFramework is null ? projectFileName : projectFileName + "|" + targetFramework;
        }

        static string TfmKey(string? targetFramework) => targetFramework ?? NoTargetFrameworkKey;

        /// <summary>
        /// Puts the project back under its own ids with another compiler output: another configuration builds to another
        /// folder, and a loaded project's generators keep the one they started with.
        /// </summary>
        void MoveProjectOutput(Project project, string? assembly)
        {
            DocumentInfo[] Copy(IEnumerable<TextDocument> documents) => documents.Select(document => DocumentInfo.Create(
                document.Id, document.Name, document.Folders, filePath: document.FilePath,
                loader: document.TryGetText(out var text) || document.FilePath is null
                    ? TextLoader.From(TextAndVersion.Create(text ?? SourceText.From(""), VersionStamp.Create()))
                    : new FileTextLoader(document.FilePath, defaultEncoding: null))).ToArray();

            var moved = ProjectInfo.Create(project.Id, VersionStamp.Create(), project.Name, project.AssemblyName, project.Language, project.FilePath,
                    compilationOptions: project.CompilationOptions, parseOptions: project.ParseOptions, documents: Copy(project.Documents),
                    projectReferences: project.AllProjectReferences, metadataReferences: project.MetadataReferences,
                    analyzerReferences: project.AnalyzerReferences, additionalDocuments: Copy(project.AdditionalDocuments))
                .WithAnalyzerConfigDocuments(Copy(project.AnalyzerConfigDocuments))
                .WithCompilationOutputInfo(new CompilationOutputInfo().WithAssemblyPath(assembly));
            if (_workspace.TryApplyChanges(project.Solution.RemoveProject(project.Id)))
                _workspace.AddProject(moved);
        }

        void UpdateProject(RoslynProjectId projectId, LanguageServiceProjectSnapshot projectSnapshot)
        {
            if (_workspace.CurrentSolution.GetProject(projectId) is { } loaded
                && loaded.CompilationOutputInfo.AssemblyPath != projectSnapshot.IntermediateAssemblyFileName)
                MoveProjectOutput(loaded, projectSnapshot.IntermediateAssemblyFileName);
            var language = ToRoslynLanguageName(projectSnapshot.Language);
            var solution = _workspace.CurrentSolution
                .WithProjectMetadataReferences(projectId, CreateMetadataReferences(projectSnapshot.MetadataReferenceFileNames))
                .WithProjectCompilationOptions(projectId, CreateCompilationOptions(language, projectSnapshot.NullableContext, projectSnapshot))
                .WithProjectParseOptions(projectId, CreateParseOptions(language, projectSnapshot.LanguageVersion, projectSnapshot.PreprocessorSymbols, projectSnapshot.CompilerFeatures, projectSnapshot.VisualBasicOptions))
                .WithProjectAnalyzerReferences(projectId, CreateAnalyzerReferences(projectSnapshot.AnalyzerAssemblyFileNames));

            _workspace.TryApplyChanges(solution);
            SyncAdditionalDocuments(projectId, projectSnapshot.AdditionalFileNames);
            SyncEditorConfigDocuments(projectId, projectSnapshot);
            SyncGlobalUsingsDocument(projectId, projectSnapshot);
        }

        void SyncEditorConfigDocuments(RoslynProjectId projectId, LanguageServiceProjectSnapshot snapshot)
        {
            var project = _workspace.CurrentSolution.GetProject(projectId);
            if (project is null)
                return;
            // Path -> text. A file that vanishes between discovery and the read is simply left out.
            var wanted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in snapshot.AnalyzerConfigFileNames)
                TryAddConfigText(wanted, path);
            foreach (var file in snapshot.DocumentFileNames.Append(snapshot.ProjectFileName))
            {
                var directory = Path.GetDirectoryName(file);
                while (!string.IsNullOrEmpty(directory))
                {
                    var path = Path.Combine(directory, ".editorconfig");
                    // The chain ends at the first file that says root = true, as the compiler's own lookup does.
                    if (TryAddConfigText(wanted, path) && IsRootEditorConfig(wanted[path]))
                        break;
                    directory = Path.GetDirectoryName(directory);
                }
            }

            // Keep the document (and so its id) of an unchanged file: replacing every config document on each
            // project push would invalidate the whole compilation and every analyzer result for nothing.
            var solution = project.Solution;
            foreach (var document in project.AnalyzerConfigDocuments)
            {
                if (document.FilePath is null || !wanted.TryGetValue(document.FilePath, out var text))
                {
                    solution = solution.RemoveAnalyzerConfigDocument(document.Id);
                    continue;
                }
                wanted.Remove(document.FilePath);
                if (!document.TryGetText(out var current) || current.ToString() != text)
                    solution = solution.WithAnalyzerConfigDocumentText(document.Id, SourceText.From(text, Encoding.UTF8));
            }
            foreach (var (path, text) in wanted)
                solution = solution.AddAnalyzerConfigDocument(
                    RoslynDocumentId.CreateNewId(projectId, path), Path.GetFileName(path),
                    SourceText.From(text, Encoding.UTF8), filePath: path);
            if (solution != _workspace.CurrentSolution)
                _workspace.TryApplyChanges(solution);
        }

        static SourceText? TryReadText(string path)
        {
            try
            {
                return SourceText.From(File.ReadAllText(path), Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        static bool TryAddConfigText(Dictionary<string, string> configs, string path)
        {
            if (configs.ContainsKey(path))
                return true;
            try
            {
                if (!File.Exists(path))
                    return false;
                configs[path] = File.ReadAllText(path);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>True when the preamble of an .editorconfig (before the first section) sets <c>root = true</c>.</summary>
        static bool IsRootEditorConfig(string text)
        {
            foreach (var rawLine in text.Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';')
                    continue;
                if (line[0] == '[')
                    return false;
                var equals = line.IndexOf('=');
                if (equals > 0 && string.Equals(line[..equals].Trim(), "root", StringComparison.OrdinalIgnoreCase))
                    return string.Equals(line[(equals + 1)..].Trim(), "true", StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }

        /// <summary>
        /// The project's global usings (ImplicitUsings and Using items), as the SDK's generated
        /// GlobalUsings.g.cs would declare them. That file is produced by a build target the language
        /// service never runs, so the host keeps an in-memory equivalent. C# only.
        /// </summary>
        void SyncGlobalUsingsDocument(RoslynProjectId projectId, LanguageServiceProjectSnapshot projectSnapshot)
        {
            var project = _workspace.CurrentSolution.GetProject(projectId);
            if (project is null || project.Language != LanguageNames.CSharp)
                return;
            var directory = Path.GetDirectoryName(projectSnapshot.ProjectFileName) ?? string.Empty;
            var path = Path.Combine(directory, "obj", "OpenDevelop.GlobalUsings.g.cs");
            var text = projectSnapshot.GlobalUsings.Count == 0 ? null
                : "// <auto-generated/>" + Environment.NewLine
                  + string.Concat(projectSnapshot.GlobalUsings.Select(directive => "global using " + directive + ";" + Environment.NewLine));
            var existing = project.Documents.FirstOrDefault(document =>
                string.Equals(document.FilePath, path, StringComparison.OrdinalIgnoreCase));
            var solution = project.Solution;
            if (text is null)
            {
                if (existing is null)
                    return;
                solution = solution.RemoveDocument(existing.Id);
            }
            else if (existing is null)
            {
                solution = solution.AddDocument(DocumentInfo.Create(RoslynDocumentId.CreateNewId(projectId, path),
                    Path.GetFileName(path), filePath: path, isGenerated: true,
                    loader: TextLoader.From(TextAndVersion.Create(SourceText.From(text, Encoding.UTF8), VersionStamp.Create()))));
            }
            else if (existing.TryGetText(out var current) && current.ToString() == text)
            {
                return;
            }
            else
            {
                solution = solution.WithDocumentText(existing.Id, SourceText.From(text, Encoding.UTF8));
            }
            _workspace.TryApplyChanges(solution);
        }

        /// <summary>
        /// Makes the project's AdditionalDocuments match the evaluated AdditionalFiles. Existing
        /// documents keep their text (it may carry an unsaved editor buffer pushed for Hot Reload).
        /// </summary>
        void SyncAdditionalDocuments(RoslynProjectId projectId, IReadOnlyList<string> fileNames)
        {
            var project = _workspace.CurrentSolution.GetProject(projectId);
            if (project is null)
                return;
            var wanted = new HashSet<string>(fileNames, StringComparer.OrdinalIgnoreCase);
            var solution = project.Solution;
            foreach (var document in project.AdditionalDocuments)
            {
                if (document.FilePath is null || !wanted.Remove(document.FilePath))
                    solution = solution.RemoveAdditionalDocument(document.Id);
                // Nobody pushes the text of a Razor file, so what was saved since is read here.
                else if (LanguageServiceProjectSnapshot.IsRazorFile(document.FilePath) && document.TryGetText(out var known)
                    && TryReadText(document.FilePath) is { } saved && !known.ContentEquals(saved))
                    solution = solution.WithAdditionalDocumentText(document.Id, saved);
            }
            foreach (var fileName in wanted)
                solution = solution.AddAdditionalDocument(DocumentInfo.Create(
                    RoslynDocumentId.CreateNewId(projectId, fileName), Path.GetFileName(fileName),
                    filePath: fileName, loader: new FileTextLoader(fileName, defaultEncoding: null)));
            if (solution != _workspace.CurrentSolution)
                _workspace.TryApplyChanges(solution);
        }

        /// <summary>
        /// The C# the project's source generators wrote for an additional file (the LibreWPF XAML source generator reads XAML files as
        /// AdditionalFiles): the generated documents whose <c>#line</c> directives name <paramref name="additionalFile"/>. Read from the
        /// project's compilation, so it holds what a build would compile, with the current (possibly unsaved) text.
        /// </summary>
        public async Task<IReadOnlyList<GeneratedSourceInfo>> GetGeneratedSourcesAsync(string additionalFile, string? targetFramework, CancellationToken cancellationToken)
        {
            var result = new List<GeneratedSourceInfo>();
            var needles = GeneratedSourcePathNeedles(additionalFile);
            foreach (var project in _workspace.CurrentSolution.Projects)
            {
                if (!project.AdditionalDocuments.Any(document => string.Equals(document.FilePath, additionalFile, StringComparison.OrdinalIgnoreCase)))
                    continue;
                // One project per target-framework slice can hold the file: the requested slice's (an unknown requested one has nothing, as for the
                // other lookups) or, without a request, the active slice's; a project whose slices are not keyed is searched as it is.
                if (project.FilePath is { } projectFile)
                {
                    var sliceKnown = _projectsByKey.TryGetValue(ProjectKey(projectFile, targetFramework ?? GetActiveTargetFramework(projectFile)), out var sliceId);
                    if (sliceKnown ? sliceId != project.Id : targetFramework != null)
                        continue;
                }
                foreach (var generated in await project.GetSourceGeneratedDocumentsAsync(cancellationToken).ConfigureAwait(false))
                {
                    var text = (await generated.GetTextAsync(cancellationToken).ConfigureAwait(false)).ToString();
                    if (needles.Any(needle => text.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0))
                        result.Add(new GeneratedSourceInfo(generated.HintName, text));
                }
            }
            return result;
        }

        /// <summary>
        /// The quoted forms in which generated code can name <paramref name="additionalFile"/>: as written, and as a C# string literal
        /// (<c>#line</c> takes one, so the LibreWPF XAML generator escapes the path and a Windows path appears with doubled backslashes).
        /// </summary>
        public static IReadOnlyList<string> GeneratedSourcePathNeedles(string additionalFile)
        {
            var raw = "\"" + additionalFile + "\"";
            var escaped = "\"" + additionalFile.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
            return raw == escaped ? new[] { raw } : new[] { raw, escaped };
        }


        /// <summary>
        /// Replaces the text of AdditionalDocuments of one project/TFM slice (an unsaved XAML buffer
        /// the XAML source generator must see). Returns the file names that are not
        /// AdditionalFiles of that project.
        /// </summary>
        public IReadOnlyList<string> SetAdditionalDocumentTexts(string projectFileName, string? targetFramework,
            IReadOnlyList<(string FileName, string Text)> texts)
        {
            var missing = new List<string>();
            lock (_documentLock)
            {
                var effectiveTargetFramework = targetFramework ?? GetActiveTargetFramework(projectFileName);
                if (!_projectsByKey.TryGetValue(ProjectKey(projectFileName, effectiveTargetFramework), out var projectId)
                    && !_projectsByKey.TryGetValue(ProjectKey(projectFileName, null), out projectId))
                {
                    missing.AddRange(texts.Select(text => text.FileName));
                    return missing;
                }
                var solution = _workspace.CurrentSolution;
                var project = solution.GetProject(projectId);
                foreach (var (fileName, text) in texts)
                {
                    var document = project?.AdditionalDocuments.FirstOrDefault(candidate =>
                        string.Equals(candidate.FilePath, fileName, StringComparison.OrdinalIgnoreCase));
                    if (document is null)
                    {
                        missing.Add(fileName);
                        continue;
                    }
                    solution = solution.WithAdditionalDocumentText(document.Id, SourceText.From(text, System.Text.Encoding.UTF8));
                }
                if (solution != _workspace.CurrentSolution)
                    _workspace.TryApplyChanges(solution);
            }
            return missing;
        }

        /// <summary>
        /// Loads third-party analyzer/source-generator assemblies (externals/OpenDevelop/doc/technotes/language-services.md
        /// §2.3) via <see cref="AnalyzerFileReference"/> — the same Roslyn Workspace abstraction
        /// covers both `DiagnosticAnalyzer`s and `ISourceGenerator`/`IIncrementalGenerator`s, and
        /// once attached to a Project, `Project.GetCompilationAsync()` automatically runs any
        /// generators and includes their generated trees, no separate generator-driver plumbing
        /// needed. Assemblies are loaded directly (no per-analyzer `AssemblyLoadContext`
        /// isolation) — matches VS/Rider's default behavior; isolation was the doc's own open
        /// question and is left as a follow-up if a misbehaving analyzer ever needs killing
        /// without restarting the whole language service.
        /// </summary>
        ImmutableArray<AnalyzerReference> CreateAnalyzerReferences(IReadOnlyList<string> analyzerAssemblyFileNames)
        {
            var references = ImmutableArray.CreateBuilder<AnalyzerReference>();
            if (analyzerAssemblyFileNames.Count > 0)
                RoslynatorProviders.EnsureLoaded(); // before the project's own copies, see EnsureLoaded
            foreach (var path in analyzerAssemblyFileNames)
            {
                try
                {
                    var reference = new AnalyzerFileReference(path, _analyzerAssemblyLoader);
                    WatchAnalyzerLoadFailures(reference, path);
                    references.Add(reference);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Trace.TraceWarning($"Failed to load analyzer/generator assembly '{path}': {ex.Message}");
                }
            }

            return references.ToImmutable();
        }

        /// <summary>
        /// Minimal <see cref="IAnalyzerAssemblyLoader"/> — just <see cref="Assembly.LoadFrom"/>,
        /// which already returns the cached assembly for a path it's loaded before. Projects for .NET 10 and .NET 11 in one solution
        /// bring the same generators in two versions, and a load context takes one of them: the other gets a context for its folder.
        /// </summary>
        sealed class DirectAnalyzerAssemblyLoader : IAnalyzerAssemblyLoader
        {
            // Roslyn names every analyzer assembly of a project here. A generator may need one from another folder: that of Windows Forms
            // is in analyzers/dotnet/cs and needs System.Windows.Forms.Analyzers.dll in analyzers/dotnet, where LoadFrom does not look.
            static readonly Dictionary<string, HashSet<string>> dependencies = new(StringComparer.OrdinalIgnoreCase);

            static DirectAnalyzerAssemblyLoader()
            {
                if (!OperatingSystem.IsBrowser())
                    System.Runtime.Loader.AssemblyLoadContext.Default.Resolving += LoadDependency;
            }

            public void AddDependencyLocation(string fullPath)
            {
                var name = Path.GetFileNameWithoutExtension(fullPath);
                lock (dependencies)
                {
                    if (!dependencies.TryGetValue(name, out var files))
                        dependencies.Add(name, files = new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                    files.Add(fullPath);
                }
            }

            // Only the very version that was asked for: projects for two versions of .NET name two files of the same name.
            static System.Reflection.Assembly? LoadDependency(System.Runtime.Loader.AssemblyLoadContext context, System.Reflection.AssemblyName name)
            {
                string[] files;
                lock (dependencies)
                    files = dependencies.TryGetValue(name.Name ?? string.Empty, out var known) ? known.ToArray() : Array.Empty<string>();
                var file = files.FirstOrDefault(candidate => HasIdentity(candidate, name));
                return file is null ? null : context.LoadFromAssemblyPath(file);
            }

            static bool HasIdentity(string file, System.Reflection.AssemblyName name)
            {
                try
                {
                    return string.Equals(System.Reflection.AssemblyName.GetAssemblyName(file).FullName, name.FullName, StringComparison.OrdinalIgnoreCase);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
                {
                    return false;
                }
            }

            static readonly Dictionary<string, FolderContext> contexts = new(StringComparer.OrdinalIgnoreCase);

            public System.Reflection.Assembly LoadFromPath(string fullPath)
            {
                if (OperatingSystem.IsBrowser() && LoadOwn(Path.GetFileNameWithoutExtension(fullPath)) is { } own)
                    return own;
                var folder = Path.GetDirectoryName(fullPath) ?? string.Empty;
                lock (contexts)
                {
                    if (contexts.TryGetValue(folder, out var context))
                        return context.LoadFromAssemblyPath(fullPath);
                    try
                    {
                        return System.Reflection.Assembly.LoadFrom(fullPath);
                    }
                    // OpenDevelop's own Roslynator works beside no second one, and the user is told so. In the browser and on a mobile
                    // device, where all runs in one process, there is one version as well.
                    catch (FileLoadException) when (!OperatingSystem.IsBrowser() && !OperatingSystem.IsAndroid() && !OperatingSystem.IsIOS()
                        && !Path.GetFileName(fullPath).StartsWith("Roslynator", StringComparison.OrdinalIgnoreCase))
                    {
                        context = new FolderContext(folder);
                        var assembly = context.LoadFromAssemblyPath(fullPath);
                        contexts.Add(folder, context);
                        return assembly;
                    }
                }
            }

            sealed class FolderContext(string folder) : System.Runtime.Loader.AssemblyLoadContext(folder)
            {
                // The compiler and the runtime's libraries are those of this process; an analyzer has their types in common with it.
                static readonly HashSet<string> shared = (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string ?? string.Empty)
                    .Split(Path.PathSeparator).Select(file => Path.GetFileNameWithoutExtension(file)).ToHashSet(StringComparer.OrdinalIgnoreCase);

                protected override System.Reflection.Assembly? Load(System.Reflection.AssemblyName name)
                {
                    var file = Path.Combine(folder, name.Name + ".dll");
                    if (shared.Contains(name.Name ?? string.Empty))
                        return null;
                    return File.Exists(file) ? LoadFromAssemblyPath(file) : LoadDependency(this, name);
                }
            }

            // Packages bring copies of System.Text.Json and the like. The browser's runtime ends when it loads an assembly that has the
            // name of one that was compiled ahead of time, but other content.
            static System.Reflection.Assembly? LoadOwn(string name)
            {
                try
                {
                    return System.Reflection.Assembly.Load(new System.Reflection.AssemblyName(name));
                }
                catch (IOException)
                {
                    return null; // It has none of that name.
                }
            }
        }

        void ApplyProjectReferences(LanguageServiceProjectSnapshot projectSnapshot)
        {
            lock (_documentLock)
            {
                var key = ProjectKey(projectSnapshot.ProjectFileName, projectSnapshot.TargetFramework);
                if (!_projectsByKey.TryGetValue(key, out var projectId))
                    return;

                var references = projectSnapshot.ProjectReferenceFileNames
                    .Select(referencedProjectFileName => ResolveReferencedProjectId(referencedProjectFileName, projectSnapshot.TargetFramework))
                    .Where(id => id is not null)
                    .Select(id => new ProjectReference(id!))
                    .ToArray();

                var solution = _workspace.CurrentSolution.WithProjectReferences(projectId, references);
                _workspace.TryApplyChanges(solution);
            }
        }

        /// <summary>
        /// Resolves a project reference to the referenced project's Roslyn <see cref="RoslynProjectId"/>
        /// for the given referencing TFM slice. Prefers an exact TFM match — the common real-world
        /// case where both projects multi-target the same TFM set (e.g. both build
        /// `net8.0;net9.0`) — the same way MSBuild picks a same-TFM output when one exists. Falls
        /// back to the referenced project's "active" TFM (or its only slice, if it isn't
        /// multi-targeted) when no exact match is loaded. This does not implement full NuGet
        /// nearest-compatible-framework resolution (netstandard fallback, version-range matching,
        /// asset-compat scoring, ...) — that's a real build-system concern out of scope for an
        /// editor's approximate compilation context; an exact match covers the case that actually
        /// matters for completion/diagnostics fidelity, and the active-TFM fallback keeps
        /// everything else working the way it did before this method existed.
        /// </summary>
        RoslynProjectId? ResolveReferencedProjectId(string referencedProjectFileName, string? referencingTargetFramework)
        {
            lock (_documentLock)
            {
                if (referencingTargetFramework is not null
                    && _projectsByKey.TryGetValue(ProjectKey(referencedProjectFileName, referencingTargetFramework), out var exactMatchId))
                {
                    return exactMatchId;
                }

                var activeTargetFramework = GetActiveTargetFramework(referencedProjectFileName);
                if (activeTargetFramework is not null
                    && _projectsByKey.TryGetValue(ProjectKey(referencedProjectFileName, activeTargetFramework), out var activeId))
                {
                    return activeId;
                }

                return _projectsByKey.TryGetValue(ProjectKey(referencedProjectFileName, null), out var id) ? id : null;
            }
        }

        /// <summary>
        /// Takes the text of these files from disk again; for files that no editor has open. A file that cannot be read now keeps
        /// the text it has, and one that this service does not have is left to the load of its project. True when a text changed:
        /// a file that was only touched leaves the compilations of the solution alone.
        /// </summary>
        public async Task<bool> ReadFilesAgainAsync(IReadOnlyList<string> fileNames, CancellationToken cancellationToken)
        {
            bool changed = false;
            var known = new List<(DocumentId Id, Document Document)>();
            lock (_documentLock)
            {
                var solution = _workspace.CurrentSolution;
                foreach (var fileName in fileNames)
                {
                    if (IsXaml(fileName))
                    {
                        if (_openXaml.ContainsKey(fileName))
                        {
                            UpsertXaml(fileName, "");
                            changed = true;
                        }
                        continue;
                    }
                    var id = new DocumentId(fileName);
                    if (_documentVariantsByTfm.TryGetValue(id, out var variants)
                        && variants.Values.Select(solution.GetDocument).FirstOrDefault(document => document is not null) is { } document)
                        known.Add((id, document));
                }
            }

            var texts = new System.Collections.Concurrent.ConcurrentDictionary<DocumentId, SourceText>();
            await Parallel.ForEachAsync(known, new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Environment.ProcessorCount }, async (item, token) =>
            {
                try
                {
                    var old = await item.Document.GetTextAsync(token).ConfigureAwait(false);
                    var loaded = await new FileTextLoader(item.Id.FileName, defaultEncoding: null)
                        .LoadTextAndVersionAsync(new LoadTextOptions(old.ChecksumAlgorithm), token).ConfigureAwait(false);
                    if (!old.ContentEquals(loaded.Text))
                        texts[item.Id] = loaded.Text;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                }
            }).ConfigureAwait(false);
            if (texts.IsEmpty)
                return changed;

            lock (_documentLock)
            {
                var solution = _workspace.CurrentSolution;
                foreach (var (id, text) in texts)
                    if (_documentVariantsByTfm.TryGetValue(id, out var variants))
                        foreach (var roslynId in variants.Values)
                            if (solution.ContainsDocument(roslynId))
                                solution = solution.WithDocumentText(roslynId, text);
                if (solution == _workspace.CurrentSolution)
                    return changed;
                AdvanceWorkspaceRevision();
                _workspace.TryApplyChanges(solution);
            }
            return true;
        }

        void AddDocument(RoslynProjectId projectId, string projectFileName, DocumentId documentId, string text, string tfmKey)
        {
            // UpsertDocumentAsync (file opened) and LoadProjectDocuments (project loaded) can
            // race: both may pass their variants check and both then call AddDocument, leaving two
            // workspace documents for one file - which silently doubles every reference count.
            // Make this idempotent: if the file is already registered for this project, just push
            // the latest text into the existing document instead of creating a second one.
            lock (_documentLock)
            {
                AddDocumentCore(projectId, projectFileName, documentId, text, tfmKey);
            }
        }

        void AddDocumentCore(RoslynProjectId projectId, string projectFileName, DocumentId documentId, string text, string tfmKey)
        {
			// Keep editor-backed project documents emit-ready for EnC PDB deltas.
			var sourceText = SourceText.From(text, Encoding.UTF8);
            // The solution's file-path index, not a scan of every document of every project: that
            // scan ran once per added document, so loading a solution cost (documents)^2 string
            // compares - most of the ~45 s cold push of OpenDevelop.Mvp (doc/technotes/fast-mode.md).
            // The index matches paths case-insensitively, as the scan did.
            var solution = _workspace.CurrentSolution;
            var existing = solution.GetDocumentIdsWithFilePath(documentId.FileName)
                .Where(id => id.ProjectId == projectId)
                .Select(solution.GetDocument)
                .FirstOrDefault(document => document != null);
            if (existing != null)
            {
                _workspace.TryApplyChanges(_workspace.CurrentSolution.WithDocumentText(existing.Id, sourceText));
                if (!_documentVariantsByTfm.TryGetValue(documentId, out var existingVariants))
                {
                    existingVariants = new Dictionary<string, RoslynDocumentId>();
                    _documentVariantsByTfm[documentId] = existingVariants;
                }

                existingVariants[tfmKey] = existing.Id;
                _documentProjectFileNames[documentId] = projectFileName;
                return;
            }

            var documentInfo = DocumentInfo.Create(
                RoslynDocumentId.CreateNewId(projectId, documentId.FileName + "|" + tfmKey),
                Path.GetFileName(documentId.FileName),
                filePath: documentId.FileName,
                loader: TextLoader.From(TextAndVersion.Create(sourceText, VersionStamp.Create())));

            _workspace.AddDocument(documentInfo);
            if (!_documentVariantsByTfm.TryGetValue(documentId, out var variants))
            {
                variants = new Dictionary<string, RoslynDocumentId>();
                _documentVariantsByTfm[documentId] = variants;
            }

            variants[tfmKey] = documentInfo.Id;
            _documentProjectFileNames[documentId] = projectFileName;
        }

        void RemoveProjectDocumentVariantsMissingFromSnapshot(LanguageServiceProjectSnapshot projectSnapshot, string tfmKey)
        {
            var currentDocumentFileNames = new HashSet<string>(projectSnapshot.DocumentFileNames, StringComparer.OrdinalIgnoreCase);
            List<DocumentId> stale;
            lock (_documentLock)
            {
                stale = _documentProjectFileNames
                    .Where(item => string.Equals(item.Value, projectSnapshot.ProjectFileName, StringComparison.OrdinalIgnoreCase)
                        && !currentDocumentFileNames.Contains(item.Key.FileName))
                    .Select(item => item.Key)
                    .ToList();
            }
            foreach (var documentId in stale)
            {
                RemoveDocumentVariant(documentId, tfmKey);
            }
        }

        void RemoveDocumentVariant(DocumentId documentId, string tfmKey)
        {
            lock (_documentLock)
            {
                if (!_documentVariantsByTfm.TryGetValue(documentId, out var variants) || !variants.TryGetValue(tfmKey, out var roslynDocumentId))
                    return;

                _workspace.TryApplyChanges(_workspace.CurrentSolution.RemoveDocument(roslynDocumentId));
                variants.Remove(tfmKey);
                if (variants.Count == 0)
                {
                    _documentVariantsByTfm.Remove(documentId);
                    _documentProjectFileNames.Remove(documentId);
                }
            }
        }

        static void CollectTypes(INamespaceOrTypeSymbol container, SyntaxTree syntaxTree, List<DocumentOutlineNode> results)
        {
            // Symbol-based (not syntax-based) so the same walk works for both C# and VB without
            // a per-language syntax tree visitor.
            foreach (var member in container.GetMembers())
            {
                if (member is INamespaceSymbol namespaceSymbol)
                {
                    CollectTypes(namespaceSymbol, syntaxTree, results);
                    continue;
                }

                if (member is not INamedTypeSymbol type || !type.Locations.Any(location => location.SourceTree == syntaxTree))
                    continue;

                // The compiler-generated Program of a top-level-statements file is located at its first statement but
                // nobody wrote it: it has no declaration to hang a lens on, and would show "0 references" at the file's top.
                // Roslyn does not mark it implicitly declared; its only declaring syntax is the compilation unit itself (the root
                // node), whereas a type someone wrote is declared by a node that has a parent. Documents are always parsed as regular
                // source (never SourceCodeKind.Script, so .csx takes the same path as .cs): no synthesized script class is dropped here.
                if (type.IsImplicitlyDeclared
                    || (type.DeclaringSyntaxReferences.Length > 0 && type.DeclaringSyntaxReferences.All(reference => reference.GetSyntax().Parent is null)))
                    continue;

                var members = type.GetMembers()
                    .Where(m => !m.IsImplicitlyDeclared
                        && m is not INamedTypeSymbol
                        && IsOutlineMemberKind(m)
                        && m.Locations.Any(location => location.SourceTree == syntaxTree))
                    .Select(m => new DocumentOutlineNode(
                        FormatMemberName(m), m.Kind.ToString(), ToOutlineSpan(m, syntaxTree), Array.Empty<DocumentOutlineNode>(),
                        ToOutlineExtentSpan(m, syntaxTree), ToOutlineAccessibility(m.DeclaredAccessibility),
                        ToMemberOverridability(m)))
                    .OrderBy(node => node.Name, StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                results.Add(new DocumentOutlineNode(
                    type.Name, type.TypeKind.ToString(), ToOutlineSpan(type, syntaxTree), members,
                    ToOutlineExtentSpan(type, syntaxTree), ToOutlineAccessibility(type.DeclaredAccessibility),
                    type.TypeKind == TypeKind.Interface ? SymbolOverridability.Implementable : SymbolOverridability.None));

                // Nested types are listed as their own top-level entries (flat list), not nested
                // under their declaring type — matches how a class/member navigation bar reads.
                CollectTypes(type, syntaxTree, results);
            }
        }

        // doc/technotes/openlens.md §17.3: interface member/abstract member -> implementations;
        // virtual member or non-sealed override -> overrides; anything else -> no lens.
        static SymbolOverridability ToMemberOverridability(ISymbol member)
        {
            if (member.ContainingType?.TypeKind == TypeKind.Interface)
                return SymbolOverridability.Implementable;
            if (member.IsAbstract)
                return SymbolOverridability.Implementable;
            if (member.IsSealed)
                return SymbolOverridability.None;
            if (member.IsOverride || member.IsVirtual)
                return SymbolOverridability.Overridable;
            return SymbolOverridability.None;
        }

        static string? ToOutlineAccessibility(RoslynAccessibility accessibility)
        {
            return accessibility switch
            {
                RoslynAccessibility.Public => "Public",
                RoslynAccessibility.Private => "Private",
                RoslynAccessibility.Protected or RoslynAccessibility.ProtectedOrInternal or RoslynAccessibility.ProtectedAndInternal => "Protected",
                RoslynAccessibility.Internal => "Internal",
                _ => null
            };
        }

        static bool IsOutlineMemberKind(ISymbol member)
        {
            return member is not IMethodSymbol method
                || method.MethodKind is MethodKind.Ordinary or MethodKind.Constructor or MethodKind.ExplicitInterfaceImplementation;
        }

        static string FormatMemberName(ISymbol member)
        {
            return member switch
            {
                IMethodSymbol { MethodKind: MethodKind.Constructor } method => $"{method.ContainingType.Name}({FormatParameters(method)})",
                IMethodSymbol method => $"{method.Name}({FormatParameters(method)})",
                _ => member.Name
            };
        }

        static string FormatParameters(IMethodSymbol method)
        {
            return string.Join(", ", method.Parameters.Select(parameter => parameter.Type.Name));
        }

        /// <summary>The name in this file: a partial type, such as a form with its designer file, has one in each of its files.</summary>
        static TextSpan ToOutlineSpan(ISymbol symbol, SyntaxTree syntaxTree)
        {
            var location = symbol.Locations.First(l => l.SourceTree == syntaxTree);
            return ConvertLineSpan(location.GetLineSpan());
        }

        /// <summary>
        /// The full declaration span (e.g. the entire class/method body), for nav-bar caret
        /// containment — distinct from <see cref="ToOutlineSpan"/>'s name-token span, which is
        /// only good for "jump to this declaration".
        /// </summary>
        static TextSpan ToOutlineExtentSpan(ISymbol symbol, SyntaxTree syntaxTree)
        {
            var syntaxReference = symbol.DeclaringSyntaxReferences.FirstOrDefault(r => r.SyntaxTree == syntaxTree);
            if (syntaxReference is null)
                return ToOutlineSpan(symbol, syntaxTree);

            return ConvertLineSpan(syntaxTree.GetLineSpan(syntaxReference.Span));
        }

        /// <summary>
        /// Whether a loose (project-less) file is real C#/VB source this service can put in a
        /// compilation. GetLanguage below maps every non-.vb extension to C#, which is fine for
        /// choosing between the two backends but is not a membership test: it also claims .fs, .fsx
        /// and anything else that happens to be handed over.
        /// </summary>
        static bool CanHostLooseDocument(string fileName)
        {
            var extension = Path.GetExtension(fileName);
            return extension.Equals(".cs", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".csx", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".vb", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The ad-hoc project a loose document belongs to. Synthetic documents - the decompiler's
        /// read-only pseudo-files, whose "paths" carry a scheme like "ilspy:" instead of being real
        /// filesystem paths - get a project of their OWN rather than joining the shared one.
        /// Decompiled output is not required to be compilable (a decompiled selection legitimately
        /// has using directives part-way through a file, which is CS1529 for every one of them), and
        /// sharing a compilation with real sources let that break symbol resolution for actual
        /// project files that happened to be open at the same time.
        /// </summary>
        RoslynProjectId EnsureLooseProject(string language, string fileName)
        {
            return EnsureProject(language, IsSyntheticDocumentPath(fileName) ? language + " (synthetic)" : language);
        }

        static bool IsSyntheticDocumentPath(string fileName)
        {
            // A rooted filesystem path is a real file; anything else ("ilspy:/selection.cs") is a
            // pseudo-path minted by a viewer.
            return string.IsNullOrEmpty(fileName) || !Path.IsPathRooted(fileName);
        }

        static string GetLanguage(string fileName)
        {
            return Path.GetExtension(fileName).Equals(".vb", StringComparison.OrdinalIgnoreCase)
                ? LanguageNames.VisualBasic
                : LanguageNames.CSharp;
        }

        static string ToRoslynLanguageName(string language)
        {
            return language.Equals(LanguageNames.VisualBasic, StringComparison.OrdinalIgnoreCase)
                || language.Equals("VB", StringComparison.OrdinalIgnoreCase)
                || language.Equals("Visual Basic", StringComparison.OrdinalIgnoreCase)
                ? LanguageNames.VisualBasic
                : LanguageNames.CSharp;
        }

        /// <summary>
        /// The compilation kind for an evaluated MSBuild <c>OutputType</c>. A document without a project
        /// and an unset or unknown value are a library, the SDK's own default. So is Module: the analysis
        /// is the same, and Roslyn refuses a project reference to a compilation that is a netmodule.
        /// </summary>
        static OutputKind ToOutputKind(string? outputType) => outputType?.Trim().ToLowerInvariant() switch
        {
            "exe" => OutputKind.ConsoleApplication,
            "winexe" => OutputKind.WindowsApplication,
            _ => OutputKind.DynamicallyLinkedLibrary
        };

        // The library form of each executable compilation without an entry point, so repeated requests
        // for an unchanged project (diagnostics, then code actions) bind it once.
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Compilation, Compilation> s_withoutEntryPoint = new();

        /// <summary>
        /// The project's compilation as diagnostics and Hot Reload need it. An executable whose entry
        /// point is not in the sources known here is analysed as a library: the build generates that
        /// entry point for WPF (App.g.cs, unknown before the first build) and test projects and picks one through StartupObject, so an
        /// error about it (CS5001, CS0017, BC30420) would be false, and would refuse every Hot Reload
        /// delta. Top-level statements are an entry point, so they keep the executable kind.
        /// </summary>
        static async Task<Compilation?> GetAnalysisCompilationAsync(Project project, CancellationToken cancellationToken)
        {
            var compilation = await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
            await LogFailedGeneratorsAsync(project, cancellationToken).ConfigureAwait(false);
            if (compilation is null
                || compilation.Options.OutputKind is not (OutputKind.ConsoleApplication or OutputKind.WindowsApplication)
                || compilation.GetEntryPoint(cancellationToken) is not null)
                return compilation;
            return s_withoutEntryPoint.GetValue(compilation,
                static executable => executable.WithOptions(executable.Options.WithOutputKind(OutputKind.DynamicallyLinkedLibrary)));
        }

        static readonly HashSet<string> s_loggedGeneratorFailures = new(StringComparer.Ordinal);

        /// <summary>
        /// A generator that throws leaves only unknown names in the user's code, and Roslyn keeps the reason (CS8784, CS8785) to itself.
        /// Each one is logged once.
        /// </summary>
        static async Task LogFailedGeneratorsAsync(Project project, CancellationToken cancellationToken)
        {
            var run = await project.GetSourceGeneratorRunResultAsync(cancellationToken).ConfigureAwait(false);
            foreach (var result in run?.Results ?? ImmutableArray<GeneratorRunResult>.Empty)
            {
                if (result.Exception is null)
                    continue;
                var message = $"Source generator '{result.Generator.GetGeneratorType().FullName}' failed in '{project.Name}': {result.Exception.GetType().Name}: {result.Exception.Message}";
                lock (s_loggedGeneratorFailures)
                {
                    if (!s_loggedGeneratorFailures.Add(message))
                        continue;
                }
                System.Diagnostics.Trace.TraceWarning(message);
            }
        }

        static CompilationOptions CreateCompilationOptions(string language, string? nullableContext = null, LanguageServiceProjectSnapshot? snapshot = null)
        {
            CompilationOptions options = language == LanguageNames.VisualBasic
                ? CreateVisualBasicOptions(snapshot)
                : new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(ToOutputKind(snapshot?.OutputType))
                    .WithNullableContextOptions(nullableContext?.Trim().ToLowerInvariant() switch {
                        "enable" => NullableContextOptions.Enable,
                        "warnings" => NullableContextOptions.Warnings,
                        "annotations" => NullableContextOptions.Annotations,
                        _ => NullableContextOptions.Disable,
                    })
                    .WithAllowUnsafe(snapshot?.AllowUnsafeBlocks == true)
                    .WithOverflowChecks(snapshot?.CheckForOverflowUnderflow == true);
            if (snapshot is null) return options;
            var specific = new Dictionary<string, ReportDiagnostic>(StringComparer.OrdinalIgnoreCase);
            void Add(string? values, ReportDiagnostic severity)
            {
                foreach (var value in (values ?? "").Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var id = int.TryParse(value, out var number) ? (language == LanguageNames.VisualBasic ? "BC" : "CS") + number.ToString("D4") : value;
                    specific[id] = severity;
                }
            }
            Add(snapshot.WarningsAsErrors, ReportDiagnostic.Error);
            Add(snapshot.WarningsNotAsErrors, ReportDiagnostic.Warn);
            Add(snapshot.NoWarn, ReportDiagnostic.Suppress);
            // The build adds these inside its compile target, whatever NoWarn says: they tell of reference assemblies that were
            // built for an older .NET.
            if (language == LanguageNames.CSharp)
                Add("1701;1702", ReportDiagnostic.Suppress);
            return options.WithGeneralDiagnosticOption(snapshot.TreatWarningsAsErrors ? ReportDiagnostic.Error : ReportDiagnostic.Default)
                .WithSpecificDiagnosticOptions(specific);
        }

        /// <summary>The options of a Visual Basic build: without the project's imports, <c>Console</c> is an unknown name.</summary>
        static Microsoft.CodeAnalysis.VisualBasic.VisualBasicCompilationOptions CreateVisualBasicOptions(LanguageServiceProjectSnapshot? snapshot)
        {
            var options = new Microsoft.CodeAnalysis.VisualBasic.VisualBasicCompilationOptions(ToOutputKind(snapshot?.OutputType));
            if (snapshot is null)
                return options;
            string Value(string name) => snapshot.VisualBasicOptions.TryGetValue(name, out var value) ? value.Trim() : "";
            bool Is(string name, string value) => string.Equals(Value(name), value, StringComparison.OrdinalIgnoreCase);
            return options
                .WithRootNamespace(Value("RootNamespace"))
                .WithGlobalImports(Microsoft.CodeAnalysis.VisualBasic.GlobalImport.Parse(Value("Import").Split('\n', StringSplitOptions.RemoveEmptyEntries), out _))
                .WithOptionStrict(Is("OptionStrict", "On") ? Microsoft.CodeAnalysis.VisualBasic.OptionStrict.On
                    : Is("OptionStrictType", "Custom") ? Microsoft.CodeAnalysis.VisualBasic.OptionStrict.Custom
                    : Microsoft.CodeAnalysis.VisualBasic.OptionStrict.Off)
                .WithOptionExplicit(!Is("OptionExplicit", "Off"))
                .WithOptionInfer(!Is("OptionInfer", "Off"))
                .WithOptionCompareText(Is("OptionCompare", "Text"))
                // The compiler reads _MyType from these: it decides what the My namespace holds.
                .WithParseOptions(CreateVisualBasicParseOptions(snapshot.LanguageVersion, snapshot.VisualBasicOptions));
        }

        static Microsoft.CodeAnalysis.VisualBasic.VisualBasicParseOptions CreateVisualBasicParseOptions(string? languageVersion, IReadOnlyDictionary<string, string>? visualBasic)
        {
            var options = Microsoft.CodeAnalysis.VisualBasic.VisualBasicParseOptions.Default;
            var version = options.LanguageVersion;
            if (!string.IsNullOrWhiteSpace(languageVersion) && Microsoft.CodeAnalysis.VisualBasic.LanguageVersionFacts.TryParse(languageVersion, ref version))
                options = options.WithLanguageVersion(version);
            return visualBasic != null && visualBasic.TryGetValue("FinalDefineConstants", out var constants)
                ? options.WithPreprocessorSymbols(Microsoft.CodeAnalysis.VisualBasic.VisualBasicCommandLineParser.ParseConditionalCompilationSymbols(constants, out _))
                : options;
        }

        static ParseOptions CreateParseOptions(
            string language,
            string? languageVersion = null,
            IReadOnlyList<string>? preprocessorSymbols = null,
            IReadOnlyDictionary<string, string>? features = null,
            IReadOnlyDictionary<string, string>? visualBasic = null)
        {
            if (language == LanguageNames.VisualBasic)
                return CreateVisualBasicParseOptions(languageVersion, visualBasic);

            var options = Microsoft.CodeAnalysis.CSharp.CSharpParseOptions.Default;
            if (!string.IsNullOrWhiteSpace(languageVersion)
                && Microsoft.CodeAnalysis.CSharp.LanguageVersionFacts.TryParse(languageVersion, out var parsedVersion))
            {
                options = options.WithLanguageVersion(parsedVersion);
            }
            if (features is { Count: > 0 })
                options = options.WithFeatures(features);

            return preprocessorSymbols is { Count: > 0 }
                ? options.WithPreprocessorSymbols(preprocessorSymbols)
                : options;
        }

        /// <summary>
        /// The .NET this host runs on, for loose files and for projects whose references are not resolved yet. All of it:
        /// System.Console alone refers to System.Runtime, and without that every call of it is an error (CS0012).
        /// </summary>
        static IEnumerable<MetadataReference> CreateDefaultMetadataReferences() => s_frameworkAssemblies.Value.Select(GetMetadataReference);

        static readonly Lazy<string[]> s_frameworkAssemblies = new(() =>
            DefaultFrameworkAssemblies.Find(typeof(object).Assembly.Location, Environment.GetEnvironmentVariable("DOTNET_ROOT")));

        // One MetadataReference per file for the whole host, not one per project that references
        // it: 89 projects referencing the same framework and package assemblies read each of them
        // again for every project, and kept a copy of its metadata per compilation. Keyed by the
        // file's size and write time, so a rebuilt project output is read again.
        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Length, long WriteTicks, MetadataReference Reference)> s_metadataReferences =
            new System.Collections.Concurrent.ConcurrentDictionary<string, (long, long, MetadataReference)>(StringComparer.Ordinal);

        static MetadataReference GetMetadataReference(string fileName)
        {
            var file = new FileInfo(fileName);
            long length = file.Length, writeTicks = file.LastWriteTimeUtc.Ticks;
            if (s_metadataReferences.TryGetValue(fileName, out var cached) && cached.Length == length && cached.WriteTicks == writeTicks)
                return cached.Reference;
            // The XML documentation file beside the assembly (reference packs and NuGet packages ship one) is what gives
            // quick info, completion and signature help their summaries for members that are not in the solution.
            var documentationFile = Path.ChangeExtension(fileName, ".xml");
            var reference = File.Exists(documentationFile)
                ? MetadataReference.CreateFromFile(fileName, documentation: XmlDocumentationProvider.CreateFromFile(documentationFile))
                : MetadataReference.CreateFromFile(fileName);
            s_metadataReferences[fileName] = (length, writeTicks, reference);
            return reference;
        }

        static IEnumerable<MetadataReference> CreateMetadataReferences(IReadOnlyList<string> referenceFileNames)
        {
            var resolved = referenceFileNames
                .Where(File.Exists)
                .Select(GetMetadataReference)
                .GroupBy(reference => reference.Display, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToArray();

            // The defaults are a FALLBACK, not a supplement. They are this host's own trusted
            // platform assemblies - implementation assemblies for whatever runtime OpenDevelop
            // itself is running on - whereas a resolved project brings the reference assemblies of
            // the framework it actually targets. Merging the two hands the compiler two assemblies
            // claiming identity System.Runtime, so it cannot settle on a corlib and reports every
            // predefined type as missing: CS0518 "'System.Object' is not defined or imported",
            // on a project whose references had just been resolved correctly (measured: 182
            // references, every file in the project failing).
            //
            // So: use what the project resolved when it resolved anything, and fall back to the
            // host's platform assemblies only when it did not - which is the case this fallback was
            // added for (an unrestored project, or one whose reference resolution is unavailable).
            return resolved.Length > 0 ? resolved : CreateDefaultMetadataReferences();
        }

        // Without the description: Roslyn binds the symbols and reads the documentation for each one, which for a list of 143 items
        // took 19 of 20 seconds where the code is interpreted. ResolveCompletionAsync tells it for the item that is selected.
        static CompletionItem ConvertCompletionItem(RoslynCompletionItem item, string resolveId, ImmutableArray<char> defaultCommitCharacters, CompletionSymbolDetails? details)
        {
            var insertionText = item.Properties.TryGetValue("InsertionText", out var value)
                ? value
                : item.DisplayText;
            var (detail, type, isObsolete) = details?.Describe(item) ?? default;

            return new CompletionItem(
                DisplayTextOf(item),
                insertionText,
                description: null,
                item.Tags.FirstOrDefault(),
                item.Tags.ToArray())
            {
                FilterText = item.FilterText,
                SortText = SortTextOf(item),
                Preselect = item.Rules.MatchPriority >= MatchPriority.Preselect,
                ResolveId = resolveId,
                LabelDetail = detail,
                LabelDescription = LabelDescriptionOf(item) ?? type,
                CommitCharacters = CommitCharactersOf(item, defaultCommitCharacters),
                // Roslyn's flag for it is internal; besides snippets only these items have an inline description.
                NeedsImport = item.InlineDescription.Length > 0 && !item.Tags.Contains("Snippet"),
                IsDeprecated = isObsolete || IsDeprecated(item),
            };
        }

        static LanguageDiagnostic ConvertDiagnostic(RoslynDiagnostic diagnostic)
        {
            return new LanguageDiagnostic(
                diagnostic.Id,
                diagnostic.GetMessage(),
                ConvertSeverity(diagnostic.Severity),
                ConvertLineSpan(diagnostic.Location.GetLineSpan()));
        }

        /// <summary>
        /// The Razor file whose generated C# holds the location, or null. That C# exists only in memory, so it must never be
        /// a navigation target. Its first line names the file: <c>#pragma checksum "/app/Home.razor" "{...}" "..."</c>. Empty
        /// for the second, declarations-only file newer generators write (<c>Home_razor.decl.g.cs</c>), which names none;
        /// callers drop a target without a file, and the same class is in the first one.
        /// </summary>
        static string? RazorFileOf(Location location)
        {
            if (location.SourceTree is not { } tree
                || !tree.FilePath.EndsWith(".g.cs", StringComparison.Ordinal)
                || !tree.FilePath.Contains("_razor.", StringComparison.Ordinal) && !tree.FilePath.Contains("_cshtml.", StringComparison.Ordinal))
                return null;
            foreach (var line in tree.GetText().Lines.Take(5))
            {
                var parts = line.ToString().Split('"');
                if (parts.Length > 2 && parts[0].TrimStart().StartsWith("#pragma checksum", StringComparison.Ordinal))
                    return parts[1];
            }
            return "";
        }

        static NavigationTarget ConvertLocationToNavigationTarget(Location location)
        {
            var lineSpan = location.GetLineSpan();
            if (RazorFileOf(location) is { } razorFile)
            {
                // Code copied from the Razor file has its position there; the rest (a component's class) is the file itself.
                var mapped = location.GetMappedLineSpan();
                lineSpan = mapped.HasMappedPath ? mapped : new FileLinePositionSpan(razorFile, default, default);
            }
            var span = ConvertLineSpan(lineSpan);
            return new NavigationTarget(
                lineSpan.Path,
                span.Start,
                span);
        }

        static TextEdit ConvertTextChange(SourceText sourceText, Microsoft.CodeAnalysis.Text.TextChange change)
        {
            return new TextEdit(
                ConvertLineSpan(sourceText.Lines.GetLinePositionSpan(change.Span)),
                change.NewText ?? string.Empty);
        }

        static DiagnosticSeverity ConvertSeverity(Microsoft.CodeAnalysis.DiagnosticSeverity severity)
        {
            return severity switch
            {
                Microsoft.CodeAnalysis.DiagnosticSeverity.Hidden => DiagnosticSeverity.Hidden,
                Microsoft.CodeAnalysis.DiagnosticSeverity.Info => DiagnosticSeverity.Info,
                Microsoft.CodeAnalysis.DiagnosticSeverity.Warning => DiagnosticSeverity.Warning,
                Microsoft.CodeAnalysis.DiagnosticSeverity.Error => DiagnosticSeverity.Error,
                _ => DiagnosticSeverity.Info
            };
        }

        static async Task<TextSpan> ConvertSpanAsync(Document document, RoslynTextSpan span, CancellationToken cancellationToken)
        {
            var text = await document.GetTextAsync(cancellationToken);
            return ConvertLineSpan(text.Lines.GetLinePositionSpan(span));
        }

        static TextSpan ConvertLineSpan(FileLinePositionSpan span)
        {
            return ConvertLineSpan(span.Span);
        }

        static TextSpan ConvertLineSpan(LinePositionSpan span)
        {
            return new TextSpan(
                new TextPosition(span.Start.Line + 1, span.Start.Character + 1),
                new TextPosition(span.End.Line + 1, span.End.Character + 1));
        }

        static RoslynTextSpan ToRoslynSpan(SourceText sourceText, TextSpan span)
        {
            var start = sourceText.Lines.GetPosition(new LinePosition(span.Start.Line - 1, span.Start.Column - 1));
            var end = sourceText.Lines.GetPosition(new LinePosition(span.End.Line - 1, span.End.Column - 1));
            return RoslynTextSpan.FromBounds(start, end);
        }
    }

    /// <summary>Snapshot of <see cref="CSharpVBLanguageService"/>'s workspace state for one
    /// file - see <see cref="CSharpVBLanguageService.GetWorkspaceStatus"/> for what the flags
    /// mean and why cross-file callers must wait for <see cref="LanguageWorkspaceStatus.HasRealProject"/>.</summary>
    public sealed record LanguageWorkspaceStatus(
        bool HasRealProject,
        string? ProjectFileName,
        int TrackedProjectCount);
}
