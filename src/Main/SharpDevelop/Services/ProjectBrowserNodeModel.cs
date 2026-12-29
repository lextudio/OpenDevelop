#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Controls;
using ICSharpCode.SharpDevelop.Project;
using Microsoft.VisualStudio.ProjectSystem;

namespace ICSharpCode.SharpDevelop.Services;

// Framework-agnostic tree node shape shared by both hosts' Project Browser pads (see
// doc/technotes/solution-explorer.md) - WPF-specific rendering (Icon/overlay ImageSource
// properties) lives in ProjectBrowserNodeModel.Wpf.cs, compiled only into OpenDevelop, since
// System.Windows.Media isn't available under Uno.Sdk.
internal sealed partial class ProjectBrowserNodeModel : INotifyPropertyChanged
{
    public ProjectBrowserNodeModel(
        string name,
        string fullPath,
        bool isDirectory,
        ProjectBrowserNodeKind kind,
        ISolutionItem? boundItem = null,
        IProjectTree? boundProjectTree = null,
        string? projectPathHint = null,
        string? includeHint = null,
        bool isExpanded = false,
        bool isUnavailable = false,
        string? unavailableReason = null)
    {
        Name = name;
        FullPath = fullPath;
        IsDirectory = isDirectory;
        Kind = kind;
        BoundItem = boundItem;
        BoundProjectTree = boundProjectTree;
        ProjectPathHint = projectPathHint;
        IncludeHint = includeHint;
        IsExpanded = isExpanded;
        IsUnavailable = isUnavailable;
        UnavailableReason = unavailableReason;
    }

    private string name;

    public string Name {
        get => name;
        private set {
            if (name == value)
                return;
            name = value;
            NotifyPropertyChanged();
        }
    }

    /// <summary>
    /// A project the IDE could not load (a missing project file, or a project whose load failed).
    /// Visual Studio captions it "Name (unavailable)" and dims it; the project's items are not
    /// available, so the tree stops at the node.
    /// </summary>
    public bool IsUnavailable { get; }

    /// <summary>Why the project is unavailable, shown as the node's tooltip (VS shows the same text
    /// on the unavailable item). Null for every other node.</summary>
    public string? UnavailableReason { get; }

    /// <summary>Whether the node belongs to a project that is only there to read; its name is dimmed.</summary>
    public bool IsReadOnly => Kind is ProjectBrowserNodeKind.ReadOnlyProject or ProjectBrowserNodeKind.ReadOnlyFolder or ProjectBrowserNodeKind.ReadOnlyFile
        or ProjectBrowserNodeKind.ReadOnlySource or ProjectBrowserNodeKind.ReadOnlyNode;

    /// <summary>Why the project is unavailable, or which file a decompiled assembly was read from.</summary>
    public string? ToolTip => UnavailableReason ?? Project?.DecompiledFrom?.AssemblyFile;

    public string FullPath { get; }

    public bool IsDirectory { get; }

    public ProjectBrowserNodeKind Kind { get; }

    public ISolutionItem? BoundItem { get; private set; }

    public IProjectTree? BoundProjectTree { get; private set; }

    public string? ProjectPathHint { get; private set; }

    public string? IncludeHint { get; private set; }

    private bool isExpanded;

    /// <summary>
    /// Whether the node is expanded. This is view state owned by the model (bound two-way): Solution
    /// Explorer virtualizes and recycles its rows, so a row's container can show a different node at any time.
    /// </summary>
    public bool IsExpanded {
        get => isExpanded;
        set {
            if (isExpanded == value)
                return;
            isExpanded = value;
            NotifyPropertyChanged();
            if (value && LoadChildrenAsync is { } load) {
                LoadChildrenAsync = null;
                load(this).FireAndForget();
            }
        }
    }

    private bool isSelected;

    /// <summary>Whether the node is in the pad's selection; only <see cref="ProjectBrowserSelection"/> sets it.</summary>
    public bool IsSelected {
        get => isSelected;
        set {
            if (isSelected == value)
                return;
            isSelected = value;
            NotifyPropertyChanged();
        }
    }

    private bool isMarked;

    /// <summary>Whether a frame marks the node: it is the file with the code of the type clicked last, or the one in the active editor.</summary>
    public bool IsMarked {
        get => isMarked;
        set {
            if (isMarked == value)
                return;
            isMarked = value;
            NotifyPropertyChanged();
        }
    }

    private InPlaceNameEdit? edit;

    /// <summary>Set while the user types another name in the row of the node.</summary>
    public InPlaceNameEdit? Edit {
        get => edit;
        set {
            if (edit == value)
                return;
            edit = value;
            NotifyPropertyChanged();
        }
    }

    private IReadOnlyNode? source;

