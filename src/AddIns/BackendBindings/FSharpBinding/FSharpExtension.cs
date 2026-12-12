using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui.OptionPanels;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Languages;
using OpenDevelop.Extensibility.Projects;
using OpenDevelop.Extensibility.ToolWindows;

namespace FSharpBinding
{
	/// <summary>
	/// F# projects and source files, written against OpenDevelop.Extensibility. It runs in the IDE's process: its project
	/// binding loads .fsproj files and F# Interactive is a pad of the IDE's own controls.
	/// </summary>
	[Contribution]
	public sealed class FSharpExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.FSharpBinding", new Version(1, 0), "Robert Pickering", "F# Binding", "Backend binding for F#"),
			RequiresInProcessHosting = true,
		};

		/// <summary>F# source: highlighting, and completion from the F# language server (FSharpLanguageServer).</summary>
		[Contribution]
		public static FileType FSharpSource { get; } = new("FSharpBinding.FSharp", "F#", ".fs", ".fsi") {
			MimeType = "text/plain",
			Icon = "F#.FileIcon",
			UsesLanguageServer = true,
			UsesLanguageServerOutline = false,
		};

		[Contribution]
		public static ProjectLanguage FSharpProjects { get; } = new("F#", "F# Project Files", new Guid("F2A71F9B-5D33-465A-A702-920D77279786"), ".fsproj",
			typeof(FSharpProjectBinding), ".fs") {
			ProjectIcon = "F#.ProjectIcon",
			CompileTaskNames = ["fsc"],
			TemplatesResourceNamespace = "FSharpBinding.Templates",
			OptionsTabs = [
				new(typeof(ApplicationSettings), "${res:Dialog.ProjectOptions.ApplicationSettings}"),
				new(typeof(BuildEvents), "${res:Dialog.ProjectOptions.BuildEvents}"),
				new(typeof(FsOptions), "F# Options"),
			],
			// T4 has no F# template language: only the template body (outside <# #>) uses F#; control blocks follow the
			// template's C# or VB language.
		};
	}

	/// <summary>The editor's context menu, in F# projects: run the selection (or the caret's line) in F# Interactive.</summary>
	[Contribution]
	public sealed class SendToFSharpInteractiveCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:Edit.SendToFSharpInteractive}") {
			Placements = [CommandPlacement.KnownPlacements.EditorContextMenu],
			VisibleWhen = ActivationConstraint.ClientContext(ClientContextKey.Project.Language, "^F#$"),
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			await Extensibility.Shell().ShowToolWindowAsync<FSharpInteractive>(activate: true, cancellationToken);
			var view = await Extensibility.Editor().GetActiveTextViewAsync(context, cancellationToken);
			await SD.MainThread.InvokeAsync(() => SentToFSharpInteractive.Send(view));
		}
	}

	/// <summary>Registers the F# language service and the "open" lens providers.</summary>
	[Contribution]
	public sealed class FSharpStartupCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Load the F# Binding") {
			RunAtStartup = true,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var languages = Extensibility.Languages();
			await languages.ShowLanguageServiceLensesAsync("FSharp", ".fs", cancellationToken);
			await languages.ShowLanguageServiceLensesAsync("FSharpSignature", ".fsi", cancellationToken);
			await FSharpLanguageServer.RegisterAsync(Extensibility, cancellationToken);
		}
	}
}
