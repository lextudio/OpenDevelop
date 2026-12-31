using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Platform.MacOS;
using System.Xml.Linq;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;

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

		internal void ShowCustomizeDialog() => new CustomizeWindow(this) { Owner = this }.ShowDialog();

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
		internal string GetToolBarName(string id) => PreferredToolBarOrder.Contains(id) && id != "ILSpy" ? ResourceService.GetString("MainWindow.ToolBars." + id) : toolBarRows.NameOf(id) ?? id;

		internal bool IsToolBarVisible(string id) => toolBarRows.IsVisible(id);

		/// <summary>The controls on a strip, for the names of those that have no text in the AddIn tree.</summary>
		internal IEnumerable<FrameworkElement> GetToolBarControls(string id) => toolBars.First(tb => ToolBarId(tb) == id).Items.OfType<FrameworkElement>();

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
			} else {
				BuildMainMenu();
			}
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
