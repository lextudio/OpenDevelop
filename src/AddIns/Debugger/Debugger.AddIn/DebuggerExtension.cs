using System;
using System.Threading.Tasks;
using Debugger.AddIn.Android;
using Debugger.AddIn.HotReload;
using Debugger.AddIn.Ios;
using Debugger.AddIn.Options;
using Debugger.AddIn.PackagedApp;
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
		// A packaged app targets a Windows TFM (net10.0-windows10.0.26100.0); whether the project is packaged is decided by the behavior.
		static ActivationConstraint WindowsProject(string key) =>
			ActivationConstraint.ClientContext(key, @"(^|;)net\d+\.\d+-windows(\d+(\.\d+)*)?(;|$)");
		static ActivationConstraint AndroidProject(string key) =>
			ActivationConstraint.ClientContext(key, "(^|;)" + Net11OrLater + @"-android(\d+(\.\d+)*)?(;|$)");

		/// <summary>Runs a command's work on the IDE's main thread, where the debugger, editors and pads live.</summary>
		internal static Task OnMainThread(Action action) => ICSharpCode.SharpDevelop.SD.MainThread.InvokeAsync(action);

		/// <summary>The Call Stack pad's context menu.</summary>
		internal static CommandPlacement CallStackMenu { get; } = CommandPlacement.ContextMenu("Debugger.CallStack");
		/// <summary>The context menu of a value in a debugger tooltip, the Locals pad or the Watch pad.</summary>
		internal static CommandPlacement ValueNodeMenu { get; } = CommandPlacement.ContextMenu("Debugger.Tooltips.ValueNode");
		/// <summary>The context menu of a value that is an object without an object ID, when the adapter supports them.</summary>
		internal static CommandPlacement ObjectNodeMenu { get; } = CommandPlacement.ContextMenu("Debugger.Tooltips.ObjectNode");
		/// <summary>The context menu of an object that has an object ID.</summary>
		internal static CommandPlacement NamedObjectNodeMenu { get; } = CommandPlacement.ContextMenu("Debugger.Tooltips.NamedObjectNode");
		/// <summary>The Threads pad's context menu when a selected thread can be frozen.</summary>
		internal static CommandPlacement ThreadMenu { get; } = CommandPlacement.ContextMenu("Debugger.Threads.Thread");
		/// <summary>The Threads pad's context menu when every selected thread is frozen.</summary>
		internal static CommandPlacement FrozenThreadMenu { get; } = CommandPlacement.ContextMenu("Debugger.Threads.FrozenThread");
		/// <summary>The Threads pad's context menu when the adapter cannot freeze threads.</summary>
		internal static CommandPlacement UnfreezableThreadMenu { get; } = CommandPlacement.ContextMenu("Debugger.Threads.UnfreezableThread");
		/// <summary>The context menu of a value whose evaluation failed.</summary>
		internal static CommandPlacement ErrorNodeMenu { get; } = CommandPlacement.ContextMenu("Debugger.Tooltips.ErrorNode");
		/// <summary>The Watch pad's toolbar.</summary>
		internal static CommandPlacement WatchToolBar { get; } = CommandPlacement.PadToolBar("WatchPad");

		internal static CommandPlacement AndroidDeviceMenu { get; } = CommandPlacement.Submenu(CommandPlacement.KnownPlacements.DebugMenu, "AndroidDebugDevice",
			"${res:MainWindow.Windows.Debug.AndroidDevice}", insertBefore: "ExecutionControlSeparator",
			visibleWhen: AndroidProject(ClientContextKey.Solution.StartupProjectTargetFrameworks));
		internal static CommandPlacement IosSimulatorMenu { get; } = CommandPlacement.Submenu(CommandPlacement.KnownPlacements.DebugMenu, "IosSimulator",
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
		public static HostContribution PackagedAppBehavior { get; } = HostContribution.ProjectBehavior(typeof(PackagedAppProjectBehavior),
			WindowsProject(ClientContextKey.Project.TargetFrameworks));
		[Contribution]
		public static HostContribution IosDevices { get; } = HostContribution.LaunchTargetDeviceSource(typeof(IosSimulatorLaunchTargetDeviceSource));
		[Contribution]
		public static HostContribution AndroidDevices { get; } = HostContribution.LaunchTargetDeviceSource(typeof(AndroidLaunchTargetDeviceSource));
		/// <summary>Edit and Continue for ordinary C# projects; WPF and WinUI have their own XAML adapters.</summary>
		[Contribution]
		public static HostContribution CSharpHotReload { get; } = HostContribution.HotReloadAdapter(typeof(CSharpApplicationHotReloadAdapter));

		[Contribution]
		public static HostContribution Processes { get; } = HostContribution.ToolBarControl(typeof(ProcessComboBox), CommandPlacement.ToolBar("Debug"), order: 200);
		// Visual Studio's Debug Location toolbar: the thread and the stack frame the debugger windows show.
		[Contribution]
		public static HostContribution Threads { get; } = HostContribution.ToolBarControl(typeof(ThreadComboBox), CommandPlacement.ToolBar("Debug"), order: 201);
		[Contribution]
		public static HostContribution StackFrames { get; } = HostContribution.ToolBarControl(typeof(StackFrameComboBox), CommandPlacement.ToolBar("Debug"), order: 202);

		// The text editor's context menu.
		[Contribution]
		public static HostContribution ToggleBreakpoint { get; } = HostContribution.HostCommandItem(HostCommand.ToggleBreakpoint,
			CommandPlacement.KnownPlacements.TextEditorContextMenu, order: 40);

		// Debug
		// The items of the Android Device and iOS Simulator menus are AndroidDebugDeviceAnchor and IosSimulatorAnchor.

		// The menu, toolbar and context menu commands are [Contribution] Command classes (Service/DebuggerCommands.cs,
		// Pads/WatchPadCommands.cs, TreeModel/Commands.cs).

		// The tool windows are Pads/*Pad.cs.

		// Tools > Options > Debugging
	}
}
