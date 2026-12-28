// The sample also exercises OpenDevelop's own API, which VisualStudio.Extensibility has no counterpart for (ODEXT003):
#pragma warning disable ODEXT003
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Languages;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.Shell;
using System.Linq;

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
		// ExtensibilitySampleTests.ExtensionCommand_RunsFromItsToolbarButton clicks the button.
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu, CommandPlacement.KnownPlacements.StandardToolBar],
		// ExtensibilitySampleTests.ExtensionCommand_RunsFromEachOfItsKeyboardShortcuts presses each.
		Shortcuts = [
			new CommandShortcut(ModifierKey.Control | ModifierKey.Alt | ModifierKey.Shift, "F11"),
			new CommandShortcut(ModifierKey.Control | ModifierKey.Alt | ModifierKey.Shift, "F10"),
		],
		Icon = "Icons.16x16.FindIcon",
	};

	public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		string? document = await context.GetActiveDocumentPathAsync(cancellationToken);
		bool accepted = await Extensibility.Shell().ShowPromptAsync(greeter.Greeting + "; active document: " + (document ?? "(none)"), PromptOptions.OKCancel, cancellationToken);
		await Extensibility.Shell().ShowPromptAsync("Sample prompt accepted: " + accepted, PromptOptions.InformationConfirm, cancellationToken);
	}
}

// Reads the active document through Documents() and reports it on an Output pad channel (Views().Output).
[Contribution]
public sealed class SampleDocumentsCommand : Command
{
	public const string ChannelName = "Extensibility Sample";

	public override CommandConfiguration CommandConfiguration => new("Extensibility sample: documents") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu, CommandPlacement.KnownPlacements.EditorContextMenu],
		EnabledWhen = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, @"\.cs$"),
	};

	public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		using var channel = await Extensibility.Views().Output.CreateOutputChannelAsync(ChannelName, cancellationToken);
		string? active = await context.GetActiveDocumentPathAsync(cancellationToken);
		if (active is null) {
			await channel.Writer.WriteLineAsync("no active document");
			return;
		}
		await Extensibility.Documents().OpenDocumentAsync(active, cancellationToken);
		var open = await Extensibility.Documents().GetOpenDocumentPathsAsync(cancellationToken);
		string text = await Extensibility.Documents().GetDocumentTextAsync(active, cancellationToken);
		await channel.Writer.WriteLineAsync($"active: {active}; open: {open.Contains(active)}; lines: {text.Split('\n').Length}");
	}
}

// ToggleCommand: a check box in the Tools menu that each run checks or unchecks.
[Contribution]
public sealed class SampleToggleCommand : ToggleCommand
{
	public override CommandConfiguration CommandConfiguration => new("Extensibility sample: toggle") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		IsChecked = !IsChecked;
		return Task.CompletedTask;
	}
}

// SetEnabledState: a command that disables itself once it has run.
[Contribution]
public sealed class SampleRunOnceCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Extensibility sample: run once") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		SetEnabledState(false);
		return Task.CompletedTask;
	}
}

// DynamicCommandAnchor: a place in the Tools menu that SampleAddRecentCommand fills with commands at run time.
[Contribution]
public sealed class SampleRecentAnchor : DynamicCommandAnchor
{
	public override DynamicCommandAnchorConfiguration CommandConfiguration => new("Sample recent items") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
	};
}

// Adds a command at the anchor it receives by constructor injection. The first run of an added command checks it, the
// second removes it.
[Contribution]
public sealed class SampleAddRecentCommand : Command
{
	readonly SampleRecentAnchor anchor;
	int added;

	public SampleAddRecentCommand(SampleRecentAnchor anchor) => this.anchor = anchor;

	public override CommandConfiguration CommandConfiguration => new("Extensibility sample: add recent item") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		int number = Interlocked.Increment(ref added);
		anchor.AddCommand(new DynamicCommandMetadata("recent" + number, "Sample recent " + number) {
			Flags = CommandFlags.CanToggle,
			RelativeDisplayOrder = (uint)number,
		}, async (command, runContext, runCancellation) => {
			var dynamic = (DynamicCommand)command;
			using var channel = await Extensibility.Views().Output.CreateOutputChannelAsync(SampleDocumentsCommand.ChannelName, runCancellation);
			await channel.Writer.WriteLineAsync($"dynamic {dynamic.Id} ran; checked: {dynamic.IsChecked}");
			if (dynamic.IsChecked)
				anchor.RemoveCommand(dynamic.Id);
			else
				dynamic.IsChecked = true;
		});
		return Task.CompletedTask;
	}
}

// Shell().OpenTerminalAsync and Workspaces().IsTrustedForAsync: reports whether the workspace allows a terminal, then
// starts a short shell command in the integrated terminal.
[Contribution]
public sealed class SampleTerminalCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Extensibility sample: terminal") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
	};

	public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		using var channel = await Extensibility.Views().Output.CreateOutputChannelAsync(SampleDocumentsCommand.ChannelName, cancellationToken);
		bool trusted = await Extensibility.Workspaces().IsTrustedForAsync(OpenDevelop.Extensibility.Workspaces.WorkspaceCapability.LaunchTerminal, cancellationToken);
		await channel.Writer.WriteLineAsync("terminal trusted: " + trusted);
		string shell = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh";
		string[] arguments = OperatingSystem.IsWindows() ? ["/k", "echo sample terminal"] : ["-c", "echo sample terminal; sleep 30"];
		await Extensibility.Shell().OpenTerminalAsync(new OpenDevelop.Extensibility.Shell.TerminalRequest(shell, arguments,
			System.IO.Path.GetTempPath(), "Extensibility Sample Terminal", "extensibility-sample"), cancellationToken);
	}
}

// Activation: the IDE runs this once at every startup, after the main window has rendered; it has no menu item.
[Contribution]
public sealed class SampleStartupCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Extensibility sample: startup") {
		RunAtStartup = true,
	};

	public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		Interlocked.Increment(ref activations);
		using var channel = await Extensibility.Views().Output.CreateOutputChannelAsync(SampleDocumentsCommand.ChannelName, cancellationToken);
		await channel.Writer.WriteLineAsync("activated at startup");
	}

	static int activations;

	/// <summary>How often the IDE ran the startup command in this process.</summary>
	internal static int Activations => Volatile.Read(ref activations);
}

// Reports the startup command's runs on demand: the Output pad clears its text whenever the solution changes, so the
// line the startup command wrote is gone by the time a later reader looks for it.
[Contribution]
public sealed class SampleStartupReportCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Extensibility sample: startup report") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
	};

	public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		using var channel = await Extensibility.Views().Output.CreateOutputChannelAsync(SampleDocumentsCommand.ChannelName, cancellationToken);
		await channel.Writer.WriteLineAsync("startup activations: " + SampleStartupCommand.Activations);
	}
}

// A text view listener, as in VisualStudio.Extensibility: activated at startup, told about Markdown views.
[Contribution]
public sealed class SampleTextViewListener : ExtensionPart, ITextViewOpenClosedListener, ITextViewChangedListener, ITextViewExtensionConfigurationProvider
{
	public TextViewExtensionConfiguration TextViewExtensionConfiguration => new() { AppliesTo = [DocumentFilter.FromGlobPattern("**/*.md")] };

	async Task WriteAsync(string line, CancellationToken cancellationToken)
	{
		using var channel = await Extensibility.Views().Output.CreateOutputChannelAsync(SampleDocumentsCommand.ChannelName, cancellationToken);
		await channel.Writer.WriteLineAsync(line);
	}

	public Task TextViewOpenedAsync(TextViewSnapshot textView, CancellationToken cancellationToken)
		=> WriteAsync("view opened: " + System.IO.Path.GetFileName(textView.Document.FilePath), cancellationToken);

	public Task TextViewChangedAsync(TextViewChangedArgs e, CancellationToken cancellationToken)
		=> WriteAsync("view changed: " + System.IO.Path.GetFileName(e.FilePath) + " (" + (e.After?.Document.Length ?? -1) + " chars)", cancellationToken);

	public Task TextViewClosedAsync(TextViewSnapshot textView, CancellationToken cancellationToken)
		=> WriteAsync("view closed: " + System.IO.Path.GetFileName(textView.Document.FilePath), cancellationToken);
}

// The shape of VS's MarkdownLinter sample: a text view listener that reports every "TODO" in a Markdown view as a
// warning through a DiagnosticsReporter, replacing them on each change and removing them when the view closes.
[Contribution]
public sealed class SampleMarkdownLinter : ExtensionPart, ITextViewOpenClosedListener, ITextViewChangedListener, ITextViewExtensionConfigurationProvider
{
	DiagnosticsReporter? reporter;

	public TextViewExtensionConfiguration TextViewExtensionConfiguration => new() { AppliesTo = [DocumentFilter.FromGlobPattern("**/*.md")] };

