#nullable enable
// R6c (see doc/technotes/solution-explorer.md): builds the WPF-bindable node tree shown by
// ProjectBrowserPad, directly from SharpDevelop's native ISolution/IProject model. This is new
// code - it is deliberately simpler than the CPS MutableProjectTree bridge
// (SharpDevelopProjectTreeProvider): a flat file/folder tree is all the MVP tree view
// needs, and building it directly off IProject.Items avoids a second, redundant walk of the CPS tree.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using ICSharpCode.SharpDevelop.Project;
using Microsoft.VisualStudio.ProjectSystem;

namespace ICSharpCode.SharpDevelop.Services;

internal static class ProjectBrowserTreeBuilder
{
    internal static ProjectBrowserNodeModel BuildFolderTree(string root, Func<bool> cancelled)
    {
        var node = new ProjectBrowserNodeModel(Path.GetFileName(root), root, true,
            ProjectBrowserNodeKind.WorkspaceFolder, isExpanded: true);
        AddFolderContents(node, root, cancelled);
        SortChildren(node, cancelled);
        AddNpmScripts(node, root);
        return node;
    }

    /// <summary>The tree of a project to read, from its list of files: they need not exist yet.</summary>
    internal static ProjectBrowserNodeModel BuildReadOnlyTree(ReadOnlyProject project)
    {
        var root = new ProjectBrowserNodeModel(project.Name, project.Folder, true, ProjectBrowserNodeKind.ReadOnlyProject) {
            LoadChildrenAsync = node => ReadOnlyNodeLoader.LoadAsync(node, project)
        };
        var folders = new Dictionary<string, ProjectBrowserNodeModel>(StringComparer.OrdinalIgnoreCase) { [""] = root };
        foreach (var file in project.Files)
            FolderNode(Path.GetDirectoryName(file) ?? "").Children.Add(new ProjectBrowserNodeModel(Path.GetFileName(file),
                Path.Combine(project.Folder, file), false, ProjectBrowserNodeKind.ReadOnlyFile));
        SortChildren(root);
        return root;

        ProjectBrowserNodeModel FolderNode(string relative)
        {
            if (folders.TryGetValue(relative, out var node))
                return node;
            node = new ProjectBrowserNodeModel(Path.GetFileName(relative), Path.Combine(project.Folder, relative), true, ProjectBrowserNodeKind.ReadOnlyFolder);
            folders.Add(relative, node);
            FolderNode(Path.GetDirectoryName(relative) ?? "").Children.Add(node);
            return node;
        }
    }

    // Reading package.json only parses JSON, so the group is shown in Restricted Mode too; running a script is what
    // needs trust. It sits first, before the sorted folder contents.
    private static void AddNpmScripts(ProjectBrowserNodeModel parent, string root)
    {
        var project = NodeProject.Load(root);
        if (project?.PackageJsonPath == null || project.Scripts.Count == 0)
            return;
        var group = new ProjectBrowserNodeModel("npm scripts", project.PackageJsonPath, true,
            ProjectBrowserNodeKind.NpmScriptsFolder, isExpanded: false);
        foreach (var script in project.Scripts)
            group.Children.Add(new ProjectBrowserNodeModel(script.Name, project.PackageJsonPath, false, ProjectBrowserNodeKind.NpmScript));
        parent.Children.Insert(0, group);
    }

