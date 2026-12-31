using System;
using System.Text.RegularExpressions;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>The places in files that the Output window makes links of: the groups are the file, the line and the column.</summary>
static class OutputLinkPatterns
{
    // From a drive, or on macOS and Linux from the root: not at a slash within a word, nor in "//".
    const string File = @"((?:\b\w:[/\\]|(?<![^\s""'(\[])/(?!/)).*?)";

    /// <summary>File(12,34): the compilers, and the runner of xunit.</summary>
    public static readonly Regex LineAndColumn = new(File + @"\((\d+),(\d+)\)");

    /// <summary>A stack trace: "in File:line 12" as .NET writes it, "in File:12" as Microsoft.Testing.Platform does.</summary>
    public static readonly Regex StackFrame = new(File + @":(?:line\s)?(\d+)$");

    /// <summary>File(12): C++ and Visual Basic.</summary>
    public static readonly Regex LineOnly = new(File + @"\((\d+)\)");

    /// <summary>
    /// The file of a match, or null when there is none: other text can look like a path, and on Windows a path of another system
    /// (a build in WSL or a container) is no file to open. It asks the disk, so only for lines that are shown.
    /// </summary>
    public static Uri ExistingFile(Match match)
        => Uri.TryCreate(match.Groups[1].Value.Trim(), UriKind.Absolute, out var uri) && uri.IsFile && System.IO.File.Exists(uri.LocalPath) ? uri : null;
}
