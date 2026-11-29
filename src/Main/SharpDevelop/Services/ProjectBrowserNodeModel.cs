#nullable enable
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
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

    public string FullPath { get; }

    public bool IsDirectory { get; }

    public ProjectBrowserNodeKind Kind { get; }

    public ISolutionItem? BoundItem { get; }

    public IProjectTree? BoundProjectTree { get; }

    public string? ProjectPathHint { get; }

    public string? IncludeHint { get; }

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
        }
    }

    /// <summary>Sets <see cref="IsExpanded"/> on this node and all of its descendants.</summary>
    public void SetExpandedRecursive(bool expanded)
    {
        IsExpanded = expanded;
        foreach (var child in Children)
            child.SetExpandedRecursive(expanded);
    }

    public List<ProjectBrowserNodeModel> Children { get; } = new();

    public event PropertyChangedEventHandler PropertyChanged;

    /// <summary>Raises <see cref="PropertyChanged"/> for the given property name.</summary>
    public void NotifyPropertyChanged([CallerMemberName] string propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public ProjectBrowserNodeContext ToContext()
    {
        return new ProjectBrowserNodeContext(Name, FullPath, IsDirectory, Kind, BoundItem, BoundProjectTree, ProjectPathHint, IncludeHint);
    }
}
