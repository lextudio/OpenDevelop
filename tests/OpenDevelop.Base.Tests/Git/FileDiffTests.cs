using System.Text;
using ICSharpCode.GitAddIn.Repositories;
using Xunit;

#pragma warning disable xUnit1051 // Each git command here ends by itself.

namespace OpenDevelop.Base.Tests;

public class FileDiffTests
{
    static readonly LoadOptions Defaults = new();

    static async Task<FileDiff> DiffAsync(GitRepository git, ChangeArea area, string path = "a.txt")
    {
        var change = (await git.LoadAsync(Defaults)).WorkingTree.Changes.Single(change => change.Area == area && change.Path == path);
        return FileDiff.Parse(await git.GetWorkingDiffAsync(change))!;
    }

    static HashSet<int> Block(FileDiff diff, int block) => Enumerable.Range(0, diff.Rows.Count).Where(i => diff.Rows[i].Block == block).ToHashSet();

    static string Index(TemporaryRepository repo, string path = "a.txt")
    {
        // As a file, because the text must not be trimmed.
        repo.Git("cat-file", "-e", ":" + path);
        repo.Git("checkout-index", "--force", "--prefix=.git/out/", "--", path);
        return repo.Read(".git/out/" + path);
    }

    [Fact]
    public async Task Rows_AreTheWholeFileSideBySide()
    {
        using var repo = new TemporaryRepository();
        repo.Commit("a.txt", "1\n2\n3\n4\n5\n6\n7\n8\n9\n");
        repo.Write("a.txt", "1\nzwei\n2b\n3\n4\n5\n6\n7\n9");
        var diff = await DiffAsync(await repo.OpenAsync(), ChangeArea.Unstaged);
        Assert.Equal(["1|1", "2|zwei*", "|2b*", "3|3", "4|4", "5|5", "6|6", "7|7", "8|9*", "9|*"],
            diff.Rows.Select(row => row.Old?.Text + "|" + row.New?.Text + (row.IsChanged ? "*" : "")));
        Assert.Equal(2, diff.BlockCount);
        Assert.True(diff.Rows[8].New!.IsOpen);
        Assert.False(diff.Rows[9].Old!.IsOpen);
        Assert.Equal(9, diff.Rows[8].New!.Number);
        Assert.True(diff.CanBeSplit);
    }

    [Fact]
    public async Task ConfigurationOfTheUser_DoesNotMatter()
    {
        using var repo = new TemporaryRepository();
        repo.Commit("a.txt", "1\n\n3  \n\n5\n");
        foreach (string setting in (string[])["diff.noprefix=true", "diff.mnemonicPrefix=true", "diff.suppressBlankEmpty=true", "diff.context=0", "apply.whitespace=fix", "apply.ignoreWhitespace=change", "core.whitespace=trailing-space"])
            repo.Git("config", setting.Split('=')[0], setting.Split('=')[1]);
        repo.Write("a.txt", "one  \n\n3  \n\nfive\t\n");
        var git = await repo.OpenAsync();
        var diff = await DiffAsync(git, ChangeArea.Unstaged);
        Assert.Equal(5, diff.Rows.Count);
        await git.ApplyAsync(diff.MakePatch(Block(diff, 0), PartialChange.Stage)!, PartialChange.Stage);
        Assert.Equal("one  \n\n3  \n\n5\n", Index(repo));
    }

    [Fact]
    public async Task OneLineOfABlock_IsStagedWhereItIsShown()
    {
        using var repo = new TemporaryRepository();
        repo.Commit("a.txt", "a\nb\nc\n");
        repo.Write("a.txt", "A\nB\nC\n");
        var git = await repo.OpenAsync();
        var diff = await DiffAsync(git, ChangeArea.Unstaged);
        await git.ApplyAsync(diff.MakePatch(new HashSet<int> { 1 }, PartialChange.Stage)!, PartialChange.Stage);
        Assert.Equal("a\nB\nc\n", Index(repo));
        Assert.Null(diff.MakePatch(new HashSet<int>(), PartialChange.Stage));
    }

