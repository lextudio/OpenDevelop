// DevFlow actions that drive any designer an extension declared (OpenDevelop.Extensibility.Designers.Designer), so
// one set of integration tests covers every such designer instead of one action family per framework. Static methods
// on a [DevFlowUIThread] class are discovered by LeXtudio.DevFlow.Agent.Core and run on the UI thread; this assembly
// is loaded at startup by DesignerCanvasStartupCommand, before discovery runs.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Workbench;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

[DevFlowUIThread]
public static class ContributedDesignerDevFlowActions
{
	[DevFlowAction("od.designer.status", Description = "Report the active extension-declared designer: its id, host process, runtime, recovery count, document version, element count, frame, selection, verbs and design themes")]
	public static async Task<string> Status()
	{
		var view = ActiveView();
		if (view != null)
			await view.WhenIdleAsync();
		if (view == null)
			return JsonSerializer.Serialize(new { found = false });
		return JsonSerializer.Serialize(new {
			found = true,
			designer = view.Descriptor.Id,
			title = view.Descriptor.Title,
			file = view.PrimaryFileName?.ToString(),
			hostProcessId = view.HostProcessId,
			hostRuntime = view.HostRuntime,
			hostRecoveryCount = view.HostRecoveryCount,
			activeLeases = ContributedDesignerHostClient.ActiveLeaseCount,
			version = view.Version,
			status = view.Status,
			diagnostic = view.DiagnosticText,
			elementCount = view.ElementCount,
			hasFrame = view.HasFrame,
			windowFrame = view.WindowFrame is { } frame ? new { title = frame.Title, style = frame.WindowStyle.ToString() } : null,
			selectedIds = view.SelectedIds,
			outlineSelectedId = view.OutlineSelectedId,
			verbs = view.Verbs.Select(verb => new { verb.Index, verb.Text, verb.Enabled }),
			designThemes = view.DesignThemes,
			toolbox = view.ToolboxItems.Select(item => item.TypeName),
		});
	}

	[DevFlowAction("od.designer.tree", Description = "Return the active extension-declared designer's element tree (id, name, type, bounds, layout mode)")]
	public static async Task<string> Tree()
	{
		static object Node(DesignerElementNode node) => new {
			node.Id, node.Name, node.Type, node.X, node.Y, node.Width, node.Height,
			layout = node.LayoutMode.ToString(),
			children = node.Children.Select(Node),
		};
		var view = await RequireAsync();
		return JsonSerializer.Serialize(new { root = view.Tree == null ? null : Node(view.Tree) });
	}

	[DevFlowAction("od.designer.select", Description = "Select an element of the active extension-declared designer by id or name, as a click would")]
	public static async Task<string> Select(string id)
	{
		var view = await RequireAsync();
		return Result(view, view.SelectElement(id));
	}

	[DevFlowAction("od.designer.set-property", Description = "Set a property of an element of the active extension-declared designer, as the Properties pad would. Arguments: element id, property name, value text")]
	public static async Task<string> SetProperty(string id, string name, string value)
	{
		var view = await RequireAsync();
		return Result(view, await view.SetElementPropertyAsync(id, name, value));
	}

	[DevFlowAction("od.designer.set-property-then", Description = "Set a property of an element and, before the design host has answered, do what the user could do next: undo, save or close")]
	public static async Task<string> SetPropertyThen(string id, string name, string value, string next)
	{
		var view = await RequireAsync();
		var window = view.WorkbenchWindow;
		var edit = view.SetElementPropertyAsync(id, name, value);
		var pending = ((IPendingEdits)view).HasPendingEdits;
		bool? closed = null;
		switch (next) {
			case "undo": view.Undo(); break;
			case "save": ICSharpCode.SharpDevelop.Commands.SaveAllFiles.SaveAll(); break;
			case "close": closed = window.CloseWindow(false); break;
			default: throw new ArgumentException("Unknown next step: " + next);
		}
		var accepted = await edit;
		await view.WhenIdleAsync();
		return JsonSerializer.Serialize(new { accepted, pending, closed, diagnostic = view.DiagnosticText });
	}

	[DevFlowAction("od.designer.reset-property", Description = "Reset a property of an element of the active extension-declared designer to its default")]
	public static async Task<string> ResetProperty(string id, string name)
	{
		var view = await RequireAsync();
		return Result(view, await view.ResetElementPropertyAsync(id, name));
	}

