// DevFlow actions used by tests/OpenDevelop.IntegrationTests to drive the WinForms designer's
// runtime state (drag a toolbox item from the shared WpfToolbox onto the out-of-process design
// surface) without a native UI automation pipeline. See WpfDesignDevFlowActions.cs for the WPF
// equivalent.

using System;
using System.Collections.Generic;
using System.ComponentModel.Design;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Designer.Shell;
using ICSharpCode.SharpDevelop.Workbench;
using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.FormsDesigner.Services;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;
using Xceed.Wpf.Toolkit.PropertyGrid;
using OpenDevelop.Extensibility;

namespace ICSharpCode.FormsDesigner.DevFlow
{
	[DevFlowUIThread]
	public static class FormsDesignerDevFlowActions
	{
		/// <summary>
		/// Finds the active file's WinForms designer view among its
		/// <see cref="IWorkbenchWindow.ViewContents"/> and makes it the active tab - mirrors
		/// WpfDesignDevFlowActions.FindWpfViewContent, since FormsDesignerViewContent is likewise a
		/// secondary view alongside the primary code editor and only mounts its DesignSurface into
		/// the live visual tree once actually switched to.
		/// </summary>
		static FormsDesignerViewContent FindFormsDesignerViewContent()
		{
			var window = SD.Workbench.ActiveWorkbenchWindow;
			if (window == null)
				return null;

			for (int i = 0; i < window.ViewContents.Count; i++) {
				if (window.ViewContents[i] is FormsDesignerViewContent formsView) {
					// Only switch if it isn't already the active view - repeatedly calling
					// SwitchView on an already-active view is not a pure no-op: it re-hosts the
					// ToolsPad's content (since ActiveViewContentChanged fires again), which resets
					// the shared WPF toolbox ListBox's scroll offset back to the top. Callers that
					// poll this (e.g. od.forms-designer.status in a drop-detection retry loop) would
					// otherwise silently scroll the toolbox out from under an in-flight drag.
					if (window.ActiveViewContent != formsView)
						window.SwitchView(i);
					return formsView;
				}
			}

			return null;
		}

		/// <summary>
		/// A toolbox drop onto a container control (e.g. a Panel) parents the new control under
		/// THAT container, not directly under the root Form - real WinForms designers nest
		/// controls this way too. The child process reports the whole component tree (see
		/// DesignerSessionState.Components), so parent-side enumeration is not needed anymore.
		/// </summary>

		[DevFlowAction("od.forms-designer.surface-geometry", Description = "Report the WinForms design surface geometry (rendered form bounds, selection outline bounds, resize-handle position, selected element bounds) in screen coordinates - the smoke probe for the resize-drag invariant that selection and handle always track the rendered form")]
		public static string GetSurfaceGeometry()
		{
			var viewContent = FindFormsDesignerViewContent();
			if (viewContent?.RemoteSurfaceGeometry is not { } g)
				return JsonSerializer.Serialize(new { available = false });
			return JsonSerializer.Serialize(DesignerSurfaceGeometryProbe.ToJson(g));
		}

		[DevFlowAction("od.forms-designer.view", Description = "Set the design surface view: \"fit\", or an absolute zoom (1 = 100%) snapped to the toolbar's presets - mirrors od.winui-designer.view")]
		public static string SetView(string value)
		{
			if (FindFormsDesignerViewContent()?.RemoteDesignSurface is not RemoteFormsDesignerControl surface)
				return Failure("The out-of-process WinForms designer is not loaded");
			return JsonSerializer.Serialize(new { success = true, zoom = surface.SetZoom(value) });
		}

		[DevFlowAction("od.forms-designer.scroll-to", Description = "Scroll the WinForms design canvas like its scrollbars do (offsets in DIPs, clamped; 'max' scrolls to the end) and report the scroll status - for a gesture whose target is below or right of a short design pane; zoom is unchanged")]
		public static string ScrollTo(string horizontal = "max", string vertical = "max")
		{
			if (FindFormsDesignerViewContent()?.RemoteDesignSurface is not RemoteFormsDesignerControl surface)
				return Failure("The out-of-process WinForms designer is not loaded");
			static double Offset(string value, double max)
				=> value == "max" ? max : double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
			surface.ScrollTo(Offset(horizontal, surface.ScrollStatus.ScrollableWidth), Offset(vertical, surface.ScrollStatus.ScrollableHeight));
			var status = surface.ScrollStatus;
			return JsonSerializer.Serialize(new { success = true, status.ScrollableWidth, status.ScrollableHeight, status.HorizontalOffset, status.VerticalOffset });
		}

		[DevFlowAction("od.forms-designer.item-editor-status", Description = "Inspect the inline item editor's selection, visibility, focus and text without changing the designer")]
		public static string GetItemEditorStatus()
		{
			var viewContent = FindFormsDesignerViewContent();
			return JsonSerializer.Serialize((viewContent?.RemoteDesignSurface as RemoteFormsDesignerControl)?.ItemEditorStatus);
		}

		[DevFlowAction("od.forms-designer.child-log", Description = "Return what the design host of the active WinForms designer wrote to its error stream; its own trace lines are there when OPENDEVELOP_DESIGNER_TRACE=1 was set for the IDE")]
		public static string GetChildLog()
			=> JsonSerializer.Serialize(new { childLog = FindFormsDesignerViewContent()?.ChildLog ?? "" });

		[DevFlowAction("od.forms-designer.component-tray-status", Description = "Inspect the names currently rendered in the WinForms component tray")]
		public static string GetComponentTrayStatus()
		{
			var viewContent = FindFormsDesignerViewContent();
			return JsonSerializer.Serialize((viewContent?.RemoteDesignSurface as RemoteFormsDesignerControl)?.ComponentTrayStatus);
		}

		[DevFlowAction("od.forms-designer.item-insertion-popup-status", Description = "Report the screen bounds of the real item-type buttons opened from a ToolStrip or StatusStrip insertion node, for pointer-driven integration tests")]
		public static string GetItemInsertionPopupStatus()
		{
			return JsonSerializer.Serialize(FindFormsDesignerViewContent()?.ItemInsertionPopupStatus ?? new { open = false, items = Array.Empty<object>() });
		}

		[DevFlowAction("od.forms-designer.item-editor-input", Description = "Replace text in the already focused inline editor and route Enter or Escape through its actual key handler; fails unless pointer input opened and focused the editor")]
		public static async System.Threading.Tasks.Task<string> InputItemEditor(string text, bool cancel = false)
		{
			var view = FindFormsDesignerViewContent();
			if (view?.RemoteDesignSurface is not RemoteFormsDesignerControl surface
				|| System.Windows.Input.Keyboard.FocusedElement is not System.Windows.Controls.TextBox editor
				|| !surface.IsKeyboardFocusWithin)
				return JsonSerializer.Serialize(new { success = false });
			editor.SelectAll();
			editor.SelectedText = text;
			editor.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
				PresentationSource.FromVisual(editor), Environment.TickCount,
				cancel ? System.Windows.Input.Key.Escape : System.Windows.Input.Key.Enter) {
				RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent
			});
			await view.WhenRemoteIdleAsync();
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.forms-designer.popup-type-here-status", Description = "Report popup Type Here cells' actual screen bounds and focus state, for pointer-driven MenuStrip and ContextMenuStrip integration tests")]
		public static string GetPopupTypeHereStatus()
		{
			return JsonSerializer.Serialize((FindFormsDesignerViewContent()?.RemoteDesignSurface as RemoteFormsDesignerControl)?.PopupTypeHereStatus ?? new { items = Array.Empty<object>() });
		}

		[DevFlowAction("od.forms-designer.popup-type-here-input", Description = "Replace text in the pointer-focused popup Type Here editor and route Enter or Escape through that editor's actual key handler")]
		public static async System.Threading.Tasks.Task<string> InputPopupTypeHere(string text, bool cancel = false)
		{
			var view = FindFormsDesignerViewContent();
			var success = (view?.RemoteDesignSurface as RemoteFormsDesignerControl)?.InputPopupTypeHere(text, cancel) == true;
			if (success) await view.WhenRemoteIdleAsync();
			return JsonSerializer.Serialize(new { success });
		}

