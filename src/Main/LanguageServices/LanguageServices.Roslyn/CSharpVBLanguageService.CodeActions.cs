#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Composition.Hosting;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CodeRefactorings;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Host.Mef;

namespace ICSharpCode.SharpDevelop.LanguageServices.Roslyn
{
    // Roslyn-native code fixes (externals/OpenDevelop/doc/technotes/language-services.md §8.3). Split into its own partial-class
    // file since it's a self-contained concern (MEF provider discovery) with its own lifecycle
    // state, not because CSharpVBLanguageService.cs was reorganized.
    public sealed partial class CSharpVBLanguageService
    {
        // Built lazily and kept for this service's lifetime: composing a CompositionHost over
        // every MefHostServices.DefaultAssemblies (the same assembly set the Roslyn Workspace
        // itself composes from, externals/OpenDevelop/doc/technotes/language-services.md §8.3) isn't free, and the set of
        // available CodeFixProviders can't change without a process restart anyway.
        CompositionHost? _codeFixHost;

        const string FixOrigin = "fix";
        const string RefactorOrigin = "refactor";

        public async Task<IReadOnlyList<CodeActionInfo>> GetCodeActionsAsync(DocumentId documentId, TextSpan span, CancellationToken cancellationToken)
        {
            var document = await GetOrLoadDocumentAsync(documentId, cancellationToken);
            if (document is null)
                return Array.Empty<CodeActionInfo>();

            var sourceText = await document.GetTextAsync(cancellationToken);
            var roslynSpan = ToRoslynSpan(sourceText, span);
            var actions = await ComputeCodeActionsAsync(document, roslynSpan, cancellationToken);
            return actions.Select(pair => new CodeActionInfo(pair.Key, pair.Value.Title)).ToArray();
        }

        /// <summary>
        /// A listed code action: the leaf Roslyn action to run, and the title shown for it. A registered
        /// action that is only a container of <see cref="CodeAction.NestedActions"/> (a choice such as a
        /// modifier, or the sub-options of a refactoring) cannot be applied itself - Roslyn throws
        /// <see cref="NotSupportedException"/> from <c>GetOperationsAsync</c> - so it is listed as one entry
        /// per leaf, titled <c>Parent &gt; Child</c>.
        /// </summary>
        internal readonly record struct ListedCodeAction(string Title, CodeAction Action);

        internal static IEnumerable<ListedCodeAction> FlattenCodeAction(CodeAction action, string? parentTitle = null)
        {
            var title = parentTitle is null ? action.Title : parentTitle + " > " + action.Title;
            if (action.NestedActions.IsDefaultOrEmpty)
            {
                yield return new ListedCodeAction(title, action);
                yield break;
            }
            foreach (var child in action.NestedActions)
                foreach (var leaf in FlattenCodeAction(child, title))
                    yield return leaf;
        }

