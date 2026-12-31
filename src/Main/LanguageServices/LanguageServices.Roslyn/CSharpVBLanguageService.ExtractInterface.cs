#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
// See CSharpVBLanguageService.cs's alias comment: disambiguates against the COM interop
// "Accessibility" namespace now visible via UseWindowsForms=true.
using RoslynAccessibility = Microsoft.CodeAnalysis.Accessibility;

namespace ICSharpCode.SharpDevelop.LanguageServices.Roslyn
{
    // Extract Interface (doc/technotes/csharp-vb-binding.md), ported from the old
    // RoslynWorkspaceHelper.ExtractInterfaceAsync/GetExtractInterfaceCandidateMembers.
    // Supports both C# and VB: language detection via document extension, with separate
    // syntax-tree handling and source-text generation for each language.
    public sealed partial class CSharpVBLanguageService
    {
        public async Task<ExtractInterfaceInfo?> GetExtractInterfaceInfoAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
        {
            var document = await GetOrLoadDocumentAsync(documentId, cancellationToken);
            if (document is null)
                return null;
            var documentVersion = ComputeDocumentVersion(await document.GetTextAsync(cancellationToken));
            var found = await FindSymbolAtAsync(documentId, offset, cancellationToken);
            if (found is not { Symbol: INamedTypeSymbol { TypeKind: TypeKind.Class } type })
                return null;

            var candidates = GetExtractInterfaceCandidates(type);

            var isVB = IsVBDocument(documentId);
            var members = new List<ExtractInterfaceMember>(candidates.Length);
            for (int i = 0; i < candidates.Length; i++)
            {
                var id = FormatExtractInterfaceMemberId(documentVersion, candidates[i], i);
                members.Add(new ExtractInterfaceMember(id, candidates[i].ToDisplayString(isVB
                    ? SymbolDisplayFormat.MinimallyQualifiedFormat
                    : SymbolDisplayFormat.CSharpShortErrorMessageFormat)));
            }

            // The interface has no type parameters, so IFoo<T> leaves the name IFoo free.
            var takenNames = type.ContainingNamespace.GetMembers()
                .Where(m => m is INamespaceSymbol or INamedTypeSymbol { Arity: 0, IsFileLocal: false })
                .Select(m => m.Name)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            return new ExtractInterfaceInfo(type.Name, members, takenNames);
        }

        public async Task<ExtractInterfaceResult?> ExtractInterfaceAsync(
            DocumentId documentId, int offset, string interfaceName, IReadOnlyList<string> memberIds,
            bool addInterfaceToClass, bool includeComments, CancellationToken cancellationToken)
        {
            var document = await GetOrLoadDocumentAsync(documentId, cancellationToken);
            if (document is null)
                return null;
            var documentVersion = ComputeDocumentVersion(await document.GetTextAsync(cancellationToken));

            // Validate before resolving the class: an edit can remove or move the declaration,
            // in which case symbol lookup would otherwise silently return null for a stale token.
            foreach (var memberId in memberIds)
            {
                if (!memberId.StartsWith("v1|" + documentVersion + "|", StringComparison.Ordinal))
                    throw new StaleExtractInterfaceException(memberId);
            }

            var found = await FindSymbolAtAsync(documentId, offset, cancellationToken);
            if (found is not { Symbol: INamedTypeSymbol { TypeKind: TypeKind.Class } classSymbol })
                return null;

            var candidates = GetExtractInterfaceCandidates(classSymbol);
            var currentMembers = candidates
                .Select((member, index) => new { Id = FormatExtractInterfaceMemberId(documentVersion, member, index), Member = member })
                .ToDictionary(pair => pair.Id, pair => pair.Member, StringComparer.Ordinal);
            var chosenMembers = new List<ISymbol>(memberIds.Count);
            foreach (var memberId in memberIds)
            {
                if (!currentMembers.TryGetValue(memberId, out var member))
                    throw new StaleExtractInterfaceException(memberId);
                chosenMembers.Add(member);
            }
            if (chosenMembers.Count == 0)
                return null;

            // Several AdhocWorkspace documents can declare the same type (same file name + same
            // namespace, e.g. two test temp copies of Widget.cs): Roslyn merges them into one
            // INamedTypeSymbol whose DeclaringSyntaxReferences lists EVERY declaration. The
            // merged symbol's First() reference may belong to a stale document, which would make
            // the class edit land in the wrong file - always pick the reference that belongs to
            // the document this request is actually about.
            var classSyntaxRef = classSymbol.DeclaringSyntaxReferences
                .FirstOrDefault(reference => string.Equals(reference.SyntaxTree.FilePath, documentId.FileName, StringComparison.OrdinalIgnoreCase))
                ?? classSymbol.DeclaringSyntaxReferences.FirstOrDefault();
            if (classSyntaxRef is null)
                return null;

            var isVB = IsVBDocument(documentId);
            ExtractInterfaceResult result;

            if (isVB)
                result = await ExtractInterfaceVB(classSyntaxRef, classSymbol, interfaceName, chosenMembers.ToArray(), addInterfaceToClass, includeComments, cancellationToken);
            else
                result = await ExtractInterfaceCSharp(classSyntaxRef, classSymbol, interfaceName, chosenMembers.ToArray(), addInterfaceToClass, includeComments, cancellationToken);

            return result;
        }

