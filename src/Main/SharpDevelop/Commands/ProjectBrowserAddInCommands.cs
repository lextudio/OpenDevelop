#nullable enable
// Project Browser commands (see doc/technotes/solution-explorer.md). Every command here maps 1:1
// onto IProjectBrowserController, which OpenDevelop implements natively.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Services;
using ICSharpCode.SharpDevelop.Workbench;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Commands;

internal abstract class ProjectBrowserCommandBase : MainThreadCommand
{
    protected sealed override void Run(IClientContext context)
    {
        object? caller = SDExtensibilityHost.CallerOf(context);
        // From a key or another menu the command is for what is selected, which may be several nodes too.
        var nodes = (caller as ProjectBrowserSelectionContext)?.Nodes
            ?? (caller is not ProjectBrowserNodeContext && SeveralAction is not null && Controller.SelectedNodes is { Count: > 1 } selected ? selected : null);
        if (nodes is null)
            Run(caller as ProjectBrowserNodeContext);
        else if (Controller.GetActions(nodes).Contains(SeveralAction))
            Run(nodes);
    }

    /// <summary>What the command does with several nodes, a name <see cref="IProjectBrowserController.GetActions"/> gives; null when it takes only one.</summary>
    protected virtual string? SeveralAction => null;

    /// <summary>The command's place in the menu of several nodes, where it is shown while it works on all of them.</summary>
    protected CommandPlacement ForSeveral(ushort priority)
        => ShellPlacements.ProjectBrowserContextMenuSeveralNodes.WithPriority(priority).WithVisibleWhen(ShellContextKey.Has(ShellContextKey.OwnerActions, SeveralAction!));

    protected virtual void Run(IReadOnlyList<ProjectBrowserNodeContext> nodes)
    {
    }

    /// <param name="node">The node whose menu ran the command; null from another menu, when the selected node counts.</param>
    protected abstract void Run(ProjectBrowserNodeContext? node);

    protected IProjectBrowserController Controller => ServiceSingleton.GetRequiredService<IProjectBrowserController>();

    protected static IProject? ResolveOwnerProject(ProjectBrowserNodeContext? node)
    {
        if (node is null)
        {
            return null;
        }

        var solution = SD.ProjectService.CurrentSolution;
        if (solution is null || solution.Projects is null)
        {
            return null;
        }

        if (node.ProjectPathHint is string hintedPath
            && !string.IsNullOrWhiteSpace(hintedPath))
        {
            try
            {
                var normalizedHint = Path.GetFullPath(hintedPath);
                var byHint = solution.Projects.FirstOrDefault(project =>
                    string.Equals(Path.GetFullPath(project.FileName.ToString()), normalizedHint, StringComparison.OrdinalIgnoreCase));
                if (byHint is not null)
                {
                    return byHint;
                }
            }
            catch
            {
                // Ignore path normalization failures and continue with other resolution paths.
            }
        }

        if (node.BoundProjectTree?.Root?.FilePath is string rootPath
            && !string.IsNullOrWhiteSpace(rootPath))
        {
            try
            {
                var normalizedRootPath = Path.GetFullPath(rootPath);
                var byTreeRootPath = solution.Projects.FirstOrDefault(project =>
                    string.Equals(Path.GetFullPath(project.FileName.ToString()), normalizedRootPath, StringComparison.OrdinalIgnoreCase));
                if (byTreeRootPath is not null)
                {
                    return byTreeRootPath;
                }
            }
            catch
            {
                // Ignore path normalization failures and continue with other resolution paths.
            }
        }

        if (!string.IsNullOrWhiteSpace(node.FullPath))
        {
            try
            {
                var normalizedNodePath = Path.GetFullPath(node.FullPath);
                var byPath = solution.Projects.FirstOrDefault(project =>
                    string.Equals(Path.GetFullPath(project.FileName.ToString()), normalizedNodePath, StringComparison.OrdinalIgnoreCase));
                if (byPath is not null)
                {
                    return byPath;
                }

                if ((node.IsFileLike || node.Kind == ProjectBrowserNodeKind.Folder)
                    && File.Exists(normalizedNodePath))
                {
                    var byContainingFile = SD.ProjectService.FindProjectContainingFile(FileName.Create(normalizedNodePath));
                    if (byContainingFile is not null)
                    {
                        return byContainingFile;
                    }
                }
            }
            catch
            {
                // Ignore path normalization failures and continue with other resolution paths.
            }
        }

        if (node.Kind == ProjectBrowserNodeKind.Project)
        {
            var byName = solution.Projects.FirstOrDefault(project =>
                string.Equals(project.Name, node.Name, StringComparison.OrdinalIgnoreCase));
            if (byName is not null)
            {
                return byName;
            }
        }

        return null;
    }
}

