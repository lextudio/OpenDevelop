#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.GitAddIn.Repositories;

namespace ICSharpCode.GitAddIn.Workbench;

// Which tags are on the remotes. Git keeps no record of it, unlike for branches, so the remotes are asked: when a repository is
// opened, after what talks to a remote anyway, and with Refresh. It goes on beside everything else and never asks the user.
partial class RepositorySession
{
    static readonly TimeSpan TagsTimeout = TimeSpan.FromSeconds(30);

    readonly Dictionary<string, IReadOnlyDictionary<string, string>> knownTags = new(StringComparer.Ordinal);
    CancellationTokenSource? askingForTags;

    /// <summary>What each remote answered last.</summary>
    public IReadOnlyList<RemoteTags> RemoteTags => (Snapshot?.Remotes ?? []).Select(remote => new RemoteTags(remote, knownTags.GetValueOrDefault(remote))).ToList();

    void ForgetTags()
    {
        askingForTags?.Cancel();
        // An answer that is there already is not for the next repository.
        askingForTags = null;
        knownTags.Clear();
    }

    /// <summary>Asks the remotes. Only in a trusted folder: the configuration can name the program that git connects with.</summary>
    void AskForTags() => Guard(async () => {
        if (Repository is not { } repository || Snapshot is not { } shown || !IsTrusted(repository.Root) || shown.Refs.All(reference => reference.Kind != RefKind.Tag))
            return;
        askingForTags?.Cancel();
        using var source = new CancellationTokenSource(TagsTimeout);
        askingForTags = source;
        try {
            var answers = await Task.WhenAll(shown.Remotes.Select(remote => AskAsync(remote, source.Token)));
            if (askingForTags != source)
                return;
            bool isNew = false;
            foreach (var (remote, tags) in answers) {
                // One that does not answer now may still be believed what it said before.
                if (tags == null || knownTags.TryGetValue(remote, out var known) && known.Count == tags.Count && !known.Except(tags).Any())
                    continue;
                knownTags[remote] = tags;
                isNew = true;
            }
            if (isNew)
                Loaded?.Invoke();
        } finally {
            if (askingForTags == source)
                askingForTags = null;
        }

        async Task<RemoteTags> AskAsync(string remote, CancellationToken token)
        {
            try {
                return new RemoteTags(remote, await repository.GetRemoteTagsAsync(remote, token));
            } catch (Exception ex) when (ex is GitException or OperationCanceledException) {
                // Being offline is no problem of the user's: the badge says that it is not known.
                return new RemoteTags(remote, null);
            }
        }
    });

    /// <summary>What the Refresh buttons do: also what is not on this computer.</summary>
    public void RefreshAll()
    {
        ShowProblem(null);
        if (Repository == null) {
            Start(null);
            return;
        }
        Refresh();
        AskForTags();
    }
}
