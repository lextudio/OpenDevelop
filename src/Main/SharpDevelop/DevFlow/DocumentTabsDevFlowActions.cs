// Copyright (c) 2026 LeXtudio Inc.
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
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using AvalonDock;
using AvalonDock.Controls;
using AvalonDock.Layout;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Workbench;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace ICSharpCode.SharpDevelop.DevFlow
{
	/// <summary>
	/// Document tab strip automation: pinned tabs and the tab options, read from the docking layout and
	/// the arranged tab items instead of from the options that asked for them.
	/// </summary>
	[DevFlowUIThread]
	public static class DocumentTabsDevFlowActions
	{
		static DockingManager Manager {
			get { return ((AvalonDockLayout)((WpfWorkbench)SD.Workbench).WorkbenchLayout).DockingManager; }
		}

		[DevFlowAction("od.document-tabs.query", Description = "List the document tabs in layout order with each tab's file, the layout's and the workbench window's pinned and preview state, whether it is selected and active, the arranged tab item's bounds relative to the docking manager (isVisible=false when the tab item is not shown) and containerWidth, the width of the tab the tab panel arranged around it, plus the docking manager's tab options (placement, pinnedTabsInSeparateRow, showPinButtonOnUnpinnedTabs, wrapTabs, showCloseButton, boldSelectedTab, minTabWidth, maxTabWidth, listSort, groupList), each tab's color, group, tooltip and whether it has an icon, the group headers a grouped tab list shows, the number of workbench windows and the type name of the active content")]
		public static string Query()
		{
			try {
				DockingManager manager = Manager;
				var tabItems = new List<LayoutDocumentTabItem>();
				CollectTabItems(manager, tabItems);
				var tabs = new List<object>();
				foreach (LayoutDocument document in manager.Layout.Descendents().OfType<LayoutDocument>()) {
					var window = document.Content as AvalonWorkbenchWindow;
					LayoutDocumentTabItem tabItem = tabItems.FirstOrDefault(item => item.Model == document);
					bool visible = tabItem != null && tabItem.IsVisible && tabItem.ActualWidth > 0;
					Rect bounds = visible
						? tabItem.TransformToAncestor(manager).TransformBounds(new Rect(tabItem.RenderSize))
						: Rect.Empty;
					tabs.Add(new {
						title = document.Title,
						file = FileOf(window),
						isPinned = document.IsPinned,
						windowIsPinned = window != null && window.IsPinned,
						isPreview = document.IsPreview,
						windowIsPreview = window != null && window.IsPreview,
						isActive = document.IsActive,
						isSelected = document.IsSelected,
						tabColor = (document.TabColor as SolidColorBrush)?.Color.ToString() ?? "",
						tabGroup = document.TabGroup ?? "",
						hasIcon = document.IconSource != null,
						toolTip = window?.ToolTip as string ?? "",
						isVisible = visible,
						x = visible ? Math.Round(bounds.X, 1) : 0,
						y = visible ? Math.Round(bounds.Y, 1) : 0,
						width = visible ? Math.Round(bounds.Width, 1) : 0,
						height = visible ? Math.Round(bounds.Height, 1) : 0,
						// The tab as the tab panel arranges it, which is what the width limits apply to.
						containerWidth = visible && TabContainer(tabItem) is TabItem container ? Math.Round(container.ActualWidth, 1) : 0
					});
				}
				return JsonSerializer.Serialize(new {
					success = true,
					placement = manager.DocumentTabsPlacement.ToString(),
					pinnedTabsInSeparateRow = manager.DocumentPinnedTabsInSeparateRow,
					showPinButtonOnUnpinnedTabs = manager.ShowPinButtonOnUnpinnedDocumentTabs,
					wrapTabs = manager.DocumentTabsWrap,
					showCloseButton = manager.ShowCloseButtonOnDocumentTabs,
					boldSelectedTab = manager.BoldSelectedDocumentTabs,
					minTabWidth = manager.DocumentTabMinWidth,
					maxTabWidth = double.IsInfinity(manager.DocumentTabMaxWidth) ? 0 : manager.DocumentTabMaxWidth,
					listSort = manager.DocumentTabListSort.ToString(),
					groupList = manager.GroupDocumentTabList,
					groupHeaders = TabPanels(manager)
						.SelectMany(panel => panel.ListGroupHeaders)
						.Select(header => header.Key)
						.ToList(),
					workbenchWindowCount = SD.Workbench.WorkbenchWindowCollection.Count,
					activeContent = manager.ActiveContent?.GetType().Name,
					tabs
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.document-tabs.set-pinned", Description = "Pin (True) or unpin (False) the workbench window showing this file through IWorkbenchWindow.IsPinned, the property the project's saved state restores")]
		public static string SetPinned(string path, string pinned)
		{
			try {
				AvalonWorkbenchWindow window = FindWindow(path);
				if (window == null)
					return JsonSerializer.Serialize(new { success = false, error = "No document window shows " + path });
				window.IsPinned = bool.Parse(pinned);
				return JsonSerializer.Serialize(new { success = true, windowIsPinned = window.IsPinned });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.document-tabs.invoke", Description = "Run a command of the tab showing this file as its pin button or context menu does: toggle-pin (LayoutItem.TogglePinCommand), close-all-but-pinned (LayoutItem.CloseAllButPinnedCommand) or keep-open (LayoutItem.KeepOpenCommand, the preview tab's Keep Open button)")]
		public static string Invoke(string path, string command)
		{
			try {
				AvalonWorkbenchWindow window = FindWindow(path);
				if (window == null)
					return JsonSerializer.Serialize(new { success = false, error = "No document window shows " + path });
				LayoutItem layoutItem = Manager.GetLayoutItemFromModel(
					Manager.Layout.Descendents().OfType<LayoutDocument>().First(document => document.Content == window));
				System.Windows.Input.ICommand target;
				switch (command) {
					case "toggle-pin": target = layoutItem.TogglePinCommand; break;
					case "close-all-but-pinned": target = layoutItem.CloseAllButPinnedCommand; break;
					case "keep-open": target = layoutItem.KeepOpenCommand; break;
					default: return JsonSerializer.Serialize(new { success = false, error = "Unknown command " + command });
				}
				if (!target.CanExecute(null))
					return JsonSerializer.Serialize(new { success = true, ran = false });
				target.Execute(null);
				return JsonSerializer.Serialize(new { success = true, ran = true });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.document-tabs.set-option", Description = "Write one document tab option as the Options dialog does (DocumentTabOptions): placement (Top/Left/Right), pinned-separate-row, pin-button-on-unpinned, wrap, preview-selected-files, preview-navigated-files, close-button, bold-selected, sort-list or group-list (True/False), min-width or max-width (pixels, 0 for none), color-by (None/Project/FileExtension). The workbench layout applies it through the property service's change notification")]
		public static string SetOption(string name, string value)
		{
			try {
				switch (name) {
					case "placement": DocumentTabOptions.Placement = Enum.Parse<Dock>(value); break;
					case "pinned-separate-row": DocumentTabOptions.PinnedTabsInSeparateRow = bool.Parse(value); break;
					case "pin-button-on-unpinned": DocumentTabOptions.ShowPinButtonOnUnpinnedTabs = bool.Parse(value); break;
					case "wrap": DocumentTabOptions.WrapTabs = bool.Parse(value); break;
					case "preview-selected-files": DocumentTabOptions.PreviewSelectedFiles = bool.Parse(value); break;
					case "preview-navigated-files": DocumentTabOptions.PreviewNavigatedFiles = bool.Parse(value); break;
					case "close-button": DocumentTabOptions.ShowCloseButton = bool.Parse(value); break;
					case "bold-selected": DocumentTabOptions.BoldSelectedTab = bool.Parse(value); break;
					case "min-width": DocumentTabOptions.MinTabWidth = int.Parse(value, System.Globalization.CultureInfo.InvariantCulture); break;
					case "max-width": DocumentTabOptions.MaxTabWidth = int.Parse(value, System.Globalization.CultureInfo.InvariantCulture); break;
					case "color-by": DocumentTabOptions.Coloring = Enum.Parse<DocumentTabColoring>(value); break;
					case "sort-list": DocumentTabOptions.SortTabListByName = bool.Parse(value); break;
					case "group-list": DocumentTabOptions.GroupTabListByProject = bool.Parse(value); break;
					default: return JsonSerializer.Serialize(new { success = false, error = "Unknown option " + name });
				}
				return JsonSerializer.Serialize(new { success = true });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.document-tabs.snapshot", Description = "Render the docking manager (target 'tabs', the default), the opened list of open documents at the end of the tabs (target 'list') or a freshly loaded Visual Style options panel laid out off screen (target 'options') to a BMP file (the only format the portable backend encodes), to look at the document tabs or their options")]
		public static string Snapshot(string path, string target = "tabs")
		{
			ContextMenu list = null;
			try {
				FrameworkElement element;
				if (target == "options") {
					var panel = new ICSharpCode.SharpDevelop.Gui.OptionPanels.SelectStylePanel();
					panel.LoadOptions();
					element = new Border { Background = SystemColors.WindowBrush, Padding = new Thickness(8), Child = panel };
					element.Measure(new Size(520, double.PositiveInfinity));
					element.Arrange(new Rect(element.DesiredSize));
					element.UpdateLayout();
				} else if (target == "list") {
					var button = Descendants<LayoutDocumentPaneControl>(Manager).SelectMany(Descendants<DropDownButton>).FirstOrDefault(item => item.Name == "MenuDropDownButton" && item.IsVisible);
					if (button?.DropDownContextMenu == null)
						return JsonSerializer.Serialize(new { success = false, error = "No list of open documents is shown" });
					list = button.DropDownContextMenu;
					list.PlacementTarget = button;
					list.IsOpen = true;
					list.UpdateLayout();
					element = list;
				} else {
					element = Manager;
				}
				if (element.ActualWidth < 1 || element.ActualHeight < 1)
					return JsonSerializer.Serialize(new { success = false, error = "Nothing is laid out to render" });
				const double scale = 2;
				var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
					(int)Math.Ceiling(element.ActualWidth * scale), (int)Math.Ceiling(element.ActualHeight * scale),
					96 * scale, 96 * scale, PixelFormats.Pbgra32);
				// Through a VisualBrush, so the element's offset in its parent does not move it out of the bitmap.
				var drawing = new DrawingVisual();
				using (DrawingContext context = drawing.RenderOpen())
					context.DrawRectangle(new VisualBrush(element), null, new Rect(0, 0, element.ActualWidth, element.ActualHeight));
				bitmap.Render(drawing);
				var encoder = new System.Windows.Media.Imaging.BmpBitmapEncoder();
				encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
				using (var stream = System.IO.File.Create(path))
					encoder.Save(stream);
				return JsonSerializer.Serialize(new { success = true, path, width = bitmap.PixelWidth, height = bitmap.PixelHeight });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			} finally {
				if (list != null)
					list.IsOpen = false;
			}
		}

		static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
		{
			for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++) {
				var child = VisualTreeHelper.GetChild(parent, i);
				if (child is T match)
					yield return match;
				foreach (T descendant in Descendants<T>(child))
					yield return descendant;
			}
		}

		static string FileOf(AvalonWorkbenchWindow window)
		{
			if (window == null)
				return null;
			return window.ViewContents.Select(viewContent => viewContent.PrimaryFileName).FirstOrDefault(fileName => fileName != null)?.ToString();
		}

		static AvalonWorkbenchWindow FindWindow(string path)
		{
			string fullPath = System.IO.Path.GetFullPath(path);
			return SD.Workbench.WorkbenchWindowCollection.OfType<AvalonWorkbenchWindow>().FirstOrDefault(
				window => string.Equals(FileOf(window), fullPath, StringComparison.OrdinalIgnoreCase));
		}

		static TabItem TabContainer(DependencyObject tabItem)
		{
			for (DependencyObject current = tabItem; current != null; current = VisualTreeHelper.GetParent(current)) {
				if (current is TabItem container)
					return container;
			}
			return null;
		}

		static IEnumerable<DocumentPaneTabPanel> TabPanels(DependencyObject parent)
		{
			int count = VisualTreeHelper.GetChildrenCount(parent);
			for (int i = 0; i < count; i++) {
				DependencyObject child = VisualTreeHelper.GetChild(parent, i);
				if (child is DocumentPaneTabPanel panel) {
					yield return panel;
				} else {
					foreach (DocumentPaneTabPanel nested in TabPanels(child))
						yield return nested;
				}
			}
		}

		static void CollectTabItems(DependencyObject parent, List<LayoutDocumentTabItem> found)
		{
			int count = VisualTreeHelper.GetChildrenCount(parent);
			for (int i = 0; i < count; i++) {
				DependencyObject child = VisualTreeHelper.GetChild(parent, i);
				if (child is LayoutDocumentTabItem tabItem)
					found.Add(tabItem);
				else
					CollectTabItems(child, found);
			}
		}
	}
}
