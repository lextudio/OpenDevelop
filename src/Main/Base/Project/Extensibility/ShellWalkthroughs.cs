#pragma warning disable ODEXT003 // Walkthroughs are OpenDevelop's own addition to the API.
using ICSharpCode.SharpDevelop.Commands;
using ICSharpCode.SharpDevelop.Project.Commands;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>The walkthroughs of the IDE itself. Those of an add-in are in that add-in.</summary>
	public static class ShellWalkthroughs
	{
		static ActivationConstraint Editing(string fileNamePattern) => WalkthroughConditions.Editing(fileNamePattern);

		static WalkthroughAction NewSolution => WalkthroughAction.Command<CreateNewSolution>("${res:Walkthrough.NewSolution}");

		static WalkthroughAction StartDebugging => WalkthroughAction.Command<StartDebuggingCommand>("${res:Walkthrough.StartDebugging}");

		[Contribution]
		public static Walkthrough LearnCSharp { get; } = new("learn-csharp", "${res:Walkthrough.CSharp.Title}", "${res:Walkthrough.CSharp.Description}",
			new WalkthroughStep("create", "${res:Walkthrough.CSharp.Create.Title}", "${res:Walkthrough.CSharp.Create.Text}") {
				Action = NewSolution,
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.CSharp),
			},
			new WalkthroughStep("write", "${res:Walkthrough.CSharp.Write.Title}", "${res:Walkthrough.CSharp.Write.Text}") {
				CompletedWhen = Editing(@"\.cs$"),
			},
			new WalkthroughStep("run", "${res:Walkthrough.CSharp.Run.Title}", "${res:Walkthrough.CSharp.Run.Text}") {
				Action = StartDebugging,
				CompletedWhen = ShellExtension.IsDebugging | ShellExtension.ExternalSession,
			},
			new WalkthroughStep("loop", "${res:Walkthrough.CSharp.Loop.Title}", "${res:Walkthrough.CSharp.Loop.Text}"),
			new WalkthroughStep("breakpoint", "${res:Walkthrough.CSharp.Breakpoint.Title}", "${res:Walkthrough.CSharp.Breakpoint.Text}") {
				CompletedWhen = ShellExtension.DebuggeePaused,
			},
			new WalkthroughStep("more", "${res:Walkthrough.CSharp.More.Title}", "${res:Walkthrough.CSharp.More.Text}") {
				Action = WalkthroughAction.Open("${res:Walkthrough.CSharp.More.Button}", "https://learn.microsoft.com/dotnet/csharp/tour-of-csharp/"),
			}) { Order = 10, Group = WalkthroughGroup.StartHere };

		[Contribution]
		public static Walkthrough FirstConsoleProgram { get; } = new("first-console-program", "${res:Walkthrough.Console.Title}", "${res:Walkthrough.Console.Description}",
			new WalkthroughStep("create", "${res:Walkthrough.CSharp.Create.Title}", "${res:Walkthrough.CSharp.Create.Text}") {
				Action = NewSolution,
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.CSharp),
			},
			new WalkthroughStep("write", "${res:Walkthrough.Console.Write.Title}", "${res:Walkthrough.Console.Write.Text}") {
				CompletedWhen = Editing(@"\.cs$"),
			},
			new WalkthroughStep("run", "${res:Walkthrough.CSharp.Run.Title}", "${res:Walkthrough.Console.Run.Text}") {
				Action = StartDebugging,
				CompletedWhen = ShellExtension.IsDebugging | ShellExtension.ExternalSession,
			},
			new WalkthroughStep("breakpoint", "${res:Walkthrough.Wpf.Breakpoint.Title}", "${res:Walkthrough.Console.Breakpoint.Text}") {
				CompletedWhen = ShellExtension.DebuggeePaused,
			}) { Order = 15, Group = WalkthroughGroup.StartHere };

		[Contribution]
		public static Walkthrough FirstWpfProgram { get; } = new("first-wpf-program", "${res:Walkthrough.Wpf.Title}", "${res:Walkthrough.Wpf.Description}",
			new WalkthroughStep("create", "${res:Walkthrough.Wpf.Create.Title}", "${res:Walkthrough.Wpf.Create.Text}") {
				Action = NewSolution,
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.WPF),
			},
			new WalkthroughStep("design", "${res:Walkthrough.Wpf.Design.Title}", "${res:Walkthrough.Wpf.Design.Text}") {
				CompletedWhen = Editing(@"\.xaml$"),
			},
			new WalkthroughStep("code", "${res:Walkthrough.Wpf.Code.Title}", "${res:Walkthrough.Wpf.Code.Text}") {
				CompletedWhen = Editing(@"\.xaml\.(cs|vb)$"),
			},
			new WalkthroughStep("run", "${res:Walkthrough.Wpf.Run.Title}", "${res:Walkthrough.Wpf.Run.Text}") {
				Action = StartDebugging,
				CompletedWhen = ShellExtension.IsDebugging | ShellExtension.ExternalSession,
			},
			new WalkthroughStep("breakpoint", "${res:Walkthrough.Wpf.Breakpoint.Title}", "${res:Walkthrough.Wpf.Breakpoint.Text}") {
				CompletedWhen = ShellExtension.DebuggeePaused,
			}) { Order = 20, Group = WalkthroughGroup.Applications };

		[Contribution]
		public static Walkthrough FirstFormsProgram { get; } = new("first-windows-forms-program", "${res:Walkthrough.Forms.Title}", "${res:Walkthrough.Wpf.Description}",
			new WalkthroughStep("create", "${res:Walkthrough.Forms.Create.Title}", "${res:Walkthrough.Forms.Create.Text}") {
				Action = NewSolution,
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.WindowsForms),
			},
			new WalkthroughStep("design", "${res:Walkthrough.Wpf.Design.Title}", "${res:Walkthrough.Forms.Design.Text}") {
				CompletedWhen = Editing(@"\.(cs|vb)$"),
			},
			// The design and the code are one document, so that only the start of the program tells that the code is written.
			new WalkthroughStep("code", "${res:Walkthrough.Wpf.Code.Title}", "${res:Walkthrough.Wpf.Code.Text}\n\n${res:Walkthrough.Wpf.Run.Text}") {
				Action = StartDebugging,
				CompletedWhen = ShellExtension.IsDebugging | ShellExtension.ExternalSession,
			},
			new WalkthroughStep("breakpoint", "${res:Walkthrough.Wpf.Breakpoint.Title}", "${res:Walkthrough.Wpf.Breakpoint.Text}") {
				CompletedWhen = ShellExtension.DebuggeePaused,
			}) { Order = 22, Group = WalkthroughGroup.Applications };

		[Contribution]
		public static Walkthrough FirstWebPage { get; } = new("first-web-page", "${res:Walkthrough.Web.Title}", "${res:Walkthrough.Web.Description}",
			new WalkthroughStep("create", "${res:Walkthrough.Web.Create.Title}", "${res:Walkthrough.Web.Create.Text}") {
				Action = NewSolution,
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.AspNetCore),
			},
			new WalkthroughStep("write", "${res:Walkthrough.Web.Write.Title}", "${res:Walkthrough.Web.Write.Text}") {
				CompletedWhen = Editing(@"\.cs$"),
			},
			new WalkthroughStep("run", "${res:Walkthrough.CSharp.Run.Title}", "${res:Walkthrough.Web.Run.Text}") {
				Action = StartDebugging,
				CompletedWhen = ShellExtension.IsDebugging | ShellExtension.ExternalSession,
			},
			new WalkthroughStep("address", "${res:Walkthrough.Web.Address.Title}", "${res:Walkthrough.Web.Address.Text}")) {
				Order = 24, Group = WalkthroughGroup.Applications,
				// A web server cannot run inside a page of the browser.
				VisibleWhen = !ActivationConstraint.ClientContext(ShellContextKey.IsBrowser, "^true$"),
			};

		[Contribution]
		public static Walkthrough SingleFileProgram { get; } = new("single-file-program", "${res:Walkthrough.File.Title}", "${res:Walkthrough.File.Description}",
			new WalkthroughStep("create", "${res:Walkthrough.File.Create.Title}", "${res:Walkthrough.File.Create.Text}") {
				Action = WalkthroughAction.Command<CreateNewFile>("${res:Walkthrough.File.Create.Button}"),
				CompletedWhen = ShellExtension.FileBasedAppActive,
			},
			new WalkthroughStep("write", "${res:Walkthrough.File.Write.Title}", "${res:Walkthrough.File.Write.Text}") {
				CompletedWhen = ShellExtension.FileBasedAppActive & ShellExtension.DocumentNeedsSaving,
			},
			new WalkthroughStep("run", "${res:Walkthrough.File.Run.Title}", "${res:Walkthrough.File.Run.Text}") {
				Action = WalkthroughAction.Command<RunFileBasedApp>("${res:XML.MainMenu.DebugMenu.RunFileBasedApp}"),
			},
			new WalkthroughStep("breakpoint", "${res:Walkthrough.File.Debug.Title}", "${res:Walkthrough.File.Debug.Text}") {
				Action = WalkthroughAction.Command<DebugFileBasedApp>("${res:XML.MainMenu.DebugMenu.DebugFileBasedApp}"),
				CompletedWhen = ShellExtension.DebuggeePaused,
			},
			new WalkthroughStep("arguments", "${res:Walkthrough.File.Arguments.Title}", "${res:Walkthrough.File.Arguments.Text}") {
				// Without a button, as the pad folds a step with one when it is done, and the line to type would be gone.
				CompletedWhen = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, @"(?i)(\.run|launchSettings)\.json$")
					& ShellExtension.DocumentNeedsSaving,
			},
			new WalkthroughStep("package", "${res:Walkthrough.File.Package.Title}", "${res:Walkthrough.File.Package.Text}"),
			new WalkthroughStep("convert", "${res:Walkthrough.File.Convert.Title}", "${res:Walkthrough.File.Convert.Text}") {
				Action = WalkthroughAction.Command<ConvertFileBasedAppToProject>("${res:XML.MainMenu.BuildMenu.ConvertFileBasedApp}"),
			}) {
				Order = 16, Group = WalkthroughGroup.StartHere,
				// The page has no "dotnet run" and no terminal of the system.
				VisibleWhen = !ActivationConstraint.ClientContext(ShellContextKey.IsBrowser, "^true$"),
			};

		[Contribution]
		public static Walkthrough FirstExtension { get; } = new("first-extension", "${res:Walkthrough.Extension.Title}", "${res:Walkthrough.Extension.Description}",
			new WalkthroughStep("create", "${res:Walkthrough.Extension.Create.Title}", "${res:Walkthrough.Extension.Create.Text}") {
				Action = NewSolution,
				CompletedWhen = ActivationConstraint.SolutionHasProjectBuildProperty("OpenDevelopUseExtensibility", "^(?i)true$"),
			},
			new WalkthroughStep("look", "${res:Walkthrough.Extension.Look.Title}", "${res:Walkthrough.Extension.Look.Text}"),
			new WalkthroughStep("change", "${res:Walkthrough.Extension.Change.Title}", "${res:Walkthrough.Extension.Change.Text}") {
				CompletedWhen = Editing(@"\.cs$"),
			},
			new WalkthroughStep("run", "${res:Walkthrough.Extension.Run.Title}", "${res:Walkthrough.Extension.Run.Text}") {
				Action = StartDebugging,
				CompletedWhen = ShellExtension.IsDebugging | ShellExtension.ExternalSession,
			},
			new WalkthroughStep("breakpoint", "${res:Walkthrough.Extension.Breakpoint.Title}", "${res:Walkthrough.Extension.Breakpoint.Text}") {
				CompletedWhen = ShellExtension.DebuggeePaused,
			},
			new WalkthroughStep("more", "${res:Walkthrough.Extension.More.Title}", "${res:Walkthrough.Extension.More.Text}") {
				Action = WalkthroughAction.Open("${res:Walkthrough.Extension.More.Button}", "https://opendevelop.net/extensibility/getting-started"),
			}) {
				Order = 50, Group = WalkthroughGroup.ToolsAndExtensions,
				// The page cannot start a second IDE.
				VisibleWhen = !ActivationConstraint.ClientContext(ShellContextKey.IsBrowser, "^true$"),
			};

		[Contribution]
		public static Walkthrough WpfDataAndStyles { get; } = new("wpf-data-and-styles", "${res:Walkthrough.WpfData.Title}", "${res:Walkthrough.WpfData.Description}",
			new WalkthroughStep("create", "${res:Walkthrough.Wpf.Create.Title}", "${res:Walkthrough.Wpf.Create.Text}") {
				Action = NewSolution,
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.WPF),
			},
			new WalkthroughStep("bind", "${res:Walkthrough.WpfData.Bind.Title}", "${res:Walkthrough.WpfData.Bind.Text}") {
				CompletedWhen = Editing(@"\.xaml$"),
			},
			new WalkthroughStep("style", "${res:Walkthrough.WpfData.Style.Title}", "${res:Walkthrough.WpfData.Style.Text}"),
			new WalkthroughStep("data", "${res:Walkthrough.WpfData.Data.Title}", "${res:Walkthrough.WpfData.Data.Text}"),
			new WalkthroughStep("list", "${res:Walkthrough.WpfData.List.Title}", "${res:Walkthrough.WpfData.List.Text}"),
			new WalkthroughStep("generator", "${res:Walkthrough.WpfData.Generator.Title}", "${res:Walkthrough.WpfData.Generator.Text}") {
				CompletedWhen = ActivationConstraint.SolutionHasProjectBuildProperty("UseLibreWpfXamlSourceGenerator", "^(?i)true$"),
			},
			new WalkthroughStep("expression", "${res:Walkthrough.WpfData.Expression.Title}", "${res:Walkthrough.WpfData.Expression.Text}"),
			new WalkthroughStep("xbind", "${res:Walkthrough.WpfData.XBind.Title}", "${res:Walkthrough.WpfData.XBind.Text}"),
			new WalkthroughStep("run", "${res:Walkthrough.CSharp.Run.Title}", "${res:Walkthrough.WpfData.Run.Text}") {
				Action = StartDebugging,
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.WPF) & (ShellExtension.IsDebugging | ShellExtension.ExternalSession),
			}) {
				Order = 21, Group = WalkthroughGroup.Applications,
				VisibleWhen = !ActivationConstraint.ClientContext(ShellContextKey.IsBrowser, "^true$"),
			};

		[Contribution]
		public static Walkthrough MoveToOpenAvalon { get; } = new("move-to-openavalon", "${res:Walkthrough.Migrate.Title}", "${res:Walkthrough.Migrate.Description}",
			new WalkthroughStep("prepare", "${res:Walkthrough.Migrate.Prepare.Title}", "${res:Walkthrough.Migrate.Prepare.Text}"),
			new WalkthroughStep("line", "${res:Walkthrough.Migrate.Line.Title}", "${res:Walkthrough.Migrate.Line.Text}") {
				CompletedWhen = ActivationConstraint.SolutionHasProjectBuildProperty("IsOpenAvalonDesktop", "^(?i)true$"),
			},
			new WalkthroughStep("build", "${res:Walkthrough.Build.Title}", "${res:Walkthrough.Migrate.Build.Text}"),
			new WalkthroughStep("design", "${res:Walkthrough.Migrate.Design.Title}", "${res:Walkthrough.Migrate.Design.Text}"),
			new WalkthroughStep("run", "${res:Walkthrough.CSharp.Run.Title}", "${res:Walkthrough.Migrate.Run.Text}") {
				Action = StartDebugging,
				CompletedWhen = ActivationConstraint.SolutionHasProjectBuildProperty("IsOpenAvalonDesktop", "^(?i)true$") & (ShellExtension.IsDebugging | ShellExtension.ExternalSession),
			},
			new WalkthroughStep("more", "${res:Walkthrough.Extension.More.Title}", "${res:Walkthrough.Migrate.More.Text}") {
				Action = WalkthroughAction.Open("${res:Walkthrough.Extension.More.Button}", "https://opendevelop.net/ui-framework/migrating"),
			}) {
				Order = 23, Group = WalkthroughGroup.Applications,
				VisibleWhen = !ActivationConstraint.ClientContext(ShellContextKey.IsBrowser, "^true$"),
			};

		[Contribution]
		public static Walkthrough FirstBlazorApp { get; } = new("first-blazor-app", "${res:Walkthrough.Blazor.Title}", "${res:Walkthrough.Blazor.Description}",
			new WalkthroughStep("create", "${res:Walkthrough.Blazor.Create.Title}", "${res:Walkthrough.Blazor.Create.Text}") {
				Action = NewSolution,
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.AspNetCore),
			},
			new WalkthroughStep("run", "${res:Walkthrough.Blazor.Run.Title}", "${res:Walkthrough.Blazor.Run.Text}") {
				Action = StartDebugging,
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.AspNetCore) & (ShellExtension.IsDebugging | ShellExtension.ExternalSession),
			},
			new WalkthroughStep("page", "${res:Walkthrough.Blazor.Page.Title}", "${res:Walkthrough.Blazor.Page.Text}") {
				CompletedWhen = Editing(@"\.razor$"),
			},
			new WalkthroughStep("link", "${res:Walkthrough.Blazor.Link.Title}", "${res:Walkthrough.Blazor.Link.Text}"),
			new WalkthroughStep("breakpoint", "${res:Walkthrough.Wpf.Breakpoint.Title}", "${res:Walkthrough.Blazor.Breakpoint.Text}") {
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.AspNetCore) & ShellExtension.DebuggeePaused,
			}) {
				Order = 25, Group = WalkthroughGroup.Applications,
				VisibleWhen = !ActivationConstraint.ClientContext(ShellContextKey.IsBrowser, "^true$"),
			};

		[Contribution]
		public static Walkthrough FirstWebApi { get; } = new("first-web-api", "${res:Walkthrough.WebApi.Title}", "${res:Walkthrough.WebApi.Description}",
			new WalkthroughStep("create", "${res:Walkthrough.WebApi.Create.Title}", "${res:Walkthrough.WebApi.Create.Text}") {
				Action = NewSolution,
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.AspNetCore),
			},
			new WalkthroughStep("write", "${res:Walkthrough.WebApi.Write.Title}", "${res:Walkthrough.WebApi.Write.Text}") {
				CompletedWhen = Editing(@"\.cs$"),
			},
			new WalkthroughStep("run", "${res:Walkthrough.WebApi.Run.Title}", "${res:Walkthrough.WebApi.Run.Text}") {
				Action = StartDebugging,
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.AspNetCore) & (ShellExtension.IsDebugging | ShellExtension.ExternalSession),
			},
			new WalkthroughStep("breakpoint", "${res:Walkthrough.WebApi.Breakpoint.Title}", "${res:Walkthrough.WebApi.Breakpoint.Text}") {
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.AspNetCore) & ShellExtension.DebuggeePaused,
			},
			new WalkthroughStep("openapi", "${res:Walkthrough.WebApi.Openapi.Title}", "${res:Walkthrough.WebApi.Openapi.Text}")) {
				Order = 26, Group = WalkthroughGroup.Applications,
				VisibleWhen = !ActivationConstraint.ClientContext(ShellContextKey.IsBrowser, "^true$"),
			};

		[Contribution]
		public static Walkthrough LearnVisualBasic { get; } = new("learn-visual-basic", "${res:Walkthrough.VisualBasic.Title}", "${res:Walkthrough.VisualBasic.Description}",
			new WalkthroughStep("create", "${res:Walkthrough.CSharp.Create.Title}", "${res:Walkthrough.VisualBasic.Create.Text}") {
				Action = NewSolution,
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.VB),
			},
			new WalkthroughStep("write", "${res:Walkthrough.CSharp.Write.Title}", "${res:Walkthrough.VisualBasic.Write.Text}") {
				CompletedWhen = Editing(@"\.vb$"),
			},
			new WalkthroughStep("run", "${res:Walkthrough.CSharp.Run.Title}", "${res:Walkthrough.CSharp.Run.Text}") {
				Action = StartDebugging,
				CompletedWhen = ShellExtension.IsDebugging | ShellExtension.ExternalSession,
			},
			new WalkthroughStep("loop", "${res:Walkthrough.CSharp.Loop.Title}", "${res:Walkthrough.VisualBasic.Loop.Text}"),
			new WalkthroughStep("breakpoint", "${res:Walkthrough.CSharp.Breakpoint.Title}", "${res:Walkthrough.CSharp.Breakpoint.Text}") {
				CompletedWhen = ShellExtension.DebuggeePaused,
			},
			new WalkthroughStep("window", "${res:Walkthrough.VisualBasic.Window.Title}", "${res:Walkthrough.VisualBasic.Window.Text}") {
				Action = NewSolution,
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.VB) & ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.WindowsForms),
			},
			new WalkthroughStep("button", "${res:Walkthrough.VisualBasic.Button.Title}", "${res:Walkthrough.VisualBasic.Button.Text}") {
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.WindowsForms) & ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.VB) & (ShellExtension.IsDebugging | ShellExtension.ExternalSession),
			},
			new WalkthroughStep("more", "${res:Walkthrough.CSharp.More.Title}", "${res:Walkthrough.VisualBasic.More.Text}") {
				Action = WalkthroughAction.Open("${res:Walkthrough.OpenManual}", "https://opendevelop.net/manual/vb-fsharp-desktop"),
			}) {
				Order = 11, Group = WalkthroughGroup.Languages,
			};

		[Contribution]
		public static Walkthrough KnowTheIde { get; } = new("know-the-ide", "${res:Walkthrough.Ide.Title}", "${res:Walkthrough.Ide.Description}",
			new WalkthroughStep("open", "${res:Walkthrough.Ide.Open.Title}", "${res:Walkthrough.Ide.Open.Text}") {
				Action = NewSolution,
				CompletedWhen = ActivationConstraint.SolutionState(SolutionState.Exists),
			},
			new WalkthroughStep("pads", "${res:Walkthrough.Ide.Pads.Title}", "${res:Walkthrough.Ide.Pads.Text}"),
			new WalkthroughStep("layout", "${res:Walkthrough.Ide.Layout.Title}", "${res:Walkthrough.Ide.Layout.Text}"),
			new WalkthroughStep("goto", "${res:Walkthrough.Ide.Goto.Title}", "${res:Walkthrough.Ide.Goto.Text}"),
			new WalkthroughStep("options", "${res:Walkthrough.Ide.Options.Title}", "${res:Walkthrough.Ide.Options.Text}") {
				Action = WalkthroughAction.Command<OptionsCommand>("${res:Walkthrough.Ide.Options.Button}"),
			},
			new WalkthroughStep("more", "${res:Walkthrough.CSharp.More.Title}", "${res:Walkthrough.Ide.More.Text}") {
				Action = WalkthroughAction.Open("${res:Walkthrough.OpenManual}", "https://opendevelop.net/manual/"),
			}) {
				Order = 3, Group = WalkthroughGroup.StartHere,
			};

		[Contribution]
		public static Walkthrough OpenExistingProject { get; } = new("open-existing-project", "${res:Walkthrough.Existing.Title}", "${res:Walkthrough.Existing.Description}",
			new WalkthroughStep("open", "${res:Walkthrough.Existing.Open.Title}", "${res:Walkthrough.Existing.Open.Text}") {
				Action = WalkthroughAction.Command<LoadSolution>("${res:Walkthrough.Existing.Open.Button}"),
				CompletedWhen = ActivationConstraint.SolutionState(SolutionState.Exists),
			},
			new WalkthroughStep("trust", "${res:Walkthrough.Existing.Trust.Title}", "${res:Walkthrough.Existing.Trust.Text}"),
			new WalkthroughStep("build", "${res:Walkthrough.Build.Title}", "${res:Walkthrough.Existing.Build.Text}"),
			new WalkthroughStep("run", "${res:Walkthrough.File.Run.Title}", "${res:Walkthrough.Existing.Run.Text}") {
				Action = StartDebugging,
				CompletedWhen = ShellExtension.IsDebugging | ShellExtension.ExternalSession,
			},
			new WalkthroughStep("folder", "${res:Walkthrough.Existing.Folder.Title}", "${res:Walkthrough.Existing.Folder.Text}"),
			new WalkthroughStep("more", "${res:Walkthrough.Extension.More.Title}", "${res:Walkthrough.Existing.More.Text}") {
				Action = WalkthroughAction.Open("${res:Walkthrough.OpenManual}", "https://opendevelop.net/manual/projects"),
			}) {
				Order = 5, Group = WalkthroughGroup.StartHere,
				VisibleWhen = !ActivationConstraint.ClientContext(ShellContextKey.IsBrowser, "^true$"),
			};

		[Contribution]
		public static Walkthrough SeveralProjects { get; } = new("several-projects", "${res:Walkthrough.Projects.Title}", "${res:Walkthrough.Projects.Description}",
			new WalkthroughStep("create", "${res:Walkthrough.CreateProgram}", "${res:Walkthrough.Projects.Create.Text}") {
				Action = NewSolution,
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.CSharp) | ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.VB),
			},
			new WalkthroughStep("library", "${res:Walkthrough.Projects.Library.Title}", "${res:Walkthrough.Projects.Library.Text}"),
			new WalkthroughStep("class", "${res:Walkthrough.Projects.Class.Title}", "${res:Walkthrough.Projects.Class.Text}"),
			new WalkthroughStep("reference", "${res:Walkthrough.Projects.Reference.Title}", "${res:Walkthrough.Projects.Reference.Text}"),
			new WalkthroughStep("use", "${res:Walkthrough.Projects.Use.Title}", "${res:Walkthrough.Projects.Use.Text}"),
			new WalkthroughStep("run", "${res:Walkthrough.CSharp.Run.Title}", "${res:Walkthrough.Projects.Run.Text}") {
				Action = StartDebugging,
				CompletedWhen = ShellExtension.IsDebugging | ShellExtension.ExternalSession,
			}) {
				Order = 18, Group = WalkthroughGroup.StartHere,
				VisibleWhen = !ActivationConstraint.ClientContext(ShellContextKey.IsBrowser, "^true$"),
			};

		[Contribution]
		public static Walkthrough PublishExtension { get; } = new("publish-extension", "${res:Walkthrough.PublishExtension.Title}", "${res:Walkthrough.PublishExtension.Description}",
			new WalkthroughStep("open", "${res:Walkthrough.PublishExtension.Open.Title}", "${res:Walkthrough.PublishExtension.Open.Text}") {
				CompletedWhen = ActivationConstraint.SolutionHasProjectBuildProperty("OpenDevelopUseExtensibility", "^(?i)true$"),
			},
			new WalkthroughStep("pack", "${res:Walkthrough.PublishExtension.Pack.Title}", "${res:Walkthrough.PublishExtension.Pack.Text}"),
			new WalkthroughStep("test", "${res:Walkthrough.PublishExtension.Test.Title}", "${res:Walkthrough.PublishExtension.Test.Text}"),
			new WalkthroughStep("release", "${res:Walkthrough.PublishExtension.Release.Title}", "${res:Walkthrough.PublishExtension.Release.Text}"),
			new WalkthroughStep("users", "${res:Walkthrough.PublishExtension.Users.Title}", "${res:Walkthrough.PublishExtension.Users.Text}"),
			new WalkthroughStep("more", "${res:Walkthrough.CSharp.More.Title}", "${res:Walkthrough.PublishExtension.More.Text}") {
				Action = WalkthroughAction.Open("${res:Walkthrough.Extension.More.Button}", "https://opendevelop.net/extensibility/publishing"),
			}) {
				Order = 52, Group = WalkthroughGroup.ToolsAndExtensions,
				VisibleWhen = !ActivationConstraint.ClientContext(ShellContextKey.IsBrowser, "^true$"),
			};
	}
}
