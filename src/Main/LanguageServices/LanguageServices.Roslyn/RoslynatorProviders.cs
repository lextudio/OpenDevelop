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
            Create<CodeRefactoringProvider>("Refactorings", RefactoringsAssembly,
                type => type.GetCustomAttribute<ExportCodeRefactoringProviderAttribute>()?.Languages));

        static readonly Lazy<IReadOnlyList<CodeFixProvider>> codeFixes = new(() =>
            Create<CodeFixProvider>("CodeFixes", CodeFixesAssembly,
                type => type.GetCustomAttribute<ExportCodeFixProviderAttribute>()?.Languages));

        public static IReadOnlyList<CodeRefactoringProvider> GetRefactorings(string language)
            => refactorings.Value.Where(provider => Supports(provider.GetType().GetCustomAttribute<ExportCodeRefactoringProviderAttribute>()?.Languages, language)).ToArray();

        public static IReadOnlyList<CodeFixProvider> GetCodeFixes(string language)
            => codeFixes.Value.Where(provider => Supports(provider.GetType().GetCustomAttribute<ExportCodeFixProviderAttribute>()?.Languages, language)).ToArray();

        /// <summary>True for a provider created by this class (its assembly is one of Roslynator's).</summary>
        public static bool IsRoslynator(object provider)
            => provider.GetType().Assembly.GetName().Name is { } name && name.StartsWith("Roslynator.CSharp.", StringComparison.Ordinal);

        static bool Supports(string[]? languages, string language) => languages != null && languages.Contains(language);

        static IReadOnlyList<T> Create<T>(string folder, string assemblyName, Func<Type, string[]?> languages) where T : class
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Roslynator", folder, assemblyName);
            if (!File.Exists(path))
                return Array.Empty<T>();
            try
            {
                var providers = new List<T>();
                foreach (var type in Assembly.LoadFrom(path).GetTypes())
                {
                    if (type.IsAbstract || !typeof(T).IsAssignableFrom(type) || languages(type) is null)
                        continue;
                    try
                    {
                        providers.Add((T)Activator.CreateInstance(type)!);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Trace.TraceWarning($"Roslynator provider '{type.FullName}' could not be created: {ex.Message}");
                    }
                }
                return providers;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"Failed to load Roslynator from '{path}': {ex.Message}");
                return Array.Empty<T>();
            }
        }
    }
}
