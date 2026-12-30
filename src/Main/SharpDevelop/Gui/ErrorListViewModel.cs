using System;
using System.Collections.ObjectModel;
using System.Composition;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.ILSpy.ViewModels;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>
/// Modern (doc/technotes/ilspy.md "Docking and layout replacement" item 4, 2026-08-03)
/// replacement for the legacy AddInTree-registered <see cref="ErrorListPad"/>: shows build
/// errors/warnings/messages, same behavior as before, just as a <see cref="ToolPaneModel"/>.
/// <see cref="ErrorListToolbarCommands"/>'s toggle buttons resolve this model directly via MEF
/// rather than a static <c>Instance</c>, same as <see cref="TaskListViewModel"/>.
/// </summary>
[Export(typeof(ErrorListViewModel))]
[Export("ToolPane", typeof(ToolPaneModel))]
[Shared]
internal sealed class ErrorListViewModel : ToolPaneModel
{
    public const string DefaultContextMenuAddInTreeEntry = "/SharpDevelop/Pads/ErrorList/TaskContextMenu";

    readonly Grid contentPanel = new Grid();
    readonly ListView errorView = new ListView();
    readonly ObservableCollection<SDTask> errors = new ObservableCollection<SDTask>();

    ToolBar toolBar;

    // Real paths of the files the filters compare; links rarely change, but a document opening or closing clears it.
    readonly System.Collections.Generic.Dictionary<string, string> realPaths = new(StringComparer.Ordinal);

    string RealPath(FileName file)
    {
        string path = file.ToString();
        if (!realPaths.TryGetValue(path, out string real))
            realPaths[path] = real = ICSharpCode.SharpDevelop.Project.MinimalMSBuildEngine.RealPath(path);
        return real;
    }

    bool SameFile(FileName a, FileName b)
        => a == b || FileUtility.IsEqualFileName(RealPath(a), RealPath(b));

    /// <summary>The pad's toolbar, once the pad has been created (for DevFlow's layout checks).</summary>
    internal ToolBar ToolBar => toolBar;
    Properties properties;
    bool subscribed;

    public bool ShowErrors {
        get { EnsureSubscribed(); return EnsureProperties().Get<bool>("ShowErrors", true); }
        set {
            EnsureSubscribed();
            EnsureProperties().Set<bool>("ShowErrors", value);
            InternalShowResults();
        }
    }

    public bool ShowMessages {
        get { EnsureSubscribed(); return EnsureProperties().Get<bool>("ShowMessages", true); }
        set {
            EnsureSubscribed();
            EnsureProperties().Set<bool>("ShowMessages", value);
            InternalShowResults();
        }
    }

    public bool ShowWarnings {
        get { EnsureSubscribed(); return EnsureProperties().Get<bool>("ShowWarnings", true); }
        set {
            EnsureSubscribed();
            EnsureProperties().Set<bool>("ShowWarnings", value);
            InternalShowResults();
        }
    }

    static ErrorListFilter Filter => TaskService.ErrorListFilter;

    public ErrorListScope Scope {
        get { EnsureSubscribed(); return Filter.Scope; }
        set {
            EnsureSubscribed();
            if (Filter.Scope == value)
                return;
            Filter.Scope = value;
            EnsureProperties().Set("Scope", (int)value);
            InternalShowResults();
        }
    }

    public ErrorListSource Source {
        get { EnsureSubscribed(); return Filter.Source; }
        set {
            EnsureSubscribed();
            if (Filter.Source == value)
                return;
            Filter.Source = value;
            EnsureProperties().Set("Source", (int)value);
            InternalShowResults();
        }
    }

    /// <summary>The rows of the list, for automation.</summary>
    internal System.Collections.Generic.IReadOnlyList<SDTask> ListedTasks { get { EnsureSubscribed(); return errors; } }

    static bool IsInCurrentProject(SDTask task)
    {
        // The current project follows the editor and the selection in the Projects pad, whichever was used last.
        IProject project = SD.ProjectService.CurrentProject;
        if (project == null && SD.Workbench.ActiveViewContent?.PrimaryFileName is FileName document)
            project = SD.ProjectService.FindProjectContainingFile(document);
        return project != null && (task.BuildError?.ParentProject == project
            || task.FileName != null && project.FindFile(task.FileName) != null);
    }

