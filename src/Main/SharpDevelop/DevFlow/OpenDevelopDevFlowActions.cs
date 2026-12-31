// DevFlow actions used by tests/OpenDevelop.IntegrationTests to drive the app without a native
// file-open dialog (which the WPF-embedded DevFlow agent can't see/control - see
// doc/technotes/csharp-roslyn.md session notes). Static methods on a [DevFlowUIThread]-annotated
// class are auto-discovered by LeXtudio.DevFlow.Agent.Core and dispatched to the UI thread.

using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.ProGPU;

using AvalonDock.Layout;
using ICSharpCode.SharpDevelop.LanguageServices;

using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.TypeSystem;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.Bookmarks;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Sdk;
using ICSharpCode.SharpDevelop.ViewModels;
using ICSharpCode.ILSpy.ViewModels;
using ICSharpCode.SharpDevelop.Widgets;
using ICSharpCode.SharpDevelop.Workbench;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;
using TomsToolbox.Composition;

namespace ICSharpCode.SharpDevelop.DevFlow
{
	[DevFlowUIThread]
	public static class OpenDevelopDevFlowActions
	{
		[DevFlowAction("od.ui-language", Description = "Switch the IDE's UI language to the given code (en, zh-Hans, de, ...), what Tools > Options > UI language does; an empty code only reports the current one. Returns the previous and the current code")]
		public static string UILanguage(string code)
		{
			string previous = SD.ResourceService.Language;
			if (!string.IsNullOrEmpty(code))
				SD.ResourceService.Language = code;
			return JsonSerializer.Serialize(new { success = true, previous, current = SD.ResourceService.Language });
		}

		[DevFlowAction("od.new-solution-dialog", Description = "Open the WPF New Solution dialog for integration testing")]
		public static object NewSolutionDialog()
		{
			// Posted, not called: with the templates already cached, CreateNewSolution() runs
			// synchronously into the modal ShowDialog() nested loop, so the action never returned,
			// kept the UI-mutation lock held, and every following action got "ui-mutation-busy".
			var controller = ServiceSingleton.GetRequiredService<Services.IProjectBrowserController>();
			System.Windows.Application.Current.Dispatcher.BeginInvoke(
				System.Windows.Threading.DispatcherPriority.Background,
				new Action(controller.CreateNewSolution));
			return "{\"started\":true}";
		}

		[DevFlowAction("od.new-solution-dialog.close", Description = "Close the WPF New Solution dialog after integration testing")]
		public static object CloseNewSolutionDialog()
		{
			var dialog = System.Windows.Application.Current.Windows.OfType<Templates.NewProjectWindow>().FirstOrDefault();
			if (dialog is null)
				return "{\"closed\":false}";
			dialog.DialogResult = false;
			return "{\"closed\":true}";
		}

		[DevFlowAction("od.new-solution-dialog.next", Description = "Go to the configure step of the WPF New Solution dialog, as its Next button does")]
		public static object NewSolutionDialogNext()
		{
			var dialog = System.Windows.Application.Current.Windows.OfType<Templates.NewProjectWindow>().FirstOrDefault();
			return JsonSerializer.Serialize(new { next = dialog?.GoToConfigureStep() == true });
		}

		[DevFlowAction("od.new-item-dialog", Description = "Open the WPF New File dialog for integration testing")]
		public static object NewItemDialog(string targetDirectory)
		{
			// Posted for the same reason as NewSolutionDialog: with the templates cached the whole
			// chain runs synchronously into the modal ShowDialog() and the action never returns.
			var controller = ServiceSingleton.GetRequiredService<Services.IProjectBrowserController>();
			System.Windows.Application.Current.Dispatcher.BeginInvoke(
				System.Windows.Threading.DispatcherPriority.Background,
				new Action(() => controller.AddNewItemInDirectory(targetDirectory)));
			return "{\"started\":true}";
		}

		[DevFlowAction("od.new-item-dialog.close", Description = "Close the WPF New File dialog after integration testing")]
		public static object CloseNewItemDialog()
		{
			var dialog = System.Windows.Application.Current.Windows.OfType<Templates.NewItemWindow>().FirstOrDefault();
			if (dialog is null)
				return "{\"closed\":false}";
			dialog.DialogResult = false;
			return "{\"closed\":true}";
		}

		[DevFlowAction("od.add-reference-dialog.close", Description = "Close the WPF Add Reference dialog after integration testing")]
		public static object CloseAddReferenceDialog()
		{
			var dialog = System.Windows.Application.Current.Windows.OfType<Services.AddReferenceWindow>().FirstOrDefault();
			if (dialog is null)
				return "{\"closed\":false}";
			dialog.DialogResult = false;
			return "{\"closed\":true}";
		}

		[DevFlowAction("od.new-solution-dialog.create", Description = "Fill and submit the WPF New Solution dialog, optionally choosing its Framework template option and its language, for end-to-end integration testing")]
		public static string CreateNewSolutionFromDialog(string templateSearch, string projectName, string location, string solutionName, string? framework = null, string? language = null)
		{
			var dialog = System.Windows.Application.Current.Windows.OfType<Templates.NewProjectWindow>().FirstOrDefault();
			if (dialog is null)
				return "{\"submitted\":false,\"error\":\"New Solution dialog is not open\"}";

			RequireDialogControl<TextBox>(dialog, "NameBox").Text = projectName;
			RequireDialogControl<TextBox>(dialog, "LocationBox").Text = location;
			RequireDialogControl<TextBox>(dialog, "SolutionNameBox").Text = solutionName;
			RequireDialogControl<CheckBox>(dialog, "CreateSolutionDirectoryBox").IsChecked = true;
			SelectFirstMatchingTemplate(dialog, templateSearch);
			if (!string.IsNullOrWhiteSpace(language))
				SelectTemplateLanguage(dialog, language);
			if (!string.IsNullOrWhiteSpace(framework))
				SelectTemplateChoice(dialog, "Framework", framework);
			var create = RequireDialogControl<Button>(dialog, "CreateButton");
			if (!create.IsEnabled)
				return "{\"submitted\":false,\"error\":\"Create button is disabled\"}";
			create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
			return "{\"submitted\":true}";
		}

		[DevFlowAction("od.new-item-dialog.create", Description = "Fill and submit the WPF New File dialog for end-to-end integration testing")]
		public static string CreateNewItemFromDialog(string templateSearch, string itemName)
		{
			var dialog = System.Windows.Application.Current.Windows.OfType<Templates.NewItemWindow>().FirstOrDefault();
			if (dialog is null)
				return "{\"submitted\":false,\"error\":\"New File dialog is not open\"}";

			RequireDialogControl<TextBox>(dialog, "NameBox").Text = itemName;
			SelectFirstMatchingTemplate(dialog, templateSearch);
			var add = RequireDialogControl<Button>(dialog, "AddButton");
			if (!add.IsEnabled)
				return "{\"submitted\":false,\"error\":\"Add button is disabled\"}";
			add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
			return "{\"submitted\":true}";
		}

		static T RequireDialogControl<T>(Window dialog, string name) where T : FrameworkElement =>
			dialog.FindName(name) as T ?? throw new InvalidOperationException($"Dialog control '{name}' was not found.");

		static void SelectFirstMatchingTemplate(Window dialog, string templateSearch)
		{
			RequireDialogControl<TextBox>(dialog, "SearchBox").Text = templateSearch;
			var templates = RequireDialogControl<ListView>(dialog, "TemplateList");
			if (templates.Items.Count == 0)
				throw new InvalidOperationException($"No template matched '{templateSearch}'.");
			templates.SelectedItem = templates.Items[0];
		}

		/// <summary>Picks <paramref name="language"/> in the Language box of a template offered in several languages.</summary>
		static void SelectTemplateLanguage(Window dialog, string language)
		{
			var languages = RequireDialogControl<ComboBox>(dialog, "LanguageBox");
			var choice = languages.Items.OfType<Templates.TemplateLanguageChoice>().FirstOrDefault(c =>
				string.Equals(c.Template.Language, language, StringComparison.OrdinalIgnoreCase));
			languages.SelectedItem = choice ?? throw new InvalidOperationException($"The selected template is not offered in '{language}'.");
		}

		static void SelectTemplateChoice(Window dialog, string optionName, string value)
		{
			var options = RequireDialogControl<StackPanel>(dialog, "TemplateOptionsPanel");
			var choice = FindLogicalDescendants<ComboBox>(options).FirstOrDefault(combo =>
				string.Equals(combo.Tag as string, optionName, StringComparison.OrdinalIgnoreCase));
			if (choice is null)
				throw new InvalidOperationException($"The selected template does not expose a '{optionName}' choice.");
			choice.SelectedValue = value;
			if (!string.Equals(choice.SelectedValue as string, value, StringComparison.OrdinalIgnoreCase))
				throw new InvalidOperationException($"The selected template does not offer '{value}' for '{optionName}'.");
		}

		[DevFlowAction("od.new-template-dialog.status", Description = "Report template loading state for New Project/New File dialog integration tests")]
		public static string GetNewTemplateDialogStatus()
		{
			var project = System.Windows.Application.Current.Windows.OfType<Templates.NewProjectWindow>().FirstOrDefault();
			if (project is not null)
				return JsonSerializer.Serialize(new { open = true, kind = "project", templateCount = project.Templates.Count });
			var item = System.Windows.Application.Current.Windows.OfType<Templates.NewItemWindow>().FirstOrDefault();
			if (item is not null)
				return JsonSerializer.Serialize(new { open = true, kind = "item", templateCount = item.Templates.Count });
			return "{\"open\":false,\"templateCount\":0}";
		}

		[DevFlowAction("od.template.inspect", Description = "Inspect installed template parameters for integration testing")]
		public static string InspectTemplate(string name)
		{
			using var service = new Templates.TemplateDiscoveryService();
			var template = System.Threading.Tasks.Task.Run(async () =>
				(await service.GetInstalledTemplatesAsync(System.Threading.CancellationToken.None))
				.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase))).GetAwaiter().GetResult();
			return System.Text.Json.JsonSerializer.Serialize(template);
		}

		// DevFlow discovers actions once, before AddIn autostart commands load lazy assemblies.
		// Keep these two stable integration-test entry points in the always-loaded shell and
		// forward without introducing a compile-time FormsDesigner dependency.
		[DevFlowAction("od.forms-designer.status", Description = "Inspect the active WinForms designer")]
		public static string FormsDesignerStatus()
		{
			return InvokeFormsDesignerDevFlowAction("GetDesignerStatus");
		}

		[DevFlowAction("od.forms-designer.query-control-screen-bounds", Description = "Get a WinForms designer control's screen bounds")]
		public static string FormsDesignerControlBounds(string controlName)
		{
			return InvokeFormsDesignerDevFlowAction("QueryControlScreenBounds", controlName);
		}

		static string InvokeFormsDesignerDevFlowAction(string methodName, params object[] args)
		{
			var type = AppDomain.CurrentDomain.GetAssemblies()
				.Select(assembly => assembly.GetType("ICSharpCode.FormsDesigner.DevFlow.FormsDesignerDevFlowActions", throwOnError: false))
				.FirstOrDefault(candidate => candidate != null);
			var method = type?.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static);
			if (method == null) return JsonSerializer.Serialize(new { designerLoaded = false, success = false, error = "Forms Designer AddIn is unavailable" });
			return (string)method.Invoke(null, args);
		}

		static async System.Threading.Tasks.Task<string> InvokeFormsDesignerDevFlowActionAsync(string methodName, params object[] args)
		{
			var type = AppDomain.CurrentDomain.GetAssemblies()
				.Select(assembly => assembly.GetType("ICSharpCode.FormsDesigner.DevFlow.FormsDesignerDevFlowActions", throwOnError: false))
				.FirstOrDefault(candidate => candidate != null);
			var method = type?.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static);
			if (method == null) return JsonSerializer.Serialize(new { designerLoaded = false, success = false, error = "Forms Designer AddIn is unavailable" });
			var result = method.Invoke(null, args);
			return result is System.Threading.Tasks.Task<string> pending ? await pending : (string)result;
		}

		[DevFlowAction("od.editor.icon-bar-bookmarks", Description = "Inspect the declaration bookmarks currently consumed by the active editor's Icon Bar gutter")]
		public static string GetEditorIconBarBookmarks()
		{
			var type = AppDomain.CurrentDomain.GetAssemblies()
				.Select(assembly => assembly.GetType("ICSharpCode.AvalonEdit.AddIn.VSEditorViewDevFlowActions", throwOnError: false))
				.FirstOrDefault(candidate => candidate != null);
			var method = type?.GetMethod("GetIconBarBookmarks", BindingFlags.Public | BindingFlags.Static);
			if (method == null)
				return JsonSerializer.Serialize(new { active = false, error = "AvalonEdit AddIn is unavailable" });
			return (string)method.Invoke(null, null);
		}

		[DevFlowAction("od.editor.icon-bar-line-point", Description = "Get the on-screen centre (PointToScreen) of the active editor's Icon Bar on a line, for aiming a real click at the gutter")]
		public static string GetEditorIconBarLinePoint(int line)
		{
			var type = AppDomain.CurrentDomain.GetAssemblies()
				.Select(assembly => assembly.GetType("ICSharpCode.AvalonEdit.AddIn.VSEditorViewDevFlowActions", throwOnError: false))
				.FirstOrDefault(candidate => candidate != null);
			var method = type?.GetMethod("GetIconBarLinePoint", BindingFlags.Public | BindingFlags.Static);
			if (method == null)
				return JsonSerializer.Serialize(new { success = false, error = "AvalonEdit AddIn is unavailable" });
			return (string)method.Invoke(null, new object[] { line });
		}
		[DevFlowAction("od.editor.type-text", Description = "Type text into the active editor one character at a time through the routed text-input events a keyboard produces, so code completion reacts as to real typing; caretOffset >= 0 moves the caret first")]
		public static string EditorTypeText(string text, int caretOffset = -1)
			=> InvokeAvalonEditDevFlowAction("TypeText", text, caretOffset);

		[DevFlowAction("od.editor.completion-status", Description = "The active editor's open completion window: filtered item count versus total, selected item, word range and text typed so far; open=false when none")]
		public static string EditorCompletionStatus() => InvokeAvalonEditDevFlowAction("GetCompletionStatus");

		[DevFlowAction("od.editor.error-tags", Description = "Inspect language diagnostics exposed as VS IErrorTag instances for the active editor")]
		public static string EditorErrorTags() => InvokeAvalonEditDevFlowAction("GetErrorTags");

		static string InvokeAvalonEditDevFlowAction(string methodName, params object[] args)
		{
			var type = AppDomain.CurrentDomain.GetAssemblies()
				.Select(assembly => assembly.GetType("ICSharpCode.AvalonEdit.AddIn.VSEditorViewDevFlowActions", throwOnError: false))
				.FirstOrDefault(candidate => candidate != null);
			var method = type?.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static);
			if (method == null)
				return JsonSerializer.Serialize(new { success = false, error = "AvalonEdit AddIn is unavailable" });
			return (string)method.Invoke(null, BindingFlags.DoNotWrapExceptions, null, args, null); // the action's own error, not a wrapper
		}

		// ── FormsDesigner forwarding stubs ────────────────────────────────────────────
		// DevFlow discovers [DevFlowAction] attributes once at startup, before AddIn
		// autostart commands load lazy assemblies.  FormsDesignerDevFlowActions lives in
		// FormsDesigner.dll (loaded as an addin), so its attributes are never scanned.
		// These thin stubs forward every od.forms-designer.* action via reflection,
		// exactly like the original two stubs above.

		[DevFlowAction("od.forms-designer.view", Description = "Set the WinForms design surface view (fit or an absolute zoom)")]
		public static string FormsDesignerView(string value) => InvokeFormsDesignerDevFlowAction("SetView", value);

		[DevFlowAction("od.forms-designer.surface-geometry", Description = "Report the WinForms design surface geometry")]
		public static string FormsDesignerSurfaceGeometry() => InvokeFormsDesignerDevFlowAction("GetSurfaceGeometry");

		[DevFlowAction("od.forms-designer.toolbox.filter", Description = "Filter the active WinForms Toolbox by control or category name")]
		public static string FormsDesignerToolboxFilter(string text) => InvokeFormsDesignerDevFlowAction("FilterToolbox", text);

		[DevFlowAction("od.forms-designer.outline-status", Description = "Inspect the WinForms designer's Document Outline pad")]
		public static string FormsDesignerOutlineStatus() => InvokeFormsDesignerDevFlowAction("GetOutlineStatus");

		[DevFlowAction("od.forms-designer.outline-select", Description = "Select a control in the WinForms designer's Document Outline")]
		public static string FormsDesignerOutlineSelect(string name) => InvokeFormsDesignerDevFlowAction("OutlineSelect", name);

		[DevFlowAction("od.forms-designer.routed-command", Description = "Run cut/copy/paste/delete/selectall/undo/redo/help on the design surface")]
		public static System.Threading.Tasks.Task<string> FormsDesignerRoutedCommand(string commandName) => InvokeFormsDesignerDevFlowActionAsync("RoutedCommand", commandName);

		[DevFlowAction("od.forms-designer.describe-context-menu", Description = "Build the designer right-click menu for a component and report its items")]
		public static System.Threading.Tasks.Task<string> FormsDesignerDescribeContextMenu(string componentName, bool tray = false) => InvokeFormsDesignerDevFlowActionAsync("DescribeContextMenu", componentName, tray);

		[DevFlowAction("od.forms-designer.query-tab-header-screen-bounds", Description = "Get a tab header's on-screen bounds in the designer")]
		public static string FormsDesignerQueryTabHeaderScreenBounds(string tabControlName, int tabIndex) => InvokeFormsDesignerDevFlowAction("QueryTabHeaderScreenBounds", tabControlName, tabIndex);

		[DevFlowAction("od.forms-designer.set-property", Description = "Set a component property in the WinForms designer")]
		public static System.Threading.Tasks.Task<string> FormsDesignerSetProperty(string componentName, string propertyName, string value) => InvokeFormsDesignerDevFlowActionAsync("SetProperty", componentName, propertyName, value);

		[DevFlowAction("od.forms-designer.set-event", Description = "Bind a component event in the WinForms designer")]
		public static System.Threading.Tasks.Task<string> FormsDesignerSetEvent(string componentName, string eventName, string handlerName) => InvokeFormsDesignerDevFlowActionAsync("SetEvent", componentName, eventName, handlerName);

		[DevFlowAction("od.forms-designer.add-control", Description = "Create a standard control in the WinForms designer")]
		public static System.Threading.Tasks.Task<string> FormsDesignerAddControl(string parentName, string controlType, string componentName, int x, int y) => InvokeFormsDesignerDevFlowActionAsync("AddControl", parentName, controlType, componentName, x, y);

		[DevFlowAction("od.forms-designer.set-bounds", Description = "Move and resize a control in the WinForms designer")]
		public static System.Threading.Tasks.Task<string> FormsDesignerSetBounds(string componentName, int x, int y, int width, int height) => InvokeFormsDesignerDevFlowActionAsync("SetBounds", componentName, x, y, width, height);

		[DevFlowAction("od.forms-designer.delete-component", Description = "Delete a component in the WinForms designer")]
		public static System.Threading.Tasks.Task<string> FormsDesignerDeleteComponent(string componentName) => InvokeFormsDesignerDevFlowActionAsync("DeleteComponent", componentName);

		[DevFlowAction("od.forms-designer.select", Description = "Select a named component in the WinForms designer")]
		public static System.Threading.Tasks.Task<string> FormsDesignerSelect(string componentName) => InvokeFormsDesignerDevFlowActionAsync("Select", componentName);

		[DevFlowAction("od.forms-designer.multi-select", Description = "Set the design-surface selection to the named components")]
		public static System.Threading.Tasks.Task<string> FormsDesignerMultiSelect(string names) => InvokeFormsDesignerDevFlowActionAsync("MultiSelect", names);

		[DevFlowAction("od.forms-designer.undo", Description = "Undo the last WinForms designer edit")]
		public static System.Threading.Tasks.Task<string> FormsDesignerUndo() => InvokeFormsDesignerDevFlowActionAsync("Undo");

		[DevFlowAction("od.forms-designer.redo", Description = "Redo the last undone WinForms designer edit")]
		public static System.Threading.Tasks.Task<string> FormsDesignerRedo() => InvokeFormsDesignerDevFlowActionAsync("Redo");

		[DevFlowAction("od.forms-designer.delete", Description = "Delete the currently selected components in the WinForms designer")]
		public static System.Threading.Tasks.Task<string> FormsDesignerDelete() => InvokeFormsDesignerDevFlowActionAsync("Delete");

		[DevFlowAction("od.forms-designer.align", Description = "Align the selected components in the WinForms designer")]
		public static System.Threading.Tasks.Task<string> FormsDesignerAlign(string mode) => InvokeFormsDesignerDevFlowActionAsync("Align", mode);

		[DevFlowAction("od.forms-designer.distribute", Description = "Distribute the selected components evenly in the WinForms designer")]
		public static System.Threading.Tasks.Task<string> FormsDesignerDistribute(string axis) => InvokeFormsDesignerDevFlowActionAsync("Distribute", axis);

		[DevFlowAction("od.forms-designer.match-size", Description = "Match the selected components' size to the primary selection")]
		public static System.Threading.Tasks.Task<string> FormsDesignerMatchSize(string mode) => InvokeFormsDesignerDevFlowActionAsync("MatchSize", mode);

		[DevFlowAction("od.forms-designer.nudge", Description = "Nudge the selected components by dx,dy design units")]
		public static System.Threading.Tasks.Task<string> FormsDesignerNudge(double dx, double dy) => InvokeFormsDesignerDevFlowActionAsync("Nudge", dx, dy);

		[DevFlowAction("od.forms-designer.toolbox.query-item-bounds", Description = "Get the on-screen bounds of a Toolbox row in the shared toolbox")]
		public static string FormsDesignerQueryToolboxItemBounds(string typeName) => InvokeFormsDesignerDevFlowAction("QueryToolboxItemBounds", typeName);

		[DevFlowAction("od.forms-designer.properties-pad.edit", Description = "Edit a property through the shared Properties pad PropertyItem")]
		public static System.Threading.Tasks.Task<string> FormsDesignerEditPropertyThroughPropertiesPad(string propertyName, string value) => InvokeFormsDesignerDevFlowActionAsync("EditPropertyThroughPropertiesPad", propertyName, value);

		[DevFlowAction("od.forms-designer.properties-pad.edit-items", Description = "Edit a WinForms items collection through the shared Properties pad")]
		public static System.Threading.Tasks.Task<string> FormsDesignerEditItemsThroughPropertiesPad(string propertyName, string script) => InvokeFormsDesignerDevFlowActionAsync("EditItemsThroughPropertiesPad", propertyName, script);

		[DevFlowAction("od.forms-designer.pad-view-mode", Description = "Switch the shared Properties pad grid between Properties and Events views")]
		public static System.Threading.Tasks.Task<string> FormsDesignerPadViewMode(string mode, string handlerName = null) => InvokeFormsDesignerDevFlowActionAsync("PadViewMode", mode, handlerName);

		[DevFlowAction("od.forms-designer.activate-design", Description = "Switch the active document to its WinForms Design view")]
		public static string FormsDesignerActivateDesign() => InvokeFormsDesignerDevFlowAction("ActivateDesign");

		[DevFlowAction("od.forms-designer.switch-to-source", Description = "Switch the active document back to its primary Source view")]
		public static string FormsDesignerSwitchToSource() => InvokeFormsDesignerDevFlowAction("SwitchToSource");

		[DevFlowAction("od.forms-designer.list-smart-tag-actions", Description = "List the smart-tag items for a component in the WinForms designer")]
		public static System.Threading.Tasks.Task<string> FormsDesignerListSmartTagActions(string componentName) => InvokeFormsDesignerDevFlowActionAsync("ListSmartTagActions", componentName);

		[DevFlowAction("od.forms-designer.invoke-smart-tag-method", Description = "Invoke a smart-tag method item for a component")]
		public static System.Threading.Tasks.Task<string> FormsDesignerInvokeSmartTagMethod(string componentName, int listIndex, int itemIndex) => InvokeFormsDesignerDevFlowActionAsync("InvokeSmartTagMethod", componentName, listIndex, itemIndex);

		[DevFlowAction("od.forms-designer.list-verbs", Description = "List the designer verbs for a component in the WinForms designer")]
		public static System.Threading.Tasks.Task<string> FormsDesignerListVerbs(string componentName) => InvokeFormsDesignerDevFlowActionAsync("ListVerbs", componentName);

		[DevFlowAction("od.forms-designer.invoke-verb", Description = "Invoke a designer verb for a component in the WinForms designer")]
		public static System.Threading.Tasks.Task<string> FormsDesignerInvokeVerb(string componentName, int verbIndex) => InvokeFormsDesignerDevFlowActionAsync("InvokeVerb", componentName, verbIndex);

		// ── WPF Designer forwarding stubs ─────────────────────────────────────────────
		// Same reason as the FormsDesigner stubs: WpfDesignDevFlowActions lives in
		// WpfDesign.AddIn.dll, loaded as an addin after DevFlow discovers actions.

		static string InvokeWpfDesignerDevFlowAction(string methodName, params object[] args)
		{
			var type = AppDomain.CurrentDomain.GetAssemblies()
				.Select(assembly => assembly.GetType("ICSharpCode.WpfDesign.AddIn.DevFlow.WpfDesignDevFlowActions", throwOnError: false))
				.FirstOrDefault(candidate => candidate != null);
			var method = type?.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static);
			if (method == null) return JsonSerializer.Serialize(new { designerLoaded = false, success = false, error = "WPF Designer AddIn is unavailable" });
			return (string)method.Invoke(null, args);
		}

		static async Task<string> InvokeWpfDesignerDevFlowActionAsync(string methodName, params object[] args)
		{
			var type = AppDomain.CurrentDomain.GetAssemblies()
				.Select(assembly => assembly.GetType("ICSharpCode.WpfDesign.AddIn.DevFlow.WpfDesignDevFlowActions", throwOnError: false))
				.FirstOrDefault(candidate => candidate != null);
			var method = type?.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static);
			if (method == null) return JsonSerializer.Serialize(new { designerLoaded = false, success = false, error = "WPF Designer AddIn is unavailable" });
			var result = method.Invoke(null, args);
			return result is Task<string> pending ? await pending : (string)result;
		}

		[DevFlowAction("od.wpf-designer.status", Description = "Inspect the active WPF designer view")]
		public static string WpfDesignerStatus() => InvokeWpfDesignerDevFlowAction("GetDesignerStatus");

		[DevFlowAction("od.wpf-designer.surface-geometry", Description = "Report the WPF design surface geometry")]
		public static string WpfDesignerSurfaceGeometry() => InvokeWpfDesignerDevFlowAction("GetSurfaceGeometry");

		[DevFlowAction("od.wpf-designer.toolbox.filter", Description = "Filter the active WPF Toolbox by control or category name")]
		public static string WpfDesignerToolboxFilter(string text) => InvokeWpfDesignerDevFlowAction("FilterToolbox", text);

		[DevFlowAction("od.wpf-designer.toolbox.query-item-bounds", Description = "Get the on-screen bounds of a Toolbox row for a given control type")]
		public static string WpfDesignerQueryToolboxItemBounds(string typeName) => InvokeWpfDesignerDevFlowAction("QueryToolboxItemBounds", typeName);

		[DevFlowAction("od.wpf-toolbox.query-item-bounds", Description = "Get Toolbox bounds without switching to Design view")]
		public static string WpfToolboxQueryItemBounds(string typeName) => InvokeWpfDesignerDevFlowAction("QueryToolboxItemBoundsWithoutActivatingDesigner", typeName);

		[DevFlowAction("od.wpf-designer.select", Description = "Select a named element in the WPF designer")]
		public static Task<string> WpfDesignerSelect(string elementName) => InvokeWpfDesignerDevFlowActionAsync("SelectElement", elementName);

		[DevFlowAction("od.wpf-designer.outline-select", Description = "Select a named WPF element through Document Outline")]
		public static Task<string> WpfDesignerOutlineSelect(string elementName) => InvokeWpfDesignerDevFlowActionAsync("SelectOutlineElement", elementName);

		[DevFlowAction("od.wpf-designer.query-element-screen-bounds", Description = "Get the on-screen bounds of a named element in the WPF designer")]
		public static string WpfDesignerQueryElementScreenBounds(string elementName) => InvokeWpfDesignerDevFlowAction("QueryElementScreenBounds", elementName);

		[DevFlowAction("od.wpf-designer.flush-pending-transaction", Description = "No-op under the out-of-process WPF designer")]
		public static string WpfDesignerFlushPendingTransaction() => InvokeWpfDesignerDevFlowAction("FlushPendingTransaction");

		[DevFlowAction("od.wpf-designer.properties-pad.get", Description = "Read a property's current value from the Properties pad row of the selected WPF design item")]
		public static string WpfDesignerGetPropertyThroughPropertiesPad(string propertyName) => InvokeWpfDesignerDevFlowAction("GetPropertyThroughPropertiesPad", propertyName);

		[DevFlowAction("od.wpf-designer.properties-pad.edit", Description = "Edit a property through the Properties pad")]
		public static Task<string> WpfDesignerEditPropertyThroughPropertiesPad(string propertyName, string value) => InvokeWpfDesignerDevFlowActionAsync("EditPropertyThroughPropertiesPad", propertyName, value);

		[DevFlowAction("od.wpf-designer.delete", Description = "Delete the currently selected element in the WPF designer")]
		public static Task<string> WpfDesignerDelete() => InvokeWpfDesignerDevFlowActionAsync("Delete");

		[DevFlowAction("od.wpf-designer.activate-design", Description = "Switch to the WPF Design view")]
		public static string WpfDesignerActivateDesign() => InvokeWpfDesignerDevFlowAction("ActivateDesign");

		[DevFlowAction("od.wpf-designer.switch-to-source", Description = "Switch back to the Source view")]
		public static string WpfDesignerSwitchToSource() => InvokeWpfDesignerDevFlowAction("SwitchToSource");

		[DevFlowAction("od.wpf-designer.undo", Description = "Undo the last WPF designer edit")]
		public static Task<string> WpfDesignerUndo() => InvokeWpfDesignerDevFlowActionAsync("Undo");

		[DevFlowAction("od.wpf-designer.redo", Description = "Redo the last undone WPF designer edit")]
		public static Task<string> WpfDesignerRedo() => InvokeWpfDesignerDevFlowActionAsync("Redo");

		[DevFlowAction("od.wpf-designer.multi-select", Description = "Set the selection to the named elements")]
		public static Task<string> WpfDesignerMultiSelect(string names) => InvokeWpfDesignerDevFlowActionAsync("MultiSelect", names);

		[DevFlowAction("od.wpf-designer.align", Description = "Align selected elements in the WPF designer")]
		public static Task<string> WpfDesignerAlign(string mode) => InvokeWpfDesignerDevFlowActionAsync("Align", mode);

		[DevFlowAction("od.wpf-designer.distribute", Description = "Distribute selected elements in the WPF designer")]
		public static Task<string> WpfDesignerDistribute(string axis) => InvokeWpfDesignerDevFlowActionAsync("Distribute", axis);

		[DevFlowAction("od.wpf-designer.match-size", Description = "Match selected elements' size to primary selection")]
		public static Task<string> WpfDesignerMatchSize(string mode) => InvokeWpfDesignerDevFlowActionAsync("MatchSize", mode);

		[DevFlowAction("od.wpf-designer.nudge", Description = "Nudge selected elements in the WPF designer")]
		public static Task<string> WpfDesignerNudge(double dx, double dy) => InvokeWpfDesignerDevFlowActionAsync("Nudge", dx, dy);

		[DevFlowAction("od.wpf-designer.nudge-then", Description = "Nudge selected elements in the WPF designer and undo, delete, save or close before the design host has answered")]
		public static Task<string> WpfDesignerNudgeThen(double dx, double dy, string next) => InvokeWpfDesignerDevFlowActionAsync("NudgeThen", dx, dy, next);

		[DevFlowAction("od.wpf-designer.set-theme", Description = "Switch the WPF designer between Light/Dark theme")]
		public static Task<string> WpfDesignerSetTheme(string theme) => InvokeWpfDesignerDevFlowActionAsync("SetTheme", theme);

		[DevFlowAction("od.wpf-designer.tab-order", Description = "Toggle the tab-order badge overlay")]
		public static string WpfDesignerTabOrder(bool show) => InvokeWpfDesignerDevFlowAction("SetTabOrder", show);

		// ── ILSpy forwarding stubs ────────────────────────────────────────────────────
		// Same reason as the FormsDesigner stubs above: IlSpyDevFlowActions lives in
		// ILSpyAddIn.dll, which the AddIn tree loads lazily - and by design, since
		// SwitchToIlSpyLayout_ActivatesPanesWithoutPriorIlSpyInteraction exists precisely to prove
		// the layout switch initializes the addin on its own. DevFlow scans [DevFlowAction] once
		// in the App constructor (App.xaml.cs), long before that, so those attributes are never
		// seen and every od.ilspy.* request answered 404. Only the actions the suite drives are
		// forwarded; add one here when a test needs it.
		//
		// Async targets stay async all the way through rather than being blocked on: several of
		// them await back onto the dispatcher (pane materialization, CompositionTarget.Rendering
		// pumping), so a .GetAwaiter().GetResult() in the stub would deadlock against the very UI
		// thread they need.
		static MethodInfo FindIlSpyDevFlowMethod(string methodName)
		{
			var type = AppDomain.CurrentDomain.GetAssemblies()
				.Select(assembly => assembly.GetType("ICSharpCode.ILSpyAddIn.IlSpyDevFlowActions", throwOnError: false))
				.FirstOrDefault(candidate => candidate != null);
			return type?.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static);
		}

		static string IlSpyUnavailable() =>
			JsonSerializer.Serialize(new { success = false, error = "ILSpy AddIn is unavailable" });

		static string InvokeIlSpyDevFlowAction(string methodName, params object[] args)
		{
			var method = FindIlSpyDevFlowMethod(methodName);
			return method == null ? IlSpyUnavailable() : (string)method.Invoke(null, args);
		}

		static async Task<string> InvokeIlSpyDevFlowActionAsync(string methodName, params object[] args)
		{
			var method = FindIlSpyDevFlowMethod(methodName);
			if (method == null) return IlSpyUnavailable();
			return await (Task<string>)method.Invoke(null, args);
		}

		[DevFlowAction("od.ilspy.open-assembly", Description = "Load an assembly into the hosted ILSpy Assemblies tree")]
		public static Task<string> IlSpyOpenAssembly(string path) => InvokeIlSpyDevFlowActionAsync("OpenAssemblyAsync", path);

		[DevFlowAction("od.ilspy.is-initialized", Description = "Whether IlSpyWorkspaceHost has been initialized")]
		public static string IlSpyIsInitialized() => InvokeIlSpyDevFlowAction("IsInitialized");

		[DevFlowAction("od.ilspy.status", Description = "Report the hosted ILSpy panes, tree selection and decompiled document state")]
		public static string IlSpyStatus() => InvokeIlSpyDevFlowAction("GetStatus");

		[DevFlowAction("od.ilspy.activate-pane", Description = "Activate a hosted ILSpy pane by title")]
		public static string IlSpyActivatePane(string title) => InvokeIlSpyDevFlowAction("ActivatePane", title);

		[DevFlowAction("od.ilspy.select-node", Description = "Select a node in the hosted ILSpy Assemblies tree by short name")]
		public static string IlSpySelectNode(string shortName) => InvokeIlSpyDevFlowAction("SelectNode", shortName);

		[DevFlowAction("od.ilspy.select-nodes", Description = "Select several Assemblies-tree nodes by comma-separated short names")]
		public static string IlSpySelectNodes(string commaSeparatedShortNames) => InvokeIlSpyDevFlowAction("SelectNodes", commaSeparatedShortNames);

		[DevFlowAction("od.ilspy.navigate-to-module", Description = "Open/reuse a decompiled document for a module by short name")]
		public static string IlSpyNavigateToModule(string shortName) => InvokeIlSpyDevFlowAction("NavigateToModule", shortName);

		[DevFlowAction("od.ilspy.toolbar-combos", Description = "Drive the hosted ILSpy toolbar dropdowns (e.g. Language, IL) as the user would")]
		public static string IlSpyToolbarCombos(string comboType, string select) => InvokeIlSpyDevFlowAction("ToolbarCombos", comboType, select);

		// Deliberately forwards to SearchAsync, not the same-named Search(string): both carry
		// [DevFlowAction("od.ilspy.search")] inside the addin, so which one would win a real scan
		// is undefined. SearchAsync is the one the suite needs - it waits for results and reports
		// "results"/"count", where Search only sets SearchTerm and returns {success, term}.
		[DevFlowAction("od.ilspy.search", Description = "Run a real ILSpy search and return the result rows once the Search pane has filled them")]
		public static Task<string> IlSpySearch(string term) => InvokeIlSpyDevFlowActionAsync("SearchAsync", term);

		[DevFlowAction("od.ilspy.search-activate", Description = "Activate a search result by index, jumping the Assemblies tree to it")]
		public static Task<string> IlSpySearchActivate(int index) => InvokeIlSpyDevFlowActionAsync("SearchActivateAsync", index);

		[DevFlowAction("od.ilspy.analyze-selected", Description = "Run Analyze on the current Assemblies-tree selection")]
		public static Task<string> IlSpyAnalyzeSelected() => InvokeIlSpyDevFlowActionAsync("AnalyzeSelectedAsync");

		[DevFlowAction("od.ilspy.navigate-history", Description = "Navigate the hosted ILSpy back/forward history")]
		public static Task<string> IlSpyNavigateHistory(string direction) => InvokeIlSpyDevFlowActionAsync("NavigateHistoryAsync", direction);

		[DevFlowAction("od.ilspy.click-reference", Description = "Click a reference hyperlink in the decompiled document by substring/occurrence")]
		public static Task<string> IlSpyClickReference(string substring, int occurrence) => InvokeIlSpyDevFlowActionAsync("ClickReference", substring, occurrence);

		[DevFlowAction("od.sdk.list", Description = "List discovered .NET SDKs and which one is currently selected/effective")]
		public static string ListDotNetSdks()
		{
			var discovered = DotNetSdkService.DiscoverSdks();
			var effective = DotNetSdkService.ResolveEffectiveSdk();
			// null when no supported (.NET 10+) SDK is installed: there is deliberately no fallback
			// to an older one, so "effective" can legitimately have no value.
			object effectiveJson = effective == null
				? null
				: new { effective.Label, effective.RootPath, effective.HighestSdkVersion, origin = effective.Origin.ToString() };
			return JsonSerializer.Serialize(new {
				selectedRootPath = DotNetSdkService.SelectedSdkRootPath,
				effective = effectiveJson,
				sdks = discovered.Select(s => new { s.Label, s.RootPath, s.HighestSdkVersion, origin = s.Origin.ToString() }).ToArray()
			});
		}

		[DevFlowAction("od.sdk.select", Description = "Select a .NET SDK by root path (empty string = use system default)")]
		public static string SelectDotNetSdk(string rootPath)
		{
			DotNetSdkService.SelectedSdkRootPath = rootPath ?? string.Empty;
			var effective = DotNetSdkService.ResolveEffectiveSdk();
			// null when the selection (or the machine) leaves no supported SDK: selecting one that
			// is not .NET 10+ is reported, never silently replaced by an older SDK.
			object effectiveJson = effective == null
				? null
				: new { effective.Label, effective.RootPath, effective.HighestSdkVersion };
			return JsonSerializer.Serialize(new { success = true, effective = effectiveJson });
		}

		[DevFlowAction("od.sdk.add-custom-root", Description = "Register a .NET SDK root (a folder holding dotnet and sdk/) as a custom root, the same effect as adding one under Tools > Options > .NET SDK, so it appears in od.sdk.list. Validated the way the Options page validates it")]
		public static string AddCustomDotNetSdkRoot(string rootPath)
		{
			if (!DotNetSdkService.TryDescribeCustomRoot(rootPath, out var sdk, out string error))
				return JsonSerializer.Serialize(new { success = false, error });
			// The validated, normalised root - what the Options page stores - not the caller's raw string.
			DotNetSdkService.AddCustomRoot(sdk.RootPath);
			return JsonSerializer.Serialize(new { success = true, sdk = new { sdk.Label, sdk.RootPath, sdk.HighestSdkVersion } });
		}

		[DevFlowAction("od.sdk.remove-custom-root", Description = "Remove a custom .NET SDK root added with od.sdk.add-custom-root (or Tools > Options > .NET SDK)")]
		public static string RemoveCustomDotNetSdkRoot(string rootPath)
		{
			// Match by directory (trailing separators, "..", separator style), then remove the stored
			// spelling, because RemoveCustomRoot compares raw strings.
			var stored = DotNetSdkService.CustomRoots.Where(r => DotNetSdkService.SameRoot(r, rootPath)).ToList();
			foreach (var root in stored)
				DotNetSdkService.RemoveCustomRoot(root);
			return JsonSerializer.Serialize(new { success = true, removed = stored.Count });
		}

		[DevFlowAction("od.update.check", Description = "Check for OpenDevelop updates on GitHub (lextudio/OpenDevelop latest release). Returns the running version, the tag of the latest published release, whether an update is available, and the download URL. No published release yet is reported as updateAvailable=false; network/parse failures set checkFailed")]
		public static async Task<string> CheckForUpdateAsync()
		{
			try {
				var settings = new ICSharpCode.SharpDevelop.Updates.UpdateSettings();
				var latest = await ICSharpCode.SharpDevelop.Updates.UpdateService.GetLatestVersionAsync();
				bool available = ICSharpCode.SharpDevelop.Updates.UpdateService.IsNewer(latest);
				return JsonSerializer.Serialize(new {
					currentVersion = ICSharpCode.SharpDevelop.Updates.AppUpdateService.CurrentVersion.ToString(),
					assemblyVersion = typeof(ICSharpCode.SharpDevelop.Updates.UpdateService).Assembly.GetName().Version?.ToString(),
					latestVersion = latest?.Tag,
					updateAvailable = available,
					downloadUrl = available ? latest.DownloadUrl : null,
					automaticCheckEnabled = settings.AutomaticUpdateCheckEnabled
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new {
					currentVersion = ICSharpCode.SharpDevelop.Updates.AppUpdateService.CurrentVersion.ToString(),
					assemblyVersion = typeof(ICSharpCode.SharpDevelop.Updates.UpdateService).Assembly.GetName().Version?.ToString(),
					checkFailed = true,
					error = ex.Message
				});
			}
		}

		[DevFlowAction("od.sdk-analyzer-option", Description = "Load the Projects and Solutions options panel, optionally change the SDK analyzer checkbox and save it, then report the persisted value")]
		public static string SdkAnalyzerOption(string enabled = null)
		{
			try {
				var panel = new ICSharpCode.SharpDevelop.Gui.OptionPanels.ProjectAndSolutionOptions();
				panel.LoadOptions();
				var check = panel.FindName("sdkAnalyzersCheckBox") as System.Windows.Controls.CheckBox;
				if (check == null) return JsonSerializer.Serialize(new { success = false, error = "SDK analyzer checkbox not found" });
				bool? loaded = check.IsChecked;
				bool saved = true;
				if (enabled != null) {
					check.IsChecked = string.Equals(enabled, "true", StringComparison.OrdinalIgnoreCase);
					saved = panel.SaveOptions();
				}
				return JsonSerializer.Serialize(new { success = saved, loaded, value = ICSharpCode.SharpDevelop.Project.ResolvedAnalyzerPaths.IncludeSdkCodeQualityAnalyzers });
			} catch (Exception ex) { return JsonSerializer.Serialize(new { success = false, error = ex.ToString() }); }
		}

		[DevFlowAction("od.mac-window-integration", Description = "macOS deep integration (fused title bar and native menu bar). Builds the real Tools > Options panel, loads it, optionally sets its check box to <enabled> (true/false) and the translucent-window check box to <backdrop> (true/false) and saves it exactly as the options dialog does, then reports what the window did: whether it is fused, whether the native menu bar is active, the in-window menu, the drawn title, the strip insets, the requested and actual material and the background each surface paints. Call without an argument to only read the state.")]
		public static string MacWindowIntegrationState(string enabled = null, string backdrop = null, string material = null)
		{
			try {
				var panel = new ICSharpCode.SharpDevelop.Gui.OptionPanels.MacWindowIntegrationPanel();
				panel.LoadOptions();
				var check = panel.FindName("enableCheckBox") as System.Windows.Controls.CheckBox;
				bool? loaded = check?.IsChecked;
				var backdropCheck = panel.FindName("backdropCheckBox") as System.Windows.Controls.CheckBox;
				bool save = false;
				if (!string.IsNullOrEmpty(enabled) && check != null && check.IsEnabled) {
					check.IsChecked = string.Equals(enabled, "true", StringComparison.OrdinalIgnoreCase);
					save = true;
				}
				if (!string.IsNullOrEmpty(backdrop) && backdropCheck != null && check?.IsEnabled == true) {
					backdropCheck.IsChecked = string.Equals(backdrop, "true", StringComparison.OrdinalIgnoreCase);
					save = true;
				}
				// The material (Mica, MicaAlt, Acrylic or ThinAcrylic) is chosen in the panel's own list, like a user would.
				if (!string.IsNullOrEmpty(material) && panel.FindName("materialComboBox") is System.Windows.Controls.ComboBox materialCombo && check?.IsEnabled == true) {
					materialCombo.SelectedValue = material;
					save = true;
				}
				if (save)
					panel.SaveOptions();
				// The property handler runs synchronously; give the dispatcher one turn for the native bar.
				System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
				var state = (SD.Workbench as ICSharpCode.SharpDevelop.Workbench.WpfWorkbench)?.DescribeMacWindowIntegration();
				return JsonSerializer.Serialize(new { success = true, panelLoadedChecked = loaded, panelCheckBoxEnabled = check?.IsEnabled, state });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.Message });
			}
		}

		[DevFlowAction("od.menu.invoke", Description = "Instantiate a registered AbstractMenuCommand/ICommand by its fully-qualified class name (the same string used in a MenuItem's class= attribute in an .addin file) and call Execute(null) on it, bypassing the actual menu click. Lets DevFlow/integration tests exercise Help-menu-style commands (e.g. ICSharpCode.SharpDevelop.Commands.CheckForUpdates) headlessly, since there's no generic 'click this menu item' action")]
		public static string InvokeMenuCommand(string className)
		{
			try {
				Type type = AppDomain.CurrentDomain.GetAssemblies()
					.Select(a => { try { return a.GetType(className, throwOnError: false); } catch { return null; } })
					.FirstOrDefault(t => t != null);
				if (type == null)
					return JsonSerializer.Serialize(new { success = false, error = "Type not found: " + className });

				// A command of the IDE itself runs here, so its effect is there when this action returns; a menu item queues it.
				if (typeof(ICSharpCode.SharpDevelop.Extensibility.MainThreadCommand).IsAssignableFrom(type)) {
					((ICSharpCode.SharpDevelop.Extensibility.MainThreadCommand)Activator.CreateInstance(type)).Run();
					return JsonSerializer.Serialize(new { success = true, type = type.FullName });
				}
				if (typeof(global::OpenDevelop.Extensibility.Commands.Command).IsAssignableFrom(type)) {
					// An extension command: the IDE creates its adapter, which runs it as a menu item does.
					CommandWrapper.AddInTypeCommandCreator(type).Execute(null);
					return JsonSerializer.Serialize(new { success = true, type = type.FullName });
				}
				if (!(Activator.CreateInstance(type) is System.Windows.Input.ICommand command))
					return JsonSerializer.Serialize(new { success = false, error = "Type does not implement ICommand: " + className });

				command.Execute(null);
				return JsonSerializer.Serialize(new { success = true, type = type.FullName });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.Message });
			}
		}

		[DevFlowAction("od.notification.status", Description = "Inspect the shell-wide notification banner's current state (IsVisible/Message/ActionText) - see doc/technotes/ilspy.md 'Follow-on infrastructure: a shell-wide notification banner'. Used to verify a caller's SD.Services.GetService(typeof(INotificationHost)).Show(...) call actually reached the live banner instance")]
		public static string GetNotificationStatus()
		{
			var host = SD.Services.GetService(typeof(INotificationHost)) as NotificationBannerViewModel;
			if (host == null)
				return JsonSerializer.Serialize(new { found = false });

			return JsonSerializer.Serialize(new {
				found = true,
				isVisible = host.IsVisible,
				message = host.Message,
				actionText = host.ActionText,
				hasAction = host.HasAction
			});
		}

		[DevFlowAction("od.solution.save", Description = "Save the current solution file (the same write the IDE performs) and report its path")]
		public static string SaveSolution()
		{
			try {
				var solution = SD.ProjectService.CurrentSolution;
				if (solution == null)
					return JsonSerializer.Serialize(new { success = false, error = "No solution is open." });
				solution.Save();
				return JsonSerializer.Serialize(new { success = true, file = solution.FileName.ToString() });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.solution.save-filter", Description = "Write a Visual Studio solution filter (.slnf) naming the current solution and the projects that are loaded right now")]
		public static string SaveSolutionFilter(string path)
		{
			try {
				var solution = SD.ProjectService.CurrentSolution;
				if (solution == null)
					return JsonSerializer.Serialize(new { success = false, error = "No solution is open." });
				solution.SaveSolutionFilter(FileName.Create(path));
				return JsonSerializer.Serialize(new { success = true, file = path });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.project.load-state", Description = "Report the load state of the solution project at a path: its concrete project type (MSBuildBasedProject, UnloadedProject, ErrorProject, MissingProject) and whether the solution's per-user preferences record it as unloaded")]
		public static string GetProjectLoadState(string path)
		{
			try {
				var solution = SD.ProjectService.CurrentSolution;
				var project = solution?.Projects.FirstOrDefault(candidate =>
					string.Equals(candidate.FileName.ToString(), path, StringComparison.OrdinalIgnoreCase));
				if (project == null)
					return JsonSerializer.Serialize(new { found = false });
				return JsonSerializer.Serialize(new {
					found = true,
					type = project.GetType().Name,
					isUnloaded = project is UnloadedProject,
					recordedAsUnloaded = solution.IsProjectUnloaded(project.FileName),
					projectCount = solution.Projects.Count
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { found = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.project.unload", Description = "Unload the solution project at a path: replace it with an UnloadedProject placeholder, record the state in the solution's per-user preferences and refresh the Project Browser")]
		public static string UnloadProject(string path, string documents = "cancel")
		{
			try {
				var project = FindCurrentSolutionProject(path);
				if (project == null)
					return JsonSerializer.Serialize(new { success = false, error = "No project at " + path });
				var policy = documents?.ToLowerInvariant() switch {
					"save" => UnloadDocumentPolicy.Save,
					"prompt" => UnloadDocumentPolicy.Prompt,
					_ => UnloadDocumentPolicy.Cancel
				};
				bool unloaded = SD.ProjectService.UnloadProject(project, policy);
				return JsonSerializer.Serialize(new { success = unloaded });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.project.reload", Description = "Reload an unloaded, failed or missing solution project at a path: load the project file again, replace the placeholder in place and clear the recorded unloaded state")]
		public static string ReloadProject(string path)
		{
			try {
				var project = FindCurrentSolutionProject(path);
				if (project == null)
					return JsonSerializer.Serialize(new { success = false, error = "No project at " + path });
				bool reloaded = SD.ProjectService.ReloadProject(project);
				return JsonSerializer.Serialize(new { success = reloaded });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		static IProject FindCurrentSolutionProject(string path)
		{
			return SD.ProjectService.CurrentSolution?.Projects.FirstOrDefault(candidate =>
				string.Equals(candidate.FileName.ToString(), path, StringComparison.OrdinalIgnoreCase));
		}

		[DevFlowAction("od.open-files", Description = "List every file the IDE currently has open, with its dirty flag")]
		public static string GetOpenFiles()
		{
			return JsonSerializer.Serialize(new {
				files = SD.FileService.OpenedFiles.Select(file => new {
					file = file.FileName?.ToString(),
					isDirty = file.IsDirty
				}).ToArray()
			});
		}

		[DevFlowAction("od.solution.unloaded-projects", Description = "List the solution-relative project paths recorded as unloaded in the solution's per-user preferences")]
		public static string GetUnloadedProjects()
		{
			if (SD.ProjectService.CurrentSolution is not Solution solution)
				return JsonSerializer.Serialize(new { success = false, error = "No solution is open." });
			return JsonSerializer.Serialize(new {
				success = true,
				projects = solution.UnloadedProjectKeys
			});
		}

		[DevFlowAction("od.open-solution", Description = "Open a solution or project file by path (bypasses the native Open dialog); returns once it is loaded, while the UI stays responsive")]
		public static async System.Threading.Tasks.Task<string> OpenSolution(string path)
		{
			try {
				bool ok = await SD.ProjectService.OpenSolutionOrProjectAsync(FileName.Create(path));
				return JsonSerializer.Serialize(new { success = ok, currentSolution = SD.ProjectService.CurrentSolution?.FileName?.ToString() });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.open-solution-begin", Description = "Start opening a solution and return immediately (the load continues in the background; poll od.solution.status). DevFlow runs one UI action at a time, so this is what lets a caller observe the UI while a solution loads")]
		public static string OpenSolutionBegin(string path)
		{
			try {
				// Deliberately not awaited: returning before the load is the point of this action. The task
				// never faults (the service reports its own errors), so nothing is left unobserved.
				_ = SD.ProjectService.OpenSolutionOrProjectAsync(FileName.Create(path));
				return JsonSerializer.Serialize(new { success = true, started = true });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.project.dependency-context", Description = "Diagnostic: mirrors UnoDesignRuntimeHost.ProjectDependencyContext for a given source file - the owning project, its OutputAssemblyFullPath, and whether the derived runtimeconfig/deps files exist on disk")]
		public static string ProjectDependencyContext(string fileName)
		{
			try {
				var project = SD.ProjectService.FindProjectContainingFile(ICSharpCode.Core.FileName.Create(fileName));
				if (project == null)
					return JsonSerializer.Serialize(new { success = true, projectFound = false });
				var outputAssembly = project.OutputAssemblyFullPath?.ToString();
				string runtimeConfig = null, depsFile = null;
				bool runtimeConfigExists = false, depsFileExists = false;
				if (!string.IsNullOrEmpty(outputAssembly)) {
					runtimeConfig = CompilableProject.GetFileBesideOutput(outputAssembly, ".runtimeconfig.json");
					depsFile = CompilableProject.GetFileBesideOutput(outputAssembly, ".deps.json");
					runtimeConfigExists = System.IO.File.Exists(runtimeConfig);
					depsFileExists = System.IO.File.Exists(depsFile);
				}
				return JsonSerializer.Serialize(new {
					success = true,
					projectFound = true,
					projectName = project.Name,
					outputAssembly,
					outputAssemblyExists = !string.IsNullOrEmpty(outputAssembly) && System.IO.File.Exists(outputAssembly),
					runtimeConfig,
					runtimeConfigExists,
					depsFile,
					depsFileExists
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.solution.status", Description = "Get the currently open solution's file path (null when no solution is open) and the solution being loaded in the background, if any")]
		public static string GetSolutionStatus()
		{
			var solution = SD.ProjectService.CurrentSolution;
			return JsonSerializer.Serialize(new {
				path = solution?.FileName?.ToString(),
				filter = solution?.FilterFileName?.ToString(),
				filterMissingProjects = (solution as Solution)?.FilterMissingProjects,
				loading = SD.ProjectService.LoadingSolution?.ToString(),
				startupProject = solution?.StartupProject?.Name,
				currentProject = SD.ProjectService.CurrentProject?.Name,
				currentProjectType = SD.ProjectService.CurrentProject?.GetType().Name,
				showUnloadedProjects = OpenDevelopMefHost.ExportProvider.GetExportedValue<ICSharpCode.SharpDevelop.Services.ProjectBrowserViewModel>().ShowUnloadedProjects,
			});
		}

		[DevFlowAction("od.close-solution", Description = "Close the current solution without prompting (also cancels or invalidates a background load in progress)")]
		public static string CloseSolution()
		{
			try {
				return JsonSerializer.Serialize(new { success = SD.ProjectService.CloseSolution(allowCancel: false) });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.shutdown", Description = "Close the main window as the user does (File > Exit); the IDE saves its state and ends after this has answered. In test mode questions about unsaved files are answered without a dialog")]
		public static string Shutdown()
		{
			SD.MainThread.InvokeAsyncAndForget(() => { SD.ShutdownService.Shutdown(); }, System.Windows.Threading.DispatcherPriority.Background);
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.save-state", Description = "Write settings, recent files, solution preferences, layout and window place now, as a platform does that may end the IDE without asking (IShutdownService.SaveState)")]
		public static string SaveState()
		{
			return SD.MainThread.InvokeIfRequired(() => {
				SD.ShutdownService.SaveState();
				return JsonSerializer.Serialize(new { success = true, configDirectory = SD.PropertyService.ConfigDirectory.ToString() });
			});
		}

		[DevFlowAction("od.test.solution-publish-delay", Description = "Test only: delay (ms) between a finished background solution build and its publication on the UI thread; 0 turns it off")]
		public static string SetSolutionPublishDelay(int milliseconds)
		{
			ICSharpCode.SharpDevelop.Project.SolutionLoadOptions.TestPublishDelay = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));
			return JsonSerializer.Serialize(new { success = true, milliseconds = Math.Max(0, milliseconds) });
		}

		[DevFlowAction("od.solution.set-configuration", Description = "Set the solution's active configuration/platform (e.g. 'Debug-Unpackaged', 'ARM64'), the same effect as the Standard toolbar's configuration/platform combos - each project's own build type/platform then follows the solution's per-project mapping")]
		public static string SetSolutionConfiguration(string configuration, string platform)
		{
			var solution = SD.ProjectService.CurrentSolution;
			if (solution == null)
				return JsonSerializer.Serialize(new { success = false, error = "No solution is open." });
			try {
				solution.ActiveConfiguration = new ICSharpCode.SharpDevelop.Project.ConfigurationAndPlatform(configuration, platform);
				return JsonSerializer.Serialize(new { success = true, activeConfiguration = solution.ActiveConfiguration.ToString() });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.solution-tree", Description = "Get the current solution's project/file tree, as seen by Solution Explorer")]
		public static string GetSolutionTree()
		{
			var solution = SD.ProjectService.CurrentSolution;
			if (solution == null)
				return JsonSerializer.Serialize(new { solutionFile = (string)null, projects = Array.Empty<object>() });

			var projects = solution.Projects.Select(p => new {
				name = p.Name,
				type = p.GetType().Name,
				fileName = p.FileName != null ? p.FileName.ToString() : null,
				// ProjectDisplayItems (not the raw p.Items snapshot) since SDK-style projects don't
				// list their (implicitly-globbed) Compile items in p.Items at all - only MSBuild
				// evaluation sees them. This is the same source Solution Explorer's own tree uses
				// (SharpDevelopProjectTreeProvider.AddProjectContentNodes), so this action reflects
				// what the UI actually shows.
				files = ICSharpCode.SharpDevelop.Services.ProjectDisplayItems.GetProjectDisplayItems(p)
					.Select(i => i.PhysicalPath)
					.ToArray()
			}).ToArray();

			return JsonSerializer.Serialize(new {
				solutionFile = solution.FileName != null ? solution.FileName.ToString() : null,
				filter = solution.FilterFileName?.ToString(),
				projects
			});
		}

		[DevFlowAction("od.project-browser-state", Description = "Inspect the real hierarchical Projects pad tree and its scrolling policy")]
		public static async Task<string> GetProjectBrowserState(string projectName)
		{
			var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<ICSharpCode.SharpDevelop.Services.ProjectBrowserViewModel>();
			await viewModel.WaitForCurrentRefreshAsync();
			var projectNode = FindNode(viewModel.RootNodes, node =>
				node.Kind == ICSharpCode.SharpDevelop.Services.ProjectBrowserNodeKind.Project
				&& string.Equals(node.Name, projectName, StringComparison.OrdinalIgnoreCase));
			if (projectNode == null)
				return JsonSerializer.Serialize(new { success = false, error = "No project named '" + projectName + "'." });
			var tree = FindLogicalDescendants<System.Windows.Controls.TreeView>(viewModel.Content as DependencyObject).FirstOrDefault();
			return JsonSerializer.Serialize(new {
				success = true,
				verticalScrollBarVisibility = tree == null ? null : ScrollViewer.GetVerticalScrollBarVisibility(tree).ToString(),
				project = SerializeProjectBrowserNode(projectNode)
			});
		}

		static object SerializeProjectBrowserNode(ICSharpCode.SharpDevelop.Services.ProjectBrowserNodeModel node) => new {
			name = node.Name,
			kind = node.Kind.ToString(),
			expanded = node.IsExpanded,
			children = node.Children.Select(SerializeProjectBrowserNode).ToArray()
		};

		[DevFlowAction("od.project-context-menu", Description = "Build a project node's real AddIn-tree context menu and return its visible item labels")]
		public static async Task<string> GetProjectContextMenu(string projectName)
		{
			try {
				var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<ICSharpCode.SharpDevelop.Services.ProjectBrowserViewModel>();
				await viewModel.WaitForCurrentRefreshAsync();
				var projectNode = FindNode(viewModel.RootNodes, node =>
					node.Kind == ICSharpCode.SharpDevelop.Services.ProjectBrowserNodeKind.Project
					&& string.Equals(node.Name, projectName, StringComparison.OrdinalIgnoreCase));
				if (projectNode == null)
					return JsonSerializer.Serialize(new { success = false, error = "No project named '" + projectName + "'." });

				// Use the same selection and menu paths as the real WPF Project Browser. Besides
				// testing menu registration, this catches regressions in CurrentProject routing.
				var descendant = FindNode(projectNode.Children, node => true);
				if (descendant != null)
					viewModel.SelectedNode = descendant;
				var descendantCurrentProject = SD.ProjectService.CurrentProject?.Name;
				viewModel.SelectedNode = projectNode;
				var context = projectNode.ToContext();
				// CreateContextMenu fills its Items when WPF raises Opened. Build those same
				// AddIn-tree items directly so this headless probe does not depend on a popup.
				var items = ICSharpCode.Core.Presentation.MenuService.CreateMenuItems(
					null, context, context.ContextMenuPath, "ContextMenu");
				var labels = FlattenMenuLabels(items).ToArray();
				return JsonSerializer.Serialize(new {
					success = true,
					currentProject = SD.ProjectService.CurrentProject?.Name,
					descendantCurrentProject,
					labels
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		static ICSharpCode.SharpDevelop.Services.ProjectBrowserNodeModel FindNode(
			IEnumerable<ICSharpCode.SharpDevelop.Services.ProjectBrowserNodeModel> nodes,
			Func<ICSharpCode.SharpDevelop.Services.ProjectBrowserNodeModel, bool> predicate)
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

		static IEnumerable<string> FlattenMenuLabels(IEnumerable items)
		{
			foreach (var item in items.OfType<MenuItem>()) {
				if (item.Visibility != Visibility.Visible)
					continue;
				var label = item.Header?.ToString();
				if (!string.IsNullOrWhiteSpace(label))
					yield return label;
				foreach (var child in FlattenMenuLabels(item.Items))
					yield return child;
			}
		}

		static IEnumerable<T> FindLogicalDescendants<T>(DependencyObject root) where T : DependencyObject
		{
			if (root == null)
				yield break;
			foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()) {
				if (child is T match)
					yield return match;
				foreach (var descendant in FindLogicalDescendants<T>(child))
					yield return descendant;
			}
		}

		[DevFlowAction("od.close-active-view", Description = "Close the active document without prompting")]
		public static string CloseActiveView()
		{
			var window = SD.Workbench.ActiveViewContent?.WorkbenchWindow;
			window?.CloseWindow(force: true);
			return JsonSerializer.Serialize(new { success = window != null });
		}

		[DevFlowAction("od.close-all-document-views", Description = "Close every open document window without prompting, leaving pads intact")]
		public static string CloseAllDocumentViews()
		{
			// ActiveViewContent is a cache maintained by AvalonDock selection notifications.  During
			// a large test run it can point at a just-closed tab while other document windows remain
			// alive in background panes.  Iterate the workbench's authoritative window collection
			// instead of repeatedly closing whichever cached window happens to be active.
			var windows = SD.Workbench.WorkbenchWindowCollection.ToArray();
			foreach (var window in windows)
				window.CloseWindow(force: true);
			return JsonSerializer.Serialize(new { success = true, closed = windows.Length });
		}

		[DevFlowAction("od.dock.close-document", Description = "Close the active document through its dock PaneModel.CloseCommand - the exact code path the document tab's X button uses (IPaneModelHost.Remove -> CloseWindow), unlike od.close-active-view which forces the close")]
		public static string CloseDocumentViaDock()
		{
			var window = SD.Workbench.ActiveViewContent?.WorkbenchWindow;
			if (window == null)
				return JsonSerializer.Serialize(new { success = false, error = "no active document" });
			var command = (window as ICSharpCode.ILSpy.ViewModels.PaneModel)?.CloseCommand;
			if (command == null)
				return JsonSerializer.Serialize(new { success = false, error = "active view has no dock close command" });
			if (!command.CanExecute(null))
				return JsonSerializer.Serialize(new { success = false, error = "close command not executable" });
			command.Execute(null);
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.open-file", Description = "Open a file in the editor by path (bypasses the native Open dialog)")]
		public static string OpenFile(string path)
		{
			var viewContent = SD.FileService.OpenFile(FileName.Create(path));
			return JsonSerializer.Serialize(new {
				opened = viewContent != null,
				viewContentType = viewContent != null ? viewContent.GetType().FullName : null
			});
		}

		[DllImport("user32.dll")] static extern IntPtr WindowFromPoint(NativePoint point);
		[DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int max);
		[StructLayout(LayoutKind.Sequential)] struct NativePoint { public int X, Y; }

		[DevFlowAction("od.ui.hit-test-screen", Description = "Report what is under a screen point: the native window (class, owning process) that would receive a click there, and the WPF element chain hit-tested in every presentation source (main window and popups) containing the point. For diagnosing pointer-driven tests whose click lands somewhere unexpected.")]
		public static string HitTestScreen(double x, double y)
		{
			object native = null;
			if (OperatingSystem.IsWindows()) {
				var hwnd = WindowFromPoint(new NativePoint { X = (int)Math.Round(x), Y = (int)Math.Round(y) });
				var className = new System.Text.StringBuilder(256);
				GetClassName(hwnd, className, className.Capacity);
				GetWindowThreadProcessId(hwnd, out var processId);
				native = new { hwnd = hwnd.ToInt64(), className = className.ToString(), processId, ownProcess = processId == Environment.ProcessId };
			}
			var hits = new List<object>();
			foreach (PresentationSource source in PresentationSource.CurrentSources) {
				if (source.RootVisual is not UIElement root || !root.IsVisible)
					continue;
				Point local;
				try { local = root.PointFromScreen(new Point(x, y)); } catch (InvalidOperationException) { continue; }
				if (local.X < 0 || local.Y < 0 || local.X > root.RenderSize.Width || local.Y > root.RenderSize.Height)
					continue;
				var chain = new List<string>();
				for (DependencyObject d = root.InputHitTest(local) as DependencyObject; d != null && chain.Count < 12;
				     d = System.Windows.Media.VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d))
					chain.Add(d.GetType().Name + (d is FrameworkElement { Name: { Length: > 0 } name } ? "#" + name : ""));
				hits.Add(new { source = root.GetType().Name, x = Math.Round(local.X), y = Math.Round(local.Y), chain });
			}
			return JsonSerializer.Serialize(new { success = true, native, wpf = hits });
		}

		[DevFlowAction("od.activate-secondary-view", Description = "Activate a file's secondary view by its full CLR type name. This forces the selected designer's real LoadInternal lifecycle (including any OOP host startup) rather than merely creating the secondary tab.")]
		public static string ActivateSecondaryView(string path, string typeName)
		{
			var viewContent = SD.FileService.GetOpenFile(FileName.Create(path)) ?? SD.FileService.OpenFile(FileName.Create(path));
			var window = viewContent?.WorkbenchWindow;
			if (window == null)
				return JsonSerializer.Serialize(new { success = false, error = "No workbench window for " + path });
			var index = window.ViewContents.ToList().FindIndex(candidate => string.Equals(candidate.GetType().FullName, typeName, StringComparison.Ordinal));
			if (index < 0)
				return JsonSerializer.Serialize(new { success = false, error = "Secondary view was not found.", views = window.ViewContents.Select(candidate => candidate.GetType().FullName).ToArray() });
			window.SwitchView(index);
			window.SelectWindow();
			return JsonSerializer.Serialize(new { success = true, typeName = window.ViewContents[index].GetType().FullName, viewCount = window.ViewContents.Count });
		}

		[DevFlowAction("od.editor.split-status", Description = "Spike: report the side-by-side source/designer split for the active document - whether it is active, which view is focused, and the screen rectangles of the designer pane, the splitter and the source pane.")]
		public static string SplitStatus()
		{
			var window = SD.Workbench.ViewContentCollection
				.Select(vc => vc.WorkbenchWindow)
				.Where(w => w != null)
				.Distinct()
				.OfType<ICSharpCode.SharpDevelop.Workbench.AvalonWorkbenchWindow>()
				.FirstOrDefault(w => w.SplitViewActive || w.SplitViewFloating);
			if (window == null)
				return JsonSerializer.Serialize(new { success = false, error = "no window is in split view" });

			object? Rect(System.Windows.FrameworkElement? element)
			{
				if (element == null || !element.IsVisible)
					return null;
				var topLeft = element.PointToScreen(new System.Windows.Point(0, 0));
				return new {
					x = Math.Round(topLeft.X),
					y = Math.Round(topLeft.Y),
					width = Math.Round(element.ActualWidth),
					height = Math.Round(element.ActualHeight)
				};
			}

			return JsonSerializer.Serialize(new {
				success = true,
				splitActive = window.SplitViewActive,
				floating = window.SplitViewFloating,
				horizontal = window.SplitViewHorizontal,
				secondCollapsed = window.SplitViewSecondCollapsed,
				activeIndex = window.SplitViewIndex,
				viewCount = window.ViewContents.Count,
				designerPane = Rect(window.SplitViewTopHost),
				splitter = Rect(window.SplitViewBar),
				sourcePane = Rect(window.SplitViewBottomHost),
				designerType = window.SplitViewTopHost?.Content?.GetType().FullName,
				sourceType = window.SplitViewBottomHost?.Content?.GetType().FullName
			});
		}

		[DevFlowAction("od.editor.split-bar-snapshot", Description = "Render the split bar of the active document (tabs, swap, pop-out, orientation and collapse/expand buttons) to a PNG file, to check its chrome in each state.")]
		public static string SplitBarSnapshot(string path)
		{
			var window = SD.Workbench.ViewContentCollection
				.Select(vc => vc.WorkbenchWindow)
				.Where(w => w != null)
				.Distinct()
				.OfType<ICSharpCode.SharpDevelop.Workbench.AvalonWorkbenchWindow>()
				.FirstOrDefault(w => w.SplitViewActive);
			var bar = window?.SplitViewBar;
			if (bar == null || bar.ActualWidth < 1 || bar.ActualHeight < 1)
				return JsonSerializer.Serialize(new { success = false, error = "no visible split bar" });

			const double scale = 2;   // enough pixels to tell the icons apart
			var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
				(int)Math.Ceiling(bar.ActualWidth * scale), (int)Math.Ceiling(bar.ActualHeight * scale),
				96 * scale, 96 * scale, System.Windows.Media.PixelFormats.Pbgra32);
			// Render through a VisualBrush: Render(bar) would apply the bar's offset in its parent
			// grid and draw it outside the bitmap.
			var drawing = new System.Windows.Media.DrawingVisual();
			using (var context = drawing.RenderOpen())
				context.DrawRectangle(new System.Windows.Media.VisualBrush(bar), null,
					new System.Windows.Rect(0, 0, bar.ActualWidth, bar.ActualHeight));
			bitmap.Render(drawing);
			var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
			encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
			using (var stream = System.IO.File.Create(path))
				encoder.Save(stream);
			return JsonSerializer.Serialize(new { success = true, path, width = bitmap.PixelWidth, height = bitmap.PixelHeight });
		}

		[DevFlowAction("od.editor.split-command", Description = "Invoke one of the split-bar buttons for the active document: 'orient' (toggle stacked/side-by-side), 'swap' (exchange the panes), 'popout' (move the bottom/right view to its own window), 'collapse' (fold the bottom/right view against the edge, or expand it again). Same code path the VS-style split-bar buttons run.")]
		public static string SplitCommand(string command)
		{
			var window = SD.Workbench.ViewContentCollection
				.Select(vc => vc.WorkbenchWindow)
				.Where(w => w != null)
				.Distinct()
				.OfType<ICSharpCode.SharpDevelop.Workbench.AvalonWorkbenchWindow>()
				.FirstOrDefault(w => w.SplitViewActive || w.SplitViewFloating);
			if (window == null)
				return JsonSerializer.Serialize(new { success = false, error = "no window is in split view" });

			switch ((command ?? "").Trim().ToLowerInvariant())
			{
				case "orient": window.ToggleSplitOrientation(); break;
				case "swap": window.SwapSplitPanes(); break;
				case "popout": window.PopOutSecondPane(); break;
				case "collapse": window.ToggleSecondPaneCollapsed(); break;
				default:
					return JsonSerializer.Serialize(new { success = false, error = "unknown command: " + command, known = new[] { "orient", "swap", "popout", "collapse" } });
			}
			return JsonSerializer.Serialize(new {
				success = true,
				command,
				splitActive = window.SplitViewActive,
				floating = window.SplitViewFloating,
				horizontal = window.SplitViewHorizontal,
				secondCollapsed = window.SplitViewSecondCollapsed
			});
		}

		[DevFlowAction("od.editor.navigation-bar", Description = "Report whether the active editor shows the type/member navigation combo (QuickClassBrowser) - it must be absent for XAML markup files.")]
		public static string NavigationBar()
		{
			var control = SD.Workbench.ActiveViewContent?.Control as System.Windows.DependencyObject;
			if (control == null)
				return JsonSerializer.Serialize(new { success = false, error = "no active editor control" });

			string? found = null;
			var queue = new Queue<System.Windows.DependencyObject>();
			queue.Enqueue(control);
			while (queue.Count > 0 && found == null)
			{
				var node = queue.Dequeue();
				if (node.GetType().Name.Contains("QuickClassBrowser", StringComparison.Ordinal))
				{
					found = node.GetType().FullName;
					break;
				}
				var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);
				for (int i = 0; i < count; i++)
					queue.Enqueue(System.Windows.Media.VisualTreeHelper.GetChild(node, i));
			}

			return JsonSerializer.Serialize(new {
				success = true,
				file = SD.Workbench.ActiveViewContent?.PrimaryFile?.FileName?.ToString(),
				controller = SD.Workbench.ActiveViewContent?.GetType().FullName,
				navigationBar = found
			});
		}

		// Every mouse-down the main window actually receives, newest last. Recorded synchronously in
		// the handler, so unlike a "last pick" field owned by some feature there is no staleness and
		// no chance of reading the previous gesture's value.
		//
		// What makes it worth having: it pairs the SCREEN point a caller injected at with the point
		// WPF really saw. Any systematic error between the two - the reason a press can be reported
		// as delivered while the intended element never sees it - is then a simple subtraction
		// rather than a guess, and two entries are enough to separate a translation from a scale.
		static readonly List<string> pointerEvents = new();
		// The mouse-ups, apart from the mouse-downs that callers count: a click needs both, and the release can get lost too.
		static readonly List<string> pointerReleases = new();
		static bool pointerEventHookInstalled;

		[DevFlowAction("od.pointer-events", Description = "Every mouse-down the main window has received since the last reset, as 'windowX,windowY element' - the point WPF actually saw, recorded synchronously in a PreviewMouseDown handler. The mouse-ups are listed apart as 'releases' (count and events are the mouse-downs only), so a lost release can be told from a click at the wrong place. Pass reset=true to clear both lists first (do that before each injection so a reading can never be a stale one). Use with a known injected SCREEN point to measure the screen-to-window mapping directly: if an injection produces no entry at all it never reached the window, and if it produces an entry at an unexpected point the coordinate conversion is wrong rather than the input path.")]
		public static string PointerEvents(bool reset)
		{
			var mainWindow = System.Windows.Application.Current?.MainWindow;
			if (mainWindow == null)
				return JsonSerializer.Serialize(new { success = false, error = "No main window" });

			if (!pointerEventHookInstalled) {
				void Record(List<string> log, System.Windows.Input.MouseButtonEventArgs e)
				{
					var point = e.GetPosition(mainWindow);
					log.Add($"{point.X:F1},{point.Y:F1} {(e.OriginalSource as System.Windows.DependencyObject)?.GetType().Name ?? "<none>"}");
					while (log.Count > 64)
						log.RemoveAt(0);
				}
				mainWindow.PreviewMouseDown += (_, e) => Record(pointerEvents, e);
				mainWindow.PreviewMouseUp += (_, e) => Record(pointerReleases, e);
				pointerEventHookInstalled = true;
			}

			if (reset) {
				pointerEvents.Clear();
				pointerReleases.Clear();
				return JsonSerializer.Serialize(new { success = true, reset = true, events = Array.Empty<string>() });
			}
			// PointToScreen(0,0) IS the client origin the screen<->window conversion applies. Reported
			// alongside the events so one call shows both what the conversion claims and what an
			// injection actually produced: if the events say a press at screen S arrived at window W,
			// then this must equal S - W, and any disagreement is the conversion's error, measured
			// rather than inferred.
			var origin = mainWindow.PointToScreen(new System.Windows.Point(0, 0));
			return JsonSerializer.Serialize(new {
				success = true,
				count = pointerEvents.Count,
				clientOrigin = new { origin.X, origin.Y },
				windowLeftTop = new { mainWindow.Left, mainWindow.Top },
				events = pointerEvents.ToArray(),
				releases = pointerReleases.ToArray()
			});
		}

		[DevFlowAction("od.pointer-target", Description = "Diagnose where a synthetic pointer at a SCREEN point will actually land: reports the WPF InputHitTest ancestor chain, the ProGPU GPU hit-test owner list with each owner's PortableVisualOwnerKind, and the owner ProGPU's own TrySelectPointerInputOwner picks as the input target. Use this whenever a press/click reports ok but the intended element never sees it - the two answers disagreeing is the signature of a shim-level pointer-targeting bug rather than a wrong coordinate.")]
		public static string PointerTarget(double screenX, double screenY)
		{
			var mainWindow = System.Windows.Application.Current?.MainWindow;
			if (mainWindow == null)
				return JsonSerializer.Serialize(new { success = false, error = "No main window" });

			var rootPoint = mainWindow.PointFromScreen(new System.Windows.Point(screenX, screenY));
			var wpfHit = mainWindow.InputHitTest(rootPoint) as System.Windows.DependencyObject;
			var wpfChain = PointerAncestors(wpfHit).Take(10).Select(DescribePointerNode).ToArray();

			if (!ProGpuWpfDiagnostics.TryHitTestOwners(mainWindow, rootPoint.X, rootPoint.Y, out var owners))
				return JsonSerializer.Serialize(new { success = true, rootPoint = new { rootPoint.X, rootPoint.Y }, wpfChain, gpuOwners = (object)null, note = "ProGPU GPU hit-test is unavailable for this window" });

			var gpuOwners = owners.Where(owner => owner != null).Select(DescribePointerNode).ToArray();
			ProGpuWpfDiagnostics.TryHitTestInputOwner(mainWindow, rootPoint.X, rootPoint.Y, out var selected);
			return JsonSerializer.Serialize(new {
				success = true,
				rootPoint = new { rootPoint.X, rootPoint.Y },
				wpfChain,
				gpuOwners,
				selected = selected == null ? null : DescribePointerNode(selected),
				// The tell: WPF says the point is inside X, but ProGPU hands the input to something
				// that is not X nor any descendant of it.
				selectedIsOnWpfChain = selected != null && PointerAncestors(wpfHit).Any(node => ReferenceEquals(node, selected))
			});
		}

		static string DescribePointerNode(object node)
		{
			var kind = node is System.Windows.IPortableVisualOwnerHost host ? host.PortableVisualOwnerKind.ToString() : "n/a";
			var name = node is System.Windows.FrameworkElement { Name.Length: > 0 } element ? "#" + element.Name : "";
			return $"{node.GetType().Name}{name}[{kind}]";
		}

		static IEnumerable<System.Windows.DependencyObject> PointerAncestors(System.Windows.DependencyObject node)
		{
			for (var current = node; current != null;
			     current = current is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(current) : null)
				yield return current;
		}

		[DevFlowAction("od.activate", Description = "Bring the main workbench window to the front and give it real OS keyboard/mouse focus - needed before any test drives cliclick-based synthetic mouse input (od.ui/actions/press,drag-move,release), since OD_TEST_MODE=1 sets ShowActivated=false so a normal test run never steals focus from the developer's foreground app. Mirrors AvalonDock's own avd.activate action (src/Libraries/AvalonDock/source/TestApp/MainWindow.xaml.cs)")]
		public static string ActivateMainWindow()
		{
			var mainWindow = System.Windows.Application.Current?.MainWindow;
			if (mainWindow == null)
				return JsonSerializer.Serialize(new { success = false, error = "No main window" });

			if (mainWindow.WindowState == System.Windows.WindowState.Minimized)
				mainWindow.WindowState = System.Windows.WindowState.Normal;
			mainWindow.Activate();
			mainWindow.Focus();
			// The window may already count as active, in which case Activate() raises no Activated
			// event and a file changed on disk in the meantime is never picked up. Apply it directly.
			ICSharpCode.SharpDevelop.Workbench.FileChangeWatcher.ApplyPendingExternalChanges();

			// Window.Activate()/Focus() only set WPF-internal IsActive bookkeeping - they don't by
			// themselves raise/focus the underlying native (GLFW-backed) OS window that cliclick's
			// CGEventPost injection actually targets. Drive the real native focus too, the same way
			// AvalonDock's TestApp (src/Libraries/AvalonDock/source/TestApp/MainWindow.xaml.cs,
			// e.g. line ~1394) reaches the native window for its own diagnostics: through
			// ProGpuWpfDiagnostics.TryGetWindowHost's SilkWindow.
			bool nativeFocused = false;
			if (ProGpuWpfDiagnostics.TryGetWindowHost(mainWindow, out var host) && host?.SilkWindow is { } silk)
			{
				silk.TopMost = true;
				silk.Focus();
				silk.TopMost = false;
				nativeFocused = true;
			}
			bool foregrounded = false;
			if (OperatingSystem.IsMacOS()) {
				// GLFW/Silk Focus() above only asks the window server to focus our window; it does
				// not make the PROCESS frontmost, and DevFlow's pointer actions inject through
				// CGEventPost, which the OS routes to the frontmost application. That is why every
				// synthetic-pointer test used to reach the designer with lastPick = "no click yet":
				// the events were delivered to whatever app was actually in front. Activate the
				// NSApplication itself, then verify with NSRunningApplication.isActive so
				// "foregrounded" means the same verified thing here as it does on Windows.
				foregrounded = MacActivateApplication();
			}
			if (OperatingSystem.IsWindows()) {
				var hwnd = new System.Windows.Interop.WindowInteropHelper(mainWindow).Handle;
				if (hwnd != IntPtr.Zero) {
					// SetForegroundWindow alone is commonly rejected by Windows when the DevFlow
					// HTTP caller owns the current foreground thread. Temporarily make this native
					// window topmost, bring it forward, then remove the topmost state: this is the
					// standard non-invasive foreground sequence and is required before cliclick
					// emits an OS-level drag.
					var foreground = GetForegroundWindow();
					var foregroundThread = foreground == IntPtr.Zero ? 0u : GetWindowThreadProcessId(foreground, out _);
					var thisThread = GetWindowThreadProcessId(hwnd, out _);
					var attached = foregroundThread != 0 && foregroundThread != thisThread
						&& AttachThreadInput(foregroundThread, thisThread, true);
					try {
						SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);
						BringWindowToTop(hwnd);
						SetForegroundWindow(hwnd);
						SetWindowPos(hwnd, HwndNoTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);
					} finally {
						if (attached)
							AttachThreadInput(foregroundThread, thisThread, false);
					}
					foregrounded = GetForegroundWindow() == hwnd;
				}
			}

			return JsonSerializer.Serialize(new {
				success = true,
				isActive = mainWindow.IsActive,
				windowState = mainWindow.WindowState.ToString(),
				nativeFocused,
				foregrounded
			});
		}

		const string ObjectiveCRuntime = "/usr/lib/libobjc.dylib";

		[DllImport(ObjectiveCRuntime, EntryPoint = "objc_getClass")]
		static extern IntPtr ObjCGetClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

		[DllImport(ObjectiveCRuntime, EntryPoint = "sel_registerName")]
		static extern IntPtr ObjCSelector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

		[DllImport(ObjectiveCRuntime, EntryPoint = "objc_msgSend")]
		static extern IntPtr ObjCSend(IntPtr receiver, IntPtr selector);

		[DllImport(ObjectiveCRuntime, EntryPoint = "objc_msgSend")]
		static extern void ObjCSendBool(IntPtr receiver, IntPtr selector, [MarshalAs(UnmanagedType.I1)] bool value);

		[DllImport(ObjectiveCRuntime, EntryPoint = "objc_msgSend")]
		[return: MarshalAs(UnmanagedType.I1)]
		static extern bool ObjCSendReturningBool(IntPtr receiver, IntPtr selector);

		[DllImport(ObjectiveCRuntime, EntryPoint = "objc_msgSend")]
		[return: MarshalAs(UnmanagedType.I1)]
		static extern bool ObjCSendULongReturningBool(IntPtr receiver, IntPtr selector, ulong value);

		[DllImport(ObjectiveCRuntime, EntryPoint = "objc_msgSend")]
		static extern IntPtr ObjCSendULong(IntPtr receiver, IntPtr selector, ulong value);

		[DllImport(ObjectiveCRuntime, EntryPoint = "objc_msgSend")]
		static extern long ObjCSendReturningLong(IntPtr receiver, IntPtr selector);

		[StructLayout(LayoutKind.Sequential)]
		struct ObjCRect { public double X, Y, Width, Height; }

		[DllImport(ObjectiveCRuntime, EntryPoint = "objc_msgSend")]
		static extern ObjCRect ObjCSendReturningRect(IntPtr receiver, IntPtr selector);

		[DllImport(ObjectiveCRuntime, EntryPoint = "objc_msgSend")]
		static extern IntPtr ObjCSendRect(IntPtr receiver, IntPtr selector, ObjCRect rect);

		[DllImport(ObjectiveCRuntime, EntryPoint = "objc_msgSend")]
		static extern void ObjCSendRectObject(IntPtr receiver, IntPtr selector, ObjCRect rect, IntPtr value);

		[DllImport(ObjectiveCRuntime, EntryPoint = "objc_msgSend")]
		static extern IntPtr ObjCSendLongLong(IntPtr receiver, IntPtr selector, long a, long b);

		[DllImport(ObjectiveCRuntime, EntryPoint = "objc_msgSend")]
		static extern IntPtr ObjCSendObject(IntPtr receiver, IntPtr selector, IntPtr value);

		[DllImport(ObjectiveCRuntime, EntryPoint = "objc_msgSend")]
		static extern double ObjCSendReturningDouble(IntPtr receiver, IntPtr selector);

		/// <summary>
		/// Renders a window's close button into a bitmap in process (no screen capture needed) and returns the
		/// sRGB colour at its centre as #RRGGBB: red when AppKit draws it active, grey when it draws it inactive.
		/// </summary>
		static string SampleCloseButtonColour(IntPtr window)
		{
			var button = ObjCSendULong(window, ObjCSelector("standardWindowButton:"), 0);
			if (button == IntPtr.Zero)
				return null;
			var bounds = ObjCSendReturningRect(button, ObjCSelector("bounds"));
			var rep = ObjCSendRect(button, ObjCSelector("bitmapImageRepForCachingDisplayInRect:"), bounds);
			if (rep == IntPtr.Zero)
				return null;
			ObjCSendRectObject(button, ObjCSelector("cacheDisplayInRect:toBitmapImageRep:"), bounds, rep);
			long width = ObjCSendReturningLong(rep, ObjCSelector("pixelsWide"));
			long height = ObjCSendReturningLong(rep, ObjCSelector("pixelsHigh"));
			var colour = ObjCSendLongLong(rep, ObjCSelector("colorAtX:y:"), width / 2, height / 2);
			var srgb = ObjCSend(ObjCGetClass("NSColorSpace"), ObjCSelector("sRGBColorSpace"));
			colour = colour == IntPtr.Zero ? IntPtr.Zero : ObjCSendObject(colour, ObjCSelector("colorUsingColorSpace:"), srgb);
			if (colour == IntPtr.Zero)
				return null;
			int C(string component) => (int)Math.Round(ObjCSendReturningDouble(colour, ObjCSelector(component)) * 255);
			return $"#{C("redComponent"):X2}{C("greenComponent"):X2}{C("blueComponent"):X2} alpha={ObjCSendReturningDouble(colour, ObjCSelector("alphaComponent")):0.00}";
		}

		[DllImport(ObjectiveCRuntime, EntryPoint = "class_getName")]
		static extern IntPtr ObjCClassName(IntPtr cls);

		[DllImport(ObjectiveCRuntime, EntryPoint = "object_getClass")]
		static extern IntPtr ObjCObjectClass(IntPtr obj);

		/// <summary>
		/// The AppKit activation state on macOS: whether the application is active and, for every NSWindow,
		/// its class, key/main state and whether it can become key. The title-bar buttons of a window that is
		/// not key are drawn grey (until hovered), so this tells which window holds key status instead.
		/// </summary>
		[DevFlowAction("od.mac.window-key-state", Description = "macOS only: NSApp active state and each NSWindow's class, key/main state, canBecomeKey, visibility and level.")]
		public static string MacWindowKeyState()
		{
			if (!OperatingSystem.IsMacOS())
				return JsonSerializer.Serialize(new { supported = false });
			return System.Windows.Application.Current.Dispatcher.Invoke(() => {
				var app = ObjCSend(ObjCGetClass("NSApplication"), ObjCSelector("sharedApplication"));
				var key = ObjCSend(app, ObjCSelector("keyWindow"));
				var main = ObjCSend(app, ObjCSelector("mainWindow"));
				var windows = ObjCSend(app, ObjCSelector("windows"));
				long count = ObjCSendReturningLong(windows, ObjCSelector("count"));
				var list = new List<object>();
				for (ulong i = 0; i < (ulong)count; i++) {
					var w = ObjCSendULong(windows, ObjCSelector("objectAtIndex:"), i);
					list.Add(new {
						cls = Marshal.PtrToStringUTF8(ObjCClassName(ObjCObjectClass(w))),
						isKey = w == key,
						isMain = w == main,
						canBecomeKey = ObjCSendReturningBool(w, ObjCSelector("canBecomeKeyWindow")),
						canBecomeMain = ObjCSendReturningBool(w, ObjCSelector("canBecomeMainWindow")),
						visible = ObjCSendReturningBool(w, ObjCSelector("isVisible")),
						level = ObjCSendReturningLong(w, ObjCSelector("level")),
						closeButtonColour = SampleCloseButtonColour(w),
					});
				}
				return JsonSerializer.Serialize(new {
					supported = true,
					appActive = ObjCSendReturningBool(app, ObjCSelector("isActive")),
					hasKeyWindow = key != IntPtr.Zero,
					hasMainWindow = main != IntPtr.Zero,
					windows = list,
				});
			});
		}

		/// <summary>
		/// [NSApp activateIgnoringOtherApps:YES], then reports NSRunningApplication
		/// .currentApplication.isActive. Returns false rather than throwing if any of the lookups
		/// fail, so a non-AppKit host (or a future runtime change) degrades to "not foregrounded"
		/// instead of breaking od.activate outright.
		/// </summary>
		static bool MacActivateApplication()
		{
			try {
				var application = ObjCSend(ObjCGetClass("NSApplication"), ObjCSelector("sharedApplication"));
				if (application == IntPtr.Zero)
					return false;
				ObjCSendBool(application, ObjCSelector("activateIgnoringOtherApps:"), true);
				var running = ObjCSend(ObjCGetClass("NSRunningApplication"), ObjCSelector("currentApplication"));
				if (running == IntPtr.Zero)
					return false;
				// NSApp activation is asynchronous under the GLFW/AppKit bridge. Ask the
				// process object too, then wait only for the verified state to settle.
				ObjCSendULongReturningBool(running, ObjCSelector("activateWithOptions:"), 1);
				for (var attempt = 0; attempt != 8; attempt++) {
					if (ObjCSendReturningBool(running, ObjCSelector("isActive")))
						return true;
					Thread.Sleep(25);
				}
				return false;
			} catch (Exception ex) {
				LoggingService.Warn("od.activate: NSApplication activation failed: " + ex.Message);
				return false;
			}
		}

		[DllImport("user32.dll")]
		static extern bool SetForegroundWindow(IntPtr hWnd);

		[DllImport("user32.dll")]
		static extern IntPtr GetForegroundWindow();

		static readonly IntPtr HwndTopmost = new(-1);
		static readonly IntPtr HwndNoTopmost = new(-2);
		const uint SwpNoSize = 0x0001;
		const uint SwpNoMove = 0x0002;
		const uint SwpShowWindow = 0x0040;

		[DllImport("user32.dll")]
		static extern bool BringWindowToTop(IntPtr hWnd);

		[DllImport("user32.dll")]
		static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

		[DllImport("user32.dll")]
		static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

		[DllImport("user32.dll", SetLastError = true)]
		static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);

		[DevFlowAction("od.window.title", Description = "Inspect the main workbench window title - used to verify ILSpy's hosted panes don't rename the OpenDevelop window")]
		public static string GetMainWindowTitle()
		{
			var mainWindow = System.Windows.Application.Current?.MainWindow;
			return JsonSerializer.Serialize(new {
				title = mainWindow?.Title,
				hasWindow = mainWindow != null
			});
		}

		[DevFlowAction("od.windows", Description = "The visible windows by type and title, and which of them has the keyboard focus on which kind of element - lets a test that types with real keys wait for a dialog instead of a fixed time")]
		public static string GetWindows()
		{
			var focused = System.Windows.Input.Keyboard.FocusedElement as System.Windows.DependencyObject;
			var focusedWindow = focused == null ? null : System.Windows.Window.GetWindow(focused);
			return JsonSerializer.Serialize(new {
				windows = System.Windows.Application.Current.Windows.OfType<System.Windows.Window>().Where(window => window.IsVisible).Select(window => new {
					type = window.GetType().Name,
					title = window.Title,
					isMain = window == System.Windows.Application.Current.MainWindow,
					focus = window == focusedWindow ? focused.GetType().Name : null
				})
			});
		}

		[DevFlowAction("od.window.maximize", Description = "Maximize the main workbench window so viewport-dependent designer assertions such as Fit scale get the largest area the display offers, whatever the runner's default window size")]
		public static string MaximizeMainWindow()
		{
			return System.Windows.Application.Current.Dispatcher.Invoke(() => {
				var window = System.Windows.Application.Current.MainWindow;
				if (window == null)
					return JsonSerializer.Serialize(new { success = false, error = "No main window" });
				window.WindowState = System.Windows.WindowState.Maximized;
				window.UpdateLayout();
				return JsonSerializer.Serialize(new { success = true, width = window.ActualWidth, height = window.ActualHeight });
			});
		}

		[DevFlowAction("od.active-view", Description = "Inspect the active view content - used to confirm AvalonEdit rendered an opened file")]
		public static string GetActiveView()
		{
			// Read the docking manager's live active content rather than
			// SD.Workbench.ActiveViewContent: that cache is updated from the dock's
			// ActiveContentChanged event, which in practice can miss the final state when
			// activations fire back-to-back (measured in the OpenAssembly test - the workbench
			// cache stayed on an older document for seconds while the dock itself was correct).
			// The layout's ActiveContent resolves the dock's current active window's active view.
			var layout = (SD.Workbench as WpfWorkbench)?.WorkbenchLayout;
			var viewContent = layout?.ActiveContent as IViewContent;
			if (viewContent == null)
				viewContent = SD.Workbench.ActiveViewContent;
			if (viewContent == null)
				return JsonSerializer.Serialize(new { active = false });

			string typeName = viewContent.GetType().FullName;
			var editor = viewContent.GetService<ITextEditor>();
			string text = editor != null ? editor.Document.Text : null;

			string syntaxHighlighting = null;
			if (viewContent.PrimaryFileName != null)
			{
				syntaxHighlighting = SD.EditorControlService.GetLanguageId(editor?.Document ?? new ICSharpCode.AvalonEdit.Document.TextDocument { FileName = viewContent.PrimaryFileName.ToString() });
			}

			return JsonSerializer.Serialize(new {
				active = true,
				typeName,
				isAvalonEdit = typeName == "ICSharpCode.AvalonEdit.AddIn.AvalonEditViewContent",
				fileName = viewContent.PrimaryFileName != null ? viewContent.PrimaryFileName.ToString() : null,
				caretLine = editor != null ? editor.Caret.Line : (int?)null,
				caretColumn = editor != null ? editor.Caret.Column : (int?)null,
				caretLineText = editor != null ? editor.Document.GetText(editor.Document.GetLineByNumber(editor.Caret.Line)) : null,
				textLength = text?.Length,
				textPreview = text != null ? text.Substring(0, Math.Min(200, text.Length)) : null,
				syntaxHighlighting
			});
		}


		/// <summary>
		/// Resolves the shared <see cref="ILanguageService"/> for a file (via <see cref="LanguageServiceRegistry"/>,
		/// same as every UI command) and syncs it to the file's current content (open-editor buffer if
		/// loaded, else on disk) before returning it, so DevFlow's headless callers see fresh data
		/// without needing an actually-open editor.
		/// </summary>
		static async Task<(ICSharpCode.SharpDevelop.LanguageServices.ILanguageService Service, ICSharpCode.SharpDevelop.LanguageServices.DocumentId Id)?> GetSyncedLanguageServiceAsync(string fileName)
		{
			var registry = SD.GetService<ICSharpCode.SharpDevelop.LanguageServices.LanguageServiceRegistry>();
			if (registry == null || !registry.TryGetService(fileName, out var service))
				return null;

			await SyncOpenDocumentsToLanguageServiceAsync(service);
			string text = SD.FileService.GetFileContent(FileName.Create(fileName)).Text;
			var id = new ICSharpCode.SharpDevelop.LanguageServices.DocumentId(fileName);
			await service.UpsertDocumentAsync(id, text, CancellationToken.None);
			return (service, id);
		}

		/// <summary>
		/// Ensures the containing project's compile items are loaded into the language service's
		/// Roslyn workspace (via RefreshProjectAsync → LoadProjectAsync) and upserts every
		/// currently-open file. Cross-file actions (od.go-to-definition / od.find-references /
		/// od.rename-symbol / od.extract-interface) need the project-backed Roslyn project with
		/// metadata references and all source files.
		///
		/// The phase order below is kept because loading the project first is cheaper - it
		/// registers each file once, project-backed, instead of registering it loose and then
		/// migrating it. It is no longer load-bearing for correctness: this ordering could never
		/// actually be guaranteed (a file's first od.* request usually happens while only that
		/// file is open, so the loose registration won and the file stayed stranded in the ad-hoc
		/// project, silently breaking every cross-file lookup). LoadProjectDocumentsAsync now
		/// re-registers such a file under its real project instead of skipping it.
		/// </summary>
		static async Task SyncOpenDocumentsToLanguageServiceAsync(ICSharpCode.SharpDevelop.LanguageServices.ILanguageService service)
		{
			var seenProjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			// Phase 1: Load project-backed documents first (before any loose UpsertDocumentAsync).
			foreach (var openedFile in SD.FileService.OpenedFiles)
			{
				var project = SD.ProjectService.FindProjectContainingFile(openedFile.FileName);
				if (project != null && seenProjects.Add(project.FileName.ToString()))
				{
					try
					{
						await service.RefreshProjectAsync(
							new ICSharpCode.SharpDevelop.LanguageServices.DocumentId(openedFile.FileName.ToString()),
							CancellationToken.None);
					}
					catch (Exception ex)
					{
						LoggingService.Warn("Failed to refresh project for language service: " + ex.Message);
					}
				}
			}

			// Phase 2: Upsert individual file buffers (picks up project-backed documents
			// already registered in Phase 1 via the variants lookup, updating text in-place).
			foreach (var openedFile in SD.FileService.OpenedFiles)
			{
				var openFileName = openedFile.FileName.ToString();
				string text = SD.FileService.GetFileContent(openedFile.FileName).Text;
				await service.UpsertDocumentAsync(
					new ICSharpCode.SharpDevelop.LanguageServices.DocumentId(openFileName), text, CancellationToken.None);
			}
		}

		static int GetOffset(string text, int requestedLine, int requestedColumn)
		{
			int line = 1;
			int offset = 0;
			while (offset < text.Length && line < requestedLine) {
				if (text[offset++] == '\n')
					line++;
			}
			return Math.Min(text.Length, offset + Math.Max(0, requestedColumn - 1));
		}

		[DevFlowAction("od.language-workspace.status", Description = "Report whether fileName is tracked in its language service's workspace (tracked=true means a document exists - loose bootstrap or real project). Diagnostic/readiness aid for cross-file actions (od.find-references / od.rename-symbol / od.extract-interface); those now sync all open documents themselves, so callers normally don't need to poll this")]
		public static async Task<string> GetLanguageWorkspaceStatus(string fileName)
		{
			try {
				var registry = SD.GetService<ICSharpCode.SharpDevelop.LanguageServices.LanguageServiceRegistry>();
				if (registry == null || !registry.TryGetProtocol(fileName, out var protocol))
					return JsonSerializer.Serialize(new { supported = false, tracked = false, reason = "no language service for file" });

				var document = await protocol.RoslynDocumentStatusAsync(
					new ICSharpCode.SharpDevelop.LanguageServices.Protocol.TextDocumentIdentifier(fileName), CancellationToken.None, includeDiagnostics: true);
				// The sibling documents matter as much as the project identity: every LOOSE file
				// (one belonging to no project) lands in a single shared ad-hoc project, so this is
				// the only way to see whether that project has collected unrelated files - or
				// several copies of the same file, which is what duplicate type definitions and
				// therefore broken symbol resolution look like from the outside.
				var siblings = document?.SiblingFilePaths.ToArray();
				var duplicateFileNames = siblings?
					.GroupBy(System.IO.Path.GetFileName, StringComparer.OrdinalIgnoreCase)
					.Where(group => group.Count() > 1)
					.Select(group => group.Key + " x" + group.Count())
					.ToArray();
				return JsonSerializer.Serialize(new {
					supported = true,
					tracked = document != null,
					projectFile = document?.ProjectFilePath,
					projectName = document?.ProjectFilePath == null ? null : System.IO.Path.GetFileNameWithoutExtension(document.ProjectFilePath),
					documentCount = siblings?.Length ?? 0,
					duplicateFileNames,
					documentNames = siblings,
					// Metadata references decide whether the file's own symbols BIND at all. A
					// project registered before its references were resolvable produces a
					// compilation where nothing binds, and a reference search over it legitimately
					// returns nothing - which looks identical to "this symbol really has no callers".
					metadataReferenceCount = document?.MetadataReferenceCount,
					// Attribute each error to its file: a broken sibling and a broken THIS file need
					// completely different fixes, and the message alone cannot tell them apart.
					diagnosticSample = document?.DiagnosticSample,
					trackedProjectCount = document?.TrackedProjectCount ?? 0,
					readiness = document?.Readiness.ToString() ?? "Unknown"
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { supported = false, tracked = false, error = ex.Message });
			}
		}

		[DevFlowAction("od.roslyn-legacy-workspace.status", Description = "Report whether the deprecated in-process Roslyn workspace exists; remote mode must keep this false.")]
		public static string GetLegacyRoslynWorkspaceStatus()
		{
			return JsonSerializer.Serialize(new {
				remoteHostMode = ICSharpCode.SharpDevelop.Roslyn.RoslynWorkspaceHelper.RemoteHostMode,
				workspaceCreated = ICSharpCode.SharpDevelop.Roslyn.RoslynWorkspaceHelper.IsWorkspaceCreated
			});
		}

	
	[DevFlowAction("od.task-list.entries", Description = "Report the current Task List pad entries (CommentTasks filtered by displayed tokens). Empty when no TODO/HACK/FIXME comments have been parsed.")]
	public static string GetTaskListEntries()
	{
		var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<TaskListViewModel>();
		var tasks = viewModel.Tasks.Select(t => new {
			type = t.TaskType.ToString(),
			description = t.Description,
			fileName = t.FileName?.ToString() ?? "",
			line = t.Line,
			column = t.Column
		}).ToArray();
		return JsonSerializer.Serialize(new {
			count = tasks.Length,
			displayedTokens = viewModel.DisplayedTokens.Keys.ToArray(),
			tasks
		});
	}

	[DevFlowAction("od.task-list.tokens", Description = "Get or set which comment tokens (TODO, FIXME, HACK, …) are displayed. Pass tokens as a JSON object {\"TODO\":true,\"FIXME\":false} to toggle; omit to query current state.")]
	public static string TaskListTokens(string tokensJson = null)
	{
		var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<TaskListViewModel>();
		if (!string.IsNullOrEmpty(tokensJson)) {
			var update = JsonSerializer.Deserialize<Dictionary<string, bool>>(tokensJson);
			if (update != null) {
				foreach (var kv in update) {
					if (viewModel.DisplayedTokens.ContainsKey(kv.Key))
						viewModel.DisplayedTokens[kv.Key] = kv.Value;
				}
				viewModel.UpdateItems();
			}
		}
		return JsonSerializer.Serialize(new {
			tokens = viewModel.DisplayedTokens.ToDictionary(kv => kv.Key, kv => kv.Value)
		});
	}

	[DevFlowAction("od.task-list.options", Description = "Tools > Options > Task List: builds the real page, optionally adds <add> and removes <remove> (comma-separated tokens) in its list and saves it as OK does (also writing the properties to disk), then reports the tokens the parser uses and the tokens the Task List pad shows.")]
	public static string TaskListOptions(string add = null, string remove = null)
	{
		var panel = new ICSharpCode.SharpDevelop.Gui.OptionPanels.TaskListOptionsPanel();
		panel.LoadOptions();
		var list = (System.Windows.Controls.ListView)panel.FindName("listView");
		static IEnumerable<string> Split(string value) => (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		foreach (var token in Split(add))
			if (!list.Items.Contains(token))
				list.Items.Add(token);
		foreach (var token in Split(remove))
			list.Items.Remove(token);
		if (add != null || remove != null) {
			panel.SaveOptions();
			// Tools > Options writes the properties to disk when OK is pressed (ToolsCommands.ShowOptions); so does
			// this, so a change survives an IDE that is stopped rather than closed.
			SD.PropertyService.Save();
		}
		var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<TaskListViewModel>();
		return JsonSerializer.Serialize(new {
			parserTokens = SD.ParserService.TaskListTokens,
			padTokens = viewModel.DisplayedTokens.Keys.ToArray(),
			stored = SD.PropertyService.GetList<string>(ICSharpCode.SharpDevelop.Parser.LanguageServiceParserAdapter.TaskListTokensProperty),
		});
	}

	[DevFlowAction("od.task-list.scope", Description = "Get or set the Task List scope filter: 0=Solution, 1=Project, 2=AllOpenedFiles, 3=CurrentFile, 4=Namespace, 5=CurrentClass. Pass an integer to change; omit to query.")]
	public static string TaskListScope(int? scope = null)
	{
		var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<TaskListViewModel>();
		if (scope.HasValue) {
			viewModel.SelectedScopeIndex = scope.Value;
			viewModel.UpdateItems();
		}
		return JsonSerializer.Serialize(new {
			scope = viewModel.SelectedScopeIndex,
			scopeNames = new[] { "Solution", "Project", "AllOpenedFiles", "CurrentFile", "Namespace", "CurrentClass" }
		});
	}

	[DevFlowAction("od.task-list.reparse", Description = "Force a synchronous re-scan of all project source files for comment tokens (TODO, FIXME, HACK, …) and populate the TaskList pad. Call after od.open-solution to ensure comment tasks are available.")]
	public static string ReparseCommentTasks()
	{
		var tokens = SD.ParserService.TaskListTokens;
		if (tokens == null || tokens.Count == 0)
			return JsonSerializer.Serialize(new { scanned = 0, tagged = 0, tokens = Array.Empty<string>(), error = "no tokens" });
		if (SD.ProjectService.CurrentSolution == null)
			return JsonSerializer.Serialize(new { scanned = 0, tagged = 0, error = "no solution" });
		var (scanned, tagged) = OpenDevelopMefHost.ExportProvider.GetExportedValue<TaskListViewModel>().RescanCommentTasks();
		return JsonSerializer.Serialize(new { scanned, tagged, tokens });
	}

	[DevFlowAction("od.parser.status", Description = "Check whether the shared ILanguageService (LanguageServiceRegistry) has a language service registered for a file's extension - the actual integration point GoToDefinition/completion/etc. use (see doc/technotes/language-services.md). Note: SD.ParserService.GetCompilationForFile is NOT checked here - for project-owned files it still routes through the old IProjectContent mock, not the Roslyn/LSP language service, regardless of language.")]
		public static string GetParserStatus(string fileName)
		{
			try {
				var registry = SD.GetService<ICSharpCode.SharpDevelop.LanguageServices.LanguageServiceRegistry>();
				bool hasService = registry != null && registry.TryGetService(fileName, out _);
				return JsonSerializer.Serialize(new { hasDocument = hasService });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { hasDocument = false, error = ex.Message });
			}
		}

		[DevFlowAction("od.openlens.resolutions", Description = "The last OpenLens reference/implementation resolutions, as the lens itself saw them: offset, resolved symbol, count, whether the document was in its own project at that instant, and whether the value was published (cached) or deferred. Use this instead of re-querying the language service after the fact - by then the workspace has settled and answers correctly, which says nothing about what the cached lens value was computed from.")]
		public static string GetOpenLensResolutions()
		{
			var log = ICSharpCode.SharpDevelop.LanguageServices.OpenLens.LanguageOpenLensProvider.GetResolutionLog();
			var discovery = ICSharpCode.SharpDevelop.LanguageServices.OpenLens.LanguageOpenLensProvider.GetDiscoveryLog();
			var adornments = ICSharpCode.SharpDevelop.LanguageServices.OpenLens.LanguageOpenLensProvider.GetAdornmentLog();
			return JsonSerializer.Serialize(new {
				discoveries = discovery.Select(d => new {
					whenUtc = d.WhenUtc.ToString("HH:mm:ss.fff"),
					file = System.IO.Path.GetFileName(d.FileName),
					outlineTypes = d.OutlineTypes,
					anchors = d.Anchors
				}).ToArray(),
				count = log.Count,
				resolutions = log.Select(r => new {
					whenUtc = r.WhenUtc.ToString("HH:mm:ss.fff"),
					file = System.IO.Path.GetFileName(r.FileName),
					lens = r.LensId,
					offset = r.Offset,
					subject = r.Subject,
					refCount = r.Count,
					projectBacked = r.ProjectBacked,
					published = r.Published
				}).ToArray(),
				// The step between "value published" and "row on screen". adornmentCount == 0 means
				// the renderer's generator was never invoked at all, which is a TextView/layout
				// problem rather than a language-service one.
				adornmentCount = adornments.Count,
				adornmentsCreated = adornments.Count(a => a.VisualCreated),
				adornments = adornments.Select(a => new {
					whenUtc = a.WhenUtc.ToString("HH:mm:ss.fff"),
					file = System.IO.Path.GetFileName(a.FileName),
					line = a.LineNumber,
					anchorFound = a.AnchorFound,
					itemCount = a.ItemCount,
					visualCreated = a.VisualCreated
				}).ToArray()
			});
		}

		[DevFlowAction("od.find-references-probe", Description = "Diagnostic twin of od.find-references that runs the SAME search with a selectable amount of pre-sync, to identify which sync step a caller actually needs. mode: 'none' skips sync entirely (what OpenLens's provider does - it calls ILanguageService.FindReferencesAsync directly), 'project' reloads each open file's project only, 'documents' upserts each open file's buffer only, 'both' is what od.find-references does. A count that differs between modes names the missing step.")]
		public static async Task<string> FindReferencesProbeAsync(string fileName, int line, int column, string mode)
		{
			try {
				var registry = SD.GetService<ICSharpCode.SharpDevelop.LanguageServices.LanguageServiceRegistry>();
				if (registry == null || !registry.TryGetService(fileName, out var service))
					return JsonSerializer.Serialize(new { mode, count = -1, error = "no language service for file" });

				bool syncProjects = mode is "project" or "both";
				bool syncDocuments = mode is "documents" or "both";

				if (syncProjects) {
					var seenProjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
					foreach (var openedFile in SD.FileService.OpenedFiles) {
						var project = SD.ProjectService.FindProjectContainingFile(openedFile.FileName);
						if (project != null && seenProjects.Add(project.FileName.ToString())) {
							try {
								await service.RefreshProjectAsync(
									new ICSharpCode.SharpDevelop.LanguageServices.DocumentId(openedFile.FileName.ToString()),
									CancellationToken.None);
							} catch (Exception ex) {
								LoggingService.Warn("find-references-probe: project refresh failed: " + ex.Message);
							}
						}
					}
				}
				if (syncDocuments) {
					foreach (var openedFile in SD.FileService.OpenedFiles) {
						var openFileName = openedFile.FileName.ToString();
						await service.UpsertDocumentAsync(
							new ICSharpCode.SharpDevelop.LanguageServices.DocumentId(openFileName),
							SD.FileService.GetFileContent(openedFile.FileName).Text,
							CancellationToken.None);
					}
				}

				string text = SD.FileService.GetFileContent(FileName.Create(fileName)).Text;
				int offset = GetOffset(text, line, column);
				var id = new ICSharpCode.SharpDevelop.LanguageServices.DocumentId(fileName);
				var result = await service.FindReferencesAsync(id, offset, CancellationToken.None);
				return JsonSerializer.Serialize(new {
					mode,
					count = result?.References.Count ?? -1,
					subject = result?.Subject
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { mode, count = -1, error = ex.Message });
			}
		}

		[DevFlowAction("od.find-references", Description = "Find all references to the symbol at file:line/column across the whole solution, via the shared ILanguageService contract (Roslyn's SymbolFinder for C#/VB, the equivalent LSP request for other languages)")]
		public static async Task<string> FindReferencesAsync(string fileName, int line, int column)
		{
			try {
				var resolved = await GetSyncedLanguageServiceAsync(fileName);
				if (resolved == null)
					return JsonSerializer.Serialize(new { count = 0, error = "no language service for file" });
				var (service, id) = resolved.Value;

				string text = SD.FileService.GetFileContent(FileName.Create(fileName)).Text;
				int offset = GetOffset(text, line, column);
				var result = await service.FindReferencesAsync(id, offset, CancellationToken.None);
				if (result == null)
					return JsonSerializer.Serialize(new { count = 0, error = "no symbol at location" });

				return JsonSerializer.Serialize(new {
					count = result.References.Count,
					references = result.References.Where(r => r.Span != null).Select(r => new {
						filePath = r.FileName,
						line = r.Span.Value.Start.Line,
						column = r.Span.Value.Start.Column
					}).ToArray()
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { count = 0, error = ex.Message });
			}
		}

		[DevFlowAction("od.rename-symbol", Description = "Renames the symbol at file:line/column across the whole solution via the shared ILanguageService.RenameSymbolAsync contract (bypasses RenameSymbolDialog, which the WPF-embedded DevFlow agent can't drive since it's modal - same reasoning as od.open-solution bypassing the native Open dialog)")]
		public static async Task<string> RenameSymbolAsync(string fileName, int line, int column, string newName, bool renameOverloads = false, bool renameInStrings = false, bool renameInComments = false)
		{
			try {
				var resolved = await GetSyncedLanguageServiceAsync(fileName);
				if (resolved == null)
					return JsonSerializer.Serialize(new { success = false, error = "no language service for file" });
				var (service, id) = resolved.Value;

				string text = SD.FileService.GetFileContent(FileName.Create(fileName)).Text;
				int offset = GetOffset(text, line, column);
				string oldName = await service.GetSymbolNameAsync(id, offset, CancellationToken.None);
				if (oldName == null)
					return JsonSerializer.Serialize(new { success = false, error = "no symbol at location" });

				var editsByFile = await service.RenameSymbolAsync(id, offset, newName, CancellationToken.None, renameOverloads, renameInStrings, renameInComments);
				foreach (var pair in editsByFile)
					ApplyEditsToFile(pair.Key, pair.Value);
				return JsonSerializer.Serialize(new { success = true, oldName });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.extract-interface", Description = "Extracts an interface from the class at file:line/column via the shared ILanguageService.ExtractInterfaceAsync contract (bypasses ExtractInterfaceDialog, which is modal). memberNames is a comma-separated allowlist of member display texts to include; pass an empty string to include every eligible public instance member")]
		public static async Task<string> ExtractInterfaceAsync(string fileName, int line, int column, string interfaceName, string newFilePath, bool addInterfaceToClass, string memberNames = "", bool includeComments = false)
		{
			try {
				var resolved = await GetSyncedLanguageServiceAsync(fileName);
				if (resolved == null)
					return JsonSerializer.Serialize(new { success = false, error = "no language service for file" });
				var (service, id) = resolved.Value;

				string text = SD.FileService.GetFileContent(FileName.Create(fileName)).Text;
				int offset = GetOffset(text, line, column);
				var info = await service.GetExtractInterfaceInfoAsync(id, offset, CancellationToken.None);
				if (info == null)
					return JsonSerializer.Serialize(new { success = false, error = "no class symbol at location" });

				var allowlist = memberNames.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
				var chosen = allowlist.Length == 0 ? info.Members : info.Members.Where(m => allowlist.Contains(m.DisplayText)).ToArray();
				if (chosen.Count == 0)
					return JsonSerializer.Serialize(new { success = false, error = "no members matched", available = info.Members.Select(m => m.DisplayText).ToArray() });

				var result = await service.ExtractInterfaceAsync(
					id, offset, interfaceName, chosen.Select(m => m.Id).ToArray(), addInterfaceToClass, includeComments, CancellationToken.None);
				if (result == null)
					return JsonSerializer.Serialize(new { success = false, error = "extraction failed" });

				File.WriteAllText(newFilePath, result.InterfaceFileContent);
				foreach (var pair in result.Edits)
					ApplyEditsToFile(pair.Key, pair.Value);
				return JsonSerializer.Serialize(new { success = true, filePath = newFilePath, members = chosen.Select(m => m.DisplayText).ToArray() });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		static void ApplyEditsToFile(string fileName, IReadOnlyList<ICSharpCode.SharpDevelop.LanguageServices.TextEdit> edits)
		{
			if (edits.Count == 0 || !File.Exists(fileName))
				return;

			string text = File.ReadAllText(fileName);
			foreach (var edit in edits.OrderByDescending(e => e.Span.Start.Line).ThenByDescending(e => e.Span.Start.Column)) {
				int start = GetOffset(text, edit.Span.Start.Line, edit.Span.Start.Column);
				int end = GetOffset(text, edit.Span.End.Line, edit.Span.End.Column);
				text = text.Substring(0, start) + edit.NewText + text.Substring(end);
			}

			File.WriteAllText(fileName, text);
			var openedFile = SD.FileService.GetOpenedFile(FileName.Create(fileName));
			openedFile?.SetData(System.Text.Encoding.UTF8.GetBytes(text));
		}

			[DevFlowAction("od.go-to-definition", Description = "Go to the definition of the symbol at file:line/column and return the target location(s)")]
		public static async Task<string> GoToDefinitionAsync(string fileName, int line, int column)
		{
			try {
				var resolved = await GetSyncedLanguageServiceAsync(fileName);
				if (resolved == null)
					return JsonSerializer.Serialize(new { count = 0, error = "no language service for file" });
				var (service, id) = resolved.Value;

				string text = SD.FileService.GetFileContent(FileName.Create(fileName)).Text;
				int offset = GetOffset(text, line, column);
				var targets = await service.GoToDefinitionAsync(id, offset, CancellationToken.None);
				if (targets == null || targets.Count == 0)
					return JsonSerializer.Serialize(new { count = 0, error = "no definition found" });

				return JsonSerializer.Serialize(new {
					count = targets.Count,
					targets = targets.Select(t => new {
						filePath = t.FileName,
						line = t.Position.Line,
						column = t.Position.Column,
						spanStart = t.Span?.Start.Line,
						spanEnd = t.Span?.End.Line
					}).ToArray()
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { count = 0, error = ex.Message });
			}
		}

		[DevFlowAction("od.lsp.server-count", Description = "How many LSP language servers the IDE currently holds (one per language, command line and workspace root); a server is released when the solution its workspace belongs to closes")]
		public static string GetLspServerCount()
			=> JsonSerializer.Serialize(new { success = true, count = ICSharpCode.SharpDevelop.LanguageServices.Lsp.LspServiceManager.ServiceCount });

		[DevFlowAction("od.lsp.feature", Description = "What a language server or Roslyn answers at file:line/column for one editor feature: signature, highlights, folding, hints, links, implementation, type-definition, callers, callees, or symbols (query is the text to find)")]
		public static async Task<string> GetLanguageServerFeatureAsync(string fileName, string feature, int line = 1, int column = 1, string query = "")
		{
			try {
				var resolved = await GetSyncedLanguageServiceAsync(fileName);
				if (resolved?.Service is not ICSharpCode.SharpDevelop.LanguageServices.ILanguageServerFeatures features)
					return JsonSerializer.Serialize(new { success = false, error = "no language server for file" });
				var id = resolved.Value.Id;
				int offset = GetOffset(SD.FileService.GetFileContent(FileName.Create(fileName)).Text, line, column);
				var none = CancellationToken.None;
				object result = feature switch {
					"signature" => await features.GetSignatureHelpAsync(id, offset, none),
					"highlights" => await features.GetDocumentHighlightsAsync(id, offset, none),
					"folding" => await features.GetFoldingRangesAsync(id, none),
					"hints" => await features.GetInlayHintsAsync(id, none),
					"links" => (await features.GetDocumentLinksAsync(id, none)).Select(link => new { link.Span, link.Target, link.ToolTip }),
					"implementation" => await features.GoToImplementationAsync(id, offset, none),
					"type-definition" => await features.GoToTypeDefinitionAsync(id, offset, none),
					"callers" => await features.GetCallHierarchyAsync(id, offset, true, none),
					"callees" => await features.GetCallHierarchyAsync(id, offset, false, none),
					"symbols" => await features.FindWorkspaceSymbolsAsync(query, none),
					_ => throw new ArgumentException("Unknown feature " + feature),
				};
				return JsonSerializer.Serialize(new { success = true, result });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.Message });
			}
		}

		[DevFlowAction("od.goto-dialog", Description = "Search > Go To: opens the dialog if needed, enters text (empty: leaves what is there) and lists its entries; symbols of language services join after a moment. close=true closes it")]
		public static string SearchInGotoDialog(string text = "", bool close = false)
		{
			ICSharpCode.SharpDevelop.Gui.GotoDialog Find() => System.Windows.Application.Current.Windows.OfType<ICSharpCode.SharpDevelop.Gui.GotoDialog>().FirstOrDefault();
			if (Find() == null && !close)
				ICSharpCode.SharpDevelop.Gui.GotoDialog.ShowSingleInstance();
			if (Find() is not { } dialog)
				return JsonSerializer.Serialize(new { success = close });
			var box = (System.Windows.Controls.TextBox)dialog.FindName("textBox");
			var list = (System.Windows.Controls.ListBox)dialog.FindName("listBox");
			if (text.Length > 0)
				box.Text = text;
			var entries = list.Items.Cast<object>().Select(entry => (string)entry.GetType().GetProperty("Text")?.GetValue(entry)).ToArray();
			if (close)
				dialog.Close();
			return JsonSerializer.Serialize(new { success = true, text = box.Text, entries });
		}

		[DevFlowAction("od.completions", Description = "Get IntelliSense completions at file:line/column; description is null where the service tells it only for a selected item (C#, Visual Basic)")]
		public static async Task<string> GetCompletionsAsync(string fileName, int line, int column)
		{
			try {
				var resolved = await GetSyncedLanguageServiceAsync(fileName);
				if (resolved == null)
					return JsonSerializer.Serialize(new { count = 0, error = "no language service for file" });
				var (service, id) = resolved.Value;

				string text = SD.FileService.GetFileContent(FileName.Create(fileName)).Text;
				int offset = GetOffset(text, line, column);
				var result = await service.GetCompletionsAsync(id, offset, CancellationToken.None);
				if (result == null)
					return JsonSerializer.Serialize(new { count = 0, error = "no completions available" });

				return JsonSerializer.Serialize(new {
					count = result.Items.Count,
					replacementSpan = result.ReplacementSpan != null ? new {
						startLine = result.ReplacementSpan.Value.Start.Line,
						startColumn = result.ReplacementSpan.Value.Start.Column,
						endLine = result.ReplacementSpan.Value.End.Line,
						endColumn = result.ReplacementSpan.Value.End.Column
					} : (object)null,
					items = result.Items.Take(50).Select(i => new {
						displayText = i.DisplayText,
						insertionText = i.InsertionText,
						description = i.Description,
						glyph = i.Glyph
					}).ToArray()
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { count = 0, error = ex.Message });
			}
		}

		[DevFlowAction("od.format", Description = "Format the document or a range and return the text edits")]
		public static async Task<string> FormatDocumentAsync(string fileName, int? startLine = null, int? startColumn = null, int? endLine = null, int? endColumn = null)
		{
			try {
				var resolved = await GetSyncedLanguageServiceAsync(fileName);
				if (resolved == null)
					return JsonSerializer.Serialize(new { count = 0, error = "no language service for file" });
				var (service, id) = resolved.Value;

				ICSharpCode.SharpDevelop.LanguageServices.TextSpan? span = null;
				if (startLine.HasValue && endLine.HasValue) {
					span = new ICSharpCode.SharpDevelop.LanguageServices.TextSpan(
						new ICSharpCode.SharpDevelop.LanguageServices.TextPosition(startLine.Value, startColumn ?? 1),
						new ICSharpCode.SharpDevelop.LanguageServices.TextPosition(endLine.Value, endColumn ?? 1));
				}

				var edits = await service.FormatAsync(id, span, CancellationToken.None);
				return JsonSerializer.Serialize(new {
					count = edits.Count,
					edits = edits.Select(e => new {
						startLine = e.Span.Start.Line,
						startColumn = e.Span.Start.Column,
						endLine = e.Span.End.Line,
						endColumn = e.Span.End.Column,
						newText = e.NewText
					}).ToArray()
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { count = 0, error = ex.Message });
			}
		}

		[DevFlowAction("od.code-actions", Description = "List code actions (quick fixes/refactorings) available at file:line/column")]
		public static async Task<string> GetCodeActionsAsync(string fileName, int startLine, int startColumn, int endLine, int endColumn)
		{
			try {
				var resolved = await GetSyncedLanguageServiceAsync(fileName);
				if (resolved == null)
					return JsonSerializer.Serialize(new { count = 0, error = "no language service for file" });
				var (service, id) = resolved.Value;

				var span = new ICSharpCode.SharpDevelop.LanguageServices.TextSpan(
					new ICSharpCode.SharpDevelop.LanguageServices.TextPosition(startLine, startColumn),
					new ICSharpCode.SharpDevelop.LanguageServices.TextPosition(endLine, endColumn));
				var actions = await service.GetCodeActionsAsync(id, span, CancellationToken.None);
				if (actions == null)
					return JsonSerializer.Serialize(new { count = 0, error = "no code actions available" });

				return JsonSerializer.Serialize(new {
					count = actions.Count,
					actions = actions.Select(a => new {
						id = a.Id,
						title = a.Title,
						isPreferred = a.IsPreferred
					}).ToArray()
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { count = 0, error = ex.Message });
			}
		}

		[DevFlowAction("od.apply-code-action", Description = "Apply a code action by its id (from od.code-actions) and return the resulting edits")]
		public static async Task<string> ApplyCodeActionAsync(string fileName, string actionId)
		{
			try {
				var resolved = await GetSyncedLanguageServiceAsync(fileName);
				if (resolved == null)
					return JsonSerializer.Serialize(new { count = 0, error = "no language service for file" });
				var (service, id) = resolved.Value;

				var editsByFile = await service.ApplyCodeActionAsync(id, actionId, CancellationToken.None);
				if (editsByFile == null || editsByFile.Count == 0)
					return JsonSerializer.Serialize(new { count = 0, error = "no edits produced" });

				return JsonSerializer.Serialize(new {
					count = editsByFile.Values.Sum(e => e.Count),
					editsByFile = editsByFile.ToDictionary(
						kvp => kvp.Key,
						kvp => kvp.Value.Select(e => new {
							startLine = e.Span.Start.Line,
							startColumn = e.Span.Start.Column,
							endLine = e.Span.End.Line,
							endColumn = e.Span.End.Column,
							newText = e.NewText
						}).ToArray()
					)
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { count = 0, error = ex.Message });
			}
		}

		[DevFlowAction("od.quick-info", Description = "Get QuickInfo (hover tooltip) at file:line/column")]
		public static async Task<string> GetQuickInfoAsync(string fileName, int line, int column)
		{
			try {
				var resolved = await GetSyncedLanguageServiceAsync(fileName);
				if (resolved == null)
					return JsonSerializer.Serialize(new { found = false, error = "no language service for file" });
				var (service, id) = resolved.Value;

				string text = SD.FileService.GetFileContent(FileName.Create(fileName)).Text;
				int offset = GetOffset(text, line, column);
				var info = await service.GetQuickInfoAsync(id, offset, CancellationToken.None);
				if (info == null)
					return JsonSerializer.Serialize(new { found = false, error = "no quick info at location" });

				return JsonSerializer.Serialize(new {
					found = true,
					text = info.Text,
					span = info.Span != null ? new {
						startLine = info.Span.Value.Start.Line,
						startColumn = info.Span.Value.Start.Column,
						endLine = info.Span.Value.End.Line,
						endColumn = info.Span.Value.End.Column
					} : (object)null
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { found = false, error = ex.Message });
			}
		}

		[DevFlowAction("od.diagnostics", Description = "Get language diagnostics (compiler errors/warnings + analyzer diagnostics) for a file")]
		public static async Task<string> GetDiagnosticsAsync(string fileName)
		{
			try {
				var resolved = await GetSyncedLanguageServiceAsync(fileName);
				if (resolved == null)
					return JsonSerializer.Serialize(new { count = 0, error = "no language service for file" });
				var (service, id) = resolved.Value;

				var diagnostics = await service.GetDiagnosticsAsync(id, CancellationToken.None);
				return JsonSerializer.Serialize(new {
					count = diagnostics.Count,
					diagnostics = diagnostics.Select(d => new {
						id = d.Id,
						message = d.Message,
						severity = d.Severity.ToString(),
						startLine = d.Span.Start.Line,
						startColumn = d.Span.Start.Column,
						endLine = d.Span.End.Line,
						endColumn = d.Span.End.Column
					}).ToArray()
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { count = 0, error = ex.Message });
			}
		}

		[DevFlowAction("od.xsg.generated-sources", Description = "Get the C# the project's source generators wrote for an additional file (a XAML file of an XSG project): hint name and text of each generated document whose #line directives name it, from the Roslyn host's compilation")]
		public static async Task<string> GetXsgGeneratedSourcesAsync(string fileName)
		{
			try {
				var project = SD.ProjectService.FindProjectContainingFile(FileName.Create(fileName));
				if (project == null)
					return JsonSerializer.Serialize(new { count = 0, error = "no project contains the file" });
				var sourceFile = project.Items.OfType<FileProjectItem>().Select(item => item.FileName.ToString())
					.FirstOrDefault(name => name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase));
				if (sourceFile == null)
					return JsonSerializer.Serialize(new { count = 0, error = "the project has no C# file" });
				var resolved = await GetSyncedLanguageServiceAsync(sourceFile);
				if (resolved == null || resolved.Value.Service is not ICSharpCode.SharpDevelop.LanguageServices.Protocol.RemoteLanguageService remote)
					return JsonSerializer.Serialize(new { count = 0, error = "no Roslyn host service for the project" });
				var sources = await remote.Protocol.RoslynGeneratedSourcesAsync(new ICSharpCode.SharpDevelop.LanguageServices.Protocol.TextDocumentIdentifier(fileName), CancellationToken.None);
				return JsonSerializer.Serialize(new { count = sources.Count, sources = sources.Select(source => new { hintName = source.HintName, text = source.Text }).ToArray() });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { count = 0, error = ex.Message });
			}
		}

		[DevFlowAction("od.status-bar.message", Description = "Get the message and the action label last set on the status bar's left-most pane")]
		public static string GetStatusBarMessage()
		{
			if (SD.StatusBar is not ICSharpCode.SharpDevelop.Workbench.StatusBarService service)
				return JsonSerializer.Serialize(new { available = false });
			var (message, actionText) = service.CurrentMessageAndAction;
			return JsonSerializer.Serialize(new { available = true, message, actionText });
		}

		[DevFlowAction("od.status-bar.progress", Description = "Get the work whose progress the status bar shows, and whether its cancel button is there and enabled")]
		public static string GetStatusBarProgress()
		{
			var (task, cancel) = SD.StatusBar is ICSharpCode.SharpDevelop.Workbench.StatusBarService service ? service.ShownProgress : default;
			return JsonSerializer.Serialize(new { task, canCancel = cancel is { IsEnabled: true }, tooltip = cancel?.ToolTip as string });
		}

		[DevFlowAction("od.status-bar.cancel-progress", Description = "Click the status bar's cancel button; clicked=false when it is not shown or was clicked already")]
		public static string CancelStatusBarProgress()
		{
			var (task, cancel) = SD.StatusBar is ICSharpCode.SharpDevelop.Workbench.StatusBarService service ? service.ShownProgress : default;
			bool clicked = cancel is { IsEnabled: true };
			if (clicked)
				cancel.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
			return JsonSerializer.Serialize(new { task, clicked });
		}

		[DevFlowAction("od.status-bar.extension-items", Description = "List the extensions' status bar entries as the status bar draws them: id, text, icon (its name when drawn), tooltip, enabled, and whether the button is visible")]
		public static string GetExtensionStatusBarItems()
		{
			var buttons = SD.Workbench?.MainWindow is { } window
				? StatusBarButtons(window).ToArray()
				: Array.Empty<System.Windows.Controls.Button>();
			return JsonSerializer.Serialize(new {
				items = ICSharpCode.SharpDevelop.Extensibility.ExtensionStatusBarItems.Items.Select(item => {
					var button = buttons.FirstOrDefault(b => (string)b.Tag == item.Id);
					var drawnIcon = button?.Content is System.Windows.Controls.Panel content ? content.Children.OfType<System.Windows.Controls.Image>().FirstOrDefault() : null;
					string text = button?.Content as string ?? (button?.Content as System.Windows.Controls.Panel)?.Children.OfType<System.Windows.Controls.TextBlock>().FirstOrDefault()?.Text ?? (button != null ? "" : null);
					return new { id = item.Id, text, icon = drawnIcon?.Source != null ? item.IconName : null, tooltip = button?.ToolTip as string, enabled = button?.IsEnabled ?? false, visible = button?.IsVisible ?? false, command = item.CommandType };
				}).ToArray()
			});
		}

		// The buttons inside the status bar's ExtensionStatusBarItems entry.
		static IEnumerable<System.Windows.Controls.Button> StatusBarButtons(System.Windows.DependencyObject parent)
		{
			for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++) {
				var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
				if (child is System.Windows.Controls.Primitives.StatusBarItem { Name: "ExtensionStatusBarItems", Content: System.Windows.Controls.Panel panel }) {
					foreach (var button in panel.Children.OfType<System.Windows.Controls.Button>())
						yield return button;
					yield break;
				}
				foreach (var button in StatusBarButtons(child))
					yield return button;
			}
		}

		[DevFlowAction("od.status-bar.click-extension-item", Description = "Click an extension's status bar entry by id, running its command as the button does; started=false when it has none")]
		public static string ClickExtensionStatusBarItem(string id)
			=> JsonSerializer.Serialize(new { started = ICSharpCode.SharpDevelop.Extensibility.ExtensionStatusBarItems.Run(id) });

		[DevFlowAction("od.document-outline", Description = "Get the document outline (symbol tree) for a file")]
		public static async Task<string> GetDocumentOutlineAsync(string fileName)
		{
			try {
				var resolved = await GetSyncedLanguageServiceAsync(fileName);
				if (resolved == null)
					return JsonSerializer.Serialize(new { count = 0, error = "no language service for file" });
				var (service, id) = resolved.Value;

				var nodes = await service.GetDocumentOutlineAsync(id, CancellationToken.None);
				return JsonSerializer.Serialize(new {
					count = nodes.Count,
					nodes = nodes.Select(n => SerializeOutlineNode(n)).ToArray()
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { count = 0, error = ex.Message });
			}
		}

		static object SerializeOutlineNode(DocumentOutlineNode n) => new {
			name = n.Name,
			kind = n.Kind,
			startLine = n.Span.Start.Line,
			startColumn = n.Span.Start.Column,
			endLine = n.Span.End.Line,
			endColumn = n.Span.End.Column,
			accessibility = n.Accessibility,
			childCount = n.Children.Count,
			children = n.Children.Select(c => SerializeOutlineNode(c)).ToArray()
		};

		[DevFlowAction("od.base-symbols", Description = "Get the base types/interfaces for the symbol at file:offset")]
		public static async Task<string> GetBaseSymbolsAsync(string fileName, int offset)
		{
			try {
				var resolved = await GetSyncedLanguageServiceAsync(fileName);
				if (resolved == null)
					return JsonSerializer.Serialize(new { subject = "", error = "no language service for file" });
				var (service, id) = resolved.Value;

				var result = await service.GetBaseSymbolsAsync(id, offset, CancellationToken.None);
				if (result == null)
					return JsonSerializer.Serialize(new { subject = "", nodes = Array.Empty<object>() });
				return JsonSerializer.Serialize(new {
					subject = result.Subject,
					nodes = result.Nodes.Select(n => SerializeHierarchyNode(n)).ToArray()
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { subject = "", error = ex.Message });
			}
		}

		[DevFlowAction("od.derived-symbols", Description = "Get the derived types/overrides for the symbol at file:offset")]
		public static async Task<string> GetDerivedSymbolsAsync(string fileName, int offset)
		{
			try {
				var resolved = await GetSyncedLanguageServiceAsync(fileName);
				if (resolved == null)
					return JsonSerializer.Serialize(new { subject = "", error = "no language service for file" });
				var (service, id) = resolved.Value;

				var result = await service.GetDerivedSymbolsAsync(id, offset, CancellationToken.None);
				if (result == null)
					return JsonSerializer.Serialize(new { subject = "", nodes = Array.Empty<object>() });
				return JsonSerializer.Serialize(new {
					subject = result.Subject,
					nodes = result.Nodes.Select(n => SerializeHierarchyNode(n)).ToArray()
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { subject = "", error = ex.Message });
			}
		}

		static object SerializeHierarchyNode(SymbolNavigationNode n) => new {
			name = n.Name,
			kind = n.Kind,
			filePath = n.Target.FileName,
			startLine = n.Target.Position.Line,
			startColumn = n.Target.Position.Column,
			container = n.Container,
			childCount = n.Children.Count,
			children = n.Children.Select(c => SerializeHierarchyNode(c)).ToArray()
		};

		[DevFlowAction("od.symbol-name", Description = "Get the symbol name at file:offset")]
		public static async Task<string> GetSymbolNameAsync(string fileName, int offset)
		{
			try {
				var resolved = await GetSyncedLanguageServiceAsync(fileName);
				if (resolved == null)
					return JsonSerializer.Serialize(new { success = false, error = "no language service for file" });
				var (service, id) = resolved.Value;
				var name = await service.GetSymbolNameAsync(id, offset, CancellationToken.None);
				return JsonSerializer.Serialize(new { success = true, name = name ?? "" });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.Message });
			}
		}

		[DevFlowAction("od.valid-identifier", Description = "Check whether a name is a valid identifier in the file's language")]
		public static async Task<string> IsValidIdentifierAsync(string fileName, string name)
		{
			try {
				var resolved = await GetSyncedLanguageServiceAsync(fileName);
				if (resolved == null)
					return JsonSerializer.Serialize(new { success = false, error = "no language service for file" });
				var (service, id) = resolved.Value;
				var valid = await service.IsValidIdentifierAsync(id, name, CancellationToken.None);
				return JsonSerializer.Serialize(new { success = true, isValid = valid });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.Message });
			}
		}

		[DevFlowAction("od.find-member", Description = "Find a type member by full type name and method name across the solution")]
		public static async Task<string> FindMemberAsync(string typeFullName, string methodName, int? parameterCount = null)
		{
			try {
				var registry = SD.GetService<ICSharpCode.SharpDevelop.LanguageServices.LanguageServiceRegistry>();
				if (registry == null || !registry.TryGetService(".cs", out var service))
					return JsonSerializer.Serialize(new { success = false, count = 0, error = "no language service available" });
				var targets = await service.FindMemberAsync(typeFullName, methodName, parameterCount, CancellationToken.None);
				return JsonSerializer.Serialize(new {
					success = true,
					count = targets.Count,
					targets = targets.Select(t => new {
						filePath = t.FileName,
						startLine = t.Position.Line,
						startColumn = t.Position.Column,
						endLine = t.Span?.End.Line ?? t.Position.Line,
						endColumn = t.Span?.End.Column ?? t.Position.Column
					}).ToArray()
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, count = 0, error = ex.Message });
			}
		}

		[DevFlowAction("od.symbol-kind", Description = "Get broad symbol-kind classification (isMember/isType/isNamespace/isLocal) at file:offset")]
		public static async Task<string> GetSymbolKindAsync(string fileName, int offset)
		{
			try {
				var resolved = await GetSyncedLanguageServiceAsync(fileName);
				if (resolved == null)
					return JsonSerializer.Serialize(new { success = false, error = "no language service for file" });
				var (service, id) = resolved.Value;
				var info = await service.GetSymbolKindAsync(id, offset, CancellationToken.None);
				if (info == null)
					return JsonSerializer.Serialize(new { success = true, isMember = false, isType = false, isNamespace = false, isLocal = false, hasSourceLocation = false });
				return JsonSerializer.Serialize(new {
					success = true,
					isMember = info.IsMember,
					isType = info.IsType,
					isNamespace = info.IsNamespace,
					isLocal = info.IsLocal,
					hasSourceLocation = info.HasSourceLocation
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.Message });
			}
		}

		[DevFlowAction("od.semantic-tokens", Description = "Get semantic tokens (reference types, value types, method calls, field accesses) for a file")]
		public static async Task<string> GetSemanticTokensAsync(string fileName)
		{
			try {
				var resolved = await GetSyncedLanguageServiceAsync(fileName);
				if (resolved == null)
					return JsonSerializer.Serialize(new { count = 0, error = "no language service for file" });
				var (service, id) = resolved.Value;
				var tokens = await service.GetSemanticTokensAsync(id, CancellationToken.None);
				return JsonSerializer.Serialize(new {
					count = tokens.Count,
					tokens = tokens.Select(t => new {
						startLine = t.Span.Start.Line,
						startColumn = t.Span.Start.Column,
						endLine = t.Span.End.Line,
						endColumn = t.Span.End.Column,
						type = t.Type
					}).ToArray()
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { count = 0, error = ex.Message });
			}
		}

		[DevFlowAction("od.help-keyword", Description = "Get the help keyword for the symbol at file:offset")]
		public static async Task<string> GetHelpKeywordAsync(string fileName, int offset)
		{
			try {
				var resolved = await GetSyncedLanguageServiceAsync(fileName);
				if (resolved == null)
					return JsonSerializer.Serialize(new { success = false, error = "no language service for file" });
				var (service, id) = resolved.Value;
				var keyword = await service.GetHelpKeywordAsync(id, offset, CancellationToken.None);
				return JsonSerializer.Serialize(new { success = true, keyword = keyword ?? "" });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.Message });
			}
		}

		[DevFlowAction("od.containing-type", Description = "Get the containing type name for the symbol at file:offset")]
		public static async Task<string> GetContainingTypeNameAsync(string fileName, int offset)
		{
			try {
				var resolved = await GetSyncedLanguageServiceAsync(fileName);
				if (resolved == null)
					return JsonSerializer.Serialize(new { success = false, error = "no language service for file" });
				var (service, id) = resolved.Value;
				var typeName = await service.GetContainingTypeNameAsync(id, offset, CancellationToken.None);
				return JsonSerializer.Serialize(new { success = true, typeName = typeName ?? "" });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.Message });
			}
		}

		[DevFlowAction("od.file.revert-all-dirty", Description = "Reverts every open dirty file to its on-disk content, discarding unsaved changes without prompting - lets a test that intentionally leaves files dirty (e.g. od.rename-symbol) clean up afterwards so a later od.open-solution in the same app session doesn't hit a blocking 'save changes?' dialog")]
		public static string RevertAllDirtyFiles()
		{
			try {
				var reverted = new System.Collections.Generic.List<string>();
				foreach (var openedFile in SD.FileService.OpenedFiles.ToArray()) {
					if (!openedFile.IsDirty)
						continue;
					openedFile.ReloadFromDisk();
					reverted.Add(openedFile.FileName.ToString());
				}
				return JsonSerializer.Serialize(new { success = true, reverted = reverted.ToArray() });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.project.properties", Description = "Read evaluated MSBuild properties from a loaded project's in-memory model (not from the file on disk)")]
		public static string GetProjectProperties(string projectName = null, string propertyNames = null)
		{
			// Reads the loaded model on purpose. Builds hand the project *path* to MSBuild, which
			// re-reads the file itself, so a build result cannot distinguish "the workbench picked up
			// this edit" from "the workbench never noticed but MSBuild read the new file anyway".
			// Only the evaluated model can tell those apart.
			var solution = SD.ProjectService.CurrentSolution;
			if (solution == null)
				return JsonSerializer.Serialize(new { success = false, error = "No solution is open." });

			IProject project;
			if (string.IsNullOrEmpty(projectName)) {
				project = solution.StartupProject ?? solution.Projects.FirstOrDefault();
			} else {
				project = solution.Projects.FirstOrDefault(p => string.Equals(p.Name, projectName, StringComparison.OrdinalIgnoreCase))
					?? solution.Projects.FirstOrDefault(p => FileUtility.IsEqualFileName(p.FileName, projectName));
			}
			if (project == null)
				return JsonSerializer.Serialize(new { success = false, error = "No project named '" + projectName + "' in the current solution." });

			var msbuildProject = project as MSBuildBasedProject;
			if (msbuildProject == null)
				return JsonSerializer.Serialize(new { success = false, error = "Project '" + project.Name + "' is not MSBuild-based." });

			var requested = string.IsNullOrEmpty(propertyNames)
				? new[] { "TargetFramework", "TargetFrameworks", "TargetFrameworkVersion", "OutputType", "AssemblyName" }
				: propertyNames.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(n => n.Trim()).ToArray();

			var properties = new Dictionary<string, string>();
			foreach (var name in requested) {
				try {
					properties[name] = msbuildProject.GetEvaluatedProperty(name);
				} catch (Exception ex) {
					properties[name] = "<error: " + ex.Message + ">";
				}
			}

			return JsonSerializer.Serialize(new {
				success = true,
				projectName = project.Name,
				fileName = project.FileName.ToString(),
				properties
			});
		}

		[DevFlowAction("od.build-solution", Description = "Build the current solution (or a single project by name) and return error/warning counts, diagnostics, and the raw build log. Optional second argument 'rebuild' always runs MSBuild; a plain build skips projects the fast up-to-date check finds unchanged. Optional third argument sets the parallel project count")]
		public static async Task<string> BuildSolutionAsync(string projectName = null, string target = null, int? parallelProjectCount = null)
		{
			var solution = SD.ProjectService.CurrentSolution;
			if (solution == null)
				return JsonSerializer.Serialize(new { success = false, error = "No solution is open." });

			var options = new BuildOptions(string.Equals(target, "rebuild", StringComparison.OrdinalIgnoreCase) ? BuildTarget.Rebuild : BuildTarget.Build);
			if (parallelProjectCount.HasValue)
				options.ParallelProjectCount = Math.Max(1, parallelProjectCount.Value);

			BuildResults results;
			if (string.IsNullOrEmpty(projectName)) {
				results = await SD.BuildService.BuildAsync(solution, options);
			} else {
				var project = solution.Projects.FirstOrDefault(p => string.Equals(p.Name, projectName, StringComparison.OrdinalIgnoreCase));
				if (project == null)
					return JsonSerializer.Serialize(new { success = false, error = $"No project named '{projectName}' in the current solution." });
				results = await SD.BuildService.BuildAsync(project, options);
			}

			string buildLog = GetOutputCategoryText("Build");

			return JsonSerializer.Serialize(new {
				success = true,
				result = results.Result.ToString(),
				errorCount = results.ErrorCount,
				warningCount = results.WarningCount,
				messageCount = results.MessageCount,
				diagnostics = results.Errors.Select(e => new {
					isWarning = e.IsWarning,
					isMessage = e.IsMessage,
					fileName = e.FileName,
					line = e.Line,
					column = e.Column,
					errorCode = e.ErrorCode,
					errorText = e.ErrorText
				}).ToArray(),
				buildLog
			});
		}

		[DevFlowAction("od.build.set-on-execute", Description = "Set the Build on Execute preference for an isolated integration journey and return its previous value")]
		public static string SetBuildOnExecute(string detection)
		{
			if (!Enum.TryParse<BuildDetection>(detection, ignoreCase: true, out var parsed))
				return JsonSerializer.Serialize(new { success = false, error = "Unknown BuildDetection value: " + detection });
			var previous = BuildOptions.BuildOnExecute;
			BuildOptions.BuildOnExecute = parsed;
			return JsonSerializer.Serialize(new { success = true, previous = previous.ToString(), current = parsed.ToString() });
		}

		[DevFlowAction("od.build.set-stop-after-first-failure", Description = "Set the Stop solution build after first failure preference for an isolated integration journey and return its previous value")]
		public static string SetStopAfterFirstFailure(bool enabled)
		{
			var previous = BuildOptions.StopSolutionBuildAfterFirstFailure;
			BuildOptions.StopSolutionBuildAfterFirstFailure = enabled;
			return JsonSerializer.Serialize(new { success = true, previous, current = BuildOptions.StopSolutionBuildAfterFirstFailure });
		}

		// The IDE's own "Start Without Debugging" (ICSharpCode.SharpDevelop.Project.Commands.Execute
		// -> IProject.Start(false) -> SD.Debugger.StartWithoutDebugging) throws the launched
		// Process away, so an automated caller can neither confirm the game came up nor stop it
		// again. These actions reuse the SAME start info the menu command uses
		// (IProject.CreateStartInfo(), which walks the project's behavior chain) but keep the
		// Process, so a test can assert "still alive after N ms" and then kill it.
		static readonly object runLock = new object();
		static System.Diagnostics.Process runningProcess;
		static string runningProcessOutputFile;

		/// <summary>
		/// Reports whether the Uno DevServer has finished loading its Roslyn workspace and is
		/// actually watching the project for changes.
		/// A DevServer that is merely listening is not yet able to hot reload anything: it first
		/// loads the whole compilation workspace, and only then logs that it is "Observing ...
		/// project directories for metadata changes". An edit saved before that point is simply
		/// never seen, which looks exactly like a hot reload that silently did nothing.
		/// </summary>
		[DevFlowAction("od.hot-reload.status", Description = "Report whether the Uno DevServer for the current solution has finished loading and is watching for changes, plus its log file")]
		public static string GetHotReloadStatus()
		{
			var project = SD.ProjectService.CurrentSolution?.StartupProject;
			var logFile = ICSharpCode.SharpDevelop.Project.HotReload.UnoHotReloadService.GetDevServerLogFile(project);
			if (logFile == null || !File.Exists(logFile))
				return JsonSerializer.Serialize(new { running = false, watching = false, logFile });

			string log;
			try {
				using var stream = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
				using var reader = new StreamReader(stream);
				log = reader.ReadToEnd();
			} catch (IOException ex) {
				return JsonSerializer.Serialize(new { running = true, watching = false, logFile, error = ex.Message });
			}

			return JsonSerializer.Serialize(new {
				running = true,
				watching = log.Contains("project directories for metadata changes", StringComparison.Ordinal),
				metadataUpdater = log.Contains("Metadata updater initialized", StringComparison.Ordinal),
				logFile
			});
		}

		/// <summary>
		/// Runs the very command the Start Hot Reload toolbar button and menu item run, so a test
		/// covers the real journey - adapter selection, build-before-run, launch configuration and
		/// debugger lifecycle - rather than a hand-built ProcessStartInfo that exercises none of it.
		/// </summary>
		[DevFlowAction("od.hot-reload.start-command", Description = "Run the Start Hot Reload command exactly as the toolbar button does")]
		public static string RunStartHotReloadCommand()
		{
			// The toolbar button is disabled while a build runs (only one build can run at a time, and
			// the designer starts its own when a XAML file opens). Run() does not check that itself,
			// so ignoring it silently dropped the launch; report it the way the button would behave.
			var command = new ICSharpCode.SharpDevelop.Project.Commands.ExecuteWithHotReload();
			if (SD.BuildService.IsBuilding)
				return JsonSerializer.Serialize(new { success = false, error = "The Start Hot Reload command is disabled (a build is running)." });
			command.Run();
			return JsonSerializer.Serialize(new { success = true });
		}

		/// <summary>Runs the Apply Hot Reload command, the per-document gesture.</summary>
		[DevFlowAction("od.hot-reload.apply-command", Description = "Run the Apply Hot Reload command for the active document")]
		public static string RunApplyHotReloadCommand()
		{
			// The menu item's EnabledWhen, which calling the command directly does not look at.
			var command = new ICSharpCode.SharpDevelop.Project.HotReload.ApplyHotReloadCommand();
			if (ICSharpCode.SharpDevelop.Project.HotReload.HotReloadWorkflow.DecideApplyAction(ICSharpCode.SharpDevelop.Project.HotReload.HotReloadService.CurrentSession) == ICSharpCode.SharpDevelop.Project.HotReload.HotReloadApplyAction.None
				|| SD.Workbench.ActiveViewContent?.PrimaryFileName == null)
				return JsonSerializer.Serialize(new { success = false, error = "The Apply Hot Reload command is disabled." });
			command.Run();
			return JsonSerializer.Serialize(new { success = true });
		}

		/// <summary>Runs the Stop Hot Reload command, ending the session without touching the app.</summary>
		[DevFlowAction("od.hot-reload.stop-command", Description = "Run the Stop Hot Reload command, ending the session without stopping the application")]
		public static string RunStopHotReloadCommand()
		{
			new ICSharpCode.SharpDevelop.Project.HotReload.StopHotReloadCommand().Run();
			return JsonSerializer.Serialize(new { success = true });
		}

		/// <summary>Reports the live Hot Reload session: framework, state and adapter diagnostics.</summary>
		[DevFlowAction("od.hot-reload.session", Description = "Report the current Hot Reload session - framework, state, capabilities and adapter diagnostics such as its endpoint")]
		public static string GetHotReloadSession()
		{
			var session = ICSharpCode.SharpDevelop.Project.HotReload.HotReloadService.CurrentSession;
			if (session == null)
				return JsonSerializer.Serialize(new { active = false });

			return JsonSerializer.Serialize(new {
				active = true,
				framework = session.Framework,
				state = session.State.ToString(),
				canApplyFromIde = session.Capabilities.CanApplyFromIde,
				requiresSavedFile = session.Capabilities.RequiresSavedFile,
				applyAction = ICSharpCode.SharpDevelop.Project.HotReload.HotReloadWorkflow
					.DecideApplyAction(session).ToString(),
				diagnostics = session.GetDiagnostics(),
			});
		}

		[DevFlowAction("od.hot-reload.start", Description = "Start the startup project through OpenDevelop's explicit Uno Hot Reload launch path and return the sample DevFlow probe port.")]
		public static string StartHotReloadProject()
		{
			var project = SD.ProjectService.CurrentSolution?.StartupProject;
			if (project is not AbstractProject startable)
				return JsonSerializer.Serialize(new { success = false, error = "The solution has no startable startup project." });

			System.Diagnostics.ProcessStartInfo psi;
			try {
				psi = startable.CreateStartInfo();
			} catch (ProjectStartException ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.Message });
			}
			if (!ICSharpCode.SharpDevelop.Project.HotReload.UnoHotReloadService.TryConfigureLaunch(project, psi))
				return JsonSerializer.Serialize(new { success = false, error = "Hot Reload could not be configured for the startup project." });

			var probePort = AllocateLoopbackPort();
			var probeStartupFile = Path.Combine(Path.GetTempPath(), "od-hot-reload-probe-" + Guid.NewGuid().ToString("N") + ".log");
			psi.Environment["OD_UNO_HOT_RELOAD_DEVFLOW_PORT"] = probePort.ToString(System.Globalization.CultureInfo.InvariantCulture);
			psi.Environment["OD_UNO_HOT_RELOAD_PROBE_STARTUP_FILE"] = probeStartupFile;
			psi.UseShellExecute = false;
			psi.RedirectStandardOutput = true;
			psi.RedirectStandardError = true;
			lock (runLock) {
				if (runningProcess != null && !runningProcess.HasExited)
					return JsonSerializer.Serialize(new { success = false, error = $"A process started by OpenDevelop is still running (pid {runningProcess.Id}); call od.stop-project first." });
				try {
					runningProcess = System.Diagnostics.Process.Start(psi);
				} catch (Exception ex) {
					return JsonSerializer.Serialize(new { success = false, error = ex.Message });
				}
				runningProcessOutputFile = Path.Combine(Path.GetTempPath(), "od-hot-reload-" + runningProcess.Id + ".log");
				StartOutputPump(runningProcess, runningProcessOutputFile);
				return JsonSerializer.Serialize(new {
					success = true,
					projectName = project.Name,
					processId = runningProcess.Id,
					probePort,
					probeStartupFile,
					devServerLogFile = ICSharpCode.SharpDevelop.Project.HotReload.UnoHotReloadService.GetDevServerLogFile(project),
					outputFile = runningProcessOutputFile
				});
			}
		}

		static int AllocateLoopbackPort()
		{
			using var listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			return ((IPEndPoint)listener.LocalEndpoint).Port;
		}

		[DevFlowAction("od.run-project", Description = "Start the startup project (or a named project) without debugging, the same way the Debug > Start Without Debugging command does, and return the launched process id so it can be polled with od.run-status and stopped with od.stop-project")]
		public static string RunProject(string projectName = null)
		{
			var solution = SD.ProjectService.CurrentSolution;
			if (solution == null)
				return JsonSerializer.Serialize(new { success = false, error = "No solution is open." });

			IProject project;
			if (string.IsNullOrEmpty(projectName)) {
				project = solution.StartupProject;
				if (project == null)
					return JsonSerializer.Serialize(new { success = false, error = "The solution has no startup project." });
			} else {
				project = solution.Projects.FirstOrDefault(p => string.Equals(p.Name, projectName, StringComparison.OrdinalIgnoreCase));
				if (project == null)
					return JsonSerializer.Serialize(new { success = false, error = $"No project named '{projectName}' in the current solution." });
			}

			if (!project.IsStartable)
				return JsonSerializer.Serialize(new { success = false, error = $"Project '{project.Name}' is not startable (output type is not an executable, or no start program is configured)." });

			// CreateStartInfo lives on AbstractProject, not IProject -- every real project
			// implementation derives from it, so this cast is the supported way to reach the
			// same start info the menu command builds.
			if (project is not AbstractProject startable)
				return JsonSerializer.Serialize(new { success = false, error = $"Project '{project.Name}' does not expose start information." });

			System.Diagnostics.ProcessStartInfo psi;
			try {
				psi = startable.CreateStartInfo();
			} catch (ProjectStartException ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.Message });
			}
			if (psi == null)
				return JsonSerializer.Serialize(new { success = false, error = $"Project '{project.Name}' produced no start info." });

			psi.UseShellExecute = false;
			// Capture the child's console output. For an addin project the child IS another
			// OpenDevelop, and its startup log (which addins loaded, and any AddInTree conflict)
			// is the only external evidence that the addin under test actually came up - the
			// child runs with its DevFlow agent off, so it cannot be asked directly.
			psi.RedirectStandardOutput = true;
			psi.RedirectStandardError = true;

			lock (runLock) {
				if (runningProcess != null && !runningProcess.HasExited)
					return JsonSerializer.Serialize(new { success = false, error = $"A process started by od.run-project is still running (pid {runningProcess.Id}); call od.stop-project first." });

				try {
					runningProcess = System.Diagnostics.Process.Start(psi);
				} catch (Exception ex) {
					return JsonSerializer.Serialize(new { success = false, error = ex.Message });
				}

				runningProcessOutputFile = Path.Combine(Path.GetTempPath(),
					"od-run-" + runningProcess.Id + ".log");
				StartOutputPump(runningProcess, runningProcessOutputFile);

				return JsonSerializer.Serialize(new {
					success = true,
					projectName = project.Name,
					fileName = psi.FileName,
					workingDirectory = psi.WorkingDirectory,
					arguments = psi.Arguments,
					processId = runningProcess.Id,
					outputFile = runningProcessOutputFile
				});
			}
		}

		[DevFlowAction("od.run-status", Description = "Report whether the process launched by od.run-project is still alive (and its exit code once it isn't)")]
		public static string RunStatus()
		{
			lock (runLock) {
				if (runningProcess == null)
					return JsonSerializer.Serialize(new { success = true, running = false, started = false });
				bool exited = runningProcess.HasExited;
				return JsonSerializer.Serialize(new {
					success = true,
					started = true,
					running = !exited,
					processId = runningProcess.Id,
					exitCode = exited ? (int?)runningProcess.ExitCode : null
				});
			}
		}

		/// <summary>
		/// Drains both redirected streams into one file. Both must be drained, or a chatty child
		/// fills its pipe buffer and blocks forever - which would look exactly like the launched
		/// app hanging on startup.
		/// </summary>
		static void StartOutputPump(System.Diagnostics.Process process, string outputFile)
		{
			var sync = new object();
			Action<System.Diagnostics.DataReceivedEventArgs> append = e => {
				if (e.Data == null)
					return;
				try {
					lock (sync)
						File.AppendAllText(outputFile, e.Data + Environment.NewLine);
				} catch (IOException) {
					// A full disk or a deleted temp file must not take down the debugged app.
				}
			};
			process.OutputDataReceived += (_, e) => append(e);
			process.ErrorDataReceived += (_, e) => append(e);
			process.BeginOutputReadLine();
			process.BeginErrorReadLine();
		}

		[DevFlowAction("od.run-output", Description = "Read the console output captured from the process started by od.run-project")]
		public static string RunOutput()
		{
			string path;
			lock (runLock)
				path = runningProcessOutputFile;

			if (string.IsNullOrEmpty(path))
				return JsonSerializer.Serialize(new { success = true, started = false, text = string.Empty });

			try {
				// The pump still holds the file open for appending, so share both read and write.
				using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
				using var reader = new StreamReader(stream);
				return JsonSerializer.Serialize(new {
					success = true,
					started = true,
					outputFile = path,
					text = reader.ReadToEnd()
				});
			} catch (FileNotFoundException) {
				return JsonSerializer.Serialize(new { success = true, started = true, outputFile = path, text = string.Empty });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.Message });
			}
		}

		[DevFlowAction("od.stop-project", Description = "Kill the process tree started by od.run-project")]
		public static string StopProject()
		{
			lock (runLock) {
				if (runningProcess == null)
					return JsonSerializer.Serialize(new { success = true, stopped = false, reason = "Nothing was started by od.run-project." });

				var process = runningProcess;
				runningProcess = null;
				try {
					if (!process.HasExited)
						process.Kill(entireProcessTree: true);
				} catch (Exception ex) {
					return JsonSerializer.Serialize(new { success = false, error = ex.Message });
				} finally {
					process.Dispose();
				}
				return JsonSerializer.Serialize(new { success = true, stopped = true });
			}
		}

		[DevFlowAction("od.output-text", Description = "Get the full accumulated text of an Output pad category (default: 'Build')")]
		public static string GetOutputText(string category = "Build")
		{
			IOutputCategory outputCategory = string.Equals(category, "Build", StringComparison.OrdinalIgnoreCase)
				? SD.OutputPad.BuildCategory
				: SD.OutputPad.GetOrCreateCategory(category);

			string text = (outputCategory as MessageViewCategory)?.Text;
			return JsonSerializer.Serialize(new {
				category,
				text = text ?? string.Empty
			});
		}

		[DevFlowAction("od.output-append", Description = "TEST-ONLY: append a line to an Output pad category, as the IDE's own services do, and return the category that the pad shows afterwards")]
		public static async Task<string> AppendOutput(string category, string text)
		{
			OutputChannel.Write(category, text);
			// The pad takes new text over in an operation of its own.
			await Application.Current.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
			return JsonSerializer.Serialize(new { success = true, selectedCategory = (SD.OutputPad.CurrentCategory as MessageViewCategory)?.Category });
		}

		[DevFlowAction("od.error-list", Description = "Get the Error List pad's actual task collection (TaskService.Tasks) - a separate code path from od.build-solution's own BuildResults: errors reach here asynchronously via UIBuildFeedbackSink.ReportError -> TaskService.Add, dispatched with InvokeAsyncAndForget, so this can lag slightly behind od.build-solution's return and (since od.build-solution bypasses the Build menu command's TaskService.ClearExceptCommentTasks() call) accumulates across multiple builds unless od.error-list.clear is called first")]
		public static string GetErrorList()
		{
			var tasks = TaskService.Tasks.Where(t => !TaskService.IsRepeatedByBuild(t)).Select(t => new {
				source = t.IsLive ? "LiveAnalysis" : "Build",
				type = t.TaskType.ToString(),
				description = t.Description,
				file = t.FileName?.ToString(),
				line = t.Line,
				column = t.Column,
				helpLink = t.HelpLink,
				canOpenHelpLink = !string.IsNullOrEmpty(ICSharpCode.SharpDevelop.Extensibility.ShellContextKey.GetValue(ICSharpCode.SharpDevelop.Extensibility.ShellContextKey.TaskHelpLink.Name,
					new System.Windows.Controls.ListView { ItemsSource = new[] { t }, SelectedIndex = 0 }))
			}).ToArray();
			return JsonSerializer.Serialize(new {
				count = tasks.Length,
				errorCount = tasks.Count(t => t.type == "Error"),
				warningCount = tasks.Count(t => t.type == "Warning"),
				// Whether the pad is the selected tab of its group.
				isSelected = OpenDevelopMefHost.ExportProvider.GetExportedValue<ErrorListViewModel>().IsSelected,
				tasks
			});
		}

		[DevFlowAction("od.error-list.filter", Description = "Set the Error List's scope (EntireSolution, OpenDocuments, CurrentProject, CurrentDocument) and source (BuildAndLiveAnalysis, BuildOnly, LiveAnalysisOnly), then return the rows it lists and its counts")]
		public static string SetErrorListFilter(string scope, string source)
		{
			var model = OpenDevelopMefHost.ExportProvider.GetExportedValue<ErrorListViewModel>();
			model.Scope = Enum.Parse<ErrorListScope>(scope);
			model.Source = Enum.Parse<ErrorListSource>(source);
			return JsonSerializer.Serialize(new {
				errorCount = TaskService.ListedCount(TaskType.Error),
				warningCount = TaskService.ListedCount(TaskType.Warning),
				listed = model.ListedTasks.Select(t => new { source = t.IsLive ? "LiveAnalysis" : "Build", description = t.Description, file = t.FileName?.ToString() }).ToArray()
			});
		}

		[DevFlowAction("od.error-list.toolbar", Description = "The Error List pad's toolbar as laid out: each visible item's kind (Scope, Errors, Warnings, Messages, Source, Separator or its type), its text, and its left/right edges in toolbar coordinates, in toolbar order. Errors/Warnings/Messages are told apart by their tooltips. Shows the pad first so the toolbar has a layout")]
		public static string GetErrorListToolbar()
		{
			var model = OpenDevelopMefHost.ExportProvider.GetExportedValue<ErrorListViewModel>();
			SD.Workbench.GetPad(typeof(ErrorListPad))?.BringPadToFront();
			var toolBar = model.ToolBar;
			if (toolBar == null)
				return JsonSerializer.Serialize(new { success = false, error = "The Error List toolbar has not been created." });
			toolBar.UpdateLayout();
			static string Kind(object item) => item switch {
				ErrorListScopeComboBox => "Scope",
				ErrorListSourceComboBox => "Source",
				Separator => "Separator",
				System.Windows.Controls.Primitives.ToggleButton t when (t.ToolTip?.ToString() ?? "").Contains("errors", StringComparison.OrdinalIgnoreCase) => "Errors",
				System.Windows.Controls.Primitives.ToggleButton t when (t.ToolTip?.ToString() ?? "").Contains("warnings", StringComparison.OrdinalIgnoreCase) => "Warnings",
				System.Windows.Controls.Primitives.ToggleButton t when (t.ToolTip?.ToString() ?? "").Contains("messages", StringComparison.OrdinalIgnoreCase) => "Messages",
				_ => item.GetType().Name,
			};
			static string Text(object item) => item switch {
				ContentControl { Content: var content } control => content is FrameworkElement ? string.Join(" ", TextBlocks(control).Select(b => b.Text).Where(s => s.Length > 0)) : content?.ToString(),
				ComboBox combo => combo.SelectedItem?.ToString() ?? combo.Text,
				_ => null,
			};
			var items = toolBar.Items.OfType<FrameworkElement>().Where(e => e.IsVisible).Select(e => {
				var left = e.TranslatePoint(new Point(0, 0), toolBar);
				return new { kind = Kind(e), text = Text(e), left = left.X, right = left.X + e.ActualWidth, top = left.Y, bottom = left.Y + e.ActualHeight };
			}).ToArray();
			return JsonSerializer.Serialize(new { success = true, items, errorCount = TaskService.ListedCount(TaskType.Error) });
		}

		static IEnumerable<TextBlock> TextBlocks(DependencyObject parent)
		{
			for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++) {
				var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
				if (child is TextBlock block)
					yield return block;
				foreach (var nested in TextBlocks(child))
					yield return nested;
			}
		}

		[DevFlowAction("od.error-list.clear", Description = "Clear the Error List pad's task collection (TaskService.ClearExceptCommentTasks) - the same reset the Build menu command does before a build, which od.build-solution's direct SD.BuildService.BuildAsync call does not do on its own")]
		public static string ClearErrorList()
		{
			TaskService.ClearExceptCommentTasks();
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.output-pad.status", Description = "Get the Output pad's actual dock visibility state. isVisible alone is NOT enough to prove the pad was actually shown - the ItemsSource-driven insert of a pane that isn't part of the persisted layout can tab-dock it behind an unrelated pane (regressed once: DockWorkspace.BeforeInsertAnchorable ignored ToolPaneModel.PreferredDockSide, so a first-ever show landed wherever AvalonDock's own fallback picked). isSelected is the front-most-tab-in-its-group flag - isVisible && isSelected is what the user would actually see on screen.")]
		public static string GetOutputPadStatus()
		{
			var pane = SD.OutputPad as ToolPaneModel;
			return JsonSerializer.Serialize(new {
				isVisible = pane?.IsVisible ?? false,
				isSelected = pane?.IsSelected ?? false,
				isActive = pane?.IsActive ?? false,
			});
		}


		[DevFlowAction("od.addins", Description = "List loaded addins for diagnostics")]
		public static string GetLoadedAddIns()
		{
			return JsonSerializer.Serialize(new {
				addins = SD.AddInTree.AddIns.Select(a => new {
					name = a.Name,
					fileName = a.FileName,
					enabled = a.Enabled,
					suspended = a.Suspended,
					action = a.Action.ToString()
				}).ToArray()
			});
		}
		
		[DevFlowAction("od.addin.suspend", Description = "Suspend an AddIn by identity (e.g. ICSharpCode.ILSpyAddIn), or resume it with suspended=false. Takes effect at once, needs no restart, and is remembered across restarts until the AddIn is resumed. Nothing is unloaded: nothing is built from its codons from then on, as if their conditions failed; what was already built stays. suspended defaults to true")]
		public static string SuspendAddIn(string identity, bool suspended = true)
		{
			var addIn = SD.AddInTree.AddIns.FirstOrDefault(a => a.Manifest.Identities.ContainsKey(identity));
			if (addIn == null)
				return JsonSerializer.Serialize(new { success = false, error = "No AddIn with identity " + identity });
			if (suspended)
				AddInManager.Suspend(new[] { addIn });
			else
				AddInManager.Resume(new[] { addIn });
			return JsonSerializer.Serialize(new { success = true, identity, suspended = addIn.Suspended });
		}

		[DevFlowAction("od.toolbar.click", Description = "Click a main-window toolbar button by its AddIn tree id (the ToolbarItem codon's id): reports whether it was found, enabled and visible, and clicks it as the user would")]
		public static string ClickToolBarButton(string id)
		{
			var window = System.Windows.Application.Current?.MainWindow;
			if (window == null)
				return JsonSerializer.Serialize(new { success = false, error = "No main window" });
			// ToolBarButton is internal to ICSharpCode.Core.Presentation; its codon is the only identity it keeps.
			var buttons = new List<System.Windows.Controls.Button>();
			void Walk(System.Windows.DependencyObject node)
			{
				if (node is System.Windows.Controls.Button b && b.GetType().Name == "ToolBarButton")
					buttons.Add(b);
				for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); i++)
					Walk(System.Windows.Media.VisualTreeHelper.GetChild(node, i));
			}
			Walk(window);
			var codonField = typeof(ICSharpCode.Core.Presentation.MenuService).Assembly
				.GetType("ICSharpCode.Core.Presentation.ToolBarButton")?
				.GetField("codon", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
			if (codonField == null)
				return JsonSerializer.Serialize(new { success = false, error = "ToolBarButton.codon not found" });
			var button = buttons.FirstOrDefault(b => ((ICSharpCode.Core.Codon)codonField.GetValue(b)).Id == id);
			if (button == null)
				return JsonSerializer.Serialize(new { success = true, found = false, buttons = buttons.Count });
			bool visible = button.IsVisible, enabled = button.IsEnabled;
			if (visible && enabled)
				((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(button).GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)).Invoke();
			return JsonSerializer.Serialize(new { success = true, found = true, visible, enabled, clicked = visible && enabled, tooltip = button.ToolTip?.ToString() });
		}

		[DevFlowAction("od.keybindings.bindings", Description = "List the keyboard bindings installed on the main window: the gesture (display text, key, modifiers) and the type of the command each runs")]
		public static string KeyBindingsOfTheMainWindow()
		{
			var window = System.Windows.Application.Current?.MainWindow;
			if (window == null)
				return JsonSerializer.Serialize(new { success = false, error = "No main window" });
			var bindings = window.InputBindings.OfType<System.Windows.Input.InputBinding>().Select(b => {
				var gesture = b.Gesture as System.Windows.Input.KeyGesture;
				return new {
					gesture = gesture == null ? null : ICSharpCode.Core.Presentation.MenuService.GetDisplayStringForShortcut(gesture),
					key = gesture?.Key.ToString(),
					modifiers = gesture?.Modifiers.ToString(),
					command = b.Command?.GetType().Name
				};
			}).ToArray();
			return JsonSerializer.Serialize(new { success = true, count = bindings.Length, bindings });
		}

		[DevFlowAction("od.keybindings.invoke", Description = "Run the command bound to a gesture (e.g. F8, Ctrl+Shift+F8) on the main window, by the path a key press takes (its InputBinding): reports whether a binding exists, whether it could execute, and whether it did. With projectsPad true, one bound on the tree of the Projects pad")]
		public static string InvokeKeyBinding(string gesture, bool projectsPad = false)
		{
			System.Windows.UIElement window = System.Windows.Application.Current?.MainWindow;
			if (projectsPad)
				window = (OpenDevelopMefHost.ExportProvider.GetExportedValue<ICSharpCode.SharpDevelop.Services.ProjectBrowserViewModel>().Content as ICSharpCode.SharpDevelop.Services.ProjectBrowserView)?.StickyTree.Tree;
			if (window == null)
				return JsonSerializer.Serialize(new { success = false, error = "No main window" });
			System.Windows.Input.KeyGesture wanted;
			try {
				wanted = ICSharpCode.Core.Presentation.MenuService.ParseShortcut(gesture);
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = "Not a gesture: " + ex.Message });
			}
			var binding = window.InputBindings.OfType<System.Windows.Input.InputBinding>().FirstOrDefault(b =>
				b.Gesture is System.Windows.Input.KeyGesture g && g.Key == wanted.Key && g.Modifiers == wanted.Modifiers);
			if (binding == null || binding.Command == null)
				return JsonSerializer.Serialize(new { success = true, bound = false, canExecute = false, executed = false });
			bool canExecute = binding.Command.CanExecute(null);
			if (canExecute)
				binding.Command.Execute(null);
			return JsonSerializer.Serialize(new { success = true, bound = true, canExecute, executed = canExecute });
		}

		[DevFlowAction("od.keybindings.chord", Description = "Press a key chord (two strokes, e.g. first Ctrl+K, second Ctrl+C) on the main window as its key presses would, through the same chord router: reports whether the first stroke was taken as the start of a chord and whether the second completed one whose command ran")]
		public static string RunKeyChord(string first, string second)
		{
			var window = SD.Workbench.MainWindow as System.Windows.UIElement;
			bool executed;
			bool taken = ICSharpCode.Core.Presentation.KeyBindingService.Default.TryRunChord(window, first, second, out executed);
			return JsonSerializer.Serialize(new { success = true, started = taken, executed });
		}

		[DevFlowAction("od.keybindings.overrides", Description = "The user's keyboard shortcut overrides (command key -> gesture, empty meaning no shortcut), as KeyBindings.xml holds them")]
		public static string KeyBindingOverrides()
		{
			return JsonSerializer.Serialize(new { success = true, overrides = ICSharpCode.Core.Presentation.KeyBindingService.Default.UserOverrides });
		}

		[DevFlowAction("od.keybindings.scheme", Description = "Choose a key scheme (VisualStudio, SharpDevelop, Rider or one of the user), as the Keyboard page does; without a name only report the one in use and the ones there are")]
		public static string KeyScheme(string name = "")
		{
			var service = ICSharpCode.Core.Presentation.KeyBindingService.Default;
			var model = new ICSharpCode.Core.Presentation.KeySchemesModel(ICSharpCode.Core.Presentation.CommandCatalog.Build(SD.AddInTree.AddIns, ICSharpCode.Core.Presentation.ExternalCommands.All()), service);
			if (!string.IsNullOrEmpty(name)) {
				if (model.Schemes.All(s => s.Id != name))
					return JsonSerializer.Serialize(new { success = false, error = "There is no such scheme" });
				model.Select(name);
				if (model.IsDirty)
					model.Commit(service);
			}
			return JsonSerializer.Serialize(new { success = true, active = service.ActiveScheme, schemes = model.Schemes.Select(s => s.Id).ToArray() });
		}
		[DevFlowAction("od.keybindings.catalog", Description = "The commands that can have a keyboard shortcut (the AddIn tree's items grouped by command): key, name, manifest default, item count, routed or not")]
		public static string KeyBindingCatalog()
		{
			var catalog = ICSharpCode.Core.Presentation.CommandCatalog.Build(SD.AddInTree.AddIns, ICSharpCode.Core.Presentation.ExternalCommands.All());
			var service = ICSharpCode.Core.Presentation.KeyBindingService.Default;
			return JsonSerializer.Serialize(new {
				success = true,
				count = catalog.Count,
				commands = catalog.Select(e => new {
					key = e.Key, name = e.DisplayName, defaultGesture = e.DefaultGesture, items = e.Items.Count, routed = e.IsRouted,
					current = service.ResolveText(e.Key, e.DefaultGesture)
				})
			});
		}

		[DevFlowAction("od.keybindings.set", Description = "Give a command (key such as class:ICSharpCode.SharpDevelop.Project.Commands.Clean) an override; an empty gesture means no shortcut. Applies at once and is saved in KeyBindings.xml")]
		public static string SetKeyBinding(string commandKey, string gesture)
		{
			try {
				ICSharpCode.Core.Presentation.KeyBindingService.Default.SetOverride(commandKey, gesture);
			} catch (FormatException ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.Message });
			}
			return JsonSerializer.Serialize(new { success = true, commandKey, gesture });
		}

		[DevFlowAction("od.keybindings.reset", Description = "Remove the override of a command, or of every command when commandKey is empty: the shortcuts of the key scheme apply again")]
		public static string ResetKeyBinding(string commandKey = "")
		{
			if (string.IsNullOrEmpty(commandKey))
				ICSharpCode.Core.Presentation.KeyBindingService.Default.ResetAll();
			else
				ICSharpCode.Core.Presentation.KeyBindingService.Default.ResetOverride(commandKey);
			return JsonSerializer.Serialize(new { success = true, commandKey });
		}

		[DevFlowAction("od.debug.output", Description = "Read the Debug output category text (diagnostics)")]
		public static string GetDebugOutput()
		{
			// Resolved via the already-registered IOutputPadHost service, not
			// OpenDevelopMefHost.ExportProvider.GetExportedValue<CompilerMessageViewViewModel>():
			// that call resolves a *different* MEF contract than the "ToolPane" one
			// DockWorkspace.ToolPanes already constructed the real instance under, building a
			// second, distinct instance whose constructor crashes on its own
			// SD.Services.AddService(typeof(IOutputPad), ...) call ("duplicate key", confirmed live).
			var output = SD.Services.GetService(typeof(IOutputPadHost)) as IOutputPadHost;
			var selectedCategory = output?.SelectedMessageViewCategory;
			var control = output?.Content as FrameworkElement;
			return JsonSerializer.Serialize(new {
				text = GetOutputCategoryText("Debug"),
				selectedCategory = selectedCategory?.Category,
				isOutputVisible = control?.IsVisible ?? false
			});
		}

		[DevFlowAction("od.debug.service-info", Description = "Inspect debugger service registration and state")]
		public static string GetDebuggerServiceInfo()
		{
			var debugger = SD.GetService<IDebuggerService>();
			return JsonSerializer.Serialize(new {
				available = debugger != null,
				typeName = debugger?.GetType().FullName,
				isDebugging = debugger?.IsDebugging ?? false,
				isProcessRunning = debugger?.IsProcessRunning ?? false
			});
		}

		[DevFlowAction("od.debug.location", Description = "Read the current debugger stop location for an asynchronous F5 integration journey")]
		public static string GetDebugLocation()
		{
			var debugger = SD.Debugger;
			return SerializeDebugLocation(debugger.IsDebugging
				&& !debugger.IsProcessRunning
				&& GetIntProperty(debugger, "CurrentLine") > 0);
		}
		
		[DevFlowAction("od.debug.external", Description = "The current external debug session (a debug adapter, Node or browser): whether it runs and is paused, its call stack, and the locals of its selected frame; waitForPauseSeconds waits for it to pause")]
		public static async Task<string> GetExternalDebugSessionAsync(int waitForPauseSeconds = 0)
		{
			var deadline = DateTime.UtcNow.AddSeconds(Math.Max(0, waitForPauseSeconds));
			var session = ICSharpCode.SharpDevelop.Debugging.ExternalDebugSessions.Current;
			while ((session == null || !session.IsPaused) && DateTime.UtcNow < deadline) {
				await Task.Delay(100);
				session = ICSharpCode.SharpDevelop.Debugging.ExternalDebugSessions.Current;
			}
			if (session == null)
				return JsonSerializer.Serialize(new { success = true, active = false, paused = false });
			var inspection = session as ICSharpCode.SharpDevelop.Debugging.IExternalDebugInspection;
			var frames = session.IsPaused && inspection != null ? inspection.GetStackFrames() : Array.Empty<ICSharpCode.SharpDevelop.Debugging.ExternalStackFrame>();
			string frameId = ICSharpCode.SharpDevelop.Debugging.ExternalDebugSessions.SelectedFrameId ?? frames.FirstOrDefault()?.Id;
			IReadOnlyList<ICSharpCode.SharpDevelop.Debugging.ExternalDebugValue> locals = Array.Empty<ICSharpCode.SharpDevelop.Debugging.ExternalDebugValue>();
			if (frameId != null && inspection != null) {
				try {
					locals = await inspection.GetLocalsAsync(frameId, CancellationToken.None);
				} catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or OperationCanceledException or TimeoutException) {
					// The session ended (or resumed) while its locals were read: answer as for an ended session, not with
					// the connection's error, unless it is still the current paused one.
					if (!ReferenceEquals(ICSharpCode.SharpDevelop.Debugging.ExternalDebugSessions.Current, session) || !session.IsPaused)
						return JsonSerializer.Serialize(new { success = true, active = ICSharpCode.SharpDevelop.Debugging.ExternalDebugSessions.Current != null, paused = false });
					throw;
				}
			}
			return JsonSerializer.Serialize(new {
				success = true,
				active = true,
				paused = session.IsPaused,
				frames = frames.Select(f => new { id = f.Id, name = f.Name, file = f.FilePath, line = f.Line }).ToArray(),
				selectedFrameId = frameId,
				locals = locals.Select(v => new { name = v.Name, value = v.Value, type = v.Type, expandable = v.ObjectId != null }).ToArray(),
			});
		}

		[DevFlowAction("od.debug.external-command", Description = "Run Continue, Step Over, Step Into, Step Out or Stop (continue, stepover, stepinto, stepout, stop) through the commands F5, F10, F11, Shift+F11 and Shift+F5 run")]
		public static string RunExternalDebugCommand(string command)
		{
			Action run;
			switch ((command ?? string.Empty).ToLowerInvariant()) {
				case "continue": run = new ICSharpCode.SharpDevelop.Project.Commands.ContinueDebuggingCommand().Run; break;
				case "stepover": run = new ICSharpCode.SharpDevelop.Project.Commands.StepDebuggingCommand().Run; break;
				case "stepinto": run = new ICSharpCode.SharpDevelop.Project.Commands.StepIntoDebuggingCommand().Run; break;
				case "stepout": run = new ICSharpCode.SharpDevelop.Project.Commands.StepOutDebuggingCommand().Run; break;
				case "stop": run = new ICSharpCode.SharpDevelop.Project.Commands.StopDebuggingCommand().Run; break;
				default: return JsonSerializer.Serialize(new { success = false, error = "unknown command: " + command });
			}
			run();
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.debug.breakpoints", Description = "List every debugger breakpoint currently registered (file and line)")]
		public static string GetDebugBreakpoints()
		{
			var breakpoints = SD.BookmarkManager.Bookmarks
				.Where(bookmark => bookmark.GetType().Name == "BreakpointBookmark")
				.Select(bookmark => new { file = bookmark.FileName?.ToString(), line = bookmark.LineNumber })
				.ToArray();
			return JsonSerializer.Serialize(new { success = true, breakpoints });
		}

		[DevFlowAction("od.debug.clear-breakpoints", Description = "Clear debugger breakpoints for one file or all files")]
		public static string ClearDebugBreakpoints(string filePath = null)
		{
			if (string.IsNullOrEmpty(filePath)) {
				SD.BookmarkManager.RemoveAll(IsBreakpointBookmark);
			} else {
				var fileName = FileName.Create(filePath);
				SD.BookmarkManager.RemoveAll(b => IsBreakpointBookmark(b) && b.FileName == fileName);
			}
			return JsonSerializer.Serialize(new { success = true, remaining = GetAllBreakpointDtos() });
		}
		
		[DevFlowAction("od.debug.set-breakpoint", Description = "Set a breakpoint at file:line and return breakpoint lines for that file. With column, toggles the breakpoint of the statement at that position, as F9 does with the caret there")]
		public static string SetDebugBreakpoint(string filePath, int line, int column = 0)
		{
			var fileName = FileName.Create(filePath);
			var viewContent = SD.FileService.OpenFile(fileName);
			var editor = viewContent?.GetService<ITextEditor>();
			if (editor == null) {
				return JsonSerializer.Serialize(new { success = false, error = "No text editor for " + filePath });
			}
			
			bool exists = SD.BookmarkManager.GetBookmarks(fileName)
				.Where(IsBreakpointBookmark)
				.Any(b => b.LineNumber == line);
			if (column > 0) {
				SD.Debugger.ToggleBreakpointAt(editor, line, column);
			} else if (!exists) {
				SD.Debugger.ToggleBreakpointAt(editor, line);
				if (!SD.BookmarkManager.GetBookmarks(fileName).Any(b => IsBreakpointBookmark(b) && b.LineNumber == line)) {
					return JsonSerializer.Serialize(new { success = false, error = "Line " + line + " has no code to stop on.", file = filePath, lines = GetBreakpointLines(fileName) });
				}
			}
			
			return JsonSerializer.Serialize(new {
				success = true,
				file = filePath,
				lines = GetBreakpointLines(fileName),
				// One entry per breakpoint: a line can hold several, each for a statement of its own
				positions = SD.BookmarkManager.GetBookmarks(fileName).Where(IsBreakpointBookmark)
					.Select(b => new { line = b.LineNumber, column = b.ColumnNumber, statement = b.IsDistinguishedByColumn }).ToArray()
			});
		}
		
		[DevFlowAction("od.debug.start", Description = "Start debugging a project and optionally wait for a stopped event")]
		public static async Task<string> StartDebugAsync(string projectPath = null, bool waitForStop = true, int timeoutSeconds = 30)
		{
			var debugger = SD.Debugger;
			if (debugger == null) {
				return JsonSerializer.Serialize(new { started = false, error = "Debugger service not available." });
			}
			if (debugger.IsDebugging) {
				return JsonSerializer.Serialize(new { started = false, error = "Already debugging." });
			}
			
			if (!string.IsNullOrEmpty(projectPath)) {
				// Only open when the project isn't already loaded. OpenSolutionOrProject on a bare
				// .csproj builds an ad-hoc single-project solution and CLOSES the current one,
				// which discards its breakpoint bookmarks - so "set a breakpoint, then debug this
				// project" silently lost every breakpoint whenever the project was already part of
				// the open solution. That is exactly the shape of a Stride game: the generated
				// "<Game>.Desktop" launcher is added to the game's own solution and made the
				// startup project, so debugging it by path threw away the breakpoints the
				// developer had just set in the game's scripts and the session ran straight
				// through. Reopening a solution that is already open is never what the caller
				// wants here.
				string fullProjectPath = Path.GetFullPath(projectPath);
				bool alreadyLoaded = SD.ProjectService.CurrentSolution?.Projects
					.Any(p => string.Equals(p.FileName.ToString(), fullProjectPath, StringComparison.OrdinalIgnoreCase)) ?? false;
				if (!alreadyLoaded) {
					SD.ProjectService.OpenSolutionOrProject(FileName.Create(projectPath));
				}
			}
			
			// A start that never stops says nothing about why; the Debug output (adapter errors and its
			// "still waiting for the runtime" notice with the adapter log tail) usually does.
			var debugOutput = new System.Collections.Concurrent.ConcurrentQueue<string>();
			Action<string> collectDebugOutput = debugOutput.Enqueue;
			BaseDebuggerService.DebugMessagePrinted += collectDebugOutput;
			bool stopped;
			try {
				int stopSequence = GetIntProperty(debugger, "CurrentStopSequence");
				var stopTask = waitForStop ? WaitForStopAsync(debugger, timeoutSeconds, stopSequence) : Task.FromResult(true);
				Task startTask = InvokeTaskAsync(debugger, "StartProjectAsync", projectPath);
				if (startTask != null) {
					await startTask;
				} else {
					var project = ResolveProject(projectPath);
					if (project == null) {
						return JsonSerializer.Serialize(new { started = false, error = "No project to debug." });
					}
					project.Start(true);
				}

				stopped = waitForStop && await stopTask;
			} finally {
				BaseDebuggerService.DebugMessagePrinted -= collectDebugOutput;
			}
			string debugOutputTail = null;
			if (waitForStop && !stopped) {
				string text = string.Concat(debugOutput);
				debugOutputTail = text.Length > 4000 ? text.Substring(text.Length - 4000) : text;
			}
			return JsonSerializer.Serialize(new {
				started = debugger.IsDebugging || stopped,
				stopped,
				isDebugging = debugger.IsDebugging,
				isProcessRunning = debugger.IsProcessRunning,
				threadId = GetIntProperty(debugger, "CurrentThreadId"),
				currentFile = GetStringProperty(debugger, "CurrentFile"),
				currentLine = GetIntProperty(debugger, "CurrentLine"),
				debugOutputTail
			});
		}

		/// <summary>
		/// Runs the very command object a keyboard gesture is bound to, so a test can cover the
		/// real Run/Stop journey - build-before-run, Hot Reload adapter selection and debugger
		/// lifecycle all included - without depending on synthetic OS keystrokes.
		/// Native key injection is not a reliable substitute on this host: macOS only delivers an
		/// ordinary keyDown to its key window, and a DevFlow-activated window is frequently not
		/// key (od.activate reports isActive=false), so the keystroke is silently dropped with no
		/// event and no error. Only the OS input leg is skipped here; everything the gesture
		/// actually triggers inside the IDE still runs.
		/// </summary>
		[DevFlowAction("od.workbench.invoke-shortcut", Description = "Run the command bound to a keyboard shortcut (F5, Ctrl+F5, Shift+F5, Ctrl+S) through the same command object the key binding uses")]
		public static string InvokeShortcut(string gesture)
		{
			switch ((gesture ?? "").Trim().ToLowerInvariant()) {
				case "f5":
					new ICSharpCode.SharpDevelop.Project.Commands.ContinueDebuggingCommand().Run();
					break;
				case "ctrl+f5":
#pragma warning disable OD0001 // The IDE's own menu command.
					new ICSharpCode.SharpDevelop.Project.Commands.ExecuteWithoutDebugger().Run();
#pragma warning restore OD0001
					break;
				case "shift+f5":
					new ICSharpCode.SharpDevelop.Project.Commands.StopDebuggingCommand().Run();
					break;
				case "ctrl+s":
					new ICSharpCode.SharpDevelop.Commands.SaveFile().Run();
					break;
				default:
					return JsonSerializer.Serialize(new { success = false, error = "Unsupported gesture: " + gesture });
			}
			return JsonSerializer.Serialize(new { success = true, gesture });
		}

		[DevFlowAction("od.debug.run-without-debugging", Description = "Start the project without debugging (Run Without Debugging), as the menu command does; the IDE does not track the program. Pass waitForExitSeconds > 0 to wait for it and report its exit code, and whether the IDE entered the debugging state")]
		public static async Task<string> RunWithoutDebuggingAsync(string projectPath = null, int waitForExitSeconds = 0)
		{
			var debugger = SD.Debugger;
			if (debugger == null) {
				return JsonSerializer.Serialize(new { success = false, error = "Debugger service not available." });
			}
			if (debugger.IsDebugging) {
				return JsonSerializer.Serialize(new { success = false, error = "Already debugging." });
			}
			var project = ResolveProject(projectPath);
			if (project == null) {
				return JsonSerializer.Serialize(new { success = false, error = "No project to run." });
			}
			if (project is not AbstractProject abstractProject) {
				return JsonSerializer.Serialize(new { success = false, error = "The project cannot produce a start info." });
			}
			debugger.StartWithoutDebugging(abstractProject.CreateStartInfo());
			bool debuggingAfterStart = debugger.IsDebugging;
			var process = debugger.GetType().GetProperty("LastProcessStartedWithoutDebugging")?.GetValue(debugger) as System.Diagnostics.Process;
			if (process == null)
				return JsonSerializer.Serialize(new { success = false, error = "No process was started.", isDebugging = debuggingAfterStart });
			if (waitForExitSeconds <= 0)
				return JsonSerializer.Serialize(new { success = true, processId = process.Id, isDebugging = debuggingAfterStart });
			using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(waitForExitSeconds));
			try {
				await process.WaitForExitAsync(timeout.Token);
			} catch (OperationCanceledException) {
				return JsonSerializer.Serialize(new { success = false, error = "The program did not exit in time.", processId = process.Id, isDebugging = debuggingAfterStart });
			}
			return JsonSerializer.Serialize(new {
				success = true,
				processId = process.Id,
				exited = true,
				exitCode = process.ExitCode,
				isDebugging = debuggingAfterStart || debugger.IsDebugging
			});
		}
		
		[DevFlowAction("od.launch-target.status", Description = "The launch-target drop-down for the project: whether it shows, the active target framework, the selected launch profile (preference), the profile Run/Debug would apply (launchProfile) and the stored device preferences and every entry (kind, label, targetFramework, profileName, isSelected, platform, deviceId)")]
		public static string LaunchTargetStatus(string projectPath = null)
		{
			var project = ResolveProject(projectPath);
			if (project == null)
				return JsonSerializer.Serialize(new { success = false, error = "No project." });
			var state = LaunchTargetService.GetState(project);
			// GetState hides the control for a launchSettings.json that is invalid or unreadable; report that here
			// instead of throwing, as starting the project would.
			string launchProfile = null, launchError = null;
			try {
				launchProfile = LaunchTargetService.GetLaunchProfile(project)?.Name;
			} catch (Exception ex) when (ex is ProjectStartException || ex is IOException || ex is UnauthorizedAccessException) {
				launchError = ex.Message;
			}
			return JsonSerializer.Serialize(new {
				success = true,
				visible = state.Visible,
				activeTargetFramework = state.ActiveTargetFramework,
				selectedProfile = project.Preferences.Get(LaunchSettingsProfile.SelectedProfilePreferenceKey, string.Empty),
				launchProfile,
				launchError,
				// The raw per-project device preferences F5 reads (Debugger.AddIn's SimulatorPreferenceKey and DevicePreferenceKey)
				iosSimulatorUdid = project.Preferences.Get("IosSimulatorUdid", string.Empty),
				androidSerial = project.Preferences.Get("AndroidDebugSerial", string.Empty),
				entries = state.Entries.Select(e => new {
					kind = e.Kind.ToString(), label = e.Label, targetFramework = e.TargetFramework,
					profileName = e.ProfileName, isSelected = e.IsSelected, platform = e.Platform, deviceId = e.DeviceId
				}).ToArray()
			});
		}

		[DevFlowAction("od.launch-target.select", Description = "Choose a launch-target entry by its label, as the toolbar drop-down does: a profile selects it and its target framework, an 'add profile' entry (labelled with its target framework) writes the profile into launchSettings.json first, a device entry stores the project's device preference only")]
		public static string LaunchTargetSelect(string label, string projectPath = null)
		{
			var project = ResolveProject(projectPath);
			if (project == null)
				return JsonSerializer.Serialize(new { success = false, error = "No project." });
			var entry = LaunchTargetService.GetState(project).Entries.FirstOrDefault(e => e.Label == label);
			if (entry == null)
				return JsonSerializer.Serialize(new { success = false, error = "No launch-target entry labelled '" + label + "'." });
			try {
				LaunchTargetService.Apply(project, entry);
			} catch (LaunchSettingsEditException ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.Message });
			}
			return JsonSerializer.Serialize(new { success = true, profile = entry.ProfileName });
		}

		[DevFlowAction("od.debug.attach", Description = "Attach to a running process by id")]
		public static async Task<string> AttachDebugAsync(int processId, bool waitForStop = false, int timeoutSeconds = 30)
		{
			var debugger = SD.Debugger;
			if (debugger == null) {
				return JsonSerializer.Serialize(new { attached = false, error = "Debugger service not available." });
			}
			int stopSequence = GetIntProperty(debugger, "CurrentStopSequence");
			var wait = waitForStop ? WaitForStopAsync(debugger, timeoutSeconds, stopSequence) : Task.FromResult(true);
			await InvokeTaskAsync(debugger, "AttachAsync", processId);
			bool stopped = waitForStop && await wait;
			return JsonSerializer.Serialize(new {
				attached = debugger.IsDebugging || stopped,
				stopped,
				isDebugging = debugger.IsDebugging,
				isProcessRunning = debugger.IsProcessRunning
			});
		}

		[DevFlowAction("od.debug.stop", Description = "Stop the current debug session")]
		public static string StopDebug()
		{
			// Idempotent: with no session, WindowsDebugger.Stop() pops a modal
			// "Can not perform action because no process is debugged." dialog - fine for an
			// interactive menu click, but it blocks DevFlow callers (tests clean up with a
			// finally-stop even after an explicit stop). Skip instead.
			if (!SD.Debugger.IsDebugging) {
				return JsonSerializer.Serialize(new {
					success = true,
					skipped = true,
					reason = "no active debug session",
					isDebugging = false,
					isProcessRunning = false
				});
			}
			SD.Debugger.Stop();
			return JsonSerializer.Serialize(new {
				success = true,
				isDebugging = SD.Debugger.IsDebugging,
				isProcessRunning = SD.Debugger.IsProcessRunning
			});
		}
		
		[DevFlowAction("od.debug.continue", Description = "Continue debugging and optionally wait for the next stop")]
		public static async Task<string> ContinueDebugAsync(bool waitForStop = true, int timeoutSeconds = 30)
		{
			int stopSequence = GetIntProperty(SD.Debugger, "CurrentStopSequence");
			var wait = waitForStop ? WaitForStopAsync(SD.Debugger, timeoutSeconds, stopSequence) : Task.FromResult(true);
			SD.Debugger.Continue();
			bool stopped = waitForStop && await wait;
			return SerializeDebugLocation(stopped);
		}
		
		[DevFlowAction("od.debug.break", Description = "Debug > Break All: pause the running debuggee and wait until it has stopped. The stop may have no source line (currentLine 0); read it with od.debug.call-stack and od.debug.threads")]
		public static async Task<string> BreakDebugAsync(int timeoutSeconds = 30)
		{
			var debugger = SD.Debugger;
			// As the menu item, which is off then: Break() would do nothing, and the wait would only run out.
			if (!debugger.IsDebugging || !debugger.IsProcessRunning) {
				return JsonSerializer.Serialize(new {
					success = false,
					error = debugger.IsDebugging ? "The program is stopped already." : "No program is being debugged.",
					isDebugging = debugger.IsDebugging,
					isProcessRunning = debugger.IsProcessRunning
				});
			}
			int stopSequence = GetIntProperty(debugger, "CurrentStopSequence");
			var wait = WaitForStopAsync(debugger, timeoutSeconds, stopSequence, needsLine: false);
			debugger.Break();
			return SerializeDebugLocation(await wait);
		}

		[DevFlowAction("od.debug.step-over", Description = "Step over and wait for the next stop")]
		public static async Task<string> StepOverDebugAsync(int timeoutSeconds = 30)
		{
			int stopSequence = GetIntProperty(SD.Debugger, "CurrentStopSequence");
			var wait = WaitForStopAsync(SD.Debugger, timeoutSeconds, stopSequence);
			SD.Debugger.StepOver();
			return SerializeDebugLocation(await wait);
		}
		
		[DevFlowAction("od.debug.step-into", Description = "Step into and wait for the next stop")]
		public static async Task<string> StepIntoDebugAsync(int timeoutSeconds = 30)
		{
			int stopSequence = GetIntProperty(SD.Debugger, "CurrentStopSequence");
			var wait = WaitForStopAsync(SD.Debugger, timeoutSeconds, stopSequence);
			SD.Debugger.StepInto();
			return SerializeDebugLocation(await wait);
		}
		
		[DevFlowAction("od.debug.step-out", Description = "Step out and wait for the next stop")]
		public static async Task<string> StepOutDebugAsync(int timeoutSeconds = 30)
		{
			int stopSequence = GetIntProperty(SD.Debugger, "CurrentStopSequence");
			var wait = WaitForStopAsync(SD.Debugger, timeoutSeconds, stopSequence);
			SD.Debugger.StepOut();
			return SerializeDebugLocation(await wait);
		}
		
		[DevFlowAction("od.debug.restart", Description = "Restart the current debug session (relaunch or re-attach); a positive waitForStopSeconds also waits for the relaunched debuggee's next stop")]
		public static async Task<string> RestartDebugAsync(int waitForStopSeconds = 0)
		{
			if (!SD.Debugger.IsDebugging) {
				return JsonSerializer.Serialize(new { success = false, reason = "no active debug session" });
			}
			// Restart attaches again asynchronously, so the session can still be the old one when it returns.
			// The stop counter only ever grows, so a stop after this point belongs to the restarted debuggee.
			int stopSequence = GetIntProperty(SD.Debugger, "CurrentStopSequence");
			var wait = waitForStopSeconds > 0 ? WaitForStopAsync(SD.Debugger, waitForStopSeconds, stopSequence) : null;
			await InvokeTaskAsync(SD.Debugger, "RestartAsync");
			bool stopped = wait != null && await wait;
			return JsonSerializer.Serialize(new {
				success = true,
				stopped,
				isDebugging = SD.Debugger.IsDebugging,
				isProcessRunning = SD.Debugger.IsProcessRunning
			});
		}
		
		[DevFlowAction("od.debug.set-next-statement", Description = "Set Next Statement: move the instruction pointer to a source line and wait for the goto stop")]
		public static async Task<string> SetNextStatementDebugAsync(string file, int line, int? column = null)
		{
			int stopSequence = GetIntProperty(SD.Debugger, "CurrentStopSequence");
			var wait = WaitForStopAsync(SD.Debugger, 10, stopSequence);
			await InvokeTaskAsync(SD.Debugger, "SetNextStatementAsync", file, line, column);
			return SerializeDebugLocation(await wait);
		}
		
		[DevFlowAction("od.debug.loaded-sources", Description = "Return source files known to the debuggee from loaded symbols")]
		public static async Task<string> GetDebugLoadedSourcesAsync()
		{
			var sources = await InvokeEnumerableTaskAsync(SD.Debugger, "GetLoadedSourcesAsync");
			return JsonSerializer.Serialize(sources.Cast<string>().ToArray());
		}
		
		[DevFlowAction("od.debug.breakpoint-locations", Description = "Return valid breakpoint positions in a source range")]
		public static async Task<string> GetDebugBreakpointLocationsAsync(string file, int line, int? endLine = null)
		{
			var locations = await InvokeEnumerableTaskAsync(SD.Debugger, "GetBreakpointLocationsAsync", file, line, endLine);
			return JsonSerializer.Serialize(locations.Select(ToPropertyDictionary).ToArray());
		}
		
		[DevFlowAction("od.debug.call-stack", Description = "Return current call stack")]
		public static async Task<string> GetDebugCallStackAsync()
		{
			var debugger = SD.Debugger;
			int threadId = GetIntProperty(debugger, "CurrentThreadId");
			var frames = await InvokeEnumerableTaskAsync(debugger, "GetStackFramesAsync", threadId);
			return JsonSerializer.Serialize(frames.Select(ToPropertyDictionary).ToArray());
		}
		
		[DevFlowAction("od.debug.locals", Description = "Return locals for the top stack frame")]
		public static async Task<string> GetDebugLocalsAsync()
		{
			var debugger = SD.Debugger;
			int threadId = GetIntProperty(debugger, "CurrentThreadId");
			var frames = (await InvokeEnumerableTaskAsync(debugger, "GetStackFramesAsync", threadId)).ToList();
			int frameId = frames.Count > 0 ? GetIntProperty(frames[0], "Id") : 0;
			var locals = await InvokeEnumerableTaskAsync(debugger, "GetLocalsAsync", frameId);
			return JsonSerializer.Serialize(locals.Select(ToPropertyDictionary).ToArray());
		}
		
		[DevFlowAction("od.debug.evaluate", Description = "Evaluate an expression in the top stack frame")]
		public static async Task<string> EvaluateDebugExpressionAsync(string expression)
		{
			var debugger = SD.Debugger;
			int threadId = GetIntProperty(debugger, "CurrentThreadId");
			var frames = (await InvokeEnumerableTaskAsync(debugger, "GetStackFramesAsync", threadId)).ToList();
			int frameId = frames.Count > 0 ? GetIntProperty(frames[0], "Id") : 0;
			object result = await InvokeObjectTaskAsync(debugger, "EvaluateAsync", expression, frameId);
			return JsonSerializer.Serialize(result != null ? ToPropertyDictionary(result) : new Dictionary<string, object>());
		}
		
		[DevFlowAction("od.debug.threads", Description = "Return debugger threads")]
		public static async Task<string> GetDebugThreadsAsync()
		{
			var threads = await InvokeEnumerableTaskAsync(SD.Debugger, "GetThreadsAsync");
			return JsonSerializer.Serialize(threads.Select(ToPropertyDictionary).ToArray());
		}
		
		[DevFlowAction("od.debug.modules", Description = "Return debugger modules")]
		public static async Task<string> GetDebugModulesAsync()
		{
			var modules = await InvokeEnumerableTaskAsync(SD.Debugger, "GetModulesAsync");
			return JsonSerializer.Serialize(modules.Select(ToPropertyDictionary).ToArray());
		}

		[DevFlowAction("od.hide-pad", Description = "Hide a workbench pad by title or class name (IWorkbenchLayout.HidePad), giving its space back to the document area. The counterpart to od.show-pad. Needed by tests whose assertion depends on how much of a document is actually ON SCREEN: adornments and other viewport-scoped rendering only exist for visible lines, so a pad layout that squeezes the editor down to a handful of lines makes such a test fail for reasons that have nothing to do with the feature under test - and makes it pass alone while failing in a full run, where earlier tests have left more pads open.")]
		public static string HidePad(string padName)
		{
			var pad = FindPad(padName);
			if (pad == null)
				return JsonSerializer.Serialize(new { found = false, padName });
			// WorkbenchLayout is on the concrete workbench, not the IWorkbench interface.
			var layout = (SD.Workbench as ICSharpCode.SharpDevelop.Workbench.WpfWorkbench)?.WorkbenchLayout;
			if (layout == null)
				return JsonSerializer.Serialize(new { found = true, hidden = false, error = "No workbench layout" });
			layout.HidePad(pad);
			return JsonSerializer.Serialize(new { found = true, hidden = true, padName = pad.Title });
		}

		[DevFlowAction("od.show-pad", Description = "Activate/bring-to-front a workbench pad by title or class name so AvalonDock actually creates and renders its content (needed before inspecting some pads via od.ui.tree, since an un-activated pad's content is never realized)")]
		public static async Task<string> ShowPad(string padName)
		{
			var pad = FindPad(padName);
			if (pad == null)
				return JsonSerializer.Serialize(new { found = false, padName });
			pad.CreatePad();
			SD.Workbench.ActivatePad(pad);
			// A tool window creates its content off the UI thread first.
			var toolWindow = pad.PadContent as ICSharpCode.SharpDevelop.Extensibility.ExtensionToolWindowPad;
			if (toolWindow != null)
				await toolWindow.Loaded;

			// A migrated (MEF ToolPaneModel-backed) pad's control tree, unlike a legacy Pad's
			// (always constructed eagerly at workbench startup - see AvalonDockLayout's startup
			// loop, which skips MEF tool panes), is now only built the first time it's actually
			// shown. When that first show happens to be right here (e.g. a pad only ever
			// activated after a build already produced results to display), the ListView/GridView
			// content isn't necessarily laid out yet by the time this method returns - flush
			// pending dispatcher work up to Loaded priority so callers inspecting the pad
			// immediately afterwards (e.g. via the UI automation tree) see fully realized content,
			// matching what this action's own description already promises.
			System.Windows.Application.Current.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);

			if (string.Equals(pad.Class, typeof(ICSharpCode.SharpDevelop.Services.ProjectBrowserPad).FullName, StringComparison.Ordinal)) {
				var projectBrowser = OpenDevelopMefHost.ExportProvider.GetExportedValue<ICSharpCode.SharpDevelop.Services.ProjectBrowserViewModel>();
				await projectBrowser.WaitForCurrentRefreshAsync();
				System.Windows.Application.Current.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);
			}

			// The control an in-process tool window wraps, or null when its content failed to load.
			string content = (toolWindow?.Root as System.Windows.Controls.ContentControl)?.Content?.GetType().Name;
			return JsonSerializer.Serialize(new { found = true, title = pad.Title, className = pad.Class, content });
		}

		/// <summary>
		/// Reports the colours a loaded icon is actually painted with, by walking the drawing it
		/// ended up with. Used to verify that a theme switch repaints the glyphs that are already
		/// loaded - the cached ImageSource instance is the same one the UI is displaying, so if its
		/// brush colours changed, what the user sees changed too.
		/// </summary>
		[DevFlowAction("od.icon.colors", Description = "Report the brush colours of a loaded icon's drawing, to verify theme recolouring")]
		public static string GetIconColors(string iconKey)
		{
			var image = ICSharpCode.Core.Presentation.PresentationResourceService.GetImageSource(iconKey);
			if (image == null)
				return JsonSerializer.Serialize(new { found = false, iconKey });

			var colors = new List<string>();
			if (image is System.Windows.Media.DrawingImage drawingImage)
				CollectBrushColors(drawingImage.Drawing, colors);

			return JsonSerializer.Serialize(new {
				found = true,
				iconKey,
				isFrozen = image.IsFrozen,
				instanceId = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(image),
				colors = colors.ToArray(),
			});
		}

		static void CollectBrushColors(System.Windows.Media.Drawing drawing, List<string> colors)
		{
			if (drawing is System.Windows.Media.DrawingGroup group) {
				foreach (var child in group.Children)
					CollectBrushColors(child, colors);
				return;
			}
			if (drawing is System.Windows.Media.GeometryDrawing geometry) {
				if (geometry.Brush is System.Windows.Media.SolidColorBrush fill)
					colors.Add(fill.Color.ToString());
				if (geometry.Pen?.Brush is System.Windows.Media.SolidColorBrush stroke)
					colors.Add(stroke.Color.ToString());
			}
		}

		[DevFlowAction("od.workbench.get-theme", Description = "Read the current IDE theme (Light/Dark/Blue) so a test can restore whatever it started with")]
		public static string GetTheme()
		{
			return JsonSerializer.Serialize(new { theme = IdeThemeService.CurrentTheme });
		}

		[DevFlowAction("od.workbench.set-theme", Description = "Set the IDE theme (Light/Dark/Blue) via IdeThemeService.SetTheme - drives the same code path as the Options panel's theme combo, raising IdeThemeService.ThemeChanged so subscribers (e.g. ILSpyAddIn's theme bridge) can be tested deterministically")]
		public static string SetTheme(string theme)
		{
			IdeThemeService.SetTheme(theme);
			return JsonSerializer.Serialize(new { theme = IdeThemeService.CurrentTheme });
		}

		[DevFlowAction("od.property-pad.query-event-row-bounds", Description = "Get the real on-screen bounds (PointToScreen) of an Events-view row in the shared Properties pad, for aiming synthetic mouse double-clicks. DevFlow's generic UI-tree walk reports stale/offset bounds for this virtualized Xceed grid - measured clicks aimed at tree coordinates landed rows away - so tests must aim with this instead")]
		public static string QueryPropertyPadEventRowBounds(string eventName)
		{
			try {
				var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<PropertyPadViewModel>();
				var bounds = viewModel.QueryEventRowScreenBounds(eventName);
				if (bounds == null)
					return JsonSerializer.Serialize(new { success = false, reason = "event row not realized in the visual tree (scrolled out of view?): " + eventName });
				return JsonSerializer.Serialize(new {
					success = true,
					x = bounds.Value.X,
					y = bounds.Value.Y,
					width = bounds.Value.Width,
					height = bounds.Value.Height,
					centerX = bounds.Value.X + bounds.Value.Width / 2,
					centerY = bounds.Value.Y + bounds.Value.Height / 2
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.Message });
			}
		}

		[DevFlowAction("od.property-pad.view-mode", Description = "Switch the shared Properties pad (Xceed grid) between Properties and Events view, reporting the resulting mode and the current event rows - for tests that drive the Events view deterministically")]
		public static string SetPropertyPadViewMode(string mode)
		{
			var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<PropertyPadViewModel>();
			var grid = viewModel.Grid;
			grid.ViewMode = string.Equals(mode, "Events", StringComparison.OrdinalIgnoreCase)
				? Xceed.Wpf.Toolkit.PropertyGrid.PropertyGridMode.Events
				: Xceed.Wpf.Toolkit.PropertyGrid.PropertyGridMode.Properties;
			var events = new List<object>();
			foreach (var item in grid.Events) {
				if (item is Xceed.Wpf.Toolkit.PropertyGrid.EventItem eventItem) {
					events.Add(new {
						name = eventItem.Descriptor.Name,
						handler = eventItem.HandlerName
					});
				}
			}
			return JsonSerializer.Serialize(new {
				success = true,
				viewMode = grid.ViewMode.ToString(),
				eventCount = events.Count,
				events
			});
		}

		[DevFlowAction("od.property-pad.type", Description = "Type into the editor of a Properties pad row, in the Events view the row of an event, as a keyboard does: select its text, then one character at a time with a pause in which the designer can answer, each sent to whatever has the focus by then, and Enter at the end, or Escape with a third argument \"Escape\". Reports the characters that found no text box in the pad (the row's editor was replaced while typing) the row's value, the text of its box, and whether a box of the row has the focus afterwards")]
		public static async Task<string> TypeIntoPropertyPad(string propertyName, string text, string lastKey = "Enter")
		{
			var grid = OpenDevelopMefHost.ExportProvider.GetExportedValue<PropertyPadViewModel>().Grid;
			Xceed.Wpf.Toolkit.PropertyGrid.PropertyItem Row() => grid.Properties.OfType<Xceed.Wpf.Toolkit.PropertyGrid.PropertyItem>().FirstOrDefault(p => p.PropertyName == propertyName);
			Xceed.Wpf.Toolkit.PropertyGrid.EventItem Event() => grid.Events.OfType<Xceed.Wpf.Toolkit.PropertyGrid.EventItem>().FirstOrDefault(e => e.Name == propertyName);
			bool events = grid.ViewMode == Xceed.Wpf.Toolkit.PropertyGrid.PropertyGridMode.Events;
			System.Windows.FrameworkElement row = events ? PropertyPadViewModel.FindEventRowElement(grid, propertyName) : Row();
			if (row == null)
				return JsonSerializer.Serialize(new { success = false, error = "No row '" + propertyName + "'." });
			row.BringIntoView();
			grid.UpdateLayout();
			var editorElement = events ? row : Row().Editor;
			var box = editorElement == null ? null : FindVisualDescendant<System.Windows.Controls.TextBox>(editorElement);
			if (box == null || !box.Focus())
				return JsonSerializer.Serialize(new { success = false, error = "The row '" + propertyName + "' has no text box that takes the focus.", editor = editorElement?.GetType().Name, found = box != null, box?.IsVisible, box?.IsEnabled, box?.Focusable, focused = System.Windows.Input.Keyboard.FocusedElement?.GetType().Name });
			string editor = events ? box.GetType().Name : editorElement.GetType().Name;
			box.SelectAll();
			string lost = "";
			foreach (char c in text) {
				if (System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.TextBox focused && grid.IsAncestorOf(focused)) {
					var composition = new System.Windows.Input.TextComposition(System.Windows.Input.InputManager.Current, focused, c.ToString());
					focused.RaiseEvent(new System.Windows.Input.TextCompositionEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, composition) { RoutedEvent = System.Windows.UIElement.TextInputEvent });
				} else {
					lost += c;
				}
				await Task.Delay(400);
			}
			if (System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.TextBox last && grid.IsAncestorOf(last)) {
				last.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, System.Windows.PresentationSource.FromVisual(last), 0, Enum.Parse<System.Windows.Input.Key>(lastKey)) { RoutedEvent = System.Windows.UIElement.KeyDownEvent });
				await Task.Delay(1500);
			}
			System.Windows.FrameworkElement now = events ? PropertyPadViewModel.FindEventRowElement(grid, propertyName) : Row()?.Editor;
			return JsonSerializer.Serialize(new { success = true, editor, lost, box = now == null ? null : FindVisualDescendant<System.Windows.Controls.TextBox>(now)?.Text, focused = now?.IsKeyboardFocusWithin == true, value = events ? Event()?.HandlerName : Convert.ToString(Row()?.Value, System.Globalization.CultureInfo.InvariantCulture) });
		}

		[DevFlowAction("od.property-pad.selected-object", Description = "Report the shared Properties pad's actual live-bound SelectedObject (the Xceed grid's own property, not any pad-internal model) - proves whether the pad is really showing something for the currently active pad/view, e.g. after selecting a Projects pad node (regression cover for IHasPropertyContainer wiring)")]
		public static string GetPropertyPadSelectedObject()
		{
			var viewModel = OpenDevelopMefHost.ExportProvider.GetExportedValue<PropertyPadViewModel>();
			var selected = viewModel.Grid.SelectedObject;
			return JsonSerializer.Serialize(new {
				success = true,
				hasSelection = selected != null,
				typeName = selected?.GetType().FullName
			});
		}

		[DevFlowAction("od.workbench.switch-layout", Description = "Switch the active named workbench layout (Default/Debug, or an AddIn-contributed one e.g. ILSpy via ILayoutTemplateProvider) by driving LayoutConfiguration.CurrentLayoutName directly - bypasses ChooseLayoutComboBox's UI (which the WPF-embedded DevFlow agent can't reliably drive through its popup), so tests can verify AddIn layout-activation (ILayoutTemplateProvider.OnActivating) deterministically")]
		public static string SwitchLayout(string layoutName)
		{
			if (LayoutConfiguration.GetLayout(layoutName) == null)
				return JsonSerializer.Serialize(new { found = false, layoutName });
			LayoutConfiguration.CurrentLayoutName = layoutName;
			return JsonSerializer.Serialize(new { found = true, layoutName = LayoutConfiguration.CurrentLayoutName });
		}

		[DevFlowAction("od.layout.current-name", Description = "Read-only report of the active layout name (LayoutConfiguration.CurrentLayoutName) - lets tests assert a layout switch (e.g. the debugger's automatic Debug/Default switching) without having to switch themselves")]
		public static string GetCurrentLayoutName()
		{
			return JsonSerializer.Serialize(new { layoutName = LayoutConfiguration.CurrentLayoutName });
		}

		[DevFlowAction("od.layout.saved", Description = "The window layouts the user saved, in their order, without changing anything. With an operation (save, apply, rename, delete) and a layout name, does it first as Window > Save/Apply/Manage Window Layouts does, but without their dialogs; rename takes the new name. apply-documents-only and reset take no name.")]
		public static string SavedLayouts(string operation = "", string name = "", string newName = "")
		{
			bool done = true;
			switch (operation) {
				case "": break;
				case "save": WindowLayouts.Save(name); break;
				case "apply": done = WindowLayouts.Apply(name); break;
				case "rename": done = WindowLayouts.Store.Rename(name, newName); break;
				case "delete": WindowLayouts.Store.Delete(name); break;
				case "apply-documents-only": WindowLayouts.ApplyDocumentsOnly(); break;
				case "reset": WindowLayouts.Reset(); break;
				default: throw new ArgumentException("Unknown operation " + operation);
			}
			return JsonSerializer.Serialize(new { success = done, layouts = WindowLayouts.Store.Layouts.Select(layout => layout.Name).ToArray() });
		}

		[DevFlowAction("od.toolbox.items", Description = "The rows the shared Toolbox pad currently shows - scope, name and whether a 16x16 icon is set - so a test can assert every designer's toolbox rows carry an icon")]
		public static string GetToolboxItems()
		{
			// DesignerTypeIcons caches each glyph by name, so a row that fell back to the generic
			// "Control" glyph holds that very instance: "has an icon" alone cannot tell it apart.
			var generic = ICSharpCode.SharpDevelop.Designer.Presentation.DesignerTypeIcons.GetIcon(
				ICSharpCode.SharpDevelop.Designer.Presentation.DesignerTypeIcons.FallbackIconName);
			var rows = ICSharpCode.SharpDevelop.Gui.SharedToolbox.Instance.VisibleItems
				.Select(item => new {
					scope = item.Scope, category = item.CategoryName, name = item.DisplayName,
					hasIcon = item.Icon != null,
					genericIcon = item.Icon != null && ReferenceEquals(item.Icon, generic)
				})
				.ToArray();
			return JsonSerializer.Serialize(new {
				success = true,
				count = rows.Length,
				withoutIcon = rows.Count(row => !row.hasIcon),
				withGenericIcon = rows.Count(row => row.genericIcon),
				rows
			});
		}

		[DevFlowAction("od.process.cpu", Description = "This process's id and total CPU time (ms). Call twice and divide the difference by the elapsed time for its CPU use: what PerformanceGateTests asserts on an idle window. The test fixture's own process handle is `dotnet run`, not this one")]
		public static string GetProcessCpu()
		{
			using var process = System.Diagnostics.Process.GetCurrentProcess();
			return JsonSerializer.Serialize(new { processId = Environment.ProcessId, totalProcessorTimeMs = process.TotalProcessorTime.TotalMilliseconds });
		}

		[DevFlowAction("od.render.activity", Description = "What keeps the main window rendering: over the given milliseconds (default 3000) the presented-frame and render-scheduler wakeup deltas, the visuals LibreWPF's invalidation tracker reported dirty (type, name, ancestors, count), what the compositor's caches did in those frames (sceneCache: frames that reused the compiled scene, why the others compiled it, incremental scene pages replayed, missed or refused with the reason), CompositionTarget.Rendering subscribers and whether animation clocks want a tick. For an idle window that still burns CPU (PerformanceGateTests)")]
		public static async Task<string> GetRenderActivity(string milliseconds)
		{
			var period = TimeSpan.FromMilliseconds(int.TryParse(milliseconds, out var ms) && ms > 0 ? Math.Min(ms, 30000) : 3000);
			var dispatcher = System.Windows.Application.Current.Dispatcher;
			var dirty = new Dictionary<string, int>();
			object tracker = null;
			EventHandler onInvalidated = null;
			long framesBefore = -1, wakeupsBefore = -1;
			string trackerError = null;
			// LibreWPF 2139ab8e0+ counts presented frames by reason (scene change kind and requester); older packages lack the API.
			var setRecording = typeof(ProGpuWpfDiagnostics).GetMethod("SetPresentReasonRecording", BindingFlags.Public | BindingFlags.Static);
			var getReasons = typeof(ProGpuWpfDiagnostics).GetMethod("TryGetPresentReasonCounts", BindingFlags.Public | BindingFlags.Static);
			// A later LibreWPF also counts, in the same recording, what the compositor's caches did in those frames:
			// whether a frame reused the compiled scene, and whether unchanged visuals replayed a page or were compiled again.
			var getSceneCache = typeof(ProGpuWpfDiagnostics).GetMethod("TryGetSceneCacheCounts", BindingFlags.Public | BindingFlags.Static);
			dispatcher.Invoke(() => {
				var window = System.Windows.Application.Current.MainWindow;
				if (setRecording != null && getReasons != null) {
					setRecording.Invoke(null, new object[] { true });
					getReasons.Invoke(null, new object[] { window, true, null });
					getSceneCache?.Invoke(null, new object[] { window, true, null });
				}
				if (ProGpuWpfDiagnostics.TryGetRenderActivitySnapshot(window, out var activity)) framesBefore = activity.PresentedFrameCount;
				if (ProGpuWpfDiagnostics.TryGetRenderSchedulerWakeupCount(window, out var wakeups)) wakeupsBefore = wakeups;
				try {
					tracker = FindInvalidationTracker(window);
					if (tracker == null) { trackerError = "no WpfVisualInvalidationTracker reachable from the window host"; return; }
					var lastDirty = tracker.GetType().GetProperty("LastDirtySource");
					onInvalidated = (s, e) => {
						var source = lastDirty?.GetValue(tracker);
						var key = DescribeVisual(source);
						dirty[key] = dirty.TryGetValue(key, out var n) ? n + 1 : 1;
					};
					tracker.GetType().GetEvent("Invalidated")?.AddEventHandler(tracker, onInvalidated);
				} catch (Exception ex) { trackerError = ex.GetType().Name + ": " + ex.Message; }
			});
			await Task.Delay(period);
			return dispatcher.Invoke(() => {
				var window = System.Windows.Application.Current.MainWindow;
				if (tracker != null && onInvalidated != null)
					try { tracker.GetType().GetEvent("Invalidated")?.RemoveEventHandler(tracker, onInvalidated); } catch (Exception) { }
				long frames = -1, wakeups = -1;
				if (ProGpuWpfDiagnostics.TryGetRenderActivitySnapshot(window, out var activity) && framesBefore >= 0) frames = activity.PresentedFrameCount - framesBefore;
				if (ProGpuWpfDiagnostics.TryGetRenderSchedulerWakeupCount(window, out var w) && wakeupsBefore >= 0) wakeups = w - wakeupsBefore;
				object presentReasons = "unavailable (LibreWPF without SetPresentReasonRecording)";
				if (setRecording != null && getReasons != null) {
					var arguments = new object[] { window, true, null };
					if (getReasons.Invoke(null, arguments) is true && arguments[2] is IReadOnlyDictionary<string, long> counts)
						presentReasons = counts.OrderByDescending(p => p.Value).Select(p => new { reason = p.Key, frames = p.Value }).ToArray();
					setRecording.Invoke(null, new object[] { false });
				}
				object sceneCache = "unavailable (LibreWPF without TryGetSceneCacheCounts)";
				if (setRecording != null && getSceneCache != null) {
					var arguments = new object[] { window, true, null };
					if (getSceneCache.Invoke(null, arguments) is true && arguments[2] is IReadOnlyDictionary<string, long> counts)
						sceneCache = counts.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => p.Value);
				}
				return JsonSerializer.Serialize(new {
					success = true,
					periodMs = period.TotalMilliseconds,
					presentedFrames = frames,
					presentReasons,
					sceneCache,
					schedulerWakeups = wakeups,
					trackerError,
					dirtySources = dirty.OrderByDescending(p => p.Value).Take(15).Select(p => new { source = p.Key, count = p.Value }).ToArray(),
					media = DescribeMediaContext(dispatcher)
				});
			});
		}

		static object FindInvalidationTracker(object window)
		{
			if (!ProGpuWpfDiagnostics.TryGetWindowHost(window, out var host) || host == null) return null;
			// host -> ProGpuWpfCompositionTarget -> WpfInvalidationTracker; both members are internal, so look them up by type name.
			const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
			for (var type = host.GetType(); type != null; type = type.BaseType) {
				foreach (var field in type.GetFields(all | BindingFlags.DeclaredOnly)) {
					if (field.FieldType.Name != "ProGpuWpfCompositionTarget") continue;
					var target = field.GetValue(host);
					if (target?.GetType().GetProperty("WpfInvalidationTracker", all)?.GetValue(target) is { } tracker) return tracker;
				}
			}
			return null;
		}

		static string DescribeVisual(object source)
		{
			if (source == null) return "(null)";
			var text = source.GetType().FullName;
			if (source is FrameworkElement { Name.Length: > 0 } named) text += " #" + named.Name;
			if (source is System.Windows.Media.Visual visual) {
				var path = new List<string>();
				System.Windows.DependencyObject current = visual;
				for (int i = 0; i < 6 && (current = System.Windows.Media.VisualTreeHelper.GetParent(current)) != null; i++)
					path.Add(current is FrameworkElement { Name.Length: > 0 } fe ? current.GetType().Name + "#" + fe.Name : current.GetType().Name);
				if (path.Count > 0) text += " < " + string.Join(" < ", path);
			}
			return text;
		}

		static object DescribeMediaContext(System.Windows.Threading.Dispatcher dispatcher)
		{
			try {
				const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
				var mediaContextType = typeof(System.Windows.Media.CompositionTarget).Assembly.GetType("System.Windows.Media.MediaContext");
				var context = mediaContextType?.GetMethod("From", all, new[] { typeof(System.Windows.Threading.Dispatcher) })?.Invoke(null, new object[] { dispatcher });
				if (context == null) return "MediaContext unavailable";
				var rendering = mediaContextType.GetField("Rendering", all)?.GetValue(context) as Delegate;
				var subscribers = rendering?.GetInvocationList().Select(d => d.Method.DeclaringType?.FullName + "." + d.Method.Name).ToArray() ?? Array.Empty<string>();
				var timeManager = mediaContextType.GetField("_timeManager", all)?.GetValue(context);
				object nextTick = null;
				try { nextTick = timeManager?.GetType().GetMethod("GetNextTickNeeded", all)?.Invoke(timeManager, null)?.ToString(); } catch (Exception ex) { nextTick = ex.InnerException?.Message ?? ex.Message; }
				return new { renderingSubscribers = subscribers, animationNextTickNeeded = nextTick };
			} catch (Exception ex) {
				return ex.GetType().Name + ": " + ex.Message;
			}
		}

		[DevFlowAction("od.perf.timeline",Description = "Milestones (ms since start) of the latest solution open and build, plus this process's working set and managed heap - the baseline and regression signal for doc/technotes/fast-mode.md")]
		public static string GetPerfTimeline()
		{
			var scopes = PerfTimeline.Snapshot().ToDictionary(
				pair => pair.Key,
				pair => pair.Value.Select(m => new { name = m.Name, ms = m.ElapsedMilliseconds, detail = m.Detail }).ToArray());
			using var self = System.Diagnostics.Process.GetCurrentProcess();
			return JsonSerializer.Serialize(new {
				success = true,
				scopes,
				workingSetMB = self.WorkingSet64 / (1024 * 1024),
				managedHeapMB = GC.GetTotalMemory(false) / (1024 * 1024)
			});
		}

		// Verification-only state for the LayoutSnapshot round-trip (doc/technotes/ilspy.md,
		// "Real versioned layout DTO" -> step 1): held in memory only, this session, not
		// persisted - these actions exist so a test can prove Capture/Apply actually restores a
		// scrambled layout without wiring the DTO into DockWorkspace.SaveLayout/RestoreLayout yet.
		static LayoutSnapshot storedLayoutSnapshot;

		[DevFlowAction("od.layout.tool-panes", Description = "TEMP DIAGNOSTIC: list every ToolPaneModel DockWorkspace currently knows about (ContentId/Title/IsVisible/LegacyPadClass) - used to verify a newly MEF-migrated pad was actually composed and registered")]
		public static string ListToolPanes()
		{
			var panes = DockWorkspace.Current.ToolPanes
				.Select(p => new { p.ContentId, p.Title, p.IsVisible, p.LegacyPadClass })
				.ToArray();
			return JsonSerializer.Serialize(new { workspaceId = DockWorkspace.Current.GetHashCode(), count = panes.Length, panes });
		}

		[DevFlowAction("od.layout.anchorables", Description = "DIAGNOSTIC: list every LayoutAnchorable in the live AvalonDock tree (ContentId/parent pane/side/tab index/selected/visible/hidden/floating) - used to hunt duplicate anchorables and selection-state drift")]public static string ListAnchorables()
		{
			var items = DockWorkspace.Current.Layout.Descendents().OfType<LayoutAnchorable>()
				.Select(a => {
					var pane = a.Parent as LayoutAnchorablePane;
					return new {
						a.ContentId,
						selected = a.IsSelected,
						active = a.IsActive,
						visible = a.IsVisible,
						hidden = a.IsHidden,
						floating = a.IsFloating,
						pane = pane?.Name,
						side = a.IsFloating || pane == null ? null : pane.GetSide().ToString(),
						tabIndex = pane?.Children.IndexOf(a) ?? -1,
						siblings = pane?.Children.Count ?? 0,
					};
				})
				.ToArray();
			return JsonSerializer.Serialize(new { count = items.Length, items });
		}

		[DevFlowAction("od.layout.pad-descriptors", Description = "DIAGNOSTIC: list every PadDescriptor in the workbench's PadContentCollection (Class/Title/DefaultPosition) - used to verify a pad's AddInTree registration reached the workbench at all")]
		public static string ListPadDescriptors()
		{
			var items = SD.Workbench.PadContentCollection
				.Select(p => new { p.Class, p.Title, p.DefaultPosition })
				.ToArray();
			return JsonSerializer.Serialize(new { count = items.Length, items });
		}

		[DevFlowAction("od.layout.hide-tool-panes", Description = "Hide every tool pane that is currently visible and return their ContentIds, so a viewport-dependent designer journey gets the whole editor area on a small display (a CI runner is 1024x768 and left the design canvas 435x99); pass the returned ids to od.layout.show-tool-panes to put them back. includeFloating also hides floating tool windows, which can cover the editor where a pointer journey clicks")]
		public static string HideToolPanes(bool includeFloating = false)
		{
			return System.Windows.Application.Current.Dispatcher.Invoke(() => {
				var hidden = new List<string>();
				foreach (var anchorable in DockWorkspace.Current.Layout.Descendents().OfType<LayoutAnchorable>().Where(a => a.IsVisible && (includeFloating || !a.IsFloating)).ToList())
				{
					if (string.IsNullOrEmpty(anchorable.ContentId)) continue;
					anchorable.Hide();
					hidden.Add(anchorable.ContentId);
				}
				System.Windows.Application.Current.MainWindow?.UpdateLayout();
				return JsonSerializer.Serialize(new { success = true, hidden });
			});
		}

		[DevFlowAction("od.layout.show-tool-panes", Description = "Show the tool panes named by a comma-separated ContentId list (the result of od.layout.hide-tool-panes) again")]
		public static string ShowToolPanes(string contentIds)
		{
			return System.Windows.Application.Current.Dispatcher.Invoke(() => {
				var wanted = new HashSet<string>((contentIds ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
				var shown = new List<string>();
				foreach (var anchorable in DockWorkspace.Current.Layout.Descendents().OfType<LayoutAnchorable>().Where(a => a.ContentId != null && wanted.Contains(a.ContentId)).ToList())
				{
					anchorable.Show();
					shown.Add(anchorable.ContentId);
				}
				System.Windows.Application.Current.MainWindow?.UpdateLayout();
				return JsonSerializer.Serialize(new { success = true, shown });
			});
		}
		[DevFlowAction("od.layout.pane-position", Description = "Report where an anchorable (by ContentId) actually sits in the live AvalonDock layout right now (named LayoutAnchorablePane, side, tab index, floating/hidden) - the generic, non-ILSpy-specific version of ILSpyAddIn's od.ilspy.pane-position, used to verify LayoutSnapshotConverter's round-trip")]
		public static string GetPanePosition(string contentId)
		{
			var anchorable = DockWorkspace.Current.Layout.Descendents().OfType<LayoutAnchorable>()
				.FirstOrDefault(a => string.Equals(a.ContentId, contentId, StringComparison.Ordinal));
			if (anchorable == null)
				return JsonSerializer.Serialize(new { found = false, contentId });
			var pane = anchorable.Parent as LayoutAnchorablePane;
			return JsonSerializer.Serialize(new {
				found = true,
				contentId,
				paneName = pane?.Name,
				side = anchorable.IsFloating || pane == null ? null : pane.GetSide().ToString(),
				tabIndex = pane?.Children.IndexOf(anchorable) ?? -1,
				siblingCount = pane?.Children.Count ?? 0,
				isSelected = anchorable.IsSelected,
				isFloating = anchorable.IsFloating,
				isHidden = anchorable.IsHidden,
			});
		}

		[DevFlowAction("od.layout.float", Description = "Float the pad with this ContentId in a window of its own, or dock it again (floating = false); its position then comes from od.layout.pane-position")]
		public static string FloatPad(string contentId, bool floating = true)
		{
			return System.Windows.Application.Current.Dispatcher.Invoke(() => {
				var anchorable = DockWorkspace.Current.Layout.Descendents().OfType<LayoutAnchorable>()
					.FirstOrDefault(a => string.Equals(a.ContentId, contentId, StringComparison.Ordinal));
				if (anchorable == null)
					return JsonSerializer.Serialize(new { success = false, error = "No pad '" + contentId + "'." });
				if (floating) {
					anchorable.FloatingWidth = 400;
					anchorable.FloatingHeight = 300;
					anchorable.Float();
				} else {
					anchorable.Dock();
				}
				return JsonSerializer.Serialize(new { success = true, floating = anchorable.IsFloating });
			});
		}

		[DevFlowAction("od.layout.query-command", Description = "TEST-ONLY: give the pad with this ContentId the focus of its window, ask its list for a command that nobody handles, as a menu or toolbar does on every requery, and report how often the question reached the list: more than once is a loop between a floating window and its content, which is cut here and otherwise ends the process with a stack overflow")]
		public static string QueryCommandFromPad(string contentId)
		{
			return System.Windows.Application.Current.Dispatcher.Invoke(() => {
				var anchorable = DockWorkspace.Current.Layout.Descendents().OfType<LayoutAnchorable>()
					.FirstOrDefault(a => string.Equals(a.ContentId, contentId, StringComparison.Ordinal));
				var view = anchorable == null ? null : anchorable.Root.Manager.GetLayoutItemFromModel(anchorable)?.View;
				var list = view == null ? null : FindVisualDescendant<ListView>(view);
				if (list == null)
					return JsonSerializer.Serialize(new { success = false, error = "The pad '" + contentId + "' shows no list." });
				var scope = System.Windows.Input.FocusManager.GetFocusScope(list);
				System.Windows.Input.FocusManager.SetFocusedElement(scope, list);
				var command = new System.Windows.Input.RoutedCommand("OpenDevelopTestQuery", typeof(OpenDevelopDevFlowActions));
				int asked = 0;
				System.Windows.Input.CanExecuteRoutedEventHandler count = (_, e) => {
					if (e.Command == command && ++asked > 20)
						e.Handled = true;
				};
				System.Windows.Input.CommandManager.AddPreviewCanExecuteHandler(list, count);
				try {
					command.CanExecute(null, list);
				} finally {
					System.Windows.Input.CommandManager.RemovePreviewCanExecuteHandler(list, count);
				}
				return JsonSerializer.Serialize(new { success = true, asked, focusScope = scope?.GetType().Name });
			});
		}

		[DevFlowAction("od.layout.capture-snapshot", Description = "Capture the live AvalonDock layout (panes AND real, file-backed open documents - see LayoutSnapshotConverter.Capture(DockWorkspace)) into an OpenDevelop-owned LayoutSnapshot DTO and hold it in memory for a later od.layout.apply-stored-snapshot call - used to verify the DTO round-trip end to end (capture known-good -> scramble -> apply -> confirm restored) without touching the persisted layout file format")]
		public static string CaptureSnapshot()
		{
			storedLayoutSnapshot = LayoutSnapshotConverter.Capture(DockWorkspace.Current);
			int PaneCount(LayoutNodeSnapshot node) => node switch {
				LayoutAnchorablePaneSnapshot => 1,
				LayoutSplitSnapshot split => split.Children.Sum(PaneCount),
				_ => 0,
			};
			return JsonSerializer.Serialize(new {
				captured = true,
				paneCount = PaneCount(storedLayoutSnapshot.Root),
				documents = storedLayoutSnapshot.Documents.Select(d => new { d.FileName, d.IsActive }),
			});
		}

		[DevFlowAction("od.layout.apply-stored-snapshot", Description = "Apply the LayoutSnapshot previously captured by od.layout.capture-snapshot back onto the live AvalonDock layout (LayoutSnapshotConverter.Apply) - the other half of the round-trip verification")]
		public static string ApplyStoredSnapshot()
		{
			if (storedLayoutSnapshot == null)
				return JsonSerializer.Serialize(new { applied = false, error = "No snapshot captured yet - call od.layout.capture-snapshot first." });
			LayoutSnapshotConverter.Apply(DockWorkspace.Current.Layout, storedLayoutSnapshot);
			return JsonSerializer.Serialize(new { applied = true });
		}

		[DevFlowAction("od.layout.scramble-into-pane", Description = "TEST-ONLY: force every named anchorable (comma-separated ContentIds) into the same LayoutAnchorablePane as a given target ContentId, simulating the 'everything got tabbed into the wrong pane' corruption this DTO work exists to detect/repair - used to build a before/after for od.layout.apply-stored-snapshot")]
		public static string ScrambleIntoPane(string targetContentId, string commaSeparatedContentIds)
		{
			var layout = DockWorkspace.Current.Layout;
			var target = layout.Descendents().OfType<LayoutAnchorable>()
				.FirstOrDefault(a => string.Equals(a.ContentId, targetContentId, StringComparison.Ordinal));
			var targetPane = target?.Parent as LayoutAnchorablePane;
			if (targetPane == null)
				return JsonSerializer.Serialize(new { success = false, error = $"No LayoutAnchorablePane found for target ContentId '{targetContentId}'." });

			var moved = new List<string>();
			foreach (var contentId in commaSeparatedContentIds.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
			{
				var anchorable = layout.Descendents().OfType<LayoutAnchorable>()
					.FirstOrDefault(a => string.Equals(a.ContentId, contentId, StringComparison.Ordinal));
				if (anchorable == null || anchorable == target)
					continue;
				(anchorable.Parent as LayoutAnchorablePane)?.Children.Remove(anchorable);
				targetPane.Children.Add(anchorable);
				moved.Add(contentId);
			}
			return JsonSerializer.Serialize(new { success = true, targetContentId, moved });
		}

		[DevFlowAction("od.pads", Description = "List registered workbench pads")]
		public static string GetPads()
		{
			return JsonSerializer.Serialize(SD.Workbench.PadContentCollection.Select(p => new {
				title = p.Title,
				category = p.Category,
				className = p.Class,
				defaultPosition = p.DefaultPosition.ToString()
			}).ToArray());
		}
		
		// --- File Save / Dirty-State Actions ---

		[DevFlowAction("od.file.is-dirty", Description = "Check whether an open file has unsaved changes (OpenedFile.IsDirty)")]
		public static string IsFileDirty(string path)
		{
			var file = SD.FileService.GetOpenedFile(FileName.Create(path));
			return JsonSerializer.Serialize(new { isOpen = file != null, isDirty = file?.IsDirty ?? false });
		}

		static T FindVisualDescendant<T>(System.Windows.DependencyObject root) where T : System.Windows.DependencyObject
		{
			if (root == null)
				return null;
			int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
			for (int i = 0; i < count; i++)
			{
				var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
				if (child is T match)
					return match;
				var found = FindVisualDescendant<T>(child);
				if (found != null)
					return found;
			}
			return null;
		}

		[DevFlowAction("od.file.visual-lines", Description = "Report each currently-rendered AvalonEdit VisualLine for an open file's editor - line number, VisualTop, Height, and the exact Y the line-number margin now draws its digit at (VisualTop + (Height - digitTextHeight) / 2) versus the old formula (GetTextLineVisualYPosition TextTop) - used to verify LineNumberMargin centers correctly when line heights vary (e.g. Markdown heading FontSize scaling), without needing a screenshot")]
		public static string GetVisualLines(string path, double digitTextHeight = 16.0)
		{
			var fileName = FileName.Create(path);
			var viewContent = SD.FileService.GetOpenFile(fileName);
			if (viewContent == null)
				return JsonSerializer.Serialize(new { success = false, error = "File is not open: " + path });
			// AvalonEdit.AddIn isn't referenced by this shell project - find the AvalonEdit
			// TextEditor descendant by walking the visual tree instead, rather than adding a
			// layering-violating reference just for this diagnostic action.
			var textEditor = FindVisualDescendant<ICSharpCode.AvalonEdit.TextEditor>(viewContent.Control as System.Windows.DependencyObject);
			var textView = textEditor?.TextArea?.TextView;
			if (textView == null)
				return JsonSerializer.Serialize(new { success = false, error = "No AvalonEdit TextView found for " + path, controlType = viewContent.Control?.GetType().FullName });

			var lines = textView.VisualLines.Select(line => new {
				lineNumber = line.FirstDocumentLine.LineNumber,
				visualTop = line.VisualTop,
				height = line.Height,
				oldTopAlignedY = line.GetTextLineVisualYPosition(line.TextLines[0], ICSharpCode.AvalonEdit.Rendering.VisualYPosition.TextTop),
				newCenteredY = line.VisualTop + (line.Height - digitTextHeight) / 2,
			}).ToArray();
			return JsonSerializer.Serialize(new { success = true, count = lines.Length, lines });
		}

		[DevFlowAction("od.editor.line-builds", Description = "How much text the active editor formats: over the given milliseconds (default 3000) the number of visual lines AvalonEdit built anew (lines on screen after a pass that were not on screen before it), the number of passes that built any, the number of lines on screen, and the builds per document line. Typing one character should build the changed line; a count near the number of lines on screen per key means something redraws the whole view, and invalidatedBy names what did: each dispatcher callback during which the view dropped lines it had built (the method, and what it was posted with), with the number of passes it led to and the lines those built. Call it, type while it waits, and read the result.")]
		public static async Task<string> GetEditorLineBuilds(string milliseconds)
		{
			var period = TimeSpan.FromMilliseconds(int.TryParse(milliseconds, out var ms) && ms > 0 ? Math.Min(ms, 30000) : 3000);
			var dispatcher = System.Windows.Application.Current.Dispatcher;
			ICSharpCode.AvalonEdit.Rendering.TextView textView = null;
			var perLine = new Dictionary<int, int>();
			// A visual line is built once and kept until it is invalidated: a line object that was not there after the
			// previous pass was built in this one.
			var known = new HashSet<object>(ReferenceEqualityComparer.Instance);
			int builds = 0, passes = 0;
			// Redraw() leaves no trace of its caller, and a sampling profiler does not catch so short a call: the
			// dispatcher callbacks during which the view dropped lines it had built name it. The lines the next
			// pass builds are counted for all of them, since one pass answers every invalidation before it.
			var invalidatedBy = new Dictionary<string, (int Times, int LineBuilds)>();
			var pending = new HashSet<string>();
			const string outside = "(outside a dispatcher callback)";
			EventHandler onChanged = (s, e) => {
				if (!textView.VisualLinesValid) return;
				var current = textView.VisualLines;
				int built = 0;
				foreach (var line in current) {
					if (known.Contains(line)) continue;
					built++;
					builds++;
					int number = line.FirstDocumentLine.LineNumber;
					perLine[number] = perLine.TryGetValue(number, out var n) ? n + 1 : 1;
				}
				bool any = built > 0;
				if (any) {
					if (pending.Count == 0)
						pending.Add(outside);
					foreach (string name in pending) {
						var counted = invalidatedBy.TryGetValue(name, out var c) ? c : default;
						invalidatedBy[name] = (counted.Times + 1, counted.LineBuilds + built);
					}
				}
				pending.Clear();
				if (any) passes++;
				known.Clear();
				foreach (var line in current) known.Add(line);
			};
			// The lines the view holds, built and not invalidated since: Redraw() empties the list, Redraw of a range
			// takes that range's lines out. Private, and the only place that tells the two apart.
			var heldField = typeof(ICSharpCode.AvalonEdit.Rendering.TextView).GetField("allVisualLines",
				System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
			int Held() => heldField?.GetValue(textView) is System.Collections.ICollection held ? held.Count : -1;
			var heldAtStart = new Dictionary<System.Windows.Threading.DispatcherOperation, int>();
			System.Windows.Threading.DispatcherHookEventHandler onStarted = (s, e) => heldAtStart[e.Operation] = Held();
			System.Windows.Threading.DispatcherHookEventHandler onCompleted = (s, e) => {
				if (heldAtStart.Remove(e.Operation, out int before) && Held() < before)
					pending.Add(DescribeDispatcherOperation(e.Operation));
			};
			dispatcher.Invoke(() => {
				var control = SD.Workbench.ActiveViewContent?.Control as System.Windows.DependencyObject;
				textView = FindVisualDescendant<ICSharpCode.AvalonEdit.TextEditor>(control)?.TextArea?.TextView;
				if (textView == null) return;
				if (textView.VisualLinesValid)
					foreach (var line in textView.VisualLines) known.Add(line);
				textView.VisualLinesChanged += onChanged;
				dispatcher.Hooks.OperationStarted += onStarted;
				dispatcher.Hooks.OperationCompleted += onCompleted;
			});
			if (textView == null)
				return JsonSerializer.Serialize(new { success = false, error = "The active view has no AvalonEdit TextView" });
			await Task.Delay(period);
			return dispatcher.Invoke(() => {
				textView.VisualLinesChanged -= onChanged;
				dispatcher.Hooks.OperationStarted -= onStarted;
				dispatcher.Hooks.OperationCompleted -= onCompleted;
				return JsonSerializer.Serialize(new {
					success = true,
					milliseconds = (int)period.TotalMilliseconds,
					invalidatedBy = invalidatedBy.OrderByDescending(p => p.Value.LineBuilds).Take(20)
						.Select(p => new { callback = p.Key, passes = p.Value.Times, lineBuilds = p.Value.LineBuilds }).ToArray(),
					lineBuilds = builds,
					buildPasses = passes,
					linesOnScreen = textView.VisualLinesValid ? textView.VisualLines.Count : -1,
					buildsPerLine = perLine.OrderByDescending(p => p.Value).ThenBy(p => p.Key).Take(40).ToDictionary(p => p.Key.ToString(), p => p.Value),
				});
			});
		}

		/// <summary>
		/// The method a dispatcher operation runs and, where that is only a trampoline (a posted continuation), what it
		/// was given to run. The operation keeps both in private fields; a name that cannot be read is left out.
		/// </summary>
		static string DescribeDispatcherOperation(System.Windows.Threading.DispatcherOperation operation)
		{
			const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
			var names = new List<string>();
			void Add(object value, int depth)
			{
				if (value == null || depth > 3) return;
				if (value is Delegate method) {
					names.Add((method.Method.DeclaringType?.FullName ?? "?") + "." + method.Method.Name);
					if (method.Target != null && method.Target is not Delegate)
						foreach (var field in method.Target.GetType().GetFields(fields | System.Reflection.BindingFlags.Public))
							if (typeof(Delegate).IsAssignableFrom(field.FieldType) || field.FieldType == typeof(object))
								Add(field.GetValue(method.Target) as Delegate, depth + 1);
					Add(method.Target as Delegate, depth + 1);
				} else if (value is object[] many) {
					foreach (var item in many) Add(item, depth + 1);
				} else if (value is not string && !value.GetType().IsPrimitive) {
					names.Add(value.GetType().FullName);
				}
			}
			try {
				var type = typeof(System.Windows.Threading.DispatcherOperation);
				Add(type.GetField("_method", fields)?.GetValue(operation), 0);
				Add(type.GetField("_args", fields)?.GetValue(operation), 0);
			} catch (Exception) {
			}
			return names.Count == 0 ? "(unknown)" : string.Join(" <- ", names.Distinct().Take(6));
		}

		[DevFlowAction("od.file.foldings", Description = "Inspect an open file's AvalonEdit folding state: whether the FoldingMargin indicator (the clickable +/- gutter strip) is actually installed in the editor's left margins, whether a FoldingManager service is registered on the TextView at all, and the real list of foldings it currently knows about (as line ranges). Used to verify folding indicators actually appear when a file is opened, not just that a fold *would* be computed correctly.")]
		public static string GetFoldings(string path)
		{
			var fileName = FileName.Create(path);
			var viewContent = SD.FileService.GetOpenFile(fileName);
			if (viewContent == null)
				return JsonSerializer.Serialize(new { success = false, error = "File is not open: " + path });

			// Same reasoning as od.file.visual-lines: AvalonEdit.AddIn (where CodeEditorView/
			// ParserFoldingStrategy live) isn't referenced by this shell project, so find the
			// AvalonEdit TextEditor by walking the visual tree instead of a layering-violating
			// reference just for this diagnostic action.
			var textEditor = FindVisualDescendant<ICSharpCode.AvalonEdit.TextEditor>(viewContent.Control as System.Windows.DependencyObject);
			var textArea = textEditor?.TextArea;
			if (textArea == null)
				return JsonSerializer.Serialize(new { success = false, error = "No AvalonEdit TextArea found for " + path, controlType = viewContent.Control?.GetType().FullName });

			bool hasFoldingMargin = textArea.LeftMargins.OfType<ICSharpCode.AvalonEdit.Folding.FoldingMargin>().Any();
			var foldingManager = textArea.TextView.Services.GetService(typeof(ICSharpCode.AvalonEdit.Folding.FoldingManager)) as ICSharpCode.AvalonEdit.Folding.FoldingManager;

			var foldings = (foldingManager?.AllFoldings ?? Enumerable.Empty<ICSharpCode.AvalonEdit.Folding.FoldingSection>())
				.Select(f => new {
					startLine = textArea.Document.GetLineByOffset(f.StartOffset).LineNumber,
					endLine = textArea.Document.GetLineByOffset(f.EndOffset).LineNumber,
					isFolded = f.IsFolded,
					title = f.Title,
				}).ToArray();

			return JsonSerializer.Serialize(new {
				success = true,
				hasFoldingMargin,
				foldingManagerInstalled = foldingManager != null,
				foldingCount = foldings.Length,
				foldings
			});
		}

		[DevFlowAction("od.file.edit-text", Description = "Insert text at the end of an open file's editor document, the same AvalonEdit.Document.Insert call a real keystroke makes, so it dirties the file naturally rather than setting a flag directly")]
		public static string EditFileText(string path, string text)
		{
			var fileName = FileName.Create(path);
			var viewContent = SD.FileService.GetOpenFile(fileName) ?? SD.FileService.OpenFile(fileName);
			var editor = viewContent?.GetService<ITextEditor>();
			if (editor == null)
				return JsonSerializer.Serialize(new { success = false, error = "No text editor for " + path });

			editor.Document.Insert(editor.Document.TextLength, text);
			var file = SD.FileService.GetOpenedFile(fileName);
			return JsonSerializer.Serialize(new { success = true, isDirty = file?.IsDirty ?? false });
		}

		[DevFlowAction("od.file.replace-text", Description = "Replace an exact text fragment in an open editor document and leave it dirty for a subsequent od.file.save.")]
		public static string ReplaceFileText(string path, string oldText, string newText)
		{
			var fileName = FileName.Create(path);
			var viewContent = SD.FileService.GetOpenFile(fileName) ?? SD.FileService.OpenFile(fileName);
			var editor = viewContent?.GetService<ITextEditor>();
			if (editor == null)
				return JsonSerializer.Serialize(new { success = false, error = "No text editor for " + path });
			var offset = editor.Document.Text.IndexOf(oldText, StringComparison.Ordinal);
			if (offset < 0)
				return JsonSerializer.Serialize(new { success = false, error = "The requested text was not found." });
			editor.Document.Replace(offset, oldText.Length, newText);
			return JsonSerializer.Serialize(new { success = true, isDirty = SD.FileService.GetOpenedFile(fileName)?.IsDirty ?? false });
		}

		/// <summary>
		/// Finds the given file's primary text-editor view (the ITextEditor-capable
		/// AvalonEditViewContent) among its <see cref="IWorkbenchWindow.ViewContents"/> and makes
		/// it the active tab. Just resolving the ITextEditor service isn't enough when a
		/// secondary view (e.g. WpfDesign's Design canvas) is currently active for the same file -
		/// SharpDevelop only mounts a tab's Control into the live visual tree once it's actually
		/// switched to, so the text editor's underlying WPF TextArea has no PresentationSource
		/// (PointToScreen throws) until this runs, exactly like WpfDesignDevFlowActions.
		/// FindWpfViewContent needs IWorkbenchWindow.SwitchView for the Design canvas side.
		/// </summary>
		static ITextEditor ActivateTextEditorView(string path)
		{
			var fileName = FileName.Create(path);
			var viewContent = SD.FileService.GetOpenFile(fileName) ?? SD.FileService.OpenFile(fileName);
			var window = viewContent?.WorkbenchWindow;
			if (window == null)
				return viewContent?.GetService<ITextEditor>();

			for (int i = 0; i < window.ViewContents.Count; i++) {
				var editor = window.ViewContents[i].GetService<ITextEditor>();
				if (editor != null) {
					window.SwitchView(i);
					window.SelectWindow();
					return editor;
				}
			}

			return null;
		}

		[DevFlowAction("od.tools-pad.status", Description = "What the real Tools pad shows right now, without activating any view: the active view's type, the hosted content's type and identity, whether it is the shared Toolbox list, which designer that list was last activated for, how many rows it shows, its filter text and its selected row. Use it to check the toolbox of a Design/Source split while the Source half has focus - hostedContentId is stable across a pane switch precisely because the pad keeps the same SharedToolbox mounted.")]
		public static string ToolsPadStatus()
		{
			var pad = SD.Services.GetService(typeof(IToolsPadHost)) as IToolsPadHost;
			var shared = SharedToolbox.Instance;
			var hosted = pad?.HostedContent;
			return JsonSerializer.Serialize(new {
				success = pad != null,
				activeView = SD.Workbench.ActiveViewContent?.GetType().Name,
				hostedContent = hosted?.GetType().Name,
				// Reference identity of the hosted visual: two probes returning the same number are
				// looking at one and the same control instance, not two look-alikes.
				hostedContentId = hosted == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(hosted),
				hostsSharedToolbox = hosted != null && ReferenceEquals(hosted, shared.ToolboxControl),
				sharedToolboxOwner = shared.ActiveOwner?.GetType().Name,
				visibleItemCount = shared.VisibleItemCount,
				winFormsItemCount = shared.ItemCount("winforms"),
				visibleWinFormsItemCount = shared.VisibleItems.Count(item => item.Scope == "winforms"),
				filterText = shared.FilterText,
				selectedTool = shared.SelectedItem?.DisplayName,
				hasSearch = pad?.HasToolboxSearch ?? false,
				searchText = pad?.ToolboxSearchText ?? ""
			});
		}

		[DevFlowAction("od.tools-pad.select", Description = "Select a visible row of the shared Tools pad list by display name, exactly as clicking it would - so a test can prove that moving focus between the Source and Design panes keeps the chosen tool instead of resetting it to the first row")]
		public static string SelectToolsPadItem(string displayName)
		{
			var shared = SharedToolbox.Instance;
			var item = shared.FindVisibleItem(displayName);
			if (item == null) {
				return JsonSerializer.Serialize(new {
					success = false,
					error = "No visible toolbox item named '" + displayName + "'.",
					visibleItemCount = shared.VisibleItemCount,
					filterText = shared.FilterText
				});
			}
			shared.Select(item);
			return JsonSerializer.Serialize(new {
				success = true,
				selectedTool = shared.SelectedItem?.DisplayName,
				visibleItemCount = shared.VisibleItemCount
			});
		}

		[DevFlowAction("od.file.drop-toolbox-item", Description = "Drop a Toolbox item onto an open file's source view at a document offset, through the same path a real drop takes once it has resolved the offset under the pointer (IToolboxDropTarget). Activates the Source view first, so the Tools pad shows what a user dragging onto it would see. Returns the resulting text so a test can assert where the markup landed.")]
		public static async Task<string> DropToolboxItem(string path, int offset, string typeName)
		{
			var editor = ActivateTextEditorView(path);
			var window = SD.FileService.GetOpenFile(FileName.Create(path))?.WorkbenchWindow;
			var target = window?.ViewContents.Select(view => view.GetService<IToolboxDropTarget>()).FirstOrDefault(t => t != null);
			if (editor == null || target == null)
				return JsonSerializer.Serialize(new { success = false, error = "No source view accepting toolbox drops for " + path });
			var data = new DataObject();
			ToolboxDragData.Pack(data, typeName);
			var inserted = await target.DropToolboxItemAsync(data, offset);
			return JsonSerializer.Serialize(new { success = true, inserted, text = editor.Document.Text, caretOffset = editor.Caret.Offset });
		}

		[DevFlowAction("od.file.query-vs-text-buffer", Description = "Report the VS editor ITextBuffer exposed for an open file's primary AvalonEdit editor (registered by CodeEditor into the document's service container) - verifies the vs-editor-api integration point: editor.GetService<ITextBuffer>() returns a live wrapper over the same TextDocument")]
		public static string QueryVsTextBuffer(string path)
		{
			var editor = ActivateTextEditorView(path);
			if (editor == null)
				return JsonSerializer.Serialize(new { success = false, error = "No text editor for " + path });
			var buffer = editor.GetService(typeof(Microsoft.VisualStudio.Text.ITextBuffer)) as Microsoft.VisualStudio.Text.ITextBuffer;
			if (buffer == null)
				return JsonSerializer.Serialize(new { success = false, error = "No VS ITextBuffer exposed for " + path });
			var snapshot = buffer.CurrentSnapshot;
			return JsonSerializer.Serialize(new {
				success = true,
				text = snapshot.GetText(),
				length = snapshot.Length,
				version = snapshot.Version.VersionNumber,
				contentType = buffer.ContentType.TypeName
			});
		}

		[DevFlowAction("od.file.set-caret-offset", Description = "Set an open file's primary text-editor caret to a document offset. Integration tests use this to prove an XAML toolbox drop follows the mouse position rather than the prior caret location.")]
		public static string SetCaretOffset(string path, int offset)
		{
			var editor = ActivateTextEditorView(path);
			if (editor == null)
				return JsonSerializer.Serialize(new { success = false, error = "No text editor for " + path });

			int clampedOffset = Math.Min(offset, editor.Document.TextLength);
			var location = editor.Document.GetLocation(clampedOffset);
			editor.JumpTo(location.Line, location.Column);
			return JsonSerializer.Serialize(new { success = true, offset = editor.Caret.Offset });
		}

		[DevFlowAction("od.file.query-text-area-screen-bounds", Description = "Get an open file's primary AvalonEdit TextArea in screen coordinates - used to pick a real drop point for a synthetic mouse drag (press/drag-move/release via cliclick) onto the XAML source editor, mirroring od.wpf-designer.query-element-screen-bounds for the WPF Design canvas")]
		public static string QueryTextAreaScreenBounds(string path)
		{
			var editor = ActivateTextEditorView(path);
			var textArea = editor?.GetService(typeof(ICSharpCode.AvalonEdit.Editing.TextArea)) as FrameworkElement;
			if (textArea == null)
				return JsonSerializer.Serialize(new { success = false, error = "No TextArea for " + path });
			// Activating the view only queues it into the window; until the next layout pass it has no
			// PresentationSource and PointToScreen throws. Report that as a retryable state.
			if (PresentationSource.FromVisual(textArea) == null)
				return JsonSerializer.Serialize(new { success = false, error = "TextArea for " + path + " is not attached to a window yet", retry = true });

			var topLeft = textArea.PointToScreen(new Point(0, 0));
			var bottomRight = textArea.PointToScreen(new Point(textArea.ActualWidth, textArea.ActualHeight));
			return JsonSerializer.Serialize(new {
				success = true,
				x = topLeft.X,
				y = topLeft.Y,
				width = bottomRight.X - topLeft.X,
				height = bottomRight.Y - topLeft.Y
			});
		}

		[DevFlowAction("od.file.query-offset-screen-position", Description = "Get the on-screen position of a document offset in an open file's primary AvalonEdit view - lets a test drop a synthetic drag on an exact line/column and then assert the markup landed there, since AvalonEditViewContent.TextArea_Drop inserts at the real mouse drop point")]
		public static string QueryOffsetScreenPosition(string path, int offset)
		{
			var editor = ActivateTextEditorView(path);
			var textView = editor?.GetService(typeof(ICSharpCode.AvalonEdit.Rendering.TextView)) as ICSharpCode.AvalonEdit.Rendering.TextView;
			if (textView == null)
				return JsonSerializer.Serialize(new { success = false, error = "No TextView for " + path });

			var document = textView.Document;
			if (document == null || offset < 0 || offset > document.TextLength)
				return JsonSerializer.Serialize(new { success = false, error = "Offset out of range: " + offset });

			// The visual line for the target offset only exists once it has been laid out.  Merely
			// assigning Caret.Offset does not guarantee that AvalonEdit scrolls it into the usable
			// text viewport; it can leave the queried point beneath the horizontal scrollbar.
			// Scroll explicitly before resolving its screen position so an OS-level toolbox drop
			// targets text rather than a scrollbar.
			var location = document.GetLocation(offset);
			// Keep the desired drop line safely inside the TextView rather than at its lower
			// edge, where AvalonEdit's horizontal scrollbar overlaps the apparent position: centre
			// it vertically. Scrolling only - the caret is left where the caller put it (a drop test
			// parks it at offset 0 to prove the insert follows the pointer, not the caret). Revealing
			// a few lines above the target was not enough in the side-by-side layout, whose short
			// source pane could still leave the target on the bottom edge.
			textView.EnsureVisualLines();
			var lineTop = textView.GetVisualTopByDocumentLine(location.Line);
			((System.Windows.Controls.Primitives.IScrollInfo)textView).SetVerticalOffset(
				Math.Max(0, lineTop - textView.ActualHeight / 2));
			textView.EnsureVisualLines();

			var visualPosition = textView.GetVisualPosition(
				new ICSharpCode.AvalonEdit.TextViewPosition(location),
				ICSharpCode.AvalonEdit.Rendering.VisualYPosition.TextMiddle) - textView.ScrollOffset;
			var screen = textView.PointToScreen(visualPosition);
			var textTopLeft = textView.PointToScreen(new Point(0, 0));
			var textBottomRight = textView.PointToScreen(new Point(textView.ActualWidth, textView.ActualHeight));
			return JsonSerializer.Serialize(new {
				success = true,
				offset,
				line = location.Line,
				column = location.Column,
				x = screen.X,
				y = screen.Y,
				textArea = new {
					x = textTopLeft.X,
					y = textTopLeft.Y,
					width = textBottomRight.X - textTopLeft.X,
					height = textBottomRight.Y - textTopLeft.Y
				}
			});
		}

		[DevFlowAction("od.file.save", Description = "Save one open file to disk (same as Ctrl+S / File > Save)")]
		public static string SaveOpenFile(string path)
		{
			var file = SD.FileService.GetOpenedFile(FileName.Create(path));
			if (file == null)
				return JsonSerializer.Serialize(new { success = false, error = "File is not open: " + path });

			ICSharpCode.SharpDevelop.Commands.SaveFile.Save(file);
			return JsonSerializer.Serialize(new { success = true, isDirty = file.IsDirty });
		}

		[DevFlowAction("od.file.save-as", Description = "Save an open file under another path without the native dialog: OpenedFile.SaveToDisk(newFileName), the call File > Save As makes after the dialog")]
		public static string SaveOpenFileAs(string path, string newPath)
		{
			var file = SD.FileService.GetOpenedFile(FileName.Create(path));
			if (file == null)
				return JsonSerializer.Serialize(new { success = false, error = "File is not open: " + path });

			file.SaveToDisk(FileName.Create(newPath));
			return JsonSerializer.Serialize(new { success = true, isDirty = file.IsDirty, fileName = file.FileName.ToString() });
		}

		[DevFlowAction("od.file.save-all", Description = "Save all open dirty files to disk (same as File > Save All)")]
		public static string SaveAllOpenFiles()
		{
			ICSharpCode.SharpDevelop.Commands.SaveAllFiles.SaveAll();
			var stillDirty = SD.FileService.OpenedFiles.Where(f => f.IsDirty).Select(f => f.FileName.ToString()).ToArray();
			return JsonSerializer.Serialize(new { success = true, stillDirtyFiles = stillDirty });
		}

		// --- Solution Explorer CRUD Actions ---

		[DevFlowAction("od.solution.add-file", Description = "Create a new file on disk (if it doesn't already exist) and add it to a project as a FileProjectItem, then save the project file - the same effect as Solution Explorer's Add > New/Existing Item")]
		public static string AddFileToProject(string projectName, string filePath, string itemType = "Compile")
		{
			var project = FindProjectByName(projectName);
			if (project == null)
				return JsonSerializer.Serialize(new { success = false, error = "No project named '" + projectName + "' in the current solution." });

			if (!File.Exists(filePath))
				File.WriteAllText(filePath, string.Empty);

			WithChangeWatchersDisabled(() => {
				var item = new FileProjectItem(project, new ItemType(itemType)) { FileName = FileName.Create(filePath) };
				project.Items.Add(item);
				project.Save();
			});

			return JsonSerializer.Serialize(new { success = true, files = GetProjectFilesForTesting(project) });
		}

		[DevFlowAction("od.solution.remove-file", Description = "Remove a file's ProjectItem from a project (does not delete the file from disk) and save the project file - the same effect as Solution Explorer's Remove")]
		public static string RemoveFileFromProject(string projectName, string filePath)
		{
			var project = FindProjectByName(projectName);
			if (project == null)
				return JsonSerializer.Serialize(new { success = false, error = "No project named '" + projectName + "' in the current solution." });

			var item = project.FindFile(FileName.Create(filePath));
			if (item == null)
				return JsonSerializer.Serialize(new { success = false, error = "File is not part of project '" + projectName + "': " + filePath });

			WithChangeWatchersDisabled(() => {
				project.Items.Remove(item);
				project.Save();
			});

			var files = GetProjectFilesForTesting(project);

			// Removing the ProjectItem element only stops the file from appearing in Solution
			// Explorer if that was the *only* thing including it. For an SDK-style project's
			// default implicit item globs (e.g. Microsoft.NET.Sdk.DefaultItems.props'
			// `<Compile Include="**/*.cs">` / `<None Include="**">`), the glob independently
			// re-matches the same physical file regardless of any explicit item add/remove - so
			// Items.Remove() can succeed (no exception, item gone from the XML) while the file
			// still shows up, because only a `<Compile Remove="...">` / `<None Remove="...">`
			// exclude directive (not implemented here) actually overrides a default glob. Verify
			// against the file's continued presence rather than assuming Remove()'s return value
			// reflects what Solution Explorer will actually display.
			bool stillPresent = files.Any(f => string.Equals(Path.GetFullPath(f), Path.GetFullPath(filePath), StringComparison.OrdinalIgnoreCase));
			if (stillPresent) {
				return JsonSerializer.Serialize(new {
					success = false,
					error = "'" + filePath + "' is still part of the project after removal - it's likely covered by the SDK's implicit item glob, and excluding glob-covered items (writing a <Remove> directive) isn't supported yet.",
					files
				});
			}

			return JsonSerializer.Serialize(new { success = true, files });
		}

		[DevFlowAction("od.solution.rename-file", Description = "Rename a file on disk and update the matching ProjectItem's Include so Solution Explorer's node follows it - the same effect as Solution Explorer's Rename")]
		public static string RenameProjectFile(string projectName, string oldFilePath, string newFilePath)
		{
			var project = FindProjectByName(projectName);
			if (project == null)
				return JsonSerializer.Serialize(new { success = false, error = "No project named '" + projectName + "' in the current solution." });

			var item = project.FindFile(FileName.Create(oldFilePath));
			if (item == null)
				return JsonSerializer.Serialize(new { success = false, error = "File is not part of project '" + projectName + "': " + oldFilePath });

			if (!File.Exists(oldFilePath))
				return JsonSerializer.Serialize(new { success = false, error = "File does not exist: " + oldFilePath });

			WithChangeWatchersDisabled(() => {
				// Doesn't go through SD.FileService.RenameFile - that raises a FileRenamed event
				// whose Solution.FileServiceFileRenamed handler unconditionally tries to update the
				// matching ProjectItem's Include, which throws InvalidOperationException
				// ("Cannot modify an evaluated object originating in an imported file ...") for any
				// file that's only part of the project via the SDK's own implicit item glob (e.g.
				// Microsoft.NET.Sdk.DefaultItems.props' `<None Include="**">`) rather than an explicit
				// <Compile>/<None> entry actually written in the .csproj. A plain File.Move sidesteps
				// that: the glob picks up the new filename on its own, no Include update needed.
				File.Move(oldFilePath, newFilePath);
				try {
					item.FileName = FileName.Create(newFilePath);
					project.Save();
				} catch (InvalidOperationException) {
					// item.FileName's Include write hit the same glob-derived-item restriction -
					// harmless here since the glob already covers the new physical path.
				}
			});

			return JsonSerializer.Serialize(new { success = true, files = GetProjectFilesForTesting(project) });
		}

		[DevFlowAction("od.solution.add-reference", Description = "Add an assembly reference (e.g. 'System.Xml') to a project as a ReferenceProjectItem and save the project file - the same effect as Solution Explorer's Add Reference")]
		public static string AddProjectReference(string projectName, string referenceName)
		{
			var project = FindProjectByName(projectName);
			if (project == null)
				return JsonSerializer.Serialize(new { success = false, error = "No project named '" + projectName + "' in the current solution." });

			WithChangeWatchersDisabled(() => {
				var item = new ReferenceProjectItem(project, referenceName);
				project.Items.Add(item);
				project.Save();
			});

			return JsonSerializer.Serialize(new {
				success = true,
				references = project.GetItemsOfType(ItemType.Reference).Select(i => i.Include).ToArray()
			});
		}

		// Our own project.Save()/RenameFile writes make ProjectChangeWatcher think the project file
		// was changed by an external tool, popping a blocking "Solution was altered externally?"
		// MessageBox on the (single, shared) UI thread - which then hangs every later DevFlow action
		// dispatched to that same thread. Suppress the watcher around our own writes so the
		// in-memory project model (already updated via project.Items.Add/Remove) doesn't get
		// second-guessed by a reload prompt for a change we made ourselves.
		static void WithChangeWatchersDisabled(Action action)
		{
			ICSharpCode.SharpDevelop.Workbench.FileChangeWatcher.DisableAllChangeWatchers();
			try {
				action();
			} finally {
				ICSharpCode.SharpDevelop.Workbench.FileChangeWatcher.EnableAllChangeWatchers();
			}
		}

		static IProject FindProjectByName(string projectName)
		{
			var solution = SD.ProjectService.CurrentSolution;
			return solution?.Projects.FirstOrDefault(p => string.Equals(p.Name, projectName, StringComparison.OrdinalIgnoreCase));
		}

		static string[] GetProjectFilesForTesting(IProject project)
		{
			return ICSharpCode.SharpDevelop.Services.ProjectDisplayItems.GetProjectDisplayItems(project)
				.Select(i => i.PhysicalPath)
				.ToArray();
		}

		[DevFlowAction("od.nuget.open-dialog", Description = "Open the real Manage NuGet Packages dialog")]
		public static string OpenNuGetDialog()
		{
			return InvokePackageManagementDevFlowAction("OpenDialog");
		}

		[DevFlowAction("od.nuget.close-dialog", Description = "Close the Manage NuGet Packages dialog opened by od.nuget.open-dialog")]
		public static string CloseNuGetDialog()
		{
			return InvokePackageManagementDevFlowAction("CloseDialog");
		}

		[DevFlowAction("od.nuget.set-search-text", Description = "Set the search box text in the currently open Manage NuGet Packages dialog's Available tab")]
		public static string SetNuGetSearchText(string text)
		{
			return InvokePackageManagementDevFlowAction("SetSearchText", text);
		}

		[DevFlowAction("od.nuget.search", Description = "Execute the real SearchCommand on the Available tab")]
		public static string SearchNuGetPackages()
		{
			return InvokePackageManagementDevFlowAction("Search");
		}

		[DevFlowAction("od.nuget.status", Description = "Inspect the Available tab's current NuGet package state")]
		public static string GetNuGetStatus()
		{
			return InvokePackageManagementDevFlowAction("Status");
		}

		[DevFlowAction("od.nuget.install", Description = "Execute the real per-row AddPackageCommand for the package with the given Id")]
		public static string InstallNuGetPackage(string packageId)
		{
			return InvokePackageManagementDevFlowAction("Install", packageId);
		}
		
		// --- Unit Testing Actions ---
		
		static Type serviceType;
		static Type itestInterfaceType;
		
		static object GetTestService()
		{
			if (serviceType == null)
				serviceType = Type.GetType("ICSharpCode.UnitTesting.ITestService, UnitTesting", throwOnError: false);
			if (serviceType == null)
				return null;
			return SD.Services.GetService(serviceType);
		}
		
		[DevFlowAction("od.unit-test.status", Description = "Check unit testing service availability and state")]
		public static string GetUnitTestStatus()
		{
			var s = GetTestService();
			if (s == null)
				return JsonSerializer.Serialize(new { available = false });
			var st = s.GetType();
			var os = st.GetProperty("OpenSolution")?.GetValue(s);
			return JsonSerializer.Serialize(new {
				available = true,
				isRunningTests = (bool)(st.GetProperty("IsRunningTests")?.GetValue(s) ?? false),
				solutionAvailable = os != null,
				solutionDisplayName = os?.GetType().GetProperty("DisplayName")?.GetValue(os) as string
			});
		}
		
		[DevFlowAction("od.unit-test.tree", Description = "Get the unit test tree from the current solution")]
		public static string GetUnitTestTree()
		{
			var s = GetTestService();
			if (s == null)
				return JsonSerializer.Serialize(new { available = false, tests = Array.Empty<object>() });
			var os = s.GetType().GetProperty("OpenSolution")?.GetValue(s);
			if (os == null)
				return JsonSerializer.Serialize(new { available = true, tests = Array.Empty<object>() });
			return JsonSerializer.Serialize(new { available = true, tests = new[] { WalkTestNode(os) } });
		}

		[DevFlowAction("od.unit-test.cancel", Description = "Cancel the active unit test run and report the resulting state")]
		public static string CancelUnitTests()
		{
			var s = GetTestService();
			if (s == null)
				return JsonSerializer.Serialize(new { success = false, error = "ITestService not available." });

			var st = s.GetType();
			st.GetMethod("CancelRunningTests", BindingFlags.Instance | BindingFlags.Public)?.Invoke(s, null);
			return JsonSerializer.Serialize(new {
				success = true,
				isRunningTests = (bool)(st.GetProperty("IsRunningTests")?.GetValue(s) ?? false)
			});
		}

		[DevFlowAction("od.unit-test.goto", Description = "Execute GoToDefinition for the first discovered unit test whose display name matches or ends with the given name")]
		public static string GoToUnitTestDefinition(string displayName)
		{
			var s = GetTestService();
			if (s == null)
				return JsonSerializer.Serialize(new { success = false, error = "ITestService not available." });
			var os = s.GetType().GetProperty("OpenSolution")?.GetValue(s);
			if (os == null)
				return JsonSerializer.Serialize(new { success = false, error = "No test solution open." });

			var test = FindTestNode(os, displayName);
			if (test == null)
				return JsonSerializer.Serialize(new { success = false, error = "Test not found." });

			var command = test.GetType().GetProperty("GoToDefinition")?.GetValue(test) as System.Windows.Input.ICommand;
			if (command == null || !command.CanExecute(null))
				return JsonSerializer.Serialize(new { success = false, error = "GoToDefinition is not available for this test.", rawJson = GetRawMtpJson(test) });

			command.Execute(null);

			var viewContent = SD.Workbench.ActiveViewContent;
			var editor = viewContent?.GetService<ITextEditor>();
			return JsonSerializer.Serialize(new {
				success = true,
				fileName = viewContent?.PrimaryFileName != null ? viewContent.PrimaryFileName.ToString() : null,
				caretLine = editor != null ? editor.Caret.Line : (int?)null,
				caretColumn = editor != null ? editor.Caret.Column : (int?)null
			});
		}
		
		[DevFlowAction("od.unit-test.run", Description = "Run all tests in the open solution and wait for completion, then return pass/fail/skip counts plus failed test details")]
		public static async Task<string> RunUnitTestsAsync(int timeoutSeconds = 120)
		{
			var task = TryStartRunAllUnitTestsAsync(out var error);
			if (task == null)
				return JsonSerializer.Serialize(new { started = false, error });
			var done = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(timeoutSeconds)));
			bool completed = done == task;

			int passed = 0, failed = 0, skipped = 0;
			var failedTests = new List<object>();

			if (completed)
			{
				var s = GetTestService();
				var os = s?.GetType().GetProperty("OpenSolution")?.GetValue(s);
				if (os != null)
				{
					var treeJson = JsonSerializer.Serialize(WalkTestNode(os));
					using var doc = JsonDocument.Parse(treeJson);
					CountResults(doc.RootElement, ref passed, ref failed, ref skipped);
					CollectFailedTests(doc.RootElement, failedTests);
				}
			}

			return JsonSerializer.Serialize(new {
				started = true,
				completed,
				timedOut = !completed,
				faulted = task.IsFaulted,
				error = task.IsFaulted ? task.Exception?.InnerException?.Message : null,
				passed,
				failed,
				skipped,
				failedTests = failedTests.ToArray()
			});
		}

		static void CountResults(JsonElement node, ref int passed, ref int failed, ref int skipped)
		{
			if (node.ValueKind != JsonValueKind.Object) return;
			node.TryGetProperty("type", out var typeProp);
			node.TryGetProperty("result", out var resultProp);
			var type = typeProp.GetString();
			var result = resultProp.GetString();
			if (type == "method")
			{
				if (result == "Passed" || result == "Success") passed++; // the tree reports TestResultType names
				else if (result == "Failed" || result == "Failure") failed++;
				else if (result == "Skipped" || result == "Ignored") skipped++;
			}
			if (node.TryGetProperty("nestedTests", out var nested) && nested.ValueKind == JsonValueKind.Array)
			{
				foreach (var child in nested.EnumerateArray())
					CountResults(child, ref passed, ref failed, ref skipped);
			}
		}

		static void CollectFailedTests(JsonElement node, List<object> failedTests)
		{
			if (node.ValueKind != JsonValueKind.Object) return;
			node.TryGetProperty("type", out var typeProp);
			node.TryGetProperty("result", out var resultProp);
			node.TryGetProperty("displayName", out var nameProp);
			var type = typeProp.GetString();
			var result = resultProp.GetString();
			var name = nameProp.GetString();
			if (type == "method" && (result == "Failed" || result == "Failure") && !string.IsNullOrEmpty(name))
			{
				failedTests.Add(new { displayName = name, result });
			}
			if (node.TryGetProperty("nestedTests", out var nested) && nested.ValueKind == JsonValueKind.Array)
			{
				foreach (var child in nested.EnumerateArray())
					CollectFailedTests(child, failedTests);
			}
		}
		
		[DevFlowAction("od.unit-test.run-start", Description = "Start running all tests in the open solution without waiting for completion")]
		public static string StartRunUnitTests()
		{
			var task = TryStartRunAllUnitTestsAsync(out var error);
			if (task == null)
				return JsonSerializer.Serialize(new { started = false, error });
			_ = task.ContinueWith(t => LoggingService.Warn("DevFlow unit test run failed", t.Exception),
				CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
			return JsonSerializer.Serialize(new { started = true });
		}

		[DevFlowAction("od.unit-test.run-failed", Description = "Rerun only the tests that failed in the last run, and wait for completion")]
		public static async Task<string> RunFailedTestsAsync(int timeoutSeconds = 120)
		{
			var s = GetTestService();
			if (s == null)
				return JsonSerializer.Serialize(new { started = false, error = "ITestService not available." });
			var st = s.GetType();
			var os = st.GetProperty("OpenSolution")?.GetValue(s);
			if (os == null)
				return JsonSerializer.Serialize(new { started = false, error = "No test solution open." });

			var failedNodes = new List<object>();
			CollectFailedTestNodes(os, failedNodes);
			if (failedNodes.Count == 0)
				return JsonSerializer.Serialize(new { started = false, error = "No failed tests found from last run." });

			if (itestInterfaceType == null)
				itestInterfaceType = Type.GetType("ICSharpCode.UnitTesting.ITest, UnitTesting", throwOnError: false);
			var optType = Type.GetType("ICSharpCode.UnitTesting.TestExecutionOptions, UnitTesting", throwOnError: false);
			var opts = optType != null ? Activator.CreateInstance(optType) : null;

			var arr = Array.CreateInstance(itestInterfaceType ?? typeof(object), failedNodes.Count);
			for (int i = 0; i < failedNodes.Count; i++)
				arr.SetValue(failedNodes[i], i);

			var run = st.GetMethods(BindingFlags.Instance | BindingFlags.Public)
				.FirstOrDefault(m => m.Name == "RunTestsAsync" && m.GetParameters().Length == 2);
			if (run == null)
				return JsonSerializer.Serialize(new { started = false, error = "RunTestsAsync not found." });

			var task = (Task)run.Invoke(s, new object[] { arr, opts });
			var done = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(timeoutSeconds)));
			bool completed = done == task;

			int passed = 0, failed = 0, skipped = 0;
			var newFailedTests = new List<object>();
			if (completed)
			{
				var treeJson = JsonSerializer.Serialize(WalkTestNode(os));
				using var doc = JsonDocument.Parse(treeJson);
				CountResults(doc.RootElement, ref passed, ref failed, ref skipped);
				CollectFailedTests(doc.RootElement, newFailedTests);
			}

			return JsonSerializer.Serialize(new {
				started = true,
				completed,
				timedOut = !completed,
				faulted = task.IsFaulted,
				error = task.IsFaulted ? task.Exception?.InnerException?.Message : null,
				reranCount = failedNodes.Count,
				passed,
				failed,
				skipped,
				failedTests = newFailedTests.ToArray()
			});
		}

		static void CollectFailedTestNodes(object test, List<object> failedNodes)
		{
			if (test == null) return;
			var t = test.GetType();
			var res = t.GetProperty("Result")?.GetValue(test);
			var resStr = res?.ToString();
			if (resStr == "Failed" || resStr == "Failure")
			{
				failedNodes.Add(test);
				return;
			}
			var nested = GetMostDerivedProperty(t, "NestedTests")?.GetValue(test) as System.Collections.IEnumerable;
			if (nested == null) return;
			foreach (var child in nested)
				CollectFailedTestNodes(child, failedNodes);
		}

		[DevFlowAction("od.unit-test.refresh", Description = "Refresh the unit test tree by re-running test discovery on all test projects")]
		public static async Task<string> RefreshUnitTestsAsync()
		{
			var s = GetTestService();
			if (s == null)
				return JsonSerializer.Serialize(new { success = false, error = "ITestService not available." });

			var os = s.GetType().GetProperty("OpenSolution")?.GetValue(s);
			if (os == null)
				return JsonSerializer.Serialize(new { success = false, error = "No test solution open." });

			int refreshedCount = 0;
			var errors = new List<string>();

			var nestedTests = GetMostDerivedProperty(os.GetType(), "NestedTests")?.GetValue(os) as System.Collections.IEnumerable;
			if (nestedTests != null)
			{
				foreach (var testProject in nestedTests)
				{
					var refreshMethod = testProject.GetType().GetMethod("RefreshAsync",
						BindingFlags.Instance | BindingFlags.Public);
					if (refreshMethod != null)
					{
						try
						{
							var task = (Task)refreshMethod.Invoke(testProject,
								new object[] { CancellationToken.None });
							await task;
							refreshedCount++;
						}
						catch (Exception ex)
						{
							errors.Add(ex.InnerException?.Message ?? ex.Message);
						}
					}
				}
			}

			return JsonSerializer.Serialize(new {
				success = true,
				refreshedProjects = refreshedCount,
				errors = errors.Count > 0 ? errors.ToArray() : null
			});
		}
		
		static Task TryStartRunAllUnitTestsAsync(out string error)
		{
			error = null;
			var s = GetTestService();
			if (s == null) {
				error = "ITestService not available.";
				return null;
			}
			var st = s.GetType();
			var os = st.GetProperty("OpenSolution")?.GetValue(s);
			if (os == null) {
				error = "No test solution open.";
				return null;
			}
			
			if (itestInterfaceType == null)
				itestInterfaceType = Type.GetType("ICSharpCode.UnitTesting.ITest, UnitTesting", throwOnError: false);
			var optType = Type.GetType("ICSharpCode.UnitTesting.TestExecutionOptions, UnitTesting", throwOnError: false);
			var opts = optType != null ? Activator.CreateInstance(optType) : null;
			
			var arr = Array.CreateInstance(itestInterfaceType ?? typeof(object), 1);
			arr.SetValue(os, 0);
			
			var run = st.GetMethods(BindingFlags.Instance | BindingFlags.Public)
				.FirstOrDefault(m => m.Name == "RunTestsAsync" && m.GetParameters().Length == 2);
			if (run == null) {
				error = "RunTestsAsync not found.";
				return null;
			}
			
			return (Task)run.Invoke(s, new object[] { arr, opts });
		}
		
		[DevFlowAction("od.unit-test.debug", Description = "Debug all tests in the open solution (UseDebugger=true) and wait for completion or timeout")]
		public static async Task<string> DebugUnitTestsAsync(int timeoutSeconds = 60)
		{
			var s = GetTestService();
			if (s == null)
				return JsonSerializer.Serialize(new { started = false, error = "ITestService not available." });
			var st = s.GetType();
			var os = st.GetProperty("OpenSolution")?.GetValue(s);
			if (os == null)
				return JsonSerializer.Serialize(new { started = false, error = "No test solution open." });

			if (itestInterfaceType == null)
				itestInterfaceType = Type.GetType("ICSharpCode.UnitTesting.ITest, UnitTesting", throwOnError: false);
			var optType = Type.GetType("ICSharpCode.UnitTesting.TestExecutionOptions, UnitTesting", throwOnError: false);
			var opts = optType != null ? Activator.CreateInstance(optType) : null;
			optType?.GetProperty("UseDebugger", BindingFlags.Instance | BindingFlags.Public)?.SetValue(opts, true);

			var arr = Array.CreateInstance(itestInterfaceType ?? typeof(object), 1);
			arr.SetValue(os, 0);

			var run = st.GetMethods(BindingFlags.Instance | BindingFlags.Public)
				.FirstOrDefault(m => m.Name == "RunTestsAsync" && m.GetParameters().Length == 2);
			if (run == null)
				return JsonSerializer.Serialize(new { started = false, error = "RunTestsAsync not found." });

			// Bounded by Task.WhenAny so this action itself can never hang the DevFlow agent even
			// if the underlying debugger session does (see the known "debugger can hang the whole
			// app" issue) -- if it times out, the run task is left running in the background and
			// the caller should expect to need od.debug.stop / an app restart to recover.
			var task = (Task)run.Invoke(s, new object[] { arr, opts });
			var done = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(timeoutSeconds)));
			bool completed = done == task;
			return JsonSerializer.Serialize(new {
				started = true,
				completed,
				timedOut = !completed,
				faulted = completed && task.IsFaulted,
				error = completed && task.IsFaulted ? task.Exception?.InnerException?.Message : null,
				isDebugging = SD.Debugger?.IsDebugging ?? false
				});
			}

			[DevFlowAction("od.unit-test.debug-one", Description = "Debug the first discovered unit test whose display name matches or ends with the given name")]
			public static async Task<string> DebugOneUnitTestAsync(string displayName, int timeoutSeconds = 60)
			{
				var s = GetTestService();
				if (s == null)
					return JsonSerializer.Serialize(new { started = false, error = "ITestService not available." });
				var st = s.GetType();
				var os = st.GetProperty("OpenSolution")?.GetValue(s);
				if (os == null)
					return JsonSerializer.Serialize(new { started = false, error = "No test solution open." });

				var test = FindTestNode(os, displayName);
				if (test == null)
					return JsonSerializer.Serialize(new { started = false, error = "Test not found." });

				if (itestInterfaceType == null)
					itestInterfaceType = Type.GetType("ICSharpCode.UnitTesting.ITest, UnitTesting", throwOnError: false);
				var optType = Type.GetType("ICSharpCode.UnitTesting.TestExecutionOptions, UnitTesting", throwOnError: false);
				var opts = optType != null ? Activator.CreateInstance(optType) : null;
				optType?.GetProperty("UseDebugger", BindingFlags.Instance | BindingFlags.Public)?.SetValue(opts, true);

				var arr = Array.CreateInstance(itestInterfaceType ?? typeof(object), 1);
				arr.SetValue(test, 0);

				var run = st.GetMethods(BindingFlags.Instance | BindingFlags.Public)
					.FirstOrDefault(m => m.Name == "RunTestsAsync" && m.GetParameters().Length == 2);
				if (run == null)
					return JsonSerializer.Serialize(new { started = false, error = "RunTestsAsync not found." });

				var padNode = FindUnitTestPadNode(displayName);
				var changedProperties = new List<string>();
				PropertyChangedEventHandler propertyChanged = (sender, e) => changedProperties.Add(e.PropertyName);
				(padNode as INotifyPropertyChanged)?.PropertyChanged += propertyChanged;

				var task = (Task)run.Invoke(s, new object[] { arr, opts });
				var done = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(timeoutSeconds)));
				bool completed = done == task;
				(padNode as INotifyPropertyChanged)?.PropertyChanged -= propertyChanged;
				var finalPadNode = FindUnitTestPadNode(displayName);
				var finalTest = FindTestNode(os, displayName);
				return JsonSerializer.Serialize(new {
					started = true,
					displayName = test.GetType().GetProperty("DisplayName")?.GetValue(test) as string,
					completed,
					timedOut = !completed,
					faulted = completed && task.IsFaulted,
					error = completed && task.IsFaulted ? task.Exception?.InnerException?.Message : null,
					isDebugging = SD.Debugger?.IsDebugging ?? false,
					debugOutput = GetOutputCategoryText("Debug"),
					padNodeReplaced = !ReferenceEquals(padNode, finalPadNode),
					padNode = GetUnitTestPadNodeSnapshot(finalPadNode, finalTest, changedProperties)
				});
			}

			[DevFlowAction("od.unit-test.pad-node", Description = "Inspect the actual UnitTestNode rendered by the Unit Tests pad")]
			public static string GetUnitTestPadNode(string displayName)
			{
				var s = GetTestService();
				var os = s?.GetType().GetProperty("OpenSolution")?.GetValue(s);
				var test = os != null ? FindTestNode(os, displayName) : null;
				var padNode = FindUnitTestPadNode(displayName);
				return JsonSerializer.Serialize(GetUnitTestPadNodeSnapshot(padNode, test, Array.Empty<string>()));
			}

			[DevFlowAction("od.unit-test.pad-tree", Description = "Inspect the Unit Tests pad tree without forcing lazy nodes to load")]
			public static string GetUnitTestPadTree()
			{
				// See FindUnitTestPadNode: the migrated pad's real instance lives on its
				// ToolPaneModel, not on PadContentCollection's descriptor (whose CreatePad
				// instantiates a second, never-displayed copy).
				var padContent = GetUnitTestPadContent();
				if (padContent == null)
					return JsonSerializer.Serialize(new { found = false });
				var treeView = padContent.GetType().GetProperty("TreeView")?.GetValue(padContent);
				var root = treeView?.GetType().GetProperty("Root")?.GetValue(treeView);
				var children = root?.GetType().GetProperty("Children")?.GetValue(root);
				var childCount = children?.GetType().GetProperty("Count")?.GetValue(children);
				var items = treeView?.GetType().GetProperty("Items")?.GetValue(treeView) as IEnumerable;
				return JsonSerializer.Serialize(new {
					found = root != null,
					showRoot = treeView?.GetType().GetProperty("ShowRoot")?.GetValue(treeView),
					itemCount = items is ICollection itemCollection ? itemCollection.Count : (int?)null,
					rootChildCount = childCount,
					rootIsExpanded = root?.GetType().GetProperty("IsExpanded")?.GetValue(root),
					rootLazyLoading = root?.GetType().GetProperty("LazyLoading")?.GetValue(root),
					visibleNodes = items?.Cast<object>().Select(GetUnitTestPadTreeNodeSnapshot).ToArray() ?? Array.Empty<object>()
				});
			}

			[DevFlowAction("od.unit-test.expand-node", Description = "Expand a currently visible Unit Tests pad node by display name (occurrence picks among same-named nodes, e.g. the project and its namespace both display 'SampleTestProject')")]
			public static string ExpandUnitTestPadNode(string displayName, int occurrence = 1)
			{
				// Search the pad's model tree (recursively, ensuring lazy children) rather than
				// the TreeView's realized Items: the SharpTreeView only materializes items in
				// view, so a freshly-expanded chain's deeper nodes can briefly be missing from
				// Items even though the model already holds them (measured flake: the PassTests
				// class node wasn't found right after the namespace expand, while its text was
				// already rendered). The model search is deterministic regardless of
				// virtualization/realization timing.
				int remaining = Math.Max(1, occurrence);
				var node = FindUnitTestPadNode(displayName, ref remaining);
				if (node == null)
					return JsonSerializer.Serialize(new { found = false, displayName, occurrence });
				node.GetType().GetProperty("IsExpanded")?.SetValue(node, true);
				return JsonSerializer.Serialize(new {
					found = true,
					node = GetUnitTestPadTreeNodeSnapshot(node)
				});
			}

			[DevFlowAction("od.unit-test.pad-context-menu", Description = "Select the Unit Tests pad node with this display name (expanding its ancestors), build the pad's context menu with the pad's tree view as owner as right-clicking it does, and return {success, selected, items:[{header, enabled}], clicked}; click is the header (access keys removed) of an enabled item to click, whose command runs in the background")]
			public static string UnitTestPadContextMenu(string displayName, string click = null)
			{
				try {
					var padContent = GetUnitTestPadContent();
					if (padContent?.GetType().GetProperty("TreeView")?.GetValue(padContent) is not System.Windows.Controls.Primitives.Selector treeView)
						return JsonSerializer.Serialize(new { success = false, error = "The Unit Tests pad has no tree view" });
					var node = FindUnitTestPadNode(displayName);
					if (node == null)
						return JsonSerializer.Serialize(new { success = false, error = "No pad node " + displayName });
					for (var parent = node.GetType().GetProperty("Parent")?.GetValue(node); parent != null; parent = parent.GetType().GetProperty("Parent")?.GetValue(parent))
						parent.GetType().GetProperty("IsExpanded")?.SetValue(parent, true);
					if (treeView.SelectedItem != node)
						treeView.SelectedItem = node;
					var items = ICSharpCode.Core.Presentation.MenuService.ExpandBuilders(ICSharpCode.Core.Presentation.MenuService.CreateMenuItems(treeView, treeView,
						OpenDevelop.Extensibility.Commands.CommandPlacement.OwnedContextMenusPath + "/UnitTesting.TestsPadMenu", "ContextMenu")).Cast<object>().ToArray();
					ICSharpCode.Core.Presentation.MenuService.UpdateStatus(items);
					static string Header(MenuItem item) => (item.Header?.ToString() ?? "").Replace("__", "\0").Replace("_", "").Replace("\0", "_");
					static bool Enabled(MenuItem item) => item.IsEnabled && (item.Command == null || item.Command.CanExecute(item.CommandParameter));
					bool clicked = false;
					if (click != null && items.OfType<MenuItem>().FirstOrDefault(i => Header(i) == click) is { Command: not null } target && Enabled(target)) {
						// What MenuItem.OnClick does for a command item.
						target.Command.Execute(target.CommandParameter);
						clicked = true;
					}
					var selectedModel = GetDeclaredProperty(treeView.SelectedItem, "Model");
					return JsonSerializer.Serialize(new {
						success = true,
						selected = selectedModel?.GetType().GetProperty("DisplayName")?.GetValue(selectedModel) as string,
						items = items.Select(i => i is MenuItem item ? new { header = Header(item), enabled = Enabled(item) } : new { header = "-", enabled = false }).ToArray(),
						clicked,
					});
				} catch (Exception ex) {
					return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
				}
			}

			static object GetUnitTestPadTreeNodeSnapshot(object node)
			{
				var model = GetDeclaredProperty(node, "Model");
				return new {
					displayName = model?.GetType().GetProperty("DisplayName")?.GetValue(model) as string,
					modelType = model?.GetType().FullName,
					result = model?.GetType().GetProperty("Result")?.GetValue(model)?.ToString(),
					isExpanded = node?.GetType().GetProperty("IsExpanded")?.GetValue(node),
					lazyLoading = node?.GetType().GetProperty("LazyLoading")?.GetValue(node),
					childCount = node?.GetType().GetProperty("Children")?.GetValue(node)?.GetType().GetProperty("Count")?.GetValue(
						node.GetType().GetProperty("Children")?.GetValue(node))
				};
			}

			static object FindUnitTestPadNode(string displayName)
			{
				int remaining = 1;
				return FindUnitTestPadNode(displayName, ref remaining);
			}

			static object FindUnitTestPadNode(string displayName, ref int remaining)
			{
				var padContent = GetUnitTestPadContent();
				if (padContent == null)
					return null;
				var treeView = padContent.GetType().GetProperty("TreeView")?.GetValue(padContent);
				var root = treeView?.GetType().GetProperty("Root")?.GetValue(treeView);
				// The tree's Root is the solution container, whose display name can equal the
				// project's ("SampleTestProject") - the occurrence indices the test passes index
				// the real nodes (project, namespace, ...), so search the root's children rather
				// than the root itself (which would shift every occurrence by one and expand the
				// wrong chain link).
				var children = root?.GetType().GetProperty("Children")?.GetValue(root) as IEnumerable;
				if (children == null)
					return null;
				foreach (var child in children) {
					var found = FindSharpTreeNode(child, displayName, ref remaining);
					if (found != null)
						return found;
				}
				return null;
			}

			static object GetUnitTestPadContent()
			{
				// What the tool window shows: UnitTestsPadContent.Instance of the add-in, which the IDE does not reference.
				var pad = FindPad("ICSharpCode.UnitTesting.UnitTestsPad")?.PadContent as ICSharpCode.SharpDevelop.Extensibility.ExtensionToolWindowPad;
				return pad?.ToolWindowType.Assembly.GetType("ICSharpCode.UnitTesting.UnitTestsPadContent").GetProperty("Instance").GetValue(null);
			}

			static object FindSharpTreeNode(object node, string displayName, ref int remaining)
			{
				if (node == null)
					return null;
				var model = GetDeclaredProperty(node, "Model");
				var nodeDisplayName = model?.GetType().GetProperty("DisplayName")?.GetValue(model) as string;
				if (string.Equals(nodeDisplayName, displayName, StringComparison.Ordinal)
				    || (nodeDisplayName?.EndsWith("." + displayName, StringComparison.Ordinal) ?? false))
				{
					if (--remaining <= 0)
						return node;
				}

				node.GetType().GetMethod("EnsureLazyChildren", BindingFlags.Instance | BindingFlags.Public)?.Invoke(node, null);
				var children = node.GetType().GetProperty("Children")?.GetValue(node) as IEnumerable;
				if (children == null)
					return null;
				foreach (var child in children) {
					var found = FindSharpTreeNode(child, displayName, ref remaining);
					if (found != null)
						return found;
				}
				return null;
			}

			static object GetUnitTestPadNodeSnapshot(object node, object serviceModel, IEnumerable<string> changedProperties)
			{
				if (node == null)
					return new { found = false };
				var model = GetDeclaredProperty(node, "Model");
				var icon = node.GetType().GetProperty("Icon")?.GetValue(node);
				return new {
					found = true,
					nodeType = node.GetType().FullName,
					sameModelInstance = ReferenceEquals(model, serviceModel),
					modelResult = model?.GetType().GetProperty("Result")?.GetValue(model)?.ToString(),
					iconType = icon?.GetType().FullName,
					iconUri = icon?.GetType().GetProperty("UriSource")?.GetValue(icon)?.ToString(),
					changedProperties = changedProperties.ToArray()
				};
			}

			static object GetDeclaredProperty(object instance, string propertyName)
			{
				return instance?.GetType()
					.GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
					?.GetValue(instance);
			}

			[DevFlowAction("od.unit-test.output", Description = "Get the UnitTesting output pad text")]
			public static string GetUnitTestOutput()
		{
			var s = GetTestService();
			if (s == null)
				return JsonSerializer.Serialize(new { category = "UnitTesting", text = string.Empty });
			var mv = s.GetType().GetProperty("UnitTestMessageView")?.GetValue(s);
			var text = mv?.GetType().GetProperty("Text")?.GetValue(mv) as string;
			return JsonSerializer.Serialize(new { category = "UnitTesting", text = text ?? string.Empty });
		}

		static object WalkTestNode(object test)
		{
			if (test == null) return null;
			var t = test.GetType();
			var name = t.GetProperty("DisplayName")?.GetValue(test) as string ?? "";
			var res = t.GetProperty("Result")?.GetValue(test);
			if (t.Name == "MtpTestMethod")
				LoggingService.Debug($"[StreamDiag] WalkTestNode read instance={test.GetHashCode()} name={name} result={res} thread={Environment.CurrentManagedThreadId} t={DateTime.UtcNow:HH:mm:ss.fff}");
			string typeName = "test";
			var ifaces = t.GetInterfaces();
			if (ifaces.Any(i => i.Name == "ITestSolution")) typeName = "solution";
			else if (ifaces.Any(i => i.Name == "ITestProject")) typeName = "project";
			else if (t.Name.Contains("Namespace")) typeName = "namespace";
			else if (t.Name == "TestCollection" || t.Name.Contains("Class")) typeName = "class";
			else if (t.Name.Contains("Method")) typeName = "method";
			var nested = GetMostDerivedProperty(t, "NestedTests")?.GetValue(test) as System.Collections.IEnumerable;
			var kids = new List<object>();
			if (nested != null) { foreach (var c in nested) { var n = WalkTestNode(c); if (n != null) kids.Add(n); } }
			return new { displayName = name, result = res?.ToString() ?? "None", type = typeName, nestedTests = kids };
		}

		static string GetOutputCategoryText(string categoryName)
		{
			// Resolved via IOutputPadHost - see the comment in GetDebugOutput() above for why
			// GetExportedValue<CompilerMessageViewViewModel>() must not be called here.
			var host = SD.Services.GetService(typeof(IOutputPadHost)) as IOutputPadHost;
			var category = host?.MessageCategories
				.FirstOrDefault(c => c.Category == categoryName);
			return category?.Text ?? string.Empty;
		}

		static object FindTestNode(object test, string displayName)
		{
			if (test == null || string.IsNullOrEmpty(displayName))
				return null;
			var t = test.GetType();
			var name = t.GetProperty("DisplayName")?.GetValue(test) as string;
			if (name != null && (IsNamed(name, displayName) || IsNamed(WithoutCaseArguments(name), displayName)))
				return test;
			var nested = GetMostDerivedProperty(t, "NestedTests")?.GetValue(test) as System.Collections.IEnumerable;
			if (nested == null)
				return null;
			foreach (var child in nested) {
				var found = FindTestNode(child, displayName);
				if (found != null)
					return found;
			}
			return null;
		}

		// "Type.Method" names the test whose display name is it or ends with ".Type.Method" or "+Type.Method" (a nested type).
		static bool IsNamed(string name, string displayName)
			=> name == displayName
				|| name.EndsWith("." + displayName, StringComparison.Ordinal)
				|| name.EndsWith("+" + displayName, StringComparison.Ordinal);

		// A theory case's "Type.Method(a: 1)" without its arguments, so the method's name finds its first case.
		static string WithoutCaseArguments(string name)
		{
			int open = name.IndexOf('(');
			return open > 0 ? name.Substring(0, open) : name;
		}

		static string GetRawMtpJson(object test)
		{
			var node = test.GetType().GetProperty("Node", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)?.GetValue(test);
			return node?.GetType().GetProperty("RawJson", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(node) as string;
		}

		// Plain Type.GetProperty(name) throws AmbiguousMatchException when a subclass re-declares
		// a property with a covariant return type (e.g. TestNamespace's "NestedTests" narrows
		// TestCollection's) -- walk from the most-derived type down, taking the first
		// DeclaredOnly match, instead of asking the whole hierarchy for one ambiguous "NestedTests".
		static PropertyInfo GetMostDerivedProperty(Type type, string name)
		{
			for (var cur = type; cur != null; cur = cur.BaseType) {
				var p = cur.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
				if (p != null) return p;
			}
			return null;
		}
		
		static IProject ResolveProject(string projectPath)
		{
			var solution = SD.ProjectService.CurrentSolution;
			if (solution == null) {
				return SD.ProjectService.CurrentProject;
			}
			if (!string.IsNullOrEmpty(projectPath)) {
				var project = solution.Projects.FirstOrDefault(p => FileUtility.IsEqualFileName(p.FileName, projectPath));
				if (project != null) {
					return project;
				}
			}
			return solution.StartupProject ?? SD.ProjectService.CurrentProject;
		}
		
		static int[] GetBreakpointLines(FileName fileName)
		{
			return SD.BookmarkManager.GetBookmarks(fileName)
				.Where(IsBreakpointBookmark)
				.Select(b => b.LineNumber)
				.OrderBy(l => l)
				.ToArray();
		}

		static object[] GetAllBreakpointDtos()
		{
			return SD.BookmarkManager.Bookmarks
				.Where(IsBreakpointBookmark)
				.Select(b => new { file = b.FileName?.ToString(), line = b.LineNumber })
				.Cast<object>()
				.ToArray();
		}

		/// <summary>
		/// Matches breakpoints without a compile-time reference to Debugger.AddIn's
		/// BreakpointBookmark (an addin type the main app doesn't/shouldn't reference directly -
		/// it's a sibling of the sealed Bookmark class, not a subtype, so OfType&lt;Bookmark&gt;()
		/// never matches real breakpoints).
		/// </summary>
		static bool IsBreakpointBookmark(SDBookmark bookmark)
		{
			return bookmark != null && bookmark.GetType().Name == "BreakpointBookmark";
		}

		static PadDescriptor FindPad(string padName)
		{
			return SD.Workbench.PadContentCollection.FirstOrDefault(p =>
				string.Equals(p.Class, padName, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(p.Title, padName, StringComparison.OrdinalIgnoreCase)
				|| p.Class.EndsWith("." + padName, StringComparison.OrdinalIgnoreCase));
		}

		static string InvokePackageManagementDevFlowAction(string methodName, params object[] args)
		{
			try {
				LoadPackageManagementAddInRuntime();
				Type type = Type.GetType("ICSharpCode.PackageManagement.PackageManagementDevFlowActions, PackageManagement");
				if (type == null) {
					return JsonSerializer.Serialize(new {
						success = false,
						error = "PackageManagementDevFlowActions type was not found after loading PackageManagement.addin"
					});
				}
				
				MethodInfo method = type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static);
				if (method == null) {
					return JsonSerializer.Serialize(new {
						success = false,
						error = "PackageManagementDevFlowActions." + methodName + " was not found"
					});
				}
				
				return (string)method.Invoke(null, args);
			} catch (TargetInvocationException ex) {
				return JsonSerializer.Serialize(new {
					success = false,
					error = ex.InnerException?.Message ?? ex.Message
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new {
					success = false,
					error = ex.Message
				});
			}
		}

		static void LoadPackageManagementAddInRuntime()
		{
			var addIn = SD.AddInTree.AddIns.FirstOrDefault(a =>
				a.FileName != null &&
				a.FileName.EndsWith("PackageManagement.addin", StringComparison.OrdinalIgnoreCase));
			addIn?.LoadRuntimeAssemblies();
		}
		
		/// <param name="needsLine">Whether only a stop with a source line counts; Break All can stop anywhere.</param>
		static async Task<bool> WaitForStopAsync(IDebuggerService debugger, int timeoutSeconds, int previousStopSequence, bool needsLine = true)
		{
			var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(timeoutSeconds);
			while (DateTime.UtcNow < deadline) {
				if (debugger.IsDebugging
				    && !debugger.IsProcessRunning
				    && (!needsLine || GetIntProperty(debugger, "CurrentLine") > 0)
				    && GetIntProperty(debugger, "CurrentStopSequence") > previousStopSequence) {
					return true;
				}
				await Task.Delay(200);
			}
			return false;
		}
		
		static string SerializeDebugLocation(bool stopped)
		{
			var debugger = SD.Debugger;
			return JsonSerializer.Serialize(new {
				stopped,
				isDebugging = debugger.IsDebugging,
				isProcessRunning = debugger.IsProcessRunning,
				threadId = GetIntProperty(debugger, "CurrentThreadId"),
				currentFile = GetStringProperty(debugger, "CurrentFile"),
				currentLine = GetIntProperty(debugger, "CurrentLine")
			});
		}
		
		static Task InvokeTaskAsync(object target, string methodName, params object[] args)
		{
			// Calling an async method always returns a non-null Task immediately, even when the
			// method-not-found case inside it resolves to a null *result* -- so callers checking
			// "startTask != null" to decide whether the reflected method existed always saw a
			// non-null Task and took the wrong branch (e.g. od.debug.start's StartDebugAsync never
			// fell through to project.Start(true), because reflection could never find
			// "StartProjectAsync" on the debugger service, yet this always returned non-null).
			// Do the existence check synchronously, before entering the async wrapper.
			MethodInfo method = target?.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.Public);
			if (method == null)
				return null;
			return InvokeObjectTaskAsync(target, methodName, args) as Task;
		}
		
		static async Task<object> InvokeObjectTaskAsync(object target, string methodName, params object[] args)
		{
			MethodInfo method = target?.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.Public);
			if (method == null) {
				return null;
			}
			object invocation = method.Invoke(target, args);
			if (invocation is Task task) {
				await task;
				Type taskType = task.GetType();
				if (taskType.IsGenericType) {
					return taskType.GetProperty("Result")?.GetValue(task);
				}
				return task;
			}
			return invocation;
		}
		
		static async Task<IEnumerable<object>> InvokeEnumerableTaskAsync(object target, string methodName, params object[] args)
		{
			object result = await InvokeObjectTaskAsync(target, methodName, args);
			return result is IEnumerable enumerable
				? enumerable.Cast<object>().ToArray()
				: Array.Empty<object>();
		}
		
		static Dictionary<string, object> ToPropertyDictionary(object value)
		{
			return value.GetType()
				.GetProperties(BindingFlags.Instance | BindingFlags.Public)
				.Where(p => p.GetIndexParameters().Length == 0)
				.ToDictionary(p => p.Name, p => p.GetValue(value));
		}
		
		static int GetIntProperty(object value, string propertyName)
		{
			object result = value?.GetType().GetProperty(propertyName)?.GetValue(value);
			return result is int i ? i : 0;
		}
		
		static string GetStringProperty(object value, string propertyName)
		{
			return value?.GetType().GetProperty(propertyName)?.GetValue(value) as string;
		}

		[DevFlowAction("od.xml-tree.select", Description = "Show the active file's XML tree view and select the element this XPath names, expanding its ancestors. Returns {success, selected, state}; poll until selected names the element")]
		public static string XmlTreeSelect(string xpath) => InvokeXmlTreeDevFlowAction("Select", xpath);

		[DevFlowAction("od.xml-tree.context-menu", Description = "Build the XML tree view's context menu (attributes=true: its attributes grid's) with the tree view as owner, evaluated as opening it does: {success, items:[{header, enabled}], clicked}; click >= 0 clicks that enabled item, whose extension command runs in the background")]
		public static string XmlTreeContextMenu(bool attributes = false, int click = -1) => InvokeXmlTreeDevFlowAction("ContextMenu", attributes, click);

		static string InvokeXmlTreeDevFlowAction(string methodName, params object[] args)
		{
			var type = AppDomain.CurrentDomain.GetAssemblies()
				.Select(assembly => assembly.GetType("ICSharpCode.XmlEditor.XmlTreeDevFlowActions", throwOnError: false))
				.FirstOrDefault(candidate => candidate != null);
			var method = type?.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static);
			if (method == null)
				return JsonSerializer.Serialize(new { success = false, error = "XML editor AddIn is unavailable" });
			return (string)method.Invoke(null, args);
		}

		[DevFlowAction("od.xml-tree-status", Description = "Check the XML Tree View secondary view for the active workbench window. Returns {found, title, viewType} JSON.")]
		public static string GetXmlTreeStatus()
		{
			var window = SD.Workbench.ActiveWorkbenchWindow;
			var treeView = window?.ViewContents
				.FirstOrDefault(vc => ViewTypeName(vc) == "ICSharpCode.XmlEditor.XmlTreeView");

			if (treeView is null)
			{
				return JsonSerializer.Serialize(new
				{
					found = false,
					activeFile = window?.ActiveViewContent?.PrimaryFileName?.ToString(),
					views = window?.ViewContents.Select(vc => vc.GetType().FullName).ToArray() ?? Array.Empty<string>()
				});
			}

			return JsonSerializer.Serialize(new
			{
				found = true,
				title = treeView.TabPageText,
				viewType = ViewTypeName(treeView),
				primaryFile = treeView.PrimaryFileName?.ToString(),
				isDirty = treeView.IsDirty
			});
		}

		/// <summary>A view's class: for an extension's document editor, the extension's.</summary>
		static string ViewTypeName(IViewContent view)
			=> ((view as ICSharpCode.SharpDevelop.Extensibility.ExtensionEditorView)?.EditorType ?? view.GetType()).FullName;

		// od.xaml-outline.status lives in XamlBinding's own XamlOutlineDevFlowActions.cs
		// (ICSharpCode.XamlBinding.XamlOutlineDevFlowActions), next to the real
		// XamlOutlineContentHost/XamlOutlineLspProvider it inspects - a stale duplicate
		// registration here (targeting a DockPanel+SharpTreeView shape that was never actually
		// built) used to win the action-name collision since this assembly loads before
		// XamlBinding.dll, silently shadowing the real implementation.

		/// <summary>
		/// Reports what the Outline pad is ACTUALLY DISPLAYING right now, by walking the live
		/// <see cref="DocumentOutlineControl"/> the pad currently hosts - not any designer's own
		/// internal element tree. That distinction is the whole point: all three designers
		/// (WinForms, WinUI/Uno, WPF) build a correct tree internally and hand it to the same
		/// shared control, so a designer-side "outlineNames" probe can look perfectly healthy
		/// while the pad shows something else entirely. Exactly that happened - the WPF designer's
		/// IOutlineContentHost returned the SOURCE editor's LSP outline instead of its own tree,
		/// so the Design tab showed the XAML text symbol list, and no designer-side assertion
		/// could have caught it.
		/// </summary>
		[DevFlowAction("od.designer-canvas.status", Description = "Report the active view's shared DesignerCanvas: whether it shows a document as unavailable (e.g. a Microsoft WPF/WinForms/WinUI project on a non-Windows OS) and its status text")]
		public static string GetDesignerCanvasStatus()
		{
			var viewContent = SD.Workbench.ActiveViewContent;
			var canvas = FindDesignerCanvas();
			return JsonSerializer.Serialize(new {
				view = viewContent?.GetType().FullName,
				found = canvas != null,
				unavailable = canvas?.IsUnavailable ?? false,
				loading = canvas?.IsLoading ?? false,
				statusText = canvas?.StatusText,
				toolbarItems = canvas?.VisibleToolbarItems ?? Array.Empty<string>(),
				// Screen bounds by toolbar item name, so a pointer journey can press the exact button.
				toolbarItemBounds = canvas == null ? null
					: canvas.VisibleToolbarItems.ToDictionary(
						item => item,
						item => canvas.ToolbarItemBounds(item) is var bounds && !bounds.IsEmpty
							? (object)new { x = bounds.X, y = bounds.Y, width = bounds.Width, height = bounds.Height }
							: null),
				snapToGridChecked = canvas?.IsSnappingToGrid ?? false,
				snapToGuidesChecked = canvas?.IsSnappingToGuides ?? false,
				rasterWidth = canvas?.RasterWidth ?? 0,
				gridlineCellSize = canvas?.GridCellSize ?? 0,
				gridChecked = canvas?.IsGridEnabled ?? false,
				rasterShown = canvas?.IsRasterShown ?? false
			});
		}

		/// <summary>The active view's designer canvas, or - when activation has moved elsewhere
		/// (a designer that opens App.xaml while loading re-activates that document) - the only
		/// designer canvas among the open views. Ambiguity returns null rather than a guess.</summary>
		static DesignerCanvas FindDesignerCanvas()
		{
			static DesignerCanvas InView(IViewContent view)
			{
				var control = view?.Control as DependencyObject;
				return control as DesignerCanvas
					?? FindLogicalDescendants<DesignerCanvas>(control).FirstOrDefault()
					?? FindVisualDescendant<DesignerCanvas>(control);
			}
			if (InView(SD.Workbench.ActiveViewContent) is { } active)
				return active;
			var open = SD.Workbench.ViewContentCollection.Select(InView).Where(canvas => canvas != null).Distinct().ToArray();
			return open.Length == 1 ? open[0] : null;
		}

		[DevFlowAction("od.keyboard.modifiers", Description = "Report the modifier keys the IDE currently sees (Keyboard.Modifiers), so a test can confirm a held native key reached the app before relying on it")]
		public static string GetKeyboardModifiers()
		{
			var modifiers = System.Windows.Input.Keyboard.Modifiers;
			return JsonSerializer.Serialize(new {
				value = modifiers.ToString(),
				control = modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control),
				shift = modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift),
				alt = modifiers.HasFlag(System.Windows.Input.ModifierKeys.Alt)
			});
		}

		[DevFlowAction("od.designer-canvas.fit", Description = "Press the active designer's toolbar Fit button, bringing the whole design frame into view")]
		public static string FitDesignerCanvas()
		{
			var canvas = FindDesignerCanvas();
			if (canvas == null)
				return JsonSerializer.Serialize(new { success = false, error = "No designer canvas in the active view" });
			return JsonSerializer.Serialize(new { success = canvas.RequestFit() });
		}

		[DevFlowAction("od.designer-canvas.snapping", Description = "Set the active designer's toolbar placement controls (Snap to Raster, Raster Width, Snap to Guides) as a user click would; fails if the designer does not offer them")]
		public static string SetDesignerCanvasSnapping(bool snapToGrid, int rasterWidth, bool snapToGuides)
		{
			var canvas = FindDesignerCanvas();
			if (canvas == null)
				return JsonSerializer.Serialize(new { success = false, error = "No designer canvas in the active view" });
			if (!canvas.Capabilities.HasFlag(DesignerCanvasCapabilities.Snapping))
				return JsonSerializer.Serialize(new { success = false, error = "This designer does not offer placement snapping" });
			if (!canvas.SelectRasterWidth(rasterWidth))
				return JsonSerializer.Serialize(new { success = false, error = "Raster width is not offered: " + rasterWidth });
			canvas.IsSnappingToGrid = snapToGrid;
			canvas.IsSnappingToGuides = snapToGuides;
			return JsonSerializer.Serialize(new {
				success = true,
				snapToGridChecked = canvas.IsSnappingToGrid,
				snapToGuidesChecked = canvas.IsSnappingToGuides,
				rasterWidth = canvas.RasterWidth
			});
		}

	[DevFlowAction("od.outline-pad.content", Description = "Report the element tree the Outline pad is actually displaying (walks the live DocumentOutlineControl, not any designer's internal model)")]
		public static string GetOutlinePadContent()
		{
			var pad = SD.Workbench.GetPad(typeof(ICSharpCode.SharpDevelop.Gui.OutlinePad));
			var padContent = pad?.PadContent?.Control;
			var outline = padContent as DocumentOutlineControl
				?? (padContent as ContentPresenter)?.Content as DocumentOutlineControl
				?? FindVisualDescendant<DocumentOutlineControl>(padContent as DependencyObject);
			if (outline == null) {
				return JsonSerializer.Serialize(new {
					available = false,
					padFound = pad != null,
					contentType = padContent?.GetType().FullName
				});
			}

			var names = new List<string>();
			var labels = new List<string>();
			var icons = new List<string>();
			var labelInk = new List<bool>();
			var ids = new List<string>();
			foreach (TreeViewItem root in outline.Items.OfType<TreeViewItem>())
				CollectOutlineItems(root, names, labels, icons, labelInk, ids);

			var selectedNode = (outline.SelectedItem as TreeViewItem)?.Tag as DesignerElementNode;
			return JsonSerializer.Serialize(new {
				available = true,
				rootCount = outline.Items.Count,
				// Name ?? Type per node, depth-first - the same flattened shape the designers'
				// own status actions report, so a test can compare the two directly.
				names = names.ToArray(),
				// Each row's protocol id (a tree path for WinUI/Uno, the name for WinForms). The
				// root's id can be the empty string, which `name`/`selected` cannot express
				// (an unnamed root's Name is ""), so selection is also reported by id and label.
				ids = ids.ToArray(),
				// What the row literally renders (name, or "[Type]" when unnamed), for a stricter check that
				// the pad is showing designed elements rather than, say, source symbols.

				labels = labels.ToArray(),
				// Whether each row's label is actually drawn: its TextBlocks have a brush with some colour. A
				// label's Text survives a null Foreground, which is how rows once showed only their icons
				// while `labels` still looked right.
				labelInk = labelInk.ToArray(),
				// Each row's glyph: "vector" (a VS Image Library DrawingImage), "bitmap" (e.g. a
				// WinForms toolbox icon), or null when the row has none.
				icons = icons.ToArray(),
				selected = selectedNode?.Name ?? selectedNode?.Type,
				selectedId = selectedNode?.Id,
				selectedLabel = selectedNode == null ? null : DocumentOutlineControl.GetDisplayText(selectedNode)
			});
		}

		static void CollectOutlineItems(TreeViewItem item, List<string> names, List<string> labels, List<string> icons, List<bool> labelInk, List<string> ids)
		{
			if (item.Tag is DesignerElementNode node) {
				names.Add(string.IsNullOrEmpty(node.Name) ? node.Type : node.Name);
				ids.Add(node.Id);
			} else
				ids.Add(null);
			var texts = DescendantTextBlocks(item).ToList();
			labels.Add(string.Join("", texts.Select(text => text.Text)).Trim());
			labelInk.Add(texts.Count > 0 && texts.All(text => text.Foreground switch {
				null => false,
				System.Windows.Media.SolidColorBrush solid => solid.Color.A > 0,
				_ => true
			}));
			var glyph = (item.Header as Panel)?.Children.OfType<Image>().FirstOrDefault()?.Source;
			icons.Add(glyph is System.Windows.Media.DrawingImage ? "vector" : glyph != null ? "bitmap" : null);
			foreach (TreeViewItem child in item.Items.OfType<TreeViewItem>())
				CollectOutlineItems(child, names, labels, icons, labelInk, ids);
		}

		/// <summary>The TextBlocks of one outline row's own header, stopping before nested rows so
		/// a parent's label doesn't absorb its children's.</summary>
		static IEnumerable<TextBlock> DescendantTextBlocks(DependencyObject node)
		{
			var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);
			for (var i = 0; i < count; i++) {
				var child = System.Windows.Media.VisualTreeHelper.GetChild(node, i);
				if (child is TreeViewItem)
					continue;
				if (child is TextBlock text)
					yield return text;
				foreach (var nested in DescendantTextBlocks(child))
					yield return nested;
			}
		}
	}
}
