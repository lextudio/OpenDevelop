# In-process designer baselines: inventory and migration analysis

Original analysis date: 2026-09-30. Read-only investigation; no production code was changed.

**Status reviewed: 2026-10-09.** The contract/lifecycle work described below has since landed:
every child returns a versioned `HostHandshake`; `session/open` and `session/update` use the common
`DesignerDocumentRequest { Snapshot, Viewport }`; recovery retains the last accepted viewport; and
the common add/delete/theme/state mutation fields now have one spelling. This review updates the
plan to distinguish that completed protocol foundation from the remaining product-parity work.

## Purpose

OpenDevelop is moving all five of its UI designers to an **out-of-process** architecture: a child
host process instantiates the real framework controls, renders them to a bitmap, and pushes a
snapshot; the IDE shows that bitmap plus an interactive overlay. The question this document answers
is: **for each framework, what did the original in-process designer have that we have not ported,
and where does that capability belong in the new architecture?**

The three original implementations are still in the repository, as git submodules. They are the
maturity benchmark. This is a file-by-file inventory of all four baseline trees, with every piece
classified by destination.

## Baselines

| Framework | Baseline | Location | Size | Status |
|---|---|---|---|---|
| **WPF** | `lextudio/WpfDesigner` @ `7cf36c6` | `externals/vscode-wpf/external/WpfDesigner` | 358 `.cs`; `WpfDesign.Designer` alone is 206 | analysed in full below |
| **WinForms** | SharpDevelop's in-process WinForms designer + the shared in-process designer library | **git history only** — see correction 3 and §9.1 | initial inventory complete | resource/complex-editor parity remains |
| **WinForms (secondary)** | `mono/monodevelop` @ `ba01d2d6d3`, `MonoDevelop.DesignerSupport` | `externals/monodevelop/main/src/addins/MonoDevelop.DesignerSupport` | 84 `.cs` | analysed; partial value only |
| **WinForms (secondary)** | Stetic — the GTK# designer, `MonoDevelop.GtkCore` | `externals/monodevelop/main/src/addins/MonoDevelop.GtkCore` | 258 `.cs` / ~49 800 lines | analysed; three transferable ideas |
| **WinUI** | `lextudio/xamlstudio` @ `d711d64` | submodule `externals/xamlstudio`, **removed 2026-11-14** | 135 `.cs` / ~14 600 lines | analysed (historical) |

The WPF baseline is still a submodule. The WinUI baseline was analysed at `d711d64`; its submodule
was removed on 2026-11-14 because the ProGPU/XAML Studio renderer it supported was deleted on
2026-11-09. The WinForms baseline is in
repository history rather than a checkout; its focused initial inventory is complete in correction 3
and section 9. The Forms-specific parity work that inventory named is delivered, and section 7 now carries
the protocol notes through v65; the Windows-side verification is what section 9 still defers.

For scale, the shared canvas that currently serves all five out-of-process designers is
**3 files / 2282 lines**: `src/AddIns/DisplayBindings/DesignerCanvas/{DesignSurface,DesignSurfaceController,IDesignCanvasBackend}.cs`.

## The classification yardstick

Two rules decide every classification below.

1. **The snapshot is the single source of truth.** After every change the backend pushes a snapshot
   (a node tree with bounds in design coordinates, plus a rendered frame). The client must answer
   hit-testing, selection, dragging, alignment and keyboard navigation **locally** from that
   snapshot. Round-trips to the backend are only for infrequent, user-initiated actions — opening a
   dialog, enumerating a collection, browsing a file.
2. **Mutations are the only write path.** The client never patches text. It sends a mutation
   (`SetProperty` / `Insert` / `Remove` / `Move` / `Rename` / `SetDesignSize`); the backend applies it
   to its own document model and returns a new snapshot. Undo/redo is the backend's native stack.

Therefore:

- **CANVAS** — pure client-side UI, no live control needed. Goes into the shared `DesignerCanvas`,
  benefits all five designers.
- **BACKEND** — needs the real document model, control catalog, type/metadata lookup, rendering, or
  source generation. Stays per-framework.
- **DISCARD** — obsolete, demo/test-only, GTK/AppKit/UWP-era cruft, or superseded.
- **HAVE** — the current out-of-process code already does this or better. The existing file is named
  in every case.

---

## Corrections to earlier assumptions

These four corrections changed the conclusions materially and are stated first because the rest of
the document depends on them.

### 1. The in-process WPF designer was never lost

An earlier conclusion in this work stream held that OpenDevelop's in-process WPF designer had been
replaced and was only recoverable as a reduced "resurrected" copy at `9ca4d90d0f` (185 files). Both
parts were wrong. The full original is a submodule: `externals/vscode-wpf/external/WpfDesigner`
(`lextudio/WpfDesigner`, branch `opendevelop`, pinned at `7cf36c6`), **358 files**. It is present in
the working tree, not just in history. Two branches exist (`opendevelop` and `vscode`, 358 files
each, differing only in top-level extras), so either is a valid reference.

`WpfViewContent.cs` in the current tree *is* just a 651-line shell — but the shell no longer hosts
the original implementation because that implementation was never removed, only stopped being used
in favour of the shell.

### 2. xamlstudio is a previewer, not a designer

A repo-wide search for `DragDrop | SnapToGrid | AlignmentLine | UndoRedo | CanUndo | BringIntoView |
DragDelta` returns **zero** designer hits in xamlstudio. There is no drag, no resize, no snap, no
alignment guides, no undo/redo, no keyboard navigation, no outline tree, no component tray. Selection
is "click a transparent `UserControl` laid over the element" (`Controls/ModifySelectorAdorner.xaml.cs:40`).
Its single editing gesture — inline `TextBlock` text — **hand-patches the XAML source string**
(`Views/Document.Design.xaml.cs:246-267`), which rule 2 forbids outright.

Our `WpfSurfaceDesignerControl` and `RemoteFormsDesignerControl` are far past it on interaction. Its
value is a narrow and genuinely useful layer: **XAML text tolerance and error/binding telemetry**,
not the canvas. Sections 4.3 reflects this.

### 3. The WinForms baseline is SharpDevelop's, not MonoDevelop's — and it is in git history

**This correction supersedes an earlier, wrong conclusion in this work stream.** A first pass
concluded that "MonoDevelop's WinForms designer shipped as closed-source `MonoDevelop.Designer.dll`
and is not in the tree, so the WinForms baseline is thin". Every clause of that was either about the
wrong project or the wrong location.

- OpenDevelop is a **SharpDevelop** fork. SharpDevelop's WinForms designer is open source, and it
  lived in this repository until it was replaced.
- The in-process design surface was **not** in the `FormsDesigner` project at all. It was the
  **shared in-process designer library** (`ICSharpCode.Designer` — `DesignSurface`, `DesignPanel`,
  `AdornerLayer`, `DesignItem`, the property grid, the toolbox), used by *both* the WinForms and the
  WPF designers. That is why the `WpfDesigner` submodule reads as familiar: it is the same lineage.
- That library is **no longer in the working tree**. `src/Main/Designer/` now contains only
  `Designer.Remote`, `Designer.Presentation`, `Designer.Server` and `Designer.Shell`, and **no file
  declares `class DesignSurface`, `class DesignPanel`, `class DesignControl` or `class AdornerLayer`
  any more**. The shell/pieces that were kept are exactly the framework-neutral parts
  (`DesignerCommandController`, `DesignerSelectionController`, `SelectionAdornerLayer`,
  `SnapGuideCalculator`, …) that section 1 credits as "already ours".
- The in-process removal boundary is **`af32ec7e Remove in-process legacy designer`**; its parent
  `40e32d7c` still exposes the complete FormsDesigner addin through `git ls-tree -r af32ec7e^`.
  It follows the replacement commit for WinForms, **`95339845b4 Implement out-of-process WinForms
  designer`**. Section 9.1 records the resulting focused inventory.
- `OpenDevelop-5.5.8` is **not** a pre-port baseline for WinForms either: it already contains
  `Project/Src/OutOfProcess/RemoteFormsDesignerControl.cs`.

**Consequence for this report.** Section 3 below is *not* the WinForms baseline. It is a secondary
reference whose value survives the correction: MonoDevelop's toolbox abstraction is genuinely richer
than ours, and Stetic independently solved three problems we have not (session state across a child
crash, property values that live in the model rather than the control, and transaction coalescing).
The actual SharpDevelop in-process WinForms designer and its shared design library have now received
the focused inventory in section 9.1. Its result is that capability-gated complex/resource editors,
rather than restoring a live in-process object model, are the remaining Forms-specific parity work.

The three findings below that concern *our own* position relative to MonoDevelop — that our
`snap`-style alignment engine has no counterpart in MonoDevelop or Stetic, that our event-handler
binding is ahead, and that our toolbox UI is more capable — all stand, because they compare our code
against what is present in those trees rather than against an absent baseline.

### 4. Stetic shipped in-process, and its out-of-process mode is the inverse of ours

`GuiBuilderService.cs:70-71` and `:118` hardcode `IsolationMode.None`, bypassing even the static
field that holds it. **Shipped MonoDevelop always ran Stetic fully in-process.** The isolation
machinery (`IsolatedApplication`, `ApplicationBackendController`, `GuiDispatchServerSink`) compiles
and is never executed.

Worse, the out-of-process path that *was* implemented is architecturally the opposite of what we are
building. `PluggableWidget.cs:143-149` creates a `Gtk.Socket` in the client and a `Gtk.Plug` in the
backend, reparenting the backend's **live GTK widget tree** into the IDE window over the **X11
plug/socket protocol**. There is no snapshot, no bounds, no overlay; the client holds a live
`MarshalByRefObject` proxy for every model object and asks it questions.

Stetic is therefore **not** a precedent for snapshot-plus-overlay. It is a precedent for a narrower
set of things: process isolation of untrusted assemblies, code-generation isolation, session state
capture/restore across a child restart, and the frontend/backend command seam.

---

## 1. Where we already stand

Before the baselines, the honest inventory of the current out-of-process code, because several
baseline features turn out to be already ours.

`src/Main/ICSharpCode.SharpDevelop/Designer.Presentation/` already factors the interaction maths out
of every backend: `SnapGuideCalculator`, `GridlineOverlay`, `ReorderGestureCalculator`,
`DesignSurfaceClickArbiter`, `DesignerSurfaceGeometry`, `SelectionAdornerLayer`,
`DesignFramePresenter`, `DesignerVerbMenuPlanner`. `Designer.Shell` adds `DesignerSelectionController`,
`DesignerPadController`, `DesignerCommandController` and `XmlToolboxDropPlanner`; every designer's
Toolbox is the shared `SharedToolbox` (see designer-common.md).

Per-designer capability declarations (`DesignerCanvasCapabilities`, 9 flags: `Zoom | Fit | Gridlines |
Theme | ShowNames | DesignSize | StatusBar | VisualStates | ComponentTray`):

| Designer | Declared | Count |
|---|---|---|
| WinUI ProGPU | `All & ~VisualStates` | 8 |
| WPF | `Zoom\|Fit\|Gridlines\|ShowNames\|StatusBar` (+`Theme` when the document declares themes) | 5–6 |
| Forms | `Zoom\|Fit\|ShowNames\|StatusBar` | 4 |
| GTK | `Zoom\|Fit\|Gridlines` | 3 |
| MewUI | `Zoom\|Fit\|Gridlines` | 3 |

The capability ladder tracks the process model exactly: **WinUI's ProGPU host is the only in-process
backend, and it is the only one that gets the full set**, because it can answer hit tests without an
RPC. That is the clearest evidence that the gap is architectural, not effort.

## 2. WPF baseline — the richest, and mostly portable

`WpfDesign.Designer/Project/Controls/` (33 files) + `Controls/Thumbs/` (6 files) is the highest-value
region in the entire exercise: 39 files, of which **22 are CANVAS, 8 BACKEND, 7 DISCARD, 2 HAVE**,
and the CANVAS set is ~2400 lines of pure WPF UI with no model dependency.

What is there, and where each piece lands:

| Area | Files | Destination | Note |
|---|---|---|---|
| Adorner algebra | `Adorners/{AdornerPlacement,RelativePlacement,AdornerPanel}.cs`, `AdornerProvider`, `AdornerProviderClasses` | **CANVAS** | `RelativePlacement`'s 14 knobs place an overlay *relative to the content's size*, so a thumb stays a thumb at any zoom. `AdornerOrder` (`Background` 100 → `BeforeForeground` 400) is a five-layer z-order. **This is the single most reusable idea in the baseline.** |
| Adorner layer itself | `Controls/AdornerLayer.cs` (333) | **DISCARD as a port** | It positions via `TransformToAncestor` on a live tree, digs into `GeneralTransformGroup`, and contains a WPF-`Canvas` zero-size hack. The snapshot makes all three unnecessary. Port the algebra, not the layer. |
| Thumbs | `Thumbs/{DesignerThumb,ResizeThumb,RotateThumb,PointThumb,MultiPointThumb,UserControlPointsObjectThumb}.cs` | **CANVAS** | **Every thumb is design-coordinate-only.** `ResizeThumb` needs only a `Size`; the live-control dependency lives entirely in the *extensions* that pair a thumb with a transform or geometry. `RotateThumb` and `MultiPointThumb` are capabilities we do not have at all. |
| Margin handles | `Controls/MarginHandle.cs` (354) + `MarginHandleExtension` | **CANVAS + BACKEND (split)** | The handle is a pure bound control; only the commit needs the model. `DecideVisiblity` (`:191`) and the `HorizontalAlignment`-driven line/stub swap (`:216-239`) encode real design decisions. |
| Canvas position handles | `Controls/CanvasPositionHandle.cs` (225) | **CANVAS + BACKEND (split)** | Same shape, but the *which-container* and *how-to-read* policies are hard casts to WPF `Canvas`. |
| Grid rail | `Controls/GridAdorner.cs` (672) | **CANVAS (rail/splitters/drawing) + BACKEND (split maths)** | Cleanest split in the codebase. `OnRender` (`:85-120`) draws from `ColumnDefinition.Offset/ActualWidth` — numbers DDP already ships as `DesignerGridTrackInfo`. `OnMouseLeftButtonDown` (`:265-363`) is a document mutation: `design/split-grid-track` is now implemented for WPF. The shared canvas keeps blue divider drags for resizing; holding Ctrl over a selected Grid reveals amber mid-track rails and Ctrl-click splits a row (Ctrl+Shift-click splits a column). |
| In-place editor | `Controls/InPlaceEditor.cs` (160) + `InPlaceEditorExtension` | **CANVAS (UI) + BACKEND (commit)** | A `RichTextBox` overlay. At minimum port the Enter / Shift+Enter / Escape contract (`:70-77`) and the font-property commit (`:105-127`), which needs no rich text. |
| Property editor widgets | `Controls/{NumericUpDown,ColorPicker,ColorHelper,Picker,EnterTextBox,ClearableTextBox,NullableComboBox}.cs` | **CANVAS** | `ColorHelper` (110 lines) and `ColorPicker`'s three-way HSV/RGB/hex sync are pure value maths. `NumericUpDown`'s drag-scrub (`:114-143`) is the good part. |
| Property editors | `PropertyGrid/Editors/**` (25 files, ~5000 lines) | **CANVAS** | `NumberEditor` alone is registered for 21 types. See section 5 item 1 — this is the biggest parity gap in the whole port. |
| Zoom controls | `ZoomControl`, `ZoomScrollViewer`, `ZoomButtons` | **HAVE** | `DesignSurface` has the zoom state machine, pan, and a `CanvasMargin`. Two small ideas worth stealing: `RoundToOneIfClose` (kills zoom drift at 100%) and `EnableHorizontalWheelSupport`. |
| Snap engine | `Extensions/SnaplinePlacementBehavior.cs` (534) | **CANVAS (maths + rendering) / BACKEND (inputs)** | See below. |
| Raster grid | `Extensions/RasterPlacementBehavior.cs` (173) | **CANVAS** | ~50 lines of real logic, pure maths. Simplest win in the directory. |
| Collection editor + ChooseClass | `PropertyGrid/Editors/CollectionEditor.*`, `Services/ChooseClass*` | **CANVAS (UI) / BACKEND (enumeration)** | The one place a round-trip is *correct*. |
| `WindowClone` / `PageClone` | 252 + 184 | **BACKEND** | They exist only so the instantiated `Window` is not a top-level OS window. A client that only sees a bitmap never had that problem. |
| Line/Path/Polyline drawing | `Extensions/{DrawLine,DrawPath,DrawPolyLine,PathHandler,LineHandler,PolyLineHandler,LineExtensionBase,UserControlPointsObject}*` (~2400 lines) | **DISCARD** | A *drawing tool*, not a designer surface. New DDP verb per shape, real geometry in the backend, no analogue in the other four designers. |
| XAML DOM | `WpfDesign.XamlDom/**` (32 files, 6972 lines) | **BACKEND** | Already the right shape; the existing WPF host runs the same model. |
| `MouseHorizontalWheelEnabler` | 407 lines | **DISCARD** | `WindowInteropHelper` + `SetWindowsHookEx` on a `user32` HWND. There is no window, and the project runs on macOS via LibreWPF. |

### The snap engine, and the one thing not to copy

`SnaplinePlacementBehavior` is the best candidate for the shared canvas: ~250 lines of geometry with
no model access once the *inputs* are rects. It contributes four capabilities `SnapGuideCalculator`
(68 lines) does not have:

- **text baselines** (`GetBaseline`, `:463`)
- a **margin-inflated map** (`SnaplineMargin` 8, `SnaplineAccuracy` 5, `:55`/`:62`)
- `RequireOverlap` — distinguishing soft from firm edges, so a resize only snaps the moving edge
- `Group` — a baseline only snaps to another baseline (`:488`)
- paired white-solid + orange-dashed guide rendering with dash alignment across segments (`:433`)

But **do not port its `Snap` loop** (`:476-493`). It is *last-wins*, not nearest-match: it overwrites
`delta` on every qualifying pair, so among several lines within 5 px the last in list order wins, and
`BuildMaps` inserts edges in sibling-tree order — the outcome depends on document order.
`SnapGuideCalculator.ApplySnap` already takes the genuinely nearest candidate. Port the concepts onto
the nearest-match rule.

`GetBaseline` is the one borderline case: it needs a text-layout result, not a type. It cannot be
answered client-side, but it is also not a backend-specific concept. Either add a `BaselineOffset`
field to `DesignerElementNode` (one field, exactly in the spirit of `DesignerGridTrackInfo`) or drop
baseline snapping. **It should be added** — it is the only snapline feature WinUI genuinely needs,
since WinUI has no margin to snap to.

### The gesture arbitration is already solved, and better

`ClickOrDragMouseGesture` exists because one left-press means two things — "select" and "start
dragging" — and they are indistinguishable at the press. It defers the drag decision until the
pointer passes `SystemParameters.MinimumHorizontalDragDistance`.

`DesignSurface` does not use a gesture-object hierarchy, but it solves the identical conflict, and
in three places it is **better** than the baseline:

1. **Capture timing.** `DesignSurface.cs:1350-1353` captures the mouse only inside `BeginDrag`, not
   at the press, because a drag may end outside the control and its mouse-up must still arrive.
   `MouseGestureBase.Start` captures at the press — the WPF migration hit that as a bug.
2. **A stuck-drag escape hatch.** `CancelStuckDrag` (`:1232-1243`) restores pre-drag state on every
   new press, with a comment that LibreWPF "occasionally loses the mouse-up".
