#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.VisualBasic;

namespace ICSharpCode.SharpDevelop.LanguageServices.Lsp
{
	/// <summary>
	/// fsautocomplete knows a C# or VB project only as an assembly: the definition of its types is decompiled C# in a file of the
	/// temporary folder, named "Namespace.Type Assembly_ Version_1.0.0.0_ Culture_neutral_ PublicKeyToken_null.cs". This finds
	/// the declaration in the open project with that assembly name instead.
	/// </summary>
	public static class FSharpDecompiledTargets
	{
		// What fsautocomplete replaces with "_" in the name (toSafeFileName in its Decompiler.fs).
		static readonly Regex unsafeCharacters = new(@"[^\w\.`\s]+");
		static readonly Regex fileNamePattern = new(@"^\S+ (?<assembly>.+?)_ Version_[\d\.]+_ Culture_.*\.cs$");

		/// <summary>The targets, with those in decompiled code of an open C# or VB project replaced by the project's own source.</summary>
		internal static async Task<IReadOnlyList<NavigationTarget>> ToProjectSourceAsync(IReadOnlyList<NavigationTarget> targets, CancellationToken cancellationToken)
		{
			if (!targets.Any(target => AssemblyOf(target.FileName) != null))
				return targets;
			var result = new List<NavigationTarget>(targets.Count);
			foreach (var target in targets) {
				NavigationTarget? source = null;
				try {
					if (AssemblyOf(target.FileName) is { } assembly) {
						var projects = await SD.MainThread.InvokeAsync(() => ProjectsOf(assembly)).ConfigureAwait(false);
						if (projects.Count > 0)
							source = await Task.Run(() => {
								string decompiled = File.ReadAllText(target.FileName);
								return projects.Select(project => Find(decompiled, target.Position.Line, Read(project.Files), project.RootNamespace, cancellationToken)).FirstOrDefault(found => found != null);
							}, cancellationToken).ConfigureAwait(false);
					}
				} catch (Exception ex) when (ex is not OperationCanceledException) {
					LoggingService.Warn("No source found for '" + target.FileName + "'.", ex);
				}
				result.Add(source ?? target);
			}
			return result;
		}

		/// <summary>Whether fsautocomplete decompiled this file. It belongs to no project, so that a check finds errors all over it.</summary>
		public static bool IsDecompiled(string fileName) => AssemblyOf(fileName) != null;

		/// <summary>The assembly of a file that fsautocomplete decompiled, as its name has it; null for any other file.</summary>
		internal static string? AssemblyOf(string fileName)
			=> fileNamePattern.Match(Path.GetFileName(fileName)) is { Success: true } match ? match.Groups["assembly"].Value : null;

		/// <summary>The C# and VB files of the projects with this assembly name; with the text of those that an editor has open.</summary>
		static IReadOnlyList<(string RootNamespace, IReadOnlyList<(string FileName, string? OpenText)> Files)> ProjectsOf(string assembly)
			=> SD.ProjectService.CurrentSolution is not { } solution ? Array.Empty<(string, IReadOnlyList<(string, string?)>)>()
				: solution.Projects.Where(project => project.AssemblyName is { } name && unsafeCharacters.Replace(name, "_") == assembly)
					.Select(project => (project.RootNamespace ?? "", (IReadOnlyList<(string, string?)>)project.GetItemsOfType(ItemType.Compile)
						.Select(item => item.FileName).Where(file => file != null && (IsVisualBasic(file) || file.ToString().EndsWith(".cs", StringComparison.OrdinalIgnoreCase))).Distinct()
						.Select(file => (file.ToString(), SD.FileService.GetFileContentForOpenFile(file)?.Text)).ToArray())).ToArray();

		static bool IsVisualBasic(string fileName) => fileName.EndsWith(".vb", StringComparison.OrdinalIgnoreCase);

		static IEnumerable<(string FileName, string Text)> Read(IEnumerable<(string FileName, string? OpenText)> files)
			=> files.Where(file => file.OpenText != null || File.Exists(file.FileName)).Select(file => (file.FileName, file.OpenText ?? File.ReadAllText(file.FileName)));

