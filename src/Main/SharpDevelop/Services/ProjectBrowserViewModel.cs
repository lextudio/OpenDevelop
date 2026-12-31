using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Composition;
using System.Windows.Input;
using System.Windows.Media;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Controls;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Dom;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;
using ICSharpCode.SharpDevelop.Project.Commands;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.ILSpy.ViewModels;

namespace ICSharpCode.SharpDevelop.Services;

[Export(typeof(ProjectBrowserViewModel))]
[Export("ToolPane", typeof(ToolPaneModel))]
[Shared]
internal sealed class ProjectBrowserViewModel : ToolPaneModel, IProjectBrowserHost, IHasPropertyContainer, IDisposable
{
    private readonly IProjectBrowserController controller = ServiceSingleton.GetRequiredService<IProjectBrowserController>();
    private readonly IProjectBrowserOverlayService overlayService = ServiceSingleton.ServiceProvider.GetService<IProjectBrowserOverlayService>();
    private readonly PropertyContainer propertyContainer = new PropertyContainer();

    // Legacy ProjectBrowserPad implemented IHasPropertyContainer so PropertyPadViewModel could
    // discover its PropertyContainer when this pad became the active content; this ToolPaneModel
    // replacement never picked up the interface, so the Properties pad stayed empty for every
    // selection (doc/technotes/ilspy.md docking migration).
    public PropertyContainer PropertyContainer => propertyContainer;
    private readonly SemaphoreSlim treeBuildGate = new SemaphoreSlim(1, 1);
    private readonly ProjectBrowserSelection selection = new ProjectBrowserSelection();
    private bool showAllFiles;
    private bool isFolderView;
    private bool isLoading;
    private bool disposed;
    private int treeRefreshVersion;
    private Task currentTreeRefresh = Task.CompletedTask;
    private readonly IDisposable solutionOpenedSubscription;
    private readonly IDisposable solutionClosedSubscription;
    private readonly IDisposable filesChangedSubscription;
    private readonly IDisposable projectReloadedSubscription;
    private readonly IDisposable workbenchChangedSubscription;
    private List<ProjectBrowserNodeModel> clearedProjects = new();
    // Files and folders renamed since the tree was last built.
    private readonly List<FileRenameEventArgs> renames = new();
    private (Func<ProjectBrowserNodeModel, bool> IsNode, Action<ProjectBrowserNodeModel> Edit, Action NotFound) folderToName;
    private ProjectBrowserNodeModel editedNode;
    private (ISolution, FolderWorkspace.Session) editedIn;
    private bool? refreshAfterEdit; // the value of keepNodes
    private IViewContent? activeView;
    private Editor.ITextEditor? activeEditor;
    private readonly System.Windows.Threading.DispatcherTimer editTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private string? markedFile;
    private ProjectBrowserNodeModel? markedNode;
    private IModelCollection<IProject>? observedProjects;
    private bool showUnloadedInFilter;
    private string? showUnloadedFilterKey;

    public ProjectBrowserViewModel()
    {
        SetTitleFromResource("ProjectBrowser.PadTitle");
        ContentId = "ProjectBrowser";
        IsVisible = true;
        IsCloseable = true;
        // Host-neutral pane/workspace contract vertical slice (doc/technotes/ilspy.md "Immediate
        // next actions" #3): this used to be a `ContentId == "ProjectBrowser"` special case inside
        // DockWorkspace.AfterInsertAnchorable; now any pane can express the same preference.
        PreferredDockSize = 280;
        // Matches the legacy Pad's `defaultPosition = "Left"`; used when a layout switch re-docks
        // this pane outside any persisted layout (AvalonDockLayout.LoadLayout, 2026-08-09).
        PreferredDockSide = ICSharpCode.ILSpy.ViewModels.PreferredDockSide.Left;
        // Generalized from AvalonDockLayout's own hardcoded class-name check
        // (doc/technotes/ilspy.md "Docking and layout replacement", 2026-08-03) - same effective
        // mapping, just declared here instead of in the shell.
        LegacyPadClass = typeof(ProjectBrowserPad).FullName;
        Content = new ProjectBrowserView { DataContext = this };
        ShowPropertiesCommand = new DelegateCommand(ShowProperties, () => SelectedNode != null);
        ShowAllFilesCommand = new DelegateCommand(ToggleShowAllFiles);
        RefreshCommand = new DelegateCommand(RefreshSolutionTree);
        CollapseAllCommand = new DelegateCommand(CollapseAll);
        // Always enabled, like Visual Studio's: the menu shows at least the current view. The views are read from disk when
        // it opens, not on every command requery.
        SwitchViewsCommand = new DelegateCommand(parameter => ShowViewsMenu(parameter as FrameworkElement));
        ShowAllFiles = SD.PropertyService.Get("ProjectBrowser.ShowAll", false);

        controller.BindHost(this);

        solutionOpenedSubscription = MessageBus<SolutionOpenedMessageEventArgs>.Subscribe(OnSolutionOpenedForFilterState);
        solutionClosedSubscription = MessageBus<SolutionClosedMessageEventArgs>.Subscribe(ProjectServiceChanged);
        filesChangedSubscription = MessageBus<ProjectFilesChangedMessageEventArgs>.Subscribe(ProjectFilesChanged);
        // The project file changed: it, or an SDK or package it names now, can bring other files.
        projectReloadedSubscription = MessageBus<ProjectReloadedMessageEventArgs>.Subscribe((_, _) => RefreshSolutionTree(keepNodes: true));
        FolderWorkspace.Changed += ProjectServiceChanged;
        ReadOnlyProjects.Changed += ReadOnlyProjectsChanged;
        ReadOnlyProjects.NodesChanged += ReadOnlyNodesChanged;
        SD.ResourceService.LanguageChanged += LanguageChanged;
        workbenchChangedSubscription = MessageBus<WorkbenchContextChangedEventArgs>.Subscribe(WorkbenchContextChanged);
        SD.ParserService.ParseInformationUpdated += ParseInformationUpdated;
        editTimer.Tick += (_, _) => UpdateEditedFile();
        SD.ProjectService.ProjectItemAdded += ProjectItemsChanged;
        SD.ProjectService.LoadingSolutionChanged += ProjectServiceLoadingSolutionChanged;
        SD.ProjectService.ProjectItemRemoved += ProjectItemsChanged;
        SD.FileService.FileRenamed += FileRenamed;
        ProjectTargetFrameworkService.ActiveTargetFrameworkChanged += ProjectTargetFrameworkChanged;
		ProjectFileNestingProviderRegistry.Changed += ProjectFileNestingProviderChanged;
        if (overlayService != null) {
            overlayService.Invalidated += ProjectBrowserOverlayInvalidated;
        }
        ObserveProjectCollection();

        RefreshSolutionTree();
    }

    public ObservableCollection<ProjectBrowserNodeModel> RootNodes { get; } = new ObservableCollection<ProjectBrowserNodeModel>();
    
    public ICommand ShowPropertiesCommand { get; }
    
    public ICommand ShowAllFilesCommand { get; }
    
