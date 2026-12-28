using System.Diagnostics;
using System.Runtime.CompilerServices;
using ICSharpCode.GitAddIn.Repositories;

#pragma warning disable xUnit1051 // Each git command here ends by itself.

namespace OpenDevelop.Base.Tests;

/// <summary>A new repository in the temporary folder, deleted at the end.</summary>
public sealed class TemporaryRepository : IDisposable
{
    static int clock = 1_700_000_000;

    /// <summary>The configuration of the user who runs the tests must not matter. The embedded git also reads that of the machine,
    /// where Git for Windows sets core.autocrlf.</summary>
    [ModuleInitializer]
    internal static void IsolateGit()
    {
        string config = Path.Combine(Path.GetTempPath(), "git-workbench-tests-" + Environment.ProcessId + ".gitconfig");
        File.WriteAllText(config, "[user]\n\tname = Tester\n\temail = tester@example.com\n[init]\n\tdefaultBranch = main\n[core]\n\tautocrlf = false\n[protocol \"file\"]\n\tallow = always\n");
        Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", config);
        Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", "1");
        AppDomain.CurrentDomain.ProcessExit += (_, _) => File.Delete(config);
    }

    static readonly AsyncLocal<GitRunner?> runner = new();

    /// <summary>What the test that is running reads and changes repositories with. <see cref="Git"/> is always the installed one.</summary>
    public static GitRunner Runner { get => runner.Value ?? new(); set => runner.Value = value; }

    public string Folder { get; } = Path.Combine(Path.GetTempPath(), "git-workbench-" + Guid.NewGuid().ToString("N"));

    public TemporaryRepository(string? cloneOf = null, bool bare = false)
    {
        Directory.CreateDirectory(Folder);
        if (cloneOf != null)
            Git("clone", "--quiet", cloneOf, ".");
        else if (bare)
            Git("init", "--quiet", "--bare");
        else
            Git("init", "--quiet");
    }

    public string Git(params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = Folder, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        // Each commit a second later, so that their order is certain.
        string date = Interlocked.Increment(ref clock) + " +0000";
        start.Environment["GIT_AUTHOR_DATE"] = start.Environment["GIT_COMMITTER_DATE"] = date;
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0 ? output.Trim() : throw new InvalidOperationException(string.Join(' ', arguments) + ": " + error.Result + output);
    }

    public void Write(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Folder, file))!);
        File.WriteAllText(Path.Combine(Folder, file), text);
    }

    public string Read(string file) => File.ReadAllText(Path.Combine(Folder, file));

    /// <summary>Commits a file and returns the hash.</summary>
    public string Commit(string file, string text, string? message = null)
    {
        Write(file, text);
        Git("add", "-A");
        Git("commit", "--quiet", "-m", message ?? "Change " + file);
        return Git("rev-parse", "HEAD");
    }

    public async Task<GitRepository> OpenAsync() => (await GitRepository.FindAsync(Runner, Folder))!;

    public void Dispose()
    {
        // The objects are read-only, which Windows does not delete.
        foreach (string file in Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(Folder, true);
    }
}
