#nullable enable
namespace ICSharpCode.SharpDevelop.Services;

internal enum ProjectBrowserNodeKind
{
    Unknown,
    Solution,
    Project,
    Folder,
    File,
    DependenciesFolder,
    ReferencesFolder,
    PackagesFolder,
    Reference,
    ProjectReference,
    PackageReference,
    LinkedFile,
    MissingFile,
    GhostFile,
    GhostFolder,
    /// <summary>A solution folder (virtual; exists only in the .sln/.slnx).</summary>
    SolutionFolder,
    /// <summary>A file listed in a solution folder ("solution item"), not part of any project.</summary>
    SolutionItem,
    WorkspaceFolder,
    WorkspaceFile,
    /// <summary>The "npm scripts" group of a Node folder workspace (virtual; lists package.json "scripts").</summary>
    NpmScriptsFolder,
    /// <summary>One package.json script. FullPath is the package.json that declares it.</summary>
    NpmScript,
    /// <summary>A project to read beside the solution (<see cref="ICSharpCode.SharpDevelop.Project.ReadOnlyProject"/>), its folders and its files.</summary>
    ReadOnlyProject,
    ReadOnlyFolder,
    ReadOnlyFile,
    /// <summary>The folder that holds all folders and files of a read-only project; its path is the project's.</summary>
    ReadOnlySource,
    /// <summary>What an add-in shows below a read-only project (<see cref="ICSharpCode.SharpDevelop.Project.IReadOnlyNode"/>).</summary>
    ReadOnlyNode,
    /// <summary>A type or member below a C# file of a project. FullPath is the file's.</summary>
    SourceMember
}
