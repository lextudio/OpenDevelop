#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Controls;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Templates;

namespace ICSharpCode.SharpDevelop.Services;

internal interface IProjectBrowserHost
{
    ProjectBrowserNodeContext? SelectedNode { get; }
    IReadOnlyList<ProjectBrowserNodeContext> SelectedNodes { get; }
    bool IsShowingAllFiles { get; }
    bool HasKeyboardFocus { get; }
    void RefreshSolutionTree();
    /// <summary>Lets the user type another name in the row of a node.</summary>
    /// <param name="selectionLength">How much of the name is selected at the start.</param>
    /// <param name="check">Says what is wrong with a name, or null.</param>
    /// <param name="rename">Called with the new name, and not at all when the old one stays.</param>
    void EditName(ProjectBrowserNodeContext node, string name, int selectionLength, Func<string, string?> check, Action<string> rename);
    /// <summary>The next refresh selects this folder, expands what hides it, and does the same in its row.</summary>
    void EditFolderNameAfterRefresh(string path, Func<string, string?> check, Action<string> rename);
    /// <summary>The same for a solution folder.</summary>
    void EditFolderNameAfterRefresh(ISolutionFolder folder, Func<string, string?> check, Action<string> rename);
    /// <summary>The same for a new file.</summary>
    /// <param name="named">Called at the end with the name in the row, or null after Escape.</param>
    void EditNewFileNameAfterRefresh(string path, Func<string, string?> check, Action<string?> named);
    /// <summary>The next refresh selects this file, expands what hides it, and then opens it.</summary>
    void OpenFileAfterRefresh(string path);
    void OpenFileInWorkbench(string filePath);
    /// <summary>Shows the file in the preview tab without moving the keyboard focus to it.</summary>
    void PreviewFileInWorkbench(string filePath);
    /// <param name="dependentNames">The names of the files that are deleted with it.</param>
    bool ConfirmDelete(string name, IReadOnlyList<string> dependentNames);
    /// <param name="names">Those of everything that is deleted, dependent files included.</param>
    bool ConfirmDelete(int count, IReadOnlyList<string> names);
    bool ConfirmDeleteProject(string projectName, string directory);
    /// <summary>Whether the file there may be replaced by another of the same name.</summary>
    bool ConfirmReplace(string fileName);
    /// <summary>Where a file goes that was dropped on another one.</summary>
    ProjectBrowserFileDrop AskDropOnFile(string name, string targetName);
    void CloseViewsForPath(string path);
    void ShowPropertiesForNode(ProjectBrowserNodeContext node);
    void ToggleShowAllFiles();
    void CollapseAll();
}

internal interface IProjectBrowserService
{
    string CreateFolder(string targetDirectory, string baseName = "NewFolder");
    /// <summary>Makes a new file. Without a name it gets one that is free, as a source file in the language of the folder's project, C# without one.</summary>
    string CreateFile(string targetDirectory, string? name = null);
    /// <summary>Takes back a file of <see cref="CreateFile"/> that nobody has edited yet.</summary>
    void DiscardNewFile(string path);
    /// <summary>Puts files that are on disk already into the project of their folder, unless its wildcards find them.</summary>
    void AddCreatedFiles(IEnumerable<string> paths);
    IReadOnlyList<string> ImportExistingFiles(string targetDirectory, IEnumerable<string> sourcePaths);
    string ImportExistingFolder(string targetDirectory, string sourceDirectory);
    /// <summary>Copies files of another program into the folder and its project under their own names; <paramref name="mayReplace"/> is asked for each that exists there.</summary>
    void CopyFilesInto(string targetDirectory, IEnumerable<string> sourcePaths, Func<string, bool> mayReplace);
    /// <summary>The files the tree shows below the file, such as a form's designer code and resources. Copying and renaming a file take them along.</summary>
    IReadOnlyList<string> GetDependentFiles(string path);
    string RenameItem(string sourcePath, bool isDirectory, string newName);
    /// <summary>Moves a file with those that depend on it, or a folder, into another folder and its project: all of them or, after a message, none.</summary>
    /// <returns>Its new path, or null when nothing was moved.</returns>
    string? MoveInto(string targetDirectory, string sourcePath, bool isDirectory);
    /// <summary>Before a file moves into another folder: deletes the files there that have its name or that of one that depends on it, if the user says so.</summary>
    /// <param name="mayReplace">Asked once, with the first of them.</param>
    /// <param name="deleted">Called for each file that is gone.</param>
    /// <returns>Whether the file can move.</returns>
    bool MakeRoom(string targetDirectory, string sourcePath, Func<string, bool> mayReplace, Action<string> deleted);
    /// <summary>Shows a linked file in another folder, or links it into another project too. The file stays where it is.</summary>
    void LinkInto(string targetDirectory, string path, string? projectPathHint);
    /// <summary>Whether the project says that the file depends on another one.</summary>
    bool HasParentFile(string path);
    /// <summary>Whether the file is compiled, in a project where the order of the files is that of compiling.</summary>
    bool HasCompileOrder(string path);
    /// <summary>Moves such a file past the file or folder next to it.</summary>
    void MoveInOrder(string path, bool up);
    /// <summary>Makes a file depend on another one in its folder, or on none.</summary>
    void SetParentFile(string path, string? parentName);
    /// <summary>Deletes a file and then those that depend on it. When the file itself cannot be deleted, the others stay too.</summary>
    /// <param name="deleted">Called for each file that is gone.</param>
    void DeleteItem(string sourcePath, bool isDirectory, Action<string> deleted);
    bool TryIncludeItemInProject(string itemPath, out string includedItemName);
    bool TryExcludeItemFromProject(string itemPath, bool isDirectory, out string excludedItemName);
    bool TryRemoveItemFromProject(string itemPath, bool isDirectory, out string removedItemName, string? projectPathHint = null, string? includeHint = null);
    bool TryRemoveReference(string? projectPathHint, string include, ProjectBrowserNodeKind kind, out string removedName);
    bool TryRemoveProject(string projectPath, out string removedProjectName);
    bool TrySetStartupProject(string projectPath, out IProject? project);
}

internal interface IProjectBrowserController
{
    void BindHost(IProjectBrowserHost host);
    void Refresh();
    void Open(ProjectBrowserNodeContext? node = null);
    /// <summary>Shows a file node in the preview tab, as a single click does; false when the node is not such a file.</summary>
    bool Preview(ProjectBrowserNodeContext? node = null);
    void CreateFolder(ProjectBrowserNodeContext? node = null);
    void CreateFile(ProjectBrowserNodeContext? node = null);
    void AddExistingFile(ProjectBrowserNodeContext? node = null);
    void AddExistingFolder(ProjectBrowserNodeContext? node = null);
    void AddNewItem(ProjectBrowserNodeContext? node = null);
    /// <summary>Shows the New Item dialog for a directory not represented by a Project Browser node.</summary>
    void AddNewItemInDirectory(string targetDirectory);
    void AddNewProject(ProjectBrowserNodeContext? node = null);
    /// <summary>Shows the New Project dialog to create a new solution.</summary>
    void CreateNewSolution();
    void Rename(ProjectBrowserNodeContext? node = null);
    void Delete(ProjectBrowserNodeContext? node = null);
    void IncludeInProject(ProjectBrowserNodeContext? node = null);
    void ExcludeFromProject(ProjectBrowserNodeContext? node = null);
    void RemoveFromProject(ProjectBrowserNodeContext? node = null);
    void UnloadProjectsInFolder(ProjectBrowserNodeContext? node = null);
    void ReloadProjectsInFolder(ProjectBrowserNodeContext? node = null);
    void RemoveReference(ProjectBrowserNodeContext? node = null);
    void OpenProjectReference(ProjectBrowserNodeContext? node = null);
    void OpenWith(ProjectBrowserNodeContext? node = null);
    void CopyPath(ProjectBrowserNodeContext? node = null);
    void OpenFolder(ProjectBrowserNodeContext? node = null);
    void OpenTerminal(ProjectBrowserNodeContext? node = null);
    void AddReference(ProjectBrowserNodeContext? node = null);
    void RunProject(ProjectBrowserNodeContext? node = null, bool withDebugging = true);
    void AddExistingProject(ProjectBrowserNodeContext? node = null);
    void NewSolutionFolder(ProjectBrowserNodeContext? node = null);
    void AddSolutionItems(ProjectBrowserNodeContext? node = null);
    bool CanRunCustomTool(ProjectBrowserNodeContext? node = null);
    void RunCustomTool(ProjectBrowserNodeContext? node = null);
    /// <summary>Whether the file has a place in the order of compiling that Move Up and Move Down change.</summary>
    bool CanMoveInOrder(ProjectBrowserNodeContext node);
    void MoveInOrder(ProjectBrowserNodeContext? node, bool up);
    void SetStartupProject(ProjectBrowserNodeContext? node = null);
    bool CanCutOrCopy(ProjectBrowserNodeContext? node = null);
    bool CanPaste(ProjectBrowserNodeContext? node = null);
    void Cut(ProjectBrowserNodeContext? node = null);
    void Copy(ProjectBrowserNodeContext? node = null);
    void Paste(ProjectBrowserNodeContext? node = null);
    /// <summary>Whether files and folders of another program can be dropped on the node.</summary>
    bool CanDropFiles(ProjectBrowserNodeContext node);

    /// <summary>The files and folders with the files that depend on them, such as the designer code and resources of a form, for another program.</summary>
    IReadOnlyList<string> WithDependentFiles(IEnumerable<string> paths);
    /// <summary>Copies files and folders of another program into the project or folder of the node.</summary>
    void DropFiles(ProjectBrowserNodeContext node, IReadOnlyList<string> paths);
    /// <summary>What dropping rows of the pad on another row does, with Ctrl held (<paramref name="copy"/>) or not.</summary>
    ProjectBrowserDrop GetDropOfNodes(ProjectBrowserNodeContext target, IReadOnlyList<ProjectBrowserNodeContext> nodes, bool copy);
    /// <summary>Moves or copies the files and folders of the rows as <see cref="GetDropOfNodes"/> says.</summary>
    void DropNodes(ProjectBrowserNodeContext target, IReadOnlyList<ProjectBrowserNodeContext> nodes, bool copy);
    IReadOnlyList<ProjectBrowserNodeContext> SelectedNodes { get; }
    /// <summary>What can be done with these nodes together: each action is one that works on every one of them.</summary>
    IEnumerable<string> GetActions(IReadOnlyList<ProjectBrowserNodeContext> nodes);
    void Open(IReadOnlyList<ProjectBrowserNodeContext> nodes);
    void Delete(IReadOnlyList<ProjectBrowserNodeContext> nodes);
    void Cut(IReadOnlyList<ProjectBrowserNodeContext> nodes);
    void Copy(IReadOnlyList<ProjectBrowserNodeContext> nodes);
    void CopyPath(IReadOnlyList<ProjectBrowserNodeContext> nodes);
    void ShowPropertiesForNode(ProjectBrowserNodeContext? node = null);
    void ToggleShowAll();
    bool IsShowAllFilesEnabled { get; }
    void CollapseAll();
}

