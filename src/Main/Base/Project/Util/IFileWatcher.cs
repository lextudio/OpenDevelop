#nullable enable
using System;
using System.ComponentModel;
using System.IO;

namespace ICSharpCode.SharpDevelop;

/// <summary>
/// Makes the watchers through which the IDE notices files changed by other programs. Where the operating system reports no
/// changes, register one with <c>SD.Services.AddService(typeof(IFileWatcherSource), ...)</c>; without one,
/// <see cref="FileWatchers"/> uses the system's <see cref="FileSystemWatcher"/>.
/// </summary>
public interface IFileWatcherSource
{
	/// <summary>A watcher that is not started and has no path yet. May be called from any thread.</summary>
	IFileWatcher CreateWatcher();
}

/// <summary>The members of <see cref="FileSystemWatcher"/> that the IDE uses, with the same meaning and the same defaults.</summary>
/// <remarks>
/// The sender of every event is the watcher itself. Events arrive on any thread, or through <see cref="SynchronizingObject"/> when it
/// is set. Setting <see cref="Path"/> or starting may throw what <see cref="FileSystemWatcher"/> throws, for example for a directory
/// that does not exist. A source that cannot tell a rename reports the old file as deleted and the new one as created.
/// </remarks>
public interface IFileWatcher : IDisposable
{
	string Path { get; set; }
	string Filter { get; set; }
	NotifyFilters NotifyFilter { get; set; }
	bool IncludeSubdirectories { get; set; }
	ISynchronizeInvoke? SynchronizingObject { get; set; }

	/// <summary>Starts and stops the watcher.</summary>
	bool EnableRaisingEvents { get; set; }

	event FileSystemEventHandler? Changed;
	event FileSystemEventHandler? Created;
	event FileSystemEventHandler? Deleted;
	event RenamedEventHandler? Renamed;

	/// <summary>Changes may have been lost, or the watcher stopped; see <see cref="FileSystemWatcherRecovery"/>.</summary>
	event ErrorEventHandler? Error;
}

/// <summary>Where the IDE gets its file watchers.</summary>
public static class FileWatchers
{
	/// <summary>A new watcher from the registered <see cref="IFileWatcherSource"/>, or the system's.</summary>
	public static IFileWatcher Create() => SD.GetService<IFileWatcherSource>()?.CreateWatcher() ?? new SystemFileWatcher();

	/// <summary>As <see cref="Create()"/>, for a directory. Throws <see cref="ArgumentException"/> when it does not exist.</summary>
	public static IFileWatcher Create(string path)
	{
		var watcher = Create();
		try {
			watcher.Path = path;
			return watcher;
		} catch {
			watcher.Dispose();
			throw;
		}
	}

	sealed class SystemFileWatcher : FileSystemWatcher, IFileWatcher { }
}
