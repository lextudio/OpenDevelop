using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Languages;

namespace BlueprintBinding
{
	/// <summary>
	/// Blueprint, written against OpenDevelop.Extensibility. It runs in the IDE process: its commands save and read the
	/// active editor and its DevFlow actions are served by the IDE.
	/// </summary>
	[Contribution]
	public sealed class BlueprintExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.BlueprintBinding", new Version(1, 0), "LeXtudio", "Blueprint Binding",
				"Blueprint (.blp) syntax highlighting, the blueprint-compiler language server, and Compile / Convert commands (see doc/technotes/blueprint.md)"),
			RequiresInProcessHosting = true,
		};

		/// <summary>.blp files: highlighted, and served by <c>blueprint-compiler lsp</c> once it is found.</summary>
		[Contribution]
		public static FileType BlueprintFiles { get; } = new("Blueprint", "Blueprint Files", ".blp") {
			SyntaxHighlighting = new("Blueprint", "BlueprintBinding.Resources.Blueprint.xshd"),
			UsesLanguageServer = true,
		};
	}

	/// <summary>
	/// Registers the ".blp" language server at startup: the Blueprint compiler is its own language server
	/// (<c>blueprint-compiler lsp</c>). With no compiler installed nothing is registered and .blp opens as highlighted text,
	/// rather than pretending to be served. Loading the assembly also lets DevFlow find the od.blueprint.* actions.
	/// </summary>
	[Contribution]
	public sealed class RegisterBlueprintLanguageServerCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Register the Blueprint language server") {
			RunAtStartup = true,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var compiler = BlueprintCompilerLocator.Find();
			if (compiler == null) {
				LoggingService.Info("Blueprint: blueprint-compiler was not found (set " + BlueprintCompilerLocator.EnvironmentVariable + " or put it on the PATH); .blp files are highlighted only.");
				return;
			}
			await Extensibility.Languages().RegisterLanguageServerAsync(new LanguageServerRegistration("blueprint", new[] { ".blp" }, compiler, new[] { "lsp" }), cancellationToken);
			LoggingService.Debug("Blueprint: registered .blp with the language service registry (" + compiler + ").");
		}
	}

	/// <summary>The IDE end of <see cref="BlueprintCompiler"/>: the active file, the located compiler and the message shown.</summary>
	static class BlueprintActions
	{
		public static string Summary(BlueprintResult result, string verb)
		{
			if (result.Success) return $"{verb} wrote {Path.GetFileName(result.Output)}" + (result.Diagnostics.Count > 0 ? $" with {result.Diagnostics.Count} warning(s)." : ".");
			var problems = result.Diagnostics.Take(5).Select(d => $"{Path.GetFileName(d.File ?? "")}({d.Line},{d.Column}): {d.Message.Split('\n')[0]}");
			return result.Failure ?? string.Join(Environment.NewLine, problems) + (result.Diagnostics.Count > 5 ? Environment.NewLine + $"... and {result.Diagnostics.Count - 5} more." : "");
		}

		public static void Run(string extension, Func<string, string, BlueprintResult> action, string verb)
		{
			var file = SD.Workbench?.ActiveViewContent?.PrimaryFile;
			if (file == null || !string.Equals(Path.GetExtension(file.FileName), extension, StringComparison.OrdinalIgnoreCase)) {
				MessageService.ShowMessage($"Open a {extension} file first.");
				return;
			}
			if (BlueprintCompilerLocator.Find() is not { } compiler) {
				MessageService.ShowMessage("blueprint-compiler was not found. Install it (for example brew install blueprint-compiler) or set " + BlueprintCompilerLocator.EnvironmentVariable + " to its path.");
				return;
			}
			if (file.IsDirty) file.SaveToDisk();
			MessageService.ShowMessage(Summary(action(compiler, file.FileName), verb));
		}
	}

	/// <summary>Tools &gt; Compile Blueprint: writes the active .blp's GtkBuilder .ui beside it.</summary>
	[Contribution]
	public sealed class CompileBlueprintCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:Blueprint.Menu.Compile}") {
			Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
		};

		// The active editor (and saving it) belongs to the main thread, as the legacy menu command ran.
		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => BlueprintActions.Run(".blp", (compiler, file) => BlueprintCompiler.Compile(compiler, file), "Compile"));
	}

	/// <summary>Tools &gt; Convert .ui to Blueprint: writes the active .ui's Blueprint beside it (never over an existing .blp).</summary>
	[Contribution]
	public sealed class DecompileToBlueprintCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:Blueprint.Menu.Decompile}") {
			Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => BlueprintActions.Run(".ui", (compiler, file) => BlueprintCompiler.Decompile(compiler, file), "Convert"));
	}

	[DevFlowUIThread]
	public static class BlueprintDevFlowActions
	{
		static string Json(BlueprintResult result) => JsonSerializer.Serialize(new {
			success = result.Success, output = result.Output, failure = result.Failure,
			diagnostics = result.Diagnostics.Select(d => new { severity = d.Severity, message = d.Message, file = d.File, line = d.Line, column = d.Column, length = d.Length, hints = d.Hints })
		});

		[DevFlowAction("od.blueprint.status", Description = "The located blueprint-compiler (null when none is installed)")]
		public static string Status() => JsonSerializer.Serialize(new { compiler = BlueprintCompilerLocator.Find() });

		[DevFlowAction("od.blueprint.compile", Description = "Compile a .blp to a GtkBuilder .ui (beside it unless an output path is given) with blueprint-compiler; returns its diagnostics")]
		public static string Compile(string path, string output = "")
			=> BlueprintCompilerLocator.Find() is { } compiler
				? Json(BlueprintCompiler.Compile(compiler, path, output.Length == 0 ? null : output))
				: Json(new BlueprintResult(false, null, Array.Empty<BlueprintDiagnostic>(), "blueprint-compiler was not found."));

		[DevFlowAction("od.blueprint.decompile", Description = "Convert a GtkBuilder .ui to Blueprint (beside it unless an output path is given) with blueprint-compiler; an existing .blp is kept unless overwrite is true")]
		public static string Decompile(string path, string output = "", bool overwrite = false)
			=> BlueprintCompilerLocator.Find() is { } compiler
				? Json(BlueprintCompiler.Decompile(compiler, path, output.Length == 0 ? null : output, overwrite))
				: Json(new BlueprintResult(false, null, Array.Empty<BlueprintDiagnostic>(), "blueprint-compiler was not found."));
	}
}
