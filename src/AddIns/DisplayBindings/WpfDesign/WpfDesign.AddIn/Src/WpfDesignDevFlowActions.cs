// DevFlow actions used by tests/OpenDevelop.IntegrationTests to inspect the WPF designer's
// runtime state (designer surface, toolbox, outline) without a native UI automation pipeline.
// Static methods on a [DevFlowUIThread]-annotated class are auto-discovered by
// LeXtudio.DevFlow.Agent.Core and dispatched to the UI thread — see
// src/Main/SharpDevelop/DevFlow/OpenDevelopDevFlowActions.cs for the base set of actions.
//
// Rewritten for the out-of-process cutover (doc/technotes/wpf-designer.md): every action here
// used to reach into a live in-process DesignItem/DesignContext/ChangeGroup transaction stack -
// none of that exists anymore. Selection/properties/outline/mutations all go through
// WpfSurfaceDesignerControl/WpfSurfaceHostClient instead, the same seam real UI code uses.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Designer.Shell;
using ICSharpCode.SharpDevelop.Designer.Surface;
using ICSharpCode.WpfDesign.AddIn.OutOfProcess;
using ICSharpCode.WpfDesign.SurfaceHost;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;
using Xceed.Wpf.Toolkit.PropertyGrid;

namespace ICSharpCode.WpfDesign.AddIn.DevFlow
{
	[DevFlowUIThread]
	public static class WpfDesignDevFlowActions
	{
		[DevFlowAction("od.wpf-designer.surface-geometry", Description = "Report the WPF design surface geometry (rendered design bitmap bounds, selected element bounds, its selection outline, bottom-right resize handle) in screen coordinates - the smoke probe for the resize-drag invariant that outline and handle always track the rendered element")]
		public static string GetSurfaceGeometry()
		{
			var viewContent = FindWpfViewContent();
			if (viewContent == null)
				return JsonSerializer.Serialize(new { available = false });
			return JsonSerializer.Serialize(DesignerSurfaceGeometryProbe.ToJson(viewContent.SurfaceGeometry()));
		}

		[DevFlowAction("od.wpf-designer.brush-handles", Description = "Report the gradient handles (Start/End, or Center/Origin/RadiusX/RadiusY) the WPF canvas shows over the selected element, with their screen-space centers, for driving a real pointer drag of one")]
		public static string GetBrushHandles()
		{
			var viewContent = FindWpfViewContent();
			if (viewContent == null)
				return JsonSerializer.Serialize(new { available = false });
			var handles = viewContent.BrushHandleScreenPoints().Select(handle => new { name = handle.Name, x = handle.Screen.X, y = handle.Screen.Y }).ToArray();
			return JsonSerializer.Serialize(new { available = true, handles });
		}

		[DevFlowAction("od.wpf-designer.scroll-status", Description = "Report the WPF design canvas ScrollViewer extent, viewport and offsets without inspecting its theme-specific visual template")]
		public static string GetScrollStatus()
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			if (surface?.State?.Accepted != true)
				return Failure("WPF designer is not loaded");
			return JsonSerializer.Serialize(new {
				available = true,
				surface.ScrollStatus.ExtentWidth,
				surface.ScrollStatus.ExtentHeight,
				surface.ScrollStatus.ViewportWidth,
				surface.ScrollStatus.ViewportHeight,
				surface.ScrollStatus.HorizontalOffset,
				surface.ScrollStatus.VerticalOffset,
				surface.ScrollStatus.ScrollableWidth,
				surface.ScrollStatus.ScrollableHeight
			});
		}

