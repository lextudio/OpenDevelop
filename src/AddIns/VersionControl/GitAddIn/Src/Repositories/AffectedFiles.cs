#nullable enable
using System.Collections.Generic;
using System.IO;
using System.Linq;

using ICSharpCode.Core;

namespace ICSharpCode.GitAddIn.Repositories;

/// <summary>Which files a command on a node of the Solution Explorer is about.</summary>
public static class AffectedFiles
{
    /// <summary>The folder of a project or solution, whose node stands for its file; any other path as it is.</summary>
    public static string FolderOf(string nodePath, IEnumerable<string> projectsAndSolution)
        => projectsAndSolution.Any(file => FileUtility.IsEqualFileName(file, nodePath)) ? Path.GetDirectoryName(nodePath) ?? nodePath : nodePath;

    /// <summary>Those of <paramref name="files"/> that are <paramref name="path"/> or are below it.</summary>
    public static List<string> Under(string path, IEnumerable<string> files)
        => files.Where(file => !FileUtility.IsUrl(file) && FileUtility.IsBaseDirectory(path, file)).ToList();
}
