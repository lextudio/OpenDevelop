// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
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
using System.Reflection;
using System.Windows;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Dom;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility;

namespace ICSharpCode.WpfDesign.AddIn
{
	/// <summary>
	/// The WPF + WinForms facade over the merged <see cref="SharedToolbox"/> engine: builds
	/// <see cref="SharedToolboxItem"/>s from WPF's popular-controls set, one group per assembly
	/// referenced by the project being designed, and (once FormsDesigner registers
	/// <c>IToolboxService</c>) a Windows Forms group - then activates the "wpf"+"winforms" scopes
	/// so the one shared ListBox shows exactly those categories. Its own public surface
	/// (<see cref="ISharedToolboxHost.ToolboxControl"/>, <see cref="AddProjectControlsAsync"/>) carries only
	/// neutral toolbox DTOs: the WPF designer engine runs in the out-of-process surface host, and
	/// this add-in holds no reference to it.
	/// </summary>
	public class WpfToolbox : ISharedToolboxHost
	{
		const string WinFormsControlsCategory = "Windows Forms";
		const string WpfScope = "wpf";
		const string WinFormsScope = "winforms";

		static WpfToolbox instance;

		public static WpfToolbox Instance {
			get {
				SD.MainThread.VerifyAccess();
				return instance ?? (instance = new WpfToolbox());
			}
		}

		// The groups of Visual Studio, both in alphabetical order. All also has the few that only this Toolbox offers.
		static readonly Type[] CommonControls = {
			typeof(System.Windows.Controls.Border),
			typeof(System.Windows.Controls.Button),
			typeof(System.Windows.Controls.CheckBox),
			typeof(System.Windows.Controls.ComboBox),
			typeof(System.Windows.Controls.DataGrid),
			typeof(System.Windows.Controls.Grid),
			typeof(System.Windows.Controls.Image),
			typeof(System.Windows.Controls.Label),
			typeof(System.Windows.Controls.ListBox),
			typeof(System.Windows.Controls.RadioButton),
			typeof(System.Windows.Shapes.Rectangle),
			typeof(System.Windows.Controls.StackPanel),
			typeof(System.Windows.Controls.TabControl),
			typeof(System.Windows.Controls.TextBlock),
			typeof(System.Windows.Controls.TextBox),
		};

		static readonly Type[] AllControls = {
			typeof(System.Windows.Controls.Border),
			typeof(System.Windows.Controls.Button),
			typeof(System.Windows.Controls.Calendar),
			typeof(System.Windows.Controls.Canvas),
			typeof(System.Windows.Controls.CheckBox),
			typeof(System.Windows.Controls.ComboBox),
			typeof(System.Windows.Controls.ContentControl),
			typeof(System.Windows.Controls.DataGrid),
			typeof(System.Windows.Controls.DatePicker),
			typeof(System.Windows.Controls.DockPanel),
			typeof(System.Windows.Controls.DocumentViewer),
			typeof(System.Windows.Shapes.Ellipse),
			typeof(System.Windows.Controls.Expander),
			typeof(System.Windows.Controls.Frame),
			typeof(System.Windows.Controls.Grid),
			typeof(System.Windows.Controls.GridSplitter),
			typeof(System.Windows.Controls.GroupBox),
			typeof(System.Windows.Controls.Image),
			typeof(System.Windows.Controls.InkCanvas),
			typeof(System.Windows.Controls.Label),
			typeof(System.Windows.Shapes.Line),
			typeof(System.Windows.Controls.ListBox),
			typeof(System.Windows.Controls.ListView),
			typeof(System.Windows.Controls.MediaElement),
			typeof(System.Windows.Controls.Menu),
			typeof(System.Windows.Controls.PasswordBox),
			typeof(System.Windows.Shapes.Path),
			typeof(System.Windows.Shapes.Polyline),
			typeof(System.Windows.Controls.ProgressBar),
			typeof(System.Windows.Controls.RadioButton),
			typeof(System.Windows.Shapes.Rectangle),
			typeof(System.Windows.Controls.RichTextBox),
			typeof(System.Windows.Controls.Primitives.ScrollBar),
			typeof(System.Windows.Controls.ScrollViewer),
			typeof(System.Windows.Controls.Separator),
			typeof(System.Windows.Controls.Slider),
			typeof(System.Windows.Controls.StackPanel),
			typeof(System.Windows.Controls.Primitives.StatusBar),
			typeof(System.Windows.Controls.TabControl),
			typeof(System.Windows.Controls.TextBlock),
			typeof(System.Windows.Controls.TextBox),
			typeof(System.Windows.Controls.ToolBar),
			typeof(System.Windows.Controls.Primitives.ToolBarPanel),
			typeof(System.Windows.Controls.ToolBarTray),
			typeof(System.Windows.Controls.TreeView),
			typeof(System.Windows.Controls.Viewbox),
			typeof(System.Windows.Controls.Viewport3D),
			typeof(System.Windows.Controls.WebBrowser),
			typeof(System.Windows.Forms.Integration.WindowsFormsHost),
			typeof(System.Windows.Controls.WrapPanel),
		};

