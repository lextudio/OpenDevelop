#nullable enable
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.GitAddIn.Repositories;
using ICSharpCode.SharpDevelop;
using static ICSharpCode.GitAddIn.Repositories.Texts;

namespace ICSharpCode.GitAddIn.Workbench.Views;

/// <summary>What went wrong, and the operation that waits to be continued. Both views have these bars, but each message is in
/// one: a problem where the user caused it, the operation where its conflicts are resolved.</summary>
public partial class SessionBars : UserControl, IDisposable
{
    readonly RepositorySession session = RepositorySession.Current;

    public SessionBars()
    {
        InitializeComponent();
        session.StateChanged += ShowState;
        SD.ResourceService.LanguageChanged += LanguageChanged;
        ShowState();
    }

    /// <summary>The view the bars are in.</summary>
    internal FrameworkElement? Host { get; set; }

    public void Dispose()
    {
        session.StateChanged -= ShowState;
        SD.ResourceService.LanguageChanged -= LanguageChanged;
    }

    void LanguageChanged(object? sender, EventArgs e) => SD.MainThread.InvokeAsyncAndForget(ShowState);

    void ShowState()
    {
        problemText.Text = session.Problem;
        problemBar.Visibility = Shown(session.Problem.Length > 0 && (session.ProblemView is not { IsVisible: true } view || view == Host));
        // Another repository is still shown, and the problem is that of the solution opened since: each such message names its folder.
        createButton.Visibility = Shown(Host is ChangesView && session.Snapshot != null && session.Busy == null && session.FolderWithoutRepository is { } folder && session.Problem.Contains(folder, StringComparison.Ordinal));
        var pending = session.Snapshot?.Pending ?? PendingOperation.None;
        pendingBar.Visibility = Shown(pending != PendingOperation.None && (Host is ChangesView || !ChangesView.IsShown));
        // The window at the side is too narrow for text and buttons in one line.
        DockPanel.SetDock(pendingButtons, Host is ChangesView ? Dock.Bottom : Dock.Right);
        pendingBar.IsEnabled = session.Busy == null;
        int conflicts = session.Snapshot?.WorkingTree.Changes.Count(change => change.Kind == ChangeKind.Conflicted) ?? 0;
        pendingText.Text = L("Pending", RepositorySession.NameOf(pending)) + " " + (conflicts > 0 ? L("PendingConflicts", conflicts) : L("PendingContinue"));
    }

    static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    void DismissClick(object sender, RoutedEventArgs e) => session.ShowProblem(null);

    void CreateRepositoryClick(object sender, RoutedEventArgs e) => session.Guard(session.CreateRepositoryAsync);

    void ContinueClick(object sender, RoutedEventArgs e) => session.Guard(session.ContinueAsync);

    void AbortClick(object sender, RoutedEventArgs e) => session.Guard(session.AbortAsync);
}

/// <summary>Fetch, Pull, Push and Stash, which are on both tool bars.</summary>
static class RemoteButtons
{
    /// <summary>Enables them, and tells on Pull and Push what waits for them, or that there is no remote.</summary>
    public static void Update(Button fetch, Button pull, TextBlock pullCount, Button push, TextBlock pushCount, Button stash)
    {
        var session = RepositorySession.Current;
        var tree = session.Snapshot?.WorkingTree;
        bool ready = tree != null && session.Busy == null, hasRemote = session.Snapshot?.Remotes.Count > 0;
        fetch.IsEnabled = pull.IsEnabled = push.IsEnabled = ready && hasRemote;
        stash.IsEnabled = ready && tree!.Changes.Count > 0;
        ShowCount(pullCount, tree?.Behind ?? 0);
        ShowCount(pushCount, tree?.Ahead ?? 0);
        if (tree != null && !hasRemote) {
            fetch.ToolTip = pull.ToolTip = push.ToolTip = L("NoRemote");
            return;
        }
        fetch.ToolTip = L("Fetch");
        pull.ToolTip = tree is { Upstream: { } from, Behind: > 0 } ? L("Pull") + " (" + tree.Behind + ", " + from + ")…" : L("Pull") + "…";
        push.ToolTip = tree is { Upstream: { } to, Ahead: > 0 } ? L("Push") + " (" + tree.Ahead + ", " + to + ")…" : L("Push") + "…";
    }

    static void ShowCount(TextBlock text, int count)
    {
        text.Text = count.ToString();
        text.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
