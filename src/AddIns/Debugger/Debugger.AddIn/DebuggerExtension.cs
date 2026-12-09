using System;
using System.Threading.Tasks;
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

		internal static ActivationConstraint Debugging { get; } = ActivationConstraint.ClientContext(ClientContextKey.Debugger.IsDebugging, "^true$");
		internal static ActivationConstraint NotDebugging { get; } = ActivationConstraint.ClientContext(ClientContextKey.Debugger.IsDebugging, "^false$");
		internal static ActivationConstraint Paused { get; } = Debugging & ActivationConstraint.ClientContext(ClientContextKey.Debugger.IsProcessRunning, "^false$");

		// The target frameworks IosSimulatorDebugSupport and AndroidDebugSupport debug: .NET 11 or later.
		const string Net11OrLater = @"net(1[1-9]|[2-9]\d|\d{3,})\.\d+";
		static ActivationConstraint IosProject(string key) =>
			ActivationConstraint.ClientContext(ClientContextKey.Shell.OperatingSystem, "^macos$")
			& ActivationConstraint.ClientContext(key, "(^|;)" + Net11OrLater + "-ios");
		static ActivationConstraint AndroidProject(string key) =>
			ActivationConstraint.ClientContext(key, "(^|;)" + Net11OrLater + @"-android(\d+(\.\d+)*)?(;|$)");

		/// <summary>Runs a command's work on the IDE's main thread, where the debugger, editors and pads live.</summary>
		internal static Task OnMainThread(Action action) => ICSharpCode.SharpDevelop.SD.MainThread.InvokeAsync(action);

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
		public static BrokeredServiceConfiguration DebuggerService { get; } = new(typeof(IDebuggerService), typeof(WindowsDebugger));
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
		public static HostContribution ToggleBreakpoint { get; } = HostContribution.HostCommandItem(HostCommand.ToggleBreakpoint,
			CommandPlacement.KnownPlacements.TextEditorContextMenu, order: 40);

		// Debug
		[Contribution]
		public static HostContribution AndroidDeviceChoices { get; } = HostContribution.MenuItemBuilder(typeof(AndroidDebugDeviceMenuBuilder), AndroidDeviceMenu);
		[Contribution]
		public static HostContribution IosSimulatorChoices { get; } = HostContribution.MenuItemBuilder(typeof(IosSimulatorMenuBuilder), IosSimulatorMenu);

		// The menu, toolbar and context menu commands are [Contribution] Command classes (Service/DebuggerCommands.cs,
		// Pads/WatchPadCommands.cs, TreeModel/Commands.cs).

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
