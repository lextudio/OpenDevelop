using System;
using System.Collections.Generic;
using System.Linq;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>Window > Save Window Layout: keeps the arrangement of now under a name.</summary>
	[Contribution]
	public sealed class SaveWindowLayoutCommand : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.WindowMenu.SaveWindowLayout}") {
			Placements = [ShellPlacements.Window.WithInsertPosition(insertAfter: "WindowLayoutSeparator").WithPriority(100)],
			ItemId = "SaveWindowLayout",
		};

		protected override void Run(IClientContext context)
		{
			string name = SD.MessageService.ShowInputBox("${res:Dialog.WindowLayouts.SaveTitle}", "${res:Dialog.WindowLayouts.NameLabel}", "");
			if (string.IsNullOrWhiteSpace(name))
				return;
			if (WindowLayouts.Store.Find(name.Trim()) is { } existing
				&& !SD.MessageService.AskQuestion(StringParser.Format("${res:Dialog.WindowLayouts.OverwriteQuestion}", existing.Name), "${res:Dialog.WindowLayouts.SaveTitle}"))
				return;
			WindowLayouts.Save(name);
		}
	}

	/// <summary>
	/// Window > Apply Window Layout: the arrangements the IDE keeps by itself (the Debug one is left out: the debugger shows
	/// it), one without pads, and the saved ones.
	/// </summary>
	[Contribution]
	public sealed class ApplyWindowLayoutAnchor : DynamicCommandAnchor
	{
		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("${res:XML.MainMenu.WindowMenu.ApplyWindowLayout}") {
			Placements = [ShellPlacements.Window.WithInsertPosition(insertAfter: "WindowLayoutSeparator").WithPriority(110)],
		};

		protected override IReadOnlyList<DynamicMenuItem> CreateMenuItems(IClientContext context)
		{
			var items = new List<DynamicMenuItem>();
			foreach (LayoutConfiguration mode in LayoutConfiguration.Layouts.Where(layout => !layout.IsDebugLayout))
				items.Add(new DynamicMenuCommand(Escape(mode.DisplayName), (_, _) => SD.MainThread.InvokeAsync(() => LayoutConfiguration.CurrentLayoutName = mode.Name)) {
					IsChecked = mode.Name == LayoutConfiguration.CurrentLayoutName
				});
			items.Add(DynamicMenuItem.Separator);
			items.Add(new DynamicMenuCommand("${res:XML.MainMenu.WindowMenu.DocumentsOnlyLayout}", (_, _) => SD.MainThread.InvokeAsync(WindowLayouts.ApplyDocumentsOnly)));
			foreach (SavedWindowLayout layout in WindowLayouts.Store.Layouts)
				items.Add(new DynamicMenuCommand(Escape(layout.Name), (_, _) => SD.MainThread.InvokeAsync(() => WindowLayouts.Apply(layout.Name))));
			return [new DynamicSubmenu("${res:XML.MainMenu.WindowMenu.ApplyWindowLayout}", items)];
		}

		static string Escape(string text) => text.Replace("&", "&&");
	}

	[Contribution]
	public sealed class ManageWindowLayoutsCommand : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.WindowMenu.ManageWindowLayouts}") {
			Placements = [ShellPlacements.Window.WithInsertPosition(insertAfter: "WindowLayoutSeparator").WithPriority(120)],
			ItemId = "ManageWindowLayouts",
		};

		protected override void Run(IClientContext context)
			=> new ManageWindowLayoutsDialog { Owner = SD.Workbench.MainWindow }.ShowDialog();
	}

	/// <summary>Window > Reset Window Layout: the arrangement in use as the IDE ships it; saved layouts stay.</summary>
	[Contribution]
	public sealed class ResetWindowLayoutCommand : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.WindowMenu.ResetWindowLayout}") {
			Placements = [ShellPlacements.Window.WithInsertPosition(insertAfter: "WindowLayoutSeparator").WithPriority(130)],
			ItemId = "ResetWindowLayout",
		};

		protected override void Run(IClientContext context)
		{
			if (SD.MessageService.AskQuestion(StringParser.Format("${res:Dialog.WindowLayouts.ResetQuestion}", LayoutConfiguration.CurrentLayout?.DisplayName)))
				WindowLayouts.Reset();
		}
	}
}
