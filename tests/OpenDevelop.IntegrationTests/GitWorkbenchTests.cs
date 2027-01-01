using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// The Git Workbench and the Git Changes window in a real IDE, on a repository made for the test: the graph, the details and
/// changes of commits, a commit made in it, a conflict made outside the IDE, the merge editor, the commands of the Solution Explorer, and the refusal
/// to change a folder that is not trusted. The git commands themselves are covered by GitRepositoryTests and FileDiffTests.
/// </summary>
public sealed class GitWorkbenchTests(GitWorkbenchTests.SharedIde shared) : IClassFixture<GitWorkbenchTests.SharedIde>
{
    /// <summary>One IDE for the tests that need no special one. It opens other solutions than the shared application, so it is not that.</summary>
    public sealed class SharedIde : IAsyncLifetime
    {
        readonly string configuration = Directory.CreateTempSubdirectory("od-it-git-config-").FullName;

        internal IsolatedIde Ide { get; private set; } = null!;

        public async ValueTask InitializeAsync() => Ide = await IsolatedIde.StartAsync(configuration);

        public ValueTask DisposeAsync()
        {
            Ide.Dispose();
            DeleteFolder(configuration);
            return ValueTask.CompletedTask;
        }
    }

    IsolatedIde Ide => shared.Ide;