    private static void AddFolderContents(ProjectBrowserNodeModel parent, string directory, Func<bool> cancelled)
    {
        try {
            foreach (var path in Directory.EnumerateFileSystemEntries(directory)) {
                if (cancelled())
                    throw new OperationCanceledException();
                var attributes = File.GetAttributes(path);
                // Do not recurse through links: they may leave the workspace or form a cycle.
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    continue;
                bool isDirectory = (attributes & FileAttributes.Directory) != 0;
                var name = Path.GetFileName(path);
                if (isDirectory && FolderWorkspace.IsLeftOutOfFolderView(name))
                    continue;
                var child = new ProjectBrowserNodeModel(name, path, isDirectory,
                    isDirectory ? ProjectBrowserNodeKind.WorkspaceFolder : ProjectBrowserNodeKind.WorkspaceFile);
                if (isDirectory)
                    AddFolderContents(child, path, cancelled);
                parent.Children.Add(child);
            }
        } catch (IOException ex) {
            ICSharpCode.Core.LoggingService.Warn("Cannot enumerate workspace folder " + directory + ": " + ex.Message);
        } catch (UnauthorizedAccessException ex) {
            ICSharpCode.Core.LoggingService.Warn("Cannot enumerate workspace folder " + directory + ": " + ex.Message);
        }
    }

    public static ProjectBrowserNodeModel? BuildSolutionTree(ISolution? solution, bool showAllFiles, bool showUnloadedProjects = true, bool refreshGitStatus = true)
    {
        if (solution is null)
        {
            return null;
        }

        if (refreshGitStatus) {
            RefreshGitStatus(GetGitStatusRoots(solution));
        }

        var name = solution.Name;
        // Like Visual Studio's funnel glyph and filter name next to the solution node: a solution
        // opened from a .slnf says which filter it is.
        if (solution.FilterFileName != null) {
            name += " (" + Path.GetFileNameWithoutExtension(solution.FilterFileName.ToString()) + ")";
        }
        var root = new ProjectBrowserNodeModel(
            name,
            solution.FileName.ToString(),
            isDirectory: false,
            ProjectBrowserNodeKind.Solution,
            boundItem: solution,
            isExpanded: true);

        AddSolutionItems(root, solution, showAllFiles, showUnloadedProjects);
        return root;
    }