	DiagnosticsReporter Reporter => reporter ??= Extensibility.Languages().GetDiagnosticsReporter("extensibility-sample-markdown");

	async Task LintAsync(TextDocumentSnapshot document, CancellationToken cancellationToken)
	{
		var found = new List<DocumentDiagnostic>();
		for (int at = document.Text.IndexOf("TODO", StringComparison.Ordinal); at >= 0; at = document.Text.IndexOf("TODO", at + 4, StringComparison.Ordinal))
			found.Add(DocumentDiagnostic.Create(document, new TextRange(at, 4), "Resolve this TODO") with {
				ErrorCode = "SAMPLE001", ProviderName = "sample-linter", HelpLink = "https://example.com/sample-linter/SAMPLE001" });
		await Reporter.ClearDiagnosticsAsync(document, cancellationToken);
		await Reporter.ReportDiagnosticsAsync(found, cancellationToken);
	}

	public Task TextViewOpenedAsync(TextViewSnapshot textView, CancellationToken cancellationToken) => LintAsync(textView.Document, cancellationToken);

	public Task TextViewChangedAsync(TextViewChangedArgs e, CancellationToken cancellationToken)
		=> e.After == null ? Task.CompletedTask : LintAsync(e.After.Document, cancellationToken);

	public Task TextViewClosedAsync(TextViewSnapshot textView, CancellationToken cancellationToken)
		=> Reporter.ClearDiagnosticsAsync(textView.Document, cancellationToken);
}

// Enabled only for a Visual Basic file: with a C# file active the IDE disables it from its generated condition,
// without loading this assembly's command.
[Contribution]
public sealed class SampleVisualBasicCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Extensibility sample: Visual Basic only") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
		EnabledWhen = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, @"\.vb$"),
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) =>
		Extensibility.Shell().ShowPromptAsync("The Visual Basic command ran", PromptOptions.OK, cancellationToken);
}

// Edits the active editor through snapshots and batches (Editor()): inserts a line, shows that a batch against the
// now stale snapshot is rejected, removes the line again and reports on the Output pad.
[Contribution]
public sealed class SampleEditCommand : Command
{
	const string Line = "// inserted by the extensibility sample\n";

	public override CommandConfiguration CommandConfiguration => new("Extensibility sample: edit") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
		EnabledWhen = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, @"\.cs$"),
	};

	public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		using var channel = await Extensibility.Views().Output.CreateOutputChannelAsync(SampleDocumentsCommand.ChannelName, cancellationToken);
		var editor = Extensibility.Editor();
		TextViewSnapshot? original = await editor.GetActiveTextViewAsync(context, cancellationToken);
		if (original is null) {
			await channel.Writer.WriteLineAsync("edit: no text editor");
			return;
		}

		await editor.EditAsync(batch => batch.Insert(original.Document, 0, Line), cancellationToken);
		TextViewSnapshot edited = (await editor.GetActiveTextViewAsync(context, cancellationToken))!;
		bool inserted = edited.Document.Text == Line + original.Document.Text;

		// A stale snapshot is reported, not thrown, as in VS.
		EditResponse stale = await editor.EditAsync(batch => batch.Insert(original.Document, 0, "stale"), cancellationToken);
		bool staleRejected = !stale.Succeeded && stale.DocumentEditResults[original.Document].EditResult == EditResult.Failed;

		await editor.EditAsync(batch => batch.Delete(edited.Document, new TextRange(0, Line.Length)), cancellationToken);
		TextViewSnapshot restored = (await editor.GetActiveTextViewAsync(context, cancellationToken))!;
		await channel.Writer.WriteLineAsync($"edit: inserted: {inserted}; stale rejected: {staleRejected}; restored: {restored.Document.Text == original.Document.Text}");
	}
}

// Reports the item it was invoked on (IClientContext.GetSelectedPathAsync): placed in the Solution Explorer file menu.
[Contribution]
public sealed class SampleSelectionCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Extensibility sample: selection") {
		Placements = [CommandPlacement.KnownPlacements.SolutionExplorerFileContextMenu],
	};

	public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		using var channel = await Extensibility.Views().Output.CreateOutputChannelAsync(SampleDocumentsCommand.ChannelName, cancellationToken);
		await channel.Writer.WriteLineAsync("selected: " + (await context.GetSelectedPathAsync(cancellationToken) ?? "(none)"));
	}
}

// A menu that lists its children (MenuConfiguration, as in VisualStudio.Extensibility): the commands in it need no
// placement of their own. ExtensibilitySampleTests.ExtensionMenu_RunsACommandItLists runs one from it. Its text is a VS-style
// "%Key%" string resource, read from .vsextension/string-resources.json.
public static class SampleMenus
{
	[Contribution]
	public static MenuConfiguration Menu => new("%OpenDevelop.ExtensibilitySample.Menu%") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
		Children = [MenuChild.Command<SampleDocumentsCommand>(), MenuChild.Separator, MenuChild.Command<SampleSettingsCommand>()],
	};
}

// A guide the IDE shows from the manifest alone; the extension is loaded when one of its commands is.
public static class SampleWalkthroughs
{
	[Contribution]
	public static Walkthrough First { get; } = new("first", "%OpenDevelop.ExtensibilitySample.Walkthrough%", "Three ways a step is done.",
		new WalkthroughStep("open", "Open a solution", "This step is done as soon as a solution is open.") {
			CompletedWhen = ActivationConstraint.SolutionState(SolutionState.Exists),
		},
		new WalkthroughStep("run", "Run a command", "This step is done when its button has started the command.") {
			Action = WalkthroughAction.Command<SampleCommand>("Run the sample command"),
		},
		new WalkthroughStep("read", "Read on", "This step has a page to open, and you can also tick it yourself.") {
			Action = WalkthroughAction.Open("Open the guide", "https://opendevelop.net/extensibility/concepts"),
		}) { Order = 1000 };
}

// Counts its own runs in an extension setting (Settings()), so each run reports one more than the last.
[Contribution]
public sealed class SampleSettingsCommand : Command
{
	// [Contribution] settings appear on the extension's Tools > Options page.
	[Contribution]
	public static Setting<int> RunCount { get; } = Setting.Integer("extensibilitySample.runCount", "Sample run count", 0);
	// Grouped under a category heading on that page, each with its description.
	static readonly SettingCategory Output = new("output", "Sample output", new SettingCategory("extensibilitySample", "Extensibility sample")) {
		Actions = new[] { new SettingAction("Mark the active document") { Execute = MarkActiveDocument } },
	};
	[Contribution]
	public static Setting<bool> Verbose { get; } = Setting.Boolean("extensibilitySample.verbose", "Verbose sample output", false)
		.InCategory(Output, "Writes more lines to the sample's output.", order: 2);
	[Contribution]
	public static Setting<string> Greeting { get; } = Setting.String("extensibilitySample.greeting", "Sample greeting", "Hello")
		.InCategory(Output, "Shown by the greeting command.", order: 1).WithAction(new SettingAction("Mark the active document") {
			// Proves the action ran in the add-in host with the IDE's context: a marker file beside the active document.
			Execute = MarkActiveDocument,
		});

	static async Task MarkActiveDocument(string id, IClientContext context, CancellationToken ct)
	{
		string? path = await context.GetActiveDocumentPathAsync(ct);
		if (path != null)
			await System.IO.File.WriteAllTextAsync(path + ".marked", id, ct);
	}

	public override CommandConfiguration CommandConfiguration => new("Extensibility sample: settings") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
	};

	public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		int count = await Extensibility.Settings().ReadEffectiveValueAsync(RunCount, cancellationToken) + 1;
		await Extensibility.Settings().WriteValueAsync(RunCount, count, cancellationToken);
		using var channel = await Extensibility.Views().Output.CreateOutputChannelAsync(SampleDocumentsCommand.ChannelName, cancellationToken);
		await channel.Writer.WriteLineAsync($"run count: {count}; stored: {await Extensibility.Settings().ReadEffectiveValueAsync(RunCount, cancellationToken)}");
	}
}

