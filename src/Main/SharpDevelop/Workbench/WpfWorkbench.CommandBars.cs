using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Platform.MacOS;
using System.Windows.Threading;
using System.Xml.Linq;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Editor;

namespace ICSharpCode.SharpDevelop.Workbench
{
	// What the Customize dialog changes in the window. Each method writes its one change to CommandBars.xml and shows it at once.
	sealed partial class WpfWorkbench
	{
		void BuildMainMenu()
		{
			mainMenu.Items.Clear();
			foreach (var item in MenuService.CreateMenuItems(this, this, mainMenuPath, activationMethod: "MainMenu", immediatelyExpandMenuBuildersForShortcuts: true)) {
				if (item is MenuItem menu) {
					// The native menu bar has no popup to open, so what it shows has to be there.
					if (macMenuExpanded)
						MenuService.ExpandSubmenus(menu);
					// macOS knows these menus by their English titles only.
					var role = MenuService.GetMenuItemId(item) switch {
						"Edit" => MacMenuRole.Edit,
						"Window" => MacMenuRole.Window,
						"Help" => MacMenuRole.Help,
						_ => MacMenuRole.None
					};
					if (role != MacMenuRole.None)
						MacMenu.SetRole(menu, role);
				}
				mainMenu.Items.Add(item);
			}
		}

		const string EditorContextMenuPath = "/SharpDevelop/ViewContent/AvalonEdit/ContextMenu";
		int? editorShortcutsVersion;

		/// <summary>
		/// The commands that are only in the editor's context menu, such as Run to Cursor, get their shortcuts when the first editor has the focus, not at the start.
		/// The window has them for all editors, so nothing refers to an editor that was closed.
		/// </summary>
		void InitEditorShortcuts()
		{
			GotKeyboardFocus += delegate {
				if (editorShortcutsVersion == CommandBarCustomization.Version || !IsEditorFocused())
					return;
				editorShortcutsVersion = CommandBarCustomization.Version;
				Dispatcher.BeginInvoke(DispatcherPriority.Background, () => MenuService.RegisterContextMenuShortcuts(this, EditorContextMenuPath, IsEditorFocused));
			};
		}

		const string AddMenuPath = "/SharpDevelop/Pads/ProjectBrowser/ContextMenu/Common/Add";
		int? addShortcutsVersion;

		/// <summary>The same for the Add menu of the Projects pad: Add New Item has its key everywhere while a solution or folder is open.</summary>
		void InitAddShortcuts()
		{
			GotKeyboardFocus += delegate {
				if (addShortcutsVersion == CommandBarCustomization.Version || !CanAddFiles())
					return;
				addShortcutsVersion = CommandBarCustomization.Version;
				Dispatcher.BeginInvoke(DispatcherPriority.Background, () => MenuService.RegisterContextMenuShortcuts(this, AddMenuPath, CanAddFiles));
			};
		}

		static bool CanAddFiles()
			=> SD.ProjectService.CurrentSolution != null || SD.GetService<Services.IProjectBrowserController>()?.SelectedNodes.Count > 0;

		static bool IsEditorFocused()
			=> Keyboard.FocusedElement is TextArea textArea && textArea.TextView.Services.GetService(typeof(ITextEditor)) != null;

		internal void ShowCustomizeDialog() => new CustomizeWindow(this) { Owner = this }.ShowDialog();

		/// <summary>Not in the web and mobile versions, which leave the command out. The user's own removal of it does not count.</summary>
		static bool CanCustomize => AddInTree.GetTreeNode(CommandCatalog.MainMenuPath + "/Tools", false)?.Codons.Any(c => c.Id == "Customize") == true;

		MenuItem CreateCustomizeItem()
		{
			var item = new MenuItem { Header = MenuService.ConvertLabel(ResourceService.GetString("Dialog.Customize.Menu")) };
			item.Click += delegate { ShowCustomizeDialog(); };
			return item;
		}