		[DevFlowAction("od.forms-designer.toolbox.filter", Description = "Filter the active WinForms Toolbox by control or category name")]
		public static string FilterToolbox(string text)
		{
			_ = SharedToolboxAccess.ToolboxControl;
			SharedToolbox.Instance.Filter(text);
			return DesignerDevFlowResults.ToolboxFilter(true, SharedToolbox.Instance.FilterText, SharedToolbox.Instance.VisibleItemCount);
		}

		[DevFlowAction("od.forms-designer.outline-status", Description = "Inspect the WinForms designer's Document Outline pad: whether the shared outline control is mounted and visible, and the element tree it currently shows")]
		public static string GetOutlineStatus()
		{
			var viewContent = FindFormsDesignerViewContent();
			if (viewContent == null)
				return JsonSerializer.Serialize(new { present = false, visible = false });

			var outline = viewContent.OutlineContent as ICSharpCode.SharpDevelop.Widgets.DocumentOutlineControl;
			if (outline == null)
				return JsonSerializer.Serialize(new { present = false, visible = false });

			var snapshot = outline.Snapshot();
			var root = snapshot.Nodes.FirstOrDefault();
			return JsonSerializer.Serialize(new {
				present = true,
				visible = outline.IsVisible,
				root = root == null ? null : root.Name,
				rootType = root?.Type,
				nodes = snapshot.Nodes.Select(node => new { name = node.Name, type = node.Type }).ToArray()
			});
		}

		[DevFlowAction("od.forms-designer.outline-select", Description = "Select a control in the WinForms designer's Document Outline (routes through the same selection path as a surface click) and report the resulting selection")]
		public static string OutlineSelect(string name)
		{
			var viewContent = FindFormsDesignerViewContent();
			if (viewContent == null)
				return JsonSerializer.Serialize(new { success = false, error = "no designer view" });
			var outline = viewContent.OutlineContent as ICSharpCode.SharpDevelop.Widgets.DocumentOutlineControl;
			if (outline == null)
				return JsonSerializer.Serialize(new { success = false, error = "no outline control" });
			// The native WinForms outline realizes its root node lazily.  Selecting only the
			// unrealized node leaves the surface unchanged; drive the same component-selection
			// path first, then synchronize the outline node.
			viewContent.SelectRemoteComponents(name);
			outline.SelectNodeById(name);
			// Like od.forms-designer.select: a selection that does not change (or a pad refresh still queued
			// behind a reload) must not leave the Properties pad empty for the caller's next step.
			viewContent.RefreshRemotePropertyPad();
			return JsonSerializer.Serialize(new {
				success = true,
				selected = viewContent.RemoteDesignerSelectedComponent
			});
		}

		[DevFlowAction("od.forms-designer.status", Description = "Inspect the active WinForms designer view: whether the out-of-process DesignSurface loaded and the set of named controls on the root component")]
		public static string GetDesignerStatus()
		{
			var viewContent = FindFormsDesignerViewContent();
			if (viewContent == null)
				return JsonSerializer.Serialize(new { designerLoaded = false });

			if (!viewContent.IsRemoteDesignerLoaded)
				return JsonSerializer.Serialize(new { designerLoaded = false });

			var state = viewContent.RemoteDesignerState;
			return JsonSerializer.Serialize(new {
				designerLoaded = true,
				outOfProcess = true,
				backend = viewContent.BackendName,
				// Why the last canvas click picked what it did (the shared canvas's own diagnostic).
				lastPick = (viewContent.RemoteDesignSurface as RemoteFormsDesignerControl)?.LastPickDiagnostic,
				selectedComponent = (viewContent.RemoteDesignSurface as RemoteFormsDesignerControl)?.SelectedComponentName,
				selectedIsLocked = viewContent.RemoteDesignSurface is RemoteFormsDesignerControl surface && surface.IsLocked(surface.SelectedComponentName),
				// What the designer says below the form, for example why the controls of its base form are missing.
				message = viewContent.RemoteDesignSurface is RemoteFormsDesignerControl { ShowStatusBar: true } speaking ? speaking.StatusText : "",
				usesCodeDomLoader = false,
				loaderType = "ICSharpCode.FormsDesigner.Host.SnapshotRoslynDesignerLoader",
				hostProcessId = viewContent.RemoteDesignerProcessId,
				rootComponentType = state.RootType,
				canUndo = viewContent.EnableUndo,
				canRedo = viewContent.EnableRedo,
				toolboxSearchHosted = (SD.Services.GetService(typeof(IToolsPadHost)) as IToolsPadHost)?.HasToolboxSearch == true,
				controlNames = state.Components.Select(component => component.Name).ToArray()
			});
		}

		[DevFlowAction("od.forms-designer.query-control-screen-bounds", Description = "Get a named control's on-screen bounds within the active out-of-process WinForms design surface, translated to WPF screen coordinates by the child host - used to drive a synthetic mouse drag (press/drag-move/release via cliclick) onto it, mirroring od.wpf-designer.query-element-screen-bounds for the WPF Design canvas")]
		public static string QueryControlScreenBounds(string controlName)
		{
			var viewContent = FindFormsDesignerViewContent();
			if (viewContent == null)
				return JsonSerializer.Serialize(new { success = false, error = "WinForms designer is not loaded" });

			if (!viewContent.IsRemoteDesignerLoaded)
				return JsonSerializer.Serialize(new { success = false, error = "WinForms designer is not loaded" });

			if (!viewContent.TryGetRemoteComponentScreenBounds(controlName, out var bounds))
				return JsonSerializer.Serialize(new { success = false, error = "Control not found: " + controlName });
			return JsonSerializer.Serialize(DesignerSurfaceGeometryProbe.ScreenBoundsToJson(bounds));
		}

		[DevFlowAction("od.forms-designer.routed-command", Description = "Run cut/copy/paste/delete/selectall/undo/redo/help on the design surface through the WPF routed command, exactly as the menu item and the keyboard shortcut do - which is what exercises the surface's CommandBinding rather than calling IClipboardHandler/IUndoHandler directly. Reports whether the command was enabled; a keystroke cannot be used for this under OD_TEST_MODE, where the window does not take focus and the key goes to another window")]
		public static async System.Threading.Tasks.Task<string> RoutedCommand(string commandName)
		{
			var viewContent = FindFormsDesignerViewContent();
			if (viewContent?.IsRemoteDesignerLoaded != true)
				return JsonSerializer.Serialize(new { success = false, error = "The out-of-process WinForms designer is not loaded" });
			var command = commandName?.ToLowerInvariant() switch {
				"cut" => System.Windows.Input.ApplicationCommands.Cut,
				"copy" => System.Windows.Input.ApplicationCommands.Copy,
				"paste" => System.Windows.Input.ApplicationCommands.Paste,
				"delete" => System.Windows.Input.ApplicationCommands.Delete,
				"selectall" => System.Windows.Input.ApplicationCommands.SelectAll,
				"undo" => System.Windows.Input.ApplicationCommands.Undo,
				"redo" => System.Windows.Input.ApplicationCommands.Redo,
				"help" => System.Windows.Input.ApplicationCommands.Help,
				_ => null
			};
			if (command == null)
				return JsonSerializer.Serialize(new { success = false, error = "Unknown routed command: " + commandName });
			try {
				var target = viewContent.RemoteDesignSurface;
				var canExecute = command.CanExecute(null, target);
				if (canExecute)
					command.Execute(null, target);
				await viewContent.WhenRemoteIdleAsync();
				return JsonSerializer.Serialize(new { success = true, canExecute, executed = canExecute });
			} catch (Exception exception) {
				return JsonSerializer.Serialize(new { success = false, error = exception.Message });
			}
		}

