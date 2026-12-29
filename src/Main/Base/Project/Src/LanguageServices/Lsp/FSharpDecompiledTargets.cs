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
using Microsoft.CodeAnalysis.Text;

namespace ICSharpCode.SharpDevelop.LanguageServices.Lsp
{
	/// <summary>
	/// fsautocomplete knows a C# project only as an assembly: the definition of its types is decompiled code in a file of the
	/// temporary folder, named "Namespace.Type Assembly_ Version_1.0.0.0_ Culture_neutral_ PublicKeyToken_null.cs". This finds
	/// the declaration in the open C# project with that assembly name instead.
	/// </summary>
	static class FSharpDecompiledTargets
	{
		// What fsautocomplete replaces with "_" in the name (toSafeFileName in its Decompiler.fs).
		static readonly Regex unsafeCharacters = new(@"[^\w\.`\s]+");
		static readonly Regex fileNamePattern = new(@"^\S+ (?<assembly>.+?)_ Version_[\d\.]+_ Culture_.*\.cs$");

		/// <summary>The targets, with those in decompiled code of an open C# project replaced by the project's own source.</summary>
		public static async Task<IReadOnlyList<NavigationTarget>> ToProjectSourceAsync(IReadOnlyList<NavigationTarget> targets, CancellationToken cancellationToken)
		{
			if (!targets.Any(target => AssemblyOf(target.FileName) != null))
				return targets;
			var result = new List<NavigationTarget>(targets.Count);
			foreach (var target in targets) {
				NavigationTarget? source = null;
				try {
					if (AssemblyOf(target.FileName) is { } assembly) {
						var files = await SD.MainThread.InvokeAsync(() => FilesOf(assembly)).ConfigureAwait(false);
						if (files.Count > 0)
							source = await Task.Run(() => Find(File.ReadAllText(target.FileName), target.Position.Line, Read(files), cancellationToken), cancellationToken).ConfigureAwait(false);
					}
				} catch (Exception ex) when (ex is not OperationCanceledException) {
					LoggingService.Warn("No source found for '" + target.FileName + "'.", ex);
				}
				result.Add(source ?? target);
			}
			return result;
		}

		/// <summary>The assembly of a file that fsautocomplete decompiled, as its name has it; null for any other file.</summary>
		internal static string? AssemblyOf(string fileName)
			=> fileNamePattern.Match(Path.GetFileName(fileName)) is { Success: true } match ? match.Groups["assembly"].Value : null;

		/// <summary>The C# files of the projects with this assembly name; with the text of those that an editor has open.</summary>
		static IReadOnlyList<(string FileName, string? OpenText)> FilesOf(string assembly)
			=> SD.ProjectService.CurrentSolution is not { } solution ? Array.Empty<(string, string?)>()
				: solution.Projects.Where(project => project.AssemblyName is { } name && unsafeCharacters.Replace(name, "_") == assembly)
					.SelectMany(project => project.GetItemsOfType(ItemType.Compile))
					.Select(item => item.FileName).Where(file => file != null && file.ToString().EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).Distinct()
					.Select(file => (file.ToString(), SD.FileService.GetFileContentForOpenFile(file)?.Text)).ToArray();

		static IEnumerable<(string FileName, string Text)> Read(IEnumerable<(string FileName, string? OpenText)> files)
			=> files.Where(file => file.OpenText != null || File.Exists(file.FileName)).Select(file => (file.FileName, file.OpenText ?? File.ReadAllText(file.FileName)));

