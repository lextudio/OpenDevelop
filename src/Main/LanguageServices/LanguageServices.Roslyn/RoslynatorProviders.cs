#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CodeRefactorings;

namespace ICSharpCode.SharpDevelop.LanguageServices.Roslyn
{
    /// <summary>
    /// The refactorings and compiler-diagnostic fixes of Roslynator (Apache-2.0), loaded from the
    /// <c>Roslynator/Refactorings</c> and <c>Roslynator/CodeFixes</c> folders that LanguageServices.Roslyn.csproj copies out of the
    /// analyzer-only <c>Roslynator.Refactorings</c> and <c>Roslynator.CodeFixes</c> packages (their <c>roslyn5.0</c> assemblies).
    /// Each package carries its own privately renamed copy of the Roslynator libraries, so loading them by path into the default
    /// load context cannot clash with the IDE or with each other, and the 5.0 build binds to the Roslyn 5.x in the process
    /// (doc/technotes/language-services.md, "Experiment: can the Roslynator providers load into this Roslyn?").
    /// A missing folder or a failing load means no Roslynator actions, never a failing language service.
    /// </summary>
    static class RoslynatorProviders
    {
        const string RefactoringsAssembly = "Roslynator.CSharp.Refactorings.dll";
        const string CodeFixesAssembly = "Roslynator.CSharp.CodeFixes.dll";

        static readonly Lazy<IReadOnlyList<CodeRefactoringProvider>> refactorings = new(() =>
            Load("Refactorings", RefactoringsAssembly, CodeActionProviderLoader.Refactorings));

        static readonly Lazy<IReadOnlyList<CodeFixProvider>> codeFixes = new(() =>
            Load("CodeFixes", CodeFixesAssembly, CodeActionProviderLoader.CodeFixes));

        /// <summary>
        /// Loads the bundled assemblies now. An assembly cannot be loaded in two versions, so whichever copy of a Roslynator package is
        /// loaded first wins: loading the bundled ones before any project's analyzer references makes that always the bundled copy, so a
        /// project that references the same package in another version gets the load-failure diagnostic (OD0001) every time, instead of
        /// the outcome depending on whether a code action or the project's analyzers happened to run first.
        /// </summary>
        public static void EnsureLoaded()
        {
            _ = refactorings.Value;
            _ = codeFixes.Value;
        }

        public static IReadOnlyList<CodeRefactoringProvider> GetRefactorings(string language)
            => refactorings.Value.Where(provider => CodeActionProviderLoader.Supports(provider, language)).ToArray();

        public static IReadOnlyList<CodeFixProvider> GetCodeFixes(string language)
            => codeFixes.Value.Where(provider => CodeActionProviderLoader.Supports(provider, language)).ToArray();

        /// <summary>True for a provider created from one of Roslynator's own assemblies (the bundled ones, or a project's Roslynator.Analyzers).</summary>
        public static bool IsRoslynator(object provider)
            => provider.GetType().Assembly.GetName().Name is { } name && name.StartsWith("Roslynator.CSharp.", StringComparison.Ordinal);

        static IReadOnlyList<T> Load<T>(string folder, string assemblyName, Func<Assembly, IReadOnlyList<T>> create)
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Roslynator", folder, assemblyName);
            if (!File.Exists(path))
            {
                System.Diagnostics.Trace.TraceWarning($"Roslynator was not deployed: '{path}' is missing.");
                return Array.Empty<T>();
            }
            try
            {
                return create(Assembly.LoadFrom(path));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"Failed to load Roslynator from '{path}': {ex.Message}");
                return Array.Empty<T>();
            }
        }
    }
}
