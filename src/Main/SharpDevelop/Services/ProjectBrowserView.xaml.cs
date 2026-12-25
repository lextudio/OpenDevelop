using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ICSharpCode.SharpDevelop.Services;

/// <summary>Projects-specific data and commands hosted in the reusable StickyTreeView.</summary>
internal partial class ProjectBrowserView : UserControl
{
    private static readonly HashSet<ProjectBrowserNodeKind> PinnableKinds = new() {
        ProjectBrowserNodeKind.Solution,
        ProjectBrowserNodeKind.Project,
        ProjectBrowserNodeKind.Folder,
        ProjectBrowserNodeKind.DependenciesFolder,
        ProjectBrowserNodeKind.ReferencesFolder,
        ProjectBrowserNodeKind.PackagesFolder,
        ProjectBrowserNodeKind.GhostFolder,
        ProjectBrowserNodeKind.WorkspaceFolder,
    };

    public ProjectBrowserView()
    {
        InitializeComponent();
        treeView.StickyItemPredicate = item => item is ProjectBrowserNodeModel node && PinnableKinds.Contains(node.Kind);
        treeView.StickyRowClicked += (_, item) => treeView.SelectAndBringIntoView(item);
        treeView.Tree.MouseDoubleClick += TreeViewOnMouseDoubleClick;
        treeView.Tree.PreviewMouseLeftButtonUp += TreeViewOnPreviewMouseLeftButtonUp;
        treeView.Tree.PreviewMouseRightButtonDown += TreeViewOnPreviewMouseRightButtonDown;
        treeView.Tree.PreviewMouseLeftButtonDown += TreeViewOnPreviewMouseLeftButtonDown;
        treeView.Tree.PreviewMouseMove += TreeViewOnPreviewMouseMove;
        treeView.Tree.SelectedItemChanged += TreeViewOnSelectedItemChanged;
    }

    internal Controls.StickyTreeView StickyTree => treeView;
    public object InitiallyFocusedControl => treeView.Tree;
    private ProjectBrowserViewModel ViewModel => (ProjectBrowserViewModel)DataContext;

    private void TreeViewOnSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        => ViewModel.SelectedNode = e.NewValue as ProjectBrowserNodeModel;

    private void TreeViewOnMouseDoubleClick(object sender, MouseButtonEventArgs e) => ViewModel.OpenSelected();

    // A plain click on a file's row previews it. Selection by keyboard or by code does not: only a click says the
    // user wants to look at the file. A click with a modifier is building a multi-selection, and one on the
    // expander is not on the file.
    private void TreeViewOnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is not DependencyObject source)
            return;
        if (FindAncestor<System.Windows.Controls.Primitives.ToggleButton>(source) != null)
            return;
        var item = FindAncestor<TreeViewItem>(source);
        if (item?.DataContext is ProjectBrowserNodeModel node && ReferenceEquals(node, ViewModel.SelectedNode))
            ViewModel.PreviewSelected();
    }

    // Dragging a file or folder row hands its path to the system as a file drop, so it can be dropped into the
    // file manager, another application or one of OpenDevelop's own editors. Rows without a file on disk
    // (references, ghost and missing files, virtual folders) do not start a drag.
    private static readonly HashSet<ProjectBrowserNodeKind> DraggableFileKinds = new() {
        ProjectBrowserNodeKind.File,
        ProjectBrowserNodeKind.LinkedFile,
        ProjectBrowserNodeKind.SolutionItem,
        ProjectBrowserNodeKind.WorkspaceFile,
    };

    private static readonly HashSet<ProjectBrowserNodeKind> DraggableFolderKinds = new() {
        ProjectBrowserNodeKind.Folder,
        ProjectBrowserNodeKind.WorkspaceFolder,
    };

    private ProjectBrowserNodeModel _dragCandidate;
    private Point _dragStart;
    private bool _isDragging;

    private void TreeViewOnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragCandidate = null;
        if (_isDragging || e.OriginalSource is not DependencyObject source)
            return;
        if (FindAncestor<System.Windows.Controls.Primitives.ToggleButton>(source) != null)
            return;
        if (FindAncestor<TreeViewItem>(source)?.DataContext is ProjectBrowserNodeModel node) {
            _dragCandidate = node;
            _dragStart = e.GetPosition(treeView.Tree);
        }
    }

    private void TreeViewOnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_isDragging || _dragCandidate == null)
            return;
        if (e.LeftButton != MouseButtonState.Pressed) {
            _dragCandidate = null;
            return;
        }
        Vector moved = e.GetPosition(treeView.Tree) - _dragStart;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        var node = _dragCandidate;
        _dragCandidate = null;
        string path = GetDraggablePath(node);
        if (path == null)
            return;

        var data = new DataObject();
        data.SetFileDropList(new StringCollection { path });
        data.SetText(path);
        // A portable (non-Windows) DoDragDrop keeps pumping input while it blocks, so this handler can run
        // again inside it; _isDragging keeps that from starting a second drag.
        _isDragging = true;
        try {
            DragDrop.DoDragDrop(treeView.Tree, data, DragDropEffects.Copy);
        } finally {
            _isDragging = false;
        }
        e.Handled = true;
    }

    private static string GetDraggablePath(ProjectBrowserNodeModel node)
    {
        string path = node.FullPath;
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path))
            return null;
        if (DraggableFileKinds.Contains(node.Kind) && File.Exists(path))
            return path;
        if (DraggableFolderKinds.Contains(node.Kind) && Directory.Exists(path))
            return Path.TrimEndingDirectorySeparator(path);
        return null;
    }

    private void TreeViewOnPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source)
            return;
        var item = FindAncestor<TreeViewItem>(source);
        if (item?.DataContext is not ProjectBrowserNodeModel node)
            return;
        item.IsSelected = true;
        e.Handled = true;
        var menu = ViewModel.CreateContextMenu(node);
        if (menu == null)
            return;
        menu.PlacementTarget = item;
        menu.IsOpen = true;
    }

    private static T FindAncestor<T>(DependencyObject current) where T : DependencyObject
    {
        while (current != null) {
            if (current is T match)
                return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

}
