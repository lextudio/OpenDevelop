#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.SharpDevelop.Services;

/// <summary>Shows the nodes that add-ins have for a read-only project (<see cref="IReadOnlyNodeProvider"/>) in the Projects pad, and the types of source files.</summary>
internal static class ReadOnlyNodeLoader
{
    /// <summary>Shows the nodes of all providers above the project's folder of files. Call it on the main thread, also when the providers have other nodes now.</summary>
    public static Task LoadAsync(ProjectBrowserNodeModel root, ReadOnlyProject project, IEnumerable<IReadOnlyNodeProvider>? providers = null)
        => UpdateAsync(root, async () => {
            var nodes = new List<IReadOnlyNode>();
            foreach (var provider in providers ?? AddInTree.BuildItems<IReadOnlyNodeProvider>(IReadOnlyNodeProvider.AddInTreePath, null, false)) {
                try {
                    nodes.AddRange(await provider.GetNodesAsync(project, CancellationToken.None));
                } catch (Exception ex) {
                    LoggingService.Error($"No nodes of {provider.GetType()} for {project.Name}.", ex);
                }
            }
            return nodes;
        });

    /// <summary>
    /// Lets a source file be expanded to its types and members, below the files nested in it. <paramref name="getMembers"/> is asked for
    /// them each time the file is expanded, and when <see cref="ProjectBrowserNodeModel.UpdateIfExpanded"/> is called.
    /// </summary>
    public static void ShowMembers(ProjectBrowserNodeModel file, Func<Task<IReadOnlyList<IReadOnlyNode>>> getMembers)
    {
        LoadLater(file, LoadAsync);

        Task LoadAsync(ProjectBrowserNodeModel node)
        {
            node.LoadChildrenAsync = LoadAsync;
            return UpdateAsync(node, getMembers);
        }
    }

    // One update of a node after the other. Those of its expanded children follow.
    static Task UpdateAsync(ProjectBrowserNodeModel parent, Func<Task<IReadOnlyList<IReadOnlyNode>>> getNodes)
    {
        return parent.Updating = RunAsync(parent.Updating);

        async Task RunAsync(Task before)
        {
            await before; // never fails
            IReadOnlyList<IReadOnlyNode> nodes = [];
            try {
                nodes = await getNodes();
            } catch (Exception ex) {
                MessageService.ShowException(ex, parent.Name);
            }
            foreach (var expanded in Merge(parent, nodes))
                await UpdateChildrenAsync(expanded);
        }
    }

    static Task UpdateChildrenAsync(ProjectBrowserNodeModel node) => UpdateAsync(node, () => node.Source!.GetChildrenAsync(CancellationToken.None));

    /// <summary>Shows <paramref name="nodes"/> first below <paramref name="parent"/>, or last when it is a source file. A node with the same name as before stays the same object, so that it stays expanded and selected. Returns those whose children are to be updated too.</summary>
    static List<ProjectBrowserNodeModel> Merge(ProjectBrowserNodeModel parent, IReadOnlyList<IReadOnlyNode> nodes)
    {
        var children = parent.Children;
        var expanded = new List<ProjectBrowserNodeModel>();
        int first = parent.Kind is ProjectBrowserNodeKind.File or ProjectBrowserNodeKind.LinkedFile
            ? children.TakeWhile(child => child.Kind != ProjectBrowserNodeKind.SourceMember).Count() : 0;
        for (int i = first; i < first + nodes.Count; i++) {
            var source = nodes[i - first];
            string name = source.Name;
            int existing = i;
            while (existing < children.Count && (children[existing].Source == null || children[existing].Name != name))
                existing++;
            if (existing == children.Count || CanExpand(children[existing]) != source.HasChildren) {
                children.Insert(i, CreateNode(source, parent));
                continue;
            }
            if (existing != i)
                children.Move(existing, i);
            var node = children[i];
            node.Source = source;
            if (node.LoadChildrenAsync != null || !source.HasChildren)
                continue;
            if (node.IsExpanded)
                expanded.Add(node);
            else
                LoadLater(node, UpdateChildrenAsync);
        }
        // The project's own folder stays.
        for (int i = children.Count - 1; i >= first + nodes.Count; i--)
            if (children[i].Source != null || parent.Source != null || children[i].Kind == ProjectBrowserNodeKind.SourceMember)
                children.RemoveAt(i);
        return expanded;
    }

    static bool CanExpand(ProjectBrowserNodeModel node) => node.Children.Count > 0 || node.LoadChildrenAsync != null;

    static ProjectBrowserNodeModel CreateNode(IReadOnlyNode source, ProjectBrowserNodeModel parent)
    {
        var node = new ProjectBrowserNodeModel(source.Name, parent.FullPath, IsReadOnly(parent), KindOfChildren(parent), projectPathHint: parent.ProjectPathHint) { Source = source };
        if (source.HasChildren)
            LoadLater(node, UpdateChildrenAsync);
        return node;
    }

    static bool IsReadOnly(ProjectBrowserNodeModel parent) => parent.Kind is ProjectBrowserNodeKind.ReadOnlyProject or ProjectBrowserNodeKind.ReadOnlyNode;

    static ProjectBrowserNodeKind KindOfChildren(ProjectBrowserNodeModel parent) => IsReadOnly(parent) ? ProjectBrowserNodeKind.ReadOnlyNode : ProjectBrowserNodeKind.SourceMember;

    static void LoadLater(ProjectBrowserNodeModel node, Func<ProjectBrowserNodeModel, Task> load)
    {
        if (node.Source != null)
            node.Children.Clear();
        // Only a node with a child can be expanded.
        node.Children.Add(new ProjectBrowserNodeModel(StringParser.Parse("${res:ProjectBrowser.Loading}"), node.FullPath, false,
            IsReadOnly(node) ? ProjectBrowserNodeKind.ReadOnlyFolder : ProjectBrowserNodeKind.SourceMember));
        node.LoadChildrenAsync = load;
    }
}