internal enum ProjectBrowserDrop { None, Copy, Move }

internal enum ProjectBrowserFileDrop { Cancel, BelowFile, IntoFolder }

/// <summary>Host-neutral result of the "Add New Item" dialog - see <see cref="ProjectBrowserControllerBase.ShowNewItemDialogAsync"/>.</summary>
internal sealed record NewItemDialogOutcome(TemplateSummary SelectedTemplate, string ItemName, string TargetDirectory, IReadOnlyDictionary<string, string?> AdditionalParameters);

/// <summary>Host-neutral result of the "Add New Project" dialog - see <see cref="ProjectBrowserControllerBase.ShowNewProjectDialogAsync"/>.</summary>
internal sealed record NewProjectDialogOutcome(TemplateSummary SelectedTemplate, string ProjectName, string Location, IReadOnlyDictionary<string, string?> AdditionalParameters, string? SolutionName = null, bool CreateSolutionDirectory = true, bool EnableWindowsTargeting = false, bool CreateProjectDirectory = true);

/// <summary>A solution project that can be offered by the "Add Reference" dialog.</summary>
internal sealed record ReferenceCandidate(string Name, string ProjectPath);

/// <summary>Host-neutral result of the "Add Reference" dialog - see <see cref="ProjectBrowserControllerBase.ShowAddReferenceDialogAsync"/>.</summary>
internal sealed record AddReferenceDialogOutcome(IReadOnlyList<string> ProjectPaths, IReadOnlyList<string> AssemblyPaths);

/// <summary>
/// Shared Project Browser command surface (see doc/technotes/solution-explorer.md) - every command
/// that only touches SharpDevelop's own IProject/ISolution/IMessageService model lives here, once,
/// for both hosts. The three genuinely native touchpoints (new-item/new-project dialog UI, and
/// clipboard) are the only things a concrete host subclass has to supply.
/// </summary>
internal abstract class ProjectBrowserControllerBase : IProjectBrowserController
{
    private readonly IProjectBrowserService _explorerService;
    private readonly List<(string Path, bool IsDirectory)> _clipboardItems = new();
    private bool _clipboardIsCut;
    private IReadOnlyList<string> _clipboardFiles = [];
    protected IProjectBrowserHost? Host { get; private set; }

    protected ProjectBrowserControllerBase(IProjectBrowserService explorerService)
    {
        _explorerService = explorerService;
    }

    /// <summary>Shows the host's native "Add New Item" dialog/window. Null return means the user cancelled.</summary>
    /// <param name="canChooseDirectory">Whether the user may take another folder: for a file that belongs to no project.</param>
    protected abstract Task<NewItemDialogOutcome?> ShowNewItemDialogAsync(TemplateDiscoveryService service, string targetDirectory, bool canChooseDirectory);

    /// <summary>Shows the host's native "Add New Project" dialog/window. Null return means the user cancelled.</summary>
    protected abstract Task<NewProjectDialogOutcome?> ShowNewProjectDialogAsync(TemplateDiscoveryService service, string defaultLocation, bool createNewSolution);

    /// <summary>Shows the host's "Add Reference" dialog. Null return means the user cancelled or the
    /// host has no such dialog; virtual rather than abstract so a host can opt in later.</summary>
    protected virtual Task<AddReferenceDialogOutcome?> ShowAddReferenceDialogAsync(string projectName, IReadOnlyList<ReferenceCandidate> candidates)
        => Task.FromResult<AddReferenceDialogOutcome?>(null);

    /// <summary>Puts <paramref name="text"/> on the host's native clipboard.</summary>
    protected abstract void CopyTextToClipboard(string text);

    /// <summary>The files and folders on the system's clipboard; none while another program holds it.</summary>
    protected abstract IReadOnlyList<string> GetClipboardFiles();

    /// <summary>Puts the files and folders on the system's clipboard.</summary>
    protected abstract void SetClipboardFiles(IReadOnlyList<string> paths);

    public void BindHost(IProjectBrowserHost host)
    {
        Host = host;
    }

    public void Refresh()
    {
        Host?.RefreshSolutionTree();
    }

    public void ShowPropertiesForNode(ProjectBrowserNodeContext? node = null)
    {
        var target = ResolveNode(node);
        if (target is null)
        {
            return;
        }

        Host?.ShowPropertiesForNode(target);
    }

    public void ToggleShowAll()
    {
        Host?.ToggleShowAllFiles();
    }

    public bool IsShowAllFilesEnabled => Host?.IsShowingAllFiles ?? false;

    public void CollapseAll()
    {
        Host?.CollapseAll();
    }

    public void Open(ProjectBrowserNodeContext? node = null)
    {
        var target = ResolveNode(node);
        if (target?.Kind == ProjectBrowserNodeKind.Project)
        {
            Host?.ShowPropertiesForNode(target);
            return;
        }
        if (target?.Kind == ProjectBrowserNodeKind.NpmScript)
        {
            // Double-click runs the script (trust-gated inside); the package.json is one click away on the group.
            NodeScriptRunner.TryRun(Path.GetDirectoryName(target.FullPath)!, target.Name);
            return;
        }
        if (target is null || !target.IsFileNode || target.Kind == ProjectBrowserNodeKind.MissingFile)
        {
            return;
        }

        if (File.Exists(target.FullPath) && PictureFiles.HasNoEditor(FileName.Create(target.FullPath)))
        {
            ShellOpener.OpenOrTell(opener => opener.OpenFile(target.FullPath));
            return;
        }

        Host?.OpenFileInWorkbench(target.FullPath);
    }

    /// <summary>
    /// What a single click on a node does: a file that <see cref="Open"/> would open in the workbench is shown in
    /// the preview tab instead; every other node (projects, npm scripts, folders, missing files) does nothing.
    /// </summary>
    public bool Preview(ProjectBrowserNodeContext? node = null)
    {
        var target = ResolveNode(node);
        if (target is null || !target.IsFileNode
            || target.Kind is ProjectBrowserNodeKind.Project or ProjectBrowserNodeKind.NpmScript or ProjectBrowserNodeKind.MissingFile)
        {
            return false;
        }

        Host?.PreviewFileInWorkbench(target.FullPath);
        return true;
    }

    public void CreateFolder(ProjectBrowserNodeContext? node = null)
    {
        ExecuteFileSystemAction(() =>
        {
            // It is there at once, under a name that is free, and the user types the right one in its row.
            var path = _explorerService.CreateFolder(ResolveTargetDirectoryForCreate(ResolveNode(node)));
            Host?.EditFolderNameAfterRefresh(path, name => CheckNewName(path, name), name => RenameItem(path, isDirectory: true, name));
            Host?.RefreshSolutionTree();
        }, "Failed to create folder.");
    }

    public void CreateFile(ProjectBrowserNodeContext? node = null)
    {
        ExecuteFileSystemAction(() =>
        {
            var targetDirectory = ResolveTargetDirectoryForCreate(ResolveNode(node));
            // As a new folder: it is there at once, and the user types its name in its row. Then it is opened.
            var filePath = _explorerService.CreateFile(targetDirectory);
            Host?.EditNewFileNameAfterRefresh(filePath, name => NewFileName.Check(filePath, name), name => NameNewFile(filePath, name));
            Host?.RefreshSolutionTree();
        }, "Failed to create file.");
    }

    private void NameNewFile(string path, string? name)
    {
        ExecuteFileSystemAction(() =>
        {
            var newName = name is null ? null : NewFileName.Complete(path, name);
            if (newName == Path.GetFileName(path))
            {
                Host?.OpenFileInWorkbench(path);
                return;
            }

            // Made again and not renamed: the project treats a file by its extension.
            _explorerService.DiscardNewFile(path);
            if (newName != null)
            {
                Host?.OpenFileAfterRefresh(_explorerService.CreateFile(Path.GetDirectoryName(path)!, newName));
            }
            Host?.RefreshSolutionTree();
        }, "Failed to create file.");
    }

    public async void AddNewItem(ProjectBrowserNodeContext? node = null)
    {
        await AddNewItemAsync(DirectoryForNewFiles(node));
    }

    public async void AddNewItemInDirectory(string targetDirectory)
    {
        if (string.IsNullOrWhiteSpace(targetDirectory))
            throw new ArgumentException("A target directory is required.", nameof(targetDirectory));

        await AddNewItemAsync(targetDirectory);
    }

    private async Task AddNewItemAsync(string targetDirectory)
    {
        try
        {
            var targetProject = FindProjectOfDirectory(targetDirectory);
            using var service = new TemplateDiscoveryService(targetProject, targetDirectory);
            var dialog = await ShowNewItemDialogAsync(service, targetDirectory, canChooseDirectory: targetProject is null);
            if (dialog is null)
                return;

            var itemName = dialog.ItemName;
            var template = dialog.SelectedTemplate;

            var result = await service.InstantiateAsync(
                template, itemName, dialog.TargetDirectory, dialog.AdditionalParameters, CancellationToken.None);

            if (!result.Success)
            {
                ServiceSingleton.GetRequiredService<IMessageService>()
                    .ShowErrorFormatted("${res:Devices.CreateFailed}", itemName, result.ErrorMessage);
                return;
            }

            var primaryOutputPaths = result.PrimaryOutputPaths.ToList();
            if (result.BuildAction is { } buildAction && targetProject is MSBuildBasedProject msbuildProject)
                SetBuildAction(msbuildProject, primaryOutputPaths, new ItemType(buildAction));
            // An F# project names its source files, as their order counts.
            if (targetProject is MSBuildBasedProject { Language: "F#" })
                _explorerService.AddCreatedFiles(primaryOutputPaths.Where(File.Exists));
            // Set the custom tool generator of a new file so it is processed on save (like the legacy .xft system did):
            // the tool that declares itself the default for the file's extension (CustomToolConfiguration.DefaultForNewFiles),
            // such as TextTemplatingFileGenerator for .tt.
            if ((targetProject ?? FindProjectOfDirectory(dialog.TargetDirectory)) is { } owner
                && primaryOutputPaths.Any(path => CustomToolsService.GetDefaultCustomToolForNewFile(path) is not null))
            {
                // The new files are on disk now: the project's wildcards may include them.
                (owner as MSBuildBasedProject)?.PerformUpdateOnProjectFile(() => { });
                CustomToolsService.SetDefaultCustomTools(owner, primaryOutputPaths);
                if (owner is not MSBuildBasedProject { HasUnsavedChanges: false })
                    owner.Save();
            }

            if (primaryOutputPaths.Count > 0)
            {
                Host?.RefreshSolutionTree();
                Host?.OpenFileInWorkbench(primaryOutputPaths[0]);
                if (result.Command is { } command)
                    RunExtensionCommand(command);
            }
        }
        catch (Exception ex)
        {
            ServiceSingleton.GetRequiredService<IMessageService>()
                .ShowException(ex, "${res:ProjectBrowser.AddItem.Failed}");
        }
    }

