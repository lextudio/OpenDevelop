using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

/// <summary>
/// The shared design surface every UI framework's visual designer uses, as an in-process OpenDevelop.Extensibility
/// extension: the designers import its assembly (<c>ICSharpCode.DesignerCanvas/ICSharpCode.DesignerCanvas.dll</c>).
/// </summary>
[Contribution]
public sealed class DesignerCanvasExtension : Extension
{
	public override ExtensionConfiguration ExtensionConfiguration => new() {
		Metadata = new ExtensionMetadata("ICSharpCode.DesignerCanvas", new System.Version(1, 0), "LeXtudio", "Designer Canvas",
			"The shared design surface used by every UI framework's visual designer."),
		RequiresInProcessHosting = true,
	};
}

/// <summary>The design surface's own shortcuts (undo, redo, delete, rename) for the Keyboard page of the Options dialog.</summary>
[Contribution]
public sealed class DesignerCanvasStartupCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Register the designer shortcuts") {
		RunAtStartup = true,
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> SD.MainThread.InvokeAsync(() => new RegisterDesignerKeyCommandsCommand().Run());
}