    /// <summary>Set for a node an add-in shows below a read-only project, and for a type or member of a source file.</summary>
    public IReadOnlyNode? Source {
        get => source;
        set {
            if (source == value)
                return;
            source = value;
            NotifyPropertyChanged("Icon");
        }
    }

    /// <summary>The project that a <see cref="ProjectBrowserNodeKind.ReadOnlyProject"/> node shows.</summary>
    public ReadOnlyProject? Project { get; set; }

    /// <summary>Done when the last update of the add-ins' nodes below this one is; <see cref="ReadOnlyNodeLoader"/> sets it.</summary>
    public Task Updating { get; set; } = Task.CompletedTask;

    /// <summary>Adds the children that are not known yet, when the node is expanded; runs once unless it sets itself again.</summary>
    public Func<ProjectBrowserNodeModel, Task>? LoadChildrenAsync { get; set; }

    /// <summary>Sets <see cref="IsExpanded"/> on this node and all of its descendants. Nodes of add-ins are not expanded: there may be no end of them. Nor are files that have only their types below them.</summary>
    public void SetExpandedRecursive(bool expanded)
    {
        if (expanded && IsExpandedAlone)
            return;
        IsExpanded = expanded;
        foreach (var child in Children)
            child.SetExpandedRecursive(expanded);
    }

    private bool IsExpandedAlone => Kind is ProjectBrowserNodeKind.ReadOnlyNode or ProjectBrowserNodeKind.SourceMember
        || Children.Count > 0 && Children[0].Kind == ProjectBrowserNodeKind.SourceMember;

    /// <summary>Expands this node and all below it. False for a node that <see cref="SetExpandedRecursive"/> does not expand.</summary>
    public bool ExpandAllBelow()
    {
        if (IsExpandedAlone)
            return false;
        SetExpandedRecursive(true);
        return true;
    }

    public NodeCollection Children { get; } = new();

    public sealed class NodeCollection : ObservableCollection<ProjectBrowserNodeModel>
    {
        /// <summary>Sorts while the tree is built: raises no event.</summary>
        public void Sort(Comparison<ProjectBrowserNodeModel> comparison) => ((List<ProjectBrowserNodeModel>)Items).Sort(comparison);
    }

    /// <summary>Whether <see cref="MergeFrom"/> can make this node show what <paramref name="other"/> shows.</summary>
    public bool IsSameNode(ProjectBrowserNodeModel other)
        => Kind == other.Kind && Name == other.Name && FullPath == other.FullPath && IsDirectory == other.IsDirectory
            && IsUnavailable == other.IsUnavailable && UnavailableReason == other.UnavailableReason;

    /// <summary>
    /// Brings this node and its children up to date with a newly built tree. Nodes in both trees stay the same objects, so
    /// the view keeps what is expanded and selected and where it is scrolled to.
    /// </summary>
    public void MergeFrom(ProjectBrowserNodeModel updated)
    {
        BoundItem = updated.BoundItem;
        BoundProjectTree = updated.BoundProjectTree;
        ProjectPathHint = updated.ProjectPathHint;
        IncludeHint = updated.IncludeHint;
        Project = updated.Project;
        // The nodes of add-ins stand first and are in no newly built tree. The types of a file stand last and are read from the file.
        Merge(Children, updated.Children.Where(node => node.Kind != ProjectBrowserNodeKind.SourceMember).ToArray(),
            Children.TakeWhile(node => node.Kind == ProjectBrowserNodeKind.ReadOnlyNode).Count(), Children.Count(node => node.Kind == ProjectBrowserNodeKind.SourceMember));
        UpdateIfExpanded();
    }

    /// <summary>Reads the types of an expanded source file again; does nothing for other nodes.</summary>
    public void UpdateIfExpanded()
    {
        if (IsExpanded && LoadChildrenAsync is { } load)
            load(this).FireAndForget();
    }

    /// <summary>The nodes from a root down to <paramref name="node"/>; empty when it is not in the tree.</summary>
    internal static IReadOnlyList<ProjectBrowserNodeModel> PathTo(IEnumerable<ProjectBrowserNodeModel> nodes, ProjectBrowserNodeModel? node)
    {
        foreach (var candidate in nodes) {
            if (candidate == node)
                return [node];
            if (PathTo(candidate.Children, node) is { Count: > 0 } path)
                return [candidate, .. path];
        }
        return [];
    }