        async Task<Dictionary<string, ListedCodeAction>> ComputeCodeActionsAsync(
            Microsoft.CodeAnalysis.Document document, Microsoft.CodeAnalysis.Text.TextSpan roslynSpan,
            CancellationToken cancellationToken)
        {
            var sourceText = await document.GetTextAsync(cancellationToken);
            var diagnostics = await ComputeRoslynDiagnosticsAsync(document, cancellationToken);
            var applicableDiagnostics = diagnostics.Where(d => d.Location.SourceSpan.IntersectsWith(roslynSpan)).ToImmutableArray();

            // The providers the analyzer packages of this project ship (StyleCop.Analyzers.CodeFixes.dll, Roslynator.Analyzers, ...).
            var projectProviders = GetProjectAnalyzerProviders(document.Project);

            // (origin, action, external, span) in registration order: quick fixes first, then refactorings. "External" marks
            // what does not come from Roslyn itself (Roslynator, a project's analyzer packages), which is de-duplicated below;
            // span is what the action was registered for (the diagnostic's span for a fix, the request span for a refactoring),
            // so two diagnostics of one rule at different places are never taken for the same fix.
            var registeredActions = new List<(string Origin, CodeAction Action, bool External, Microsoft.CodeAnalysis.Text.TextSpan Span)>();
            var fixProviders = GetCodeFixProviders(document.Project.Language)
                .Select(provider => (Provider: provider, External: RoslynatorProviders.IsRoslynator(provider)))
                .Concat(projectProviders.Fixes.Select(provider => (Provider: provider, External: true)))
                .ToArray();
            foreach (var (provider, external) in fixProviders)
            {
                var providerDiagnostics = applicableDiagnostics
                    .Where(d => provider.FixableDiagnosticIds.Contains(d.Id))
                    .ToImmutableArray();
                if (providerDiagnostics.IsEmpty)
                    continue;

                // One CodeFixContext per distinct diagnostic span - a provider expects every
                // diagnostic passed to a single context to share the same span (that's the
                // contract CodeFixContext documents), which isn't guaranteed across diagnostics
                // from different providers/rules that both happen to touch this range.
                foreach (var diagnosticsAtSpan in providerDiagnostics.GroupBy(d => d.Location.SourceSpan))
                {
                    var context = new CodeFixContext(
                        document,
                        diagnosticsAtSpan.Key,
                        diagnosticsAtSpan.ToImmutableArray(),
                        (action, _) => registeredActions.Add((FixOrigin, action, external, diagnosticsAtSpan.Key)),
                        cancellationToken);

                    try
                    {
                        await provider.RegisterCodeFixesAsync(context);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        System.Diagnostics.Trace.TraceWarning($"CodeFixProvider '{provider.GetType().FullName}' threw computing fixes: {ex.Message}");
                    }
                }
            }

            // Refactorings do not depend on a diagnostic: they are offered wherever the caret or selection is.
            var refactoringProviders = GetCodeRefactoringProviders(document.Project.Language)
                .Select(provider => (Provider: provider, External: RoslynatorProviders.IsRoslynator(provider)))
                .Concat(projectProviders.Refactorings.Select(provider => (Provider: provider, External: true)))
                .ToArray();
            foreach (var (provider, external) in refactoringProviders)
            {
                try
                {
                    await provider.ComputeRefactoringsAsync(new CodeRefactoringContext(
                        document, roslynSpan, action => registeredActions.Add((RefactorOrigin, action, external, roslynSpan)), cancellationToken));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    System.Diagnostics.Trace.TraceWarning($"CodeRefactoringProvider '{provider.GetType().FullName}' threw computing refactorings: {ex.Message}");
                }
            }

            // Content-addressed ids, not array indices (roslyn-host-process.md §5.2).
            //
            // The id used to be the action's position in this list, resolvable only through a
            // dictionary of live Roslyn CodeAction objects. That makes the token meaningless to
            // anyone but the exact process instance that issued it: after a host restart - or
            // simply after the document changed - "3" still resolves to *something*, and applying
            // it silently produces the wrong edit or none at all while reporting success.
            //
            // Encoding the document version and the requested span into the id instead makes a
            // stale token detectable rather than merely wrong, which is what ApplyCodeActionAsync
            // now checks.
            var documentVersion = ComputeDocumentVersion(sourceText);
            var pending = new Dictionary<string, ListedCodeAction>(StringComparer.Ordinal);
            var ordinal = 0;
            // External providers overlap Roslyn and each other (Roslynator and Roslyn both offer "Invert if"; Roslynator's bundled
            // fixers and a project's Roslynator.Analyzers carry the same fixes): an external action whose title Roslyn's own providers
            // already registered for the same span is dropped, and so is an external action repeating an earlier external one (same
            // span, title and equivalence key), so the same entry is not listed twice. The span is part of every comparison: two
            // diagnostics of one rule at different places each keep their own fix.
            var builtInTitles = new HashSet<(Microsoft.CodeAnalysis.Text.TextSpan Span, string Title)>(
                registeredActions.Where(entry => !entry.External)
                    .SelectMany(entry => FlattenCodeAction(entry.Action).Select(leaf => (entry.Span, leaf.Title))));
            var externalSeen = new HashSet<(Microsoft.CodeAnalysis.Text.TextSpan Span, string Title, string? Key)>();
            foreach (var (origin, registered, external, span) in registeredActions)
            {
                foreach (var leaf in FlattenCodeAction(registered))
                {
                    if (external && (builtInTitles.Contains((span, leaf.Title)) || !externalSeen.Add((span, leaf.Title, leaf.Action.EquivalenceKey))))
                        continue;
                    // A title ending in an ellipsis is Roslyn's convention for an action that opens a dialog
                    // (for example "Generate new type..."); its operations need an options service the IDE does not
                    // provide and throw when applied, so it is not offered.
                    if (leaf.Title.EndsWith("...", StringComparison.Ordinal) || leaf.Title.EndsWith("\u2026", StringComparison.Ordinal))
                        continue;
                    var id = FormatCodeActionId(documentVersion, roslynSpan, origin, leaf.Action, ordinal);
                    // Two leaves may share an EquivalenceKey (one fix for two diagnostics, sibling nested
                    // actions): the ordinal keeps both addressable instead of the second replacing the first.
                    if (pending.ContainsKey(id))
                        id = FormatCodeActionId(documentVersion, roslynSpan, origin, leaf.Action, ordinal, forceOrdinal: true);
                    pending[id] = leaf;
                    ordinal++;
                }
            }

            return pending;
        }