		[DevFlowAction("od.forms-designer.describe-context-menu", Description = "Build the designer right-click menu for a component and report its item labels and enabled state WITHOUT opening it (pass tray=true for the component tray's own two menus) - the only way to assert the menu's content, since a WPF ContextMenu is its own top-level window and appears in neither a screenshot nor the ui/tree")]
		public static async System.Threading.Tasks.Task<string> DescribeContextMenu(string componentName, bool tray = false)
		{
			var viewContent = FindFormsDesignerViewContent();
			if (viewContent?.IsRemoteDesignerLoaded != true)
				return JsonSerializer.Serialize(new { success = false, error = "The out-of-process WinForms designer is not loaded" });
			try {
				var labels = await viewContent.DescribeContextMenuAsync(componentName, tray);
				return JsonSerializer.Serialize(new { success = true, items = labels });
			} catch (Exception exception) {
				return JsonSerializer.Serialize(new { success = false, error = exception.Message });
			}
		}

		[DevFlowAction("od.forms-designer.query-tab-header-screen-bounds", Description = "Get one tab HEADER's on-screen bounds (real TabControl.GetTabRect, translated by the same path as query-control-screen-bounds) so a synthetic click can be aimed at a tab strip precisely - a header is not a component, and a TabControl's own rect is a useless target because its pages cover nearly all of it")]
		public static string QueryTabHeaderScreenBounds(string tabControlName, int tabIndex)
		{
			var viewContent = FindFormsDesignerViewContent();
			if (viewContent?.IsRemoteDesignerLoaded != true)
				return JsonSerializer.Serialize(new { success = false, error = "The out-of-process WinForms designer is not loaded" });

			if (!viewContent.TryGetRemoteTabHeaderScreenBounds(tabControlName, tabIndex, out var bounds))
				return JsonSerializer.Serialize(new {
					success = false,
					error = "No tab header " + tabIndex + " on " + tabControlName + " (not a TabControl, or the index is out of range)"
				});
			return JsonSerializer.Serialize(DesignerSurfaceGeometryProbe.ScreenBoundsToJson(bounds));
		}

		[DevFlowAction("od.forms-designer.set-property", Description = "Set a component property in the active out-of-process WinForms designer and refresh its rendered frame")]
		public static async System.Threading.Tasks.Task<string> SetProperty(string componentName, string propertyName, string value)
		{
			var viewContent = FindFormsDesignerViewContent();
			if (viewContent?.IsRemoteDesignerLoaded != true)
				return JsonSerializer.Serialize(new { success = false, error = "The out-of-process WinForms designer is not loaded" });
			try {
				var outcome = await viewContent.SetRemotePropertyAsync(componentName, propertyName, value);
				return outcome.Accepted
					? JsonSerializer.Serialize(new { success = true })
					: Failure(outcome.Error ?? "The WinForms designer rejected the property edit.");
			} catch (Exception exception) {
				return JsonSerializer.Serialize(new { success = false, error = exception.Message });
			}
		}

		[DevFlowAction("od.forms-designer.set-event", Description = "Bind a component event in the out-of-process WinForms designer and generate a missing handler")]
		public static async System.Threading.Tasks.Task<string> SetEvent(string componentName, string eventName, string handlerName)
		{
			return await InvokeRemoteAsync(view => view.SetRemoteEventAsync(componentName, eventName, handlerName));
		}

		[DevFlowAction("od.forms-designer.add-control", Description = "Create a standard control in the active out-of-process WinForms designer and generate its designer source")]
		public static async System.Threading.Tasks.Task<string> AddControl(string parentName, string controlType, string componentName, int x, int y)
		{
			var viewContent = FindFormsDesignerViewContent();
			if (viewContent?.IsRemoteDesignerLoaded != true)
				return JsonSerializer.Serialize(new { success = false, error = "The out-of-process WinForms designer is not loaded" });
			try {
				await viewContent.AddRemoteControlAsync(parentName, controlType, componentName, x, y);
				return JsonSerializer.Serialize(new { success = true });
			} catch (Exception exception) {
				// A host-side failure arrives wrapped ("Exception has been thrown by the target of an
				// invocation."); the detail is what says which call failed.
				return JsonSerializer.Serialize(new { success = false, error = exception.Message, detail = exception.ToString() });
			}
		}

		[DevFlowAction("od.forms-designer.set-bounds", Description = "Move and resize a control in the active out-of-process WinForms designer")]
		public static async System.Threading.Tasks.Task<string> SetBounds(string componentName, int x, int y, int width, int height)
		{
			return await InvokeRemoteAsync(view => view.SetRemoteBoundsAsync(componentName, x, y, width, height));
		}

		[DevFlowAction("od.forms-designer.set-bounds-then", Description = "Move and resize a control and, before the design host has answered, do what the user could do next: undo, save or close")]
		public static async System.Threading.Tasks.Task<string> SetBoundsThen(string componentName, int x, int y, int width, int height, string next)
		{
			var viewContent = FindFormsDesignerViewContent();
			if (viewContent?.IsRemoteDesignerLoaded != true)
				return Failure("The out-of-process WinForms designer is not loaded");
			var window = viewContent.WorkbenchWindow;
			var edit = viewContent.SetRemoteBoundsAsync(componentName, x, y, width, height);
			var pending = ((ICSharpCode.SharpDevelop.Workbench.IPendingEdits)viewContent).HasPendingEdits;
			bool? closed = null;
			switch (next) {
				case "undo": viewContent.Undo(); break;
				case "save": ICSharpCode.SharpDevelop.Commands.SaveAllFiles.SaveAll(); break;
				case "close": closed = window.CloseWindow(false); break;
				default: return Failure("Unknown next step: " + next);
			}
			try {
				await edit;
			} catch (Exception exception) {
				return Failure(exception.Message);
			}
			await viewContent.WhenRemoteIdleAsync();
			return JsonSerializer.Serialize(new { success = true, pending, closed });
		}

		[DevFlowAction("od.forms-designer.delete-component", Description = "Delete a component in the active out-of-process WinForms designer")]
		public static async System.Threading.Tasks.Task<string> DeleteComponent(string componentName)
		{
			return await InvokeRemoteAsync(view => view.DeleteRemoteComponentAsync(componentName));
		}

		static string Failure(string error) => JsonSerializer.Serialize(new { success = false, error });

		static FormsDesignerViewContent LoadedViewOr()
		{
			return FindFormsDesignerViewContent();
		}

		[DevFlowAction("od.forms-designer.select", Description = "Select a named component in the active out-of-process WinForms designer (routes through the Document Outline selection path, mirroring od.winui-designer.select)")]
		public static async System.Threading.Tasks.Task<string> Select(string componentName)
		{
			var viewContent = FindFormsDesignerViewContent();
			if (viewContent == null)
				return Failure("no designer view");
			var outline = viewContent.OutlineContent as ICSharpCode.SharpDevelop.Widgets.DocumentOutlineControl;
			if (outline == null)
				return Failure("no outline control");
			viewContent.SelectRemoteComponents(componentName);
			outline.SelectNodeById(componentName);
			await viewContent.WhenRemoteIdleAsync();
			viewContent.RefreshRemotePropertyPad();
			return JsonSerializer.Serialize(new {
				success = true,
				selectedName = viewContent.RemoteDesignerSelectedComponent
			});
		}

		[DevFlowAction("od.forms-designer.multi-select", Description = "Set the design-surface selection to the named components (first is primary), for align/distribute/match-size operations - mirrors od.winui-designer.multi-select")]
		public static async System.Threading.Tasks.Task<string> MultiSelect(string names)
		{
			var viewContent = LoadedViewOr();
			if (viewContent == null)
				return Failure("The out-of-process WinForms designer is not loaded");
			var list = names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				.Distinct(StringComparer.Ordinal)
				.ToArray();
			viewContent.SelectRemoteComponents(list);
			await viewContent.WhenRemoteIdleAsync();
			return DesignerDevFlowResults.Selection(true, viewContent.RemoteSelectedComponentNames);
		}

		[DevFlowAction("od.forms-designer.undo", Description = "Undo the last WinForms designer edit - mirrors od.winui-designer.undo")]
		public static async System.Threading.Tasks.Task<string> Undo()
		{
			return await HistoryAsync("Undo", view => view.TryUndoAsync());
		}

