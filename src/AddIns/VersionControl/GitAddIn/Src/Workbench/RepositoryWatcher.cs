#nullable enable
using System;
using System.IO;
using System.Threading;
using ICSharpCode.SharpDevelop;
using ICSharpCode.GitAddIn.Repositories;

namespace ICSharpCode.GitAddIn.Workbench;

/// <summary>Tells when HEAD, the index or a branch changed, whoever changed it, and after <see cref="Touch"/>. One git command writes several files, so the
/// event comes once things are quiet, on a background thread.</summary>
sealed class RepositoryWatcher : IDisposable
{
    readonly IFileWatcher?[] watchers;
    readonly Timer quiet;
    volatile bool disposed;

    public event Action? Changed;

    public RepositoryWatcher(GitRepository repository)
    {
        quiet = new Timer(_ => {
            if (!disposed)
                Changed?.Invoke();
        });
        watchers = [
            Watch(repository.GitDirectory, false),
            repository.CommonDirectory == repository.GitDirectory ? null : Watch(repository.CommonDirectory, false),
            Watch(Path.Combine(repository.CommonDirectory, "refs"), true),
        ];
    }

    IFileWatcher? Watch(string folder, bool recursive)
    {
        IFileWatcher? watcher = null;
        try {
            watcher = FileWatchers.Create(folder);
            watcher.IncludeSubdirectories = recursive;
            watcher.Changed += OnChanged;
            watcher.Created += OnChanged;
            watcher.Deleted += OnChanged;
            watcher.Renamed += OnChanged;
            watcher.EnableRaisingEvents = true;
            return watcher;
        } catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) {
            // The Refresh button still works.
            watcher?.Dispose();
            return null;
        }
    }

    void OnChanged(object sender, FileSystemEventArgs e)
    {
        if (e.Name != null && !e.Name.EndsWith(".lock", StringComparison.Ordinal))
            Touch();
    }

    /// <summary>Something changed that is not watched, like a file of the working tree.</summary>
    public void Touch()
    {
        if (disposed)
            return;
        try {
            quiet.Change(400, Timeout.Infinite);
        } catch (ObjectDisposedException) {
        }
    }

    public void Dispose()
    {
        disposed = true;
        foreach (var watcher in watchers)
            watcher?.Dispose();
        quiet.Dispose();
    }
}