[Contribution]
internal sealed class RefreshProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.Refresh}") {
        Placements = [
            CommandPlacement.KnownPlacements.SolutionExplorerSolutionContextMenu.WithInsertPosition(insertBefore: "Add").WithPriority(1010),
            CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu.WithInsertPosition(insertAfter: "Separator1").WithPriority(1030),
        ],
        ItemId = "Refresh",
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.Refresh();
}

[Contribution]
internal sealed class CollapseAllProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectComponent.ContextMenu.CollapseAll}") {
        Placements = [
            CommandPlacement.KnownPlacements.SolutionExplorerSolutionContextMenu.WithInsertPosition(insertAfter: "AddSeparator").WithPriority(50),
            ShellPlacements.ProjectBrowserContextMenuSolutionFolderNode.WithInsertPosition(insertBefore: "Add").WithPriority(10),
            CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu.WithInsertPosition(insertBefore: "EditProjectFile", insertAfter: "AddSeparator").WithPriority(30),
            CommandPlacement.KnownPlacements.SolutionExplorerFolderContextMenu.WithInsertPosition(insertBefore: "OpenItems", insertAfter: "AddSeparator").WithPriority(20).WithVisibleWhen(!ShellContextKey.Has(ShellContextKey.OwnerState, "Missing")),
        ],
        ItemId = "CollapseAll",
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.CollapseAll();
}

[Contribution]
internal sealed class OpenProjectBrowserItemCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:Gui.ProjectBrowser.Open}") {
        Placements = [
            ShellPlacements.ProjectBrowserContextMenuCommonOpen.WithPriority(1010).WithVisibleWhen(!ShellContextKey.Has(ShellContextKey.OwnerState, "Folder")), // a folder opens in its row
            ShellPlacements.ProjectBrowserContextMenuSolutionItemNode.WithPriority(1010),
            ForSeveral(10),
        ],
        ItemId = "Open",
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.Open(node);

    protected override string SeveralAction => "open";

    protected override void Run(IReadOnlyList<ProjectBrowserNodeContext> nodes) => Controller.Open(nodes);
}

[Contribution]
internal sealed class NewFolderProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.NewFolder}") {
        Placements = [ShellPlacements.ProjectBrowserContextMenuCommonAdd.WithPriority(1060)],
        ItemId = "NewFolder",
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.CreateFolder(node);
}

[Contribution]
internal sealed class NewFileProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.NewFile}") {
        Placements = [ShellPlacements.ProjectBrowserContextMenuCommonAdd.WithPriority(1070)],
        ItemId = "NewFile",
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.CreateFile(node);
}

[Contribution]
internal sealed class NewItemProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.NewItem}") {
        Placements = [ShellPlacements.ProjectBrowserContextMenuCommonAdd.WithPriority(1050)],
        ItemId = "NewItem",
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.AddNewItem(node);
}

[Contribution]
internal sealed class NewProjectProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.NewProject}") {
        Placements = [
            ShellPlacements.ProjectBrowserContextMenuCommonAdd.WithPriority(1010).WithVisibleWhen(!ShellContextKey.Has(ShellContextKey.OwnerState, "InFolderView")),
            ShellPlacements.ProjectBrowserContextMenuSolutionFolderNodeAdd.WithPriority(1010),
        ],
        ItemId = "NewProject",
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.AddNewProject(node);
}