		public WpfToolbox()
		{
			AddGroup(DesignerText.Get("WpfDesign.Toolbox.CommonControls", "Common WPF Controls"), CommonControls);
			AddGroup(DesignerText.Get("WpfDesign.Toolbox.AllControls", "All WPF Controls"), AllControls);

			// Registered here (not by FormsDesigner) so neither AddIn needs a compile-time
			// reference to the other - see ISharedToolboxHost's own doc comment.
			SD.Services.AddService(typeof(ISharedToolboxHost), this);
		}

		void AddGroup(string name, Type[] controls)
			=> SharedToolbox.Instance.AddItems(controls.Select(type => CreateWpfItem(name, type)).Prepend(new SharedToolboxItem(name, "Pointer", WpfScope,
				icon: IconService.GetImageSource("Icons.16x16.FormsDesigner.PointerIcon"),
				onActivated: ClearSelectedWinFormsTool)).ToList());

		/// <summary>The icon of an element in the Document Outline. For a control of the project only the Toolbox knows that it is a
		/// user control: the element has just the name of its class, and there is no icon of that name.</summary>
		internal static System.Windows.Media.ImageSource GetIcon(ICSharpCode.SharpDevelop.Designer.Remote.DesignerElementNode node)
			=> new[] { WpfScope }.Concat(projectScopes).SelectMany(SharedToolbox.Instance.Items).FirstOrDefault(item => item.Payload != null && item.DisplayName == node.Type)?.Icon ?? DesignerTypeIcons.GetIcon(node);

		SharedToolboxItem CreateWpfItem(string categoryName, Type componentType)
		{
			var item = BuildToolboxItemInfo(componentType);
			return new SharedToolboxItem(categoryName, componentType.Name, WpfScope,
				// The same VS glyph the WinUI/Uno, GTK and MewUI toolboxes use for this control;
				// without one the row rendered with an empty icon slot.
				// A project's own control has no glyph of its own name; a UserControl still reads as one.
				icon: DesignerTypeIcons.GetIcon(componentType.Name,
					typeof(System.Windows.Controls.UserControl).IsAssignableFrom(componentType) ? "UserControl" : DesignerTypeIcons.FallbackIconName),
				payload: item,
				packDragData: data => {
					data.SetData(typeof(Type), componentType);
					data.SetData("ComponentTypeName", componentType.FullName);
					// DDP-shaped toolbox payload for WpfSurfaceDesignerControl's drop handler
					// (the out-of-process cutover, see wpf-designer.md): the child resolves types
					// through its own SurfaceTypeFinder.GetType(xamlNamespace, typeName), so this
					// carries a real XAML namespace string rather than a live System.Type.
					data.SetData(typeof(ICSharpCode.SharpDevelop.Designer.Remote.DesignerToolboxItemInfo), item);
				},
				onActivated: ClearSelectedWinFormsTool);
		}

		const string WinFormsDataCategory = "Windows Forms Data";
		const string WinFormsComponentsCategory = "Windows Forms Components";
		const string WinFormsPrintingCategory = "Windows Forms Printing";

