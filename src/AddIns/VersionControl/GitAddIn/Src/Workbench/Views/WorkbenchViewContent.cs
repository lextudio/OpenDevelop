#nullable enable
using System.Linq;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.GitAddIn.Workbench.Views;

/// <summary>The document tab with the graph. There is one; it changes between repositories.</summary>
public sealed class WorkbenchViewContent : AbstractViewContent
{
    WorkbenchViewContent() => TabPageText = TitleName = "Git Workbench";

    public WorkbenchView View { get; } = new();

    public override object Control => View;

    public static WorkbenchViewContent? Current => SD.Workbench.ViewContentCollection.OfType<WorkbenchViewContent>().FirstOrDefault();

    /// <param name="path">A file or folder in the repository to show; null for the one shown already, or that of the solution.</param>
    public static WorkbenchViewContent Show(string? path)
    {
        var content = Current;
        if (content == null)
            SD.Workbench.ShowView(content = new WorkbenchViewContent());
        else
            content.WorkbenchWindow?.SelectWindow();
        // Without a path the one that is shown stays, which the user may have chosen.
        if (path != null || RepositorySession.Current.Repository == null)
            RepositorySession.Current.Start(path);
        return content;
    }

    public override void Dispose()
    {
        View.Dispose();
        base.Dispose();
    }
}