3. **Double-click is detected independently of the drag machinery** (`:1194-1198`), so a double-click
   can never be misread as a failed drag. The baseline needs a `user32` P/Invoke for
   `GetDoubleClickTime` with a 500 ms fallback off Windows.

One behaviour the baseline has and the canvas lacks: `setSelectionIfNotMoving` — deferring the
selection change so that Ctrl-clicking an already-selected item collapses a multi-selection *only if
the user does not drag*. Small, and worth porting. (Ported; since 2026-12-30 the click takes only that item out, as in Visual Studio.)

## 3. Secondary reference: MonoDevelop and Stetic

> **Not the WinForms baseline.** See correction 3 — the real one is SharpDevelop's, in git history,
> and has the focused initial inventory in section 9.1. What follows is retained because two specific,
> transferable findings came out of it, and because three comparisons against it are sound.

### 3.1 `MonoDevelop.DesignerSupport` (84 files)

The valuable part is the **toolbox abstraction**, which is more general than ours on two axes:

1. **Two-sided declarative filtering.** `ToolboxService.FilterPermitted` (`:510-580`) matches
   `ToolboxItemFilterAttribute` `Require`/`Prevent`/`Custom` on *both* the item and the consumer. Our
   `SharedToolbox` filters by `Scope` string equality. The richer vocabulary is documented in the
   BCL, so third-party control authors can already emit it.
2. **Non-control items in a designer toolbox.** `ITextToolboxNode` + `TextToolboxNode` +
   `CodeTemplateToolboxProvider` mean one toolbox pad serves the text editor and the designer, and a
   snippet drops into either.

Plus two things we lack entirely:

- **`IToolboxCustomizer`** lets the active document restyle the toolbox pad — reorder its own
  categories (`SetCategoryPriority`), hide the "add items" button. Cheap to add.
- **`LoaderContext.LoadItemsIsolated`** (`IToolboxLoader.cs:100-113`) loads an untrusted control
  assembly **in a child process** and brings results back as XML text, never as live objects.
  `ExternalLoader : RemoteProcessObject` carries a no-op `Ping()` (`:149-151`) that
  `CreateExternalLoader` probes on every reuse, respawning on failure (`:87-94`). Our
  `TypeDiscoveryService` scans **in-process**. Stetic independently arrived at the better answer —
  `CecilToolboxItemLoader` / `CecilWidgetLibrary` read **Cecil metadata only, never loading or
  instantiating the assembly**.

On the property grid: MonoDevelop's WinForms grid had **no working event-handler binding**. The
`PropertyDescriptorEventInfo` type is a stub, never constructed anywhere in the tree, and the
`UITypeEditor` support is commented out with a TODO. Ours (`EventBindingService`,
`IEventBindingHost` on `RemoteComponentPropertyProxy`) is ahead. The one transferable idea is
`ComponentModelTarget` + `GetPropertiesForProviders` (`ComponentModelEditorProvider.cs:94-112`):
the grid edits a *set* of proxy objects, with an explicit descriptor-shape dispatch table deciding
enum / flags / file-path / standard-values from a descriptor alone, with no live control.

Alignment and snapping: **MonoDevelop has neither.** Zero hits for `ShowGrid`/`SnapToGrid`/
`GridSize`/`AlignLeft` in `DesignerSupport` or `MonoDevelop.GtkCore`. Our `SnapGuideCalculator` +
`DesignerOptionService` (8×8 grid default, snap-lines exclusivity rule) is ahead. Worth stating
plainly so nobody goes looking for it.

### 3.2 Stetic (258 files) — architectural lessons, mostly negative

**The undo model is strictly worse than ours, and this is worth saying explicitly.** Stetic's is a
snapshot-diff scheme: `UndoManager` holds one `XmlDocument` of per-object status elements;
`DiffGenerator` (319 lines) walks children matched by a monotonic `undoId` and emits
`ChildDiff`/`PropertyDiff` records in which **every property value is compared as a string**; undo
recomputes the inverse by diffing *again* rather than storing it. Compare:

| | Stetic snapshot-diff | Our mutation → snapshot |
|---|---|---|
| Write amplification | Full status doc per changed object, stringly-typed | One serialization per mutation |
| Identity | `undoId` counter, reassigned on every reload — undo records dangle across a child restart | Stable `Path`/`Id` in `DesignerElementNode` |
| Redo | Re-diffs to synthesise the inverse; can diverge | Authoritative — the backend returns the true new state |
| Type safety | All values are `string` | `DesignerPropertyInfo.Kind` tags: `Boolean`/`Number`/`Enum`/`Brush`/… |
| Coalescing | `AtomicChange` — **a good idea** | Not present; each mutation is a record |
| A no-op edit | Still writes and diffs the subtree | — |

**The one thing to steal is `AtomicChangeTracker`** (`UndoManager.cs:251-314`): a re-entrant counter
whose outermost dispose fires coalesced change events, and which explicitly permits the pending list
to grow *while* firing, so a change handler that mutates another widget folds into the same
transaction. That is transaction coalescing, and we do not have it.

**`IDiffAdaptor` (31 lines) is the right seam** and the reusable idea: it lets one diff algorithm run
over the live model, an XML status tree, and the action tree, with subclasses supplying only
`GetChildAdaptor`.

**Three genuinely transferable ideas:**

1. **Session state survives a child crash.** `WidgetDesigner.SaveStatus`/`LoadStatus` return
   `{ XmlDocument, UndoQueue }` across the boundary, and on restore every undo record is re-pointed at
   the new manager (`WidgetEditSession.cs:374-393`). Failure handling is three-layered: silently
   respawn on unexpected exit, marshal teardown to the GUI thread, and swallow `RemotingException` on
   proxy calls because a GUI-thread-dispatched callback may already be dead. This maps directly onto
   our `SharedDesignerHostPool` / `SharedDesignerHostRecovery`, and we do **not** currently have the
   state-carrying part.
2. **`CecilPropertyDescriptor` — the property value lives in the model, never in the control.**
   `CecilPropertyDescriptor.cs:88-127` stores third-party control property values in a `Hashtable` on
   the wrapper's `ExtendedData`; `GetRuntimeValue` returns null and `SetRuntimeValue` is a no-op. This
   is exactly the shape an out-of-process snapshot designer needs, and we do not have it.
3. **Code generation is forked only when it must be.** `GuiBuilderService.GenerateSteticCode` (`:444`)
   runs codegen in-process *only if every widget library is codegen-capable*; otherwise it spawns a
   `CodeGeneratorProcess`. The decision is "run it here only when it provably cannot touch a
   third-party assembly". Our `FormsDesigner` codegen should adopt the same test.

**And one answer that is better than ours by accident:** Stetic does not merge generated code back.
The generated file is written whole with a "do not modify" header, and the user's own file is instead
*reconciled against the model* — `CodeBinder.UpdateBindings` (`:116-125`) walks the design tree and
**deletes every signal whose handler method no longer exists in the class**, with the compiler as
arbiter. Renames go through `RenameRefactoring.Rename`, not text patching.

**Confirmations of earlier negative findings:** Stetic has no snap-to-grid, no alignment commands, no
z-order commands and no guides overlay. `libsteticui/Grid.cs:7` is `internal class Grid : Gtk.Container`
— a two-column label/editor *property table* (`AppendPair`, `:126`), not a design grid. The design
surface (`WidgetDesignerBackend.cs:536-720`) is a selection outline plus eight resize handles and
nothing else. A prior claim that `libsteticui/Project.cs` runs out-of-process via
`GuiBuilderService.cs:636` is **true but misleading**: `:636` is the code-generation fork, not the
designer, and the designer path is in-process.

**A naming trap for anyone porting from it:** `ProjectViewBackend`, `PaletteBackend`,
`WidgetDesignerBackend`, `WidgetPropertyTreeBackend` and `SignalsEditorBackend` are **client-side**
widgets bound to a *remote* session. "Backend" there means "fed by the backend", not "the backend".
Only `ProjectBackend`, `ApplicationBackend`, `WidgetEditSession` and `Component` are server-side.

## 4. xamlstudio — a XAML text-tolerance layer

### 4.1 It mixes two incompatible XAML stacks

`XamlRenderService.*` uses `Microsoft.UI.Xaml` (WinUI 2); `XamlXmlTreeCoordinator.cs`,
`Helpers/VisualStateWatcher.cs`, `Models/XamlBindingInfo.cs` use `Windows.UI.Xaml` (UWP system XAML);
`Views/Document.Design.xaml.cs` imports `CommunityToolkit.WinUI` while `Views/Document.xaml.cs`
imports `Microsoft.Graphics.Canvas`. The render service passes an `Microsoft.UI.Xaml.FrameworkElement`
outward while the coordinator casts the same object to a `Windows.UI.Xaml.DependencyObject`
(`Views/Document.xaml.cs:378`) — which only type-checks because WinUI 2 type-forwards.

Consequence: `XamlXmlTreeCoordinator` **cannot compile against WinUI 3 at all**, naming
`Control.BackgroundSizing`, `Grid.BackgroundSizing`, `StackPanel.BackgroundSizing`,
`ListViewBase.SemanticZoomOwner` and `ListViewBase.IsZoomedInView`, all UWP-only.

### 4.2 There is no snapshot, and there are no pixels

`XamlRenderService.cs:91,95` calls `XamlReader.Load` / `LoadWithInitialTemplateValidation`. There is
no parse-to-abstract-tree mode; it constructs real controls, applies templates, runs layout.
`XamlRenderResultContext` has **no bounds, no pixels, no sequence, no tree** — and one field that
cannot cross a process boundary at all: `public object Element { get; internal set; }` (`:42`).

Rasterisation exists only in the app shell, not the Toolkit: `Views/Document.xaml.cs:581-602` uses
UWP `RenderTargetBitmap` + `DisplayInformation.GetForCurrentView()` + `Window.Current.Bounds` +
`CanvasBitmap.CreateFromBytes`, to feed the Windows share sheet with hard-coded dimensions and a
`// TODO: Bug need to get specific for specific size ones...`. It is a share-a-screenshot path, not
design rendering.

The Toolkit's model therefore does **not** map onto `DesignerRenderFrame`, and must not be made to.
The mapping is already implemented on our side: Toolkit → live element → `DesignHost.FinishLayoutAsync`
(measure/arrange) → `BuildTree` (bounds) → `RenderAsync` (pixels) → `DesignerRenderFrame`. The
Toolkit contributes only the first step, and that is the one needing a real XAML runtime.

A partial port is already in the tree and is the right starting point:
`WinUIXamlDesigner/XamlStudio.Toolkit.ProGPU/Port/` — 4 files, same namespaces, deliberately unforked.
It has already replaced the one call that cannot work outside a real XAML runtime
(`XamlReader.Load` → `IProGpuXamlExecutor.MaterializeAsync`, `ProGpuXamlRenderService.cs:55`) and
dropped `Package.Current.InstalledLocation`.

### 4.3 What is genuinely worth taking

- **Line-length-preserving XAML repair.** `XamlRenderSettings.KeepSuggestedContentSameLength` plus
  `.ParsePre.cs:131-136` keeps suggested content the same length so **error positions still map to
  the user's text**. Our hosts rewrite XAML through seven repair passes and report no error positions
  at all. This is the most directly portable idea in the repo.
- **XAML error ranges.** `XamlExceptionRange` is a framework-neutral `{ Message, Line, StartCol,
  EndCol }`, with a second constructor deriving the end column by scanning for the next non-word
  character. **Delivered since this inventory:** protocol `DesignerDiagnostic` carries one-based
  line/column plus an optional end column; the Uno/Microsoft shared `DesignHost` extracts parser
  positions, maps transformed-XAML locations back to source, and the client preserves the range for
  its error navigation surface. Do not reopen this as a missing transport feature; improving parser
  precision is separate work.
- **Binding telemetry.** `XamlBindingInfo` (`NotBound`/`Successful`/`ConversionError`) +
  `XamlBindingWrapperManager` + `XamlBindingWrapperConverter` + `Views/Binding.xaml.cs` is a
  per-binding success/conversion-error debugger. A real feature we do not have; backend-only, since it
  needs a binding engine.
- **`d:DesignData` mock data** (`.ParsePost.cs:53-90` + `.Helpers.cs:37-69`).
- **Template-part enumeration.** **Delivered since this inventory:** both WinUI host paths mark
  source-reachable runtime objects as `IsDesignable` and generated template chrome as
  `IsTemplatePart`/non-designable. The shared hit tester, outline projection and focus navigation
  reject template chrome even if an incomplete snapshot has an optimistic generic designable bit.

### 4.4 Visual states: we are ahead, and the real WinUI gap is elsewhere

`ProGpuRuntimeHost.cs:94` is the only place that disables `VisualStates`, which reads as if visual
states were unimplemented. They are not: the out-of-process hosts implement them —
`WinUIXamlDesigner.UnoHost/DesignHost.cs:816-838` (`CollectVisualStateGroups`), `:920` (force a
state), `:1524` (populate the snapshot), surfaced by `UnoDesignRuntimeHost.cs:131-132` and
`DesignerCanvas/DesignSurface.cs:283-284`. `DesignHost.cs` is source-linked into the Microsoft host
too. xamlstudio's version (`VisualStateWatcher.cs:17-62`) is strictly worse: it flattens to one
dictionary and calls `GoToState` on a `Control`, so it cannot preview states on a `Page` or
`UserControl` — the common WinUI root. Ours reports per **group** (`DesignerVisualStateGroup`),
which is correct because groups are orthogonal.

`ComponentTray` is now present for WinUI, but deliberately source-driven rather than a transport
protocol field. After each snapshot, `WinUIXamlDesignerViewContent` compares named source elements
with the rendered tree and projects source-only, non-resource/non-template objects (for example a
named `ContextFlyout`) into the shared tray. Its ID is a document-local sibling-index path, so
clicking an item selects its source-backed Properties adapter without inventing a visual selection
rectangle. This works in both the Uno/Microsoft out-of-process runtime and ProGPU; a snapshot cannot
erase it because the source projection is re-applied after every render. Selected tray objects now
also support the normal F2 rename and Delete commands as source edits: rename deliberately reloads
the document instead of addressing a nonexistent visual node, while delete removes the selected
source element and refreshes the tray. The Toolbox now also has source-owned `ContextFlyout`,
`Flyout`, `CommandBarFlyout`, and menu components: dropping a flyout onto its compatible named
control authors the named popup under that control's property element; selecting a `MenuFlyout` or
`MenuFlyoutSubItem` in the tray makes it the explicit target for `MenuFlyoutItem`,
`ToggleMenuFlyoutItem`, and nested `MenuFlyoutSubItem` creation. All select their source-backed
result in the tray and keep undo/redo entirely in the document model.
Further component-specific creation remains separate work; source-order moves, paste, wrapping
and Outline re-parenting now commit through the document editor as one undoable change rather than
being transient preview-only mutations.
The Outline resolves unnamed runtime nodes through the runtime pick chain and gives source-fallback
nodes a document-local sibling-index identity. Source-only paths are never passed back as runtime
geometry paths, so selecting or re-parenting an unnamed source element never needs to author an
artificial `x:Name` or risk a stale overlay.
basic visibility, selection, rename, deletion and this first property-owned creation flow need no
child write capability. Deleting that tray flyout removes its now-empty single-value property
element in the same undo entry, so deletion restores the exact pre-insertion source shape.

---

## 5. What to port, ranked

Ranked by (a) parity gap closed per line, (b) genuinely missing rather than re-implemented,
(c) framework-neutral so one implementation serves all five, (d) verifiability.

