using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;

namespace OpenDevelop.ExtensibilitySample;

[Contribution]
public sealed class SampleExtension : Extension
{
	public override ExtensionConfiguration ExtensionConfiguration => new() {
		Metadata = new("OpenDevelop.ExtensibilitySample", new System.Version(1, 0), "OpenDevelop", "Extensibility Sample"),
	};

	protected override void InitializeServices(IServiceCollection serviceCollection)
	{
		serviceCollection.AddSingleton(new Greeter("Hello from an OpenDevelop.Extensibility command"));
	}
}

public sealed record Greeter(string Greeting);

[Contribution]
public sealed class SampleCommand : Command
{
	readonly Greeter greeter;

	public SampleCommand(Greeter greeter) => this.greeter = greeter;

	public override CommandConfiguration CommandConfiguration => new("Extensibility sample") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
	};

	public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		string? document = await context.GetActiveDocumentPathAsync(cancellationToken);
		bool accepted = await Extensibility.Shell().ShowPromptAsync(greeter.Greeting + "; active document: " + (document ?? "(none)"), PromptOptions.OKCancel, cancellationToken);
		await Extensibility.Shell().ShowPromptAsync("Sample prompt accepted: " + accepted, PromptOptions.OK, cancellationToken);
	}
}