// Lists the solution's projects from a Workspaces() snapshot.
[Contribution]
public sealed class SampleWorkspaceCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Extensibility sample: workspace") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
		EnabledWhen = ActivationConstraint.SolutionState(SolutionState.Exists),
	};

	public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		using var channel = await Extensibility.Views().Output.CreateOutputChannelAsync(SampleDocumentsCommand.ChannelName, cancellationToken);
		var solution = await Extensibility.Workspaces().GetSolutionAsync(cancellationToken);
		if (solution is null) {
			await channel.Writer.WriteLineAsync("workspace: no solution");
			return;
		}
		foreach (var project in solution.Projects)
			await channel.Writer.WriteLineAsync($"workspace: {project.Name} [{project.Language}] {project.Path}; compile: {string.Join(",", project.Files.Where(f => f.ItemType == "Compile").Select(f => System.IO.Path.GetFileName(f.FilePath)).OrderBy(n => n))}");
		// The same snapshot through a project query, as VS's QueryProjectsAsync with a Where and a Select.
		var targets = await Extensibility.Workspaces().QueryProjectsAsync(
			projects => projects.Where(p => p.TargetFrameworks.Count > 0).Select(p => $"{p.Name}={string.Join("+", p.TargetFrameworks)}"), cancellationToken);
		await channel.Writer.WriteLineAsync("workspace frameworks: " + string.Join(" ", targets));
		// Lookups by capability expression and by GUID, as VS's QueryProjectsByCapabilitiesAsync and QueryProjectByGuidAsync.
		var csharp = await Extensibility.Workspaces().QueryProjectsByCapabilitiesAsync(projects => projects.Select(p => p.Name), "CSharp & Managed", cancellationToken);
		var byGuid = new List<string>();
		foreach (var project in solution.Projects.Where(p => p.Guid != Guid.Empty))
			byGuid.AddRange(await Extensibility.Workspaces().QueryProjectByGuidAsync(projects => projects.Select(p => p.Name), project.Guid, cancellationToken));
		await channel.Writer.WriteLineAsync($"workspace csharp: {string.Join(" ", csharp)}; by guid: {string.Join(" ", byGuid)}");
	}
}

// Toggles ExtensibilityLinked.cs (next to the solution, outside the first project's directory) in the first project
// through a Workspaces() update batch, then tries to remove a file the project's implicit globs include, which the
// host must reject before changing anything.
[Contribution]
public sealed class SampleWorkspaceUpdateCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Extensibility sample: workspace update") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
		EnabledWhen = ActivationConstraint.SolutionState(SolutionState.Exists),
	};

	public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		using var channel = await Extensibility.Views().Output.CreateOutputChannelAsync(SampleDocumentsCommand.ChannelName, cancellationToken);
		var solution = await Extensibility.Workspaces().GetSolutionAsync(cancellationToken);
		var project = solution?.Projects.FirstOrDefault();
		if (solution is null || project is null) {
			await channel.Writer.WriteLineAsync("workspace update: no project");
			return;
		}
		string linked = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(solution.Path)!, "ExtensibilityLinked.cs");
		bool present = project.Files.Any(f => string.Equals(f.FilePath, linked, StringComparison.OrdinalIgnoreCase));
		await Extensibility.Workspaces().UpdateAsync(batch => {
			if (present)
				batch.RemoveFile(project.Path, linked);
			else
				batch.AddFile(project.Path, linked);
		}, cancellationToken);
		await channel.Writer.WriteLineAsync("workspace update: " + (present ? "removed " : "added ") + linked);

		string? globbed = project.Files.Select(f => f.FilePath)
			.FirstOrDefault(f => f.StartsWith(System.IO.Path.GetDirectoryName(project.Path)! + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
		if (globbed is null)
			return;
		try {
			await Extensibility.Workspaces().UpdateAsync(batch => batch.RemoveFile(project.Path, globbed), cancellationToken);
			await channel.Writer.WriteLineAsync("workspace update: removed globbed " + globbed);
		} catch (NotSupportedException) {
			await channel.Writer.WriteLineAsync("workspace update: rejected globbed " + globbed);
		}
	}
}

// A tool window (phase 4, Remote UI): XAML plus a data context. The IDE renders it in a floating pad and, out of
// process, binds to a copy of the data context: Count and Name are synchronized both ways, Increment runs here.
[Contribution]
public sealed class SampleToolWindow : OpenDevelop.Extensibility.ToolWindows.ToolWindow
{
	public override OpenDevelop.Extensibility.ToolWindows.ToolWindowConfiguration ToolWindowConfiguration => new("Extensibility Sample") {
		Placement = OpenDevelop.Extensibility.ToolWindows.ToolWindowPlacement.Floating,
		// Only the command shows it: a floating window lies over what a pointer test clicks on.
		AllowAutoCreation = false,
	};

	public override Task<OpenDevelop.Extensibility.ToolWindows.RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		=> Task.FromResult(new OpenDevelop.Extensibility.ToolWindows.RemoteUserControl(new SampleToolWindowData(), Xaml));

	const string Xaml = """
		<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
		            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Margin="8">
		  <TextBlock x:Name="CountText" Text="{Binding Message}" />
		  <Button x:Name="IncrementButton" Content="Increment" Command="{Binding Increment}" />
		  <Button x:Name="ResetButton" Content="Reset" Command="{Binding Reset}" />
		  <Button x:Name="DescribeButton" Content="Describe" Command="{Binding Describe}" CommandParameter="{Binding Details}" />
		  <TextBox x:Name="NameBox" Text="{Binding Name, UpdateSourceTrigger=PropertyChanged}" />
		  <TextBlock x:Name="GreetingText" Text="{Binding Greeting}" />
		  <TextBlock x:Name="LastText" Text="{Binding Details.LastIncrement}" />
		  <ItemsControl x:Name="HistoryList" ItemsSource="{Binding History}" />
		  <ListBox x:Name="ChoiceList" ItemsSource="{Binding Choices}" SelectedItem="{Binding SelectedChoice}" DisplayMemberPath="Name" />
		  <TextBlock x:Name="SelectionText" Text="{Binding Selection}" />
		  <Button x:Name="ExitButton" Content="End the add-in host" Command="{Binding ExitHost}" />
		</StackPanel>
		""";
}

// A tool window that follows its own visibility: OnShowAsync and OnHideAsync set its Title, which the IDE shows.
// Not created automatically, so it stays out of the default layout.
[Contribution]
public sealed class SampleLifecycleToolWindow : OpenDevelop.Extensibility.ToolWindows.ToolWindow
{
	int shown;

	public override OpenDevelop.Extensibility.ToolWindows.ToolWindowConfiguration ToolWindowConfiguration => new("Sample Lifecycle") {
		AllowAutoCreation = false,
		// On the left edge, as VS's ToolWindowToolbar.Placement allows.
		Toolbar = new(LifecycleToolbar) { Placement = OpenDevelop.Extensibility.ToolWindows.ToolbarPlacement.Left },
	};

	// The tool window's own toolbar, declared as in VisualStudio.Extensibility; not also a main-window toolbar.
	[Contribution]
	public static ToolbarConfiguration LifecycleToolbar => new("Sample Lifecycle toolbar") {
		Children = [MenuChild.Command<SampleCommand>()],
	};