| # | Item | Source | Why |
|---|---|---|---|
| **1** | **Property editors keyed on `DesignerPropertyInfo.Kind`** | `PropertyGrid/Editors/{NumberEditor,BoolEditor,ComboBoxEditor,TextBoxEditor}.*`, `Controls/{NumericUpDown,EnterTextBox,ClearableTextBox,NullableComboBox}.cs` | **Scalar baseline delivered.** WPF maps Boolean, Number, Enum, Point, Size, Rect, Thickness, Color, Brush and Uri to native descriptor types; GTK/MewUI map their supported booleans/numbers/enums (and GTK color), with protocol `AllowedValues` driving enum drop-downs. `ICustomTypeDescriptor.GetEditor()` being null is intentional: Xceed chooses editors from the descriptor type/converter. The remaining gap is safe structured editors for nested XAML/reference values, brush graphs and collections, not the generic scalar wire contract. |
| **2** | **Adorner placement algebra** | `Adorners/{RelativePlacement,AdornerPlacement}.cs`, `AdornerOrder` | The first reusable slice is now landed: `SelectionAdornerPlacementCalculator` maps snapshot rectangles, label placement and enabled resize anchors through `DesignViewport`, and owns the center-third move-zone hit rule. Further overlays should consume this primitive instead of re-implementing scale/origin arithmetic. |
| **3** | **Snapline concepts on a nearest-match rule** | `SnaplinePlacementBehavior` (concepts only), `RasterPlacementBehavior` | Adds baselines, `RequireOverlap`, `Group`, margin-inflated map, paired guide rendering. Basic sibling edge/centre snapping now calls `SetSnapGuides` through `DesignSurfaceController`; this phase enriches that working baseline rather than adding its first caller. |
| **4** | **Margin / position handles** | `Controls/{MarginHandle,CanvasPositionHandle}.cs` (UI half) | WPF now publishes structured Grid Margin and Canvas-position insets under v5, and the shared canvas renders draggable L/T/R/B edge readouts with dashed rulers (including zero-distance stubs) that track selection, zoom and pan. Nonzero rulers end in an arrow following their measured direction, including negative overflow; a zero-distance ruler keeps the legacy compact circular stub. These endpoint marks are presentational, leaving the labeled readout as the only drag/click target. The WPF-only commit preserves effective Canvas anchors (including Right/Bottom, margins and overflow) in one native undo group. Clicking a Grid Margin readout toggles that edge between its explicit alignment anchor and Stretch while preserving the rendered bounds. As in the legacy designer, the affordance is intentionally suppressed for non-identity Layout/RenderTransform because visual-edge coordinates cannot safely round-trip to Canvas attached properties. |
| **5** | **Grid rail + a `split-grid-track` verb** | `Controls/GridAdorner.cs` (rail/splitter half) | **WPF delivered:** explicit measured tracks can be split through an atomic host mutation; Ctrl exposes amber insertion rails, Ctrl-click inserts a row and Ctrl+Shift-click a column. The rail's `GridUnitSelector` is delivered as Grid Row/Column → Fixed/Star/Auto context-menu commands (v22). **WinUI (Uno) delivered (2026-10-11/13):** measured-track splitting and the same unit commands as source edits. **Forms delivered (2026-10-13):** TableLayoutPanel dividers, add/insert/remove tracks and SizeType commands through host-proven source rewrites. ProGPU stays out (source-only track approximation). |
| **6** | **In-place text editor** | `Controls/InPlaceEditor.cs` | **WPF key contract delivered (2026-10-12)**; the font commit was reviewed and is not a gap (see the C2 quick-commands note). Rich text is no longer a gap: protocol v63 added the TextBlock inline-run snapshot and `design/set-rich-text`, delivered as the `RichText` editor kind rather than an in-place canvas editor (see section 9.0), and `DesignSurface.BeginTextEdit` (`:310`) is still plain text. |
| **7** | **`CecilPropertyDescriptor` side-store** | `CecilPropertyDescriptor.cs:88-127` | Property values live in the model, never in the control. Exactly the out-of-process shape; we have no equivalent. |
| **8** | **Cecil-based / process-isolated toolbox scanning** | `CecilToolboxItemLoader`, `CecilWidgetLibrary`, `IToolboxLoader.LoadItemsIsolated` + ping-and-respawn | **Delivered for WPF and WinForms:** project toolbox discovery is PE-metadata-only (`ToolboxMetadataDiscovery`, inherited ToolboxItem/DesignTimeVisible included) and type resolution happens only in the child. The legacy Forms `TypeDiscoveryService`/side-bar loaders are excluded from the build, and the unused WPF `MyTypeFinder` (an in-IDE `LoadAssembly` path) was deleted (2026-10-13). |
| **9** | **Session state capture/restore across child restart** | `WidgetEditSession.SaveState`/`RestoreState` | **Delivered (C4):** recovery reopens the authoritative document and replays child-local state (WPF theme; WinUI/Uno theme and forced visual states); selection survives through stable node ids. |
| **10** | **Property transactions (`AtomicChange`)** | `UndoManager.AtomicChangeTracker` | **Delivered by atomic mutations rather than coalescing:** a group drag, nudge, divider, paste, wrap or track edit is one host transaction (`design/set-bounds-batch`, `design/apply-layout`, the TableLayout RPCs, ...) and therefore one undo step. |
| **11** | **Collection editor + ChooseClass dialog** | `PropertyGrid/Editors/CollectionEditor.*`, `Services/ChooseClass*` | **Collection editor delivered** for WPF ListBox/ComboBox/ListView items, TabControl headers, and direct plain-`Binding` children of `MultiBinding`/`PriorityBinding`, plus WinForms string `Items` (`CollectionItemsEditing`). Composite bindings retain their existing child design items on reorder and safe child Path/Mode/UpdateSourceTrigger/ElementName edits; only a new row creates a blank Binding, and a zero-child composite is rejected. `MultiBinding` additionally exposes its own Mode and UpdateSourceTrigger; `PriorityBinding` does not have those container properties and therefore does not advertise them. ChooseClass has no caller in DDP, so there is nothing to port. |
| **12** | **XAML error ranges + line-length-preserving repair** | `XamlExceptionRange`, `KeepSuggestedContentSameLength` | **Error ranges delivered (C5):** WinUI and WPF diagnostics carry file, line, column and end column to the Error List and goto-error. Line-length-preserving repair is not ported, and deliberately so: the host transform, `XamlDocumentRepair` and `d:DesignData` add and remove markup and reserialize without formatting, so length cannot be preserved. Instead `XamlPositionMapper` translates a parser position back onto the user's own document (the containing element is found in the loaded text, then located in the source by element name with Name/x:Name/x:Key to disambiguate; an injected-only element resolves to its nearest source ancestor), applied to the load-failure diagnostic in `DesignHost`. It is covered by `XamlPositionMapperTests`; the Microsoft host links the same file but has not been run on Windows. |
| **13** | **`FocusNavigator`** | `WpfDesign.Designer/Project/FocusNavigator.cs` | **Delivered:** `DesignerFocusNavigator` uses snapshot pre-order traversal for Tab/Shift+Tab primary selection, skips hidden/non-designable/unselectable nodes, wraps at both ends and tolerates a stale selection or malformed cycle. `DesignSurface` owns the key gesture while the controller retains each backend's keying/selection policy. |
| **14** | **Context-menu shell** | the 9 `*ContextMenu.xaml` | **WPF Align/Order/Wrap/Unwrap delivered (2026-10-12)**; Edit Style / Edit Template → Create Empty and Edit Style → Create Based On Current and Edit a Copy (from the project's design theme) delivered (2026-10-14); copying the runtime's built-in theme is deliberately not offered. One boilerplate template; we already have `SetContextCommands` (`:416`) + `DesignerVerbMenuPlanner`. Port content, not the `ExtensionServer` registration. |
| **15** | **Toolbox: two-sided filtering + document customization** | `ToolboxService.FilterPermitted`, `IToolboxCustomizer`, `ToolboxProvider`'s provenance re-categorisation | `Require`/`Prevent`/`Custom` beats `Scope` equality. **Document category priority is now delivered:** `DesignerToolboxScope` applies an owner-scoped category-priority map to the shared pad while retaining registration order inside a category; GTK and MewUI put Containers first for blank-document authoring. **Two-sided filtering is delivered for `Require`/`Prevent`** (`SharedToolbox.IsPermitted`, covered by `SharedToolboxTests`): item metadata carries `ToolboxItemFilterAttribute` rules (read from PE metadata for WPF and WinForms project controls) and the active designer supplies its side. The WPF and WinForms designers share one palette, so each declares its vocabulary through `ISharedToolboxHost.GetToolboxControl` (`DesignerToolboxFilters.Wpf` = `WpfDesigner`, `WpfSurface`; `.WinForms` = `WinFormsDesigner`): a control marked `Prevent("WinFormsDesigner")` disappears from the Forms designer. WinUI, GTK and MewUI offer only built-in catalogues with no third-party rules, so they declare nothing. **Custom is now capability-complete:** `DesignerToolboxScope.SetCustomFilterEvaluator` supplies the active designer's item/rule decision to `SharedToolbox`, using only already-discovered transport metadata and never loading a project assembly. No evaluator, or an evaluator failure, preserves the historical visible row; a stable wrapped callback avoids resetting the shared pad merely because it is reactivated. |

Deliberately excluded from the top 15: `AdornerLayer` itself (rewrite, not port), `EditorManager`'s
registry (superseded by `Kind`), the Line/Path drawing family (a different product),
`WindowClone`/`PageClone` (backend problem by construction), `FormatedTextEditor` (after plain text
works), and all of xamlstudio's app shell.

## 6. Do not attempt

Ordered by how much time each will cost.

1. **`AdornerLayer` as a port.** Positioning is `TransformToAncestor` on a live tree, plus a
   `GeneralTransformGroup` dig, plus a WPF-`Canvas` zero-size hack. The snapshot makes all three
   unnecessary. Port the algebra (item 2), leave the layer.
2. **`SnaplinePlacementBehavior.Snap` verbatim.** Last-wins, document-order-dependent. We already
   have nearest-match.
3. **`EditorManager`'s resolution order.** Two inherited defects: the assignable scan at `:58-62`
   iterates a `Dictionary` (unspecified order, so two registrations resolve arbitrarily), and `:78`
   sets `IsNullable` by reflective name lookup. Switch on `Kind` instead.
4. **The Line/Path/Polyline/Arrow drawing family** (~2400 lines, ~30% of the WPF `Extensions`
   directory). Also note `PointTrackerPlacementSupport` takes a live `Shape`, so the thumbs leak into
   the backend regardless.
5. **`WindowClone` / `PageClone` / `CustomInstanceFactory` / `PanelInstanceFactory`.**
6. **`MouseHorizontalWheelEnabler`** (407 lines) — needs a `user32` HWND; there is none, and the
   project runs on macOS.
7. **`FormatedTextEditor`** before plain inline text works — it converts a live `TextBlock`'s
   `Inlines` to and from a `RichTextBox`'s `FlowDocument`, a separate feature.
8. **`DesignerContextMenu` + `DesignItemBinding`** — model-bound; `DesignerMultiPropertyAdapter` and
   `ICustomTypeDescriptor` already replaced them.
9. **xamlstudio's `XamlXmlTreeCoordinator` in any form.** It cannot compile on WinUI 3, and it
   *infers* the XML↔element mapping by BFS and attribute comparison, where `DesignHost.BuildTree`
   *asserts* it via a child-index `Path`. Porting it would be a strict regression plus a build error.
10. **`XamlReader.Load` as the "headless" story.** It needs a dispatcher, an `Application` context
    and (for templates) a loaded PRI/resource graph. `MicrosoftHost/Program.cs` +
    `HeadlessDispatcher.cs` already construct that world deliberately; do not inherit xamlstudio's
    assumption that the ambient process *is* the app.
11. **xamlstudio's rasterisation** (`RenderTargetBitmap` + `DisplayInformation.GetForCurrentView()` +
    `Window.Current.Bounds`).
12. **`AppAssemblyInfo.LoadAssembliesAsync`'s discovery** — it enumerates
    `Package.Current.InstalledLocation`, which throws outside an app container and is meaningless for
    a designed project. Our `Port/AppAssemblyInfo.cs` already does the right thing.
13. **xamlstudio's singleton registries** (`XamlBindingWrapperManager`, `AppAssemblyInfo`,
    `XamlAutocompleteService`) — process-wide mutable state keyed by a process-local `int`. Under
    multiple sessions and a host pool that outlives the IDE, that is a cross-session leak.
14. **xamlstudio's error-message string parsing** — `XamlRenderService.cs:100-141` and
    `.ParseXml.cs:52-60` scrape `Line:`/`Position:` out of exception text with two *different*
    regexes for two different formats. Port the `XamlExceptionRange` shape; get positions from
    `XDocument.Parse(…, LoadOptions.SetLineInfo)`, which is already used at `.ParseXml.cs:44`.
15. **xamlstudio's text-patching edit gestures** and its Monaco autocomplete and `ResourceViewer`
    (all UWP) and `Microsoft.Toolkit.Future` wholesale (26 files, a superseded pre-release fork).
16. **Stetic's remoting transport and its snapshot-diff undo.** .NET Remoting was removed from .NET
    Core; the diff model is strictly worse than ours (§3.2).
17. **Stetic's `libstetic/editor/`** (52 files) — every editor there renders a real widget to work
    (`ImageSelector` shows the actual image, `Color` reads `Gdk.Color`, `WidgetSelector` instantiates a
    control). None of that works against a bitmap. `ThemedIconList.cs` alone is 1018 lines of GTK-2
    icon-theme archaeology.
18. **Stetic's `ObjectReader`/`ObjectWriter` as a serialization framework** — they are 38 lines each
    and only exist as subclass extension points (`UndoWriter`/`UndoReader` are the only subclasses).
    The real per-type serialization is spread across ~60 overrides in `wrapper/`.
19. **MonoDevelop's `RemoteDesignerProcess`** — X11 `Gtk.Plug` over .NET Remoting, unreferenced dead
    code from the MD 1.0 era, and impossible on macOS. The *principles* (crashable child, explicit
    `ExceptionOccurred`/`RecoverFromException`, degraded-state UI) are worth keeping; the code is not.
20. **MonoDevelop's `Mac*` classes and GTK `ToolboxWidget`/`Toolbox`** — AppKit/GTK-2. Our
    Xceed-based `SharedToolbox` is more capable.

## 7. Next-phase plan (reviewed 2026-10-09)

The protocol foundation is no longer the critical path. The next work should improve an ordinary
designer session first, then remove the remaining architectural hazards. Each phase remains small
enough to verify in the affected host tests plus one focused integration journey.

| Phase | Content | Definition of done |
|---|---|---|
| **C0 — complete** | Contract versioning, common handshake, `DesignerDocumentRequest`, lifecycle viewport preservation, and common add/delete/theme/state fields | A stale child is rejected at handshake; every backend accepts the same document envelope; a recovered shared child reopens an explicit viewport and survives a source-only update. The focused Uno host recovery test covers this contract. |
| **C1 — implementation landed; LibreWPF journey verified** | **Snapshot-local hit testing** | `DesignSurfaceController` now answers from the latest `DesignerElementNode` tree for every bitmap-based backend; it no longer asks an adapter to synchronously hit-test. Forms' `Task.Run(...).GetAwaiter().GetResult()` and WinUI's UI-thread two-second wait are removed. `DesignerSnapshotHitTester` is now a pure protocol-level calculator with coverage for reverse paint order, hidden nodes, and non-designable/template-part wrappers; the explicit v7 `IsTemplatePart` flag remains a selection veto even if an incomplete snapshot accidentally marks that visual designable. Its answer therefore has no possible child-host dependency. The WPF DevFlow acceptance journey terminates the shared child through the IDE's ordinary process lifecycle, immediately selects from the last accepted snapshot, then requires a replacement PID, recovery count and restored selection geometry. This introduces no test RPC to the production protocol. Its fixture resolves to LibreWPF on macOS and Microsoft WPF on Windows; the lower-level LibreWPF and LibreWinForms shared-host recovery tests pass on macOS, and the full LibreWPF IDE journey passed on macOS on 2026-10-09. The Microsoft-WPF leg remains a Windows verification item. |
| **C2 — in progress** | **Property editor registry by `DesignerPropertyInfo.Kind`** | WPF and Forms now report native scalar kinds (Boolean, Number, Enum, Color/Brush, URI and geometry) where their existing converter can round-trip them; both report enum `AllowedValues`, and both Properties-pad adapters render those as constrained drop-downs. Forms also exposes a minimal, host-declared `ComponentReference` editor through that same constrained-value path: properties such as `AcceptButton` offer only compatible named sibling components (never the root form), serialize C#/VB references, and reset back to no authored assignment. The actual **LibreWinForms** Properties-pad journey now also proves that an `AcceptButton` edit, undo, redo and reset each flush the expected source while keeping the referenced Button constructed and parented; focused child-host coverage locks the same acceptance/rejection/reset contract for both C# and VB. MewUI's Properties adapter is now likewise snapshot-driven rather than a hand-maintained row list: every host-declared attribute is surfaced from `DesignerPropertyInfo`, with native bool/number editors and protocol enum choices; established fundamental rows remain as a fallback so users can add attributes absent from source, and MewUI color/Thickness text is deliberately not rewritten through WPF formatters. WPF has focused brush/Thickness edit-to-source coverage and now implements the optional `design/reset-property` contract: a reset removes the authored local value through `DesignItemProperty.Reset()`, preserving inherited/default semantics rather than guessing a CLR default. Its LibreWPF Properties-pad journey proves the reset is one history entry: undo restores the authored XAML value and redo removes it again after source flush. Its **Uno-host** WinUI journey proves the same reset→undo→redo source-history sequence for `PrimaryButton.Content`; the Microsoft WinUI host has not yet run that journey. Forms has edit/reset/source-flush coverage for enum and Padding. Its LibreWinForms resource round-trip test also locks an image resource to the opaque `[binary]`, read-only `Unsupported` contract on macOS, so that display token can never be submitted as editable text. Every snapshot-driven adapter (WPF, Forms, GTK and MewUI) enforces `Unsupported`/`Reference`/`ReadOnly` kinds as read-only even if a child accidentally omits the redundant boolean, making `Kind` a real cross-process edit boundary; GTK/MewUI additionally update their local snapshot only after an accepted mutation reply. The Forms, WPF and WinUI Properties-pad DevFlow seams also return the actual outcome: they reject read-only descriptors and read binding validation on the `PropertyItem` target, so a child refusal cannot be reported as a successful edit. WPF now exposes an existing `Binding` through narrow, nested-model editors for `Path`, `Mode`, `UpdateSourceTrigger` and `ElementName`: each mutation preserves the existing Binding object and flushes real markup rather than routing brace text through the scalar setter. `ElementName` is offered only when the Binding has neither an explicit `Source` nor `RelativeSource`, so it cannot silently overwrite another source form; clearing it restores the ordinary DataContext source. Plain child Bindings in `MultiBinding`/`PriorityBinding` expose the same safe Path/Mode/UpdateSourceTrigger/ElementName rows, and `MultiBinding` itself exposes its Mode and UpdateSourceTrigger through the same direct row/RPC route; `PriorityBinding` deliberately does not, because WPF does not define those container properties. Other nested design-model values remain read-only `Reference` values; full Binding graphs and object editors remain future work. WinUI retains its richer source-backed adapter (enum, Thickness, color and resource-key paths) rather than being downgraded to snapshot values. Unsupported/complex values stay read-only rather than silently stringified. Collection, type and image editors are now advertised where a backend can round-trip them: Forms `Items` (ListBox/ComboBox/CheckedListBox/DomainUpDown), `string[]` properties such as `TextBox.Lines` (v43), `System.Type` properties as typed full names written as `typeof`, and resource images (create/replace); WPF `Items`. TreeView nodes are editable as an indented list while preserving every losslessly serializable node setting (including names, checked/image/state-image values, colours, font, string Tag, tooltip and a named `ContextMenuStrip`); an unsited menu or non-string Tag keeps the row read-only rather than risking loss. Remaining: run the same journeys on Windows with the Microsoft WPF, Microsoft WinUI and Microsoft WinForms backends. Type properties offer a suggestion drop-down; ListView columns are editable as ColumnHeader components. |
| **C3 — in progress** | **Layout affordances and snapshot enrichment** | Shared move and resize snapping now select the nearest matching edge/centre among the dragged element's **immediate siblings** and require orthogonal overlap, so guides cannot attach to an unrelated row/column or nested container. The shared controller forms one single-parent multi-selection batch: it emits the primary element and only selected nodes with the same direct parent, avoiding cross-parent batches for backends that cannot apply them. Its snap filter removes those moving roots and their indexed descendants from the stationary sibling bounds. Measured text baselines form a separate guide group: an in-range baseline takes precedence over coincident box edges, while an unavailable baseline never prevents ordinary edge/centre snapping. The shared raster-grid move primitive is available behind an explicit `SnapToGrid` switch; WinForms now consumes its existing ShowGrid/SnapToGrid/UseSnapLines/GridSize preferences in the OOP canvas, while other frameworks remain visual-only until they opt in. `SelectionAdornerPlacementCalculator` now provides the snapshot-to-overlay placement algebra for primary/secondary selection rectangles, labels, resize anchors and the center-third move zone; `SelectionAdornerLayer` is its first consumer. The common tree now carries `LayoutMode` (the parent container's actual layout contract), nullable measured `ZIndex`, nullable local `BaselineOffset` for text-capable controls, measured `GridTracks`, and nullable `LayoutInsets` under protocol **v5**: known Canvas/Form/Panel, Grid/TableLayout, Stack/Box, Dock, Wrap, Flow/ToolStrip and content hosts are classified; unrecognised containers remain `Unknown`, never falsely advertised as freely movable. WPF publishes Grid-child Margin insets and measured Canvas-child edge distances, with child-host coverage for both; the shared canvas consumes them as draggable L/T/R/B readouts with visible dashed rulers and zero-distance stubs that remain aligned through selection, zoom and pan. A WPF-only `design/set-layout-inset` mutation maps the committed edge back to Margin or the effective Canvas anchor in one native undo group, preserving Right/Bottom source forms, margin-box coordinates and negative overflow distances; clicking a Grid edge readout routes to `design/toggle-layout-inset-anchor`, changing only the source representation between the edge alignment and Stretch while preserving its measured rectangle. Transformed elements deliberately withhold the affordance instead of attempting an invalid visual-to-layout conversion. Other hosts leave insets null until they can state equivalent semantics; the shared inset readouts are visibly bordered drag handles, with Grid-only anchor-toggle guidance. WPF and both WinUI hosts populate z-index/baseline; WPF has coverage for an explicit `Canvas.ZIndex`, positive text baseline, and node tracks matching its established `query-grid-guides` RPC. WPF's atomic `design/split-grid-track` mutation splits a measured explicit track, preserves its `GridLength` unit, and uses each child’s measured occupied region to choose whether it moves with the new second half or extends across it. The canvas now connects that mutation to a discoverable rail gesture: Ctrl reveals amber mid-track insertion rails, Ctrl-click splits a row and Ctrl+Shift-click a column; blue divider drags continue to resize, with horizontal row rails now spanning the Grid width and vertical column rails its height during both layout and drag. Forms now publishes z-index from its measured `Controls` order (WinForms paints the first control on top, so the first gets the highest value) and takes baseline from each control's own `ControlDesigner.SnapLines` Baseline line (the guide Visual Studio draws; null when its designer offers none or throws - the portable LibreWinForms drawing context has no native HDC, so macOS always reports null and only the Microsoft backend yields values, unverified here); `DesignerSnapshotHitTester` orders siblings by z-index (equal values keep the later sibling in front), so overlapping WinForms controls and WPF `Canvas.ZIndex` siblings now hit-test as painted; WinUI keeps its source-editor guide path until it can publish measured tracks. GTK/Mew/front-end projections preserve the common scalar facts. **Node-shape additions must be released with a protocol-version/host-pool generation update:** the multi-TFM WPF host graph can otherwise resolve an older `Designer.Remote` assembly even when source is newer. Do not port the live-tree `AdornerLayer`. |
| **C4 — in progress** | **Complete mutation and session semantics** | Converge remaining backend-specific edits toward a typed common mutation envelope while keeping true runtime-only operations optional. **Selection is deliberately not a child-to-host notification:** C1's snapshot-local hit testing and `DesignerSelectionController` make the shell the single selection owner; stable node ids already restore the selection, Outline and Properties after every rebuilt snapshot/recovery. The unused `DesignerSelectionChanged` DTO was removed rather than creating a second selection authority. All five designers now expose visible F2 rename where the selected element has a mutable identity: WPF reuses `design/rename` and its existing Roslyn code-behind field sync; WinUI keeps its source editor authoritative and incrementally refreshes the child; GTK/MewUI invoke their host-owned source mutations. GTK/MewUI now propagate the host's `Accepted` result through edit, reset, add/delete, reorder, rename and undo/redo: a rejected mutation rebuilds the displayed rejection but neither dirties the document nor changes the local Properties-pad snapshot; GTK also suppresses code-behind generation after a rejected signal bind. WPF now publishes the design model's browsable XAML events and implements optional `design/set-event`: users can bind or clear an existing handler name without executing project code or generating a code-behind method. The Properties pad adapter exposes those descriptors, and its `od.wpf-designer.properties-pad.bind-event` acceptance seam exercises the same binding convention as a user double-click, writing only the XAML attribute. Its fixture resolves to LibreWPF on macOS and Microsoft WPF on Windows; both the LibreWPF child-host round trip and the visible Properties-pad-to-source-flush journey passed on macOS on 2026-10-09. Automatic handler generation remains deferred until child-to-host code-behind editing has a transactional contract. WinForms already commits a group move through one `design/apply-layout` transaction; WPF group drags/layout commands now use the optional atomic `design/set-bounds-batch` mutation, so the host validates every target before a single `PlacementOperation.Commit` and the shell records exactly one undo entry. WPF nudge now uses this same path for both arrow-key input and `od.wpf-designer.nudge`, rather than falsely reporting that a working canvas operation is unsupported. **WinForms multi-selection delete is now atomic under protocol v8:** the client sends one `design/delete-elements` request; the host prevalidates every requested component, reduces a parent/child selection to outer roots while collecting the complete descendant set for source rewrite, and restores the authoritative designer source then recreates the surface if any destruction or rewrite step fails. The focused host regression test covers a root placed after a valid selection (which must leave the valid component intact) and parent/child deletion (which must remove the whole subtree). WPF's deliberately source-authoritative whole-document undo/redo stack is now surfaced consistently by both `od.wpf-designer.status` and its dedicated actions, rather than the general status endpoint falsely reporting it unavailable because the child has no live-tree history RPC. Shared-child recovery now also replays child-local active design state: WPF restores the last successfully selected project theme; WinUI/Uno restores its selected theme and each successfully forced visual-state group after reopening the authoritative document snapshot. A focused WPF host test kills the child and proves that the recovered frame remains on the selected theme. Remaining work: verify the same WPF journeys with the Microsoft backend on Windows, and add an appbin-backed WinUI fixture to assert visual-state replay end-to-end (the source-only fixture cannot enumerate state groups). WPF code-behind handler generation is already delivered (2026-10-12, see "C4 event handler generation"); the designer's Undo/Redo is now one step across the XAML binding and the generated method (2026-10-19, see "C4 event handler generation"); Undo from the code editor still only affects that document. |
| **C5 — diagnostic foundation in progress** | **Isolation and diagnostics hardening** | WPF project-toolbox discovery now reads PE metadata with `PEReader`/`MetadataReader`, follows only metadata type references to identify public concrete `FrameworkElement` descendants, and sends the resulting `DesignerToolboxItemInfo` directly to the child on drag. It no longer calls `TypeResolutionService.LoadAssembly()` or creates a third-party runtime `Type` in the IDE process; type resolution and construction stay in the disposable design host. `DesignerDiagnostic` already has a start `Line`/`Column`; WPF parser failures populate it and the Uno host extracts it from its load exception, so do not reintroduce a parallel error DTO. The common DTO now also has optional `FileName`/`EndColumn`; WPF parser failures populate both. WinUI retains those fields from the child runtime through host/view, DevFlow diagnostics and goto-error results; WPF creates the Error List task against the reported file (and honors Warning severity) instead of always pinning it to the primary document. Diagnostic navigation now respects that file identity: WinUI resolves a relative diagnostic path against the designed document and opens that source file rather than always switching to the active XAML source view; WPF passes DDP's 1-based column directly to `SDTask` instead of shifting it one character left. WinUI now carries `PrimaryFileName` through `session/open`/`session/update` and internal theme/state reloads; RPC coverage locks both a nonvisual-root diagnostic and malformed-XAML rejection to the source file. The malformed-XAML test also caught and fixed a host bug where the exception path returned `Accepted=true`; it now rejects while keeping the child alive. Protocol **v6** carries conservative binding telemetry: WPF publishes only design-model bindings as `Declared`, never a fabricated runtime-success/error state that would require evaluating user converters or a non-existent design DataContext; a focused child-host test covers it. Protocol **v7** further makes WinUI's existing source-reachability classification explicit as `IsTemplatePart`, so consumers can distinguish source markup from template-generated visuals without inferring it from a generic non-designable flag. WinUI's `d:DesignData` transform is now RPC-tested as a child-only render aid: placeholder items and `d:DesignWidth`/`d:DesignHeight` alter the preview, while flush returns the untouched source with its design-time markup and no injected `<String>` values. The source-only Uno fixture on macOS cannot presently validate a live tree without an appbin, so `IsTemplatePart` has host compilation coverage rather than a misleading null-tree assertion. Next: richer host-specific binding states only where an isolated runtime can substantiate them, then a separately specified design-data contract for any backend that does not already have this source-preserving transform. |
| **R1 — complete** | **Inventory the pre-port WinForms designer and shared designer library** (section 9.1) | The focused historical inventory identifies `af32ec7e^` as the pre-removal source and re-ranks Forms work toward capability-gated complex/resource editors; it does not block C1/C2. |

