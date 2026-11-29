using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>Allows build- and restore-related menu items only in a trusted workspace.</summary>
	sealed class WorkspaceCanExecuteBuildConditionEvaluator : IConditionEvaluator
	{
		public bool IsValid(object owner, Condition condition)
			=> WorkspaceTrust.IsAllowed(TrustCapability.ExecuteBuild);
	}
}
