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
		static CommandPlacement AlignMenu { get; } = CommandPlacement.Submenu(Format, "AlignMenu", "${res:XML.MainMenu.FormatMenu.AlignMenu}", order: 10);
		static CommandPlacement SameSizeMenu { get; } = CommandPlacement.Submenu(Format, "SameSizeMenu", "${res:XML.MainMenu.FormatMenu.SameSizeMenu}", order: 20);
		static CommandPlacement HorizontalSpacingMenu { get; } = CommandPlacement.Submenu(Format, "HorizontalSpacingMenu", "${res:XML.MainMenu.FormatMenu.HorizontalSpacingMenu}",
			order: 30, separatorBefore: true);
		static CommandPlacement VerticalSpacingMenu { get; } = CommandPlacement.Submenu(Format, "VerticalSpacingMenu", "${res:XML.MainMenu.FormatMenu.VerticalSpacingMenu}", order: 40);
		static CommandPlacement CenterMenu { get; } = CommandPlacement.Submenu(Format, "CenterMenu", "${res:XML.MainMenu.FormatMenu.CenterMenu}", order: 50, separatorBefore: true);
		static CommandPlacement OrderMenu { get; } = CommandPlacement.Submenu(Format, "OrderMenu", "${res:XML.MainMenu.FormatMenu.OrderMenu}", order: 60, separatorBefore: true);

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

		// The context menu of a selected component on the surface.
		[Contribution]
		public static HostContribution SelectionViewCode { get; } = HostContribution.MenuCommand(typeof(ViewCode), "${res:SharpDevelop.FormsDesigner.ContextMenus.ViewCodeCommand}", SelectionMenu, "Icons.16x16.FormsDesigner.ViewCode", order: 10);
		[Contribution]
		public static HostContribution SelectionBringToFront { get; } = HostContribution.MenuCommand(typeof(BringToFront), "${res:XML.MainMenu.FormatMenu.HorizontalSpacingMenu.BringToFront}", SelectionMenu, "Icons.16x16.FormsDesigner.BringToFront", separatorBefore: true, order: 20);
		[Contribution]
		public static HostContribution SelectionSendToBack { get; } = HostContribution.MenuCommand(typeof(SendToBack), "${res:XML.MainMenu.FormatMenu.OrderMenu.SendToBack}", SelectionMenu, "Icons.16x16.FormsDesigner.SendToBack", order: 30);
		[Contribution]
		public static HostContribution SelectionAlignToGrid { get; } = HostContribution.MenuCommand(typeof(AlignToGrid), "${res:SharpDevelop.FormsDesigner.ContextMenus.SelectionMenu.AlignToGrid}", SelectionMenu, "Icons.16x16.FormsDesigner.AlignToGrid", separatorBefore: true, order: 40);
		[Contribution]
		public static HostContribution SelectionViewTabOrder { get; } = HostContribution.MenuCommand(typeof(ViewTabOrder), "${res:XML.MainMenu.FormatMenu.ShowTabOrder}", SelectionMenu, null, checkBox: true, separatorBefore: true, order: 50);
		[Contribution]
		public static HostContribution SelectionLock { get; } = HostContribution.MenuCommand(typeof(LockControls), "${res:XML.MainMenu.FormatMenu.Lock}", SelectionMenu, "Icons.16x16.FormsDesigner.LockControls", order: 60);
		[Contribution]
		public static HostContribution SelectionVerbs { get; } = HostContribution.MenuItemBuilder(typeof(DesignerVerbSubmenuBuilder), SelectionMenu, separatorBefore: true, order: 70);
		[Contribution]
		public static HostContribution SelectionCut { get; } = HostContribution.HostCommandItem(HostCommand.Cut, SelectionMenu, order: 80);
		[Contribution]
		public static HostContribution SelectionCopy { get; } = HostContribution.HostCommandItem(HostCommand.Copy, SelectionMenu, order: 90);
		[Contribution]
		public static HostContribution SelectionPaste { get; } = HostContribution.HostCommandItem(HostCommand.Paste, SelectionMenu, order: 100);
		[Contribution]
		public static HostContribution SelectionDelete { get; } = HostContribution.HostCommandItem(HostCommand.Delete, SelectionMenu, order: 110);
		[Contribution]
		public static HostContribution SelectionShowProperties { get; } = HostContribution.MenuCommand(typeof(ShowProperties), "${res:XML.MainMenu.FormatMenu.ShowProperties}", SelectionMenu, "Icons.16x16.Property", separatorBefore: true, order: 120);

		// The context menu of the form itself (the surface's root component).
		[Contribution]
		public static HostContribution ContainerViewCode { get; } = HostContribution.MenuCommand(typeof(ViewCode), "${res:SharpDevelop.FormsDesigner.ContextMenus.ViewCodeCommand}", ContainerMenu, "Icons.16x16.FormsDesigner.ViewCode", order: 10);
		[Contribution]
		public static HostContribution ContainerViewTabOrder { get; } = HostContribution.MenuCommand(typeof(ViewTabOrder), "${res:XML.MainMenu.FormatMenu.ShowTabOrder}", ContainerMenu, null, checkBox: true, separatorBefore: true, order: 20);
		[Contribution]
		public static HostContribution ContainerLock { get; } = HostContribution.MenuCommand(typeof(LockControls), "${res:XML.MainMenu.FormatMenu.Lock}", ContainerMenu, "Icons.16x16.FormsDesigner.LockControls", order: 30);
		[Contribution]
		public static HostContribution ContainerPaste { get; } = HostContribution.HostCommandItem(HostCommand.Paste, ContainerMenu, separatorBefore: true, order: 40);
		[Contribution]
		public static HostContribution ContainerShowProperties { get; } = HostContribution.MenuCommand(typeof(ShowProperties), "${res:XML.MainMenu.FormatMenu.ShowProperties}", ContainerMenu, "Icons.16x16.Property", separatorBefore: true, order: 50);

		// The context menu of a selected component in the component tray.
		[Contribution]
		public static HostContribution TrayViewCode { get; } = HostContribution.MenuCommand(typeof(ViewCode), "${res:SharpDevelop.FormsDesigner.ContextMenus.ViewCodeCommand}", TraySelectionMenu, "Icons.16x16.FormsDesigner.ViewCode", order: 10);
		[Contribution]
		public static HostContribution TrayVerbs { get; } = HostContribution.MenuItemBuilder(typeof(DesignerVerbSubmenuBuilder), TraySelectionMenu, separatorBefore: true, order: 20);
		[Contribution]
		public static HostContribution TrayCut { get; } = HostContribution.HostCommandItem(HostCommand.Cut, TraySelectionMenu, order: 30);
		[Contribution]
		public static HostContribution TrayCopy { get; } = HostContribution.HostCommandItem(HostCommand.Copy, TraySelectionMenu, order: 40);
		[Contribution]
		public static HostContribution TrayPaste { get; } = HostContribution.HostCommandItem(HostCommand.Paste, TraySelectionMenu, order: 50);
		[Contribution]
		public static HostContribution TrayDelete { get; } = HostContribution.HostCommandItem(HostCommand.Delete, TraySelectionMenu, order: 60);
		[Contribution]
		public static HostContribution TrayShowProperties { get; } = HostContribution.MenuCommand(typeof(ShowProperties), "${res:XML.MainMenu.FormatMenu.ShowProperties}", TraySelectionMenu, "Icons.16x16.Property", separatorBefore: true, order: 70);

		// The context menu of the component tray's background.
		[Contribution]
		public static HostContribution ComponentTrayViewCode { get; } = HostContribution.MenuCommand(typeof(ViewCode), "${res:SharpDevelop.FormsDesigner.ContextMenus.ViewCodeCommand}", ComponentTrayMenu, "Icons.16x16.FormsDesigner.ViewCode", order: 10);
		[Contribution]
		public static HostContribution ComponentTrayLock { get; } = HostContribution.MenuCommand(typeof(LockControls), "${res:XML.MainMenu.FormatMenu.Lock}", ComponentTrayMenu, "Icons.16x16.FormsDesigner.LockControls", separatorBefore: true, order: 20);
		[Contribution]
		public static HostContribution ComponentTrayPaste { get; } = HostContribution.HostCommandItem(HostCommand.Paste, ComponentTrayMenu, separatorBefore: true, order: 30);

		// Format > Align.
		[Contribution]
		public static HostContribution FormatAlignLeft { get; } = HostContribution.MenuCommand(typeof(AlignLeft), "${res:XML.MainMenu.FormatMenu.AlignMenu.AlignHorizontalLeft}", AlignMenu, "Icons.16x16.FormsDesigner.AlignLefts", order: 10);
		[Contribution]
		public static HostContribution FormatAlignCenters { get; } = HostContribution.MenuCommand(typeof(AlignVerticalCenters), "${res:XML.MainMenu.FormatMenu.AlignMenu.AlignHorizontalCenters}", AlignMenu, "Icons.16x16.FormsDesigner.AlignCenters", order: 20);
		[Contribution]
		public static HostContribution FormatAlignRight { get; } = HostContribution.MenuCommand(typeof(AlignRight), "${res:XML.MainMenu.FormatMenu.AlignMenu.AlignHorizontalRight}", AlignMenu, "Icons.16x16.FormsDesigner.AlignRights", order: 30);
		[Contribution]
		public static HostContribution FormatAlignTop { get; } = HostContribution.MenuCommand(typeof(AlignTop), "${res:XML.MainMenu.FormatMenu.AlignMenu.AlignTop}", AlignMenu, "Icons.16x16.FormsDesigner.AlignTops", separatorBefore: true, order: 40);
		[Contribution]
		public static HostContribution FormatAlignMiddles { get; } = HostContribution.MenuCommand(typeof(AlignHorizontalCenters), "${res:XML.MainMenu.FormatMenu.AlignMenu.AlignVerticalCenters}", AlignMenu, "Icons.16x16.FormsDesigner.AlignMiddles", order: 50);
		[Contribution]
		public static HostContribution FormatAlignBottom { get; } = HostContribution.MenuCommand(typeof(AlignBottom), "${res:XML.MainMenu.FormatMenu.AlignMenu.AlignBottom}", AlignMenu, "Icons.16x16.FormsDesigner.AlignBottoms", order: 60);
		[Contribution]
		public static HostContribution FormatAlignToGrid { get; } = HostContribution.MenuCommand(typeof(AlignToGrid), "${res:XML.MainMenu.FormatMenu.AlignMenu.AlignToGrid}", AlignMenu, "Icons.16x16.FormsDesigner.AlignToGrid", separatorBefore: true, order: 70);

		// Format > Make Same Size.
		[Contribution]
		public static HostContribution FormatSizeToControlWidth { get; } = HostContribution.MenuCommand(typeof(SizeToControlWidth), "${res:XML.MainMenu.FormatMenu.SameSizeMenu.SizeToControlWidth}", SameSizeMenu, "Icons.16x16.FormsDesigner.MakeSameWidth", order: 10);
		[Contribution]
		public static HostContribution FormatSizeToGrid { get; } = HostContribution.MenuCommand(typeof(SizeToGrid), "${res:XML.MainMenu.FormatMenu.SameSizeMenu.SizeToGrid}", SameSizeMenu, "Icons.16x16.FormsDesigner.SizeToGrid", order: 20);
		[Contribution]
		public static HostContribution FormatSizeToControlHeight { get; } = HostContribution.MenuCommand(typeof(SizeToControlHeight), "${res:XML.MainMenu.FormatMenu.SameSizeMenu.SizeToControlHeight}", SameSizeMenu, "Icons.16x16.FormsDesigner.MakeSameHeight", order: 30);
		[Contribution]
		public static HostContribution FormatSizeToControl { get; } = HostContribution.MenuCommand(typeof(SizeToControl), "${res:XML.MainMenu.FormatMenu.SameSizeMenu.SizeToControl}", SameSizeMenu, "Icons.16x16.FormsDesigner.MakeSameSize", order: 40);

		// Format > Horizontal Spacing.
		[Contribution]
		public static HostContribution FormatHorizSpaceMakeEqual { get; } = HostContribution.MenuCommand(typeof(HorizSpaceMakeEqual), "${res:XML.MainMenu.FormatMenu.HorizontalSpacingMenu.HorizSpaceMakeEqual}", HorizontalSpacingMenu, "Icons.16x16.FormsDesigner.EqualizeHorizontalSpace", order: 10);
		[Contribution]
		public static HostContribution FormatHorizSpaceIncrease { get; } = HostContribution.MenuCommand(typeof(HorizSpaceIncrease), "${res:XML.MainMenu.FormatMenu.HorizontalSpacingMenu.HorizSpaceIncrease}", HorizontalSpacingMenu, "Icons.16x16.FormsDesigner.IncreaseHorizontalSpace", order: 20);
		[Contribution]
		public static HostContribution FormatHorizSpaceDecrease { get; } = HostContribution.MenuCommand(typeof(HorizSpaceDecrease), "${res:XML.MainMenu.FormatMenu.HorizontalSpacingMenu.HorizSpaceDecrease}", HorizontalSpacingMenu, "Icons.16x16.FormsDesigner.DecreaseHorizontalSpace", order: 30);
		[Contribution]
		public static HostContribution FormatHorizSpaceConcatenate { get; } = HostContribution.MenuCommand(typeof(HorizSpaceConcatenate), "${res:XML.MainMenu.FormatMenu.HorizontalSpacingMenu.HorizSpaceConcatenate}", HorizontalSpacingMenu, "Icons.16x16.FormsDesigner.RemoveHorizontalSpace", order: 40);

		// Format > Vertical Spacing.
		[Contribution]
		public static HostContribution FormatVertSpaceMakeEqual { get; } = HostContribution.MenuCommand(typeof(VertSpaceMakeEqual), "${res:XML.MainMenu.FormatMenu.VerticalSpacingMenu.VertSpaceMakeEqual}", VerticalSpacingMenu, "Icons.16x16.FormsDesigner.EqualizeVerticalSpace", order: 10);
		[Contribution]
		public static HostContribution FormatVertSpaceIncrease { get; } = HostContribution.MenuCommand(typeof(VertSpaceIncrease), "${res:XML.MainMenu.FormatMenu.VerticalSpacingMenu.VertSpaceIncrease}", VerticalSpacingMenu, "Icons.16x16.FormsDesigner.IncreaseVerticalSpace", order: 20);
		[Contribution]
		public static HostContribution FormatVertSpaceDecrease { get; } = HostContribution.MenuCommand(typeof(VertSpaceDecrease), "${res:XML.MainMenu.FormatMenu.VerticalSpacingMenu.VertSpaceDecrease}", VerticalSpacingMenu, "Icons.16x16.FormsDesigner.DecreaseVerticalSpace", order: 30);
		[Contribution]
		public static HostContribution FormatVertSpaceConcatenate { get; } = HostContribution.MenuCommand(typeof(VertSpaceConcatenate), "${res:XML.MainMenu.FormatMenu.VerticalSpacingMenu.VertSpaceConcatenate}", VerticalSpacingMenu, "Icons.16x16.FormsDesigner.RemoveVerticalSpace", order: 40);

		// Format > Center in Form.
		[Contribution]
		public static HostContribution FormatCenterHorizontally { get; } = HostContribution.MenuCommand(typeof(CenterHorizontally), "${res:XML.MainMenu.FormatMenu.CenterMenu.CenterHorizontally}", CenterMenu, "Icons.16x16.FormsDesigner.CenterHorizontally", order: 10);
		[Contribution]
		public static HostContribution FormatCenterVertically { get; } = HostContribution.MenuCommand(typeof(CenterVertically), "${res:XML.MainMenu.FormatMenu.CenterMenu.CenterVertically}", CenterMenu, "Icons.16x16.FormsDesigner.CenterVertically", order: 20);

		// Format > Order.
		[Contribution]
		public static HostContribution FormatBringToFront { get; } = HostContribution.MenuCommand(typeof(BringToFront), "${res:XML.MainMenu.FormatMenu.OrderMenu.BringToFront}", OrderMenu, "Icons.16x16.FormsDesigner.BringToFront", order: 10);
		[Contribution]
		public static HostContribution FormatSendToBack { get; } = HostContribution.MenuCommand(typeof(SendToBack), "${res:XML.MainMenu.FormatMenu.OrderMenu.SendToBack}", OrderMenu, "Icons.16x16.FormsDesigner.SendToBack", order: 20);

		// Format's own items, after its submenus.
		[Contribution]
		public static HostContribution FormatViewTabOrder { get; } = HostContribution.MenuCommand(typeof(ViewTabOrder), "${res:XML.MainMenu.FormatMenu.ShowTabOrder}", Format, null, checkBox: true, separatorBefore: true, order: 80);
		[Contribution]
		public static HostContribution FormatLock { get; } = HostContribution.MenuCommand(typeof(LockControls), "${res:XML.MainMenu.FormatMenu.Lock}", Format, "Icons.16x16.FormsDesigner.LockControls", order: 90);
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
