using System;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// A designer builds the project by itself when its page opens. Run, Run Without Debugging and the Build commands that are chosen meanwhile are kept,
	/// and carried out when that build has ended. A build that the user started leaves them disabled. For the UI thread only.
	/// </summary>
	sealed class StartAfterDesignerBuild
	{
		public static StartAfterDesignerBuild Instance { get; } = new();

		object solution;
		Action start;

		/// <summary>Whether a designer's build runs now.</summary>
		public bool IsBuilding { get; private set; }

		TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public void BuildStarts()
		{
			IsBuilding = true;
			ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
		}

		/// <summary>For code that builds: returns when no designer builds, whether or not the user has cancelled that build.</summary>
		public async Task WaitForEndAsync(CancellationToken cancellationToken)
		{
			while (IsBuilding)
				await ended.Task.WaitAsync(cancellationToken);
		}

		/// <summary>Keeps <paramref name="action"/> for the end of the build, instead of one kept before. False when no designer builds.</summary>
		public bool Keep(object currentSolution, Action action)
		{
			if (!IsBuilding)
				return false;
			solution = currentSolution;
			start = action;
			return true;
		}

		/// <summary>What to carry out now: nothing when the user cancelled the build or has another solution open since.</summary>
		public Action BuildEnded(object currentSolution, bool cancelled)
		{
			var kept = !cancelled && ReferenceEquals(solution, currentSolution) ? start : null;
			IsBuilding = false;
			solution = null;
			start = null;
			ended.TrySetResult();
			return kept;
		}
	}
}
