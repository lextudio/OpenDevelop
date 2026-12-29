#nullable enable
using System;
using ICSharpCode.SharpDevelop.Project;
using Microsoft.VisualStudio.ProjectSystem;

namespace ICSharpCode.SharpDevelop.Services;

[Flags]
internal enum ProjectBrowserNodeState
{
    NoState = 0,
    HasPath = 1 << 0,
    Solution = 1 << 1,
    Project = 1 << 2,
    Folder = 1 << 3,
    File = 1 << 4,
    Openable = 1 << 5,
    CreateChild = 1 << 6,
    Renameable = 1 << 7,
    Deletable = 1 << 8,
    StartupProject = 1 << 9,
    SolutionOpen = 1 << 10,
    RemovableFromSolution = 1 << 11,
    AddExisting = 1 << 12,
    OpenWith = 1 << 13,
    IncludeInProject = 1 << 14,
    ExcludeFromProject = 1 << 15,
    RemovableReference = 1 << 16,
    OpenReference = 1 << 17,

    // Compatibility flags consumed by the original Project Browser menu conditions in
    // ICSharpCode.SharpDevelop.addin.  Those conditions are shared with the legacy tree and
    // name FileNodeStatus values directly, so the replacement CPS-backed tree must expose the
    // same semantic states in addition to its finer-grained command capability flags.
    None = 1 << 18,
    InProject = 1 << 19,
    Missing = 1 << 20,
    BehindFile = 1 << 21,

    // Project load state, used by the Unload/Reload Project menu items.
    LoadedProject = 1 << 22,
    UnavailableProject = 1 << 23,

    // A solution opened from a .slnf; its unloaded projects are hidden until asked for.
    FilteredSolution = 1 << 24,

    // A folder of the Folder View, which needs no solution.
    InFolderView = 1 << 25
}

// GitFileStatus now lives in the Base layer (Main/Base/Project/Src/Services/ProjectBrowser/
// GitStatusService.cs) alongside GitStatusService itself - GitAddIn only references Base, not this
// App-layer project, so a type it needs can't live here.

/// <summary>Public package-reference details supplied to add-in context-menu commands.</summary>
public interface IProjectBrowserPackageReferenceContext
{
    string PackageId { get; }
    string? ProjectFileName { get; }
}

