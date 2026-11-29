#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CodeRefactorings;

namespace ICSharpCode.SharpDevelop.LanguageServices.Roslyn
{
    /// <summary>
    /// Creates the <see cref="CodeFixProvider"/>s and <see cref="CodeRefactoringProvider"/>s an already loaded assembly exports
    /// (<c>[ExportCodeFixProvider]</c> / <c>[ExportCodeRefactoringProvider]</c>), by their parameterless constructors. Used for the bundled
    /// Roslynator assemblies and for the analyzer assemblies a project references (StyleCop.Analyzers ships its fixers in
    /// <c>StyleCop.Analyzers.CodeFixes.dll</c>, beside the analyzers). An assembly that cannot be inspected, or a provider that cannot be
    /// created, is skipped and logged: a third-party analyzer must never take the language service down.
    /// </summary>
    static class CodeActionProviderLoader
    {
        public static IReadOnlyList<CodeFixProvider> CodeFixes(Assembly assembly)
            => Instantiate<CodeFixProvider>(assembly, type => type.GetCustomAttribute<ExportCodeFixProviderAttribute>()?.Languages);

        public static IReadOnlyList<CodeRefactoringProvider> Refactorings(Assembly assembly)
            => Instantiate<CodeRefactoringProvider>(assembly, type => type.GetCustomAttribute<ExportCodeRefactoringProviderAttribute>()?.Languages);

        /// <summary>True when the provider's export attribute lists <paramref name="language"/>.</summary>
        public static bool Supports(object provider, string language)
        {
            var languages = provider switch
            {
                CodeFixProvider => provider.GetType().GetCustomAttribute<ExportCodeFixProviderAttribute>()?.Languages,
                CodeRefactoringProvider => provider.GetType().GetCustomAttribute<ExportCodeRefactoringProviderAttribute>()?.Languages,
                _ => null,
            };
            return languages != null && languages.Contains(language);
        }

        static IReadOnlyList<T> Instantiate<T>(Assembly assembly, Func<Type, string[]?> languages) where T : class
        {
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                // Some types of an analyzer built against another Roslyn cannot load; the rest still can.
                types = ex.Types.Where(type => type != null).ToArray()!;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"Failed to inspect '{assembly.FullName}' for code action providers: {ex.Message}");
                return Array.Empty<T>();
            }

            var providers = new List<T>();
            foreach (var type in types)
            {
                try
                {
                    if (type.IsAbstract || !typeof(T).IsAssignableFrom(type) || languages(type) is null)
                        continue;
                    providers.Add((T)Activator.CreateInstance(type)!);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Trace.TraceWarning($"Code action provider '{type.FullName}' could not be created: {ex.Message}");
                }
            }
            return providers;
        }
    }
}
