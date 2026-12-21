// This file is NEW glue code written for OpenDevelop (not linked from the ILSpy submodule).
//
// ILSpy's main menu (ILSpy/Controls/MainMenu.xaml.cs, not linked) is built from the [ExportMainMenuCommand] exports. The
// standalone decompiler (a Keystone Shell product with the part "decompiler", doc/technotes/keystone-shell.md) shows the
// same items in the host's File, View and Window menus, built the same way. The IDE keeps its own menus.
#pragma warning disable ODEXT003 // Dynamic menus are an OpenDevelop addition.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ICommand = System.Windows.Input.ICommand;

using ICSharpCode.Core;
using ICSharpCode.ILSpy;
using ICSharpCode.ILSpy.AssemblyTree;
using ICSharpCode.ILSpy.Docking;
using ICSharpCode.ILSpy.TextView;
using ICSharpCode.ILSpyAddIn.Commands;
using ICSharpCode.ILSpyX;
using ICSharpCode.SharpDevelop.Extensibility;

using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

using Resources = ICSharpCode.ILSpy.Properties.Resources;

namespace ICSharpCode.ILSpyAddIn
{
	/// <summary>ILSpy's main menu items, in the order and groups ILSpy gives them.</summary>
	static class IlSpyMainMenus
	{
		/// <summary>Whether the menus are shown: in the standalone decompiler only.</summary>
		public static bool Shown => ShellProduct.Current?.HasPart("decompiler") == true;

		// The host has these already (Exit, Close All, Reset Window Layout), and its updates are not ILSpy's.
		static readonly HashSet<string> left = new(StringComparer.Ordinal) {
			nameof(Resources.E_xit), nameof(Resources.Window_CloseAllDocuments), nameof(Resources.Window_ResetLayout), nameof(Resources._CheckUpdates),
		};

		public static IReadOnlyList<DynamicMenuItem> Items(string parentMenuId, OpenDevelopExtensibility extensibility)
		{
			if (!Shown)
				return Array.Empty<DynamicMenuItem>();
			var dispatcher = Application.Current.Dispatcher;
			return dispatcher.CheckAccess() ? Create(parentMenuId, extensibility) : dispatcher.Invoke(() => Create(parentMenuId, extensibility));
		}

		static IReadOnlyList<DynamicMenuItem> Create(string parentMenuId, OpenDevelopExtensibility extensibility)
		{
			IlSpyWorkspaceHost.EnsureInitialized();
			var items = new List<DynamicMenuItem>();
			if (parentMenuId == nameof(Resources._View))
				items.AddRange(ApiVisibilityItems());
			if (parentMenuId == nameof(Resources._Window))
				items.AddRange(PaneItems());
			var exports = App.ExportProvider.GetExports<ICommand, IMainMenuCommandMetadata>("MainMenuCommand")
				.Where(e => e.Metadata?.ParentMenuID == parentMenuId && !left.Contains(e.Metadata.Header))
				.OrderBy(e => e.Metadata.MenuOrder);
			foreach (var category in exports.GroupBy(e => e.Metadata.MenuCategory)) {
				if (items.Count > 0)
					items.Add(DynamicMenuItem.Separator);
				foreach (var export in category)
					items.Add(Item(export.Metadata, () => export.Value, extensibility));
			}
			// The anchor has no separator of its own, which the IDE, where the menus are empty, would show. In File it
			// follows the host's PrintSeparator, which the part editor shows.
			if (items.Count > 0 && parentMenuId != nameof(Resources._File))
				items.Insert(0, DynamicMenuItem.Separator);
			return items;
		}