		// The full standard WinForms toolbox set, in the same categories and order the original
		// SharpDevelop showed - it is literally the catalog shipped as
		// data/options/SharpDevelopControlLibrary.sdcl, which this pad had never used: the pad
		// used to hardcode ten "popular" controls, so MenuStrip/ToolStrip/StatusStrip, the
		// dialogs, Timer/ImageList and the whole Data/Components/Printing groups were simply
		// absent.
		//
		// Entries are TYPE NAMES, not typeof(...), on purpose: this process loads the portable
		// LibreWinForms System.Windows.Forms, which implements a subset (DateTimePicker,
		// MonthCalendar, NotifyIcon, BindingSource, ... are missing there), and several component
		// entries live in optional runtime assemblies (System.IO.Ports, System.Diagnostics.EventLog,
		// ...). A typeof() reference would not compile against the fork; resolving by name lets
		// every entry the running framework actually provides show up and silently skips the rest,
		// so the same list serves both backends.
		//
		// Dragged items are routed through the real System.Drawing.Design.IToolboxService
		// (registered by FormsDesigner into SD.Services - see DesignerViewContent.cs's own doc
		// comment) rather than the WPF drop payload, since it's WinForms'
		// ParentControlDesigner.OnDragEnter/OnDragDrop that actually creates the component on a
		// WinForms DesignSurface. Each type gets its own System.Drawing.Design.ToolboxItem,
		// created once and registered with the toolbox service up front (AddToolboxItem) - the
		// drop side's DeserializeToolboxItem only accepts items it already knows about.
		static readonly (string Category, string TypeName)[] WinFormsToolboxCatalog = {
			(WinFormsControlsCategory, "System.Windows.Forms.Button"),
			(WinFormsControlsCategory, "System.Windows.Forms.CheckBox"),
			(WinFormsControlsCategory, "System.Windows.Forms.ComboBox"),
			(WinFormsControlsCategory, "System.Windows.Forms.Label"),
			(WinFormsControlsCategory, "System.Windows.Forms.RadioButton"),
			(WinFormsControlsCategory, "System.Windows.Forms.TextBox"),
			(WinFormsControlsCategory, "System.Windows.Forms.CheckedListBox"),
			(WinFormsControlsCategory, "System.Windows.Forms.DateTimePicker"),
			(WinFormsControlsCategory, "System.Windows.Forms.DomainUpDown"),
			(WinFormsControlsCategory, "System.Windows.Forms.FlowLayoutPanel"),
			(WinFormsControlsCategory, "System.Windows.Forms.GroupBox"),
			(WinFormsControlsCategory, "System.Windows.Forms.HScrollBar"),
			(WinFormsControlsCategory, "System.Windows.Forms.LinkLabel"),
			(WinFormsControlsCategory, "System.Windows.Forms.ListBox"),
			(WinFormsControlsCategory, "System.Windows.Forms.ListView"),
			(WinFormsControlsCategory, "System.Windows.Forms.MaskedTextBox"),
			(WinFormsControlsCategory, "System.Windows.Forms.MonthCalendar"),
			(WinFormsControlsCategory, "System.Windows.Forms.NumericUpDown"),
			(WinFormsControlsCategory, "System.Windows.Forms.Panel"),
			(WinFormsControlsCategory, "System.Windows.Forms.PictureBox"),
			(WinFormsControlsCategory, "System.Windows.Forms.ProgressBar"),
			(WinFormsControlsCategory, "System.Windows.Forms.PropertyGrid"),
			(WinFormsControlsCategory, "System.Windows.Forms.RichTextBox"),
			(WinFormsControlsCategory, "System.Windows.Forms.SplitContainer"),
			(WinFormsControlsCategory, "System.Windows.Forms.TabControl"),
			(WinFormsControlsCategory, "System.Windows.Forms.TableLayoutPanel"),
			(WinFormsControlsCategory, "System.Windows.Forms.ToolTip"),
			(WinFormsControlsCategory, "System.Windows.Forms.TrackBar"),
			(WinFormsControlsCategory, "System.Windows.Forms.TreeView"),
			(WinFormsControlsCategory, "System.Windows.Forms.VScrollBar"),
			(WinFormsControlsCategory, "System.Windows.Forms.WebBrowser"),
			(WinFormsControlsCategory, "System.Windows.Forms.ContextMenuStrip"),
			(WinFormsControlsCategory, "System.Windows.Forms.MenuStrip"),
			(WinFormsControlsCategory, "System.Windows.Forms.StatusStrip"),
			(WinFormsControlsCategory, "System.Windows.Forms.ToolStrip"),
			(WinFormsControlsCategory, "System.Windows.Forms.ToolStripContainer"),
			(WinFormsControlsCategory, "System.Windows.Forms.ColorDialog"),
			(WinFormsControlsCategory, "System.Windows.Forms.ErrorProvider"),
			(WinFormsControlsCategory, "System.Windows.Forms.FontDialog"),
			(WinFormsControlsCategory, "System.Windows.Forms.FolderBrowserDialog"),
			(WinFormsControlsCategory, "System.Windows.Forms.ImageList"),
			(WinFormsControlsCategory, "System.Windows.Forms.HelpProvider"),
			(WinFormsControlsCategory, "System.Windows.Forms.OpenFileDialog"),
			(WinFormsControlsCategory, "System.Windows.Forms.SaveFileDialog"),
			(WinFormsControlsCategory, "System.Windows.Forms.Timer"),

			(WinFormsDataCategory, "System.Windows.Forms.BindingNavigator"),
			(WinFormsDataCategory, "System.Windows.Forms.BindingSource"),
			(WinFormsDataCategory, "System.Windows.Forms.DataGridView"),
			(WinFormsDataCategory, "System.Data.DataSet"),
			(WinFormsDataCategory, "System.Data.DataView"),

			(WinFormsComponentsCategory, "System.ComponentModel.BackgroundWorker"),
			(WinFormsComponentsCategory, "System.Diagnostics.EventLog"),
			(WinFormsComponentsCategory, "System.IO.FileSystemWatcher"),
			(WinFormsComponentsCategory, "System.Windows.Forms.NotifyIcon"),
			(WinFormsComponentsCategory, "System.Diagnostics.PerformanceCounter"),
			(WinFormsComponentsCategory, "System.Diagnostics.Process"),
			(WinFormsComponentsCategory, "System.IO.Ports.SerialPort"),

			(WinFormsPrintingCategory, "System.Windows.Forms.PageSetupDialog"),
			(WinFormsPrintingCategory, "System.Windows.Forms.PrintDialog"),
			(WinFormsPrintingCategory, "System.Drawing.Printing.PrintDocument"),
			(WinFormsPrintingCategory, "System.Windows.Forms.PrintPreviewControl"),
			(WinFormsPrintingCategory, "System.Windows.Forms.PrintPreviewDialog"),
		};