		[DevFlowAction("od.forms-designer.redo", Description = "Redo the last undone WinForms designer edit - mirrors od.winui-designer.redo")]
		public static async System.Threading.Tasks.Task<string> Redo()
		{
			return await HistoryAsync("Redo", view => view.TryRedoAsync());
		}

		static async System.Threading.Tasks.Task<string> HistoryAsync(string name, Func<FormsDesignerViewContent, System.Threading.Tasks.Task<bool>> operation)
		{
			var viewContent = LoadedViewOr();
			if (viewContent == null)
				return Failure("The out-of-process WinForms designer is not loaded");
			// LoadedViewOr switches to the designer tab when another one is active (saving the form
			// leaves the source tab active), which starts a reload; the command is disabled until it has
			// finished. Say so, rather than report a history step that never happened: the caller retries.
			bool done;
			try {
				done = await operation(viewContent);
			} catch (Exception exception) {
				return Failure(exception.Message);
			}
			if (!done)
				return JsonSerializer.Serialize(new {
					success = false,
					error = name + " did not run: loaded=" + viewContent.IsRemoteDesignerLoaded
						+ ", canUndo=" + viewContent.EnableUndo + ", canRedo=" + viewContent.EnableRedo,
					loaded = viewContent.IsRemoteDesignerLoaded
				});
			var after = viewContent.RemoteDesignerState;
			return JsonSerializer.Serialize(new {
				success = true,
				canUndo = viewContent.EnableUndo,
				canRedo = viewContent.EnableRedo,
				controlNames = after?.Components.Select(component => component.Name).ToArray()
			});
		}

		[DevFlowAction("od.forms-designer.delete", Description = "Delete the currently selected components in the active out-of-process WinForms designer - mirrors od.winui-designer.delete")]
		public static async System.Threading.Tasks.Task<string> Delete()
		{
			var viewContent = LoadedViewOr();
			if (viewContent == null)
				return Failure("The out-of-process WinForms designer is not loaded");
			try {
				var sequence = viewContent.RemotePropertyEditSequence;
				viewContent.Delete();
				var outcome = await viewContent.WaitForRemotePropertyEditsAsync(sequence);
				if (!outcome.Accepted)
					return Failure(outcome.Error);
				return JsonSerializer.Serialize(new { success = true, controlNames = viewContent.RemoteDesignerState?.Components.Select(component => component.Name).ToArray() });
			} catch (Exception exception) {
				return Failure(exception.Message);
			}
		}

		static CommandID AlignCommand(string mode) => mode switch {
			"left" => StandardCommands.AlignLeft,
			"center" or "vertical-centers" => StandardCommands.AlignVerticalCenters,
			"right" => StandardCommands.AlignRight,
			"top" => StandardCommands.AlignTop,
			"middle" or "horizontal-centers" => StandardCommands.AlignHorizontalCenters,
			"bottom" => StandardCommands.AlignBottom,
			_ => null
		};

		[DevFlowAction("od.forms-designer.align", Description = "Align the selected components against the primary selection: left/center/right (horizontal) or top/middle/bottom (vertical), routed through the real layout commands - mirrors od.winui-designer.align")]
		public static async System.Threading.Tasks.Task<string> Align(string mode)
		{
			var command = AlignCommand(mode);
			if (command == null)
				return Failure("Expected left/center/right/top/middle/bottom, got: " + mode);
			return await RunLayoutAsync(command, mode);
		}

		[DevFlowAction("od.forms-designer.distribute", Description = "Distribute the selected components evenly across their bounding box: horizontal or vertical - mirrors od.winui-designer.distribute")]
		public static async System.Threading.Tasks.Task<string> Distribute(string axis)
		{
			var command = axis == "horizontal" ? StandardCommands.HorizSpaceMakeEqual
				: axis == "vertical" ? StandardCommands.VertSpaceMakeEqual
				: null;
			if (command == null)
				return Failure("Expected horizontal or vertical, got: " + axis);
			return await RunLayoutAsync(command, axis);
		}

		[DevFlowAction("od.forms-designer.match-size", Description = "Match the selected components' size to the primary selection: width/height/both - mirrors od.winui-designer.match-size")]
		public static async System.Threading.Tasks.Task<string> MatchSize(string mode)
		{
			var command = mode switch {
				"width" => StandardCommands.SizeToControlWidth,
				"height" => StandardCommands.SizeToControlHeight,
				"both" => StandardCommands.SizeToControl,
				_ => null
			};
			if (command == null)
				return Failure("Expected width/height/both, got: " + mode);
			return await RunLayoutAsync(command, mode);
		}

		static async System.Threading.Tasks.Task<string> RunLayoutAsync(CommandID command, string mode)
		{
			var viewContent = LoadedViewOr();
			if (viewContent == null)
				return Failure("The out-of-process WinForms designer is not loaded");
			var before = viewContent.RemoteSelectedComponentNames;
			var applied = await viewContent.TryExecuteRemoteLayoutAsync(command);
			return JsonSerializer.Serialize(new {
				success = applied,
				mode,
				selectedBefore = before,
				selectedAfter = viewContent.RemoteSelectedComponentNames,
				controlNames = viewContent.RemoteDesignerState?.Components.Select(component => component.Name).ToArray()
			});
		}

		[DevFlowAction("od.forms-designer.nudge", Description = "Nudge the selected components by dx,dy design units - mirrors od.winui-designer.nudge")]
		public static async System.Threading.Tasks.Task<string> Nudge(double dx, double dy)
		{
			var viewContent = LoadedViewOr();
			if (viewContent == null)
				return Failure("The out-of-process WinForms designer is not loaded");
			var moved = await viewContent.TryNudgeRemoteSelectionAsync((int)dx, (int)dy);
			return JsonSerializer.Serialize(new {
				success = moved,
				dx = (int)dx,
				dy = (int)dy,
				selectedAfter = viewContent.RemoteSelectedComponentNames
			});
		}

		[DevFlowAction("od.forms-designer.toolbox.query-item-bounds", Description = "Get the real on-screen bounds of a Toolbox row in the shared toolbox (the merged Base SharedToolbox, whose \"winforms\" scope the WpfToolbox facade seeds), for driving a synthetic mouse drag - mirrors od.winui-designer.toolbox.query-item-bounds")]
		public static string QueryToolboxItemBounds(string typeName)
		{
			if (FindFormsDesignerViewContent()?.IsRemoteDesignerLoaded != true)
				return Failure("The out-of-process WinForms designer is not loaded");
			// The merged engine is Base's SharedToolbox (referenced directly); only its
			// "winforms" scope needs seeding, which SharedToolboxAccess does (touching
			// WpfDesign.AddIn's WpfToolbox facade via reflection, since a pure WinForms session
			// never loads that assembly - no compile-time reference to it either way).
			if (!(SharedToolboxAccess.ToolboxControl is System.Windows.Controls.ListBox list))
				return Failure("Shared toolbox is not available");
			var item = SharedToolbox.Instance.FindItem("winforms", typeName) ?? SharedToolbox.Instance.FindVisibleItem(typeName);
			if (item == null)
				return Failure("Toolbox item not found: " + typeName);

			list.SelectedItem = item;
			list.ScrollIntoView(item);
			list.UpdateLayout();

			if (list.ItemContainerGenerator.ContainerFromItem(item) is not FrameworkElement container)
				return Failure("Toolbox row has no realized container: " + typeName);
			container.BringIntoView();
			list.UpdateLayout();

			var origin = container.PointToScreen(new Point(0, 0));
			return JsonSerializer.Serialize(new {
				success = true,
				name = typeName,
				x = origin.X,
				y = origin.Y,
				width = container.ActualWidth,
				height = container.ActualHeight,
				centerX = origin.X + container.ActualWidth / 2,
				centerY = origin.Y + container.ActualHeight / 2
			});
		}

		static PropertyGrid PropertyPadGrid =>
			(SD.Services.GetService(typeof(IPropertyPadHost)) as IPropertyPadHost)?.Grid;

