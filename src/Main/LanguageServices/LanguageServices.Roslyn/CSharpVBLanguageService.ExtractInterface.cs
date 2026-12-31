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
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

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

            // IFoo<T> leaves the name IFoo free, but in Visual Basic the interface of a generic class can get its type parameters.
            var takenNames = type.ContainingNamespace.GetMembers()
                .Where(m => m is INamespaceSymbol || m is INamedTypeSymbol { IsFileLocal: false } other && (other.Arity == 0 || isVB && other.Arity == type.Arity))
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
                result = await ExtractInterfaceVB(document, classSyntaxRef, classSymbol, interfaceName, chosenMembers.ToArray(), addInterfaceToClass, includeComments, cancellationToken);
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
                .Where(m => m.Language != LanguageNames.VisualBasic || CanImplementInVB(m))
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
            Document document,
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
            var classNode = syntaxNode as VBSyntax.ClassBlockSyntax ?? syntaxNode?.Parent as VBSyntax.ClassBlockSyntax;
            var root = await classSyntaxRef.SyntaxTree.GetRootAsync(cancellationToken) as VBSyntax.CompilationUnitSyntax;
            if (classNode is null || root is null)
                return new ExtractInterfaceResult("", new Dictionary<string, IReadOnlyList<TextEdit>>());

            var rootNamespace = (document.Project.CompilationOptions as Microsoft.CodeAnalysis.VisualBasic.VisualBasicCompilationOptions)?.RootNamespace ?? "";
            // The type parameters of the class are unknown names in the interface, unless it has them too.
            var typeParameters = new List<ITypeParameterSymbol>();
            for (var type = classSymbol; type is not null; type = type.ContainingType)
                typeParameters.InsertRange(0, type.TypeParameters);
            if (!chosenMembers.SelectMany(TypesOf).Any(type => typeParameters.Any(parameter => Mentions(type, parameter))))
                typeParameters.Clear();

            var generator = Microsoft.CodeAnalysis.Editing.SyntaxGenerator.GetGenerator(document);
            var interfaceText = BuildVBInterfaceSourceText(root.Imports.Select(i => i.ToString()), VBNamespaceStatement(classSymbol.ContainingNamespace, rootNamespace),
                classSymbol, EscapeVB(interfaceName) + FormatVBTypeParameters(typeParameters), chosenMembers, includeComments, generator);

            var edits = new Dictionary<string, List<TextEdit>>(StringComparer.OrdinalIgnoreCase);
            if (addInterfaceToClass)
            {
                var implementedName = EscapeVB(interfaceName)
                    + (typeParameters.Count == 0 ? "" : "(Of " + string.Join(", ", typeParameters.Select(p => EscapeVB(p.Name))) + ")");
                // VB: add "Implements IWidget" to the ClassBlock, after the others that it has
                var oldText = await classSyntaxRef.SyntaxTree.GetTextAsync(cancellationToken);
                TextEdit edit;
                if (classNode.Implements.LastOrDefault() is { Types.Count: > 0 } implemented)
                {
                    edit = InsertEdit(oldText, implemented.Types.Last().Span.End, ", " + implementedName);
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
                    edit = InsertEdit(oldText, before.End, newLine + indent + "Implements " + implementedName);
                }
                Add(classSyntaxRef.SyntaxTree, edit);

                // VB implements by name: each member says which one of the interface it is.
                foreach (var member in chosenMembers)
                {
                    if (await VBStatementOf(member, classSyntaxRef.SyntaxTree, cancellationToken) is not { } statement)
                        continue;
                    var memberName = implementedName + "." + EscapeVB(member.Name);
                    var clause = statement.ChildNodes().OfType<VBSyntax.ImplementsClauseSyntax>().FirstOrDefault();
                    var text = await statement.SyntaxTree.GetTextAsync(cancellationToken);
                    Add(statement.SyntaxTree, clause is null
                        ? InsertEdit(text, statement.Span.End, " Implements " + memberName)
                        : InsertEdit(text, clause.Span.End, ", " + memberName));
                }
            }

            return new ExtractInterfaceResult(interfaceText, edits.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<TextEdit>)pair.Value, StringComparer.OrdinalIgnoreCase));

            void Add(SyntaxTree tree, TextEdit edit)
            {
                if (!edits.TryGetValue(tree.FilePath, out var list))
                    edits[tree.FilePath] = list = new List<TextEdit>();
                list.Add(edit);
            }
        }

        /// <summary>The statement that declares the member, without the body: where its Implements clause belongs.</summary>
        static async Task<VBSyntax.DeclarationStatementSyntax?> VBStatementOf(ISymbol member, SyntaxTree? preferred, CancellationToken cancellationToken)
        {
            var reference = member.DeclaringSyntaxReferences.FirstOrDefault(r => r.SyntaxTree == preferred) ?? member.DeclaringSyntaxReferences.FirstOrDefault();
            return reference is null ? null : await reference.GetSyntaxAsync(cancellationToken) switch
            {
                VBSyntax.MethodBlockBaseSyntax method => method.BlockStatement,
                VBSyntax.PropertyBlockSyntax property => property.PropertyStatement,
                VBSyntax.EventBlockSyntax @event => @event.EventStatement,
                VBSyntax.DeclarationStatementSyntax statement => statement,
                _ => null,
            };
        }

        /// <summary>A WithEvents field and a method with a Handles clause cannot implement a member of an interface.</summary>
        static bool CanImplementInVB(ISymbol member) => member is not IPropertySymbol { IsWithEvents: true }
            && !member.DeclaringSyntaxReferences.Any(r => (r.GetSyntax() is VBSyntax.MethodBlockSyntax block ? block.SubOrFunctionStatement : r.GetSyntax()) is VBSyntax.MethodStatementSyntax { HandlesClause: not null });

        /// <summary>The compiler puts the root namespace of the project before every other but those that begin with Global.</summary>
        static string? VBNamespaceStatement(INamespaceSymbol? containingNamespace, string rootNamespace)
        {
            var names = new List<string>();
            for (var part = containingNamespace; part is { IsGlobalNamespace: false }; part = part.ContainingNamespace)
                names.Insert(0, part.Name);
            var rootNames = rootNamespace.Split('.', StringSplitOptions.RemoveEmptyEntries);
            var inRoot = names.Take(rootNames.Length).SequenceEqual(rootNames, StringComparer.OrdinalIgnoreCase);
            var written = inRoot ? names.Skip(rootNames.Length).Select(EscapeVB) : names.Select(EscapeVB).Prepend("Global");
            var statement = string.Join(".", written);
            return statement.Length == 0 ? null : statement;
        }

        static string BuildVBInterfaceSourceText(
            IEnumerable<string> imports, string? namespaceName, INamedTypeSymbol classSymbol, string interfaceName, IReadOnlyList<ISymbol> members,
            bool includeComments, Microsoft.CodeAnalysis.Editing.SyntaxGenerator generator)
        {
            var sb = new System.Text.StringBuilder();
            var importsList = imports.ToArray();
            foreach (var i in importsList)
                sb.AppendLine(i);
            if (importsList.Length > 0)
                sb.AppendLine();

            string indent = namespaceName is null ? "" : "\t";
            if (namespaceName is not null)
                sb.Append("Namespace ").AppendLine(namespaceName);

            // The members of a class that is not public may have types that a public interface must not show.
            var isPublic = true;
            for (var type = classSymbol; type is not null; type = type.ContainingType)
                isPublic &= type.DeclaredAccessibility == RoslynAccessibility.Public;
            sb.Append(indent).Append(isPublic ? "Public" : "Friend").Append(" Interface ").AppendLine(interfaceName);
            foreach (var member in members)
            {
                if (includeComments && GetVBXmlDocComment(member) is { } comment)
                    foreach (var line in comment.Split('\n'))
                        sb.Append(indent).Append('\t').AppendLine(line.Trim());
                sb.Append(indent).Append('\t').AppendLine(FormatVBInterfaceMember(member, classSymbol, generator));
            }
            sb.Append(indent).AppendLine("End Interface");

            if (namespaceName is not null)
                sb.AppendLine("End Namespace");

            return sb.ToString();
        }

        static string FormatVBInterfaceMember(ISymbol member, INamedTypeSymbol classSymbol, Microsoft.CodeAnalysis.Editing.SyntaxGenerator generator)
        {
            string Parameters(IEnumerable<IParameterSymbol> parameters) => "(" + string.Join(", ", parameters.Select(p => FormatVBParameter(p, generator))) + ")";
            var name = EscapeVB(member.Name);
            switch (member)
            {
                case IMethodSymbol method:
                    var signature = name + FormatVBTypeParameters(method.TypeParameters) + Parameters(method.Parameters);
                    return method.ReturnsVoid ? "Sub " + signature : $"Function {signature} As {FormatVBType(method.ReturnType)}";
                case IPropertySymbol property:
                    var access = !IsPublic(property.SetMethod) ? "ReadOnly " : !IsPublic(property.GetMethod) ? "WriteOnly " : "";
                    return $"{(property.IsIndexer ? "Default " : "")}{access}Property {name}{(property.Parameters.Length > 0 ? Parameters(property.Parameters) : "")} As {FormatVBType(property.Type)}";
                // "Event E(x As Integer)" makes a delegate in the class, which belongs to the event of the interface then.
                case IEventSymbol { Type: INamedTypeSymbol { IsImplicitlyDeclared: true, DelegateInvokeMethod: { } invoke } type }
                    when SymbolEqualityComparer.Default.Equals(type.ContainingType, classSymbol):
                    return $"Event {name}{Parameters(invoke.Parameters)}";
                case IEventSymbol evt:
                    return $"Event {name} As {FormatVBType(evt.Type)}";
                default:
                    return "' unsupported member kind: " + member.Name;
            }

            static bool IsPublic(IMethodSymbol? accessor) => accessor?.DeclaredAccessibility == RoslynAccessibility.Public;
        }

        static readonly SymbolDisplayFormat vbTypeFormat = new(
            typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
            genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
            miscellaneousOptions: SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers | SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

        static string FormatVBType(ITypeSymbol type) => type.ToDisplayString(vbTypeFormat);

        static string EscapeVB(string name)
        {
            var kind = Microsoft.CodeAnalysis.VisualBasic.SyntaxFacts.GetKeywordKind(name);
            return kind == Microsoft.CodeAnalysis.VisualBasic.SyntaxKind.None || Microsoft.CodeAnalysis.VisualBasic.SyntaxFacts.IsContextualKeyword(kind) ? name : "[" + name + "]";
        }

        static string FormatVBTypeParameters(IReadOnlyCollection<ITypeParameterSymbol> typeParameters)
        {
            return typeParameters.Count == 0 ? "" : "(Of " + string.Join(", ", typeParameters.Select(Format)) + ")";

            static string Format(ITypeParameterSymbol parameter)
            {
                var constraints = new List<string>();
                if (parameter.HasReferenceTypeConstraint)
                    constraints.Add("Class");
                if (parameter.HasValueTypeConstraint)
                    constraints.Add("Structure");
                constraints.AddRange(parameter.ConstraintTypes.Select(FormatVBType));
                if (parameter.HasConstructorConstraint)
                    constraints.Add("New");
                return EscapeVB(parameter.Name) + constraints.Count switch
                {
                    0 => "",
                    1 => " As " + constraints[0],
                    _ => " As {" + string.Join(", ", constraints) + "}",
                };
            }
        }

        static IEnumerable<ITypeSymbol> TypesOf(ISymbol member) => member switch
        {
            IMethodSymbol method => method.Parameters.Select(p => p.Type).Append(method.ReturnType).Concat(method.TypeParameters.SelectMany(p => p.ConstraintTypes)),
            IPropertySymbol property => property.Parameters.Select(p => p.Type).Append(property.Type),
            IEventSymbol { Type: INamedTypeSymbol { DelegateInvokeMethod: { } invoke } type } => invoke.Parameters.Select(p => p.Type).Append(type),
            _ => Array.Empty<ITypeSymbol>(),
        };

        static bool Mentions(ITypeSymbol type, ITypeParameterSymbol parameter) => type switch
        {
            ITypeParameterSymbol => SymbolEqualityComparer.Default.Equals(type, parameter),
            IArrayTypeSymbol array => Mentions(array.ElementType, parameter),
            INamedTypeSymbol named => named.TypeArguments.Any(argument => Mentions(argument, parameter))
                || named.ContainingType is { } container && Mentions(container, parameter),
            _ => false,
        };

        static string? GetVBXmlDocComment(ISymbol member)
        {
            var syntaxRef = member.DeclaringSyntaxReferences.FirstOrDefault();
            if (syntaxRef == null)
                return null;
            var node = syntaxRef.GetSyntax();
            var docTrivia = node.GetLeadingTrivia()
                .Select(t => t.GetStructure())
                .OfType<VBSyntax.DocumentationCommentTriviaSyntax>()
                .FirstOrDefault();
            return docTrivia?.ToFullString().Trim();
        }

        static string FormatVBParameter(IParameterSymbol parameter, Microsoft.CodeAnalysis.Editing.SyntaxGenerator generator)
        {
            var modifier = (parameter.IsOptional ? "Optional " : "")
                + (parameter.RefKind != RefKind.None ? "ByRef " : parameter.IsParams ? "ParamArray " : "");
            var value = "";
            if (parameter.HasExplicitDefaultValue)
            {
                value = parameter.ExplicitDefaultValue is { } constant ? generator.LiteralExpression(constant).ToString() : "Nothing";
                var type = parameter.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : parameter.Type;
                if (type.TypeKind == TypeKind.Enum && value != "Nothing")
                    value = $"CType({value}, {FormatVBType(type)})";
                value = " = " + value;
            }
            return $"{modifier}{EscapeVB(parameter.Name)} As {FormatVBType(parameter.Type)}{value}";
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
