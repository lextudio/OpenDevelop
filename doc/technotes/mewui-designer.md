# MewUI visual designer

## MXAML document model (.mxaml)

The designer's authoritative layout document is a dedicated XML dialect (.mxaml), replacing
the previous C#-syntax-tree approach. The Aprillz.MewUI runtime stays C#-first: generated
applications compile from a strict InitializeComponent partial that is GENERATED from the
.mxaml by the project's build target (via the MewUIGen tool) and never exists as an editable file.

Key properties of the format:
- Root element `<Window>` carries `Class` (partial class name) and control attributes.
- Child elements nest by containment; only container types accept children.
- Attribute values are always strings; the property registry decides literal kind at
  generation time, eliminating the entire class of "numeric string breaks compilation" bugs.
- Whole-tree uniqueness validation catches duplicate names and invalid identifiers at parse
  time with line/column positions.

The engine lives in `LeXtudio.MewUI.Xaml` (dependency-free, System.Xml.Linq only) alongside
`MewUICSharpGenerator` for the build-time code emission. See
[`mxaml.md`](mxaml.md) for the full specification.

The workbench shell uses the common `Designer.Shell.DesignerSelectionController` for the MXAML
outline, stable-name selection restoration and `MewUIPropertyAdapter` recreation. MXAML source
generation and MewUI container semantics remain backend-owned.
Undo, Redo and Delete also pass through the common `DesignerCommandController`; MewUI retains the
MXAML/RPC mutation implementation while the shell owns command gating and re-entrancy.

## Implemented process boundary (2026-08-23)

The MewUI designer now follows the shared DDP process architecture. The in-process AddIn owns only
the OpenDevelop surface, Toolbox, Outline and Properties adapters. `MewUIDesigner.Host` exclusively
owns the `MxamlDocument` model, edit history and serialization; the main process does not own an
editable MewUI runtime tree. The
integration test asserts the child process and performs property edits, insertion, undo/redo and
save across the RPC boundary. The design view uses the same `DesignerCanvas` shell as WinForms,
WPF, WinUI/Uno and GTK 4. Its declared toolbar capabilities are exactly Zoom, Fit and Gridlines;
editing and lifecycle commands do not appear as fake canvas buttons.

Multiple MewUI windows now share one `MewUIDesigner.Host` process. `MewUIDesignerHostClient` is a
per-document lease with its own `DocumentId`; the shared connection owns the child process and every
mutation/flush/reorder RPC includes that `documentId`. The host stores a separate
`DocumentSession` for each MXAML file, including document state, version, file name and
undo history, and `session/close` removes only the closed document. MainWindow and SettingsWindow
therefore report the same host PID while source transforms and saves stay isolated.

`MewUIDesigner.Host` uses the common `DesignerChildHost` bootstrap and exits when either graceful
`shutdown` completes or the parent RPC transport disappears. Consequently an IDE crash/kill does
not strand a MewUI host as an orphan; normal multi-window sharing and the idle grace period remain
owned by the parent-side broker.