**C5 ProGPU binding telemetry (2026-10-16).** ProGPU uses XAML Studio's binding shim inside the
compiled preview resource graph and projects only source-named bindings onto the common rendered
tree. Entries observed by that shim carry `NotBound`, `Successful` or `ConversionError` rather than
WPF's deliberately conservative `Declared`; an unnamed source element is omitted because a visual
path is not stable across template materialisation. A binding with an explicit user `Converter` is
left as its original expression in the compiled path: the upstream runtime resolves converter
resources only after materialisation, whereas replacing it before ProGPU compilation would silently
bypass the converter. Such bindings are therefore intentionally absent from this telemetry rather
than falsely reported. The ProGPU integration journey writes a named ordinary binding into a private
sample and proves its observed `Successful` result, including the source element name, reaches the
WinUI designer status surface.

**C2 Binding source-form update (2026-10-13).** The WPF Properties pad now also exposes a
bounded `Binding.RelativeSource` choice: empty, `Self` and `TemplatedParent`. It and `ElementName`
are offered only where XamlDom proves `Binding.Source` genuinely unset; runtime `Binding.Source`
can normalize inline and `x:Static` source forms to an apparent null, so neither editor may infer
that the source is absent. Explicit Source, `FindAncestor`, `PreviousData` and every other
non-losslessly-representable form stay absent and direct RPC calls are rejected. Choosing `Self` or
`TemplatedParent` clears the mutually exclusive `ElementName`.

**C2 Binding Source capability (2026-10-13).** Protocol **v31** now adds that stronger, narrow
contract: `Binding.Source` is a resource picker only where the nested XamlDom property proves it is
unset or an authored `{StaticResource key}`. The host reads that syntax rather than inferring from
the runtime `Binding.Source`; inline object, `x:Static`, dynamic-resource and other forms stay
absent from the pad and are rejected by `design/set-binding-source`. Changing to a resource clears
the mutually exclusive `ElementName`/`RelativeSource`; clearing returns to the ordinary DataContext
source. Focused child-host coverage locks static-resource replace/reset, ElementName replacement,
and preservation of rejected inline/`x:Static` markup from every source-choice editor.

**C2 Binding option update (2026-10-11).** The WPF Properties pad now also exposes the nested
`Binding.NotifyOnValidationError` boolean. Enabling it writes the real Binding option; disabling it
resets the nested design property so no explicit false value remains in source. It follows the same
versioned child-host path as the other narrow Binding editors.

**C2 Binding validation update (2026-10-11).** The WPF Properties pad also exposes
`ValidatesOnDataErrors`, `ValidatesOnExceptions`, and `ValidatesOnNotifyDataErrors` through a
strictly whitelisted nested-Binding RPC. The host rejects any other requested member; disabling a
validation option resets its nested property instead of serializing a redundant false value.

**C2 Binding delay update (2026-10-11).** WPF also exposes `Binding.Delay` as a native numeric
Properties-pad row. Its versioned, Binding-only mutation rejects negative durations, while zero
resets the nested design property so the default delay is not redundantly serialized.
The row is an `Int32` descriptor (integer editor), so a fractional value is rejected rather than
rounded on the way to the child.

**C2 Binding text options (2026-10-11).** Protocol **v16** adds WPF's optional, whitelisted
`design/set-binding-text-option` for `StringFormat`, `FallbackValue` and `TargetNullValue`. An empty
value resets the nested property. A row is offered only while the authored value is unset or plain
text; a nested markup value such as `FallbackValue={x:Static ...}` stays read-only and the host
rejects a text overwrite.

Building it exposed pre-existing DDP round-trip corruption, fixed in the WpfDesigner submodule's
XamlDom. A parsed markup-extension text argument already in `{}` form was escaped a second time; an
escaped leading brace (`StringFormat=\{0:N2\}`) lost its literal marker and was re-parsed as a nested
extension; and the printer escaped braces only for string-typed properties. Consequently any rewrite
of a Binding containing `StringFormat='{}{0:N2}'` (even a Mode edit) saved `\{\}\{\}\{0:N2\}`, which
WPF reads as the wrong format and which grows on every edit; DDP's own `\{0:N2\}` output failed to
reload at all; and an object-typed literal such as `TargetNullValue="{0}"` was written as a nested
extension. Parsed arguments now enter XamlDom through `XamlTextValue.FromAttributeText`, while
converter output keeps the literal-escaping constructor. Host tests lock five accepted escape forms
through a Mode rewrite and reload, a positional argument of a custom extension without a default
constructor, and `TargetNullValue` literals `{}{0}` and `{0}`. The submodule fix is reviewed but not
yet committed.

`ConverterParameter` is now a fourth whitelisted text option. Adding it found one more printer
defect: values were quoted only when they contained a space, so `ConverterParameter=a,b` or the
common `StringFormat={0:#,0}` was split at the comma and the Binding failed to reload. The printer
now quotes any value containing a space, comma, `=` or quote, escaping embedded `'`, and the
tokenizer's quoted branch processes escapes sequentially so a quoted value may end in an escaped
backslash. The WpfDesigner NUnit project discovers no tests on macOS, so these cases are covered by
the OpenDevelop host round-trip test.

**C2 nested-row correction (2026-10-11).** The first visible-pad journey for these rows found that
none of them had ever committed: Xceed binds each `PropertyItem` with `new Binding(descriptor.Name)`,
so a dotted protocol name such as `Text.Mode` was parsed as a property path and the edit was
silently dropped while the pad reported success. The WPF descriptor now uses a binding-safe name
(`.` → `_`) and keeps the protocol name for RPCs and DevFlow lookup. The LibreWPF
`PropertiesPad_BindingOptions_EditDelayModeAndStringFormat` journey proves `Text.Delay` and `Text.Mode`
both reach saved XAML. The same hazard existed for authored attached attributes in the WinUI
(`Grid.Row`) and MewUI (`DockPanel.Dock`) adapters; both now apply the same binding-safe descriptor
name while keeping the dotted label and source attribute. `WinUIDesigner_PropertiesPadEditsAttachedProperty`
and `MewUIDesigner_PropertiesPadEditsDottedAttachedAttribute` fail without the change and pass with
it. WinForms (CLR property names) and GTK (PascalCased GIR names) cannot produce dotted names.

Mutation acceptance is a shell-side invariant, not merely a host detail: GTK/MewUI now make all
ordinary edit paths return the host's `Accepted` result before dirtying or changing their local
Properties-pad snapshot, and WPF's adapter rejects before entering `OnPropertyEdited`. A failed
signal bind therefore cannot create a GTK code-behind method or show a handler that the child did
not accept.

**C4 update (2026-10-11).** The earlier C4 table text describing WinForms multi-selection delete
as non-atomic is superseded. Under protocol **v8**, one `design/delete-elements` request
prevalidates every identifier before the first `DestroyComponent`, reduces selected
parents/children to outer roots, removes the complete logical control/ToolStrip subtree from source
deepest-first, and uses one designer transaction. If a live-model or source-rewrite step fails, the
host restores the original source and rebuilds from that authority before returning rejection. The
v8 handshake prevents a newly deployed client from sending this array form to an old pooled child.
A focused LibreWinForms host test proves a root rejection retains both source and live state, then
proves selected parent/child declarations disappear together.

**C2 verification update (2026-10-09).** The macOS Uno journey now selects `PrimaryButton` in the
shared Properties pad, resets its authored `Content` through that live `PropertyItem` descriptor,
saves, and verifies that the named element remains while the XAML attribute is removed. The test
restores its copied fixture in `finally`; it proves reset is a source edit rather than a runtime-only
preview change.

The LibreWinForms journey also now verifies the visible `Text` descriptor end to end: after its
Properties-pad edit commits, the refreshed accepted snapshot exposes Reset; reset removes the
`label1.Text` source assignment. This prevents the fixed client-side `Text` proxy from masking the
remote descriptor's serialisation and reset semantics.

**C3 compatibility note (2026-10-09).** WPF always publishes its native text baseline. WinUI
hosts publish `BaselineOffset` only when the active compatible runtime exposes that optional
`TextBlock` member; otherwise they send null rather than failing a design session or inventing a
measurement. Consumers must continue to treat the field as nullable telemetry.

**C3 update (2026-10-11).** The shared Uno/WinUI `BuildTree` now publishes measured `GridTracks`
for every live `Grid`: `RowDefinition.ActualHeight` and `ColumnDefinition.ActualWidth`, with
cumulative offsets computed in the host. This is deliberately layout telemetry, not a source
interpretation: the focused Uno child-host test shows that its root grid is measured to the active
320px viewport, so a star column reports its actual 190px extent rather than an extent inferred
from the document's `Width` attribute. An empty definition collection remains an accepted Grid
with zero explicitly declared tracks. The Microsoft-host leg remains a Windows verification item.

**C3 follow-up (2026-10-11).** The WinUI designer now consumes those snapshot tracks when drawing
Grid divider guides: it converts each measured track start plus the measured far edge into the
shared canvas boundary form. The former XAML `Auto`/star approximation remains only as a fallback
for ProGPU or an unavailable/older runtime that does not publish `GridTracks`; it is no longer the
normal Uno/WinUI path. Runtime telemetry is accepted only for one unambiguous source-backed Grid
with the selected name; a duplicate x:Name in a template/data-template namescope suppresses the
guides rather than combining one instance's bounds or tracks with another's source definitions.

The resize commit now reuses those same guide boundaries to calculate the edited row or column
size. This keeps a drag over an `Auto`, star, or constrained track from looking correct on the
surface yet serializing a size reconstructed from a different source-only approximation.
The canvas reports a released divider in design-canvas coordinates, so the commit also removes the
selected Grid's measured X/Y origin before comparing it with its Grid-local track boundaries; this
is what makes the same interaction round-trip for a nested Grid rather than only a root Grid.

**C3 page-edge update (2026-10-11).** WinUI and ProGPU now opt into the shared canvas's preview
frame right, bottom and corner drag affordance. Its hit target stays six screen pixels wide at every
zoom level; an overlapping selected-element resize thumb wins, so the new affordance cannot steal a
normal element resize. Releasing a real drag updates only the runtime's configured design size and
re-renders; it deliberately does not author a root `Width`/`Height`, so pages that declare their own
size keep source authority. The edge-hit calculator has focused unit coverage for all edges, zoom
scaling and out-of-range rejection.

**C3 Canvas-position correction (2026-10-11).** WinUI canvas drags now preserve Canvas's actual
attached-property contract: a child with `Canvas.Left`/`Canvas.Top` moves those values, while a
child deliberately anchored with `Canvas.Right`/`Canvas.Bottom` updates the opposite distance in
the inverse direction. The shared drag path no longer creates a `Margin` on Canvas children; normal
layout containers retain the existing alignment-aware Margin behaviour. The same source edit path
serves both single-element and same-parent multi-selection drags.

**C3 WPF placement toggles (2026-10-11).** The in-process WPF designer's zoom bar offered raster
placement with a width and snapline placement (`DesignPanel.UseRasterPlacement`, `RasterWidth`,
`UseSnaplinePlacement`; defaults off, 5, on). The shared toolbar now has an opt-in `Snapping`
capability with the same three controls, bound to the canvas controller's existing `SnapToGrid`,
`GridCellSize` and `SnapToGuides`; WPF opts in and persists them as `WpfDesigner.*` preferences.
The gridlines overlay now draws at the controller's raster cell rather than a fixed 20 units, so the
lines mark the positions a raster drag snaps to (this also corrects WinForms, whose grid size was
previously used for snapping but not drawing). `Toolbar_SnappingControls_DriveTheDragSettingsAndPersist`
covers the defaults, the toolbar-to-controller binding, gridline spacing and persistence.