    public ICommand RefreshCommand { get; }
    
    public ICommand CollapseAllCommand { get; }

    /// <summary>Visual Studio's Switch Views drop-down: between the solution and the Folder View (doc/technotes/solution-explorer.md).</summary>
    public ICommand SwitchViewsCommand { get; }

    /// <summary>
    /// A folder is open instead of a solution. The title then ends in "- Folder View", as Solution Explorer's does, and
    /// Show All Files is hidden: a folder already lists every file, so the toggle would change nothing.
    /// </summary>
    public bool IsFolderView {
        get => isFolderView;
        private set {
            if (SetProperty(ref isFolderView, value)) {
                OnPropertyChanged(nameof(ShowAllFilesVisibility));
                OnPropertyChanged(nameof(OpenFolderVisibility));
            }
        }
    }

    public Visibility ShowAllFilesVisibility => isFolderView || !ShellProduct.SupportsProjects ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>What only solutions and the Properties pad need: absent in a Keystone Shell product.</summary>
    public Visibility ProjectsVisibility => ShellProduct.SupportsProjects ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>A product starts with an empty tree, which offers to open a folder; the IDE has its start page for that.</summary>
    public Visibility OpenFolderVisibility => ShellProduct.SupportsProjects || !ShellProduct.SupportsFolders || isFolderView ? Visibility.Collapsed : Visibility.Visible;

    public ICommand OpenFolderCommand { get; } = new DelegateCommand(OpenFolderWorkspace.ChooseAndOpen);
    
    public ImageSource PropertiesIcon { get; } = PresentationResourceService.GetBitmapSource("Icons.16x16.PropertiesIcon");
    
    public ImageSource ShowAllFilesIcon { get; } = PresentationResourceService.GetBitmapSource("ProjectBrowser.Toolbar.ShowHiddenFiles");
    
    public ImageSource RefreshIcon { get; } = PresentationResourceService.GetBitmapSource("Icons.16x16.BrowserRefresh");
    
    public ImageSource CollapseAllIcon { get; } = PresentationResourceService.GetBitmapSource("Icons.16x16.Collection");

    public ImageSource SwitchViewsIcon { get; } = PresentationResourceService.GetBitmapSource("Icons.16x16.SolutionExplorerViews");

    /// <summary>The node clicked last. Setting it selects that node alone.</summary>
    public ProjectBrowserNodeModel SelectedNode {
        get => selection.Current;
        set {
            ChangeSelection(() => selection.Select(value));
            // The node may be selected since before, while the editor has made its own project the current one.
            UpdateCurrentProject(value);
        }
    }

    /// <summary>The selected nodes from top to bottom, without those a collapsed node hides.</summary>
    public IReadOnlyList<ProjectBrowserNodeModel> SelectedNodes {
        get {
            if (selection.Count > 1)
                ChangeSelection(() => selection.Keep(VisibleNodes()));
            return selection.Count > 1 ? VisibleNodes().Where(node => node.IsSelected).ToArray() : SelectedNode != null ? [SelectedNode] : [];
        }
    }

    /// <summary>Adds the node to the selection or takes it out, as a click with Ctrl does.</summary>
    public void ToggleSelection(ProjectBrowserNodeModel node) => ChangeSelection(() => selection.Toggle(node, VisibleNodes()));

    /// <summary>Selects everything between the last node selected by itself and this one, as a click with Shift does.</summary>
    public void ExtendSelection(ProjectBrowserNodeModel node) => ChangeSelection(() => selection.ExtendTo(node, VisibleNodes()));

    /// <summary>Makes one of the selected nodes <see cref="SelectedNode"/>; the others stay selected.</summary>
    public void MakeCurrent(ProjectBrowserNodeModel node)
    {
        ChangeSelection(() => selection.MakeCurrent(node));
        UpdateCurrentProject(node);
    }

    private void ChangeSelection(Action change)
    {
        var before = selection.Current;
        change();
        CommandManager.InvalidateRequerySuggested();
        var node = selection.Current;
        if (ReferenceEquals(before, node))
            return;
        OnPropertyChanged(nameof(SelectedNode));
        UpdateCurrentProject(node);
        propertyContainer.SelectedObject = node != null ? new ProjectBrowserNodeProperties(node.ToContext()) : null;
    }

    /// <summary>The rows of the tree from top to bottom, those scrolled out of view included.</summary>
    private IReadOnlyList<ProjectBrowserNodeModel> VisibleNodes()
    {
        var nodes = new List<ProjectBrowserNodeModel>();
        Add(RootNodes);
        return nodes;

        void Add(IEnumerable<ProjectBrowserNodeModel> level)
        {
            foreach (var node in level) {
                nodes.Add(node);
                if (node.IsExpanded)
                    Add(node.Children);
            }
        }
    }

    // Keep the legacy Project Browser contract: selecting a project or any node below it
    // makes that project current. A solution node has no owning project and clears the value.
    // A null selection is transient while the WPF tree is rebuilt, so it must not disturb the
    // current project (the old WinForms BeforeSelect handler likewise ignored a null node).
    internal static void UpdateCurrentProject(ProjectBrowserNodeModel node)
    {
        if (node == null) {
            return;
        }

        IProject project = node.BoundItem as IProject;
        if (project == null && !string.IsNullOrWhiteSpace(node.ProjectPathHint)) {
            project = SD.ProjectService.CurrentSolution?.Projects.FirstOrDefault(candidate =>
                string.Equals(candidate.FileName?.ToString(), node.ProjectPathHint, StringComparison.OrdinalIgnoreCase));
        }

        SD.ProjectService.CurrentProject = project;
    }
    
    /// <summary>Whether the Projects pad shows projects a .slnf did not include. Visual Studio hides
    /// them by default and the "Show Unloaded Projects" toggle reveals them.</summary>
    public bool ShowUnloadedProjects {
        get => showUnloadedInFilter;
        set {
            if (showUnloadedInFilter == value)
                return;
            showUnloadedInFilter = value;
            // Remember the choice per filter file, like VS remembers the filter's load set.
            if (showUnloadedFilterKey != null)
                SD.PropertyService.Set(showUnloadedFilterKey, value);
            OnPropertyChanged(nameof(ShowUnloadedProjects));
            RefreshSolutionTree();
        }
    }

    public bool ShowAllFiles {
        get => showAllFiles;
        set {
            if (SetProperty(ref showAllFiles, value)) {
                SD.PropertyService.Set("ProjectBrowser.ShowAll", value);
                RefreshSolutionTree();
            }
        }
    }

    public bool IsLoading {
        get => isLoading;
        private set => SetProperty(ref isLoading, value);
    }

    ProjectBrowserNodeContext IProjectBrowserHost.SelectedNode => SelectedNode?.ToContext();

    IReadOnlyList<ProjectBrowserNodeContext> IProjectBrowserHost.SelectedNodes => ToContext(SelectedNodes).Nodes;

    bool IProjectBrowserHost.IsShowingAllFiles => ShowAllFiles;

    bool IProjectBrowserHost.HasKeyboardFocus => Content is System.Windows.UIElement { IsKeyboardFocusWithin: true };

