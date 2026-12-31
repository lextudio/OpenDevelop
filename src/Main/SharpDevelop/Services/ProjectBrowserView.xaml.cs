using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Widgets;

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
        treeView.ExpandAllBelow = item => item is ProjectBrowserNodeModel node && node.ExpandAllBelow();
        treeView.StickyRowClicked += TreeViewOnStickyRowClicked;
        treeView.Tree.MouseDoubleClick += TreeViewOnMouseDoubleClick;
        treeView.Tree.PreviewMouseLeftButtonUp += TreeViewOnPreviewMouseLeftButtonUp;
        // Of the pinned rows too.
        treeView.PreviewMouseRightButtonDown += TreeViewOnPreviewMouseRightButtonDown;
        treeView.Tree.ContextMenuOpening += TreeViewOnContextMenuOpening;
        treeView.Tree.PreviewMouseLeftButtonDown += TreeViewOnPreviewMouseLeftButtonDown;
        treeView.Tree.PreviewMouseMove += TreeViewOnPreviewMouseMove;
        treeView.Tree.SelectedItemChanged += TreeViewOnSelectedItemChanged;
        treeView.Tree.PreviewKeyDown += (_, e) => extendsSelection = Keyboard.Modifiers == ModifierKeys.Shift;
        // After the tree moved its selection for the key.
        treeView.Tree.AddHandler(KeyDownEvent, new KeyEventHandler((_, _) => extendsSelection = false), handledEventsToo: true);
        // The box in a row ends its edit itself. Should it not have the keyboard, the row must not stay without its name.
        treeView.Tree.KeyDown += (_, e) => e.Handled = e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None && ViewModel.CancelEdit();
        // Enter opens what is selected, as a double click does; in a name that is edited it ends the edit
        treeView.Tree.KeyDown += (_, e) => {
            if (e.Handled || e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None || Controls.InPlaceNameEditor.IsIn(e.OriginalSource as DependencyObject))
                return;
            ViewModel.OpenSelected();
            e.Handled = true;
        };
        BindKeys();
        treeView.AllowDrop = true;
        treeView.DragEnter += TreeViewOnDragOver;
        treeView.DragOver += TreeViewOnDragOver;
        treeView.DragLeave += TreeViewOnDragLeave;
        treeView.Drop += TreeViewOnDrop;
    }

    // The menu of a row is made when it opens and binds no keys, so the tree has the shortcuts of these commands, F2,
    // Delete, Ctrl+X, Ctrl+C and Ctrl+V unless the user chose others, for itself. The key labelled "delete" on the keyboard of a Mac is Backspace, which
    // deletes there as well.
    private void BindKeys()
    {
        var controller = ICSharpCode.Core.ServiceSingleton.GetRequiredService<IProjectBrowserController>();
        Bind("Rename", () => controller.Rename());
        Bind("Delete", () => {
            // As the menu does: several nodes have one question together, one alone may be a project, which has its own.
            var nodes = controller.SelectedNodes;
            if (nodes.Count > 1)
                controller.Delete(nodes);
            else
                controller.Delete();
        }, OperatingSystem.IsMacOS() ? "Back" : null);
        Bind("Cut", () => {
            if (controller.SelectedNodes is { Count: > 0 } nodes)
                controller.Cut(nodes);
        });
        Bind("Copy", () => {
            if (controller.SelectedNodes is { Count: > 0 } nodes)
                controller.Copy(nodes);
        });
        Bind("Paste", () => {
            if (controller.SelectedNodes.Count == 1)
                controller.Paste();
        });
    }

    private void Bind(string id, Action execute, string furtherKey = null)
    {
        var codon = SD.AddInTree.GetTreeNode("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/Common/EditBase", throwOnNotFound: false)
            ?.Codons.FirstOrDefault(codon => codon.Id == id);
        if (codon == null)
            return;
        var shortcut = codon.Properties["shortcut"];
        if (furtherKey != null)
            shortcut += ShortcutGesture.ListSeparator + furtherKey;
        KeyBindingService.Default.Register(treeView.Tree, CommandKey.FromCodon(codon), codon, shortcut, new ProjectBrowserViewModel.DelegateCommand(execute), id, _ => { });
    }

    internal Controls.StickyTreeView StickyTree => treeView;
    public object InitiallyFocusedControl => treeView.Tree;
    private ProjectBrowserViewModel ViewModel => (ProjectBrowserViewModel)DataContext;

    // The TreeView selects one item, which stays ViewModel.SelectedNode. The rest of a selection is the view model's, and
    // this view asks for it: the TreeView knows nothing of it. While that is going on, what the TreeView reports is no
    // choice of the user's.
    private bool changesSelection;
    private bool extendsSelection;
    private ProjectBrowserNodeModel selectsAloneOnMouseUp;

    private void TreeViewOnSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (changesSelection)
            return;
        var node = e.NewValue as ProjectBrowserNodeModel;
        if (extendsSelection && node != null)
            ViewModel.ExtendSelection(node);
        else
            ViewModel.SelectedNode = node;
    }

    /// <summary>
    /// What pressing the left button on a row does to the selection: Ctrl (Command on macOS) adds the node or takes it out,
    /// Shift selects up to it. Without a modifier one of several selected nodes keeps them all until the button is released,
    /// so that they can be dragged. False when the TreeView is to select the row as it does.
    /// </summary>
    internal bool PressRow(ProjectBrowserNodeModel node, ModifierKeys modifiers)
    {
        selectsAloneOnMouseUp = null;
        if ((modifiers & ModifierKeys.Shift) != 0) {
            ViewModel.ExtendSelection(node);
        } else if ((modifiers & ModifierKeys.Control) != 0) {
            ViewModel.ToggleSelection(node);
        } else if (IsOneOfSeveral(node)) {
            ViewModel.MakeCurrent(node);
            selectsAloneOnMouseUp = node;
        } else {
            // The TreeView reports nothing when it has this row selected already.
            ViewModel.SelectedNode = node;
            return false;
        }
        changesSelection = true;
        try {
            var pressed = treeView.ContainerOf(node);
            pressed?.Focus(); // which also selects it in the TreeView
            var current = ViewModel.SelectedNode is { } selected ? treeView.ContainerOf(selected) : null;
            if (current != null)
                current.IsSelected = true;
            else if (pressed != null)
                pressed.IsSelected = false;
        } finally {
            changesSelection = false;
        }
        return true;
    }

    /// <summary>Selects the last node of a path in the TreeView too, after the view model did.</summary>
    internal void SelectRow(IReadOnlyList<ProjectBrowserNodeModel> path, bool focus)
    {
        treeView.SelectAndBringIntoView(path);
        if (focus && path.Count > 0)
            treeView.ContainerOf(path[^1])?.Focus();
    }

    /// <summary>Releasing the button without a drag selects the pressed node alone.</summary>
    internal void ReleaseRow(ProjectBrowserNodeModel node)
    {
        if (ReferenceEquals(selectsAloneOnMouseUp, node))
            ViewModel.SelectedNode = node;
        selectsAloneOnMouseUp = null;
        if (ReferenceEquals(node, ViewModel.SelectedNode))
            ViewModel.MarkSourceOf(node);
    }

    /// <summary>The menu of a right click on a row: that of the whole selection when the row is in it, else the row is selected alone.</summary>
    internal ContextMenu CreateMenuOfRow(ProjectBrowserNodeModel node)
    {
        if (IsOneOfSeveral(node)) {
            ProjectBrowserViewModel.UpdateCurrentProject(node);
            return ViewModel.CreateContextMenu(ViewModel.SelectedNodes);
        }
        if (treeView.ContainerOf(node) is { } item)
            item.IsSelected = true;
        ViewModel.SelectedNode = node;
        return ViewModel.CreateContextMenu(node);
    }

    private bool IsOneOfSeveral(ProjectBrowserNodeModel node) => node.IsSelected && ViewModel.SelectedNodes.Count > 1;

    private void TreeViewOnStickyRowClicked(object sender, object item)
    {
        if (item is not ProjectBrowserNodeModel node || PressRow(node, Keyboard.Modifiers) && selectsAloneOnMouseUp == null)
            return;
        selectsAloneOnMouseUp = null;
        treeView.SelectAndBringIntoView(item);
        ViewModel.SelectedNode = node;
        // As a click in the tree does, so that Delete and F2 go to the node and not to the editor.
        treeView.ContainerOf(node)?.Focus();
    }

    // As in ILSpy, a double click that opens the code of a type leaves it expanded or collapsed, and so does one on a file with
    // nothing but types below it. The TreeViewItem, which gets the event after its row, does not toggle a handled one. In the
    // preview event it would not become a double click.
    private void RowOnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount % 2 == 0 && ((FrameworkElement)sender).DataContext is ProjectBrowserNodeModel node
            && (node.Source?.SourceFile != null || node.Children.Count > 0 && node.Children[0].Kind == ProjectBrowserNodeKind.SourceMember)
            && FindAncestor<TreeViewItem>((DependencyObject)sender) != null)
            e.Handled = true;
    }

    // The release of the second click must not show the file as a plain click does: that gives the keyboard back to the pad.
    private bool _openedByDoubleClick;

    private void TreeViewOnMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == 0 && !Controls.InPlaceNameEditor.IsIn(e.OriginalSource as DependencyObject)) {
            _openedByDoubleClick = true;
            ViewModel.OpenSelected();
        }
    }

    // A plain click on a file's row previews it. Selection by keyboard or by code does not: only a click says the
    // user wants to look at the file. A click with a modifier is building a multi-selection, and one on the
    // expander is not on the file.
    private void TreeViewOnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // Otherwise a drag that starts elsewhere, such as at the title of a pad, and comes over the tree would take this row along.
        _dragCandidate = null;
        if (Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is not DependencyObject source || Controls.InPlaceNameEditor.IsIn(source))
            return;
        if (FindAncestor<System.Windows.Controls.Primitives.ToggleButton>(source) != null)
            return;
        if ((FindAncestor<TreeViewItem>(source) ?? RowBeside(source, e))?.DataContext is not ProjectBrowserNodeModel node)
            return;
        ReleaseRow(node);
        if (!_openedByDoubleClick && ReferenceEquals(node, ViewModel.SelectedNode))
            ViewModel.PreviewSelected();
    }

    // Dragging a file or folder row hands its path to the system as a file drop, so it can be dropped into the
    // file manager, another application or one of OpenDevelop's own editors. On another row of the pad it moves the file, or
    // copies it with Ctrl. The system hears only of copying: a file manager would move the file out of the project. Rows without a file on disk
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
    private IReadOnlyList<ProjectBrowserNodeContext> _draggedNodes = [];
    // The answer for the row under the mouse, which DragOver asks for again and again.
    private (ProjectBrowserNodeModel Target, bool Copy, ProjectBrowserDrop Drop) _dropOfNodes;

    private void TreeViewOnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragCandidate = null;
        _openedByDoubleClick = false;
        if (_isDragging || e.OriginalSource is not DependencyObject source || Controls.InPlaceNameEditor.IsIn(source))
            return;
        if (FindAncestor<System.Windows.Controls.Primitives.ToggleButton>(source) != null)
            return;
        if (FindAncestor<TreeViewItem>(source)?.DataContext is ProjectBrowserNodeModel node) {
            e.Handled = PressRow(node, Keyboard.Modifiers);
            // Ctrl may just have taken the node out of the selection.
            if (e.Handled && !node.IsSelected)
                return;
            _dragCandidate = node;
            _dragStart = e.GetPosition(treeView.Tree);
        } else if (RowBeside(source, e) is { DataContext: ProjectBrowserNodeModel nodeBeside } row) {
            // Only the icon and the name are the row for the TreeView, so it does nothing here.
            e.Handled = PressRow(nodeBeside, Keyboard.Modifiers);
            if (!e.Handled) {
                row.IsSelected = true;
                row.Focus();
            }
        } else if (FindAncestor<System.Windows.Controls.Primitives.ScrollBar>(source) == null) {
            FocusTree();
        }
    }

    private TreeViewItem RowBeside(DependencyObject element, MouseEventArgs e) => treeView.RowBeside(element, e.GetPosition(treeView.Tree));

    /// <summary>Gives the keyboard to the selected row, or to the tree when there is none. The selection stays.</summary>
    private void FocusTree()
    {
        if (!treeView.Tree.IsKeyboardFocusWithin)
            treeView.Tree.Focus();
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
        selectsAloneOnMouseUp = null;
        string[] paths = GetDraggablePaths(node);
        if (paths.Length == 0)
            return;

        var data = new DataObject();
        var files = new StringCollection();
        files.AddRange(ServiceSingleton.GetRequiredService<IProjectBrowserController>().WithDependentFiles(paths).ToArray());
        data.SetFileDropList(files);
        DroppedFiles.SetOwn(data, paths);
        data.SetText(string.Join(Environment.NewLine, paths));
        // A portable (non-Windows) DoDragDrop keeps pumping input while it blocks, so this handler can run
        // again inside it; _isDragging keeps that from starting a second drag.
        _isDragging = true;
        _draggedNodes = GetDraggedNodes(node);
        _dropOfNodes = default;
        treeView.Tree.GiveFeedback += TreeOnGiveFeedback;
        try {
            DragDrop.DoDragDrop(treeView.Tree, data, DragDropEffects.Copy);
        } finally {
            treeView.Tree.GiveFeedback -= TreeOnGiveFeedback;
            _isDragging = false;
            _draggedNodes = [];
            _dropOfNodes = default;
        }
        e.Handled = true;
    }

    private void TreeOnGiveFeedback(object sender, GiveFeedbackEventArgs e)
    {
        // Without the plus sign of a copy.
        if (_dropOfNodes.Drop == ProjectBrowserDrop.Move && e.Effects != DragDropEffects.None) {
            Mouse.SetCursor(Cursors.Arrow);
            e.UseDefaultCursors = false;
            e.Handled = true;
        }
    }

    private void TreeViewOnDragLeave(object sender, DragEventArgs e) => _dropOfNodes = default;

    private ProjectBrowserNodeModel GetDropTargetOfNodes(DragEventArgs e)
    {
        var node = (DropPosition.ElementAt(treeView, e) as FrameworkElement)?.DataContext as ProjectBrowserNodeModel;
        bool copy = e.KeyStates.HasFlag(DragDropKeyStates.ControlKey);
        if (node == null)
            _dropOfNodes = default;
        else if (!ReferenceEquals(node, _dropOfNodes.Target) || copy != _dropOfNodes.Copy)
            _dropOfNodes = (node, copy, ServiceSingleton.GetRequiredService<IProjectBrowserController>().GetDropOfNodes(node.ToContext(), _draggedNodes, copy));
        return _dropOfNodes.Drop == ProjectBrowserDrop.None ? null : node;
    }

    // Files and folders of another program are copied into the project or folder they are dropped on. Elsewhere in the pad the
    // main window opens them, as it does everywhere else.
    private void TreeViewOnDragOver(object sender, DragEventArgs e)
    {
        if (RefusesDrop(e))
            return;
        if ((_isDragging ? GetDropTargetOfNodes(e) : GetDropTarget(e)) is not { } node) {
            if (_isDragging) {
                e.Effects = DragDropEffects.None;
                e.Handled = true;
            }
        } else {
            e.Effects = e.AllowedEffects & DragDropEffects.Copy;
            e.Handled = true;
            // Shows where the files go.
            if (e.Effects != DragDropEffects.None && !ReferenceEquals(node, ViewModel.SelectedNode) && treeView.ContainerOf(node) is { } item)
                item.IsSelected = true;
        }
    }

    /// <summary>The system asks a window for drops also while a dialog blocks it, such as the question or the error of the last drop.</summary>
    private static bool RefusesDrop(DragEventArgs e)
    {
        if (!System.Windows.Interop.ComponentDispatcher.IsThreadModal)
            return false;
        e.Effects = DragDropEffects.None;
        return e.Handled = true;
    }

    private void TreeViewOnDrop(object sender, DragEventArgs e)
    {
        if (RefusesDrop(e))
            return;
        if (_isDragging) {
            e.Handled = true;
            if (GetDropTargetOfNodes(e) is { } target) {
                var (nodes, copy) = (_draggedNodes, _dropOfNodes.Copy);
                // After the drag, as with files of another program.
                Dispatcher.BeginInvoke(() => ServiceSingleton.GetRequiredService<IProjectBrowserController>().DropNodes(target.ToContext(), nodes, copy));
            }
            return;
        }
        if (GetDropTarget(e) is not { } node)
            return;
        e.Handled = true;
        string[] paths;
        try {
            paths = e.Data.GetData(DataFormats.FileDrop) as string[];
        } catch (System.Runtime.InteropServices.COMException) {
            return;
        }
        if (paths == null || paths.Length == 0)
            return;
        // After the event, so that the other program does not wait while a question is shown.
        Dispatcher.BeginInvoke(() => ServiceSingleton.GetRequiredService<IProjectBrowserController>().DropFiles(node.ToContext(), paths));
    }

    private ProjectBrowserNodeModel GetDropTarget(DragEventArgs e)
    {
        try {
            if (e.Data == null || !e.Data.GetDataPresent(DataFormats.FileDrop))
                return null;
        } catch (System.Runtime.InteropServices.COMException) {
            return null; // such as an attachment dragged out of a mail program
        }
        // A row of the tree or a pinned one.
        return (DropPosition.ElementAt(treeView, e) as FrameworkElement)?.DataContext is ProjectBrowserNodeModel node
            && ServiceSingleton.GetRequiredService<IProjectBrowserController>().CanDropFiles(node.ToContext()) ? node : null;
    }

    /// <summary>What dragging the row takes along: every selected node when the row is one of several, or nothing when one of them cannot be dragged.</summary>
    internal string[] GetDraggablePaths(ProjectBrowserNodeModel node)
    {
        var paths = GetDraggedNodes(node).Select(GetDraggablePath).ToArray();
        return paths.Contains(null) ? [] : paths;
    }

    private IReadOnlyList<ProjectBrowserNodeContext> GetDraggedNodes(ProjectBrowserNodeModel node)
        => IsOneOfSeveral(node)
            ? ProjectBrowserControllerBase.WithoutContentsOfFolders(ProjectBrowserViewModel.ToContext(ViewModel.SelectedNodes).Nodes) : [node.ToContext()];

    private static string GetDraggablePath(ProjectBrowserNodeContext node)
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
        if (e.OriginalSource is not DependencyObject source || Controls.InPlaceNameEditor.IsIn(source))
            return;
        var item = treeView.RowOf(source) ?? RowBeside(source, e);
        if (item?.DataContext is not ProjectBrowserNodeModel node) {
            if (FindAncestor<System.Windows.Controls.Primitives.ScrollBar>(source) == null)
                FocusTree();
            return;
        }
        e.Handled = true;
        var menu = CreateMenuOfRow(node);
        FocusTree(); // the menu gives the keyboard back to where it was
        if (menu == null)
            return;
        menu.PlacementTarget = item;
        menu.IsOpen = true;
    }

    // Shift+F10 and the menu key: the menu of what is selected, below its row. A right click has its menu above already.
    private void TreeViewOnContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (!ICSharpCode.Core.Presentation.MenuService.IsFromKeyboard(e) || Controls.InPlaceNameEditor.IsIn(e.OriginalSource as DependencyObject))
            return;
        if (ViewModel.SelectedNode is not { } node)
            return;
        var row = treeView.ShowRow(ProjectBrowserNodeModel.PathTo(ViewModel.RootNodes, node));
        if (CreateMenuOfRow(node) is not { } menu)
            return;
        e.Handled = true;
        menu.PlacementTarget = row != null ? Controls.StickyTreeView.HeaderOf(row) : treeView;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private static T FindAncestor<T>(DependencyObject current) where T : DependencyObject => Controls.StickyTreeView.FindAncestor<T>(current);

}
