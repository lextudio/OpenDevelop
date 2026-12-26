#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ICSharpCode.SharpDevelop.Services;

/// <summary>
/// The folders a project names itself (<c>&lt;Folder Include="Sub\" /&gt;</c>). The tree of the Projects pad comes from the files
/// of a project, so this is how it shows a folder without one, as Visual Studio does.
/// </summary>
internal static class ProjectFolders
{
    /// <summary>The paths, relative to the project, of the named folders that exist inside the project's folder.</summary>
    internal static IReadOnlyList<string> Existing(string projectDirectory, IEnumerable<string> includes)
    {
        return includes.Select(include => RelativePath(projectDirectory, Path.Combine(projectDirectory, include.Replace('\\', Path.DirectorySeparatorChar))))
            .Where(folder => folder != null && Directory.Exists(Path.Combine(projectDirectory, folder)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray()!;
    }

    /// <summary>
    /// The include that keeps the folder a file or folder was deleted from in the tree, or null when the project needs none: the
    /// folder is that of the project, outside it or gone, or it still has something to show.
    /// </summary>
    /// <param name="shownPaths">The full paths of the files and folders the tree shows.</param>
    internal static string? IncludeOfEmptied(string projectDirectory, string deletedPath, IEnumerable<string> shownPaths)
    {
        var folder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(deletedPath));
        if (folder == null || !Directory.Exists(folder))
            return null;
        if (shownPaths.Any(path => string.Equals(Path.TrimEndingDirectorySeparator(path), folder, StringComparison.OrdinalIgnoreCase) || RelativePath(folder, path) != null))
            return null;
        return IncludeOf(projectDirectory, folder);
    }

    /// <summary>The include that names a folder, or null for one that is not inside the project's folder.</summary>
    internal static string? IncludeOf(string projectDirectory, string folder)
        => RelativePath(projectDirectory, folder) is { } relative ? relative.Replace('/', '\\') + "\\" : null;

    /// <summary>The path below the folder, or null when it is the folder itself or not in it.</summary>
    private static string? RelativePath(string folder, string path)
    {
        var relative = Path.TrimEndingDirectorySeparator(Path.GetRelativePath(folder, path));
        return relative == "." || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative) ? null : relative;
    }
}
