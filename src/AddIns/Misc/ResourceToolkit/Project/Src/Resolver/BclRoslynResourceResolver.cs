using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Hornung.ResourceToolkit.Resolver
{
    /// <summary>
    /// Finds the resource that code asks a ResourceManager for. The resource set is the one the ResourceManager was created
    /// with, so its declaration and its initialization are looked for: in the same file, or in the file of the class that has it.
    /// </summary>
    public class BclRoslynResourceResolver : IRoslynResourceResolver
    {
        // Something.GetString("..."), Something.ApplyResources(obj, "...") and Something["..."]
        public ResourceResolveResult Resolve(SyntaxNode node, SemanticModel semanticModel, string fileName, string fileContent, char? charTyped)
        {
            if (node is not LiteralExpressionSyntax literal || !literal.IsKind(SyntaxKind.StringLiteralExpression)
                || literal.Parent is not ArgumentSyntax { Parent: BaseArgumentListSyntax list } argument) {
                return null;
            }

            int index = list.Arguments.IndexOf(argument);
            ExpressionSyntax manager = null;
            bool isPrefix = false;
            if (list.Parent is ElementAccessExpressionSyntax element && index == 0) {
                manager = element.Expression;
            } else if (list.Parent is InvocationExpressionSyntax invocation) {
                (manager, string method) = invocation.Expression switch {
                    MemberAccessExpressionSyntax member => (member.Expression, member.Name.Identifier.Text),
                    MemberBindingExpressionSyntax binding => (invocation.Ancestors().OfType<ConditionalAccessExpressionSyntax>().FirstOrDefault()?.Expression, binding.Name.Identifier.Text),
                    _ => (null, null),
                };
                isPrefix = method == "ApplyResources";
                if (isPrefix ? index != 1 : index != 0 || method is not ("GetString" or "GetObject" or "GetStream")) {
                    return null;
                }
            }

            ResourceSetReference resourceSet = manager == null ? null : FindResourceSet(manager, 0);
            if (resourceSet == null) {
                return null;
            }
            string key = literal.Token.ValueText;
            return isPrefix
                ? new ResourcePrefixResolveResult(resourceSet, key)
                : new ResourceResolveResult(resourceSet, key) { KeySpan = RoslynResourceResolver.GetKeySpan(literal) };
        }

        public IEnumerable<string> GetPossiblePatternsForFile(string fileName)
        {
            return new string[] {
                "GetString",
                "GetObject",
                "GetStream",
                "ApplyResources",
                "["
            };
        }

        /// <summary>The resource set of the ResourceManager that <paramref name="expression"/> gives, or null.</summary>
        static ResourceSetReference FindResourceSet(ExpressionSyntax expression, int depth)
        {
            if (depth > 5) {
                return null;
            }
            switch (expression) {
                case ParenthesizedExpressionSyntax parenthesized:
                    return FindResourceSet(parenthesized.Expression, depth);
                case PostfixUnaryExpressionSyntax notNull when notNull.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                    return FindResourceSet(notNull.Operand, depth);
                case ObjectCreationExpressionSyntax creation:
                    return FromCreation(creation, creation.Type);
                case IdentifierNameSyntax identifier:
                    return FindByName(identifier, identifier.Identifier.Text, depth);
                case MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax or BaseExpressionSyntax } member:
                    return FindInEnclosingTypes(member, member.Name.Identifier.Text, depth);
                case MemberAccessExpressionSyntax { Expression: SimpleNameSyntax or MemberAccessExpressionSyntax or AliasQualifiedNameSyntax } member:
                    return FindInTypes(FindTypes(LastName(member.Expression), member.SyntaxTree), member.Name.Identifier.Text, depth);
                default:
                    return null;
            }
        }

        static ResourceSetReference FindByName(SyntaxNode use, string name, int depth)
        {
            foreach (SyntaxNode scope in use.Ancestors()) {
                if (scope is TypeDeclarationSyntax) {
                    break;
                }
                IEnumerable<ParameterSyntax> parameters = scope switch {
                    BaseMethodDeclarationSyntax method => method.ParameterList.Parameters,
                    LocalFunctionStatementSyntax function => function.ParameterList.Parameters,
                    ParenthesizedLambdaExpressionSyntax lambda => lambda.ParameterList.Parameters,
                    SimpleLambdaExpressionSyntax lambda => new[] { lambda.Parameter },
                    _ => Enumerable.Empty<ParameterSyntax>(),
                };
                if (parameters.Any(p => p.Identifier.Text == name)) {
                    return null;
                }
                foreach (SyntaxNode child in scope.ChildNodes()) {
                    VariableDeclarationSyntax declaration = (child is GlobalStatementSyntax global ? global.Statement : child) switch {
                        LocalDeclarationStatementSyntax local => local.Declaration,
                        VariableDeclarationSyntax used => used,
                        _ => null,
                    };
                    VariableDeclaratorSyntax variable = declaration?.Variables.FirstOrDefault(v => v.Identifier.Text == name);
                    if (variable != null) {
                        return FromVariable(variable, declaration.Type, new[] { scope }, depth);
                    }
                }
            }
            return FindInEnclosingTypes(use, name, depth);
        }

        static ResourceSetReference FindInEnclosingTypes(SyntaxNode use, string name, int depth)
        {
            foreach (TypeDeclarationSyntax type in use.Ancestors().OfType<TypeDeclarationSyntax>()) {
                // All parts of a partial class that are in this file.
                TypeDeclarationSyntax[] parts = TypesOf(use.SyntaxTree, type.Identifier.Text).ToArray();
                if (parts.Any(part => part.Members.Any(member => Declares(member, name)))) {
                    return FindInTypes(parts, name, depth);
                }
            }
            return null;
        }

        static bool Declares(MemberDeclarationSyntax member, string name) => member switch {
            FieldDeclarationSyntax field => field.Declaration.Variables.Any(v => v.Identifier.Text == name),
            PropertyDeclarationSyntax property => property.Identifier.Text == name,
            _ => false,
        };

        static ResourceSetReference FindInTypes(IReadOnlyCollection<TypeDeclarationSyntax> types, string name, int depth)
        {
            foreach (MemberDeclarationSyntax member in types.SelectMany(type => type.Members).Where(member => Declares(member, name))) {
                ResourceSetReference found = member is PropertyDeclarationSyntax property
                    ? FromProperty(property, types, depth)
                    : FromVariable(((FieldDeclarationSyntax)member).Declaration.Variables.First(v => v.Identifier.Text == name), ((FieldDeclarationSyntax)member).Declaration.Type, types, depth);
                if (found != null) {
                    return found;
                }
            }
            return null;
        }

        static ResourceSetReference FromVariable(VariableDeclaratorSyntax variable, TypeSyntax type, IEnumerable<SyntaxNode> scopes, int depth)
        {
            return FromValue(variable.Initializer?.Value, type, depth) ?? FromAssignments(variable.Identifier.Text, type, scopes, depth);
        }

        static ResourceSetReference FromProperty(PropertyDeclarationSyntax property, IEnumerable<SyntaxNode> types, int depth)
        {
            // The class of a .resx file creates its ResourceManager in the property itself.
            foreach (ObjectCreationExpressionSyntax creation in property.DescendantNodes().OfType<ObjectCreationExpressionSyntax>()) {
                if (FromCreation(creation, creation.Type) is { } found) {
                    return found;
                }
            }
            IEnumerable<ExpressionSyntax> values = property.DescendantNodes().Select(node => node switch {
                ArrowExpressionClauseSyntax arrow => arrow.Expression,
                ReturnStatementSyntax statement => statement.Expression,
                EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax } initializer => initializer.Value,
                _ => null,
            });
            foreach (ExpressionSyntax value in values) {
                if (FromValue(value, property.Type, depth) is { } found) {
                    return found;
                }
            }
            return FromAssignments(property.Identifier.Text, property.Type, types, depth);
        }

        static ResourceSetReference FromAssignments(string name, TypeSyntax type, IEnumerable<SyntaxNode> scopes, int depth)
        {
            foreach (AssignmentExpressionSyntax assignment in scopes.SelectMany(scope => scope.DescendantNodes()).OfType<AssignmentExpressionSyntax>()) {
                if (LastName(assignment.Left) == name && FromValue(assignment.Right, type, depth) is { } found) {
                    return found;
                }
            }
            return null;
        }

        static ResourceSetReference FromValue(ExpressionSyntax value, TypeSyntax declaredType, int depth) => value switch {
            null => null,
            ImplicitObjectCreationExpressionSyntax creation => FromCreation(creation, declaredType),
            AssignmentExpressionSyntax assignment => FromValue(assignment.Right, declaredType, depth),
            _ => FindResourceSet(value, depth + 1),
        };

        static ResourceSetReference FromCreation(BaseObjectCreationExpressionSyntax creation, TypeSyntax type)
        {
            if (creation.ArgumentList == null || !IsResourceManager(type, 0)) {
                return null;
            }
            string fileName = creation.SyntaxTree.FilePath;
            foreach (ArgumentSyntax argument in creation.ArgumentList.Arguments) {
                if (argument.Expression is LiteralExpressionSyntax { Token.Value: string { Length: > 0 } name }) {
                    return RoslynResourceResolver.GetResourceSetReference(fileName, name);
                }
                if (argument.Expression is TypeOfExpressionSyntax typeOf) {
                    ResourceSetReference[] sets = PossibleFullNames(typeOf.Type).Select(n => RoslynResourceResolver.GetResourceSetReference(fileName, n)).ToArray();
                    return sets.FirstOrDefault(set => set.FileName != null) ?? sets[0];
                }
            }
            return null;
        }

        /// <summary>System.Resources.ResourceManager, or a class derived from it that is an alias or is declared in the same file.</summary>
        static bool IsResourceManager(TypeSyntax type, int depth)
        {
            string name = LastName(type);
            if (name is "ResourceManager" or "ComponentResourceManager") {
                return true;
            }
            if (name == null || depth > 5) {
                return false;
            }
            return type.SyntaxTree.GetRoot().DescendantNodes().OfType<UsingDirectiveSyntax>().Any(u => u.Alias?.Name.Identifier.Text == name && LastName(u.NamespaceOrType) != name && IsResourceManager(u.NamespaceOrType, depth + 1))
                || TypesOf(type.SyntaxTree, name).Any(t => t.BaseList != null && t.BaseList.Types.Any(b => IsResourceManager(b.Type, depth + 1)));
        }

        static IEnumerable<string> PossibleFullNames(TypeSyntax type)
        {
            string name = type.ToString().Replace("global::", "").Replace(" ", "");
            TypeDeclarationSyntax declared = TypesOf(type.SyntaxTree, LastName(type)).FirstOrDefault();
            if (declared != null) {
                yield return string.Join(".", declared.AncestorsAndSelf().Reverse().Select(node => node switch {
                    BaseNamespaceDeclarationSyntax ns => ns.Name.ToString(),
                    TypeDeclarationSyntax t => t.Identifier.Text,
                    _ => null,
                }).Where(part => part != null));
            }
            foreach (BaseNamespaceDeclarationSyntax ns in type.Ancestors().OfType<BaseNamespaceDeclarationSyntax>()) {
                yield return ns.Name + "." + name;
            }
            yield return name;
        }

        /// <summary>The class with this name: in the file itself, else in the files of the project that are named after it.</summary>
        static IReadOnlyCollection<TypeDeclarationSyntax> FindTypes(string typeName, SyntaxTree tree)
        {
            if (typeName == null) {
                return Array.Empty<TypeDeclarationSyntax>();
            }
            var types = TypesOf(tree, typeName).ToList();
            if (types.Count > 0) {
                return types;
            }
            IProject project = ProjectFileDictionaryService.GetProjectForFile(tree.FilePath);
            if (project == null) {
                return types;
            }
            foreach (string file in project.Items.OfType<FileProjectItem>().Select(item => item.FileName?.ToString()).Where(file => file != null).ToArray()) {
                string name = Path.GetFileName(file);
                if (name.StartsWith(typeName + ".", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                    && ResourceResolverService.TryGetFileText(file) is { } text) {
                    types.AddRange(TypesOf(RoslynAstCacheService.GetSyntaxTree(file, text), typeName));
                }
            }
            return types;
        }

        static IEnumerable<TypeDeclarationSyntax> TypesOf(SyntaxTree tree, string name)
            => tree.GetRoot().DescendantNodes(node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax)
                .OfType<TypeDeclarationSyntax>().Where(type => type.Identifier.Text == name);

        static string LastName(SyntaxNode name) => name switch {
            SimpleNameSyntax simple => simple.Identifier.Text,
            QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.Text,
            MemberAccessExpressionSyntax member => member.Name.Identifier.Text,
            NullableTypeSyntax nullable => LastName(nullable.ElementType),
            _ => null,
        };
    }
}
