// Copyright (c) AlphaSierraPapa for the SharpDevelop Team (for details please see \doc\copyright.txt)
// This code is distributed under the GNU LGPL (for details please see \doc\license.txt)

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Extensibility;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;
using Microsoft.VisualStudio.Threading;

namespace ICSharpCode.SharpDevelop.DevFlow
{
	[DevFlowUIThread]
	public static class ExtensibilityDevFlowActions
	{
		[DevFlowAction("od.menu.invoke-path", Description = "Run the MenuItem with this id under this AddInTree path through the menu's own command creation (CommandWrapper, including the OpenDevelop.Extensibility hook). An extension command is awaited to completion with JoinableTaskFactory.Run; a legacy command is executed. Returns the kind and type of the command that ran, or ran=false with the failed condition action (Disable, Exclude) when the codon's conditions fail. owner: see od.menu.describe-path")]
		public static string InvokeMenuItem(string path, string id, string owner = "")
		{
			try {
				object caller = MenuOwner(owner);
				Codon codon = SD.AddInTree.GetTreeNode(path, throwOnNotFound: false)?.Codons.FirstOrDefault(c => c.Id == id);
				if (codon == null)
					return JsonSerializer.Serialize(new { success = false, error = "No codon '" + id + "' under " + path });
				// The codon's own conditions (for an extension command, its generated EnabledWhen/VisibleWhen) decide as
				// they do for the menu: a failed condition means the item is disabled or hidden, and nothing runs.
				ConditionFailedAction failed = Condition.GetFailedAction(codon.Conditions, caller);
				if (failed != ConditionFailedAction.Nothing)
					return JsonSerializer.Serialize(new { success = true, ran = false, failedAction = failed.ToString() });
				System.Windows.Input.ICommand command = CommandWrapper.CreateLazyCommand(codon, codon.Conditions);
				if (CommandWrapper.Unwrap(command) is ExtensionCommandAdapter adapter) {
					SD.JoinableTaskFactory.Run(() => adapter.ExecuteAsync(caller));
					return JsonSerializer.Serialize(new { success = true, ran = true, kind = "extension", type = adapter.CommandType.FullName, hosting = adapter.IsOutOfProcess ? "out-of-process" : "in-process" });
				}
				command.Execute(caller);
				return JsonSerializer.Serialize(new { success = true, ran = true, kind = "legacy", type = CommandWrapper.Unwrap(command)?.GetType().FullName });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		/// <summary>The object a menu is opened for: a file's path names its document window, as for its tab's context menu; empty is none.</summary>
		static object MenuOwner(string owner) => string.IsNullOrEmpty(owner) ? null
			: SD.Workbench.WorkbenchWindowCollection.FirstOrDefault(w => w.ActiveViewContent?.PrimaryFileName == FileName.Create(owner))
				?? throw new ArgumentException("No document window shows " + owner);

		[DevFlowAction("od.menu.start-path", Description = "Start the MenuItem with this id under this AddInTree path like od.menu.invoke-path, but return as soon as an extension command is started instead of waiting for it, for commands that show a modal dialog")]
		public static string StartMenuItem(string path, string id)
		{
			try {
				Codon codon = SD.AddInTree.GetTreeNode(path, throwOnNotFound: false)?.Codons.FirstOrDefault(c => c.Id == id);
				if (codon == null)
					return JsonSerializer.Serialize(new { success = false, error = "No codon '" + id + "' under " + path });
				ConditionFailedAction failed = Condition.GetFailedAction(codon.Conditions, null);
				if (failed != ConditionFailedAction.Nothing)
					return JsonSerializer.Serialize(new { success = true, started = false, failedAction = failed.ToString() });
				if (CommandWrapper.Unwrap(CommandWrapper.CreateLazyCommand(codon, codon.Conditions)) is not ExtensionCommandAdapter adapter)
					return JsonSerializer.Serialize(new { success = false, error = id + " is not an extension command." });
				_ = adapter.ExecuteAsync();
				return JsonSerializer.Serialize(new { success = true, started = true });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		// One built menu entry: its shown text, state and, for a submenu, its items. Separators read as "-".
		static object DescribeMenuEntry(object item) => item switch {
			System.Windows.Controls.Separator => new { header = "-", enabled = false, visible = true, isChecked = false, items = (object[])null },
			System.Windows.Controls.MenuItem menuItem => new {
				header = menuItem.Header?.ToString(),
				enabled = menuItem.IsEnabled && (menuItem.Command == null || menuItem.Command.CanExecute(menuItem.CommandParameter)),
				visible = menuItem.Visibility == System.Windows.Visibility.Visible,
				isChecked = menuItem.IsChecked,
				shortcut = string.IsNullOrEmpty(menuItem.InputGestureText) ? null : menuItem.InputGestureText,
				items = menuItem.Items.Count == 0 ? null : menuItem.Items.Cast<object>().Select(DescribeMenuEntry).ToArray(),
			},
			_ => new { header = item?.ToString(), enabled = false, visible = true, isChecked = false, items = (object[])null },
		};

		[DevFlowAction("od.editor.extension-tags", Description = "List the text markers extension taggers (TextViewTaggerProvider) placed in the active editor: provider, offset, length, marker types and tooltip")]
		public static string ExtensionTags()
		{
			try {
				var editor = SD.GetActiveViewContentService<ICSharpCode.SharpDevelop.Editor.ITextEditor>();
				var markers = (editor?.Document as IServiceProvider)?.GetService(typeof(ICSharpCode.SharpDevelop.Editor.ITextMarkerService)) as ICSharpCode.SharpDevelop.Editor.ITextMarkerService;
				if (markers == null)
					return JsonSerializer.Serialize(new { success = false, error = "No active text editor with text markers" });
				var tags = markers.TextMarkers.Where(m => m.Tag is ExtensionTextViewTagger)
					.Select(m => new {
						provider = ((ExtensionTextViewTagger)m.Tag).ProviderType.FullName,
						offset = m.StartOffset,
						length = m.Length,
						markerTypes = m.MarkerTypes.ToString(),
						toolTip = m.ToolTip as string,
					}).ToArray();
				return JsonSerializer.Serialize(new { success = true, file = editor.FileName?.ToString(), tags });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.menu.click-built-item", Description = "Build the items of this AddInTree path with its builders expanded (dynamic command anchors among them) and click the enabled item with this header (its text as shown, access keys removed). Returns clicked=false with the item's state when it is disabled; an extension command starts in the background")]
		public static string ClickBuiltMenuItem(string path, string header)
		{
			try {
				var items = MenuService.ExpandBuilders(MenuService.CreateMenuItems(SD.Workbench.MainWindow, SD.Workbench, path, activationMethod: "MainMenu"))
					.OfType<System.Windows.Controls.MenuItem>()
					.Where(i => (i.Header?.ToString() ?? "").Replace("__", "\0").Replace("_", "").Replace("\0", "_") == header)
					.ToArray();
				if (items.Length != 1)
					return JsonSerializer.Serialize(new { success = false, error = items.Length + " items named '" + header + "' under " + path });
				var item = items[0];
				if (!item.IsEnabled)
					return JsonSerializer.Serialize(new { success = true, clicked = false, enabled = false, isChecked = item.IsChecked });
				item.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent, item));
				return JsonSerializer.Serialize(new { success = true, clicked = true, enabled = true, isChecked = item.IsChecked });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.menu.describe-path", Description = "Build the menu items of this AddInTree path as the main menu does (MenuService with the workbench as owner), update their status and return each one's header, enabled, visible and checked state and shortcut, recursively into submenus; a separator reads as \"-\". owner: the path of an open file shows the menu for its document window, as its tab does; empty for the workbench")]
		public static string DescribeMenuPath(string path, string owner = "")
		{
			try {
				var menu = new System.Windows.Controls.Menu();
				// The path's own builders (dynamic command anchors among them) expand as opening its menu does.
				foreach (object item in MenuService.ExpandBuilders(MenuService.CreateMenuItems(SD.Workbench.MainWindow, MenuOwner(owner) ?? SD.Workbench, path, activationMethod: "MainMenu")))
					menu.Items.Add(item);
				// Submenus fill when opened; build them now, then evaluate the conditions as opening the menu does.
				MenuService.ExpandSubmenus(menu);
				UpdateStatusDeep(menu.Items);
				return JsonSerializer.Serialize(new { success = true, items = menu.Items.Cast<object>().Select(DescribeMenuEntry).ToArray() });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		static void UpdateStatusDeep(System.Collections.IEnumerable items)
		{
			MenuService.UpdateStatus(items);
			foreach (var item in items.OfType<System.Windows.Controls.MenuItem>())
				UpdateStatusDeep(item.Items);
		}

		static System.Windows.Controls.ToolBar PadToolBar(string padClass)
		{
			PadDescriptor descriptor = SD.Workbench.GetPad(padClass) ?? throw new ArgumentException("No pad " + padClass);
			var root = descriptor.PadContent?.Control as System.Windows.DependencyObject ?? throw new InvalidOperationException(padClass + " has no WPF content.");
			return FindLogical<System.Windows.Controls.ToolBar>(root) ?? throw new ArgumentException(padClass + " has no toolbar.");
		}

		static T FindLogical<T>(System.Windows.DependencyObject node) where T : class
		{
			if (node is T found)
				return found;
			foreach (object child in System.Windows.LogicalTreeHelper.GetChildren(node))
				if (child is System.Windows.DependencyObject d && FindLogical<T>(d) is T match)
					return match;
			return null;
		}

		// A drop-down's menu builds its items, their text and state when it opens: raise Opened as opening it does, without
		// showing the popup.
		static System.Windows.Controls.ContextMenu OpenedMenu(DropDownButton drop) => OpenedMenu(drop.DropDownMenu);

		static System.Windows.Controls.ContextMenu OpenedMenu(System.Windows.Controls.ContextMenu menu)
		{
			if (menu == null)
				return null;
			menu.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.ContextMenu.OpenedEvent, menu));
			MenuService.UpdateText(menu.Items);
			UpdateStatusDeep(menu.Items);
			return menu;
		}

		static DropDownButton PadDropDown(string padClass, string toolTip)
			=> PadToolBar(padClass).Items.OfType<DropDownButton>().FirstOrDefault(b => b.ToolTip?.ToString() == toolTip)
				?? throw new ArgumentException("No drop-down button '" + toolTip + "' on " + padClass);

		static bool IsVisible(object item) => item is not System.Windows.UIElement { Visibility: not System.Windows.Visibility.Visible };

		static object[] DescribeToolBarItems(System.Windows.Controls.ToolBar toolBar)
		{
			ToolBarService.UpdateStatus(toolBar.Items);
			foreach (var drop in toolBar.Items.OfType<DropDownButton>())
				OpenedMenu(drop);
			return toolBar.Items.Cast<object>().Select(item => item switch {
				System.Windows.Controls.Separator => new { kind = "Separator", toolTip = (string)null, enabled = false, isChecked = false, visible = IsVisible(item), items = (object[])null },
				DropDownButton drop => new { kind = "DropDown", toolTip = drop.ToolTip?.ToString(), enabled = drop.IsEnabled, isChecked = false, visible = IsVisible(item),
					items = drop.DropDownMenu?.Items.Cast<object>().Select(DescribeMenuEntry).ToArray() },
				SplitButton split => new { kind = "SplitButton", toolTip = split.ToolTip?.ToString(), enabled = split.IsEnabled, isChecked = false, visible = IsVisible(item),
					items = OpenedMenu(split.DropDownMenu)?.Items.Cast<object>().Select(DescribeMenuEntry).ToArray() },
				System.Windows.Controls.Primitives.ToggleButton toggle => new { kind = "CheckBox", toolTip = toggle.ToolTip?.ToString(), enabled = toggle.IsEnabled, isChecked = toggle.IsChecked == true, visible = IsVisible(item), items = (object[])null },
				System.Windows.Controls.Primitives.ButtonBase button => new { kind = "Button", toolTip = button.ToolTip?.ToString(), enabled = button.IsEnabled, isChecked = false, visible = IsVisible(item), items = (object[])null },
				_ => new { kind = item.GetType().Name, toolTip = (string)null, enabled = false, isChecked = false, visible = IsVisible(item), items = (object[])null },
			}).ToArray();
		}

		[DevFlowAction("od.toolbar.describe-path", Description = "Build the toolbar of this AddInTree path (a main window strip such as /SharpDevelop/Workbench/ToolBar/Standard) and describe its items as od.pad-toolbar.describe does")]
		public static string DescribeToolBar(string path)
		{
			try {
				return JsonSerializer.Serialize(new { success = true, items = DescribeToolBarItems(ToolBarService.CreateToolBar(null, null, path)) });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.pad-toolbar.describe", Description = "The toolbar of the pad with this class (its content's first ToolBar, the pad created if needed): each item's kind (Button, CheckBox, DropDown, Separator), tooltip, enabled and checked state; a drop-down button's menu items are described as od.menu.describe-path does")]
		public static string DescribePadToolBar(string padClass)
		{
			try {
				var toolBar = PadToolBar(padClass);
				var items = DescribeToolBarItems(toolBar);
				var pad = SD.Workbench.GetPad(padClass)?.PadContent as ICSharpCode.SharpDevelop.Extensibility.ExtensionToolWindowPad;
				return JsonSerializer.Serialize(new { success = true, items, edge = pad?.ToolBarEdge.ToString(), orientation = toolBar.Orientation.ToString() });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.pad-toolbar.click", Description = "Click the button or check box with this tooltip on a pad's toolbar (see od.pad-toolbar.describe) as a mouse click would, with the pad as its command's owner; an extension command runs in the background, so poll for its effect")]
		public static string ClickPadToolBarButton(string padClass, string toolTip)
		{
			try {
				var button = PadToolBar(padClass).Items.OfType<System.Windows.Controls.Primitives.ButtonBase>().FirstOrDefault(b => b.ToolTip?.ToString() == toolTip)
					?? throw new ArgumentException("No button '" + toolTip + "' on " + padClass);
				typeof(System.Windows.Controls.Primitives.ButtonBase).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(button, null);
				return JsonSerializer.Serialize(new { success = true });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.pad-toolbar.click-drop-down-item", Description = "Click the item with this header in the menu of the drop-down button with this tooltip on a pad's toolbar (see od.pad-toolbar.describe), as a click would: its command runs with the item's parameter. Returns the checked state of its command afterwards (the item shows it once commands are requeried)")]
		public static string ClickPadDropDownItem(string padClass, string toolTip, string header)
		{
			try {
				var menu = OpenedMenu(PadDropDown(padClass, toolTip)) ?? throw new InvalidOperationException("The drop-down button has no menu.");
				var item = menu.Items.OfType<System.Windows.Controls.MenuItem>().FirstOrDefault(i => i.Header?.ToString() == header)
					?? throw new ArgumentException("No item '" + header + "' in the drop-down menu.");
				if (item.Command == null || !item.Command.CanExecute(item.CommandParameter))
					return JsonSerializer.Serialize(new { success = true, executed = false, isChecked = item.IsChecked });
				item.Command.Execute(item.CommandParameter);
				// A real click is input, which makes WPF requery the commands; that is when the item shows the new state.
				System.Windows.Input.CommandManager.InvalidateRequerySuggested();
#pragma warning disable OD0001 // The IDE's own AddIn tree: the generated manifests are read through it.
				bool? commandChecked = (CommandWrapper.Unwrap(item.Command) as ICheckableMenuCommand)?.IsChecked(item.CommandParameter);
#pragma warning restore OD0001
				return JsonSerializer.Serialize(new { success = true, executed = true, isChecked = commandChecked ?? item.IsChecked });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		// Builds the Tools > Options page with this id from the AddInTree, as the options dialog does, and loads it.
		static async Task<ExtensionSettingsPanel> LoadSettingsPage(string panelId)
		{
			var descriptors = SD.AddInTree.BuildItems<IOptionPanelDescriptor>("/SharpDevelop/Dialogs/OptionsDialog", null, false);
			IOptionPanelDescriptor descriptor = FindOptionsPage(descriptors, panelId)
				?? throw new ArgumentException("No options page " + panelId);
			var panel = descriptor.OptionPanel as ExtensionSettingsPanel
				?? throw new InvalidOperationException(panelId + " is not an extension settings page.");
			await panel.LoadOptionsAsync(CancellationToken.None);
			return panel;
		}

		static object PageValues(ExtensionSettingsPanel panel) => panel.Settings.ToDictionary(s => s.Id, s => panel.Editor(s.Id) switch {
			System.Windows.Controls.CheckBox box => box.IsChecked == true ? "True" : "False",
			System.Windows.Controls.TextBox text => text.Text,
			System.Windows.Controls.ComboBox combo => (combo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string,
			System.Windows.Controls.DataGrid { ItemsSource: System.Data.DataView rows } => JsonSerializer.Serialize(
				rows.Cast<System.Data.DataRowView>().Select(row => rows.Table.Columns.Cast<System.Data.DataColumn>().ToDictionary(c => c.ColumnName, c => row[c.ColumnName] is DBNull ? null : row[c.ColumnName]))),
			_ => null,
		});

		/// <summary>Replaces a table's rows, as the user would, by those of a JSON array of objects; a property left out keeps the new row's default.</summary>
		static void FillTable(System.Data.DataTable table, string json)
		{
			using JsonDocument rows = JsonDocument.Parse(json);
			table.Rows.Clear();
			foreach (JsonElement values in rows.RootElement.EnumerateArray()) {
				System.Data.DataRow row = table.NewRow();
				foreach (JsonProperty value in values.EnumerateObject())
					row[value.Name] = value.Value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.Value.GetBoolean() : value.Value.ToString();
				table.Rows.Add(row);
			}
		}

		static IOptionPanelDescriptor FindOptionsPage(IEnumerable<IOptionPanelDescriptor> descriptors, string panelId)
		{
			foreach (IOptionPanelDescriptor descriptor in descriptors) {
				if (descriptor.ID == panelId)
					return descriptor;
				IOptionPanelDescriptor child = FindOptionsPage(descriptor.ChildOptionPanelDescriptors ?? Enumerable.Empty<IOptionPanelDescriptor>(), panelId);
				if (child != null)
					return child;
			}
			return null;
		}

		[DevFlowAction("od.options.extension-options-page", Description = "Build the Tools > Options page with this id (an OpenDevelop.Extensibility OptionsPage, found at any depth) as the options dialog does, wait for its content, and return the text or check state of the element with this x:Name; with a value, set that element (a TextBox's text, a CheckBox's True/False) first and save the page as the dialog's OK button would")]
		public static string ExtensionOptionsPage(string panelId, string elementName, string value)
		{
			ExtensionOptionsPanel panel = null;
			try {
				var descriptors = SD.AddInTree.BuildItems<IOptionPanelDescriptor>("/SharpDevelop/Dialogs/OptionsDialog", null, false);
				IOptionPanelDescriptor descriptor = FindOptionsPage(descriptors, panelId) ?? throw new ArgumentException("No options page " + panelId);
				panel = descriptor.OptionPanel as ExtensionOptionsPanel
					?? throw new InvalidOperationException(panelId + " is not an extension options page.");
				panel.LoadOptions();
				// The content is created asynchronously: let the dispatcher run until it is there.
				var deadline = DateTime.UtcNow.AddSeconds(30);
				while (panel.Content.Root == null && DateTime.UtcNow < deadline) {
					var frame = new System.Windows.Threading.DispatcherFrame();
					System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => frame.Continue = false);
					System.Windows.Threading.Dispatcher.PushFrame(frame);
				}
				var root = panel.Content.Root ?? throw new TimeoutException("The options page did not render.");
				var element = System.Windows.LogicalTreeHelper.FindLogicalNode(root, elementName)
					?? throw new ArgumentException("No element named " + elementName + " on " + panelId);
				bool saved = false;
				if (!string.IsNullOrEmpty(value)) {
					switch (element) {
						case System.Windows.Controls.CheckBox box: box.IsChecked = bool.Parse(value); break;
						case System.Windows.Controls.TextBox text: text.Text = value; break;
						default: throw new ArgumentException(elementName + " is neither a TextBox nor a CheckBox.");
					}
					saved = panel.SaveOptions();
				}
				string shown = element switch {
					System.Windows.Controls.CheckBox box => box.IsChecked == true ? "True" : "False",
					System.Windows.Controls.TextBox text => text.Text,
					System.Windows.Controls.TextBlock block => block.Text,
					_ => element.ToString(),
				};
				return JsonSerializer.Serialize(new { success = true, saved, value = shown });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			} finally {
				panel?.Dispose();
			}
		}

		[DevFlowAction("od.options.extension-page", Description = "Build the Tools > Options page with this id from the AddInTree as the options dialog does (an OpenDevelop.Extensibility extension's generated settings page), load it, and return each setting's label, kind, choices and shown value and the page's category headings and descriptions (captions), without showing the dialog")]
		public static async Task<string> ReadSettingsPage(string panelId)
		{
			try {
				ExtensionSettingsPanel panel = await LoadSettingsPage(panelId);
				return JsonSerializer.Serialize(new {
					success = true, settings = panel.Settings.Select(s => new {
						s.Id, s.Kind, s.DisplayName,
						choices = (panel.Editor(s.Id) as System.Windows.Controls.ComboBox)?.Items.OfType<System.Windows.Controls.ComboBoxItem>().Select(i => i.Tag as string),
					}), values = PageValues(panel),
					// Category headings and setting descriptions, in page order.
					captions = panel.Captions.OfType<System.Windows.Controls.TextBlock>().Select(t => t.Text),
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.options.extension-page-save", Description = "Load the extension settings page with this id (see od.options.extension-page), enter this text for one setting (True/False for a check box, an entry id for a list, a JSON array of objects for the rows of a table) and save the page as its OK button would; returns saved=false when the page refuses the input")]
		public static async Task<string> SaveSettingsPage(string panelId, string settingId, string value)
		{
			try {
				ExtensionSettingsPanel panel = await LoadSettingsPage(panelId);
				switch (panel.Editor(settingId)) {
					case System.Windows.Controls.CheckBox box:
						box.IsChecked = bool.Parse(value);
						break;
					case System.Windows.Controls.TextBox text:
						text.Text = value;
						break;
					case System.Windows.Controls.ComboBox combo:
						combo.SelectedItem = combo.Items.OfType<System.Windows.Controls.ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == value)
							?? throw new ArgumentException(settingId + " has no entry " + value);
						break;
					case System.Windows.Controls.DataGrid { ItemsSource: System.Data.DataView rows }:
						FillTable(rows.Table, value);
						break;
					case var other:
						throw new ArgumentException(settingId + " cannot be entered here: its editor is " + (other?.GetType().Name ?? "missing"));
				}
				bool saved = await panel.SaveOptionsAsync();
				return JsonSerializer.Serialize(new { success = true, saved, values = PageValues(await LoadSettingsPage(panelId)) });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		static System.Windows.FrameworkElement DialogElement(string elementName)
		{
			ExtensionDialog dialog = ExtensionDialog.Current ?? throw new InvalidOperationException("No extension dialog is shown.");
			return dialog.FindElement(elementName) ?? throw new ArgumentException("No element named " + elementName + " in the dialog " + dialog.Title);
		}

		[DevFlowAction("od.extension-dialog.read", Description = "Read the shown OpenDevelop.Extensibility dialog: its title, and the text of the element with this x:Name (TextBlock/TextBox text, otherwise the content as a string); shown=false when there is none")]
		public static string ReadDialogElement(string elementName)
		{
			try {
				if (ExtensionDialog.Current == null)
					return JsonSerializer.Serialize(new { success = true, shown = false });
				string text = DialogElement(elementName) switch {
					System.Windows.Controls.TextBlock block => block.Text,
					System.Windows.Controls.TextBox box => box.Text,
					System.Windows.Controls.ContentControl content => content.Content?.ToString(),
					_ => null,
				};
				return JsonSerializer.Serialize(new { success = true, shown = true, title = ExtensionDialog.Current.Title, text });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.extension-dialog.click", Description = "Click the button with this x:Name in the shown OpenDevelop.Extensibility dialog (OKButton, CancelButton and CloseButton are the dialog's own); a bound command runs if it can execute. Returns once it is started")]
		public static string ClickDialogElement(string elementName)
		{
			try {
				var button = DialogElement(elementName) as System.Windows.Controls.Button
					?? throw new ArgumentException(elementName + " is not a button.");
				if (!button.IsEnabled || (button.Command != null && !button.Command.CanExecute(button.CommandParameter)))
					return JsonSerializer.Serialize(new { success = true, executed = false });
				// Raise Click asynchronously: the dialog's own buttons close the window, which ends its modal loop, and that
				// must not happen inside this call.
				button.Dispatcher.BeginInvoke(new Action(() => {
					button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
					if (button.Command != null && button.Command.CanExecute(button.CommandParameter))
						button.Command.Execute(button.CommandParameter);
				}));
				return JsonSerializer.Serialize(new { success = true, executed = true });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.extension-dialog.set-text", Description = "Set the text of the TextBox with this x:Name in the shown OpenDevelop.Extensibility dialog, as typing would")]
		public static string SetDialogText(string elementName, string text)
		{
			try {
				var box = DialogElement(elementName) as System.Windows.Controls.TextBox
					?? throw new ArgumentException(elementName + " is not a TextBox.");
				box.Text = text;
				return JsonSerializer.Serialize(new { success = true });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		static System.Windows.FrameworkElement ToolWindowElement(string toolWindowType, string elementName, out ExtensionToolWindowPad pad)
		{
			PadDescriptor descriptor = SD.Workbench.GetPad(toolWindowType);
			// A document-area tool window renders through the same pad content, owned by its view.
			pad = descriptor != null
				? descriptor.PadContent as ExtensionToolWindowPad ?? throw new InvalidOperationException(toolWindowType + " is not shown as an extension tool window.")
				: ExtensionDocumentView.Find(toolWindowType)?.Content
					?? SD.Workbench.ViewContentCollection.OfType<ExtensionEditorView>().FirstOrDefault(v => v.Content.ToolWindowType.FullName == toolWindowType)?.Content
					?? throw new ArgumentException("No pad, open document window or custom editor " + toolWindowType);
			// The content loads asynchronously and its creation may need the main thread (the add-in host calls back into
			// the IDE), so never block on it here: report "still loading" and let the caller ask again.
			if (!pad.Loaded.IsCompleted)
				throw new InvalidOperationException(toolWindowType + " is still loading.");
			if (pad.Root == null)
				throw new InvalidOperationException(toolWindowType + " did not render.");
			return pad.Root.FindName(elementName) as System.Windows.FrameworkElement
				?? throw new ArgumentException("No element named " + elementName + " in " + toolWindowType);
		}

		[DevFlowAction("od.extension-tool-window.read", Description = "Read the text of the element with this x:Name in a shown OpenDevelop.Extensibility tool window (TextBlock/TextBox text, an Image's pixel size, an ItemsControl's items joined with |, otherwise the content as a string), failing while the content is still loading; also reports whether the pad is floating, its floating window's size and how often its content was created again after its add-in host process ended")]
		public static string ReadToolWindowElement(string toolWindowType, string elementName)
		{
			try {
				var element = ToolWindowElement(toolWindowType, elementName, out var pad);
				string text = element switch {
					System.Windows.Controls.TextBlock block => block.Text,
					System.Windows.Controls.TextBox box => box.Text,
					// An image: its loaded size, so a missing source reads as null.
					System.Windows.Controls.Image image => image.Source is System.Windows.Media.Imaging.BitmapSource bitmap ? bitmap.PixelWidth + "x" + bitmap.PixelHeight : null,
					System.Windows.Controls.ContentControl content => content.Content?.ToString(),
					System.Windows.Controls.ItemsControl items => string.Join("|", items.Items.Cast<object>()),
					_ => null,
				};
				// The layout's own state: the pad's anchorable is in a floating window.
				PadDescriptor descriptor = SD.Workbench.GetPad(toolWindowType);
				var layout = (SD.Workbench as Workbench.WpfWorkbench)?.WorkbenchLayout as Workbench.AvalonDockLayout;
				bool? floating = descriptor == null ? false : layout?.IsPadFloating(descriptor);
				var floatingSize = descriptor == null ? null : layout?.PadFloatingSize(descriptor);
				return JsonSerializer.Serialize(new { success = true, text, floating = floating == true, floatingWidth = floatingSize?.Width ?? 0, floatingHeight = floatingSize?.Height ?? 0, document = descriptor == null, restarts = pad.Restarts });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.extension-tool-window.click", Description = "Execute the Command of the button or menu item with this x:Name in a shown OpenDevelop.Extensibility tool window, as a click would; returns once it is started")]
		public static string ClickToolWindowElement(string toolWindowType, string elementName)
		{
			try {
				var button = ToolWindowElement(toolWindowType, elementName, out _) as System.Windows.Input.ICommandSource
					?? throw new ArgumentException(elementName + " is not a button or menu item.");
				if (button.Command == null || !button.Command.CanExecute(button.CommandParameter))
					return JsonSerializer.Serialize(new { success = true, executed = false });
				button.Command.Execute(button.CommandParameter);
				return JsonSerializer.Serialize(new { success = true, executed = true });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.extension-tool-window.select", Description = "Select the item at this index (-1: none) of the Selector (ListBox, ComboBox) with this x:Name in a shown OpenDevelop.Extensibility tool window, as a click would")]
		public static string SelectToolWindowItem(string toolWindowType, string elementName, int index)
		{
			try {
				var selector = ToolWindowElement(toolWindowType, elementName, out _) as System.Windows.Controls.Primitives.Selector
					?? throw new ArgumentException(elementName + " is not a list.");
				selector.SelectedIndex = index;
				return JsonSerializer.Serialize(new { success = true, selected = selector.SelectedIndex, count = selector.Items.Count });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.extension-tool-window.set-text", Description = "Set the text of the TextBox with this x:Name in a shown OpenDevelop.Extensibility tool window, as typing would")]
		public static string SetToolWindowText(string toolWindowType, string elementName, string text)
		{
			try {
				var box = ToolWindowElement(toolWindowType, elementName, out _) as System.Windows.Controls.TextBox
					?? throw new ArgumentException(elementName + " is not a TextBox.");
				box.Text = text;
				return JsonSerializer.Serialize(new { success = true });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}
	}
}