	public override Task<OpenDevelop.Extensibility.ToolWindows.RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		=> Task.FromResult(new OpenDevelop.Extensibility.ToolWindows.RemoteUserControl(new SampleToolWindowData(), "<StackPanel xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" />"));

	public override Task OnShowAsync(CancellationToken cancellationToken)
	{
		Title = "Sample Lifecycle (shown " + Interlocked.Increment(ref shown) + ")";
		return Task.CompletedTask;
	}

	public override Task OnHideAsync(CancellationToken cancellationToken)
	{
		Title = "Sample Lifecycle (hidden)";
		return Task.CompletedTask;
	}
}

// The same kind of content placed in the document area, as a tab beside the open files.
[Contribution]
public sealed class SampleDocumentWindow : OpenDevelop.Extensibility.ToolWindows.ToolWindow
{
	public override OpenDevelop.Extensibility.ToolWindows.ToolWindowConfiguration ToolWindowConfiguration => new("Extensibility Sample Page") {
		Placement = OpenDevelop.Extensibility.ToolWindows.ToolWindowPlacement.DocumentWell,
	};

	public override Task<OpenDevelop.Extensibility.ToolWindows.RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		=> Task.FromResult(new OpenDevelop.Extensibility.ToolWindows.RemoteUserControl(new SampleToolWindowData(), Xaml));

	const string Xaml = """
		<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
		            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Margin="8">
		  <TextBlock x:Name="CountText" Text="{Binding Message}" />
		  <Button x:Name="IncrementButton" Content="Increment" Command="{Binding Increment}" />
		</StackPanel>
		""";
}

// A custom editor: opening a .odsample file shows this view; the IDE loads and saves the file and keeps the model's
// Text in step with it, so typing makes the document dirty.
[Contribution]
public sealed class SampleDocumentEditor : DocumentEditor
{
	public override DocumentEditorConfiguration DocumentEditorConfiguration => new("Extensibility Sample Editor", ".odsample");

	public override Task<OpenDevelop.Extensibility.ToolWindows.RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		=> Task.FromResult(new OpenDevelop.Extensibility.ToolWindows.RemoteUserControl(new SampleDocumentModel(), Xaml));

	// Reports each save the IDE tells it about, with the text that was saved.
	sealed class SampleDocumentModel : TextDocumentModel
	{
		string lastSaved = "Not saved";

		public SampleDocumentModel() => Saved += (_, _) => LastSaved = "Saved: " + Text;

		public string LastSaved {
			get => lastSaved;
			set => SetProperty(ref lastSaved, value);
		}
	}

	const string Xaml = """
		<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
		            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Margin="8">
		  <TextBlock x:Name="PathText" Text="{Binding FilePath}" />
		  <TextBlock x:Name="SavedText" Text="{Binding LastSaved}" />
		  <TextBox x:Name="EditorBox" Text="{Binding Text, UpdateSourceTrigger=PropertyChanged}" AcceptsReturn="True" />
		</StackPanel>
		""";
}

// New File > "Extensibility Sample File": a dotnet new item template the IDE installs from the add-in folder.
public static class SampleTemplates
{
	[Contribution]
	public static Templates Files { get; } = new("OpenDevelop.ExtensibilitySample.Templates", "Templates");
}

// Takes over F5, but not Ctrl+F5, of projects with the package below: starts them as a project session.
[Contribution]
public sealed class SampleProjectLauncher : OpenDevelop.Extensibility.Workspaces.ProjectLauncher
{
	public override OpenDevelop.Extensibility.Workspaces.ProjectLauncherConfiguration ProjectLauncherConfiguration => new("OpenDevelop.Sample.Launched");

	public override async Task<bool> LaunchAsync(OpenDevelop.Extensibility.Workspaces.ProjectLaunchContext context, CancellationToken cancellationToken)
	{
		if (!context.Debug)
			return false;
		await Extensibility.Workspaces().StartProjectSessionAsync(new(context.ProjectPath) {
			Environment = new Dictionary<string, string> { ["SAMPLE_LAUNCHER"] = Environment.ProcessId.ToString() },
		}, null, cancellationToken);
		return true;
	}
}

// The tests of ".odsample" projects: a file with a class of two tests, one of which fails; says which process ran them.
[Contribution]
public sealed class SampleTestProvider : OpenDevelop.Extensibility.Testing.TestProvider
{
	public override OpenDevelop.Extensibility.Testing.TestProviderConfiguration TestProviderConfiguration => new("sampletest", ".odsample");

	public override Task<IReadOnlyList<OpenDevelop.Extensibility.Testing.TestItem>> DiscoverTestsAsync(OpenDevelop.Extensibility.Testing.TestDiscoveryContext context, CancellationToken cancellationToken)
	{
		var kind = OpenDevelop.Extensibility.Testing.TestItemKind.Method;
		IReadOnlyList<OpenDevelop.Extensibility.Testing.TestItem> items = new[] {
			new OpenDevelop.Extensibility.Testing.TestItem("test_a.py", "test_a.py", OpenDevelop.Extensibility.Testing.TestItemKind.File) {
				FilePath = context.ProjectPath,
				Children = new[] {
					new OpenDevelop.Extensibility.Testing.TestItem("test_a.py::T", "T", OpenDevelop.Extensibility.Testing.TestItemKind.Class) {
						Children = new[] {
							new OpenDevelop.Extensibility.Testing.TestItem("test_a.py::T::test_ok", "test_ok", kind) { Line = 3 },
							new OpenDevelop.Extensibility.Testing.TestItem("test_a.py::T::test_bad", "test_bad", kind) { Line = 5 },
						},
					},
				},
			},
		};
		return Task.FromResult(items);
	}

	public override async Task RunTestsAsync(OpenDevelop.Extensibility.Testing.TestRunContext context, CancellationToken cancellationToken)
	{
		await context.Results.OutputAsync($"pid {Environment.ProcessId} ran {string.Join(",", context.TestIds)} debug={context.Debug}\n", cancellationToken);
		await context.Results.StartedAsync("test_a.py::T::test_ok", cancellationToken);
		await context.Results.ReportAsync(new("test_a.py::T::test_ok", OpenDevelop.Extensibility.Testing.TestOutcome.Passed) { Duration = TimeSpan.FromMilliseconds(12) }, cancellationToken);
		await context.Results.ReportAsync(new("test_a.py::T::test_bad", OpenDevelop.Extensibility.Testing.TestOutcome.Failed) {
			Message = "assert 1 == 2", StackTrace = "test_a.py:5", FilePath = context.ProjectPath, Line = 5,
		}, cancellationToken);
	}
}

// Debugs launch.json configurations of type "od-sample" by starting a debug adapter with the configuration as it came,
// and says which process asked for it.
[Contribution]
public sealed class SampleDebugConfigurationProvider : OpenDevelop.Extensibility.Shell.DebugConfigurationProvider
{
	public override OpenDevelop.Extensibility.Shell.DebugConfigurationProviderConfiguration DebugConfigurationProviderConfiguration => new("od-sample");

	public override Task LaunchAsync(OpenDevelop.Extensibility.Shell.DebugConfigurationContext context, CancellationToken cancellationToken)
		=> Extensibility.Shell().StartDebugAdapterAsync(
			new(context.Type + ": " + context.Name, Environment.ProcessPath!, Array.Empty<string>(), context.Configuration) {
				AdapterId = context.Type,
				Request = context.Request ?? "launch",
				Environment = new Dictionary<string, string> { ["SAMPLE_PROVIDER"] = Environment.ProcessId.ToString() },
			}, cancellationToken);
}

// Runs and debugs .odsample files: both start a debug adapter with what the runner was given, and say which process did.
[Contribution]
public sealed class SampleFileRunner : OpenDevelop.Extensibility.Shell.FileRunner
{
	public override OpenDevelop.Extensibility.Shell.FileRunnerConfiguration FileRunnerConfiguration => new(".odsample");

	public override Task StartAsync(OpenDevelop.Extensibility.Shell.FileRunContext context, CancellationToken cancellationToken)
		=> Extensibility.Shell().StartDebugAdapterAsync(
			new((context.Debug ? "debug " : "run ") + (context.Arguments ?? "(none)"), Environment.ProcessPath!, Array.Empty<string>(),
				System.Text.Json.JsonSerializer.Serialize(new { program = context.FilePath })) {
				WorkingDirectory = context.WorkingDirectory,
				Environment = new Dictionary<string, string>(context.Environment ?? new Dictionary<string, string>()) { ["SAMPLE_RUNNER"] = Environment.ProcessId.ToString() },
			}, cancellationToken);
}

// A custom tool: a .odsample item whose Generator metadata is "OdSampleGenerator" gets a .Designer file with a class
// that holds the input's text, in the project's language. It also says which process generated it.
[Contribution]
public sealed class SampleCustomTool : OpenDevelop.Extensibility.Workspaces.CustomTool
{
	public override OpenDevelop.Extensibility.Workspaces.CustomToolConfiguration CustomToolConfiguration => new("OdSampleGenerator", ".odsample");

	public override Task<OpenDevelop.Extensibility.Workspaces.CustomToolOutput> GenerateAsync(OpenDevelop.Extensibility.Workspaces.CustomToolInput input, CancellationToken cancellationToken)
	{
		string literal = "\"" + input.InputText.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n") + "\"";
		string name = System.IO.Path.GetFileNameWithoutExtension(input.InputFilePath);
		string text = input.ProjectLanguage == "VB"
			? $"' Generated in process {Environment.ProcessId}\nNamespace {input.Namespace}\n  Friend Module {name}Text\n    Public Const Value As String = {literal}\n  End Module\nEnd Namespace\n"
			: $"// Generated in process {Environment.ProcessId}\nnamespace {input.Namespace}\n{{\n\tstatic class {name}Text\n\t{{\n\t\tpublic const string Value = {literal};\n\t}}\n}}\n";
		return Task.FromResult(new OpenDevelop.Extensibility.Workspaces.CustomToolOutput(".Designer" + input.CodeFileExtension, text));
	}
}

[Contribution]
public sealed class SampleShowDocumentWindowCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Extensibility sample: show the page") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> OpenDevelop.Extensibility.ToolWindows.ToolWindowsShellExtensions.ShowToolWindowAsync<SampleDocumentWindow>(Extensibility.Shell(), activate: true, cancellationToken);
}

public sealed class SampleToolWindowData : OpenDevelop.Extensibility.ToolWindows.NotifyPropertyChangedObject
{
	int count;
	string name = "";
	string greeting = "Hello, nobody";

