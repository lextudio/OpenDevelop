using System;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop
{
	/// <summary>Which files' tasks the Error List shows.</summary>
	public enum ErrorListScope {
		EntireSolution,
		OpenDocuments,
		CurrentProject,
		CurrentDocument,
	}

	/// <summary>Whose tasks the Error List shows: builds' (and other commands'), language services', or both.</summary>
	public enum ErrorListSource {
		BuildAndLiveAnalysis,
		BuildOnly,
		LiveAnalysisOnly,
	}

	/// <summary>
	/// The Error List's scope and source choice. The delegates say what the workbench has open and selected.
	/// </summary>
	public sealed class ErrorListFilter
	{
		public ErrorListScope Scope { get; set; }
		public ErrorListSource Source { get; set; }

		public Func<FileName, bool> IsOpen { get; set; } = _ => false;
		public Func<FileName> CurrentDocument { get; set; } = () => null;
		/// <summary>Whether two names are the same file; the host also matches a name reached through a symbolic link.</summary>
		public Func<FileName, FileName, bool> SameFile { get; set; } = (a, b) => a == b;
		public Func<SDTask, bool> IsInCurrentProject { get; set; } = _ => false;

		public bool Matches(SDTask task)
		{
			if (task.TaskType == TaskType.Comment)
				return false;
			bool fromSource = Source switch {
				ErrorListSource.BuildOnly => !task.IsLive,
				ErrorListSource.LiveAnalysisOnly => task.IsLive,
				_ => !TaskService.IsRepeatedByBuild(task)
			};
			return fromSource && Scope switch {
				ErrorListScope.OpenDocuments => task.FileName != null && IsOpen(task.FileName),
				ErrorListScope.CurrentDocument => task.FileName != null && CurrentDocument() is FileName current && SameFile(task.FileName, current),
				ErrorListScope.CurrentProject => IsInCurrentProject(task),
				_ => true
			};
		}
	}
}