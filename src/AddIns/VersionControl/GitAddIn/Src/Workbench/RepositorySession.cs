#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;
using ICSharpCode.GitAddIn.Repositories;
using static ICSharpCode.GitAddIn.Repositories.Texts;
using ICSharpCode.GitAddIn.Workbench.Views;

namespace ICSharpCode.GitAddIn.Workbench;

/// <summary>A repository to choose, with its name in the list.</summary>
public sealed record RepositoryItem(string Name, string Path);

/// <summary>
/// The repository that the graph and the Git Changes window both show, so that what one does appears in the other. This part
/// finds, loads and follows it and runs one command at a time; RepositorySession.Actions.cs has the commands
/// and what they ask, RepositorySession.Tags.cs what is known of the tags on the remotes.
/// All of it is on the main thread; git runs beside it. It lives as long as the IDE, and works only while a view is visible.
/// </summary>
public sealed partial class RepositorySession
{
    static RepositorySession? current;

    public static RepositorySession Current => current ??= new RepositorySession();

    readonly GitRunner git = new(Git.FindGit);
    readonly List<FrameworkElement> views = [];
    FrameworkElement? activeView;
    RepositoryWatcher? watcher;
    CancellationTokenSource? loading, changing;
    string shownState = "";
    string? untrustedFolder;
    int starts, startsRunning;
    bool solutionIsNew, tagsAreDue;

    RepositorySession()
    {
        SD.ProjectService.CurrentSolutionChanged += (_, _) => WorkspaceChanged();
        FolderWorkspace.Changed += (_, _) => WorkspaceChanged();
        if (SD.GetService<IWorkspaceTrustService>() is { } trust)
            trust.TrustChanged += (_, _) => SD.MainThread.InvokeAsyncAndForget(TrustChanged);
    }

    /// <summary>The folder of the open solution, or the open folder.</summary>
    static string? WorkspaceFolder => SD.ProjectService.CurrentSolution?.Directory?.ToString() ?? FolderWorkspace.Root;

    void WorkspaceChanged()
    {
        // With no repository shown, the problem is one of the solution before.
        if (Repository == null)
            ShowProblem(null);
        if (WorkspaceFolder != null) {
            solutionIsNew = true;
            if (IsWatched)
                Start(null);
        } else if (Repository == null && Git.IsComplete) {
            FolderWithoutRepository = null;
            ShowNotice(L("NothingOpen"));
        }
    }

    public GitRepository? Repository { get; private set; }

    /// <summary>The solution's repository, its submodules, and one opened from elsewhere.</summary>
    public IReadOnlyList<RepositoryItem> Repositories { get; private set; } = [];

    /// <summary>Null until the repository is loaded.</summary>
    public RepositorySnapshot? Snapshot { get; private set; }

    /// <summary>What of the history the graph wants; <see cref="Refresh"/> applies a change.</summary>
    public LoadOptions Options { get; set; } = new(AddInOptions.CommitCount, true, null);

    /// <summary>What a running command does, like "Push…"; null when none runs.</summary>
    public string? Busy { get; private set; }

    /// <summary>Why nothing is shown, or that it is loading.</summary>
    public string Notice { get; private set; } = "";

    public string Problem { get; private set; } = "";

    /// <summary>The folder of the open solution, or the open folder, when it is in no repository, so that one can be made there. No <see cref="Repository"/> is shown then.</summary>
    public string? FolderWithoutRepository { get; private set; }

    /// <summary>What the last command did, when nothing else shows it: the commit that was made. Null after the next command.</summary>
    public string? Done { get; private set; }

    /// <summary>The view in which the user did what led to <see cref="Problem"/>.</summary>
    public FrameworkElement? ProblemView { get; private set; }

    /// <summary>Another repository, or another list of them. <see cref="Snapshot"/> is null then, unless only the list is new.</summary>
    public event Action? RepositoryChanged;

    /// <summary>A new <see cref="Snapshot"/>.</summary>
    public event Action? Loaded;

    /// <summary>The repository was looked at again, with or without a new <see cref="Snapshot"/>. A file that changed once more
    /// is no change of the snapshot.</summary>
    public event Action? Refreshed;

