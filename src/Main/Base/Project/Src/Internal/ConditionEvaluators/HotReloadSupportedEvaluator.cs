using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.HotReload;

namespace ICSharpCode.SharpDevelop;

/// <summary>Enables the Hot Reload command only for the currently supported launch adapter.</summary>
#pragma warning disable OD0001 // The IDE's own AddIn tree: the generated manifests are read through it.
public sealed class HotReloadSupportedConditionEvaluator : IConditionEvaluator
#pragma warning restore OD0001
{
	public bool IsValid(object caller, Condition condition)
	{
		var project = caller as IProject ?? SD.ProjectService.CurrentSolution?.StartupProject;
		return HotReloadService.IsSupported(project);
	}
}
