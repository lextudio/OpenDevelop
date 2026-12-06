using System;
using Debugger.AddIn.Android;
using Debugger.AddIn.HotReload;
using Debugger.AddIn.Ios;
using Debugger.AddIn.Options;
using Debugger.AddIn.TreeModel;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Gui.OptionPanels;
using ICSharpCode.SharpDevelop.Gui.Pads;
using ICSharpCode.SharpDevelop.Services;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.ToolWindows;

namespace Debugger.AddIn
{
	/// <summary>
	/// The debugger, written against OpenDevelop.Extensibility. It runs in the IDE's process. Its visualizers, pad
	/// toolbars and context menus are its own: the visualizers are listed in code
	/// (<see cref="Visualizers.VisualizerDescriptors"/>) and the menus are context menus it owns.
	/// </summary>
	[Contribution]
	public sealed class DebuggerExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.Debugger", new Version(1, 0), "David Srbecký", "Debugger",
				"SharpDevelop Managed Debugger"),
			RequiresInProcessHosting = true,
		};

		static ActivationConstraint Debugging { get; } = ActivationConstraint.ClientContext(ClientContextKey.Debugger.IsDebugging, "^true$");
		static ActivationConstraint NotDebugging { get; } = ActivationConstraint.ClientContext(ClientContextKey.Debugger.IsDebugging, "^false$");
		static ActivationConstraint Paused { get; } = Debugging & ActivationConstraint.ClientContext(ClientContextKey.Debugger.IsProcessRunning, "^false$");

		// The target frameworks IosSimulatorDebugSupport and AndroidDebugSupport debug: .NET 11 or later.
		const string Net11OrLater = @"net(1[1-9]|[2-9]\d|\d{3,})\.\d+";
		static ActivationConstraint IosProject(string key) =>
			ActivationConstraint.ClientContext(ClientContextKey.Shell.OperatingSystem, "^macos$")
			& ActivationConstraint.ClientContext(key, "(^|;)" + Net11OrLater + "-ios");
		static ActivationConstraint AndroidProject(string key) =>
			ActivationConstraint.ClientContext(key, "(^|;)" + Net11OrLater + @"-android(\d+(\.\d+)*)?(;|$)");

		/// <summary>The Call Stack pad's context menu.</summary>
		internal static CommandPlacement CallStackMenu { get; } = CommandPlacement.ContextMenu("Debugger.CallStack");
		/// <summary>The context menu of a value in a debugger tooltip, the Locals pad or the Watch pad.</summary>
		internal static CommandPlacement ValueNodeMenu { get; } = CommandPlacement.ContextMenu("Debugger.Tooltips.ValueNode");
		/// <summary>The context menu of a value whose evaluation failed.</summary>
		internal static CommandPlacement ErrorNodeMenu { get; } = CommandPlacement.ContextMenu("Debugger.Tooltips.ErrorNode");
		/// <summary>The Watch pad's toolbar.</summary>
		internal static CommandPlacement WatchToolBar { get; } = CommandPlacement.PadToolBar("WatchPad");

		static CommandPlacement AndroidDeviceMenu { get; } = CommandPlacement.Submenu(CommandPlacement.KnownPlacements.DebugMenu, "AndroidDebugDevice",
			"${res:MainWindow.Windows.Debug.AndroidDevice}", insertBefore: "ExecutionControlSeparator",
			visibleWhen: AndroidProject(ClientContextKey.Solution.StartupProjectTargetFrameworks));
		static CommandPlacement IosSimulatorMenu { get; } = CommandPlacement.Submenu(CommandPlacement.KnownPlacements.DebugMenu, "IosSimulator",
			"${res:MainWindow.Windows.Debug.IosSimulator}", insertBefore: "ExecutionControlSeparator",
			visibleWhen: IosProject(ClientContextKey.Solution.StartupProjectTargetFrameworks));

		// The IDE's debugger service, and what the debugger adds to projects and the launch target drop-down.
		[Contribution]
		public static HostContribution DebuggerService { get; } = HostContribution.ServiceContract(typeof(IDebuggerService), typeof(WindowsDebugger));
		[Contribution]
		public static HostContribution AndroidBehavior { get; } = HostContribution.ProjectBehavior(typeof(AndroidDebugProjectBehavior),
			AndroidProject(ClientContextKey.Project.TargetFrameworks));
		[Contribution]
		public static HostContribution IosBehavior { get; } = HostContribution.ProjectBehavior(typeof(IosSimulatorProjectBehavior),
			IosProject(ClientContextKey.Project.TargetFrameworks));
		[Contribution]
		public static HostContribution IosDevices { get; } = HostContribution.LaunchTargetDeviceSource(typeof(IosSimulatorLaunchTargetDeviceSource));
		[Contribution]
		public static HostContribution AndroidDevices { get; } = HostContribution.LaunchTargetDeviceSource(typeof(AndroidLaunchTargetDeviceSource));
		/// <summary>Edit and Continue for ordinary C# projects; WPF and WinUI have their own XAML adapters.</summary>
		[Contribution]
		public static HostContribution CSharpHotReload { get; } = HostContribution.HotReloadAdapter(typeof(CSharpApplicationHotReloadAdapter));

		// The text editor's context menu.
		[Contribution]
		public static HostContribution SetCurrentStatement { get; } = HostContribution.MenuCommand(typeof(SetCurrentStatementCommand),
			"${res:MainWindow.Windows.Debug.SetCurrentStatement}", CommandPlacement.KnownPlacements.TextEditorContextMenu, icon: "Icons.16x16.Debug.StepInto",
			order: 10, visibleWhen: Paused);
		[Contribution]
		public static HostContribution RunToCursor { get; } = HostContribution.MenuCommand(typeof(RunToCursorCommand),
			"${res:MainWindow.Windows.Debug.RunToCursor}", CommandPlacement.KnownPlacements.TextEditorContextMenu, icon: "Icons.16x16.Debug.StepInto",
			order: 20, visibleWhen: Debugging, shortcut: new CommandShortcut(ModifierKey.Control, "F10"));
		[Contribution]
		public static HostContribution InsertLogpoint { get; } = HostContribution.MenuCommand(typeof(InsertLogpointCommand),
			"${res:MainWindow.Windows.Debug.InsertLogpoint}", CommandPlacement.KnownPlacements.TextEditorContextMenu, order: 30, separatorBefore: true);
		[Contribution]
		public static HostContribution ToggleBreakpoint { get; } = HostContribution.HostCommandItem(HostCommand.ToggleBreakpoint,
			CommandPlacement.KnownPlacements.TextEditorContextMenu, order: 40);
		[Contribution]
		public static HostContribution DisableBreakpoint { get; } = HostContribution.MenuCommand(typeof(DisableBreakpointMenuCommand),
			"${res:MainWindow.Windows.Debug.Conditional.Breakpoints.DisableBreakpoint}", CommandPlacement.KnownPlacements.TextEditorContextMenu, order: 50,
			visibleWhen: ActivationConstraint.ClientContext(ClientContextKey.Debugger.BreakpointAtCaret, "^enabled$"));
		[Contribution]
		public static HostContribution EnableBreakpoint { get; } = HostContribution.MenuCommand(typeof(EnableBreakpointMenuCommand),
			"${res:MainWindow.Windows.Debug.Conditional.Breakpoints.EnableBreakpoint}", CommandPlacement.KnownPlacements.TextEditorContextMenu, order: 60,
			visibleWhen: ActivationConstraint.ClientContext(ClientContextKey.Debugger.BreakpointAtCaret, "^disabled$"));

		// Debug
		[Contribution]
		public static HostContribution DebugExecutable { get; } = HostContribution.MenuCommand(typeof(DebugExecutableMenuCommand),
			"${res:MainWindow.Windows.Debug.DebugExecutable}", CommandPlacement.KnownPlacements.DebugMenu, order: 10, enabledWhen: NotDebugging,
			insertBefore: "ExecutionControlSeparator");
		[Contribution]
		public static HostContribution AndroidDeviceChoices { get; } = HostContribution.MenuItemBuilder(typeof(AndroidDebugDeviceMenuBuilder), AndroidDeviceMenu);
		[Contribution]
		public static HostContribution IosSimulatorChoices { get; } = HostContribution.MenuItemBuilder(typeof(IosSimulatorMenuBuilder), IosSimulatorMenu);
		[Contribution]
		public static HostContribution Restart { get; } = HostContribution.MenuCommand(typeof(RestartDebuggerCommand),
			"${res:MainWindow.Windows.Debug.Restart}", CommandPlacement.KnownPlacements.DebugMenu, icon: "Icons.16x16.Debug.Restart", order: 20,
			visibleWhen: Debugging, shortcut: new CommandShortcut(ModifierKey.Control | ModifierKey.Shift, "F5"));
		[Contribution]
		public static HostContribution AddWatchExpression { get; } = HostContribution.MenuCommand(typeof(AddWatchExpressionCommand),
			"${res:MainWindow.Windows.Debug.AddWatchExpression}", CommandPlacement.KnownPlacements.DebugMenu, icon: "Icons.16x16.WatchAdd", order: 30,
			enabledWhen: ActivationConstraint.ClientContext(ClientContextKey.Shell.IsTextSelected, "^true$"),
			shortcut: new CommandShortcut(ModifierKey.Control, "F7"));

		// Pads, their toolbars and context menus.
		[Contribution]
		public static HostContribution ShowExternalCode { get; } = HostContribution.MenuCommand(typeof(ToggleShowExternalCodeCommand),
			"${res:MainWindow.Windows.Debug.CallStack.ShowExternalCode}", CallStackMenu, checkBox: true);
		[Contribution]
		public static HostContribution EnableAllBreakpoints { get; } = HostContribution.MenuCommand(typeof(EnableAllBreakpointsCommand),
			"${res:MainWindow.Windows.Debug.Conditional.Breakpoints.EnableBreakpoint}", CommandPlacement.KnownPlacements.BreakpointsPadToolBar,
			icon: "Icons.16x16.Debug.EnableAllBreakpoints", order: 10);
		[Contribution]
		public static HostContribution DisableAllBreakpoints { get; } = HostContribution.MenuCommand(typeof(DisableAllBreakpointsCommand),
			"${res:MainWindow.Windows.Debug.Conditional.Breakpoints.DisableBreakpoint}", CommandPlacement.KnownPlacements.BreakpointsPadToolBar,
			icon: "Icons.16x16.Debug.DisableAllBreakpoints", order: 20);
		[Contribution]
		public static HostContribution DeleteAllBreakpoints { get; } = HostContribution.MenuCommand(typeof(DeleteAllBreakpointsCommand),
			"${res:MainWindow.Windows.Debug.DeleteAllBreakpoints}", CommandPlacement.KnownPlacements.BreakpointsPadToolBar,
			icon: "Icons.16x16.Debug.DeleteAllBreakpoints", order: 30);
		[Contribution]
		public static HostContribution ClassBrowserDebugExecutable { get; } = HostContribution.MenuCommand(typeof(DebugExecutableMenuCommand),
			"${res:MainWindow.Windows.Debug.DebugExecutable}", CommandPlacement.KnownPlacements.ClassBrowserToolBar, icon: "Icons.16x16.Debug.Assembly",
			enabledWhen: NotDebugging);
		[Contribution]
		public static HostContribution AddWatch { get; } = HostContribution.MenuCommand(typeof(AddWatchCommand),
			"${res:MainWindow.Windows.Debug.Watch.AddWatch}", WatchToolBar, icon: "Icons.16x16.WatchAdd", order: 10);
		[Contribution]
		public static HostContribution RemoveWatch { get; } = HostContribution.MenuCommand(typeof(RemoveWatchCommand),
			"${res:MainWindow.Windows.Debug.Watch.RemoveWatch}", WatchToolBar, icon: "Icons.16x16.WatchDelete", order: 20);
		[Contribution]
		public static HostContribution ClearWatches { get; } = HostContribution.MenuCommand(typeof(ClearWatchesCommand),
			"${res:MainWindow.Windows.Debug.Watch.RemoveAll}", WatchToolBar, icon: "Icons.16x16.WatchesDelete", order: 30, separatorBefore: true);
		[Contribution]
		public static HostContribution ShowFullError { get; } = HostContribution.MenuCommand(typeof(ShowFullErrorCommand),
			"${res:MainWindow.Windows.Debug.LocalVariables.ShowFullError}", ErrorNodeMenu, order: 10);
		[Contribution]
		public static HostContribution CopyError { get; } = HostContribution.MenuCommand(typeof(CopyCommand),
			"${res:MainWindow.Windows.Debug.LocalVariables.CopyToClipboard}", ErrorNodeMenu, icon: "Icons.16x16.CopyIcon", order: 20);
		[Contribution]
		public static HostContribution CopyValue { get; } = HostContribution.MenuCommand(typeof(CopyCommand),
			"${res:MainWindow.Windows.Debug.LocalVariables.CopyToClipboard}", ValueNodeMenu, icon: "Icons.16x16.CopyIcon");

		// The pads keep their tool pane ContentIds (BreakPointsPad, CallStackPad, ...), so saved layouts keep them.
		[Contribution]
		public static HostContribution BreakpointsPadItem { get; } = DebuggerPad(typeof(BreakPointsPad), "${res:MainWindow.Windows.Debug.Breakpoints}", "PadIcons.BreakPoints");
		[Contribution]
		public static HostContribution CallStackPadItem { get; } = DebuggerPad(typeof(CallStackPad), "${res:MainWindow.Windows.Debug.CallStack}", "PadIcons.CallStack");
		[Contribution]
		public static HostContribution LoadedModulesPadItem { get; } = DebuggerPad(typeof(LoadedModulesPad), "${res:MainWindow.Windows.Debug.Modules}", "PadIcons.LoadedModules");
		[Contribution]
		public static HostContribution ThreadsPadItem { get; } = DebuggerPad(typeof(ThreadsPad), "${res:MainWindow.Windows.Debug.Threads}", "PadIcons.Threads");
		[Contribution]
		public static HostContribution LocalVarPadItem { get; } = DebuggerPad(typeof(LocalVarPad), "${res:MainWindow.Windows.Debug.LocalVariables}", "PadIcons.LocalVariables");
		[Contribution]
		public static HostContribution ConsolePadItem { get; } = DebuggerPad(typeof(ConsolePad), "${res:MainWindow.Windows.Debug.Console}", "PadIcons.Output");
		[Contribution]
		public static HostContribution WatchPadItem { get; } = DebuggerPad(typeof(WatchPad), "${res:MainWindow.Windows.Debug.Watch}", "PadIcons.Watches");

		static HostContribution DebuggerPad(Type type, string title, string icon)
			=> HostContribution.Pad(type, title, ToolWindowPlacement.Bottom, icon: icon, category: "Debugger", hidden: true);

		// Tools > Options > Debugging
		const string OptionsGroup = "${res:Dialog.Options.IDEOptions.Debugging}";
		[Contribution]
		public static HostContribution OptionsGeneral { get; } = HostContribution.OptionsPanel(typeof(DebuggingOptionsPanel),
			"${res:Dialog.Options.IDEOptions.General}", OptionsGroup);
		[Contribution]
		public static HostContribution OptionsSymbols { get; } = HostContribution.OptionsPanel(typeof(DebuggingSymbolsPanel),
			"${res:Dialog.Options.IDEOptions.Debugging.Symbols}", OptionsGroup);
	}
}
