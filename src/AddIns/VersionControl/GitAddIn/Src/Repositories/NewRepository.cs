#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.GitAddIn.Repositories;

/// <summary>Makes a repository in the folder of a solution that has none.</summary>
public static class NewRepository
{
    /// <summary>Makes the repository, with the first branch that git is configured for, and a .gitignore unless the folder has one.
    /// Nothing is staged or committed. When it fails or is canceled, what it made is taken away again.</summary>
    /// <param name="createIgnoreFile">Puts a .gitignore into the folder, or returns why it did not. The repository stays without one then.</param>
    /// <returns>Null, or why there is no .gitignore.</returns>
    /// <exception cref="GitException">Why there is no new repository.</exception>
    public static async Task<string?> CreateAsync(GitRunner git, string folder, Func<string, CancellationToken, Task<string?>> createIgnoreFile, CancellationToken cancellationToken = default)
    {
        // git would make one inside the other without a word.
        if (GitRepository.FindRoot(folder) is { } parent)
            throw new GitException(Texts.L("CreateInRepository", folder, parent));
        try {
            var result = await git.RunAsync(folder, ["init", "--quiet"], readOnly: false, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!result.Success)
                throw new GitException(Texts.L("CreateFailed", folder, result.Problem));
            return Path.Exists(Path.Combine(folder, ".gitignore")) ? null : await createIgnoreFile(folder, cancellationToken).ConfigureAwait(false);
        } catch {
            TakeAway(Path.Combine(folder, ".git"));
            throw;
        }
    }

    /// <param name="data">The folder .git, which was not there before.</param>
    static void TakeAway(string data)
    {
        try {
            if (Directory.Exists(data))
                Directory.Delete(data, true);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            // The reason why it failed matters more.
        }
    }
}
