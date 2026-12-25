#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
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

    public string Name { get; }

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
        or ProjectBrowserNodeKind.ReadOnlyNode;

    /// <summary>Why the project is unavailable, or which file a decompiled assembly was read from.</summary>
    public string? ToolTip => UnavailableReason ?? (Kind == ProjectBrowserNodeKind.ReadOnlyProject
        ? ReadOnlyProjects.Items.FirstOrDefault(project => project.Folder == FullPath)?.DecompiledFrom?.AssemblyFile : null);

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

    /// <summary>Set for a node an add-in shows below a read-only project.</summary>
    public IReadOnlyNode? Source { get; init; }

    /// <summary>Adds the children that are not known yet; runs once, when the node is expanded.</summary>
    public Func<ProjectBrowserNodeModel, Task>? LoadChildrenAsync { get; set; }

    /// <summary>Sets <see cref="IsExpanded"/> on this node and all of its descendants. Nodes of add-ins are not expanded: there may be no end of them.</summary>
    public void SetExpandedRecursive(bool expanded)
    {
        if (expanded && Kind == ProjectBrowserNodeKind.ReadOnlyNode)
            return;
        IsExpanded = expanded;
        foreach (var child in Children)
            child.SetExpandedRecursive(expanded);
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

        static (ProjectBrowserNodeKind, string, string) Key(ProjectBrowserNodeModel node) => (node.Kind, node.Name, node.FullPath);
        var keys = updated.Children.Select(Key).ToHashSet();
        // The nodes of add-ins stand first and are in no newly built tree.
        int first = Children.TakeWhile(node => node.Kind == ProjectBrowserNodeKind.ReadOnlyNode).Count();
        for (int i = Children.Count - 1; i >= first; i--)
            if (!keys.Contains(Key(Children[i])))
                Children.RemoveAt(i);
        for (int i = first; i < first + updated.Children.Count; i++) {
            var child = updated.Children[i - first];
            int existing = i;
            while (existing < Children.Count && !Children[existing].IsSameNode(child))
                existing++;
            if (existing == Children.Count) {
                Children.Insert(i, child);
            } else {
                if (existing != i)
                    Children.Move(existing, i);
                Children[i].MergeFrom(child);
            }
        }
        while (Children.Count > first + updated.Children.Count)
            Children.RemoveAt(Children.Count - 1);
    }

    public event PropertyChangedEventHandler PropertyChanged;

    /// <summary>Raises <see cref="PropertyChanged"/> for the given property name.</summary>
    public void NotifyPropertyChanged([CallerMemberName] string propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