    void IProjectBrowserHost.ShowPropertiesForNode(ProjectBrowserNodeContext node)
    {
        if (node.Kind == ProjectBrowserNodeKind.Project)
        {
            var project = SD.ProjectService.CurrentSolution?.Projects.FirstOrDefault(candidate =>
                string.Equals(candidate.FileName.ToString(), node.FullPath, StringComparison.OrdinalIgnoreCase));
            if (project != null)
            {
                Project.Commands.ViewProjectOptions.ShowProjectOptions(project);
                return;
            }
        }
        propertyContainer.SelectedObject = new ProjectBrowserNodeProperties(node);
        SD.Workbench.GetPad(typeof(PropertyPad))?.BringPadToFront();
    }

    void IProjectBrowserHost.ToggleShowAllFiles()
    {
        ToggleShowAllFiles();
    }

    void IProjectBrowserHost.CollapseAll()
    {
        CollapseAll();
    }

    /// <summary>Collapses every node, including rows that are not realized (scrolled out of view).</summary>
    public void CollapseAll()
    {
        foreach (var root in RootNodes)
            root.SetExpandedRecursive(false);
    }

    /// <summary>Expands every node, including rows that are not realized (scrolled out of view).</summary>
    public void ExpandAll()
    {
        foreach (var root in RootNodes)
            root.SetExpandedRecursive(true);
    }

    public void OpenSelected()
    {
        if (SelectedNode?.Source is { } source) {
            source.Open();
            return;
        }
        if (SelectedNode != null && !OpensLater(SelectedNode, OpenSelected)) {
            controller.Open(SelectedNode.ToContext());
        }
    }

    /// <summary>A file of a project to read may not be written yet: writes it, then runs <paramref name="open"/> if it is still selected.</summary>
    private bool OpensLater(ProjectBrowserNodeModel node, Action open)
    {
        if (node.Kind != ProjectBrowserNodeKind.ReadOnlyFile || File.Exists(node.FullPath))
            return false;
        WriteAndOpenAsync().FireAndForget();
        return true;

        async Task WriteAndOpenAsync()
        {
            try {
                await ReadOnlyProjects.EnsureFileAsync(node.FullPath, CancellationToken.None).ConfigureAwait(false);
            } catch (OperationCanceledException) {
                return; // the project was closed
            } catch (Exception ex) {
                MessageService.ShowException(ex, node.Name);
                return;
            }
            await SD.MainThread.InvokeAsync(() => {
                if (SelectedNode == node && File.Exists(node.FullPath))
                    open();
            });
        }
    }

    /// <summary>Shows the selected file in the preview tab, as a single click on it does; false when it did nothing.</summary>
    public bool PreviewSelected()
    {
        return SelectedNode is { Source: null }
            && ICSharpCode.SharpDevelop.Gui.DocumentTabOptions.PreviewSelectedFiles
            && (OpensLater(SelectedNode, () => PreviewSelected()) || controller.Preview(SelectedNode.ToContext()));
    }
    
    public void ShowProperties()
    {
        if (SelectedNode?.Kind == ProjectBrowserNodeKind.Project)
        {
            ((IProjectBrowserHost)this).ShowPropertiesForNode(SelectedNode.ToContext());
            return;
        }
        propertyContainer.SelectedObject = SelectedNode != null ? new ProjectBrowserNodeProperties(SelectedNode.ToContext()) : null;
        SD.Workbench.GetPad(typeof(PropertyPad))?.BringPadToFront();
    }

    /// <summary>The menu of several nodes: only what works on all of them. Null when that is nothing.</summary>
    public ContextMenu CreateContextMenu(IReadOnlyList<ProjectBrowserNodeModel> nodes)
    {
        if (nodes.All(node => node.Source != null))
            return nodes[0].Source.CreateContextMenu(nodes.Select(node => node.Source).ToArray());
        var context = ToContext(nodes);
        return ICSharpCode.Core.Presentation.MenuService.CreateMenuItems(null, context, context.ContextMenuPath, "ContextMenu")
            .OfType<MenuItem>().Any(item => item.Visibility == Visibility.Visible)
            ? ICSharpCode.Core.Presentation.MenuService.CreateContextMenu(context, context.ContextMenuPath) : null;
    }

    internal static ProjectBrowserSelectionContext ToContext(IReadOnlyList<ProjectBrowserNodeModel> nodes)
        => new ProjectBrowserSelectionContext(nodes.Select(node => node.ToContext()).ToArray());

    public ContextMenu CreateContextMenu(ProjectBrowserNodeModel node)
    {
        if (node.Source != null) {
            var menu = node.Source.CreateContextMenu();
            if (node.Source.SourceFile is { } file && PathToSource(file).Count > 0) {
                menu ??= new ContextMenu();
                if (menu.Items.Count > 0)
                    menu.Items.Insert(0, new Separator());
                var show = new MenuItem { Header = ResourceService.GetString("ProjectBrowser.ShowInSource") };
                show.Click += (_, _) => ShowInSource(file);
                menu.Items.Insert(0, show);
            }
            return menu;
        }
        var context = node.ToContext();
        return ICSharpCode.Core.Presentation.MenuService.CreateContextMenu(context, context.ContextMenuPath);
    }

    public void Dispose()
    {
        disposed = true;
        Interlocked.Increment(ref treeRefreshVersion);
        solutionOpenedSubscription.Dispose();
        solutionClosedSubscription.Dispose();
        filesChangedSubscription.Dispose();
        projectReloadedSubscription.Dispose();
        FolderWorkspace.Changed -= ProjectServiceChanged;
        ReadOnlyProjects.Changed -= ReadOnlyProjectsChanged;
        ReadOnlyProjects.NodesChanged -= ReadOnlyNodesChanged;
        SD.ResourceService.LanguageChanged -= LanguageChanged;
        SD.ParserService.ParseInformationUpdated -= ParseInformationUpdated;
        workbenchChangedSubscription.Dispose();
        FollowEditor(null);
        SD.ProjectService.ProjectItemAdded -= ProjectItemsChanged;
        SD.ProjectService.ProjectItemRemoved -= ProjectItemsChanged;
        SD.FileService.FileRenamed -= FileRenamed;
        SD.ProjectService.LoadingSolutionChanged -= ProjectServiceLoadingSolutionChanged;
        ProjectTargetFrameworkService.ActiveTargetFrameworkChanged -= ProjectTargetFrameworkChanged;
		ProjectFileNestingProviderRegistry.Changed -= ProjectFileNestingProviderChanged;
        if (overlayService != null) {
            overlayService.Invalidated -= ProjectBrowserOverlayInvalidated;
        }
        if (observedProjects != null) {
            observedProjects.CollectionChanged -= ProjectCollectionChanged;
            observedProjects = null;
        }
    }

