using System;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>The build that the build service runs, and whether another one may follow it. For the UI thread only.</summary>
	sealed class RunningBuild
	{
		public enum Turn { Build, Refused, Cancelled }

		readonly CancellationTokenSource cancellation = new();
		readonly TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public CancellationToken Token => cancellation.Token;

		public void Cancel() => cancellation.Cancel();

		public void End() => ended.TrySetResult();

		/// <summary>
		/// A build that is already cancelled (that of the solution closed before, until its process has ended) and one that a designer
		/// has started by itself are waited for; every other build refuses a second one. Cancelled: the user stopped the
		/// designer's build, or another solution is open since.
		/// </summary>
		public static async Task<Turn> WaitForTurnAsync(Func<RunningBuild> current, Func<bool> isDesignerBuilding, Func<object> currentSolution)
		{
			var solution = currentSolution();
			while (current() is { } build) {
				bool wasCancelled = build.cancellation.IsCancellationRequested;
				if (!wasCancelled && !isDesignerBuilding())
					return Turn.Refused;
				await build.ended.Task;
				if (!wasCancelled && build.cancellation.IsCancellationRequested || !ReferenceEquals(solution, currentSolution()))
					return Turn.Cancelled;
			}
			return Turn.Build;
		}
	}
}