	public SampleToolWindowData()
	{
		Increment = new OpenDevelop.Extensibility.ToolWindows.AsyncCommand((_, _) => {
			Count++;
			History.Insert(0, "Count: " + Count);
			Details.LastIncrement = "Last: " + Count;
			return Task.CompletedTask;
		});
		// Receives the Details object the IDE's button names as its parameter, as this process's own instance.
		Describe = new OpenDevelop.Extensibility.ToolWindows.AsyncCommand((parameter, _) => {
			Details.LastIncrement = ReferenceEquals(parameter, Details) ? "Described: own details" : "Described: " + (parameter ?? "null");
			return Task.CompletedTask;
		});
		// Enabled only while there is something to reset: CanExecute follows Count.
		Reset = new OpenDevelop.Extensibility.ToolWindows.AsyncCommand((_, _) => {
			Count = 0;
			return Task.CompletedTask;
		}) { CanExecute = false };
		// Ends the add-in host process shortly after the command returns, so the IDE recreates the tool window.
		// In process it does nothing: it must never end the IDE.
		ExitHost = new OpenDevelop.Extensibility.ToolWindows.AsyncCommand((_, _) => {
			if (Array.IndexOf(Environment.GetCommandLineArgs(), "--pipe") >= 0)
				_ = Task.Run(async () => {
					await Task.Delay(200);
					Environment.Exit(3);
				});
			return Task.CompletedTask;
		});
	}

	public OpenDevelop.Extensibility.ToolWindows.AsyncCommand ExitHost { get; }
	public OpenDevelop.Extensibility.ToolWindows.AsyncCommand Reset { get; }
	public OpenDevelop.Extensibility.ToolWindows.AsyncCommand Describe { get; }

	// A collection and a nested object: out of process the IDE follows both.
	public System.Collections.ObjectModel.ObservableCollection<string> History { get; } = new();
	public SampleToolWindowDetails Details { get; } = new();

	// A list's selection: the IDE's SelectedItem binding sets SelectedChoice to this process's own instance.
	public System.Collections.ObjectModel.ObservableCollection<SampleChoice> Choices { get; } = new() { new("Alpha"), new("Beta") };
	SampleChoice? selectedChoice;
	public SampleChoice? SelectedChoice {
		get => selectedChoice;
		set {
			if (SetProperty(ref selectedChoice, value))
				Selection = value == null ? "Selected: none" : "Selected: " + value.Name + (Choices.Contains(value) ? " (own)" : "");
		}
	}
	string selection = "Selected: none";
	public string Selection { get => selection; private set => SetProperty(ref selection, value); }

	public OpenDevelop.Extensibility.ToolWindows.AsyncCommand Increment { get; }

	public int Count {
		get => count;
		set {
			if (SetProperty(ref count, value)) {
				RaiseNotifyPropertyChangedEvent(nameof(Message));
				Reset.CanExecute = value != 0;
			}
		}
	}

	public string Message => "Count: " + count;

	public string Name {
		get => name;
		set {
			if (SetProperty(ref name, value))
				Greeting = "Hello, " + (value.Length == 0 ? "nobody" : value);
		}
	}

	public string Greeting {
		get => greeting;
		private set => SetProperty(ref greeting, value);
	}
}

public sealed class SampleChoice : OpenDevelop.Extensibility.ToolWindows.NotifyPropertyChangedObject
{
	public SampleChoice(string name) => Name = name;

	public string Name { get; }
}

public sealed class SampleToolWindowDetails : OpenDevelop.Extensibility.ToolWindows.NotifyPropertyChangedObject
{
	string lastIncrement = "Last: never";

	public string LastIncrement {
		get => lastIncrement;
		set => SetProperty(ref lastIncrement, value);
	}
}

// Asks for a name in a dialog (Shell().ShowDialogAsync) and writes the result to the Output pad. The dialog's data
// context stays here; its "Upper" button runs here too.
[Contribution]
public sealed class SampleDialogCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Extensibility sample: dialog") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
	};

	public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		var data = new SampleDialogData();
		using var content = new OpenDevelop.Extensibility.ToolWindows.RemoteUserControl(data, """
			<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Margin="8">
			  <TextBlock x:Name="PromptText" Text="Your name:" />
			  <TextBox x:Name="DialogNameBox" Text="{Binding Name, UpdateSourceTrigger=PropertyChanged}" />
			  <Button x:Name="UpperButton" Content="Upper case" Command="{Binding Upper}" />
			</StackPanel>
			""");
		var result = await Extensibility.Shell().ShowDialogAsync(content, "Extensibility sample dialog", OpenDevelop.Extensibility.Shell.DialogOption.OKCancel, cancellationToken);
		using var channel = await Extensibility.Views().Output.CreateOutputChannelAsync(SampleDocumentsCommand.ChannelName, cancellationToken);
		await channel.Writer.WriteLineAsync($"dialog: {result}; name: {data.Name}");
	}
}

public sealed class SampleDialogData : OpenDevelop.Extensibility.ToolWindows.NotifyPropertyChangedObject
{
	string name = "";

	public SampleDialogData() => Upper = new OpenDevelop.Extensibility.ToolWindows.AsyncCommand((_, _) => {
		Name = Name.ToUpperInvariant();
		return Task.CompletedTask;
	});

	public OpenDevelop.Extensibility.ToolWindows.AsyncCommand Upper { get; }

	public string Name {
		get => name;
		set => SetProperty(ref name, value);
	}
}

// Shows the sample tool window.
[Contribution]
public sealed class SampleShowToolWindowCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Extensibility sample: tool window") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> OpenDevelop.Extensibility.ToolWindows.ToolWindowsShellExtensions.ShowToolWindowAsync<SampleToolWindow>(Extensibility.Shell(), activate: true, cancellationToken);
}

// Starts (or restarts) a subscription to document events and reports each one on the Output pad.
[Contribution]
public sealed class SampleWatchDocumentsCommand : Command
{
	static System.IDisposable? subscription;

	public override CommandConfiguration CommandConfiguration => new("Extensibility sample: watch documents") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
	};

	public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		var channel = await Extensibility.Views().Output.CreateOutputChannelAsync(SampleDocumentsCommand.ChannelName, cancellationToken);
		var next = await Extensibility.Documents().SubscribeAsync(new Listener(channel), @"\.cs$", cancellationToken);
		Interlocked.Exchange(ref subscription, next)?.Dispose();
		await channel.Writer.WriteLineAsync("watching documents");
	}

	sealed class Listener(OpenDevelop.Extensibility.Views.OutputChannel channel) : IDocumentEventsListener
	{
		public Task OpenedAsync(DocumentEventArgs e, CancellationToken cancellationToken) => channel.Writer.WriteLineAsync("event: Opened " + e.FilePath);
		public Task ClosedAsync(DocumentEventArgs e, CancellationToken cancellationToken) => channel.Writer.WriteLineAsync("event: Closed " + e.FilePath);
		public Task SavedAsync(DocumentEventArgs e, CancellationToken cancellationToken) => channel.Writer.WriteLineAsync("event: Saved " + e.FilePath);
		public Task SavingAsync(DocumentEventArgs e, CancellationToken cancellationToken) => channel.Writer.WriteLineAsync("event: Saving " + e.FilePath);
		public Task RenamedAsync(RenamedDocumentEventArgs e, CancellationToken cancellationToken) => channel.Writer.WriteLineAsync("event: Renamed " + e.OldFilePath + " -> " + e.FilePath);
		public Task ShownAsync(DocumentEventArgs e, CancellationToken cancellationToken) => channel.Writer.WriteLineAsync("event: Shown " + e.FilePath);
		public Task HiddenAsync(DocumentEventArgs e, CancellationToken cancellationToken) => channel.Writer.WriteLineAsync("event: Hidden " + e.FilePath);
	}
}

// Starts (or restarts) a subscription to solution events and reports each one on the Output pad.
[Contribution]
public sealed class SampleWatchSolutionCommand : Command
{
	static System.IDisposable? subscription;

	public override CommandConfiguration CommandConfiguration => new("Extensibility sample: watch the solution") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
	};

	public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		var channel = await Extensibility.Views().Output.CreateOutputChannelAsync(SampleDocumentsCommand.ChannelName, cancellationToken);
		var next = await Extensibility.Workspaces().SubscribeAsync(new Listener(channel), cancellationToken);
		Interlocked.Exchange(ref subscription, next)?.Dispose();
		await channel.Writer.WriteLineAsync("watching the solution");
	}

	// The Output pad clears its text when a solution closes, so every line repeats the events seen so far.
	sealed class Listener(OpenDevelop.Extensibility.Views.OutputChannel channel) : OpenDevelop.Extensibility.Workspaces.ISolutionEventsListener
	{
		readonly System.Collections.Generic.List<string> history = new();

		Task Write(string e)
		{
			history.Add(e); // listener calls arrive one at a time
			return channel.Writer.WriteLineAsync("solution events: " + string.Join(" | ", history));
		}

		public Task OpenedAsync(OpenDevelop.Extensibility.Workspaces.SolutionEventArgs e, CancellationToken cancellationToken) => Write("Opened " + e.SolutionPath);
		public Task ClosedAsync(OpenDevelop.Extensibility.Workspaces.SolutionEventArgs e, CancellationToken cancellationToken) => Write("Closed " + e.SolutionPath);
		public Task ProjectAddedAsync(OpenDevelop.Extensibility.Workspaces.SolutionEventArgs e, CancellationToken cancellationToken) => Write("ProjectAdded " + e.ProjectPath);
		public Task ProjectRemovedAsync(OpenDevelop.Extensibility.Workspaces.SolutionEventArgs e, CancellationToken cancellationToken) => Write("ProjectRemoved " + e.ProjectPath);
	}
}