    [Theory]
    [InlineData("a b.txt")]
    [InlineData("ü/中文 \"x\".txt")]
    [InlineData("tab\there.txt")]
    public async Task NewAndDeletedFiles_CanBeSplit(string path)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() && path.AsSpan().IndexOfAny("\"\t") >= 0, "No such file name on Windows");
        using var repo = new TemporaryRepository();
        repo.Commit("other.txt", "x");
        repo.Write(path, "1\n2\n3");
        var git = await repo.OpenAsync();
        // A new file, of which the index gets one line and then loses another.
        var diff = await DiffAsync(git, ChangeArea.Unstaged, path);
        await git.ApplyAsync(diff.MakePatch(new HashSet<int> { 0, 2 }, PartialChange.Stage)!, PartialChange.Stage);
        Assert.Equal("1\n3", Index(repo, path));
        diff = await DiffAsync(git, ChangeArea.Staged, path);
        await git.ApplyAsync(diff.MakePatch(new HashSet<int> { 1 }, PartialChange.Unstage)!, PartialChange.Unstage);
        Assert.Equal("1\n", Index(repo, path));
        Assert.Equal("1\n2\n3", repo.Read(path));

        // A deleted file, of which lines come back.
        repo.Git("add", "-A");
        repo.Git("commit", "--quiet", "-m", "Add");
        File.Delete(Path.Combine(repo.Folder, path));
        diff = await DiffAsync(git, ChangeArea.Unstaged, path);
        await git.ApplyAsync(diff.MakePatch(new HashSet<int> { 1 }, PartialChange.Discard)!, PartialChange.Discard);
        Assert.Equal("2\n", repo.Read(path));
        repo.Git("rm", "--quiet", "--cached", "--", path);
        diff = await DiffAsync(git, ChangeArea.Staged, path);
        await git.ApplyAsync(diff.MakePatch(new HashSet<int> { 2 }, PartialChange.Unstage)!, PartialChange.Unstage);
        Assert.Equal("3", Index(repo, path));
    }

    [Fact]
    public async Task PartOfARenamedFile_IsUnstagedWithoutTheName()
    {
        using var repo = new TemporaryRepository();
        repo.Commit("old.txt", "1\n2\n3\n4\n5\n6\n7\n8\n9\n");
        repo.Git("mv", "old.txt", "new.txt");
        repo.Write("new.txt", "one\n2\n3\n4\n5\n6\n7\n8\nnine\n");
        repo.Git("add", "-A");
        var git = await repo.OpenAsync();
        var diff = await DiffAsync(git, ChangeArea.Staged, "new.txt");
        Assert.Equal(2, diff.BlockCount);
        await git.ApplyAsync(diff.MakePatch(Block(diff, 0), PartialChange.Unstage)!, PartialChange.Unstage);
        Assert.Equal("1\n2\n3\n4\n5\n6\n7\n8\nnine\n", Index(repo, "new.txt"));
        Assert.Equal("new.txt", repo.Git("ls-files"));
    }

    [Theory]
    [InlineData("false")]
    [InlineData("true")]
    public async Task CarriageReturns_AreKept(string autocrlf)
    {
        using var repo = new TemporaryRepository();
        repo.Git("config", "core.autocrlf", autocrlf);
        repo.Commit("a.txt", "1\r\n2\r\n3\r\n4\r\n5\r\n6\r\n7\r\n8\r\n9\r\n");
        repo.Write("a.txt", "one\r\n2\r\n3\r\n4\r\n5\r\n6\r\n7\r\n8\r\nnine\r\n");
        var git = await repo.OpenAsync();
        var diff = await DiffAsync(git, ChangeArea.Unstaged);
        await git.ApplyAsync(diff.MakePatch(Block(diff, 0), PartialChange.Stage)!, PartialChange.Stage);
        diff = await DiffAsync(git, ChangeArea.Unstaged);
        await git.ApplyAsync(diff.MakePatch(Block(diff, 0), PartialChange.Discard)!, PartialChange.Discard);
        Assert.Equal("one\r\n2\r\n3\r\n4\r\n5\r\n6\r\n7\r\n8\r\n9\r\n", repo.Read("a.txt"));
        Assert.DoesNotContain((await git.LoadAsync(Defaults)).WorkingTree.Changes, change => change.Area == ChangeArea.Unstaged);
    }

    [Fact]
    public async Task WhatHasNoLines_IsNotADiff()
    {
        using var repo = new TemporaryRepository();
        File.WriteAllBytes(Path.Combine(repo.Folder, "data.bin"), [0, 1, 2]);
        File.WriteAllBytes(Path.Combine(repo.Folder, "latin.txt"), Encoding.Latin1.GetBytes("ä\nb\n"));
        repo.Commit("a.txt", "1\n");
        File.WriteAllBytes(Path.Combine(repo.Folder, "data.bin"), [0, 1, 3]);
        File.WriteAllBytes(Path.Combine(repo.Folder, "latin.txt"), Encoding.Latin1.GetBytes("ä\nc\n"));
        var git = await repo.OpenAsync();
        var changes = (await git.LoadAsync(Defaults)).WorkingTree.Changes;
        Assert.Null(FileDiff.Parse(await git.GetWorkingDiffAsync(changes.Single(change => change.Path == "data.bin"))));
        // Shown, but a patch would not have the same bytes.
        Assert.False((await DiffAsync(git, ChangeArea.Unstaged, "latin.txt")).CanBeSplit);
        Assert.Null(FileDiff.Parse(""));
    }

    [Fact]
    public async Task StaleDiff_IsRefused()
    {
        using var repo = new TemporaryRepository();
        repo.Commit("a.txt", "1\n2\n3\n");
        repo.Write("a.txt", "1\nzwei\n3\n");
        var git = await repo.OpenAsync();
        var diff = await DiffAsync(git, ChangeArea.Unstaged);
        repo.Write("a.txt", "1\ndeux\n3\n");
        await Assert.ThrowsAsync<GitException>(() => git.ApplyAsync(diff.MakePatch(Block(diff, 0), PartialChange.Discard)!, PartialChange.Discard));
        Assert.Equal("1\ndeux\n3\n", repo.Read("a.txt"));
    }

    /// <summary>Any choice of rows gives exactly the text that the choice describes, for files of all kinds.</summary>
    [Fact]
    public async Task AnyChoice_GivesTheExpectedText()
    {
        using var repo = new TemporaryRepository();
        var random = new Random(20261227);
        string RandomText()
        {
            string[] lines = Enumerable.Range(0, random.Next(0, 16)).Select(_ => random.Next(6) switch { 0 => "", 1 => "--- x", 2 => "+++ y", 3 => "@@ -1 +1 @@", _ => ((char)('a' + random.Next(4))).ToString() }).ToArray();
            return string.Join("\n", lines) + (random.Next(2) == 0 && lines.Length > 0 ? "\n" : "");
        }
        repo.Commit("a.txt", "start\n");
        var git = await repo.OpenAsync();
        int tried = 0;
        for (int i = 0; i < 120; i++) {
            string old = RandomText(), @new = RandomText();
            repo.Write("a.txt", old);
            repo.Git("add", "a.txt");
            repo.Write("a.txt", @new);
            string text = await git.GetWorkingDiffAsync(new FileChange(ChangeKind.Modified, ChangeArea.Unstaged, "a.txt"));
            if (FileDiff.Parse(text) is not { } diff)
                continue;
            var change = i % 2 == 0 ? PartialChange.Stage : PartialChange.Discard;
            var chosen = Enumerable.Range(0, diff.Rows.Count).Where(_ => random.Next(2) == 0).ToHashSet();
            if (diff.MakePatch(chosen, change) is not { } patch)
                continue;
            tried++;
            await git.ApplyAsync(patch, change);
            var expected = diff.Rows.Select((row, j) => chosen.Contains(j) == (change == PartialChange.Stage) ? row.New : row.Old).OfType<DiffLine>().ToList();
            string result = change == PartialChange.Stage ? Index(repo) : repo.Read("a.txt");
            string wanted = string.Concat(expected.Select((line, j) => line.Text + (line.IsOpen && j == expected.Count - 1 ? "" : "\n")));
            Assert.True(wanted == result, "Round " + i + "\nOld:\n" + old + "\nNew:\n" + @new + "\nChosen: " + string.Join(",", chosen) + "\nPatch:\n" + patch + "\nResult:\n" + result);
        }
        Assert.True(tried > 80, tried + " tried");
    }

    [Theory]
    [InlineData("int a = 1;", "int b = 1;", 4, 5, 5)]
    [InlineData("aa", "aaa", 2, 2, 3)]
    [InlineData("", "x", 0, 0, 1)]
    [InlineData("same", "same", 4, 4, 4)]
    public void Difference_IsWhatIsNotInCommon(string old, string @new, int start, int oldEnd, int newEnd)
        => Assert.Equal((start, oldEnd, newEnd), FileDiff.FindDifference(old, @new));
}
