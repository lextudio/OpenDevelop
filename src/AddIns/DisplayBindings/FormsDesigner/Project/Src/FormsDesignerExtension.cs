using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.FormsDesigner.Commands;
using ICSharpCode.FormsDesigner.Gui.OptionPanels;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.FormsDesigner
{
	/// <summary>
	/// The Windows Forms designer, written against OpenDevelop.Extensibility. It runs in the IDE's process: its views
	/// are secondary views of C# and VB files whose designer runs in an out-of-process host, and its menus hold the
	/// designer's own commands, which act on the active designer view.
	/// </summary>
	[Contribution]
	public sealed class FormsDesignerExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.FormsDesigner", new Version(1, 0), "Mike Krueger", "Forms Designer", "Windows Forms Designer"),
			RequiresInProcessHosting = true,
		};

		// The designer's right-click menus, which DesignerViewContent shows: this extension's own, not extension points.
		internal static CommandPlacement SelectionMenu { get; } = CommandPlacement.ContextMenu("FormsDesigner.SelectionMenu");
		internal static CommandPlacement ContainerMenu { get; } = CommandPlacement.ContextMenu("FormsDesigner.ContainerMenu");
		internal static CommandPlacement TraySelectionMenu { get; } = CommandPlacement.ContextMenu("FormsDesigner.TraySelectionMenu");
		internal static CommandPlacement ComponentTrayMenu { get; } = CommandPlacement.ContextMenu("FormsDesigner.ComponentTrayMenu");

		/// <summary>The Format menu, between Debug and Tools while a designer view is active.</summary>
		internal static CommandPlacement Format { get; } = CommandPlacement.Submenu(CommandPlacement.KnownPlacements.MainMenu, "Format", "${res:XML.MainMenu.FormatMenu}",
			insertAfter: "Debug", insertBefore: "Tools",
			visibleWhen: ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveViewType, "^ICSharpCode\\.FormsDesigner\\.FormsDesignerViewContent$"));
		internal static CommandPlacement AlignMenu { get; } = CommandPlacement.Submenu(Format, "AlignMenu", "${res:XML.MainMenu.FormatMenu.AlignMenu}", order: 10);
		internal static CommandPlacement SameSizeMenu { get; } = CommandPlacement.Submenu(Format, "SameSizeMenu", "${res:XML.MainMenu.FormatMenu.SameSizeMenu}", order: 20);
		internal static CommandPlacement HorizontalSpacingMenu { get; } = CommandPlacement.Submenu(Format, "HorizontalSpacingMenu", "${res:XML.MainMenu.FormatMenu.HorizontalSpacingMenu}",
			order: 30, separatorBefore: true);
		internal static CommandPlacement VerticalSpacingMenu { get; } = CommandPlacement.Submenu(Format, "VerticalSpacingMenu", "${res:XML.MainMenu.FormatMenu.VerticalSpacingMenu}", order: 40);
		internal static CommandPlacement CenterMenu { get; } = CommandPlacement.Submenu(Format, "CenterMenu", "${res:XML.MainMenu.FormatMenu.CenterMenu}", order: 50, separatorBefore: true);
		internal static CommandPlacement OrderMenu { get; } = CommandPlacement.Submenu(Format, "OrderMenu", "${res:XML.MainMenu.FormatMenu.OrderMenu}", order: 60, separatorBefore: true);

		// Both designer bindings only detect designable source files and locate the .Designer companion; parsing,
		// component loading and source rewriting happen in the out-of-process host (doc/technotes/winforms-designer.md).
		[Contribution]
		public static HostContribution CSharpDesigner { get; } = HostContribution.DisplayBinding(typeof(CSharpDesignerSecondaryDisplayBinding), @"\.cs$", secondary: true);
		[Contribution]
		public static HostContribution VBDesigner { get; } = HostContribution.DisplayBinding(typeof(VbDesignerSecondaryDisplayBinding), @"\.vb$", secondary: true);

		const string OptionsGroup = "${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.PanelName}";

		[Contribution]
		public static HostContribution GeneralOptions { get; } = HostContribution.OptionsPanel(typeof(GeneralOptionsPanel),
			"${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.GeneralOptionsPanel.PanelName}", OptionsGroup);
		[Contribution]
		public static HostContribution GridOptions { get; } = HostContribution.OptionsPanel(typeof(GridOptionsPanel),
			"${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.GridOptionsPanel.PanelName}", OptionsGroup);
		[Contribution]
		public static HostContribution LocalizationOptions { get; } = HostContribution.OptionsPanel(typeof(LocalizationModelOptionsPanel),
			"${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.LocalizationModelOptionsPanel.PanelName}", OptionsGroup);

		// The designer's commands (View Code, Lock, Tab Order, the Format menu, ...) are [Contribution] Command classes in
		// Commands/FormsCommands.cs; one Order places each in every menu it appears in. The context menus here add the
		// selected component's verbs and the IDE's clipboard commands around them.

		// The context menu of a selected component on the surface.
		[Contribution]
		public static HostContribution SelectionVerbs { get; } = HostContribution.MenuItemBuilder(typeof(DesignerVerbSubmenuBuilder), SelectionMenu, separatorBefore: true, order: 100);
		[Contribution]
		public static HostContribution SelectionCut { get; } = HostContribution.HostCommandItem(HostCommand.Cut, SelectionMenu, order: 110);
		[Contribution]
		public static HostContribution SelectionCopy { get; } = HostContribution.HostCommandItem(HostCommand.Copy, SelectionMenu, order: 120);
		[Contribution]
		public static HostContribution SelectionPaste { get; } = HostContribution.HostCommandItem(HostCommand.Paste, SelectionMenu, order: 130);
		[Contribution]
		public static HostContribution SelectionDelete { get; } = HostContribution.HostCommandItem(HostCommand.Delete, SelectionMenu, order: 140);

		// The context menu of the form itself (the surface's root component).
		[Contribution]
		public static HostContribution ContainerPaste { get; } = HostContribution.HostCommandItem(HostCommand.Paste, ContainerMenu, separatorBefore: true, order: 130);

		// The context menu of a selected component in the component tray.
		[Contribution]
		public static HostContribution TrayVerbs { get; } = HostContribution.MenuItemBuilder(typeof(DesignerVerbSubmenuBuilder), TraySelectionMenu, separatorBefore: true, order: 100);
		[Contribution]
		public static HostContribution TrayCut { get; } = HostContribution.HostCommandItem(HostCommand.Cut, TraySelectionMenu, order: 110);
		[Contribution]
		public static HostContribution TrayCopy { get; } = HostContribution.HostCommandItem(HostCommand.Copy, TraySelectionMenu, order: 120);
		[Contribution]
		public static HostContribution TrayPaste { get; } = HostContribution.HostCommandItem(HostCommand.Paste, TraySelectionMenu, order: 130);
		[Contribution]
		public static HostContribution TrayDelete { get; } = HostContribution.HostCommandItem(HostCommand.Delete, TraySelectionMenu, order: 140);

		// The context menu of the component tray's background.
		[Contribution]
		public static HostContribution ComponentTrayPaste { get; } = HostContribution.HostCommandItem(HostCommand.Paste, ComponentTrayMenu, separatorBefore: true, order: 130);
	}

	/// <summary>Registers the designer's DevFlow actions.</summary>
	[Contribution]
	public sealed class FormsDesignerStartupCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Load Forms Designer") {
			RunAtStartup = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => new RegisterDevFlowActionsCommand().Run());
	}
}
