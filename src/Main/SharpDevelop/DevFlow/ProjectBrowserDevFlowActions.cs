#nullable enable
// Headless inspection of the WPF Project Browser's real AddIn-tree context menus for any node kind.
// od.project-context-menu (OpenDevelopDevFlowActions.cs) covers only project nodes and flattens
// labels; this one also expands submenus and reports which .addin contributed each entry, which is
// what telling a legacy ICSharpCode.SharpDevelop.addin duplicate from the new entry needs
// (doc/technotes/solution-explorer.md, "Legacy menu codons").

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Services;
using ICSharpCode.SharpDevelop.Project.Dialogs;
using ICSharpCode.SharpDevelop.Gui.OptionPanels;
using ICSharpCode.SharpDevelop.Workbench;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace ICSharpCode.SharpDevelop.DevFlow
{
	[DevFlowUIThread]
	public static class ProjectBrowserDevFlowActions
	{
		[DevFlowAction("od.main-menu.invoke-id", Description = "Invoke a File submenu item through the real AddIn menu tree by submenu and item id")]
		public static string InvokeFileMenu(string submenu, string id)
		{
			try {
				var owner = Application.Current.MainWindow;
				var items = ICSharpCode.Core.Presentation.MenuService.CreateMenuItems(owner, owner,
					"/SharpDevelop/Workbench/MainMenu", "MainMenu", immediatelyExpandMenuBuildersForShortcuts: true);
				var file = FindMenuItem(items, "File");
				if (file == null) return JsonSerializer.Serialize(new { success = false, error = "No File menu." });
				file.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, file));
				var parent = FindMenuItem(file.Items, submenu);
				if (parent == null) return JsonSerializer.Serialize(new { success = false, error = "No submenu: " + submenu });
				parent.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, parent));
				var item = FindMenuItem(parent.Items, id);
				if (item?.Command == null || !item.Command.CanExecute(item.CommandParameter))
					return JsonSerializer.Serialize(new { success = false, error = "Menu item unavailable: " + id });
				item.Command.Execute(item.CommandParameter);
				return JsonSerializer.Serialize(new { success = true, submenu, id });
			} catch (Exception ex) { return JsonSerializer.Serialize(new { success = false, error = ex.ToString() }); }
		}

		[DevFlowAction("od.project-browser.sticky-layout", Description = "Expand the real Projects tree if requested, optionally scroll it to a precise DIP offset, then return the measured ScrollViewer viewport, sticky overlay and each real/pinned header rectangle. Consecutive calls at the same offset are suitable for layout-stability assertions.")]
		public static async Task<string> GetStickyLayout(double? verticalOffset = null, bool expandAll = false)
		{
			try {
				var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<ProjectBrowserViewModel>();
				await viewModel.WaitForCurrentRefreshAsync();
				if (viewModel.Content is not ProjectBrowserView view)
					return JsonSerializer.Serialize(new { success = false, error = "The Project Browser view is not realized. Show ProjectBrowserPad first." });

				if (expandAll) {
					viewModel.ExpandAll();
					view.StickyTree.UpdateLayout();
				}
				if (verticalOffset.HasValue)
					view.StickyTree.ScrollToVerticalOffset(verticalOffset.Value);

				// ScrollChanged schedules its recomputation at Render priority. Awaiting two render turns
				// makes the returned snapshot a post-layout observation, not a transient scroll sample.
				await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
				await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
				var snapshot = view.StickyTree.GetLayoutSnapshot();
				return JsonSerializer.Serialize(new {
					success = true,
					verticalOffset = snapshot.VerticalOffset,
					viewport = DescribeRect(snapshot.Viewport),
					overlayPanel = DescribeRect(snapshot.OverlayPanel),
					rows = snapshot.Rows.Select(row => new {
						name = row.Name,
						realHeader = DescribeRect(row.RealHeader),
						overlay = DescribeRect(row.Overlay),
						leftDelta = row.Overlay.X - row.RealHeader.X,
						heightDelta = row.Overlay.Height - row.RealHeader.Height
					}).ToArray()
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		static object DescribeRect(Rect rect) => new { x = rect.X, y = rect.Y, width = rect.Width, height = rect.Height };

		[DevFlowAction("od.project-browser.node", Description = "Find the first Project Browser node of a kind (optionally whose displayed name starts with a prefix) and report its displayed name, unavailable state and reason, and child count and names - the state the VS-style '(unavailable)' project rendering is built from")]
		public static async Task<string> GetNode(string kind, string? namePrefix = null)
		{
			try {
				if (!Enum.TryParse<ProjectBrowserNodeKind>(kind, true, out var nodeKind))
					return JsonSerializer.Serialize(new { found = false, error = "Unknown node kind '" + kind + "'." });

				var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<ProjectBrowserViewModel>();
				await viewModel.WaitForCurrentRefreshAsync();
				var node = FindNode(viewModel.RootNodes, n => n.Kind == nodeKind
					&& (string.IsNullOrEmpty(namePrefix) || n.Name.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase)));
				if (node == null)
					return JsonSerializer.Serialize(new { found = false });

				return JsonSerializer.Serialize(new {
					found = true,
					kind = node.Kind.ToString(),
					name = node.Name,
					isUnavailable = node.IsUnavailable,
					unavailableReason = node.UnavailableReason, toolTip = node.ToolTip, isReadOnly = node.IsReadOnly,
					isExpanded = node.IsExpanded, isSelected = node.IsSelected, isMarked = node.IsMarked,
					children = node.Children.Count,
					childNames = node.Children.Select(child => child.Name).ToArray()
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { found = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.project-browser.row-state", Description = "Find the realized Project Browser row whose label starts with a prefix and report the node it renders (name, IsUnavailable) plus the row's effective Opacity and tooltip, so the VS-style dimming of an unavailable project can be asserted from the real visual tree rather than from a screenshot")]
		public static async Task<string> GetRowState(string textPrefix)
		{
			try {
				var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<ProjectBrowserViewModel>();
				await viewModel.WaitForCurrentRefreshAsync();
				if (viewModel.Content is not ProjectBrowserView view)
					return JsonSerializer.Serialize(new { found = false, error = "The Project Browser view is not realized. Show ProjectBrowserPad first." });

				await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
				var textBlock = Descendants(view).OfType<TextBlock>()
					.FirstOrDefault(t => t.Text.StartsWith(textPrefix, StringComparison.OrdinalIgnoreCase));
				if (textBlock == null)
					return JsonSerializer.Serialize(new { found = false, error = "No Project Browser row starts with '" + textPrefix + "'." });

				StackPanel? row = null;
				for (DependencyObject? current = textBlock; current != null; current = VisualTreeHelper.GetParent(current)) {
					if (current is StackPanel panel && panel.DataContext is ProjectBrowserNodeModel) {
						row = panel;
						break;
					}
				}
				var node = row?.DataContext as ProjectBrowserNodeModel;
				return JsonSerializer.Serialize(new {
					found = true,
					text = textBlock.Text,
					dataContext = node?.GetType().FullName,
					isUnavailable = node?.IsUnavailable,
					opacity = row?.Opacity,
					toolTip = row?.ToolTip?.ToString()
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { found = false, error = ex.ToString() });
			}
		}

		static IEnumerable<DependencyObject> Descendants(DependencyObject root)
		{
			int count = VisualTreeHelper.GetChildrenCount(root);
			for (int i = 0; i < count; i++) {
				var child = VisualTreeHelper.GetChild(root, i);
				yield return child;
				foreach (var descendant in Descendants(child))
					yield return descendant;
			}
		}

		[DevFlowAction("od.project.capabilities", Description = "The VS project capabilities the IDE reports for each project of the open solution (what ActiveProjectCapability and SolutionHasProjectCapability constraints match), keyed by project name")]
		public static string GetProjectCapabilities()
		{
			try {
				var projects = SD.ProjectService.CurrentSolution?.Projects.ToList() ?? new List<IProject>();
				return JsonSerializer.Serialize(new {
					success = true,
					projects = projects.ToDictionary(p => p.Name, p => ICSharpCode.SharpDevelop.Extensibility.ProjectFileFacts
						.Read(p.FileName?.ToString()).CapabilitiesFor(p.Language)),
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.project-browser.show-unloaded", Description = "Show or hide the projects a .slnf left out (the Projects pad's Show Unloaded Projects toggle) and report the new state")]
		public static async Task<string> SetShowUnloaded(bool show)
		{
			try {
				var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<ProjectBrowserViewModel>();
				viewModel.ShowUnloadedProjects = show;
				await viewModel.WaitForCurrentRefreshAsync();
				return JsonSerializer.Serialize(new { success = true, showUnloaded = viewModel.ShowUnloadedProjects });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.project-browser.toolbar", Description = "The Projects pad's title, whether it shows the Folder View, which toolbar buttons are visible and the Switch Views entries (label, solution file, current)")]
		public static async Task<string> GetToolbar()
		{
			try {
				var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<ProjectBrowserViewModel>();
				await viewModel.WaitForCurrentRefreshAsync();
				var view = (ProjectBrowserView)viewModel.Content;
				return JsonSerializer.Serialize(new {
					success = true,
					title = viewModel.Title,
					folderView = viewModel.IsFolderView,
					switchViewsVisible = view.switchViewsButton.Visibility == Visibility.Visible,
					switchViewsEnabled = viewModel.SwitchViewsCommand.CanExecute(view.switchViewsButton),
					showAllFilesVisible = view.showAllFilesButton.Visibility == Visibility.Visible,
					views = viewModel.GetViews().Select(entry => new {
						label = ProjectBrowserViewModel.ViewLabel(entry),
						solutionFile = entry.SolutionFile,
						current = entry.IsCurrent,
					}).ToArray(),
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.project-browser.switch-view", Description = "Choose the Switch Views entry with this label (a solution file name or 'Folder View'), as its menu item does")]
		public static async Task<string> SwitchView(string label)
		{
			try {
				var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<ProjectBrowserViewModel>();
				var entry = viewModel.GetViews().FirstOrDefault(candidate => ProjectBrowserViewModel.ViewLabel(candidate) == label);
				if (entry == null)
					return JsonSerializer.Serialize(new { success = false, error = "No view named '" + label + "'." });
				bool switched = viewModel.SwitchView(entry);
				await viewModel.WaitForCurrentRefreshAsync();
				return JsonSerializer.Serialize(new { success = switched, title = viewModel.Title, folderView = viewModel.IsFolderView });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.project-browser.context-menu", Description = "Build the real context menu of the first Project Browser node of the given kind (Solution, Project, Folder, File, Reference, PackageReference), optionally matching its name, and return every visible entry with its submenus and contributing .addin")]
		public static async Task<string> GetContextMenu(string kind, string? name = null)
		{
			try {
				if (!Enum.TryParse<ProjectBrowserNodeKind>(kind, true, out var nodeKind))
					return JsonSerializer.Serialize(new { success = false, error = "Unknown node kind '" + kind + "'." });

				var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<ProjectBrowserViewModel>();
				await viewModel.WaitForCurrentRefreshAsync();
				var node = FindNode(viewModel.RootNodes, n => n.Kind == nodeKind
					&& (string.IsNullOrEmpty(name) || string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)));
				if (node == null)
					return JsonSerializer.Serialize(new { success = false, error = "No " + kind + " node" + (string.IsNullOrEmpty(name) ? "" : " named '" + name + "'") + "." });

				viewModel.SelectedNode = node;
				var context = node.ToContext();
				var items = ContextMenuItems(viewModel, node, context);
				return JsonSerializer.Serialize(new {
					success = true,
					node = node.Name,
					path = context.ContextMenuPath,
					items = Describe(items)
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.project-browser.invoke-context-menu", Description = "Click a real Project Browser context-menu item by its add-in id (by its text on a node that an add-in shows, kind ReadOnlyNode) on the first node of the given kind (optionally matching its name). The click is dispatched after this action returns so modal commands can open their UI normally.")]
		public static async Task<string> InvokeContextMenu(string kind, string id, string? name = null)
		{
			try {
				if (!Enum.TryParse<ProjectBrowserNodeKind>(kind, true, out var nodeKind))
					return JsonSerializer.Serialize(new { started = false, error = "Unknown node kind '" + kind + "'." });
				var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<ProjectBrowserViewModel>();
				await viewModel.WaitForCurrentRefreshAsync();
				var node = FindNode(viewModel.RootNodes, n => n.Kind == nodeKind
					&& (string.IsNullOrEmpty(name) || string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)));
				if (node == null)
					return JsonSerializer.Serialize(new { started = false, error = "No matching " + kind + " node." });
				viewModel.SelectedNode = node;
				var context = node.ToContext();
				var items = ContextMenuItems(viewModel, node, context);
				var item = FindMenuItem(items, id);
				if (item == null)
					return JsonSerializer.Serialize(new { started = false, error = "No context-menu item '" + id + "'." });
				if (node.Source != null && item.IsEnabled) {
					// The menu of an add-in's node may listen to Click alone.
					Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item))));
					return JsonSerializer.Serialize(new { started = true, node = node.Name, id });
				}
				if (item.Command?.CanExecute(item.CommandParameter) != true)
					return JsonSerializer.Serialize(new { started = false, error = "Context-menu item '" + id + "' cannot execute." });
				// A detached MenuItem does not route Click through a live ContextMenu, so invoke
				// the exact ICommand that MenuItem.OnClick would invoke once the dispatcher has
				// returned. The command parameter remains the real ProjectBrowserNodeContext.
				Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => {
					try {
						item.Command.Execute(item.CommandParameter);
					} catch (Exception ex) {
						ICSharpCode.Core.LoggingService.Error("Context-menu command '" + id + "' failed.", ex);
					}
				}));
				return JsonSerializer.Serialize(new { started = true, node = node.Name, id });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { started = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.project-browser.select", Description = "Select the first Project Browser node of the given kind (Solution, Project, SolutionFolder, SolutionItem, Folder, File, ...), optionally matching its name, so a following od.menu.invoke acts on it; expand=true also expands it")]
		public static async Task<string> SelectNode(string kind, string? name = null, bool expand = false)
		{
			try {
				if (!Enum.TryParse<ProjectBrowserNodeKind>(kind, true, out var nodeKind))
					return JsonSerializer.Serialize(new { success = false, error = "Unknown node kind '" + kind + "'." });
				var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<ProjectBrowserViewModel>();
				await viewModel.WaitForCurrentRefreshAsync();
				var node = FindNode(viewModel.RootNodes, n => n.Kind == nodeKind
					&& (string.IsNullOrEmpty(name) || string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)));
				if (node == null)
					return JsonSerializer.Serialize(new { success = false, error = "No " + kind + " node" + (string.IsNullOrEmpty(name) ? "" : " named '" + name + "'") + "." });
				viewModel.SelectedNode = node;
				if (expand)
					node.IsExpanded = true;
				return JsonSerializer.Serialize(new { success = true, node = node.Name, kind = node.Kind.ToString() });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.project-browser.click", Description = "Do to the Projects pad's selection what pressing and releasing the left mouse button on the row of the first node of a kind and name does. modifiers: '', 'Control' or 'Shift'. Returns the selection")]
		public static async Task<string> ClickNode(string kind, string name, string? modifiers = null, bool release = true)
		{
			try {
				if (!Enum.TryParse<ProjectBrowserNodeKind>(kind, true, out var nodeKind))
					return JsonSerializer.Serialize(new { success = false, error = "Unknown node kind '" + kind + "'." });
				var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<ProjectBrowserViewModel>();
				await viewModel.WaitForCurrentRefreshAsync();
				var node = FindNode(viewModel.RootNodes, n => n.Kind == nodeKind && string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase));
				if (node == null || viewModel.Content is not ProjectBrowserView view)
					return JsonSerializer.Serialize(new { success = false, error = "No " + kind + " node named '" + name + "'." });
				var keys = string.IsNullOrEmpty(modifiers) ? System.Windows.Input.ModifierKeys.None : Enum.Parse<System.Windows.Input.ModifierKeys>(modifiers, true);
				if (!view.PressRow(node, keys)) {
					if (view.StickyTree.ContainerOf(node) == null)
						view.StickyTree.SelectAndBringIntoView(PathTo(viewModel.RootNodes, node));
					if (view.StickyTree.ContainerOf(node) is not { } row)
						return JsonSerializer.Serialize(new { success = false, error = "The row of '" + name + "' is not in view." });
					row.IsSelected = true;
				}
				if (release && keys == System.Windows.Input.ModifierKeys.None)
					view.ReleaseRow(node);
				return DescribeSelection(viewModel);
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.project-browser.double-click", Description = "Send the row in view of the first node of a kind and name the second press of a double click, as routed mouse events: the row, its tree item and the pad handle them as they do real ones, however slow the machine is")]
		public static async Task<string> DoubleClickNode(string kind, string name)
		{
			try {
				if (!Enum.TryParse<ProjectBrowserNodeKind>(kind, true, out var nodeKind))
					return JsonSerializer.Serialize(new { success = false, error = "Unknown node kind '" + kind + "'." });
				var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<ProjectBrowserViewModel>();
				await viewModel.WaitForCurrentRefreshAsync();
				var node = FindNode(viewModel.RootNodes, n => n.Kind == nodeKind && string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase));
				if (node == null || viewModel.Content is not ProjectBrowserView view || view.StickyTree.ContainerOf(node) is not { } row
					|| Descendants(row).OfType<System.Windows.Controls.TextBlock>().FirstOrDefault(text => text.DataContext == node) is not { } label)
					return JsonSerializer.Serialize(new { success = false, error = "No row of a " + kind + " node named '" + name + "' in view." });
				row.IsSelected = true; // the first press
				bool handled = Raise(System.Windows.Input.Mouse.PreviewMouseDownEvent, false);
				Raise(System.Windows.Input.Mouse.MouseDownEvent, handled);
				return DescribeSelection(viewModel);

				bool Raise(System.Windows.RoutedEvent routedEvent, bool alreadyHandled)
				{
					var press = new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left) { RoutedEvent = routedEvent, Handled = alreadyHandled };
					typeof(System.Windows.Input.MouseButtonEventArgs).GetProperty(nameof(press.ClickCount))!.SetValue(press, 2);
					label.RaiseEvent(press);
					return press.Handled;
				}
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.project-browser.selection", Description = "The nodes selected in the Projects pad from top to bottom, the current one among them, which rows in view are drawn as selected, and where on the screen a row in view can be clicked")]
		public static async Task<string> GetSelection()
		{
			try {
				var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<ProjectBrowserViewModel>();
				await viewModel.WaitForCurrentRefreshAsync();
				return DescribeSelection(viewModel);
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		static List<ProjectBrowserNodeModel> PathTo(IEnumerable<ProjectBrowserNodeModel> nodes, ProjectBrowserNodeModel node)
		{
			foreach (var candidate in nodes) {
				if (candidate == node)
					return new List<ProjectBrowserNodeModel> { node };
				if (PathTo(candidate.Children, node) is { Count: > 0 } path) {
					path.Insert(0, candidate);
					return path;
				}
			}
			return new List<ProjectBrowserNodeModel>();
		}

		static string DescribeSelection(ProjectBrowserViewModel viewModel)
		{
			var view = (ProjectBrowserView)viewModel.Content;
			var rows = Descendants(view.StickyTree.Tree).OfType<TreeViewItem>().Where(row => row.IsVisible).ToArray();
			return JsonSerializer.Serialize(new {
				success = true,
				current = viewModel.SelectedNode?.Name,
				nodes = viewModel.SelectedNodes.Select(node => node.Name).ToArray(),
				treeSelects = (view.StickyTree.Tree.SelectedItem as ProjectBrowserNodeModel)?.Name,
				highlighted = rows.Where(row => row.Background is SolidColorBrush { Color.A: > 0 })
					.Select(row => (row.DataContext as ProjectBrowserNodeModel)?.Name).ToArray(),
				rows = rows.Where(row => row.Template?.FindName("PART_Header", row) is FrameworkElement { IsVisible: true }).Select(row => {
					var header = (FrameworkElement)row.Template.FindName("PART_Header", row);
					var point = header.PointToScreen(new Point(Math.Min(30, header.ActualWidth / 2), header.ActualHeight / 2));
					return new { name = (row.DataContext as ProjectBrowserNodeModel)?.Name, x = point.X, y = point.Y };
				}).ToArray(),
			});
		}

		[DevFlowAction("od.project-browser.right-click", Description = "Do what a right click on the row of the first node of a kind and name does: select it unless it is selected already, and build the menu. With an id, the add-in id of an entry (its text on nodes that an add-in shows), that entry is run")]
		public static async Task<string> RightClickNode(string kind, string name, string? id = null)
		{
			try {
				if (!Enum.TryParse<ProjectBrowserNodeKind>(kind, true, out var nodeKind))
					return JsonSerializer.Serialize(new { success = false, error = "Unknown node kind '" + kind + "'." });
				var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<ProjectBrowserViewModel>();
				await viewModel.WaitForCurrentRefreshAsync();
				var node = FindNode(viewModel.RootNodes, n => n.Kind == nodeKind && string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase));
				if (node == null || viewModel.Content is not ProjectBrowserView view)
					return JsonSerializer.Serialize(new { success = false, error = "No " + kind + " node named '" + name + "'." });
				var menu = view.CreateMenuOfRow(node);
				var selected = viewModel.SelectedNodes;
				var several = ProjectBrowserViewModel.ToContext(selected);
				bool ofAddIn = selected.All(n => n.Source != null);
				var items = menu == null ? Array.Empty<object>()
					: ofAddIn ? menu.Items
					: selected.Count < 2 ? ContextMenuItems(viewModel, node, node.ToContext())
					: ICSharpCode.Core.Presentation.MenuService.CreateMenuItems(null, several, several.ContextMenuPath, "ContextMenu");
				if (!string.IsNullOrEmpty(id)) {
					var item = FindMenuItem(items, id);
					if (item == null || item.Visibility != Visibility.Visible || !(ofAddIn ? item.IsEnabled : item.Command?.CanExecute(item.CommandParameter) == true))
						return JsonSerializer.Serialize(new { success = false, error = "No context-menu item '" + id + "' that can run." });
					// A command may show a dialog: answer before it runs. The menu of an add-in's node may listen to Click alone.
					_ = Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => {
						if (ofAddIn)
							item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
						else
							item.Command.Execute(item.CommandParameter);
					}));
				}
				return JsonSerializer.Serialize(new { success = true, nodes = selected.Select(n => n.Name).ToArray(), items = Describe(items) });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.project-browser.open-add-reference-dialog", Description = "Open the Add Reference dialog for a named Project Browser project")]
		public static async Task<string> OpenAddReferenceDialog(string projectName)
		{
			try {
				var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<ProjectBrowserViewModel>();
				await viewModel.WaitForCurrentRefreshAsync();
				var node = FindNode(viewModel.RootNodes, candidate => candidate.Kind == ProjectBrowserNodeKind.Project
					&& string.Equals(candidate.Name, projectName, StringComparison.OrdinalIgnoreCase));
				if (node == null)
					return JsonSerializer.Serialize(new { started = false, error = "No Project node named '" + projectName + "'." });
				viewModel.SelectedNode = node;
				var context = node.ToContext();
				var controller = ServiceSingleton.GetRequiredService<IProjectBrowserController>();
				// A modal ShowDialog can run synchronously. Return before entering its nested loop so
				// subsequent DevFlow actions can drive or close the dialog.
				Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Background,
					new Action(() => controller.AddReference(context)));
				return JsonSerializer.Serialize(new { started = true, projectName = node.Name });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { started = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.project-browser.set-startup-project", Description = "Make a solution project the startup project through the Project Browser controller command - the same path the Set as Startup Project context-menu entry takes (its command class is internal and not parameterless, so od.menu.invoke cannot instantiate it)")]
		public static async Task<string> SetStartupProject(string name)
		{
			try {
				var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<ProjectBrowserViewModel>();
				await viewModel.WaitForCurrentRefreshAsync();
				var node = FindNode(viewModel.RootNodes, n => n.Kind == ProjectBrowserNodeKind.Project
					&& string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase));
				if (node == null)
					return JsonSerializer.Serialize(new { success = false, error = "No Project node named '" + name + "'." });
				viewModel.SelectedNode = node;
				ServiceSingleton.GetRequiredService<IProjectBrowserController>().SetStartupProject(node.ToContext());
				var startup = SD.ProjectService.CurrentSolution?.StartupProject?.Name;
				return JsonSerializer.Serialize(new {
					success = string.Equals(startup, name, StringComparison.OrdinalIgnoreCase),
					startupProject = startup
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.solution.set-startup-projects", Description = "Configure multiple startup projects, the same ISolution.SetStartupEntries call the Configure Startup Projects dialog makes. spec: 'Name=Start;Other=StartWithoutDebugging' (projects not named get None)")]
		public static string SetStartupProjects(string spec)
		{
			try {
				var solution = SD.ProjectService.CurrentSolution;
				if (solution == null)
					return JsonSerializer.Serialize(new { success = false, error = "No solution is open." });
				var actions = new Dictionary<string, StartupAction>(StringComparer.OrdinalIgnoreCase);
				foreach (var pair in spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
					var parts = pair.Split('=', 2, StringSplitOptions.TrimEntries);
					if (parts.Length != 2 || !Enum.TryParse<StartupAction>(parts[1], true, out var action))
						return JsonSerializer.Serialize(new { success = false, error = "Bad entry '" + pair + "'." });
					if (!solution.Projects.Any(p => string.Equals(p.Name, parts[0], StringComparison.OrdinalIgnoreCase)))
						return JsonSerializer.Serialize(new { success = false, error = "No project named '" + parts[0] + "'." });
					actions[parts[0]] = action;
				}
				solution.SetStartupEntries(solution.Projects.Select(p =>
					new StartupEntry(p, actions.TryGetValue(p.Name, out var a) ? a : StartupAction.None)));
				return JsonSerializer.Serialize(new {
					success = solution.HasMultipleStartupProjects,
					entries = solution.StartupEntries.Select(e => e.Project.Name + "=" + e.Action).ToArray()
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.project-browser.open-terminal", Description = "Run the Project Browser's Open in Terminal command on the first node of the given kind (optionally matching its name) through the controller, with that node as the command's context - the path the context-menu entry takes (its command class is internal and needs the owner node a menu supplies). Opens the integrated Terminal pad when the Terminal add-in is loaded")]
		public static async Task<string> OpenTerminal(string kind, string? name = null)
		{
			try {
				if (!Enum.TryParse<ProjectBrowserNodeKind>(kind, true, out var nodeKind))
					return JsonSerializer.Serialize(new { success = false, error = "Unknown node kind '" + kind + "'." });
				var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<ProjectBrowserViewModel>();
				await viewModel.WaitForCurrentRefreshAsync();
				var node = FindNode(viewModel.RootNodes, n => n.Kind == nodeKind
					&& (string.IsNullOrEmpty(name) || string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)));
				if (node == null)
					return JsonSerializer.Serialize(new { success = false, error = "No " + kind + " node" + (string.IsNullOrEmpty(name) ? "" : " named '" + name + "'") + "." });
				viewModel.SelectedNode = node;
				ServiceSingleton.GetRequiredService<IProjectBrowserController>().OpenTerminal(node.ToContext());
				return JsonSerializer.Serialize(new { success = true, node = node.Name, kind = node.Kind.ToString() });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.project-browser.preview-selected", Description = "Do what a plain click on the selected Project Browser node does after selecting it (ProjectBrowserViewModel.PreviewSelected): show a file in the preview tab; previewed=false when the node is not a file or the option is off")]
		public static string PreviewSelectedNode()
		{
			try {
				var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<ProjectBrowserViewModel>();
				return JsonSerializer.Serialize(new { success = true, previewed = viewModel.PreviewSelected(), node = viewModel.SelectedNode?.Name });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.project-browser.open-selected", Description = "Activate the selected Project Browser node as a double-click does and report any project options view")]
		public static string OpenSelectedNode()
		{
			var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<ProjectBrowserViewModel>();
			viewModel.OpenSelected();
			var options = SD.Workbench.ViewContentCollection.OfType<ProjectOptionsView>()
				.FirstOrDefault(view => view.Project?.FileName == SD.ProjectService.CurrentProject?.FileName);
			return JsonSerializer.Serialize(new {
				projectOptionsOpen = options != null,
				projectName = options?.Project?.Name,
				tabs = (options?.Control as ICSharpCode.SharpDevelop.Gui.TabbedOptions)?.Items
					.OfType<TabItem>().Select(tab => tab.Header?.ToString()).ToArray() ?? Array.Empty<string>(),
				activeView = SD.Workbench.ActiveViewContent?.GetType().Name
			});
		}

		[DevFlowAction("od.project-browser.open-project-options", Description = "Select a Project Browser project and open its Project Options through the browser command, then report the opened options view")]
		public static async Task<string> OpenProjectOptions(string? projectName = null)
		{
			try {
				var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<ProjectBrowserViewModel>();
				await viewModel.WaitForCurrentRefreshAsync();
				var node = FindNode(viewModel.RootNodes, candidate => candidate.Kind == ProjectBrowserNodeKind.Project
					&& (string.IsNullOrEmpty(projectName) || string.Equals(candidate.Name, projectName, StringComparison.OrdinalIgnoreCase)));
				if (node == null)
					return JsonSerializer.Serialize(new { success = false, error = "No matching project node." });

				viewModel.SelectedNode = node;
				// Exercise Project Browser's real public command path instead of invoking the
				// option service directly. It resolves the selected node back to the solution model.
				viewModel.ShowProperties();
				await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
				var options = SD.Workbench.ViewContentCollection.OfType<ProjectOptionsView>()
					.FirstOrDefault(view => string.Equals(view.Project?.Name, node.Name, StringComparison.OrdinalIgnoreCase));
				return JsonSerializer.Serialize(new {
					success = options != null,
					projectOptionsOpen = options != null,
					projectName = options?.Project?.Name,
					error = options == null ? "Project Options did not open." : null
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.project-options.configure-debug-host", Description = "Configure the active project's Debug options through its options panel and save the project")]
		public static async Task<string> ConfigureDebugHost(string program, string workingDirectory, string? arguments = null)
		{
			var project = SD.ProjectService.CurrentProject;
			var options = SD.Workbench.ViewContentCollection.OfType<ProjectOptionsView>()
				.FirstOrDefault(view => view.Project == project);
			if (options?.Control is not ICSharpCode.SharpDevelop.Gui.TabbedOptions tabs)
				return JsonSerializer.Serialize(new { success = false, error = "Project Options is not open for the selected project." });
			var debugTab = tabs.Items.OfType<TabItem>().FirstOrDefault(tab =>
				tab.Header?.ToString()?.Contains("Debug", StringComparison.OrdinalIgnoreCase) == true);
			if (debugTab == null)
				return JsonSerializer.Serialize(new { success = false, error = "Debug options tab is unavailable." });
			tabs.SelectedItem = debugTab;
			await Application.Current.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
			var panel = tabs.OptionPanels.OfType<DebugOptions>().FirstOrDefault();
			if (panel == null)
				return JsonSerializer.Serialize(new { success = false, error = "Debug options panel did not load." });
			panel.StartAction.Value = ICSharpCode.SharpDevelop.Project.StartAction.Program;
			panel.StartProgram.Value = program;
			panel.StartWorkingDirectory.Value = workingDirectory;
			if (arguments != null)
				panel.StartArguments.Value = arguments;
			options.Save();
			return JsonSerializer.Serialize(new {
				success = true,
				project = project.Name,
				libraryHintVisible = (panel.FindName("ClassLibraryHint") as TextBlock)?.Visibility == Visibility.Visible,
				startAction = panel.StartAction.Value.ToString(),
				startProgram = panel.StartProgram.Value,
				workingDirectory = panel.StartWorkingDirectory.Value,
				startable = project.IsStartable,
				startupProject = project.ParentSolution.StartupProject?.Name,
				hotReloadSupported = ICSharpCode.SharpDevelop.Project.HotReload.HotReloadService.IsSupported(project, withDebugger: true)
			});
		}

		[DevFlowAction("od.project-options.exercise-page", Description = "Exercise one project options page through its loaded panel, optionally save a representative setting (or, on a page drawn from an MSBuild rule, the named property), and report the value")]
		public static async Task<string> ExercisePage(string page, string? value = null, string? property = null)
		{
			try {
				var project = SD.ProjectService.CurrentProject;
				var options = SD.Workbench.ViewContentCollection.OfType<ProjectOptionsView>()
					.FirstOrDefault(view => view.Project == project);
				if (options?.Control is not ICSharpCode.SharpDevelop.Gui.TabbedOptions tabs)
					return JsonSerializer.Serialize(new { success = false, error = "Project Options is not open." });
				var tab = tabs.Items.OfType<TabItem>().FirstOrDefault(item =>
					item.Header?.ToString()?.Contains(page, StringComparison.OrdinalIgnoreCase) == true);
				if (tab == null)
					return JsonSerializer.Serialize(new { success = false, error = "Page not found: " + page });
				tabs.SelectedItem = tab;
				await Application.Current.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
				var panel = tabs.OptionPanels.FirstOrDefault(item => ReferenceEquals(item.Control, tab.Content));
				if (panel == null)
					return JsonSerializer.Serialize(new { success = false, error = "Page did not load: " + page });
				string? actual;
				switch (panel) {
					case ApplicationSettings application:
						if (value != null) application.AssemblyName.Value = value;
						actual = application.AssemblyName.Value;
						break;
					case ReferencePaths references:
						var editor = references.FindName("editor") as ICSharpCode.SharpDevelop.Gui.StringListEditor;
						if (editor == null) throw new InvalidOperationException("Reference path editor is missing.");
						if (value != null) editor.LoadList(new[] { value });
						actual = string.Join(";", editor.GetList());
						break;
					case Signing signing:
						if (value != null) signing.SignAssembly.Value = bool.Parse(value);
						actual = signing.SignAssembly.Value.ToString();
						break;
					case BuildEvents eventsPanel:
						if (value != null) eventsPanel.PreBuildEvent.Value = value;
						actual = eventsPanel.PreBuildEvent.Value;
						break;
					case ProjectCustomToolOptionsPanel custom:
						if (value != null) custom.FileNames = value;
						actual = custom.FileNames;
						break;
					case ICSharpCode.SharpDevelop.Gui.OptionPanels.RuleOptionPanel rule when !string.IsNullOrEmpty(property):
						if (value != null) rule.SetValue(property, value);
						actual = rule.GetValue(property);
						break;
					default:
						return JsonSerializer.Serialize(new { success = false, error = "Unsupported page: " + panel.GetType().Name });
				}
				if (value != null) options.Save();
				return JsonSerializer.Serialize(new { success = true, page = tab.Header?.ToString(), panel = panel.GetType().Name, value = actual });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.project-browser.solution-tree", Description = "The solution level of the Project Browser tree - solution folders, projects and solution items, nested as shown - without the contents of each project")]
		public static async Task<string> GetSolutionTree()
		{
			try {
				var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<ProjectBrowserViewModel>();
				await viewModel.WaitForCurrentRefreshAsync();
				return JsonSerializer.Serialize(new { success = true, roots = viewModel.RootNodes.Select(DescribeSolutionLevel).ToArray() });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		static object DescribeSolutionLevel(ProjectBrowserNodeModel node) => new {
			name = node.Name,
			kind = node.Kind.ToString(),
			children = node.Kind is ProjectBrowserNodeKind.Solution or ProjectBrowserNodeKind.SolutionFolder
				? node.Children.Select(DescribeSolutionLevel).ToArray()
				: Array.Empty<object>()
		};

		static ProjectBrowserNodeModel? FindNode(IEnumerable<ProjectBrowserNodeModel> nodes, Func<ProjectBrowserNodeModel, bool> predicate)
		{
			foreach (var node in nodes) {
				if (predicate(node))
					return node;
				var match = FindNode(node.Children, predicate);
				if (match != null)
					return match;
			}
			return null;
		}

		static IEnumerable ContextMenuItems(ProjectBrowserViewModel viewModel, ProjectBrowserNodeModel node, ProjectBrowserNodeContext context)
			=> node.Source == null
				? ICSharpCode.Core.Presentation.MenuService.CreateMenuItems(null, context, context.ContextMenuPath, "ContextMenu")
				: viewModel.CreateContextMenu(node)?.Items ?? (IEnumerable)Array.Empty<object>();

		static List<object> Describe(IEnumerable items)
		{
			var result = new List<object>();
			foreach (var entry in items.OfType<Control>()) {
				if (entry.Visibility != Visibility.Visible)
					continue;
				if (entry is Separator) {
					result.Add(new { separator = true });
					continue;
				}
				if (entry is not MenuItem item)
					continue;
				var codon = FindCodon(item);
				List<object>? children = null;
				if (item.Items.Count > 0) {
					// Submenus are filled lazily when WPF raises SubmenuOpened (MenuService.CreateMenuItemFromDescriptor).
					item.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, item));
					children = Describe(item.Items);
				}
				result.Add(new {
					label = item.Header?.ToString(),
					id = codon?.Id,
					addin = codon?.AddIn?.FileName is string file ? Path.GetFileName(file) : null,
					@class = codon != null && codon.Properties.Contains("class") ? codon.Properties["class"] : null,
					enabled = item.IsEnabled,
					children
				});
			}
			return result;
		}

		static MenuItem? FindMenuItem(IEnumerable items, string id)
		{
			foreach (var item in items.OfType<MenuItem>()) {
				if (string.Equals(FindCodon(item)?.Id ?? item.Header?.ToString(), id, StringComparison.OrdinalIgnoreCase))
					return item;
				if (item.Items.Count > 0) {
					item.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, item));
					var child = FindMenuItem(item.Items, id);
					if (child != null)
						return child;
				}
			}
			return null;
		}

		static Codon? FindCodon(object item)
		{
			for (var type = item.GetType(); type != null; type = type.BaseType) {
				var field = type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
					.FirstOrDefault(f => typeof(Codon).IsAssignableFrom(f.FieldType));
				if (field != null)
					return field.GetValue(item) as Codon;
			}
			return null;
		}
	}
}