		/// <summary>
		/// The declaration in <paramref name="files"/> of the member or type that the decompiled code declares on
		/// <paramref name="line"/> (from 1). The type's when the source does not write the member, such as a default constructor.
		/// </summary>
		internal static NavigationTarget? Find(string decompiled, int line, IEnumerable<(string FileName, string Text)> files, CancellationToken cancellationToken)
		{
			var tree = CSharpSyntaxTree.ParseText(decompiled, cancellationToken: cancellationToken);
			var lines = tree.GetText(cancellationToken).Lines;
			if (line < 1 || line > lines.Count)
				return null;
			var text = lines[line - 1].ToString();
			var token = tree.GetRoot(cancellationToken).FindToken(lines[line - 1].Start + text.Length - text.TrimStart().Length);
			var wanted = token.Parent?.AncestorsAndSelf().OfType<MemberDeclarationSyntax>().FirstOrDefault();
			var wantedType = wanted is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax ? wanted : wanted?.Ancestors().OfType<BaseTypeDeclarationSyntax>().FirstOrDefault();
			if (wanted == null || wantedType == null)
				return null;

			var typeName = FullName(wantedType);
			var simpleName = Names(wantedType).First();
			NavigationTarget? best = null;
			int bestScore = -1;
			foreach (var (fileName, source) in files) {
				cancellationToken.ThrowIfCancellationRequested();
				if (!source.Contains(simpleName.ValueText, StringComparison.Ordinal))
					continue;
				foreach (var type in CSharpSyntaxTree.ParseText(source, cancellationToken: cancellationToken).GetRoot(cancellationToken).DescendantNodes().OfType<MemberDeclarationSyntax>()) {
					if (type is not (BaseTypeDeclarationSyntax or DelegateDeclarationSyntax) || FullName(type) != typeName)
						continue;
					Offer(fileName, Names(type).First(), 0);
					if (wanted == wantedType)
						continue;
					foreach (var member in MembersOf(type).Where(member => member.Kind() == wanted.Kind()))
						foreach (var name in Names(member))
							if (Names(wanted).Any(other => other.ValueText == name.ValueText))
								Offer(fileName, name, 1 + Likeness(member, wanted));
				}
			}
			return best;

			void Offer(string fileName, SyntaxToken name, int score)
			{
				if (score <= bestScore)
					return;
				bestScore = score;
				var span = name.GetLocation().GetLineSpan();
				var start = Position(span.StartLinePosition);
				best = new NavigationTarget(fileName, start, new TextSpan(start, Position(span.EndLinePosition)));
			}
			static TextPosition Position(LinePosition position) => new(position.Line + 1, position.Character + 1);
		}

		static IEnumerable<MemberDeclarationSyntax> MembersOf(MemberDeclarationSyntax type) => type switch {
			TypeDeclarationSyntax declaration => declaration.Members,
			EnumDeclarationSyntax declaration => declaration.Members,
			_ => Array.Empty<MemberDeclarationSyntax>(),
		};

		/// <summary>The names a declaration gives; a field declaration can have several.</summary>
		static IEnumerable<SyntaxToken> Names(MemberDeclarationSyntax member) => member switch {
			BaseTypeDeclarationSyntax type => new[] { type.Identifier },
			DelegateDeclarationSyntax type => new[] { type.Identifier },
			MethodDeclarationSyntax method => new[] { method.Identifier },
			ConstructorDeclarationSyntax constructor => new[] { constructor.Identifier },
			PropertyDeclarationSyntax property => new[] { property.Identifier },
			EventDeclarationSyntax @event => new[] { @event.Identifier },
			EnumMemberDeclarationSyntax value => new[] { value.Identifier },
			IndexerDeclarationSyntax indexer => new[] { indexer.ThisKeyword },
			OperatorDeclarationSyntax @operator => new[] { @operator.OperatorToken },
			BaseFieldDeclarationSyntax field => field.Declaration.Variables.Select(variable => variable.Identifier),
			_ => Array.Empty<SyntaxToken>(),
		};

		/// <summary>Which of the overloads: the number of parameters counts most, then their types as they are written.</summary>
		static int Likeness(MemberDeclarationSyntax member, MemberDeclarationSyntax wanted)
		{
			var (ours, theirs) = (ParametersOf(member), ParametersOf(wanted));
			int likeness = TypeParameters(member) == TypeParameters(wanted) ? 1000 : 0;
			if (ours.Length != theirs.Length)
				return likeness;
			return likeness + 100 + ours.Zip(theirs).Count(pair => pair.First == pair.Second);
		}

		static string[] ParametersOf(MemberDeclarationSyntax member)
			=> (member as BaseMethodDeclarationSyntax)?.ParameterList.Parameters.Select(parameter => parameter.Type?.ToString().Split('.').Last() ?? "").ToArray() ?? Array.Empty<string>();

		static int TypeParameters(MemberDeclarationSyntax member) => member switch {
			TypeDeclarationSyntax type => type.TypeParameterList?.Parameters.Count ?? 0,
			DelegateDeclarationSyntax type => type.TypeParameterList?.Parameters.Count ?? 0,
			MethodDeclarationSyntax method => method.TypeParameterList?.Parameters.Count ?? 0,
			_ => 0,
		};

		static string FullName(MemberDeclarationSyntax type)
			=> string.Join(".", type.AncestorsAndSelf().Reverse().Select(node => node switch {
				BaseNamespaceDeclarationSyntax space => space.Name.ToString(),
				BaseTypeDeclarationSyntax or DelegateDeclarationSyntax => Names((MemberDeclarationSyntax)node).First().ValueText + "`" + TypeParameters((MemberDeclarationSyntax)node),
				_ => null,
			}).Where(name => name != null));
	}
}