		[DevFlowAction("od.wpf-designer.scroll-to", Description = "Scroll the WPF design canvas like its scrollbars do (offsets in DIPs, clamped; 'max' scrolls to the end) and report the resulting scroll status - for a gesture whose target is below or right of a short design pane")]
		public static string ScrollTo(string horizontal = "0", string vertical = "max")
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			if (surface?.State?.Accepted != true)
				return Failure("WPF designer is not loaded");
			static double Offset(string value, double max)
				=> value == "max" ? max : double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
			surface.ScrollTo(Offset(horizontal, surface.ScrollStatus.ScrollableWidth), Offset(vertical, surface.ScrollStatus.ScrollableHeight));
			return GetScrollStatus();
		}

		[DevFlowAction("od.wpf-designer.inline-editor-status", Description = "Inspect WPF's on-canvas Text/Content/Header editor without changing the document")]
		public static string GetInlineEditorStatus()
		{
			return JsonSerializer.Serialize(FindWpfViewContent()?.SurfaceControl?.InlineEditorStatus);
		}

		[DevFlowAction("od.wpf-designer.inline-editor-input", Description = "Replace text in the already pointer-opened WPF inline editor and route Enter or Escape through its real key handler")]
		public static async Task<string> InputInlineEditor(string text, bool cancel = false)
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			var success = surface?.InputInlineEditor(text, cancel) == true;
			if (success)
				await surface.WhenIdleAsync();
			return JsonSerializer.Serialize(new { success });
		}

		[DevFlowAction("od.wpf-designer.context-menu-tray-status", Description = "Inspect the selected WPF ContextMenu design tray and its pointer targets without changing the document")]
		public static string GetContextMenuTrayStatus()
		{
			return JsonSerializer.Serialize(FindWpfViewContent()?.SurfaceControl?.ContextMenuTrayStatus);
		}

		[DevFlowAction("od.wpf-designer.menu-type-here-status", Description = "Inspect the selected top-level WPF Menu's trailing \"Type Here\" hotspot (visibility, owning Menu id, screen center) without changing the document")]
		public static string GetMenuTypeHereHotspotStatus()
		{
			return JsonSerializer.Serialize(FindWpfViewContent()?.SurfaceControl?.MenuTypeHereHotspotStatus);
		}

		[DevFlowAction("od.wpf-designer.xsg-status", Description = "Report whether the project of the active WPF designer compiles XAML with the LibreWPF source generator (XSG) or BAML, which XSG features (Simpler XAML, C# expressions) are on, and the namespaces its global using directives name")]
		public static string GetXsgStatus()
		{
			var viewContent = FindWpfViewContent();
			if (viewContent == null)
				return JsonSerializer.Serialize(new { active = false });
			var project = SD.ProjectService.FindProjectContainingFile(viewContent.PrimaryFile.FileName);
			if (project == null)
				return JsonSerializer.Serialize(new { active = true, project = (string)null });
			var evaluated = project is MSBuildBasedProject msbuild ? (Func<string, string>)msbuild.GetEvaluatedProperty : null;
			var (xsg, simpler, expressions) = XsgProjectFeatures.Describe(evaluated);
			return JsonSerializer.Serialize(new {
				active = true,
				project = project.FileName.ToString(),
				compileMode = xsg ? "xsg" : "baml",
				simplerXaml = simpler,
				cSharpExpressions = expressions,
				globalUsingNamespaces = xsg ? XsgProjectFeatures.GlobalUsingNamespaces(project) : new List<string>(),
			});
		}

		[DevFlowAction("od.wpf-designer.view-generated-code", Description = "Run the View Generated Code command for the active WPF designer's XAML file: opens the C# the XAML source generator wrote for it, read-only, and reports the file opened (or why not)")]
		public static async Task<string> ViewGeneratedCodeAsync()
		{
			var viewContent = FindWpfViewContent();
			if (viewContent == null)
				return JsonSerializer.Serialize(new { active = false });
			var (path, message) = await ICSharpCode.WpfDesign.AddIn.Commands.ViewGeneratedCode.OpenAsync(viewContent.PrimaryFile.FileName.ToString(), System.Threading.CancellationToken.None);
			return JsonSerializer.Serialize(new { active = true, opened = path != null, path, message,
				readOnly = path != null && new System.IO.FileInfo(path).IsReadOnly,
				text = path != null ? System.IO.File.ReadAllText(path) : null });
		}

		[DevFlowAction("od.wpf-designer.status", Description = "Inspect the active WPF designer view: whether the design surface loaded, the toolbox's item/group counts, and the outline pad's element tree")]
		public static string GetDesignerStatus()
		{
			var viewContent = FindWpfViewContent();
			if (viewContent == null)
				return JsonSerializer.Serialize(new { active = false });

			// If the XAML failed to parse, WpfViewContent swallows the exception into a
			// WpfDocumentError placeholder (see WpfViewContent.LoadInternal's catch-all) rather than
			// leaving the surface half-loaded with no clue why - surface that reason here too.
			string loadError = GetLoadErrorIfAny(viewContent);
			if (loadError != null)
				return JsonSerializer.Serialize(new { active = true, designerLoaded = false, loadError });

			var state = viewContent.SurfaceControl?.State;
			// The control has the host's answer before the canvas shows it.
			bool designerLoaded = viewContent.IsDesignShown && state?.Accepted == true;

			var toolboxControl = WpfToolbox.Instance.ToolboxControl as ListBox;
			var toolboxItems = toolboxControl?.Items.OfType<SharedToolboxItem>().ToArray() ?? Array.Empty<SharedToolboxItem>();

			var outline = viewContent.OutlineContent as ICSharpCode.SharpDevelop.Widgets.DocumentOutlineControl;
			var outlineSnapshot = outline?.Snapshot();
			var outlineNodes = outlineSnapshot?.Nodes ?? new List<ICSharpCode.SharpDevelop.Widgets.DocumentOutlineSnapshotNode>();

			return JsonSerializer.Serialize(new {
				active = true,
				backend = viewContent.BackendName,
				hostProcessId = viewContent.HostProcessId,
				hostRecoveryCount = viewContent.HostRecoveryCount,
				hostAlive = viewContent.IsHostAlive,
				designerLoaded,
				// A non-empty outline is not proof the renderer succeeded: the historical native
				// all-black-frame failure built the complete tree before returning a deceptive
				// fallback image. Report the accepted frame metadata so gallery tests can assert
				// that every page really reached the compositor without exporting its pixels.
				hasRenderFrame = state?.Render is { Data.Length: > 0, Width: > 0, Height: > 0 },
				renderWidth = state?.Render?.Width ?? 0,
				renderHeight = state?.Render?.Height ?? 0,
				// state.RootType is the DDP wire contract's full CLR name (e.g.
				// "System.Windows.Window" - see WpfSurfaceHostService.OpenCore and
				// WpfSurfaceHostRpcTests, which assert the full name); this action's own
				// pre-existing contract (predating the OOP cutover, still relied on by
				// WaitForWpfDesignerStatusAsync's expectedRootItemType in the integration suite)
				// is the bare type name, matching what the old in-process
				// DesignContext.RootItem.ComponentType.Name used to report.
				rootItemType = SimpleTypeName(state?.RootType),
				// A successful session/open can still return parse or materialisation diagnostics.
				// Expose those separately from designerLoaded: journey tests must not mistake an
				// accepted transport response for a clean, usable design canvas.
				diagnostics = state?.Diagnostics.Select(diagnostic => new {
					diagnostic.Severity,
					diagnostic.Message,
					diagnostic.FileName,
					diagnostic.Line,
					diagnostic.Column
				}).ToArray() ?? Array.Empty<object>(),
				toolboxItemCount = toolboxItems.Length,
				toolboxGroupCount = toolboxItems.Select(i => i.CategoryName).Distinct().Count(),
				toolboxFilterText = SharedToolbox.Instance.FilterText,
				toolboxDrag = SharedToolbox.Instance.DragDiagnostic,
				toolboxSearchHosted = (SD.Services.GetService(typeof(IToolsPadHost)) as IToolsPadHost)?.HasToolboxSearch == true,
				outlineRootName = outlineNodes.FirstOrDefault()?.Name ?? outlineNodes.FirstOrDefault()?.Type,
				outlineChildCount = outlineNodes.Count(node => node.Depth == 1),
				// WPF's source-authoritative undo stack lives in WpfViewContent, not the child
				// host. Report that real command state so this general status action agrees with
				// od.wpf-designer.undo/redo and with the visible Edit commands.
				canUndo = viewContent.CanUndo,
				// What the Edit menu and the toolbar ask.
				undoCommandEnabled = System.Windows.Input.ApplicationCommands.Undo.CanExecute(null, SD.Workbench.MainWindow),
				canRedo = viewContent.CanRedo,
				selectedIds = viewContent.SurfaceControl?.SelectedElementIds ?? Array.Empty<string>(),
				// The controller's actual drag settings, not the toolbar's display state.
				snapToGrid = viewContent.SurfaceControl?.SnapToGrid ?? false,
				snapToGuides = viewContent.SurfaceControl?.SnapToGuides ?? false,
				gridCellSize = viewContent.SurfaceControl?.GridCellSizeForDrag ?? 0,
				// Whether the opened project embeds any design-time theme
				// (see WpfSurfaceHostService.ResolveThemes) - the toolbar's theme combo
				// is only shown when this is true.
				supportsThemeSwitch = state?.SupportsThemeSwitch ?? false,
				// Flattened (root + every descendant, depth-first) so tests can assert a named
				// element shows up in the outline tree without knowing its exact nesting depth.
				outlineNames = outlineNodes.Select(node => string.IsNullOrEmpty(node.Name) ? node.Type : node.Name).ToArray()
			});
		}

		[DevFlowAction("od.wpf-designer.terminate-host", Description = "Terminate the shared WPF child from the IDE process to verify normal automatic recovery; this does not add a test RPC to the production protocol")]
		public static string TerminateHost()
		{
			var viewContent = FindWpfViewContent();
			var oldHostProcessId = viewContent?.HostProcessId ?? 0;
			var success = viewContent?.TerminateDesignHost() == true;
			return JsonSerializer.Serialize(new { success, oldHostProcessId });
		}

		[DevFlowAction("od.wpf-designer.toolbox.filter", Description = "Filter the active WPF Toolbox by control or category name")]
		public static string FilterToolbox(string text)
		{
			_ = WpfToolbox.Instance.ToolboxControl;
			SharedToolbox.Instance.Filter(text);
			return DesignerDevFlowResults.ToolboxFilter(true, SharedToolbox.Instance.FilterText, SharedToolbox.Instance.VisibleItemCount);
		}

		[DevFlowAction("od.wpf-designer.toolbox.drag-diagnostics", Description = "Report the last real Toolbox mouse/drag transition for WPF designer drag-drop diagnosis")]
		public static string GetToolboxDragDiagnostics()
			=> JsonSerializer.Serialize(new { diagnostic = SharedToolbox.Instance.DragDiagnostic });

		[DevFlowAction("od.wpf-designer.tab-order", Description = "Toggle the tab-order badge overlay - shows each element's TabIndex, matching the WinForms designer's own tab-order view")]
		public static string SetTabOrder(bool show)
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			if (surface?.State?.Accepted != true)
				return Failure("WPF designer is not loaded");
			surface.SetTabOrderMode(show);
			return JsonSerializer.Serialize(new { success = true, showTabOrder = surface.ShowTabOrder });
		}

		[DevFlowAction("od.wpf-designer.select", Description = "Select a named element in the active WPF designer so the real Properties pad is populated")]
		public static async Task<string> SelectElement(string elementName)
		{
			var viewContent = FindWpfViewContent();
			var surface = viewContent?.SurfaceControl;
			if (surface?.State?.Accepted != true)
				return JsonSerializer.Serialize(new { success = false, error = "WPF designer is not loaded" });

			var node = surface.FindNodeByName(elementName);
			if (node == null)
				return JsonSerializer.Serialize(new { success = false, error = "Designer element not found: " + elementName });

			surface.SelectElementId(node.Id);
			// The host may draw a new frame for the selection, such as an expanded Expander.
			await surface.WhenIdleAsync();
			var source = viewContent.NavigateSelectionToSource();
			var outline = viewContent.OutlineContent as ICSharpCode.SharpDevelop.Widgets.DocumentOutlineControl;

			var selectedObject = viewContent!.PropertyContainer.SelectedObject as WpfSurfaceElementPropertyAdapter;
			return JsonSerializer.Serialize(new {
				success = true,
				selectedName = node.Name,
				propertiesPadSelectedName = selectedObject?.GetComponentName(),
				propertiesPadSelectedType = selectedObject?.GetClassName(),
				outlineSelectedId = outline?.SelectedNode?.Id,
				sourceFile = source?.FileName,
				sourceLine = source?.Line,
				sourceColumn = source?.Column,
				sourceLineText = source?.LineText
			});
		}

		static TreeViewItem? FindOutlineRow(ItemCollection items, string id)
		{
			foreach (var item in items.OfType<TreeViewItem>()) {
				if ((item.Tag as DesignerElementNode)?.Id == id)
					return item;
				if (FindOutlineRow(item.Items, id) is { } match)
					return match;
			}
			return null;
		}

		[DevFlowAction("od.wpf-designer.outline-select", Description = "Select a named WPF element through the live Document Outline control and report the resulting canvas selection")]
		public static async Task<string> SelectOutlineElement(string elementName)
		{
			var viewContent = FindWpfViewContent();
			var surface = viewContent?.SurfaceControl;
			if (surface?.State?.Accepted != true)
				return Failure("WPF designer is not loaded");
			var node = surface.FindNodeByName(elementName);
			if (node == null)
				return Failure("Designer element not found: " + elementName);
			var outline = viewContent!.OutlineContent as ICSharpCode.SharpDevelop.Widgets.DocumentOutlineControl;
			if (outline == null)
				return Failure("WPF Document Outline is unavailable");

			// Do not call surface.SelectElementId here: this must exercise the same
			// Outline SelectionCommitted -> WpfViewContent -> adorner path as a user click. Nor
			// outline.SelectNodeById: that is the surface -> outline sync and deliberately commits
			// nothing (it selects under applyingSelection so a selection cannot bounce back), so
			// the surface never heard of it. Select the row itself, as a click does.
			var row = FindOutlineRow(outline.Items, node.Id);
			if (row == null)
				return Failure("The Document Outline does not show " + elementName);
			// Already the outline's row (synced from an earlier surface pick): setting it again raises
			// nothing, so release it first and the selection below is a real change.
			if (row.IsSelected)
				row.IsSelected = false;
			row.IsSelected = true;
			await surface.WhenIdleAsync();
			var selected = surface.SelectedElementId;
			return JsonSerializer.Serialize(new {
				success = StringComparer.Ordinal.Equals(selected, node.Id),
				outlineSelectedId = outline.SelectedNode?.Id,
				surfaceSelectedId = selected,
				selectedName = surface.FindNodeByName(elementName)?.Name
			});
		}

		[DevFlowAction("od.wpf-designer.outline-move", Description = "Move one or comma-separated selected named elements into a named container through the live Document Outline's drop path, after the named child (empty = first)")]
		public static async Task<string> MoveInOutline(string elementName, string targetName, string afterName)
		{
			var viewContent = FindWpfViewContent();
			var surface = viewContent?.SurfaceControl;
			if (surface?.State?.Accepted != true)
				return Failure("WPF designer is not loaded");
			var outline = viewContent!.OutlineContent as ICSharpCode.SharpDevelop.Widgets.DocumentOutlineControl;
			var names = elementName.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			var nodes = names.Select(surface.FindNodeByName).ToArray();
			var target = surface.FindNodeByName(targetName);
			var after = string.IsNullOrEmpty(afterName) ? null : surface.FindNodeByName(afterName);
			if (outline == null || nodes.Length == 0 || nodes.Any(node => node == null) || target == null || !string.IsNullOrEmpty(afterName) && after == null)
				return Failure("Element, target or Document Outline not found");
			if (!outline.AllowElementMoves || !outline.RequestMove(nodes.Select(node => node!.Id), target.Id, after?.Id))
				return Failure("The Document Outline did not accept the move");
			// Report what the host decided, not merely that it was asked.
			await surface.WhenIdleAsync();
			var result = surface.LastMoveResult;
			return JsonSerializer.Serialize(new {
				success = result?.Accepted == true,
				error = result?.Error,
				status = surface.StatusText,
				selectedId = surface.SelectedElementId,
				outlineSelectedId = outline.SelectedNode?.Id,
				movedId = result?.MovedElementId
			});
		}

		[DevFlowAction("od.wpf-designer.outline-copy", Description = "Copy a named element into a named container through the live Document Outline's Ctrl-drop path, after the named child (empty = first)")]
		public static async Task<string> CopyInOutline(string elementName, string targetName, string afterName)
		{
			var viewContent = FindWpfViewContent();
			var surface = viewContent?.SurfaceControl;
			if (surface?.State?.Accepted != true)
				return Failure("WPF designer is not loaded");
			var outline = viewContent!.OutlineContent as ICSharpCode.SharpDevelop.Widgets.DocumentOutlineControl;
			var node = surface.FindNodeByName(elementName);
			var target = surface.FindNodeByName(targetName);
			var after = string.IsNullOrEmpty(afterName) ? null : surface.FindNodeByName(afterName);
			if (outline == null || node == null || target == null || !string.IsNullOrEmpty(afterName) && after == null)
				return Failure("Element, target or Document Outline not found");
			if (!outline.AllowElementCopies || !outline.RequestCopy(node.Id, target.Id, after?.Id))
				return Failure("The Document Outline did not accept the copy");
			// Report the host result, not merely that it was asked.
			await surface.WhenIdleAsync();
			var result = surface.LastCopyResult;
			return JsonSerializer.Serialize(new {
				success = result?.Accepted == true,
				error = result?.Error,
				status = surface.StatusText,
				selectedId = surface.SelectedElementId,
				outlineSelectedId = outline.SelectedNode?.Id,
				createdIds = result?.CreatedElementIds
			});
		}

		[DevFlowAction("od.wpf-designer.outline-toggle", Description = "Click a named element's design-time Hidden or Locked toggle in the live Document Outline (flag: Hidden|Locked) and report the element's flags afterwards")]
		public static async Task<string> ToggleOutlineFlag(string elementName, string flag)
		{
			var viewContent = FindWpfViewContent();
			var surface = viewContent?.SurfaceControl;
			if (surface?.State?.Accepted != true)
				return Failure("WPF designer is not loaded");
			var node = surface.FindNodeByName(elementName);
			var outline = viewContent!.OutlineContent as ICSharpCode.SharpDevelop.Widgets.DocumentOutlineControl;
			if (node == null || outline == null)
				return Failure("Designer element or Document Outline not found: " + elementName);
			var toggleName = flag == ICSharpCode.SharpDevelop.Widgets.DocumentOutlineControl.HiddenFlag
				? ICSharpCode.SharpDevelop.Widgets.DocumentOutlineControl.HiddenToggleName
				: ICSharpCode.SharpDevelop.Widgets.DocumentOutlineControl.LockedToggleName;
			TreeViewItem? Find(ItemsControl items)
			{
				foreach (var entry in items.Items) {
					if (entry is not TreeViewItem item)
						continue;
					if ((item.Tag as DesignerElementNode)?.Id == node.Id)
						return item;
					if (Find(item) is { } match)
						return match;
				}
				return null;
			}
			var toggle = (Find(outline)?.Header as Panel)?.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>()
				.FirstOrDefault(candidate => candidate.Name == toggleName);
			if (toggle == null)
				return Failure("The outline row has no " + flag + " toggle: " + elementName);
			// The toggle's own click path, as a user click: flip, then raise Click.
			toggle.IsChecked = toggle.IsChecked != true;
			toggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
			await surface.WhenIdleAsync();
			var after = surface.FindNodeByName(elementName);
			return JsonSerializer.Serialize(new {
				success = after != null,
				hidden = after?.IsDesignTimeHidden,
				locked = after?.IsDesignTimeLocked,
				status = surface.StatusText
			});
		}

		/// <summary>
		/// Real screen bounds for a Toolbox row, computed the same way AvalonDock's own
		/// avd.query.bounds DevFlow action does (plain UIElement.PointToScreen - works reliably
		/// here since, unlike AvalonDock's floating windows, the Toolbox and the design surface it
		/// drags onto are always in the same single main window). Lets a test drive a REAL
		/// synthetic mouse press/move/release (od.ui/actions/{press,drag-move,release}) starting
		/// from the actual on-screen toolbox row, exercising DragDrop.DoDragDrop end to end -
		/// PortableDragDropOperation (LibreWPF) now implements that for real, so this no longer
		/// needs to fall back to od.wpf-designer.toolbox.drop's direct calls.
		/// </summary>
		[DevFlowAction("od.wpf-designer.set-theme", Description = "Switch the active WPF designer between Light/Dark theme via the design/theme RPC directly (bypasses the toolbar button click, which synthetic pointer input cannot reliably hit on this toolbar) - only has an effect when od.wpf-designer.status reports supportsThemeSwitch=true")]
		public static async Task<string> SetTheme(string theme)
		{
			var viewContent = FindWpfViewContent();
			var surface = viewContent?.SurfaceControl;
			if (surface?.State?.Accepted != true)
				return JsonSerializer.Serialize(new { success = false, error = "WPF designer is not loaded" });

			var result = await surface.SetThemeAsync(theme, commit: false);
			if (result == null)
				return Failure("WPF designer is not loaded");
			return JsonSerializer.Serialize(new {
				success = result.Accepted,
				error = result.Error,
				renderData = result.Render?.Data,
				renderSequence = result.Render?.Sequence
			});
		}

		[DevFlowAction("od.wpf-designer.child-log", Description = "TEMPORARY diagnostic: return the out-of-process WPF design host's captured stderr log")]
		public static string GetChildLog()
		{
			var viewContent = FindWpfViewContent();
			var field = viewContent == null ? null : typeof(WpfViewContent).GetField("client",
				System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
			var hostClient = field?.GetValue(viewContent) as IDesignHostClient;
			return JsonSerializer.Serialize(new { childLog = hostClient?.ChildLog ?? "" });
		}

		[DevFlowAction("od.wpf-designer.export-frame", Description = "TEMPORARY diagnostic: write the current WPF design render frame to a PNG file")]
		public static string ExportFrame(string path)
		{
			var state = FindWpfViewContent()?.SurfaceControl?.State;
			var render = state?.Render;
			if (render == null || string.IsNullOrEmpty(render.Data))
				return JsonSerializer.Serialize(new { success = false, error = "no render data" });
			var pixels = ICSharpCode.SharpDevelop.Designer.Remote.DesignerFrameCodec.DecodeBgra32(render);
			var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(
				render.Width, render.Height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null,
				pixels, render.Width * 4);
			var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
			encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
			using (var stream = System.IO.File.Create(path))
				encoder.Save(stream);
			return JsonSerializer.Serialize(new { success = true, path, width = render.Width, height = render.Height });
		}

		[DevFlowAction("od.wpf-designer.toolbox.query-item-bounds", Description = "Get the real on-screen bounds of a Toolbox row for a given control type, for driving a synthetic mouse drag")]
		public static string QueryToolboxItemBounds(string typeName)
		{
			// ToolsPadViewModel populates its content from SD.GetActiveViewContentService<IToolsHost>()
			// - the ACTIVE view content's service, not just "some WPF designer is open somewhere".
			// FindWpfViewContent() switches to the WPF secondary view/tab if it isn't already active
			// (same reason od.wpf-designer.select/status need it), which is what makes the pad
			// resolve WpfViewContent's IToolsHost.ToolsContent (WpfToolbox) in the first place.
			var viewContent = FindWpfViewContent();
			if (viewContent?.SurfaceControl?.State?.Accepted != true)
				return JsonSerializer.Serialize(new { success = false, error = "WPF designer is not loaded" });

			var toolboxControl = WpfToolbox.Instance.ToolboxControl as ListBox;
			var item = toolboxControl?.Items.OfType<SharedToolboxItem>()
				.FirstOrDefault(i => string.Equals(i.DisplayName, typeName, StringComparison.Ordinal));
			if (toolboxControl == null || item == null)
				return JsonSerializer.Serialize(new { success = false, error = "Toolbox item not found: " + typeName });

			// WpfToolbox.Instance is a process-lifetime singleton shared by every open .xaml file's
			// view, so its ListBox.SelectedItem is whatever some EARLIER drag (in this test run or
			// a completely different test) last left selected - a synthetic mouse press at this
			// row's coordinates does not reliably reselect it itself (unlike a real click, which
			// goes through ListBoxItem's own selection handling before WpfToolbox.OnPreviewMouseMove
			// ever reads SelectedItem). Select explicitly so the drag that follows this query always
			// picks up the toolbox item for the type asked for, not a stale prior selection.
			toolboxControl.SelectedItem = item;
			toolboxControl.ScrollIntoView(item);
			toolboxControl.UpdateLayout();

			if (!(DesignerToolboxHitTest.FindRealizedContainer(toolboxControl, item) is FrameworkElement container))
				return JsonSerializer.Serialize(new { success = false, error = "Toolbox row has no realized container (not scrolled into view?): " + typeName });

			container.BringIntoView();
			toolboxControl.UpdateLayout();
			if (!DesignerToolboxHitTest.WaitUntilHitTestableAt(toolboxControl, container))
				return JsonSerializer.Serialize(new { success = false, error = "Toolbox row never became hit-testable at its own layout position (compositor did not catch up): " + typeName });

			return JsonSerializer.Serialize(GetScreenBounds(container));
		}

		/// <summary>
		/// Same as <see cref="QueryToolboxItemBounds"/>, but for dragging a toolbox item onto the
		/// plain XAML source/text editor (AvalonEditViewContent.TextArea_Drop) rather than the
		/// WpfDesign canvas - it deliberately does NOT call FindWpfViewContent(), since that always
		/// switches the active tab to WpfViewContent (the Design view). AvalonEditViewContent's own
		/// IToolsHost.ToolsContent already resolves to this SAME WpfToolbox.Instance singleton for
		/// any .xaml file, so the ToolsPad realizes the identical toolbox regardless of which view
		/// (source or design) is currently active - switching away is unnecessary here and, worse,
		/// switching a WPF secondary view's tab away and back does not reliably reconnect its
		/// Control to a PresentationSource (a real bug, tracked separately - not this action's job
		/// to work around by forcing an unnecessary Design-view detour).
		/// </summary>
		[DevFlowAction("od.wpf-toolbox.query-item-bounds", Description = "Get the real on-screen bounds of a Toolbox row for a given control type WITHOUT switching the active view to the WpfDesign canvas - use this (instead of od.wpf-designer.toolbox.query-item-bounds) when the drag target is the plain XAML source/text editor, not the Design surface")]
		public static string QueryToolboxItemBoundsWithoutActivatingDesigner(string typeName)
		{
			var toolboxControl = WpfToolbox.Instance.ToolboxControl as ListBox;
			var item = toolboxControl?.Items.OfType<SharedToolboxItem>()
				.FirstOrDefault(i => string.Equals(i.DisplayName, typeName, StringComparison.Ordinal));
			if (toolboxControl == null || item == null)
				return JsonSerializer.Serialize(new { success = false, error = "Toolbox item not found: " + typeName });

			toolboxControl.SelectedItem = item;
			toolboxControl.ScrollIntoView(item);
			toolboxControl.UpdateLayout();

			if (!(DesignerToolboxHitTest.FindRealizedContainer(toolboxControl, item) is FrameworkElement container))
				return JsonSerializer.Serialize(new { success = false, error = "Toolbox row has no realized container (not scrolled into view?): " + typeName });

			container.BringIntoView();
			toolboxControl.UpdateLayout();

			if (!DesignerToolboxHitTest.WaitUntilHitTestableAt(toolboxControl, container))
				return JsonSerializer.Serialize(new { success = false, error = "Toolbox row never became hit-testable at its own layout position (compositor did not catch up): " + typeName });

			return JsonSerializer.Serialize(GetScreenBounds(container));
		}

		/// <summary>
		/// Same idea as <see cref="QueryToolboxItemBounds"/>, but for an already-placed element on
		/// the active design surface - the drop target for a synthetic drag. Unlike the live
		/// in-process version, the element's rendered position now comes straight from the DDP
		/// tree (<see cref="WpfSurfaceDesignerControl.ScreenBoundsOf(string)"/>) rather than a live
		/// FrameworkElement's own PointToScreen.
		/// </summary>
		[DevFlowAction("od.wpf-designer.query-element-screen-bounds", Description = "Get the real on-screen bounds of a named element in the active WPF designer, for driving a synthetic mouse drag")]
		public static string QueryElementScreenBounds(string elementName)
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			if (surface?.State?.Accepted != true)
				return JsonSerializer.Serialize(new { success = false, error = "WPF designer is not loaded" });

			var node = surface.FindNodeByName(elementName);
			if (node == null || surface.ScreenBoundsOf(node.Id) is not { } bounds)
				return JsonSerializer.Serialize(new { success = false, error = "Designer element not found: " + elementName });

			return JsonSerializer.Serialize(DesignerSurfaceGeometryProbe.ScreenBoundsToJson(bounds));
		}

		static object GetScreenBounds(FrameworkElement element)
		{
			var bounds = DesignerSurfaceGeometryProbe.ScreenBoundsOf(element, element.RenderSize);
			// Raw DevFlow press/drag-move/release endpoints feed their coordinates straight
			// to cliclick on macOS. LibreWPF can expose client-relative PointToScreen values
			// while its portable presentation source is active, so calibrate both corners to
			// the real NSWindow content origin just as WpfAgentService does for element taps.
			// Without this, the reported Toolbox row is shifted by the main-window origin and
			// a real drag never even raises the Toolbox's PreviewMouseDown handler.
			if (OperatingSystem.IsMacOS()
				&& Window.GetWindow(element) is { } window
				&& MacOSWindowOrigin.TryGetContentOrigin() is { } nativeOrigin)
			{
				var reportedOrigin = window.PointToScreen(new Point());
				var delta = new Vector(nativeOrigin.X - reportedOrigin.X, nativeOrigin.Y - reportedOrigin.Y);
				bounds.Offset(delta.X, delta.Y);
			}
			return DesignerSurfaceGeometryProbe.ScreenBoundsToJson(bounds);
		}

		/// <summary>
		/// Mirrors what actually happens when a user drags a SharedToolboxItem from the Toolbox onto
		/// the design surface, but calls <see cref="WpfSurfaceDesignerControl.AddElementAsync"/>
		/// directly (design/add-element) instead of simulating DragDrop/mouse events, since DevFlow
		/// has no synthetic-drag primitive and the real drag path is mouse-coordinate driven, not
		/// something a test can address deterministically. Builds the same
		/// <see cref="DesignerToolboxItemInfo"/> a real drop's DataObject now carries
		/// (WpfToolbox.BuildToolboxItemInfo), so this exercises the identical child-side type
		/// resolution a real drag would.
		/// </summary>
		[DevFlowAction("od.wpf-designer.toolbox.drop", Description = "Create a control (mirroring a toolbox drag-drop) and insert it into a container element in the active WPF designer, without needing simulated mouse input")]
		public static async Task<string> DropToolboxItem(string typeName, string containerElementName = null, string elementName = null, double width = 100, double height = 25)
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			if (surface?.State?.Accepted != true)
				return JsonSerializer.Serialize(new { success = false, error = "WPF designer is not loaded" });

			var type = ResolveControlType(typeName);
			if (type == null)
				return JsonSerializer.Serialize(new { success = false, error = "Could not resolve control type: " + typeName });

			string parentId;
			if (!string.IsNullOrEmpty(containerElementName)) {
				var container = surface.FindNodeByName(containerElementName);
				if (container == null)
					return JsonSerializer.Serialize(new { success = false, error = "Container element not found: " + containerElementName });
				parentId = container.Id;
			} else {
				parentId = surface.OutlineRoot?.Id ?? "";
			}

			var item = WpfToolbox.BuildToolboxItemInfo(type);
			DesignerSessionState state;
			try {
				state = await surface.AddElementAsync(parentId, item, elementName ?? "", 0, 0);
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.Message });
			}
			if (state?.Accepted != true)
				return JsonSerializer.Serialize(new { success = false, error = state?.Error });
			await surface.WhenIdleAsync();

			var createdName = string.IsNullOrEmpty(elementName) ? null : elementName;
			var created = createdName != null ? surface.FindNodeByName(createdName) : null;
			return JsonSerializer.Serialize(new {
				success = true,
				createdTypeName = created?.Type ?? type.Name,
				createdName = created?.Name,
				containerName = surface.FindNodeByName(containerElementName ?? "")?.Name ?? containerElementName
			});
		}

		/// <summary>
		/// Historical no-op, kept for callers that still invoke it defensively after a real
		/// toolbox-drag-drop or a batch of Properties-pad edits: the in-process designer used to
		/// leave an unfinished ChangeGroup open on its undo transaction stack after certain
		/// mutations (see this technote's Phase 0 notes), requiring an explicit flush before a
		/// save would see the change. Each design/* RPC to the out-of-process child now commits
		/// (or rejects) its own mutation synchronously - there is no lingering client-side
		/// transaction to flush anymore, so this always reports committed = 0.
		/// </summary>
		[DevFlowAction("od.wpf-designer.flush-pending-transaction", Description = "No-op under the out-of-process WPF designer (kept for backward-compatible callers) - every design/* mutation now commits synchronously, so there is never a pending transaction to flush")]
		public static string FlushPendingTransaction()
		{
			var viewContent = FindWpfViewContent();
			if (viewContent?.SurfaceControl?.State?.Accepted != true)
				return JsonSerializer.Serialize(new { success = false, error = "WPF designer is not loaded" });

			return JsonSerializer.Serialize(new { success = true, committed = 0 });
		}

		static Type ResolveControlType(string typeName)
		{
			if (string.IsNullOrEmpty(typeName))
				return null;

			var type = Type.GetType(typeName);
			if (type != null)
				return type;

			foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies()) {
				type = assembly.GetType(typeName, throwOnError: false);
				if (type != null)
					return type;
			}

			// Bare simple name (e.g. "Button" instead of "System.Windows.Controls.Button") -
			// try the namespace most toolbox controls actually live in before giving up.
			if (!typeName.Contains(".")) {
				type = typeof(Button).Assembly.GetType("System.Windows.Controls." + typeName, throwOnError: false);
				if (type != null)
					return type;
			}

			return null;
		}

		// Descriptor names are binding-path-safe; callers address rows by their protocol name.
		static bool IsPropertyItem(PropertyItem candidate, string propertyName)
			=> candidate.PropertyName == propertyName
				|| (candidate.PropertyDescriptor as WpfSurfacePropertyDescriptor)?.ProtocolName == propertyName;

		[DevFlowAction("od.wpf-designer.properties-pad.get", Description = "Read a property's current value from the real Xceed Properties pad row of the selected WPF design item, without changing the document (select the element first)")]
		public static string GetPropertyThroughPropertiesPad(string propertyName)
		{
			var grid = PropertyPadGrid;
			if (grid == null)
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad is not available" });
			if (!(grid.SelectedObject is WpfSurfaceElementPropertyAdapter selectedObject))
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad has no selected WPF design item" });

			var item = grid.Properties?.OfType<PropertyItem>()
				.FirstOrDefault(candidate => IsPropertyItem(candidate, propertyName));
			if (item == null)
				return JsonSerializer.Serialize(new {
					success = false,
					error = "Properties pad property not found: " + propertyName,
					propertyCount = grid.Properties?.Count ?? 0
				});

			var value = item.Value;
			return JsonSerializer.Serialize(new {
				success = true,
				selectedName = selectedObject.GetComponentName(),
				propertyName = item.PropertyName,
				isReadOnly = item.PropertyDescriptor?.IsReadOnly == true,
				valueType = value?.GetType().FullName,
				value = value?.ToString()
			});
		}

		[DevFlowAction("od.wpf-designer.suggested-actions", Description = "Open the light bulb of the selected element and list its rows; with <property> and <value> edit that row, with <bindProperty> bind that property to <bindPath> on the Binding tab (no path: remove the binding)")]
		public static async Task<string> UseSuggestedActions(string property = "", string value = "", string bindProperty = "", string bindPath = "")
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			if (surface?.State?.Accepted != true)
				return Failure("WPF designer is not loaded");
			var actions = surface.SuggestedActions;
			if (!actions.IsOpen && !actions.Open())
				return Failure("The selection has no light bulb");
			PropertyItem[] Rows() => actions.Grid.Properties.OfType<PropertyItem>().ToArray();
			var names = Rows().Select(row => row.PropertyName).ToArray();
			var sequence = surface.PropertyEditSequence;
			if (property.Length > 0) {
				if (Rows().FirstOrDefault(row => IsPropertyItem(row, property)) is not { } item)
					return Failure("The light bulb has no row " + property);
				item.Value = item.PropertyType == typeof(string) ? value : TypeDescriptor.GetConverter(item.PropertyType).ConvertFromInvariantString(value);
			} else if (bindProperty.Length > 0 && !actions.InputBinding(bindProperty, bindPath.Length == 0 ? null : bindPath))
				return Failure("The Binding tab does not offer that");
			var outcome = await surface.WaitForPropertyEditsAsync(sequence);
			await surface.WhenIdleAsync();
			return JsonSerializer.Serialize(new { success = property.Length + bindProperty.Length == 0 || outcome?.Accepted == true, error = outcome?.Error, rows = names, open = actions.IsOpen });
		}

		[DevFlowAction("od.wpf-designer.properties-pad.edit", Description = "Edit a property through the real Xceed Properties pad PropertyItem; does not access the DDP property list directly")]
		public static async Task<string> EditPropertyThroughPropertiesPad(string propertyName, string value)
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			var grid = PropertyPadGrid;
			if (surface == null || grid == null)
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad is not available" });
			if (!(grid.SelectedObject is WpfSurfaceElementPropertyAdapter selectedObject))
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad has no selected WPF design item" });

			// Use the PropertyItem generated and owned by the visible Xceed PropertyGrid. Setting its
			// Value exercises the pad's normal binding -> PropertyDescriptor -> designer adapter path;
			// deliberately do not call WpfSurfaceHostClient.SetPropertyAsync directly here.
			var item = grid.Properties?.OfType<PropertyItem>()
				.FirstOrDefault(candidate => IsPropertyItem(candidate, propertyName));
			if (item == null)
				return JsonSerializer.Serialize(new {
					success = false,
					error = "Properties pad property not found: " + propertyName,
					propertyCount = grid.Properties?.Count ?? 0,
					propertyNames = grid.Properties?.Cast<object>().Select(candidate =>
						(candidate as PropertyItem)?.PropertyName ?? candidate?.GetType().FullName).ToArray()
				});
			if (item.PropertyDescriptor?.IsReadOnly == true)
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad property is read-only: " + propertyName });

			var before = item.Value;
			var propertyEditSequence = surface.PropertyEditSequence;
			object convertedValue;
			try {
				var converter = item.PropertyDescriptor?.Converter;
				convertedValue = item.PropertyType == typeof(object) || item.PropertyType == typeof(string)
					? value
					: converter != null && converter.CanConvertFrom(typeof(string))
					? converter.ConvertFrom(null, CultureInfo.InvariantCulture, value)
					: TypeDescriptor.GetConverter(item.PropertyType).ConvertFromInvariantString(value);
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.Message });
			}

			item.Value = convertedValue;
			var outcome = await surface.WaitForPropertyEditsAsync(propertyEditSequence);
			var editError = outcome?.Error;
			// The old PropertyItem can retain its pre-edit snapshot until Xceed processes the
			// selection refresh. Read a fresh adapter after acceptance so DevFlow reports any
			// host normalization, rather than echoing the submitted value.
			object? after = item.Value;
			if (outcome is { Accepted: true } && surface.SelectedPropertyAdapter is { } acceptedAdapter) {
				var accepted = TypeDescriptor.GetProperties(acceptedAdapter).Cast<PropertyDescriptor>()
					.FirstOrDefault(candidate => candidate.Name == item.PropertyName
						|| candidate is WpfSurfacePropertyDescriptor descriptor && descriptor.ProtocolName == propertyName);
				if (accepted != null)
					after = accepted.GetValue(acceptedAdapter);
			}

			// The descriptor definition's binding to the selected object has
			// ValidatesOnExceptions=true (DescriptorPropertyDefinition.CreateValueBinding), so if
			// its own SetValue - which calls
			// WpfSurfaceElementPropertyAdapter.SetProperty, i.e. the real design/set-property RPC -
			// throws, WPF's binding engine swallows it into a validation error rather than letting
			// it propagate here. `after` still reflects the target-side DP's own local value
			// regardless, so a caller checking only before/after cannot tell a real commit from a
			// silently-failed one. Surface that explicitly instead of assuming success.
			var bindingError = DesignerSurfaceGeometryProbe.ValueBindingError(item, PropertyItem.ValueProperty);

			var noOp = outcome == null && String.Equals(before?.ToString(), convertedValue?.ToString(), StringComparison.Ordinal);
			return JsonSerializer.Serialize(new {
				success = bindingError == null && editError == null && (outcome != null || noOp),
				error = bindingError ?? editError ?? (outcome == null && !noOp ? "Properties pad did not submit an edit." : null),
				selectedName = selectedObject.GetComponentName(),
				propertyName = item.PropertyName,
				propertyItemType = item.GetType().FullName,
				editorType = item.Editor?.GetType().FullName,
				before = before?.ToString(),
				after = after?.ToString()
			});
		}

		[DevFlowAction("od.wpf-designer.properties-pad.edit-items", Description = "Click a collection row's real \"…\" button and apply an edit script to the collection dialog's model instead of the modal dialog: ';'-separated add:<afterIndex>:<text>, add-checkbox:<afterIndex>:<text> and add-combo:<afterIndex>:<text> for a DataGrid Columns row, remove:<i>, up:<i>, down:<i>, rename:<i>:<text>, or 'cancel'")]
		public static async Task<string> EditItemsThroughPropertiesPad(string propertyName, string script)
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			var grid = PropertyPadGrid;
			if (surface == null || grid?.SelectedObject is not WpfSurfaceElementPropertyAdapter)
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad has no selected WPF design item" });
			var item = grid.Properties?.OfType<PropertyItem>().FirstOrDefault(candidate => IsPropertyItem(candidate, propertyName));
			var button = (item?.Editor as DockPanel)?.Children.OfType<Button>()
				.FirstOrDefault(candidate => candidate.Name == WpfItemsCollectionEditor.EditButtonName);
			if (button == null || !button.IsEnabled)
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad did not render an enabled items editor button: " + propertyName });
			var sequence = surface.PropertyEditSequence;
			var result = CollectionItemsEditing.RunScriptedEdit(button, script);
			var error = result.Success && result.Committed ? (await surface.WaitForPropertyEditsAsync(sequence))?.Error : null;
			return result.Success && error == null
				? JsonSerializer.Serialize(new { success = true, before = result.Before, after = result.After, committed = result.Committed })
				: JsonSerializer.Serialize(new { success = false, error = result.Error ?? error });
		}

		[DevFlowAction("od.wpf-designer.properties-pad.edit-tree-items", Description = "Click a TreeView Items row's real tree editor button and apply a test script: rename:<rootIndex>:<text>, add-child:<rootIndex>:<text>, add:<ignored>:<text>, remove:<rootIndex>, or cancel")]
		public static async Task<string> EditTreeItemsThroughPropertiesPad(string propertyName, string script)
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			var grid = PropertyPadGrid;
			if (surface == null || grid?.SelectedObject is not WpfSurfaceElementPropertyAdapter)
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad has no selected WPF design item" });
			var item = grid.Properties?.OfType<PropertyItem>().FirstOrDefault(candidate => IsPropertyItem(candidate, propertyName));
			var button = (item?.Editor as DockPanel)?.Children.OfType<Button>()
				.FirstOrDefault(candidate => candidate.Name == WpfTreeItemsEditor.EditButtonName);
			if (button == null || !button.IsEnabled)
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad did not render an enabled tree items editor button: " + propertyName });
			var sequence = surface.PropertyEditSequence;
			var result = TreeItemsEditing.RunScriptedEdit(button, script);
			var error = result.Success && result.Committed ? (await surface.WaitForPropertyEditsAsync(sequence))?.Error : null;
			return result.Success && error == null
				? JsonSerializer.Serialize(new { success = true, committed = result.Committed })
				: JsonSerializer.Serialize(new { success = false, error = result.Error ?? error });
		}

		[DevFlowAction("od.wpf-designer.properties-pad.edit-brush", Description = "Click a Brush row's real \"…\" button and apply an edit script to the brush editor's model instead of the modal dialog: ';'-separated kind:<Null|Solid|LinearGradient|RadialGradient>, color:<color>, add:<offset>, select:<i>, offset:<i>:<offset>, remove:<i>, reverse, opacity:<0-1>, start/end/center/origin/radius:x,y, mapping:<mode>, spread:<method>, or 'cancel'")]
		public static async Task<string> EditBrushThroughPropertiesPad(string propertyName, string script)
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			var grid = PropertyPadGrid;
			if (surface == null || grid?.SelectedObject is not WpfSurfaceElementPropertyAdapter)
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad has no selected WPF design item" });
			var item = grid.Properties?.OfType<PropertyItem>().FirstOrDefault(candidate => IsPropertyItem(candidate, propertyName));
			var button = (item?.Editor as DockPanel)?.Children.OfType<Button>()
				.FirstOrDefault(candidate => candidate.Name == WpfBrushEditor.EditButtonName);
			if (button == null || !button.IsEnabled)
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad did not render an enabled brush editor button: " + propertyName });
			var sequence = surface.PropertyEditSequence;
			var result = BrushEditing.RunScriptedEdit(button, script);
			var error = result.Success && result.Committed ? (await surface.WaitForPropertyEditsAsync(sequence))?.Error : null;
			return result.Success && error == null
				? JsonSerializer.Serialize(new { success = true, before = result.Before, after = result.After, committed = result.Committed })
				: JsonSerializer.Serialize(new { success = false, error = result.Error ?? error });
		}

		[DevFlowAction("od.wpf-designer.properties-pad.edit-transform", Description = "Click a Transform row's real \"…\" button (RenderTransform, LayoutTransform) and apply an edit script to the transform editor's model instead of the modal dialog: ';'-separated add:<Rotate|Scale|Skew|Translate>, remove:<i>, up:<i>, down:<i>, select:<i>, set:<i>:<Field>:<value>, or 'cancel'")]
		public static async Task<string> EditTransformThroughPropertiesPad(string propertyName, string script)
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			var grid = PropertyPadGrid;
			if (surface == null || grid?.SelectedObject is not WpfSurfaceElementPropertyAdapter)
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad has no selected WPF design item" });
			var item = grid.Properties?.OfType<PropertyItem>().FirstOrDefault(candidate => IsPropertyItem(candidate, propertyName));
			var button = (item?.Editor as DockPanel)?.Children.OfType<Button>()
				.FirstOrDefault(candidate => candidate.Name == WpfTransformEditor.EditButtonName);
			if (button == null || !button.IsEnabled)
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad did not render an enabled transform editor button: " + propertyName });
			var sequence = surface.PropertyEditSequence;
			var result = TransformEditing.RunScriptedEdit(button, script);
			var error = result.Success && result.Committed ? (await surface.WaitForPropertyEditsAsync(sequence))?.Error : null;
			return result.Success && error == null
				? JsonSerializer.Serialize(new { success = true, before = result.Before, after = result.After, committed = result.Committed })
				: JsonSerializer.Serialize(new { success = false, error = result.Error ?? error });
		}

		[DevFlowAction("od.wpf-designer.properties-pad.pick-resource", Description = "List a resource-reference row's real drop-down ('(none)', then each in-scope resource as {StaticResource key} and {DynamicResource key}), and when <entry> is given select it as a user pick does")]
		public static async Task<string> PickResourceThroughPropertiesPad(string propertyName, string entry = "")
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			var grid = PropertyPadGrid;
			if (surface == null || grid?.SelectedObject is not WpfSurfaceElementPropertyAdapter)
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad has no selected WPF design item" });
			var item = grid.Properties?.OfType<PropertyItem>().FirstOrDefault(candidate => IsPropertyItem(candidate, propertyName));
			if (item?.Editor is not ComboBox { Name: WpfResourceReferenceEditor.ComboName } combo)
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad did not render a resource-reference picker: " + propertyName });
			var items = combo.Items.OfType<string>().ToArray();
			if (!string.IsNullOrEmpty(entry)) {
				if (!items.Contains(entry))
					return JsonSerializer.Serialize(new { success = false, error = "Not offered: " + entry, items });
				var sequence = surface.PropertyEditSequence;
				combo.SelectedItem = entry;
				var outcome = await surface.WaitForPropertyEditsAsync(sequence);
				if (outcome is { Accepted: false })
					return JsonSerializer.Serialize(new { success = false, error = outcome.Error, items, selected = combo.SelectedItem as string });
			}
			return JsonSerializer.Serialize(new { success = true, items, selected = combo.SelectedItem as string });
		}

		[DevFlowAction("od.wpf-designer.properties-pad.suggestions", Description = "Open the drop-down of a text property with known values (FontWeight, Cursor) and list it; <pick> selects an entry as a user pick does and waits for the host")]
		public static async Task<string> SuggestionsOfPropertiesPad(string propertyName, string pick = "")
		{
			if (PropertyPadGrid is not { SelectedObject: WpfSurfaceElementPropertyAdapter } grid)
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad has no selected WPF design item" });
			// The grid makes an editor only for a row in view, so the row is searched for, as in the pad's search box.
			var filter = grid.Filter;
			grid.Filter = propertyName;
			try {
				PropertyItem? item = null;
				for (var attempt = 0; attempt < 40 && item?.Editor == null; attempt++) {
					await Task.Delay(50);
					item = grid.Properties?.OfType<PropertyItem>().FirstOrDefault(candidate => IsPropertyItem(candidate, propertyName));
				}
				if (item?.Editor is not SuggestionComboBox combo)
					return JsonSerializer.Serialize(new { success = false, error = "Properties pad did not render suggestions: " + propertyName, row = item != null, editor = item?.Editor?.GetType().Name,
						grid.IsVisible, grid.IsLoaded, grid.ActualWidth, grid.ActualHeight, type = item?.PropertyDescriptor?.GetType().Name, category = item?.Category });
				var surface = FindWpfViewContent()?.SurfaceControl;
				var sequence = surface?.PropertyEditSequence ?? 0;
				combo.IsDropDownOpen = true;
				await combo.Loading;
				var items = combo.Items.OfType<string>().ToArray();
				var found = items.Contains(pick);
				// What an entry looks like: the preview is in the entry's own text block.
				combo.UpdateLayout();
				var shown = combo.ItemContainerGenerator.ContainerFromItem(pick) is ComboBoxItem entry ? FindTextBlock(entry) : null;
				var preview = shown == null ? null : $"{shown.FontFamily.Source}|{shown.FontWeight}|{shown.FontStyle}|{Decorations(shown.TextDecorations)}";
				// The closed row shows the committed value, so this is the one before the pick.
				var row = Decorations((combo.Template?.FindName("PART_EditableTextBox", combo) as TextBox)?.TextDecorations);
				if (found)
					combo.SelectedItem = pick;
				// The pick is committed when the popup has closed.
				var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
				combo.DropDownClosed += (_, _) => closed.TrySetResult();
				combo.IsDropDownOpen = false;
				await Task.WhenAny(closed.Task, Task.Delay(TimeSpan.FromSeconds(5)));
				if (!found || surface == null)
					return JsonSerializer.Serialize(new { success = pick.Length == 0, items, row, value = item.Value as string });
				var outcome = await surface.WaitForPropertyEditsAsync(sequence);
				return JsonSerializer.Serialize(new { success = outcome is { Accepted: true }, error = outcome?.Error, items, preview });
			} finally {
				grid.Filter = filter;
			}
		}

		static string Decorations(TextDecorationCollection? decorations) => string.Join(",", (decorations ?? new TextDecorationCollection()).Select(line => line.Location));

		static TextBlock? FindTextBlock(DependencyObject root)
		{
			if (root is TextBlock text) return text;
			for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
				if (FindTextBlock(System.Windows.Media.VisualTreeHelper.GetChild(root, i)) is { } found) return found;
			return null;
		}

		[DevFlowAction("od.wpf-designer.properties-pad.edit-boxes", Description = "Unfold a Thickness or CornerRadius row's boxes and type <values> (four, '|'-separated: left|top|right|bottom or clockwise from the top left; empty: only read), commit as Enter does and wait for the host; with <wait> False only until the edit is sent, as a quick user goes on")]
		public static async Task<string> EditBoxesThroughPropertiesPad(string propertyName, string values = "", string wait = "True")
		{
			if (PropertyPadGrid is not { SelectedObject: WpfSurfaceElementPropertyAdapter } grid)
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad has no selected WPF design item" });
			// As for the suggestions: only a row in view has an editor.
			var filter = grid.Filter;
			grid.Filter = propertyName;
			try {
				PropertyItem? item = null;
				for (var attempt = 0; attempt < 40 && item?.Editor == null; attempt++) {
					await Task.Delay(50);
					item = grid.Properties?.OfType<PropertyItem>().FirstOrDefault(candidate => IsPropertyItem(candidate, propertyName));
				}
				if (item?.Editor is not BoxValueEditor editor)
					return JsonSerializer.Serialize(new { success = false, error = "Properties pad did not render boxes: " + propertyName, row = item != null, editor = item?.Editor?.GetType().Name });
				var wasUnfolded = editor.Toggle.IsChecked == true;
				if (!wasUnfolded) {
					editor.Toggle.IsChecked = true;
					editor.Toggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
				}
				await Task.Delay(100);
				var before = editor.Boxes.Select(box => box.Text).ToArray();
				var bounds = editor.Boxes.Select(box => box.TransformToAncestor(editor).TransformBounds(new Rect(box.RenderSize)))
					.Select(box => new[] { box.X, box.Y, box.Width, box.Height }).ToArray();
				string? error = null;
				var typed = values.Split('|');
				if (typed.Length == editor.Boxes.Count) {
					var surface = FindWpfViewContent()?.SurfaceControl;
					var sequence = surface?.PropertyEditSequence ?? 0;
					for (var i = 0; i < typed.Length; i++)
						editor.Boxes[i].Text = typed[i];
					editor.Commit();
					if (wait == "True") {
						var outcome = surface == null ? null : await surface.WaitForPropertyEditsAsync(sequence);
						error = outcome is { Accepted: true } ? null : outcome?.Error ?? "No edit was sent";
					}
				}
				return JsonSerializer.Serialize(new { success = error == null, error, wasUnfolded, before, bounds, width = editor.ActualWidth, height = editor.ActualHeight,
					radius = editor.Preview.CornerRadius.ToString(), inset = editor.Preview.Padding.ToString() });
			} finally {
				grid.Filter = filter;
			}
		}

		[DevFlowAction("od.wpf-designer.properties-pad.edit-grid-tracks", Description = "Unfold a Grid's RowDefinitions or ColumnDefinitions row and use its controls: <operation> text (<value>: all lengths), number or unit (<index>, <value>), insert (after <index>, -1: the add button) or delete (<index>); empty: only read. Waits for the host")]
		public static async Task<string> EditGridTracksThroughPropertiesPad(string propertyName, string operation = "", int index = -1, string value = "")
		{
			if (PropertyPadGrid is not { SelectedObject: WpfSurfaceElementPropertyAdapter } grid)
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad has no selected WPF design item" });
			// As for the suggestions: only a row in view has an editor.
			var filter = grid.Filter;
			grid.Filter = propertyName;
			try {
				PropertyItem? item = null;
				for (var attempt = 0; attempt < 40 && item?.Editor == null; attempt++) {
					await Task.Delay(50);
					item = grid.Properties?.OfType<PropertyItem>().FirstOrDefault(candidate => IsPropertyItem(candidate, propertyName));
				}
				if (item?.Editor is not GridTracksEditor editor)
					return JsonSerializer.Serialize(new { success = false, error = "Properties pad did not render grid tracks: " + propertyName, row = item != null, editor = item?.Editor?.GetType().Name });
				var wasUnfolded = editor.Toggle.IsChecked == true;
				if (!wasUnfolded) {
					editor.Toggle.IsChecked = true;
					Click(editor.Toggle);
				}
				await Task.Delay(100);
				var text = editor.Text.Text;
				var lines = editor.Lines.Select(line => new { number = line.Number.Text, unit = line.Unit.SelectedItem as string, size = line.Size.Text, width = line.Number.ActualWidth }).ToArray();
				string? error = null;
				if (operation.Length > 0) {
					if (operation != "text" && !(operation == "insert" && index == -1) && (index < 0 || index >= editor.Lines.Count))
						return JsonSerializer.Serialize(new { success = false, error = "No such track: " + index });
					var surface = FindWpfViewContent()?.SurfaceControl;
					var sequence = surface?.PropertyEditSequence ?? 0;
					switch (operation) {
						case "text": editor.Text.Text = value; editor.CommitText(); break;
						case "number": editor.Lines[index].Number.Text = value; editor.Commit(); break;
						case "unit": editor.Lines[index].Unit.SelectedItem = value; break;
						case "insert": Click(index < 0 ? editor.Add : editor.Lines[index].Insert); break;
						case "delete": Click(editor.Lines[index].Delete); break;
						default: return JsonSerializer.Serialize(new { success = false, error = "Unknown operation: " + operation });
					}
					var outcome = surface == null ? null : await surface.WaitForPropertyEditsAsync(sequence);
					error = outcome is { Accepted: true } ? null : outcome?.Error ?? "No edit was sent";
				}
				return JsonSerializer.Serialize(new { success = error == null, error, wasUnfolded, text, lines });
			} finally {
				grid.Filter = filter;
			}

			static void Click(System.Windows.Controls.Primitives.ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
		}

		[DevFlowAction("od.wpf-designer.properties-pad.pick-image", Description = "List an ImageSource row's real project-image drop-down, and when <path> is given select that item as a user pick does")]
		public static async Task<string> PickImageThroughPropertiesPad(string propertyName, string path = "")
		{
			var grid = PropertyPadGrid;
			if (grid?.SelectedObject is not WpfSurfaceElementPropertyAdapter)
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad has no selected WPF design item" });
			var item = grid.Properties?.OfType<PropertyItem>().FirstOrDefault(candidate => IsPropertyItem(candidate, propertyName));
			if (item?.Editor is not ComboBox { Name: WpfImageSourceEditor.ComboName } combo)
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad did not render an image-source picker: " + propertyName });
			var items = combo.Items.OfType<string>().ToArray();
			if (!string.IsNullOrEmpty(path)) {
				if (!items.Contains(path))
					return JsonSerializer.Serialize(new { success = false, error = "Not offered: " + path, items });
				// Picking an item queues the property edit for the out-of-process designer (WpfImageSourceEditor's
				// SelectionChanged sets the PropertyItem's Value). Wait for the host to accept it, as the other
				// Properties pad actions do: returning at once let a caller save before the edit reached the document.
				var surface = FindWpfViewContent()?.SurfaceControl;
				var sequence = surface?.PropertyEditSequence ?? 0;
				combo.SelectedItem = path;
				var outcome = surface == null ? null : await surface.WaitForPropertyEditsAsync(sequence);
				if (outcome is { Accepted: false })
					return JsonSerializer.Serialize(new { success = false, error = outcome.Error, items });
				return JsonSerializer.Serialize(new { success = true, items, value = path, accepted = outcome?.Accepted == true });
			}
			return JsonSerializer.Serialize(new { success = true, items, value = item.Value?.ToString() });
		}

		[DevFlowAction("od.wpf-designer.properties-pad.bind-event", Description = "Double-click a WPF event through the live Properties pad adapter: binds the XAML handler attribute if unhandled, then the IDE creates (or finds) the method in the code-behind and opens it. The isolated host never touches project code")]
		public static async Task<string> BindEventThroughPropertiesPad(string eventName)
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			var grid = PropertyPadGrid;
			if (surface == null || grid == null)
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad is not available" });
			if (!(grid.SelectedObject is WpfSurfaceElementPropertyAdapter selectedObject))
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad has no selected WPF design item" });

			var events = TypeDescriptor.GetEvents(selectedObject);
			if (events.Find(eventName, ignoreCase: false) == null)
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad event not found: " + eventName });

			var eventSource = (IPropertyGridEventSource)selectedObject;
			var before = eventSource.GetEventHandler(eventName);
			var sequence = surface.PropertyEditSequence;
			var completion = selectedObject.BindEvent(eventName);
			var outcome = await surface.WaitForPropertyEditsAsync(sequence);
			if (outcome is { Accepted: false })
				return JsonSerializer.Serialize(new { success = false, error = outcome.Error, selectedName = selectedObject.GetComponentName(), eventName, before });
			if (completion == null)
				return JsonSerializer.Serialize(new { success = false, error = "Event binding did not create a handler.", selectedName = selectedObject.GetComponentName(), eventName, before });
			try {
				await completion;
			} catch (Exception exception) {
				return JsonSerializer.Serialize(new { success = false, error = exception.Message, selectedName = selectedObject.GetComponentName(), eventName, before });
			}
			var handler = string.IsNullOrEmpty(before) ? selectedObject.GetEventBindingHandler(eventName) : before;

			return JsonSerializer.Serialize(new {
				success = !string.IsNullOrEmpty(handler),
				selectedName = selectedObject.GetComponentName(),
				eventName,
				before,
				handler
			});
		}

		[DevFlowAction("od.wpf-designer.properties-pad.reset", Description = "Reset a serializable WPF property through the live Properties pad descriptor; uses the same ResetValue path as the Properties pad reset command")]
		public static async Task<string> ResetPropertyThroughPropertiesPad(string propertyName)
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			var grid = PropertyPadGrid;
			if (surface == null || grid == null)
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad is not available" });
			if (!(grid.SelectedObject is WpfSurfaceElementPropertyAdapter selectedObject))
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad has no selected WPF design item" });

			var item = grid.Properties?.OfType<PropertyItem>()
				.FirstOrDefault(candidate => IsPropertyItem(candidate, propertyName));
			if (item?.PropertyDescriptor == null)
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad property not found: " + propertyName });
			if (!item.PropertyDescriptor.CanResetValue(selectedObject))
				return JsonSerializer.Serialize(new { success = false, error = "Properties pad property cannot be reset: " + propertyName });

			try {
				var sequence = surface.PropertyEditSequence;
				item.PropertyDescriptor.ResetValue(selectedObject);
				var outcome = await surface.WaitForPropertyEditsAsync(sequence);
				if (outcome is { Accepted: false })
					return JsonSerializer.Serialize(new { success = false, error = outcome.Error });
				return JsonSerializer.Serialize(new {
					success = true,
					selectedName = selectedObject.GetComponentName(),
					propertyName = item.PropertyName
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.Message });
			}
		}

		/// <summary>
		/// The WPF designer registers as a secondary view content alongside the primary AvalonEdit
		/// text view for .xaml files. Both are mounted in the split layout, but this helper still
		/// makes the designer pane active when an action is explicitly aimed at it: active view is
		/// the document/save authority and determines where Toolbox invocations are delivered.
		/// </summary>
		/// <summary>
		/// The live Properties pad's Xceed grid, reached via <c>IPropertyPadHost</c> (Base
		/// project) rather than a compile-time reference to <c>PropertyPad</c>/
		/// <c>PropertyPadViewModel</c> - doc/technotes/ilspy.md "Docking and layout replacement":
		/// the Properties pad's real implementation was migrated to the App project, which this
		/// AddIn (like most) doesn't reference.
		/// </summary>
		static Xceed.Wpf.Toolkit.PropertyGrid.PropertyGrid PropertyPadGrid => (SD.Services.GetService(typeof(IPropertyPadHost)) as IPropertyPadHost)?.Grid;

		static WpfViewContent FindWpfViewContent()
		{
			var active = SD.Workbench.ActiveViewContent;
			if (active == null)
				return null;

			if (active is WpfViewContent activeWpfViewContent)
				return activeWpfViewContent;

			var window = active.WorkbenchWindow;
			if (window != null) {
				for (int i = 0; i < window.ViewContents.Count; i++) {
					if (window.ViewContents[i] is WpfViewContent wpfViewContent) {
						window.SwitchView(i);
						return wpfViewContent;
					}
				}
			}

			// The active document can be a DIFFERENT file the designer itself opened while loading
			// the WPF application definition (App.xaml): that window has no design view of its own,
			// so searching only the active window reported the designer as absent even though its
			// design view was open and loaded. Callers that recovered by reopening the document
			// then drove an open/reload cycle (each reload re-activates App.xaml), so the status
			// never settled - see OpenXamlFile_LoadsDesignerWithToolboxAndOutline's 30s poll
			// timeout in a full-suite run, which passed in isolation. Fall back to the open design
			// view when there is exactly one, which is unambiguous.
			var openDesignViews = SD.Workbench.ViewContentCollection.OfType<WpfViewContent>().ToArray();
			if (openDesignViews.Length != 1)
				return null;

			var owner = openDesignViews[0].WorkbenchWindow;
			if (owner != null) {
				for (int i = 0; i < owner.ViewContents.Count; i++) {
					if (ReferenceEquals(owner.ViewContents[i], openDesignViews[0])) {
						owner.SwitchView(i);
						break;
					}
				}
			}
			return openDesignViews[0];
		}

		static readonly System.Reflection.PropertyInfo UserContentProperty =
			typeof(WpfViewContent).GetProperty("UserContent", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
			?? typeof(WpfViewContent).BaseType?.GetProperty("UserContent", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
			?? typeof(WpfViewContent).BaseType?.BaseType?.GetProperty("UserContent", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

		static string GetLoadErrorIfAny(WpfViewContent viewContent)
		{
			if (UserContentProperty?.GetValue(viewContent) is WpfDocumentError documentError) {
				var textBox = documentError.FindName("additionalInfo") as System.Windows.Controls.TextBox;
				return textBox?.Text ?? "XAML failed to load (no further detail available)";
			}
			return null;
		}

		static string SimpleTypeName(string fullName)
			=> string.IsNullOrEmpty(fullName) ? fullName : fullName.Substring(fullName.LastIndexOf('.') + 1);

		static void CollectOutlineNames(DesignerElementNode node, List<string> names)
		{
			if (node == null)
				return;

			names.Add(string.IsNullOrEmpty(node.Name) ? node.Type : node.Name);
			foreach (var child in node.Children)
				CollectOutlineNames(child, names);
		}

		static string Failure(string error) => DesignerDevFlowResults.Failure(error);

		[DevFlowAction("od.wpf-designer.delete", Description = "Delete the currently selected element in the active WPF designer - mirrors od.winui-designer.delete")]
		public static async Task<string> Delete()
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			if (surface?.State?.Accepted != true)
				return Failure("WPF designer is not loaded");
			DesignerSessionState state;
			try {
				state = await surface.DeleteSelectedAsync()
					?? throw new InvalidOperationException("No element is selected to delete");
			} catch (Exception ex) {
				return Failure(ex.Message);
			}
			if (!state.Accepted)
				return Failure(state.Error);
			await surface.WhenIdleAsync();
			var names = new List<string>();
			if (state.Tree != null)
				CollectOutlineNames(state.Tree, names);
			return JsonSerializer.Serialize(new { success = true, outlineNames = names.ToArray() });
		}

		[DevFlowAction("od.wpf-designer.activate-design", Description = "Make the already-visible WPF Design pane the active drop/command target - mirrors od.winui-designer.activate-design")]
		public static string ActivateDesign()
		{
			var window = SD.Workbench.ActiveViewContent?.WorkbenchWindow;
			if (window == null)
				return Failure("No active document window");
			for (var index = 0; index < window.ViewContents.Count; index++) {
				if (window.ViewContents[index] is WpfViewContent) {
					window.SwitchView(index);
					return JsonSerializer.Serialize(new {
						success = true,
						activeViewType = SD.Workbench.ActiveViewContent?.GetType().FullName
					});
				}
			}
			return Failure("No design view in the active document");
		}

		[DevFlowAction("od.wpf-designer.switch-to-source", Description = "Make the already-visible primary Source pane the active drop/command target - mirrors od.winui-designer.switch-to-source")]
		public static string SwitchToSource()
		{
			var window = SD.Workbench.ActiveViewContent?.WorkbenchWindow;
			if (window == null)
				return Failure("No active document window");
			for (var index = 0; index < window.ViewContents.Count; index++) {
				if (window.ViewContents[index] is not WpfViewContent) {
					window.SwitchView(index);
					return JsonSerializer.Serialize(new {
						success = true,
						activeViewType = SD.Workbench.ActiveViewContent?.GetType().FullName
					});
				}
			}
			return Failure("This document has no non-designer view to switch to");
		}

		/// <summary>
		/// The actions below share the same canvas operations as user input.  Keep failures
		/// deterministic for an operation a host truly cannot provide instead of exposing a
		/// missing action at the automation boundary.
		/// </summary>
		static string NotSupported(string capability)
			=> JsonSerializer.Serialize(new { success = false, supported = false, error = "Not supported by the out-of-process WPF design host: " + capability });

		[DevFlowAction("od.wpf-designer.undo", Description = "Undo the last WPF designer edit - restores the whole document's XAML text as of just before that edit via session/update, matching the WinForms designer's own whole-document undo")]
		public static async Task<string> Undo()
		{
			var viewContent = FindWpfViewContent();
			if (viewContent?.SurfaceControl?.State?.Accepted != true)
				return Failure("WPF designer is not loaded");
			if (!viewContent.CanUndo)
				return JsonSerializer.Serialize(new { success = false, error = "Nothing to undo" });
			viewContent.Undo();
			await viewContent.SurfaceControl.WhenIdleAsync();
			return JsonSerializer.Serialize(new { success = true, canUndo = viewContent.CanUndo, canRedo = viewContent.CanRedo });
		}

		[DevFlowAction("od.wpf-designer.redo", Description = "Redo the last undone WPF designer edit - restores the whole document's XAML text as of just after that edit via session/update, matching the WinForms designer's own whole-document undo")]
		public static async Task<string> Redo()
		{
			var viewContent = FindWpfViewContent();
			if (viewContent?.SurfaceControl?.State?.Accepted != true)
				return Failure("WPF designer is not loaded");
			if (!viewContent.CanRedo)
				return JsonSerializer.Serialize(new { success = false, error = "Nothing to redo" });
			viewContent.Redo();
			await viewContent.SurfaceControl.WhenIdleAsync();
			return JsonSerializer.Serialize(new { success = true, canUndo = viewContent.CanUndo, canRedo = viewContent.CanRedo });
		}

		[DevFlowAction("od.wpf-designer.multi-select", Description = "Set the design-surface selection to the named elements (comma-separated), driving the same Ctrl-click/marquee multi-selection state a real user gesture would")]
		public static async Task<string> MultiSelect(string names)
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			if (surface?.State?.Accepted != true)
				return Failure("WPF designer is not loaded");

			var requested = names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			surface.SetMultiSelection(requested);
			await surface.WhenIdleAsync();
			return DesignerDevFlowResults.Selection(true, surface.SelectedElementIds);
		}

		[DevFlowAction("od.wpf-designer.context-commands", Description = "List the design surface context menu's commands (header path, command, enabled) as opening the menu would evaluate them")]
		public static string GetContextCommands()
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			if (surface == null)
				return Failure("WPF designer is not loaded");
			return JsonSerializer.Serialize(new {
				success = true,
				commands = surface.DescribeContextCommands().Select(entry => new { header = entry.Header, command = entry.Command, enabled = entry.Enabled })
			});
		}

		[DevFlowAction("od.wpf-designer.context-menu-point", Description = "Record the context menu as opened at (x, y) relative to the selected element's design bounds, as a right-click there does, for pointer-dependent commands such as Grid Row/Column units")]
		public static string SetContextMenuPoint(double x, double y)
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			if (surface?.State?.Accepted != true)
				return Failure("WPF designer is not loaded");
			if (surface.SelectedNode is not { } node)
				return Failure("Nothing is selected");
			surface.ContextMenuDesignPoint = new System.Numerics.Vector2((float)(node.X + x), (float)(node.Y + y));
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.wpf-designer.clipboard", Description = "Run the design surface's Edit command (cut|copy|paste) or its designer-local duplicate operation, and report the selection afterwards")]
		public static async Task<string> RunClipboardCommand(string command)
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			if (surface?.State?.Accepted != true)
				return Failure("WPF designer is not loaded");
			var routed = command switch {
				"cut" => System.Windows.Input.ApplicationCommands.Cut,
				"copy" => System.Windows.Input.ApplicationCommands.Copy,
				"paste" => System.Windows.Input.ApplicationCommands.Paste,
				_ => null
			};
			if (command is not ("duplicate" or "paste-here") && routed == null)
				return Failure("Unknown clipboard command: " + command);
			try {
				if (command == "duplicate") {
					var duplicate = await surface.DuplicateSelectionAsync();
					return JsonSerializer.Serialize(new {
						success = duplicate?.Accepted == true,
						error = duplicate?.Accepted == true ? null : duplicate?.Error ?? "duplicate is not available",
						status = surface.StatusText,
						selectedIds = surface.SelectedElementIds
					});
				}
				if (command == "paste-here") {
					var pasted = await surface.PasteAtContextPointAsync();
					return JsonSerializer.Serialize(new {
						success = pasted?.Accepted == true,
						error = pasted?.Accepted == true ? null : pasted?.Error ?? "Paste Here is not available",
						status = surface.StatusText,
						selectedIds = surface.SelectedElementIds
					});
				}
				if (!routed.CanExecute(null, surface))
					return JsonSerializer.Serialize(new { success = false, error = command + " is not available" });
				var lastPaste = surface.LastPasteResult;
				routed.Execute(null, surface);
				await surface.WhenIdleAsync();
				// A copy, cut or paste the host refused is a failure, not a silent no-op.
				var refused = command == "paste"
					? surface.LastPasteResult == lastPaste || surface.LastPasteResult?.Accepted != true
					: !surface.LastCopySucceeded;
				return JsonSerializer.Serialize(new {
					success = !refused,
					error = refused ? (command == "paste" ? surface.LastPasteResult?.Error : surface.StatusText) : null,
					status = surface.StatusText,
					selectedIds = surface.SelectedElementIds
				});
			} catch (Exception exception) {
				return Failure(command + " failed: " + exception.Message);
			}
		}

		[DevFlowAction("od.wpf-designer.context-command", Description = "Run a design surface context menu command through the same path as clicking it; fails when the menu does not offer it or it is disabled")]
		public static async Task<string> InvokeContextCommand(string command)
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			if (surface?.State?.Accepted != true)
				return Failure("WPF designer is not loaded");
			var success = surface.InvokeContextCommand(command);
			await surface.WhenIdleAsync();
			return JsonSerializer.Serialize(new { success, status = surface.StatusText });
		}

		[DevFlowAction("od.wpf-designer.align", Description = "Align every other selected element's edge/center to the primary selection's - mode: left/center/right/top/middle/bottom")]
		public static async Task<string> Align(string mode)
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			if (surface?.State?.Accepted != true)
				return Failure("WPF designer is not loaded");
			surface.AlignSelection(mode);
			await surface.WhenIdleAsync();
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.wpf-designer.distribute", Description = "Distribute the selected elements with equal center-to-center spacing (requires 3+ selected) - axis: horizontal/vertical")]
		public static async Task<string> Distribute(string axis)
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			if (surface?.State?.Accepted != true)
				return Failure("WPF designer is not loaded");
			surface.DistributeSelection(axis);
			await surface.WhenIdleAsync();
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.wpf-designer.match-size", Description = "Resize every other selected element to match the primary selection's size, keeping its own position - mode: width/height/both")]
		public static async Task<string> MatchSize(string mode)
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			if (surface?.State?.Accepted != true)
				return Failure("WPF designer is not loaded");
			surface.MatchSizeSelection(mode);
			await surface.WhenIdleAsync();
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.wpf-designer.nudge", Description = "Nudge the selected elements by a design-space delta, using the same atomic placement path as the arrow-key gesture")]
		public static async Task<string> Nudge(double dx, double dy)
		{
			var surface = FindWpfViewContent()?.SurfaceControl;
			if (surface?.State?.Accepted != true)
				return Failure("WPF designer is not loaded");
			var state = await surface.NudgeSelectionAsync(dx, dy);
			return JsonSerializer.Serialize(new {
				success = state?.Accepted == true,
				error = state?.Error ?? (state == null ? "No movable WPF designer selection" : ""),
				selectedIds = surface.SelectedElementIds
			});
		}

		[DevFlowAction("od.wpf-designer.nudge-then", Description = "Nudge the selected elements and, before the design host has answered, do what the user could do next: undo, delete, save or close")]
		public static async Task<string> NudgeThen(double dx, double dy, string next)
		{
			var viewContent = FindWpfViewContent();
			var surface = viewContent?.SurfaceControl;
			if (viewContent == null || surface?.State?.Accepted != true)
				return Failure("WPF designer is not loaded");
			var window = viewContent.WorkbenchWindow;
			var edit = surface.NudgeSelectionAsync(dx, dy);
			var pending = ((ICSharpCode.SharpDevelop.Workbench.IPendingEdits)viewContent).HasPendingEdits;
			bool? closed = null;
			Task? following = null;
			switch (next) {
				case "undo": viewContent.Undo(); break;
				case "delete": following = surface.DeleteSelectedAsync(); break;
				case "save": ICSharpCode.SharpDevelop.Commands.SaveAllFiles.SaveAll(); break;
				case "close": closed = window.CloseWindow(false); break;
				default: return Failure("Unknown next step: " + next);
			}
			try {
				await edit;
				if (following != null)
					await following;
			} catch (Exception exception) {
				return Failure(exception.Message);
			}
			await surface.WhenIdleAsync();
			return JsonSerializer.Serialize(new { success = true, pending, closed });
		}
	}
}