		[DevFlowAction("od.forms-designer.properties-pad.edit", Description = "Edit a property through the real shared Properties pad PropertyItem; does not access the remote designer's property list directly - mirrors od.winui-designer.properties-pad.edit")]
		public static async System.Threading.Tasks.Task<string> EditPropertyThroughPropertiesPad(string propertyName, string value)
		{
			var viewContent = FindFormsDesignerViewContent();
			if (viewContent?.IsRemoteDesignerLoaded != true)
				return Failure("The out-of-process WinForms designer is not loaded");
			var grid = PropertyPadGrid;
			if (grid == null)
				return Failure("Properties pad is not available");
			if (grid.SelectedObject == null)
				return JsonSerializer.Serialize(new {
					success = false,
					error = "Properties pad has no selected WinForms design item",
					selectedType = grid.SelectedObject?.GetType().FullName
				});

			var item = grid.Properties?.OfType<PropertyItem>()
				.FirstOrDefault(candidate => candidate.PropertyName == propertyName);
			if (item == null)
				return JsonSerializer.Serialize(new {
					success = false,
					error = "Properties pad property not found: " + propertyName,
					propertyNames = grid.Properties?.OfType<PropertyItem>().Select(p => p.PropertyName).ToArray()
				});
			if (item.PropertyDescriptor?.IsReadOnly == true)
				return Failure("Properties pad property is read-only: " + propertyName);

			var before = item.Value?.ToString();
			var sequence = viewContent.RemotePropertyEditSequence;
			try {
				item.Value = value;
			} catch (Exception exception) {
				return Failure(exception.Message);
			}
			// The descriptor definition's binding to the selected object carries
			// ValidatesOnExceptions. Its error is not copied to PropertyItem's forwarding binding.
			var bindingError = DesignerSurfaceGeometryProbe.ValueBindingError(item, PropertyItem.ValueProperty);
			var outcome = await viewContent.WaitForRemotePropertyEditsAsync(sequence);
			return JsonSerializer.Serialize(new {
				success = bindingError == null && outcome is { Accepted: true },
				error = bindingError ?? (outcome is { Accepted: true } ? null : outcome?.Error ?? "Properties pad did not submit an edit."),
				selectedName = viewContent.RemoteDesignerSelectedComponent,
				propertyName = item.PropertyName,
				before,
				after = item.Value?.ToString()
			});
		}

		/// <summary>Runs <paramref name="use"/> on the editor a row really renders. The grid makes editors only for rows in view, so the
		/// property is filtered for meanwhile.</summary>
		static async System.Threading.Tasks.Task<string> WithRowEditorAsync<T>(string propertyName, Func<T, FormsDesignerViewContent, System.Threading.Tasks.Task<string>> use) where T : FrameworkElement
		{
			var viewContent = FindFormsDesignerViewContent();
			if (viewContent?.IsRemoteDesignerLoaded != true)
				return Failure("The out-of-process WinForms designer is not loaded");
			if (PropertyPadGrid is not { SelectedObject: not null } grid)
				return Failure("Properties pad has no selected WinForms design item");
			var filter = grid.Filter;
			grid.Filter = propertyName;
			try {
				PropertyItem item = null;
				for (var attempt = 0; attempt < 40 && item?.Editor == null; attempt++) {
					await System.Threading.Tasks.Task.Delay(50);
					item = grid.Properties?.OfType<PropertyItem>().FirstOrDefault(candidate => candidate.PropertyName == propertyName);
				}
				return item?.Editor is T editor ? await use(editor, viewContent)
					: Failure($"Properties pad did not render a {typeof(T).Name}: {propertyName}, {item?.Editor?.GetType().Name ?? "no editor"}");
			} finally {
				grid.Filter = filter;
			}
		}

		static bool Unfold(System.Windows.Controls.Primitives.ToggleButton toggle)
		{
			if (toggle.IsChecked == true) return true;
			toggle.IsChecked = true;
			toggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
			return false;
		}

		[DevFlowAction("od.forms-designer.properties-pad.edit-boxes", Description = "In the boxes of a Padding row type <values> (four, '|'-separated: left|top|right|bottom), then commit them as leaving the row does; without values only reports the boxes")]
		public static System.Threading.Tasks.Task<string> EditBoxesThroughPropertiesPad(string propertyName, string values = "")
			=> WithRowEditorAsync<BoxValueEditor>(propertyName, async (editor, viewContent) => {
				var before = editor.Boxes.Select(box => box.Text).ToArray();
				var typed = values.Split('|');
				string error = null;
				if (typed.Length == editor.Boxes.Count) {
					var sequence = viewContent.RemotePropertyEditSequence;
					for (var i = 0; i < typed.Length; i++)
						editor.Boxes[i].Text = typed[i];
					editor.Commit();
					error = await EditErrorAsync(viewContent, sequence);
				}
				return JsonSerializer.Serialize(new { success = error == null, error, before, after = editor.Boxes.Select(box => box.Text).ToArray() });
			});

		/// <summary>Null when an edit was sent since <paramref name="sequence"/> and the host took it.</summary>
		static async System.Threading.Tasks.Task<string> EditErrorAsync(FormsDesignerViewContent viewContent, long sequence)
		{
			if (viewContent.RemotePropertyEditSequence == sequence) return "No edit was sent";
			var outcome = await viewContent.WaitForRemotePropertyEditsAsync(sequence);
			return outcome is { Accepted: true } ? null : outcome?.Error ?? "The edit was refused";
		}

		sealed record FontRow(string family, string size, string styles);

