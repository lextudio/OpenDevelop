#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Media;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace ICSharpCode.SharpDevelop.Project
{
	public enum SourceMemberKind
	{
		Class, Struct, Interface, Enum, Delegate,
		Field, FieldReadOnly, Literal, EnumValue, Property, Indexer, Event, Method, VirtualMethod, PInvokeMethod, Constructor, Operator
	}

	public enum SourceMemberAccess { Public, Internal, Protected, ProtectedInternal, Private, PrivateProtected }

	/// <summary>A type or member as a C# file declares it, and the place of its name there, counted from 1.</summary>
	public sealed record SourceMember(string Name, SourceMemberKind Kind, SourceMemberAccess Access, bool IsStatic, bool IsExtension, int Line, int Column, IReadOnlyList<SourceMember> Children);

	/// <summary>An <see cref="IReadOnlyNodeProvider"/> that also has icons for the types and members of source files.</summary>
	public interface ISourceMemberIcons
	{
		ImageSource GetIcon(SourceMember member);
	}

	/// <summary>
	/// The types of a C# file with their members, in the order of the text. Reads the text alone: no project has to be loaded or
	/// compiled for it, and a file with errors shows what can be made out.
	/// </summary>
	public static class CSharpSourceMembers
	{
		public static IReadOnlyList<SourceMember> Parse(string text, IEnumerable<string>? preprocessorSymbols = null, CancellationToken cancellationToken = default)
		{
			var options = new CSharpParseOptions(LanguageVersion.Preview, preprocessorSymbols: preprocessorSymbols);
			return Types(CSharpSyntaxTree.ParseText(text, options, cancellationToken: cancellationToken).GetCompilationUnitRoot(cancellationToken).Members).ToArray();
		}

		static IEnumerable<SourceMember> Types(SyntaxList<MemberDeclarationSyntax> members)
			=> members.SelectMany(member => member is BaseNamespaceDeclarationSyntax space ? Types(space.Members)
				: member is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax ? Members(member, null) : []);

		static IEnumerable<SourceMember> Members(MemberDeclarationSyntax member, TypeDeclarationSyntax? type, bool inExtension = false)
		{
			switch (member) {
				case ExtensionBlockDeclarationSyntax block:
					return block.Members.SelectMany(inner => Members(inner, block, inExtension: true));
				case TypeDeclarationSyntax declared:
					var kind = declared switch {
						InterfaceDeclarationSyntax => SourceMemberKind.Interface,
						StructDeclarationSyntax => SourceMemberKind.Struct,
						RecordDeclarationSyntax { ClassOrStructKeyword.RawKind: (int)SyntaxKind.StructKeyword } => SourceMemberKind.Struct,
						_ => SourceMemberKind.Class
					};
					// The parameters of a record are its properties.
					var parameters = declared is RecordDeclarationSyntax { ParameterList: { } list }
						? list.Parameters.Select(p => new SourceMember(p.Identifier.ValueText + " : " + p.Type, SourceMemberKind.Property, SourceMemberAccess.Public, false, false, Line(p.Identifier), Column(p.Identifier), []))
						: [];
					return [Create(declared.Identifier, declared.Identifier.ValueText + declared.TypeParameterList, kind,
						[.. parameters, .. declared.Members.SelectMany(inner => Members(inner, declared))])];
				case EnumDeclarationSyntax declared:
					return [Create(declared.Identifier, declared.Identifier.ValueText, SourceMemberKind.Enum,
						[.. declared.Members.Select(value => new SourceMember(value.Identifier.ValueText, SourceMemberKind.EnumValue, SourceMemberAccess.Public, false, false, Line(value.Identifier), Column(value.Identifier), []))])];
				case DelegateDeclarationSyntax declared:
					return [Create(declared.Identifier, declared.Identifier.ValueText + declared.TypeParameterList, SourceMemberKind.Delegate)];
				case FieldDeclarationSyntax field:
					return field.Declaration.Variables.Select(variable => Create(variable.Identifier, variable.Identifier.ValueText + " : " + field.Declaration.Type,
						Has(SyntaxKind.ConstKeyword) ? SourceMemberKind.Literal : Has(SyntaxKind.ReadOnlyKeyword) ? SourceMemberKind.FieldReadOnly : SourceMemberKind.Field));
				case EventFieldDeclarationSyntax field:
					return field.Declaration.Variables.Select(variable => Create(variable.Identifier, variable.Identifier.ValueText + " : " + field.Declaration.Type, SourceMemberKind.Event));
				case EventDeclarationSyntax declared:
					return [Create(declared.Identifier, declared.ExplicitInterfaceSpecifier + declared.Identifier.ValueText + " : " + declared.Type, SourceMemberKind.Event)];
				case PropertyDeclarationSyntax property:
					return [Create(property.Identifier, property.ExplicitInterfaceSpecifier + property.Identifier.ValueText + " : " + property.Type, SourceMemberKind.Property)];
				case IndexerDeclarationSyntax indexer:
					return [Create(indexer.ThisKeyword, indexer.ExplicitInterfaceSpecifier + "this[" + ParameterTypes(indexer.ParameterList) + "] : " + indexer.Type, SourceMemberKind.Indexer)];
				case MethodDeclarationSyntax method:
					return [Create(method.Identifier, method.ExplicitInterfaceSpecifier + method.Identifier.ValueText + method.TypeParameterList + "(" + ParameterTypes(method.ParameterList) + ") : " + method.ReturnType,
						Has(SyntaxKind.ExternKeyword) ? SourceMemberKind.PInvokeMethod
						: Has(SyntaxKind.VirtualKeyword) || Has(SyntaxKind.AbstractKeyword) || Has(SyntaxKind.OverrideKeyword) ? SourceMemberKind.VirtualMethod : SourceMemberKind.Method)];
				case ConstructorDeclarationSyntax constructor:
					return [Create(constructor.Identifier, constructor.Identifier.ValueText + "(" + ParameterTypes(constructor.ParameterList) + ")", SourceMemberKind.Constructor)];
				case DestructorDeclarationSyntax destructor:
					return [Create(destructor.Identifier, "~" + destructor.Identifier.ValueText + "()", SourceMemberKind.Method)];
				case OperatorDeclarationSyntax declared:
					return [Create(declared.OperatorToken, "operator " + declared.OperatorToken.ValueText + "(" + ParameterTypes(declared.ParameterList) + ") : " + declared.ReturnType, SourceMemberKind.Operator)];
				case ConversionOperatorDeclarationSyntax conversion:
					return [Create(conversion.OperatorKeyword, conversion.ImplicitOrExplicitKeyword.ValueText + " operator " + conversion.Type + "(" + ParameterTypes(conversion.ParameterList) + ")", SourceMemberKind.Operator)];
				default:
					return []; // incomplete, or a statement of a program without a Main method
			}

			bool Has(SyntaxKind modifier) => member.Modifiers.Any(modifier);

			SourceMember Create(SyntaxToken name, string text, SourceMemberKind kind, IReadOnlyList<SourceMember>? children = null)
			{
				bool isExtension = inExtension || member is MethodDeclarationSyntax { ParameterList.Parameters: [{ } first, ..] } && first.Modifiers.Any(SyntaxKind.ThisKeyword);
				// As ILSpy marks them: what is always static is not marked.
				bool isStatic = Has(SyntaxKind.StaticKeyword) && kind != SourceMemberKind.Operator && !(isExtension && kind == SourceMemberKind.Method);
				return new(text, kind, Access(), isStatic, isExtension, Line(name), Column(name), children ?? []);
			}

			SourceMemberAccess Access()
			{
				bool isProtected = Has(SyntaxKind.ProtectedKeyword);
				if (Has(SyntaxKind.PublicKeyword))
					return SourceMemberAccess.Public;
				if (Has(SyntaxKind.InternalKeyword))
					return isProtected ? SourceMemberAccess.ProtectedInternal : SourceMemberAccess.Internal;
				if (Has(SyntaxKind.PrivateKeyword))
					return isProtected ? SourceMemberAccess.PrivateProtected : SourceMemberAccess.Private;
				if (isProtected)
					return SourceMemberAccess.Protected;
				return type == null ? SourceMemberAccess.Internal
					: type is InterfaceDeclarationSyntax ? SourceMemberAccess.Public : SourceMemberAccess.Private;
			}
		}

		static int Line(SyntaxToken token) => token.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

		static int Column(SyntaxToken token) => token.GetLocation().GetLineSpan().StartLinePosition.Character + 1;

		static string ParameterTypes(BaseParameterListSyntax list)
			=> string.Join(", ", list.Parameters.Select(parameter => string.Concat(parameter.Modifiers
				.Where(modifier => modifier.RawKind is (int)SyntaxKind.RefKeyword or (int)SyntaxKind.OutKeyword or (int)SyntaxKind.InKeyword)
				.Select(modifier => modifier.ValueText + " ")) + parameter.Type));
	}
}