    // The solution's project collection changes when a project is unloaded, reloaded, added or
    // removed. ProjectItemAdded/Removed only cover items inside a project, so without this the tree
    // kept showing the project that a load-state command had just replaced.
    void ObserveProjectCollection()
    {
        var projects = SD.ProjectService.CurrentSolution?.Projects;
        if (ReferenceEquals(projects, observedProjects))
            return;
        if (observedProjects != null)
            observedProjects.CollectionChanged -= ProjectCollectionChanged;
        observedProjects = projects;
        if (observedProjects != null)
            observedProjects.CollectionChanged += ProjectCollectionChanged;
    }

    void ProjectCollectionChanged(IReadOnlyCollection<IProject> removedItems, IReadOnlyCollection<IProject> addedItems)
    {
        if (!disposed)
            RefreshSolutionTree();
    }

    private void ProjectTargetFrameworkChanged(object sender, ProjectTargetFrameworkChangedEventArgs e)
    {
        RefreshSolutionTree();
    }

	private void ProjectFileNestingProviderChanged(object? sender, EventArgs e)
	{
		RefreshSolutionTree();
	}

    // After a command: what the user expanded stays expanded.
    void IProjectBrowserHost.RefreshSolutionTree()
    {
        RefreshSolutionTree(keepNodes: true);
    }

    void IProjectBrowserHost.EditFolderNameAfterRefresh(string path, Func<string, string> check, Action<string> rename)
        => folderToName = (node => node.Kind is ProjectBrowserNodeKind.Folder or ProjectBrowserNodeKind.WorkspaceFolder && FileUtility.IsEqualFileName(node.FullPath, path),
            node => EditName(node, Path.GetFileName(path), Path.GetFileName(path).Length, check, rename), null);

    void IProjectBrowserHost.EditNewFileNameAfterRefresh(string path, Func<string, string> check, Action<string> named)
    {
        var name = Path.GetFileName(path);
        folderToName = (node => IsFile(node, path),
            // All of the name: the user types the extension too.
            node => EditName(node, name, name.Length, check, named, () => named(name), () => named(null)),
            () => named(name));
    }

    void IProjectBrowserHost.OpenFileAfterRefresh(string path)
    {
        // Not before: the refresh gives the selected row the keyboard focus, which belongs to the editor then.
        Action open = () => ((IProjectBrowserHost)this).OpenFileInWorkbench(path);
        folderToName = (node => IsFile(node, path), _ => open(), open);
    }

    private static bool IsFile(ProjectBrowserNodeModel node, string path)
        => node.Kind is not (ProjectBrowserNodeKind.Folder or ProjectBrowserNodeKind.WorkspaceFolder) && FileUtility.IsEqualFileName(node.FullPath, path);

    void IProjectBrowserHost.EditFolderNameAfterRefresh(ISolutionFolder folder, Func<string, string> check, Action<string> rename)
        => folderToName = (node => node.BoundItem == folder, node => EditName(node, folder.Name, folder.Name.Length, check, rename), null);

    void IProjectBrowserHost.EditName(ProjectBrowserNodeContext node, string name, int selectionLength, Func<string, string> check, Action<string> rename)
    {
        if ((IsNode(SelectedNode) ? SelectedNode : All(RootNodes).FirstOrDefault(IsNode)) is { } found)
            EditName(found, name, selectionLength, check, rename);

        bool IsNode(ProjectBrowserNodeModel other) => other != null && other.Kind == node.Kind && other.FullPath == node.FullPath && other.Name == node.Name;
    }

    /// <param name="kept">Called when the old name stays.</param>
    /// <param name="canceled">Called after Escape.</param>
    private void EditName(ProjectBrowserNodeModel node, string name, int selectionLength, Func<string, string> check, Action<string> rename, Action kept = null, Action canceled = null)
    {
        editedNode?.Edit?.Leave();
        // The name that a test has queued: there is no box, and the command has renamed when it returns.
        var answered = false;
        var edit = new InPlaceNameEdit(name, selectionLength, check, Finished);
        if (TestDialogAnswers.TryDequeue(TestDialogAnswers.Input, out var queued) && queued.Length > 0) {
            answered = true;
            edit.Text = queued[0];
            edit.Leave();
            return;
        }
        ((ProjectBrowserView)Content).SelectRow(ProjectBrowserNodeModel.PathTo(RootNodes, node), focus: true);
        editedNode = node;
        editedIn = (SD.ProjectService.CurrentSolution, FolderWorkspace.Current);
        node.Edit = edit;

        void Finished(InPlaceNameEdit edit)
        {
            if (editedNode == node)
                editedNode = null;
            node.Edit = null;
            if (edit.Error != null)
                SD.StatusBar.SetMessage(edit.Error);
            // Not while the keyboard focus moves: a message may come.
            var action = edit.NewName != null ? () => rename(edit.NewName) : edit.IsCanceled ? canceled : kept;
            if (action != null && answered)
                action();
            else if (action != null && (edit.NewName != null || editedIn == (SD.ProjectService.CurrentSolution, FolderWorkspace.Current)))
                SD.MainThread.InvokeAsyncAndForget(action);
            if (refreshAfterEdit is { } keepNodes) {
                refreshAfterEdit = null;
                SD.MainThread.InvokeAsyncAndForget(() => RefreshSolutionTree(keepNodes));
            }
        }
    }

    /// <summary>Ends the edit of a name in a row and keeps the old name; false when there is none.</summary>
    internal bool CancelEdit()
    {
        if (editedNode?.Edit is not { } edit)
            return false;
        edit.Cancel();
        return true;
    }

    /// <summary>Whether a refresh has to wait for the end of an edit in a row, which it would disturb. That of another solution ends the edit.</summary>
    private bool WaitsForEdit(bool keepNodes)
    {
        if (editedNode == null)
            return false;
        if (editedIn != (SD.ProjectService.CurrentSolution, FolderWorkspace.Current)) {
            editedNode.Edit.Cancel();
            return false;
        }
        refreshAfterEdit = keepNodes && refreshAfterEdit != false;
        return true;
    }

    void IProjectBrowserHost.OpenFileInWorkbench(string filePath)
    {
        if (File.Exists(filePath) && !PictureFiles.HasNoEditor(FileName.Create(filePath))) {
            var viewContent = SD.FileService.OpenFile(FileName.Create(filePath));
            // Opening a file that is only being previewed keeps it open.
            if (viewContent?.WorkbenchWindow != null)
                viewContent.WorkbenchWindow.IsPreview = false;
        }
    }