// Starts (or restarts) a subscription to text changes of .cs files and reports each one on the Output pad.
[Contribution]
public sealed class SampleWatchTextCommand : Command
{
	static System.IDisposable? subscription;

	public override CommandConfiguration CommandConfiguration => new("Extensibility sample: watch text changes") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
	};

	public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		var channel = await Extensibility.Views().Output.CreateOutputChannelAsync(SampleDocumentsCommand.ChannelName, cancellationToken);
		var next = await Extensibility.Editor().SubscribeAsync(new Listener(channel), @"\.cs$", cancellationToken);
		Interlocked.Exchange(ref subscription, next)?.Dispose();
		await channel.Writer.WriteLineAsync("watching text changes");
	}

	sealed class Listener(OpenDevelop.Extensibility.Views.OutputChannel channel) : OpenDevelop.Extensibility.Editor.ITextViewChangedListener
	{
		public Task TextViewChangedAsync(OpenDevelop.Extensibility.Editor.TextViewChangedArgs e, CancellationToken cancellationToken)
			=> channel.Writer.WriteLineAsync("text changed: " + e.FilePath + " now " + (e.After == null ? "closed" : "starts with " + e.After.Document.Text.Split('\n')[0]));
	}
}

// Opens the most recent solution and reports what it opened on the Output pad.
[Contribution]
public sealed class SampleOpenRecentCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Extensibility sample: open the most recent solution") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
	};

	public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		var recent = await Extensibility.Workspaces().GetRecentSolutionsAsync(cancellationToken);
		bool opened = recent.Count > 0 && await Extensibility.Workspaces().OpenSolutionAsync(recent[0], cancellationToken);
		var channel = await Extensibility.Views().Output.CreateOutputChannelAsync(SampleDocumentsCommand.ChannelName, cancellationToken);
		await channel.Writer.WriteLineAsync("recent: " + (recent.Count > 0 ? recent[0] : "none") + " opened: " + opened);
	}
}

// A debugger visualizer (DebuggerVisualizerProvider, as in VisualStudio.Extensibility): offered beside string values,
// it shows the value with its length. ExtensionProcessHostTests creates one in the add-in host.
[Contribution]
public sealed class SampleStringVisualizer : OpenDevelop.Extensibility.DebuggerVisualizers.DebuggerVisualizerProvider
{
	public override OpenDevelop.Extensibility.DebuggerVisualizers.DebuggerVisualizerProviderConfiguration DebuggerVisualizerProviderConfiguration
		=> new("Extensibility sample visualizer", "System.String", "string");

	public override Task<OpenDevelop.Extensibility.ToolWindows.RemoteUserControl> CreateVisualizerAsync(
		OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerTarget target, CancellationToken cancellationToken)
		=> Task.FromResult<OpenDevelop.Extensibility.ToolWindows.RemoteUserControl>(new SampleVisualizerControl(new SampleVisualizerData(target), """
			<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Margin="8">
			  <TextBlock Text="{Binding Header}" />
			  <TextBox Text="{Binding Value, Mode=OneWay}" IsReadOnly="True" />
			</StackPanel>
			"""));
}

// As VS's RemoteUserControl.ControlLoadedAsync: counts how often the IDE's first showing reaches the control (once).
public sealed class SampleVisualizerControl : OpenDevelop.Extensibility.ToolWindows.RemoteUserControl
{
	readonly SampleVisualizerData data;

	public SampleVisualizerControl(SampleVisualizerData data, string xaml) : base(data, xaml) => this.data = data;

	public override Task ControlLoadedAsync(CancellationToken cancellationToken)
	{
		data.Loads++;
		return Task.CompletedTask;
	}
}

public sealed class SampleVisualizerData : OpenDevelop.Extensibility.ToolWindows.NotifyPropertyChangedObject
{
	int loads;

	public int Loads {
		get => loads;
		set => SetProperty(ref loads, value);
	}

	string state = "Available";

	public SampleVisualizerData(OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerTarget target)
	{
		Header = $"{target.Name} ({target.TypeName}), {target.Value.Length} characters";
		Value = target.Value;
		Module = target.TargetTypeModuleName == null ? "" : $"{target.TargetTypeModuleName} {target.TargetTypeModuleVersion}";
		// As VS's StateChanged: the IDE says when the debugger breaks (Available) or runs (Unavailable).
		target.StateChanged += (_, notification) => {
			State = notification.ToString();
			return Task.CompletedTask;
		};
	}

	public string Header { get; }

	public string Value { get; }

	/// <summary>The value's type's module and version (VS's TargetTypeModuleName/Version); empty when unknown.</summary>
	public string Module { get; }

	public string State {
		get => state;
		private set => SetProperty(ref state, value);
	}
}

// A text view margin (TextViewMarginProvider, as VisualStudio.Extensibility's ITextViewMarginProvider): C# editors get
// a narrow left margin naming their file and counting its lines. As in VS's WordCountMargin sample, the provider is also
// a text view listener: the one provider instance that created a margin hears about its view's edits and closing.
// ExtensibilitySampleTests.ExtensionMargin_ShowsInACSharpEditor finds it and watches the count follow an edit.
[Contribution]
public sealed class SampleMargin : OpenDevelop.Extensibility.Editor.TextViewMarginProvider, ITextViewChangedListener, ITextViewOpenClosedListener, ITextViewExtensionConfigurationProvider
{
	readonly System.Collections.Concurrent.ConcurrentDictionary<string, SampleMarginData> margins = new(StringComparer.OrdinalIgnoreCase);

	public override OpenDevelop.Extensibility.Editor.TextViewMarginProviderConfiguration TextViewMarginProviderConfiguration => new() {
		AppliesTo = [OpenDevelop.Extensibility.Editor.DocumentFilter.FromGlobPattern("**/*.cs")],
	};

	public TextViewExtensionConfiguration TextViewExtensionConfiguration => new() {
		AppliesTo = [OpenDevelop.Extensibility.Editor.DocumentFilter.FromGlobPattern("**/*.cs")],
	};

	public override async Task<OpenDevelop.Extensibility.ToolWindows.RemoteUserControl> CreateVisualElementAsync(
		OpenDevelop.Extensibility.Editor.TextViewMarginTarget textView, CancellationToken cancellationToken)
	{
		var data = margins.GetOrAdd(textView.FilePath, path => new SampleMarginData(path));
		data.Update(await Extensibility.Documents().GetDocumentTextAsync(textView.FilePath, cancellationToken));
		return new OpenDevelop.Extensibility.ToolWindows.RemoteUserControl(data, """
			<Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="SampleMarginBorder" Width="18">
			  <TextBlock x:Name="SampleMarginText" Text="{Binding Label}">
			    <TextBlock.LayoutTransform><RotateTransform Angle="-90" /></TextBlock.LayoutTransform>
			  </TextBlock>
			</Border>
			""");
	}

	public Task TextViewChangedAsync(TextViewChangedArgs e, CancellationToken cancellationToken)
	{
		if (e.After != null && margins.TryGetValue(e.FilePath, out SampleMarginData? data))
			data.Update(e.After.Document.Text);
		return Task.CompletedTask;
	}

	public Task TextViewOpenedAsync(TextViewSnapshot textView, CancellationToken cancellationToken) => Task.CompletedTask;

	public Task TextViewClosedAsync(TextViewSnapshot textView, CancellationToken cancellationToken)
	{
		margins.TryRemove(textView.Document.FilePath, out _);
		return Task.CompletedTask;
	}
}

// A margin in another container: the bottom-right corner, where VS's WordCountMargin sample puts its count.
[Contribution]
public sealed class SampleCornerMargin : OpenDevelop.Extensibility.Editor.TextViewMarginProvider
{
	public override OpenDevelop.Extensibility.Editor.TextViewMarginProviderConfiguration TextViewMarginProviderConfiguration => new() {
		MarginContainer = OpenDevelop.Extensibility.Editor.TextViewMarginContainer.BottomRightCorner,
		AppliesTo = [OpenDevelop.Extensibility.Editor.DocumentFilter.FromGlobPattern("**/*.cs")],
	};

	public override Task<OpenDevelop.Extensibility.ToolWindows.RemoteUserControl> CreateVisualElementAsync(
		OpenDevelop.Extensibility.Editor.TextViewMarginTarget textView, CancellationToken cancellationToken)
		=> Task.FromResult(new OpenDevelop.Extensibility.ToolWindows.RemoteUserControl(new SampleCornerData("corner: " + System.IO.Path.GetFileName(textView.FilePath)), """
			<TextBlock xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Text="{Binding Label}" Margin="4,0" />
			"""));
}

