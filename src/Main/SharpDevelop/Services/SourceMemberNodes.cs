#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor.CodeCompletion;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.SharpDevelop.Services;

/// <summary>The types and members of a C# file as nodes of the Projects pad.</summary>
internal static class SourceMemberNodes
{
    static readonly HashSet<string> readFiles = new(StringComparer.OrdinalIgnoreCase);
    static ISourceMemberIcons? icons;

    /// <summary>Whether the types of the file have been asked for. Call it on the main thread.</summary>
    public static bool WasRead(string file) => readFiles.Contains(file);

    /// <summary>The types in the text of the open document, or else in the file. A file that cannot be read has none. Call it on the main thread.</summary>
    public static async Task<IReadOnlyList<IReadOnlyNode>> ReadAsync(string file, string? projectFile)
    {
        readFiles.Add(file);
        var fileName = FileName.Create(file);
        var project = SD.ProjectService.CurrentSolution?.Projects.FirstOrDefault(candidate => string.Equals(candidate.FileName?.ToString(), projectFile, StringComparison.OrdinalIgnoreCase));
        IReadOnlyList<SourceMember> members;
        try {
            var text = await SD.FileService.GetFileContentAsync(fileName);
            members = await Task.Run(() => CSharpSourceMembers.Parse(text.Text, PreprocessorSymbols(project)));
        } catch (ObjectDisposedException) {
            return []; // the solution was closed meanwhile
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            LoggingService.Warn($"Cannot read the types of {file}.", ex);
            return [];
        }
        icons ??= AddInTree.BuildItems<IReadOnlyNodeProvider>(IReadOnlyNodeProvider.AddInTreePath, null, false).OfType<ISourceMemberIcons>().FirstOrDefault();
        return Nodes(members, fileName);
    }

    static IReadOnlyList<string> PreprocessorSymbols(IProject? project)
    {
        if (project is not MSBuildBasedProject msbuild)
            return [];
        var items = msbuild.GetEvaluatedProjectItems().ToLookup(item => item.ItemType, StringComparer.OrdinalIgnoreCase);
        return [.. (msbuild.GetEvaluatedProperty("DefineConstants") ?? "").Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            .. ImplicitDefineConstants.Get(msbuild.GetEvaluatedProperty, type => items[type].Select(item => (item.EvaluatedInclude, (Func<string, string?>)item.GetMetadata)))];
    }

    static IReadOnlyList<IReadOnlyNode> Nodes(IReadOnlyList<SourceMember> members, FileName file) => members.Select(member => new Node(member, file)).ToArray();

    // Without the add-in that has the icons, those of the completion list.
    static ImageSource? IconOf(SourceMember member) => icons?.GetIcon(member) ?? (member.Kind switch {
        SourceMemberKind.Class => CompletionImage.Class,
        SourceMemberKind.Struct => CompletionImage.Struct,
        SourceMemberKind.Interface => CompletionImage.Interface,
        SourceMemberKind.Enum => CompletionImage.Enum,
        SourceMemberKind.Delegate => CompletionImage.Delegate,
        SourceMemberKind.Field => CompletionImage.Field,
        SourceMemberKind.FieldReadOnly => CompletionImage.ReadOnlyField,
        SourceMemberKind.Literal => CompletionImage.Literal,
        SourceMemberKind.EnumValue => CompletionImage.EnumValue,
        SourceMemberKind.Property => CompletionImage.Property,
        SourceMemberKind.Indexer => CompletionImage.Indexer,
        SourceMemberKind.Event => CompletionImage.Event,
        SourceMemberKind.Constructor => CompletionImage.Constructor,
        SourceMemberKind.Operator => CompletionImage.Operator,
        _ => CompletionImage.Method
    }).BaseImage;

    sealed class Node(SourceMember member, FileName file) : IReadOnlyNode
    {
        public string Name => member.Name;
        public ImageSource? Icon => IconOf(member);
        public bool HasChildren => member.Children.Count > 0;
        public string SourceFile => file;
        public Task<IReadOnlyList<IReadOnlyNode>> GetChildrenAsync(CancellationToken cancellationToken) => Task.FromResult(Nodes(member.Children, file));
        public void Open() => SD.FileService.JumpToFilePosition(file, member.Line, member.Column);
        public ContextMenu? CreateContextMenu() => null;
    }
}
