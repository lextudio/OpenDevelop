using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;

namespace ICSharpCode.GtkDesigner;

/// <summary>
/// The source-backed GtkBuilder designer for GTK 4, as an in-process OpenDevelop.Extensibility extension: its design view
/// is drawn on the shared design canvas (the ICSharpCode.DesignerCanvas extension's assembly), so the view and the
/// completion binding are host contributions.
/// </summary>
[Contribution]
public sealed class GtkDesignerExtension : Extension
{
	public override ExtensionConfiguration ExtensionConfiguration => new() {
		Metadata = new ExtensionMetadata("ICSharpCode.GtkDesigner", new System.Version(1, 0), "LeXtudio", "GTK 4 Designer",
			"Source-backed GtkBuilder designer for GTK 4."),
		RequiresInProcessHosting = true,
	};

	/// <summary>
	/// GtkBuilder .ui files are plain XML; this reuses the standard XML grammar under a dedicated name so uninstalling the
	/// extension cleanly removes .ui highlighting too.
	/// </summary>
	[Contribution]
	public static FileType GtkUi { get; } = new("ICSharpCode.GtkDesigner.GtkUi", "GtkBuilder UI", ".ui") {
		SyntaxHighlighting = new("GtkUi", "ICSharpCode.GtkDesigner.Resources.GtkUi.xshd"),
	};

	/// <summary>The Design tab of a GTK 4 .ui file.</summary>
	[Contribution]
	public static HostContribution Designer { get; } = HostContribution.DisplayBinding(typeof(GtkDesignerDisplayBinding), @"\.ui$", secondary: true);

	/// <summary>
	/// GtkBuilder completion comes from the extension's own in-process language service (GIR-driven: there is no dedicated
	/// GtkBuilder language server; generic XML servers only know the RELAX NG grammar).
	/// </summary>
	[Contribution]
	public static HostContribution Completion { get; } = HostContribution.CodeCompletionBinding(typeof(GtkUiCodeCompletionBinding), ".ui");
}

/// <summary>
/// Nests .ui files under their code, registers .ui files with the translation workflow and registers the GtkBuilder
/// language service. Loading the assembly also lets DevFlow find the <c>od.gtk-designer.*</c> actions.
/// </summary>
[Contribution]
public sealed class GtkDesignerStartupCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Load the GTK 4 Designer") {
		RunAtStartup = true,
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> SD.MainThread.InvokeAsync(() => {
			new RegisterGtkProjectFileNestingCommand().Run();
			new RegisterGtkTranslationSourceCommand().Run();
			new RegisterGtkBuilderLanguageServiceCommand().Run();
		});
}