    // The scopes follow what is open and selected; the list is rebuilt after the workbench has finished changing.
    void OnScopeContextChanged()
    {
        realPaths.Clear();
        if (Filter.Scope != ErrorListScope.EntireSolution)
            SD.MainThread.InvokeAsyncAndForget(InternalShowResults);
    }

    public ErrorListViewModel()
    {
        SetTitleFromResource("Pad.ErrorList.Title");
        ContentId = "ErrorList";
        IsVisible = true; // Matches the legacy Pad's `defaultPosition = "Bottom"`.
        IsCloseable = true;
        LegacyPadClass = typeof(ErrorListPad).FullName;
        PreferredDockSide = ICSharpCode.ILSpy.ViewModels.PreferredDockSide.Bottom;
        PreferredDockSize = 188; // The default of a pad at the bottom; see DockWorkspace.AfterInsertAnchorable.

        // Build the UI structure EAGERLY so the pad has its toolbar and grid visible from
        // the moment the workbench shows it - not only after a build populates entries.
        contentPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        contentPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        contentPanel.Children.Add(errorView);
        Grid.SetRow(errorView, 1);
        errorView.MouseDoubleClick += ErrorViewMouseDoubleClick;
        errorView.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, ExecuteCopy, CanExecuteCopy));
        errorView.CommandBindings.Add(new CommandBinding(ApplicationCommands.SelectAll, ExecuteSelectAll, CanExecuteSelectAll));
        // The toolbar/style (column headers)/context menu live in EnsureSubscribed because
        // ToolBarService etc. are not ready this early - but this pad defaults visible, so
        // nothing ever calls Show() on it and the property getters are only reachable THROUGH
        // the not-yet-created toolbar (circular). Entering the visual tree is the real
        // "workbench is showing this pane" moment, so use it as the startup trigger.
        contentPanel.Loaded += (_, _) => EnsureSubscribed();
        // Not in EnsureSubscribed: a build that fails has to show the pad also when nobody has looked at it yet.
        WorkbenchSingleton.WorkbenchCreated += (_, _) => SD.BuildService.BuildFinished += ProjectServiceEndBuild;
        Content = contentPanel;
    }

    Properties EnsureProperties() => properties ??= SD.PropertyService.NestedProperties("ErrorListPad");

    /// <summary>
    /// Builds the toolbar/list content and subscribes to <c>TaskService</c>/
    /// <c>SD.ProjectService</c> on first real use rather than in the constructor - same
    /// early-startup hazard already found and fixed for <see cref="TaskListViewModel"/> et al.
    /// Deferred to every externally-reachable entry point, not only <see cref="Show"/>, since this
    /// pad defaults visible (like <see cref="PropertyPadViewModel"/>) - nothing calls Show() on an
    /// already-visible MEF-composed pane.
    /// </summary>
    internal void EnsureSubscribed()
    {
        if (subscribed || SD.Services.GetService(typeof(IWorkbench)) == null)
            return;
        subscribed = true;

        TaskService.Cleared += TaskServiceCleared;
        TaskService.Added += TaskServiceAdded;
        TaskService.Removed += TaskServiceRemoved;
        TaskService.InUpdateChanged += delegate {
            if (!TaskService.InUpdate)
                InternalShowResults();
        };

        MessageBus<SolutionOpenedMessageEventArgs>.Subscribers += OnSolutionOpen;
        MessageBus<SolutionClosedMessageEventArgs>.Subscribers += OnSolutionClosed;
        Filter.Scope = (ErrorListScope)EnsureProperties().Get("Scope", 0);
        Filter.Source = (ErrorListSource)EnsureProperties().Get("Source", 0);
        // A file opened through a symbolic link (macOS: /var and /tmp are links to /private/...) is reported
        // by the build under its real path; compare real paths when the names differ.
        Filter.IsOpen = file => SD.FileService.GetOpenedFile(file) != null
            || SD.FileService.OpenedFiles.Any(opened => opened.FileName != null && SameFile(opened.FileName, file));
        Filter.CurrentDocument = () => SD.Workbench.ActiveViewContent?.PrimaryFileName;
        Filter.SameFile = SameFile;
        Filter.IsInCurrentProject = IsInCurrentProject;
        SD.Workbench.ActiveViewContentChanged += delegate { OnScopeContextChanged(); };
        SD.Workbench.ViewOpened += delegate { OnScopeContextChanged(); };
        SD.Workbench.ViewClosed += delegate { OnScopeContextChanged(); };
        SD.ProjectService.CurrentProjectChanged += delegate { OnScopeContextChanged(); };

        // Toolbar needs ToolBarService which may not be ready in the ctor; create it here.
        toolBar = ToolBarService.CreateToolBar(contentPanel, this, "/SharpDevelop/Pads/ErrorList/Toolbar");
        if (!contentPanel.Children.Contains(toolBar)) {
            contentPanel.Children.Insert(0, toolBar);
        }
        errorView.ItemsSource = errors;
        errorView.Style = (Style)new TaskViewResources()["TaskListView"];
        errorView.ContextMenu = MenuService.CreateContextMenu(errorView, DefaultContextMenuAddInTreeEntry);

        InternalShowResults();
    }

    public override void Show()
    {
        EnsureSubscribed();
        base.Show();
    }

    void ErrorViewMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        SDTask task = errorView.SelectedItem as SDTask;
        var item = errorView.ItemContainerGenerator.ContainerFromItem(task) as ListViewItem;
        UIElement element = e.MouseDevice.DirectlyOver as UIElement;
        if (task != null && task.FileName != null && element != null && item != null
            && element.IsDescendantOf(item)) {
            SD.FileService.JumpToFilePosition(task.FileName, task.Line, task.Column);
        }
    }

    void OnSolutionOpen(object sender, EventArgs e)
    {
        InternalShowResults(); // an open editor's diagnostics may already be there, and are not added again
    }

    void OnSolutionClosed(object sender, EventArgs e)
    {
        errors.Clear();
        MenuService.UpdateText(toolBar.Items);
    }

    // The build's own results, not the task list: that also has TODO comments and warnings which the build did not report.
    void ProjectServiceEndBuild(object sender, BuildEventArgs e)
    {
        if (e.Results.Errors.Count > 0 && Project.BuildOptions.ShowErrorListAfterBuild) {
            SD.MainThread.InvokeIfRequired(() => {
                SD.Workbench.GetPad(typeof(ErrorListPad)).BringPadToFront();
            });
        }
    }

    bool Shows(SDTask task) => Filter.Matches(task) && task.TaskType switch {
        TaskType.Warning => ShowWarnings,
        TaskType.Error => ShowErrors,
        TaskType.Message => ShowMessages,
        _ => false
    };

    void AddTask(SDTask task)
    {
        if (Shows(task))
            errors.Add(task);
    }

    void TaskServiceCleared(object sender, EventArgs e)
    {
        if (TaskService.InUpdate)
            return;
        errors.Clear();
        MenuService.UpdateText(toolBar.Items);
    }

    void TaskServiceAdded(object sender, TaskEventArgs e)
    {
        if (TaskService.InUpdate)
            return;
        AddTask(e.Task);
        TaskService.UpdateLiveTwins(errors, e.Task, Shows);
        MenuService.UpdateText(toolBar.Items);
    }

    void TaskServiceRemoved(object sender, TaskEventArgs e)
    {
        if (TaskService.InUpdate)
            return;
        errors.Remove(e.Task);
        TaskService.UpdateLiveTwins(errors, e.Task, Shows);
        MenuService.UpdateText(toolBar.Items);
    }

    void InternalShowResults()
    {
        errors.Clear();
        foreach (SDTask task in TaskService.Tasks)
            AddTask(task);
        MenuService.UpdateText(toolBar.Items);
    }

    void CanExecuteCopy(object sender, CanExecuteRoutedEventArgs e)
    {
        e.CanExecute = errorView.SelectedItem != null;
    }

    void ExecuteCopy(object sender, ExecutedRoutedEventArgs e)
    {
        TaskViewResources.CopySelectionToClipboard(errorView);
    }

    void CanExecuteSelectAll(object sender, CanExecuteRoutedEventArgs e)
    {
        e.CanExecute = true;
    }

    void ExecuteSelectAll(object sender, ExecutedRoutedEventArgs e)
    {
        errorView.SelectAll();
    }
}