    // Mirrors the solution's own structure: solution folders (virtual, .sln/.slnx only) contain
    // projects, nested folders and solution items (loose files). Folders sort first, then projects
    // and files by name, as in Visual Studio.
    private static void AddSolutionItems(ProjectBrowserNodeModel parent, ISolutionFolder folder, bool showAllFiles, bool showUnloadedProjects)
    {
        var folders = new List<ProjectBrowserNodeModel>();
        var others = new List<ProjectBrowserNodeModel>();
        foreach (var item in folder.Items.CreateSnapshot())
        {
            switch (item)
            {
                case ISolutionFolder subFolder:
                    var folderNode = new ProjectBrowserNodeModel(
                        subFolder.Name,
                        string.Empty,
                        isDirectory: true,
                        ProjectBrowserNodeKind.SolutionFolder,
                        boundItem: subFolder,
                        isExpanded: true);
                    AddSolutionItems(folderNode, subFolder, showAllFiles, showUnloadedProjects);
                    folders.Add(folderNode);
                    break;
                case IProject project:
                    // A filtered solution hides the projects its filter left out, like VS's default;
                    // the Projects pad's Show Unloaded Projects toggle reveals them.
                    if (!showUnloadedProjects && project is UnloadedProject && folder.ParentSolution?.FilterFileName != null)
                        break;
                    others.Add(BuildProjectNode(project, showAllFiles));
                    break;
                case ISolutionFileItem file:
                    others.Add(new ProjectBrowserNodeModel(
                        Path.GetFileName(file.FileName.ToString()),
                        file.FileName.ToString(),
                        isDirectory: false,
                        ProjectBrowserNodeKind.SolutionItem,
                        boundItem: file));
                    break;
            }
        }

        foreach (var node in folders.OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
                     .Concat(others.OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase)))
        {
            parent.Children.Add(node);
        }
    }

    internal static string[] GetGitStatusRoots(ISolution solution)
    {
        return new[] { Path.GetDirectoryName(solution.FileName.ToString()) }
            .Concat(solution.Projects.CreateSnapshot().Select(project => Path.GetDirectoryName(project.FileName.ToString())))
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray()!;
    }

    internal static void RefreshGitStatus(IEnumerable<string> roots)
    {
        GitStatusService.ClearCache();
        foreach (var root in roots) {
            GitStatusService.Refresh(root);
        }
    }

    private static ProjectBrowserNodeModel BuildProjectNode(IProject project, bool showAllFiles)
    {
        // A project that failed to load (ErrorProject) or whose file is gone (MissingProject) has
        // no items and no CPS tree. Visual Studio keeps the node in Solution Explorer, captions it
        // "Name (unavailable)", dims it and puts the reason on the unavailable item; mirror that
        // instead of rendering it exactly like a loaded project.
        var unavailableReason = GetUnavailableReason(project);
        var projectNode = new ProjectBrowserNodeModel(
            unavailableReason == null
                ? project.Name
                : project.Name + " " + SD.ResourceService.GetString("ProjectBrowser.Unavailable"),
            project.FileName.ToString(),
            isDirectory: false,
            ProjectBrowserNodeKind.Project,
            boundItem: project as ISolutionItem,
            projectPathHint: project.FileName.ToString(),
            isExpanded: true,
            isUnavailable: unavailableReason != null,
            unavailableReason: unavailableReason);

        if (unavailableReason != null) {
            return projectNode;
        }

        var cpsTree = new SharpDevelopProjectTreeProvider(project).BuildTree();
        foreach (var child in cpsTree.Children)
        {
            var childNode = ConvertProjectTreeNode(child, project.FileName.ToString(), showAllFiles);
            if (childNode != null) {
                projectNode.Children.Add(childNode);
            }
        }

        AppendContributorNodes(projectNode, project.FileName.ToString());

        SortChildren(projectNode);
        return projectNode;
    }

    private static string? GetUnavailableReason(IProject project)
    {
        return project switch {
            UnloadedProject => SD.ResourceService.GetString("ProjectBrowser.ProjectUnloaded"),
            ErrorProject error => error.Exception.Message,
            MissingProject => SD.ResourceService.GetString("ICSharpCode.SharpDevelop.Commands.ProjectBrowser.ProjectFileNotFound"),
            _ => null
        };
    }

    // Addin-contributed virtual nodes (IProjectTreeContributor, e.g. the Stride addin's "Assets"
    // subtree backed by the project's .sdpkg - see <stride>/sources/tools/Stride.OpenDevelop.AddIn/stride-game-studio.md). Each
    // contributor runs guarded so a broken addin can never break the whole Solution Explorer.
    private static void AppendContributorNodes(ProjectBrowserNodeModel projectNode, string projectPath)
    {
        foreach (var contributor in ProjectTreeContributorRegistry.GetContributors())
        {
            try
            {
                if (!contributor.CanContribute(projectPath))
                    continue;
                foreach (var contribution in contributor.GetContributions(projectPath))
                {
                    var node = ConvertContribution(contribution, projectPath);
                    if (node != null) {
                        projectNode.Children.Add(node);
                    }
                }
            }
            catch (Exception ex)
            {
                ICSharpCode.Core.LoggingService.Warn("Project tree contributor failed for " + projectPath + ": " + ex);
            }
        }
    }

    private static ProjectBrowserNodeModel? ConvertContribution(ProjectBrowserContribution contribution, string projectPath)
    {
        if (string.IsNullOrWhiteSpace(contribution.Caption))
            return null;

        var kind = contribution.IsFolder ? ProjectBrowserNodeKind.Folder : ProjectBrowserNodeKind.File;
        var node = new ProjectBrowserNodeModel(
            contribution.Caption,
            contribution.FullPath ?? string.Empty,
            contribution.IsFolder,
            kind,
            boundItem: null,
            boundProjectTree: null,
            projectPathHint: projectPath,
            includeHint: null,
            isExpanded: false);

        foreach (var child in contribution.Children)
        {
            var childNode = ConvertContribution(child, projectPath);
            if (childNode != null) {
                node.Children.Add(childNode);
            }
        }

        SortChildren(node);
        return node;
    }
    
    private static ProjectBrowserNodeModel? ConvertProjectTreeNode(IProjectTree tree, string projectPath, bool showAllFiles)
    {
        if (!showAllFiles && tree.Flags.Contains(ProjectTreeFlags.Common.VisibleOnlyInShowAllFiles)) {
            return null;
        }
        
        var node = new ProjectBrowserNodeModel(
            tree.Caption,
            tree.FilePath ?? string.Empty,
            tree.IsFolder,
            GetNodeKind(tree),
            boundItem: null,
            boundProjectTree: tree,
            projectPathHint: projectPath,
            includeHint: GetIncludeHint(tree, projectPath),
            isExpanded: IsExpandedByDefault(tree));
        
        foreach (var child in tree.Children)
        {
            var childNode = ConvertProjectTreeNode(child, projectPath, showAllFiles);
            if (childNode != null) {
                node.Children.Add(childNode);
            }
        }
        
        SortChildren(node);
        return node;
    }
    
    // The resolver uses CPS's own FileSystemEntity/IncludeInProjectCandidate flags (not File.Exists
    // per node), so a ghost (ready-to-include) file is recognized as GhostFile rather than being
    // indistinguishable from a normal one (see doc/technotes/solution-explorer.md).
    private static ProjectBrowserNodeKind GetNodeKind(IProjectTree tree) =>
        ProjectBrowserTreeKindResolver.ResolveKind(tree);
    
    private static string? GetIncludeHint(IProjectTree tree, string projectPath)
    {
        if (string.IsNullOrWhiteSpace(tree.FilePath))
            return null;
        
        var projectDirectory = Path.GetDirectoryName(projectPath);
        if (string.IsNullOrWhiteSpace(projectDirectory))
            return tree.FilePath;
        
        return Path.GetRelativePath(projectDirectory, tree.FilePath);
    }
    
    private static bool IsExpandedByDefault(IProjectTree tree)
    {
        // Nothing is force-expanded: every node starts collapsed, same as Visual Studio.
        //
        // Dependencies/References/Packages used to be expanded here, which meant opening any
        // project immediately unfolded the whole reference graph - Dependencies -> Analyzers +
        // Frameworks -> every analyzer and framework entry - and pushed the project's actual
        // files off the visible area of the Projects pad. They are metadata the user opens on
        // demand, so the space belongs to the source tree instead.
        //
        // All three kinds are treated the same on purpose: SDK-style projects surface them under
        // "Dependencies" while older non-SDK projects use a top-level "References" node, and
        // expanding one but not the other would be inconsistent between project types. To bring
        // any single kind back, return true for just that flag.
        _ = tree;
        return false;
    }

    private static int GetSortOrder(ProjectBrowserNodeKind kind) => kind switch
    {
        ProjectBrowserNodeKind.DependenciesFolder => -2,
        ProjectBrowserNodeKind.ReferencesFolder => -2,
        ProjectBrowserNodeKind.PackagesFolder => -2,
        ProjectBrowserNodeKind.Folder or ProjectBrowserNodeKind.GhostFolder or ProjectBrowserNodeKind.WorkspaceFolder or ProjectBrowserNodeKind.ReadOnlyFolder => -1,
        _ => 0,
    };

    private static void SortChildren(ProjectBrowserNodeModel node, Func<bool>? cancelled = null)
    {
        if (cancelled?.Invoke() == true)
            throw new OperationCanceledException();
        node.Children.Sort((a, b) =>
        {
            int order = GetSortOrder(a.Kind).CompareTo(GetSortOrder(b.Kind));
            if (order != 0) return order;

            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

        foreach (var child in node.Children)
        {
            SortChildren(child, cancelled);
        }
    }
}