    /// <summary>What to select in place of <paramref name="node"/> once it is gone, the best first: those after it, those before it, its parent, and so on up.</summary>
    internal static IReadOnlyList<ProjectBrowserNodeModel> Neighbours(IReadOnlyList<ProjectBrowserNodeModel> roots, ProjectBrowserNodeModel? node)
    {
        var neighbours = new List<ProjectBrowserNodeModel>();
        var path = node == null ? [] : PathTo(roots, node);
        for (int i = path.Count - 1; i >= 0; i--) {
            var level = (i == 0 ? roots : path[i - 1].Children).ToList();
            int index = level.IndexOf(path[i]);
            neighbours.AddRange(level.Skip(index + 1));
            neighbours.AddRange(level.Take(index).Reverse());
            if (i > 0)
                neighbours.Add(path[i - 1]);
        }
        return neighbours;
    }

    /// <summary>
    /// Before a <see cref="Merge"/>: gives the nodes of solution folders the names these have in the newly built tree. They have no path that
    /// tells which one was renamed, and a node that <see cref="Merge"/> does not find again is a new one, neither selected nor collapsed.
    /// </summary>
    internal static void RenameSolutionFolders(IEnumerable<ProjectBrowserNodeModel> nodes, IEnumerable<ProjectBrowserNodeModel> updated)
    {
        var names = new Dictionary<ISolutionItem, string>(ReferenceEqualityComparer.Instance);
        foreach (var node in SolutionFolders(updated))
            names[node.BoundItem!] = node.Name;
        foreach (var node in SolutionFolders(nodes).ToArray())
            if (names.TryGetValue(node.BoundItem!, out var name))
                node.Name = name;

        // They lie only in the solution and in each other.
        static IEnumerable<ProjectBrowserNodeModel> SolutionFolders(IEnumerable<ProjectBrowserNodeModel> nodes)
            => nodes.Where(node => node.Kind is ProjectBrowserNodeKind.Solution or ProjectBrowserNodeKind.SolutionFolder)
                .SelectMany(node => SolutionFolders(node.Children).Concat(node.Kind == ProjectBrowserNodeKind.SolutionFolder && node.BoundItem != null ? [node] : []));
    }

    /// <summary>Makes <paramref name="nodes"/>, without the first <paramref name="first"/> and the last <paramref name="last"/>, show what <paramref name="updated"/> shows, see <see cref="MergeFrom"/>.</summary>
    public static void Merge(ObservableCollection<ProjectBrowserNodeModel> nodes, IReadOnlyList<ProjectBrowserNodeModel> updated, int first = 0, int last = 0)
    {
        static (ProjectBrowserNodeKind, string, string) Key(ProjectBrowserNodeModel node) => (node.Kind, node.Name, node.FullPath);
        var keys = updated.Select(Key).ToHashSet();
        for (int i = nodes.Count - last - 1; i >= first; i--)
            if (!keys.Contains(Key(nodes[i])))
                nodes.RemoveAt(i);
        for (int i = first; i < first + updated.Count; i++) {
            var child = updated[i - first];
            int existing = i;
            while (existing < nodes.Count - last && !nodes[existing].IsSameNode(child))
                existing++;
            if (existing == nodes.Count - last) {
                nodes.Insert(i, child);
            } else {
                if (existing != i)
                    nodes.Move(existing, i);
                nodes[i].MergeFrom(child);
            }
        }
        while (nodes.Count > first + updated.Count + last)
            nodes.RemoveAt(nodes.Count - last - 1);
    }

    /// <summary>
    /// Shows this newly built project as <paramref name="replaced"/> was shown, the same assembly decompiled with other options into another folder:
    /// what was expanded is expanded. The nodes of add-ins move here and are to be updated then.
    /// </summary>
    public void TakeOver(ProjectBrowserNodeModel replaced)
    {
        if (replaced.LoadChildrenAsync == null) {
            LoadChildrenAsync = null;
            Updating = replaced.Updating;
            for (int i = 0; replaced.Children.Count > 0 && replaced.Children[0].Kind == ProjectBrowserNodeKind.ReadOnlyNode; i++) {
                var node = replaced.Children[0];
                replaced.Children.RemoveAt(0);
                Children.Insert(i, node);
            }
        }
        ExpandAs(this, replaced);

        static void ExpandAs(ProjectBrowserNodeModel node, ProjectBrowserNodeModel other)
        {
            node.IsExpanded = other.IsExpanded;
            foreach (var folder in other.Children.Where(child => child.Kind is ProjectBrowserNodeKind.ReadOnlySource or ProjectBrowserNodeKind.ReadOnlyFolder && child.IsExpanded))
                if (node.Children.FirstOrDefault(child => child.Kind == folder.Kind && child.Name == folder.Name) is { } same)
                    ExpandAs(same, folder);
        }
    }

    public event PropertyChangedEventHandler PropertyChanged;

    /// <summary>Raises <see cref="PropertyChanged"/> for the given property name.</summary>
    public void NotifyPropertyChanged([CallerMemberName] string propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