		static TextBlock TextBlockIn(DependencyObject parent)
		{
			for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++) {
				var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
				if ((child as TextBlock ?? TextBlockIn(child)) is { } found) return found;
			}
			return null;
		}

		[DevFlowAction("od.forms-designer.properties-pad.edit-font", Description = "Unfold a Font row and set one <part> (family, size with its unit, or a style: Bold, Italic, Underline, Strikeout) to <value> (a style: True/False) as the user does; without a part only reports the row and the families it lists, after scrolling the list to the family <value> when given. With <wait> False it returns when the edit is sent, not when the host has answered, as a quick user goes on")]
		public static System.Threading.Tasks.Task<string> EditFontThroughPropertiesPad(string propertyName, string part = "", string value = "", string wait = "True")
			=> WithRowEditorAsync<FontValueEditor>(propertyName, async (editor, viewContent) => {
				var wasUnfolded = Unfold(editor.Toggle);
				await System.Threading.Tasks.Task.Delay(100);
				// The answer to the last edit replaces the rows. What is set in a row that is gone writes its old parts again.
				if (PropertyPadGrid?.Properties?.OfType<PropertyItem>().Any(item => item.Editor == editor) != true)
					return Failure("The Properties pad has replaced the row: " + propertyName);
				var before = Describe();
				string error = null, firstFamily = null, firstTypeface = null, scrolledTypeface = null;
				int families = 0, rendered = 0;
				var sequence = viewContent.RemotePropertyEditSequence;
				switch (part) {
					case "":
						editor.Family.IsDropDownOpen = true;
						await System.Threading.Tasks.Task.Delay(300);
						families = editor.Family.Items.Count;
						// Only the entries in view have a container; each must be written in the family it names.
						var containers = editor.Family.Items.Cast<string>().Select(name => editor.Family.ItemContainerGenerator.ContainerFromItem(name) as ComboBoxItem)
							.Where(container => container != null).ToArray();
						rendered = containers.Length;
						var shown = containers.FirstOrDefault();
						firstFamily = shown?.Content as string;
						firstTypeface = shown == null ? null : TextBlockIn(shown)?.FontFamily.Source;
						var index = editor.Family.Items.IndexOf(value);
						if (index >= 0 && shown != null && System.Windows.Media.VisualTreeHelper.GetParent(shown) is VirtualizingPanel list) {
							list.BringIndexIntoViewPublic(index);
							await System.Threading.Tasks.Task.Delay(300);
							scrolledTypeface = editor.Family.ItemContainerGenerator.ContainerFromIndex(index) is ComboBoxItem target ? TextBlockIn(target)?.FontFamily.Source : null;
						}
						editor.Family.SelectedItem = null;
						editor.Family.IsDropDownOpen = false;
						editor.Family.Text = before.family;
						break;
					case "family": editor.Family.Text = value; editor.Commit(); break;
					case "size": editor.Size.Text = value; editor.Commit(); break;
					default:
						var button = editor.Styles.FirstOrDefault(candidate => candidate.Tag.ToString() == part);
						if (button == null) return Failure("No such font part: " + part);
						button.IsChecked = value == "True";
						button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
						break;
				}
				if (part.Length > 0 && wait == "True") error = await EditErrorAsync(viewContent, sequence);
				return JsonSerializer.Serialize(new { success = error == null, error, wasUnfolded, before, after = Describe(), families, rendered, firstFamily, firstTypeface, scrolledTypeface, height = editor.ActualHeight });

				FontRow Describe() => new(editor.Family.Text, editor.Size.Text,
					string.Join(", ", editor.Styles.Where(style => style.IsChecked == true).Select(style => style.Tag)));
			});

		[DevFlowAction("od.forms-designer.properties-pad.edit-in-dialog", Description = "Click a row's real \"\u2026\" button (ApplicationSettings, FormatString, Mask) and fill in its dialog as OK would accept it, without showing it: ';'-separated <automation id>=<text> of a box or a list; an empty text is the first entry. Without a script it cancels and only reports the row")]
		public static System.Threading.Tasks.Task<string> EditInDialogThroughPropertiesPad(string propertyName, string script = null)
			=> WithRowEditorAsync<DockPanel>(propertyName, async (panel, viewContent) => {
				if (panel.Children.OfType<Button>().FirstOrDefault(candidate => candidate.Name == FormsRowEditor.ButtonName) is not { } button)
					return Failure("The row has no button for a dialog: " + propertyName);
				var before = viewContent.RemoteDesignerState;
				var boxes = Array.Empty<string>();
				FormsRowEditor.TestDialog = dialog => {
					var controls = ControlsWithId(dialog).ToList();
					boxes = controls.Select(System.Windows.Automation.AutomationProperties.GetAutomationId).ToArray();
					foreach (var step in (script ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)) {
						var (id, text) = step.IndexOf('=') is > 0 and var at ? (step.Substring(0, at), step.Substring(at + 1)) : (step, "");
						switch (controls.FirstOrDefault(control => System.Windows.Automation.AutomationProperties.GetAutomationId(control) == id)) {
							case TextBox box: box.Text = text; break;
							case System.Windows.Controls.Primitives.Selector list:
								var index = text.Length == 0 ? 0 : list.Items.Cast<object>().ToList().FindIndex(entry => entry.ToString() == text);
								if (index < 0) throw new ArgumentException($"{id} has no entry {text}; it has {String.Join(", ", list.Items.Cast<object>())}");
								list.SelectedIndex = index;
								break;
							default: throw new ArgumentException($"The dialog has no box {id}; it has {String.Join(", ", boxes)}");
						}
					}
					return script != null;
				};
				try {
					button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
					await FormsRowEditor.LastEdit;
				} catch (Exception exception) {
					return Failure(exception.Message);
				} finally {
					FormsRowEditor.TestDialog = null;
				}
				return JsonSerializer.Serialize(new { success = true, changed = !ReferenceEquals(before, viewContent.RemoteDesignerState), boxes,
					shownText = viewContent.RemoteDesignerState.Components.FirstOrDefault(component => component.Name == viewContent.RemoteDesignerSelectedComponent)?.Text,
					value = PropertyPadGrid?.Properties?.OfType<PropertyItem>().FirstOrDefault(candidate => candidate.PropertyName == propertyName)?.Value?.ToString() });
			});

		static IEnumerable<FrameworkElement> ControlsWithId(DependencyObject parent)
		{
			foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<FrameworkElement>()) {
				if (System.Windows.Automation.AutomationProperties.GetAutomationId(child).Length > 0) yield return child;
				foreach (var inner in ControlsWithId(child)) yield return inner;
			}
		}

		[DevFlowAction("od.forms-designer.properties-pad.reset", Description = "Reset a serializable WinForms property through the live shared Properties pad descriptor")]
		public static async System.Threading.Tasks.Task<string> ResetPropertyThroughPropertiesPad(string propertyName)
		{
			var viewContent = FindFormsDesignerViewContent();
			if (viewContent?.IsRemoteDesignerLoaded != true)
				return Failure("The out-of-process WinForms designer is not loaded");
			var grid = PropertyPadGrid;
			if (grid?.SelectedObject == null)
				return Failure("Properties pad has no selected WinForms design item");
			var item = grid.Properties?.OfType<PropertyItem>()
				.FirstOrDefault(candidate => candidate.PropertyName == propertyName);
			if (item?.PropertyDescriptor == null)
				return Failure("Properties pad property not found: " + propertyName);
			if (!item.PropertyDescriptor.CanResetValue(grid.SelectedObject))
				return Failure("Properties pad property cannot be reset: " + propertyName);
			try {
				var sequence = viewContent.RemotePropertyEditSequence;
				item.PropertyDescriptor.ResetValue(grid.SelectedObject);
				var outcome = await viewContent.WaitForRemotePropertyEditsAsync(sequence);
				if (outcome is not { Accepted: true })
					return Failure(outcome?.Error ?? "Properties pad did not submit a reset.");
				return JsonSerializer.Serialize(new {
					success = true,
					selectedName = viewContent.RemoteDesignerSelectedComponent,
					propertyName = item.PropertyName
				});
			} catch (Exception exception) {
				return Failure(exception.Message);
			}
		}

		[DevFlowAction("od.forms-designer.context-menu-point", Description = "Record the context menu as opened at (x, y) relative to a component's surface bounds, as a right-click there does, for pointer-dependent commands such as a TableLayoutPanel's row/column")]
		public static string SetContextMenuPoint(string componentName, double x, double y)
		{
			var viewContent = FindFormsDesignerViewContent();
			var component = viewContent?.RemoteDesignerState?.Components?.FirstOrDefault(item => item.Name == componentName);
			if (viewContent?.RemoteDesignerControl == null || component == null)
				return Failure("No such component in the loaded WinForms designer: " + componentName);
			viewContent.RemoteDesignerControl.ContextMenuDesignPoint = new System.Numerics.Vector2((float)(component.SurfaceX + x), (float)(component.SurfaceY + y));
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.forms-designer.context-menu-entry", Description = "Build the right-click verb entries for a component and invoke the one with the given label, as a menu click would")]
		public static async System.Threading.Tasks.Task<string> InvokeContextMenuEntry(string componentName, string label)
		{
			var viewContent = FindFormsDesignerViewContent();
			if (viewContent?.IsRemoteDesignerLoaded != true)
				return Failure("The out-of-process WinForms designer is not loaded");
			return await viewContent.InvokeContextMenuEntryAsync(componentName, label)
				? JsonSerializer.Serialize(new { success = true })
				: Failure("No enabled context-menu entry: " + label);
		}

		[DevFlowAction("od.forms-designer.table-layout-guides", Description = "The TableLayoutPanel divider guides the canvas currently shows: name and local row/column boundaries")]
		public static string TableLayoutGuides()
		{
			var control = FindFormsDesignerViewContent()?.RemoteDesignerControl;
			if (control == null)
				return Failure("The out-of-process WinForms designer is not loaded");
			var (name, rows, columns) = control.TableLayoutGuides;
			return JsonSerializer.Serialize(new { success = true, name, rows, columns });
		}

		[DevFlowAction("od.forms-designer.table-layout-divider", Description = "Release the shown TableLayoutPanel divider after track <index> ('row'|'col') where that track is <size> units long, through the canvas divider-drag commit path")]
		public static async System.Threading.Tasks.Task<string> ReleaseTableLayoutDivider(string axis, int index, double size)
		{
			var viewContent = FindFormsDesignerViewContent();
			var control = viewContent?.RemoteDesignerControl;
			if (control == null)
				return Failure("The out-of-process WinForms designer is not loaded");
			var released = control.ReleaseTableLayoutDivider(axis == "row", index, size);
			await viewContent.WhenRemoteIdleAsync();
			return released
				? JsonSerializer.Serialize(new { success = true })
				: Failure("No shown TableLayoutPanel divider after " + axis + " " + index);
		}

		[DevFlowAction("od.forms-designer.properties-pad.edit-items", Description = "Click a ListBox/ComboBox Items row's real \"…\" button and apply an edit script to the collection dialog's model instead of the modal dialog: ';'-separated add:<afterIndex>:<text>, remove:<i>, up:<i>, down:<i>, rename:<i>:<text>, or 'cancel'")]
		public static async System.Threading.Tasks.Task<string> EditItemsThroughPropertiesPad(string propertyName, string script)
		{
			var viewContent = FindFormsDesignerViewContent();
			if (viewContent?.IsRemoteDesignerLoaded != true)
				return Failure("The out-of-process WinForms designer is not loaded");
			var grid = PropertyPadGrid;
			if (grid?.SelectedObject == null)
				return Failure("Properties pad has no selected WinForms design item");
			var item = grid.Properties?.OfType<PropertyItem>().FirstOrDefault(candidate => candidate.PropertyName == propertyName);
			var button = (item?.Editor as DockPanel)?.Children.OfType<Button>()
				.FirstOrDefault(candidate => candidate.Name == FormsItemsCollectionEditor.EditButtonName);
			if (button == null || !button.IsEnabled)
				return Failure("Properties pad did not render an enabled items editor button: " + propertyName);
			var result = await CollectionItemsEditing.RunScriptedEditAsync(button, script);
			return result.Success
				? JsonSerializer.Serialize(new { success = true, selectedName = viewContent.RemoteDesignerSelectedComponent, before = result.Before, after = result.After, committed = result.Committed })
				: Failure(result.Error ?? "Items edit failed");
		}

		[DevFlowAction("od.forms-designer.properties-pad.edit-image-list", Description = "Click an ImageList Images row's real \"…\" button and apply an edit script to the image list dialog's model instead of the modal dialog: ';'-separated add:<image file path>, remove:<i>, up:<i>, down:<i>, rename:<i>:<key>, or 'cancel'. A committed edit is the IDE-owned source-and-resource transaction, not a child-host write RPC")]
		public static async System.Threading.Tasks.Task<string> EditImageListThroughPropertiesPad(string propertyName, string script)
		{
			var viewContent = FindFormsDesignerViewContent();
			if (viewContent?.IsRemoteDesignerLoaded != true)
				return Failure("The out-of-process WinForms designer is not loaded");
			var grid = PropertyPadGrid;
			if (grid?.SelectedObject == null)
				return Failure("Properties pad has no selected WinForms design item");
			var item = grid.Properties?.OfType<PropertyItem>().FirstOrDefault(candidate => candidate.PropertyName == propertyName);
			var button = (item?.Editor as DockPanel)?.Children.OfType<Button>()
				.FirstOrDefault(candidate => candidate.Name == FormsImageListEditor.EditButtonName);
			if (button == null || !button.IsEnabled)
				return Failure("Properties pad did not render an enabled image list editor button: " + propertyName);
			var result = await ImageListEditing.RunScriptedEditAsync(button, script);
			return result.Success
				? JsonSerializer.Serialize(new { success = true, selectedName = viewContent.RemoteDesignerSelectedComponent, before = result.Before, after = result.After, committed = result.Committed })
				: Failure(result.Error ?? "Image list edit failed");
		}

		[DevFlowAction("od.forms-designer.properties-pad.replace-resource-image", Description = "Replace a supported image resource through the selected real Properties-pad descriptor; this drives the IDE-owned resource transaction, not a child-host write RPC")]
		public static async System.Threading.Tasks.Task<string> ReplaceResourceImageThroughPropertiesPad(string propertyName, string base64ImageBytes)
		{
			var viewContent = FindFormsDesignerViewContent();
			if (viewContent?.IsRemoteDesignerLoaded != true)
				return Failure("The out-of-process WinForms designer is not loaded");
			var grid = PropertyPadGrid;
			if (grid?.SelectedObject is not IAsyncResourceImageEditorHost)
				return Failure("Properties pad has no editable WinForms resource image selection");
			var item = grid.Properties?.OfType<PropertyItem>()
				.FirstOrDefault(candidate => candidate.PropertyName == propertyName);
			if (item?.PropertyDescriptor is not IResourceImageProperty resourceProperty)
				return Failure("Properties pad property is not an editable resource image: " + propertyName);
			var createsResource = String.IsNullOrEmpty(resourceProperty.ResourceFileName);
			// This is deliberately checked on the live Xceed item rather than inferred from the
			// protocol flag: a ResourceImage descriptor must render the explicit picker button,
			// while the opaque [binary] token stays read-only to generic scalar editing.
			var replaceButton = (item.Editor as DockPanel)?.Children.OfType<Button>()
				.FirstOrDefault(button => button.Name == ResourceImagePropertyEditor.ReplaceButtonName);
			if (replaceButton == null || !replaceButton.IsEnabled)
				return Failure("Properties pad did not render an enabled resource-image replace button: " + propertyName);
			var temporaryFileName = Path.GetTempFileName();
			try {
				File.WriteAllBytes(temporaryFileName, Convert.FromBase64String(base64ImageBytes));
				ResourceImagePropertyEditor.TestException = null;
				ResourceImagePropertyEditor.TestFileNameSelector = () => temporaryFileName;
				replaceButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
				await ResourceImagePropertyEditor.LastEdit;
				if (ResourceImagePropertyEditor.TestException != null)
					return Failure(ResourceImagePropertyEditor.TestException.Message);
				return JsonSerializer.Serialize(new {
					success = true,
					selectedName = viewContent.RemoteDesignerSelectedComponent,
					propertyName,
					resourceProperty.ResourceFileName,
					resourceProperty.ResourceKey,
					createsResource,
					fileFilter = ResourceImagePropertyEditor.FileFilterFor(item),
					hasReplaceButton = true
				});
			} catch (Exception exception) {
				return Failure(exception.Message);
			} finally {
				ResourceImagePropertyEditor.TestFileNameSelector = null;
				ResourceImagePropertyEditor.TestException = null;
				try {
					File.Delete(temporaryFileName);
				} catch (Exception exception) {
					AddInLog.Log.Warn("Could not delete the temporary resource-image test file: " + exception.Message);
				}
			}
		}

		[DevFlowAction("od.forms-designer.properties-pad.choose-image", Description = "Click an image row's real \"…\" button and choose the entry of its menu with that text: an image of the project's resources or \"(none)\". Without a text it only lists the entries")]
		public static async System.Threading.Tasks.Task<string> ChooseImageThroughPropertiesPad(string propertyName, string choice = null)
		{
			var viewContent = FindFormsDesignerViewContent();
			if (viewContent?.IsRemoteDesignerLoaded != true)
				return Failure("The out-of-process WinForms designer is not loaded");
			var item = PropertyPadGrid?.Properties?.OfType<PropertyItem>().FirstOrDefault(candidate => candidate.PropertyName == propertyName);
			var button = (item?.Editor as DockPanel)?.Children.OfType<Button>().FirstOrDefault(candidate => candidate.Name == ResourceImagePropertyEditor.ReplaceButtonName);
			if (button == null)
				return Failure("Properties pad has no image row: " + propertyName);
			// A click on a row without any choice would open the file dialog.
			if (viewContent.ProjectImages((item.PropertyDescriptor as IResourceImageProperty)?.TypeName ?? "").Count == 0)
				return Failure("The project has no images for " + propertyName);
			ResourceImagePropertyEditor.LastMenu = null;
			button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
			var menu = ResourceImagePropertyEditor.LastMenu;
			if (menu == null)
				return Failure("The button opened no menu");
			var entries = menu.Items.OfType<MenuItem>().Select(entry => (Text: entry.Header is TextBlock block ? block.Text : entry.Header as string, Entry: entry)).ToList();
			var chosen = entries.FirstOrDefault(entry => entry.Text == choice).Entry;
			var before = viewContent.RemoteDesignerState;
			if (choice != null && chosen?.Tag is not string) {
				menu.IsOpen = false;
				return Failure("The menu has no such image: " + choice + "; it has " + String.Join(", ", entries.Select(entry => entry.Text)));
			}
			chosen?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
			menu.IsOpen = false;
			if (chosen != null)
				await ResourceImagePropertyEditor.LastEdit;
			return JsonSerializer.Serialize(new {
				success = chosen == null || !ReferenceEquals(before, viewContent.RemoteDesignerState),
				entries = entries.Select(entry => entry.Text), damaged = entries.Where(entry => entry.Entry.ToolTip is string text && text.Contains(ResourceImagePropertyEditor.DamagedText) && entry.Entry.Icon is Image { Source: not null }).Select(entry => entry.Text),
				current = entries.Where(entry => entry.Entry.IsChecked).Select(entry => entry.Text).FirstOrDefault()
			});
		}

		[DevFlowAction("od.forms-designer.pad-view-mode", Description = "Switch the shared Properties pad grid between its Properties and Events views; optionally set a Click handler name and report the events - mirrors od.winui-designer.pad-view-mode")]
		public static async System.Threading.Tasks.Task<string> PadViewMode(string mode, string handlerName = null)
		{
			var grid = PropertyPadGrid;
			if (grid == null)
				return Failure("Properties pad is not available");
			if (mode.Equals("Events", StringComparison.OrdinalIgnoreCase) || mode.Equals("Properties", StringComparison.OrdinalIgnoreCase))
				grid.ViewMode = mode.Equals("Events", StringComparison.OrdinalIgnoreCase)
					? Xceed.Wpf.Toolkit.PropertyGrid.PropertyGridMode.Events
					: Xceed.Wpf.Toolkit.PropertyGrid.PropertyGridMode.Properties;
			if (!string.IsNullOrEmpty(handlerName)) {
				var click = grid.Events.Cast<EventItem>()
					.FirstOrDefault(e => e.Name == "Click");
				if (click != null)
					click.HandlerName = handlerName;
				if (FindFormsDesignerViewContent() is { } viewContent)
					await viewContent.WhenRemoteIdleAsync();
			}
			return JsonSerializer.Serialize(new {
				success = true,
				viewMode = grid.ViewMode.ToString(),
				eventCount = grid.Events.Count,
				events = grid.Events.Cast<EventItem>().Select(e => new { e.Name, e.HandlerName, e.HandlerTypeName }).ToArray()
			});
		}

		[DevFlowAction("od.forms-designer.activate-design", Description = "Switch the active document to its WinForms Design (secondary) view, which re-loads the current source into the designer - mirrors od.winui-designer.activate-design")]
		public static string ActivateDesign()
		{
			var window = SD.Workbench.ActiveViewContent?.WorkbenchWindow;
			if (window == null)
				return Failure("No active document window");
			for (var index = 0; index < window.ViewContents.Count; index++) {
				if (window.ViewContents[index] is FormsDesignerViewContent) {
					window.SwitchView(index);
					return JsonSerializer.Serialize(new {
						success = true,
						activeViewType = SD.Workbench.ActiveViewContent?.GetType().FullName
					});
				}
			}
			return Failure("No design view in the active document");
		}

		[DevFlowAction("od.forms-designer.switch-to-source", Description = "Switch the active document back to its primary Source view, so a Source-then-Design round trip can be driven - mirrors od.winui-designer.switch-to-source")]
		public static string SwitchToSource()
		{
			var window = SD.Workbench.ActiveViewContent?.WorkbenchWindow;
			if (window == null)
				return Failure("No active document window");
			for (var index = 0; index < window.ViewContents.Count; index++) {
				if (window.ViewContents[index] is not FormsDesignerViewContent) {
					window.SwitchView(index);
					return JsonSerializer.Serialize(new {
						success = true,
						activeViewType = SD.Workbench.ActiveViewContent?.GetType().FullName
					});
				}
			}
			return Failure("This document has no non-designer view to switch to");
		}

		static async System.Threading.Tasks.Task<string> InvokeRemoteAsync(Func<FormsDesignerViewContent, System.Threading.Tasks.Task> action)
		{
			var viewContent = FindFormsDesignerViewContent();
			if (viewContent?.IsRemoteDesignerLoaded != true)
				return JsonSerializer.Serialize(new { success = false, error = "The out-of-process WinForms designer is not loaded" });
			try {
				await action(viewContent);
				return JsonSerializer.Serialize(new { success = true });
			} catch (Exception exception) {
				return JsonSerializer.Serialize(new { success = false, error = exception.Message });
			}
		}

		// The four actions below give DevFlow direct RPC access to the smart-tag/verb pair,
		// bypassing the chevron glyph and Ctrl+. keyboard shortcut entirely - both require driving
		// real OS mouse/keyboard input against a tiny/keyboard-focus-dependent target that proved
		// unreliable to hit blindly via synthetic screen coordinates (see the 2026-09-05 TabControl
		// technote entries). Useful for exercising Add Tab/Remove Tab (or any other smart-tag/verb
		// feature, e.g. ToolStrip's "Insert Standard Items") without any of that.

		[DevFlowAction("od.forms-designer.list-smart-tag-actions", Description = "List the smart-tag (DesignerActionList) items for a named component in the active out-of-process WinForms designer - Microsoft backend only")]
		public static async System.Threading.Tasks.Task<string> ListSmartTagActions(string componentName)
		{
			var viewContent = FindFormsDesignerViewContent();
			if (viewContent?.IsRemoteDesignerLoaded != true)
				return Failure("The out-of-process WinForms designer is not loaded");
			try {
				var actions = await viewContent.ListRemoteSmartTagActionsAsync(componentName);
				return JsonSerializer.Serialize(new {
					success = actions.Accepted, error = actions.Error,
					items = actions.Items.Select(item => new {
						item.ListIndex, item.ItemIndex, item.Kind, item.DisplayName, item.Description,
						item.Category, item.MemberName
					}).ToArray()
				});
			} catch (Exception exception) {
				return Failure(exception.Message);
			}
		}

		[DevFlowAction("od.forms-designer.invoke-smart-tag-method", Description = "Invoke a smart-tag method item (by listIndex/itemIndex from od.forms-designer.list-smart-tag-actions) for a named component - Microsoft backend only")]
		public static async System.Threading.Tasks.Task<string> InvokeSmartTagMethod(string componentName, int listIndex, int itemIndex)
		{
			return await InvokeRemoteAsync(view => view.InvokeRemoteSmartTagMethodAsync(componentName, listIndex, itemIndex));
		}

		[DevFlowAction("od.forms-designer.list-verbs", Description = "List the designer verbs (right-click context-menu items, e.g. TabControlDesigner's Add Tab/Remove Tab) for a named component in the active out-of-process WinForms designer - Microsoft backend only")]
		public static async System.Threading.Tasks.Task<string> ListVerbs(string componentName)
		{
			var viewContent = FindFormsDesignerViewContent();
			if (viewContent?.IsRemoteDesignerLoaded != true)
				return Failure("The out-of-process WinForms designer is not loaded");
			try {
				var verbs = await viewContent.ListRemoteVerbsAsync(componentName);
				return JsonSerializer.Serialize(new {
					success = verbs.Accepted, error = verbs.Error,
					items = verbs.Items.Select(item => new { item.Index, item.Text, item.Description, item.Enabled, item.Visible }).ToArray()
				});
			} catch (Exception exception) {
				return Failure(exception.Message);
			}
		}

		[DevFlowAction("od.forms-designer.invoke-verb", Description = "Invoke a designer verb (by index from od.forms-designer.list-verbs) for a named component - Microsoft backend only")]
		public static async System.Threading.Tasks.Task<string> InvokeVerb(string componentName, int verbIndex)
		{
			return await InvokeRemoteAsync(view => view.InvokeRemoteVerbAsync(componentName, verbIndex));
		}
	}
}