    /// <summary>Runs the command that the extension of a template wants for its new file, which is the active document now.</summary>
    static void RunExtensionCommand(ExtensionCommandRequest request)
    {
        var addIn = SD.AddInTree.AddIns.FirstOrDefault(a => a.Enabled && a.Manifest.PrimaryIdentity == request.AddIn);
        if (addIn?.FindType(request.Command) is { } type && ICSharpCode.Core.CommandWrapper.AddInTypeCommandCreator?.Invoke(type) is { } command)
            command.Execute(null);
        else
            ICSharpCode.Core.LoggingService.Warn($"Template: no extension command {request.Command} in {request.AddIn}");
    }

    /// <summary>Gives new files the build action their template names, where the wildcards of the project give them another.</summary>
    static void SetBuildAction(MSBuildBasedProject project, IEnumerable<string> files, ItemType buildAction)
    {
        // The new files are on disk now: the project's wildcards may include them.
        project.PerformUpdateOnProjectFile(() => { });
        foreach (var file in files)
        {
            if (project.FindFile(FileName.Create(file)) is { } item && item.ItemType != buildAction)
                project.SetItemType(item, buildAction);
        }
        if (project.HasUnsavedChanges)
            project.Save();
    }

    /// <summary>The project a new file in <paramref name="directory"/> belongs to: the innermost whose folder it is in.</summary>
    static IProject? FindProjectOfDirectory(string directory) =>
        ServiceSingleton.GetRequiredService<IProjectService>().CurrentSolution?.Projects
            .Where(project => FileUtility.IsBaseDirectory(project.Directory.ToString(), directory))
            .OrderByDescending(project => project.Directory.ToString().Length)
            .FirstOrDefault();

    public async void AddNewProject(ProjectBrowserNodeContext? node = null)
    {
        await AddNewProjectAsync(node, createNewSolution: false);
    }

    private async Task AddNewProjectAsync(ProjectBrowserNodeContext? node, bool createNewSolution)
    {
        try
        {
            var selected = ResolveNode(node);
            var defaultLocation = ResolveTargetDirectoryForCreate(selected);

            using var service = new TemplateDiscoveryService();
            var dialog = await ShowNewProjectDialogAsync(service, defaultLocation, createNewSolution);
            if (dialog is null)
                return;

            var projectName = dialog.ProjectName;
            var location = dialog.Location;
            var template = dialog.SelectedTemplate;

            var solutionName = string.IsNullOrWhiteSpace(dialog.SolutionName) ? projectName : dialog.SolutionName;
            var solutionRoot = createNewSolution && dialog.CreateSolutionDirectory && !template.OpensFolder
                ? Path.Combine(location, solutionName)
                : location;
            var projectDir = dialog.CreateProjectDirectory ? Path.Combine(solutionRoot, projectName) : solutionRoot;
            Directory.CreateDirectory(projectDir);

            var result = await service.InstantiateAsync(
                template, projectName, projectDir,
                parameters: dialog.AdditionalParameters,
                CancellationToken.None);

            if (!result.Success)
            {
                ServiceSingleton.GetRequiredService<IMessageService>()
                    .ShowErrorFormatted("${res:Devices.CreateFailed}", projectName, result.ErrorMessage);
                return;
            }

            var projectService = ServiceSingleton.GetRequiredService<IProjectService>();

            if (result.Warnings is { Count: > 0 })
                ServiceSingleton.GetRequiredService<IMessageService>()
                    .ShowWarning(StringParser.Parse("${res:ProjectBrowser.Template.StepsFailed}") + Environment.NewLine + string.Join(Environment.NewLine, result.Warnings));

            if (template.OpensFolder)
            {
                if (result.PrimaryOutputPaths.FirstOrDefault(File.Exists) is not { } file)
                    return;
                // The open folder stays when the project is in it. A folder that the user chose, and that may have files of others in it, is not trusted here.
                if (!(FolderWorkspace.Root is { } root && FolderWorkspace.ContainsFile(root, file)) && FolderWorkspace.CanOpen(projectDir))
                {
                    if (dialog.CreateProjectDirectory)
                        TrustCreated(FolderWorkspace.TrustAnchor(projectDir));
                    // The user may keep the open solution, to save its files for example.
                    if (!FolderWorkspace.Open(projectDir))
                        return;
                }
                Host?.RefreshSolutionTree();
                Host?.OpenFileInWorkbench(file);
                return;
            }

            var generatedSolutionFile = FindGeneratedSolutionFile(result, solutionRoot);
            var generatedProjectFiles = FindGeneratedProjectFiles(result, projectDir);
            if (dialog.EnableWindowsTargeting)
            {
                foreach (var projectPath in generatedProjectFiles.Where(path => !TemplateSummary.EnableWindowsTargeting(path)))
                    ICSharpCode.Core.LoggingService.Warn("No place for EnableWindowsTargeting in " + projectPath);
            }

            foreach (var projectPath in generatedProjectFiles)
                await ICSharpCode.SharpDevelop.Project.Sdk.BundledDotNetSdk.WhenLoaded(projectPath);

            // File > New > Solution must never turn into "add a project" merely because a
            // solution happens to be open. The Project Browser command retains that behavior.
            var currentSolution = createNewSolution ? null : projectService.CurrentSolution;
            if (currentSolution is not null)
            {
                if (generatedProjectFiles.Count == 0)
                {
                    if (generatedSolutionFile is not null)
                    {
                        ServiceSingleton.GetRequiredService<IMessageService>()
                            .ShowError("${res:ProjectBrowser.Template.CreatedSolution}");
                        return;
                    }

                    ServiceSingleton.GetRequiredService<IMessageService>()
                        .ShowErrorFormatted("${res:ProjectBrowser.Template.NoProject}", template.Name);
                    return;
                }

                var targetFolder = ResolveTargetSolutionFolder(selected, currentSolution);
                var existing = new HashSet<string>(
                    currentSolution.Projects.Select(project => Path.GetFullPath(project.FileName.ToString())),
                    StringComparer.OrdinalIgnoreCase);

                var added = new List<IProject>();
                foreach (var projectPath in generatedProjectFiles)
                {
                    var normalizedPath = Path.GetFullPath(projectPath);
                    if (existing.Contains(normalizedPath))
                        continue;

                    added.Add(targetFolder.AddExistingProject(FileName.Create(normalizedPath)));
                    existing.Add(normalizedPath);
                }

                currentSolution.Save();
                Host?.RefreshSolutionTree();
                LoadAddedProjects(added);
                if (generatedProjectFiles.Count > 0)
                {
                    Host?.OpenFileInWorkbench(result.FileToOpen(generatedProjectFiles[0], path => IsProjectFilePath(path) || IsSolutionFilePath(path)));
                }
            }
            else
            {
                if (generatedSolutionFile is not null)
                {
                    TrustCreated(generatedSolutionFile);
                    projectService.OpenSolution(FileName.Create(generatedSolutionFile));
                    Host?.RefreshSolutionTree();
                    return;
                }

                if (generatedProjectFiles.Count == 0)
                {
                    ServiceSingleton.GetRequiredService<IMessageService>()
                        .ShowErrorFormatted("${res:ProjectBrowser.Template.NoProject}", template.Name);
                    return;
                }

                // No solution was generated by the template, so create a wrapper .slnx and add all projects.
                var solutionFileName = Path.Combine(solutionRoot, solutionName + ".slnx");
                var newSolution = projectService.CreateEmptySolutionFile(FileName.Create(solutionFileName));
                foreach (var projectPath in generatedProjectFiles)
                {
                    newSolution.AddExistingProject(FileName.Create(projectPath));
                }

                // CreateEmptySolutionFile initializes the in-memory solution only. Persist the
                // wrapper after adding the generated project so File > New > Solution leaves a
                // usable .slnx on disk.
                newSolution.Save();

                TrustCreated(solutionFileName);
                projectService.OpenSolution(newSolution);
                Host?.RefreshSolutionTree();
                Host?.OpenFileInWorkbench(result.FileToOpen(generatedProjectFiles[0], path => IsProjectFilePath(path) || IsSolutionFilePath(path)));
            }
        }
        catch (Exception ex)
        {
            ServiceSingleton.GetRequiredService<IMessageService>()
                .ShowException(ex, "${res:ProjectBrowser.AddProject.Failed}");
        }
    }

    /// <summary>
    /// What opening a solution does for its projects: the language service gets them now, or a console program would be shown
    /// as an error of a library, and again with their references when the packages are restored.
    /// </summary>
    static void LoadAddedProjects(IReadOnlyList<IProject> projects)
    {
        if (projects.Count == 0)
            return;
        ICSharpCode.ILSpy.Util.MessageBus.Send(typeof(ProjectBrowserControllerBase), new ProjectFilesChangedMessageEventArgs(projects));
        SD.GetService<IWorkspaceRestoreService>()?.RestoreAddedProjects(projects);
    }

    public void CreateNewSolution()
    {
        // A forced new-solution branch creates a wrapper .slnx when the chosen dotnet template
        // only emits a project, even if another solution is currently open.
        _ = AddNewProjectAsync(null, createNewSolution: true);
    }