// Two margins in the Bottom container, laid out side by side as VS's grid cells: a fixed 160 pixel one and a star one
// taking the width left over.
[Contribution]
public sealed class SampleBottomFixedMargin : OpenDevelop.Extensibility.Editor.TextViewMarginProvider
{
	public override OpenDevelop.Extensibility.Editor.TextViewMarginProviderConfiguration TextViewMarginProviderConfiguration => new() {
		MarginContainer = OpenDevelop.Extensibility.Editor.TextViewMarginContainer.Bottom,
		GridUnitType = OpenDevelop.Extensibility.Editor.TextViewMarginGridUnitType.Pixel,
		GridCellLength = 160,
		AppliesTo = [OpenDevelop.Extensibility.Editor.DocumentFilter.FromGlobPattern("**/*.cs")],
	};

	public override Task<OpenDevelop.Extensibility.ToolWindows.RemoteUserControl> CreateVisualElementAsync(
		OpenDevelop.Extensibility.Editor.TextViewMarginTarget textView, CancellationToken cancellationToken)
		=> Task.FromResult(new OpenDevelop.Extensibility.ToolWindows.RemoteUserControl(new SampleCornerData("bottom-fixed: " + System.IO.Path.GetFileName(textView.FilePath)), """
			<TextBlock xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Text="{Binding Label}" />
			"""));
}

[Contribution]
public sealed class SampleBottomStarMargin : OpenDevelop.Extensibility.Editor.TextViewMarginProvider
{
	public override OpenDevelop.Extensibility.Editor.TextViewMarginProviderConfiguration TextViewMarginProviderConfiguration => new() {
		MarginContainer = OpenDevelop.Extensibility.Editor.TextViewMarginContainer.Bottom,
		GridUnitType = OpenDevelop.Extensibility.Editor.TextViewMarginGridUnitType.Star,
		AppliesTo = [OpenDevelop.Extensibility.Editor.DocumentFilter.FromGlobPattern("**/*.cs")],
	};

	public override Task<OpenDevelop.Extensibility.ToolWindows.RemoteUserControl> CreateVisualElementAsync(
		OpenDevelop.Extensibility.Editor.TextViewMarginTarget textView, CancellationToken cancellationToken)
		=> Task.FromResult(new OpenDevelop.Extensibility.ToolWindows.RemoteUserControl(new SampleCornerData("bottom-star: " + System.IO.Path.GetFileName(textView.FilePath)), """
			<TextBlock xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Text="{Binding Label}" />
			"""));
}

public sealed class SampleCornerData(string label) : OpenDevelop.Extensibility.ToolWindows.NotifyPropertyChangedObject
{
	public string Label { get; } = label;
}

public sealed class SampleMarginData : OpenDevelop.Extensibility.ToolWindows.NotifyPropertyChangedObject
{
	readonly string fileName;
	string label;

	public SampleMarginData(string filePath)
	{
		fileName = System.IO.Path.GetFileName(filePath);
		label = "sample: " + fileName;
	}

	public string Label { get => label; private set => SetProperty(ref label, value); }

	public void Update(string text) => Label = "sample: " + fileName + " (" + text.Split('\n').Length + " lines)";
}

// A tagger (TextViewTaggerProvider, as VisualStudio.Extensibility's ITextViewTaggerProvider with marker tags): in C#
// files it marks every "TODO" as a suggestion. ExtensibilitySampleTests.ExtensionTagger_MarksTodosInACSharpEditor reads them.
[Contribution]
public sealed class SampleTodoTagger : OpenDevelop.Extensibility.Editor.TextViewTaggerProvider
{
	public override OpenDevelop.Extensibility.Editor.TextViewTaggerProviderConfiguration TextViewTaggerProviderConfiguration => new() {
		AppliesTo = [OpenDevelop.Extensibility.Editor.DocumentFilter.FromGlobPattern("**/*.cs")],
	};

	public override Task<System.Collections.Generic.IReadOnlyList<OpenDevelop.Extensibility.Editor.TextMarkerTag>> GetTagsAsync(
		OpenDevelop.Extensibility.Editor.TextViewTaggerTarget textView, CancellationToken cancellationToken)
	{
		var tags = new System.Collections.Generic.List<OpenDevelop.Extensibility.Editor.TextMarkerTag>();
		for (int at = textView.Text.IndexOf("TODO", StringComparison.Ordinal); at >= 0; at = textView.Text.IndexOf("TODO", at + 4, StringComparison.Ordinal))
			tags.Add(new(new OpenDevelop.Extensibility.Editor.TextRange(at, 4), OpenDevelop.Extensibility.Editor.TextMarkerKind.Suggestion, "Sample: something to do"));
		return Task.FromResult<System.Collections.Generic.IReadOnlyList<OpenDevelop.Extensibility.Editor.TextMarkerTag>>(tags);
	}
}

// A completion source: in .sample files it offers names after '@'; "@someone" is inserted only when it is chosen, as
// GetInsertTextAsync says. ExtensionCompletionTests reads them.
[Contribution]
public sealed class SampleNameCompletion : CompletionSource
{
	public override CompletionSourceConfiguration CompletionSourceConfiguration => new() {
		AppliesTo = [DocumentFilter.FromGlobPattern("**/*.sample")],
		TriggerCharacters = "@",
	};

	public override Task<CompletionList?> GetCompletionsAsync(CompletionRequest request, CancellationToken cancellationToken)
	{
		// The name started at the caret, behind its '@'.
		int start = request.Position;
		while (start > 0 && char.IsLetter(request.Document[start - 1]))
			start--;
		if (start == 0 || request.Document[start - 1] != '@')
			return Task.FromResult<CompletionList?>(null);
		return Task.FromResult<CompletionList?>(new([
			new("ada") { InsertText = "ada()", CaretOffset = 4, Description = "Sample: Ada" },
			new("someone") { ResolvesInsertText = true },
		]) { ApplicableTo = new TextRange(start, request.Position - start) });
	}

	public override Task<string?> GetInsertTextAsync(CompletionItem item, CancellationToken cancellationToken)
		=> Task.FromResult<string?>(item.DisplayText + "-resolved");
}

// A quick info source: in .sample files the tooltip says which character is at the mouse.
[Contribution]
public sealed class SampleCharacterInfo : QuickInfoSource
{
	public override QuickInfoSourceConfiguration QuickInfoSourceConfiguration => new() {
		AppliesTo = [DocumentFilter.FromGlobPattern("**/*.sample")],
	};

	public override Task<string?> GetQuickInfoAsync(TextDocumentSnapshot document, int position, CancellationToken cancellationToken)
		=> Task.FromResult<string?>(position < document.Length && document[position] == '@' ? "Sample: a name follows" : null);
}

// An incremental tagger (as VisualStudio.Extensibility's TextViewTagger): in C# files it marks the lines with "FIXME" as
// warnings and looks again only at the lines an edit touches; a tag's tooltip says in which look it was made.
// WorkbenchTests.IncrementalTagger_LooksOnlyAtTheEditedLine reads them.
[Contribution]
public sealed class SampleFixmeTagger : TextViewTaggerProvider
{
	public override TextViewTaggerProviderConfiguration TextViewTaggerProviderConfiguration => new() {
		AppliesTo = [DocumentFilter.FromGlobPattern("**/*.cs")],
	};

	public override Task<TextViewTagger> CreateTaggerAsync(TextViewSnapshot textView, CancellationToken cancellationToken)
		=> Task.FromResult<TextViewTagger>(new Tagger());

	sealed class Tagger : TextViewTagger
	{
		int looks;

		protected override Task OnRequestTagsAsync(NormalizedTextRangeCollection requestedRanges, bool recalculateAll, CancellationToken cancellationToken)
			=> LookAsync(requestedRanges, cancellationToken);

		protected override async Task OnTextViewChangedAsync(TextViewChangedArgs e, CancellationToken cancellationToken)
			=> await LookAsync((await GetAllRequestedRangesAsync(e.After!.Document, cancellationToken)).Intersect(e.Edits.Select(edit => edit.RangeAfterEdit)), cancellationToken);