		/// <summary>The entries that are in NuGet packages of their own. The IDE need not have them: they are always shown, and the design host
		/// names the package when the project lacks it.</summary>
		static readonly HashSet<string> WinFormsPackageComponents = new() {
			"System.Diagnostics.EventLog", "System.Diagnostics.PerformanceCounter", "System.IO.Ports.SerialPort"
		};

		/// <summary>Resolves a catalog entry's type against the WinForms assembly this process
		/// actually loaded (and, for the component entries, the rest of the loaded runtime),
		/// returning NULL when the running framework does not provide it - see
		/// <see cref="WinFormsToolboxCatalog"/> for why absence is expected and not an error.</summary>
		static Type ResolveToolboxType(string typeName)
		{
			try {
				return typeof(System.Windows.Forms.Control).Assembly.GetType(typeName, false)
					?? Type.GetType(typeName, false)
					?? AppDomain.CurrentDomain.GetAssemblies()
						.Select(assembly => {
							try { return assembly.GetType(typeName, false); } catch { return null; }
						})
						.FirstOrDefault(type => type != null);
			} catch (Exception exception) {
				AddInLog.Log.Debug("WpfToolbox.ResolveToolboxType(" + typeName + "): " + exception.Message);
				return null;
			}
		}

		bool winFormsControlsAdded;

		void AddWinFormsControls()
		{
			if (winFormsControlsAdded)
				return;
			var toolboxService = SD.Services.GetService(typeof(System.Drawing.Design.IToolboxService)) as System.Drawing.Design.IToolboxService;
			if (toolboxService == null)
				return;

			winFormsControlsAdded = true;
			var winFormsItems = new List<SharedToolboxItem> {
				new(WinFormsControlsCategory, "Pointer", WinFormsScope,
					icon: IconService.GetImageSource("Icons.16x16.FormsDesigner.PointerIcon"),
					onActivated: ClearSelectedWinFormsTool)
			};
			foreach (var (category, typeName) in WinFormsToolboxCatalog) {
				var t = ResolveToolboxType(typeName);
				var name = typeName[(typeName.LastIndexOf('.') + 1)..];
				if (t == null && !WinFormsPackageComponents.Contains(typeName))
					continue;
				// The name of the type is enough to add it to a form. Made from the type, the item would draw its icon with System.Drawing,
				// whose first use makes a GPU device.
				var toolboxItem = new System.Drawing.Design.ToolboxItem { TypeName = typeName, DisplayName = name };
				toolboxService.AddToolboxItem(toolboxItem);
				winFormsItems.Add(new SharedToolboxItem(category, name, WinFormsScope,
					// Real per-control WinForms toolbox icon, read from the loaded LibreWinForms
					// assembly or the installed Microsoft one (see
					// ICSharpCode.SharpDevelop.Gui.WinFormsToolboxIconProvider).
					icon: WinFormsToolboxIconSource(typeName),
					payload: toolboxItem,
					packDragData: data => data.SetData(typeof(System.Drawing.Design.ToolboxItem), toolboxItem),
					// WPF's own DataObject.SetData(Type, object) and Windows Forms' IDataObject.SetData
					// use the same format-name convention (Type.FullName), and LibreWinForms' portable
					// WindowsFormsHost forwards a WPF drop's data across that boundary format-by-format
					// (CreateFormsDragData) - so a plain WPF DataObject carrying this format is all the
					// WinForms side needs; no OLE marshaling is happening on either side.
					onActivated: () => SetSelectedWinFormsTool(toolboxItem)));
			}
			SharedToolbox.Instance.AddItems(winFormsItems);
		}