    /// <summary>
    /// The user just created this solution or folder here from a template, so its folder is trusted and opening it asks
    /// nothing. A folder too broad to trust (a solution written straight into the home folder, say) still asks.
    /// </summary>
    static void TrustCreated(string anchor)
    {
        var trust = SD.GetService<ICSharpCode.SharpDevelop.IWorkspaceTrustService>();
        if (trust is null)
            return;
        string root = trust.GetTrustRoot(anchor);
        if (!string.IsNullOrEmpty(root) && trust.CanTrustRoot(root))
            trust.Trust(root, "created");
    }

    static string? FindGeneratedSolutionFile(TemplateInstantiationResult result, string fallbackRoot)
    {
        var fromPrimary = result.PrimaryOutputPaths
            .FirstOrDefault(IsSolutionFilePath);
        if (!string.IsNullOrWhiteSpace(fromPrimary) && File.Exists(fromPrimary))
            return fromPrimary;

        var root = Directory.Exists(result.OutputDirectory) ? result.OutputDirectory : fallbackRoot;
        if (!Directory.Exists(root))
            return null;

        return Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
            .FirstOrDefault(IsSolutionFilePath);
    }

    static List<string> FindGeneratedProjectFiles(TemplateInstantiationResult result, string fallbackRoot)
    {
        var paths = result.PrimaryOutputPaths
            .Where(IsProjectFilePath)
            .Select(Path.GetFullPath)
            .ToList();
        if (paths.Count > 0)
            return paths;

        var root = Directory.Exists(result.OutputDirectory) ? result.OutputDirectory : fallbackRoot;
        if (!Directory.Exists(root))
            return new List<string>();

        return Directory.EnumerateFiles(root, "*.*proj", SearchOption.AllDirectories)
            .Where(IsProjectFilePath)
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // .NET projects, and those of the languages add-ins declare (a Python template's .pyproj).
    static bool IsProjectFilePath(string path) =>
        path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase)
        || (ServiceSingleton.ServiceProvider.GetService<IProjectService>()?.ProjectBindings ?? Array.Empty<ProjectBindingDescriptor>())
            .Any(binding => !string.IsNullOrEmpty(binding.ProjectFileExtension)
                && path.EndsWith(binding.ProjectFileExtension, StringComparison.OrdinalIgnoreCase));

