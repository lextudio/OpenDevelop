#nullable enable
using System.Collections.Generic;
using System.Linq;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Extensibility;

namespace ICSharpCode.SharpDevelop.Services;

/// <summary>
/// The nodes selected in the Projects pad. <see cref="Current"/>, the one clicked last, is what everything about a single
/// node works on; the others count only for the commands that take several.
/// </summary>
internal sealed class ProjectBrowserSelection
{
    private readonly HashSet<ProjectBrowserNodeModel> nodes = new();
    private ProjectBrowserNodeModel? anchor;

    /// <summary>One of the selected nodes; null when none is.</summary>
    public ProjectBrowserNodeModel? Current { get; private set; }

    public int Count => nodes.Count;

    /// <summary>Selects <paramref name="node"/> alone.</summary>
    public void Select(ProjectBrowserNodeModel? node)
    {
        Replace(node == null ? [] : [node]);
        Current = anchor = node;
    }

    /// <summary>Makes a selected node the current one; the others stay selected.</summary>
    public void MakeCurrent(ProjectBrowserNodeModel node)
    {
        if (nodes.Contains(node))
            Current = node;
    }

    /// <summary>Adds a node, or takes it out. The only one stays.</summary>
    /// <param name="visible">The rows of the tree, from top to bottom.</param>
    public void Toggle(ProjectBrowserNodeModel node, IReadOnlyList<ProjectBrowserNodeModel> visible)
    {
        Keep(visible);
        if (nodes.Add(node)) {
            node.IsSelected = true;
            Current = node;
        } else if (nodes.Count > 1) {
            nodes.Remove(node);
            node.IsSelected = false;
            if (Current == node)
                Current = visible.First(nodes.Contains);
        }
        anchor = node;
    }

    /// <summary>Selects the rows from the last node selected by itself to <paramref name="node"/>.</summary>
    public void ExtendTo(ProjectBrowserNodeModel node, IReadOnlyList<ProjectBrowserNodeModel> visible)
    {
        var rows = visible.ToList();
        int to = rows.IndexOf(node);
        int from = anchor == null ? -1 : rows.IndexOf(anchor);
        if (to < 0 || from < 0) {
            Select(node);
            return;
        }
        Replace(rows.GetRange(System.Math.Min(from, to), System.Math.Abs(to - from) + 1));
        Current = node;
    }

    /// <summary>Drops the nodes that are no rows of the tree any more: they are gone, or below a node that was collapsed.</summary>
    public void Keep(IReadOnlyList<ProjectBrowserNodeModel> visible)
    {
        if (nodes.Count < 2)
            return;
        var rows = visible.Where(nodes.Contains).ToList();
        if (rows.Count == nodes.Count)
            return;
        Replace(rows);
        if (Current == null || !nodes.Contains(Current))
            Current = rows.FirstOrDefault();
    }

    private void Replace(IReadOnlyCollection<ProjectBrowserNodeModel> selected)
    {
        foreach (var node in nodes)
            node.IsSelected = false;
        nodes.Clear();
        foreach (var node in selected) {
            nodes.Add(node);
            node.IsSelected = true;
        }
    }
}

/// <summary>
/// What the context menu of several nodes is shown for. The menu has a place of its own in the add-in tree, so that no
/// command made for one node gets there and acts on just one of them.
/// </summary>
internal sealed record ProjectBrowserSelectionContext(IReadOnlyList<ProjectBrowserNodeContext> Nodes) : ISelectedPathsSource, IMenuOwnerActions, IOwnerState
{
    public IReadOnlyList<string> SelectedPaths { get; } = Nodes.Select(node => node.FullPath).ToArray();

    public string ContextMenuPath => "/SharpDevelop/Pads/ProjectBrowser/ContextMenu/"
        + (Nodes.All(node => node.Kind == ProjectBrowserNodeKind.ReadOnlyProject) ? "ReadOnlyProjectNodes" : "SeveralNodes");

    public IEnumerable<string> AvailableActions => ServiceSingleton.GetRequiredService<IProjectBrowserController>().GetActions(Nodes);

    /// <summary>The states that all of the nodes have.</summary>
    public System.Enum InternalState => Nodes.Select(node => node.State).Aggregate((all, state) => all & state);
}
