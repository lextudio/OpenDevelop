using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.ClassDiagram;

[Contribution]
public sealed class ClassDiagramExtension : Extension
{
    public override ExtensionConfiguration ExtensionConfiguration => new() {
        Metadata = new ExtensionMetadata("ClassDiagram", new Version(1, 0), "OpenDevelop Team", "Class Diagram", "Shows a Roslyn-based class diagram of the current project."),
        // The diagram is a WPF control of this assembly and reads the IDE's projects.
        RequiresInProcessHosting = true,
    };

    /// <summary>.cd in the file dialogs.</summary>
    [Contribution]
    public static FileType ClassDiagrams { get; } = new("ClassDiagram.ClassDiagrams", "Class Diagrams", ".cd") {
        MimeType = "text/xml",
    };
}

/// <summary>Opens .cd files as a class diagram of their source files.</summary>
[Contribution]
public sealed class ClassDiagramEditor : DocumentEditor
{
    public override DocumentEditorConfiguration DocumentEditorConfiguration => new("Class Diagram", ".cd");

    public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
        => Task.FromResult(new RemoteUserControl(new TextDocumentModel(), Xaml));

    internal const string Xaml = """
        <cd:ClassDiagramView xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                             xmlns:cd="clr-namespace:ICSharpCode.ClassDiagram;assembly=ClassDiagramAddin" />
        """;
}

/// <summary>A project's context menu: writes &lt;Project&gt;.cd for its source files, adds it to the project and opens it.</summary>
[Contribution]
public sealed class ShowClassDiagramCommand : Command
{
    public override CommandConfiguration CommandConfiguration => new("${res:ClassDiagram.PadTitle}") {
        Icon = "Icons.16x16.Class",
        Placements = [CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu],
    };

    public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
    {
        string selected = await context.GetSelectedPathAsync(cancellationToken);
        await SD.MainThread.InvokeAsync(() => {
            var project = SD.ProjectService.CurrentSolution?.Projects
                .FirstOrDefault(p => string.Equals(p.FileName?.ToString(), selected, StringComparison.OrdinalIgnoreCase))
                ?? SD.ProjectService.CurrentProject;
            if (project is not null)
                ClassDiagramProjectSources.ShowDiagram(project);
        });
    }
}