    static bool IsSolutionFilePath(string path) =>
        path.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase);

    static ISolutionFolder ResolveTargetSolutionFolder(ProjectBrowserNodeContext? selected, ISolution currentSolution)
    {
        if (selected?.BoundItem is ISolutionFolder folder)
            return folder;

        if (selected?.BoundItem is IProject project)
            return project.ParentFolder ?? currentSolution;

        return currentSolution;
    }

    public async void AddExistingFile(ProjectBrowserNodeContext? node = null)
    {
        var targetDirectory = DirectoryForNewFiles(node);

        var paths = await FileDialogService.PickFilesAsync("All files|*.*");
        if (paths.Length == 0)
            return;

        ExecuteFileSystemAction(() =>
        {
            var imported = _explorerService.ImportExistingFiles(targetDirectory, paths);
            if (imported.Count == 0)
                return;
            Host?.RefreshSolutionTree();
            if (imported.Count == 1)
            {
                Host?.OpenFileInWorkbench(imported[0]);
                return;
            }
        }, "Failed to add existing file.");
    }

    public async void AddExistingFolder(ProjectBrowserNodeContext? node = null)
    {
        var selected = ResolveNode(node);
        var targetDirectory = ResolveTargetDirectoryForCreate(selected);

        var folderPath = await FileDialogService.PickFolderAsync();
        if (string.IsNullOrWhiteSpace(folderPath))
            return;

        ExecuteFileSystemAction(() =>
        {
            var importedFolder = _explorerService.ImportExistingFolder(targetDirectory, folderPath);
            Host?.RefreshSolutionTree();
        }, "Failed to add existing folder.");
    }

    public void Rename(ProjectBrowserNodeContext? node = null)
    {
        // F2 names no node, and several cannot get one name.
        if (node is null && Host?.SelectedNodes.Count > 1)
        {
            return;
        }

        var target = ResolveNode(node);
        if (target?.Kind == ProjectBrowserNodeKind.SolutionFolder && target.BoundItem is ISolutionFolder solutionFolder)
        {
            RenameSolutionFolder(target, solutionFolder);
            return;
        }

        if (target?.Kind == ProjectBrowserNodeKind.Solution && target.BoundItem is ISolution solution)
        {
            RenameSolution(target, solution);
            return;
        }

        if (target?.Kind == ProjectBrowserNodeKind.Project)
        {
            RenameProject(target);
            return;
        }

        if (target is null || !IsFileOrFolderOnDisk(target))
        {
            return;
        }

        var isDirectory = target.Kind == ProjectBrowserNodeKind.Folder;
        var path = isDirectory ? Path.TrimEndingDirectorySeparator(target.FullPath) : target.FullPath;
        var name = Path.GetFileName(path);
        Host?.EditName(target, name, isDirectory ? name.Length : InPlaceNameEdit.LengthWithoutExtension(name),
            newName => CheckNewName(path, newName), newName => RenameItem(path, isDirectory, newName));
    }

    /// <summary>What is wrong with a new name for a file or folder, or null.</summary>
    private static string? CheckNewName(string path, string newName)
        => InPlaceNameEdit.CheckFileName(newName, Path.GetFileName(path), name => Path.Exists(Path.Combine(Path.GetDirectoryName(path)!, name)));

    private void RenameItem(string path, bool isDirectory, string newName)
    {
        ExecuteFileSystemAction(() =>
        {
            _explorerService.RenameItem(path, isDirectory, newName);
            Host?.RefreshSolutionTree();
        }, "Failed to rename item.");
    }

    public void Delete(ProjectBrowserNodeContext? node = null)
    {
        var target = ResolveNode(node);
        if (target is null)
        {
            return;
        }

        if (target.Kind == ProjectBrowserNodeKind.Project)
        {
            DeleteProject(target);
            return;
        }

        var isDirectory = target.Kind == ProjectBrowserNodeKind.Folder;
        if (!IsFileOrFolderOnDisk(target))
        {
            return;
        }

        if (Host is not null && !ConfirmDelete(target))
        {
            return;
        }

        ExecuteFileSystemAction(() =>
        {
            try
            {
                _explorerService.DeleteItem(target.FullPath, isDirectory, file => Host?.CloseViewsForPath(file));
            }
            finally
            {
                Host?.RefreshSolutionTree();
            }
        }, StringParser.Format("${res:ProjectBrowser.Delete.Failed}", target.Name));
    }

    private bool ConfirmDelete(ProjectBrowserNodeContext target)
    {
        return Host!.ConfirmDelete(target.Name, GetDependentFiles(target).Select(path => Path.GetFileName(path)).ToArray());
    }

    private IReadOnlyList<string> GetDependentFiles(ProjectBrowserNodeContext node)
        => node.Kind == ProjectBrowserNodeKind.Folder ? [] : _explorerService.GetDependentFiles(node.FullPath);

    /// <summary>
    /// Deletes a project: it leaves the solution first (a project whose files are gone but which is
    /// still loaded breaks the next save), then its folder goes. A project node's FullPath is the
    /// .csproj file, so the generic item path - which deletes that path as a directory - could only
    /// throw, which is why Delete on a project did nothing at all (issue #24).
    /// </summary>
    void DeleteProject(ProjectBrowserNodeContext target)
    {
        var directory = Path.GetDirectoryName(target.FullPath);
        if (Host is not null && !Host.ConfirmDeleteProject(target.Name, directory ?? target.FullPath))
        {
            return;
        }

        ExecuteFileSystemAction(() =>
        {
            if (!_explorerService.TryRemoveProject(target.FullPath, out _))
            {
                return;
            }

            SD.ProjectService.CurrentSolution?.Save();
            Host?.CloseViewsForPath(target.FullPath);
            if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
            {
                DeleteDirectoryOnceReleased(directory);
            }
            Host?.RefreshSolutionTree();
        }, "Failed to delete project.");
    }

    /// <summary>
    /// Renames a project: the .csproj file moves to the new name, the solution entry and the
    /// references of other projects follow, and the project is loaded again from the new path.
    /// Renaming only the file - what the generic item rename does - would leave the .slnx naming a
    /// path that no longer exists.
    /// </summary>
    void RenameProject(ProjectBrowserNodeContext target)
    {
        var oldPath = target.FullPath;
        var currentName = Path.GetFileNameWithoutExtension(oldPath);
        var extension = Path.GetExtension(oldPath);
        Host?.EditName(target, currentName, currentName.Length,
            newName => InPlaceNameEdit.CheckFileName(newName, currentName, name => File.Exists(Path.Combine(Path.GetDirectoryName(oldPath)!, name + extension))),
            newName => RenameProject(oldPath, newName));
    }

    private void RenameProject(string oldPath, string name)
    {
        ExecuteFileSystemAction(() =>
        {
            var solution = SD.ProjectService.CurrentSolution;
            var project = solution?.Projects.FirstOrDefault(p =>
                string.Equals(p.FileName.ToString(), oldPath, StringComparison.OrdinalIgnoreCase));
            if (solution is null || project?.ParentFolder is null)
            {
                return;
            }

            var newPath = Path.Combine(Path.GetDirectoryName(oldPath)!, name + Path.GetExtension(oldPath));
            Host?.CloseViewsForPath(oldPath);
            bool savePreferences = SDExtensibilityHost.RenameProject(solution, project, newPath);
            solution.Save();
            if (savePreferences)
            {
                solution.SavePreferences();
            }
            Host?.RefreshSolutionTree();
        }, "Failed to rename project.");
    }

    public void RemoveFromProject(ProjectBrowserNodeContext? node = null)
    {
        var target = ResolveNode(node);
        if (target is null)
        {
            return;
        }

        ExecuteFileSystemAction(() =>
        {
            // A file missing on disk is still an item of the project.
            if (target.IsFileLike || target.Kind == ProjectBrowserNodeKind.Folder)
            {
                var projectPathHint = target.BoundProjectTree?.Root?.FilePath;
                var includeHint = target.IncludeHint;
                if (!_explorerService.TryRemoveItemFromProject(target.FullPath, target.Kind == ProjectBrowserNodeKind.Folder, out var removedItemName, projectPathHint, includeHint))
                {
                    return;
                }

                Host?.RefreshSolutionTree();
                return;
            }

            if (target.Kind is ProjectBrowserNodeKind.SolutionFolder or ProjectBrowserNodeKind.SolutionItem)
            {
                RemoveFromSolution(target);
                return;
            }

            if (target.Kind != ProjectBrowserNodeKind.Project)
            {
                return;
            }

            if (!_explorerService.TryRemoveProject(target.FullPath, out var removedProjectName))
            {
                return;
            }

            // TryRemoveProject only edits the in-memory model; the solution file has to be written.
            SD.ProjectService.CurrentSolution?.Save();
            Host?.RefreshSolutionTree();
        }, "Failed to remove project from solution.");
    }

    public void UnloadProjectsInFolder(ProjectBrowserNodeContext? node = null)
    {
        if (ResolveNode(node)?.BoundItem is not ISolutionFolder folder)
        {
            return;
        }

        SD.ProjectService.UnloadProjects(folder);
        Host?.RefreshSolutionTree();
    }

    public void ReloadProjectsInFolder(ProjectBrowserNodeContext? node = null)
    {
        if (ResolveNode(node)?.BoundItem is not ISolutionFolder folder)
        {
            return;
        }

        SD.ProjectService.ReloadProjects(folder);
        Host?.RefreshSolutionTree();
    }

    public void IncludeInProject(ProjectBrowserNodeContext? node = null)
    {
        var target = ResolveNode(node);
        if (target is null || target.Kind != ProjectBrowserNodeKind.GhostFile)
        {
            return;
        }

        ExecuteFileSystemAction(() =>
        {
            if (!_explorerService.TryIncludeItemInProject(target.FullPath, out _))
            {
                return;
            }

            Host?.RefreshSolutionTree();
        }, "Failed to include item in project.");
    }

    public void ExcludeFromProject(ProjectBrowserNodeContext? node = null)
    {
        var target = ResolveNode(node);
        if (target is null
            || target.Kind is not (ProjectBrowserNodeKind.File or ProjectBrowserNodeKind.LinkedFile))
        {
            return;
        }

        ExecuteFileSystemAction(() =>
        {
            if (!_explorerService.TryExcludeItemFromProject(target.FullPath, isDirectory: false, out _))
            {
                return;
            }

            Host?.RefreshSolutionTree();
        }, "Failed to exclude item from project.");
    }

    public bool CanMoveInOrder(ProjectBrowserNodeContext node)
        => node.Kind is ProjectBrowserNodeKind.File or ProjectBrowserNodeKind.LinkedFile or ProjectBrowserNodeKind.MissingFile && _explorerService.HasCompileOrder(node.FullPath);

    public void MoveInOrder(ProjectBrowserNodeContext? node, bool up)
    {
        if (ResolveNode(node) is not { } target || !CanMoveInOrder(target))
        {
            return;
        }

        ExecuteFileSystemAction(() =>
        {
            _explorerService.MoveInOrder(target.FullPath, up);
            Host?.RefreshSolutionTree();
        }, "Failed to move item.");
    }

    public void RemoveReference(ProjectBrowserNodeContext? node = null)
    {
        var target = ResolveNode(node);
        if (target?.Kind is not (ProjectBrowserNodeKind.Reference
                or ProjectBrowserNodeKind.ProjectReference
                or ProjectBrowserNodeKind.PackageReference))
        {
            return;
        }

        var projectPathHint = target.BoundProjectTree?.Root?.FilePath ?? target.ProjectPathHint;
        // The hint is the path of what the node stands for: the Include of a project reference, the HintPath of an assembly.
        var name = target.Kind == ProjectBrowserNodeKind.PackageReference ? target.PackageId : target.Name;

        ExecuteFileSystemAction(() =>
        {
            if (!_explorerService.TryRemoveReference(projectPathHint, target.IncludeHint ?? string.Empty, target.Kind, out _)
                && !_explorerService.TryRemoveReference(projectPathHint, name, target.Kind, out _))
            {
                return;
            }

            Host?.RefreshSolutionTree();
        }, "Failed to remove reference from project.");
    }

    public void OpenProjectReference(ProjectBrowserNodeContext? node = null)
    {
        var target = ResolveNode(node);
        if (target is null || target.Kind != ProjectBrowserNodeKind.ProjectReference && !target.IsReferencedFile)
        {
            return;
        }

        if (File.Exists(target.FullPath))
        {
            Host?.OpenFileInWorkbench(target.FullPath);
        }
    }

    public void OpenWith(ProjectBrowserNodeContext? node = null)
    {
        var target = ResolveNode(node);
        if (target is null || string.IsNullOrWhiteSpace(target.FullPath))
        {
            return;
        }

        try
        {
            // Where the system opens all files in its own way (the tablets), there is nothing to choose.
            if (ShellOpener.Registered is null)
            {
                SD.FileService.ShowOpenWithDialog([FileName.Create(target.FullPath)]);
            }
            else
            {
                ShellOpener.Current.OpenFile(target.FullPath);
            }
        }
        catch (Exception ex)
        {
            ServiceSingleton.GetRequiredService<IMessageService>().ShowException(ex, "${res:ProjectBrowser.OpenFile.Failed}");
        }
    }

    public void CopyPath(ProjectBrowserNodeContext? node = null)
    {
        var target = ResolveNode(node);
        if (target is null || string.IsNullOrWhiteSpace(target.FullPath))
        {
            return;
        }

        CopyTextToClipboard(target.FullPath);
    }

    public void OpenFolder(ProjectBrowserNodeContext? node = null)
    {
        var target = ResolveNode(node);
        if (target is null)
        {
            return;
        }

        var directory = target.IsFileNode
            ? Path.GetDirectoryName(target.FullPath)
            : target.FullPath;
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return;
        }

        try
        {
            ShellOpener.Current.OpenFolder(directory);
        }
        catch (Exception ex)
        {
            ServiceSingleton.GetRequiredService<IMessageService>().ShowException(ex, "${res:ProjectBrowser.OpenFolder.Failed}");
        }
    }

    public void OpenTerminal(ProjectBrowserNodeContext? node = null)
    {
        var target = ResolveNode(node);
        if (target is null)
        {
            return;
        }

        // A project node's path is its .csproj file: the terminal belongs in the project's folder.
        var directory = target.Kind == ProjectBrowserNodeKind.Project
            ? ResolveProject(target)?.Directory.ToString()
            : target.IsFileNode
                ? Path.GetDirectoryName(target.FullPath)
                : target.FullPath;
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return;
        }

        ICSharpCode.SharpDevelop.Gui.TerminalOpener.OpenIn(directory);
    }

    public async void AddReference(ProjectBrowserNodeContext? node = null)
    {
        try
        {
            var project = ResolveProject(ResolveNode(node));
            var solution = SD.ProjectService.CurrentSolution;
            if (project is null || solution is null)
            {
                return;
            }

            var alreadyReferenced = new HashSet<string>(
                project.Items.OfType<ProjectReferenceProjectItem>()
                    .Select(item => item.FileName?.ToString())
                    .Where(path => !string.IsNullOrEmpty(path))!,
                StringComparer.OrdinalIgnoreCase);
            var candidates = solution.Projects
                // IProject implementations can define equality by project kind/configuration rather
                // than project-file identity.  Compare paths here: otherwise a sibling SDK project
                // such as Lib can be mistaken for the selected App and disappear from Add Reference.
                .Where(p => !string.Equals(p.FileName.ToString(), project.FileName.ToString(), StringComparison.OrdinalIgnoreCase)
                    && !alreadyReferenced.Contains(p.FileName.ToString()))
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(p => new ReferenceCandidate(p.Name, p.FileName.ToString()))
                .ToArray();

            var outcome = await ShowAddReferenceDialogAsync(project.Name, candidates);
            if (outcome is null)
            {
                return;
            }

            foreach (var projectPath in outcome.ProjectPaths)
            {
                var referenced = solution.Projects.FirstOrDefault(p =>
                    string.Equals(p.FileName.ToString(), projectPath, StringComparison.OrdinalIgnoreCase));
                if (referenced is null)
                {
                    continue;
                }

                var item = new ProjectReferenceProjectItem(project, referenced);
                // SDK-style projects resolve a ProjectReference by path alone; the GUID/name metadata
                // the legacy constructor writes is only noise in the project file.
                item.RemoveMetadata("Project");
                item.RemoveMetadata("Name");
                project.Items.Add(item);
            }

            var failed = new List<string>();
            foreach (var assemblyPath in outcome.AssemblyPaths)
            {
                System.Reflection.AssemblyName assemblyName;
                try
                {
                    assemblyName = System.Reflection.AssemblyName.GetAssemblyName(assemblyPath);
                }
                catch (Exception ex) when (ex is BadImageFormatException or IOException)
                {
                    failed.Add(Path.GetFileName(assemblyPath));
                    continue;
                }

                var item = new ReferenceProjectItem(project, assemblyName.Name ?? Path.GetFileNameWithoutExtension(assemblyPath))
                {
                    HintPath = FileUtility.GetRelativePath(project.Directory, FileName.Create(assemblyPath))
                };
                project.Items.Add(item);
            }

            project.Save();
            Host?.RefreshSolutionTree();

            if (failed.Count > 0)
            {
                ServiceSingleton.GetRequiredService<IMessageService>().ShowError(
                    StringParser.Parse("${res:ProjectBrowser.AddReference.NotAssemblies}") + "\n" + string.Join("\n", failed));
            }
        }
        catch (Exception ex)
        {
            ServiceSingleton.GetRequiredService<IMessageService>().ShowException(ex, "${res:ProjectBrowser.AddReference.Failed}");
        }
    }

    public void RunProject(ProjectBrowserNodeContext? node = null, bool withDebugging = true)
    {
        var project = ResolveProject(ResolveNode(node));
        if (project is null)
        {
            return;
        }

        if (!project.IsStartable)
        {
            ServiceSingleton.GetRequiredService<IMessageService>().ShowError("${res:BackendBindings.ExecutionManager.CantExecuteDLLError}");
            return;
        }

#pragma warning disable OD0001 // The IDE's own build before a start, with its prompts.
        var build = new ICSharpCode.SharpDevelop.Project.Commands.BuildProjectBeforeExecute(project);
#pragma warning restore OD0001
        build.BuildComplete += delegate
        {
            if (build.LastBuildResults.ErrorCount == 0)
            {
                project.Start(withDebugging);
            }
        };
        build.Run();
    }

    public async void AddExistingProject(ProjectBrowserNodeContext? node = null)
    {
        try
        {
            var solution = SD.ProjectService.CurrentSolution;
            if (solution is null)
            {
                return;
            }

            var paths = await FileDialogService.PickFilesAsync(
                "Project files (*.csproj;*.vbproj;*.fsproj)|*.csproj;*.vbproj;*.fsproj|All files (*.*)|*.*");
            var added = new List<IProject>();
            foreach (var path in paths)
            {
                if (solution.Projects.Any(p => string.Equals(p.FileName.ToString(), path, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                await ICSharpCode.SharpDevelop.Project.Sdk.BundledDotNetSdk.WhenLoaded(path);
                added.Add(TargetSolutionFolder(ResolveNode(node), solution).AddExistingProject(FileName.Create(path)));
            }

            if (added.Count > 0)
            {
                solution.Save();
                Host?.RefreshSolutionTree();
                LoadAddedProjects(added);
            }
        }
        catch (Exception ex)
        {
            ServiceSingleton.GetRequiredService<IMessageService>().ShowException(ex, "${res:ProjectBrowser.AddProject.Failed}");
        }
    }

    public void NewSolutionFolder(ProjectBrowserNodeContext? node = null)
    {
        var solution = SD.ProjectService.CurrentSolution;
        if (solution is null)
        {
            return;
        }

        var parent = TargetSolutionFolder(ResolveNode(node), solution);
        ExecuteFileSystemAction(() =>
        {
            // As a new folder of a project: it is there at once, and the user types its name in its row.
            var folder = parent.CreateFolder(UniqueFolderName(parent, StringParser.Parse("${res:ProjectBrowser.NewSolutionFolder.DefaultName}")));
            solution.Save();
            Host?.EditFolderNameAfterRefresh(folder, newName => CheckNewName(folder, newName), newName => RenameSolutionFolder(folder, newName));
            Host?.RefreshSolutionTree();
        }, "${res:ProjectBrowser.NewSolutionFolder.Failed}");
    }

    public async void AddSolutionItems(ProjectBrowserNodeContext? node = null)
    {
        try
        {
            var solution = SD.ProjectService.CurrentSolution;
            if (solution is null)
            {
                return;
            }

            var paths = await FileDialogService.PickFilesAsync("All files|*.*");
            if (paths.Length == 0)
            {
                return;
            }

            // A solution item has to live in a solution folder (.slnx has no top-level <File>), so
            // items added on the solution node go to "Solution Items", as in Visual Studio.
            var target = ResolveNode(node);
            var folder = target?.Kind == ProjectBrowserNodeKind.SolutionFolder && target.BoundItem is ISolutionFolder selected
                ? selected
                : FindChildFolder(solution, "Solution Items") ?? solution.CreateFolder("Solution Items");
            foreach (var path in paths)
            {
                if (!folder.Items.OfType<ISolutionFileItem>().Any(f => string.Equals(f.FileName.ToString(), path, StringComparison.OrdinalIgnoreCase)))
                {
                    folder.AddFile(FileName.Create(path));
                }
            }

            solution.Save();
            Host?.RefreshSolutionTree();
        }
        catch (Exception ex)
        {
            ServiceSingleton.GetRequiredService<IMessageService>().ShowException(ex, "${res:ProjectBrowser.AddSolutionItems.Failed}");
        }
    }

    /// <summary>Renames the solution, which is its file; the folder keeps its name.</summary>
    void RenameSolution(ProjectBrowserNodeContext target, ISolution solution)
    {
        var directory = solution.Directory.ToString();
        var extension = Path.GetExtension(solution.FileName.ToString());
        Host?.EditName(target, solution.Name, solution.Name.Length,
            newName => InPlaceNameEdit.CheckFileName(newName, solution.Name, name => File.Exists(Path.Combine(directory, name + extension))),
            newName => RenameSolution(solution, newName));
    }

    private void RenameSolution(ISolution solution, string newName)
    {
        ExecuteFileSystemAction(() =>
        {
            solution.Name = newName;
            // They are kept by the path of the solution.
            solution.SavePreferences();
            Host?.RefreshSolutionTree();
        }, "Failed to rename item.");
    }

    void RenameSolutionFolder(ProjectBrowserNodeContext target, ISolutionFolder folder)
    {
        Host?.EditName(target, folder.Name, folder.Name.Length, newName => CheckNewName(folder, newName), newName => RenameSolutionFolder(folder, newName));
    }

    /// <summary>What is wrong with a new name for a solution folder, or null.</summary>
    private static string? CheckNewName(ISolutionFolder folder, string newName)
        => InPlaceNameEdit.CheckFileName(newName, "", name => folder.ParentFolder is not null && FindChildFolder(folder.ParentFolder, name) is { } existing && existing != folder);

    private void RenameSolutionFolder(ISolutionFolder folder, string newName)
    {
        ExecuteFileSystemAction(() =>
        {
            folder.Name = newName;
            SD.ProjectService.CurrentSolution?.Save();
            Host?.RefreshSolutionTree();
        }, "Failed to rename the solution folder.");
    }

    void RemoveFromSolution(ProjectBrowserNodeContext target)
    {
        if (target.BoundItem is not { ParentFolder: { } parent } item)
        {
            return;
        }

        // Removing a folder takes its projects out of the solution with it (their files stay on
        // disk), so say so before doing it - as Visual Studio does.
        if (item is ISolutionFolder folder)
        {
            var projectCount = CountProjects(folder);
            var question = projectCount == 0
                ? StringParser.Format("${res:ProjectBrowser.RemoveSolutionFolder.Question}", folder.Name)
                : StringParser.Format("${res:ProjectBrowser.RemoveSolutionFolder.WithProjects}", folder.Name, projectCount);
            if (!ServiceSingleton.GetRequiredService<IMessageService>().AskQuestion(question, "${res:ProjectBrowser.RemoveSolutionFolder.Title}"))
            {
                return;
            }
        }

        parent.Items.Remove(item);
        SD.ProjectService.CurrentSolution?.Save();
        Host?.RefreshSolutionTree();
    }

    static int CountProjects(ISolutionFolder folder) =>
        folder.Items.OfType<IProject>().Count() + folder.Items.OfType<ISolutionFolder>().Sum(CountProjects);

    /// <summary>The solution folder a solution-level command applies to: the selected solution folder, else the solution itself.</summary>
    static ISolutionFolder TargetSolutionFolder(ProjectBrowserNodeContext? target, ISolution solution) =>
        target?.Kind == ProjectBrowserNodeKind.SolutionFolder && target.BoundItem is ISolutionFolder folder ? folder : solution;

    static ISolutionFolder? FindChildFolder(ISolutionFolder parent, string name) =>
        parent.Items.OfType<ISolutionFolder>().FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));

    static string UniqueFolderName(ISolutionFolder parent, string baseName)
    {
        var name = baseName;
        for (var i = 2; FindChildFolder(parent, name) is not null; i++)
        {
            name = baseName + " " + i;
        }
        return name;
    }

    public bool CanRunCustomTool(ProjectBrowserNodeContext? node = null)
        => !string.IsNullOrEmpty(FindFileItem(ResolveNode(node))?.CustomTool);

    public void RunCustomTool(ProjectBrowserNodeContext? node = null)
    {
        var item = FindFileItem(ResolveNode(node));
        if (item is null || string.IsNullOrEmpty(item.CustomTool))
        {
            return;
        }

        CustomToolsService.RunCustomTool(item, true);
    }

    static FileProjectItem? FindFileItem(ProjectBrowserNodeContext? target)
    {
        if (target is null || !target.IsFileLike || string.IsNullOrWhiteSpace(target.FullPath))
        {
            return null;
        }

        return ResolveProject(target)?.FindFile(FileName.Create(target.FullPath));
    }

    /// <summary>The project a node belongs to (the project itself for a project node), falling back to
    /// the current project when the command was not raised from a Project Browser node.</summary>
    static IProject? ResolveProject(ProjectBrowserNodeContext? target)
    {
        var solution = SD.ProjectService.CurrentSolution;
        var hint = target?.Kind == ProjectBrowserNodeKind.Project
            ? target.FullPath
            : target?.BoundProjectTree?.Root?.FilePath ?? target?.ProjectPathHint;
        if (solution is not null && !string.IsNullOrWhiteSpace(hint))
        {
            var byHint = solution.Projects.FirstOrDefault(p =>
                string.Equals(p.FileName.ToString(), hint, StringComparison.OrdinalIgnoreCase));
            if (byHint is not null)
            {
                return byHint;
            }
        }

        return SD.ProjectService.CurrentProject;
    }

    public void SetStartupProject(ProjectBrowserNodeContext? node = null)
    {
        var target = ResolveNode(node);
        if (target is null || target.Kind != ProjectBrowserNodeKind.Project)
        {
            return;
        }

        if (_explorerService.TrySetStartupProject(target.FullPath, out _))
        {
        }
    }

    public bool CanCutOrCopy(ProjectBrowserNodeContext? node = null)
    {
        var target = ResolveNode(node);
        if (target is null || IsVirtualProjectFile(target))
        {
            return false;
        }

        return target.IsFileLike || target.Kind is ProjectBrowserNodeKind.Folder or ProjectBrowserNodeKind.WorkspaceFile
            // Not the folder that is open itself.
            || target.Kind == ProjectBrowserNodeKind.WorkspaceFolder && !FileUtility.IsEqualFileName(target.FullPath, FolderWorkspace.Root);
    }

    private static bool IsFolder(ProjectBrowserNodeContext node) => node.Kind is ProjectBrowserNodeKind.Folder or ProjectBrowserNodeKind.WorkspaceFolder;

    public bool CanPaste(ProjectBrowserNodeContext? node = null)
    {
        var target = ResolveNode(node);
        if (target is null)
        {
            return false;
        }

        return GetFilesOfOtherProgram().Count > 0 ? CanDropFiles(target) : _clipboardItems.Count > 0;
    }

    public void Cut(ProjectBrowserNodeContext? node = null)
    {
        var target = ResolveNode(node);
        if (target is null || !CanCutOrCopy(target))
        {
            return;
        }

        SetClipboard([target], isCut: true);
    }

    public void Copy(ProjectBrowserNodeContext? node = null)
    {
        var target = ResolveNode(node);
        if (target is null || !CanCutOrCopy(target))
        {
            return;
        }

        SetClipboard([target], isCut: false);
    }

    public void Paste(ProjectBrowserNodeContext? node = null)
    {
        if (GetFilesOfOtherProgram() is { Count: > 0 } foreignFiles)
        {
            if (ResolveNode(node) is { } target && CanDropFiles(target))
            {
                DropFiles(target, foreignFiles);
            }
            return;
        }

        _clipboardItems.RemoveAll(item => !File.Exists(item.Path) && !Directory.Exists(item.Path));
        if (_clipboardItems.Count == 0)
        {
            return;
        }

        var targetDirectory = ResolveTargetDirectoryForCreate(ResolveNode(node));

        ExecuteFileSystemAction(() =>
        {
            try
            {
                if (_clipboardIsCut)
                {
                    MoveInto(targetDirectory, _clipboardItems.ToArray(), item => _clipboardItems.Remove(item));
                }
                else
                {
                    CopyInto(targetDirectory, _clipboardItems);
                }
            }
            finally
            {
                Host?.RefreshSolutionTree();
            }
        }, "Failed to paste item.");
    }

    private void MoveInto(string targetDirectory, IEnumerable<(string Path, bool IsDirectory)> items, Action<(string Path, bool IsDirectory)>? moved = null)
    {
        foreach (var item in items)
        {
            // Not into itself. A file may have moved with the one it depends on.
            if (IsIn(item.Path, targetDirectory) || (item.IsDirectory ? FileUtility.IsBaseDirectory(item.Path, targetDirectory) : !File.Exists(item.Path)))
            {
                continue;
            }
            if (!item.IsDirectory && !MakeRoom(targetDirectory, item.Path))
            {
                continue;
            }
            if (_explorerService.MoveInto(targetDirectory, item.Path, item.IsDirectory) == null)
            {
                break;
            }
            moved?.Invoke(item);
        }
    }

    private bool MakeRoom(string targetDirectory, string path)
        => _explorerService.MakeRoom(targetDirectory, path, file => Host?.ConfirmReplace(file) ?? false, file => Host?.CloseViewsForPath(file));

    private void CopyInto(string targetDirectory, IReadOnlyList<(string Path, bool IsDirectory)> items)
    {
        foreach (var item in items.Where(item => item.IsDirectory && !FileUtility.IsBaseDirectory(item.Path, targetDirectory)))
        {
            _explorerService.ImportExistingFolder(targetDirectory, item.Path);
        }

        // Together, as one may depend on another.
        if (items.Where(item => !item.IsDirectory).Select(item => item.Path).ToArray() is { Length: > 0 } files)
        {
            _explorerService.ImportExistingFiles(targetDirectory, files);
        }
    }

    private static bool IsIn(string path, string directory)
        => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) is { } parent && FileUtility.IsEqualFileName(parent, directory);

    private void SetClipboard(IEnumerable<ProjectBrowserNodeContext> nodes, bool isCut)
    {
        _clipboardItems.Clear();
        _clipboardItems.AddRange(nodes.Select(node => (node.FullPath, IsFolder(node))));
        _clipboardIsCut = isCut;
        // A file manager knows nothing of the files that belong to a form.
        _clipboardFiles = WithDependentFiles(_clipboardItems.Select(item => item.Path));
        SetClipboardFiles(_clipboardFiles);
    }

    public IReadOnlyList<string> WithDependentFiles(IEnumerable<string> paths)
        => paths.SelectMany(path => File.Exists(path) ? _explorerService.GetDependentFiles(path).Where(File.Exists).Prepend(path) : [path])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>What another program put on the clipboard after this pad did; Cut and Copy put the pad's own files there too.</summary>
    private IReadOnlyList<string> GetFilesOfOtherProgram()
    {
        var files = GetClipboardFiles().Where(path => File.Exists(path) || Directory.Exists(path)).ToArray();
        return files.All(file => _clipboardFiles.Any(path => FileUtility.IsEqualFileName(path, file))) ? [] : files;
    }

    // A linked file lies in a folder that is not the project's, and an unavailable project cannot take a file.
    public bool CanDropFiles(ProjectBrowserNodeContext node)
    {
        return node.Kind switch
        {
            ProjectBrowserNodeKind.Project => node.State.HasFlag(ProjectBrowserNodeState.LoadedProject),
            ProjectBrowserNodeKind.Folder or ProjectBrowserNodeKind.GhostFolder or ProjectBrowserNodeKind.WorkspaceFolder
                or ProjectBrowserNodeKind.File or ProjectBrowserNodeKind.GhostFile or ProjectBrowserNodeKind.MissingFile or ProjectBrowserNodeKind.WorkspaceFile => true,
            _ => false,
        };
    }

    public void DropFiles(ProjectBrowserNodeContext node, IReadOnlyList<string> paths)
    {
        if (GetDropDirectory(node) is not { } targetDirectory)
        {
            return;
        }

        ExecuteFileSystemAction(() =>
        {
            try
            {
                foreach (var folder in paths.Where(Directory.Exists))
                {
                    // Not into itself, and not where it is already.
                    if (!FileUtility.IsBaseDirectory(folder, targetDirectory) && !IsIn(folder, targetDirectory))
                    {
                        _explorerService.ImportExistingFolder(targetDirectory, folder);
                    }
                }
                _explorerService.CopyFilesInto(targetDirectory, paths.Where(File.Exists), fileName => Host?.ConfirmReplace(fileName) ?? false);
            }
            finally
            {
                Host?.RefreshSolutionTree();
            }
        }, "Failed to add existing file.");
    }

    private string? GetDropDirectory(ProjectBrowserNodeContext node)
    {
        var isFolder = node.Kind is ProjectBrowserNodeKind.Folder or ProjectBrowserNodeKind.GhostFolder or ProjectBrowserNodeKind.WorkspaceFolder;
        var directory = isFolder ? Path.TrimEndingDirectorySeparator(node.FullPath) : Path.GetDirectoryName(node.FullPath);
        return CanDropFiles(node) && !string.IsNullOrEmpty(directory) ? directory : null;
    }

    public ProjectBrowserDrop GetDropOfNodes(ProjectBrowserNodeContext target, IReadOnlyList<ProjectBrowserNodeContext> nodes, bool copy)
    {
        if (GetDropDirectory(target) is not { } directory || nodes.Count == 0 || !nodes.All(node => CanCutOrCopy(node)))
        {
            return ProjectBrowserDrop.None;
        }
        if (IsDropOnFile(target, nodes))
        {
            // A file that cannot go below the other one goes to its folder, except when it was dropped on itself or its own.
            var drop = GetDropOnFile(target, nodes[0], directory, copy);
            if (drop != ProjectBrowserDrop.None || IsOrHasFile(nodes[0], target.FullPath))
            {
                return drop;
            }
        }
        return nodes.Max(node => GetDropInFolder(directory, node, nodes.Count == 1, copy));
    }

    private static bool IsDropOnFile(ProjectBrowserNodeContext target, IReadOnlyList<ProjectBrowserNodeContext> nodes)
        => target.IsFileLike && nodes.Count == 1 && nodes[0].IsFileLike;

    private bool IsOrHasFile(ProjectBrowserNodeContext node, string path)
        => FileUtility.IsEqualFileName(path, node.FullPath) || _explorerService.GetDependentFiles(node.FullPath).Any(file => FileUtility.IsEqualFileName(file, path));

    /// <summary>A file dropped on another one can depend on it afterwards.</summary>
    private ProjectBrowserDrop GetDropOnFile(ProjectBrowserNodeContext target, ProjectBrowserNodeContext node, string directory, bool copy)
    {
        if (target.Kind is not (ProjectBrowserNodeKind.File or ProjectBrowserNodeKind.MissingFile) || node.Kind != ProjectBrowserNodeKind.File
            || IsOrHasFile(node, target.FullPath))
        {
            return ProjectBrowserDrop.None;
        }
        return copy && !IsIn(node.FullPath, directory) ? ProjectBrowserDrop.Copy : ProjectBrowserDrop.Move;
    }

    private ProjectBrowserDrop GetDropInFolder(string directory, ProjectBrowserNodeContext node, bool isAlone, bool copy)
    {
        var projectFile = SharpDevelopProjectBrowserService.FindProjectOfFolder(directory)?.FileName.ToString();
        if (node.Kind == ProjectBrowserNodeKind.LinkedFile)
        {
            return projectFile == null ? ProjectBrowserDrop.None
                : FileUtility.IsEqualFileName(projectFile, GetProjectFile(node)) ? ProjectBrowserDrop.Move : ProjectBrowserDrop.Copy;
        }
        if (IsIn(node.FullPath, directory))
        {
            // Back in its folder it does not depend on another file any more.
            return isAlone && node.Kind == ProjectBrowserNodeKind.File && _explorerService.HasParentFile(node.FullPath) ? ProjectBrowserDrop.Move : ProjectBrowserDrop.None;
        }
        if (IsFolder(node) && FileUtility.IsBaseDirectory(node.FullPath, directory))
        {
            return ProjectBrowserDrop.None;
        }
        return copy || projectFile != SharpDevelopProjectBrowserService.FindProjectOfFolder(node.FullPath)?.FileName.ToString() ? ProjectBrowserDrop.Copy : ProjectBrowserDrop.Move;
    }

    private static string? GetProjectFile(ProjectBrowserNodeContext node) => node.BoundProjectTree?.Root?.FilePath ?? node.ProjectPathHint;

    public void DropNodes(ProjectBrowserNodeContext target, IReadOnlyList<ProjectBrowserNodeContext> nodes, bool copy)
    {
        var drop = GetDropOfNodes(target, nodes, copy);
        if (drop == ProjectBrowserDrop.None || GetDropDirectory(target) is not { } directory)
        {
            return;
        }

        // A slip of the mouse must not make one file depend on another.
        var place = IsDropOnFile(target, nodes) && GetDropOnFile(target, nodes[0], directory, copy) != ProjectBrowserDrop.None
            ? Host?.AskDropOnFile(nodes[0].Name, target.Name) ?? ProjectBrowserFileDrop.Cancel
            : ProjectBrowserFileDrop.IntoFolder;
        if (place == ProjectBrowserFileDrop.Cancel)
        {
            return;
        }

        ExecuteFileSystemAction(() =>
        {
            try
            {
                if (place == ProjectBrowserFileDrop.BelowFile)
                {
                    DropOnFile(target, nodes[0].FullPath, directory, drop);
                    return;
                }

                var drops = nodes.ToLookup(node => node.Kind == ProjectBrowserNodeKind.LinkedFile ? ProjectBrowserDrop.None : GetDropInFolder(directory, node, nodes.Count == 1, copy),
                    node => (Path: node.FullPath, IsDirectory: IsFolder(node)));
                foreach (var link in nodes.Where(node => node.Kind == ProjectBrowserNodeKind.LinkedFile))
                {
                    _explorerService.LinkInto(directory, link.FullPath, GetProjectFile(link));
                }
                CopyInto(directory, drops[ProjectBrowserDrop.Copy].ToArray());
                foreach (var file in drops[ProjectBrowserDrop.Move].Where(item => IsIn(item.Path, directory)))
                {
                    _explorerService.SetParentFile(file.Path, null);
                }
                MoveInto(directory, drops[ProjectBrowserDrop.Move]);
            }
            finally
            {
                Host?.RefreshSolutionTree();
            }
        }, "Failed to paste item.");
    }

    private void DropOnFile(ProjectBrowserNodeContext target, string path, string directory, ProjectBrowserDrop drop)
    {
        // One of the same name as the file it is dropped on cannot replace that and depend on it.
        if (drop == ProjectBrowserDrop.Move && !IsIn(path, directory)
            && !string.Equals(Path.GetFileName(path), Path.GetFileName(target.FullPath), StringComparison.OrdinalIgnoreCase) && !MakeRoom(directory, path))
        {
            return;
        }
        var newPath = IsIn(path, directory) ? path
            : drop == ProjectBrowserDrop.Move ? _explorerService.MoveInto(directory, path, isDirectory: false)
            : _explorerService.ImportExistingFiles(directory, [path]).FirstOrDefault();
        if (newPath != null)
        {
            _explorerService.SetParentFile(newPath, Path.GetFileName(target.FullPath));
        }
    }

    public IReadOnlyList<ProjectBrowserNodeContext> SelectedNodes => Host?.SelectedNodes ?? [];

    public IEnumerable<string> GetActions(IReadOnlyList<ProjectBrowserNodeContext> nodes)
    {
        if (nodes.All(node => node.IsFileNode && node.Kind != ProjectBrowserNodeKind.MissingFile))
            yield return "open";
        if (nodes.All(node => CanCutOrCopy(node)))
        {
            yield return "cut";
            yield return "copy";
        }
        // A project is not deleted together with other things: that takes its whole folder and has a question of its own.
        if (nodes.All(IsFileOrFolderOnDisk))
            yield return "delete";
        if (nodes.All(node => node.Kind is ProjectBrowserNodeKind.File or ProjectBrowserNodeKind.LinkedFile))
            yield return "exclude-from-project";
        if (nodes.All(node => node.Kind is ProjectBrowserNodeKind.File or ProjectBrowserNodeKind.LinkedFile or ProjectBrowserNodeKind.MissingFile or ProjectBrowserNodeKind.Folder))
            yield return "remove-from-project";
        if (nodes.All(node => node.Kind is ProjectBrowserNodeKind.Project or ProjectBrowserNodeKind.SolutionItem))
            yield return "remove-from-solution";
        if (nodes.All(node => node.Kind is ProjectBrowserNodeKind.Reference or ProjectBrowserNodeKind.ProjectReference or ProjectBrowserNodeKind.PackageReference))
            yield return "remove-reference";
        // An add-in's node has the folder of its assembly as its path, a member that of its file.
        if (nodes.All(node => node.Kind is not (ProjectBrowserNodeKind.ReadOnlyNode or ProjectBrowserNodeKind.SourceMember) && Path.IsPathFullyQualified(node.FullPath ?? string.Empty)))
            yield return "copy-path";
        if (nodes.Count == 2 && nodes.All(node => node.Kind == ProjectBrowserNodeKind.ReadOnlyProject))
            yield return "compare";
    }

    /// <summary>The nodes without those inside a folder that is among them too: what happens to the folder happens to them.</summary>
    internal static IReadOnlyList<ProjectBrowserNodeContext> WithoutContentsOfFolders(IReadOnlyList<ProjectBrowserNodeContext> nodes)
    {
        var folders = nodes.Where(node => node.Kind is ProjectBrowserNodeKind.Folder or ProjectBrowserNodeKind.WorkspaceFolder)
            .Select(node => Path.TrimEndingDirectorySeparator(node.FullPath) + Path.DirectorySeparatorChar).ToArray();
        return nodes.Where(node => !folders.Any(folder => node.FullPath.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
                && node.FullPath.Length > folder.Length))
            .DistinctBy(node => node.FullPath, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public void Open(IReadOnlyList<ProjectBrowserNodeContext> nodes)
    {
        OpenAllAsync().FireAndForget();

        async Task OpenAllAsync()
        {
            foreach (var node in nodes)
            {
                // A file of a project to read may not be written yet.
                if (node.Kind == ProjectBrowserNodeKind.ReadOnlyFile && !File.Exists(node.FullPath))
                {
                    try
                    {
                        await ReadOnlyProjects.EnsureFileAsync(node.FullPath, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return; // the project was closed
                    }
                    catch (Exception ex)
                    {
                        ServiceSingleton.GetRequiredService<IMessageService>().ShowException(ex, node.Name);
                        return;
                    }
                }
                await SD.MainThread.InvokeAsync(() => Host?.OpenFileInWorkbench(node.FullPath));
            }
        }
    }

    public void Delete(IReadOnlyList<ProjectBrowserNodeContext> nodes)
    {
        var targets = WithoutContentsOfFolders(nodes);
        if (!targets.All(IsFileOrFolderOnDisk)
            || Host is not null && !(targets.Count == 1 ? ConfirmDelete(targets[0])
                : Host.ConfirmDelete(targets.Count, targets.SelectMany(node => GetDependentFiles(node).Prepend(Path.TrimEndingDirectorySeparator(node.FullPath)))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Select(path => Path.GetFileName(path)).ToArray())))
        {
            return;
        }

        ExecuteFileSystemAction(() =>
        {
            try
            {
                foreach (var target in targets)
                {
                    _explorerService.DeleteItem(target.FullPath, target.Kind == ProjectBrowserNodeKind.Folder, file => Host?.CloseViewsForPath(file));
                }
            }
            finally
            {
                Host?.RefreshSolutionTree();
            }
        }, "Failed to delete item.");
    }

    public void Cut(IReadOnlyList<ProjectBrowserNodeContext> nodes)
    {
        if (nodes.All(node => CanCutOrCopy(node)))
        {
            SetClipboard(WithoutContentsOfFolders(nodes), isCut: true);
        }
    }

    public void Copy(IReadOnlyList<ProjectBrowserNodeContext> nodes)
    {
        if (nodes.All(node => CanCutOrCopy(node)))
        {
            SetClipboard(WithoutContentsOfFolders(nodes), isCut: false);
        }
    }

    public void CopyPath(IReadOnlyList<ProjectBrowserNodeContext> nodes)
        => CopyTextToClipboard(string.Join(Environment.NewLine, nodes.Select(node => node.FullPath)));

    private ProjectBrowserNodeContext? ResolveNode(ProjectBrowserNodeContext? node)
    {
        return node ?? Host?.SelectedNode;
    }

    /// <summary>Where a new file goes: beside the open file of a project when the key was pressed there, else where the selected node is.</summary>
    private string DirectoryForNewFiles(ProjectBrowserNodeContext? node)
    {
        if (node is null && Host?.HasKeyboardFocus != true
            && SD.Workbench.ActiveViewContent?.PrimaryFileName is { } file
            && SD.ProjectService.FindProjectContainingFile(file) is { } project)
        {
            // A linked file is somewhere else.
            return FileUtility.IsBaseDirectory(project.Directory.ToString(), file.ToString())
                ? file.GetParentDirectory().ToString() : project.Directory.ToString();
        }
        return ResolveTargetDirectoryForCreate(ResolveNode(node));
    }

    private string ResolveTargetDirectoryForCreate(ProjectBrowserNodeContext? selected)
    {
        if (selected is null)
        {
            // Not the current directory: that is where the IDE was started, such as / on a Mac.
            return ServiceSingleton.GetRequiredService<IProjectService>().CurrentSolution?.Directory.ToString()
                ?? ICSharpCode.SharpDevelop.Gui.OptionPanels.ProjectAndSolutionOptions.DefaultProjectCreationPath;
        }

        if (selected.IsFileLike || selected.Kind == ProjectBrowserNodeKind.Project)
        {
            return Path.GetDirectoryName(selected.FullPath) ?? Directory.GetCurrentDirectory();
        }

        if (selected.Kind == ProjectBrowserNodeKind.Solution)
        {
            return Path.GetDirectoryName(selected.FullPath) ?? Directory.GetCurrentDirectory();
        }

        // Solution folders are virtual and a solution item's file may live anywhere; new content
        // for either belongs beside the solution file.
        if (selected.Kind is ProjectBrowserNodeKind.SolutionFolder or ProjectBrowserNodeKind.SolutionItem)
        {
            return SD.ProjectService.CurrentSolution?.Directory.ToString() ?? Directory.GetCurrentDirectory();
        }

        return selected.FullPath;
    }

    private static void ExecuteFileSystemAction(Action action, string failureMessage)
    {
        try
        {
            action();
        }
        catch (OperationCanceledException)
        {
            // The user said no.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ServiceSingleton.GetRequiredService<IMessageService>().ShowHandledException(ex, failureMessage);
        }
        catch (Exception ex)
        {
            ServiceSingleton.GetRequiredService<IMessageService>().ShowException(ex, failureMessage);
        }
    }

    /// <summary>
    /// The removed project's file watchers end on a background thread, and until then Windows keeps their folder: its contents go,
    /// the folder itself does not. So it tries again for a moment before it reports the failure.
    /// </summary>
    private static void DeleteDirectoryOnceReleased(string directory)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                RecycleBin.Delete(directory, isDirectory: true);
                return;
            }
            catch (DirectoryNotFoundException) when (attempt > 1)
            {
                return;
            }
            catch (IOException) when (attempt < 20 && OperatingSystem.IsWindows())
            {
                Thread.Sleep(100);
            }
        }
    }

    /// <summary>What Rename and Delete work on: a project's file or folder, or a file of the Folder View.</summary>
    private static bool IsFileOrFolderOnDisk(ProjectBrowserNodeContext node)
    {
        return !IsVirtualProjectFile(node)
            && (node.IsFileLike || node.Kind is ProjectBrowserNodeKind.Folder or ProjectBrowserNodeKind.WorkspaceFile);
    }

    private static bool IsVirtualProjectFile(ProjectBrowserNodeContext node)
    {
        return node.Kind is ProjectBrowserNodeKind.MissingFile or ProjectBrowserNodeKind.GhostFile;
    }
}
