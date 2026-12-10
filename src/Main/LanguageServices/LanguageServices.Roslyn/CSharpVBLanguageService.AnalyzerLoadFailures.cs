#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace ICSharpCode.SharpDevelop.LanguageServices.Roslyn
{
    public sealed partial class CSharpVBLanguageService
    {
        /// <summary>The id of the diagnostic that reports an analyzer assembly that could not be loaded.</summary>
        internal const string AnalyzerLoadFailureId = "OD0002";

        // Analyzer assemblies that failed to load, by path: the reason, and whether it was a clash with another copy of the assembly.
        // Without this a failed load is silent: Roslyn skips the assembly and the project simply has no diagnostics (or fixes) from it.
        readonly Dictionary<string, (string Message, bool Conflict)> _analyzerLoadFailures = new(StringComparer.OrdinalIgnoreCase);

        void RecordAnalyzerLoadFailure(string path, string message, bool conflict)
        {
            lock (_analyzerLoadFailures)
            {
                if (!_analyzerLoadFailures.ContainsKey(path))
                    _analyzerLoadFailures[path] = (message, conflict);
            }
            System.Diagnostics.Trace.TraceWarning($"Analyzer assembly '{path}' could not be loaded: {message}");
        }

        /// <summary>Forgets that <paramref name="path"/> failed to load, so the next use tries it again and records it anew if it still fails.</summary>
        void ClearAnalyzerLoadFailure(string path)
        {
            bool failed;
            lock (_analyzerLoadFailures)
                failed = _analyzerLoadFailures.Remove(path);
            // The providers of an assembly that failed are cached as empty and not read again; left there, the failure would stay
            // forgotten after the project is loaded a second time (a finished restore does that), and the warning would disappear.
            if (failed)
            {
                lock (_analyzerAssemblyProviders)
                    _analyzerAssemblyProviders.Remove(path);
            }
        }

        /// <summary>Wires Roslyn's own load-failure event of <paramref name="reference"/> into <see cref="RecordAnalyzerLoadFailure"/>.</summary>
        void WatchAnalyzerLoadFailures(AnalyzerFileReference reference, string path)
        {
            ClearAnalyzerLoadFailure(path);
            reference.AnalyzerLoadFailed += (_, e) =>
            {
                // NoAnalyzers is normal: StyleCop.Analyzers.CodeFixes.dll and Roslynator's code fix assemblies hold fixers, not analyzers.
                if (e.ErrorCode is not (AnalyzerLoadFailureEventArgs.FailureErrorCode.UnableToLoadAnalyzer
                    or AnalyzerLoadFailureEventArgs.FailureErrorCode.UnableToCreateAnalyzer))
                    return;
                RecordAnalyzerLoadFailure(path, e.Message, e.Exception is FileLoadException);
            };
        }

        /// <summary>
        /// One warning per package (per folder of analyzer assemblies) of <paramref name="project"/> that failed to load, placed at the
        /// start of the document (the failure belongs to the project, not to a line). A package ships many assemblies, and one clash fails
        /// them all (each Roslynator package carries privately renamed copies of its libraries), so they are reported together. When the
        /// cause is a clash with another copy of the same assembly the message says what to do about it: the usual case is a package that
        /// OpenDevelop bundles (Roslynator's refactorings and code fixes) referenced by the project in another version, and the way out is
        /// to remove that reference.
        /// </summary>
        IEnumerable<LanguageDiagnostic> AnalyzerLoadFailureDiagnostics(Project project)
        {
            var failed = new List<(string Path, string Message, bool Conflict)>();
            foreach (var reference in project.AnalyzerReferences.OfType<AnalyzerFileReference>())
            {
                lock (_analyzerLoadFailures)
                {
                    if (_analyzerLoadFailures.TryGetValue(reference.FullPath, out var failure))
                        failed.Add((reference.FullPath, failure.Message, failure.Conflict));
                }
            }

            foreach (var package in failed.GroupBy(item => Path.GetDirectoryName(item.Path) ?? string.Empty, StringComparer.OrdinalIgnoreCase))
            {
                var names = package.Select(item => Path.GetFileName(item.Path)).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();
                var shown = string.Join(", ", names.Take(3).Select(name => $"'{name}'")) + (names.Count > 3 ? $" and {names.Count - 3} more" : string.Empty);
                var first = package.First();
                var advice = !package.Any(item => item.Conflict) ? string.Empty
                    : names.Any(name => name.StartsWith("Roslynator", StringComparison.OrdinalIgnoreCase))
                        ? " OpenDevelop bundles Roslynator's refactorings and code fixes, and an assembly cannot be loaded in two versions: remove this project's reference to that Roslynator package to use the bundled one."
                        : " An assembly cannot be loaded in two versions: if another package in this project ships the same assembly in a different version, remove one of the references.";
                yield return new LanguageDiagnostic(AnalyzerLoadFailureId,
                    $"The analyzer {(names.Count == 1 ? "assembly" : "assemblies")} {shown} could not be loaded and {(names.Count == 1 ? "was" : "were")} skipped: {first.Message}{advice}",
                    DiagnosticSeverity.Warning,
                    new TextSpan(new TextPosition(1, 1), new TextPosition(1, 2)));
            }
        }
    }
}