**C2 WinForms string collections, host slice (2026-10-12).** The in-process WinForms designer's most
used collection editor - a ListBox/ComboBox/CheckedListBox `Items` string list - now has an
out-of-process host contract under protocol **v21**. The Forms host publishes the same read-only
`ItemsCollection` row as WPF when the control has no `DataSource` and every item is a string, and
its optional `design/set-items` replaces the live collection in one designer transaction. Unlike WPF,
the Forms host patches the designer source rather than re-serializing components, so the mutation
also rewrites `InitializeComponent`: every `<id>.Items.Add/AddRange` statement is replaced by one
`Items.AddRange(new object[] { ... })` (`New Object() {...}` in VB) at the first replaced position,
or after the control's own last statement when the source had none; clearing removes them.
**IDE slice:** the dialog, its edit script and the commit rule moved out of the WPF add-in into
`Designer.Presentation` (`CollectionItemsEditing`, `IItemsCollectionEditorHost`), so the WPF and Forms
`ITypeEditor`s are thin shims over one implementation. The Forms Properties-pad proxy attaches the
editor to an `ItemsCollection` row and commits through `design/set-items` as one designer undo step;
`od.forms-designer.properties-pad.edit-items` drives the real row button with the shared script.
**DomainUpDown (2026-10-14).** `DomainUpDown.Items` joins the same contract (no wire change: it is
already an `ItemsCollection` row). Its collection has no `AddRange`, so the rewrite writes one
`<id>.Items.Add("...")` per item, in order, as the Visual Studio serializer does.
**String arrays (2026-10-14).** A writable `string[]` property (`TextBox.Lines`) is published as the
same read-only `ItemsCollection` row, so the shared list dialog opens on it. Protocol **v43** adds the
optional `design/set-string-array`: the IDE proxy routes an `Items` row to `design/set-items` and any
other list row to this RPC, which assigns the array in one designer transaction and rewrites one
`<id>.Lines = new string[] { ... }` (`New String() {...}` in VB) assignment. The snapshot loader now
evaluates string array creations in both languages, so the written source reloads.
**Type-valued properties (2026-10-14).** The legacy ChooseClass gap, narrowed to what a Forms
component actually exposes: a writable `System.Type` property is now an editable text row showing the
type's full name. `design/set-property` resolves the typed name exactly as the snapshot loader resolves
designer-source type references (framework aliases, the project assembly through its isolated load
context, then loaded assemblies); an unknown, generic or nested type is refused (its source spelling would not resolve on reload) and
empty clears it. The source
is `typeof(Full.Name)` (`GetType(Full.Name)` in VB), and the loader now evaluates C# `typeof` (VB
`GetType` was already supported). Protocol **v46** adds `DesignerPropertyInfo.SuggestedValues`: for a
Type property the host lists the project assembly's public, non-generic, top-level types (at most 500,
cached per surface) then common framework types, and the Properties pad shows them in a non-exclusive
drop-down (`RemoteSuggestionConverter`) - any other full name can still be typed.
**TreeView nodes (2026-10-14; completed rich-node preservation 2026-10-16).** `TreeView.Nodes` joins the `ItemsCollection` row and `design/set-items`
(no wire change): a node's depth is its leading two-space indent in the shared list dialog, and a
stray deeper indent is clamped to one level below the previous line. The dialog edits the nodes'
text and hierarchy; blank text or text starting with a space is not offered because blank lines are
dropped on edit. Their losslessly serializable settings are preserved, producing the single
`<id>.Nodes.AddRange(new TreeNode[] { new TreeNode("Root", new TreeNode[] { ... }) })` statement written
in C# and VB. The snapshot loader now evaluates typed array creations of any resolvable element type,
which is what reads the nested constructors back. Visual Studio's own form is now recognised too: the
snapshot loader reads InitializeComponent locals (`TreeNode treeNode1 = new TreeNode(...)`, VB `Dim`) and
C# object initializers / VB `With {...}`, so `treeNode1.Name = "Node1"` applies to the node. A node's
Name no longer makes the tree read-only: an edit keeps each kept node's Name (by its flattened
depth-first SourceIndex), writes it as `new TreeNode("text") { Name = "Node1" }` (`With {.Name = ...}`),
and removes the edited tree's `treeNodeN` locals (those reachable from its own `Nodes.AddRange`, including
nested ones) and their assignments so no dead node code remains; another TreeView's locals are untouched. A kept node now carries all its settings through an
edit, not just Name: Checked, ImageIndex/ImageKey, SelectedImageIndex/SelectedImageKey, ToolTipText,
ForeColor, BackColor, NodeFont and a string Tag are copied to the rebuilt node and written in its
initializer, so such trees are editable instead of read-only (only a non-string Tag keeps one
read-only). The loader now evaluates `Color.FromArgb(...)` (C#/VB), which it previously skipped. If the
edited tree's node locals assign anything else, the edit is refused with the source unchanged rather
than dropping that value; the same holds for such a setting in a node's own initializer, whether the
node is a local or inline in the AddRange. StateImageIndex/StateImageKey are now carried as normal
node settings, and a named/sited `ContextMenuStrip` is likewise copied and written as its component
reference in C# and VB; an unsited menu stays read-only because it has no durable source reference.
Those are examples, not the full boundary: the C2 overview means only settings this parser can
losslessly serialize; any other node-local or initializer assignment refuses the edit with the
source unchanged.
New nodes get
no Name.
**ImageList images, host slice (2026-10-15).** The strongest remaining Forms resource-editor area (section 9.1) starts with the host half; the IDE editor follows. Protocol **v51** adds the `ImageListImages` editor kind: an `ImageList`'s `Images` row carries `DesignerPropertyInfo.ImageListImages` (each image's key and PNG bytes), `ImageListSize`, `ImageListColorDepth`, and the `ImageStream` resx origin (`ResourceFileName`/`ResourceKey`) when the source proves one. `design/build-image-list-resource(images, width, height, colorDepth)` fills a real `ImageList` (each image scaled to the size, as WinForms does) and serializes it with the same `ResXResourceWriter` the designer uses, returning only the resx entry (`mimetype` and `<value>`): the child still has no file-write authority, and the IDE applies the entry in its own document transaction. Loading needed three loader fixes, found by round-tripping that entry: a `.resx` entry stored as `application/x-microsoft.net.object.binary.base64` (an `ImageListStreamer`) is now read through `ResXResourceReader` one entry at a time (parsed from the bytes so Visual Studio's UTF-8 byte-order mark is accepted, and supplying the standard `resheader`s when a hand-made file omits them); Visual Studio's doubly parenthesized `((ImageListStreamer)(resources.GetObject("..."))))` now evaluates in C# and VB and keeps its resource origin; and `Images.SetKeyName(i, "key")` is applied - through reflection, because under the designer the `Images` the source names is `ImageListDesigner`'s non-public shadow collection. The Mac's locked screen makes unrelated rendering-dependent host tests fail (verified on a clean HEAD worktree); nothing here needs the display.

**ImageList images, IDE slice (2026-10-15).** The `ImageListImages` row now has its editor. `ImageListEditModel`/`ImageListEditing`/`ImageListEditorDialog` in `Designer.Presentation` show the images as thumbnails with their keys (add image files - any format WPF decodes, normalised to PNG - remove, reorder, rename; keys stay unique, blank means unnamed), editable ImageSize (1–256 pixels) and ColorDepth. A committed edit is one **IDE-owned** transaction (`SetRemoteImageList`): the child builds the `ImageStream` entry through `design/build-image-list-resource` and only returns it; the IDE writes it into the form's `.resx` (`ResxImageResourceEditor.SetBinaryObject` replaces an existing binary entry's value in place, refuses another kind of entry under that key, or adds a wrapped entry; an empty list removes the entry whole) and rewrites the designer source (`ImageListSourceEditing`, C# and VB: the `ImageStream = ((ImageListStreamer)(resources.GetObject("x.ImageStream")))` binding, kept where it is or inserted after the list's creation with a `ComponentResourceManager` local declared only when the form has none, one `Images.SetKeyName(i, "key")` per named image, and only the settings the edit changed). The completed snapshot is then handed to the child, and undo/redo restore both files together. `od.forms-designer.properties-pad.edit-image-list` drives the real button with an edit script; its LibreWinForms journey verifies image add, size/color-depth mutation, save, undo and redo on 2026-10-15. Remaining: a form with no `.resx` (adding images asks for one first).

**ImageList no-resource correction (2026-10-16).** The preceding remaining-work sentence is obsolete. When an ImageList first receives images and the form has no `.resx`, `SetRemoteImageList` obtains the parent-owned neutral resource document, rewrites the source binding and installs the returned ImageStream entry in one transaction; save, undo and redo retain that source/resource pairing. This follows the same parent-owned resource-creation boundary as the Properties-pad image editor, rather than asking the user to create a `.resx` manually.

**TabControl pages and DataGridView columns (2026-10-15).** Two more Forms list-editor rows, both collections of designer components, through one shared `SetSitedComponentList` (same shape as ListView.Columns: kept entries keep their component and get its text updated, new entries add a `tabPageN` / `dataGridViewTextBoxColumnN` component with its field, dropped ones lose their field and statements, the order is one `AddRange`, source-first with the surface rebuilt and the original restored on failure; C# and VB). `TabControl.TabPages` entries are page Text, written through `Controls.AddRange` (a `TabPages.Add` in the source keeps the row read-only), and a page that still holds controls cannot be dropped - its children would lose their parent - so that edit is refused with the source untouched. `DataGridView.Columns` entries are HeaderText; new columns are text-box columns with `Name` set to their field, and a grid that is data bound or whose source authors `Rows` stays read-only. `ListView.Columns` still has its own copy of this logic.
**ListView items (2026-10-15).** `ListView.Items` joins the list editor for plain text items: `design/set-items` gained an optional `propertyName` (protocol **v47**) because a ListView has both Columns and Items (an older caller that names none still means Columns). Plain-ness is read from the designer SOURCE, not the live ListView - `new ListViewItem("text")`, inline or through Visual Studio's `listViewItemN` locals, added only by `Items.Add/AddRange` with no other assignment - so the same rule holds on every backend and in C# and VB; anything else (sub-items, images, check marks, groups, tags, a local that sets another property) stays read-only and an edit is refused with the source untouched. An edit removes the item locals and writes one `Items.AddRange(new ListViewItem[] { ... })`, source-first like Columns: the surface is rebuilt from the rewritten source. An item with sub-items is one line of pipe-separated cells (`Alpha | 1 | extra`, the editor's single-line box cannot take a Tab), read from `new ListViewItem(new string[] { ... }, -1)` and written back the same way; a cell containing `|`, a newline, or padding around one of several cells is not plain and stays read-only, and a local that is aliased or otherwise mentioned outside its declaration and the owner's Add/AddRange is refused. A `SourceIndex` below -1 is rejected. This needed a LibreWinForms fix: `ListViewItem.UpdateStateFromListView` called `SendMessage(LVM_GETITEMW)` while a ListView was disposed, so on macOS any surface holding ListView items could not be disposed (the real error was masked by `DesignSurface`'s finally block as "The container cannot be disposed at design time"); the portable build now skips that native read-back. The fixed `System.Windows.Forms.dll` is in the local feed's `LibreWinForms.System.Windows.Forms.0.1.0-preview.65` package, replaced in place, so a machine with an older copy of that package fails the ListView tests until its feed and `~/.nuget/packages` entry are refreshed.
**ListView columns (2026-10-14).** `ListView.Columns` is an `ItemsCollection` row of column texts
when every column is a designer `ColumnHeader` component (Visual Studio's form: a field, a creation
statement, `Columns.AddRange(new ColumnHeader[] { this.a, ... })`, `this.a.Text = ...`). Through
`design/set-items` (no wire change) a kept entry keeps its component and other properties (Width...),
a new entry adds a `columnHeaderN` component, a dropped one is deleted with its field and statements,
and the order is one `Columns.AddRange`. The edit is **source-first**: the designer source is rewritten
and the surface rebuilt from it, because changing a live, handle-backed ListView's columns calls native
list-view messages that LibreWinForms does not provide on macOS (`USER32.dll`); a failure restores the
original source. A new column's creation is placed right after the ListView's, as Visual Studio does:
a ColumnHeader created before its ListView left LibreWinForms unable to dispose the surface later
("The container cannot be disposed at design time"). Fixed alongside: VB component deletion removed
the whole `Class` block (a VB type block is itself a statement mentioning the component's field).

**C4 Cut, Copy and Paste (2026-10-13).** The out-of-process WPF surface had no clipboard at all;
the in-process designer's `XamlEditOperations` copied each selected element as a XAML snippet and
pasted into the selection or its nearest accepting ancestor. Protocol **v27** adds WPF's optional
`design/copy-elements` (read-only: one snippet per element, an element whose ancestor is copied
travels inside it, never the root) and `design/paste-elements` (parse with DDP's `ParseSnippet`, walk
up from the target to a content collection that accepts every element - UI elements only into a
Panel - or an empty single content; one undo group; `CreatedElementIds`). Unlike in-process, a pasted
`x:Name` the document already uses is renamed (`ok` -> `ok1`, `label1` -> `label2`), since a
duplicate name breaks the document. The IDE owns the clipboard: the snippets go to the system
clipboard as text (so they also paste into a XAML editor) and are kept for a multi-element round trip;
other XAML text pastes as one snippet. Cut is copy then the existing delete (one undo step). The
surface binds `ApplicationCommands` Cut/Copy/Paste - focus-routed, as the Forms designer does, so the
XAML source pane keeps its own text clipboard - and its context menu gains the three items;
`od.wpf-designer.clipboard` runs those bound commands. Protocol **v30** adds Canvas-only `Paste Here`:
the context-menu design point is converted to Canvas-local coordinates, and the host anchors the pasted
bounds there while preserving multi-item Canvas offsets, uniquifying names and recording one undo group.
Ordinary Paste retains its target/ancestor fallback semantics. Protocol **v35** extends Paste Here
to a Grid through `design/paste-elements-into-cell`: the innermost Canvas or Grid under the context
point is the target, and over a Grid the host assigns every pasted element the cell whose measured
row/column contain the Grid-local point (row/column 0 resets the attached property; spans, margins
and alignment stay as copied; an outside point is refused, never clamped), in one undo group.
Stack/Dock/Wrap panels still offer only ordinary Paste, because a point does not define their order
or dock side. Host and IDE tests: `ChildHost_PastesIntoTheMeasuredGridCellUnderThePoint` and
`Clipboard_PasteHerePlacesIntoTheGridCellUnderTheContextPoint`.

**C4 Duplicate (2026-10-13).** WPF now offers Duplicate in the surface context menu and through
Ctrl+D. It copies the selected same-parent roots through the existing read-only host serializer and
pastes them into that collection parent in one host undo group, so it does not touch the system
clipboard or ever duplicate a container into itself. Protocol **v28** adds the WPF-host-authoritative
`DesignerElementNode.HasContentCollection` fact: full single-content parents (for example `Window`,
`Border` and `Viewbox`) are deliberately unavailable rather than inferred from a type-name/layout
heuristic, because ordinary clipboard Paste may walk upward from them while Duplicate must never
change the selected roots' parent. Cross-parent and parent/child selections, and Duplicate during
inline text editing, are disabled; the created copies receive the host's ordinary unique names and
become the new selection.

**C4 no lost edits after a save (2026-10-12).** In-process edits were never refused; out of process a
WPF edit made just after a save or a text edit could be rejected as a stale base version and silently
dropped. The IDE pushes the new source with `session/update` at a new version, asynchronously, and the
canvas kept using its last state's version until that reply arrived; the WPF child dispatches requests
without ordering, so a mutation in that window could not simply be sent at the new version either.
`WpfSurfaceDesignerControl.RequireVersion` - now the base version of every canvas, context-menu and
Properties-pad mutation - waits up to 5 s for an in-flight update (its reply completes off the
dispatcher) and uses the version in that reply when the host accepted it; past the bound the edit goes
out at the known version and, at worst, is refused visibly as before. The same review found the first
edit after a load could not be undone: the surface showed (and accepted edits) before the undo
baseline was flushed, so that baseline is now taken before `Show`. The Outline toggle journey, which
hit the stale version once, no longer retries.

**C4 Outline drag and drop (2026-10-12).** The in-process WPF Outline moved elements by dragging
rows (`OutlineNodeBase.Insert`): into the target's content property, after a sibling in a collection
or as the single content. Protocol **v26** adds WPF's optional `design/move-into(elementIds, target,
after)`, one undo group that reports the moved element's new path. It is deliberately stricter than
in-process: a full single-content target is refused (in-process silently replaced its content), as
are moving the root, into itself or a descendant, a single content of the wrong type, and a
non-UIElement into a Panel. The shared `DocumentOutlineControl` gains an opt-in `AllowElementMoves`
with row drag and drop - the top/bottom quarter of a row inserts before/after it in its parent, the
middle drops into it after its last child, highlighting the target - raising `MoveRequested`;
`od.wpf-designer.outline-move` takes the same `RequestMove` path. Protocol **v29** adds atomic
`design/clone-into(elementId, target, after)` for Ctrl-drag copy: it keeps the source, uniqueifies
names, honors the exact target and insertion rail, selects the clone, and rejects self/descendant or
full single-content targets. `od.wpf-designer.outline-copy` takes the same `RequestCopy` path.
Ctrl-selecting Outline rows keeps the shared canvas selection in sync and a row drag moves the
selected outer roots through one `design/move-into` transaction; nested selected children travel
with their parent, while Ctrl-copy remains deliberately single-row. Moving a child now clears
authored Grid/Canvas/Dock attached layout properties
that are not meaningful under its new parent, in the same undo group, while preserving the new
parent's own layout property family.

**C4 Outline design-time flags (2026-10-12).** The in-process WPF Outline had an eye and a lock
toggle per row, writing `d:IsHidden` (DDP hides the element at design time only) and `d:IsLocked`
(the surface's hit test skips the element and its children). Protocol **v25** adds nullable
`DesignerElementNode.IsDesignTimeHidden/IsDesignTimeLocked` - null where a backend has no such flag,
so other designers' outlines are unchanged - and WPF's optional `design/set-design-time-flag`, which
sets the attribute or resets it on clear. The shared `DocumentOutlineControl` shows the two toggles
(VS 2026 HideMember and Lock/Unlock glyphs, faint while unset) only for nodes that carry the flags and
raises `DesignTimeFlagToggled`; `DesignerSnapshotHitTester` skips a locked subtree, so a click falls
through to what is behind it while the Outline can still select it. `od.wpf-designer.outline-toggle`
clicks the real row toggle.

**C2 brush editor (2026-10-12).** In-process WPF had DDP's BrushEditor (solid/linear/radial with
stops); the OOP host published any element-syntax brush - every gradient - as a read-only
`Reference`, so a gradient could be neither edited nor created. The editor is modelled on Visual
Studio/Blend's: brush-kind tabs (No brush, Solid, Gradient), a gradient slider whose stops are added
by clicking, moved by dragging and removed by dragging off, linear/radial, reverse and the selected
stop's offset, one color editor (saturation/value field, hue slider, R/G/B/A, hex, initial/current
chips) for the solid color or the selected stop, and an advanced section (opacity, start/end or
center/origin/radii, mapping mode, spread method). **Host slice:** protocol **v23** adds
`DesignerPropertyInfo.Brush` (`DesignerBrushInfo` with those settings and its stops) and optional
`design/set-brush`. The host describes a brush only when the editor can round-trip it - a transform
or non-default color interpolation keeps it a read-only reference - also for an attribute-text,
unset (its effective value) or `{x:Null}` brush, and writes only non-default settings (a solid as
attribute text, "No brush" as `{x:Null}`, a gradient as a property element) in one change group.
**IDE slice:** `BrushEditModel`/`BrushEditing`/`BrushEditorDialog` live in `Designer.Presentation`
beside the items editor; the WPF row (`WpfBrushEditor`) shows a swatch and a "…" button and commits
through `IBrushEditorHost`. `od.wpf-designer.properties-pad.edit-brush` drives the real button with
an edit script. **Resources tab:** protocol **v24** adds a `Resource` brush kind (a
`{StaticResource key}` reference, which the host now describes instead of leaving a read-only
reference) and `DesignerPropertyInfo.BrushResourceKeys`, the in-scope Brush resource keys (own,
ancestors', merged and application dictionaries - the converter-key walk, generalized); the dialog's
Resources tab lists them and `design/set-brush` accepts only one of them. **System brushes
(2026-10-13):** protocol **v38** adds the `System` brush kind, whose key is a `SystemColors.*BrushKey`
member. The Resources tab lists those after the document's keys (as `SystemColors.X`); the host
validates the member by reflection and writes `{DynamicResource {x:Static SystemColors.X}}`, which
follows theme changes, and describes such markup back as `System` rather than a read-only
reference. The dialog swatch shows the IDE's own system color (a clone: SystemColors brushes are
frozen). This needed the WpfDesigner XamlDom printer to write `DynamicResource`'s key and
`x:Static`'s member positionally, as `StaticResource` already was. **Eyedropper (2026-10-14):** the
dialog's "Pick from design" toggle shows the designer's last rendered frame (`DesignSurface.CurrentFrame`,
handed over through the optional `IDesignFrameSource` the WPF Properties-pad adapter implements) and a
click sets the selected color from that pixel (`BrushEyedropper.Sample`, unpremultiplying Pbgra32). It
samples the design rather than the screen, so it needs no screen-capture permission and picks exactly
what is being designed; it is hidden when there is no frame or no color to edit. **Image brushes
(2026-10-14):** protocol **v39** adds the `Image` brush kind (`DesignerBrushInfo.ImageSource` and
`Stretch`). The host describes an `ImageBrush` whose ImageSource is authored attribute text and which
sets nothing beyond Stretch and Opacity (TileMode, Viewport/Viewbox, alignment or a transform keep it
a read-only reference), and writes one with the URI as authored text (as Image.Source is), only
non-default Stretch and Opacity. The dialog's Image tab offers the project's images through the same
`IImageSourceCandidates` the Image.Source picker uses, or any typed URI, plus Stretch. The color
editor also shows the color as HSB (hue 0-360, saturation and brightness 0-100%) beside R/G/B/A, and
accepts typed HSB values (`TryParseHsb`). **Color resources (2026-10-14):** protocol **v40** adds
`DesignerPropertyInfo.ColorResourceKeys` (the in-scope `Color` resources, from the same scope walk as
the Brush keys, cached separately) and the `ColorResource` brush kind: a
`<SolidColorBrush Color="{StaticResource key}"/>` element, described back (with optional attribute-text
Opacity; a transform keeps it a reference) and written by the host only for a key in scope. The
Resources tab lists them as `Color/<key>` between the brush and system entries. **Tile brushes (2026-10-15).** Protocol **v48** adds the Image brush's tile settings to `DesignerBrushInfo` (`TileMode`, `AlignmentX/Y`, `Viewport`/`ViewportUnits`, `Viewbox`/`ViewboxUnits`, each empty for its default): an `ImageBrush` that sets them as attribute text is now described and edited instead of staying a read-only reference (only a transform, or a setting written as a property element or markup extension, still does). The host rejects an undefined enum member or a Viewport/Viewbox that is not `x,y,width,height` with a non-negative size, with the source untouched. A `DrawingBrush` or `VisualBrush` is described as the new `Drawing`/`Visual` kinds, whose content (a Drawing or Visual) the editor never touches: `design/set-brush` with one of those kinds rewrites only Stretch, Opacity and the tile settings **in place** on the existing brush (a default resets the property), and refuses when the property does not hold that kind of brush. The dialog's Image tab gains tile mode, alignment, viewport/viewbox with their units and, for a drawing or visual brush, becomes a "Drawing"/"Visual" tab without the image-source row; the `tile:<Setting>:<value>` script step drives it. Not yet: editing the Drawing/Visual content (brush transforms are covered below).

**Transform editor (2026-10-15).** The first *nested object* editor beyond Binding and Brush: `RenderTransform` and `LayoutTransform` used to be read-only `Reference`s (or `Unsupported` when unset). Protocol **v49** adds `DesignerPropertyInfo.Transform`, an ordered list of `DesignerTransformOp` (`Rotate`, `Scale`, `Skew`, `Translate` with their numeric fields; none = unset), and optional `design/set-transform`. The host describes a transform only when the editor can round-trip it: a single simple transform or a flat `TransformGroup` of them, every set value plain attribute text (a binding, a `MatrixTransform`, a nested group or an unknown child keeps it a read-only reference). The write replaces the property in one change group - no ops clears it, one op is that transform element, several are a `TransformGroup` in order - setting only values that differ from the defaults, and is refused (source untouched) for a non-`Transform` property, an unknown type, a non-finite number, or a property currently holding something the editor cannot describe (it would be lost). The transform is built through the design model (`RegisterComponentForDesigner` + `Properties[...]`): assigning properties on a CLR object and handing that to `SetValue` serialized an empty element. **IDE slice:** `TransformEditModel`/`TransformEditing`/`TransformEditorDialog` in `Designer.Presentation` (a list with add/remove/reorder - the order is the order they apply in - and the selected operation's fields), the WPF row `WpfTransformEditor` (text plus a "..." button) committing through `ITransformEditorHost`, and `od.wpf-designer.properties-pad.edit-transform` driving the real button with an edit script. A brush's own `Transform`/`RelativeTransform` still keeps the brush read-only; this dialog is the base for that tool.

**Resource references (2026-10-15).** A property that points at a resource - `Style="{StaticResource Primary}"`, `{DynamicResource key}` on any non-Brush property - used to be a read-only `Reference`. Protocol **v50** adds the `ResourceReference` editor kind with `DesignerPropertyInfo.ResourceReferenceKind` (`Static`/`Dynamic`, empty when unset) and `ResourceReferenceKeys` (the string keys of the resources in the element's scope - own, ancestors', merged and application dictionaries - whose value fits the property's type, so a Style row never offers a brush), and optional `design/set-resource-reference(elementId, propertyName, kind, key)`. An UNSET property is offered the picker only for the types a resource is normally for (Style, any template, ContextMenu); a property that already holds a reference gets it whatever its type; Brush properties keep their own editor. The write is refused (source untouched) for a Brush or unknown property, an unknown kind, a key that is not an in-scope resource of a matching type, and a property that holds an inline value (a Style element), which would be lost; an empty kind clears the reference in one change group. **IDE slice:** `ResourceReferenceEntries` (pure text mapping: `(none)`, then every key as its `{StaticResource key}` and `{DynamicResource key}` form, and the inverse parse) in `Designer.Presentation`, the WPF row `WpfResourceReferenceEditor` (a drop-down committing through the adapter, restoring the shown value if the host refuses), and `od.wpf-designer.properties-pad.pick-resource` driving the real drop-down. Live verification found that `<x:Double>`/`<x:String>` resources were missing from the picker: WpfDesign's XamlDom skipped every child element in the XAML namespace and could not resolve the XAML language primitives, so they never reached the design-time ResourceDictionary. The XamlDom now loads them (only x:Code/x:XData-style directives are skipped).

**Brush transforms (2026-10-15).** The Transform editor's operation list is reused for a brush's own `Transform` and `RelativeTransform`. Protocol **v52** adds both as `DesignerBrushInfo.Transform`/`RelativeTransform` (`DesignerTransformOp` lists, empty = unset) for every brush kind with pixels of its own - solid, gradients, image, colour-resource, drawing and visual; a brush that is no brush, a resource or a system brush has none. The host now describes a brush whose transforms are simple (the same lossless rules as `RenderTransform`: no Matrix, binding, named or non-finite transform), where it used to keep any transformed brush a read-only reference, and `design/set-brush` writes them through the design model in the same change group: a solid brush with a transform is written as a `SolidColorBrush` element (an attribute cannot hold one), an empty list clears a transform, and a transform on a null/resource/system brush is refused with the source untouched. A Drawing/Visual brush's in-place edit rewrites the transforms with its tile settings. **IDE slice:** `BrushEditModel` carries both lists (copied, never shared), the dialog gains "Transform..." and "Relative transform..." buttons opening the Transform editor dialog with a one-line summary, and the script step `transform:<Transform|RelativeTransform>:<steps separated by '|'>` drives the same steps. Not yet: dragging a brush's rotation, scale or skew on the canvas (the gradient handles move geometry only).

**Composite Binding children (2026-10-16).** A direct child of a `MultiBinding` or `PriorityBinding`
used to be a read-only `Reference` value, so changing a child's `Path` meant rewriting brace text.
Protocol **v53** adds `DesignerPropertyInfo.BindingChildIndex` and makes `design/set-binding-path`
indexed: the host addresses one direct child and mutates it through the design model, so the existing
`Binding` objects survive and a flush writes markup rather than a string. **v54** adds
`design/set-binding-items` for a property whose value is a proven direct `Binding` collection, so a
composite can gain or lose children. **v55–v62** extend the same indexed route to the rest of the
safe row set - mode, `UpdateSourceTrigger`, `ElementName`, converter, text options, validation option
and delay, `RelativeSource` and a `{StaticResource}` `Source` - each advertised as its own editor kind
(`BindingChildMode`, `BindingChildUpdateSourceTrigger`, `BindingChildElementName`,
`BindingChildConverter`, `BindingChildTextOption`, `BindingChildValidationOption`, `BindingChildDelay`,
`BindingChildRelativeSource`, `BindingChildSource`, alongside v53's `BindingChildPath`). The rules
that keep it honest: only direct children are addressable, `ElementName` is offered only while the
child has neither an explicit `Source` nor a `RelativeSource` (choosing `RelativeSource` removes that
row), and every other nested design-model value stays a read-only `Reference`. `MultiBinding` itself
exposes its own mode and `UpdateSourceTrigger` through the same direct row/RPC route;
`PriorityBinding` deliberately does not, because WPF defines no such container properties.
`WpfSurfaceHostRpcTests` walks one composite through mode, `UpdateSourceTrigger`, `ElementName`,
`RelativeSource`, `Source` and converter.

**Rich TextBlock inline runs (2026-10-18).** Protocol **v63** adds the lossless inline-run snapshot and
`design/set-rich-text`. A `TextBlock` whose content is expressible as runs advertises
`EditorKind = "RichText"`; the row carries `DesignerPropertyInfo.RichTextRuns`, each run with its text,
bold/italic/underline/strikethrough, `#AARRGGBB` foreground (empty = inherited), font family and size
(`NaN` = inherited). A committed edit opens one change group, rebuilds a `FlowDocument` paragraph from
the runs and applies it through the in-process `FormatedTextEditor`, so the Properties pad and the
out-of-process host share one conversion. A single run stays an `Inlines` round trip on purpose (the
host appends an empty second run): the reusable in-process helper collapses one run into
`TextBlock.Text` plus element formatting, and inherited element formatting is outside the portable
DTO. This is the `RichText` editor kind, not an in-place canvas editor; `DesignSurface.BeginTextEdit`
is still plain text.