[Contribution]
internal sealed class AddExistingFileProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.AddExistingFile}") {
        Placements = [ShellPlacements.ProjectBrowserContextMenuCommonAdd.WithPriority(1080)],
        ItemId = "ExistingFile",
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.AddExistingFile(node);
}

[Contribution]
internal sealed class AddExistingFolderProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.AddExistingFolder}") {
        Placements = [ShellPlacements.ProjectBrowserContextMenuCommonAdd.WithPriority(1090)],
        ItemId = "ExistingFolder",
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.AddExistingFolder(node);
}

[Contribution]
internal sealed class RenameProjectBrowserItemCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.Rename}") {
        Placements = [
            CommandPlacement.KnownPlacements.SolutionExplorerSolutionContextMenu.WithInsertPosition(insertBefore: "PropertiesSeparator").WithPriority(70),
            ShellPlacements.ProjectBrowserContextMenuCommonEditBase.WithInsertPosition(insertAfter: "EditSeparator").WithPriority(1050)
                .WithVisibleWhen(ShellContextKey.Has(ShellContextKey.OwnerState, "Renameable")),
            ShellPlacements.ProjectBrowserContextMenuSolutionFolderNode.WithInsertPosition(insertAfter: "Separator1").WithPriority(1030),
        ],
        ItemId = "Rename",
        Shortcut = new CommandShortcut(ModifierKey.None, "F2"),
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.Rename(node);
}

[Contribution]
internal sealed class DeleteProjectBrowserItemCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.Delete}") {
        Placements = [
            ShellPlacements.ProjectBrowserContextMenuCommonEditBase.WithPriority(1060)
                .WithVisibleWhen(ShellContextKey.Has(ShellContextKey.OwnerState, "Deletable")),
            ForSeveral(50),
        ],
        ItemId = "Delete",
        Shortcut = new CommandShortcut(ModifierKey.None, "Delete"),
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.Delete(node);

    protected override string SeveralAction => "delete";

    protected override void Run(IReadOnlyList<ProjectBrowserNodeContext> nodes) => Controller.Delete(nodes);
}

[Contribution]
internal sealed class RemoveFromProjectProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.RemoveFromProject}") {
        // A file of the Folder View belongs to no project.
        Placements = [
            ShellPlacements.ProjectBrowserContextMenuCommonEdit.WithInsertPosition(insertAfter: "EditItems").WithPriority(1020)
                .WithVisibleWhen(ShellContextKey.Has(ShellContextKey.OwnerState, "RemovableFromSolution")),
            ForSeveral(60),
        ],
        ItemId = "RemoveFromProject",
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.RemoveFromProject(node);

    protected override string SeveralAction => "remove-from-project";

    protected override void Run(IReadOnlyList<ProjectBrowserNodeContext> nodes)
    {
        foreach (var node in ProjectBrowserControllerBase.WithoutContentsOfFolders(nodes))
            Controller.RemoveFromProject(node);
    }
}

[Contribution]
internal sealed class ToggleShowUnloadedProjectsProjectBrowserCommand : MainThreadCommand
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.ShowUnloadedProjects}") {
        Placements = [CommandPlacement.KnownPlacements.SolutionExplorerSolutionContextMenu.WithInsertPosition(insertAfter: "SaveSolutionAsFilter").WithPriority(1090)],
        ItemId = "ShowUnloadedProjects",
        VisibleWhen = ShellContextKey.Has(ShellContextKey.OwnerState, "FilteredSolution"),
    };

    protected override void Run(IClientContext context)
    {
        var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<ProjectBrowserViewModel>();
        viewModel.ShowUnloadedProjects = !viewModel.ShowUnloadedProjects;
    }
}

[Contribution]
internal sealed class UnloadProjectsInFolderProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.UnloadProjects}") {
        Placements = [ShellPlacements.ProjectBrowserContextMenuSolutionFolderNode.WithInsertPosition(insertAfter: "Separator2").WithPriority(1060)],
        ItemId = "UnloadProjects",
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.UnloadProjectsInFolder(node);
}

