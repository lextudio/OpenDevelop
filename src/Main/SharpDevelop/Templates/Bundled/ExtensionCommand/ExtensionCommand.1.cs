using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;

namespace ExtensionNamespace;

/// <summary>A command in the Tools menu.</summary>
[Contribution]
public sealed class ExtensionCommand__1 : Command
{
	public override CommandConfiguration CommandConfiguration => new("ExtensionCommand.1") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
	};

	public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		string document = await context.GetActiveDocumentPathAsync(cancellationToken) ?? "none";
		await Extensibility.Shell().ShowPromptAsync("Hello from ExtensionCommand.1. Active document: " + document, PromptOptions.OK, cancellationToken);
	}
}