		/// <summary>
		/// The declaration in <paramref name="files"/>, all C# or all VB, of the member or type that the decompiled code declares on
		/// <paramref name="line"/> (from 1). The type's when the source does not write the member, such as a default constructor.
		/// </summary>
		/// <param name="rootNamespace">What the compiler puts before the namespaces of VB files.</param>
		internal static NavigationTarget? Find(string decompiled, int line, IEnumerable<(string FileName, string Text)> files, string rootNamespace, CancellationToken cancellationToken)
		{
			var tree = CSharpSyntaxTree.ParseText(decompiled, cancellationToken: cancellationToken);
			var lines = tree.GetText(cancellationToken).Lines;
			if (line < 1 || line > lines.Count)
				return null;
			var text = lines[line - 1].ToString();
			var token = tree.GetRoot(cancellationToken).FindToken(lines[line - 1].Start + text.Length - text.TrimStart().Length);
			SyntaxNode? declaration = token.Parent?.AncestorsAndSelf().OfType<MemberDeclarationSyntax>().FirstOrDefault();
			if (declaration is BaseFieldDeclarationSyntax field)
				declaration = field.Declaration.Variables.First();
			if (declaration == null)
				return null;
			var wanted = CSharpCompilation.Create(null, [tree], CoreLibrary).GetSemanticModel(tree).GetDeclaredSymbol(declaration, cancellationToken);
			if ((wanted as INamedTypeSymbol ?? wanted?.ContainingType) is not { } wantedType)
				return null;

			// Only the files with the type's name can declare it.
			var candidates = files.Where(file => file.Text.Contains(wantedType.Name, StringComparison.OrdinalIgnoreCase)).ToArray();
			Compilation source = candidates.Any(file => IsVisualBasic(file.FileName))
				? VisualBasicCompilation.Create(null, candidates.Select(file => VisualBasicSyntaxTree.ParseText(file.Text, path: file.FileName, cancellationToken: cancellationToken)), CoreLibrary,
					new VisualBasicCompilationOptions(OutputKind.DynamicallyLinkedLibrary, rootNamespace: rootNamespace))
				: CSharpCompilation.Create(null, candidates.Select(file => CSharpSyntaxTree.ParseText(file.Text, path: file.FileName, cancellationToken: cancellationToken)), CoreLibrary);
			if (source.Assembly.GetTypeByMetadataName(FullName(wantedType)) is not { } type)
				return null;
			ISymbol found = type;
			if (!ReferenceEquals(wanted, wantedType))
				found = type.GetMembers().Where(member => member.Kind == wanted!.Kind && member.MetadataName == wanted.MetadataName && !member.IsImplicitlyDeclared)
					.OrderByDescending(member => Likeness(member, wanted!)).FirstOrDefault() ?? found;
			if (found.Locations.FirstOrDefault(location => location.IsInSource)?.GetLineSpan() is not { } span)
				return null;
			var start = Position(span.StartLinePosition);
			return new NavigationTarget(span.Path, start, new TextSpan(start, Position(span.EndLinePosition)));

			static TextPosition Position(Microsoft.CodeAnalysis.Text.LinePosition position) => new(position.Line + 1, position.Character + 1);
		}

		// So that "int" and "Integer" are the same type. The names of all other types are compared as they are written.
		static MetadataReference[] CoreLibrary => [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)];

		/// <summary>Which of the overloads: the number of type parameters counts most, then that of the parameters, then their types.</summary>
		static int Likeness(ISymbol member, ISymbol wanted)
		{
			var (ours, theirs) = (ParametersOf(member), ParametersOf(wanted));
			int likeness = (member as IMethodSymbol)?.Arity == (wanted as IMethodSymbol)?.Arity ? 1000 : 0;
			if (ours.Length != theirs.Length)
				return likeness;
			return likeness + 100 + ours.Zip(theirs).Count(pair => pair.First == pair.Second);
		}

		static string[] ParametersOf(ISymbol member)
			=> ((member as IMethodSymbol)?.Parameters ?? (member as IPropertySymbol)?.Parameters ?? []).Select(parameter => TypeName(parameter.Type)).ToArray();

		static string TypeName(ITypeSymbol type) => type switch {
			IArrayTypeSymbol array => TypeName(array.ElementType) + "[" + array.Rank + "]",
			INamedTypeSymbol { IsGenericType: true } generic => generic.Name + "<" + string.Join(",", generic.TypeArguments.Select(TypeName)) + ">",
			_ => type.Name,
		};

		static string FullName(INamedTypeSymbol type)
			=> type.ContainingType is { } outer ? FullName(outer) + "+" + type.MetadataName
				: type.ContainingNamespace is { IsGlobalNamespace: false } space ? space.ToDisplayString() + "." + type.MetadataName : type.MetadataName;
	}
}