[Contribution]
internal sealed class ReloadProjectsInFolderProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.ReloadProjects}") {
        Placements = [ShellPlacements.ProjectBrowserContextMenuSolutionFolderNode.WithPriority(1070)],
        ItemId = "ReloadProjects",
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.ReloadProjectsInFolder(node);
}

[Contribution]
internal sealed class RemoveReferenceProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.Remove}") {
        Placements = [
            ShellPlacements.ProjectBrowserContextMenuReferenceNode.WithInsertPosition(insertAfter: "Separator0").WithPriority(1030),
            CommandPlacement.KnownPlacements.SolutionExplorerPackageReferenceContextMenu.WithPriority(1010),
            ForSeveral(80),
        ],
        ItemId = "RemoveReference",
        EnabledWhen = ShellContextKey.Has(ShellContextKey.OwnerState, "RemovableReference"),
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.RemoveReference(node);

    protected override string SeveralAction => "remove-reference";

    protected override void Run(IReadOnlyList<ProjectBrowserNodeContext> nodes)
    {
        foreach (var node in nodes)
            Controller.RemoveReference(node);
    }
}

[Contribution]
internal sealed class OpenProjectReferenceProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:Gui.ProjectBrowser.Open}") {
        Placements = [ShellPlacements.ProjectBrowserContextMenuReferenceNode.WithInsertPosition(insertBefore: "Separator0").WithPriority(1010)],
        ItemId = "OpenProjectReference",
        EnabledWhen = ShellContextKey.Has(ShellContextKey.OwnerState, "OpenReference"),
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.OpenProjectReference(node);
}

[Contribution]
internal sealed class IncludeInProjectProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.IncludeInProject}") {
        Placements = [ShellPlacements.ProjectBrowserContextMenuCommonMembership.WithPriority(1010)],
        ItemId = "IncludeInProject",
        EnabledWhen = ShellContextKey.Has(ShellContextKey.OwnerState, "IncludeInProject"),
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.IncludeInProject(node);
}

[Contribution]
internal sealed class ExcludeFromProjectProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.ExcludeFromProject}") {
        Placements = [
            ShellPlacements.ProjectBrowserContextMenuCommonMembership.WithPriority(1020),
            ForSeveral(20),
        ],
        ItemId = "ExcludeFromProject",
        EnabledWhen = ShellContextKey.Has(ShellContextKey.OwnerState, "ExcludeFromProject"),
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.ExcludeFromProject(node);

    protected override string SeveralAction => "exclude-from-project";

    protected override void Run(IReadOnlyList<ProjectBrowserNodeContext> nodes)
    {
        foreach (var node in nodes)
            Controller.ExcludeFromProject(node);
    }
}

[Contribution]
internal sealed class OpenWithProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:Gui.ProjectBrowser.OpenWith}") {
        Placements = [
            ShellPlacements.ProjectBrowserContextMenuCommonOpen.WithPriority(1020),
            ShellPlacements.ProjectBrowserContextMenuSolutionItemNode.WithPriority(1020),
        ],
        ItemId = "OpenWith",
        EnabledWhen = ActivationConstraint.ClientContext(ShellContextKey.IsWindows, "^true$"),
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.OpenWith(node);
}

[Contribution]
internal sealed class CopyPathProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.CopyPath}") {
        Placements = [
            ShellPlacements.ProjectBrowserContextMenuCommonEdit.WithPriority(1030),
            ShellPlacements.ProjectBrowserContextMenuCommonEditProject.WithPriority(1030),
            CommandPlacement.KnownPlacements.SolutionExplorerSolutionContextMenu.WithInsertPosition(insertAfter: "Separator1").WithPriority(1040),
            ShellPlacements.ProjectBrowserContextMenuSolutionItemNode.WithInsertPosition(insertAfter: "Separator1").WithPriority(1060),
            ShellPlacements.ProjectBrowserContextMenuReferenceNode.WithPriority(1040),
            ForSeveral(90),
        ],
        ItemId = "CopyPath",
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.CopyPath(node);

    protected override string SeveralAction => "copy-path";

    protected override void Run(IReadOnlyList<ProjectBrowserNodeContext> nodes) => Controller.CopyPath(nodes);
}

