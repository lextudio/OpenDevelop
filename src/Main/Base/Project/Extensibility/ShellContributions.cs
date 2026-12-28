#pragma warning disable OD0001 // OptionsPanel is obsolete for add-ins; these are the IDE's own pages.
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Editor.CodeCompletion;
using ICSharpCode.SharpDevelop.Gui.OptionPanels;
using ICSharpCode.SharpDevelop.Gui.OptionPanels.ServiceReference;
using ICSharpCode.SharpDevelop.Project.PortableLibrary;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Documents;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// What this assembly adds to the IDE besides commands: options pages, file icons, project behaviors and the like. Those of the
	/// workbench's assembly are in its <c>WorkbenchContributions</c>. An id that is not a class name is one the user's settings,
	/// saved layouts or other add-ins know.
	/// </summary>
	public static class ShellContributions
	{
		// Tools > Options > General. The workbench's pages (theme, keyboard, load and save, updates) go between these.
		[Contribution]
		public static HostContribution SelectCulture { get; } =
			HostContribution.OptionsPanel(typeof(SelectCulturePanel), "${res:Dialog.Options.IDEOptions.SelectCulture.PanelName}", OptionsCategory.General)
				.WithId("SelectCulture").WithOrder(10);

		[Contribution]
		public static HostContribution SelectStyle { get; } =
			HostContribution.OptionsPanel(typeof(SelectStylePanel), "${res:Dialog.Options.IDEOptions.SelectVisualStyle.PanelName}", OptionsCategory.General)
				.WithId("SelectStyle").WithOrder(20);

		[Contribution]
		public static HostContribution TaskListOptions { get; } =
			HostContribution.OptionsPanel(typeof(TaskListOptionsPanel), "${res:Dialog.Options.IDEOptions.TaskListOptions.PanelName}", OptionsCategory.General)
				.WithId("TaskListOptions").WithOrder(40);

		[Contribution]
		public static HostContribution OutputWindowOptions { get; } =
			HostContribution.OptionsPanel(typeof(OutputWindowOptionsPanel), "${res:Dialog.Options.IDEOptions.OutputPanel.Title}", OptionsCategory.General)
				.WithId("OutputWindowOptions").WithOrder(50);

		[Contribution]
		public static HostContribution ProjectAndSolution { get; } =
			HostContribution.OptionsPanel(typeof(ProjectAndSolutionOptions), "${res:Dialog.Options.IDEOptions.ProjectAndSolutionOptions.PanelName}", OptionsCategory.General)
				.WithId("ProjectAndSolutionOptions").WithOrder(60);

		[Contribution]
		public static HostContribution DotNetSdk { get; } =
			HostContribution.OptionsPanel(typeof(DotNetSdkOptions), ".NET SDK", OptionsCategory.General).WithId("DotNetSdkOptions").WithOrder(70);

		[Contribution]
		public static HostContribution PreviewFeatures { get; } =
			HostContribution.OptionsPanel(typeof(FeatureFlagsPanel), "${res:Dialog.Options.IDEOptions.PreviewFeatures.PanelName}", OptionsCategory.General)
				.WithId("PreviewFeatures").WithOrder(80);

		// Tools > Options > Coding, Text Editor and Tools.
		[Contribution]
		public static HostContribution CodeGeneration { get; } =
			HostContribution.OptionsPanel(typeof(CodeGenerationPanel), "${res:Dialog.Options.IDEOptions.CodeGenerationOptionsPanel.Title}", OptionsCategory.Coding)
				.WithId("CodeGeneration").WithOrder(10);

		[Contribution]
		public static HostContribution StandardHeader { get; } =
			HostContribution.OptionsPanel(typeof(EditStandardHeaderPanel), "${res:Dialog.Options.IDEOptions.EditStandardHeaderPanel.Title}", OptionsCategory.Coding)
				.WithId("EditStandardHeaderPanel").WithOrder(20);

		[Contribution]
		public static HostContribution CodeCompletion { get; } =
			HostContribution.OptionsPanel(typeof(CodeCompletionOptionPanel), "${res:Dialog.Options.IDEOptions.TextEditor.CodeCompletion.PanelName}", OptionsCategory.TextEditor)
				.WithId("CodeCompletion").WithOrder(10);

		[Contribution]
		public static HostContribution ClassificationColors { get; } =
			HostContribution.OptionsPanel(typeof(ExtensionClassificationColorsPanel), "${res:Dialog.Options.IDEOptions.TextEditor.FontsAndColors.PanelName}", OptionsCategory.TextEditor)
				.WithId("ExtensionClassificationColors").WithOrder(20);

		[Contribution]
		public static HostContribution ExternalTools { get; } =
			HostContribution.OptionsPanel(typeof(ExternalToolPanel), "${res:Dialog.Options.ExternalToolsText}", OptionsCategory.Tools)
				.WithId("ExternalTools").WithOrder(10);

		[Contribution]
		public static HostContribution ServiceReferences { get; } =
			HostContribution.OptionsPanel(typeof(ServiceReferenceOptionsPanel), "${res:Dialog.Options.ServicesReferencesText}", OptionsCategory.Tools)
				.WithId("ServiceReferences").WithOrder(20);

		// Project Options of managed projects.
		[Contribution]
		public static HostContribution CustomTool { get; } =
			HostContribution.ProjectOptionsPanel(typeof(ProjectCustomToolOptionsPanel), "${res:ICSharpCode.SharpDevelop.Internal.Project.ProjectFile.CustomTool}")
				.WithId("CustomTool");

		// Other add-ins' tooltips name this one to come after it.
		[Contribution]
		public static HostContribution DebuggerToolTips { get; } =
			HostContribution.TextEditorToolTipProvider(typeof(DebuggerTextAreaToolTipProvider)).WithId("DefaultDebuggerToolTips");

		// Copy in the context menus of the Error List and the Task List.
		[Contribution]
		public static HostContribution ErrorListCopy { get; } =
			HostContribution.HostCommandItem(HostCommand.Copy, ShellPlacements.ErrorListTaskContextMenu, order: -1).WithId("Copy");

		[Contribution]
		public static HostContribution TaskListCopy { get; } =
			HostContribution.HostCommandItem(HostCommand.Copy, ShellPlacements.TaskListTaskContextMenu).WithId("Copy");

		// Portable class libraries.
		[Contribution]
		public static HostContribution PortableLibraryBehavior { get; } =
			HostContribution.ProjectBehavior(typeof(PortableLibraryProjectBehavior), IsPortableLibrary).WithOrder(10);

		[Contribution]
		public static HostContribution ConvertToPortableLibraryBehavior { get; } =
			HostContribution.ProjectBehavior(typeof(ConvertToPortableLibraryProjectBehavior),
				!IsPortableLibrary & ActivationConstraint.ClientContext(ClientContextKey.Project.Language, "^(C#|VB)$")).WithOrder(20);

		// A project template's RunCommand names this path.
		[Contribution]
		public static HostContribution CheckPortableLibrary { get; } =
			HostContribution.ProjectTemplateCommand(typeof(CheckPortableLibraryInstalled), "/SharpDevelop/BackendBindings/TemplateCommands/CheckPortableLibraryInstalled");

		static ActivationConstraint IsPortableLibrary => ActivationConstraint.ClientContext(ShellContextKey.IsPortableLibrary, "^true$");

		// The Project Browser's icons of files that no language or editor add-in describes.
		[Contribution]
		public static FileType ResourceFiles { get; } = Icon("ResourceFile", "Resource files", "Icons.16x16.ResourceFileIcon", ".resources", ".resx");

		[Contribution]
		public static FileType XmlFiles { get; } = Icon("XmlFile", "XML files", "FileIcons.XmlIcon", ".xml");

		[Contribution]
		public static FileType DtdFiles { get; } = Icon("DtdFile", "Document type definitions", "Icons.16x16.DTDIcon", ".dtd");

		[Contribution]
		public static FileType XsdFiles { get; } = Icon("XsdFile", "XML schemas", "Icons.16x16.XSDIcon", ".xsd");

		[Contribution]
		public static FileType XslFiles { get; } = Icon("XslFile", "XSL style sheets", "Icons.16x16.XSLIcon", ".xsl");

		[Contribution]
		public static FileType HtmlFiles { get; } = Icon("HtmlFile", "HTML files", "Icons.16x16.HTMLIcon", ".html", ".htm");

		[Contribution]
		public static FileType AspFiles { get; } = Icon("AspFile", "ASP.NET files", "Icons.16x16.ASPFileIcon", ".asp", ".aspx");

		[Contribution]
		public static FileType AddInFiles { get; } = Icon("AddInFile", "Add-in manifests", "Icons.16x16.AddInIcon", ".addin");

		[Contribution]
		public static FileType TextFiles { get; } = Icon("TextFile", "Text files", "Icons.16x16.TextFileIcon", ".txt", ".doc");

		[Contribution]
		public static FileType CssFiles { get; } = Icon("CssFile", "Style sheets", "Icons.16x16.CSSIcon", ".css");

		[Contribution]
		public static FileType StrongNameKeyFiles { get; } = Icon("StrongNameKeyFile", "Strong name keys", "Icons.16x16.StrongNameKeyFileIcon", ".snk");

		// Only the icon: the file dialogs' filters come from the add-ins that open these files.
		static FileType Icon(string id, string displayName, string icon, params string[] extensions)
			=> new("OpenDevelop." + id, displayName, extensions) { Icon = icon, InFileDialogs = false };

		// Help > Walkthroughs and the Start Page open it; it is not there until then.
		[Contribution]
		public static HostContribution Walkthroughs { get; } =
			HostContribution.Pad(typeof(ICSharpCode.SharpDevelop.Workbench.WalkthroughPad), "${res:Walkthrough.Title}", OpenDevelop.Extensibility.ToolWindows.ToolWindowPlacement.Right, "KnownMonikers.HelpTableOfContents", hidden: true)
				.WithId("Walkthroughs").WithOrder(300);
	}
}
