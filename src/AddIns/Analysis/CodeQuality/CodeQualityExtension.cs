using System;
using OpenDevelop.Extensibility;

namespace ICSharpCode.CodeQuality
{
	[Contribution]
	public sealed class CodeQualityExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.CodeQuality", new Version(1, 0), "Siegfried Pammer/Peter Forstmeier", "CodeQuality",
				"Provides code quality analysis with various metrics and dependencies."),
			// The analysis view is a workbench view of this assembly.
			RequiresInProcessHosting = true,
		};
	}
}