[Contribution]
internal sealed class OpenFolderProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.OpenFolder}") {
        Placements = [
            ShellPlacements.ProjectBrowserContextMenuCommonOpen.WithPriority(1030).WithVisibleWhen(!ShellContextKey.Has(ShellContextKey.OwnerState, "Project")),
            CommandPlacement.KnownPlacements.SolutionExplorerSolutionContextMenu.WithPriority(1050),
            ShellPlacements.ProjectBrowserContextMenuSolutionItemNode.WithPriority(1030),
        ],
        ItemId = "OpenFolder",
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.OpenFolder(node);
}

[Contribution]
internal sealed class OpenTerminalProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.OpenInTerminal}") {
        Placements = [
            ShellPlacements.ProjectBrowserContextMenuCommonOpen.WithPriority(1040),
            CommandPlacement.KnownPlacements.SolutionExplorerSolutionContextMenu.WithInsertPosition(insertBefore: "Separator2").WithPriority(1060),
            ShellPlacements.ProjectBrowserContextMenuSolutionItemNode.WithInsertPosition(insertBefore: "Separator1").WithPriority(1040),
        ],
        ItemId = "OpenTerminal",
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.OpenTerminal(node);
}

[Contribution]
internal sealed class AddReferenceProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.AddReference}") {
        Placements = [
            CommandPlacement.KnownPlacements.ProjectMenu.WithInsertPosition(insertBefore: "AddSeparator", insertAfter: "ProjectAddMenu").WithPriority(20),
            CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu.WithInsertPosition(insertBefore: "ProjectOptions", insertAfter: "Add").WithPriority(1060),
        ],
        ItemId = "AddReference",
        VisibleWhen = ShellExtension.ProjectHasProgram,
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.AddReference(node);
}

[Contribution]
internal sealed class RunProjectProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectComponent.ContextMenu.RunProject}") {
        Placements = [ShellPlacements.ProjectBrowserContextMenuProjectActions.WithInsertPosition(insertAfter: "OpenProjectOutputFolder").WithPriority(30)],
        ItemId = "Run",
        VisibleWhen = ShellExtension.ProjectHasProgram,
        Icon = "Icons.16x16.RunProgramIcon",
        EnabledWhen = !ShellExtension.IsDebugging & !ShellExtension.IsProcessRunning,
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.RunProject(node, withDebugging: true);
}

[Contribution]
internal sealed class RunProjectWithoutDebuggerProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectComponent.ContextMenu.RunProjectWithoutDebugger}") {
        Placements = [ShellPlacements.ProjectBrowserContextMenuProjectActions.WithPriority(40)],
        ItemId = "RunWithoutDebugger",
        VisibleWhen = ShellExtension.ProjectHasProgram,
        Icon = "Icons.16x16.Debug.StartWithoutDebugging",
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.RunProject(node, withDebugging: false);
}

[Contribution]
internal sealed class AddExistingProjectProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.ExistingProject}") {
        Placements = [
            ShellPlacements.ProjectBrowserContextMenuCommonAdd.WithPriority(1020).WithVisibleWhen(ShellContextKey.Has(ShellContextKey.OwnerState, "Solution")),
            ShellPlacements.ProjectBrowserContextMenuSolutionFolderNodeAdd.WithPriority(1020),
        ],
        ItemId = "ExistingProject",
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.AddExistingProject(node);
}

[Contribution]
internal sealed class NewSolutionFolderProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.NewSolutionFolder}") {
        Placements = [
            ShellPlacements.ProjectBrowserContextMenuCommonAdd.WithPriority(1030).WithVisibleWhen(ShellContextKey.Has(ShellContextKey.OwnerState, "Solution")),
            ShellPlacements.ProjectBrowserContextMenuSolutionFolderNodeAdd.WithPriority(1030),
        ],
        ItemId = "NewSolutionFolder",
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.NewSolutionFolder(node);
}