**Toolbox assemblies are not project references (2026-10-18).** Protocol **v64** separates the
assemblies the WinForms custom-toolbox catalogue selected from the project's own references:
`DesignerDocumentSnapshot.ToolboxAssemblyPaths` carries the chosen DLLs and their dependency probes,
so the collectible Forms child can resolve a custom control's type without the IDE treating the DLL
as part of the project's reference graph. Only the child loads them.

**Edit Rows and Columns as one atomic edit (2026-10-18).** Protocol **v65** adds the WinForms host's
`design/get-table-layout-tracks` and `design/apply-table-layout-tracks`: one request reads both
source-proved style lists, and one request writes them, so the dialog edits rows and columns as a
single host transaction instead of two. The host applies only styles it can prove against the authored
lists and refuses a tampered payload with the source untouched; focused host tests cover both axes
and the refusal. The context menu offers it as the single "Edit Rows and Columns" entry beside the
per-track Insert/Remove/Size commands of v32-v37.

**On-canvas gradient handles (2026-10-15).** The shared canvas draws a selected element's linear or radial gradient over it (`DesignSurface.SetBrushHandles`): a linear gradient's Start and End with its stops marked along the line, a radial one's Center, Origin and the RadiusX/RadiusY handles on a dashed ellipse. `BrushHandleLayout` (pure, in `Designer.Presentation`) owns the geometry both ways - fractions of the element's bounds for `RelativeToBoundingBox`, element-local units for `Absolute`, values rounded to three decimals, a radius never negative - so overlay and tests agree. Dragging a dot previews the moved gradient and, on release past the drag threshold, `DesignSurfaceController` raises `BrushHandleEditCommitted` with the whole new brush; the WPF control writes it through the same `design/set-brush` the Properties pad uses (one undoable change). The controller picks the first of Fill, Background, Foreground, Stroke, BorderBrush that holds an editable gradient (else any). Escape or losing capture cancels a drag, and the wheel is ignored during one, as for an inset drag. `od.wpf-designer.brush-handles` reports the dots' screen centers for pointer-driven tests. `DesignerEditorJourneyTests.WpfDesigner_TransformResourceBrushAndHandleEditsRoundTrip` now requires empty diagnostics and a fully visible handle, injects one native drag transaction, and requires the main window to record mouse-down before accepting an XAML change. It passed on macOS on 2026-10-16 after unlocking the desktop; the earlier zero-event result was a locked-session/security-input delivery failure, not a designer failure.

**C4 WinForms Toolbox components (2026-10-12).** The WinForms Toolbox catalog lists Timer, ToolTip,
ImageList, ErrorProvider, BackgroundWorker and the other non-visual components, but the child's
`design/add-element` resolved only `Control` types, so dropping any of them failed with
"Unsupported WinForms control type". A creatable non-Control `IComponent` marked
`[DesignTimeVisible(true)]` - the tray classifier's own rule, which keeps out ToolStripItem,
ColumnHeader and DataGridViewColumn, components that exist only inside their owner - now joins the
component tray as the in-process drop did: it is created in one designer transaction, and the source gains its
field and creation statement - into `components` when the type has an `(IContainer)` constructor,
declaring the field and initializing `components` first when the form has none (C# and VB). The
loader already read such tray components back. Project components (non-Control types in the
project's own assemblies) can now be added the same way, and `FormsProjectToolbox` lists them
(public concrete `Component`/`IComponent` types with a default constructor). The metadata walk reads
`[ToolboxItem]` and `[DesignTimeVisible]` as inherited attributes, nearest declaration first, as
TypeDescriptor does: a project subclass of a `[DesignTimeVisible(false)]` component (or of
`ToolStripItem`) or of a `[ToolboxItem(false)]` control stays out of the Toolbox unless it
re-declares the attribute.

**C5 WinForms project controls in the Toolbox (2026-10-12).** The in-process designer's
`CustomComponentsSideTab` listed the project's own components; the OOP Toolbox offered only the
fixed WinForms catalog, although the Forms child could already resolve a project control by name.
`FormsProjectToolbox` now adds, one category per assembly, the public concrete `Control` types with
a public parameterless constructor from the project output and its copy-local references (the same
assemblies the snapshot passes the child), skipping `[ToolboxItem(false)]` and `Form` subclasses.
Framework and runtime copy-local assemblies (`System.*`, `Microsoft.*`, LibreWinForms/LibreWPF...)
are ignored, as the in-process tab ignored the GAC, so the catalog is not repeated; an assembly is
rescanned only when its timestamp changes. This decision is `WinFormsProjectControlFinder`, in
FormsDesigner.Remote so host tests cover it; `FormsProjectToolbox` only builds the items.
Discovery is metadata-only: the WPF PE-metadata walker moved to `Designer.Remote` as
`ToolboxMetadataDiscovery` with a base-type parameter, constructor and `ToolboxItem(false)` flags,
so the IDE never loads a project assembly. Each item is a `ToolboxItem` carrying only `TypeName`;
the drop and click paths already used nothing else. Items are added when a form is opened; the
shared Toolbox has no removal, so a rebuilt assembly contributes only new controls.

**C2 image-source picker (2026-10-14).** As Visual Studio's Image.Source drop-down, an unset or
attribute-text WPF `ImageSource` row (Image.Source, Window.Icon...) gets EditorKind `ImageSource`, and
the IDE renders an editable drop-down of the project's image files (any build action, including
SDK globs) as URIs relative to the designed XAML's folder (`ProjectImagePaths`), read when the row is
shown. A binding or other markup keeps its own editor. Writing exposed a host defect: `set-property`
converted the text with `ImageSourceConverter` without the document's base URI, so a relative image
could not be decoded and the edit was refused (and a converted image would have serialized as an
absolute URI). The host now hands DDP the authored text for an `ImageSource`, which writes it
verbatim and parses the live value with the document context. `od.wpf-designer.properties-pad.pick-image`
drives the real row; `PropertiesPad_ImageSourcePickerOffersProjectImages` saves
`Source="OdPickerImages/dot.png"`. No protocol change: EditorKind is an open string.

**C2 attached layout properties (2026-10-12).** As in the in-process Properties pad, a WPF element
now shows the attached layout properties its parent panel defines - `Grid.Row/Column/RowSpan/
ColumnSpan`, `Canvas.Left/Top/Right/Bottom` or `DockPanel.Dock` - in a Layout category, named as
XAML spells them. They edit and reset through the ordinary `design/set-property` and
`design/reset-property`, which now both resolve that `Owner.Member` form; the Properties-pad adapter
already carried dotted names through Xceed's binding-safe row names. No protocol change.

**C2 quick property commands (2026-10-12).** The in-process `QuickOperationMenuExtension` (the
small per-element menu) offered Horizontal/Vertical Alignment, StackPanel Orientation and DockPanel
Dock as one-click property edits. These are now WPF context-menu submenus for a single selection,
built on the existing `design/set-property`: the snapshot's current value is disabled, Orientation
needs a StackPanel and Dock a DockPanel parent. `design/set-property` now accepts a
`System.Windows.Controls` attached property by its XAML name (`DockPanel.Dock`), and an unknown
property name is a rejection rather than an RPC exception. Its "Edit Items" entry is the collection
editor above; "Edit Rows/Columns" (DDP's `FlatCollectionEditor`) remain covered by the rail's split,
resize and unit commands. The in-place editor's "font commit" was reviewed and is not a gap: it
writes back the RichTextBox's own font, which is copied from the TextBlock and never changed by the
plain-text editor. `ChooseClassServiceBase` has no caller in DDP, so there is nothing to port.

**C3 Grid track units (2026-10-12).** The in-process Grid rail's `GridUnitSelector` (Fixed/Star/Auto
for the hovered row or column) is now a pair of WPF context-menu submenus, Grid Row and Grid Column,
acting on the selected Grid's track under the right-click point. Protocol **v22** adds the authored
`Unit`/`Value` to `DesignerGridTrackInfo`, so the canvas disables the track's current unit from the
snapshot alone, and the optional `design/set-grid-track-unit` mutation. The host keeps the numeric
part as the in-process designer does, but leaving Auto (whose value is a meaningless 1) takes the
measured size for Fixed and `1*` for Star rather than writing a 1-pixel track. `DesignSurface`

records the context menu's design point (null when opened from the keyboard);
`od.wpf-designer.context-menu-point` sets it relative to the selection for tests. WinUI still reads
its tracks from source and leaves `Unit` null.

**WinUI Grid track units (2026-10-13).** The Uno surface now offers the same Grid Row/Column →
Fixed/Star/Auto context commands. A new optional runtime capability, `IWinUIXamlContextMenu`, lets the
shell replace the shared surface's commands and enablement (null keeps the surface default) and read
its context-menu design point; the Uno host implements it, while ProGPU keeps the default menu. The
track under the point is found with the same boundaries the visible dividers use (measured
`GridTracks` when published), and its unit is read from the authored definition, so the current
unit is disabled. The edit is a WinUI source edit: Star writes `*`, Auto `Auto`, and Fixed the
track's current visible size, so switching to Fixed never jumps the layout (unlike WPF's host,
which keeps the numeric part as the in-process designer did). An implicit single track (no
definition element) offers nothing. `WinUIDesigner_GridUnitCommandsEditTheTrackUnderThePointer`
covers enablement and both edits on macOS/Uno.

