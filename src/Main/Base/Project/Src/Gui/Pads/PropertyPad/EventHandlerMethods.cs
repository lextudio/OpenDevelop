#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using VB = Microsoft.CodeAnalysis.VisualBasic;
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>
/// Finds in a C# or Visual Basic file the methods that can handle an event. It reads the source only, so a type counts by the name that is
/// written: <c>MouseEventArgs</c> fits <c>System.Windows.Input.MouseEventArgs</c>, and an alias for it is not known.
/// </summary>
public static class EventHandlerMethods
{
    public static bool Knows(string path)
        => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || IsVisualBasic(path);

    static bool IsVisualBasic(string path) => path.EndsWith(".vb", StringComparison.OrdinalIgnoreCase);

    /// <summary>The instance methods without a result whose parameters are an object and <paramref name="argsType"/>, a full name as
    /// <c>EventHandlerSignature</c> gives it.</summary>
    /// <param name="fullClassName">The class with its namespace. The namespace counts in C# only: a Visual Basic file does not say the root
    /// namespace of its project.</param>
    public static IEnumerable<string> Find(string path, string source, string fullClassName, string argsType)
        => IsVisualBasic(path) ? FindVisualBasic(source, fullClassName, argsType) : FindCSharp(source, fullClassName, argsType);

    /// <summary>The class of a file, with its namespace, that has a method of this name; null when none has.</summary>
    public static string? ClassWithMethod(string path, string source, string methodName)
        => IsVisualBasic(path)
            ? VB.VisualBasicSyntaxTree.ParseText(source).GetRoot().DescendantNodes().OfType<VBSyntax.MethodStatementSyntax>()
                .FirstOrDefault(method => string.Equals(method.Identifier.ValueText, methodName, StringComparison.OrdinalIgnoreCase))
                ?.FirstAncestorOrSelf<VBSyntax.ClassBlockSyntax>()?.ClassStatement.Identifier.ValueText
            : CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
                .FirstOrDefault(method => method.Identifier.ValueText == methodName)?.Parent is ClassDeclarationSyntax type ? FullNameOf(type) : null;

    static IEnumerable<string> FindCSharp(string source, string fullClassName, string argsType)
    {
        return CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>()
            .Where(type => FullNameOf(type) == fullClassName).SelectMany(type => type.Members).OfType<MethodDeclarationSyntax>()
            .Where(method => method.ReturnType is PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword }
                && method.TypeParameterList == null && method.ExplicitInterfaceSpecifier == null && !method.Modifiers.Any(SyntaxKind.StaticKeyword)
                && method.ParameterList.Parameters is { Count: 2 } parameters && parameters.All(parameter => parameter.Modifiers.Count == 0)
                && Fits(parameters[0].Type?.ToString(), "System.Object", StringComparison.Ordinal)
                && Fits(parameters[1].Type?.ToString(), argsType, StringComparison.Ordinal))
            .Select(method => method.Identifier.ValueText);
    }

    static string FullNameOf(ClassDeclarationSyntax type)
        => string.Join(".", type.AncestorsAndSelf().Reverse().Select(node => node switch {
            BaseNamespaceDeclarationSyntax space => space.Name.ToString(),
            TypeDeclarationSyntax outer => outer.Identifier.ValueText,
            _ => null
        }).Where(part => part != null));

    static IEnumerable<string> FindVisualBasic(string source, string fullClassName, string argsType)
    {
        var name = fullClassName.Split('.').Last();
        return VB.VisualBasicSyntaxTree.ParseText(source).GetRoot().DescendantNodes().OfType<VBSyntax.ClassBlockSyntax>()
            .Where(type => string.Equals(type.ClassStatement.Identifier.ValueText, name, StringComparison.OrdinalIgnoreCase)).SelectMany(type => type.Members).OfType<VBSyntax.MethodBlockSyntax>().Select(block => block.SubOrFunctionStatement)
            .Where(method => method.IsKind(VB.SyntaxKind.SubStatement) && method.TypeParameterList == null
                && !method.Modifiers.Any(modifier => modifier.IsKind(VB.SyntaxKind.SharedKeyword))
                && method.ParameterList?.Parameters is { Count: 2 } parameters
                && parameters.All(parameter => parameter.Modifiers.All(modifier => modifier.IsKind(VB.SyntaxKind.ByValKeyword)))
                && (parameters[0].AsClause == null || Fits(TypeOf(parameters[0]), "System.Object", StringComparison.OrdinalIgnoreCase))
                && Fits(TypeOf(parameters[1]), argsType, StringComparison.OrdinalIgnoreCase))
            .Select(method => method.Identifier.ValueText);

        static string? TypeOf(VBSyntax.ParameterSyntax parameter)
            => parameter.AsClause?.Type.ToString().Replace("(Of ", "<", StringComparison.OrdinalIgnoreCase).Replace(')', '>');
    }

    /// <summary>Whether the written name can mean the type: the same name, with as much of the namespace as is written.</summary>
    static bool Fits(string? written, string fullName, StringComparison comparison)
    {
        if (written == null)
            return false;
        var (name, argument) = Split(written);
        var (full, fullArgument) = Split(fullName);
        name = Keyword(name, comparison);
        return (name.Equals(full, comparison) || full.EndsWith("." + name, comparison))
            && (argument == null ? fullArgument == null : fullArgument != null && Fits(argument, fullArgument, comparison));
    }

    static (string Name, string? Argument) Split(string type)
    {
        type = type.Trim().TrimEnd('?');
        foreach (var root in new[] { "global::", "Global." })
            if (type.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                type = type[root.Length..];
        var open = type.IndexOf('<');
        return open > 0 && type.EndsWith('>') ? (type[..open].Trim(), type[(open + 1)..^1]) : (type, null);
    }

    static string Keyword(string name, StringComparison comparison) => (comparison == StringComparison.Ordinal ? name : name.ToLowerInvariant()) switch {
        "object" => "System.Object",
        "string" => "System.String",
        "bool" => "System.Boolean",
        "int" or "integer" => "System.Int32",
        "long" => "System.Int64",
        "double" => "System.Double",
        "float" => "System.Single",
        _ => name
    };
}
