#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ICSharpCode.SharpDevelop.Templates
{
    /// <summary>
    /// Result of template instantiation or dry-run (externals/OpenDevelop/doc/technotes/template-system.md slice 2).
    /// Decoupled from <c>ITemplateCreationResult</c> the same way <see cref="TemplateSummary"/>
    /// decouples from <c>ITemplateInfo</c> — testable without a real template engine instance.
    /// </summary>
    /// <param name="BuildAction">The item type the template wants for its primary outputs, null for that of the project.</param>
    /// <param name="Command">The command of an extension that the template wants to run on its new file, or null.</param>
    public sealed record TemplateInstantiationResult(
        bool Success,
        string? ErrorMessage,
        string OutputDirectory,
        IReadOnlyList<string> PrimaryOutputPaths,
        IReadOnlyList<string>? Warnings = null,
        string? BuildAction = null,
        ExtensionCommandRequest? Command = null)
    {
        // What Visual Studio opens for a new project, by the names Microsoft's templates and ours use.
        static readonly string[] mainFiles = { "MainWindow.xaml", "Form1", "UserControl1.xaml", "UserControl1", "Workflow1.xaml", "Program", "Class1", "Library", "CustomControl1", "Test1", "UnitTest1", "Tests" };

        /// <summary>
        /// The file that a new project opens: a source file that its template names beside the project (main.cpp), else the
        /// main window, form or program in the project's folder, else its only source file, else the project file itself.
        /// </summary>
        public string FileToOpen(string projectFile, Func<string, bool> isProjectOrSolution)
        {
            if (PrimaryOutputPaths.FirstOrDefault(path => !isProjectOrSolution(path) && File.Exists(path)) is { } named)
                return named;
            string? extension = Path.GetExtension(projectFile).ToLowerInvariant() switch {
                ".csproj" => ".cs",
                ".vbproj" => ".vb",
                ".fsproj" => ".fs",
                _ => null
            };
            string? folder = Path.GetDirectoryName(projectFile);
            if (extension is null || !Directory.Exists(folder))
                return projectFile;
            foreach (var name in mainFiles) {
                var file = Path.Combine(folder, name.EndsWith(".xaml", StringComparison.Ordinal) ? name : name + extension);
                if (File.Exists(file))
                    return file;
            }
            var sources = Directory.GetFiles(folder, "*" + extension);
            return sources.Length == 1 ? sources[0] : projectFile;
        }
    }
}