**WinUI Cut and Duplicate (2026-10-14).** The Uno surface menu now has Cut and Duplicate beside
Copy/Paste, as the WPF, WinForms, GTK and MewUI designers do; both are WinUI source edits.
Duplicate pastes a copy right after the original without touching the clipboard. This exposed a
paste defect: `WinUIXamlDocumentEditor.Paste` renamed only the pasted root, so copying a panel with
named children produced duplicate `x:Name`s and the page failed to load. Every named descendant
that collides is now renamed (`CardTitle` -> `CardTitle1`). `WinUIXamlPasteTests` and
`WinUIDesigner_DuplicateAndCutKeepNamesUnique` cover it. ProGPU now implements `IWinUIXamlContextMenu` too, so its menu gains
the same Cut/Duplicate (and Copy/Paste/Delete/z-order/wrap) list; the Grid unit commands require
`HasMeasuredGridTracks` (a runtime with measured tracks, i.e. Uno) and stay disabled on ProGPU,
whose source-only approximation is not evidence for a unit edit. ProGPU's integration journeys skip
on macOS, so its menu is verified by build only there; run `ProGpuWinUIDesignerTests` where they run. The
Outline pad's context menus (named and unnamed rows) offer the same Cut and Duplicate; an unnamed
duplicate receives a generated x:Name so it can be selected.

**WinUI Unwrap (2026-10-14).** The WinUI canvas and both Outline menus add **Unwrap** beside Wrap in
Grid/StackPanel. `WinUIXamlDocumentEditor.Unwrap` replaces a non-root Grid, StackPanel, Canvas,
RelativePanel or Border with its child elements in one undo step: the container's own attached
placement (`Grid.Row`, `Canvas.Left`, ...) moves to each child that does not set it, the children's
placement inside the removed container (`Grid.*` for a Grid) and its property elements (row/column
definitions) are dropped. It is refused for an empty container, or when several children would land in
a non-panel parent's single content slot. Unlike WPF's unwrap it keeps no measured offset (there is no
host mutation; the edit is source-only, like Wrap). The same menus add **Bring Forward** and **Send
Backward** beside Bring to Front/Send to Back: `MoveOneStep` swaps the element with its neighbouring
child element (property elements such as `Grid.RowDefinitions` are skipped), one undo step, inert at
either end and for the root. **Edit Style → Create Empty** (canvas submenu; "Create Empty Style" in the
Outline menus) is the source-only counterpart of WPF's v41 command: `CreateEmptyStyle` adds
`<Style x:Key="ButtonStyle1" TargetType="Button"/>` to the root's `<Page.Resources>` (created first
when absent, or into its `ResourceDictionary`), spells TargetType like the element's tag (`local:Card`)
and sets `Style="{StaticResource …}"`, in one undo step; refused for the root and an element that
already sets a Style. Covered by `WinUIXamlArrangeTests`. Edit Template is not offered: a source-only
editor cannot tell a Control from a Panel without the runtime type.

**C3 WinForms TableLayout boundary (2026-10-13).** The first safe host slice is now landed:
`TableLayoutPanel` tree nodes publish the live child’s measured `GetRowHeights`/`GetColumnWidths`
and cumulative offsets. They deliberately leave authored unit/value empty: WinForms creates default
`Absolute` styles at runtime even where Designer.cs has no style declaration, so live style data is
not proof of a safe source write. Forms still remains out of the shared Grid-guide affordance because
its client projection does not yet carry host-tree `GridTracks` into `CanvasSnapshot`; more
importantly, a divider is not a control Bounds mutation. The next slice must add an explicit
host-owned track mutation which proves and rewrites the matching designer source style collection in
one transaction. Do not show draggable rails until both halves exist:
the current canvas emits a commit on release, and a visual-only rail would falsely imply a saved
layout edit. This is separate from WinForms' existing pixel-grid/snap preference support. *(Both halves landed in the
following notes, protocol v32 and v33; see 9.0.)*