[Contribution]
internal sealed class AddSolutionItemsProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.ExistingItem}") {
        Placements = [
            ShellPlacements.ProjectBrowserContextMenuCommonAdd.WithPriority(1040).WithVisibleWhen(ShellContextKey.Has(ShellContextKey.OwnerState, "Solution")),
            ShellPlacements.ProjectBrowserContextMenuSolutionFolderNodeAdd.WithPriority(1040),
        ],
        ItemId = "AddSolutionItems",
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.AddSolutionItems(node);
}

[Contribution]
internal sealed class RunCustomToolProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.RunCustomTool}") {
        Placements = [CommandPlacement.KnownPlacements.SolutionExplorerFileContextMenu.WithInsertPosition(insertBefore: "Separator2", insertAfter: "MembershipItems").WithPriority(1050)],
        ItemId = "RunCustomTool",
        EnabledWhen = ShellContextKey.Has(ShellContextKey.OwnerActions, "custom-tool"),
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.RunCustomTool(node);
}

[Contribution]
internal sealed class SetStartupProjectProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectComponent.ContextMenu.SetAsStartupProject}") {
        Placements = [ShellPlacements.ProjectBrowserContextMenuProjectActions.WithPriority(50)],
        ItemId = "SetAsStartupProject",
        VisibleWhen = ShellExtension.ProjectHasProgram,
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.SetStartupProject(node);
}

[Contribution]
internal sealed class ConfigureStartupProjectsCommand : MainThreadCommand
{
    public override CommandConfiguration CommandConfiguration => new("${res:Dialog.StartupProjects.Command}") {
        Placements = [CommandPlacement.KnownPlacements.SolutionExplorerSolutionContextMenu.WithInsertPosition(insertBefore: "AddSeparator", insertAfter: "CombineBuildGroupSeparator").WithPriority(20)],
        ItemId = "ConfigureStartupProjects",
        EnabledWhen = ShellExtension.SolutionOpen,
    };

    protected override void Run(IClientContext context)
    {
        if (SD.ProjectService.CurrentSolution is { } solution)
            new StartupProjectsDialog(solution).ShowDialog();
    }
}

[Contribution]
internal sealed class CutProjectBrowserItemCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.Cut}") {
        Placements = [
            ShellPlacements.ProjectBrowserContextMenuCommonEditBase.WithPriority(1010),
            ForSeveral(30),
        ],
        ItemId = "Cut",
        Shortcut = new CommandShortcut(ModifierKey.Control, "X"),
        EnabledWhen = ShellContextKey.Has(ShellContextKey.OwnerActions, "cut"),
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.Cut(node);

    protected override string SeveralAction => "cut";

    protected override void Run(IReadOnlyList<ProjectBrowserNodeContext> nodes) => Controller.Cut(nodes);
}

[Contribution]
internal sealed class CopyProjectBrowserItemCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.Copy}") {
        Placements = [
            ShellPlacements.ProjectBrowserContextMenuCommonEditBase.WithPriority(1020),
            ForSeveral(40),
        ],
        ItemId = "Copy",
        Shortcut = new CommandShortcut(ModifierKey.Control, "C"),
        EnabledWhen = ShellContextKey.Has(ShellContextKey.OwnerActions, "copy"),
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.Copy(node);

    protected override string SeveralAction => "copy";

    protected override void Run(IReadOnlyList<ProjectBrowserNodeContext> nodes) => Controller.Copy(nodes);
}

[Contribution]
internal sealed class PasteProjectBrowserItemCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.Paste}") {
        Placements = [
            CommandPlacement.KnownPlacements.SolutionExplorerSolutionContextMenu.WithPriority(60),
            ShellPlacements.ProjectBrowserContextMenuCommonEditBase.WithInsertPosition(insertBefore: "EditSeparator").WithPriority(1030),
        ],
        ItemId = "Paste",
        Shortcut = new CommandShortcut(ModifierKey.Control, "V"),
        EnabledWhen = ShellContextKey.Has(ShellContextKey.OwnerActions, "paste"),
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.Paste(node);
}

