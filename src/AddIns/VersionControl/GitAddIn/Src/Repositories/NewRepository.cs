#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.GitAddIn.Repositories;

/// <summary>Makes a repository in the folder of a solution that has none.</summary>
public static class NewRepository
{
    /// <summary>What a new repository leaves out: what a build, a test run, NuGet and the IDEs write, and settings of one user.</summary>
    internal const string IgnoreFile = """
        # What a build makes
        [Bb]in/
        [Oo]bj/
        *.binlog

        # Results of tests
        [Tt]est[Rr]esults/
        *.trx
        *.coverage

        # Settings and caches of one user or one IDE
        .od/
        .vs/
        .idea/
        *.user
        *.suo

        # Packages
        *.nupkg
        *.snupkg
        node_modules/

        # The system
        .DS_Store
        Thumbs.db

        """;

    /// <summary>Makes the repository, with the first branch that git is configured for, and a .gitignore unless the folder has one.
    /// Nothing is staged or committed. When it fails, what it made is taken away again.</summary>
    /// <exception cref="GitException">Why there is no new repository.</exception>
    public static async Task<GitRepository> CreateAsync(GitRunner git, string folder, CancellationToken cancellationToken = default)
    {
        // git would make one inside the other without a word.
        if (GitRepository.FindRoot(folder) is { } parent)
            throw new GitException(Texts.L("CreateInRepository", folder, parent));
        string ignoreFile = Path.Combine(folder, ".gitignore"), data = Path.Combine(folder, ".git");
        bool wroteIgnoreFile = false;
        try {
            // First, as it also tells whether the folder can be written.
            if (!Path.Exists(ignoreFile)) {
                using var writer = new StreamWriter(new FileStream(ignoreFile, FileMode.CreateNew));
                wroteIgnoreFile = true;
                await writer.WriteAsync(IgnoreFile.ReplaceLineEndings("\n")).ConfigureAwait(false);
            }
            var result = await git.RunAsync(folder, ["init", "--quiet"], readOnly: false, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!result.Success)
                throw new GitException(result.Problem);
            return await GitRepository.FindAsync(git, folder, cancellationToken).ConfigureAwait(false) ?? throw new GitException(result.Problem);
        } catch (Exception ex) {
            TakeAway(wroteIgnoreFile ? ignoreFile : null, data);
            if (ex is IOException or UnauthorizedAccessException)
                throw new GitException(Texts.L("CreateFailed", folder, ex.Message));
            throw;
        }
    }

    /// <param name="data">The folder .git, which was not there before.</param>
    static void TakeAway(string? ignoreFile, string data)
    {
        try {
            if (ignoreFile != null)
                File.Delete(ignoreFile);
            if (Directory.Exists(data))
                Directory.Delete(data, true);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            // The reason why it failed matters more.
        }
    }
}
