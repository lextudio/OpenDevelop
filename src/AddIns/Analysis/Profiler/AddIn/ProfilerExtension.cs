using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.ToolWindows;

namespace OpenDevelop.Profiler.AddIn;

/// <summary>
/// CPU sampling, allocation and heap captures and memory dumps of running .NET processes, written against
/// OpenDevelop.Extensibility. It runs in the IDE's process: its report views are WPF controls of this assembly, and it
/// reads the IDE's solution, debugger and unit tests.
/// </summary>
[Contribution]
public sealed class ProfilerExtension : Extension
{
	public override ExtensionConfiguration ExtensionConfiguration => new() {
		Metadata = new ExtensionMetadata("Profiler.AddIn", new Version(1, 0), "OpenDevelop", "Profiler AddIn",
			"CPU sampling and managed-heap snapshots for running .NET processes"),
		RequiresInProcessHosting = true,
	};

	/// <summary>Analysis &gt; Profiler, which holds the commands.</summary>
	internal static CommandPlacement ProfilerMenu { get; } =
		CommandPlacement.Submenu(CommandPlacement.KnownPlacements.AnalysisMenu, "Profiler", "${res:Profiler.Menu.Title}");

	/// <summary>.nettrace captures in the file dialogs.</summary>
	[Contribution]
	public static FileType Captures { get; } = new("Profiler.Captures", "${res:AddIns.Profiler.FileFilter.Capture}", ".nettrace");

	/// <summary>Memory dumps in the file dialogs.</summary>
	[Contribution]
	public static FileType Dumps { get; } = new("Profiler.Dumps", "${res:AddIns.Profiler.FileFilter.Dump}", ".dmp", ".mdmp", ".hdmp");
}

/// <summary>
/// Opens <c>.nettrace</c> captures and memory dumps in the Profiler's report view. A dump is chosen by name here (the usual
/// extensions, and the bare <c>core</c> or <c>core.1234</c> of a Linux core file); the file's header is what decides whether it
/// really is one when the report loads. The report reads the file itself and never edits it: a capture can be far too large
/// for the IDE to load as a document, and it must not look dirty or saveable.
/// </summary>
[Contribution]
public sealed class ProfilerReportEditor : DocumentEditor
{
	public override DocumentEditorConfiguration DocumentEditorConfiguration => new("${res:AddIns.Profiler.ReportViewTitle}", ".nettrace", ".dmp", ".mdmp", ".hdmp") {
		FileNamePattern = @"(?i)\.(nettrace|dmp|mdmp|hdmp)$|(^|[\\/])core(\.\d+)?$",
		ReadsFile = true,
	};

	public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		=> Task.FromResult(new RemoteUserControl(new TextDocumentModel(), Xaml));

	internal const string Xaml = """
		<v:ProfilerReportControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
		                         xmlns:v="clr-namespace:OpenDevelop.Profiler.AddIn.Views;assembly=OpenDevelop.Profiler.AddIn" />
		""";
}

/// <summary>
/// Loads the add-in's assembly when the IDE starts. The DevFlow agent registers an add-in's integration-test probes
/// (<c>od.profiler.*</c>, see <see cref="ProfilerDevFlowActions"/>) only once its assembly is loaded, and every other entry
/// point here is created on first use, so without this the probes would exist only after someone had opened a capture.
/// </summary>
[Contribution]
public sealed class ProfilerStartupCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Load the Profiler") {
		RunAtStartup = true,
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => Task.CompletedTask;
}
