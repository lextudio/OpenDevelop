#pragma warning disable OD0001 // OptionsPanel, Pad and DisplayBinding are obsolete for add-ins; these are the IDE's own.
using ICSharpCode.SharpDevelop.Editor.Bookmarks;
using ICSharpCode.SharpDevelop.Editor.Search;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.OptionPanels;
using ICSharpCode.SharpDevelop.Services;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// What the workbench's assembly adds to the IDE besides commands, beside <see cref="ShellContributions"/>: its pads, options
	/// pages, toolbar controls and ways to open a file. A pad's id is the key of the shortcut the user gave it.
	/// </summary>
	public static class WorkbenchContributions
	{
		[Contribution]
		public static HostContribution Tools { get; } =
			HostContribution.Pad(typeof(ToolsPad), "${res:Pad.Tools.Title}", ToolWindowPlacement.Left, "PadIcons.Toolbar")
				.WithId("SideBar").WithOrder(10);

		[Contribution]
		public static HostContribution Outline { get; } =
			HostContribution.Pad(typeof(OutlinePad), "${res:MainWindow.Windows.OutlinePad}", ToolWindowPlacement.Left, "PadIcons.Toolbar", hidden: true)
				.WithId("OutlinePad").WithOrder(20);

		[Contribution]
		public static HostContribution ErrorList { get; } =
			HostContribution.Pad(typeof(ErrorListPad), "${res:Pad.ErrorList.Title}", ToolWindowPlacement.Bottom, "PadIcons.ErrorList")
				.WithId("ErrorList").WithOrder(30);

		[Contribution]
		public static HostContribution TaskList { get; } =
			HostContribution.Pad(typeof(TaskListPad), "${res:MainWindow.Windows.TaskList}", ToolWindowPlacement.Bottom, "PadIcons.TaskList")
				.WithId("TaskList").WithOrder(40);

		[Contribution]
		public static HostContribution Output { get; } =
			HostContribution.Pad(typeof(CompilerMessageView), "${res:MainWindow.Windows.OutputWindow}", ToolWindowPlacement.Bottom, "PadIcons.Output")
				.WithId("OutputPad").WithOrder(50);

		[Contribution]
		public static HostContribution Properties { get; } =
			HostContribution.Pad(typeof(PropertyPad), "${res:MainWindow.Windows.PropertiesScoutLabel}", ToolWindowPlacement.Right, "Icons.16x16.PropertiesIcon")
				.WithId("PropertyPad").WithOrder(60).WithShortcut(new CommandShortcut(ModifierKey.None, "F4"));

		[Contribution]
		public static HostContribution SearchResults { get; } =
			HostContribution.Pad(typeof(SearchResultsPad), "${res:MainWindow.Windows.SearchResultsLabel}", ToolWindowPlacement.Bottom, "PadIcons.FindResults", "Tools", hidden: true)
				.WithId("SearchResults").WithOrder(70);

		[Contribution]
		public static HostContribution Bookmarks { get; } =
			HostContribution.Pad(typeof(BookmarkPad), "${res:MainWindow.Windows.BookmarksLabel}", ToolWindowPlacement.Bottom, "PadIcons.Bookmarks", "Tools", hidden: true)
				.WithId("Bookmarks").WithOrder(80);

		[Contribution]
		public static HostContribution DefinitionView { get; } =
			HostContribution.Pad(typeof(DefinitionViewPad), "${res:MainWindow.Windows.DefinitionViewLabel}", ToolWindowPlacement.Bottom, "PadIcons.DefinitionView", "Tools", hidden: true)
				.WithId("DefinitionView").WithOrder(90);

		// A MEF pane (ProjectBrowserViewModel) shows it; GetPad, BringPadToFront and the View menu still find it by this pad.
		[Contribution]
		public static HostContribution ProjectBrowser { get; } =
			HostContribution.Pad(typeof(ProjectBrowserPad), "${res:ProjectBrowser.PadTitle}", ToolWindowPlacement.Left)
				.WithId("ProjectBrowser").WithOrder(100);

		// Tools > Options > General, between the pages of ShellContributions.
		[Contribution]
		public static HostContribution IdeTheme { get; } =
			HostContribution.OptionsPanel(typeof(IdeThemeOptions), "${res:Dialog.Options.IDEOptions.IdeTheme.Title}", OptionsCategory.General)
				.WithId("IdeTheme").WithOrder(10).WithInsertPosition("MacWindowIntegration", "SelectStyle");

		[Contribution]
		public static HostContribution Keyboard { get; } =
			HostContribution.OptionsPanel(typeof(KeyboardShortcutsOptions), "${res:Dialog.Options.IDEOptions.Keyboard.PanelName}", OptionsCategory.General)
				.WithId("Keyboard").WithOrder(20).WithInsertPosition("TaskListOptions", "MacWindowIntegration");

		[Contribution]
		public static HostContribution LoadSave { get; } =
			HostContribution.OptionsPanel(typeof(LoadSaveOptions), "${res:Dialog.Options.IDEOptions.LoadSaveOptions.PanelName}", OptionsCategory.General)
				.WithId("LoadSave").WithOrder(30).WithInsertPosition("TaskListOptions", "Keyboard");

		[Contribution]
		public static HostContribution Updates { get; } =
			HostContribution.OptionsPanel(typeof(UpdatesOptions), "${res:UpdatesOptions.Updates}", OptionsCategory.General)
				.WithId("Updates").WithOrder(40).WithInsertPosition("TaskListOptions", "LoadSave");

		// Controls on the toolbars.
		[Contribution]
		public static HostContribution OutputCategories { get; } =
			HostContribution.ToolBarControl(typeof(ShowOutputFromComboBox), ShellPlacements.CompilerMessageViewToolbar, insertBefore: "CategorySelectSeparator")
				.WithId("CategorySelect");

		// Disables itself while debugging.
		[Contribution]
		public static HostContribution LaunchTarget { get; } =
			HostContribution.ToolBarControl(typeof(LaunchTargetDropDownButton), CommandPlacement.ToolBar("Debug"), insertBefore: "SteppingSeparator")
				.WithId("LaunchTarget");

		[Contribution]
		public static HostContribution TaskListScope { get; } =
			HostContribution.ToolBarControl(typeof(SelectScopeComboBox), ShellPlacements.TaskListToolbar).WithId("SelectScope");

		[Contribution]
		public static HostContribution ErrorListScopeFilter { get; } =
			HostContribution.ToolBarControl(typeof(ErrorListScopeComboBox), ShellPlacements.ErrorListToolbar, insertBefore: "Errors").WithId("ErrorListScope");

		[Contribution]
		public static HostContribution ErrorListSourceFilter { get; } =
			HostContribution.ToolBarControl(typeof(ErrorListSourceComboBox), ShellPlacements.ErrorListToolbar, insertAfter: "Messages").WithId("ErrorListSource");

		// Auto-detect is asked first; every editor that takes any file names ShellExecute to come before it.
		[Contribution]
		public static HostContribution AutoDetect { get; } =
			HostContribution.DisplayBinding(typeof(AutoDetectDisplayBinding), ".*", secondary: false,
				"${res:Gui.ProjectBrowser.OpenWith.Bindings.AutoDetect}").WithId("AutoDetect").WithOrder(10);

		[Contribution]
		public static HostContribution ShellExecute { get; } =
			HostContribution.DisplayBinding(typeof(ShellExecuteDisplayBinding), ".*", secondary: false,
				"${res:Gui.ProjectBrowser.OpenWith.Bindings.DefaultWindowsApplication}").WithId("ShellExecute").WithOrder(20);
	}
}
