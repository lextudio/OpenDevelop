#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.SharpDevelop.Services;

/// <summary>Shows the nodes that add-ins have for a read-only project (<see cref="IReadOnlyNodeProvider"/>) in the Projects pad.</summary>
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

    /// <summary>Shows <paramref name="nodes"/> first below <paramref name="parent"/>. A node with the same name as before stays the same object, so that it stays expanded and selected. Returns those whose children are to be updated too.</summary>
    static List<ProjectBrowserNodeModel> Merge(ProjectBrowserNodeModel parent, IReadOnlyList<IReadOnlyNode> nodes)
    {
        var children = parent.Children;
        var expanded = new List<ProjectBrowserNodeModel>();
        for (int i = 0; i < nodes.Count; i++) {
            var source = nodes[i];
            string name = source.Name;
            int existing = i;
            while (existing < children.Count && (children[existing].Source == null || children[existing].Name != name))
                existing++;
            if (existing == children.Count || CanExpand(children[existing]) != source.HasChildren) {
                children.Insert(i, CreateNode(source, parent.FullPath));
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
                LoadLater(node);
        }
        // The project's own folder stays.
        for (int i = children.Count - 1; i >= nodes.Count; i--)
            if (children[i].Source != null || parent.Source != null)
                children.RemoveAt(i);
        return expanded;
    }

    static bool CanExpand(ProjectBrowserNodeModel node) => node.Children.Count > 0 || node.LoadChildrenAsync != null;

    static ProjectBrowserNodeModel CreateNode(IReadOnlyNode source, string folder)
    {
        var node = new ProjectBrowserNodeModel(source.Name, folder, true, ProjectBrowserNodeKind.ReadOnlyNode) { Source = source };
        if (source.HasChildren)
            LoadLater(node);
        return node;
    }

    static void LoadLater(ProjectBrowserNodeModel node)
    {
        node.Children.Clear();
        // Only a node with a child can be expanded.
        node.Children.Add(new ProjectBrowserNodeModel(StringParser.Parse("${res:ProjectBrowser.Loading}"), node.FullPath, false, ProjectBrowserNodeKind.ReadOnlyFolder));
        node.LoadChildrenAsync = UpdateChildrenAsync;
    }
}