		/// <summary>"Add or Remove Buttons" below the hidden items at the arrow of a strip.</summary>
		Button CreateAddRemoveButton(ToolBar tb)
		{
			var button = new Button { Content = ResourceService.GetString("Dialog.Customize.AddRemoveButtons"), HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(6, 3, 6, 3), Margin = new Thickness(2) };
			// The items of a tool bar get this style from it, but the button is none.
			button.SetResourceReference(StyleProperty, ToolBar.ButtonStyleKey);
			button.Click += delegate {
				tb.IsOverflowOpen = false;
				// Wayland shows no menu that belongs to a closing popup, so that has to be gone. Its window is destroyed at the priority Input.
				Dispatcher.BeginInvoke(DispatcherPriority.Background, () => {
					var menu = CreateAddRemoveMenu(tb);
					menu.PlacementTarget = tb.Template.FindName("OverflowButton", tb) as UIElement ?? tb;
					menu.Placement = PlacementMode.Bottom;
					menu.IsOpen = true;
				});
			};
			return button;
		}

		/// <summary>All that can be on a strip, with a check mark for what is there. It stays open, so several can be changed.</summary>
		ContextMenu CreateAddRemoveMenu(ToolBar tb)
		{
			string id = ToolBarId(tb), path = ToolBarPath(id);
			var rows = CommandBarCustomization.GetRows(path, this, withRemoved: true);
			var order = rows.Select(r => r.Item.Id).ToList();
			var menu = new ContextMenu();
			foreach (var row in rows) {
				if (row.IsSeparator) {
					if (menu.Items.Count > 0 && menu.Items[^1] is not Separator)
						menu.Items.Add(new Separator());
					continue;
				}
				string name = GetRowName(row, id);
				var header = new StackPanel { Orientation = Orientation.Horizontal };
				header.Children.Add(new Image { Source = row.Icon == null ? null : PresentationResourceService.GetBitmapSource(row.Icon), Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0) });
				header.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
				var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = !row.IsRemoved, StaysOpenOnClick = true };
				AutomationProperties.SetName(item, name);
				item.Click += delegate {
					CommandBarCustomization.ChangeItems(path, this, (items, _) => {
						items.RemoveAll(i => i.Id == row.Item.Id);
						if (item.IsChecked)
							CommandBarCustomization.InsertInOrder(items, order, row.Item);
					});
					ShowCommandBarChanges(path);
				};
				menu.Items.Add(item);
			}
			if (menu.Items.Count > 0 && menu.Items[^1] is not Separator)
				menu.Items.Add(new Separator());
			menu.Items.Add(CreateCustomizeItem());
			return menu;
		}

		/// <summary>The name of an item in the user's language. A control has no text in the AddIn tree; what it shows as its tool tip names it.</summary>
		/// <param name="toolBar">The id of the strip; null for a menu.</param>
		internal string GetRowName(CommandBarCustomization.Row row, string toolBar)
		{
			if (row.Label != null)
				return row.Label;
			if (row.IsList)
				return ResourceService.GetString("Dialog.Customize.List");
			if (row.Item.Id == "LaunchTarget")
				return ResourceService.GetString("Dialog.Customize.DebugTarget");
			return toolBar != null && ToolBarService.FindControl(toolBars.First(tb => ToolBarId(tb) == toolBar), row.Item.Id) is FrameworkElement { ToolTip: string name } ? name : row.Item.Id;
		}

		static string ToolBarPath(string id) => CommandBarCustomization.ToolBarPath + "/" + id;

		static bool IsUserToolBar(string id) => id.StartsWith(CommandBarsFile.UserPrefix, StringComparison.Ordinal);

		/// <summary>Takes the order, the rows, the hidden strips and the names from the file.</summary>
		void ReadToolBarRows()
		{
			toolBarRows = new ToolBarRows(toolBars.Select(ToolBarId).OrderBy(ToolBarOrderIndex).ThenBy(id => id, StringComparer.OrdinalIgnoreCase), CommandBarCustomization.Current.Strips);
			foreach (ToolBar tb in toolBars)
				tb.Visibility = toolBarRows.IsVisible(ToolBarId(tb)) ? Visibility.Visible : Visibility.Collapsed;
			SetToolBarRows(toolBarRows.Wrap(double.PositiveInfinity, _ => 0));
			AssignToolBarBands();
			BuildToolBarContextMenu();
		}

		/// <summary>Shows the strips the user has now, also those another window made or deleted.</summary>
		void UpdateToolBars()
		{
			var own = CommandBarCustomization.Current.UserStrips;
			foreach (ToolBar tb in toolBars.Where(tb => IsUserToolBar(ToolBarId(tb)) && !own.Contains(ToolBarId(tb))))
				toolBarTray.ToolBars.Remove(tb);
			var added = own.Except(toolBars.Select(ToolBarId)).Select(id => {
				var tb = ToolBarService.CreateToolBar(this, this, ToolBarPath(id));
				tb.Tag = id;
				ToolBarTray.SetIsLocked(tb, false);
				toolBarTray.ToolBars.Add(tb);
				return tb;
			}).ToList();
			toolBars = toolBars.Where(tb => toolBarTray.ToolBars.Contains(tb)).Concat(added).ToArray();
			ReadToolBarRows();
		}

		/// <summary>The ids of the strips, the hidden ones too, in the order of their names.</summary>
		internal IReadOnlyList<string> GetToolBarIds() => toolBars.Select(ToolBarId).OrderBy(GetToolBarName, StringComparer.CurrentCultureIgnoreCase).ToList();

		/// <summary>The name of a strip in the user's language; that of an extension's own strip is its id.</summary>
		internal string GetToolBarName(string id) => PreferredToolBarOrder.Contains(id) ? ResourceService.GetString("MainWindow.ToolBars." + id) : toolBarRows.NameOf(id) ?? id;

		internal bool IsToolBarVisible(string id) => toolBarRows.IsVisible(id);

		internal void SetToolBarVisible(string id, bool visible)
		{
			toolBarRows.SetVisible(id, visible);
			CommandBarCustomization.Change(file => file.Strips = toolBarRows.SaveVisible(file.Strips, id));
			UpdateToolBars();
		}

		/// <returns>The id of the new strip.</returns>
		internal string AddToolBar(string name)
		{
			string id = null;
			CommandBarCustomization.Change(file => {
				file.Strips = toolBarRows.SaveRows(file.Strips);
				id = file.NewUserId();
				file.Strips.Add(new XElement("Strip", new XAttribute("id", id), new XAttribute("name", name)));
			});
			UpdateToolBars();
			return id;
		}

		static IEnumerable<XElement> FindStrip(CommandBarsFile file, string id) => file.Strips?.Elements("Strip").Where(e => (string)e.Attribute("id") == id).ToList() ?? [];

		internal void RenameToolBar(string id, string name)
		{
			CommandBarCustomization.Change(file => {
				foreach (var strip in FindStrip(file, id))
					strip.SetAttributeValue("name", name);
			});
			UpdateToolBars();
		}

		internal void DeleteToolBar(string id)
		{
			CommandBarCustomization.Change(file => {
				foreach (var strip in FindStrip(file, id))
					strip.Remove();
				file.Reset(ToolBarPath(id));
			});
			UpdateToolBars();
		}

		/// <summary>Builds the menu bar or the strip with this path again, after its items were changed.</summary>
		internal void ShowCommandBarChanges(string path)
		{
			if (path.StartsWith(CommandBarCustomization.ToolBarPath + "/", StringComparison.Ordinal)) {
				foreach (ToolBar tb in toolBars.Where(tb => ToolBarPath(ToolBarId(tb)) == path))
					ToolBarService.RefreshToolBar(tb, this, this, path);
				AssignToolBarBands();
			} else if (path.StartsWith(CommandCatalog.MainMenuPath, StringComparison.Ordinal)) {
				BuildMainMenu();
			}
			// A context menu is built when it opens.
			UpdateMenu();
		}

		internal void ResetCommandBars()
		{
			CommandBarCustomization.Change(file => file.ResetAll());
			UpdateToolBars();
			foreach (ToolBar tb in toolBars)
				ToolBarService.RefreshToolBar(tb, this, this, ToolBarPath(ToolBarId(tb)));
			AssignToolBarBands();
			BuildMainMenu();
			UpdateMenu();
		}
	}
}