		/// <summary>The control's real WinForms toolbox icon as a WPF ImageSource, or null (the
		/// pad then simply shows no icon, as before) when it cannot be resolved.</summary>
		static System.Windows.Media.ImageSource WinFormsToolboxIconSource(string typeName)
		{
			return ICSharpCode.SharpDevelop.Gui.WinFormsToolboxIconProvider.GetImageSource(typeName);
		}

		static bool IsControl(Type t)
		{
			return !t.IsAbstract && !t.IsGenericTypeDefinition && t.IsSubclassOf(typeof(FrameworkElement));
		}

		static readonly WpfProjectControlFinder projectControls = new WpfProjectControlFinder();

		// The page that the Toolbox was last shown for, and the scopes with the controls that its project can use.
		static readonly WeakReference<object> shownFor = new(null);
		static string[] projectScopes = Array.Empty<string>();

		static string ScopeOf(string assemblyName) => WpfScope + ":" + assemblyName.ToLowerInvariant();

		/// <summary>Adds the controls of a project and of its references, one group for each assembly. Only metadata is read, and not on
		/// this thread: the types are loaded by the design host when a control is dropped. Returns the scopes of these groups, for
		/// <see cref="ShowFor"/>: the Toolbox has the controls of all projects whose pages were opened.</summary>
		internal async System.Threading.Tasks.Task<string[]> AddProjectControlsAsync(string projectAssemblyPath, string projectFileName, IEnumerable<string> references)
		{
			var (controls, scopes) = await System.Threading.Tasks.Task.Run(() => {
				var files = ICSharpCode.SharpDevelop.Designer.Remote.DesignerReferencePaths.Find(projectAssemblyPath, projectFileName, references).ToList();
				return (projectControls.FindNew(projectAssemblyPath, files),
					files.Append(projectAssemblyPath).Select(System.IO.Path.GetFileNameWithoutExtension).Select(ScopeOf).Distinct().ToArray());
			});
			if (controls.Count > 0)
				SharedToolbox.Instance.AddItems(controls.Select(control => CreateWpfItem(
					string.Format(DesignerText.Get("WpfDesign.Toolbox.ProjectControls", "{0} Controls"), control.AssemblyName), control)).ToList());
			return scopes;
		}

		/// <summary>The Toolbox with the controls that the project of <paramref name="page"/> can use.</summary>
		internal object ShowFor(object page, string[] scopes)
		{
			shownFor.SetTarget(page);
			projectScopes = scopes;
			return ToolboxControl;
		}

		/// <summary>Shows the controls found by now if the Toolbox still is that of <paramref name="page"/>.</summary>
		internal void Update(object page, string[] scopes)
		{
			if (shownFor.TryGetTarget(out var shown) && shown == page)
				ShowFor(page, scopes);
		}

		// The groups of the projects come before the others, as in Visual Studio, and by their names, not in the order in which the pages were opened.
		static Dictionary<string, int> GroupOrder(IEnumerable<string> projectScopes)
		{
			var own = new[] { WpfScope, WinFormsScope }.SelectMany(SharedToolbox.Instance.Items).Select(item => item.CategoryName).Distinct();
			var projects = projectScopes.SelectMany(SharedToolbox.Instance.Items).Select(item => item.CategoryName).Distinct().OrderBy(name => name, StringComparer.OrdinalIgnoreCase);
			return projects.Concat(own).Distinct().Select((name, index) => (name, index)).ToDictionary(group => group.name, group => group.index);
		}

