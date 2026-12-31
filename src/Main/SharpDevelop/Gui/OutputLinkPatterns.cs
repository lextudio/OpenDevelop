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
}
