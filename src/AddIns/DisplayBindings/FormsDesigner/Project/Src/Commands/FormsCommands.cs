// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Collections.Generic;
using System.ComponentModel.Design;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Forms.Design;

using ICSharpCode.Core;
using ICSharpCode.Core.WinForms;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.FormsDesigner.Commands
{
	/// <summary>
	/// The base of the designer's menu commands, which act on the active designer view: the command's
	/// <see cref="CommandID"/> goes to the out-of-process designer (a purpose-built RPC, else the child's own
	/// IMenuCommandService). The items in the designer's context menus and the Format menu keep their order across
	/// menus through one <see cref="CommandConfiguration.Order"/>: a command placed in several menus takes the same
	/// relative place in each.
	/// </summary>
	public abstract class FormsDesignerCommand : Command
	{
		protected abstract CommandID CommandID { get; }

		protected virtual bool CanExecuteCommand(IDesignerHost host)
		{
			return true;
		}

		/// <summary>The active designer view, the one the commands act on; null when another view is active.</summary>
		internal static FormsDesignerViewContent ActiveDesigner
			=> SD.Workbench.ActiveWorkbenchWindow?.ActiveViewContent as FormsDesignerViewContent;

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			Exception failure = await await SD.MainThread.InvokeAsync(async () => {
				try {
					await RunAsync();
					return (Exception)null;
				} catch (OperationCanceledException e) {
					// The designer was closed or reloaded before its host answered.
					AddInLog.Log.Debug("Forms designer: " + e.Message);
					return null;
				} catch (Exception e) {
					return e;
				}
			});
			if (failure != null) {
				AddInLog.Log.Error(failure.Message, failure);
				await Extensibility.Shell().ShowPromptAsync(failure.Message, PromptOptions.ErrorConfirm, cancellationToken);
			}
		}

		/// <summary>Runs the command on the main thread.</summary>
		protected virtual async Task RunAsync()
		{
			FormsDesignerViewContent formDesigner = ActiveDesigner;
			if (formDesigner?.IsRemoteDesignerLoaded == true && CommandID.Equals(StandardCommands.BringToFront)) {
				await formDesigner.SetRemoteZOrderAsync(true);
				return;
			}
			if (formDesigner?.IsRemoteDesignerLoaded == true && CommandID.Equals(StandardCommands.SendToBack)) {
				await formDesigner.SetRemoteZOrderAsync(false);
				return;
			}
			if (formDesigner?.IsRemoteDesignerLoaded == true && CommandID.Equals(StandardCommands.LockControls)) {
				formDesigner.ToggleRemoteLock();
				return;
			}
			if (formDesigner != null && await formDesigner.TryExecuteRemoteLayoutAsync(CommandID))
				return;
			// Generic route for every CommandID with no purpose-built RPC above: hand it to the
			// child designer's own IMenuCommandService. This is what the out-of-process designer
			// has instead of the in-process fallback further down, which it can never reach -
			// FormsDesignerViewContent.Host returns null by design, because the real
			// IDesignerHost lives in the child process. Anything a designer registers
			// (ShowTabOrder, SizeToGrid, a third-party ControlDesigner's own commands) therefore
			// works without adding a branch here or a new RPC; before this, such a command
			// either did nothing or dereferenced the null Host into an exception dialog.
			if (formDesigner != null && await formDesigner.TryInvokeRemoteMenuCommandAsync(CommandID))
				return;
			if (formDesigner != null && formDesigner.Host == null) {
				AddInLog.Log.Warn("Forms designer: the child designer does not handle command "
					+ CommandID + ", and there is no in-process IDesignerHost to fall back to.");
				return;
			}
			if (formDesigner != null && CanExecuteCommand(formDesigner.Host)) {
				IMenuCommandService menuCommandService = (IMenuCommandService)formDesigner.Host.GetService(typeof(IMenuCommandService));
				menuCommandService.GlobalInvoke(CommandID);
			}
		}
	}

	/// <summary>Shows the source code behind the active designer view.</summary>
	[Contribution]
	public sealed class ViewCode : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:SharpDevelop.FormsDesigner.ContextMenus.ViewCodeCommand}") {
			Placements = [FormsDesignerExtension.SelectionMenu, FormsDesignerExtension.ContainerMenu, FormsDesignerExtension.TraySelectionMenu, FormsDesignerExtension.ComponentTrayMenu],
			Icon = "Icons.16x16.FormsDesigner.ViewCode",
			Order = 10,
		};

		protected override CommandID CommandID => StandardCommands.ViewCode;

		protected override Task RunAsync()
		{
			ActiveDesigner?.ShowSourceCode();
			return Task.CompletedTask;
		}
	}

	/// <summary>Brings the Properties pad to the front.</summary>
	[Contribution]
	public sealed class ShowProperties : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.ShowProperties}") {
			Placements = [FormsDesignerExtension.SelectionMenu, FormsDesignerExtension.ContainerMenu, FormsDesignerExtension.TraySelectionMenu],
			Icon = "Icons.16x16.Property",
			Order = 150,
			SeparatorBefore = true,
		};

		protected override CommandID CommandID => StandardCommands.PropertiesWindow;

		protected override Task RunAsync()
		{
			// Looked up by class name, not typeof(...): PropertyPad's real implementation lives
			// in the App project (doc/technotes/ilspy.md "Docking and layout replacement"), not
			// reachable from this AddIn (only references the Base project).
			PadDescriptor padContent = SD.Workbench.GetPad("ICSharpCode.SharpDevelop.Gui.PropertyPad");
			if (padContent != null) {
				padContent.BringPadToFront();
			}
			return Task.CompletedTask;
		}
	}

	/// <summary>Shows or hides the tab order of the active designer view; checked while it is shown.</summary>
	[Contribution]
	public sealed class ViewTabOrder : ToggleCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.ShowTabOrder}") {
			Placements = [FormsDesignerExtension.SelectionMenu, FormsDesignerExtension.ContainerMenu, FormsDesignerExtension.Format],
			Order = 80,
			SeparatorBefore = true,
		};

		public override Task InitializeAsync(CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => {
				FormsDesignerViewContent.TabOrderModeChanged += UpdateChecked;
				SD.Workbench.ActiveViewContentChanged += ActiveViewContentChanged;
				UpdateChecked();
			});

		void ActiveViewContentChanged(object sender, EventArgs e) => UpdateChecked();

		void UpdateChecked() => IsChecked = FormsDesignerCommand.ActiveDesigner?.IsTabOrderMode == true;

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => {
				FormsDesignerViewContent formDesigner = FormsDesignerCommand.ActiveDesigner;
				if (formDesigner == null)
					return;
				if (formDesigner.IsTabOrderMode)
					formDesigner.HideTabOrder();
				else
					formDesigner.ShowTabOrder();
			});

		protected override void Dispose(bool isDisposing)
		{
			if (isDisposing) {
				FormsDesignerViewContent.TabOrderModeChanged -= UpdateChecked;
				if (SD.Workbench is { } workbench) // gone when the IDE shuts down
					workbench.ActiveViewContentChanged -= ActiveViewContentChanged;
			}
			base.Dispose(isDisposing);
		}
	}

	/// <summary>
	/// Contributes the selected component's designer verbs (TabControl's Add Tab/Remove Tab, a
	/// strip's Edit Items, ...) to the designer context menus, at the position the .addin declares.
	/// </summary>
	/// <remarks>
	/// Deliberately thin: it renders entries the view content has already prepared, and holds no
	/// policy of its own. That policy - which components to gather verbs from, and how duplicate
	/// verb names collapse - lives in DesignerVerbMenuPlanner, where it is unit tested. It has to
	/// be tested there rather than through the menu, because a WPF ContextMenu is its own top-level
	/// window and is invisible to both of DevFlow's observation channels.
	///
	/// The entries must be prepared BEFORE the menu is shown, because CreateMenuItems is synchronous
	/// while listing verbs is an RPC to the designer's child process. FormsDesignerViewContent's
	/// right-click handler awaits that round trip and only then calls MenuService.ShowContextMenu.
	/// </remarks>
	[Contribution]
	public sealed class DesignerVerbsAnchor : DynamicCommandAnchor
	{
		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("Designer verbs") {
			Placements = [FormsDesignerExtension.SelectionMenu, FormsDesignerExtension.TraySelectionMenu],
			SeparatorBefore = true,
			Order = 100,
		};

		protected override IReadOnlyList<DynamicMenuItem> CreateMenuItems(IClientContext context)
		{
			var entries = (SDExtensibilityHost.CallerOf(context) as FormsDesignerViewContent)?.PendingVerbMenuEntries;
			if (entries == null || entries.Count == 0)
				return Array.Empty<DynamicMenuItem>();
			var items = new List<DynamicMenuItem>();
			foreach (var entry in entries)
				items.Add(new DynamicMenuCommand(entry.Text, (_, _) => SD.MainThread.InvokeAsync(() => entry.Invoke())) {
					IsEnabled = entry.Enabled,
					TooltipText = entry.Description,
				});
			// Separator after the verbs, so they read as their own group rather than running into
			// the Cut/Copy/Paste block that comes next.
			items.Add(DynamicMenuItem.Separator);
			return items;
		}
	}

	[Contribution]
	public sealed class SelectionBringToFront : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.HorizontalSpacingMenu.BringToFront}") {
			Placements = [FormsDesignerExtension.SelectionMenu],
			Icon = "Icons.16x16.FormsDesigner.BringToFront",
			Order = 20,
			SeparatorBefore = true,
		};

		protected override CommandID CommandID => StandardCommands.BringToFront;
	}

	[Contribution]
	public sealed class SendToBack : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.OrderMenu.SendToBack}") {
			Placements = [FormsDesignerExtension.SelectionMenu, FormsDesignerExtension.OrderMenu],
			Icon = "Icons.16x16.FormsDesigner.SendToBack",
			Order = 30,
		};

		protected override CommandID CommandID => StandardCommands.SendToBack;
	}

	[Contribution]
	public sealed class SelectionAlignToGrid : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:SharpDevelop.FormsDesigner.ContextMenus.SelectionMenu.AlignToGrid}") {
			Placements = [FormsDesignerExtension.SelectionMenu],
			Icon = "Icons.16x16.FormsDesigner.AlignToGrid",
			Order = 40,
			SeparatorBefore = true,
		};

		protected override CommandID CommandID => StandardCommands.AlignToGrid;
	}

	[Contribution]
	public sealed class LockControls : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.Lock}") {
			Placements = [FormsDesignerExtension.SelectionMenu, FormsDesignerExtension.ContainerMenu, FormsDesignerExtension.Format],
			Icon = "Icons.16x16.FormsDesigner.LockControls",
			Order = 90,
		};

		protected override CommandID CommandID => StandardCommands.LockControls;
	}

	[Contribution]
	public sealed class ComponentTrayLockControls : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.Lock}") {
			Placements = [FormsDesignerExtension.ComponentTrayMenu],
			Icon = "Icons.16x16.FormsDesigner.LockControls",
			Order = 90,
			SeparatorBefore = true,
		};

		protected override CommandID CommandID => StandardCommands.LockControls;
	}

	[Contribution]
	public sealed class AlignLeft : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.AlignMenu.AlignHorizontalLeft}") {
			Placements = [FormsDesignerExtension.AlignMenu],
			Icon = "Icons.16x16.FormsDesigner.AlignLefts",
			Order = 10,
		};

		protected override CommandID CommandID => StandardCommands.AlignLeft;
	}

	[Contribution]
	public sealed class AlignVerticalCenters : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.AlignMenu.AlignHorizontalCenters}") {
			Placements = [FormsDesignerExtension.AlignMenu],
			Icon = "Icons.16x16.FormsDesigner.AlignCenters",
			Order = 20,
		};

		protected override CommandID CommandID => StandardCommands.AlignVerticalCenters;
	}

	[Contribution]
	public sealed class AlignRight : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.AlignMenu.AlignHorizontalRight}") {
			Placements = [FormsDesignerExtension.AlignMenu],
			Icon = "Icons.16x16.FormsDesigner.AlignRights",
			Order = 30,
		};

		protected override CommandID CommandID => StandardCommands.AlignRight;
	}

	[Contribution]
	public sealed class AlignTop : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.AlignMenu.AlignTop}") {
			Placements = [FormsDesignerExtension.AlignMenu],
			Icon = "Icons.16x16.FormsDesigner.AlignTops",
			Order = 40,
			SeparatorBefore = true,
		};

		protected override CommandID CommandID => StandardCommands.AlignTop;
	}

	[Contribution]
	public sealed class AlignHorizontalCenters : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.AlignMenu.AlignVerticalCenters}") {
			Placements = [FormsDesignerExtension.AlignMenu],
			Icon = "Icons.16x16.FormsDesigner.AlignMiddles",
			Order = 50,
		};

		protected override CommandID CommandID => StandardCommands.AlignHorizontalCenters;
	}

	[Contribution]
	public sealed class AlignBottom : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.AlignMenu.AlignBottom}") {
			Placements = [FormsDesignerExtension.AlignMenu],
			Icon = "Icons.16x16.FormsDesigner.AlignBottoms",
			Order = 60,
		};

		protected override CommandID CommandID => StandardCommands.AlignBottom;
	}

	[Contribution]
	public sealed class AlignToGrid : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.AlignMenu.AlignToGrid}") {
			Placements = [FormsDesignerExtension.AlignMenu],
			Icon = "Icons.16x16.FormsDesigner.AlignToGrid",
			Order = 70,
			SeparatorBefore = true,
		};

		protected override CommandID CommandID => StandardCommands.AlignToGrid;
	}

	[Contribution]
	public sealed class SizeToControlWidth : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.SameSizeMenu.SizeToControlWidth}") {
			Placements = [FormsDesignerExtension.SameSizeMenu],
			Icon = "Icons.16x16.FormsDesigner.MakeSameWidth",
			Order = 10,
		};

		protected override CommandID CommandID => StandardCommands.SizeToControlWidth;
	}

	[Contribution]
	public sealed class SizeToGrid : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.SameSizeMenu.SizeToGrid}") {
			Placements = [FormsDesignerExtension.SameSizeMenu],
			Icon = "Icons.16x16.FormsDesigner.SizeToGrid",
			Order = 20,
		};

		protected override CommandID CommandID => StandardCommands.SizeToGrid;
	}

	[Contribution]
	public sealed class SizeToControlHeight : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.SameSizeMenu.SizeToControlHeight}") {
			Placements = [FormsDesignerExtension.SameSizeMenu],
			Icon = "Icons.16x16.FormsDesigner.MakeSameHeight",
			Order = 30,
		};

		protected override CommandID CommandID => StandardCommands.SizeToControlHeight;
	}

	[Contribution]
	public sealed class SizeToControl : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.SameSizeMenu.SizeToControl}") {
			Placements = [FormsDesignerExtension.SameSizeMenu],
			Icon = "Icons.16x16.FormsDesigner.MakeSameSize",
			Order = 40,
		};

		protected override CommandID CommandID => StandardCommands.SizeToControl;
	}

	[Contribution]
	public sealed class HorizSpaceMakeEqual : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.HorizontalSpacingMenu.HorizSpaceMakeEqual}") {
			Placements = [FormsDesignerExtension.HorizontalSpacingMenu],
			Icon = "Icons.16x16.FormsDesigner.EqualizeHorizontalSpace",
			Order = 10,
		};

		protected override CommandID CommandID => StandardCommands.HorizSpaceMakeEqual;

		protected override bool CanExecuteCommand(IDesignerHost host)
		{
			ISelectionService selectionService = (ISelectionService)host.GetService(typeof(ISelectionService));
			return selectionService.SelectionCount > 1;
		}
	}

	[Contribution]
	public sealed class HorizSpaceIncrease : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.HorizontalSpacingMenu.HorizSpaceIncrease}") {
			Placements = [FormsDesignerExtension.HorizontalSpacingMenu],
			Icon = "Icons.16x16.FormsDesigner.IncreaseHorizontalSpace",
			Order = 20,
		};

		protected override CommandID CommandID => StandardCommands.HorizSpaceIncrease;
	}

	[Contribution]
	public sealed class HorizSpaceDecrease : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.HorizontalSpacingMenu.HorizSpaceDecrease}") {
			Placements = [FormsDesignerExtension.HorizontalSpacingMenu],
			Icon = "Icons.16x16.FormsDesigner.DecreaseHorizontalSpace",
			Order = 30,
		};

		protected override CommandID CommandID => StandardCommands.HorizSpaceDecrease;
	}

	[Contribution]
	public sealed class HorizSpaceConcatenate : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.HorizontalSpacingMenu.HorizSpaceConcatenate}") {
			Placements = [FormsDesignerExtension.HorizontalSpacingMenu],
			Icon = "Icons.16x16.FormsDesigner.RemoveHorizontalSpace",
			Order = 40,
		};

		protected override CommandID CommandID => StandardCommands.HorizSpaceConcatenate;
	}

	[Contribution]
	public sealed class VertSpaceMakeEqual : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.VerticalSpacingMenu.VertSpaceMakeEqual}") {
			Placements = [FormsDesignerExtension.VerticalSpacingMenu],
			Icon = "Icons.16x16.FormsDesigner.EqualizeVerticalSpace",
			Order = 10,
		};

		protected override CommandID CommandID => StandardCommands.VertSpaceMakeEqual;

		protected override bool CanExecuteCommand(IDesignerHost host)
		{
			ISelectionService selectionService = (ISelectionService)host.GetService(typeof(ISelectionService));
			return selectionService.SelectionCount > 1;
		}
	}

	[Contribution]
	public sealed class VertSpaceIncrease : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.VerticalSpacingMenu.VertSpaceIncrease}") {
			Placements = [FormsDesignerExtension.VerticalSpacingMenu],
			Icon = "Icons.16x16.FormsDesigner.IncreaseVerticalSpace",
			Order = 20,
		};

		protected override CommandID CommandID => StandardCommands.VertSpaceIncrease;
	}

	[Contribution]
	public sealed class VertSpaceDecrease : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.VerticalSpacingMenu.VertSpaceDecrease}") {
			Placements = [FormsDesignerExtension.VerticalSpacingMenu],
			Icon = "Icons.16x16.FormsDesigner.DecreaseVerticalSpace",
			Order = 30,
		};

		protected override CommandID CommandID => StandardCommands.VertSpaceDecrease;
	}

	[Contribution]
	public sealed class VertSpaceConcatenate : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.VerticalSpacingMenu.VertSpaceConcatenate}") {
			Placements = [FormsDesignerExtension.VerticalSpacingMenu],
			Icon = "Icons.16x16.FormsDesigner.RemoveVerticalSpace",
			Order = 40,
		};

		protected override CommandID CommandID => StandardCommands.VertSpaceConcatenate;
	}

	[Contribution]
	public sealed class CenterHorizontally : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.CenterMenu.CenterHorizontally}") {
			Placements = [FormsDesignerExtension.CenterMenu],
			Icon = "Icons.16x16.FormsDesigner.CenterHorizontally",
			Order = 10,
		};

		protected override CommandID CommandID => StandardCommands.CenterHorizontally;
	}

	[Contribution]
	public sealed class CenterVertically : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.CenterMenu.CenterVertically}") {
			Placements = [FormsDesignerExtension.CenterMenu],
			Icon = "Icons.16x16.FormsDesigner.CenterVertically",
			Order = 20,
		};

		protected override CommandID CommandID => StandardCommands.CenterVertically;
	}

	[Contribution]
	public sealed class BringToFront : FormsDesignerCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.OrderMenu.BringToFront}") {
			Placements = [FormsDesignerExtension.OrderMenu],
			Icon = "Icons.16x16.FormsDesigner.BringToFront",
			Order = 10,
		};

		protected override CommandID CommandID => StandardCommands.BringToFront;
	}
}