	[DevFlowAction("od.designer.suggestions", Description = "Open the drop-down of a Properties pad row that has suggestions, after typing the given text into it, and list what it shows; with pick, take that entry as a click does. Arguments: the row's property name, text to type (optional), entry to pick (optional)")]
	public static async Task<string> Suggestions(string propertyName, string text = "", string pick = "")
	{
		var view = await RequireAsync();
		var grid = (SD.Services.GetService(typeof(IPropertyPadHost)) as IPropertyPadHost)?.Grid;
		var row = grid?.Properties?.OfType<Xceed.Wpf.Toolkit.PropertyGrid.PropertyItem>().FirstOrDefault(p => string.Equals(p.PropertyName, propertyName, StringComparison.OrdinalIgnoreCase));
		if (row?.Editor is not SuggestionComboBox combo)
			return JsonSerializer.Serialize(new { success = false, error = row == null ? "No row '" + propertyName + "'." : "The row '" + propertyName + "' has no suggestions.", editor = row?.Editor?.GetType().Name });
		if (text.Length > 0) combo.SetCurrentValue(System.Windows.Controls.ComboBox.TextProperty, text);
		combo.IsDropDownOpen = true;
		await combo.Loading;
		var shown = combo.Items.OfType<string>().ToArray();
		var found = pick.Length > 0 && shown.Contains(pick);
		if (found) combo.SelectedItem = pick;
		else combo.SetCurrentValue(System.Windows.Controls.ComboBox.TextProperty, row.Value as string ?? "");
		// The pick is committed when the popup has closed, which is later than this property change.
		var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		combo.DropDownClosed += (_, _) => closed.TrySetResult();
		combo.IsDropDownOpen = false;
		await Task.WhenAny(closed.Task, Task.Delay(TimeSpan.FromSeconds(5)));
		await view.WhenIdleAsync();
		return JsonSerializer.Serialize(new { success = pick.Length == 0 || found, count = shown.Length, items = shown.Take(200), value = row.Value as string, diagnostic = view.DiagnosticText });
	}

	[DevFlowAction("od.designer.add", Description = "Add a control from the host's toolbox catalogue (by type name or item name) into the selected container, as a toolbox double-click would")]
	public static async Task<string> Add(string typeName)
	{
		var view = await RequireAsync();
		return Result(view, await view.AddByTypeAsync(typeName));
	}

	[DevFlowAction("od.designer.drop-at", Description = "Drop a toolbox item (by type name) at a point in design coordinates through the host's planned insertion, as a real drag-and-drop does")]
	public static async Task<string> DropAt(string typeName, double x, double y)
	{
		var view = await RequireAsync();
		return Result(view, await view.DropAtAsync(typeName, x, y));
	}

	[DevFlowAction("od.designer.paste-here", Description = "Paste the clipboard at a point in design coordinates, as the canvas context menu's Paste Here does at the right-clicked point")]
	public static async Task<string> PasteHere(double x, double y)
	{
		var view = await RequireAsync();
		return Result(view, await view.PasteHereAtAsync(x, y));
	}

	[DevFlowAction("od.designer.delete-selected", Description = "Delete the selected elements of the active extension-declared designer")]
	public static async Task<string> DeleteSelected()
	{
		var view = await RequireAsync();
		return Result(view, await view.DeleteSelectedAsync());
	}

	[DevFlowAction("od.designer.invoke-verb", Description = "Run one of the host's context-menu verbs for the selected element, by its text (access-key markers ignored)")]
	public static async Task<string> InvokeVerb(string text)
	{
		var view = await RequireAsync();
		return Result(view, await view.InvokeVerbByTextAsync(text));
	}

	[DevFlowAction("od.designer.set-theme", Description = "Switch the active extension-declared designer's preview theme to one the host reported, as the toolbar theme combo would")]
	public static async Task<string> SetTheme(string theme)
	{
		var view = await RequireAsync();
		return Result(view, await view.RequestThemeAsync(theme));
	}

	[DevFlowAction("od.designer.restart-host", Description = "Replace the host process serving the active extension-declared designer, as a crash would, and report the recovered document")]
	public static async Task<string> RestartHost()
	{
		var view = await RequireAsync();
		return Result(view, await view.RestartHostAsync());
	}

	static string Result(ContributedDesignerViewContent view, bool accepted)
		=> JsonSerializer.Serialize(new {
			accepted,
			version = view.Version,
			status = view.Status,
			diagnostic = view.DiagnosticText,
			selectedIds = view.SelectedIds,
			hostProcessId = view.HostProcessId,
		});

	static async Task<ContributedDesignerViewContent> RequireAsync()
	{
		var view = ActiveView() ?? throw new InvalidOperationException("No extension-declared designer is open (or more than one is, and none is active).");
		// Bring the design tab to the front, as the gesture an action stands for needs: a save writes the text of the
		// window's active view, so an edit made behind the source tab would be lost.
		if (view.WorkbenchWindow is { } window && !ReferenceEquals(window.ActiveViewContent, view)) {
			window.SelectWindow();
			for (int i = 0; i < window.ViewContents.Count; i++)
				if (ReferenceEquals(window.ViewContents[i], view)) { window.SwitchView(i); break; }
		}
		// The document may still be loading, or an earlier edit be under way.
		await view.WhenIdleAsync();
		return view;
	}

	/// <summary>The active view when it is a contributed designer, otherwise the only one open; ambiguity answers null.</summary>
	static ContributedDesignerViewContent? ActiveView()
	{
		if (SD.Workbench.ActiveViewContent is ContributedDesignerViewContent active)
			return active;
		var open = SD.Workbench.ViewContentCollection.OfType<ContributedDesignerViewContent>().ToArray();
		return open.Length == 1 ? open[0] : null;
	}
}