[Contribution]
internal sealed class ViewInBrowserProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.ViewInBrowser}") {
        Placements = [CommandPlacement.KnownPlacements.SolutionExplorerFileContextMenu.WithInsertPosition(insertBefore: "Separator1", insertAfter: "OpenItems").WithPriority(1020)],
        ItemId = "ViewInBrowser",
        Icon = "Icons.22x22.Browser",
        EnabledWhen = ShellContextKey.Has(ShellContextKey.OwnerActions, "browse"),
    };

    protected override void Run(ProjectBrowserNodeContext? node)
    {
        if (node is null)
        {
            return;
        }

        ShellOpener.Current.OpenFile(node.FullPath);
    }
}

/// <summary>For the files of an F# project, which are compiled in the order of the project.</summary>
[Contribution]
internal sealed class MoveUpProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:Global.MoveUp}") {
        Placements = [CommandPlacement.KnownPlacements.SolutionExplorerFileContextMenu.WithPriority(2000)],
        ItemId = "MoveUp",
        Icon = "Icons.16x16.MoveUp",
        VisibleWhen = ShellContextKey.Has(ShellContextKey.OwnerActions, "move-in-order"),
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.MoveInOrder(node, up: true);
}

[Contribution]
internal sealed class MoveDownProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:Global.MoveDown}") {
        Placements = [CommandPlacement.KnownPlacements.SolutionExplorerFileContextMenu.WithPriority(2010)],
        ItemId = "MoveDown",
        Icon = "Icons.16x16.MoveDown",
        VisibleWhen = ShellContextKey.Has(ShellContextKey.OwnerActions, "move-in-order"),
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.MoveInOrder(node, up: false);
}

/// <summary>Remove for a node that leaves the solution rather than a project.</summary>
[Contribution]
internal sealed class RemoveFromSolutionProjectBrowserCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.RemoveFromSolution}") {
        Placements = [
            ShellPlacements.ProjectBrowserContextMenuCommonEditProject.WithInsertPosition(insertAfter: "EditItems").WithPriority(1020),
            ShellPlacements.ProjectBrowserContextMenuSolutionFolderNode.WithInsertPosition(insertBefore: "Separator2").WithPriority(1040),
            ShellPlacements.ProjectBrowserContextMenuSolutionItemNode.WithPriority(1070),
            ForSeveral(70),
        ],
        ItemId = "RemoveFromSolution",
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.RemoveFromProject(node);

    protected override string SeveralAction => "remove-from-solution";

    protected override void Run(IReadOnlyList<ProjectBrowserNodeContext> nodes)
    {
        foreach (var node in nodes)
            Controller.RemoveFromProject(node);
    }
}

/// <summary>Remove for a project file that is not on disk.</summary>
[Contribution]
internal sealed class RemoveMissingProjectBrowserItemCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:Global.RemoveButtonText}") {
        Placements = [CommandPlacement.KnownPlacements.SolutionExplorerFileContextMenu.WithInsertPosition(insertBefore: "Add").WithPriority(10)],
        ItemId = "Remove",
        Icon = "Icons.16x16.DeleteIcon",
        VisibleWhen = ShellContextKey.Has(ShellContextKey.OwnerState, "Missing"),
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.RemoveFromProject(node);
}

/// <summary>File &gt; New &gt; Project: adds to the solution.</summary>
[Contribution]
internal sealed class NewProjectFileMenuCommand : ProjectBrowserCommandBase
{
    public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FileMenu.New.Project}") {
        Placements = [ShellPlacements.FileNew.WithPriority(10)],
        ItemId = "Project",
        Icon = "Icons.16x16.NewProjectIcon",
        EnabledWhen = ShellExtension.SolutionOpen,
    };

    protected override void Run(ProjectBrowserNodeContext? node) => Controller.AddNewProject(node);
}
