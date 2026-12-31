using ICSharpCode.GitAddIn.Repositories;
using Xunit;

#pragma warning disable xUnit1051 // Each git command here ends by itself.

namespace OpenDevelop.Base.Tests;

/// <summary>Create Git Repository of the Git Changes window.</summary>
public class NewRepositoryTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("new-repository-").FullName;

    public void Dispose()
    {
        foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, true);
    }

    void Write(string file, string text = "x")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, file))!);
        File.WriteAllText(Path.Combine(folder, file), text);
    }

    [Fact]
    public async Task ItHasTheConfiguredBranch_NoCommit_AndLeavesOutWhatABuildWrites()
    {
        foreach (string file in (string[])["App.slnx", "App/App.csproj", "App/Program.cs", "App/bin/Debug/App.dll", "App/obj/project.assets.json", ".vs/a", ".od/b", "App/App.csproj.user"])
            Write(file);
        var repository = await NewRepository.CreateAsync(TemporaryRepository.Runner, folder);
        var snapshot = await repository.LoadAsync(new());
        Assert.Equal("main", snapshot.WorkingTree.Branch);
        Assert.Empty(snapshot.Commits);
        Assert.Empty(snapshot.Remotes);
        Assert.All(snapshot.WorkingTree.Changes, change => Assert.Equal(ChangeKind.Untracked, change.Kind));
        Assert.Equal([".gitignore", "App.slnx", "App/App.csproj", "App/Program.cs"], snapshot.WorkingTree.Changes.Select(change => change.Path).Order(StringComparer.Ordinal));
        Assert.DoesNotContain('\r', File.ReadAllText(Path.Combine(folder, ".gitignore")));

        await repository.StageAsync(snapshot.WorkingTree.Changes);
        await repository.CommitAsync("First\n\nMore", false);
        string head = Assert.Single((await repository.LoadAsync(new())).Commits).Hash;
        string[] described = (await repository.DescribeHeadAsync()).Split(' ', 2);
        Assert.StartsWith(described[0], head);
        Assert.Equal("First", described[1]);
    }

    [Fact]
    public async Task AnExistingIgnoreFile_IsKept()
    {
        Write(".gitignore", "mine");
        await NewRepository.CreateAsync(TemporaryRepository.Runner, folder);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(folder, ".gitignore")));
    }

    [Fact]
    public async Task InAnotherRepository_NothingIsMade()
    {
        await NewRepository.CreateAsync(TemporaryRepository.Runner, folder);
        string inner = Directory.CreateDirectory(Path.Combine(folder, "inner")).FullName;
        await Assert.ThrowsAsync<GitException>(() => NewRepository.CreateAsync(TemporaryRepository.Runner, inner));
        Assert.Empty(Directory.EnumerateFileSystemEntries(inner));
    }

    [Fact]
    public async Task WithoutGit_NothingIsMade()
    {
        await Assert.ThrowsAsync<GitException>(() => NewRepository.CreateAsync(new GitRunner(() => null), folder));
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder));
    }

    [Fact]
    public async Task InAFolderThatCannotBeWritten_NothingIsMade()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root")
            Assert.Skip("The folder can be written all the same.");
        var mode = File.GetUnixFileMode(folder);
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try {
            var problem = await Assert.ThrowsAsync<GitException>(() => NewRepository.CreateAsync(TemporaryRepository.Runner, folder));
            Assert.StartsWith("CreateFailed", problem.Message);
            Assert.Empty(Directory.EnumerateFileSystemEntries(folder));
        } finally {
            File.SetUnixFileMode(folder, mode);
        }
    }
}

public class EmbeddedGitNewRepositoryTests : NewRepositoryTests
{
    public EmbeddedGitNewRepositoryTests() => TemporaryRepository.Runner = EmbeddedGitStarter.Runner;
}
