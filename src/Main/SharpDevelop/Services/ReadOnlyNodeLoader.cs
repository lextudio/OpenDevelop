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
    /// <summary>Adds the nodes of all providers above the project's own folders and files. Call it on the main thread.</summary>
    public static async Task LoadAsync(ProjectBrowserNodeModel root, ReadOnlyProject project, IEnumerable<IReadOnlyNodeProvider>? providers = null)
    {
        var nodes = new List<IReadOnlyNode>();
        foreach (var provider in providers ?? AddInTree.BuildItems<IReadOnlyNodeProvider>(IReadOnlyNodeProvider.AddInTreePath, null, false)) {
            try {
                nodes.AddRange(await provider.GetNodesAsync(project, CancellationToken.None));
            } catch (Exception ex) {
                LoggingService.Error($"No nodes of {provider.GetType()} for {project.Name}.", ex);
            }
        }
        for (int i = 0; i < nodes.Count; i++)
            root.Children.Insert(i, CreateNode(nodes[i], root.FullPath));
    }

    static ProjectBrowserNodeModel CreateNode(IReadOnlyNode source, string folder)
    {
        var node = new ProjectBrowserNodeModel(source.Name, folder, true, ProjectBrowserNodeKind.ReadOnlyNode) { Source = source };
        if (source.HasChildren) {
            // Only a node with a child can be expanded.
            var loading = new ProjectBrowserNodeModel(StringParser.Parse("${res:ProjectBrowser.Loading}"), folder, false, ProjectBrowserNodeKind.ReadOnlyFolder);
            node.Children.Add(loading);
            node.LoadChildrenAsync = async _ => {
                try {
                    foreach (var child in await source.GetChildrenAsync(CancellationToken.None))
                        node.Children.Add(CreateNode(child, folder));
                } catch (Exception ex) {
                    MessageService.ShowException(ex, source.Name);
                } finally {
                    node.Children.Remove(loading);
                }
            };
        }
        return node;
    }
}
