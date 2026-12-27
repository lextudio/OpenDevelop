#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ICSharpCode.GitAddIn.Repositories;

public static class GitExecutable
{
    static string[] Names => OperatingSystem.IsWindows() ? ["git.exe", "git.cmd", "git.bat"] : ["git"];

    /// <summary>The git to run: the configured one and no other, else the first on PATH, else one from the usual folders, which a
    /// program started from the desktop does not have on its PATH.</summary>
    /// <param name="configured">Null or empty: none.</param>
    public static string? Find(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return File.Exists(configured.Trim()) ? configured.Trim() : null;
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        // A folder that is not rooted would be one of the current directory.
        return folders.Where(Path.IsPathRooted).Concat(UsualFolders()).Select(FindIn).FirstOrDefault(path => path != null);
    }

    static string? FindIn(string folder)
    {
        string? found = Names.Select(name => Path.Combine(folder, name)).FirstOrDefault(File.Exists);
        // A batch file reads some arguments differently, so rather the program that it starts.
        if (found != null && OperatingSystem.IsWindows() && Path.GetExtension(found) != ".exe"
            && Path.GetFullPath(Path.Combine(folder, "..", "bin", "git.exe")) is var program && File.Exists(program))
            return program;
        return found;
    }

    static IEnumerable<string> UsualFolders()
    {
        if (!OperatingSystem.IsWindows())
            return ["/opt/homebrew/bin", "/usr/local/bin", "/usr/bin"];
        return [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "cmd"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Git", "cmd"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Git", "cmd"),
        ];
    }
}