**C3 WinForms TableLayout style mutation (2026-10-13).** The host half now exists. Protocol **v32**
adds the Forms host's optional `design/set-table-layout-track(elementId, isRow, index, sizeType,
value)`. It is accepted only when every C# `InitializeComponent` statement that mentions the
table's `RowStyles`/`ColumnStyles` is a plain `Add(new RowStyle/ColumnStyle(...))` and their count
equals the live style count, so the requested index provably names one authored statement; a
`RemoveAt`/`Clear`/indexer, an initializer, or runtime-only default styles are rejected without
touching source or live state. The proven statement is rewritten in place (`AutoSize` without a
value; `Absolute`/`Percent` with a finite non-negative float), then the live style changes in one
designer transaction. (VB was initially rejected; see the client-half note.) Host tests cover the edit, re-measured tracks,
flushed source and each rejection.

**Client half (2026-10-13).** Selecting a single, unlocked TableLayoutPanel now shows the shared
canvas's blue divider guides from the host tree's measured `GridTracks`, placed at the component's
surface bounds; any other selection clears them. Releasing a divider sends protocol **v33**'s
`design/resize-table-layout-track(elementId, isRow, index, size)`, one designer undo step. As in
the in-process TableLayoutPanel designer, two neighbouring `Percent` tracks keep their summed
percentage and are redistributed in proportion to the dragged measured sizes (rounded to 0.01);
otherwise the track before the divider becomes `Absolute` at the dragged size. Both styles share
one proof, source rewrite and transaction with `design/set-table-layout-track`; a refused edit (unprovable style list) shows the host's error and the guides return to
the measured layout. Forms opts out of the shared Ctrl insertion rails (`GridTrackSplitEnabled`),
because it has no split mutation and Ctrl-click must stay a multi-selection gesture.
`od.forms-designer.table-layout-guides` reports the shown guides and
`od.forms-designer.table-layout-divider` releases a divider through the same commit path; the
LibreWinForms journey `WinFormsDesigner_TableLayoutDividerWritesTheAuthoredColumnStyle` proves the
guides, the re-measured divider, the saved `ColumnStyle` and undo; a host test locks the Percent
redistribution and the Absolute fallback. VB designer source is now proven and rewritten the
same way (`Me.<id>.ColumnStyles.Add(New ColumnStyle(...))`, untouched statements keep their `50.0!`
literals); `ChildHost_ResizesVisualBasicTableLayoutStylesInPlace` covers the Percent and Absolute
paths and a `Clear()` rejection.

**Track add/remove, host slice (2026-10-13).** Protocol **v34** adds
`design/add-table-layout-track(elementId, isRow)` and `design/remove-table-layout-track(elementId,
isRow)`, for C# and VB. Both require the style-list proof plus exactly one integer-literal
`RowCount`/`ColumnCount` assignment equal to the live count, with one style per track. Add appends a
track copying the last style's SizeType and length, after the last style statement; remove deletes
the last track only while two or more exist and no child's cell or span reaches it, so no control is
moved or deleted. The Microsoft TableLayoutPanelDesigner's own Add/Remove Row/Column verbs change
only the live table (verb sync rewrites added/removed components, not Count/styles), so the IDE must
not expose them as source edits. **Menu slice:** right-clicking a TableLayoutPanel now offers Add
Column, Add Row, Remove Last Column and Remove Last Row, each one undoable source edit through those
RPCs (a refusal shows the host's reason); the designer's same-named live-only verbs, and "Edit Rows
and Columns...", are dropped for TableLayoutPanel owners. `od.forms-designer.context-menu-entry`
invokes a built entry by label; the LibreWinForms TableLayout journey adds a row from the menu,
saves `RowCount = 2` with a second style, and undoes it. Not yet: insertion before an arbitrary
track, removing an occupied track, and a rows/columns dialog. *(Superseded below the same day: insertion before and removal of a
pointer-chosen track, and Size Type, landed; see 9.0. Only the single dialog remains.)*

**TableLayout loader fix (2026-10-13).** The snapshot loader called only one-argument `Add`, so a
child authored as `table.Controls.Add(child, column, row)` auto-flowed into the next free cell at
design time, and `SetColumn/SetRow/SetCellPosition/SetColumnSpan/SetRowSpan` were ignored: a
designed TableLayoutPanel could show its controls in the wrong cells and spans. The C# and VB loaders
now apply that overload and those calls; `ChildHost_LoadsTableLayoutCellPositionsAndSpans` fails
without the fix.

**Middle-track insert/remove, host slice (2026-10-13).** Protocol **v36** adds
`design/insert-table-layout-track(elementId, isRow, index)` and
`design/remove-table-layout-track-at(elementId, isRow, index)`, for C# and VB. Insert copies track
`index`'s style before it; children starting at or after it move one cell on, and a child spanning
across it grows by one, as the in-process designer's Insert did. Remove is refused while any child's
cell or span covers the track; children after it move one cell back. Besides the track-list proof,
the host proves every child's placement: each live child has exactly one `Controls.Add(child,
column, row)` with integer literals, at most one literal `SetColumnSpan`/`SetRowSpan`, the literals
equal the live cell and span, and no other placement statement (`SetColumn`, `SetRow`,
`SetCellPosition`, an unpositioned `Add`, `AddRange`) mentions the table. Only those literals, the
Count literal and one style statement are rewritten, in one designer transaction. **IDE slice:**
the Forms surface now records the right-click design point (`ContextMenuDesignPoint`), and a
TableLayoutPanel's menu adds Insert Column Before / Remove This Column and Insert Row Before /
Remove This Row for the measured track under it (absent when the menu was not opened over the
table); a refusal shows the host's reason. `od.forms-designer.context-menu-point` sets the point
relative to a component for automation, and the LibreWinForms TableLayout journey inserts and then
removes a column at a pointer-chosen position.

**TableLayout SizeType (2026-10-13).** Protocol **v37** adds
`design/set-table-layout-track-unit(elementId, isRow, index, sizeType)`, the "Edit Rows and Columns"
dialog's Size Type for one track, on the same authored-style proof. The host chooses the length:
Absolute takes the measured size (no layout jump), Percent the average of the other Percent tracks
(100 when none) so it joins them as an equal share, AutoSize none; the current SizeType is refused
rather than recorded as an empty edit. The pointer menu adds Column Size / Row Size → Absolute,
Percent, AutoSize; the journey turns a 120px Percent column into `Absolute, 120F`.

**TableLayout "Edit Rows and Columns" (2026-10-18).** Protocol **v65** adds
`design/get-table-layout-tracks(elementId)` and
`design/apply-table-layout-tracks(elementId, rows, columns)`. The one modal editor keeps copies of
both authored style lists, lets the user edit Rows or Columns, commits the current item before a
selection or axis change, and sends both lists only when OK is chosen. The host proves every style
source first, validates the complete lists, prepares both source rewrites, and then changes both
live axes inside one designer transaction; rejection cannot partially update either source or live styles. The TableLayout menu
offers the dialog while preserving the existing per-track commands.

**C4 event handler generation (2026-10-12).** Double-clicking a WPF event in the Properties pad now
matches the in-process designer (`AbstractEventHandlerService`): the XAML attribute is bound through
`design/set-event` if the event is unhandled, then the IDE creates the method in `<file>.xaml.cs`
(the `x:Class` class, else the file's first class) and opens it; a bound event opens its existing
method, and an existing method is never duplicated. The isolated host still never touches project
code: generation is IDE-side Roslyn (`WpfCodeBehindHandlers`), formats only the inserted member,
edits the open editor's buffer when the file is open (its own undo stack) and otherwise rewrites the
file preserving its UTF-8 BOM. The argument type comes from the host's delegate type
(`EventHandlerSignature`: `XxxEventHandler` takes `XxxEventArgs`, `EventHandler<T>` takes `T`).
This supersedes the earlier "attribute only, generation deferred" decision.

**One undo step across the XAML and the generated handler (2026-10-19).** The XAML edit and the
method used to be on separate stacks and, in the common case of a closed code-behind (written
straight to disk), the method was on no stack at all, so undoing the binding left an orphan method
for good. The designer's own whole-document undo stack now holds entries of `{ xaml text, optional
GeneratedHandler }`. `WpfCodeBehindHandlers.EnsureAndNavigate` returns the `GeneratedHandler` only when
it created the method, and `WpfViewContent` attaches it to the undo entry that very double-click
pushed (`WpfEventBinding.XamlChanged` says whether it pushed one; a binding that was already in the
XAML pushed nothing). Designer **Undo** restores the XAML and takes the method back: byte-exact while
the file is untouched since generation, otherwise by removing the method only if it is still empty
(no statement and no comment, C# and VB). A handler the user has started writing is never deleted: the
binding goes and an unreferenced method remains. **Redo** restores the XAML and adds the method back
(never duplicated). The edit goes to the open editor's buffer when the file is open, else to disk.
Not covered, deliberately: Ctrl+Z in the code editor still reverts only that text and leaves the XAML
attribute; joining it would mean driving the designer from the code document's own undo stack.
This also needed `WpfViewContent.LoadInternal` to treat the text the designer itself last produced as
"nothing changed": leaving for the code-behind and returning used to reload the whole document and
discard the undo history, so there was nothing left to undo. Covered by
`WpfStripEditingTests.PropertiesPad_BindEvent_UndoAndRedoCoverTheXamlAndTheGeneratedHandler` and
`WpfCodeBehindHandlersTests`.

**C2 collection editor, slice 1 (2026-10-12).** Section 5 item 11 starts with the narrowest
useful collection: the plain items of a WPF ListBox, ComboBox or ListView. Protocol **v20** adds
`DesignerPropertyInfo.CollectionItems` and the optional `design/set-items`. The host publishes a
read-only `Items` row (EditorKind `ItemsCollection`, Kind `Collection`) only when there is no
`ItemsSource` and every item is the control's own container (`ListBoxItem`/`ComboBoxItem`/
`ListViewItem`) holding plain text or nothing; anything else stays non-editable. `design/set-items`
takes the whole edited list, each entry naming its previous index (or -1 for a new container), so
moved items keep their `x:Name` and other attributes, omitted items are removed, and the change is
one undo group. **Slice 2:** the WPF Properties-pad descriptor attaches an Xceed `ITypeEditor` to an
`ItemsCollection` row (the WinForms `ResourceImage` pattern): the row shows the item count and a
"…" button opening an IDE dialog (add, remove, move up/down, rename) over the framework-neutral
`CollectionItemsEditModel`, which tracks each entry's original index and commits only a changed
list, as one undoable `design/set-items`. `od.wpf-designer.properties-pad.edit-items` clicks the real
button and applies an edit script to the same model in place of the modal window. The editor reaches its
host through the row's own `PropertyItem.Instance` rather than a visual-tree walk to the grid, which
failed when the row was not realized. **Slice 3:** the same row and
dialog edit a TabControl's page headers: each editable control maps to its item container and text
property (`Content` for list items, `Header` for `TabItem`), so moving a page keeps its body content
and only header text changes; a page whose header is an element rather than text keeps the
control non-editable. Edit Style (the
remaining in-process context command) is deferred: it would serialize the child runtime's default
theme style, which under LibreWPF is not the Microsoft theme the project ships with.

**C4 context menu (2026-10-12).** The WPF design surface's context menu now carries the in-process
ArrangeItems and RightClick menus: an Align submenu (left/center/right/top/middle/bottom to the
primary selection, enabled for two or more selected elements, reusing the existing atomic bounds
batch) and an Order submenu (Bring to Front, Bring Forward, Send Backward, Send to Back, enabled for
one element). Protocol **v18** adds the optional host-owned `design/set-z-order`, which reorders the
parent's collection and returns `MovedElementId`, because WPF ids are tree paths and the moved
element must stay selected under its new id. The shared `SetContextCommands` gained `Group/Item`
submenus and an optional per-command enablement callback; `od.wpf-designer.context-commands` and
`od.wpf-designer.context-command` exercise the popup menu semantically. Wrap/unwrap (Canvas, Grid,
Viewbox) and Edit Style were then the remaining in-process context commands.

**C4 wrap/unwrap (2026-10-12).** Protocol **v19** adds the optional host mutations
`design/wrap-elements` (siblings into a new Canvas, Grid or one-child Viewbox, keeping their rendered
placement; the new container is returned as `CreatedElementId` and selected) and
`design/unwrap-element` (a Grid or Canvas, keeping its children in place), each one undo group. They
call DDP's `ModelTools` like the in-process Wrap/Unwrap menus, with two corrections: wrapping uses
`doInsert: false` and inserts the container itself, because `ModelTools`' final
`Selection.SetSelectedComponents` raises in-process selection adorners that need a DesignPanel the
headless host lacks; and `UnwrapItemsFromContainer` measured the container in its own placement
(always 0,0), so unwrapped children lost the container's offset, also in the in-process designer.
The WpfDesigner submodule fix measures the container in its parent's placement and adds the offset
to Grid margins (right/bottom-anchored children keep DDP's existing approximation). Edit Style is
the remaining in-process context command.

**Edit Style → Create Empty (2026-10-14).** Protocol **v41** adds `design/create-empty-style`: for a
single non-root element with no `Style` set, it adds `<Style x:Key="{Type}StyleN" TargetType="{tag}"/>`
to the root's `Resources` and sets `Style="{StaticResource …}"` in one undo group. The key is set after
the Style is inserted so the `x:` prefix resolves, and `TargetType` is written as the element's tag text
(a `Type` value serializes as `<RuntimeType/>`). Edit a Copy stays deferred for the theme reason above.
Protocol **v42** adds `design/create-empty-template`, the same operation for a `Control`'s `Template`
(`<ControlTemplate x:Key="ButtonTemplate1" TargetType="Button"/>`, refused for non-Controls); both share
one host helper and the menu offers Edit Style/Create Empty and Edit Template/Create Empty.
Protocol **v44** adds `design/create-based-on-style` (**Edit Style → Create Based On Current**): for an
element whose Style is `{StaticResource K}`, it adds `<Style x:Key="ButtonStyle1" TargetType="Button"
BasedOn="{StaticResource K}"/>` and repoints the element, one undo group. This is the safe part of Edit
a Copy: the project-authored style is inherited rather than copied, so nothing comes from the child
runtime's theme. Protocol **v45** adds `design/copy-theme-style` (**Edit Style → Edit a Copy (Project
Theme)**): with a project design theme selected (`design/theme`, embedded `themes/<name>.xaml`), it
copies that theme's implicit Style for the element's type (no x:Key; `TargetType="T"` or `{x:Type T}`)
into the root's Resources as `TStyle1`, keeping the theme root's namespace declarations, and points the
element at it in one undo group. Without a selected project theme it is refused: the child runtime's
built-in theme (LibreWPF's, not the Microsoft one the project ships with) is still never copied.

**C2 Binding converter (2026-10-12).** Protocol **v17** adds WPF's optional
`design/set-binding-converter`. A Binding's `Converter` row is a drop-down of the string keys of
IValueConverter resources visible to the element (its own and ancestors' `Resources`, merged
dictionaries, then the application's), written as `Converter={StaticResource key}`; an empty choice
resets it. The row exists only while the converter is unset or already a StaticResource reference,
and the host rejects keys outside that scope, so an inline converter object or another markup form
is never overwritten.

**C2 inline-editor keys (2026-10-12).** Section 2's `InPlaceEditor` contract is ported to the WPF
inline editor through `InlineTextEditKeys`: Enter commits, Escape cancels, and Shift+Enter inserts a
newline when the edited value is a TextBlock's `Text` (elsewhere it commits like Enter), with the
same key hint as the in-process tooltip. The macOS journey opens the editor with a native
double-click, holds a native Shift, and saves `Text="Line1&#xA;Line2"`. It first presses the
toolbar Fit (new `od.designer-canvas.fit`) and requires the target inside the visible viewport,
because a view restored from an earlier journey on the same file could leave it panned out of view.
`CtrlPointerGestures` still fails occasionally (about 1 in 8 class runs with DevFlow 0.3.1, down from
2 in 4) at its deselect step; that residual cause is not yet identified. *(Re-measured 2026-10-17: 1 of 8 single-test runs,
failing at the earlier collapse step; see 9.0, "Known flake".)*

**C3 zoom rounding (2026-10-12).** Section 2's `RoundToOneIfClose` is ported as
`ZoomStepCalculator`: a Ctrl+wheel zoom step within 0.001 of 100% now lands on exactly 1.0, so
stepping in and back out restores a 1:1 frame instead of `1.0000000000000004`. Its unit tests await
`LeXtudio.DevFlow.Agent.Core` 0.3.1 appearing on nuget.org, without which restore fails. *(They have since landed:
`ZoomStepCalculatorTests`, 6 tests, pass as of 2026-10-17.)*

**C3 Fit correction (2026-10-11).** The shared canvas's Fit scaled the frame to the whole scroller
and then offset it by the 32-unit `CanvasMargin`, so a fitted design overflowed the right and bottom
edges by that margin and its bottom-right resize handle was clipped. Fit now scales into the extent
left after the margin on both sides, so every backend's fitted frame is fully visible. The surface
geometry probe also reports the visible `viewport`, `handleVisible` and the frame's zoom-independent
`designSize`; the WinForms resize journey falls back from 50% to Fit when a split Design/Source pane
hides the handle and judges growth in design units (a fitted form is re-scaled, so its screen size
barely changes), and the MewUI journey asserts that a fitted frame fits the viewport rather than an
arbitrary minimum scale. `od.designer-canvas.*` now falls back to the only open designer canvas
when activation has moved to another document (a WPF load can activate App.xaml), and the WPF
snapping journey closes all document views first so a view left by another journey is not reported.
`CtrlPointerGestures_DistinguishClickCollapseFromGroupDrag`'s intermittent macOS failure was not a
visibility problem (both targets are inside the viewport). DevFlow holds Ctrl and presses the mouse
in separate CliclickSharp processes, and its mouse events carried no modifier flags, so LibreWPF's
`Keyboard.Modifiers` lost Ctrl at the mouse-down (observed: `Control` before the press, `None`
after it) and the canvas, which reads Ctrl at mouse-up, saw a plain click. The fix belongs to
wpf-labs' cliclick-sharp (mouse events now carry the session's held modifiers); with that build from
a local DevFlow package the journey passed in every class run. The journey also confirms through
`od.keyboard.modifiers` that the IDE sees the held key before clicking, so a missed key-down is
reported as such instead of as a selection mismatch.

**C3 WinUI Canvas insets (2026-10-11).** The Uno host now publishes measured Canvas child edge
distances as `CanvasPosition`, and the shared L/T/R/B labels are a real source-edit path rather
than a read-only overlay: a released edge label converts its measured distance into a Canvas move
delta, preserving the source's Left/Right and Top/Bottom anchoring form. A binding/resource
expression remains untouched because it cannot be safely offset as a numeric source edit.

**C3 WinUI Grid track split (2026-10-11).** The Uno/WinUI surface now consumes the shared
Ctrl/Ctrl+Shift insertion rails when its snapshot supplies measured tracks. Splitting inserts a
source `RowDefinition` or `ColumnDefinition` at the real measured position, preserves pixel/star
units (materialising `Auto` to its measured pixels), and adjusts affected `Grid.Row`/`Column` and
span attributes in the same document-history edit. ProGPU deliberately does not opt in: its
source-only guide approximation is insufficient evidence for a safe structural mutation.

### Why this order

`C1` removes a correctness and responsiveness hazard in every click path. `C2` then closes the
largest day-to-day parity gap: the protocol already carries typed property metadata, but the shell
does not use it to provide editors. `C3` makes layout work feel like a designer rather than a bitmap
editor. `C4` turns the now-common protocol into consistent user-visible editing semantics. `C5`
hardens the boundary that motivated process isolation in the first place.

Framework-specific work belongs inside these phases rather than becoming a competing roadmap:
WinForms needs complete resize parity; WPF needs event binding and richer keyboard/multi-selection
interaction; WinUI needs component-specific tray mutations and edge-drag page resizing. GTK and MewUI should receive
the shared C1/C2/C3 capabilities before new framework-specific surface features. (Status 2026-10-13: WPF
event binding and handler generation, WPF batch multi-selection moves, and WinUI page edge-drag have
landed; see the dated notes in section 7.)

## 8. Uncertainties

Stated plainly, because the report's value depends on reliability rather than confidence.

These date from the original analysis. Much has been compiled and run since; 9.0 says what was re-checked on 2026-10-17 and
what still needs the Microsoft backends on Windows.

- **Nothing was compiled or run.** The "cannot compile on WinUI 3" claim about
  `XamlXmlTreeCoordinator` rests on the UWP-only API names it references; a transitive `using:` alias
  could in principle paper over one, though not five.
- **Non-WPF files were classified from their type/member surface and extension attributes**, not by
  reading them end to end. The WPF `Controls/`, adornment, gesture, placement, property-grid and
  XAML round-trip paths *were* read in full.
- **`GetBaseline` needs a text-layout result.** Whether WinUI's layout can report one per node from
  inside the host is unverified; it may force dropping baseline snapping for that framework.
- **xamlstudio's `.xaml` files were not inventoried** (only the 135 `.cs`). Visual-state
  definitions, `Styles/VSCode.xaml` and `Package.appxmanifest` may carry designer-relevant behaviour
  not seen here.
- **`XamlRenderServiceTests.Resources.cs` / `.Bindings.cs` were enumerated, not read** — they are
  characterised here as a spec for binding-telemetry and resource-injection behaviour, unverified.
- **Whether the Microsoft host populates `VisualStateGroups` in practice is unverified** — the code
  is present via source-linking, but the host was not run. The source-driven ComponentTray path
  compiles in the common host surface but still needs a live Microsoft-host interaction check.
- **xamlstudio's property-grid internals** were read only around the visual-state block; the "already
  have it" verdict rests on the existence of `WinUIXamlElementPropertyAdapter.cs`, which was not
  opened.
- **The Stetic `AtomicChange` and session-restore mechanics were read from source, not exercised.**

## 9. Outstanding work

### 9.0 Current status (re-verified 2026-10-19)

This document is a dated log, so an earlier "not yet" or "next slice" is often superseded further down. This is the
current reading. It was re-checked on macOS arm64 (.NET 10) against HEAD `d168d53f19` by reading the code and `git log`;
the tests named below were not re-run in this pass (`tests/OpenDevelop.Base.Tests` passes separately, 486 tests, 8
skipped), so a row says which method its status rests on. Anything that needs Windows is listed separately and was not
checked.

#### Delivered, although an older note still says it is open

| Item | Older text | Evidence |
|---|---|---|
| `ZoomStepCalculator` unit tests | "Its unit tests await `LeXtudio.DevFlow.Agent.Core` 0.3.1" (C3 zoom rounding, 2026-10-12) | `tests/OpenDevelop.Base.Tests/ZoomStepCalculatorTests.cs` is tracked (`f61c543dec`); 6 of 6 pass. |
| Forms TableLayout track affordances: divider drag (protocol v33), Insert and Remove Column/Row at the pointer, Size Type (v37), Edit Rows and Columns (v65) | "Not yet: insertion before an arbitrary track, removing an occupied track" (2026-10-13) and "the next slice must add an explicit host-owned track mutation" | `DesignerViewContent.TableLayoutTrackMenuEntries` has Insert Column/Row Before, Remove This Column/Row, Column/Row Size and the single Edit Rows and Columns dialog. The dialog reads and writes both source-proved style lists atomically; focused host tests cover both-axis application and refused/tampered edits, while the context-menu journey verifies its label. |
| WPF event-handler generation in code-behind | C4 row: "add transactional WPF code-behind handler generation only if independently desired" | Delivered 2026-10-12 (`WpfCodeBehindHandlers`, see "C4 event handler generation"). The designer's Undo/Redo is now one step across the XAML binding and the generated method (2026-10-19); only Ctrl+Z inside the code editor stays separate. |
| Forms resource, image, collection and type editors | 9.1 table: "the strongest remaining *Forms-specific* parity area" | `ResourceImage`, ImageList (v51), `Items`, `string[]`, `System.Type`, TreeView and ListView columns are each described as delivered by a dated note. Re-run on 2026-10-17 in the macOS LibreWinForms cell: the resource-image, Items editor and ImageList journeys pass (the ImageList one needed the `ResourceStore` fix `7f5893bded`). TreeView, ListView and Type have no `OpenDevelop/tests` journey and were not re-run. |
| Edit Style → "Edit a Copy" | This file's §9 list (2026-10-17): "No implementation. Deferred for the theme reason in section 7" | Delivered as protocol **v45** `design/copy-theme-style`, taking the style from the **project's** selected design theme (`WpfSurfaceHostService.cs:1115`) rather than the child runtime's default theme that section 7 deferred it for. The command is registered at `WpfSurfaceDesignerControl.cs:256`, only for a non-root single selection, and `WpfSurfaceHostRpcTests.cs:2760` covers the refusal for the root and the accepted copy. |
| Rich text | §5 item 6 row: "rich text (`FormatedTextEditor`, 845 lines of XAML) is a later optional step"; §9 "still open" | Delivered as the `RichText` editor kind rather than an in-place canvas editor: protocol **v63** adds the lossless TextBlock inline-run snapshot and `design/set-rich-text` (`DesignerRichTextRun`); the host applies the runs through `FormatedTextEditor` (`WpfSurfaceHostService.cs:1032`) and advertises `EditorKind = "RichText"` for a TextBlock (`:3883`). `DesignSurface.BeginTextEdit` is still plain text, which is the wording the old note used. |
| Sidebar / custom component catalogue | §9 "still open"; the §9.1 table row below | Replaced, not restored. `SideBarCommands`, `AddComponentsDialog`, `ComponentLibraryLoader` and `ConfigureSideBarDialog` stay `Compile Remove`d (`FormsDesigner.csproj:81`), and the capability moved to the shared Toolbox: `CustomToolboxCatalog.cs` scans user-selected assemblies as PE metadata, persists each chosen path and type name through `ToolboxSelectionCodec`, and `DesignerViewContent` sends the selected DLLs (and siblings) only to the child (`:1192`); project controls also join the shared Toolbox through `FormsProjectToolbox.cs`/`SharedToolboxAccess.cs`. No third-party assembly is loaded into the IDE process. |

#### Still open

Nothing in code or in the protocol notes: v53–v65 are written up in section 7. The Windows-side verification below is the only work this document still defers, and section 7's C5 row names optional future extension (richer host-specific binding states, and a design-data contract for a backend that lacks one) that is not a tracked gap.

#### Deliberately not done

- **Undo from the code editor reaching the XAML binding** for a generated handler. The designer's own Undo/Redo has been one step across the XAML binding and the generated method since 2026-10-19 (`WpfViewContent.UndoEntry` carries the `Companion`), and Ctrl+Z inside the code editor stays local to that document by design, not for lack of a contract.

#### Cannot be checked on macOS (needs Windows with the Microsoft backends)

- The C2 and C4 journeys on Microsoft WPF, Microsoft WinUI and Microsoft WinForms (those rows end with "Remaining: run the same
  journeys on Windows"). The runtime-cell matrix in [integration-testing.md](integration-testing.md) has the Microsoft halves
  written but never run.
- The section 8 items tied to the Microsoft host: whether it populates `VisualStateGroups`; a live check of the source-driven
  ComponentTray; WinForms text baselines (`ControlDesigner.SnapLines`, null on LibreWinForms); whether WinUI can report a baseline
  per node.
- An appbin-backed WinUI fixture to assert visual-state replay end to end (C4 row).

#### Known flake

- `CtrlPointerGestures_DistinguishClickCollapseFromGroupDrag` (`WpfStripEditingTestsBase`): 1 of 8 consecutive single-test runs
  failed on macOS on 2026-10-17 (LibreWpf cell), consistent with the "about 1 in 8" in the C3 notes. The failing assertion was the
  collapse step, earlier than the deselect step the older note names: after a Ctrl-click on the second of two selected buttons the
  selection was `["0,0"]` (the first) instead of `["0,1"]`. One sample; the cause is not identified. (Since 2026-12-30 `["0,0"]` is
  what the test expects: such a click takes the control out of the selection, as in Visual Studio.)

### 9.1 WinForms in-process baseline — initial inventory complete

The actual removal boundary is `af32ec7e` (**Remove in-process legacy designer**), whose parent is
`40e32d7c`. This follows the out-of-process WinForms port (`95339845b4`); `git ls-tree -r
af32ec7e^` exposes the complete legacy FormsDesigner tree without touching the active worktree.
The original investigation's `class DesignSurface` search was a false lead: the current shared canvas
was introduced later (`01d58df2`), while the legacy implementation lived under the FormsDesigner
addin rather than `src/Main/Designer/`.

The focused inventory changes the ranking materially:

| Legacy capability | Evidence at `af32ec7e^` | Current OOP disposition |
|---|---|---|
| Keyboard select/move/resize/nudge/delete and ToolStrip-specific keyboard routing | `FormKeyHandler` maps arrows, Shift+arrows, Ctrl+arrows, Tab, Delete, and defers active template editors to WinForms' keyboard service | The shared canvas has nudge, tab-order and context/ToolStrip editing paths; preserve focused interaction checks rather than re-porting a WinForms message filter. |
| Grid/snap preferences | `FormsDesignerGridOptionsProvider` persists ShowGrid, SnapToGrid, SnapLines and X/Y grid size | Now consumed by the OOP Forms canvas; C3's cross-framework guide work is additive, not a parity repair. |
| Undo | `FormsDesignerUndoEngine` wraps real designer transactions | OOP Forms uses child transactions/source rewrite and WPF uses source-authoritative document undo. Keep the atomic-operation tests; do not recreate the legacy live-object engine in the IDE. |
| Resource, image, collection and type-selection editors; sidebar/custom component catalogue | Concrete `ImageResourceEditor`, resource serializers/stores, `TypeDiscoveryService`, `AddComponentsDialog` and sidebar classes were live files | This was the strongest remaining *Forms-specific* parity area. C2 should prioritize advertised resource/image/collection/ChooseClass editors behind capabilities, not blanket text serialization. **Status 2026-10-19 (see 9.0):** the image, collection and type editors are delivered, and the sidebar/custom component catalogue was replaced by the shared Toolbox (`CustomToolboxCatalog` scans user-selected assemblies as PE metadata and persists each chosen path and type name); the old `AddComponentsDialog`, `ConfigureSideBarDialog`, `ComponentLibraryLoader` and `SideBarCommands` remain `Compile Remove`d by design. |
| Event handler generation | `Services/EventBindingService.cs` contains an entirely commented-out class, including method-name generation and ShowCode hooks | **Not a working legacy baseline.** The current safe XAML event-attribute binding is already ahead for WPF. Transactional WPF code-behind method generation remains a separately justified enhancement, not a parity prerequisite. |

That order has since been worked through: C1 recovery validation, C2's capability-gated complex and
resource editors, C3's host-owned layout mutations and WPF code-behind event generation are all
delivered, and section 9.0 carries the current state. What remains is the protocol notes for v53–v65
and the Windows-side verification. The old `IComponentChangeService`/`DesignerWidget` arrangement is
not an architecture to restore: it is precisely the in-process target-type boundary the OOP cutover
removed.

#### Resource-editor boundary (2026-10-09)

The initial C2 follow-up confirms that `ImageResourceEditor` and its project-resource dialog still
live in the IDE-side FormsDesigner addin, but the OOP Forms child deliberately reports `Image` as
the opaque, read-only `Unsupported` value `[binary]`. This is correct today: the child has neither
the IDE's `ProjectResourceService` nor authority to mutate project resources, run the resource
generator, or write source files. Do not make `[binary]` an editable string to recover the old UI.

The current document boundary reinforces that constraint: `CreateRemoteSnapshot` includes resource
files as base64 snapshots for the child to read, while `SynchronizeRemoteEdits` intentionally
ignores `Resource` entries returned by `session/flush`. A child-originated resource write therefore
cannot accidentally reach disk today. The new path must preserve that directionality: the IDE edits
the `ResourceStore`/project model first, then sends the resulting complete source-and-resource
snapshot back to the child for reload.

The next implementation must instead be an IDE-owned, capability-gated request: the host declares
that a selected property has a supported resource/image/collection editor; the IDE opens its own
editor against the authoritative project model; and the resulting source/resource edit returns as
one versioned document update for the child to reload. Definition of done: unsupported runtimes keep
the current read-only token; a supported image edit updates the resource plus designer source as one
undoable IDE operation; child processes never gain file-write or project-service access; and tests
cover both the supported round trip and the safe unsupported fallback.

Implementation order: first add optional resource-origin metadata to `DesignerPropertyInfo` only
when the Forms loader can prove that a property came from a resource key in a snapshotted file;
then have the IDE offer the editor exclusively for that capability, capture source/resource before
images, and apply the edited resource plus any required reference rewrite as one undo record before
issuing `session/update`. Do not infer an origin from `[binary]`, a property name, or a converter
string.

The first capability value is now `ResourceImage`: Forms emits it only for an `Image` or `Icon`
property with proven `ResourceFileName` and `ResourceKey`; scalar resource values intentionally
leave it empty. The IDE renders an explicit replace button in that property's row; it is an
IDE-editor eligibility signal, not permission for the child to mutate resources. The LibreWinForms
integration journey now uses actual PNG and ICO payloads to prove both a child control's `Image`
and the root Form's `$this.Icon` replace, save, undo and redo independently, including the
invariant that undoing Icon leaves the preceding image replacement intact.

### 9.2 Tooling notes for whoever continues this

- **`timeout` does not exist on macOS** (it is `gtimeout` from coreutils). Several `git log` queries
  during this analysis returned empty *because of that*, not because of history simplification. Any
  apparently-empty history result on this machine should be re-run without `timeout` before being
  believed. This cost real time and nearly produced a second wrong conclusion.
- **`git log --diff-filter=A -- <file>` can return nothing** for files that plainly exist in history.
  Fall back to `git ls-tree -r <ref> --name-only` and read the file at a known ref directly, which is
  what resolved the `95339845b4` boundary.
- The three baselines are **submodules with two branches each**; `lextudio/WpfDesigner` has
  `opendevelop` (pinned by OpenDevelop) and `vscode` (standalone checkout) at 358 files each, so
  either ref is a valid reference and a file-count comparison will not distinguish them.
- `OpenDevelop-5.5.8` (`3559c44614`) is a separate full clone. It is **post**-port for both WPF and
  WinForms and is not a pre-port baseline for either.
