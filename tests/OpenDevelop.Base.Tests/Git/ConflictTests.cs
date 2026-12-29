using ICSharpCode.GitAddIn.Repositories;
using Xunit;

#pragma warning disable xUnit1051 // Each git command here ends by itself.

namespace OpenDevelop.Base.Tests;

public class ConflictTests
{
    protected virtual bool HasRebase => true;

    const string Marked = "top\n<<<<<<< main\nleft\n=======\nright 1\nright 2\n>>>>>>> other\nend\n";

    [Theory]
    [InlineData(MergeChoice.Left, "top\nleft\nend\n")]
    [InlineData(MergeChoice.Right, "top\nright 1\nright 2\nend\n")]
    [InlineData(MergeChoice.Both, "top\nleft\nright 1\nright 2\nend\n")]
    public void Resolve_PutsTheChosenLinesInItsPlace(MergeChoice choice, string expected)
    {
        foreach (string newLine in new[] { "\n", "\r\n" }) {
            string text = Marked.Replace("\n", newLine);
            var conflict = Assert.Single(MarkedConflict.Find(text));
            Assert.Equal(expected.Replace("\n", newLine), text[..conflict.Start] + conflict.Resolve(text, choice) + text[conflict.End..]);
        }
    }

    [Fact]
    public void Find_LeavesOutTheCommonAncestor_AndTheLongerMarkersInIt()
    {
        string text = "<<<<<<< a\nL\n||||||| base\n<<<<<<<<< x\n1\n=========\n2\n>>>>>>>>> y\n=======\nR\n>>>>>>> b";
        var conflict = Assert.Single(MarkedConflict.Find(text));
        Assert.Equal("L\n", conflict.LeftOf(text));
        Assert.Equal("R\n", conflict.RightOf(text));
        Assert.Equal(text.Length, conflict.End);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Title\n=======\ntext\n")]
    [InlineData("<<<<<<< a\nL\n=======\nno end\n")]
    [InlineData("<<<<<<<a\nL\n=======\nR\n>>>>>>> b\n")]
    [InlineData(" <<<<<<< a\nL\n=======\nR\n>>>>>>> b\n")]
    public void Find_TakesNothingElseForAConflict(string text) => Assert.Empty(MarkedConflict.Find(text));

    [Fact]
    public async Task TwoConflicts_AreFoundInTheComparisonOfTheSides()
    {
        using var repo = new TemporaryRepository();
        // The line "same" is there often, and the sides also differ where git could merge.
        static string Text(string first, string second, string merged) => "same\n" + first + "same\n1\n2\n3\n" + merged + "\n4\n5\n6\nsame\n" + second + "same\n";
        repo.Commit("a.txt", Text("one\n", "two\n", "x"));
        repo.Git("checkout", "--quiet", "-b", "other");
        repo.Commit("a.txt", Text("one right\nmore\n", "two right\n", "x right"));
        repo.Git("checkout", "--quiet", "main");
        repo.Commit("a.txt", Text("one left\n", "", "x"));
        var git = await repo.OpenAsync();
        await Assert.ThrowsAsync<GitException>(() => git.MergeAsync("refs/heads/other", false, false));

        var file = Assert.Single(await git.GetConflictsAsync());
        var rows = FileDiff.Parse(await git.GetConflictDiffAsync(file.Left!, file.Right!))!.Rows;
        string text = repo.Read("a.txt");
        var conflicts = MarkedConflict.Find(text);
        Assert.Equal(2, conflicts.Count);
        var places = MarkedConflict.FindRows(text, conflicts, rows);
        Assert.Equal((1, 2), places[0]);
        Assert.Equal("two right", rows[places[1].Row].New!.Text);
        Assert.Null(rows[places[1].Row].Old);
        Assert.Equal(1, places[1].Count);
        Assert.Equal(new ConflictNames("main", "other"), await git.GetConflictNamesAsync(PendingOperation.Merge, "main"));
        Assert.Equal(Text("one left\n", "", "x"), await git.GetTextAsync(file.Left!));

        // An edited conflict has no place, and the next one still has.
        string edited = text.Replace("one left", "edited");
        var after = MarkedConflict.FindRows(edited, MarkedConflict.Find(edited), rows);
        Assert.Equal((-1, 0), after[0]);
        Assert.Equal(places[1], after[1]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Resolve_TakesOneSideOfWholeFiles_AlsoADeletion(bool left)
    {
        using var repo = new TemporaryRepository();
        repo.Write("gone left.txt", "base\n");
        repo.Write("gone right [1].txt", "base\n");
        repo.Commit("a.txt", "base\n");
        repo.Git("checkout", "--quiet", "-b", "other");
        repo.Write("gone left.txt", "right\n");
        File.Delete(Path.Combine(repo.Folder, "gone right [1].txt"));
        repo.Commit("a.txt", "right\n");
        repo.Git("checkout", "--quiet", "main");
        File.Delete(Path.Combine(repo.Folder, "gone left.txt"));
        repo.Write("gone right [1].txt", "left\n");
        repo.Commit("a.txt", "left\n");
        var git = await repo.OpenAsync();
        await Assert.ThrowsAsync<GitException>(() => git.MergeAsync("refs/heads/other", false, false));
        var changes = (await git.LoadAsync(new LoadOptions())).WorkingTree.Changes;
        Assert.Equal(3, changes.Count);
        Assert.All(changes, change => Assert.Equal(ChangeKind.Conflicted, change.Kind));

        await git.ResolveAsync(changes, left);

        Assert.Empty(await git.GetConflictsAsync());
        Assert.Equal(left ? "left\n" : "right\n", repo.Read("a.txt"));
        Assert.Equal(left, !File.Exists(Path.Combine(repo.Folder, "gone left.txt")));
        Assert.Equal(left, File.Exists(Path.Combine(repo.Folder, "gone right [1].txt")));
        await git.ContinueAsync(PendingOperation.Merge);
        Assert.Empty((await git.LoadAsync(new LoadOptions())).WorkingTree.Changes);
        // Git's list of the conflicts is a comment, not a part of the message.
        Assert.DoesNotContain("#", repo.Git("log", "-1", "--format=%B"));
    }

    [Fact]
    public async Task Names_OfARebase_TellWhichSideIsWhich()
    {
        Assert.SkipUnless(HasRebase, "This git has no rebase");
        using var repo = new TemporaryRepository();
        repo.Commit("a.txt", "base\n");
        repo.Git("checkout", "--quiet", "-b", "mine");
        repo.Commit("a.txt", "mine\n", "My change");
        repo.Git("checkout", "--quiet", "main");
        repo.Commit("a.txt", "main\n", "Main change");
        repo.Git("checkout", "--quiet", "mine");
        var git = await repo.OpenAsync();
        await Assert.ThrowsAsync<GitException>(() => git.RebaseAsync("refs/heads/main", false));
        var names = await git.GetConflictNamesAsync(PendingOperation.Rebase, null);
        Assert.Matches("^[0-9a-f]+ Main change$", names.Left);
        Assert.Matches("^[0-9a-f]+ My change$", names.Right);
        Assert.Equal("mine\n", await git.GetTextAsync(Assert.Single(await git.GetConflictsAsync()).Right!));
    }
}
