#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.LanguageServices.Protocol
{
    /// <summary>IDE-facing service backed exclusively by one remote workspace.</summary>
    public sealed class RemoteLanguageService : ILanguageService, ILanguageServerFeatures, IDisposable
    {
        readonly object sync = new();
        readonly Dictionary<DocumentId, string> buffers = new();
        readonly Dictionary<DocumentId, WorkspaceDocumentInfo> states = new();
        readonly Func<DocumentId, CancellationToken, Task> refreshProject;
        Task updates = Task.CompletedTask;
        Task solutionProjects = Task.CompletedTask;
        long workspaceRevision;
        long workspaceEpoch;
        bool disposed;
        public IRoslynLanguageProtocol Protocol { get; }

        public RemoteLanguageService(IRoslynLanguageProtocol protocol, Func<DocumentId, CancellationToken, Task> refreshProject)
        {
            Protocol = protocol ?? throw new ArgumentNullException(nameof(protocol));
            this.refreshProject = refreshProject ?? throw new ArgumentNullException(nameof(refreshProject));
        }

        static TextDocumentIdentifier Document(DocumentId id) => new(id.FileName, id.TargetFramework);
        public WorkspaceDocumentInfo? GetWorkspaceDocumentInfo(DocumentId id)
        {
            lock (sync) return states.TryGetValue(id, out var state) ? state : null;
        }
        public DocumentReadiness GetDocumentReadiness(DocumentId id) => GetWorkspaceDocumentInfo(id)?.Readiness ?? DocumentReadiness.Unknown;
        public long GetWorkspaceRevision() => Interlocked.Read(ref workspaceRevision);

        public Task UpsertDocumentAsync(DocumentId id, string text, CancellationToken token)
        {
            lock (sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                var file = new DocumentId(id.FileName);
                // Every editor feature sends the whole text before its own request, so one typing pause used to send
                // the same text about ten times (doc/technotes/avalonedit-performance.md). A state for this id exists
                // only after the host answered for exactly the buffered text, and it is dropped whenever the host
                // may have reread the file (a new text, a project load, a solution close), so it proves the host
                // holds this text already.
                if (states.ContainsKey(id) && buffers.TryGetValue(file, out var current) && string.Equals(current, text, StringComparison.Ordinal))
                    return Task.CompletedTask;
                Interlocked.Increment(ref workspaceRevision);
                buffers[file] = text;
                foreach (var key in new List<DocumentId>(states.Keys))
                    if (StringComparer.OrdinalIgnoreCase.Equals(key.FileName, id.FileName)) states.Remove(key);
                // Every later request waits for this update. Only the caller's waiting is cancelled: when the update itself was,
                // the foldings and the navigation bar of a file were lost to the highlighting giving up its older request.
                updates = SendUpdateAsync(updates, id, text, CancellationToken.None);
                _ = updates.ContinueWith(static update => _ = update.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                return token.CanBeCanceled ? updates.WaitAsync(token) : updates;
            }
        }

        readonly object loadTimingSync = new();
        long loadWaitTicks, loadRpcTicks;
        int loadTimingGeneration;

        /// <summary>Starts a fresh set of project-load timings for one solution-push phase.</summary>
        public void ResetLoadTimings()
        {
            lock (loadTimingSync)
            {
                loadTimingGeneration++;
                loadWaitTicks = 0;
                loadRpcTicks = 0;
            }
        }

        /// <summary>Gets aggregate queue-wait and RPC durations for the current solution-push phase.</summary>
        public (long WaitTicks, long RpcTicks) GetLoadTimings()
        {
            lock (loadTimingSync)
                return (loadWaitTicks, loadRpcTicks);
        }

        public Task LoadProjectAsync(LanguageServiceProjectSnapshot snapshot, CancellationToken token) =>
            LoadProjectsAsync(new[] { snapshot }, token);

        /// <summary>Loads several projects in one request (<c>roslyn/projects/load</c>).</summary>
        public Task LoadProjectsAsync(IReadOnlyList<LanguageServiceProjectSnapshot> snapshots, CancellationToken token)
        {
            lock (sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                Interlocked.Increment(ref workspaceRevision);
                return updates = LoadProjectCoreAsync(updates, snapshots, token);
            }
        }

        /// <summary>
        /// The workspace epoch: <see cref="CloseSolutionAsync"/> advances it under the same lock that queues the close. A
        /// solution push records it when the solution opens and loads through <see cref="TryLoadProjectsAsync"/>, so a load
        /// that is not yet queued when its solution closes is refused instead of landing in the next solution's workspace.
        /// That is what lets the close be queued at once, ahead of the next solution's documents, rather than after the
        /// previous push has finished (which let it dispose the host under those documents' requests and clear their
        /// buffers).
        /// </summary>
        public long WorkspaceEpoch
        {
            get { lock (sync) return workspaceEpoch; }
        }

        /// <summary>
        /// <see cref="LoadProjectsAsync"/> for a solution push: queues the load only while <paramref name="epoch"/> is still
        /// the current <see cref="WorkspaceEpoch"/>, and returns false (sending nothing) once the solution has closed.
        /// </summary>
        public Task<bool> TryLoadProjectsAsync(IReadOnlyList<LanguageServiceProjectSnapshot> snapshots, long epoch, CancellationToken token)
        {
            lock (sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (epoch != workspaceEpoch)
                    return Task.FromResult(false);
                Interlocked.Increment(ref workspaceRevision);
                var load = updates = LoadProjectCoreAsync(updates, snapshots, token);
                return LoadedAsync(load);
            }

            static async Task<bool> LoadedAsync(Task load)
            {
                await load.ConfigureAwait(false);
                return true;
            }
        }

        /// <summary>What the host is about to get, for the log: a project without its analyzers or references explains missing diagnostics.</summary>
        internal static string DescribeLoad(LanguageServiceProjectSnapshot snapshot)
        {
            var packageAnalyzers = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in snapshot.AnalyzerAssemblyFileNames)
                if (path.IndexOf("Microsoft.NET", StringComparison.OrdinalIgnoreCase) < 0) // the SDK's and the targeting pack's
                    packageAnalyzers.Add(System.IO.Path.GetFileName(path));
            return $"Roslyn load: {snapshot.ProjectFileName} ({snapshot.TargetFramework}): {snapshot.DocumentFileNames.Count} documents, "
                + $"{snapshot.MetadataReferenceFileNames.Count} references, {snapshot.AnalyzerAssemblyFileNames.Count} analyzers"
                + (packageAnalyzers.Count == 0 ? "" : ", from packages: " + string.Join(", ", packageAnalyzers));
        }

        async Task LoadProjectCoreAsync(Task previous, IReadOnlyList<LanguageServiceProjectSnapshot> snapshots, CancellationToken token)
        {
            int timingGeneration;
            lock (loadTimingSync)
                timingGeneration = loadTimingGeneration;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try { await previous.ConfigureAwait(false); } catch { }
            AddLoadTiming(timingGeneration, watch.ElapsedTicks, rpc: false);
            watch.Restart();
            foreach (var snapshot in snapshots)
                LoggingService.Debug(DescribeLoad(snapshot));
            if (snapshots.Count == 1)
                await Protocol.RoslynProjectLoadAsync(snapshots[0], token).ConfigureAwait(false);
            else
                await Protocol.RoslynProjectsLoadAsync(snapshots, token).ConfigureAwait(false);
            AddLoadTiming(timingGeneration, watch.ElapsedTicks, rpc: true);
            // Loading a project reads only its own documents from disk, so only its buffers need
            // restoring. Restoring every open buffer after every project made the solution push
            // cost (projects x open documents) round trips (doc/technotes/fast-mode.md).
            var documents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var snapshot in snapshots)
                documents.UnionWith(snapshot.DocumentFileNames);
            KeyValuePair<DocumentId, string>[] current;
            lock (sync)
            {
                current = new List<KeyValuePair<DocumentId, string>>(buffers).FindAll(buffer => documents.Contains(buffer.Key.FileName)).ToArray();
                foreach (var key in new List<DocumentId>(states.Keys))
                    if (documents.Contains(key.FileName)) states.Remove(key);
            }
            // Project preparation reads disk. Restore unsaved buffers after it, in the same
            // ordered stream used by editor updates and solution close.
            foreach (var buffer in current)
                await SendUpdateAsync(Task.CompletedTask, buffer.Key, buffer.Value, token).ConfigureAwait(false);
        }

        void AddLoadTiming(int timingGeneration, long ticks, bool rpc)
        {
            lock (loadTimingSync)
            {
                if (timingGeneration != loadTimingGeneration)
                    return;
                if (rpc)
                    loadRpcTicks += ticks;
                else
                    loadWaitTicks += ticks;
            }
        }

        /// <summary>
        /// Announces a solution whose projects are on their way through <see cref="TryLoadProjectsAsync"/>:
        /// <paramref name="projectsQueued"/> completes once all of them are loaded or the push gave up. Until then the
        /// workspace holds little more than the projects of open documents, so solution-wide answers (references, rename,
        /// derived types, member lookup) wait for it instead of coming back silently incomplete. A close forgets it.
        /// </summary>
        public void BeginSolutionLoad(Task projectsQueued)
        {
            lock (sync) solutionProjects = projectsQueued ?? Task.CompletedTask;
        }

        async Task WaitForSolutionProjectsAsync(CancellationToken token)
        {
            Task projects;
            lock (sync) projects = solutionProjects;
            try { await projects.WaitAsync(token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch { } // a failed push is reported by its owner; answer from what did load
        }

        async Task<T> SolutionQuery<T>(DocumentId id, Func<Task<ProtocolResult<T>>> request, CancellationToken token)
        {
            await WaitForSolutionProjectsAsync(token).ConfigureAwait(false);
            return await Query(id, request).ConfigureAwait(false);
        }

        public Task CloseSolutionAsync(CancellationToken token)
        {
            lock (sync)
            {
                buffers.Clear();
                states.Clear();
                Interlocked.Increment(ref workspaceRevision);
                workspaceEpoch++;
                solutionProjects = Task.CompletedTask;
                return updates = CloseSolutionCoreAsync(updates, token);
            }
        }

        async Task CloseSolutionCoreAsync(Task previous, CancellationToken token)
        {
            try { await previous.ConfigureAwait(false); } catch { }
            await Protocol.RoslynSolutionClosedAsync(token).ConfigureAwait(false);
        }

        /// <summary>Whether an editor sent the text of this file, which the host has instead of the one on disk.</summary>
        public bool HasEditorText(string fileName)
        {
            lock (sync) return buffers.ContainsKey(new DocumentId(fileName));
        }

        /// <summary>
        /// Lets the host read these files from disk again. The text that an open editor sent stays; that of a closed one is forgotten.
        /// </summary>
        /// <returns>Whether the host has other text now.</returns>
        public Task<bool> ReadFilesAgainAsync(IEnumerable<string> fileNames, Func<string, bool> isOpen, CancellationToken token)
        {
            lock (sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                var files = new List<string>();
                foreach (var fileName in fileNames)
                {
                    var id = new DocumentId(fileName);
                    if (buffers.ContainsKey(id) && isOpen(fileName))
                        continue;
                    buffers.Remove(id);
                    files.Add(fileName);
                }
                if (files.Count == 0)
                    return Task.FromResult(false);
                var closed = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
                foreach (var key in new List<DocumentId>(states.Keys))
                    if (closed.Contains(key.FileName)) states.Remove(key);
                var reading = ReadFilesAgainCoreAsync(updates, files, workspaceEpoch, token);
                updates = reading;
                return reading;
            }
        }

        async Task<bool> ReadFilesAgainCoreAsync(Task previous, IReadOnlyList<string> files, long epoch, CancellationToken token)
        {
            try { await previous.ConfigureAwait(false); } catch { }
            lock (sync)
                if (disposed || epoch != workspaceEpoch)
                    return false;
            if (!await Protocol.RoslynFilesChangedAsync(files, token).ConfigureAwait(false))
                return false;
            Interlocked.Increment(ref workspaceRevision);
            return true;
        }

        async Task SendUpdateAsync(Task previous, DocumentId id, string text, CancellationToken token)
        {
            // A failed update must be observed by its caller, but must not poison all subsequent
            // full-text updates. Recovery retains the latest parent-owned text for replay.
            try { await previous.ConfigureAwait(false); } catch { }
            lock (sync)
                if (!buffers.TryGetValue(new DocumentId(id.FileName), out var latest) || latest != text)
                    return; // The update with the newer text follows, or the solution was closed.
            await Protocol.TextDocumentDidChangeAsync(Document(id), text, token).ConfigureAwait(false);
            var state = await Protocol.RoslynDocumentStatusAsync(Document(id), token).ConfigureAwait(false);
            lock (sync)
                if (!disposed && state != null && buffers.TryGetValue(new DocumentId(id.FileName), out var current) && current == text)
                    states[id] = state;
        }

        /// <summary>A file of a project to read: nobody can act on an error or a fix in it.</summary>
        static bool IsToReadOnly(DocumentId id) => Project.ReadOnlyProjects.Find(id.FileName) != null;

        async Task<T> Query<T>(DocumentId id, Func<Task<ProtocolResult<T>>> request) => (await QueryResult(id, request).ConfigureAwait(false)).Value;

        async Task<ProtocolResult<T>> QueryResult<T>(DocumentId id, Func<Task<ProtocolResult<T>>> request)
        {
            Task pending;
            lock (sync) pending = updates;
            // An update that failed is its sender's error; the text reaches the next host with the replay.
            try { await pending.ConfigureAwait(false); } catch { }
            var result = await request().ConfigureAwait(false);
            lock (sync)
            {
                if (states.TryGetValue(id, out var state)) states[id] = state with { Readiness = result.Readiness };
            }
            return result;
        }

        public void OnTextChanged(DocumentId id, TextChange change)
        {
            Task pending;
            lock (sync)
            {
                if (!buffers.TryGetValue(new DocumentId(id.FileName), out var text)) return;
                int start = Offset(text, change.Span.Start), end = Offset(text, change.Span.End);
                pending = UpsertDocumentAsync(id, text.Substring(0, start) + change.NewText + text.Substring(end), CancellationToken.None);
            }
            _ = ObserveUpdateAsync(pending);
        }

        static async Task ObserveUpdateAsync(Task task)
        {
            try { await task.ConfigureAwait(false); }
            catch (Exception ex) { ICSharpCode.Core.LoggingService.Warn("Roslyn document update failed: " + ex.Message); }
        }

        static int Offset(string text, TextPosition position)
        {
            int offset = 0;
            for (int line = 1; line < position.Line; line++)
            {
                while (offset < text.Length && text[offset] != '\r' && text[offset] != '\n') offset++;
                if (offset == text.Length) throw new ArgumentOutOfRangeException(nameof(position));
                if (text[offset++] == '\r' && offset < text.Length && text[offset] == '\n') offset++;
            }
            int end = offset;
            while (end < text.Length && text[end] != '\r' && text[end] != '\n') end++;
            if (position.Column - 1 > end - offset) throw new ArgumentOutOfRangeException(nameof(position));
            return offset + position.Column - 1;
        }

        public Task<CompletionResult> GetCompletionsAsync(DocumentId id, int offset, CancellationToken token) => Query(id, () => Protocol.TextDocumentCompletionAsync(Document(id), offset, token));
        public Task<QuickInfo?> GetQuickInfoAsync(DocumentId id, int offset, CancellationToken token) => Query(id, () => Protocol.TextDocumentHoverAsync(Document(id), offset, token));

        /// <summary>
        /// None for a file whose project is still on its way with its solution: checked without the project's references and global usings,
        /// nearly every name in it is unknown. <see cref="LanguageWorkspaceChangedMessageEventArgs"/> tells when to ask again.
        /// </summary>
        public async Task<IReadOnlyList<LanguageDiagnostic>> GetDiagnosticsAsync(DocumentId id, CancellationToken token)
        {
            if (IsToReadOnly(id))
                return Array.Empty<LanguageDiagnostic>();
            bool projectsArrive;
            lock (sync) projectsArrive = !solutionProjects.IsCompleted; // Before the request, whose answer may be older than the last project.
            var result = await QueryResult(id, () => Protocol.TextDocumentDiagnosticsAsync(Document(id), token)).ConfigureAwait(false);
            return projectsArrive && result.Readiness == DocumentReadiness.Loading ? Array.Empty<LanguageDiagnostic>() : result.Value;
        }

        public Task<IReadOnlyList<NavigationTarget>> GoToDefinitionAsync(DocumentId id, int offset, CancellationToken token) => Query(id, () => Protocol.TextDocumentDefinitionAsync(Document(id), offset, token));
        public Task<SymbolReferencesResult?> FindReferencesAsync(DocumentId id, int offset, CancellationToken token) => SolutionQuery(id, () => Protocol.TextDocumentReferencesAsync(Document(id), offset, token), token);
        public Task<IReadOnlyList<TextEdit>> FormatAsync(DocumentId id, TextSpan? span, CancellationToken token) => FormatAsync(id, span, null, token);
        public Task<IReadOnlyList<TextEdit>> FormatAsync(DocumentId id, TextSpan? span, TypingOptions? editor, CancellationToken token) => Query(id, () => Protocol.TextDocumentFormattingAsync(Document(id), span, token, editor));
        public Task<IReadOnlyList<TextEdit>> OrganizeImportsAsync(DocumentId id, CancellationToken token) => Query(id, () => Protocol.RoslynOrganizeImportsAsync(Document(id), token));
        public Task<IReadOnlyList<DocumentOutlineNode>> GetDocumentOutlineAsync(DocumentId id, CancellationToken token) => Query(id, () => Protocol.TextDocumentSymbolAsync(Document(id), token));
        public Task<IReadOnlyDictionary<string, IReadOnlyList<TextEdit>>> RenameSymbolAsync(DocumentId id, int offset, string newName, CancellationToken token, bool renameOverloads = false, bool renameInStrings = false, bool renameInComments = false) => SolutionQuery(id, () => Protocol.TextDocumentRenameAsync(Document(id), offset, newName, token, renameOverloads, renameInStrings, renameInComments), token);
        public Task<string?> GetSymbolNameAsync(DocumentId id, int offset, CancellationToken token) => Query(id, () => Protocol.RoslynSymbolNameAsync(Document(id), offset, token));
        public Task<SymbolKindInfo?> GetSymbolKindAsync(DocumentId id, int offset, CancellationToken token) => Query(id, () => Protocol.RoslynSymbolKindAsync(Document(id), offset, token));
        public Task<IReadOnlyList<SemanticToken>> GetSemanticTokensAsync(DocumentId id, CancellationToken token) => Query(id, () => Protocol.TextDocumentSemanticTokensAsync(Document(id), token));
        public Task<bool> IsValidIdentifierAsync(DocumentId id, string name, CancellationToken token) => Protocol.RoslynValidIdentifierAsync(Document(id), name, token);
        public Task<IReadOnlyList<CodeActionInfo>> GetCodeActionsAsync(DocumentId id, TextSpan span, CancellationToken token) => IsToReadOnly(id)
            ? Task.FromResult<IReadOnlyList<CodeActionInfo>>(Array.Empty<CodeActionInfo>())
            : Query(id, () => Protocol.TextDocumentCodeActionAsync(Document(id), span, token));
        public Task<IReadOnlyDictionary<string, IReadOnlyList<TextEdit>>> ApplyCodeActionAsync(DocumentId id, string actionId, CancellationToken token) => Query(id, () => Protocol.CodeActionApplyAsync(Document(id), actionId, token));
        public Task<ExtractInterfaceInfo?> GetExtractInterfaceInfoAsync(DocumentId id, int offset, CancellationToken token) => Query(id, () => Protocol.RoslynExtractInterfaceInfoAsync(Document(id), offset, token));
        public Task<ExtractInterfaceResult?> ExtractInterfaceAsync(DocumentId id, int offset, string interfaceName, IReadOnlyList<string> memberIds, bool addInterfaceToClass, bool includeComments, CancellationToken token) => Query(id, () => Protocol.RoslynExtractInterfaceApplyAsync(Document(id), offset, interfaceName, memberIds, addInterfaceToClass, includeComments, token));
        public Task<SymbolHierarchyResult?> GetBaseSymbolsAsync(DocumentId id, int offset, CancellationToken token) => Query(id, () => Protocol.TypeHierarchySupertypesAsync(Document(id), offset, token));
        public Task<SymbolHierarchyResult?> GetDerivedSymbolsAsync(DocumentId id, int offset, CancellationToken token) => SolutionQuery(id, () => Protocol.TypeHierarchySubtypesAsync(Document(id), offset, token), token);
        public Task<string?> GetHelpKeywordAsync(DocumentId id, int offset, CancellationToken token) => Query(id, () => Protocol.RoslynHelpKeywordAsync(Document(id), offset, token));
        public Task<MetadataSymbol?> GetMetadataSymbolAsync(DocumentId id, int offset, CancellationToken token) => Query(id, () => Protocol.RoslynMetadataSymbolAsync(Document(id), offset, token));
        public Task<string?> GetContainingTypeNameAsync(DocumentId id, int offset, CancellationToken token) => Query(id, () => Protocol.RoslynContainingTypeAsync(Document(id), offset, token));

        #region ILanguageServerFeatures
        public IReadOnlyCollection<char> CompletionTriggerCharacters { get; } = Roslyn.CSharpVBLanguageService.CompletionTriggers.ToCharArray();
        public IReadOnlyCollection<char> SignatureTriggerCharacters { get; } = Roslyn.CSharpVBLanguageService.SignatureTriggers.ToCharArray();
        public IReadOnlyCollection<char> FormattingTriggerCharacters { get; } = Roslyn.CSharpVBLanguageService.FormattingTriggers.ToCharArray();
        public IReadOnlyCollection<char> TypingCharacters { get; } = Roslyn.CSharpVBLanguageService.CompletedCharacters.ToCharArray();

        public Task<CompletionResult> GetCompletionsAsync(DocumentId id, int offset, char typedCharacter, CancellationToken token) => Query(id, () => Protocol.TextDocumentCompletionAsync(Document(id), offset, token, typedCharacter));
        public async Task<CompletionItem> ResolveCompletionAsync(CompletionItem item, CancellationToken token) =>
            (item.ResolveId is { } itemId ? await Protocol.CompletionItemResolveAsync(itemId, token).ConfigureAwait(false) : null) ?? item;
        public Task<SignatureHelpResult?> GetSignatureHelpAsync(DocumentId id, int offset, CancellationToken token) => Query(id, () => Protocol.TextDocumentSignatureHelpAsync(Document(id), offset, token));
        public Task<IReadOnlyList<TextSpan>> GetDocumentHighlightsAsync(DocumentId id, int offset, CancellationToken token) => Query(id, () => Protocol.TextDocumentHighlightAsync(Document(id), offset, token));
        public Task<IReadOnlyList<TextSpan>?> GetFoldingRangesAsync(DocumentId id, CancellationToken token) => Query(id, () => Protocol.TextDocumentFoldingRangeAsync(Document(id), token));
        public Task<IReadOnlyList<InlayHint>> GetInlayHintsAsync(DocumentId id, CancellationToken token) => Query(id, () => Protocol.TextDocumentInlayHintAsync(Document(id), token));
        public Task<IReadOnlyList<DocumentLink>> GetDocumentLinksAsync(DocumentId id, CancellationToken token) => Task.FromResult<IReadOnlyList<DocumentLink>>(Array.Empty<DocumentLink>());
        public Task<string?> ResolveDocumentLinkAsync(DocumentLink link, CancellationToken token) => Task.FromResult(link.Target);
        public Task<IReadOnlyList<NavigationTarget>> GoToImplementationAsync(DocumentId id, int offset, CancellationToken token) => SolutionQuery(id, () => Protocol.TextDocumentImplementationAsync(Document(id), offset, token), token);
        public Task<IReadOnlyList<NavigationTarget>> GoToTypeDefinitionAsync(DocumentId id, int offset, CancellationToken token) => Query(id, () => Protocol.TextDocumentTypeDefinitionAsync(Document(id), offset, token));
        public Task<SymbolHierarchyResult?> GetCallHierarchyAsync(DocumentId id, int offset, bool incoming, CancellationToken token) => SolutionQuery(id, () => Protocol.CallHierarchyAsync(Document(id), offset, incoming, token), token);
        public Task<IReadOnlyList<TextEdit>> FormatOnTypeAsync(DocumentId id, int offset, char typedCharacter, CancellationToken token) => FormatOnTypeAsync(id, offset, typedCharacter, null, token);
        public Task<IReadOnlyList<TextEdit>> FormatOnTypeAsync(DocumentId id, int offset, char typedCharacter, TypingOptions? editor, CancellationToken token) => Query(id, () => Protocol.TextDocumentOnTypeFormattingAsync(Document(id), offset, typedCharacter, token, editor));
        public Task<TypingResult?> CompleteTypingAsync(DocumentId id, int offset, char typedCharacter, TypingOptions options, CancellationToken token) => Query(id, () => Protocol.RoslynCompleteTypingAsync(Document(id), offset, typedCharacter, options, token));
        /// <summary>Nothing depends on the file on disk: the host has the editor's text.</summary>
        public Task NotifySavedAsync(string fileName) => Task.CompletedTask;
        public async Task<IReadOnlyList<SymbolNavigationNode>> FindWorkspaceSymbolsAsync(string query, CancellationToken token)
        {
            await WaitForSolutionProjectsAsync(token).ConfigureAwait(false);
            Task pending;
            lock (sync) pending = updates;
            await pending.ConfigureAwait(false);
            return await Protocol.WorkspaceSymbolAsync(query, token).ConfigureAwait(false);
        }
        #endregion

        public Task RefreshProjectAsync(DocumentId id, CancellationToken token)
        {
            lock (sync) ObjectDisposedException.ThrowIf(disposed, this);
            return refreshProject(id, token);
        }
        public async Task<IReadOnlyList<NavigationTarget>> FindMemberAsync(string typeFullName, string methodName, int? parameterCount, CancellationToken token)
        {
            await WaitForSolutionProjectsAsync(token).ConfigureAwait(false);
            Task pending;
            lock (sync) pending = updates;
            await pending.ConfigureAwait(false);
            return (await Protocol.RoslynFindMemberAsync(typeFullName, methodName, parameterCount, token).ConfigureAwait(false)).Value;
        }
        public async Task<LensDocumentResult> GetLensDocumentAsync(DocumentId id, CancellationToken token)
        {
            // Counted while projects are still missing, every number is too low, and the whole file is counted again afterwards.
            await WaitForSolutionProjectsAsync(token).ConfigureAwait(false);
            Task pending;
            lock (sync) pending = updates;
            await pending.ConfigureAwait(false);
            return await Protocol.RoslynLensDocumentAsync(Document(id), token).ConfigureAwait(false);
        }
        public void Dispose()
        {
            lock (sync)
            {
                if (disposed) return;
                disposed = true;
                buffers.Clear();
                states.Clear();
            }
            (Protocol as IDisposable)?.Dispose();
        }
    }
}
