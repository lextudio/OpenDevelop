using System;
using System.IO;
using System.Threading.Tasks;

namespace ICSharpCode.AspNetCore;

/// <summary>The profile directory of one debug browser. It holds what was typed and opened there, so it must not stay behind.</summary>
public static class BrowserProfileDirectory
{
	static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(250);

	/// <summary>
	/// Deletes the directory. The helper processes of a browser hold files for a moment after its main process has gone, also when
	/// the user closes the window, so a failure is retried until <paramref name="timeout"/>, 5 seconds by default.
	/// </summary>
	/// <returns>Whether the directory is gone.</returns>
	public static async Task<bool> DeleteAsync(string directory, TimeSpan? timeout = null)
	{
		if (string.IsNullOrWhiteSpace(directory))
			return true;
		long end = Environment.TickCount64 + (long)(timeout ?? TimeSpan.FromSeconds(5)).TotalMilliseconds;
		while (true) {
			try {
				if (Directory.Exists(directory))
					Directory.Delete(directory, recursive: true);
				return true;
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				if (Environment.TickCount64 >= end)
					return false;
			}
			await Task.Delay(RetryDelay).ConfigureAwait(false);
		}
	}
}
