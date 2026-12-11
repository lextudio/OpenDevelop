using System;
using System.Linq;
using System.Text.Json;
using System.Windows.Controls;
using System.Xml;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;

namespace ICSharpCode.XmlEditor
{
	/// <summary>
	/// What the IDE's <c>od.xml-tree.*</c> DevFlow actions forward to (by reflection, so the shell needs no reference to
	/// this add-in): they show the active file's XML tree view, select an element and read or click the tree's context
	/// menus as right-clicking the tree builds them.
	/// </summary>
	public static class XmlTreeDevFlowActions
	{
		/// <summary>The active window's XML tree view, switched to; null when it has none.</summary>
		static XmlTreeViewContainerControl ShowTree()
		{
			var window = SD.Workbench.ActiveWorkbenchWindow;
			if (window == null)
				return null;
			for (int i = 0; i < window.ViewContents.Count; i++) {
				if (window.ViewContents[i] is ExtensionEditorView view && view.EditorType == typeof(XmlTreeView)) {
					if (window.ActiveViewContent != view)
						window.SwitchView(i);
					return view.GetService(typeof(XmlTreeViewContainerControl)) as XmlTreeViewContainerControl;
				}
			}
			return null;
		}

		static string Fail(string error) => JsonSerializer.Serialize(new { success = false, error });

		/// <summary>
		/// Shows the tree view and selects the element <paramref name="xpath"/> names, expanding its ancestors. The tree
		/// selects it once its item is laid out, so poll until <c>selected</c> names it.
		/// </summary>
		public static string Select(string xpath)
		{
			try {
				var view = ShowTree();
				if (view == null)
					return Fail("The active window (" + (SD.Workbench.ActiveWorkbenchWindow?.Title ?? "none") + ") has no XML tree view");
				if (view.Document?.SelectSingleNode(xpath) is not XmlElement element)
					return Fail("No element at " + xpath);
				var path = element.AncestorsAndSelf().Reverse().ToList();
				var nodes = view.TreeView.Nodes;
				XmlTreeNode node = null;
				foreach (XmlElement step in path) {
					node = nodes.FirstOrDefault(n => n.Tag == step);
					if (node == null)
						return Fail("The tree shows no node for " + step.Name);
					if (step != element)
						node.Expand();
					nodes = node.Nodes;
				}
				node.IsSelected = true;
				return JsonSerializer.Serialize(new { success = true, selected = view.SelectedElement?.Name, state = view.InternalState.ToString() });
			} catch (Exception ex) {
				return Fail(ex.ToString());
			}
		}

		static System.Collections.Generic.IEnumerable<XmlElement> AncestorsAndSelf(this XmlElement element)
		{
			for (XmlNode node = element; node is XmlElement e; node = node.ParentNode)
				yield return e;
		}

		/// <summary>
		/// Builds the tree's context menu (or the attributes grid's) with the tree view as its owner, evaluates it as
		/// opening it does and returns each item's header and enabled state, a separator as "-". When
		/// <paramref name="click"/> is the index of an enabled item, clicks it (an extension command then runs in the
		/// background). <c>state</c> is the tree view's selection and <c>isCurrent</c> whether it is the tree view the
		/// commands take their state from.
		/// </summary>
		public static string ContextMenu(bool attributes, int click)
		{
			try {
				var view = ShowTree();
				if (view == null)
					return Fail("The active window (" + (SD.Workbench.ActiveWorkbenchWindow?.Title ?? "none") + ") has no XML tree view");
				string path = (attributes ? XmlEditorExtension.AttributesMenu : XmlEditorExtension.TreeMenu).AddInTreePath;
				var items = MenuService.ExpandBuilders(MenuService.CreateMenuItems(view, view, path, "ContextMenu")).Cast<object>().ToArray();
				MenuService.UpdateStatus(items);
				var described = items.Select(item => item is MenuItem menuItem
					? new { header = menuItem.Header?.ToString(), enabled = menuItem.IsEnabled && (menuItem.Command == null || menuItem.Command.CanExecute(menuItem.CommandParameter)) }
					: new { header = "-", enabled = false }).ToArray();
				bool clicked = false;
				if (click >= 0 && click < items.Length && items[click] is MenuItem target && target.Command != null && described[click].enabled) {
					// What MenuItem.OnClick does for a command item (raising Click alone would not run it).
					target.Command.Execute(target.CommandParameter);
					clicked = true;
				}
				return JsonSerializer.Serialize(new {
					success = true, items = described, clicked,
					state = view.InternalState.ToString(), isCurrent = view == XmlTreeViewContainerControl.Current,
				});
			} catch (Exception ex) {
				return Fail(ex.ToString());
			}
		}
	}
}