		SharedToolboxItem CreateWpfItem(string categoryName, ICSharpCode.SharpDevelop.Designer.Remote.ToolboxMetadataDiscovery.ControlInfo componentType)
		{
			var item = BuildToolboxItemInfo(componentType);
			return new SharedToolboxItem(categoryName, componentType.Name, ScopeOf(componentType.AssemblyName),
				icon: DesignerTypeIcons.GetIcon(componentType.Name,
					componentType.IsUserControl ? "UserControl" : DesignerTypeIcons.FallbackIconName),
				payload: item,
				packDragData: data => data.SetData(typeof(ICSharpCode.SharpDevelop.Designer.Remote.DesignerToolboxItemInfo), item));
		}

		/// <summary>Maps a real CLR control type to the DDP <c>DesignerToolboxItemInfo</c> shape
		/// (see designer-common.md's Toolbox section) - specifically its
		/// <c>XamlNamespace</c>/<c>TypeName</c> pair, matching the exact string format
		/// <c>XamlTypeFinder.GetXmlNamespaceFor</c>/<c>GetType</c> already use on the child side:
		/// the standard presentation URI for stock <c>System.Windows</c>/<c>System.Windows.Controls</c>
		/// types (the vast majority of toolbox items), falling back to the same
		/// <c>"clr-namespace:X;assembly=Y"</c> form <c>XamlTypeFinder</c> constructs for anything
		/// else - not a fresh convention invented here.</summary>
		internal static ICSharpCode.SharpDevelop.Designer.Remote.DesignerToolboxItemInfo BuildToolboxItemInfo(Type componentType)
		{
			const string presentationNamespace = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
			var isStockPresentationType = componentType.Namespace == "System.Windows.Controls"
				|| componentType.Namespace == "System.Windows.Controls.Primitives"
				|| componentType.Namespace == "System.Windows"
				|| componentType == typeof(System.Windows.Forms.Integration.WindowsFormsHost);
			var xamlNamespace = isStockPresentationType
				? presentationNamespace
				: $"clr-namespace:{componentType.Namespace};assembly={componentType.Assembly.GetName().Name}";
			return new ICSharpCode.SharpDevelop.Designer.Remote.DesignerToolboxItemInfo {
				Name = componentType.Name,
				DisplayName = componentType.Name,
				TypeName = componentType.Name,
				XamlNamespace = xamlNamespace
			};
		}

		internal static ICSharpCode.SharpDevelop.Designer.Remote.DesignerToolboxItemInfo BuildToolboxItemInfo(ICSharpCode.SharpDevelop.Designer.Remote.ToolboxMetadataDiscovery.ControlInfo componentType)
		{
			return new ICSharpCode.SharpDevelop.Designer.Remote.DesignerToolboxItemInfo {
				Name = componentType.Name,
				DisplayName = componentType.Name,
				TypeName = componentType.Name,
				XamlNamespace = $"clr-namespace:{componentType.Namespace};assembly={componentType.AssemblyName}",
				Filters = componentType.Filters
			};
		}

		static void SetSelectedWinFormsTool(System.Drawing.Design.ToolboxItem item)
		{
			var toolboxService = SD.Services.GetService(typeof(System.Drawing.Design.IToolboxService)) as System.Drawing.Design.IToolboxService;
			toolboxService?.SetSelectedToolboxItem(item);
		}

		static void ClearSelectedWinFormsTool() => SetSelectedWinFormsTool(null);

		public object ToolboxControl => GetToolboxControl(ICSharpCode.SharpDevelop.Designer.Remote.DesignerToolboxFilters.Wpf, projectScopes, projectScopes.Prepend(WpfScope));

		// For the Windows Forms designer, which cannot place WPF controls.
		public object GetToolboxControl(System.Collections.Generic.IReadOnlyList<ICSharpCode.SharpDevelop.Designer.Remote.DesignerToolboxFilterInfo> consumerFilters)
		{
			shownFor.SetTarget(null);
			// Does nothing while the Forms designer has not registered IToolboxService yet, so it is tried each time.
			AddWinFormsControls();
			return GetToolboxControl(consumerFilters, Array.Empty<string>(), new[] { WinFormsScope });
		}

		object GetToolboxControl(System.Collections.Generic.IReadOnlyList<ICSharpCode.SharpDevelop.Designer.Remote.DesignerToolboxFilterInfo> consumerFilters, string[] projectScopes, IEnumerable<string> scopes)
		{
			SharedToolbox.Instance.SetActiveScopes(null, true, GroupOrder(projectScopes), consumerFilters, scopes.ToArray());
			return SharedToolbox.Instance.ToolboxControl;
		}
	}
}