		Task LookAsync(NormalizedTextRangeCollection ranges, CancellationToken cancellationToken)
		{
			looks++;
			TextDocumentSnapshot document = ranges.TextDocumentSnapshot;
			var lines = new NormalizedTextRangeCollection(document, ranges.Select(r => {
				int start = document.GetLineFromPosition(r.Start).Range.Start;
				return new TextRange(document, start, document.GetLineFromPosition(r.End).Range.End - start);
			}));
			var tags = new List<TextMarkerTag>();
			foreach (TextRange line in lines) {
				for (int at = line.IndexOf("FIXME"); at >= 0;) {
					tags.Add(new(line.Slice(at, 5), TextMarkerKind.Warning, "Sample: fix this (look " + looks + ")"));
					int next = line.Slice(at + 5, line.Length - at - 5).IndexOf("FIXME");
					at = next < 0 ? -1 : at + 5 + next;
				}
			}
			return UpdateTagsAsync(lines, tags, cancellationToken);
		}
	}
}

/// <summary>A service the sample shares with extensions in other processes.</summary>
public interface ISampleGreetingService
{
	Task<string> GreetAsync(string name, CancellationToken cancellationToken);

	Task<int> GetProcessIdAsync(CancellationToken cancellationToken);
}

public sealed class SampleGreetingService : ISampleGreetingService
{
	readonly Greeter greeter;

	// Created for each client, with the extension's services.
	public SampleGreetingService(Greeter greeter) => this.greeter = greeter;

	[Contribution]
	public static BrokeredServiceConfiguration BrokeredServiceConfiguration => new("OpenDevelop.ExtensibilitySample.Greeting", new System.Version(1, 2), typeof(SampleGreetingService));

	public Task<string> GreetAsync(string name, CancellationToken cancellationToken) => name.Length == 0
		? throw new ArgumentException("Nobody to greet.") : Task.FromResult(greeter.Greeting + " to " + name);

	public Task<int> GetProcessIdAsync(CancellationToken cancellationToken) => Task.FromResult(Environment.ProcessId);
}

// Gets the sample's service as another extension would and shows what it answers.
// WorkbenchTests.SharedService_IsFoundThroughTheIde runs it.
[Contribution]
public sealed class SampleServiceCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Extensibility sample: call a shared service") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
	};

	public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		var service = await context.Extensibility.Services().GetServiceAsync<ISampleGreetingService>("OpenDevelop.ExtensibilitySample.Greeting", new System.Version(1, 0), cancellationToken);
		var newer = await context.Extensibility.Services().GetServiceAsync<ISampleGreetingService>("OpenDevelop.ExtensibilitySample.Greeting", new System.Version(2, 0), cancellationToken);
		var all = await context.Extensibility.Services().GetServicesAsync<ISampleGreetingService>("OpenDevelop.ExtensibilitySample.Greeting", new System.Version(1, 0), cancellationToken);
		foreach (var one in all)
			(one as IDisposable)?.Dispose();
		using (service as IDisposable)
			await Extensibility.Shell().ShowPromptAsync((service == null ? "(no service)" : await service.GreetAsync("a client", cancellationToken))
				+ "; version 2: " + (newer == null ? "none" : "found") + "; all: " + all.Count, PromptOptions.OK, cancellationToken);
	}
}

// A CodeLens provider (ICodeLensProvider, as in VisualStudio.Extensibility): in C# files every method gets a lens that
// counts its lines; clicking it counts the clicks into the label and asks the IDE to show the labels again.
[Contribution]
public sealed class SampleLineCountCodeLensProvider : ExtensionPart, OpenDevelop.Extensibility.Editor.ICodeLensProvider,
	OpenDevelop.Extensibility.Editor.ITextViewExtensionConfigurationProvider
{
	// Clicks per method, on the provider: the IDE asks for new lenses after an Invalidate, so a lens cannot keep them.
	readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> clicks = new();

	public OpenDevelop.Extensibility.Editor.CodeLensProviderConfiguration CodeLensProviderConfiguration => new("Sample line count") { Priority = 10 };

	public OpenDevelop.Extensibility.Editor.TextViewExtensionConfiguration TextViewExtensionConfiguration => new() {
		AppliesTo = [OpenDevelop.Extensibility.Editor.DocumentFilter.FromGlobPattern("**/*.cs")],
	};

	public Task<OpenDevelop.Extensibility.Editor.CodeLens?> TryCreateCodeLensAsync(OpenDevelop.Extensibility.Editor.CodeElement codeElement,
		OpenDevelop.Extensibility.Editor.CodeElementContext codeElementContext, CancellationToken cancellationToken)
		=> Task.FromResult<OpenDevelop.Extensibility.Editor.CodeLens?>(
			codeElement.Kind.IsOfKind(OpenDevelop.Extensibility.Editor.CodeElementKind.KnownValues.Method) ? new LineCountLens(this, codeElement.UniqueIdentifier,
				codeElement.Description + (codeElement.ProjectGuid is { } project ? " in " + project.ToString("D") : "")) : null);

	sealed class LineCountLens : OpenDevelop.Extensibility.Editor.InvokableCodeLens
	{
		readonly SampleLineCountCodeLensProvider provider;
		readonly string id, name;

		public LineCountLens(SampleLineCountCodeLensProvider provider, string id, string name)
		{
			this.provider = provider;
			this.id = id;
			this.name = name;
		}

		public override Task<OpenDevelop.Extensibility.Editor.CodeLensLabel> GetLabelAsync(OpenDevelop.Extensibility.Editor.CodeElementContext codeElementContext, CancellationToken cancellationToken)
		{
			var document = codeElementContext.Document;
			int first = document.GetLineNumberFromPosition(codeElementContext.Range.Start);
			int last = document.GetLineNumberFromPosition(codeElementContext.Range.End);
			int clicks = provider.clicks.GetValueOrDefault(id);
			return Task.FromResult(new OpenDevelop.Extensibility.Editor.CodeLensLabel {
				Text = "sample: " + (last - first + 1) + " lines" + (clicks > 0 ? ", " + clicks + " clicks" : ""),
				Tooltip = name + (codeElementContext.Properties.TryGetValue("note", out string? note) ? " (" + note + ")" : ""),
			});
		}

		public override Task ExecuteAsync(OpenDevelop.Extensibility.Editor.CodeElementContext codeElementContext, IClientContext clientContext, CancellationToken cancellationToken)
		{
			provider.clicks.AddOrUpdate(id, 1, (_, n) => n + 1);
			Invalidate();
			return Task.CompletedTask;
		}
	}
}

// Sets a setting's category, description and order where it is declared.
static class SampleSettingDeclarations
{
	public static T WithAction<T>(this T setting, SettingAction action) where T : Setting
	{
		setting.Actions = setting.Actions.Append(action).ToArray();
		return setting;
	}

	public static T InCategory<T>(this T setting, SettingCategory category, string description, int order) where T : Setting
	{
		setting.ParentCategory = category;
		setting.Description = description;
		setting.Order = order;
		return setting;
	}
}

// An external settings provider (ExternalSettingsProvider, as in VisualStudio.Extensibility): its values live in the
// extension's own store, here a dictionary of the add-in host process, and the IDE's options page reads and writes them
// through the provider.
// An external list whose item action runs in the add-in host: it writes the item next to the active document.
[Contribution]
public sealed class SampleListSettingsProvider : ExternalSettingsProvider
{
	// Its "store" is a marker file next to the active document.
	public override async Task OpenBackingStoreAsync(IClientContext clientContext, CancellationToken cancellationToken)
	{
		string? path = await clientContext.GetActiveDocumentPathAsync(cancellationToken);
		if (path != null)
			await System.IO.File.WriteAllTextAsync(path + ".store", "opened", cancellationToken);
	}

	public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("sampleList", "Sample list", null, new ExternalSetting[] {
		new ExternalSetting.StringArray("paths", "Paths") {
			GetValue = (id, ct) => Task.FromResult<ExternalSettingOperationResult<string[]>>(new[] { "a", "b" }),
			SetValue = (value, id, ct) => Task.FromResult(ExternalSettingOperationResult.Success()),
			ItemActions = new[] {
				new ExternalArrayItemAction<string>("Mark") {
					IsEnabled = (item, id, ct) => Task.FromResult(item != "locked"),
					Execute = async (item, id, context, ct) => {
						string? path = await context.GetActiveDocumentPathAsync(ct);
						if (path != null)
							await System.IO.File.WriteAllTextAsync(path + ".marked", id + ":" + item, ct);
						NotifySettingValuesChanged(new[] { id }); // the IDE's open page reads the list again
					},
				},
			},
		},
	});
}

[Contribution]
public sealed class SampleExternalSettingsProvider : ExternalSettingsProvider
{
	static readonly Dictionary<string, string> Store = new() { ["greeting"] = "hello" };

	public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("sampleStore", "Sample store", null, new ExternalSetting[] {
		new ExternalSetting.String("greeting", "Greeting") {
			MaxStringLength = 20,
			GetValue = (id, ct) => Task.FromResult<ExternalSettingOperationResult<string>>(Store[id]),
			SetValue = (value, id, ct) => { Store[id] = value; return Task.FromResult(ExternalSettingOperationResult.Success()); },
		},
	});
}
