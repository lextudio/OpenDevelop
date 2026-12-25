#nullable enable
using System.Threading;
using System.Threading.Tasks;

using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.ILSpyAddIn.Commands
{
	/// <summary>In a decompiled file: ILSpy's Analyze (used by, derived types, overrides...) for the symbol at the caret.</summary>
	[Contribution]
	public sealed class AnalyzeSymbolCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ILSpy.Analyze}") {
			Placements = [CommandPlacement.KnownPlacements.EditorContextMenu],
			// The IDE's own key (ShellContextKey.ActiveDocumentState): it knows which files are decompiled.
			VisibleWhen = ActivationConstraint.ClientContext("OpenDevelop.ActiveDocumentState", "(^|;)decompiled(;|$)"),
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DecompiledEntity.UseAtCaretAsync((_, entity) => {
				IlSpyWorkspaceHost.AnalyzerPane.Analyze(entity);
				IlSpyWorkspaceHost.ActivatePane("Analyze");
			}, cancellationToken);
	}
}
