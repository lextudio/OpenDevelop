#nullable enable
using System;
using System.Collections.Generic;
using System.IO;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.SharpDevelop.Services;

// The part that needs no project system, so that the unit tests can use it.
internal static partial class ProjectBrowserTreeBuilder
{
    /// <summary>The tree of a project to read, from its list of files: they need not exist yet.</summary>
    internal static ProjectBrowserNodeModel BuildReadOnlyTree(ReadOnlyProject project)
    {
        var root = new ProjectBrowserNodeModel(project.Name, project.Folder, true, ProjectBrowserNodeKind.ReadOnlyProject) {
            Project = project,
            LoadChildrenAsync = node => ReadOnlyNodeLoader.LoadAsync(node, project)
        };
        if (project.Files.Count == 0)
            return root;
        var source = new ProjectBrowserNodeModel(StringParser.Parse("${res:ProjectBrowser.Source}"), project.Folder, true, ProjectBrowserNodeKind.ReadOnlySource);
        root.Children.Add(source);
        var folders = new Dictionary<string, ProjectBrowserNodeModel>(StringComparer.OrdinalIgnoreCase) { [""] = source };
        foreach (var file in project.Files)
            FolderNode(Path.GetDirectoryName(file) ?? "").Children.Add(new ProjectBrowserNodeModel(Path.GetFileName(file),
                Path.Combine(project.Folder, file), false, ProjectBrowserNodeKind.ReadOnlyFile));
        SortChildren(root);
        return root;

        ProjectBrowserNodeModel FolderNode(string relative)
        {
            if (folders.TryGetValue(relative, out var node))
                return node;
            node = new ProjectBrowserNodeModel(Path.GetFileName(relative), Path.Combine(project.Folder, relative), true, ProjectBrowserNodeKind.ReadOnlyFolder);
            folders.Add(relative, node);
            FolderNode(Path.GetDirectoryName(relative) ?? "").Children.Add(node);
            return node;
        }
    }

    private static void SortChildren(ProjectBrowserNodeModel node, Func<bool>? cancelled = null)
    {
        if (cancelled?.Invoke() == true)
            throw new OperationCanceledException();
        node.Children.Sort((a, b) =>
        {
            int order = GetSortOrder(a.Kind).CompareTo(GetSortOrder(b.Kind));
            if (order != 0) return order;

            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

        foreach (var child in node.Children)
        {
            SortChildren(child, cancelled);
        }
    }

    private static int GetSortOrder(ProjectBrowserNodeKind kind) => kind switch
    {
        ProjectBrowserNodeKind.DependenciesFolder => -2,
        ProjectBrowserNodeKind.ReferencesFolder => -2,
        ProjectBrowserNodeKind.PackagesFolder => -2,
        ProjectBrowserNodeKind.Folder or ProjectBrowserNodeKind.GhostFolder or ProjectBrowserNodeKind.WorkspaceFolder or ProjectBrowserNodeKind.ReadOnlyFolder => -1,
        ProjectBrowserNodeKind.SourceMember => 1, // below the files nested in the same file
        _ => 0,
    };
}