    /// <summary><see cref="Busy"/>, <see cref="Notice"/> or <see cref="Problem"/> changed, or a view came or went.</summary>
    public event Action? StateChanged;

    bool IsWatched => views.Any(view => view.IsVisible);

    /// <summary>The IDE saved, created, deleted or renamed a file. Files that other programs change are not watched.</summary>
    public static void FilesChanged() => current?.watcher?.Touch();

    // Views

    public void Attach(FrameworkElement view)
    {
        views.Add(view);
        view.IsVisibleChanged += ViewVisibleChanged;
        view.PreviewMouseDown += ViewUsed;
        view.PreviewKeyDown += ViewUsed;
    }

    public void Detach(FrameworkElement view)
    {
        views.Remove(view);
        view.IsVisibleChanged -= ViewVisibleChanged;
        view.PreviewMouseDown -= ViewUsed;
        view.PreviewKeyDown -= ViewUsed;
        if (activeView == view)
            activeView = null;
        if (ProblemView == view)
            ProblemView = null;
        StateChanged?.Invoke();
    }

    void ViewUsed(object sender, RoutedEventArgs e) => activeView = (FrameworkElement)sender;

    void ViewVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        StateChanged?.Invoke();
        if (!((UIElement)sender).IsVisible || startsRunning > 0)
            return;
        // The files of the working tree are not watched, so this is the time to look at them.
        if (Repository == null || solutionIsNew)
            Start(null);
        else
            Refresh();
    }

    /// <summary>Runs something started by an event and shows what goes wrong.</summary>
    public async void Guard(Func<Task> work)
    {
        try {
            await work();
        } catch (OperationCanceledException) {
        } catch (Exception ex) when (ex is GitException or IOException or UnauthorizedAccessException) {
            ShowProblem(ex.Message);
        }
    }

    public void ShowProblem(string? text)
    {
        Problem = text ?? "";
        untrustedFolder = null;
        ProblemView = activeView;
        StateChanged?.Invoke();
    }

    void ShowNotice(string text)
    {
        Notice = text;
        StateChanged?.Invoke();
    }

    // Repositories

    /// <summary>Shows the repository of a file or folder; of the solution, or else of the active file, when null.</summary>
    public void Start(string? path) => Guard(async () => {
        startsRunning++;
        try {
            await StartAsync(path);
        } finally {
            startsRunning--;
        }
    });

    /// <summary>Shows the repository of a file, and the changes of the file: those that are not staged, or else the staged ones.
    /// False when it has none.</summary>
    public async Task<bool> ShowDiffAsync(string path)
    {
        startsRunning++;
        try {
            await StartAsync(path);
        } finally {
            startsRunning--;
        }
        if (Repository is not { } repository)
            return false;
        // Another refresh took the place of this one, and is not done.
        if (Snapshot == null)
            await RefreshAsync();
        string name = await repository.GetNameAsync(path);
        if (Changes(ChangeArea.Unstaged).Concat(Changes(ChangeArea.Staged)).FirstOrDefault(change => change.Path == name) is not { } file)
            return false;
        await ShowWorkingDiffAsync(file);
        return true;
    }

    async Task StartAsync(string? path)
    {
        int start = ++starts;
        solutionIsNew = false;
        FolderWithoutRepository = null;
        if (!Git.IsComplete) {
            ShowNotice(L("Incomplete"));
            return;
        }
        string? solution = WorkspaceFolder;
        path ??= solution ?? SD.Workbench.ViewContentCollection.Select(view => view.PrimaryFileName?.ToString()).FirstOrDefault(name => name != null);
        GitRepository? wanted, main;
        try {
            wanted = path == null ? null : await GitRepository.FindAsync(git, path);
            main = wanted == null || solution == null || solution == path ? wanted : await GitRepository.FindAsync(git, solution) ?? wanted;
        } catch (GitException) when (start == starts && solution != null && solution == WorkspaceFolder && FileUtility.IsBaseDirectory(solution, path!)
            && (solution == path || !ShowsRepositoryOf(solution))) {
            // Git refuses it, as one of another user: the commands must not go on in the repository of the solution before.
            CloseRepository();
            ShowNotice("");
            throw;
        } catch (GitException) when (start != starts) {
            // Asked for another one meanwhile, which has its own problems.
            return;
        }
        if (wanted == null || main == null) {
            if (start != starts)
                return;
            if (solution != null && solution == WorkspaceFolder && path != null && FileUtility.IsBaseDirectory(solution, path)) {
                // The repository of the solution before is not that of this one.
                CloseRepository();
                FolderWithoutRepository = solution;
            }
            if (Repository == null)
                ShowNotice(path == null ? L("NothingOpen") : L("NotInRepository", path));
            else if (path != null)
                ShowProblem(L("NotInRepository", path));
            return;
        }
        var paths = new List<string> { main.Root };
        paths.AddRange(await main.GetSubmodulesAsync());
        if (!paths.Contains(wanted.Root))
            paths.Add(wanted.Root);
        // Asked for another one meanwhile.
        if (start != starts)
            return;
        Repositories = paths.Select(root => new RepositoryItem(root == main.Root ? main.Name : root.StartsWith(main.Root + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? Path.GetRelativePath(main.Root, root) : Path.GetFileName(root), root)).ToList();
        await OpenAsync(wanted);
    }

    /// <summary>Whether the repository that is shown holds the folder, or is a submodule in it.</summary>
    bool ShowsRepositoryOf(string folder) => Repository is { } shown
        && (FileUtility.IsBaseDirectory(shown.Root, folder) || FileUtility.IsBaseDirectory(folder, shown.Root));

    /// <summary>Shows one of <see cref="Repositories"/>.</summary>
    public void Open(RepositoryItem item) => Guard(async () => {
        int start = ++starts;
        if (await GitRepository.FindAsync(git, item.Path) is { } found && start == starts)
            await OpenAsync(found);
    });

    /// <summary>Shows no repository any more, and nothing of the one that was shown.</summary>
    void CloseRepository()
    {
        if (Repository == null)
            return;
        loading?.Cancel();
        watcher?.Dispose();
        watcher = null;
        ForgetTags();
        Repository = null;
        Repositories = [];
        Snapshot = null;
        Done = null;
        shownState = "";
        RepositoryChanged?.Invoke();
        ShowProblem(null);
    }

    async Task OpenAsync(GitRepository found)
    {
        bool isOther = Repository?.Root != found.Root;
        if (isOther) {
            ForgetTags();
            Done = null;
            Repository = found;
            Snapshot = null;
            shownState = "";
            tagsAreDue = AddInOptions.AskForTags;
            Options = new LoadOptions(AddInOptions.CommitCount, Options.ShowRemoteBranches, null);
            watcher?.Dispose();
            watcher = new RepositoryWatcher(found);
            watcher.Changed += () => SD.MainThread.InvokeAsyncAndForget(() => {
                // A command of this session is followed by a refresh of its own.
                if (Repository == found && changing == null && IsWatched)
                    Refresh();
            });
            RepositoryChanged?.Invoke();
            ShowProblem(null);
            ShowNotice(L("Loading", found.Name));
        } else {
            RepositoryChanged?.Invoke();
        }
        try {
            await RefreshAsync();
        } catch (GitException) when (Snapshot == null) {
            ShowNotice("");
            throw;
        }
    }

    public void Refresh() => Guard(RefreshAsync);

    async Task RefreshAsync()
    {
        if (Repository is not { } repository)
            return;
        loading?.Cancel();
        var source = loading = new CancellationTokenSource();
        var options = Options;
        RepositorySnapshot loaded;
        try {
            loaded = await repository.LoadAsync(options, source.Token);
        } catch (OperationCanceledException) when (source.IsCancellationRequested) {
            // A newer one runs. What waits for this one goes on.
            return;
        }
        if (source.IsCancellationRequested)
            return;
        // Most refreshes find nothing new, and must not move the lists under the user.
        string state = StateOf(loaded) + options;
        if (state != shownState) {
            shownState = state;
            Snapshot = loaded;
            Loaded?.Invoke();
            StateChanged?.Invoke();
            OverlayIconManager.Refresh(repository.Root);
        }
        // Here and not where the repository is opened: a newer refresh can take the place of the first one.
        if (tagsAreDue) {
            tagsAreDue = false;
            AskForTags();
        }
        Refreshed?.Invoke();
    }

    static string StateOf(RepositorySnapshot snapshot)
    {
        var text = new StringBuilder();
        foreach (var commit in snapshot.Commits)
            text.Append(commit.Hash);
        foreach (var reference in snapshot.Refs)
            text.Append(reference);
        foreach (var stash in snapshot.Stashes)
            text.Append(stash);
        foreach (var change in snapshot.WorkingTree.Changes)
            text.Append(change);
        return text.Append(snapshot.WorkingTree with { Changes = [] }).AppendJoin('\n', snapshot.Remotes).Append(snapshot.Pending).Append(snapshot.HasMore).ToString();
    }

    // Changing the repository

    /// <summary>Runs one command that changes the repository, and shows the result. Only in a trusted folder: git then runs the
    /// repository's own hooks and filters, and the programs its configuration names.</summary>
    /// <param name="what">For the status line, like "Push".</param>
    /// <param name="usesFiles">The command reads or writes the files of the working tree, so unsaved ones are saved first.</param>
    async Task<bool> ChangeAsync(string what, Func<GitRepository, CancellationToken, Task> change, bool usesFiles = true)
    {
        if (Repository is not { } repository || changing != null)
            return false;
        Done = null;
        ShowProblem(null);
        if (!DemandTrust(repository.Root))
            return false;
        if (usesFiles && !SaveFiles(repository.Root))
            return false;
        changing = new CancellationTokenSource();
        Busy = what + "…";
        StateChanged?.Invoke();
        bool wasPending = Snapshot?.Pending is not (null or PendingOperation.None);
        string? problem = null;
        try {
            await change(repository, changing.Token);
        } catch (OperationCanceledException) {
            problem = L("Cancelled", what);
        } catch (GitException ex) {
            problem = ex.Message;
        } finally {
            changing = null;
            Busy = null;
            StateChanged?.Invoke();
        }
        // Also after a failed one: a merge that stops at a conflict has changed files.
        if (usesFiles)
            ProjectChangeWatcher.RaiseImportsMayHaveChanged();
        if (problem != null)
            ShowProblem(problem);
        await RefreshAsync();
        // It stopped at a conflict, and that window is the place to go on.
        if (!wasPending && Snapshot?.Pending is not (null or PendingOperation.None))
            ChangesToolWindow.Show(false);
        return problem == null;
    }

    static bool IsTrusted(string root) => SD.GetService<IWorkspaceTrustService>() is not { IsEnabled: true } trust || trust.GetState(root) == TrustState.Trusted;

    /// <summary>False, with the reason as <see cref="Problem"/>, when the folder is not trusted.</summary>
    bool DemandTrust(string root)
    {
        if (IsTrusted(root))
            return true;
        ShowProblem(L("NotTrusted", root));
        untrustedFolder = root;
        return false;
    }

    /// <summary>Takes that message away once the folder is trusted.</summary>
    void TrustChanged()
    {
        if (untrustedFolder is { } root && IsTrusted(root))
            ShowProblem(null);
    }

    public void Cancel() => changing?.Cancel();

    static bool SaveFiles(string root)
    {
        var unsaved = SD.FileService.OpenedFiles.Where(file => file.IsDirty && !file.IsUntitled && FileUtility.IsBaseDirectory(root, file.FileName)).ToList();
        if (unsaved.Count == 0)
            return true;
        if (!Prompt.Confirm("Unsaved", L("UnsavedQuestion") + "\n\n"
            + string.Join("\n", unsaved.Take(10).Select(file => Path.GetFileName(file.FileName))) + (unsaved.Count > 10 ? "\n…" : "")))
            return false;
        foreach (var file in unsaved)
            file.SaveToDisk();
        return unsaved.All(file => !file.IsDirty);
    }
}
