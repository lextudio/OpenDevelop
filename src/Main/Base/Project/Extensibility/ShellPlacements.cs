using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>The menus and toolbars of the IDE that only its own commands are placed in, beside <see cref="CommandPlacement.KnownPlacements"/>.</summary>
	public static class ShellPlacements
	{
		public static CommandPlacement FileClose { get; } = CommandPlacement.AtPath("/SharpDevelop/Workbench/MainMenu/File/Close");
		public static CommandPlacement FileNew { get; } = CommandPlacement.AtPath("/SharpDevelop/Workbench/MainMenu/File/New");
		public static CommandPlacement FileRecentFiles { get; } = CommandPlacement.AtPath("/SharpDevelop/Workbench/MainMenu/File/RecentFiles");
		public static CommandPlacement FileRecentProjects { get; } = CommandPlacement.AtPath("/SharpDevelop/Workbench/MainMenu/File/RecentProjects");
		public static CommandPlacement Window { get; } = CommandPlacement.AtPath("/SharpDevelop/Workbench/MainMenu/Window");
		/// <summary>The menu of the Navigate Back split button.</summary>
		public static CommandPlacement NavigateBack { get; } = CommandPlacement.AtPath("/SharpDevelop/Workbench/ToolBar/Navigation/NavigateBack");
		public static CommandPlacement ViewDebugger { get; } = CommandPlacement.AtPath("/SharpDevelop/Workbench/MainMenu/View/Debugger");
		public static CommandPlacement ViewTools { get; } = CommandPlacement.AtPath("/SharpDevelop/Workbench/MainMenu/View/Tools");
		public static CommandPlacement Build { get; } = CommandPlacement.AtPath("/SharpDevelop/Workbench/MainMenu/Build");
		public static CommandPlacement BuildSetConfiguration { get; } = CommandPlacement.AtPath("/SharpDevelop/Workbench/MainMenu/Build/SetConfiguration");
		public static CommandPlacement BuildSetPlatform { get; } = CommandPlacement.AtPath("/SharpDevelop/Workbench/MainMenu/Build/SetPlatform");
		public static CommandPlacement BookmarkPadToolbar { get; } = CommandPlacement.AtPath("/SharpDevelop/Pads/BookmarkPad/Toolbar", isToolBar: true);
		public static CommandPlacement CommonConsoleToolBar { get; } = CommandPlacement.AtPath("/SharpDevelop/Pads/CommonConsole/ToolBar", isToolBar: true);
		public static CommandPlacement CompilerMessageViewContextMenu { get; } = CommandPlacement.AtPath("/SharpDevelop/Pads/CompilerMessageView/ContextMenu");
		public static CommandPlacement CompilerMessageViewToolbar { get; } = CommandPlacement.AtPath("/SharpDevelop/Pads/CompilerMessageView/Toolbar", isToolBar: true);
		public static CommandPlacement ErrorListTaskContextMenu { get; } = CommandPlacement.AtPath("/SharpDevelop/Pads/ErrorList/TaskContextMenu");
		public static CommandPlacement ErrorListToolbar { get; } = CommandPlacement.AtPath("/SharpDevelop/Pads/ErrorList/Toolbar", isToolBar: true);
		public static CommandPlacement TaskListTaskContextMenu { get; } = CommandPlacement.AtPath("/SharpDevelop/Pads/TaskList/TaskContextMenu");
		public static CommandPlacement TaskListToolbar { get; } = CommandPlacement.AtPath("/SharpDevelop/Pads/TaskList/Toolbar", isToolBar: true);
		public static CommandPlacement SearchResultPadToolbarShowLast { get; } = CommandPlacement.AtPath("/SharpDevelop/Pads/SearchResultPad/Toolbar/ShowLast");
		public static CommandPlacement ProjectBrowserContextMenuCommonAdd { get; } = CommandPlacement.AtPath("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/Common/Add");
		public static CommandPlacement ProjectBrowserContextMenuCommonEdit { get; } = CommandPlacement.AtPath("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/Common/Edit");
		public static CommandPlacement ProjectBrowserContextMenuCommonEditBase { get; } = CommandPlacement.AtPath("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/Common/EditBase");
		public static CommandPlacement ProjectBrowserContextMenuCommonEditProject { get; } = CommandPlacement.AtPath("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/Common/EditProject");
		public static CommandPlacement ProjectBrowserContextMenuCommonMembership { get; } = CommandPlacement.AtPath("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/Common/Membership");
		public static CommandPlacement ProjectBrowserContextMenuCommonOpen { get; } = CommandPlacement.AtPath("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/Common/Open");
		public static CommandPlacement ProjectBrowserContextMenuProjectActions { get; } = CommandPlacement.AtPath("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/ProjectActions");
		public static CommandPlacement ProjectBrowserContextMenuReferenceNode { get; } = CommandPlacement.AtPath("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/ReferenceNode");
		/// <summary>The menu of several selected nodes. A command placed here gets all of them.</summary>
		public static CommandPlacement ProjectBrowserContextMenuSeveralNodes { get; } = CommandPlacement.AtPath("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/SeveralNodes");
		public static CommandPlacement ProjectBrowserContextMenuSolutionFolderNode { get; } = CommandPlacement.AtPath("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/SolutionFolderNode");
		public static CommandPlacement ProjectBrowserContextMenuSolutionFolderNodeAdd { get; } = CommandPlacement.AtPath("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/SolutionFolderNode/Add");
		public static CommandPlacement ProjectBrowserContextMenuSolutionItemNode { get; } = CommandPlacement.AtPath("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/SolutionItemNode");
	}
}