The shared process lifecycle is governed by
[`designer-common.md`](designer-common.md#shared-host-lifecycle-design-2026-08-23). The common
broker replaces the private static lease counter, retains an idle process for ten seconds,
coordinates one replacement after failure, and reopens every live MXAML document from its latest
parent snapshot. Explicit restart is pool-wide and restores sibling windows and unsaved MXAML
transformations instead of invalidating their clients. On macOS and Windows `MewUIRenderer` renders
real MewUI controls into an offscreen frame and reports arranged bounds; on Linux the host
intentionally remains model-only and reports that there is no frame. Both forms obey the same
version and recovery-generation checks.

Recovery notifications are marshalled as a whole to the WPF dispatcher. In particular,
`OutputChannel.Write` must not run on the broker worker while a workbench command synchronously
waits for recovery: the output channel is UI-affine and that ordering previously deadlocked the
two-window `terminate-host` scenario after the replacement process had already started. Recovery
also has a 45-second linked cancellation boundary so a failed replacement cannot occupy the UI
request indefinitely.

The two-window integration coverage verifies shared PID/distinct document ids, pad and edit
isolation, closing one document without affecting its sibling, forced shared-host recovery,
pool-wide explicit restart, unsaved generated-code preservation and independent saves. Status
automation exposes the same lifecycle identity fields as GTK even when render revisions are zero.

## Superseded C#-designer design

The following C# / `.Designer.cs` design was the pre-MXAML proposal. It is retained only to make
the reversal traceable; it is not an accepted input, migration path, or implementation contract.

MewUI is a C#-first UI framework (`Aprillz.MewUI`), so its designer must not translate the
document to XAML or treat a runtime object graph as the editable model. The C# syntax tree is the
authoritative document. Every toolbox insertion, deletion and Properties-pad change is a Roslyn
source transformation, is reparsed immediately, participates in undo/redo, marks the shared
`OpenedFile` dirty, and is saved through the normal multi-view document pipeline.

This follows the safety and consistency rules established by the WinForms, WPF and WinUI
designers while accounting for MewUI's different source language:

| Concern | Existing designers | MewUI implementation |
|---|---|---|
| Authority | `.Designer.cs` or XAML source | C# syntax tree |
| Preview model | child-owned runtime tree | safe WPF projection of the parsed MewUI tree |
| Selection | generated/session element id | syntax-span id, regenerated after every edit |
| Toolbox | source edit followed by reload | object creation inserted in `Children`/`Content` |
| Properties | source-backed adapter | source-backed `MewUIPropertyAdapter` |
| Undo/redo | source snapshots | C# text snapshots, reparsed on restore |
| Automation | `od.*-designer.*` DevFlow actions | `od.mewui-designer.*` |

The preview deliberately does not execute the user's top-level statements. MewUI applications can
perform arbitrary work during construction, so in-process execution would violate the designer
isolation invariant. The projection preserves hierarchy, control kind, text/content and selection;
unsupported custom controls remain visible as labelled containers instead of disappearing. This is
the safe-mode equivalent of the other designers' out-of-process boundary and keeps editing usable
even before a project has built.

## Window file convention

The supported design unit is deliberately the same shape developers already understand from
WinForms: one independently constructible partial Window split across behavior and generated
layout files.

`MainWindow.cs` is user-owned:

```csharp
public partial class MainWindow : Window
{
    public MainWindow() => InitializeComponent();

    void saveButton_Click() { /* application behavior */ }
}
```

`MainWindow.Designer.cs` is designer-owned:

```csharp
public partial class MainWindow
{
    private StackPanel rootPanel = null!;
    private Button saveButton = null!;

    private void InitializeComponent()
    {
        rootPanel = new StackPanel();
        saveButton = new Button();

        Title = "Main";
        WindowSize = WindowSize.Resizable(900, 700);
        saveButton.Content = "Save";
        saveButton.Click += saveButton_Click;

        rootPanel.Children(saveButton);
        Content = rootPanel;
    }
}
```

Consequences of this contract:

- `new MainWindow()` is itself a real MewUI `Window` and can be passed directly to
  `Application.Run`, `Show` or `ShowDialogAsync`.
- behavior, state and handler bodies never get regenerated;
- fields, element construction, Window properties and event hookups live in the generated part;
- opening `MainWindow.Designer.cs` directly remains a plain source edit; Design attaches only to
  `MainWindow.cs`;
- the designer registers both files in the same view transaction, marks only the generated file
  dirty, and saves source changes without rewriting the behavior part;
- field names are the stable component identities. Rename updates the declaration and every
  generated reference atomically; insert and delete create/remove both field and construction.

The earlier top-level-statement form remains ordinary valid MewUI code, but it is intentionally no
longer a designable document. It has no isolated Window type, no safe behavior/generated boundary,
and no unambiguous ownership for source generation. Projects migrate by extracting each top-level
Window into the two partial files above.

## Detection and attachment

`MewUIDesignerDisplayBinding` attaches only when the primary C# file contains a partial class that
derives from `Window`, its constructor invokes `InitializeComponent`, and the co-located
`Name.Designer.cs` contains the matching partial class and method. It rejects generated files and
top-level fluent code, so it does not steal ordinary C# or WinForms documents. The secondary view
registers both `OpenedFile` instances and external edits are reloaded through the normal workbench
lifecycle.

## Strict generated-code grammar

Unlike ordinary application C#, the generated part is a serialization format with one canonical
shape. The Roslyn backend accepts and emits these ordered sections:

1. instantiate every generated field with a standalone assignment;
2. assign Window and control properties with standalone statements;
3. attach events with standalone statements;
4. establish containment with `parent.Children(child, ...)`;
5. finish with `Content = rootField`.

For example:

```csharp
private void InitializeComponent()
{
    rootPanel = new StackPanel();
    heading = new Label();
    saveButton = new Button();

    heading.Text = "Hello";
    saveButton.Content = "Save";

    rootPanel.Children(heading, saveButton);
    Content = rootPanel;
}
```

Generated code does not use `this.`, object initializers, nested assignment, nested `new`, or fluent
property chains. This restriction makes every component and edit boundary unambiguous. A toolbox
insert adds a field declaration, a construction statement, optional default property statement,
and one parent relationship argument. The generated field name is the stable component identity;
renames and deletions update its complete generated relationship.

The initial catalog covers Window, common panels and content containers, Label/Button/TextBox,
selection controls, ranges, lists and Image. Unknown project controls are retained in the tree when
nested under a recognized control but are not synthesized from the toolbox until their metadata is
known.

## Current user experience

The Design view contributes all three standard designer pads:

- Toolbox: standard MewUI controls; double-click inserts into the selected/root container.
- The Toolbox is the shared Tools pad list (`SharedToolbox`, scope "mewui", through
  `DesignerToolboxScope`): control/category filtering is case-insensitive and a hidden selection is
  cleared. Enter and double-click both insert the selected item. With the Source half of a
  Design/Source split focused the pad keeps this list, and a control dropped onto the `.mxaml`
  goes on its own line in the innermost container under the drop point: a panel takes any number
  of children, a content control (Window, Border, ScrollViewer, GroupBox, ...) only its first.
- Outline: the parsed source hierarchy; selecting a node synchronizes the Properties pad. It is
  also the Outline pad's content while the Source pane has focus, like the toolbox list above.
- Properties: identity, text/content, layout, appearance and enabled-state properties; edits land
  in MXAML and are checked by the MXAML property catalogue before they are accepted.

The surface supports click selection and the workbench Undo, Redo and Delete commands. Parse errors
are displayed without overwriting invalid source. Merely opening Design never reformats the file;
serialization occurs only after a designer mutation.

## Automation and coverage

Debug builds expose:

- `od.mewui-designer.status`
- `od.mewui-designer.select`
- `od.mewui-designer.toolbox.insert`
- `od.mewui-designer.toolbox.filter`
- `od.mewui-designer.set-property`
- `od.mewui-designer.delete`
- `od.mewui-designer.undo` / `redo`
- `od.mewui-designer.zoom` / `fit` / `gridlines`
- `od.mewui-designer.refresh` / `restart-host` / `show-source`

`MewUIDesigner.Tests` covers MXAML parsing, property round-trip, insertion/deletion,
undo/redo and invalid-source recovery. `tests/fixtures/MewUIFixture` is the real project fixture used
for full-workbench integration. `MewUIDesignerTests` additionally proves that the live Tools pad
hosts the MewUI catalogue, the live Outline pad hosts the parsed hierarchy, selection populates
the real Properties pad with `MewUIPropertyAdapter`, and Zoom/Fit/Gridlines work through the common
canvas. It also covers two independently designable windows, nested insertion, generated-file
save, delete/undo/redo with selection restoration, close/reopen with element reselection,
cross-file save safety, refresh, child-process restart, and reopening a second window against the
same live host process. As with all xUnit v3 projects in
this repository, execute tests with `dotnet run --project ... --`, not `dotnet test`.

MewUI's Outline/Properties synchronization now goes through the shared
`DesignerPadController`. MXAML tree rebuilds, stable-id reselection, Outline commits and
`MewUIPropertyAdapter` rebinding therefore follow the same shell contract as GTK 4, including the
Outline notification re-entry guard. Toolbox-filter automation uses the common
`DesignerDevFlowResults` JSON envelope; the cross-designer contract and lifecycle stress gate are
documented in [`designer-common.md`](designer-common.md#shared-shell-contracts-completed-2026-08-24).

MewUI uses the same ordered multi-selection contract: Ctrl-click toggles an element,
`od.mewui-designer.multi-select` replaces the set, Outline follows the primary element and the
Properties pad receives their common editable property intersection through
`DesignerMultiPropertyAdapter`, which broadcasts edits to each `MewUIPropertyAdapter`. Tree
regeneration restores the complete set by generated field id rather than retaining only the first
element. Integration drives the realized shared Properties-pad `PropertyItem` while two elements
are selected and verifies the broadcast value in generated MXAML; selection automation returns
the same ordered `selectedIds`/`primarySelectedId`/`selectionCount` schema as the other four
designers.

Undo, Redo and Delete now use the shared `DesignerCommandController`. The isolated MewUI document
session tracks its undo/redo depths and publishes them with every state response, giving routed
commands, `IUndoHandler` and automation one authoritative enablement result.

MewUI events now use the same Properties-pad event contract as WinForms, WinUI and GTK. The child
publishes the catalogued events and existing handlers in `DesignerElementNode.Events`, implements
versioned `design/set-event` with `MxamlDocument.SetEvent`, and flushes the resulting event
attribute to canonical MXAML. `MewUIPropertyAdapter` supplies `IPropertyGridEventSource` and
`IEventBindingHost`; integration binds `MouseDown` through the real Properties-pad selected object and
asserts the saved `MouseDown="heading_MouseDown"` source.

*(Updated 2026-10-14; this paragraph previously described an earlier state.)* The preview is real
MewUI: `MewUIRenderer` instantiates the built-in controls and renders them offscreen through the
window's own frame path, and publishes their arranged bounds. The client therefore implements
`IDesignHostHitTesting` (`design/hit-test` against those bounds) and `IDesignHostBounds`
(`design/set-bounds`), the latter accepted only for direct Canvas children, whose Left/Top/Width/
Height are an editable position contract.

Current deliberate gaps: free-form pointer positioning outside a Canvas is not implemented, because
in a Stack/Dock/Wrap/Grid panel the arranged position is the layout's output, not an authored
value; such a drag reorders siblings instead. Child reorder is integration-covered. Pointer-gesture
journeys (toolbox drag onto the preview) need the OS pointer injection to reach the app; when it
delivers no events (as on 2026-10-14, when a display-less session also made GTK's Silk.NET monitor
inventory empty) they fail independently of the designer.

**Event handler creation (2026-10-14).** Double-clicking an event in the Properties pad binds the
attribute (as before) and then creates or opens the handler in the user's `<file>.mxaml.cs`, in the
class the root `Class` names (else the file's first class), as the WPF designer does. The IDE does
this with Roslyn (`MewUICodeBehindHandlers`); the host never touches project code. An open editor's
buffer is edited (its own undo stack), otherwise the file is rewritten keeping its BOM, and only the
inserted method is formatted. MewUI events are `Action`/`Action<T>` delegates whose parameters depend on the control.

**Events per control (2026-12-22).** `MewUIEventCatalog` lists each control's own events and those every control has, with
the handler's parameters. The host offers and accepts only these, and the add-in compiles the same file for the method it
creates; a unit test compares the list with the Aprillz.MewUI runtime. Before this, every element offered the same eight
names, so `Click` on a Label produced code that did not compile. Such an attribute in an older file is kept, reported and
generated as a comment. The Window's own events used to be lost: they were not generated, and an edit in the designer
removed them from the file.

## Clipboard and Duplicate (2026-10-14)

The surface's context menu now offers Cut, Copy, Paste and Duplicate beside Delete, matching the
WPF, WinForms, WinUI and GTK designers. The host implements the shared `design/copy-elements` and
`design/paste-elements` contracts over the MXAML model (`MxamlDocument.CopySnippets`/`Paste`): a copy
is each named element's MXAML with its subtree (an element inside another copied one travels with
it; the root is not copyable). A paste parses the snippets with the same MXAML parser inside a
synthetic Window, so markup that is not valid MXAML is refused, then inserts them into the target or
its nearest container, after a given sibling for Duplicate and otherwise at the end. Every Name the
document or an earlier pasted element uses is made unique (`heading` -> `heading1`), event handler
names are kept, and `Canvas.Left/Top` survive only when the target is a Canvas (the document refuses
them elsewhere). It is one transactional commit: an error rolls the document back and records no
undo step. Duplicate leaves the clipboard alone and refuses a selection spanning containers.
`MxamlClipboardTests` covers the model; the main MewUI journey duplicates, copies and pastes, and
undoes each.

The menu also has Order → Move First / Move Earlier / Move Later / Move Last for a single selected
child, through the existing `design/reorder`. Child order is layout order in these containers (a
box or stack), so these are moves, not z-order "Bring to Front". A move that cannot happen (Move
Earlier on the first child) is disabled and sends nothing; a host refusal shows its reason instead of
escaping.

## Wrap (2026-10-14)

The surface menu's Wrap → StackPanel / Grid / Border (the WPF and WinUI designers' Wrap) puts the
selected siblings into a new container at the first one's position, keeping their order, through
`design/wrap-elements` (the WPF host's contract; the wrapper is `CreatedElementId` and becomes the
selection). `MxamlDocument.Wrap` refuses the root, a selection spanning parents, and more than one
element into a single-child host such as Border. Attached placement (dotted attributes such as
`Canvas.Left` or `DockPanel.Dock`) describes the old parent, so the wrapper takes over the first
element's and the wrapped elements drop theirs. It is one transactional commit. `MxamlWrapTests`
covers it; there is no integration journey for it (the IDE wiring is the same pattern as the
clipboard commands).

Unwrap (`design/unwrap-element`, `MxamlDocument.Unwrap`) is the inverse: the selected container is
replaced by its children at its position, which become the selection. A lone child inherits the
container's attached placement; with several, they drop placement that addressed the removed
container. It refuses the root, a leaf, an empty container, and several children into a single-child
host (the Window holds one). `MxamlUnwrapTests` covers it.

**Items (2026-10-14).** A selected `ComboBox` or `ListBox` shows an **Items** row; its "…" button opens
the shared list dialog (WPF's, WinForms' and GTK's) and commits through `design/set-items`
(`MxamlDocument.SetItems`, one undo step), writing `<Item>` children (see mxaml.md "Items").

## Future runtime fidelity

Preview frames today come from `MewUIDesigner.Host/MewUIRenderer.cs`, which builds the real MewUI
controls and renders them offscreen through `Window.RenderFrameToSurface`. The backend is per OS:
MewVG/Metal on macOS (`Aprillz.MewUI.MacOS`) and GDI on Windows (`Aprillz.MewUI.Windows`) - GDI
because it is software-only, so an offscreen frame needs no GPU device or window. Other platforms
build without `MEWUI_RENDER` and the host stays model-only (element tree, no frame); fit, element
screen bounds and drag-drop onto the preview all need a frame.

The current safe projection is intentionally project-code-free. A future exact-pixel renderer may
be added as a fourth DDP child backend once MewUI exposes a supported off-screen render/bootstrap
contract. That child must consume source snapshots and return neutral DTOs; it must never become the
document authority. The existing source editor, pad integration, automation contract and tests do
not depend on such a renderer and therefore remain valid.