    static void DeleteFolder(string path)
    {
        try {
            // Git's object files are read-only, which Windows does not delete.
            foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories))
                file.IsReadOnly = false;
            Directory.Delete(path, recursive: true);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            // Something in the IDE still looks at it.
        }
    }

    /// <summary>main and topic both changed a.txt after their common commit; b.txt is not committed.</summary>
    sealed class Repository : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("od-git-workbench-").FullName;

        public Repository()
        {
            Make(Path);
            Commit("one\n", "First commit");
            Git("checkout", "-q", "-b", "topic");
            Commit("topic\n", "Work on the topic");
            Git("checkout", "-q", "main");
            Commit("main\n", "Work on main");
            File.WriteAllText(System.IO.Path.Combine(Path, "b.txt"), "new\n");
        }

        void Commit(string text, string message)
        {
            File.WriteAllText(System.IO.Path.Combine(Path, "a.txt"), text);
            Git("add", "a.txt");
            Git("commit", "-q", "-m", message);
        }

        /// <summary>An empty repository that does not depend on the user's configuration.</summary>
        public static void Make(string folder)
        {
            RunIn(folder, "init", "-q", "-b", "main");
            RunIn(folder, "config", "user.name", "Test Author");
            RunIn(folder, "config", "user.email", "test@example.com");
            RunIn(folder, "config", "commit.gpgsign", "false");
            RunIn(folder, "config", "core.autocrlf", "false");
        }

        public string Hash(string revision) => Git("rev-parse", revision).Trim();

        public string Git(params string[] arguments) => RunIn(Path, arguments);

        public static string RunIn(string folder, params string[] arguments)
        {
            var (code, output, error) = Start(folder, arguments);
            Assert.True(code == 0, "git " + string.Join(' ', arguments) + "\n" + output + error);
            return output;
        }

        public (int Code, string Output, string Error) Run(params string[] arguments) => Start(Path, arguments);

        static (int Code, string Output, string Error) Start(string folder, string[] arguments)
        {
            using var process = Process.Start(new ProcessStartInfo("git", arguments) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true })!;
            var error = process.StandardError.ReadToEndAsync();
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return (process.ExitCode, output, error.Result);
        }

        public void Dispose() => DeleteFolder(Path);
    }

    /// <summary>The view loads beside the main thread, so its state is asked for until it is as expected.</summary>
    static async Task<JsonElement> WaitAsync(IsolatedIde ide, string what, Func<JsonElement, bool> expected, string action = "od.git-workbench.state")
    {
        JsonElement state = default;
        for (int i = 0; i < 150; i++)
        {
            state = await ide.InvokeAsync(action);
            if (state.GetProperty("success").GetBoolean() && !state.GetProperty("busy").GetBoolean() && expected(state)) return state;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.Fail(what + " did not come:\n" + state);
        return state;
    }

    /// <summary>The same for the Git Changes window.</summary>
    static Task<JsonElement> WaitForChangesAsync(IsolatedIde ide, string what, Func<JsonElement, bool> expected) => WaitAsync(ide, what, expected, "od.git-workbench.changes");

    static string[] Strings(JsonElement state, string name) => state.GetProperty(name).EnumerateArray().Select(item => item.GetString()!).ToArray();

    static string[] Subjects(JsonElement state) => state.GetProperty("rows").EnumerateArray().Select(row => row.GetProperty("subject").GetString()!).ToArray();

    static async Task<JsonElement> OpenAsync(IsolatedIde ide, Repository repository)
    {
        await ide.InvokeAsync("od.git-workbench.open", repository.Path);
        return await WaitAsync(ide, "The repository", state => Strings(state, "files").Contains("U b.txt"));
    }

    [Fact]
    public async Task PartOfAFile_IsStagedAndUnstaged()
    {
        using var repository = new Repository();
        File.WriteAllText(System.IO.Path.Combine(repository.Path, "a.txt"), "changed\nadded\n");
        await OpenAsync(Ide, repository);
        await Ide.InvokeAsync("od.git-workbench.select", "");
        await WaitAsync(Ide, "The uncommitted files", state => Strings(state, "files").Contains("M a.txt"));
        await Ide.InvokeAsync("od.git-workbench.show-diff", "a.txt");
        Task<JsonElement> WaitForDiffAsync(string what, params string[] rows)
            => WaitAsync(Ide, what, state => state.GetProperty("success").GetBoolean() && Strings(state, "rows").SequenceEqual(rows), "od.git-workbench.diff");
        var diff = await WaitForDiffAsync("Both changes", "0: main → changed", "0: ∅ → added");
        Assert.True(diff.GetProperty("canBeSplit").GetBoolean(), diff.ToString());
        // The buttons are placed once the lines are laid out.
        await WaitAsync(Ide, "The buttons beside the change", state => Strings(state, "tools").SequenceEqual(["Stage This Change, Discard This Change…"]), "od.git-workbench.diff");

        await Ide.InvokeAsync("od.git-workbench.diff-apply", "1");
        await WaitForDiffAsync("The change that is left", "0: main → changed", "added");
        Assert.Equal("main\nadded\n", repository.Git("show", ":a.txt").ReplaceLineEndings("\n"));
        await WaitForChangesAsync(Ide, "The file on both sides", state => Strings(state, "staged").Contains("M a.txt") && Strings(state, "unstaged").Contains("M a.txt"));
        await Ide.InvokeAsync("od.close-active-view");
    }

    [Fact]
    public async Task SolutionExplorerCommands_ShowTheChanges()
    {
        string folder = Directory.CreateTempSubdirectory("od-git-workbench-solution-").FullName;
        try
        {
            GitFixtureTemplate.Write(folder);
            Repository.Make(folder);
            Repository.RunIn(folder, "add", ".");
            Repository.RunIn(folder, "commit", "-q", "-m", "First commit");
            File.WriteAllText(System.IO.Path.Combine(folder, "GitFixtureApp", "Modified.cs"), "class Modified;\n");
            Assert.True((await Ide.InvokeAsync("od.open-solution", System.IO.Path.Combine(folder, "GitFixture.sln"))).GetProperty("success").GetBoolean());
            async Task InvokeAsync(string command, string kind, string node)
            {
                var answer = await Ide.InvokeAsync("od.project-browser.invoke-context-menu", kind, "ICSharpCode.GitAddIn." + command, node);
                Assert.True(answer.GetProperty("started").GetBoolean(), answer.ToString());
            }

            await InvokeAsync("GitDiffCommand", "File", "Modified.cs");
            var diff = await WaitAsync(Ide, "The changes of the file", state => state.GetProperty("success").GetBoolean() && Strings(state, "rows").Any(row => row.EndsWith("class Modified;")), "od.git-workbench.diff");
            Assert.Equal("Modified.cs (changes)", diff.GetProperty("title").GetString());

            await InvokeAsync("GitCommitCommand", "Project", "GitFixtureApp");
            var changes = await WaitForChangesAsync(Ide, "The window with the changes", state => state.GetProperty("visible").GetBoolean() && Strings(state, "unstaged").Contains("M GitFixtureApp/Modified.cs"));
            Assert.Empty(Strings(changes, "staged"));

            await InvokeAsync("ShowInGitWorkbenchCommand", "File", "Clean.cs");
            await WaitAsync(Ide, "The graph", state => Subjects(state).Contains("First commit"));
        }
        finally
        {
            await Ide.InvokeAsync("od.close-solution");
            DeleteFolder(folder);
        }
    }

    [Fact]
    public async Task Tags_TellWhetherTheyArePushed()
    {
        using var repository = new Repository();
        string remote = Directory.CreateTempSubdirectory("od-git-workbench-remote-").FullName;
        try
        {
            repository.Git("init", "-q", "--bare", remote);
            repository.Git("remote", "add", "origin", remote);
            repository.Git("tag", "v1");
            repository.Git("tag", "v2");
            repository.Git("push", "-q", "-u", "origin", "main", "v1");
            await OpenAsync(Ide, repository);
            string[] Badges(JsonElement state) => state.GetProperty("rows").EnumerateArray().SelectMany(row => Strings(row, "badges")).ToArray();
            await WaitAsync(Ide, "The tags of the remote", state => Badges(state) is var badges
                && badges.Contains("main | origin") && badges.Contains("v1 | origin") && badges.Contains("v2 | ↑"));
            // Only a tag that is there can be deleted there.
            string[] items = Strings(await Ide.InvokeAsync("od.git-workbench.menu", repository.Hash("main"), ""), "items");
            Assert.Contains("v1/Delete on origin…", items);
            Assert.DoesNotContain("v2/Delete on origin…", items);
            await Ide.InvokeAsync("od.close-active-view");
        }
        finally
        {
            DeleteFolder(remote);
        }
    }

    [Fact]
    public async Task GraphDetailsCommitAndConflict()
    {
        using var repository = new Repository();
        var state = await OpenAsync(Ide, repository);
        Assert.Equal("main", state.GetProperty("branch").GetString());
        string[] subjects = Subjects(state);
        Assert.Equal(4, subjects.Length);
        Assert.Equal("Uncommitted changes (1)", subjects[0]);
        Assert.Equal("First commit", subjects[3]);
        // The two branches are beside each other.
        Assert.Equal(2, state.GetProperty("rows").EnumerateArray().Max(row => row.GetProperty("width").GetInt32()));

        string topic = repository.Hash("topic"), main = repository.Hash("main");
        await Ide.InvokeAsync("od.git-workbench.select", topic);
        state = await WaitAsync(Ide, "The details", state => state.GetProperty("details").GetString()!.Contains("Work on the topic"));
        Assert.Contains("Test Author", state.GetProperty("details").GetString());
        Assert.Equal(["M a.txt"], Strings(state, "files"));

        var shown = await Ide.InvokeAsync("od.git-workbench.show-diff", "a.txt");
        Assert.True(shown.GetProperty("success").GetBoolean(), shown.ToString());
        var diff = await WaitAsync(Ide, "The changes of the file", state => state.GetProperty("success").GetBoolean() && Strings(state, "rows").Length > 0, "od.git-workbench.diff");
        Assert.Equal(["0: one → topic"], Strings(diff, "rows"));
        // A commit is not changed.
        Assert.False(diff.GetProperty("canBeSplit").GetBoolean(), diff.ToString());
        await Ide.InvokeAsync("od.git-workbench.open", repository.Path);

        var menu = await Ide.InvokeAsync("od.git-workbench.menu", topic, "");
        Assert.Contains("topic/Check Out", Strings(menu, "items"));
        Assert.Contains("Cherry-Pick…", Strings(menu, "items"));

        await Ide.InvokeAsync("od.git-workbench.select", topic + " " + main);
        await WaitAsync(Ide, "The comparison", state => state.GetProperty("details").GetString()!.StartsWith("From: ") && Strings(state, "files").Length == 1);

        // The window at the side shows the same repository.
        var changes = await WaitForChangesAsync(Ide, "The changes", state => state.GetProperty("visible").GetBoolean() && Strings(state, "unstaged").Length == 1);
        Assert.Equal("main", changes.GetProperty("branch").GetString());
        Assert.Equal(["U b.txt"], Strings(changes, "unstaged"));
        Assert.Empty(Strings(changes, "staged"));
        Assert.False(changes.GetProperty("canCommit").GetBoolean(), changes.ToString());

        await Ide.InvokeAsync("od.git-workbench.commit", "Commit from the IDE");
        await WaitAsync(Ide, "The commit", state => Subjects(state)[0] == "Commit from the IDE");
        Assert.Equal("Commit from the IDE", repository.Git("log", "-1", "--format=%s").Trim());
        Assert.Equal("", repository.Git("status", "--porcelain"));

        // Made outside the IDE; nothing asks the view to refresh.
        Assert.NotEqual(0, repository.Run("merge", "topic").Code);
        // A refresh during the merge can see the operation before the files; the next one has both.
        await WaitAsync(Ide, "The conflict", state => state.GetProperty("pending").GetString() == "Merge" && Subjects(state)[0].StartsWith("Uncommitted changes"));
        changes = await WaitForChangesAsync(Ide, "The file in conflict", state => Strings(state, "unstaged").Contains("! a.txt"));
        Assert.Equal("", changes.GetProperty("message").GetString());

        // The window works without the graph.
        await Ide.InvokeAsync("od.close-active-view");
        repository.Git("merge", "--abort");
        await WaitForChangesAsync(Ide, "The end of the merge", state => state.GetProperty("pending").GetString() == "None" && Strings(state, "unstaged").Length == 0);
    }

    [Fact]
    public async Task MergeEditor_ResolvesAConflict()
    {
        using var repository = new Repository();
        await OpenAsync(Ide, repository);
        repository.Git("add", "-A");
        repository.Git("commit", "--quiet", "-m", "Add a file");
        Assert.NotEqual(0, repository.Run("merge", "topic").Code);
        await WaitForChangesAsync(Ide, "The file in conflict", state => Strings(state, "unstaged").Contains("! a.txt"));

        await Ide.InvokeAsync("od.git-workbench.merge", "a.txt");
        var merge = await WaitAsync(Ide, "The merge editor", state => state.GetProperty("success").GetBoolean() && state.GetProperty("conflicts").GetInt32() == 1, "od.git-workbench.merge");
        Assert.Equal("Left: main", merge.GetProperty("left").GetString());
        Assert.Equal("Right: topic", merge.GetProperty("right").GetString());
        Assert.Equal([0], merge.GetProperty("rows").EnumerateArray().Select(row => row.GetInt32()));
        Assert.False(merge.GetProperty("canResolve").GetBoolean());

        Assert.True((await Ide.InvokeAsync("od.git-workbench.merge-choose", 0, "Right")).GetProperty("success").GetBoolean());
        await WaitAsync(Ide, "The end of the conflict", state => state.GetProperty("canResolve").GetBoolean(), "od.git-workbench.merge");
        Assert.True((await Ide.InvokeAsync("od.git-workbench.merge-finish")).GetProperty("success").GetBoolean());
        await WaitForChangesAsync(Ide, "The resolved file", state => Strings(state, "unstaged").Length == 0 && !state.GetProperty("busy").GetBoolean());
        Assert.Equal("", repository.Git("ls-files", "--unmerged"));
        Assert.Equal(repository.Git("show", "topic:a.txt"), repository.Git("show", ":a.txt"));
        repository.Git("merge", "--abort");
    }

    [Fact]
    public async Task FolderThatIsNotTrusted_IsShownButNotChanged()
    {
        using var repository = new Repository();
        // OD_TEST_MODE alone has workspace trust off.
        string configuration = Directory.CreateTempSubdirectory("od-it-git-config-").FullName;
        using var ide = await IsolatedIde.StartAsync(configuration, new Dictionary<string, string?> { ["OD_WORKSPACE_TRUST"] = "1" });
        await OpenAsync(ide, repository);
        string before = repository.Hash("HEAD");
        await ide.InvokeAsync("od.git-workbench.commit", "Must not be made");
        await WaitAsync(ide, "The refusal", state => state.GetProperty("problem").GetString()!.Contains("not a trusted folder"));
        // What the user wrote is not lost.
        Assert.Equal("Must not be made", (await ide.InvokeAsync("od.git-workbench.changes")).GetProperty("message").GetString());
        Assert.Equal(before, repository.Hash("HEAD"));
        Assert.Equal("?? b.txt", repository.Git("status", "--porcelain").Trim());
        ide.Dispose();
        DeleteFolder(configuration);
    }
}