internal sealed record ProjectBrowserNodeContext(
    string Name,
    string FullPath,
    bool IsDirectory,
    ProjectBrowserNodeKind Kind = ProjectBrowserNodeKind.Unknown,
    ISolutionItem? BoundItem = null,
    IProjectTree? BoundProjectTree = null,
    string? ProjectPathHint = null,
    string? IncludeHint = null,
    GitFileStatus GitStatus = GitFileStatus.None) : ICSharpCode.Core.IOwnerState, IProjectBrowserPackageReferenceContext, ICSharpCode.SharpDevelop.Extensibility.ISelectedPathSource, ICSharpCode.SharpDevelop.Extensibility.IMenuOwnerActions
{
    System.Collections.Generic.IEnumerable<string> ICSharpCode.SharpDevelop.Extensibility.IMenuOwnerActions.AvailableActions
    {
        get
        {
            var controller = ICSharpCode.Core.ServiceSingleton.GetRequiredService<IProjectBrowserController>();
            if (controller.CanCutOrCopy(this)) { yield return "cut"; yield return "copy"; }
            if (controller.CanPaste(this)) yield return "paste";
            if (controller.CanRunCustomTool(this)) yield return "custom-tool";
            if (controller.CanMoveInOrder(this)) yield return "move-in-order";
            if (IsFileLike && System.IO.Path.GetExtension(FullPath).ToLowerInvariant() is ".htm" or ".html") yield return "browse";
            if (Kind == ProjectBrowserNodeKind.ReadOnlySource && SD.GetService<IFileDownload>() != null) yield return "download";
        }
    }

    /// <summary>The node's path for an OpenDevelop.Extensibility command run from its context menu.</summary>
    public string SelectedPath => FullPath;


    // CPS exposes a package node's FilePath/IncludeHint as the resolved package asset path,
    // not the PackageReference Include value. The visible node name is intentionally rendered
    // as "PackageId (version)"; remove only that trailing version presentation to recover the
    // canonical id used by NuGet's Updates filter.
    public string PackageId
    {
        get
        {
            var versionStart = Name.LastIndexOf(" (", StringComparison.Ordinal);
            return versionStart > 0 ? Name.Substring(0, versionStart) : Name;
        }
    }
    public string? ProjectFileName => ProjectPathHint;

    public Enum InternalState => State;

    public bool IsFileLike =>
        Kind is ProjectBrowserNodeKind.File
            or ProjectBrowserNodeKind.LinkedFile
            or ProjectBrowserNodeKind.MissingFile
            or ProjectBrowserNodeKind.GhostFile;

    /// <summary>Nodes that stand for one file on disk, including solution items (which are not project items).</summary>
    public bool IsFileNode => IsFileLike || Kind is ProjectBrowserNodeKind.SolutionItem or ProjectBrowserNodeKind.WorkspaceFile or ProjectBrowserNodeKind.ReadOnlyFile;

    /// <summary>A reference to an assembly by its path. One by name only, such as a framework's, has no file here.</summary>
    public bool IsReferencedFile => Kind == ProjectBrowserNodeKind.Reference && System.IO.Path.IsPathFullyQualified(FullPath) && System.IO.File.Exists(FullPath);

    public bool IsProjectItemLike =>
        IsFileLike
            || Kind is ProjectBrowserNodeKind.Reference
                or ProjectBrowserNodeKind.ProjectReference
                or ProjectBrowserNodeKind.PackageReference;

    public ProjectBrowserNodeState State =>
        ProjectBrowserNodeState.HasPath
        | (Kind switch
        {
            ProjectBrowserNodeKind.Solution => ProjectBrowserNodeState.Solution | ProjectBrowserNodeState.CreateChild
                | (BoundItem is ISolution solution && solution.FilterFileName != null
                    ? ProjectBrowserNodeState.FilteredSolution
                    : ProjectBrowserNodeState.NoState),
            ProjectBrowserNodeKind.Project => ProjectBrowserNodeState.Project | ProjectBrowserNodeState.CreateChild | ProjectBrowserNodeState.Renameable | ProjectBrowserNodeState.Deletable | ProjectBrowserNodeState.StartupProject | ProjectBrowserNodeState.RemovableFromSolution | ProjectBrowserNodeState.AddExisting | ProjectBrowserNodeState.OpenWith
                | (BoundItem is UnloadedProject or ErrorProject or MissingProject
                    ? ProjectBrowserNodeState.UnavailableProject
                    : ProjectBrowserNodeState.LoadedProject),
            ProjectBrowserNodeKind.DependenciesFolder or ProjectBrowserNodeKind.ReferencesFolder or ProjectBrowserNodeKind.PackagesFolder => ProjectBrowserNodeState.Folder,
            ProjectBrowserNodeKind.Reference or ProjectBrowserNodeKind.PackageReference => ProjectBrowserNodeState.File | ProjectBrowserNodeState.RemovableReference
                | (IsReferencedFile ? ProjectBrowserNodeState.OpenReference : ProjectBrowserNodeState.NoState),
            ProjectBrowserNodeKind.ProjectReference => ProjectBrowserNodeState.File | ProjectBrowserNodeState.RemovableReference | ProjectBrowserNodeState.OpenReference,
            ProjectBrowserNodeKind.Folder => ProjectBrowserNodeState.Folder | ProjectBrowserNodeState.CreateChild | ProjectBrowserNodeState.Renameable | ProjectBrowserNodeState.Deletable | ProjectBrowserNodeState.RemovableFromSolution | ProjectBrowserNodeState.AddExisting | ProjectBrowserNodeState.InProject,
            ProjectBrowserNodeKind.GhostFolder => ProjectBrowserNodeState.Folder | ProjectBrowserNodeState.None,
            ProjectBrowserNodeKind.File or ProjectBrowserNodeKind.LinkedFile => ProjectBrowserNodeState.File | ProjectBrowserNodeState.Openable | ProjectBrowserNodeState.Renameable | ProjectBrowserNodeState.Deletable | ProjectBrowserNodeState.RemovableFromSolution | ProjectBrowserNodeState.OpenWith | ProjectBrowserNodeState.ExcludeFromProject | ProjectBrowserNodeState.InProject,
            ProjectBrowserNodeKind.MissingFile => ProjectBrowserNodeState.File | ProjectBrowserNodeState.RemovableFromSolution | ProjectBrowserNodeState.Missing,
            ProjectBrowserNodeKind.GhostFile => ProjectBrowserNodeState.File | ProjectBrowserNodeState.Openable | ProjectBrowserNodeState.OpenWith | ProjectBrowserNodeState.IncludeInProject | ProjectBrowserNodeState.None,
            ProjectBrowserNodeKind.SolutionFolder => ProjectBrowserNodeState.CreateChild | ProjectBrowserNodeState.Renameable | ProjectBrowserNodeState.RemovableFromSolution,
            ProjectBrowserNodeKind.SolutionItem => ProjectBrowserNodeState.File | ProjectBrowserNodeState.Openable | ProjectBrowserNodeState.OpenWith | ProjectBrowserNodeState.RemovableFromSolution,
            ProjectBrowserNodeKind.WorkspaceFile => ProjectBrowserNodeState.File | ProjectBrowserNodeState.Openable | ProjectBrowserNodeState.Renameable | ProjectBrowserNodeState.Deletable | ProjectBrowserNodeState.OpenWith,
            ProjectBrowserNodeKind.WorkspaceFolder => ProjectBrowserNodeState.Folder | ProjectBrowserNodeState.CreateChild | ProjectBrowserNodeState.AddExisting | ProjectBrowserNodeState.InFolderView,
            ProjectBrowserNodeKind.ReadOnlyFile => ProjectBrowserNodeState.File | ProjectBrowserNodeState.Openable,
            _ => ProjectBrowserNodeState.NoState
        });

    public string IconUri =>
        Kind switch
        {
            ProjectBrowserNodeKind.Solution => "ms-appx:///Icons/SolutionFolderSwitch_16x.svg",
            ProjectBrowserNodeKind.Project => "ms-appx:///Icons/Application_16x.svg",
            ProjectBrowserNodeKind.DependenciesFolder => "ms-appx:///Icons/Reference_16x.svg",
            ProjectBrowserNodeKind.ReferencesFolder => "ms-appx:///Icons/Reference_16x.svg",
            ProjectBrowserNodeKind.PackagesFolder => "ms-appx:///Icons/Library_16x.svg",
            ProjectBrowserNodeKind.Reference => "ms-appx:///Icons/Reference_16x.svg",
            ProjectBrowserNodeKind.ProjectReference => "ms-appx:///Icons/Application_16x.svg",
            ProjectBrowserNodeKind.PackageReference => "ms-appx:///Icons/Library_16x.svg",
            ProjectBrowserNodeKind.Folder or ProjectBrowserNodeKind.GhostFolder or ProjectBrowserNodeKind.WorkspaceFolder => IsDirectory ? "ms-appx:///Icons/Folder_16x.svg" : ResolveFileIcon(FullPath),
            ProjectBrowserNodeKind.File or ProjectBrowserNodeKind.LinkedFile or ProjectBrowserNodeKind.MissingFile or ProjectBrowserNodeKind.GhostFile or ProjectBrowserNodeKind.SolutionItem or ProjectBrowserNodeKind.WorkspaceFile => ResolveFileIcon(FullPath),
            ProjectBrowserNodeKind.SolutionFolder => "ms-appx:///Icons/Folder_16x.svg",
            _ => "ms-appx:///Icons/CSFile_16x.svg"
        };

    public bool HasGitOverlay => GitStatusPresentationService.GetPresentation(GitStatus).HasOverlay;

    public string GitOverlayKey => GitStatusPresentationService.GetPresentation(GitStatus).Key;

    public string GitOverlayColorHex => GitStatusPresentationService.GetPresentation(GitStatus).ColorHex;

    public string GitOverlayGlyph => GitStatusPresentationService.GetPresentation(GitStatus).Glyph;

    private static string ResolveFileIcon(string path)
    {
        var ext = System.IO.Path.GetExtension(path)?.ToLowerInvariant();
        return ext switch
        {
            ".cs" => "ms-appx:///Icons/CSFile_16x.svg",
            ".xaml" => "ms-appx:///Icons/Control_16x.svg",
            ".json" => "ms-appx:///Icons/JSONFile_16x.svg",
            ".xml" or ".config" => "ms-appx:///Icons/XMLFile_16x.svg",
            ".htm" or ".html" => "ms-appx:///Icons/HTMLFile_16x.svg",
            ".css" => "ms-appx:///Icons/StyleSheet_16x.svg",
            ".js" => "ms-appx:///Icons/JSScript_16x.svg",
            ".md" or ".markdown" => "ms-appx:///Icons/MarkdownFile_16x.svg",
            ".sql" => "ms-appx:///Icons/SQLFile_16x.svg",
            ".resx" => "ms-appx:///Icons/ResourceSymbols_16x.svg",
            ".settings" => "ms-appx:///Icons/SettingsFile_16x.svg",
            ".txt" => "ms-appx:///Icons/TextFile_16x.svg",
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".ico" or ".cur" or ".bmp" or ".svg" => "ms-appx:///Icons/Image_16x.svg",
            ".cshtml" or ".razor" => "ms-appx:///Icons/CSRazorFile_16x.svg",
            ".aspx" or ".ascx" => "ms-appx:///Icons/ASPXFile_16x.svg",
            ".master" => "ms-appx:///Icons/MasterPage_16x.svg",
            ".skin" => "ms-appx:///Icons/SkinFile_16x.svg",
            ".manifest" => "ms-appx:///Icons/Manifest_16x.svg",
            ".dll" or ".exe" => "ms-appx:///Icons/BinaryFile_16x.svg",
            ".vb" => "ms-appx:///Icons/VBFile_16x.svg",
            ".fs" => "ms-appx:///Icons/FSFile_16x.svg",
            ".cpp" or ".c" => "ms-appx:///Icons/CPPSourceFile_16x.svg",
            ".h" or ".hpp" => "ms-appx:///Icons/CPPHeaderFile_16x.svg",
            ".csproj" or ".vbproj" or ".fsproj" => "ms-appx:///Icons/CSClassLibrary_16x.svg",
            ".slnx" or ".sln" => "ms-appx:///Icons/SolutionFolderSwitch_16x.svg",
            _ => "ms-appx:///Icons/CSFile_16x.svg"
        };
    }

    public string ContextMenuPath =>
        Kind switch
        {
            ProjectBrowserNodeKind.Solution => "/SharpDevelop/Pads/ProjectBrowser/ContextMenu/SolutionNode",
            ProjectBrowserNodeKind.Project => "/SharpDevelop/Pads/ProjectBrowser/ContextMenu/ProjectNode",
            ProjectBrowserNodeKind.PackagesFolder => "/SharpDevelop/Pads/ProjectBrowser/ContextMenu/PackagesFolderNode",
            ProjectBrowserNodeKind.Folder or ProjectBrowserNodeKind.GhostFolder or ProjectBrowserNodeKind.WorkspaceFolder or ProjectBrowserNodeKind.DependenciesFolder or ProjectBrowserNodeKind.ReferencesFolder => "/SharpDevelop/Pads/ProjectBrowser/ContextMenu/FolderNode",
            ProjectBrowserNodeKind.Reference or ProjectBrowserNodeKind.ProjectReference => "/SharpDevelop/Pads/ProjectBrowser/ContextMenu/ReferenceNode",
            ProjectBrowserNodeKind.PackageReference => "/SharpDevelop/Pads/ProjectBrowser/ContextMenu/PackageReferenceNode",
            ProjectBrowserNodeKind.File or ProjectBrowserNodeKind.LinkedFile or ProjectBrowserNodeKind.MissingFile or ProjectBrowserNodeKind.GhostFile => "/SharpDevelop/Pads/ProjectBrowser/ContextMenu/FileNode",
            ProjectBrowserNodeKind.SolutionFolder => "/SharpDevelop/Pads/ProjectBrowser/ContextMenu/SolutionFolderNode",
            ProjectBrowserNodeKind.SolutionItem => "/SharpDevelop/Pads/ProjectBrowser/ContextMenu/SolutionItemNode",
            ProjectBrowserNodeKind.WorkspaceFile => "/SharpDevelop/Pads/ProjectBrowser/ContextMenu/FileNode",
            ProjectBrowserNodeKind.ReadOnlyProject => "/SharpDevelop/Pads/ProjectBrowser/ContextMenu/ReadOnlyProjectNode",
            ProjectBrowserNodeKind.ReadOnlyFolder => "/SharpDevelop/Pads/ProjectBrowser/ContextMenu/ReadOnlyFolderNode",
            ProjectBrowserNodeKind.ReadOnlySource => "/SharpDevelop/Pads/ProjectBrowser/ContextMenu/ReadOnlySourceNode",
            _ => "/SharpDevelop/Pads/ProjectBrowser/ContextMenu/UnknownNode"
        };

    public override string ToString() => Name;
}

internal sealed record ProjectBrowserPadContext(ProjectBrowserNodeState State) : ICSharpCode.Core.IOwnerState
{
    public Enum InternalState => State;
}
