// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// Lets a build wait for the restore that runs in the background. Both write the same files in obj: when they meet, the build
	/// fails with "Cannot create a file when that file already exists".
	/// </summary>
	static class RestoreBeforeBuild
	{
		/// <summary>How long a build waits. Then it restores by itself, which also shows what is wrong with the restore.</summary>
		internal static readonly TimeSpan Limit = TimeSpan.FromMinutes(5);

		/// <summary>How long a stopped restore has until its process has ended.</summary>
		internal static readonly TimeSpan StopLimit = TimeSpan.FromSeconds(30);

		/// <summary>
		/// Returns when no restore is running, whether it succeeded or not. One that takes longer than <paramref name="limit"/> is stopped.
		/// </summary>
		/// <param name="restore">Completes when no restore is running or queued.</param>
		/// <param name="stop">Ends the running restore.</param>
		/// <exception cref="OperationCanceledException">The build was cancelled; the restore goes on.</exception>
		internal static async Task WaitAsync(Func<CancellationToken, Task> restore, Action stop, TimeSpan limit, TimeSpan stopLimit, CancellationToken cancellationToken)
		{
			if (await EndsWithinAsync(restore(cancellationToken), limit, cancellationToken))
				return;
			LoggingService.Warn("The restore in the background still runs after " + limit + "; it is stopped for the build.");
			stop();
			if (!await EndsWithinAsync(restore(cancellationToken), stopLimit, cancellationToken))
				LoggingService.Warn("The stopped restore has not ended; the build starts beside it.");
		}

		static async Task<bool> EndsWithinAsync(Task restore, TimeSpan limit, CancellationToken cancellationToken)
		{
			try {
				await restore.WaitAsync(limit, cancellationToken);
			} catch (TimeoutException) when (!restore.IsCompleted) {
				return false;
			} catch (Exception ex) when (!cancellationToken.IsCancellationRequested) {
				// The build restores by itself and reports what is wrong.
				LoggingService.Warn("The restore before the build failed: " + ex.Message);
			}
			return true;
		}
	}
}
