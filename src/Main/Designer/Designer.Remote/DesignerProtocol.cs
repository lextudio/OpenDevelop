// Common out-of-process designer protocol (DDP), shared by the WinForms, WinUI/Uno and
// (once isolated) WPF design hosts. Wire compatibility: JSON field names are the contract,
// not CLR type identity - a child host only has to produce/consume these field names.
//
// The DTOs are deliberately a superset of the shipped WinForms and WinUI protocols:
//   - DesignerSessionState carries both the flat component list (WinForms) and the element
//     tree (WinUI/WPF); each child fills the shape it produces.
//   - DesignerRenderFrame carries both PngBase64 (WinForms) and Data/RenderMs (WinUI).
//   - DesignerHitTestResult carries both component-name (WinForms) and chain/pick-path
//     (WinUI) fields.
// This keeps both existing child processes wire-compatible while the IDE side converges on
// one contract. See doc/technotes/designer-common.md.

using System;
using System.Collections.Generic;

namespace ICSharpCode.SharpDevelop.Designer.Remote
{
	/// <summary>XML-safe persistence codec for a selected external toolbox type.</summary>
	public static class ToolboxSelectionCodec
	{
		const char Separator = '.';

		public static string Encode(string assemblyPath, string typeName) =>
			Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(assemblyPath)) + Separator
			+ Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(typeName));

		public static bool TryDecode(string value, out string assemblyPath, out string typeName)
		{
			assemblyPath = typeName = String.Empty;
			var separator = value.IndexOf(Separator);
			if (separator <= 0 || separator == value.Length - 1) return false;
			try {
				assemblyPath = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(value.Substring(0, separator)));
				typeName = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(value.Substring(separator + 1)));
				return !String.IsNullOrWhiteSpace(assemblyPath) && !String.IsNullOrWhiteSpace(typeName);
			} catch (FormatException) {
				assemblyPath = typeName = String.Empty;
				return false;
			}
		}
	}

	/// <summary>Protocol version. Bump on incompatible wire changes; the handshake rejects
	/// mismatched peers and reports both supported ranges.</summary>
	public static class DesignerProtocol
	{
		// v30 adds WPF's optional design/paste-elements-at for Canvas Paste Here. v29 adds WPF's
		// optional design/clone-into for Outline Ctrl-drag copy. v28 adds
		// DesignerElementNode.HasContentCollection, so a WPF Duplicate can distinguish a
		// real collection parent from a full single-content control without guessing from its type.
		// v27 adds WPF's optional design/copy-elements and design/paste-elements (DesignerCopyResult,
		// DesignerSessionState.CreatedElementIds). v26 added design/move-into (Outline drag and drop).
		// v25 added DesignerElementNode.IsDesignTimeHidden/IsDesignTimeLocked and WPF's optional
		// design/set-design-time-flag. v24 added DesignerBrushInfo's Resource kind/ResourceKey and DesignerPropertyInfo.BrushResourceKeys.
		// v23 added DesignerPropertyInfo.Brush and WPF's optional design/set-brush.
		// v22 added DesignerGridTrackInfo.Unit/Value and WPF's optional design/set-grid-track-unit.
		// v21 added WinForms' optional design/set-items for list-control string Items. v20 added
		// DesignerPropertyInfo.CollectionItems and WPF's design/set-items. v19 added
		// design/wrap-elements and design/unwrap-element. v18 added
		// design/set-z-order. v17 added design/set-binding-converter.
		// v16 added
		// design/set-binding-text-option. v15 added
		// design/set-binding-delay. v14 added BindingOptionName
		// and design/set-binding-validation-option. A stale pooled child
		// must fail the handshake rather than reject a newly-visible binding editor after the
		// Properties pad has already presented it.
		// v31 adds WPF's optional design/set-binding-source for an existing Binding's
		// explicitly authored {StaticResource key} Source only. Other Source forms remain read-only.
		// v32 adds the WinForms host's optional design/set-table-layout-track, which edits one
		// TableLayoutPanel style only where Designer.cs proves the authored style list.
		// v33 adds its optional design/resize-table-layout-track, a divider drag that redistributes
		// two neighbouring Percent tracks or makes the dragged track Absolute.
		// v34 adds design/add-table-layout-track and design/remove-table-layout-track (append, and
		// remove an unoccupied last track) under the same authored-source proof.
		// v35 adds WPF's optional design/paste-elements-into-cell: Paste Here into the measured
		// Grid cell under the pointer.
		// v36 adds the WinForms host's design/insert-table-layout-track and
		// design/remove-table-layout-track-at, which also move the table's children.
		// v37 adds the WinForms host's design/set-table-layout-track-unit (SizeType change with a
		// host-chosen length).
		// v38 adds WPF's "System" brush kind for design/set-brush and Brush descriptions: a
		// {DynamicResource {x:Static SystemColors.XBrushKey}} reference.
		// v39 adds DesignerBrushInfo's "Image" kind with ImageSource and Stretch (an ImageBrush).
		// v40 adds the "ColorResource" brush kind and DesignerPropertyInfo.ColorResourceKeys.
		// v41 adds WPF's optional design/create-empty-style (Edit Style → Create Empty).
		// v42 adds WPF's optional design/create-empty-template (Edit Template → Create Empty).
		// v43 adds the WinForms host's optional design/set-string-array (TextBox.Lines list editor).
		// v44 adds WPF's optional design/create-based-on-style (Edit Style → Create Based On Current).
		// v45 adds WPF's optional design/copy-theme-style (Edit a Copy from the project's design theme).
		// v46 adds DesignerPropertyInfo.SuggestedValues (WinForms type-name suggestions).
		// v47 adds the optional propertyName to the WinForms host's design/set-items (ListView.Items).
		// v48 adds the Image brush's tile settings (DesignerBrushInfo.TileMode/Alignment/Viewport/Viewbox).
		// v49 adds DesignerPropertyInfo.Transform (the "Transform" editor kind) and WPF's optional design/set-transform.
		// v52 adds DesignerBrushInfo.Transform/RelativeTransform (brush transforms in the brush editor).
		// v51 adds the WinForms "ImageListImages" editor kind (DesignerPropertyInfo.ImageListImages/Size/ColorDepth) and the Forms host's optional design/build-image-list-resource.
		// v50 adds the "ResourceReference" editor kind (DesignerPropertyInfo.ResourceReferenceKind/Keys) and WPF's optional design/set-resource-reference.
		// v53 adds DesignerPropertyInfo.BindingChildIndex and WPF's indexed design/set-binding-path
		// support for direct MultiBinding/PriorityBinding children.
		// v54 adds WPF's design/set-binding-items for a proven direct Binding collection.
		// v55 adds indexed design/set-binding-mode support for a direct child of that collection.
		// v56 adds indexed design/set-binding-update-source-trigger support for a direct child of
		// that collection.
		// v57 adds indexed design/set-binding-element-name support for a direct child of that collection.
		// v58 adds indexed design/set-binding-converter support for a direct child of that collection.
		// v59 adds indexed design/set-binding-text-option support for a direct child of that collection.
		// v60 adds indexed design/set-binding-validation-option and set-binding-delay support.
		// v61 adds indexed design/set-binding-relative-source support for direct Binding children.
		// v62 adds indexed design/set-binding-source support for direct Binding children.
		// v63 adds WPF's optional rich TextBlock inline-run snapshot and design/set-rich-text.
		// v64 separates explicitly chosen WinForms toolbox assemblies from project references.
		// v65 adds WinForms' atomic design/get-table-layout-tracks and
		// design/apply-table-layout-tracks used by Edit Rows and Columns.
		// v66 adds WPF's recursive TreeViewItem snapshot and design/set-tree-items.
		// v67 adds WPF's optional design/set-grid-view-columns for a ListView's explicit GridView.
		// v68 adds WPF's optional design/set-menu-items for explicit Menu/ContextMenu trees.
		// v69 adds WPF's optional design/set-strip-items for explicit ToolBar/StatusBar items.
		// v70 adds collection item kinds for WPF's type-aware DataGrid column editor.
		// v71 moves the simulated window title bar out of the rendered frame: a host reports a root
		// window's chrome as DesignerSessionState.WindowChrome and renders only the client area, so
		// surface coordinates are client coordinates and the IDE draws every framework's frame.
		// v72 adds what the generic design view of extension-declared designers needs from a host, all optional:
		// DesignerSessionState.RenderPending (ask design/render for the frame), DesignTheme, Toolbox (a per-document
		// catalogue) and PreviewInputs (files whose change redraws the preview); DesignerVerbInfo.Input (a verb that
		// takes a text argument) and submenu paths in its Text; elementIds/argument on design/list-verbs and
		// design/invoke-verb; design/plan-drop and design/plan-source-drop; DesignerCapabilities.ControlConcepts.
	public const int Version = 72;
	}

	/// <summary>Response to the <c>initialize</c> handshake.</summary>
	public sealed class HostHandshake
	{
		public int ProtocolVersion { get; set; }
		public string Runtime { get; set; } = "";
		public int ProcessId { get; set; }
		/// <summary>Session identity minted once per child lifetime; echoed back on every
		/// subsequent call so the host can detect a stale/reused child.</summary>
		public string SessionId { get; set; } = "";
		/// <summary>Optional runtime-specific capabilities discovered during the authenticated
		/// handshake. Keeping them inside the common handshake preserves one initialize response
		/// shape for every child host while still allowing a backend to expose its toolbox catalog.
		/// </summary>
		public DesignerCapabilities Capabilities { get; set; } = new DesignerCapabilities();
	}

	/// <summary>Host-authoritative document snapshot. The child never writes files.</summary>
	public sealed class DesignerDocumentSnapshot
	{
		/// <summary>Identifies the child process (host-chosen); stable for the child's life.</summary>
		public string SessionId { get; set; } = "";
		/// <summary>Identifies the document within the session; stable for the document's life.</summary>
		public string DocumentId { get; set; } = "";
		/// <summary>Per-document reload counter (the DDP "Generation"). All element IDs,
		/// selection, undo state and cached model tokens are invalid across a change.</summary>
		public long Version { get; set; }
		public string ProjectFileName { get; set; } = "";
		public string TargetFramework { get; set; } = "";
		/// <summary>The property of that name of a Windows Forms project, such as "Microsoft Sans Serif, 8.25pt"; empty when it has the default font
		/// of .NET. Additive: a child that does not know it reads an empty text.</summary>
		public string ApplicationDefaultFont { get; set; } = "";
		public string Architecture { get; set; } = "";
		public string ProjectAssemblyPath { get; set; } = "";
		/// <summary>Absolute paths of the project's resolved reference assemblies (MSBuild's
		/// ResolveAssemblyReferences output), so a child can load referenced control types
		/// without reflecting into the IDE's project system. Empty for stock-controls-only
		/// documents.</summary>
		public List<string> ReferencedAssemblyPaths { get; set; } = new List<string>();
		/// <summary>Third-party assemblies selected by the WinForms custom-toolbox catalogue and
		/// their dependency probes. They are deliberately not project references: only the Forms
		/// child consumes them, so they cannot leak extra rows into project discovery.</summary>
		public List<string> ToolboxAssemblyPaths { get; set; } = new List<string>();
		public string PrimaryFileName { get; set; } = "";
		public string DesignerFileName { get; set; } = "";
		/// <summary>Roslyn language name: "CSharp" or "VisualBasic" (defaults to CSharp). XAML backends leave it empty.</summary>
		public string Language { get; set; } = "CSharp";
		/// <summary>"Enabled" or "Disabled" (safe mode without project code).</summary>
		public string ProjectCodeMode { get; set; } = "Enabled";
		/// <summary>True when the project compiles its XAML with the LibreWPF XAML source generator and has
		/// Simpler XAML on, so a document may omit the default and <c>x</c> namespace declarations. The XAML
		/// child then supplies them as the reader's ambient namespace context (never written into the text).
		/// Additive: a child that does not know it reads false, a stock document.</summary>
		public bool ImplicitXamlNamespaces { get; set; }
		/// <summary>The namespaces of the project's <c>global using</c> directives (no alias, no <c>static</c>), sent with
		/// <see cref="ImplicitXamlNamespaces"/>: Simpler XAML, as in .NET MAUI, finds a type of one of them in the default namespace without
		/// an <c>xmlns</c> declaration. The Windows Forms designer always sends them (of a Visual Basic project, its imports), for the code of new
		/// event handlers. Additive: a child that does not know it reads an empty list.</summary>
		public List<string> GlobalUsingNamespaces { get; set; } = new List<string>();
		/// <summary>The project has LibreWPF's C# expressions on (the XAML source generator and <c>LibreWpfCSharpExpressions</c>): an attribute
		/// value such as <c>{Items.Count}</c> that is not a markup extension is an expression, not an unknown extension. Additive: a child that
		/// does not know it reads false.</summary>
		public bool CSharpExpressions { get; set; }
		/// <summary>The project has LibreWPF's compiled bindings on (the XAML source generator and <c>LibreWpfCompiledBindings</c>): an attribute
		/// value <c>{x:Bind ...}</c> is kept as text, not rejected as an unknown markup extension. Additive: a child that does not know it
		/// reads false.</summary>
		public bool XBind { get; set; }
		public List<DesignerSourceFileSnapshot> Files { get; set; } = new List<DesignerSourceFileSnapshot>();
	}

	/// <summary>Common <c>session/open</c> and <c>session/update</c> request. The source model
	/// always travels as a complete host-owned snapshot; a frame-based backend may additionally
	/// receive the presenter viewport without turning it into document state.</summary>
	public sealed class DesignerDocumentRequest
	{
		public DesignerDocumentSnapshot Snapshot { get; set; } = new DesignerDocumentSnapshot();
		public DesignerViewport? Viewport { get; set; }
	}

	/// <summary>Presenter dimensions used only while materializing a rendered design frame.</summary>
	public sealed class DesignerViewport
	{
		public double Width { get; set; }
		public double Height { get; set; }
		public double Dpi { get; set; } = 1.0;
	/// <summary>True when the user selected an explicit responsive/design size. A renderer may
	/// otherwise use its content height for an Auto viewport.</summary>
	public bool IsFixedSize { get; set; }
	}

	/// <summary>One entry of a whole-collection edit: the item's index in the collection before
	/// the edit (or -1 for a new item) and its display text afterwards. Existing items keep their
	/// other authored state (x:Name, attributes) when they move.</summary>
	public sealed class DesignerCollectionItemEdit
	{
		public int SourceIndex { get; set; } = -1;
		public string Text { get; set; } = "";
		public string Kind { get; set; } = "";
	}

	/// <summary>A losslessly editable TreeViewItem snapshot. It is deliberately separate from the
	/// flat collection DTO: an item's source index is meaningful only amongst its original siblings.</summary>
	public sealed class DesignerTreeItem
	{
		public string Text { get; set; } = "";
		public List<DesignerTreeItem> Children { get; set; } = new();
	}

	/// <summary>One recursive TreeViewItem edit. Existing entries name their original sibling index;
	/// <c>-1</c> creates a new blank TreeViewItem at that level. Moving an existing entry across
	/// parents is intentionally not represented, so the host never has to guess ownership.</summary>
	public sealed class DesignerTreeItemEdit
	{
		public int SourceIndex { get; set; } = -1;
		public string Text { get; set; } = "";
		public List<DesignerTreeItemEdit> Children { get; set; } = new();
	}

	/// <summary>One target rectangle in an atomic <c>design/set-bounds-batch</c> mutation.
	/// Backends that support group placement consume the entire list as one undoable operation;
	/// callers must not emulate it with a sequence of single-element mutations.</summary>
	public sealed class DesignerBoundsEdit
	{
		public string ElementId { get; set; } = "";
		public double X { get; set; }
		public double Y { get; set; }
		public double Width { get; set; }
		public double Height { get; set; }
	}

	/// <summary>One file inside a snapshot/edit set. Text is the source when textual,
	/// Base64 carries binary content (.resx etc.).</summary>
	public sealed class DesignerSourceFileSnapshot
	{
		public string FileName { get; set; } = "";
		/// <summary>"Source", "Designer", "Resource", "AppXaml" or "ProjectResource" (values of the project's resources and settings that
		/// a form's code names, as a .resx whose keys are the expressions; it is only read).</summary>
		public string Kind { get; set; } = "Source";
		public string Text { get; set; } = "";
		public string Base64 { get; set; } = "";
	}

	/// <summary>Current state of the design session after open/update/mutation.</summary>
	public sealed class DesignerSessionState
	{
		public string SessionId { get; set; } = "";
		public string DocumentId { get; set; } = "";
		public long Version { get; set; }
		public bool Accepted { get; set; }
		public string Error { get; set; } = "";
		public string RootType { get; set; } = "";
		public int ComponentCount { get; set; }
		/// <summary>Flat component snapshot (WinForms shape).</summary>
		public List<DesignerComponentInfo> Components { get; set; } = new List<DesignerComponentInfo>();
		/// <summary>Element tree snapshot (WinUI/WPF shape).</summary>
		public DesignerElementNode? Tree { get; set; }
		/// <summary>Non-visual design objects exposed by the backend. Unlike the legacy
		/// WinForms-only <see cref="DesignerComponentInfo.IsTrayComponent"/> flag, this is the
		/// common DDP representation consumed by every designer front end. Items are selectable
		/// by <see cref="DesignerTrayItem.Id"/>, but have no surface bounds.</summary>
		public List<DesignerTrayItem> TrayComponents { get; set; } = new List<DesignerTrayItem>();
		public List<DesignerDiagnostic> Diagnostics { get; set; } = new List<DesignerDiagnostic>();
		public DesignerRenderFrame? Render { get; set; }
		/// <summary>Every currently-expanded floating surface (a ToolStripDropDown the real
		/// designer is holding open - a MenuStrip/ContextMenuStrip dropdown or a nested submenu),
		/// captured as ITS OWN bitmap rather than baked into <see cref="Render"/>. The client hosts
		/// each as an independent overlay positioned at X/Y (same surface-coordinate basis as
		/// DesignerComponentInfo.SurfaceX/Y), so it can receive pointer/keyboard input directly -
		/// hit-testing and dragging inside it never has to reverse through the root form's own
		/// coordinate space, and it is not clipped or occluded by the root frame's own adorners.</summary>
		public List<DesignerPopupFrame> Popups { get; set; } = new List<DesignerPopupFrame>();
		/// <summary>History availability reported by the document authority after every mutation.</summary>
		public bool CanUndo { get; set; }
		public bool CanRedo { get; set; }
		/// <summary>The id (tree path) of the element a <c>design/add-element</c> call just
		/// created, valid only on that RPC's own response - null for every other response
		/// (including a later <c>session/update</c>/<c>design/set-bounds</c> etc., where it would
		/// be stale). Lets a caller select the just-dropped element without needing to invent a
		/// name for it first (WinForms/WinUI instead have the caller supply a name up front and
		/// look the result up by name afterward - not an option here, since a freshly toolbox-
		/// dropped WPF element deliberately has no <c>x:Name</c> at all).</summary>
		public string? CreatedElementId { get; set; }
		/// <summary>The new id of the element a <c>design/set-z-order</c> call just moved, valid only
		/// on that response. WPF ids are tree paths, so reordering changes the moved element's id
		/// (and its siblings'); restoring the selection by the old id would select a neighbour.</summary>
		public string? MovedElementId { get; set; }
		/// <summary>The ids of the elements a <c>design/paste-elements</c> or
		/// <c>design/clone-into</c> call just created, in insertion order; valid only on that response.</summary>
		public List<string> CreatedElementIds { get; set; } = new List<string>();
		/// <summary>The event whose handler a <c>design/activate-default-event</c> call just bound or found; valid only on that
		/// response. Additive: null from a host that does not name it.</summary>
		public string? ActivatedEvent { get; set; }
		/// <summary>The names that the user's code gives to other members of the designed class, so that a new component cannot have them
		/// (WinForms shape). Additive: empty from a host that does not name them.</summary>
		public List<string> MemberNames { get; set; } = new List<string>();
		/// <summary>The element id a <c>design/hit-test-popup</c> call just selected inside its
		/// popup (see <see cref="Popups"/>), valid only on that RPC's own response - null for
		/// every other response, and also null when the click did not land on an item. The
		/// client's own selection state is tracked entirely client-side (SelectedComponentName),
		/// so without this the child's real ISelectionService changing selection inside a popup -
		/// which DOES happen, correctly, per DesignerHostService.HitTestPopupAndSelect - would
		/// have no way to tell the client which component to adopt as the new selection.</summary>
		public string? PopupHitElementId { get; set; }
		/// <summary>Whether this session's project embeds any design-time theme (WPF shape only -
		/// WinForms/WinUI have their own real theme mechanisms and never need this). True when
		/// <see cref="DesignThemes"/> is non-empty.</summary>
		public bool SupportsThemeSwitch { get; set; }

		/// <summary>The design-time theme names the project embeds (WPF shape only): the file
		/// names (without extension) of the embedded <c>themes/*.xaml</c> resources. Drives the
		/// designer's theme combo, mirroring how the WinUI shape enumerates the app's
		/// ThemeDictionaries keys. Empty when no theme is embedded.</summary>
		public string[] DesignThemes { get; set; } = Array.Empty<string>();

		/// <summary>The document's <c>VisualStateManager.VisualStateGroups</c>, so the designer can
		/// offer them for preview. Empty for the overwhelming majority of documents, which is what
		/// collapses the toolbar's states panel entirely.</summary>
		public List<DesignerVisualStateGroup> VisualStateGroups { get; set; } = new List<DesignerVisualStateGroup>();

		/// <summary>The window frame the root would have at run time, or null when the root is not a
		/// window or has no frame (a borderless Form, a GtkWindow that is undecorated or brings its
		/// own titlebar widget). <see cref="Render"/> never contains it: the frame is drawn by the IDE
		/// around the rendered client area, so every surface coordinate is a client coordinate.</summary>
		public DesignerWindowChrome? WindowChrome { get; set; }

		/// <summary>True when <see cref="Render"/> is older than <see cref="Version"/>: the host answered an edit without
		/// drawing it, and the frame for this version comes from <c>design/render</c>.</summary>
		public bool RenderPending { get; set; }

		/// <summary>The preview theme the host is drawing with (one of <see cref="DesignThemes"/>), or empty when it
		/// does not say.</summary>
		public string DesignTheme { get; set; } = "";

		/// <summary>The controls this document offers, when they depend on the document (GTK offers Libadwaita
		/// widgets only to a document that requires libadwaita); null means the handshake catalogue.</summary>
		public List<DesignerToolboxItemInfo>? Toolbox { get; set; }

		/// <summary>Files outside the document that the preview reads (stylesheets, resource manifests and the files
		/// they list, custom-control assemblies): a change to one redraws the preview, or restarts the host when the
		/// input is loaded code.</summary>
		public List<DesignerPreviewInput> PreviewInputs { get; set; } = new List<DesignerPreviewInput>();
	}

	/// <summary>A file the preview depends on; see <see cref="DesignerSessionState.PreviewInputs"/>.</summary>
	public sealed class DesignerPreviewInput
	{
		public string Path { get; set; } = "";
		/// <summary>A change needs a new host process (an assembly the host has loaded), not just a redraw.</summary>
		public bool RestartsHost { get; set; }
	}

	/// <summary>
	/// A root window's frame as the designed framework would show it: what the window declares
	/// (caption and which caption buttons it has), not how it is drawn. The IDE chooses the
	/// look - the framework's own convention (<see cref="Platform"/>) or the operating system the
	/// IDE runs on - and draws it outside the rendered frame.
	/// </summary>
	public sealed class DesignerWindowChrome
	{
		/// <summary>Platform conventions of the designed framework: "windows" (Windows 11 caption
		/// buttons on the right), "gnome" (libadwaita header bar, centred title) or "macos"
		/// (traffic lights on the left). An unknown value is treated as "windows".</summary>
		public string Platform { get; set; } = DesignerWindowChromePlatforms.Windows;
		public string Title { get; set; } = "";
		public bool MinimizeBox { get; set; } = true;
		public bool MaximizeBox { get; set; } = true;
		public bool CloseBox { get; set; } = true;
	}

	/// <summary>The values of <see cref="DesignerWindowChrome.Platform"/>.</summary>
	public static class DesignerWindowChromePlatforms
	{
		public const string Windows = "windows";
		public const string Gnome = "gnome";
		public const string MacOS = "macos";
	}

	/// <summary>
	/// One <c>VisualStateGroup</c> from the designed document.
	///
	/// Reported per GROUP rather than as one flat list of states because groups are orthogonal: a
	/// page can be in <c>WideLayout</c> AND <c>NoResultsFound</c> at the same time (WinUI-Gallery's
	/// SearchResultsPage is exactly that), so a single "current state" for the whole document would
	/// be wrong by construction.
	/// </summary>
	public sealed class DesignerVisualStateGroup
	{
		public string Name { get; set; } = "";

		/// <summary>State names in declaration order.</summary>
		public List<string> States { get; set; } = new List<string>();

		/// <summary>The state the designer is currently forcing, or null when the document is left
		/// in whatever state it naturally loads in.</summary>
		public string? CurrentState { get; set; }
	}

	/// <summary>One Grid row/column's current pixel geometry (<c>design/query-grid-guides</c>),
	/// for drawing draggable divider guides over the rendered frame - the WPF shape's equivalent
	/// of the Uno/WinUI designer's own Grid-guide overlay, which reads offsets straight from the
	/// live XAML text editor instead (WPF has a real DesignItem/Grid model so this crosses the
	/// wire as measured layout instead).</summary>
	public sealed class DesignerGridTrackInfo
	{
		/// <summary>Cumulative pixel offset from the Grid's own origin (WPF's
		/// <c>RowDefinition.Offset</c>/<c>ColumnDefinition.Offset</c> - already cumulative, no
		/// summation needed).</summary>
		public double Offset { get; set; }
		/// <summary>The row's/column's current rendered size (<c>ActualHeight</c>/<c>ActualWidth</c>).</summary>
		public double Size { get; set; }
		/// <summary>The size in the Grid's own units, when the Grid is drawn scaled; <see cref="Offset"/> and <see cref="Size"/> are
		/// then those on the page. Null when both are the same. Optional.</summary>
		public double? OwnSize { get; set; }
		/// <summary>The authored length's unit - <c>Pixel</c>, <c>Star</c> or <c>Auto</c> - or null
		/// when the host does not report it (WinUI and the Forms measured-only TableLayout slice do
		/// not claim source metadata from a live layout).</summary>
		public string? Unit { get; set; }
		/// <summary>The authored length's numeric part (1 for <c>Auto</c>); meaningful only with
		/// <see cref="Unit"/>.</summary>
		public double Value { get; set; }
	}

	/// <summary>Response to <c>design/query-grid-guides</c>: a Grid element's current row/column
	/// track geometry, or <see cref="Accepted"/>=false with <see cref="Error"/> when the element
	/// isn't a Grid (or isn't found).</summary>
	public sealed class DesignerGridGuides
	{
		public bool Accepted { get; set; }
		public string Error { get; set; } = "";
		public List<DesignerGridTrackInfo> RowTracks { get; set; } = new List<DesignerGridTrackInfo>();
		public List<DesignerGridTrackInfo> ColumnTracks { get; set; } = new List<DesignerGridTrackInfo>();
	}

	/// <summary>An authored WinForms TableLayoutPanel row or column style. SourceIndex identifies
	/// the authored position that the host must still recognize when applying an edit.</summary>
	public sealed class DesignerTableLayoutTrackEdit
	{
		public int SourceIndex { get; set; }
		public string SizeType { get; set; } = "AutoSize";
		public double Value { get; set; }
	}

	/// <summary>Proven authored styles returned for the WinForms Edit Rows and Columns dialog.</summary>
	public sealed class DesignerTableLayoutTracks
	{
		public bool Accepted { get; set; }
		public string Error { get; set; } = "";
		public List<DesignerTableLayoutTrackEdit> Rows { get; set; } = new List<DesignerTableLayoutTrackEdit>();
		public List<DesignerTableLayoutTrackEdit> Columns { get; set; } = new List<DesignerTableLayoutTrackEdit>();
	}

	/// <summary>Measured edge distances that explain an element's current placement.  This is
	/// descriptive, not a promise that every host can mutate every edge: a client must only offer
	/// a margin/position affordance when this object is present and recognises <see cref="Kind"/>.
	/// Values are in design units and are relative to the immediate layout container.</summary>
	public sealed class DesignerLayoutInsets
	{
		/// <summary><c>Margin</c> for a Grid child, <c>CanvasPosition</c> for a Canvas child.</summary>
		public string Kind { get; set; } = "";
		public double Left { get; set; }
		public double Top { get; set; }
		public double Right { get; set; }
		public double Bottom { get; set; }
	}

	/// <summary>A binding declared on a source-backed element. Hosts report only states they can
	/// establish without evaluating user code; <c>Declared</c> is deliberately distinct from a
	/// claim that the binding produced a value.</summary>
	public sealed class DesignerBindingInfo
	{
		public string Property { get; set; } = "";
		public string Status { get; set; } = "Declared";
	}

	/// <summary>Neutral element tree node. Id is generation-scoped; only Id crosses back
	/// into the child - never a runtime object or System.Type.</summary>
	public sealed class DesignerElementNode
	{
		public string Id { get; set; } = "";
		public string? Name { get; set; }
		public string Type { get; set; } = "";
		public double X { get; set; }
		public double Y { get; set; }
		public double Width { get; set; }
		public double Height { get; set; }
		/// <summary>The measured attached z-index of this node, or null when the node has no parent
		/// or the host cannot query a z-order. A value of zero is meaningful: it is the framework
		/// default after the host has actually measured the attached property.</summary>
		public int? ZIndex { get; set; }
		/// <summary>The measured baseline offset inside this node for a text-capable element, or
		/// null when the runtime exposes no meaningful text baseline. It is local to the node's
		/// own bounds (not a root-relative Y coordinate).</summary>
		public double? BaselineOffset { get; set; }
		/// <summary>Measured row/column geometry when this node is a Grid and the host can inspect
		/// its live layout. Null deliberately distinguishes non-Grid/unknown hosts from a Grid with
		/// zero explicitly declared tracks.</summary>
		public DesignerGridGuides? GridTracks { get; set; }
		/// <summary>Measured edge distances published only when the host knows their layout
		/// semantics. Null deliberately means unknown/not applicable rather than four zero margins.</summary>
		public DesignerLayoutInsets? LayoutInsets { get; set; }
		/// <summary>Bindings the host found in this source element's design model. Empty means none
		/// were observed; it must not be interpreted as a runtime-success report.</summary>
		public List<DesignerBindingInfo> Bindings { get; set; } = new List<DesignerBindingInfo>();
		/// <summary>How this node's immediate parent lays it out. This is deliberately an
		/// observable layout fact, not a claim that every node can be freely moved: clients must
		/// retain <c>Unknown</c> when a host cannot identify the parent container. Values are from
		/// <see cref="DesignerLayoutMode"/>.</summary>
		public string LayoutMode { get; set; } = DesignerLayoutMode.Unknown;
		/// <summary>Set on a container whose children lie one after the other in the order of the document, so that a drag
		/// among them changes that order: the axis they lie along, a value of <see cref="DesignerChildOrder"/>. Null (also from
		/// a host that does not know the field) makes no such claim; clients must not guess it from the type.</summary>
		public string? ChildOrder { get; set; }
		/// <summary>True only when the host's design model exposes this node's content as an
		/// appendable collection. This is deliberately separate from <see cref="LayoutMode"/>:
		/// a control type may look like a layout container yet have one already-occupied Content
		/// property, where a sibling operation must never fall back to an ancestor.</summary>
		public bool HasContentCollection { get; set; }
		/// <summary>Child-index path from the root (e.g. "0,2,1"), for mapping a pick back to the source.</summary>
		public string Path { get; set; } = "";
		/// <summary>False for template parts / non-source nodes.</summary>
		public bool IsDesignable { get; set; } = true;
		/// <summary>True when the host can prove this visible node was generated by a control
		/// template rather than reached from the document's markup object graph. Template parts are
		/// not source-editable and must not be offered by source-oriented Outline/Properties tools.</summary>
		public bool IsTemplatePart { get; set; }
		/// <summary>Whether this element is actually on screen in the rendered frame right now -
		/// false for anything inside a collapsed container or a non-selected TabItem/TabPage.
		///
		/// Clients MUST skip these when drawing overlays keyed off <see cref="X"/>/<see cref="Y"/>
		/// (tab-order badges, outlines, name tags). Those coordinates still describe where the
		/// element WOULD sit, and every tab of a tab control occupies the SAME rect, so an overlay
		/// drawn for a hidden tab's child lands exactly on top of whichever sibling tab IS showing.
		/// The WinForms surface shipped that bug in its always-on outlines and name tags, where it
		/// read as "the designer is rendering the wrong tab's content" and cost hours to diagnose -
		/// the bitmap was correct all along, the overlays were not. See the equivalent
		/// DesignerComponentInfo.IsVisible and doc/technotes/winforms-designer.md.</summary>
		public bool IsVisible { get; set; } = true;
		/// <summary>True when this source-backed object has no design-surface representation and is
		/// additionally published in <see cref="DesignerSessionState.TrayComponents"/>. This stays
		/// on the tree node so an Outline can describe the object in its structural context; clients
		/// must not infer tray membership from visibility or zero-sized bounds.</summary>
		public bool IsTrayComponent { get; set; }
		/// <summary>The element's design-time-only "hidden" flag (WPF's <c>d:IsHidden</c>, the
		/// in-process Outline's eye toggle), or null when the backend has no such flag for it. A
		/// hidden element is not drawn on the surface; the running application is unaffected.</summary>
		public bool? IsDesignTimeHidden { get; set; }
		/// <summary>The element's design-time-only "locked" flag (WPF's <c>d:IsLocked</c>, the
		/// Outline's lock toggle), or null when unsupported. The surface does not pick a locked
		/// element or its descendants; the Outline still selects them.</summary>
		public bool? IsDesignTimeLocked { get; set; }
		public List<DesignerElementNode> Children { get; set; } = new List<DesignerElementNode>();
		/// <summary>Optional per-node property list for the Properties pad, using the same
		/// <see cref="DesignerPropertyInfo"/> shape <see cref="DesignerComponentInfo"/> already
		/// uses (designer-common.md "Property and event values"). Empty for backends whose
		/// Properties pad is instead driven off the host-owned XAML document directly
		/// (WinUI/Uno's <c>WinUIXamlElementPropertyAdapter</c>) - this field exists for backends
		/// like WPF whose real property metadata/values only the child (via its DesignItem
		/// reflection) actually knows.</summary>
		public List<DesignerPropertyInfo> Properties { get; set; } = new List<DesignerPropertyInfo>();
		/// <summary>Events/signals supported by this element and their current handler names.</summary>
		public List<DesignerEventInfo> Events { get; set; } = new List<DesignerEventInfo>();
	}

	/// <summary>Values of <see cref="DesignerElementNode.ChildOrder"/>: from top to bottom, or from left to right.</summary>
	public static class DesignerChildOrder
	{
		public const string Vertical = "Vertical";
		public const string Horizontal = "Horizontal";
	}

	/// <summary>Portable vocabulary for <see cref="DesignerElementNode.LayoutMode"/>. Hosts infer
	/// only from a known parent container type; an unrecognised type remains <see cref="Unknown"/>
	/// so layout affordances cannot promise a mutation the backend cannot make.</summary>
	public static class DesignerLayoutMode
	{
		public const string Unknown = "Unknown";
		public const string Absolute = "Absolute";
		public const string Grid = "Grid";
		public const string Stack = "Stack";
		public const string Dock = "Dock";
		public const string Wrap = "Wrap";
		public const string Flow = "Flow";
		public const string Content = "Content";

		public static string InferFromContainerType(string? typeName)
		{
			if (string.IsNullOrWhiteSpace(typeName))
				return Unknown;
			var name = typeName.Trim();
			if (name.EndsWith("TableLayoutPanel", StringComparison.OrdinalIgnoreCase)
				|| name.EndsWith("Grid", StringComparison.OrdinalIgnoreCase)
				|| name.EndsWith("UniformGrid", StringComparison.OrdinalIgnoreCase))
				return Grid;
			if (name.EndsWith("StackPanel", StringComparison.OrdinalIgnoreCase)
				|| name.EndsWith("Box", StringComparison.OrdinalIgnoreCase))
				return Stack;
			if (name.EndsWith("DockPanel", StringComparison.OrdinalIgnoreCase))
				return Dock;
			if (name.EndsWith("WrapPanel", StringComparison.OrdinalIgnoreCase))
				return Wrap;
			if (name.EndsWith("FlowLayoutPanel", StringComparison.OrdinalIgnoreCase)
				|| name.EndsWith("ToolStrip", StringComparison.OrdinalIgnoreCase))
				return Flow;
			if (name.EndsWith("Canvas", StringComparison.OrdinalIgnoreCase)
				|| name.EndsWith("Form", StringComparison.OrdinalIgnoreCase)
				|| name.EndsWith("Panel", StringComparison.OrdinalIgnoreCase))
				return Absolute;
			if (name.EndsWith("ContentControl", StringComparison.OrdinalIgnoreCase)
				|| name.EndsWith("UserControl", StringComparison.OrdinalIgnoreCase)
				|| name.EndsWith("Border", StringComparison.OrdinalIgnoreCase)
				|| name.EndsWith("ContentPresenter", StringComparison.OrdinalIgnoreCase))
				return Content;
			return Unknown;
		}
	}

	/// <summary>A non-visual object presented below the design surface. The identifier uses the
	/// backend's normal selection identity (tree path for XAML designers, component name for
	/// WinForms), so selecting an item does not need a tray-specific RPC.</summary>
	public sealed class DesignerTrayItem
	{
		public string Id { get; set; } = "";
		public string Name { get; set; } = "";
		public string Type { get; set; } = "";
	}

	/// <summary>One rendered frame. PngBase64 (WinForms) or Data/RenderMs (WinUI) may be
	/// filled; the host presents whichever the child produced.</summary>
	public sealed class DesignerRenderFrame
	{
		public long Sequence { get; set; }
		public int Width { get; set; }
		public int Height { get; set; }
		/// <summary>The pixels for each unit of the design. The WPF and Windows Forms hosts draw with the scale that the last optional
		/// design/render(scale, editScale) asked for, as far as the size of the design allows (<see cref="DesignerRenderScale"/>).</summary>
		public double Dpi { get; set; } = 1;
		public string PngBase64 { get; set; } = "";
		/// <summary>Deflate-compressed BGRA base64 (WinUI/Uno shape).</summary>
		public string Data { get; set; } = "";
		/// <summary>Render time in milliseconds (rasterize + compress).</summary>
		public double RenderMs { get; set; }
		/// <summary>A replacement, because the real frame is not read back yet: another request brings it later (WPF).</summary>
		public bool IsTemporary { get; set; }
		/// <summary>Drawn by another renderer than the one that the running program uses, because that one failed (WPF on Windows). Optional.</summary>
		public bool MayDifferFromProgram { get; set; }
	}

	/// <summary>One floating design-time surface the real designer is holding open (an expanded
	/// ToolStripDropDown), captured as its own bitmap. See DesignerSessionState.Popups.</summary>
	public sealed class DesignerPopupFrame
	{
		/// <summary>A stable id for this popup - the owning ToolStripDropDownItem's element id
		/// (e.g. "fileToolStripMenuItem"), or "" for a strip's own ContextMenuStrip. Lets the
		/// client match this frame to the same WPF overlay across updates instead of recreating
		/// it (which would drop input focus/an in-progress drag).</summary>
		public string OwnerElementId { get; set; } = "";
		/// <summary>Surface-space position (same basis as DesignerComponentInfo.SurfaceX/Y: the
		/// root form's own screen origin, so it composites with everything else without a second
		/// coordinate system).</summary>
		public int X { get; set; }
		public int Y { get; set; }
		public DesignerRenderFrame Render { get; set; } = new DesignerRenderFrame();
		/// <summary>The real "Type Here" template node's own bounds, LOCAL to this popup (i.e.
		/// relative to X/Y above, not to the root form) - null when this dropdown has none (rare,
		/// but real WinForms can decline to create one). The client draws its own real WPF TextBox
		/// over this rect on click: a screenshot-based render pipeline cannot show the real
		/// control's blinking caret or accept keystrokes, so typing happens entirely client-side
		/// and is committed through the existing design/add-toolstrip-item RPC (parentItemId =
		/// this popup's OwnerElementId) rather than by focusing the real template node.</summary>
		public DesignerRectangle? TypeHereBounds { get; set; }
	}

	public struct DesignerRectangle
	{
		public int X { get; set; }
		public int Y { get; set; }
		public int Width { get; set; }
		public int Height { get; set; }
	}

	/// <summary>Flat component snapshot entry (WinForms shape).</summary>
	public sealed class DesignerComponentInfo
	{
		/// <summary>Designer-only insertion node bounds, local to this strip; never serialized as a user item.</summary>
		public DesignerRectangle? ItemInsertionBounds { get; set; }
		public string Name { get; set; } = "";
		public string Type { get; set; } = "";
		public string Parent { get; set; } = "";
		public string Text { get; set; } = "";
		public string AccessibleName { get; set; } = "";
		public string AccessibleDescription { get; set; } = "";
		public string AccessibleRole { get; set; } = "";
		public int X { get; set; }
		public int Y { get; set; }
		public int SurfaceX { get; set; }
		public int SurfaceY { get; set; }
		public int Width { get; set; }
		public int Height { get; set; }
		/// <summary>Whether this component belongs in the designer's component tray - the icon+name
		/// strip below the design surface - rather than on the surface itself. Mirrors the real
		/// WinForms rule (System.Windows.Forms.Design.ComponentTray's CanCreateComponentFromTool
		/// plus CanDisplayComponent): anything that is not a Control, OR is a Control whose
		/// designer is not a ControlDesigner, provided the type is design-time visible. That
		/// second clause is why ContextMenuStrip and PrintPreviewDialog are tray components while
		/// MenuStrip/ToolStrip/StatusStrip stay on the surface.</summary>
		public bool IsTrayComponent { get; set; }
		/// <summary>Whether this component is a real Control - false for a ToolStripItem (a menu
		/// item, a toolbar button) or any other non-visual component. design/set-bounds only
		/// operates on Controls (`host.Container.Components[id] as Control`), so the client must
		/// not show move/resize thumbs - which exist to drive that RPC - for anything this is
		/// false for, or dragging one throws "Control not found".</summary>
		public bool IsControl { get; set; } = true;
		/// <summary>Whether the user may put any control into this one; its designer decides. Null from a host that does not say it.</summary>
		public bool? IsContainer { get; set; }
		/// <summary>Whether the user may change the size, which its designer decides: not of a label that takes the size of its text, nor of what
		/// fills its container. Null from a host that does not say it.</summary>
		public bool? CanResize { get; set; }
		/// <summary>Whether its designer has tasks or verbs, which the tag beside the selected component lists. Null when it could not be asked.</summary>
		public bool? HasTasks { get; set; }
		/// <summary>Whether this is a ToolStripItem living inside a dropdown (its OwnerItem is
		/// another item) rather than directly on a strip. Those are drawn by the real designer's
		/// own adorners once the dropdown is expanded, so the client must not overdraw its own
		/// outline/name label on top of the rendered menu text.</summary>
		public bool IsDropDownItem { get; set; }
		/// <summary>Whether this component is actually on screen in the rendered frame right now -
		/// false for anything on a TabPage that is not its TabControl's SelectedTab, inside a
		/// hidden container, or explicitly Visible=false.
		///
		/// The client MUST skip these when drawing its own outlines/name tags and when hit-testing
		/// clicks locally. <see cref="SurfaceX"/>/<see cref="SurfaceY"/> still describe where such a
		/// component WOULD sit, and every TabPage of a TabControl occupies the SAME rect, so an
		/// overlay drawn for a hidden page's child lands exactly on top of whichever sibling page IS
		/// showing. That reads as "the designer rendered the wrong page's content" (it did not - the
		/// bitmap is correct; the phantom overlay is not) and makes a click on what looks like a
		/// control select its enclosing TabPage instead, since the child process's own hit-test
		/// correctly honours visibility and never resolves to a hidden control. Both symptoms were
		/// reported and misdiagnosed as a TabControl RENDERING bug before this flag existed - see
		/// doc/technotes/winforms-designer.md.</summary>
		public bool IsVisible { get; set; } = true;
		/// <summary>For a ToolStrip/MenuStrip/StatusStrip: how new items are added to it in the
		/// real designer, which differs per strip kind (see ToolStripTemplateNode's
		/// SetupNewEditNode). "" for anything that is not a strip.</summary>
		public string ItemInsertionStyle { get; set; } = "";
		/// <summary>For a strip: the item types its template node offers, most-default first -
		/// ToolStripDesignerUtils.GetStandardItemTypes' own order, whose FIRST entry is the type
		/// committed when the user just types a name without picking one.</summary>
		public List<string> NewItemTypeNames { get; set; } = new List<string>();
		public List<DesignerPropertyInfo> Properties { get; set; } = new List<DesignerPropertyInfo>();
		public List<DesignerEventInfo> Events { get; set; } = new List<DesignerEventInfo>();
		/// <summary>For a TabControl only: each tab HEADER's own rect (real
		/// TabControl.GetTabRect(i), one per TabPages[i] in order), in the same absolute surface
		/// basis SurfaceX/Y use. A tab header is not a component of its own - it is painted by the
		/// TabControl itself - so there is no other way for the client to hit-test a click on one
		/// (real VS's TabControlDesigner does this by intercepting WM_LBUTTONDOWN on the real
		/// control directly, which this screenshot-based client cannot do). Empty for anything that
		/// is not a TabControl.</summary>
		public List<DesignerRectangle> TabHeaderBounds { get; set; } = new List<DesignerRectangle>();
	}

	/// <summary>How a strip's template node lets the user add items, mirroring
	/// ToolStripTemplateNode.SetupNewEditNode's own branch: a MenuStrip (and any dropdown) gets an
	/// editable "Type Here" cell, while ToolStrip/StatusStrip/ContextMenuStrip get a split button
	/// with a type-picker dropdown.</summary>
	public static class DesignerItemInsertionStyles
	{
		public const string None = "";
		public const string TypeHere = "TypeHere";
		public const string SplitButton = "SplitButton";
	}

	public sealed class DesignerEventInfo
	{
		public string Name { get; set; } = "";
		public string Category { get; set; } = "";
		public string HandlerTypeName { get; set; } = "";
		public string Handler { get; set; } = "";
		/// <summary>The event that a double click on the element in the picture binds, at most one per element. Optional: without
		/// one, a double click binds nothing.</summary>
		public bool IsDefault { get; set; }
	}

	public sealed class DesignerPropertyInfo
	{
		public string Name { get; set; } = "";
		public string DisplayName { get; set; } = "";
		public string Description { get; set; } = "";
		public string Category { get; set; } = "";
		public string TypeName { get; set; } = "";
		public string Value { get; set; } = "";
		/// <summary>Tag for how <see cref="Value"/> is encoded: "Null" | "Boolean" | "String" |
		/// "Number" | "Enum" | "Point" | "Size" | "Rect" | "Thickness" | "Color" | "Brush" |
		/// "Uri" | "Xaml" | "Reference" | "ReadOnly" | "Unsupported" (designer-common.md
		/// "Property and event values"). Defaults to "String" so WinForms/WinUI, whose
		/// properties are all flat-string-representable today, need no change. A WPF backend
		/// may use the other kinds for properties whose value is itself a
		/// nested DesignItem - Binding, Brush, Gradient, Transform and other markup extensions -
		/// which "Xaml"/"Reference" carry as constrained XAML text in the same <see cref="Value"/>
		/// field rather than a runtime object.</summary>
		public string Kind { get; set; } = "String";
		/// <summary>Finite choices for a scalar property, currently used by the workflow
		/// designer for enum-backed custom Activity properties.</summary>
		public List<string> AllowedValues { get; set; } = new();
		/// <summary>Non-exclusive suggestions for a free-text property (v46: WinForms System.Type
		/// properties list project and common framework type names). Unlike
		/// <see cref="AllowedValues"/>, any other value may still be typed.</summary>
		public List<string> SuggestedValues { get; set; } = new();
		public bool IsNull { get; set; }
		public bool IsReadOnly { get; set; }
		public bool ShouldSerialize { get; set; }
		public bool IsEnum { get; set; }
		/// <summary>The value can combine several of <see cref="AllowedValues"/>, as in "Top, Left".</summary>
		public bool IsFlags { get; set; }
		/// <summary>For a structured child descriptor, the owning authored property (for example
		/// a Binding's target property). Empty means this is an ordinary scalar descriptor.</summary>
		public string BindingPropertyName { get; set; } = "";
		/// <summary>For a direct child of a MultiBinding or PriorityBinding, its index in the
		/// current snapshot. <c>-1</c> denotes the top-level Binding. This addresses an existing
		/// child only; it never grants collection add/remove/reorder authority.</summary>
		public int BindingChildIndex { get; set; } = -1;
		/// <summary>For a structured Binding option descriptor, the nested Binding property which
		/// the child explicitly whitelisted. Empty means this is not a generic Binding option.</summary>
		public string BindingOptionName { get; set; } = "";
		/// <summary>Snapshot resource file that supplied this value, when the child can prove
		/// its origin from <c>ApplyResources</c> or <c>ResourceManager.GetObject</c>. Empty
		/// means that a generic editor must not infer a resource-backed value from its display
		/// text, type, or property name.</summary>
		public string ResourceFileName { get; set; } = "";
		/// <summary>Key in <see cref="ResourceFileName"/> that supplied this value. This is
		/// descriptive metadata only: the isolated child remains unable to write resources.</summary>
		public string ResourceKey { get; set; } = "";
		/// <summary>Optional IDE-owned editor capability for a proven resource-backed value.
		/// The first defined value is <c>ResourceImage</c>. Empty means no specialized editor is
		/// available; clients must keep the normal read-only/value-kind contract.</summary>
		public string EditorKind { get; set; } = "";
		/// <summary>For a <c>Length</c> editor, the limits of the number; null for none. Optional: without them the host still refuses a
		/// wrong value, but only when it is written.</summary>
		public double? LengthMinimum { get; set; }
		/// <summary>For a <c>Length</c> editor, whether <see cref="LengthMinimum"/> itself is refused, too.</summary>
		public bool LengthAboveMinimum { get; set; }
		/// <summary>For a <c>Length</c> editor, the largest number; <see cref="double.MaxValue"/> for every number but infinity.</summary>
		public double? LengthMaximum { get; set; }
		/// <summary>For a <c>Length</c> editor, whether the property refuses "Auto".</summary>
		public bool LengthRefusesAuto { get; set; }
		/// <summary>For an <c>ItemsCollection</c> editor, the display text of each collection item in
		/// order. The row itself is read-only; edits go through the backend's collection mutation.</summary>
		public List<string> CollectionItems { get; set; } = new List<string>();
		public List<string> CollectionItemKinds { get; set; } = new List<string>();
		/// <summary>For the WPF <c>TreeItems</c> editor, the complete explicit TreeViewItem hierarchy.
		/// Empty means no tree-editor capability; clients must not infer a tree from CollectionItems.</summary>
		public List<DesignerTreeItem> TreeItems { get; set; } = new List<DesignerTreeItem>();
		/// <summary>For a <c>Brush</c> editor, the current brush when it is one the editor can
		/// round-trip (solid, or a plain linear/radial gradient); null when the property is unset.</summary>
		public DesignerBrushInfo? Brush { get; set; }
		/// <summary>For a <c>Brush</c> editor, the keys of the Brush resources in the element's scope,
		/// which the editor's resources tab offers as <c>{StaticResource key}</c>.</summary>
		public List<string> BrushResourceKeys { get; set; } = new List<string>();
		/// <summary>For a brush row, the string keys of the Color resources in scope, which a
		/// <c>ColorResource</c> brush may reference.</summary>
		public List<string> ColorResourceKeys { get; set; } = new List<string>();
		/// <summary>For a <c>Transform</c> editor (RenderTransform, LayoutTransform), the transform as an ordered list of
		/// simple operations - one for a single transform, several for a TransformGroup, none when unset. Null when the
		/// value is one the editor cannot round-trip. v49.</summary>
		public List<DesignerTransformOp>? Transform { get; set; }
		/// <summary>For a <c>ResourceReference</c> editor, whether the value is a <c>Static</c> or <c>Dynamic</c> resource reference
		/// (empty when the property is unset). v50.</summary>
		public string ResourceReferenceKind { get; set; } = "";
		/// <summary>For an <c>ImageListImages</c> editor (WinForms ImageList.Images), the list's images in order with their
		/// keys and PNG bytes, which the IDE's image-list editor shows and re-submits. v51.</summary>
		public List<DesignerImageListEntry> ImageListImages { get; set; } = new List<DesignerImageListEntry>();
		/// <summary>For an <c>ImageListImages</c> editor, the list's ImageSize as <c>width,height</c> and its ColorDepth name. v51.</summary>
		public string ImageListSize { get; set; } = "";
		public string ImageListColorDepth { get; set; } = "";
		/// <summary>For a <c>ResourceReference</c> editor, the string keys of the resources in the element's scope whose value fits
		/// the property's type, in name order. v50.</summary>
		public List<string> ResourceReferenceKeys { get; set; } = new List<string>();
		/// <summary>For WPF's <c>RichText</c> editor, the losslessly editable TextBlock inline runs;
		/// null means the child found an inline graph it must not rewrite. v63.</summary>
		public List<DesignerRichTextRun>? RichTextRuns { get; set; }
	}

	/// <summary>A losslessly editable WPF TextBlock inline run. v63.</summary>
	public sealed class DesignerRichTextRun
	{
		public string Text { get; set; } = "";
		public bool Bold { get; set; }
		public bool Italic { get; set; }
		public bool Underline { get; set; }
		public bool Strikethrough { get; set; }
		/// <summary><c>#AARRGGBB</c>, or empty for the inherited foreground.</summary>
		public string Foreground { get; set; } = "";
		public string FontFamily { get; set; } = "";
		/// <summary>NaN means inherited.</summary>
		public double FontSize { get; set; } = double.NaN;
	}

	/// <summary>One image of a WinForms ImageList: its key (empty when unnamed) and its pixels as PNG. v51.</summary>
	public sealed class DesignerImageListEntry
	{
		public string Key { get; set; } = "";
		public byte[] Png { get; set; } = System.Array.Empty<byte>();
	}

	/// <summary>The resx data entry of a built ImageList stream: its <c>mimetype</c> attribute and <c>&lt;value&gt;</c> text, which the IDE
	/// stores under the list's <c>ImageStream</c> key. The child only builds it; the IDE owns the file write. v51.</summary>
	public sealed class DesignerImageListResource
	{
		public bool Accepted { get; set; }
		public string Error { get; set; } = "";
		public string MimeType { get; set; } = "";
		public string Value { get; set; } = "";
		public int Count { get; set; }
	}

	/// <summary>One simple transform: <c>Rotate</c> (Angle, CenterX, CenterY), <c>Scale</c> (ScaleX, ScaleY, CenterX,
	/// CenterY), <c>Skew</c> (AngleX, AngleY, CenterX, CenterY) or <c>Translate</c> (X, Y). Unused fields keep their
	/// defaults (0, scales 1). v49.</summary>
	public sealed class DesignerTransformOp
	{
		public string Type { get; set; } = "Rotate";
		public double Angle { get; set; }
		public double AngleX { get; set; }
		public double AngleY { get; set; }
		public double ScaleX { get; set; } = 1;
		public double ScaleY { get; set; } = 1;
		public double X { get; set; }
		public double Y { get; set; }
		public double CenterX { get; set; }
		public double CenterY { get; set; }
	}

	/// <summary>A brush the Properties-pad brush editor can show and write back without loss
	/// (<c>design/set-brush</c>) - the settings Visual Studio's brush editor offers short of a
	/// transform: no brush, a solid color, or a linear/radial gradient with its stops, geometry,
	/// mapping, spread and opacity. Defaults are WPF's, so a default is never written.</summary>
	public sealed class DesignerBrushInfo
	{
		/// <summary><c>Null</c> (VS's "No brush", <c>{x:Null}</c>), <c>Solid</c>,
		/// <c>LinearGradient</c>, <c>RadialGradient</c>, <c>Resource</c> (a
		/// <c>{StaticResource}</c> reference to <see cref="ResourceKey"/>), or <c>System</c> (a
		/// <c>{DynamicResource {x:Static SystemColors.ResourceKey}}</c> reference), or <c>Image</c>
		/// (an <c>ImageBrush</c> of <see cref="ImageSource"/>), or <c>ColorResource</c> (a
		/// SolidColorBrush whose Color is <c>{StaticResource ResourceKey}</c>), or <c>Drawing</c> / <c>Visual</c>
		/// (a DrawingBrush / VisualBrush whose content is left untouched: <c>design/set-brush</c> then rewrites only
		/// Stretch, Opacity and the tile settings in place; v48).</summary>
		public string Kind { get; set; } = "Solid";
		/// <summary>For a <c>Resource</c> brush, the referenced resource key; for a <c>System</c>
		/// brush, the SystemColors member (<c>ControlBrushKey</c>).</summary>
		public string ResourceKey { get; set; } = "";
		/// <summary>For an <c>Image</c> brush, the authored image URI (relative to the document).</summary>
		public string ImageSource { get; set; } = "";
		/// <summary>For an <c>Image</c> brush, its Stretch, or empty for the default (Fill).</summary>
		public string Stretch { get; set; } = "";
		/// <summary>An <c>Image</c> brush's TileMode (<c>Tile</c>, <c>FlipX</c>, <c>FlipY</c>, <c>FlipXY</c>), or empty
		/// for the default (None). v48.</summary>
		public string TileMode { get; set; } = "";
		/// <summary>An <c>Image</c> brush's AlignmentX (<c>Left</c>, <c>Right</c>), or empty for Center. v48.</summary>
		public string AlignmentX { get; set; } = "";
		/// <summary>An <c>Image</c> brush's AlignmentY (<c>Top</c>, <c>Bottom</c>), or empty for Center. v48.</summary>
		public string AlignmentY { get; set; } = "";
		/// <summary>An <c>Image</c> brush's Viewport as authored <c>x,y,width,height</c>, or empty when unset. v48.</summary>
		public string Viewport { get; set; } = "";
		/// <summary>An <c>Image</c> brush's ViewportUnits (<c>Absolute</c>), or empty for RelativeToBoundingBox. v48.</summary>
		public string ViewportUnits { get; set; } = "";
		/// <summary>An <c>Image</c> brush's Viewbox as authored <c>x,y,width,height</c>, or empty when unset. v48.</summary>
		public string Viewbox { get; set; } = "";
		/// <summary>An <c>Image</c> brush's ViewboxUnits (<c>Absolute</c>), or empty for RelativeToBoundingBox. v48.</summary>
		public string ViewboxUnits { get; set; } = "";
		/// <summary>The brush's own <c>Transform</c> and <c>RelativeTransform</c> as simple operations (none = unset), for every brush
		/// kind that has pixels of its own (not <c>Null</c>, <c>Resource</c> or <c>System</c>). v52.</summary>
		public List<DesignerTransformOp> Transform { get; set; } = new List<DesignerTransformOp>();
		public List<DesignerTransformOp> RelativeTransform { get; set; } = new List<DesignerTransformOp>();
		/// <summary>A solid brush's color as <c>#AARRGGBB</c>.</summary>
		public string Color { get; set; } = "";
		public double Opacity { get; set; } = 1;
		public double StartX { get; set; }
		public double StartY { get; set; }
		public double EndX { get; set; } = 1;
		public double EndY { get; set; } = 1;
		public double CenterX { get; set; } = 0.5;
		public double CenterY { get; set; } = 0.5;
		public double OriginX { get; set; } = 0.5;
		public double OriginY { get; set; } = 0.5;
		public double RadiusX { get; set; } = 0.5;
		public double RadiusY { get; set; } = 0.5;
		/// <summary><c>RelativeToBoundingBox</c> or <c>Absolute</c>.</summary>
		public string MappingMode { get; set; } = "RelativeToBoundingBox";
		/// <summary><c>Pad</c>, <c>Reflect</c> or <c>Repeat</c>.</summary>
		public string SpreadMethod { get; set; } = "Pad";
		public List<DesignerGradientStopInfo> Stops { get; set; } = new List<DesignerGradientStopInfo>();
		/// <summary>How the brush that a <c>Resource</c> or <c>ColorResource</c> refers to looks, only to show it; null when the host does not tell.</summary>
		public DesignerBrushInfo? Preview { get; set; }
	}

	public sealed class DesignerGradientStopInfo
	{
		/// <summary><c>#AARRGGBB</c>.</summary>
		public string Color { get; set; } = "";
		public double Offset { get; set; }
	}

	/// <summary>
	/// Defines the property kinds a snapshot consumer must never submit through a generic scalar
	/// editor.  <see cref="DesignerPropertyInfo.IsReadOnly"/> remains the host's explicit flag,
	/// but opaque and reference-shaped values are an edit boundary even when an older or faulty
	/// host omits that redundant flag.
	/// </summary>
	public static class DesignerPropertySemantics
	{
		public static bool IsReadOnly(DesignerPropertyInfo property)
		{
			if (property == null)
				throw new ArgumentNullException(nameof(property));
			return property.IsReadOnly || property.Kind is "Unsupported" or "Reference" or "ReadOnly";
		}
	}

	/// <summary>Versioned edit set returned by session/flush; applied atomically at BaseVersion.</summary>
	public sealed class DesignerEditSet
	{
		public string SessionId { get; set; } = "";
		public string DocumentId { get; set; } = "";
		public long BaseVersion { get; set; }
		public List<DesignerSourceFileSnapshot> Files { get; set; } = new List<DesignerSourceFileSnapshot>();
	}

	/// <summary>Response to <c>design/copy-elements</c>: one XAML snippet per copied element (an
	/// element whose ancestor is also copied travels inside that ancestor's snippet).</summary>
	public sealed class DesignerCopyResult
	{
		public bool Accepted { get; set; }
		public string Error { get; set; } = "";
		public List<string> Snippets { get; set; } = new List<string>();
	}

	/// <summary>Hit-test result. ComponentName/ComponentType (WinForms) or Chain/PickPath
	/// (WinUI) depending on the backend.</summary>
	public sealed class DesignerHitTestResult
	{
		public string ComponentName { get; set; } = "";
		public string ComponentType { get; set; } = "";
		/// <summary>Named elements under the point, innermost first (WinUI shape).</summary>
		public List<string> Chain { get; set; } = new List<string>();
		/// <summary>Tree path of the innermost hit when it has no name (WinUI shape).</summary>
		public string PickPath { get; set; } = "";
		/// <summary>Whether anything was hit at all. Needed because the document ROOT's own
		/// <see cref="PickPath"/> is the empty string (paths are built root-first, see
		/// <c>WpfSurfaceHostService.BuildNode</c>), which is otherwise indistinguishable from
		/// "hit nothing" - so a click on the root used to clear the selection instead of
		/// selecting the root, making the Window/UserControl impossible to select or resize.
		/// Backends that never report a root hit can leave this false and keep using PickPath.</summary>
		public bool Hit { get; set; }
	}

	/// <summary>Runtime capabilities and toolbox catalog (WinUI shape).</summary>
	public sealed class DesignerCapabilities
	{
		public string Runtime { get; set; } = "";
		public string Version { get; set; } = "";
		public string SessionId { get; set; } = "";
		public List<DesignerToolboxItemInfo> Toolbox { get; set; } = new List<DesignerToolboxItemInfo>();
		/// <summary>The shared control concept ("Stack", "Button", "Text Input", ...) of each framework type, keyed by
		/// its bare name (GTK's "GtkButton" is "Button"): what picks a type's Toolbox category and Outline glyph when the
		/// IDE has no mapper of its own for the framework. Empty: every type is "Other".</summary>
		public Dictionary<string, string> ControlConcepts { get; set; } = new Dictionary<string, string>();
	}

	/// <summary>Where a newly inserted or moved element goes inside a layout-structured container.
	///
	/// A free-form canvas takes a position; a layout container does not, and every framework spells
	/// the alternative differently - GTK's Box inserts at a child index, its Grid at a column/row,
	/// WPF's StackPanel at an index and its Grid at (Row, Column) and RowSpan/ColumnSpan, WinForms'
	/// FlowLayoutPanel at an index and its TableLayoutPanel at a cell. All of that is the same
	/// decision, so it is one protocol shape rather than one argument list per framework.
	///
	/// Exactly one of <see cref="Index"/> / <see cref="Cell"/> / a <see cref="Rect"/> is meaningful,
	/// chosen by the container's own capability, so a backend that does not understand one of them
	/// says so by leaving it null rather than by being handed an argument it must ignore.
	/// </summary>
	public sealed class DesignerDropTarget
	{
		/// <summary>Keep a newly dropped free-form control within its parent's client area.</summary>
		public bool ConstrainToContainer { get; set; }

		/// <summary>The container the element goes into, as a tree path. Null means the surface root.</summary>
		public string ContainerId { get; set; } = "";

		/// <summary>Insertion index among the container's children (a Box, StackPanel,
		/// FlowLayoutPanel, ItemsRepeater). Null when the container is not index-addressed, or when
		/// the caller only knows the point and wants the backend to decide.</summary>
		public int? Index { get; set; }

		/// <summary>The grid cell to occupy: column, row and their spans (a Grid, TableLayoutPanel).
		/// Null when the container is not grid-addressed. Spans default to 1.</summary>
		public DesignerGridCell? Cell { get; set; }

		/// <summary>A free-form position in design coordinates, for a Canvas or any container whose
		/// children are positioned rather than ordered. Null when the container is layout-structured
		/// and <see cref="Index"/> or <see cref="Cell"/> carries the intent instead.</summary>
		public double[]? Rect { get; set; }

		/// <summary>The width and height that the user has drawn for the new element. Null for its default size; an older host ignores it.</summary>
		public double[]? Size { get; set; }

		/// <summary>How the container arranges its children, as reported by the host. Lets a client
		/// pick the right drop shape without hardcoding a per-framework type list, and lets the host
		/// say "this one is a box, ask me for an index" rather than rejecting a grid cell.</summary>
		public string Arrangement { get; set; } = "";

		/// <summary>Where a caret or highlight should be drawn to preview this drop: the gap between
		/// two children, the outline of one grid cell, or the element's own rect. Null when the host
		/// has nothing to draw, in which case a client should just drop without a preview.</summary>
		public double[]? Indicator { get; set; }
	}

	/// <summary>A cell in a grid-addressed container.</summary>
	public sealed class DesignerGridCell
	{
		public int Column { get; set; }
		public int Row { get; set; }
		public int ColumnSpan { get; set; } = 1;
		public int RowSpan { get; set; } = 1;
	}

	/// <summary>How a container arranges its children. Reported by the host rather than inferred by
	/// the client from a type list, because the type list is per-framework and this is not.</summary>
	public static class DesignerArrangements
	{
		/// <summary>Children are positioned freely: the drop needs a rect.</summary>
		public const string Freeform = "Freeform";

		/// <summary>Children are stacked along one axis: the drop needs an index.</summary>
		public const string Stack = "Stack";

		/// <summary>Children occupy grid cells: the drop needs a cell.</summary>
		public const string Grid = "Grid";

		/// <summary>Children are pages of a single selected slot (a TabControl, Notebook): the drop
		/// needs an index and there is no position to preview between siblings.</summary>
		public const string Pages = "Pages";
	}

	public sealed class DesignerToolboxItemInfo
	{
		public string Name { get; set; } = "";
		public string DisplayName { get; set; } = "";
		public string Category { get; set; } = "";
		public string Template { get; set; } = "";
		public string XamlNamespace { get; set; } = "";
		public string TypeName { get; set; } = "";
		/// <summary>Declarative Toolbox filters advertised by this item. These are data only: the
		/// workbench evaluates them against the active designer's declared consumer filters and
		/// never loads the item's assembly merely to decide whether to show it.</summary>
		public List<DesignerToolboxFilterInfo> Filters { get; set; } = new();
	}

	/// <summary>A transport-safe form of <c>ToolboxItemFilterAttribute</c>. Custom filters are
	/// intentionally not treated as a string match: they require a designer-provided evaluator.</summary>
	public sealed class DesignerToolboxFilterInfo
	{
		public string FilterString { get; set; } = "";
		public string FilterType { get; set; } = "Require";
	}

	/// <summary>The filter strings the OpenDevelop designers declare as a toolbox consumer, matched
	/// against <c>ToolboxItemFilterAttribute</c> rules on third-party controls. A control opts in or
	/// out of a designer with e.g. <c>[ToolboxItemFilter("WinFormsDesigner", ToolboxItemFilterType.Prevent)]</c>.</summary>
	public static class DesignerToolboxFilters
	{
		public const string WpfDesigner = "WpfDesigner";
		public const string WpfSurface = "WpfSurface";
		public const string WinFormsDesigner = "WinFormsDesigner";

		public static readonly IReadOnlyList<DesignerToolboxFilterInfo> Wpf = new[] {
			new DesignerToolboxFilterInfo { FilterString = WpfDesigner },
			new DesignerToolboxFilterInfo { FilterString = WpfSurface }
		};

		public static readonly IReadOnlyList<DesignerToolboxFilterInfo> WinForms = new[] {
			new DesignerToolboxFilterInfo { FilterString = WinFormsDesigner }
		};
	}

	/// <summary>Workflow-level argument projection. It deliberately carries no CoreWF runtime
	/// object so an out-of-process workflow host can expose its ActivityBuilder metadata safely.</summary>
	public sealed class WorkflowArgumentInfo
	{
		public string Name { get; set; } = "";
		public string TypeName { get; set; } = "Object";
		public string Direction { get; set; } = "In";
		public string DefaultValue { get; set; } = "";
	}

	/// <summary>Workflow variable projection for an activity scope. Like arguments, this
	/// deliberately remains transport-only and never leaks CoreWF types to the addin.</summary>
	public sealed class WorkflowVariableInfo
	{
		public string Name { get; set; } = "";
		public string TypeName { get; set; } = "Object";
		public string Scope { get; set; } = "Root activity";
		/// <summary>Structural activity path for mutations (empty string is the root).</summary>
		public string ScopeId { get; set; } = "";
		public string DefaultValue { get; set; } = "";
	}

	/// <summary>Cross-process result of executing the current CoreWF document.</summary>
	public sealed class WorkflowRunResult
	{
		public bool Succeeded { get; set; }
		public string Message { get; set; } = "";
		public Dictionary<string, string> Outputs { get; set; } = new();
		public List<string> Trace { get; set; } = new();
	}

	/// <summary>Transport-only snapshot of a running CoreWF document. Element IDs are the same
	/// structural paths used by the workflow designer tree, never CoreWF runtime objects.</summary>
	public sealed class WorkflowDebugState
	{
		public bool IsRunning { get; set; }
		public bool IsPaused { get; set; }
		/// <summary>True when the instance is waiting for an external Bookmark rather than
		/// executing or stopped at a debugger breakpoint.</summary>
		public bool IsIdle { get; set; }
		public string CurrentElementId { get; set; } = "";
		public List<string> BreakpointElementIds { get; set; } = new();
		/// <summary>Root workflow In/InOut arguments materialized for this run. CoreWF tracking does
		/// not safely expose arbitrary lexical variables, so this is intentionally the reliable,
		/// user-provided portion of the paused variable view.</summary>
		public Dictionary<string, string> Inputs { get; set; } = new();
		/// <summary>External bookmarks at which the current workflow instance is idle. These are
		/// names/owners only; the addin can resume one without receiving a runtime Bookmark object.</summary>
		public List<WorkflowBookmarkInfo> Bookmarks { get; set; } = new();
		/// <summary>Activity tracking records observed so far in the active run. These are plain
		/// strings so inspecting a paused workflow neither resumes it nor crosses the runtime boundary.</summary>
		public List<string> Trace { get; set; } = new();
		/// <summary>Designer-level activity stack for the current pause. This deliberately uses
		/// stable document IDs rather than exposing CoreWF runtime objects over DDP.</summary>
		public List<WorkflowDebugFrame> CallStack { get; set; } = new();
	}

	/// <summary>A transport-only workflow debugger frame. Virtual nodes such as a Switch case
	/// are retained so the stack matches what the designer canvas displays.</summary>
	public sealed class WorkflowDebugFrame
	{
		public string ElementId { get; set; } = "";
		public string DisplayName { get; set; } = "";
		public string TypeName { get; set; } = "";
	}

	public sealed class WorkflowBookmarkInfo
	{
		public string Name { get; set; } = "";
		public string OwnerDisplayName { get; set; } = "";
	}

	/// <summary>Syntax-only validation result for a C# (<c>=</c>) or Visual Basic
	/// (<c>=vb:</c>) workflow expression.</summary>
	public sealed class WorkflowExpressionValidation
	{
		public bool IsValid { get; set; }
		public List<string> Diagnostics { get; set; } = new();
		/// <summary>Structured Roslyn diagnostics whose offsets are relative to the user-entered
		/// expression (rather than the generated host wrapper).</summary>
		public List<WorkflowExpressionDiagnostic> Details { get; set; } = new();
	}

	public sealed class WorkflowExpressionDiagnostic
	{
		public string Code { get; set; } = "";
		public string Message { get; set; } = "";
		public int Line { get; set; }
		public int Column { get; set; }
		public int Length { get; set; }
	}

	/// <summary>CoreWF model-validation result returned without executing a workflow.</summary>
	public sealed class WorkflowValidationResult
	{
		public bool IsValid { get; set; }
		public List<WorkflowValidationDiagnostic> Diagnostics { get; set; } = new();
	}

	public sealed class WorkflowValidationDiagnostic
	{
		public string Message { get; set; } = "";
		public string ElementId { get; set; } = "";
		public string PropertyName { get; set; } = "";
		public bool IsWarning { get; set; }
	}

	/// <summary>Contextual symbols offered by the lightweight workflow expression editor.</summary>
	public sealed class WorkflowExpressionCompletion
	{
		public List<string> Items { get; set; } = new();
	}

	/// <summary>Parse/layout diagnostic with an optional source range. Line and columns are
	/// one-based; an absent end column is represented by zero so older hosts remain wire-compatible.
	/// The shell must treat a zero range as a point diagnostic rather than guessing from the message.</summary>
	public sealed class DesignerDiagnostic
	{
		public string Severity { get; set; } = "Error";
		public string Message { get; set; } = "";
		/// <summary>The text of the IDE, in its language, that takes the line as {0} and the message as {1}. Empty when the message is the whole text.</summary>
		public string ResourceKey { get; set; } = "";
		public string FileName { get; set; } = "";
		public int Line { get; set; }
		public int Column { get; set; }
		public int EndColumn { get; set; }
	}

	/// <summary>Result of loading App.xaml / merged resources into the child.</summary>
	public sealed class DesignerAppResourcesResult
	{
		public bool Success { get; set; }
		public string Error { get; set; } = "";
	}

	/// <summary>One <c>DesignerActionItem</c> exposed by a component's smart tag
	/// (<c>DesignerActionService.GetComponentActions</c>), serialized so the parent can render
	/// a popup without ever holding the live <c>DesignerActionList</c>/<c>DesignerActionItem</c>
	/// object (WinForms shape; Microsoft backend only - see
	/// <c>design/list-smart-tag-actions</c>).</summary>
	public sealed class DesignerSmartTagActionInfo
	{
		/// <summary>Index of the owning <c>DesignerActionList</c> within
		/// <c>DesignerActionListCollection</c>, needed to re-locate the same item on a later
		/// <c>design/invoke-smart-tag-method</c> call (the live list is never cached server-side
		/// between calls).</summary>
		public int ListIndex { get; set; }
		/// <summary>Index of the item within <c>DesignerActionList.GetSortedActionItems()</c>.</summary>
		public int ItemIndex { get; set; }
		/// <summary>"Method" | "Property" | "Editor" | "Text" | "Header". For "Editor" the IDE opens its own editor of the property
		/// <see cref="MemberName"/>: the method would open a dialog in the host process.</summary>
		public string Kind { get; set; } = "Text";
		public string DisplayName { get; set; } = "";
		public string Description { get; set; } = "";
		public string Category { get; set; } = "";
		/// <summary>Backing member name for a Method or Property item (<c>MemberName</c>).</summary>
		public string MemberName { get; set; } = "";
		/// <summary>Current value for a Property item, invariant-string encoded like
		/// <see cref="DesignerPropertyInfo.Value"/>. Empty for Method/Text/Header items.</summary>
		public string Value { get; set; } = "";
		public string TypeName { get; set; } = "";
		public bool IsEnum { get; set; }
		public bool IsNull { get; set; }
		public bool IsReadOnly { get; set; }
		/// <summary>Element id that owns <see cref="MemberName"/> for a Property item - almost
		/// always the selected component's own element id, since the great majority of
		/// <c>DesignerActionPropertyItem</c>s simply forward to a same-named property on the
		/// component itself. Lets the client commit an edit through the existing
		/// <c>design/set-property</c> RPC without a new "set smart tag property" method.</summary>
		public string PropertyOwnerElementId { get; set; } = "";
		/// <summary>The property of the list is not simply that of the component: it has another name there, or the opposite value, as "Enable
		/// Editing" of a grid, which is its ReadOnly. It is set by <c>design/invoke-smart-tag-method</c> with the value then.</summary>
		public bool IsSetByList { get; set; }
		public List<string> AllowedValues { get; set; } = new();
	}

	/// <summary>Response to <c>design/list-smart-tag-actions</c>.</summary>
	public sealed class DesignerSmartTagActions
	{
		public bool Accepted { get; set; }
		public string Error { get; set; } = "";
		public List<DesignerSmartTagActionInfo> Items { get; set; } = new();
	}

	/// <summary>One <c>DesignerVerb</c> (VS's right-click context-menu item for a selected
	/// component - e.g. <c>TabControlDesigner</c>'s "Add Tab"/"Remove Tab" - distinct from a
	/// smart-tag action, see <see cref="DesignerSmartTagActionInfo"/>).</summary>
	public sealed class DesignerVerbInfo
	{
		/// <summary>Index within <c>ComponentDesigner.Verbs</c>, needed to re-locate the same verb
		/// on a later <c>design/invoke-verb</c> call (the live collection is never cached
		/// server-side between calls).</summary>
		public int Index { get; set; }
		public string Text { get; set; } = "";
		public string Description { get; set; } = "";
		public bool Enabled { get; set; } = true;
		public bool Visible { get; set; } = true;
		/// <summary>When set, the verb takes a text argument the IDE asks for before <c>design/invoke-verb</c>.</summary>
		public DesignerVerbInput? Input { get; set; }
	}

	/// <summary>The text a verb asks for. <see cref="Multiline"/> edits a block (a template, a menu outline) rather than
	/// one value; <see cref="Default"/> is the current value.</summary>
	public sealed class DesignerVerbInput
	{
		public string Title { get; set; } = "";
		public string Prompt { get; set; } = "";
		public string Default { get; set; } = "";
		public bool Multiline { get; set; }
	}

	/// <summary>Response to <c>design/list-verbs</c>.</summary>
	public sealed class DesignerVerbs
	{
		public bool Accepted { get; set; }
		public string Error { get; set; } = "";
		public List<DesignerVerbInfo> Items { get; set; } = new();
	}

	/// <summary>Response to <c>design/get-type-icon</c>: the real WinForms toolbox icon for a
	/// CLR type (e.g. <c>System.Windows.Forms.Button</c>), the same 16x16 embedded-resource icon
	/// real Visual Studio's Toolbox/smart-tag/insert-item UI uses
	/// (<c>System.Drawing.ToolboxBitmapAttribute.GetImageFromResource</c>) - not a VS chrome icon
	/// from the VS2017 Image Library. <see cref="PngBase64"/> is empty (with
	/// <see cref="Accepted"/> still true) when the type has no such resource - the caller falls
	/// back to its own placeholder rather than treating that as an error.</summary>
	public sealed class DesignerTypeIconResult
	{
		public bool Accepted { get; set; }
		public string Error { get; set; } = "";
		public string PngBase64 { get; set; } = "";
	}
}