        static bool IsVBDocument(DocumentId documentId)
        {
            return documentId.FileName.EndsWith(".vb", StringComparison.OrdinalIgnoreCase);
        }

        static ISymbol[] GetExtractInterfaceCandidates(INamedTypeSymbol type) =>
            type.GetMembers()
                .Where(m => m.DeclaredAccessibility == RoslynAccessibility.Public && !m.IsStatic)
                .Where(m => (m is IMethodSymbol method && method.MethodKind == MethodKind.Ordinary) || m is IPropertySymbol || m is IEventSymbol)
                .ToArray();

        static string FormatExtractInterfaceMemberId(string documentVersion, ISymbol member, int ordinal)
        {
            var identity = member.GetDocumentationCommentId() ?? member.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var bytes = System.Text.Encoding.UTF8.GetBytes(identity);
            var fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes), 0, 8);
            return string.Concat("v1|", documentVersion, "|", ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture), "|", fingerprint);
        }

        // ── C# path ───────────────────────────────────────────────────────────

        async Task<ExtractInterfaceResult> ExtractInterfaceCSharp(
            Microsoft.CodeAnalysis.SyntaxReference classSyntaxRef,
            INamedTypeSymbol classSymbol,
            string interfaceName,
            ISymbol[] chosenMembers,
            bool addInterfaceToClass,
            bool includeComments,
            CancellationToken cancellationToken)
        {
            var classNode = await classSyntaxRef.GetSyntaxAsync(cancellationToken) as Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax;
            var root = await classSyntaxRef.SyntaxTree.GetRootAsync(cancellationToken) as Microsoft.CodeAnalysis.CSharp.Syntax.CompilationUnitSyntax;
            if (classNode is null || root is null)
                return new ExtractInterfaceResult("", new Dictionary<string, IReadOnlyList<TextEdit>>());

            var usings = root.Usings.Select(u => u.ToString());
            var interfaceText = BuildCSharpInterfaceSourceText(usings, classSymbol.ContainingNamespace, interfaceName, chosenMembers, includeComments);

            var edits = new Dictionary<string, IReadOnlyList<TextEdit>>(StringComparer.OrdinalIgnoreCase);
            if (addInterfaceToClass)
            {
                var oldText = await classSyntaxRef.SyntaxTree.GetTextAsync(cancellationToken);
                edits[classSyntaxRef.SyntaxTree.FilePath] = new[] {
                    classNode.BaseList is { Types.Count: > 0 } bases
                        ? InsertEdit(oldText, bases.Types.Last().Span.End, ", " + interfaceName)
                        : InsertEdit(oldText, (classNode.ParameterList?.Span ?? classNode.TypeParameterList?.Span ?? classNode.Identifier.Span).End, " : " + interfaceName)
                };
            }

            return new ExtractInterfaceResult(interfaceText, edits);
        }

        static string BuildCSharpInterfaceSourceText(
            IEnumerable<string> usings, INamespaceSymbol? containingNamespace, string interfaceName, IReadOnlyList<ISymbol> members,
            bool includeComments)
        {
            var sb = new System.Text.StringBuilder();
            var usingsList = usings.ToArray();
            foreach (var u in usingsList)
                sb.AppendLine(u);
            if (usingsList.Length > 0)
                sb.AppendLine();

            bool hasNamespace = containingNamespace != null && !containingNamespace.IsGlobalNamespace;
            string indent = hasNamespace ? "\t" : "";
            if (hasNamespace)
            {
                sb.Append("namespace ").AppendLine(containingNamespace!.ToDisplayString());
                sb.AppendLine("{");
            }

            sb.Append(indent).Append("public interface ").AppendLine(interfaceName);
            sb.Append(indent).AppendLine("{");
            foreach (var member in members)
                sb.Append(indent).Append('\t').AppendLine(FormatCSharpInterfaceMember(member, includeComments));
            sb.Append(indent).AppendLine("}");

            if (hasNamespace)
                sb.AppendLine("}");

            return sb.ToString();
        }

        static string FormatCSharpInterfaceMember(ISymbol member, bool includeComments)
        {
            string signature;
            switch (member)
            {
                case IMethodSymbol method:
                {
                    var typeParams = method.TypeParameters.Length == 0
                        ? ""
                        : "<" + string.Join(", ", method.TypeParameters.Select(t => t.Name)) + ">";
                    var parameters = string.Join(", ", method.Parameters.Select(FormatCSharpParameter));
                    var constraints = string.Join(" ", method.TypeParameters
                        .Select(FormatTypeParameterConstraints)
                        .Where(c => c != null));
                    signature = $"{method.ReturnType.ToDisplayString()} {method.Name}{typeParams}({parameters})"
                        + (constraints.Length > 0 ? " " + constraints : "") + ";";
                    break;
                }
                case IPropertySymbol property:
                {
                    var accessors = property.GetMethod != null ? "get; " : "";
                    accessors += property.SetMethod != null ? "set; " : "";
                    signature = $"{property.Type.ToDisplayString()} {property.Name} {{ {accessors}}}";
                    break;
                }
                case IEventSymbol evt:
                    signature = $"event {evt.Type.ToDisplayString()} {evt.Name};";
                    break;
                default:
                    signature = "// unsupported member kind: " + member.Name;
                    break;
            }

            if (!includeComments)
                return signature;

            var comment = GetCSharpXmlDocComment(member);
            return comment == null ? signature : comment + "\n\t" + signature;
        }

        /// <summary>
        /// Builds a `where T : ...` clause for a generic method's type parameter, or null if the
        /// parameter has no constraints. Roslyn's <see cref="ITypeParameterSymbol"/> only exposes
        /// constraint flags/types, not source text, so this has to be assembled by hand rather than
        /// copied verbatim like <see cref="GetCSharpXmlDocComment"/> does for doc comments.
        /// </summary>
        static string? FormatTypeParameterConstraints(ITypeParameterSymbol typeParameter)
        {
            var constraints = new List<string>();
            if (typeParameter.HasReferenceTypeConstraint)
                constraints.Add("class");
            if (typeParameter.HasValueTypeConstraint)
                constraints.Add("struct");
            if (typeParameter.HasNotNullConstraint)
                constraints.Add("notnull");
            if (typeParameter.HasUnmanagedTypeConstraint)
                constraints.Add("unmanaged");
            constraints.AddRange(typeParameter.ConstraintTypes.Select(t => t.ToDisplayString()));
            if (typeParameter.HasConstructorConstraint)
                constraints.Add("new()");

            return constraints.Count == 0 ? null : $"where {typeParameter.Name} : {string.Join(", ", constraints)}";
        }

        /// <summary>
        /// Returns the member's original "///" doc comment block verbatim (not the semantically
        /// processed XML from GetDocumentationCommentXml()), so the extracted interface member keeps
        /// exactly what the author wrote on the class member.
        /// </summary>
        static string? GetCSharpXmlDocComment(ISymbol member)
        {
            var syntaxRef = member.DeclaringSyntaxReferences.FirstOrDefault();
            if (syntaxRef == null)
                return null;
            var node = syntaxRef.GetSyntax();
            var docTrivia = node.GetLeadingTrivia()
                .Select(t => t.GetStructure())
                .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.DocumentationCommentTriviaSyntax>()
                .FirstOrDefault();
            return docTrivia?.ToFullString().Trim();
        }

        static string FormatCSharpParameter(IParameterSymbol parameter)
        {
            var modifier = parameter.RefKind switch
            {
                RefKind.Ref => "ref ",
                RefKind.Out => "out ",
                RefKind.In => "in ",
                _ => parameter.IsParams ? "params " : "",
            };
            return $"{modifier}{parameter.Type.ToDisplayString()} {parameter.Name}";
        }

        // ── VB path ───────────────────────────────────────────────────────────

        async Task<ExtractInterfaceResult> ExtractInterfaceVB(
            Microsoft.CodeAnalysis.SyntaxReference classSyntaxRef,
            INamedTypeSymbol classSymbol,
            string interfaceName,
            ISymbol[] chosenMembers,
            bool addInterfaceToClass,
            bool includeComments,
            CancellationToken cancellationToken)
        {
            var syntaxNode = await classSyntaxRef.GetSyntaxAsync(cancellationToken);
            // SyntaxReference may point to ClassStatementSyntax (just "Class Foo") rather than
            // ClassBlockSyntax ("Class Foo ... End Class"). Walk up to the parent block.
            var classNode = syntaxNode as Microsoft.CodeAnalysis.VisualBasic.Syntax.ClassBlockSyntax
                ?? syntaxNode?.Parent as Microsoft.CodeAnalysis.VisualBasic.Syntax.ClassBlockSyntax;
            var root = await classSyntaxRef.SyntaxTree.GetRootAsync(cancellationToken) as Microsoft.CodeAnalysis.VisualBasic.Syntax.CompilationUnitSyntax;
            if (classNode is null || root is null)
                return new ExtractInterfaceResult("", new Dictionary<string, IReadOnlyList<TextEdit>>());

            var imports = root.Imports.Select(i => i.ToString());
            var interfaceText = BuildVBInterfaceSourceText(imports, classSymbol.ContainingNamespace, interfaceName, chosenMembers, includeComments);

            var edits = new Dictionary<string, IReadOnlyList<TextEdit>>(StringComparer.OrdinalIgnoreCase);
            if (addInterfaceToClass)
            {
                // VB: add "Implements IWidget" to the ClassBlock, after the others that it has
                var oldText = await classSyntaxRef.SyntaxTree.GetTextAsync(cancellationToken);
                TextEdit edit;
                if (classNode.Implements.LastOrDefault() is { Types.Count: > 0 } implemented)
                {
                    edit = InsertEdit(oldText, implemented.Types.Last().Span.End, ", " + interfaceName);
                }
                else
                {
                    // A line of its own, behind a comment that ends the line before
                    var before = oldText.Lines.GetLineFromPosition(
                        (classNode.Inherits.LastOrDefault() ?? (Microsoft.CodeAnalysis.SyntaxNode)classNode.ClassStatement).Span.End);
                    var newLine = before.EndIncludingLineBreak > before.End ? oldText.ToString(Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(before.End, before.EndIncludingLineBreak)) : Environment.NewLine;
                    string IndentOf(int position)
                    {
                        var line = oldText.Lines.GetLineFromPosition(position).ToString();
                        return line.Substring(0, line.Length - line.TrimStart().Length);
                    }
                    var indent = classNode.Inherits.Count > 0 ? IndentOf(classNode.Inherits.Last().SpanStart)
                        : classNode.Members.Count > 0 ? IndentOf(classNode.Members[0].SpanStart)
                        : IndentOf(classNode.ClassStatement.SpanStart) + "    ";
                    edit = InsertEdit(oldText, before.End, newLine + indent + "Implements " + interfaceName);
                }
                edits[classSyntaxRef.SyntaxTree.FilePath] = new[] { edit };
            }

            return new ExtractInterfaceResult(interfaceText, edits);
        }

        static string BuildVBInterfaceSourceText(
            IEnumerable<string> imports, INamespaceSymbol? containingNamespace, string interfaceName, IReadOnlyList<ISymbol> members,
            bool includeComments)
        {
            var sb = new System.Text.StringBuilder();
            var importsList = imports.ToArray();
            foreach (var i in importsList)
                sb.AppendLine(i);
            if (importsList.Length > 0)
                sb.AppendLine();

            bool hasNamespace = containingNamespace != null && !containingNamespace.IsGlobalNamespace;
            string indent = hasNamespace ? "\t" : "";
            if (hasNamespace)
            {
                sb.Append("Namespace ").AppendLine(containingNamespace!.ToDisplayString());
            }

            sb.Append(indent).Append("Public Interface ").AppendLine(interfaceName);
            foreach (var member in members)
                sb.Append(indent).Append('\t').AppendLine(FormatVBInterfaceMember(member, includeComments));
            sb.Append(indent).AppendLine("End Interface");

            if (hasNamespace)
            {
                sb.Append(indent).AppendLine("End Namespace");
            }

            return sb.ToString();
        }

        static string FormatVBInterfaceMember(ISymbol member, bool includeComments)
        {
            string signature;
            switch (member)
            {
                case IMethodSymbol method:
                {
                    var typeParams = method.TypeParameters.Length == 0
                        ? ""
                        : "(Of " + string.Join(", ", method.TypeParameters.Select(t => t.Name)) + ")";
                    var parameters = string.Join(", ", method.Parameters.Select(FormatVBParameter));
                    signature = $"Function {method.Name}{typeParams}({parameters}) As {method.ReturnType.ToDisplayString()}";
                    break;
                }
                case IPropertySymbol property:
                {
                    var readWrite = property.GetMethod != null && property.SetMethod != null ? "ReadWrite" : "";
                    var readOnly = property.GetMethod != null && property.SetMethod == null ? "ReadOnly" : "";
                    var writeOnly = property.GetMethod == null && property.SetMethod != null ? "WriteOnly" : "";
                    var modifier = readWrite.Length > 0 ? readWrite + " " : readOnly.Length > 0 ? readOnly + " " : writeOnly.Length > 0 ? writeOnly + " " : "";
                    signature = $"{modifier}Property {property.Name} As {property.Type.ToDisplayString()}";
                    break;
                }
                case IEventSymbol evt:
                    signature = $"Event {evt.Name} As {evt.Type.ToDisplayString()}";
                    break;
                default:
                    signature = "' unsupported member kind: " + member.Name;
                    break;
                }

            if (!includeComments)
                return signature;

            var comment = GetVBXmlDocComment(member);
            return comment == null ? signature : comment + "\n\t" + signature;
        }

        static string? GetVBXmlDocComment(ISymbol member)
        {
            var syntaxRef = member.DeclaringSyntaxReferences.FirstOrDefault();
            if (syntaxRef == null)
                return null;
            var node = syntaxRef.GetSyntax();
            var docTrivia = node.GetLeadingTrivia()
                .Select(t => t.GetStructure())
                .OfType<Microsoft.CodeAnalysis.VisualBasic.Syntax.DocumentationCommentTriviaSyntax>()
                .FirstOrDefault();
            return docTrivia?.ToFullString().Trim();
        }

        static string FormatVBParameter(IParameterSymbol parameter)
        {
            var modifier = parameter.RefKind switch
            {
                RefKind.Ref => "ByRef ",
                RefKind.Out => "ByRef ",
                RefKind.In => "ByVal ",
                _ => parameter.IsParams ? "ParamArray " : "ByVal ",
            };
            return $"{modifier}{parameter.Name} As {parameter.Type.ToDisplayString()}";
        }

        // ── Shared ─────────────────────────────────────────────────────────────

        static TextEdit InsertEdit(SourceText oldText, int position, string text)
        {
            var place = oldText.Lines.GetLinePosition(position);
            var start = new TextPosition(place.Line + 1, place.Character + 1);
            return new TextEdit(new TextSpan(start, start), text);
        }
    }
}
