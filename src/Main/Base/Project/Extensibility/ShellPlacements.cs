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
	}
}
