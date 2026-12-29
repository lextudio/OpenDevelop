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
		// A document of this kind has changes: the user works on it.
		static ActivationConstraint Editing(string fileNamePattern)
			=> ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, fileNamePattern) & ShellExtension.DocumentNeedsSaving;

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
	}
}