        /// <summary>
        /// A stable fingerprint of the document text a code-action id was issued against. Any edit
        /// changes it, which is exactly the condition that must invalidate the id.
        /// </summary>
        static string ComputeDocumentVersion(Microsoft.CodeAnalysis.Text.SourceText sourceText)
        {
            var text = sourceText.ToString();
            using var sha = System.Security.Cryptography.SHA256.Create();
            var hash = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(text));
            return Convert.ToHexString(hash, 0, 8);
        }

        /// <summary>
        /// <c>v1|{documentVersion}|{spanStart}:{spanLength}|{equivalenceKeyOrOrdinal}</c>.
        ///
        /// EquivalenceKey is Roslyn's own identity for "the same fix", so where a provider supplies
        /// one the id survives recomputation; the ordinal is only a fallback for providers that do
        /// not, and is still scoped by version and span.
        /// </summary>
        static string FormatCodeActionId(string documentVersion, Microsoft.CodeAnalysis.Text.TextSpan span, string origin, CodeAction action, int ordinal, bool forceOrdinal = false)
        {
            var ordinalKey = "#" + ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture);
            // The origin keeps a quick fix and a refactoring that happen to share an EquivalenceKey apart.
            var key = origin + ":" + (string.IsNullOrEmpty(action.EquivalenceKey) ? ordinalKey
                : forceOrdinal ? action.EquivalenceKey + ordinalKey : action.EquivalenceKey);
            return string.Concat("v1|", documentVersion, "|", span.Start.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ":", span.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), "|", key);
        }

        /// <summary>The document-version field of an id produced by <see cref="FormatCodeActionId"/>.</summary>
        internal static string? TryGetCodeActionIdVersion(string actionId)
        {
            if (string.IsNullOrEmpty(actionId) || !actionId.StartsWith("v1|", StringComparison.Ordinal))
                return null;
            var parts = actionId.Split('|');
            return parts.Length < 4 ? null : parts[1];
        }

        public async Task<IReadOnlyDictionary<string, IReadOnlyList<TextEdit>>> ApplyCodeActionAsync(
            DocumentId documentId, string actionId, CancellationToken cancellationToken)
        {
            var noEdits = new Dictionary<string, IReadOnlyList<TextEdit>>();
            var document = await GetOrLoadDocumentAsync(documentId, cancellationToken);
            if (document is null)
                throw new StaleCodeActionException(actionId);

            // Refuse a token issued against different text. Without this the cached action is
            // applied to text it was never computed for, and the caller is told it succeeded -
            // the silent breakage §5.2 describes. Failing loudly lets the UI recompute and retry.
            var expectedVersion = TryGetCodeActionIdVersion(actionId);
            var text = await document.GetTextAsync(cancellationToken);
            if (expectedVersion == null || expectedVersion != ComputeDocumentVersion(text))
                throw new StaleCodeActionException(actionId);
            var range = actionId.Split('|')[2].Split(':');
            if (range.Length != 2
                || !int.TryParse(range[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var start)
                || !int.TryParse(range[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var length)
                || start > text.Length || length > text.Length - start)
                throw new StaleCodeActionException(actionId);

            // Recompute against this immutable document/solution, never a previous process's
            // object cache. The same token works after replay, but a disappeared fix is stale.
            var actions = await ComputeCodeActionsAsync(document,
                new Microsoft.CodeAnalysis.Text.TextSpan(start, length), cancellationToken);
            if (!actions.TryGetValue(actionId, out var listed))
                throw new StaleCodeActionException(actionId);
            var action = listed.Action;

            ImmutableArray<CodeActionOperation> operations;
            try
            {
                operations = await action.GetOperationsAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"CodeAction '{action.Title}' failed to compute its edits: {ex.Message}");
                throw;
            }

            var originalSolution = document.Project.Solution;
            var changedSolution = originalSolution;
            foreach (var operation in operations.OfType<ApplyChangesOperation>())
                changedSolution = operation.ChangedSolution;

            if (ReferenceEquals(changedSolution, originalSolution))
                return noEdits;

            // The diff below reports only documents that exist on both sides. An action that also adds or removes
            // a document (Generate class ... in new file, Move type to file) would come back with the edits to the
            // existing files and silently lose the rest, leaving the code half changed; report "no edits" for the
            // whole action instead, which callers already treat as "cannot be applied here".
            var solutionChanges = changedSolution.GetChanges(originalSolution);
            if (solutionChanges.GetAddedProjects().Any() || solutionChanges.GetRemovedProjects().Any()
                || solutionChanges.GetProjectChanges().Any(change =>
                    change.GetAddedDocuments().Any() || change.GetRemovedDocuments().Any()
                    || change.GetAddedAdditionalDocuments().Any() || change.GetRemovedAdditionalDocuments().Any()))
                return noEdits;

            return await DiffSolutionsToTextEditsAsync(originalSolution, changedSolution, cancellationToken);
        }

        /// <summary>
        /// Discovers built-in <see cref="CodeFixProvider"/>s for <paramref name="language"/> via
        /// MEF composition over the same assembly set the Roslyn Workspace itself was built from
        /// (<see cref="MefHostServices.DefaultAssemblies"/>) — Roslyn has no public "get me the
        /// fix providers" API outside VS's own internal <c>CodeFixService</c>. The bundled Roslynator
        /// fixers are added here (<see cref="RoslynatorProviders"/>); the fixers shipped by the analyzer
        /// assemblies a project references (§2.2, <c>AnalyzerFileReference</c>) are per project and come
        /// from <see cref="GetProjectAnalyzerProviders"/>.
        /// </summary>
        IReadOnlyList<CodeFixProvider> GetCodeFixProviders(string language)
        {
            try
            {
                return GetCodeFixHost().GetExports<CodeFixProvider>()
                    .Where(provider => provider.GetType().GetCustomAttribute<ExportCodeFixProviderAttribute>() is { } export
                        && export.Languages.Contains(language))
                    .Concat(RoslynatorProviders.GetCodeFixes(language))
                    .ToArray();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"Failed to discover Roslyn code fix providers: {ex.Message}");
                return Array.Empty<CodeFixProvider>();
            }
        }

        /// <summary>
        /// The same discovery for <see cref="CodeRefactoringProvider"/>s: the refactorings Roslyn ships with
        /// (Extract Method, Introduce Variable, Invert if, ...) are MEF exports of the assemblies in
        /// <see cref="MefHostServices.DefaultAssemblies"/>. Failing to compose one provider's imports must not
        /// cost the quick fixes, hence the separate try/catch and result.
        /// </summary>
        IReadOnlyList<CodeRefactoringProvider> GetCodeRefactoringProviders(string language)
        {
            try
            {
                return GetCodeFixHost().GetExports<CodeRefactoringProvider>()
                    .Where(provider => provider.GetType().GetCustomAttribute<ExportCodeRefactoringProviderAttribute>() is { } export
                        && export.Languages.Contains(language))
                    .Concat(RoslynatorProviders.GetRefactorings(language))
                    .ToArray();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"Failed to discover Roslyn code refactoring providers: {ex.Message}");
                return Array.Empty<CodeRefactoringProvider>();
            }
        }

        // The providers exported by each analyzer assembly a project references, by assembly path. A project's analyzer references
        // change when its packages are restored or updated; the file's write time tells a replaced assembly from the same one.
        readonly Dictionary<string, (DateTime Stamp, IReadOnlyList<CodeFixProvider> Fixes, IReadOnlyList<CodeRefactoringProvider> Refactorings)> _analyzerAssemblyProviders
            = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The quick fixes and refactorings shipped by the analyzer assemblies <paramref name="project"/> references - what
        /// <see cref="GetCodeFixProviders"/> cannot see, since it composes MEF over Roslyn's own assemblies only. StyleCop.Analyzers
        /// keeps its fixers in <c>StyleCop.Analyzers.CodeFixes.dll</c>, next to the analyzers, and Roslynator.Analyzers does the same. The
        /// project only has analyzer references when analyzers are allowed to load (workspace trust), so this loads nothing more than
        /// the diagnostics already did.
        /// </summary>
        (IReadOnlyList<CodeFixProvider> Fixes, IReadOnlyList<CodeRefactoringProvider> Refactorings) GetProjectAnalyzerProviders(Project project)
        {
            var fixes = new List<CodeFixProvider>();
            var refactorings = new List<CodeRefactoringProvider>();
            foreach (var reference in project.AnalyzerReferences.OfType<AnalyzerFileReference>())
            {
                var path = reference.FullPath;
                var stamp = File.GetLastWriteTimeUtc(path);
                (DateTime Stamp, IReadOnlyList<CodeFixProvider> Fixes, IReadOnlyList<CodeRefactoringProvider> Refactorings) entry;
                lock (_analyzerAssemblyProviders)
                {
                    if (!_analyzerAssemblyProviders.TryGetValue(path, out entry) || entry.Stamp != stamp)
                    {
                        try
                        {
                            var assembly = reference.GetAssembly();
                            entry = (stamp, CodeActionProviderLoader.CodeFixes(assembly), CodeActionProviderLoader.Refactorings(assembly));
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            // Remembered for this write time, so an analyzer that cannot be read is tried (and logged) once, not on every request.
                            System.Diagnostics.Trace.TraceWarning($"Failed to read code action providers of analyzer '{path}': {ex.Message}");
                            RecordAnalyzerLoadFailure(path, ex.Message, ex is FileLoadException);
                            entry = (stamp, Array.Empty<CodeFixProvider>(), Array.Empty<CodeRefactoringProvider>());
                        }
                        _analyzerAssemblyProviders[path] = entry;
                    }
                }
                fixes.AddRange(entry.Fixes.Where(provider => CodeActionProviderLoader.Supports(provider, project.Language)));
                refactorings.AddRange(entry.Refactorings.Where(provider => CodeActionProviderLoader.Supports(provider, project.Language)));
            }
            return (fixes, refactorings);
        }

        CompositionHost GetCodeFixHost() => _codeFixHost ??= new ContainerConfiguration()
            .WithAssemblies(MefHostServices.DefaultAssemblies)
            .CreateContainer();
    }
}
