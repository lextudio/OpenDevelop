#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Workbench;
using ICSharpCode.GitAddIn.Repositories;
using static ICSharpCode.GitAddIn.Repositories.Texts;

namespace ICSharpCode.GitAddIn.Workbench.Views;

/// <param name="From">The commit before; null for a commit without a parent.</param>
/// <param name="To">The commit; null for a change of the index or the working tree.</param>
sealed record DiffSource(GitRepository Repository, FileChange File, string? From, string? To)
{
    public bool IsWorking => To == null;

    public Task<string> ReadAsync(CancellationToken cancellationToken)
        => To == null ? Repository.GetWorkingDiffAsync(File, cancellationToken) : Repository.GetDiffAsync(From, To, File, cancellationToken);

    bool IsStaged => File.Area == ChangeArea.Staged;

    public string Title => To != null ? Path.GetFileName(File.Path) + " (" + CommitRow.Short(To) + ")" : L(IsStaged ? "TabStaged" : "TabChanges", Path.GetFileName(File.Path));

    public string OldTitle => (File.OldPath ?? File.Path) + " (" + (To != null ? From == null ? L("Nothing") : CommitRow.Short(From) : L(IsStaged ? "LastCommit" : "Index")) + ")";

    public string NewTitle => File.Path + " (" + (To != null ? CommitRow.Short(To) : L(IsStaged ? "Index" : "WorkingTree")) + ")";
}

/// <summary>The tab with the changes of a file. The next one takes its place, so that going through the files of a commit does
/// not leave a tab for each.</summary>
sealed class DiffViewContent : AbstractViewContent
{
    public static DiffViewContent? Current { get; private set; }

    public DiffView View { get; } = new();

    public override object Control => View;

    public static async Task ShowAsync(DiffSource source)
    {
        // First, so that a failure leaves what is shown.
        string text = await source.ReadAsync(CancellationToken.None);
        bool isNew = Current == null || Current.IsDisposed || !SD.Workbench.ViewContentCollection.Contains(Current);
        if (isNew)
            Current = new DiffViewContent();
        var content = Current!;
        // "${" in a file's name must not be read as a string resource.
        content.TabPageText = content.TitleName = source.Title.Replace("${", "$ {", StringComparison.Ordinal);
        if (isNew)
            SD.Workbench.ShowView(content);
        else
            content.WorkbenchWindow?.SelectWindow();
        content.View.Show(source, text);
    }

    public override void Dispose()
    {
        if (Current == this)
            Current = null;
        View.Dispose();
        base.Dispose();
    }
}