    void IProjectBrowserHost.PreviewFileInWorkbench(string filePath)
    {
        if (!File.Exists(filePath))
            return;
        var fileName = FileName.Create(filePath);
        var viewContent = SD.FileService.GetOpenFile(fileName);
        if (viewContent == null) {
            // One click starts no other program.
            if (OtherProgramFiles.Contains(fileName))
                return;
            // A Delete or F2 after the click must still go to the node, not into the document: do not switch to the
            // view here, and see below for what the docking layout does on its own.
            viewContent = SD.FileService.OpenFile(fileName, switchToOpenedView: false);
            if (viewContent?.WorkbenchWindow != null)
                viewContent.WorkbenchWindow.IsPreview = true;
        }
        // An already open file is only brought to the front of its pane; it stays as it is, preview or not.
        if (viewContent?.WorkbenchWindow is not ICSharpCode.SharpDevelop.Workbench.AvalonWorkbenchWindow window)
            return;
        window.LeavesKeyboard = true;
        window.IsSelected = true;
        // The docking layout activates whatever document its pane selects. Hand that back to this pad at Loaded, which goes
        // before the keys the user pressed meanwhile: Input waits for them, and a Ctrl+X while the file was opened cut its
        // text. The first document of a pane may be activated later still, so look again at Input.
        if ((SD.Workbench as ICSharpCode.SharpDevelop.Workbench.WpfWorkbench)?.WorkbenchLayout
            is ICSharpCode.SharpDevelop.Workbench.AvalonDockLayout layout) {
            var dispatcher = layout.DockingManager.Dispatcher;
            _ = dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(HandBack));
            _ = dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() => {
                HandBack();
                window.LeavesKeyboard = false;
            }));

            void HandBack()
            {
                // Not when the user has opened the file itself by now, with a double click.
                if (window.LeavesKeyboard && !ReferenceEquals(layout.DockingManager.ActiveContent, this))
                    layout.DockingManager.ActiveContent = this;
            }
        }
    }

    bool IProjectBrowserHost.ConfirmDelete(string name, IReadOnlyList<string> dependentNames)
    {
        return ConfirmDeletion(string.Format(ResourceService.GetString(dependentNames.Count > 0 ? "ProjectBrowser.Delete.WithDependentFiles" : "ProjectBrowser.Delete.One"), name)
            + ListNames(dependentNames));
    }

    bool IProjectBrowserHost.ConfirmDelete(int count, IReadOnlyList<string> names)
    {
        return ConfirmDeletion(string.Format(ResourceService.GetString("ProjectBrowser.Delete.Several"), count) + ListNames(names));
    }

    /// <summary>One below the other under the question, and no more than fit on every screen.</summary>
    internal static string ListNames(IReadOnlyList<string> names)
    {
        const int Shown = 15;
        var lines = names.Count > Shown ? names.Take(Shown - 1).Append("\u2026") : names;
        return names.Count == 0 ? "" : Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, lines);
    }

    /// <summary>The first deletion also asks where deleted files go. Closing that question or Cancel deletes nothing and decides nothing.</summary>
    static bool ConfirmDeletion(string question)
    {
        var messages = ServiceSingleton.GetRequiredService<IMessageService>();
        if (!RecycleBin.IsAvailable || RecycleBin.Choice != null)
            return messages.AskQuestion(question);

        int answer = messages.ShowCustomDialog("${res:ProjectBrowser.ContextMenu.Delete}",
            question + Environment.NewLine + Environment.NewLine + "${res:ProjectBrowser.Delete.FirstTime}", 0, 2,
            "${res:ProjectBrowser.Delete.ToRecycleBin}", "${res:ProjectBrowser.Delete.Permanently}", "${res:Global.CancelButtonText}");
        if (answer is not (0 or 1))
            return false;
        RecycleBin.Choice = answer == 0;
        return true;
    }

    bool IProjectBrowserHost.ConfirmDeleteProject(string projectName, string directory)
    {
        // Deleting a project is not the reversible detach that Remove is (see Visual Studio, whose
        // Solution Explorer only offers Remove for a project and leaves deleting the files to the
        // file manager), so the prompt has to name what disappears and point at the safe verb.
        return ConfirmDeletion(
            string.Format(ResourceService.GetString("ProjectBrowser.Delete.Project"), projectName)
            + Environment.NewLine + Environment.NewLine + directory
            + Environment.NewLine + Environment.NewLine
            + (RecycleBin.Choice == false || !RecycleBin.IsAvailable ? ResourceService.GetString("ProjectBrowser.Delete.CannotBeUndone") + Environment.NewLine : "")
            + string.Format(ResourceService.GetString("ProjectBrowser.Delete.KeepFiles"), ResourceService.GetString("ProjectBrowser.ContextMenu.RemoveFromSolution")));
    }

    bool IProjectBrowserHost.ConfirmReplace(string fileName)
    {
        return ServiceSingleton.GetRequiredService<IMessageService>().AskQuestion(
            StringParser.Parse("${res:ProjectComponent.ContextMenu.AddExistingFiles.ReplaceExistingFile}", new StringTagPair("FileName", Path.GetFileName(fileName))),
            "${res:ProjectComponent.ContextMenu.AddExistingFiles.ReplaceExistingFile.Title}");
    }

    ProjectBrowserFileDrop IProjectBrowserHost.AskDropOnFile(string name, string targetName)
    {
        int answer = ServiceSingleton.GetRequiredService<IMessageService>().ShowCustomDialog("${res:ProjectBrowser.PadTitle}",
            string.Format(ResourceService.GetString("ProjectBrowser.DropOnFile.Question"), name, targetName), 1, 2,
            "${res:ProjectBrowser.DropOnFile.Below}", "${res:ProjectBrowser.DropOnFile.IntoFolder}", "${res:Global.CancelButtonText}");
        return answer switch {
            0 => ProjectBrowserFileDrop.BelowFile,
            1 => ProjectBrowserFileDrop.IntoFolder,
            _ => ProjectBrowserFileDrop.Cancel,
        };
    }

    void IProjectBrowserHost.CloseViewsForPath(string path)
    {
        var view = SD.FileService.GetOpenFile(FileName.Create(path));
        view?.WorkbenchWindow?.CloseWindow(force: true);
    }

    internal async Task WaitForCurrentRefreshAsync()
    {
        Task refresh;
        do {
            refresh = currentTreeRefresh;
            await refresh;
        } while (refresh != currentTreeRefresh);
    }

    // Files came or went on disk: the user did not ask for this refresh, so it must not disturb what they see.
    private void ProjectFilesChanged(object sender, ProjectFilesChangedMessageEventArgs e)
    {
        // Show All Files and the Folder View also list what no project includes.
        if (e.Projects.Count > 0 || ShowAllFiles || IsFolderView)
            RefreshSolutionTree(keepNodes: true);
    }

    private void RefreshSolutionTree() => RefreshSolutionTree(keepNodes: false);

    private void RefreshSolutionTree(bool keepNodes)
    {
        // Not Application.Current: it is null while the IDE ends, and an extension that starts late would then change the tree
        // on its own thread. The main thread does nothing any more at that time, which is right.
        if (SD.MainThread.InvokeRequired) {
            SD.MainThread.InvokeAsyncAndForget(() => RefreshSolutionTree(keepNodes));
            return;
        }

        if (disposed || WaitsForEdit(keepNodes)) {
            return;
        }

        // Display the lightweight pane immediately. Tree construction also refreshes Git status,
        // which may start an external process, so none of that work belongs on the UI thread.
        var solution = SD.ProjectService.CurrentSolution;
        var folder = FolderWorkspace.Current;
        UpdateView(folder != null);
        var includeAllFiles = ShowAllFiles;
        var gitStatusRoots = solution != null ? ProjectBrowserTreeBuilder.GetGitStatusRoots(solution) : Array.Empty<string>();
        int refreshVersion = Interlocked.Increment(ref treeRefreshVersion);
        if (!keepNodes || RootNodes.Count == 0) {
            clearedProjects.AddRange(RootNodes.Where(node => node.Project != null)); // they come back as they were
            RootNodes.Clear();
            SelectedNode = null;
            IsLoading = solution != null || folder != null;
        }

        currentTreeRefresh = BuildSolutionTreeAsync(solution, folder, includeAllFiles, gitStatusRoots, refreshVersion);
    }

    private async Task BuildSolutionTreeAsync(ISolution solution, FolderWorkspace.Session folder, bool includeAllFiles, string[] gitStatusRoots, int refreshVersion)
    {
        try {
            await treeBuildGate.WaitAsync();
            try {
                // Coalesce the burst of project-item events commonly raised while a solution is
                // opening. Only the newest request needs to walk the project and the file system.
                if (refreshVersion != Volatile.Read(ref treeRefreshVersion) || disposed) {
                    return;
                }
                // Built entirely on the thread pool: the project model reads used here are thread-safe
                // snapshots (ISolution.Projects/Items and IProject.Items.CreateSnapshot(),
                // MSBuildBasedProject.GetEvaluatedProjectItems() all lock the project), and the node
                // models create their images lazily when bound. Walking 471 projects on the UI thread
                // froze it for ~11 s after opening dotnet/aspire.
                var watch = System.Diagnostics.Stopwatch.StartNew();
                long gitTime = 0;
                var roots = await Task.Run(() => {
                    if (solution != null)
                        ProjectBrowserTreeBuilder.RefreshGitStatus(gitStatusRoots);
                    gitTime = watch.ElapsedMilliseconds;
                    if (refreshVersion != Volatile.Read(ref treeRefreshVersion) || disposed)
                        return null; // superseded while waiting for Git
                    bool showUnloaded = solution == null
                        || solution.FilterFileName == null
                        || ShowUnloadedProjects;
                    var root = folder != null ? folder.Scan(closed => ProjectBrowserTreeBuilder.BuildFolderTree(folder.Root, () => closed() || refreshVersion != Volatile.Read(ref treeRefreshVersion) || disposed))
                        : ProjectBrowserTreeBuilder.BuildSolutionTree(solution, includeAllFiles, showUnloaded, refreshGitStatus: false);
                    // The projects to read stand below the solution or folder, each as a root of its own, by name.
                    return ReadOnlyProjects.Items.OrderBy(project => project.Name, StringComparer.CurrentCultureIgnoreCase).Select(ProjectBrowserTreeBuilder.BuildReadOnlyTree).Prepend(root).Where(node => node != null).ToArray();
                });

                if (IsLoading) // the pad is empty until now, as after opening a solution
                    PerfTimeline.Mark(PerfTimeline.SolutionOpen, "project-tree-built", "git " + gitTime + "ms, all " + watch.ElapsedMilliseconds + "ms");

                // LibreWPF does not install a SynchronizationContext that guarantees an await
                // continuation returns to the WPF dispatcher: publish explicitly on it.
                await SD.MainThread.InvokeAsync(() =>
                {
                    if (refreshVersion != Volatile.Read(ref treeRefreshVersion) || disposed) {
                        return;
                    }
                    if (WaitsForEdit(keepNodes: true)) {
                        IsLoading = false;
                        return;
                    }
                    if (roots != null) {
                        var selected = KeepRenamedNodes(roots) ?? SelectedNode;
                        var shownName = SelectedNode?.Name;
                        ProjectBrowserNodeModel.RenameSolutionFolders(RootNodes, roots);
                        // The node is still the same one, so no change of the selection tells the Properties pad.
                        if (SelectedNode is { } current && current.Name != shownName)
                            propertyContainer.SelectedObject = new ProjectBrowserNodeProperties(current.ToContext());
                        var known = RootNodes.ToArray();
                        var changed = KeepReadOnlyProjects(roots);
                        var view = (ProjectBrowserView)Content;
                        bool hadFocus = view.StickyTree.IsKeyboardFocusWithin;
                        var neighbours = ProjectBrowserNodeModel.Neighbours(RootNodes, selected);
                        var selectedBefore = SelectedNodes;
                        ProjectBrowserNodeModel.Merge(RootNodes, roots);
                        foreach (var node in RootNodes.Intersect(known))
                            RefreshOverlayRecursive(node);
                        // Nodes that are gone must not stay selected. One that moved to another project does, although the TreeView let go of it.
                        ChangeSelection(() => selection.Keep(VisibleNodes()));
                        ProjectBrowserNodeModel newFolder = null;
                        if (folderToName.IsNode != null) {
                            newFolder = All(RootNodes).FirstOrDefault(folderToName.IsNode);
                            if (newFolder is { } folder) {
                                selected = folder;
                                foreach (var parent in ProjectBrowserNodeModel.PathTo(RootNodes, folder).SkipLast(1))
                                    parent.IsExpanded = true;
                            }
                        } else if (selected != null && ProjectBrowserNodeModel.PathTo(RootNodes, selected).Count == 0
                            && !(selectedBefore.Count > 1 && selectedBefore.Contains(SelectedNode))) { // the rest of several nodes stays selected
                            var visible = VisibleNodes();
                            selected = neighbours.FirstOrDefault(visible.Contains); // it was deleted, say
                        }
                        // The TreeView then selected the parent. It has to follow, or a click on the parent would change nothing.
                        if (selected != null && SelectedNode != selected && VisibleNodes().Contains(selected)) {
                            SelectedNode = selected;
                            view.SelectRow(ProjectBrowserNodeModel.PathTo(RootNodes, selected), hadFocus);
                        }
                        foreach (var node in changed)
                            ReadOnlyNodeLoader.LoadAsync(node, node.Project).FireAndForget();
                        Mark(markedFile, expand: false);
                        var (isNew, editName, notFound) = folderToName;
                        folderToName = default;
                        if (newFolder != null)
                            editName(newFolder);
                        else if (isNew != null)
                            notFound?.Invoke();
                    }
                    IsLoading = false;
                });
            } finally {
                treeBuildGate.Release();
            }
        } catch (OperationCanceledException) {
            // A newer refresh has taken ownership of the pane.
        } catch (Exception ex) {
            LoggingService.Warn("Could not build the Solution Explorer tree.", ex);
            if (refreshVersion == Volatile.Read(ref treeRefreshVersion) && !disposed) {
                SD.MainThread.InvokeAsyncAndForget(() => IsLoading = false);
            }
        }
    }
    
    /// <summary>
    /// Lets the projects to read look as before in the new tree. Returns those with loaded nodes of add-ins whose project is another one now: the same
    /// file read again, or decompiled with other options.
    /// </summary>
    private List<ProjectBrowserNodeModel> KeepReadOnlyProjects(ProjectBrowserNodeModel[] roots)
    {
        var before = RootNodes.Concat(clearedProjects).Where(node => node.Project != null).ToArray();
        clearedProjects.Clear();
        var changed = new List<ProjectBrowserNodeModel>();
        for (int i = 0; i < roots.Length; i++) {
            if (roots[i].Project is not { } project)
                continue;
            var node = roots[i];
            if (before.FirstOrDefault(other => other.IsSameNode(node)) is { } same) {
                bool isChanged = same.Project != project;
                if (!RootNodes.Contains(same)) {
                    same.MergeFrom(node);
                    roots[i] = same;
                }
                node = same;
                if (!isChanged)
                    continue;
            } else if (project.DecompiledFrom?.AssemblyFile is { } file && before.FirstOrDefault(other => other.Project.DecompiledFrom?.AssemblyFile == file) is { } replaced) {
                node.TakeOver(replaced);
            } else {
                continue;
            }
            if (node.LoadChildrenAsync == null)
                changed.Add(node);
        }
        return changed;
    }

    private static IEnumerable<ProjectBrowserNodeModel> All(IEnumerable<ProjectBrowserNodeModel> nodes) =>
        nodes.SelectMany(node => All(node.Children).Prepend(node));

    /// <summary>The way to a file of a project to read: the project, its Source folder, folders and the file. Empty when it is not there.</summary>
    private IReadOnlyList<ProjectBrowserNodeModel> PathToSource(string file)
    {
        if (RootNodes.FirstOrDefault(node => node.Project?.Contains(file) == true) is not { } root
            || root.Children.FirstOrDefault(node => node.Kind == ProjectBrowserNodeKind.ReadOnlySource) is not { } source)
            return [];
        var path = new List<ProjectBrowserNodeModel> { root, source };
        foreach (string name in Path.GetRelativePath(source.FullPath, file).Split(Path.DirectorySeparatorChar)) {
            if (path[^1].Children.FirstOrDefault(node => string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase)) is not { } next)
                return [];
            path.Add(next);
        }
        return path;
    }

    private IReadOnlyList<ProjectBrowserNodeModel> Mark(string file, bool expand)
    {
        markedFile = file;
        var path = file != null ? PathToSource(file) : [];
        if (expand)
            foreach (var folder in path.SkipLast(1))
                folder.IsExpanded = true;
        var node = path.LastOrDefault();
        if (node != markedNode) {
            if (markedNode != null)
                markedNode.IsMarked = false;
            markedNode = node;
        }
        if (node != null)
            node.IsMarked = true;
        return path;
    }

    /// <summary>The user clicked a type or member of an assembly: marks the file with its code. The selection stays.</summary>
    public void MarkSourceOf(ProjectBrowserNodeModel node)
    {
        if (node.Source?.SourceFile is { } file)
            Mark(file, expand: true);
    }

    /// <summary>Goes from a type or member to the file with its code.</summary>
    private void ShowInSource(string file)
    {
        if (Mark(file, expand: true) is { Count: > 0 } path) {
            SelectedNode = path[^1];
            ((ProjectBrowserView)Content).StickyTree.SelectAndBringIntoView(path);
        }
    }

    private void WorkbenchContextChanged(object sender, EventArgs e)
    {
        // It also comes when only the active pad changed.
        var view = SD.Workbench.ActiveViewContent;
        if (view == activeView)
            return;
        activeView = view;
        FollowEditor(view);
        Mark(view?.PrimaryFileName?.ToString(), expand: false); // its project may be opened later
    }

    private void ReadOnlyProjectsChanged(object sender, EventArgs e) => RefreshSolutionTree(keepNodes: true);

    // Dependencies and its groups have their names from the resources, and so have some nodes of add-ins, as "References" of an assembly.
    private void LanguageChanged(object sender, EventArgs e)
    {
        RefreshSolutionTree(keepNodes: true);
        ReadOnlyNodesChanged(sender, e);
    }

    private void ReadOnlyNodesChanged(object sender, EventArgs e)
        => SD.MainThread.InvokeAsyncAndForget(() => {
            foreach (var node in RootNodes.Where(node => node.Project != null && node.LoadChildrenAsync == null))
                ReadOnlyNodeLoader.LoadAsync(node, node.Project).FireAndForget();
        });

    // The editor has a file parsed when it is opened and after Enter only, so what else is typed is followed here.
    private void FollowEditor(IViewContent? view)
    {
        if (editTimer.IsEnabled)
            UpdateEditedFile();
        if (activeEditor != null)
            activeEditor.Document.TextChanged -= ActiveDocumentChanged;
        activeEditor = view?.GetService<Editor.ITextEditor>();
        if (activeEditor != null)
            activeEditor.Document.TextChanged += ActiveDocumentChanged;
    }

    // Once after a pause, not for each key.
    private void ActiveDocumentChanged(object? sender, EventArgs e)
    {
        editTimer.Stop();
        editTimer.Start();
    }

    private void UpdateEditedFile()
    {
        editTimer.Stop();
        if (activeEditor?.FileName is { } file)
            UpdateMembers(file);
    }

    private void ParseInformationUpdated(object sender, Parser.ParseInformationEventArgs e) => UpdateMembers(e.FileName);

    // A source file may have other types now. One whose types nobody has seen costs a look into a set: every file of a solution comes here when it is opened.
    private void UpdateMembers(string file)
    {
        if (!SourceMemberNodes.WasRead(file))
            return;
        Update(RootNodes);

        void Update(IEnumerable<ProjectBrowserNodeModel> nodes)
        {
            foreach (var node in nodes) {
                if (node.Source != null)
                    continue;
                if (string.Equals(node.FullPath, file, StringComparison.OrdinalIgnoreCase))
                    node.UpdateIfExpanded();
                Update(node.Children);
            }
        }
    }

    private void UpdateView(bool folderView)
    {
        IsFolderView = folderView;
        // A Keystone Shell product has folders, or assemblies, but no solutions.
        if (!ShellProduct.SupportsProjects) {
            Title = ResourceService.GetString(ShellProduct.SupportsFolders ? "ProjectBrowser.FolderView" : "ProjectBrowser.Assemblies");
            CommandManager.InvalidateRequerySuggested();
            return;
        }
        string title = ResourceService.GetString("ProjectBrowser.PadTitle");
        Title = folderView ? string.Format(ResourceService.GetString("ProjectBrowser.FolderViewTitle"), title) : title;
        CommandManager.InvalidateRequerySuggested();
    }

    internal IReadOnlyList<FolderWorkspace.View> GetViews()
        => FolderWorkspace.Views(SD.ProjectService.CurrentSolution?.FileName?.ToString(), FolderWorkspace.Root,
            // Project files of the languages without a solution of their own (a .pyproj beside pyproject.toml, a .nodeproj
            // beside package.json) switch like solutions.
            SD.ProjectService.ProjectBindings.Select(b => b.ProjectFileExtension).Where(e => !string.IsNullOrEmpty(e)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            SD.ProjectService.CurrentSolution?.Projects.Select(p => p.FileName.ToString()).ToArray(),
            // ... and a folder with a language's marker but no project file can get one.
            SD.ProjectService.ProjectBindings.Where(b => !string.IsNullOrEmpty(b.Sdk))
                .Select(b => new FolderWorkspace.ProjectFileKind(b.ProjectFileExtension, b.Sdk, b.SdkMarkers)).ToArray());

    internal static string ViewLabel(FolderWorkspace.View view)
        => view.SolutionFile == null ? ResourceService.GetString("ProjectBrowser.FolderView")
            : view.NewProjectSdk != null ? string.Format(ResourceService.GetString("ProjectBrowser.CreateProjectFileView"), Path.GetFileName(view.SolutionFile))
            : Path.GetFileName(view.SolutionFile);

    private void ShowViewsMenu(FrameworkElement placementTarget)
    {
        var menu = new ContextMenu { PlacementTarget = placementTarget, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        bool creating = false;
        foreach (var view in GetViews()) {
            if (view.NewProjectSdk != null && !creating) {
                creating = true;
                menu.Items.Add(new Separator());
            }
            var item = new MenuItem { Header = ViewLabel(view), IsChecked = view.IsCurrent, ToolTip = view.SolutionFile };
            var target = view;
            item.Click += (_, _) => SwitchView(target);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    /// <summary>Opens <paramref name="view"/>: the solution replaces the open folder, or the folder replaces the solution.</summary>
    internal bool SwitchView(FolderWorkspace.View view)
    {
        if (view.IsCurrent)
            return true;
        if (view.NewProjectSdk != null) {
            // The folder gets its project file, then opens as that project, the way the project's own view would.
            try {
                FolderWorkspace.CreateProjectFile(view.SolutionFile, view.NewProjectSdk);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                MessageService.ShowError(ex.Message);
                return false;
            }
        }
        if (view.SolutionFile != null)
            return SD.ProjectService.OpenSolutionOrProject(FileName.Create(view.SolutionFile));
        var solutionFile = SD.ProjectService.CurrentSolution?.FileName?.ToString();
        return solutionFile != null && FolderWorkspace.Open(Path.GetDirectoryName(solutionFile));
    }

    private void ToggleShowAllFiles()
    {
        ShowAllFiles = !ShowAllFiles;
    }

    private void ProjectServiceChanged(object sender, EventArgs e)
    {
        ObserveProjectCollection();
        RefreshSolutionTree();
    }

    // One file or reference more or less: what the user expanded stays expanded.
    private void ProjectItemsChanged(object sender, ProjectItemEventArgs e)
    {
        ObserveProjectCollection();
        RefreshSolutionTree(keepNodes: true);
    }

    private void FileRenamed(object sender, FileRenameEventArgs e) => renames.Add(e);

    /// <summary>
    /// Lets the renamed files and folders, and what is below them, look in the new tree as they did under their old names. Returns the
    /// node that takes the place of the selected one, null when that was not renamed.
    /// </summary>
    private ProjectBrowserNodeModel KeepRenamedNodes(IEnumerable<ProjectBrowserNodeModel> roots)
    {
        if (renames.Count == 0)
            return null;
        var updated = All(roots).ToLookup(node => (node.Kind, node.FullPath));
        ProjectBrowserNodeModel selected = null;
        foreach (var node in All(RootNodes).Where(node => node.Kind is ProjectBrowserNodeKind.File or ProjectBrowserNodeKind.Folder
            or ProjectBrowserNodeKind.WorkspaceFile or ProjectBrowserNodeKind.WorkspaceFolder)) {
            string path = NewPath(node.FullPath);
            if (path == node.FullPath)
                continue;
            foreach (var renamed in updated[(node.Kind, path)]) {
                renamed.IsExpanded = node.IsExpanded;
                if (node == SelectedNode)
                    selected ??= renamed;
            }
        }
        renames.Clear();
        return selected;

        string NewPath(string path)
        {
            foreach (var rename in renames)
                if (FileUtility.IsBaseDirectory(rename.SourceFile, path))
                    path = FileUtility.RenameBaseDirectory(path, rename.SourceFile, rename.TargetFile);
            return path;
        }
    }

    void OnSolutionOpenedForFilterState(object sender, SolutionOpenedMessageEventArgs e)
    {
        // Each filter remembers whether its excluded projects were shown; a filter first seen starts
        // hidden, like Visual Studio.
        var filter = SD.ProjectService.CurrentSolution?.FilterFileName?.ToString();
        showUnloadedFilterKey = filter == null ? null : "ProjectBrowser.ShowUnloaded:" + filter;
        showUnloadedInFilter = showUnloadedFilterKey != null
            && SD.PropertyService.Get(showUnloadedFilterKey, false);
        OnPropertyChanged(nameof(ShowUnloadedProjects));
        ProjectServiceChanged(sender, e);
    }

    /// <summary>
    /// A solution loading in the background is not the current solution yet: show the loading placeholder
    /// meanwhile. Once it is published, SolutionOpened rebuilds the tree, which owns IsLoading from then on.
    /// </summary>
    private void ProjectServiceLoadingSolutionChanged(object sender, EventArgs e)
    {
        if (disposed || SD.ProjectService.CurrentSolution != null)
            return;
        IsLoading = SD.ProjectService.LoadingSolution != null;
    }

    private void ProjectBrowserOverlayInvalidated(object sender, ProjectBrowserOverlayInvalidatedEventArgs e)
    {
        // Only one file's Git status changed (Git status is re-checked on every save) -
        // refresh just that node's badge in place. Rebuilding the tree or refreshing every
        // badge would needlessly collapse the user's Solution Explorer navigation.
        if (string.IsNullOrEmpty(e.Path))
        {
            foreach (var root in RootNodes)
            {
                RefreshOverlayRecursive(root);
            }
            return;
        }
        foreach (var root in RootNodes)
        {
            if (RefreshOverlayForPath(root, e.Path))
            {
                return;
            }
        }
    }

    static void RefreshOverlayRecursive(ProjectBrowserNodeModel node)
    {
        node.OnOverlayChanged();
        foreach (var child in node.Children)
        {
            RefreshOverlayRecursive(child);
        }
    }

    static bool RefreshOverlayForPath(ProjectBrowserNodeModel node, string path)
    {
        if (string.Equals(node.FullPath, path, StringComparison.OrdinalIgnoreCase))
        {
            node.OnOverlayChanged();
            return true;
        }
        foreach (var child in node.Children)
        {
            if (RefreshOverlayForPath(child, path))
            {
                return true;
            }
        }
        return false;
    }
    
    internal sealed class DelegateCommand : ICommand
    {
        readonly Action<object> execute;
        readonly Func<bool> canExecute;
        
        public DelegateCommand(Action execute, Func<bool> canExecute = null)
            : this(_ => execute(), canExecute)
        {
        }

        public DelegateCommand(Action<object> execute, Func<bool> canExecute = null)
        {
            this.execute = execute;
            this.canExecute = canExecute;
        }
        
        public event EventHandler CanExecuteChanged {
            add { CommandManager.RequerySuggested += value; }
            remove { CommandManager.RequerySuggested -= value; }
        }
        
        public bool CanExecute(object parameter)
        {
            return canExecute == null || canExecute();
        }
        
        public void Execute(object parameter)
        {
            execute(parameter);
        }
    }
}
