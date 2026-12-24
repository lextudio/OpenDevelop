#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;

namespace ICSharpCode.SharpDevelop.LanguageServices.Roslyn
{
	public sealed partial class CSharpVBLanguageService
	{
		/// <summary>
		/// The references of the symbol in the whole solution. An assembly can be there twice: as source, when it is open decompiled, and as a file that other
		/// projects refer to. Roslyn takes the two for different symbols, so each is searched for: the callers of a decompiled method are the user's code
		/// and the other open assemblies.
		/// </summary>
		static async Task<IReadOnlyList<ReferencedSymbol>> FindReferencesInSolutionAsync(ISymbol symbol, Solution solution, CancellationToken cancellationToken)
		{
			var found = new List<ReferencedSymbol>(await SymbolFinder.FindReferencesAsync(symbol, solution, cancellationToken));
			foreach (var other in await FindSameSymbolsAsync(symbol, solution, cancellationToken))
				found.AddRange(await SymbolFinder.FindReferencesAsync(other, solution, cancellationToken));
			return found;
		}

		static async Task<IReadOnlyList<ISymbol>> FindSameSymbolsAsync(ISymbol symbol, Solution solution, CancellationToken cancellationToken)
		{
			symbol = ((symbol as IMethodSymbol)?.ReducedFrom ?? symbol).OriginalDefinition;
			// Nothing outside the assembly can name a private member, and locals are no declarations.
			if (symbol is not (INamedTypeSymbol or IMethodSymbol or IPropertySymbol or IEventSymbol or IFieldSymbol)
				|| symbol.DeclaredAccessibility == Accessibility.Private || symbol.ContainingAssembly is not { } assembly)
				return Array.Empty<ISymbol>();

			var sources = solution.Projects.Where(project => IsSameAssembly(project.AssemblyName, assembly.Name)).ToArray();
			// Without the source of the assembly there is one kind of symbol only, and Roslyn's search is complete.
			if (sources.Length == 0)
				return Array.Empty<ISymbol>();
			// One project for each file is enough: a symbol of a file is the same one in every project that refers to it.
			var users = new Dictionary<string, Project>(StringComparer.OrdinalIgnoreCase);
			foreach (var project in solution.Projects)
				foreach (var reference in project.MetadataReferences)
					if (reference is PortableExecutableReference { FilePath: { } path } && IsSameAssembly(Path.GetFileNameWithoutExtension(path.AsSpan()), assembly.Name))
						users.TryAdd(path, project);
			if (users.Count == 0)
				return Array.Empty<ISymbol>();

			string? id = DocumentationCommentId.CreateDeclarationId(symbol);
			if (string.IsNullOrEmpty(id))
				return Array.Empty<ISymbol>();
			var same = new List<ISymbol>();
			var assemblies = new HashSet<string> { Describe(assembly) };
			foreach (var project in sources.Concat(users.Values).Distinct()) {
				if (await project.GetCompilationAsync(cancellationToken) is not { } compilation)
					continue;
				foreach (var candidate in DocumentationCommentId.GetSymbolsForDeclarationId(id, compilation)) {
					if (candidate.ContainingAssembly is { } owner && IsSameAssembly(owner.Name, assembly.Name) && assemblies.Add(Describe(owner)))
						same.Add(candidate);
				}
			}
			return same;
		}

		/// <summary>What tells two assemblies apart for Roslyn's search: the source of one from its file, and one version from another.</summary>
		static string Describe(IAssemblySymbol assembly) => (assembly is ISourceAssemblySymbol ? "source " : "file ") + assembly.Identity;

		/// <summary>The framework's own code is in System.Private.CoreLib, while programs are compiled against System.Runtime and the like.</summary>
		static bool IsSameAssembly(ReadOnlySpan<char> name, string other)
			=> Is(name, other) || Is(name, CoreLibrary) && IsCoreFacade(other) || Is(other, CoreLibrary) && IsCoreFacade(name);

		const string CoreLibrary = "System.Private.CoreLib";

		static bool IsCoreFacade(ReadOnlySpan<char> name)
			=> Is(name, "System.Runtime") || Is(name, "System.Collections") || Is(name, "System.Threading") || Is(name, "System.Memory") || Is(name, "System.Runtime.InteropServices") || Is(name, "netstandard");

		static bool Is(ReadOnlySpan<char> name, string other) => name.Equals(other, StringComparison.OrdinalIgnoreCase);
	}
}