		static DynamicMenuItem Item(IMainMenuCommandMetadata metadata, Func<ICommand> command, OpenDevelopExtensibility extensibility)
		{
			var tree = IlSpyWorkspaceHost.AssemblyTreeModel;
			var exportProvider = App.ExportProvider;
			bool enabled;
			Func<CancellationToken, Task> run;
			// Open, Reload and Save Code wrap WPF's routed commands, which ILSpy binds to its own main window; the host
			// window has its own bindings for them. These three run what ILSpy's bindings run, and the rest run themselves.
			switch (metadata.Header) {
				case nameof(Resources._Open):
					enabled = true;
					run = cancellationToken => OpenAssemblyCommand.RunAsync(extensibility, cancellationToken);
					break;
				case nameof(Resources._Reload):
					enabled = true;
					run = OnUIThread(tree.Refresh);
					break;
				case nameof(Resources._SaveCode):
					var selected = tree.SelectedNodes.ToList();
					enabled = SaveCodeContextMenuEntry.CanExecute(selected);
					run = OnUIThread(() => SaveCodeContextMenuEntry.Execute(selected, exportProvider.GetExportedValue<LanguageService>(),
						exportProvider.GetExportedValue<DockWorkspace>()));
					break;
				default:
					// ILSpy passes its main window to the commands that need a parent window.
					var value = command();
					var window = Application.Current.MainWindow;
					enabled = value.CanExecute(window);
					run = OnUIThread(() => value.Execute(window));
					break;
			}
			return new DynamicMenuCommand(Text(metadata.Header), (_, cancellationToken) => run(cancellationToken)) {
				IsEnabled = metadata.IsEnabled && enabled,
				ShortcutText = metadata.InputGestureText,
			};
		}

		static IEnumerable<DynamicMenuItem> ApiVisibilityItems()
		{
			var current = IlSpyWorkspaceHost.GetApiVisibility();
			foreach (var (key, level) in new[] {
				(nameof(Resources.Show_publiconlyTypesMembers), ApiVisibility.PublicOnly),
				(nameof(Resources.Show_internalTypesMembers), ApiVisibility.PublicAndInternal),
				(nameof(Resources.Show_allTypesAndMembers), ApiVisibility.All),
			}) {
				yield return new DynamicMenuCommand(Text(key), Command(() => {
					IlSpyWorkspaceHost.SetApiVisibility(level);
					IlSpyApiVisibilityToggles.UpdateAll();
				})) { IsChecked = current == level };
			}
		}

		/// <summary>ILSpy's Window menu lists its panes.</summary>
		static IEnumerable<DynamicMenuItem> PaneItems()
		{
			foreach (var pane in IlSpyWorkspaceHost.Panes) {
				string contentId = pane.ContentId;
				yield return new DynamicMenuCommand(Escape(pane.Title), Command(() => IlSpyWorkspaceHost.ActivatePane(contentId)));
			}
		}

		/// <summary>ILSpy's text of a resource key, its access key marked as the host's menus mark it.</summary>
		internal static string Text(string key)
		{
			string text = Escape(IlSpyLocalization.GetString(key));
			int access = text.IndexOf('_');
			return access < 0 ? text : text.Remove(access, 1).Insert(access, "&");
		}

		static string Escape(string text) => (text ?? string.Empty).Replace("&", "&&");

		static Func<CancellationToken, Task> OnUIThread(Action action) => _ => Application.Current.Dispatcher.InvokeAsync(action).Task;

		static Func<IClientContext, CancellationToken, Task> Command(Action action) => (_, cancellationToken) => OnUIThread(action)(cancellationToken);
	}

	/// <summary>File: ILSpy's Open, Reload, assembly lists, Save Code and Generate PDB.</summary>
	[Contribution]
	public sealed class IlSpyFileMenuAnchor : DynamicCommandAnchor
	{
		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("ILSpy File") {
			Placements = [CommandPlacement.KnownPlacements.FileMenu.WithInsertPosition(insertBefore: "RecentSeparator", insertAfter: "PrintSeparator")],
		};

		protected override IReadOnlyList<DynamicMenuItem> CreateMenuItems(IClientContext context)
			=> IlSpyMainMenus.Items(nameof(Resources._File), Extensibility);
	}

	/// <summary>View: which members the tree shows, sorting, collapsing, and ILSpy's options.</summary>
	[Contribution]
	public sealed class IlSpyViewMenuAnchor : DynamicCommandAnchor
	{
		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("ILSpy View") {
			Placements = [CommandPlacement.KnownPlacements.ViewMenu],
		};

		protected override IReadOnlyList<DynamicMenuItem> CreateMenuItems(IClientContext context)
			=> IlSpyMainMenus.Items(nameof(Resources._View), Extensibility);
	}

	/// <summary>Window: ILSpy's panes.</summary>
	[Contribution]
	public sealed class IlSpyWindowMenuAnchor : DynamicCommandAnchor
	{
		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("ILSpy Window") {
			Placements = [ShellPlacements.Window.WithInsertPosition(insertBefore: "WindowLayoutSeparator")],
		};

		protected override IReadOnlyList<DynamicMenuItem> CreateMenuItems(IClientContext context)
			=> IlSpyMainMenus.Items(nameof(Resources._Window), Extensibility);
	}
}
