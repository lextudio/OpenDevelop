using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;

namespace OpenDevelopExtension._1;

/// <summary>A command in the Tools menu.</summary>
[Contribution]
public sealed class HelloCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Say hello from OpenDevelopExtension.1") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
	};

	public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		string document = await context.GetActiveDocumentPathAsync(cancellationToken) ?? "none";
		await Extensibility.Shell().ShowPromptAsync("Hello from OpenDevelopExtension.1. Active document: " + document, PromptOptions.OK, cancellationToken);
	}
}
