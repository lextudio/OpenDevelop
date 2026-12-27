#nullable enable
using System.Collections.Generic;

namespace ICSharpCode.SharpDevelop.Templates
{
    /// <summary>
    /// Result of template instantiation or dry-run (externals/OpenDevelop/doc/technotes/template-system.md slice 2).
    /// Decoupled from <c>ITemplateCreationResult</c> the same way <see cref="TemplateSummary"/>
    /// decouples from <c>ITemplateInfo</c> — testable without a real template engine instance.
    /// </summary>
    /// <param name="BuildAction">The item type the template wants for its primary outputs, null for that of the project.</param>
    public sealed record TemplateInstantiationResult(
        bool Success,
        string? ErrorMessage,
        string OutputDirectory,
        IReadOnlyList<string> PrimaryOutputPaths,
        IReadOnlyList<string>? Warnings = null,
        string? BuildAction = null);
}
