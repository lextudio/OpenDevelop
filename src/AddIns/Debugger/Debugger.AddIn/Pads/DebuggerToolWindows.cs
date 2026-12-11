using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>
	/// What the debugger's tool windows have in common. Their classes keep the names their pads had, which saved layouts
	/// know them by.
	/// </summary>
	static class DebuggerToolWindows
	{
		/// <summary>Docked at the bottom, listed in the Debug menu and closed until the user or a debugging layout shows it.</summary>
		public static ToolWindowConfiguration Configure(string title, ImageMoniker icon) => new(title) {
			Placement = ToolWindowPlacement.Bottom,
			Category = "Debugger",
			Icon = icon,
			AllowAutoCreation = false,
		};
	}
}
