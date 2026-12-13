using System;
using System.IO;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop
{
	/// <summary>
	/// What every <see cref="FileSystemWatcher"/> in the IDE does when it raises <see cref="FileSystemWatcher.Error"/>.
	/// The error means changes may have been lost: the internal buffer overflowed because many files changed at once
	/// (<see cref="InternalBufferOverflowException"/>), or the watcher stopped (its directory was removed, the system
	/// stream failed). The owner first rechecks what it covers, because no event will report those changes, and then
	/// calls <see cref="Restart"/> so that later changes are seen again.
	/// </summary>
	public static class FileSystemWatcherRecovery
	{
		/// <summary>
		/// Logs the error and starts <paramref name="watcher"/> again. Returns false, leaving it stopped, when its
		/// directory is gone or it cannot start; the owner then treats it as having no watcher. Never throws.
		/// </summary>
		public static bool Restart(FileSystemWatcher watcher, ErrorEventArgs error, string owner)
		{
			if (watcher == null)
				return false;
			var exception = error?.GetException();
			LoggingService.Warn(owner + ": file watcher for " + SafePath(watcher)
				+ (exception is InternalBufferOverflowException ? " overflowed" : " failed")
				+ (exception != null ? " (" + exception.GetType().Name + ": " + exception.Message + ")" : "")
				+ "; rechecking and restarting it.");
			try {
				watcher.EnableRaisingEvents = false;
				if (string.IsNullOrEmpty(watcher.Path) || !Directory.Exists(watcher.Path))
					return false;
				watcher.EnableRaisingEvents = true;
				return true;
			} catch (Exception ex) when (ex is IOException || ex is ArgumentException
				|| ex is PlatformNotSupportedException || ex is ObjectDisposedException || ex is UnauthorizedAccessException) {
				LoggingService.Warn(owner + ": could not restart the file watcher for " + SafePath(watcher) + ": " + ex.Message);
				return false;
			}
		}

		static string SafePath(FileSystemWatcher watcher)
		{
			try {
				return Path.Combine(watcher.Path, watcher.Filter ?? string.Empty);
			} catch (Exception) {
				return "(unknown path)";
			}
		}
	}
}
