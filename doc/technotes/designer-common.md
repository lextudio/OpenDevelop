# Common Designer Out-of-Process Protocol (DDP)

The shared design aims to isolate framework-specific design hosts from the IDE and make their
protocol reusable by other editor clients. XAML Studio informed an earlier in-process WinUI renderer;
that profile was retired, and the current WinUI designs use out-of-process Uno and Microsoft hosts.
The protocol and parity tables below distinguish implemented behavior from the broader target.

This technote is the home for the unified, runtime-neutral architecture that the five OpenDevelop
visual designers — WinForms, WPF, WinUI/Uno, MewUI, and GTK 4 — converge on. It covers three things:

1. **The architecture**: what an out-of-process (OOP) visual designer is, why OpenDevelop
   runs the real runtime objects in a separate child process, and the wire contract (DDP)
   that every backend speaks to its child.
2. **The five implementations**: how the three runtime-rendering designers and two source-model
   designers realize that
   architecture today — their processes, files, capabilities, and known limits.
3. **A feature matrix**: which designer feature exists in which framework, to what degree,
   and what technical constraint explains the difference.

Per-runtime details (engine internals, packaging, runtime selection, deeper known gaps) stay
in the dedicated technotes:

- [`winforms-designer.md`](winforms-designer.md) — the most complete OOP implementation;
- [`wpf-designer.md`](wpf-designer.md) — the WPF designer, cut over to OOP on 2026-08-17/18;
- [`winui-designer.md`](winui-designer.md) — the WinUI/Uno out-of-process host, the Microsoft
  WinUI (Windows App SDK) host, and the history of the removed ProGPU in-process profile;
- [`mewui-designer.md`](mewui-designer.md) — the MXAML-backed MewUI designer, its generated
  layout partial, source-model mutations and real-runtime preview boundary;
- [`gtk-designer.md`](gtk-designer.md) — the GTK 4 GtkBuilder designer, GIR/catalogue model,
  native rendering boundary, macOS background-host behavior and Cambalache non-reuse policy;
- [`xaml-services.md`](xaml-services.md) — the cross-designer roadmap, framework detection and
  the shared IDE-level contracts.

## Product-experience parity matrix (reviewed 2026-10-28)

This is the comparison users actually experience. It is deliberately **not** the much narrower
`DesignerCanvasCapabilities` toolbar-flag list: a check mark below means that a user can complete
the workflow through the shipped designer, not merely that the shared canvas can draw an affordance.
`Limited` means a deliberately lossless subset; `Verify` means the implementation exists but the
corresponding Microsoft-runtime journey has not yet been executed. WinUI means the Uno source-host
path unless the cell calls out ProGPU or Microsoft WinUI explicitly.

| Design task | WPF | WinForms | WinUI / Uno | GTK 4 | MewUI |
|---|---|---|---|---|---|
| Open, render, diagnostics, Design/Source switching | ✓ OOP host; source-positioned diagnostics | ✓ OOP host | ✓ OOP Uno host; Microsoft gallery corpus also verified | ✓ shared host | ✓ shared source-model host |
| Crash recovery, stale-frame protection, selection/outline restoration | ✓ | ✓ | ✓; appbin VisualState replay is covered | ✓ | ✓ |
| Edit while the source pane of the split is active: the designer takes the file over first, so a save has the edit; source text it has not loaded yet wins, and the edit is asked for again | ✓ `CanvasEditWhileTheSourcePaneIsActive_IsSavedAndKeepsTypedSource` | ✓ edits go into the open source documents | ✓ `WinUIDesigner_EditWhileTheSourcePaneIsActive_IsSavedAndKeepsTypedSource` | ✓ shared view, covered by the MewUI journey | ✓ `MewUIDesigner_EditWhileTheSourcePaneIsActive_IsSavedAndKeepsTypedSource` |
| Click selection, drag move, resize and multi-selection | ✓; WPF batch layout mutation | ✓; native/source transaction | ✓ source-backed operations | ✓ basic shared-canvas path | ✓ basic shared-canvas path |
| Marquee and full keyboard navigation | ✓ marquee, Tab and arrow nudge of a multi-selection, journey-covered in process (`CanvasRubberBandAndKeys_ActOnTheElementsInAFullWindowContainer`) | ✓ marquee, group nudge and drag, Tab in tab order, journey-covered in process (`CanvasRubberBandAndKeys_ActOnTheControlsInAFullFormPanel_LibreWinForms`) | ✓ marquee, Tab and arrow nudge, journey-covered in process (Uno; `od.design-canvas.*`), not with native input | ✓ rubber band and repeated native Tab/Shift+Tab (`GtkDesignerNavigationTests`); no arrow nudge, because GTK owns layout | ✓ marquee, Tab, arrow nudge and group drag of Canvas children, journey-covered in process (`od.design-canvas.*`), not with native input |
| Zoom, fit, gridlines, show names and status | ✓ plus snapping | ✓ plus snap/grid preferences | ✓ supported Uno path | ✓ | ✓ zoom/fit/gridlines; no snap preference |
| Advanced layout editing | ✓ Grid rails/unit commands, margin/Canvas inset handles, align/order/wrap/unwrap | ✓ TableLayout tracks/units and layout transactions | ✓ Grid split/unit commands and Canvas insets; source-backed | Limited: shared move/resize, wrap/unwrap, order and Align (halign/valign) and GtkGrid column/row span and insert/delete row/column context commands | Limited: shared move/resize only |
| Properties: scalar values, reset, enums and read-only safety | ✓ broad native WPF types | ✓ broad CLR types | ✓ source-backed enum/Thickness/color/resource paths | ✓ supported scalar descriptors | ✓ every catalogued property of the type and its parent's attached ones, set or not (an unset number without a fixed default is empty); colors use the shared picker (names and `#AARRGGBB` converted by the host); reset removes the attribute |
| Properties: nested/complex editors | ✓ Binding, brushes/gradient handles, transforms, resource references, text/image and selected collections | ✓ Images, ImageList, Type, string collections, TreeView/ListView slices | Limited: source-backed properties; not WPF/Forms-equivalent object editors | Limited: no comparable complex-editor set | Limited: no comparable complex-editor set |
| Binding editing | ✓ direct and composite child Binding safe fields; full arbitrary graph remains read-only | N/A as a XAML Binding model | Limited: XAML/source attributes, not WPF Binding graph editing | N/A | N/A |
| Toolbox | ✓ built-in + metadata-only project controls, filters | ✓ built-in, components/tray, metadata-only project controls, filters | ✓ built-in source catalogues | ✓ GIR/catalogue | ✓ source-model catalogue |
| Non-visual components / component tray | Limited: no Forms-style component tray | ✓ Timer/ToolTip/ImageList and other supported components | Limited: component-specific source path; retired ProGPU is not a current capability | N/A | N/A |
| Collections and resources | ✓ safe XAML Items/Tab/Binding collections and resource pickers | ✓ strongest resource path: images, ImageList, .resx, Items, columns/nodes where source proof exists | Limited: source structural edits, not Forms resource workflow | Limited | Limited |
| Events and code-behind | ✓ event binding and transactional WPF code-behind generation | Limited: designer event path varies by source/runtime; no equivalent verified workflow listed here | Limited: source editing, no WPF-style handler transaction | Limited: signal/source binding only | Limited: event attribute + conventional `.mxaml.cs` handler generation for catalogued delegates |
| Context commands / structural editing | ✓ align/order/cut/copy/paste/duplicate/wrap/unwrap/style-template safe subset | ✓ framework-specific context and TableLayout commands | ✓ cut/copy/paste/duplicate/wrap/unwrap/Grid commands plus Edit Style → Create Empty / Create Based On Current, Wrap in Canvas/Viewbox, Horizontal/Vertical Alignment for the whole selection (one undo step; journey-untested) | ✓ common source/model commands plus Paste Here, Align (halign/valign) and, in a GtkGrid, span and insert/delete row/column | ✓ copy/paste/Paste Here/duplicate/order/wrap/unwrap and Horizontal/Vertical Alignment for the selection and Grid Row/Column unit (Auto/Star/Fixed) of the selected child's track; absolute bounds only for direct Canvas children |
| Themes and visual states | ✓ project design themes | N/A | ✓ Uno theme/forced-state replay, including appbin child recovery | N/A | N/A |
| Windows Microsoft-runtime confidence | ✓ real WPF gallery corpus; particular workflows still vary | **Verify** Forms journeys | ✓ WinUI gallery corpus 25/25; appbin VisualState recovery covered in the Uno host | N/A | N/A |

### Reading the matrix

The five designers are therefore **not product-parity-equivalent**. They share the safety and
interaction floor — isolated host lifecycle, bitmap frame/overlay, snapshot-local selection,
Toolbox/Outline/Properties shells, source refresh and accepted-mutation handling — but their
authoritative models differ. WPF has the deepest XAML design-model editing; WinForms has the
deepest resource and non-visual-component workflow; WinUI has supported Uno and Microsoft runtime
paths (the in-process ProGPU profile was removed on 2026-11-09, see
[Removed profile](#removed-profile)); GTK and MewUI intentionally expose only operations their source model can
round-trip safely.

The practical parity backlog is consequently not “give every designer every toolbar button”. It is:

1. verify the remaining WinForms Microsoft-runtime journeys and fill the narrower WPF/WinUI
   workflow gaps not covered by their gallery corpora;
2. give GTK and MewUI more safe structured property/collection/layout mutations before adding
   framework-specific flourishes; and
3. make WinUI's Microsoft and Uno experiences converge where both runtimes can prove the same
   source-preserving operation.

### Functional-gap audit (2026-10-28)

This audit separates a delivered capability from a tested user journey. It is the current
backlog for raising the designers' common floor; it is not a claim that the listed work is
already in CI.

| Priority | Gap | Evidence and intended closure |
|---|---|---|
| P0 confidence | WinForms on Microsoft Windows is still marked **Verify**. | Keep the existing LibreWinForms coverage, then add a real Microsoft-runtime open → edit → save → reopen journey before changing the matrix cell. |
| P0 resilience | WPF selection must remain local while its host recovers. | Implemented and covered by `SnapshotSelection_RemainsResponsiveWhileTheWpfHostRecovers`; retain this as a required integration scenario because optional `design/select` must never stall selection. |
| P1 portability | MewUI has real frames only on macOS and Windows; Linux is deliberately model-only. | Expose the no-frame state as an availability limitation, keep source-model actions testable there, and do not report visual-preview parity until a supported Linux MewUI renderer exists. |
| P1 interaction | GTK and MewUI do not have general absolute positioning or resize. | GTK should continue to edit container semantics; MewUI may set bounds only for direct Canvas children. Add capability-specific gesture tests rather than enabling generic handles. |
| P1 depth | GTK/MewUI property and collection editors are intentionally narrower than WPF/WinForms. | Expand only through catalogue-validated, lossless mutations with model and full-workbench coverage; do not expose a generic CLR object editor. |
| P1 context commands | Remaining context-command gaps after the 2026-10-31 pass. | GTK: no row/column unit commands because GtkGrid has no track definitions (not applicable). Paste Here (2026-12-22): the generic design view asks the host to plan a drop of the copied element type at the point and pastes into that container at the planned slot (`$first` for index 0), so GTK and MewUI paste where they would drop; MewUI's plan-drop now gives a StackPanel insertion index, and a captioned content control (a Button with `Content`) no longer takes drops or pastes. WinUI: Edit Style → Edit a Copy (Project Theme) is not applicable until WinUI has a selectable project design theme (the WPF command copies the implicit Style from the project's applied theme resource); Journey coverage of the new commands: GTK (run on macOS 2026-12-22) covers Align, move, duplicate, copy, cut, paste, Paste Here, wrap/unwrap, span and insert/delete row; WinUI (2026-12-22, Uno cell) covers z-order, wrap/unwrap, alignment including a multi-selection, and Edit Style; MewUI covers drop and Paste Here positions, move, duplicate, cut, wrap/unwrap, alignment and Grid track units. |
| P1 convergence | Microsoft WinUI and Uno share the shell but retain separate runtime-specific visual-state acceptance corpora. | The Uno host now covers appbin child recovery with a forced state; retain the Microsoft Gallery corpus as the native-runtime acceptance gate. |
| P2 navigation | Keyboard/marquee coverage is uneven outside WinForms. GTK: the only rubber-band start is the host-composed title strip, because the window's child box fills the frame. The second native Tab that once never reached the canvas was a DevFlow key-delivery fault, fixed on 2026-11-01 (devflow.md, "Held keys and chords"). MewUI (2026-12-22): arrow keys and a group drag move all selected Canvas children as one undo step (`design/set-bounds-batch`, optional for a host). All designers on the shared canvas (2026-12-22): a press on an unselected container that fills the page starts a rubber band instead of dragging the container, and a container the whole band lies in is not selected. WinUI: the arrow keys and Ctrl+Z/Ctrl+Y on the canvas did nothing until the Uno host declared `IWinUIXamlNudge`. | Establish the common canvas expectations per backend and promote only journeys that each backend can honestly support. |

The protocol described here is a **target contract**. No implementation must be rewritten to
match it in one step; each backend converges by extracting and renaming its existing RPC
surface. The WinForms host (`FormsDesigner/Host/`), the Uno host
(`WinUIXamlDesigner.UnoHost/`), and the WPF surface host (`WpfDesign.SurfaceHost/`) are the
three data points this contract generalizes.

How designers fit the `OpenDevelop.Extensibility` add-in model (a declarative `Designer` contribution and one
generic design view) is a separate draft: [designer-extensibility.md](designer-extensibility.md).

## Shared-host lifecycle design (2026-08-23)

This section is normative and implemented across all five backends: GTK4, MewUI, WinForms, WPF and WinUI/Uno. It replaces the accidental
"one client object owns one child process" lifetime with a two-level model:

```text
backend pool key                         one shared process
(designer kind + runtime compatibility) ────────────────┐
                                                        │ authenticated RPC connection
                                                        ▼
  document lease A ── DocumentId A ── DocumentSession A (model/history/frame)
  document lease B ── DocumentId B ── DocumentSession B (model/history/frame)
  document lease C ── DocumentId C ── DocumentSession C (model/history/frame)
```

The pool key is not globally "all designers". Runtime-incompatible backends remain in different
processes. GTK and MewUI normally have one process for the IDE instance; WinForms, WPF and WinUI
use separate pools for incompatible target frameworks, architectures, dependency graphs or
native runtimes. Documents with the same pool key must reuse the connection.

The common `SharedDesignerHostBroker` owns process acquisition, reference counting, idle
retention and invalidation; `SharedDesignerHostRecovery<TClient,TConnection>` adds the serialized
restart sequence: capture parent snapshots, invalidate once, acquire replacement leases and reopen
each recoverable document. A backend client is only a document lease. It
owns `DocumentId`, its recovery snapshot and view callbacks; disposing it sends `session/close`
and releases the lease, but cannot shut down a process used by other documents.

`SharedDesignerHostPool<TKey, TConnection>` is the compatibility partition above the broker.
It creates one broker per normalized runtime key and exposes the broker's active lease count and
monotonic connection generation. Backends must not use a project path as the key when two projects
have the same effective runtime graph; conversely, they must not merge differing runtimeconfig,
deps, architecture or native-runtime inputs merely because both projects target the same TFM.

Lifecycle rules:

1. The first lease starts and authenticates the process. Concurrent acquisitions await the same
   start instead of launching competitors.
2. Further compatible documents reuse its PID and receive distinct `DocumentId` values.
3. Closing a document releases its child-side model immediately. After the final lease closes,
   the connection stays idle for ten seconds. Reopening during that grace period cancels shutdown
   and reuses the PID; expiry performs bounded `shutdown` and kills a stuck child.
4. A transport failure, timeout or unexpected exit invalidates the pool generation exactly once.
   Every live lease becomes disconnected and receives the same generation-change notification.
   The child bootstrap also treats RPC transport completion as a terminal signal. This is
   independent of graceful `shutdown`: if the IDE is killed and cannot send that RPC, the child
   must still exit instead of surviving as a PPID=1 orphan. `DesignerChildHostTests` closes the
   parent TCP connection without calling `shutdown` and asserts that `Run` returns.
5. Recovery starts one replacement, then reopens every live document from its latest parent-owned
   snapshot. `DocumentId` remains stable across recovery while `SessionId` changes; selection is
   restored by stable element name/id.
6. Recovery is per-document after reconnection: failure to reopen one malformed document reports
   diagnostics in that view without tearing down successfully restored siblings.
7. Restart Host is a pool operation. It captures all live documents, replaces the process once,
   and restores every lease. It must not leave sibling views bound to a disposed connection.

The parent snapshot is the recovery authority. Hosts never write files, and a frame is never used
to reconstruct source. Each view refreshes its recovery snapshot after load, accepted source edit,
designer mutation and flush. Dirty state remains in `OpenedFile`, so a child crash cannot clear it.

### Asynchronous latest-frame rendering

`DesignerRenderFrame` deliberately has two interchangeable raster payloads: `PngBase64` for a
PNG-producing host, and `Data` for a deflate-compressed BGRA32 frame. A presentation adapter must
accept either shape (preferring `Data` when supplied); the choice is a host/runtime capability, not
a designer identity. This lets a host degrade from a blocked native image encoder or GPU readback
to a bounded software frame without changing its DDP session, document, selection or recovery
contract.

Model mutation and rendering are separate phases. `session/open`, `session/update` and design
mutations return the accepted tree, properties, bounds/diagnostics and a monotonically increasing
`RenderRevision` without waiting for pixels. The host schedules a render for
`(DocumentId, Version, RenderRevision)` and coalesces queued work per document.

The shell requests `design/render` asynchronously. It displays a returned frame only when its
`SessionId`, `DocumentId`, `Version` and `RenderRevision` still match the view. Older frames are
discarded without changing selection or diagnostics. Until a matching frame arrives, the last
good frame stays visible with a non-blocking rendering status. Invalid source also preserves the
last good pixels while exposing parse diagnostics.

GTK adds one invariant: all native construction, measurement, allocation, snapshot and GSK work
runs serially on the GTK main thread. Coalescing removes obsolete queued renders but does not move
GTK calls to worker threads. All GTK documents share one native scheduler and one `GskRenderer`;
they never spawn per-frame helper processes.

Render cache keys include normalized authoritative source, root id, target runtime/theme and
scale. Cache hits still carry the requesting version/revision and obey the stale-frame rule.

### Common shell and backend boundary

| Common parent-side service | Backend responsibility |
|---|---|
| broker, authentication, idle shutdown | compatible pool-key calculation |
| recovery registry and coordinated restart | reopen/materialize a document |
| stale version/revision rejection | native/source model mutation |
| canvas, frame presenter, selection overlay | pixels and native bounds/hit-test |
| Toolbox/Outline/Properties host adapters | catalogue and property/event descriptors |
| toolbar capability negotiation | runtime-specific capabilities |
| lifecycle DevFlow fields and contract tests | backend-specific fidelity tests |

**Canvas (2026-09-30).** "canvas, frame presenter, selection overlay" is one addin,
`ICSharpCode.DesignerCanvas` (`DesignSurface` + `DesignSurfaceController`, keyed by element Name or
Id), used by every framework: WinUI, Uno, ProGPU, MAUI, WPF, WinForms, GTK 4 and MewUI. A backend
supplies a frame, a node tree with bounds, and `IDesignCanvasBackend.HitTest`; it no longer owns a
canvas control. Consumers import it with `$ICSharpCode.DesignerCanvas/...` and never carry a private
copy of it or of `Designer.Presentation`. See [designer-canvas-addin.md](designer-canvas-addin.md).

The common layer cannot assume XAML, C#, GtkBuilder XML, HWNDs or a property system. A backend
cannot reimplement process leasing, idle shutdown, crash fan-out or stale-frame acceptance.

### Runtime isolation (2026-09-23)

Each designer serves a project **only with that project's own runtime**, on every OS, and never
substitutes the other one:

| Designer | Microsoft runtime (Windows only) | Portable runtime |
|---|---|---|
| WPF | Microsoft WPF (`Microsoft.NET.Sdk` + `UseWPF`) | LibreWPF (`LibreWPF.Sdk`) |
| WinForms | Microsoft WinForms (`UseMicrosoftDesktopRuntime=true`, or a `-windows` TFM) | LibreWinForms (`UseMicrosoftDesktopRuntime=false`, or `LibreWPF.Sdk`/`LibreWinForms.Sdk`, which set `ProGpuWpfUseLibreWinForms`/`LibreWinFormsUseSystemWindowsForms`) |
| WinUI | Microsoft WinUI (`UseWinUI`, Windows App SDK) | Uno Platform (`Uno.Sdk`, `Uno.WinUI`) |

- The **project** decides, never the markup and never the host OS. XAML files are attributed by
  `XamlFrameworkDetector.Detect`, which uses only projects loaded in the open solution (the
  Projects pad): the project that actually includes the file first (`FindProjectContainingFile`,
  so linked `<Page Include="..\other\X.xaml" Link=.../>` items resolve to the linking project),
  then the solution project whose directory contains it. A project file merely sitting nearby on
  disk is not evidence. A file no open project owns is `Unknown`, and the WPF designer then asks
  for its solution instead of guessing.
- No environment variable overrides the project: `OD_FORMS_RUNTIME` no longer selects the
  WinForms backend, and `OD_WINUI_RUNTIME` only orders implementations *within* one runtime family.
- Off Windows a Microsoft-runtime project starts **no design host**. The design view shows
  `DesignerCanvas.ShowUnavailable(DesignerCanvas.UnsupportedOnThisOSMessage(...))` — "This project
  uses Microsoft WPF, which runs only on Windows, so its design view is not supported on this OS.
  LibreWPF projects can be designed here." — instead of launching a child that dies on the missing
  `Microsoft.WindowsDesktop.App`. `XamlFrameworkDetector.IsRuntimeSupportedOnThisOS` is the single
  OS rule; `od.designer-canvas.status` reports `unavailable`/`statusText` for tests.
- Test fixtures follow the same split: `WpfSampleSolutionPath` is the Microsoft WPF sample on
  Windows and `tests/fixtures/WpfDesignerFixture/Libre` elsewhere (`LibreWpfSampleSolutionPath` is always the
  LibreWPF one); `src/Samples/LibreWinFormsSample` is the LibreWinForms counterpart of
  `WinFormsSample`. A portable sample must own real copies of its XAML, not links, because the
  file's runtime comes from the project that contains it.

### Second-stage common-library extraction (2026-08-24)

The five implementations now share enough behavior that reuse must extend beyond process
lifecycle. The target is a layered set of runtime-neutral libraries, not a single base class
that knows every UI framework:

```text
Designer.Protocol / Designer.Remote
  DTOs, RPC naming, connection/broker/pool, version and revision rules
                         ▲
Designer.Server          │ child bootstrap + authenticated multi-document registry
                         ▲
Designer.Shell           │ canvas/presenter + selection/command/pad controllers
                         ▲
backend adapters         │ model, render, source transforms, catalog/property descriptors
  GTK4 | MewUI | WinForms | WPF | WinUI/Uno
```

`Designer.Server` owns `DesignerDocumentRegistry<TSession>`. A child host authenticates once,
initializes the registry with that connection's session id, and obtains/removes documents only
through the registry. The registry enforces session isolation, non-empty document ids,
single-publication under concurrent open, and exactly-once close of materialized documents.
Authentication tokens and capability negotiation remain host-specific and happen before the
registry is initialized.

The next extraction is `Designer.Shell`: runtime-neutral controllers for selection, command
enablement, toolbar state, Outline synchronization, Toolbox filtering/insertion and Properties
refresh/edit dispatch. WPF controls remain thin views over those controllers. Backend adapters
continue to supply stable element identity, catalog entries, property/event descriptors,
mutations, source edits, bounds/hit-test and frames. This keeps the common library usable by all
five designers without teaching it C#, XAML, GtkBuilder XML or a native widget toolkit.

Migration is deliberately incremental:

1. introduce and unit-test the server document registry;
2. replace each host's private session dictionary in GTK4, MewUI, WinForms, WPF and WinUI/Uno;
3. extract shell controllers one vertical feature at a time, beginning with selection-to-
   Outline/Properties synchronization;
4. retain backend contract and real-workbench integration tests after every migration.

This extraction is accepted only when concurrent opens cannot construct duplicate sessions,
wrong-session requests cannot reach a document, closing one document leaves siblings alive,
shutdown closes every remaining materialized session once, and all five existing RPC/workbench
tests continue to cover Outline, Properties, Toolbox and persistence. Backend rendering and
source generation are explicit non-goals for the shared libraries.

Implementation status (2026-08-27): `DesignerChildHost` now also has an explicit-method/
runtime-loop overload. WinUI/Uno uses it, retaining only its Uno dispatcher and runtime-specific
RPC map; it no longer owns loopback connection, ready logging, transport-completion shutdown or
fatal-exit policy. WinForms and WPF continue to use the typed-service overload.

`Designer.Remote.DesignerDocumentRpcClient` now owns the common document-scoped RPC envelope
(`SessionId`, `DocumentId`, standard snapshot open/update, versioned flush/property/event/add/bounds/delete/rename/hit-test and close).
The WPF, Uno and WinForms remote adapters are its first consumers. This is intentionally a composable helper rather
than a backend base class: WinForms rounding and event semantics, and Uno's XAML/viewport
open/update payload remain runtime-specific adapter responsibilities. Uno can adopt each stable
operation independently as its wire shapes converge.

Shared verbs (2026-11-01): the verbs that have one wire shape in every source-model designer that offers
them now live in `DesignerDocumentRpcClient` too - `design/undo`, `redo`, `reorder`, `set-property-many`,
`set-items`, `wrap-elements`, `unwrap-element`, `copy-elements` and `paste-elements` (`afterId` is sent only when
set, so a host that predates it keeps working). WPF, GTK and MewUI use them through `Document.*` and no longer
keep a one-line copy in their own connection class; `DesignerDocumentRpcClientTests` pins every verb's name and
exact argument names. WinForms and Uno also use the already-shared `hit-test`, `add-element`, `set-bounds` and
`delete-elements` through `Document.*` (WinForms rounds the coordinates to int before the call; a whole double is written
without a decimal point, so its integer host parameters still bind - pinned by a test). Deliberately not shared because
the shapes differ: WinForms `set-items` (carries `propertyName`), `set-z-order` (WinForms `bringToFront` vs WPF
`placement`), and `set-grid-track-unit` (WPF `elementId`/`isRow` vs MewUI `gridId`/`row`) - converge the hosts first,
then move them.

Shared context commands (2026-11-01): `Designer.Presentation.DesignerStandardCommands` holds what four designers each
re-spelled for their canvas context menu (`SetContextCommands` takes any `(header, command)` string pair): the Edit group
(`EditMenu`, with or without Paste Here), Move First/Earlier/Later/Last (`MoveMenu`, `MoveDelta`, `CanMove`), `wrap-X`
and Unwrap (`WrapMenu`, `WrapContainer` - case-insensitive, so WinUI keeps its lowercase ids), Horizontal/Vertical
Alignment (`AlignmentMenu`, `Alignment`), Grid row/column units (`GridUnitMenu`, `GridUnit`), the wrap/unwrap enabling
rules (`CanWrap`, `CanUnwrap`) and the tree queries every view needs (`Flatten`, `ParentOf`, `SiblingPosition`,
`SharesOneParent`, `NearestContainer`, `SelectedHasChildren`, `ReorderDelta`). The enabling decision itself is
`CanExecute(command, Context, wrapContainers, holdsOneChild)`: Paste needs clipboard content (Paste Here also a design point), a move
needs room, Wrap/Unwrap follow the rules above, and anything else needs a live host and a selection; a designer answers its own
commands first and falls back to it. `od.gtk-designer.context-commands` and `od.mewui-designer.context-commands` list the menu's
entries with their enablement (like the WPF and WinUI actions of the same name), and the GTK and MewUI journeys assert the
move/wrap/unwrap/paste-here states through them. GTK and MewUI lost their byte-identical copies (MewUI keeps only `IsNamedId`); WPF and WinUI compose
their menus from the shared pieces and parse alignment/grid-unit commands with them, keeping their own z-order,
style/template, Orientation/Dock and Edit Style entries. WinForms adopts the enabling decision only: its Edit menu
(`IClipboardHandler.EnableCut/Copy/Paste/Delete`) asks `CanExecute` with a context of "designer loaded", the removable-selection
count (`DesignerContextMenuPolicy.IsRemovable`) and its own clipboard. Its context menus are CodeDom/designer-verb driven (menu
codons and `CommandID`s such as Align/Size/Spacing), not command strings, so the menu itself is not shared. `DesignerStandardCommandsTests` pins the vocabulary once.

Shared host edit plumbing (2026-11-01): `Designer.Server/SourceModelHost.cs` gives the source-model hosts (GTK, MewUI) the part of
every `design/*` mutation that was copied per handler: `documents.Open(sessionId, documentId, baseVersion)` (session check,
document lookup, "Stale version X; current is Y.") and `documents.Edit(..., apply, rejected, state, detail, edited)` (one editor
operation). **A refusal is a normal result, as in the WPF and Uno hosts**: the unchanged state comes back with `Accepted = false`,
the reason (`rejected` plus the editor's own reason; or the stale-version text; or the message of an `InvalidOperationException`
the operation threw while validating its input) in `Error` and the diagnostics, and the version unchanged. Only an unknown session
or document - a protocol error - throws. An accepted edit bumps the version (MewUI's `Mutated` also tracks undo depth) and returns
the state. Sessions implement `ISourceModelSession` (a `Version`). Every mutating GTK and MewUI handler now goes through `Edit`
(set-property(-many), reset, add, delete, paste, wrap, unwrap, reorder, set-items/events, undo/redo, grid tracks, menu items, the
list-model verbs); `design/theme` still throws for a bad theme name (a programming error, not a user edit). The GTK and MewUI views
recognise a refusal (not accepted, same version as their last good state) in `Mutate`, show the reason under the canvas and keep
the last good state, so users see what they saw when the refusal was thrown; DevFlow reports it as `success=false` instead of an
exception (the integration tests assert that, polling for the reason because a queued render can repaint the status line).

Where consolidation stops, and why (2026-11-01) - recorded so it is not re-litigated:

- **WPF and Uno hosts use the shared refusal contract but not the registry-based `SourceModelHost.Edit`.** All four hosts now refuse the same
  way (a state with `Accepted = false` and the reason; GTK and MewUI were changed to match) and share two pieces of
  `SourceModelHost`: `StaleVersionMessage` (one wording for a stale base version - the WPF/Uno text their tests assert) and `Refuse`
  (the WPF `NotFound` and the Uno stale rejection are built with it). WPF's 26 uniform mutations (stale check, fresh state, lookup/edit,
  rebuild, accepted) now share one local `Edit(baseVersion, body)` helper implementing the same lifecycle; the other 25 `RejectIfStale`
  sites are handlers whose success path differs (extra state, no rebuild, other result types) and keep their bodies. The registry-based
  `Edit` has nothing to attach to there: WPF and Uno are dispatcher-bound per-document services without a `DesignerDocumentRegistry` or an
  `ISourceModelSession`, and a refused WPF state carries no tree (the shared one carries the current tree).
- **WinForms does not use the shared context commands or `SourceModelHost`.** Its menus are designer-verb/CodeDom driven and its
  host owns a live design surface, not a source-model editor with a version. Its clients already use the shared document verbs
  where the shapes match (hit-test, add-element, set-bounds, delete-elements, set-property, rename, set-event, flush, close).
- **No GTK/MewUI view base class.** About 150 lines of their `*ViewContent` are identical, but a base would have to derive from the
  IDE's view-content type and use the shared canvas (`DesignSurface`): the only projects that reference both (the two addins) are
  separate deployables, while `Designer.Shell`/`Designer.Presentation` must stay free of the IDE and the canvas. A shared base
  therefore needs a new assembly with its own addin deployment (or a linked source file that defines the type twice); that cost
  outweighs the duplication. Their pure logic already lives in `DesignerStandardCommands`.
- **No shared DevFlow action set.** `[DevFlowAction("od.<designer>.<name>")]` names must be literals that the agent finds by
  scanning, so a prefix-parameterised base cannot register them; the actions are one-liners over per-view methods.
- **Property adapters are not duplicates.** GTK/MewUI adapters share 74 of ~200 normalized lines and one 6-line block; naming
  (`DescriptorName`, the layout prefix) and descriptor behaviour differ by design.

`DesignerDocumentHostClient` now supplies the surrounding parent-side lease state for those
three adapters: document identity, process status, host-exit forwarding and ping/close lifecycle.
This leaves each adapter with only its pool compatibility key, release policy and runtime-specific
RPCs. GTK4 and MewUI now carry the common session/document envelope and use the same document
helper and recovery plumbing; only their native/source-model operations remain backend-specific.

Implementation status (2026-08-24): `src/Main/Designer/Designer.Shell` now exists. Its first
vertical slice, `DesignerSelectionController`, is used by all five designers as the stable-ID
authority for outline trees and single selection. It preserves selection across fresh protocol
trees, clears removed elements, supports multi-root documents and recreates backend property
adapters after a rebuild. GTK4 and MewUI delegate their complete Outline/Properties selection
cycle to it; WinForms, WPF and WinUI/Uno retain backend multi-selection/gesture handling while
routing their single-selection and Outline synchronization through the same controller.

The second shell slice, `DesignerCommandController`, now provides a runtime-neutral registered
command gateway with dynamic enablement, re-entrancy protection and state invalidation. All five
designers route Undo and Redo through it; GTK4, MewUI, WinForms and WinUI also route Delete through
it. Backend implementations still own history storage, multi-selection semantics, source/RPC
mutations and selection repair. The next extraction is the common Toolbox catalogue/filter
controller.

All five designers now share one Toolbox engine, `SharedToolbox` (Base): one ListBox, grouping,
filtering, drag start, and double-click/Enter insertion (`ItemInvoked`). WPF, WinForms and WinUI
reach it through their facades; GTK 4 and MewUI describe their controls as
`DesignerToolboxItemInfo` and hand them to `DesignerToolboxScope` (DesignerCanvas addin), which
registers them as rows of their own scopes ("gtk", "gtk-adw", "mewui"). The rows are shared by
every open document of a framework, so `SharedToolbox.ActiveOwner` - set whenever a designer hands
the list to the Tools pad - says which designer an invoked or selected row belongs to. A
framework without a "Pointer" row activates its scopes with nothing selected
(`SetActiveScopes(owner, selectFirst: false, ...)`), so a stray Enter inserts nothing. The former
`DesignerToolboxController` and GTK/MewUI's private ListBoxes (each with a copy of the drag-start
state machine and row hit-testing) are gone.

Filtering is case-insensitive over display name and category in every designer. A selection a filter
hides is cleared. `SharedToolbox.AddItems` de-duplicates scope/category/name keys, so opening
several documents of one framework cannot multiply rows. The DevFlow endpoints are named
`od.<designer>.toolbox.filter` and report the normalized filter plus visible item count.

### One stable toolbox in the Design/Source split

Design and Source are mounted together, not alternative tabs. They normally return the same
`SharedToolbox` visual through `IToolsHost`, so `ToolsPadViewModel` leaves that visual mounted when
focus moves between the panes. The filter, scroll position and chosen tool therefore survive a
source/design focus change. The facade still receives `ToolsContent` so it can select the
appropriate framework scopes; a different framework or designer changes those scopes normally.

The active pane now chooses the **drop target**, rather than choosing a different Toolbox. XAML
source editors directly resolve their dialect's toolbox via `XamlDialectRegistry`; the sibling-view
fallback is retained only for legacy designer/source pairs whose source editor supplies no toolbox.
`od.tools-pad.status` observes this without activating either pane.

- **Drag data.** Every toolbox drag carries `ToolboxDragData` (`OpenDevelop.ToolboxTypeName`, plus
  the older `ComponentTypeName` the XAML editor and WPF designer read). Read it with
  `ToolboxDragData.GetTypeName`; GTK and MewUI no longer drag a bare `StringFormat`, which a text
  editor would have inserted as plain text.
- **Dropping onto the Source half.** The text editor (`IToolboxDropTarget`) finds a designer in its
  window that implements `IToolboxSourceDropHandler` and asks it to plan the edit against the
  editor's own current text. The editor's text may hold edits the designer has not seen yet, so the
  plan never comes from the designer's copy. The result (`ToolboxSourceEdit`) is applied as one
  normal, undoable text edit. Only the designer knows its markup: GTK writes a GtkBuilder
  `<child><object class id/></child>` with starter text through `GtkUiDocumentEditor.AddAt`;
  MewUI writes `<Type />` on a line of its own. A drop with no container under it is refused and
  consumed, never inserted as text. A `.xaml` document without such a designer keeps the old
  `<Tag />` insertion.
- **Where in the markup.** `XmlToolboxDropPlanner` (Designer.Shell, framework-neutral) parses the
  text into elements with tag offsets and picks the innermost container the framework accepts. A drop
  inside a child goes after that child; a drop on a start tag goes before that element, including the
  start tag of what a `<child>` wrapper holds. A drop never lands inside a start tag, an attribute or a
  leaf's text.
- **Testing without a pointer.** `od.file.drop-toolbox-item path offset type` runs the same
  `IToolboxDropTarget` path a real drop takes once it has resolved the offset under the pointer.

The real Tools pad now supplies the common visual search chrome for every `IFilterableToolbox`:
a text field, clear button, Escape-to-clear and Down-arrow navigation into the catalogue. The pad
keeps `IToolsPadHost.HostedContent` pointed at the original ListBox, preserving drag automation and
document-host identity. Search wrappers are cached weakly per toolbox instance, so switching among
multiple designer windows reuses their logical tree and retains per-document search state without
leaking closed views.

### One stable Document Outline in the Design/Source split

The Outline pad follows the same rule, but its stable content is the designer's object tree rather
than the source editor's symbol tree. `OutlineViewModel.DocumentOutlineHost` prefers the secondary
view's `IOutlineContentHost` for a split document even while the Source pane has keyboard focus.
This is the Visual Studio XAML Designer model: Document Outline represents the artboard hierarchy
used for selection and layout work; markup structure remains the code editor's concern (navigation
and folding), not a second pad that replaces the first one on every click.

Consequently, Outline-to-designer selection remains available throughout split editing, and a
designer selection continues to update that same tree. A source-only document, or one for which no
designer view was attached, falls back to its language-service outline as before (an `App.xaml`,
whose display binding attaches no designer, is the case that proves the fallback still works). The
pad does not auto-show in either case.

### One stable Properties selection in the Design/Source split

Properties follows the designer selection, not the source caret. `PropertyPadViewModel` gives an
active non-document tool pane (for example Project Browser) first priority, then resolves the
secondary designer's `IHasPropertyContainer` for a split document
(`PropertyPadViewModel.DocumentPropertyContainer`). Selecting an element in the surface or Document
Outline and then editing XAML therefore leaves that element's property adapter in place; source
focus is only the text-editing target. If a source edit invalidates or removes the element, the
designer clears or refreshes its own container and the shared grid follows it. A source-only
document keeps its ordinary property-container behavior. The properties of a document
are never remembered across view switches: focus is a weak signal, so the container is re-resolved
from the document. Those of a pad (the file selected in Projects) stay while a pad without
properties of its own has the focus - Properties itself, first of all - until a document is active.

### The look of the Properties pad

Every row is 24 pixels high and has three columns: the name (`NameColumnWidth`), the value (20 pixels high, with a border) and the mark of a
value of its own. The editors of whole categories stand in the same columns, so they look like rows.

- `SharpDevelop/Gui/PropertyPadStyles.xaml` has the templates of a row and of a category's header. They follow the toolkit's own, whose code
  needs the `PART_` names. The style of a row has the key of its type, so it also reaches the rows inside a row; the headers come
  through `ItemsControl.GroupStyle`. The toolkit package needs no change.
- `PropertyPadLook.FitCells` sets height and border of the boxes and buttons in an editor when a row gets it. So the editors of every add-in fit,
  also of those that were built before. Text boxes that take several lines keep their height.
- `FitCells` also gives them the theme's style by its key: a class that is derived from `ComboBox` or `Button` does not find it by itself. Toggle
  buttons and text boxes, for which the theme has no style, have theirs in `PropertyPadStyles.xaml`.
- `PropertyLine` is the row of a category editor: a name, the boxes, and the mark, which a click clears for all the properties of the line.
- A `Thickness` or `CornerRadius` row has its four numbers in four boxes (`BoxValueEditor`). A box also takes the text of the whole value,
  `8,4`. A value that is no four numbers, such as a binding, shows as text.

### The methods that fit an event

The arrow in a row of the Events view (`EventHandlersButton`; F4 or Alt+Down in the box) lists the methods of the code whose parameters fit
the event, and binds the chosen one as if its name was typed. An object shown in the pad offers it with `IEventHandlerCandidates`; without
that, for several selected objects and for F#, the rows have no arrow.

- `EventHandlerMethods` reads the source of C# and Visual Basic files, not the compiled types: a type counts by the name that is written, so
  an alias for it is not found, and a type of the same name in another namespace is, when only the short name is written. The type of the
  arguments comes from the name of the delegate (`EventHandlerSignature`); a delegate outside the `XxxEventHandler` convention has an empty list.
- WPF looks in all parts of the class of the page, Windows Forms only in the main file of the form: the design host looks for the method
  there, and would write a second one for a method in another part.
- `od.property-pad.event-handlers` lists and chooses in the tests.

### What the pad itself refuses

Text that is no number never reaches a designer: the box goes back to its last value, and `PropertyPadRefusal` says why in the status bar
(the number editors of the grid through `InputValidationError`, the boxes of the Layout and Text categories by themselves). A handler name
that is none stays in its box with a red border, and the reason is in the tool tip and in the status bar. A value that the grid's converter
or the designer refuses is shown as before: by the row, or under the canvas.

### Editors for several properties at once (category editors)

A category of the Properties pad can have one editor for several properties, in place of the rows it stands for, as the Text
category of Visual Studio's XAML designers has. The pad knows no framework and no property name. A designer marks its property
descriptors, and what it leaves unmarked keeps its row:

- `TextPartAttribute` (`Designer.Presentation/TextPart.cs`) says that a property is the family, the size or a style of the font, and
  which value a style has when it is on and off; or that it is the whole font in one text (`TextPart.Font`, WinForms).
- A category gets the font editor when it holds a `Font`, or a `Family` and a `Size`. Styles without a mark have no button.
- Every part writes its own row's value, so undo, refused edits and several selected elements behave as they do in the rows. The
  marks of several elements are those of the first one (`MultiPropertyDescriptor`).

Such an editor is a `CategoryEditor` (`SharpDevelop/Gui`): the rows it stands for, and the "…" button that shows them too. It is made
from the rows of a category by a method in the list `PropertyCategoryPanel.kinds`, which answers null when the marks are not there, and
a category can have several. The layout stands above the other rows (`ComesFirst`), the font where its first row was. The grid builds its rows anew after an edit, so an editor keeps nothing but static state over one.

The layout works in the same way: `LayoutPartAttribute` (`Designer.Presentation/LayoutPart.cs`) marks a width, a height, an alignment
with its four values, a margin or a padding, or a location or size of two numbers (Windows Forms, whose numbers are whole), and two marked properties in one category get `LayoutCategoryEditor`. The marks carry the
part and not a name, so WinUI and MAUI can mark properties that are called otherwise. A property whose value is a binding, a resource
or an expression gets no mark: its row shows what the boxes cannot.

`PropertyCategoryPanel` is the panel of the rows in one category. It comes in through `ItemsControl.ItemsPanel` of the grid's own
template (`GroupStyle.Panel` would be the panel that stacks the categories), so the toolkit package needs no change. A search shows
plain rows, and so does the order of the alphabet, which keeps the grid's own panel. The grid creates only the categories in view: a
test has to scroll to one (`od.property-pad.text-category` does).

### The brush area

A brush row (`BrushRowEditor`) shows the brush as a bar. A click on it opens `BrushArea` directly below the row, with the
property's name as its title, and another click or the cross closes it. The area holds a `BrushEditorPanel`, which `BrushEditorDialog` shows too: a search and the order of
the alphabet have no area, so there the click opens the dialog.

- `BrushTarget` finds the brush in the pad's selected object, through `IBrushEditorHost` and `IBrushProperty`. For several elements it
  offers the kinds and the resources that all of them have, shows no brush when theirs differ, and writes to each of them.
- `IBrushProperty.Kinds` says what a property can take. The panel shows only those tabs, and no tabs for a single kind. A designer
  whose framework has only colors answers `Solid`. The default is all kinds, so add-ins that were built before still load.
- `IBrushProperty.NamedColors` are the colors that a property takes by name, shown in the resource tab with their color. Windows Forms
  answers its system and known colors there, and `Solid | Resource` for the kinds; the choice of `Highlight` writes the name.
- Each complete change (a click, a typed value, the end of a drag) goes to the designer at once and is one undo step.
- The grid builds its rows anew after an edit. The open area outlasts that, with its hue and its selected stop: it remembers the
  brushes it has sent and takes one that comes back as its own. Any other brush, as after an undo, makes a new area.

### Pane targeting: activate-design and switch-to-source

Because the three pads no longer depend on which pane has focus, the per-designer DevFlow actions
that move focus are retargeted commands, not navigation:

| Action | What it actually does |
|---|---|
| `od.<designer>.activate-design` | Makes the already-visible Design pane the active view: document/save authority and the target a Toolbox drop is delivered to. No load is triggered and no pane is hidden. |
| `od.<designer>.switch-to-source` | Makes the already-visible Source pane the active view, i.e. the text-editing and drop target. Same non-effect on the pads and on the designer load. |

The Forms backend still documents its pair as "which re-loads the current source into the
designer" because its `SwitchView` path does re-enter `LoadInternal`; the WPF and WinUI actions are
the ones that were reworded. Prefer `od.<designer>.toolbox.query-item-bounds` (which does not
activate anything) when a test only needs toolbox row coordinates.

### Machine-wide devices and the Device Manager (2026-11-03)

Designers that preview on a simulator or emulator (MAUI today; Uno and others later) share one device layer instead of each
keeping its own list. It lives in `Designer.Shell/Devices` (no UI, no SDK dependency) and `Designer.Presentation` (the controls).

- **Model.** `Device` is a machine device: `Platform` (Host, IosSimulator, AndroidEmulator), `Id` (`host`, `ios:<udid>`,
  `android:<avd>`), family, runtime, `State` (Unknown, Shutdown, Booting, Booted). `ModelKey` is the runtime-independent name
  (`ios:<slug>`), which is what favorites and recents store so they survive a runtime upgrade. A designer's own notion of a
  preview target (MAUI: device + orientation) sits above it.
- **Providers.** One `IDeviceProvider` per platform lists devices and says why it cannot (`Unavailable`). iOS Simulator
  (`IosSimulatorProvider`, `xcrun simctl`) is built in; Android registers `AndroidDeviceProvider` from the Android Device
  Manager add-in at startup. `DeviceService.Default` refreshes them concurrently with a per-provider timeout and raises
  `Changed` only when the list differs. The iOS family comes from the device type identifier, not the name, because users name
  their own simulators.
- **Management capabilities** are optional interfaces on a provider: `IDeviceManagement` (start, stop, delete),
  `IDeviceCreation` (models, runtimes, create) and `IExternalDeviceCreator` (a platform whose creation is its own window; Android
  opens the AVD editor). A new platform implements only what its tooling supports. Safety rules worth keeping: Android reports
  `Unknown`, and refuses to delete, whenever adb is installed but cannot say what is running or sees an emulator it cannot
  identify (offline/booting), so a running AVD is never removed. A model newer than a runtime cannot be created
  ("Incompatible device"); `RuntimeOption.Supports` carries simctl's `supportedDeviceTypes` so the form only offers valid pairs.
- **Preferences.** `DevicePreferences` holds favorites (ordered), the last five used (recents) and hidden ids; one
  `DevicePreferencesStore` (user settings `Designer.Devices.*`) serves every designer and raises `Saved` so open designers re-read
  it. A hidden device is not selectable anywhere, DevFlow included.
- **Controls.** `DevicePickerBar` (chip, favorite toggle, quick strip, searchable grouped popup with same-model runtimes folded,
  "Manage devices..." footer) and `DeviceManagerDialog` (list with state, start/stop/delete, hide/show, create, environment
  strip, 5 s poll). The dialog is only a window over `DeviceManagerModel`, which decides row actions and routes them to the
  provider, so the logic is unit-tested without a window.
- **Session progress.** `DesignerSession` is a thread-safe phase tracker (Idle, Preflight, ProvisioningDevice, BootingDevice,
  InstallingHost, LaunchingHost, Connecting, Rendering, Ready, Stale, Failed with the stage and a plain reason).
  `DesignerSessionSteps` maps it to four card rows and `SessionOverlay` lays that card over the canvas with Cancel, Retry and a
  fallback button. A designer that abandons a start (target switch, retry, Cancel) must invalidate that connection (MAUI uses a
  generation counter) so a late host is disposed instead of adopted.
- **Tests.** `OpenDevelop.Base.Tests`: `DeviceCatalogTests`, `DevicePreferencesTests`, `IosSimulatorProviderTests`,
  `IosSimulatorManagementTests`, `AndroidDeviceProviderTests`, `AndroidEmulatorProcessTests`, `AndroidDeviceSafetyTests`,
  `DeviceServiceTests`, `DeviceManagerModelTests`, `DesignerSessionTests`, `DesignerSessionStepsTests`. The dialog and overlay
  have no pixel tests; the MAUI add-in's integration journeys exercise them under LibreWPF with the real tools. Design rationale
  and the MAUI-specific parts: `MAUI-Designer/opendevelop-addin/docs/design.md`.

### Observability and acceptance

Every designer status endpoint exposes backend, pool key, host PID, session id, document id, pool
generation, active lease count, connection state, recovery count, document version,
requested/rendered revision, pending-frame state, toolbar capabilities and pad-hosting state.

This round is complete only when automated tests prove:

- two compatible documents share a PID but have distinct document ids;
- edits, undo/redo, selection, Properties, Outline, Toolbox and saves remain isolated;
- closing one document does not affect its sibling;
- close/reopen during idle grace reuses the PID, and final idle expiry terminates it;
- forced termination creates one replacement and restores every open document;
- explicit restart restores all siblings and their unsaved designer edits;
- rapid edits never display an older frame after a newer frame;
- GTK has one host/renderer and no `GtkRenderHelper` or `gtk4-builder-tool` render child;
- saved GTK XML validates and GTK/MewUI fixtures compile after edits;
- lifecycle mechanics have backend-independent unit tests and each backend retains a real
  workbench integration test covering pads and persistence.

Tests use semantic state and process inspection, never OS screenshots. xUnit v3 tests run through
`dotnet run --project ... --` as required by the repository test-runner instructions.

---

# Part I — The OOP visual designer architecture

## Why out-of-process

A visual designer must load the project's real runtime assemblies — the WinForms controls, the
WPF/Silverlight-style `DesignSurface`, the WinUI/Uno page — to render a faithful surface and to
apply designer gestures (move, resize, set property) to real objects. Loading those assemblies
into the IDE process is dangerous and fragile:

- a misbehaving control (constructor exception, static state, `Application` assumptions) can
  take the whole IDE down;
- runtime assemblies can conflict with the IDE's own WPF/WinForms stack (the macOS Libre*
  shims are especially sensitive);
- a full rebuild invalidates every loaded type, so the model must be discarded and rebuilt —
  in-process that means a fragile "unload everything" dance (ALC reload, WPF `Application`
  teardown, …).

The OOP architecture removes all of that from the IDE:

```
┌──────────────────────────── OpenDevelop (host) ────────────────────────────┐
│  Workbench tab (DesignerViewContent / WpfViewContent / WinUIXamlView)      │
│    ├─ source buffer (authoritative document, undo/dirty/save)              │
│    ├─ DesignerCanvas shell (toolbar: zoom/fit/grid/theme/size)             │
│    │    └─ ContentHost → per-backend surface control                       │
│    │         ├─ DesignFramePresenter (the rendered frame Image)            │
│    │         ├─ SelectionAdornerLayer (selection outline + resize handles) │
│    │         └─ per-backend gesture code (mouse/Preview/Thumb)             │
│    └─ pads: Properties (Xceed), Document Outline, Toolbox                  │
│         │                                                                  │
│         │  StreamJsonRpc over loopback TCP + random token                  │
│         ▼                                                                  │
└─────────┐──────────────────────────────────────────────────────────────────┘
          │
┌─────────▼──────────────────────────── child / surface host ────────────────┐
│  dotnet exec <host.dll> --port N --token T [--runtimeconfig … --depsfile …]│
│  ── real runtime objects live here only ──                                 │
│  WinForms  : DesignSurface + SnapshotDesignerLoader (LibreWinForms)        │
│  WPF       : XamlDesignContext + DesignItem + ProGPU headless renderer     │
│  WinUI/Uno : Uno Platform page + XamlReader + layout/render pipeline       │
│  - parses/loads the document snapshot                                     │
│  - renders frames (PNG / BGRA)                                            │
│  - owns hit-testing, selection, gestures, undo during visual editing      │
│  - flushes edits back as versioned source edit sets                       │
└────────────────────────────────────────────────────────────────────────────┘
```

The three backends independently arrived at the same shape:

| Aspect | WinForms | WPF | WinUI/Uno |
|---|---|---|---|
| Runtime objects in IDE process | removed | removed (2026-08-17/18) | removed |
| Transport | StreamJsonRpc, loopback TCP, auth token | same | same |
| Document authority | parent-owned, versioned snapshots | parent-owned XAML buffer | parent-owned XAML buffer |
| Surface | PNG frame + hit-test | BGRA frame + GPU hit-test | PNG/BGRA frame + hit-test |
| Stable identity | component names | `x:Name` + tree path | `x:Name` + tree path |
| Child-owned gesture/selection | yes | yes | yes |
| Toolbox catalog | child-side discovery | child-side reflection (IDE side still feeds dlls) | child-side reflection catalog |

The consequence: the shell-side work — document tabs, surface presenter, selection/outline/
properties/toolbox pads, undo, save, crash recovery — is almost identical regardless of which
runtime renders the surface, and OpenDevelop owns that shell once
(`DesignerCanvas`, `DesignViewport`, `DesignFramePresenter`, `SelectionAdornerLayer`,
`GridlineOverlay`, `SnapGuideCalculator`, `DocumentOutlineControl`, `IDesignHostClient`), treating
each backend as an adapter.

## Scope and non-goals

In scope:

- The wire contract between the OpenDevelop designer canvas and a design host process.
- Identity, versioning, and stale-operation rules shared by all backends.
- The DTO shapes for document, model, surface, properties, toolbox, outline, diagnostics,
  commands, and lifecycle.
- Launch/authentication/handshake/shutdown and failure recovery rules.
- The adapter seam (what a backend must provide to use the shared canvas).

Out of scope (each is owned by the runtime technote or a later phase):

- The internal designer engines (`DesignSurface`, `XamlDesignContext`, `XamlReader`,
  `SnapshotDesignerLoader`, ProGPU pipeline, …) — they stay in the child.
- An in-process profile — it is a legitimate backend (the retired ProGPU profile was one),
  but the common canvas only requires the adapter to implement the contract.
- HWND/child-window presentation — the contract is presentation-neutral; frames are the
  baseline, and a native presenter, if adopted, is one presenter implementation.
- A host-side design-tool extension SDK (`.designtools.dll`-style extensibility).
- Security sandboxing of project code — isolation is reliability, not a trust boundary.

## Terminology

- **Host** (OpenDevelop side): owns buffers, dirty state, save, the pads, and the presenter.
- **Child / design host / surface host**: the process that owns the real runtime objects, the
  design surface, and the gesture engine. One child may own several documents over its life.
- **Session**: one child process, authenticated and version-negotiated. Its lifetime is
  bounded by compatible (project, TFM, architecture, project-code mode).
- **Document**: one designable source document (`.xaml`, `.cs`+`.Designer.cs`+`.resx`,
  `.vb`+`.Designer.vb`+`.resx`) plus its supporting files.
- **Generation**: a per-document counter that increments on every child-side reload of the
  document. All runtime-bound IDs are only meaningful within one generation.
- **Element ID**: the stable handle to a runtime object, valid inside one document generation.
  The child maps it to the live object; the host only ever passes it back.

## Transport, authentication, and handshake

Transport is StreamJsonRpc (JSON-RPC 2.0) over loopback TCP, exactly as all three shipped OOP
hosts do. A future shared-memory or named-pipe transport is allowed only behind the same
contract; nothing in the DTOs assumes a particular pipe.

Launch sequence (host side):

1. Host creates a `TcpListener` on `127.0.0.1:0` and a random 32-byte token.
2. Host starts the child with `dotnet exec [--runtimeconfig <project>.runtimeconfig.json]
   [--depsfile <project>.deps.json] <host.dll> --port <port> --token <token> [--appbin <bin>]`.
   The child connects back; the token is compared in `initialize` (never logged).
3. Child sends `initialize` → `HostHandshake { ProtocolVersion, Runtime, RuntimeVersion,
   ProcessId, Capabilities }`.
4. Host verifies `ProtocolVersion` equals the contract version and `ProcessId` matches the
   process it spawned; otherwise it kills the child and reports an incompatible-runtime
   diagnostic. (WinUI/Uno deliberately skips the version check today — see Part II.)
5. The contract is additive: unknown optional fields are ignored; unknown enum values are
   rejected with both sides' supported ranges in the error.

Every request after `initialize` carries an envelope (see §Identity and versioning). The child
target may be a plain class with `[JsonRpcMethod]` names; the host side is the `IDesignHostClient`
seam described below.

## Session and lifecycle methods

| Method | Direction | Purpose |
|---|---|---|
| `initialize` | child → host | handshake (token, protocol/runtime version, PID, capabilities) |
| `session/open` | host → child | open a document from a snapshot; returns `SessionState` |
| `session/update` | host → child | deliver a new snapshot (source edit, external change) |
| `session/flush` | host → child | commit current state back to host as an edit set |
| `session/close` | host → child | close the current document (release runtime objects) |
| `session/restart` | host → child | reset the child to a clean state (used after rebuild/`generation` bumps) |
| `design/command` | host → child | execute a named design command (see §Commands; read as "the discrete named RPCs a backend needs", not a literal generic verb — see Part I §Commands) |
| `design/set-property` | host → child | set a property on an element |
| `design/reset-property` | host → child | reset a property to its default |
| `design/set-event` | host → child | bind/clear an event handler |
| `design/hit-test` | host → child | map surface coordinates to an element |
| `design/add-element` | host → child | insert a new element under a parent (toolbox drop) |
| `design/set-bounds` | host → child | move/resize an element |
| `design/delete-elements` | host → child | remove elements |
| `design/apply-layout` | host → child | alignment/spacing/format operations |
| `design/set-bounds-batch` | host → child | move/resize several elements atomically (alignment, group placement) |
| `design/set-z-order` | host → child | reorder an element among its siblings (front/forward/backward/back); returns `MovedElementId`, since WPF ids are tree paths |
| `design/wrap-elements` / `design/unwrap-element` | host → child | wrap siblings in a new Canvas/Grid/Viewbox, or unwrap a Grid/Canvas keeping its children |
| `design/set-items` | host → child | replace a list control's plain items (string `Items`) or a TabControl's page headers |
| `design/set-brush` | host → child | replace a Brush property with a solid, linear/radial gradient or `{StaticResource}` brush |
| `design/set-binding-path` / `design/set-binding-delay` / `design/set-binding-text-option` / `design/set-binding-converter` / `design/set-binding-validation-option` / `design/set-binding-notify-on-validation-error` | host → child | edit an existing Binding through its nested design item (path, Delay, StringFormat/FallbackValue/TargetNullValue, Converter resource, validation options) |
| `design/query-grid-guides` / `design/split-grid-track` / `design/set-grid-track-size` / `design/set-grid-track-unit` | host → child | read a Grid's measured tracks, split a track, set a track's size or its unit (Pixel/Star/Auto) |
| `design/set-design-time-flag` | host → child | set/clear a design-time-only flag (`d:IsHidden`, `d:IsLocked`) - the Outline's eye/lock toggles |
| `design/add-menu-item` / `design/add-strip-item` | host → child | append an item under a Menu / StatusBar / ToolBar ("Type Here" insertion node) |
| `design/hit-test-popup` | host → child | map surface coordinates to an item inside an open popup |
| `design/rename` | host → child | rename an element (updates source + identity) |
| `design/theme` | host → child | switch design theme by name (Light/Dark default; WPF uses embedded `themes/*.xaml` names, WinUI the app's ThemeDictionaries keys) and re-render |
| `design/render` | host → child | produce a frame (on demand) |
| `design/export-png` | host → child | render to a PNG file (diagnostics/tests) |
| `app/resources` | host → child | supply App.xaml/merged-resource content |
| `ping` | host → child | liveness probe |
| `shutdown` | host → child | bounded graceful shutdown |
| `host/exited` | child → host | notification that the child exited (fault or clean) |

Notifications from child to host (`session/changed`, `design/dirty`, `diagnostics/updated`)
carry document/session identity and are coalesced; they never carry the full model.

## Identity and versioning

Every host→child operation carries:

```text
SessionId          — identifies the child process (host-chosen GUID).
DocumentId         — identifies the document within the session.
Generation         — per-document reload counter.
BaseVersion        — the document version the host believes is current.
```

Rules:

- `SessionId`/`DocumentId` are opaque strings; they are stable for the child's life.
- `Generation` increments whenever the child rebuilds its model from a snapshot (load, theme
  reload, restart). All element IDs, selection, undo state and cached model tokens are invalid
  across a generation change; the host must drop its proxies and re-query.
- `BaseVersion` is the host's authoritative document version. The child rejects any operation
  whose `BaseVersion` is not the version it last accepted, with `StaleVersion` error including
  the child's current version. The host then re-sends a fresh snapshot (`session/update`) and
  re-runs the operation.
- A `session/flush` carries the same `BaseVersion`; the returned `EditSet` is applied only if
  the host's document is still at that version, atomically and through the normal undoable
  document path. The child never writes files.
- Version increments happen on the host whenever it accepts new source (host edit, accepted
  child edit, external change). Version is a `long`, monotonically increasing per document.

## Document ownership modes

Two things are easy to conflate: who owns the **file** and who owns the **editing model** (the
thing that turns "move this button up" or "set this property" into new source).

**The file is always the host's.** Saving is always `flush → apply → normal save` (below); dirty
state and the save belong to the IDE in every backend. Visual Studio does the same in both of its
out-of-process designers.

**The editing model is chosen per backend**, by the form of the document - not by the UI framework
as such - and by hard constraints:

1. *Is the document declarative text the IDE can edit correctly without the runtime?* (XAML,
   GtkBuilder `.ui` and MewUI `.mxaml`: yes. WinForms `InitializeComponent`: no - it is code only the
   target runtime's serializer produces.)
   - Yes → prefer the **host model**: the IDE edits the text; the child renders and reports the
     element tree, layout and property metadata. This is Visual Studio's XAML *surface
     isolation*: the designer and its `ModelItem` tree run in devenv, "only user code and control
     libraries are loaded in a separate process", and live values reach the IDE as serialized
     proxies. Formatting is preserved exactly, a child crash loses nothing, and there is one undo
     history with the text editor.
   - No → the **child model**: the IDE sends `design/*` mutations, the child applies them to the
     runtime model and `session/flush` returns the source. This is Visual Studio's WinForms
     out-of-process designer: real controls and the (Roslyn-based) serializer live in
     DesignToolsServer, which runs on the project's target runtime; devenv holds proxies.
2. *Does a hard constraint override (1)?* Licensing, or a runtime the IDE cannot reach. Then the
   child model is used even for text, and its obligations below must be met explicitly.

| Backend | Document | Model | Why |
|---|---|---|---|
| WinUI/Uno | XAML | host | (1) - Visual Studio's XAML split |
| WPF | XAML | child | historical; (1) would allow host |
| MAUI (out-of-tree) | XAML | child | (2): its editing model is GPL, the addin is MIT |
| WinForms | generated code | child | (1) - Visual Studio's WinForms split |
| MewUI | `.mxaml` XML | child | (2): the child owns the catalogue-validated MXAML model and renderer |
| GTK 4 | `.ui` XML | child | historical; (1) would allow host |

**Obligations of a child-model backend** (each needs a test, because each is where it loses to the
host model):

- *Formatting preservation*: an edit changes only what it edits - every other byte of the file
  (attribute order, whitespace, comments, unrelated elements) survives `session/flush`.
- *Crash safety*: an accepted edit survives a child crash - the host must be able to recover the
  document as of the last accepted edit, not the last save.
- *Version discipline*: a mutation against a stale `BaseVersion` is rejected, never merged.

**Measured (2026-09-28)** - one Properties-pad edit (`Content`/`Text` of one button), then save,
`diff` against the original file:

| Backend | Mode | Lines changed | Notes |
|---|---|---|---|
| WinUI/Uno | host | 1 (the edited value) | exact |
| MAUI | child | 1 (the edited value) | after `MinimalXamlWriter` (patches the original text); before, every save regenerated the file |
| WPF | child | **35** | every multi-line start tag collapsed onto one line, the edited attribute moved last, the trailing newline dropped, and an **empty `<Window.Resources>` / `MergedDictionaries` block inserted** that the page never had - fails the formatting obligation and writes content the user did not author. The injected block (and rewritten `pack://application:,,,/` URIs) came from the child splicing App.xaml resources into the page text before parsing; fixed 2026-09-29 by parsing the text untouched and relying on the parser's `Application.Current` fallback plus `SurfaceTypeFinder.ConvertUriToLocalUri`. The whole-document reformat was fixed the same day: `session/flush` now patches the parsed text (`MinimalXamlTextPatcher`, matching model elements to their source spans through `PositionXmlElement` line info), so a one-attribute edit changes one attribute; a full regenerate is only the fallback for a shape the patcher cannot express. Re-measured on LibreWPF via DevFlow (Properties pad `Content` edit + save of `LibreWpfSample/MainWindow.xaml`): **1** line |

MAUI also meets crash safety: every accepted edit is flushed at once, and a host that dies is
restarted and reopened on that text (its integration journey kills the host mid-session and
checks nothing is lost).

**In both modes the child reports property metadata** (kinds, choices, events), because only it
has the real types - the same reason Visual Studio serializes live values across from the runtime
process.

## Document synchronization

The host is authoritative for the designed document and its supporting files (App.xaml,
`.Designer.cs`, `.resx`, merged dictionaries). A snapshot is a set of files:

```text
DesignerDocumentSnapshot {
  Version: long
  ProjectFileName: string
  TargetFramework: string
  Architecture: string
  ProjectAssemblyPath: string
  PrimaryFileName: string
  Files: [ { FileName, Kind ("Source"|"Designer"|"Resource"|"AppXaml"), Text, Base64 } ]
  Language: "CSharp" | "VisualBasic" | "" (XAML backends leave it empty)
  ProjectCodeMode: "Enabled" | "Disabled"
}
```

- `session/open` loads a snapshot. `session/update` delivers newer text for any file; the
  child re-parses/re-materializes and returns a fresh `SessionState` (diagnostics included).
- Invalid intermediate text must not destroy the last good surface: the child keeps the last
  accepted model, reports diagnostics for the pending text, and only swaps the surface when a
  valid reload succeeds.
- `session/flush` returns:

```text
DesignerEditSet {
  BaseVersion: long
  Files: [ { FileName, Kind, Text, Base64 } ]
  GeneratedFiles: [ { FileName, Kind, Text } ]   // e.g. a newly created event-handler partial
}
```

  The host applies `Files` and `GeneratedFiles` atomically at `BaseVersion`, marks the
  document dirty, and increments its version. A stale flush fails without a partial save.
- The host never trusts the child's model for saving; save is always `flush → apply → normal
  save`.

## Model: element tree, stable IDs, and selection

The model the host receives is a neutral tree, not runtime objects:

```text
ElementNode {
  Id: string                       // generation-scoped stable handle
  Name: string?                    // x:Name / component name (may be null)
  Type: string                     // CLR type name or metadata name; never a System.Type
  X, Y, Width, Height: double      // root-surface coordinates (DIPs)
  Path: string                     // child-index path from root ("0,2,1")
  IsDesignable: bool               // false for template parts / non-source nodes
  Children: [ ElementNode ]
}
```

- `Id` is the only thing that crosses back into the child. The host never constructs a target
  type, never receives a `Type`, `object`, `DependencyProperty` or converter.
- A pick (surface click) maps through the child's own hit-testing to the innermost element;
  the child returns `HitTestResult { Chain: [ElementNode], PickPath: string }`. The host maps
  the chain/path back to source (auto-naming an unnamed element where the runtime supports it,
  as the WinUI adapter already does), and selects via `Id`.
- Selection lives in the child; the host's pads project it. There is exactly one selection
  state machine (child-owned). Selection changes arrive as notifications with the selected
  `Id`s; the host never runs a competing selection model.

## Property and event values

Property transport is a tagged value, never arbitrary polymorphic CLR serialization:

```text
PropertyValue {
  Kind: "Null" | "Boolean" | "String" | "Number" | "Enum" | "Point" | "Size" |
        "Rect" | "Thickness" | "Color" | "Brush" | "Uri" | "Xaml" | "Reference" |
        "ReadOnly" | "Unsupported"
  Text: string            // invariant text; child converts to the target type
  Display: string         // for the pad; may be empty
}
```

- The child owns conversion and materialization through its target converters/serializers.
- Reference-like values (bindings, resources) travel as constrained XAML text or as a
  stable reference descriptor; the host never resolves them.
- `PropertyDescriptor { Name, DisplayName, Description, Category, TypeName, Kind,
  IsReadOnly, ShouldSerialize, IsEnum }` flows with the model for the Properties pad.
- Events flow as `EventDescriptor { Name, Category, HandlerTypeName, Handler }`; bindings are
  set/cleared through `design/set-event` and generate handler stubs in `GeneratedFiles`.

## Surface and rendering

Frames are the baseline presentation:

```text
RenderFrame {
  Sequence: long
  Width, Height: int
  Dpi: double
  Format: "PNG" | "BGRA8"           // WinForms: PNG via WIC; WPF/WinUI: BGRA8 (WIC-free)
  Data: string                      // base64 (deflate-compressed for BGRA)
  RenderMs: double
}
```

- Frames are produced on demand, not streamed continuously. The host drops stale sequences
  and applies backpressure; one slow client must not queue unbounded frames.
- The viewport is host-owned; the child measures/arranges at that viewport and returns the
  frame plus a fresh element tree.
- `Dpi` is the number of pixels for each unit of the design. The WPF and the portable Windows Forms host take it from the
  last optional `design/render(scale, editScale)`, a whole number from 1 to 4, and use less for a design of more than 16 million
  pixels or 8192 on a side (`DesignerRenderScale`); all places stay in units of the design. `SharpZoom` of the canvas asks
  for it 250 ms after the last step of a zoom, and again when a restarted host has forgotten it. Microsoft's Windows Forms
  host answers without a picture, which ends the asking: its controls draw themselves in pixels of the screen.
  The scale of the screen counts too: `scale` is for the zoom times the pixels of the screen for a unit, `editScale` for the zoom
  alone. The frames of edits use `editScale` and come fast; 250 ms after the last one `SharpZoom` asks for the sharp frame again.
  A selection in the Windows Forms host keeps the sharp scale.
- A future shared-memory BGRA transport is an optimization behind the same `RenderFrame`
  shape (the `Data` field becomes a handle); the contract does not require it.
- The host's canvas presenter only knows `RenderFrame` + `ElementNode`. Any native presenter
  (HWND island on Windows, etc.) is an adapter-side presenter, not a second protocol.

### Native-window / direct-present transport (future DDP mechanism, from the Stride work)

The baseline is image frames (`RenderFrame`, above). A complementary mechanism — validated end to
end for Stride's windowed game viewport running inside OpenDevelop/LibreWPF (see
`stride-game-studio.md` (now in the Stride repo: `<stride>/sources/tools/Stride.OpenDevelop.AddIn/stride-game-studio.md`): "Composition-bridge probes", "fusion milestone 3")
— removes the pixel transfer entirely: the design host owns a *native* GPU window and presents
directly to it, and that window is embedded into the host IDE window via a native composition
bridge. The GPU never crosses to the CPU, and the host never builds a bitmap.

How it generalizes:

1. The design host creates its OWN top-level native window with a graphics-API surface
   (Stride/SDL + `CAMetalLayer`; the Windows equivalent is an HWND-backed swapchain, Linux a
   GTK/x11 or EGL surface) and renders straight into it. This is NOT headless-render + CPU
   readback — that path was measured unviable (leaking/crashing GPU→CPU copy on MoltenVK).
2. The host extracts that window's native handle (`SDL_GetWindowWMInfo` → `NSWindow`) and embeds
   it over the host IDE's viewport placeholder element. On macOS the proven bridge is Cocoa
   `addChildWindow:` — deliberately NOT handing SDL a raw foreign `NSView` (the layer-class
   mismatch makes MoltenVK deref-null and segfault). Windows/Linux equivalents are an
   HwndHost/set-parent island and a GTK-native-view embed.
3. The overlay is pinned to the placeholder element's on-screen rect on every layout change
   (`setFrame:display:` on macOS — the same "keep a foreign render surface visually pinned to a
   WPF layout rect" responsibility an `HwndHost` would carry). Anchoring to the window's CONTENT
   area (not the full frame) keeps it aligned with the document content regardless of title-bar
   height, and `NSWindowStyleMaskBorderless` strips the title bar and rounded corners.

Protocol consequence: the RPC transport (model, element tree, input, commands, undo) is
UNCHANGED — this is a *presenter* swap, not a new protocol. `RenderFrame`/`Surface`
(`design/render`, `design/export-png`) remain for diagnostics/tests and as the fallback; a native
presenter becomes the primary path where the host platform supports it. This is the concrete,
validated instance of the note above ("a native presenter is an adapter-side presenter, not a
second protocol").

Known shape and limits carried from the validation:

- Embedding is platform-specific (macOS `addChildWindow`; Windows HwndHost; Linux GTK/x11 embed).
- The overlay is a child window pinned to the element rect: it reads as docked and tracks the host
  window, but is clipped only by the host window frame (not by doc-pane/tab bounds) and can't
  follow an element undocked to a separate window. True fusion — compositing the GPU surface into
  the host's own composition tree — is a harder, still-open bridge.
- The native engine's swapchain must not re-negotiate on every present (the Stride viewport churns
  ~70–300 swapchain recreations/s; "settle after resize" is the follow-up perf item).
- The child needs its native runtime + GPU-driver payload locatable (macOS: `libSDL2` + MoltenVK
  via `DYLD_LIBRARY_PATH` / `VK_ICD_FILENAMES`; see the launch-requirement note in
  `<stride>/sources/tools/Stride.OpenDevelop.AddIn/stride-game-studio.md`).

## Input

Input is forwarded as normalized events, expressed in design DIPs:

```text
InputEvent {
  Kind: "PointerDown" | "PointerMove" | "PointerUp" | "KeyDown" | "KeyUp" | "Wheel"
  X, Y: double
  Button: "Left" | "Middle" | "Right" | "None"
  Modifiers: "None" | "Shift" | "Control" | "Alt" | ...
  Key: string
  Timestamp: long
  PointerId: long
  Dpi: double
}
```

- Hit testing, capture, gesture state, placement, adorners and selection remain child-owned.
- The host forwards raw input; it does not interpret gestures.

## Toolbox, outline, diagnostics

- **Toolbox catalog**: `initialize`/`GetCapabilities` returns a neutral catalog:
  `ToolboxItemInfo { Name, DisplayName, Category, Template, XamlNamespace, TypeName }`. The
  child builds it by reflecting the *loaded* runtime assemblies. The host never inspects
  project assemblies (WPF is the remaining exception — see Part II).
- **Project-defined toolbox types are a required capability, not a workflow-only feature**:
  the parent supplies the managed project output and any already-resolved reference paths in the
  document snapshot; the child loads or resolves those assemblies inside its own process and
  contributes safe constructible types to the same catalog. The eligibility predicate is backend
  specific: CoreWF uses `Activity`, WinForms uses `Control`/designable `Component`, WPF uses
  `FrameworkElement`, WinUI/Uno uses `FrameworkElement`, and source-native GTK/MewUI backends use
  their respective widget/control metadata. Entries must retain an assembly-qualified `TypeName`
  (or markup `Template`) and a `Project`/`Referenced` category so a drop can materialize the exact
  type without IDE-side reflection. A stock-only fallback catalog is permitted only when no usable
  project output exists. When `ProjectCodeMode` is `Disabled`, the child must omit every
  project/reference-derived entry and must not load any project assembly.
- Parent adapters must not invoke MSBuild reference resolution synchronously while opening a
  designer. They may pass copy-local managed DLLs already beside a built output as
  `ReferencedAssemblyPaths`; WPF, WinForms and Workflow use this fast path so referenced custom
  controls and activities are discoverable without freezing the workbench. A usable referenced
  library can also be the child load-context root when the project output has not been built yet.
- A toolbox drop is `design/add-element { ParentId, ToolboxItem, X, Y, BaseVersion }`; the
  child materializes and returns the new `SessionState`.
- **Document Outline**: the shared `DocumentOutlineControl` (`ICSharpCode.SharpDevelop.Widgets`)
  shows the design document's element tree from `DesignerSessionState.Tree`
  (`DesignerElementNode`, name + gray type, per-node context menu via `ContextMenuFactory`).
  Selection is bidirectional but single-authority: picking a node routes into the surface's
  normal selection path (one selection concept), and surface/Properties selection mirrors back
  into the control.
- **Diagnostics**: `Diagnostic { Severity, Message, Line, Column }` accompany every
  `SessionState` and arrive as notifications. The host routes them to the Error List /
  Message View (line-navigable) when available, and to the surface status control otherwise.

## Commands and undo

Stable command IDs (`Undo`, `Redo`, `Cut`, `Copy`, `Paste`, `Delete`, `SelectAll`,
`BringToFront`, `SendToBack`, `Align*`, `Size*`, `Spacing*`, …) execute child-side; the host
maps its standard Edit/Format commands to the common IDs; an adapter maps IDs it does not
support to `UnsupportedCommand` and the host disables the corresponding pad items.

In practice both shipped backends use **discrete named RPCs** (`design/rename`,
`design/add-element`, `design/set-z-order`, …) rather than a generic dispatcher, so
`design/command` in the method table reads as "whatever discrete named RPCs a backend needs",
not a literal generic verb.

- Undo/Redo live with the host, as whole-document snapshots: before each accepted designer edit
  the host keeps the document text it replaces (from its own model, or `session/flush` in the
  child-model mode below), and undo/redo restore a snapshot with `session/update`. This is correct
  in both ownership modes and keeps one history with the text editor (the WPF, WinUI and MAUI
  designers all do this). Dirty state follows an *accepted* document change.
- A source reload (`session/update`) that did not come from undo/redo establishes a
  designer-history boundary.

## Failure, restart, and safe mode

Host state machine: `Starting → Running → { Unresponsive, Crashed } → Restarting → Running |
Disabled`.

- Interactive calls use short timeouts; initial load/build/resource operations use longer,
  separate limits.
- A timeout/disconnect/crash leaves the last frame visible under a diagnostic overlay, releases
  pending calls, and offers: restart; disable project code (safe mode); open source; view child
  log. It never blocks or exits the IDE.
- One automatic restart is reasonable; a repeated immediate crash stops the loop and shows the
  options above.
- Safe mode is part of the runtime key and the protocol from the beginning (`ProjectCodeMode:
  "Disabled"`); the child renders metadata/XAML placeholders instead of project-defined types.
- Closing the last compatible document requests bounded `shutdown` and then kills a leaked
  child.
- Restart reconstructs state solely from host-owned source and project context — never from
  hidden child state.

## The host-side adapter seam

OpenDevelop-side code depends only on `IDesignHostClient`
(`src/Main/Designer/Designer.Remote/IDesignHostClient.cs`) — that file is the single source of
truth for this contract.

- **Core interface**: lifecycle (`ProcessId`, `IsAlive`, `ChildLog`, `SessionId`, `DocumentId`,
  `HostExited`, `PingAsync`, `ShutdownAsync`, `TerminateHost`), document
  (`OpenAsync`/`UpdateAsync(DesignerDocumentSnapshot)`, `FlushAsync(baseVersion)`), and mutations
  (`SetPropertyAsync`/`AddElementAsync`/`DeleteElementsAsync`/`RenameAsync`, every one keyed by
  `baseVersion` first). Every backend must implement all of it.
- **Optional capability interfaces**, feature-detected per backend: `IDesignHostPropertyReset`,
  `IDesignHostEventBinding` (Forms, Uno, GTK and MewUI implement it; WPF intentionally does not),
  `IDesignHostBounds` (Forms, WPF and Uno), `IDesignHostHitTesting` (Forms, WPF, Uno and GTK),
  `IDesignHostDefaultEvent`, `IDesignHostLayout` (WinForms implements these — a markup runtime has
  no defaults model or absolute-position layout commands to back them); `IDesignHostTheme`,
  `IDesignHostExport`, `IDesignHostAppResources` (WinUI/Uno implements these). The host disables
  the matching pad UI when a backend doesn't implement one, per DDP's "unsupported command" rule.
- **Close is explicit for shared hosts**: the handshake is owned by `DesignerHostProcessClient`
  (shared base, run during `StartAsync`). Backends that can host multiple documents in one child
  expose `session/close { documentId }` internally and keep the public `IDesignHostClient.Dispose`
  contract as the document-close operation. Rendering is not a separate public call on either
  backend — frames come back inside `DesignerSessionState.Render`.
- **`AddElementAsync` takes both `DesignerToolboxItemInfo item` and `proposedName`** — a CLR-type
  backend (WinForms, and eventually WPF) must be told the new component's name via `proposedName`
  and reads `item.TypeName`; a markup backend (WinUI/Uno) derives the name from the parsed
  `item.Template` and ignores `proposedName`.

Each backend supplies:

- the child process/launcher (`dotnet exec` with the project's runtimeconfig/deps, or the
  bundled child for fixture profiles);
- the DTO mapping between this contract and the backend's engine;
- the `SessionState`/`ElementNode`/property projections;
- framework detection and runtime selection (which document opens which adapter).

The shared canvas (`DesignerCanvas`, presenters, pads) never references a runtime type.

## End-to-end sequences

### Open a document

```text
Host                              Child
  |  spawn + token                  |
  |<---------- initialize ----------|  (verifies token/version)
  |  session/open {snapshot v0} --->|
  |<---------- SessionState --------|  (tree + diagnostics + first render on demand)
  |  (present surface, populate pads)
```

### Source edit → refresh

```text
Host                              Child
  |  (user types; host bumps to v1) |
  |  session/update {v1} --------->|
  |<---------- SessionState --------|  (last good surface retained on parse failure)
```

The WPF designer does this 500 ms after the last key while the source is the active half of a split document
(`TypedSource`). Text that is no XML is not sent. When the host refuses a text, or finds an error that the shown design did
not have, the last good text is sent again, because the host keeps only one document.

### Visual edit → source

```text
Host                              Child
  |  design/set-property {v1} ---->|
  |<---------- SessionState --------|  (child mutated, XAML re-serialized)
  |  session/flush {v1} ---------->|
  |<---------- DesignerEditSet -----|  (BaseVersion v1)
  |  apply atomically, mark dirty, bump to v2
```

### Rebuild / generation change

```text
Host                              Child
  |  session/restart ------------>|
  |  session/open {fresh snapshot, Generation+1} -->
  |<---------- SessionState --------|  (old IDs invalid; host re-queries)
```

---

## Dialect ownership: which designer owns a `.xaml` file

`DisplayBindingService.AttachSubWindows` attaches **every** secondary binding whose `CanAttachTo`
returns true - no priority, no mutual exclusion. The WPF binding used to claim any `.xaml` it could
not prove was WinUI/Uno, so an unforeseen dialect (MAUI's `ContentPage`, …) got two Design tabs.
Ownership is therefore declared at runtime, so an out-of-tree designer needs no edit here:

- `XamlDialectRegistry` (`Base/Project/Src/LanguageServices/Xaml/XamlDialectRegistry.cs`) maps an
  open **string** dialect key (`XamlDialectKeys.Wpf`/`WinUI`/`Uno`, or an addin's own, e.g.
  `"Maui"`, `"Workflow"`) to a `Matches(fileName)` predicate and an optional child-host assembly.
  `XamlFrameworkKind` and its switch sites are untouched; an out-of-tree dialect never joins that enum.
- A binding opts in by implementing `IXamlDialectDisplayBinding.Dialects`. `AttachSubWindows`
  skips such a binding when the file resolves to a dialect it does not list. Bindings that do not
  implement the interface are unaffected.
- **`ResolveDialect` returning `null` means "unclaimed" and filters nothing** - e.g. a WPF file
  whose project is not in the open solution must still reach the WPF designer.
- A throwing third-party matcher degrades to "unclaimed" instead of breaking the built-ins.
- `XamlDesignerHostSelector` consults the registry first but **keeps** its built-in
  `XamlRuntimeKind` switch: WPF and WinUI markup are each served by two hosts (LibreWPF vs
  Microsoft WPF, Uno vs Microsoft WinUI), so a dialect key never overrides the built-in isolation;
  only an out-of-tree dialect supplies its own host name.

- A registration may also supply `ToolsContent`, the Toolbox pad content for that dialect's files
  in the XAML **source** editor. `AvalonEditViewContent.ToolsContent` asks
  `XamlDialectRegistry.GetToolsContent` first and falls back to its built-in WPF/WinUI choice, so a
  MAUI file's Source tab offers MAUI controls (and a drag onto the markup inserts one) instead of
  WPF's; a throwing provider degrades to the built-in choice.

An out-of-tree designer registers from its own addin (CoreWF's `WorkflowDesignerDialect`,
MAUI's `RegisterMauiDialect`); see [addin-sdk.md](addin-sdk.md), "Startup hooks", for the three
constraints that registration hook must satisfy. Covered by `XamlDialectRegistryTests`
(`tests/OpenDevelop.Base.Tests`).

# Part II — The implementations

All backends converge on the same stack (the first three are runtime-rendering designers; the
last two are **source-model** designers — see "The source-model designers" below):

Designer integration-test builds explicitly invoke the GTK and MewUI addin projects. This is
intentional: their deployed assemblies live under the repository `AddIns/` tree rather than the
test runner output, so relying only on the host-app build can otherwise execute stale binaries.

| Layer | Shared project | WinForms | WPF | WinUI/Uno | MewUI | GTK 4 |
|---|---|---|---|---|---|---|
| Protocol DTOs + process lifecycle | `src/Main/Designer/Designer.Remote/` | `FormsDesignerHostClient` | `WpfSurfaceHostClient` | `UnoDesignClient` | `MewUIDesignerHostClient` | `GtkDesignerHostClient` |
| Geometry/rendering helpers | `src/Main/Designer/Designer.Presentation/` | used | used | used | real MewUI BGRA frame/bounds on macOS and Windows; model-only elsewhere | native GTK PNG + Gir.Core bounds/hit-test |
| Child-process bootstrap | `src/Main/Designer/Designer.Server/` (`DesignerChildHost`) | `DesignerChildHost.Run` | `DesignerChildHost.Run` + WPF main-thread dispatcher | own dispatcher pump | `DesignerChildHost.Run` | `DesignerChildHost.Run` |
| Canvas shell | `DesignerCanvas.cs` | `RemoteFormsDesignerControl` | `WpfSurfaceDesignerControl` | `UnoDesignSurfaceControl` | `MewUIDesignerViewContent` over `DesignSurface` | `GtkDesignerViewContent` over `DesignSurface` |
| Toolbox pad engine | `SharedToolbox.cs` | `WpfToolbox` facade | `WpfToolbox` facade | `WinUIXamlToolbox` facade | in-addin catalogue | in-addin catalogue |
| Child process | — | `FormsDesigner/Host/` | `WpfDesign.SurfaceHost/` | `WinUIXamlDesigner.UnoHost/` | `MewUIDesigner.Host/` (MXAML transforms) | `GtkDesigner.Host/` (GtkBuilder XML transforms) |
| DevFlow actions | — | `FormsDesignerDevFlowActions.cs` | `WpfDesignDevFlowActions.cs` | `WinUIXamlDesignerDevFlowActions.cs` | `MewUIDesignerDevFlowActions.cs` | `GtkDesignerDevFlowActions.cs` |

## The source-model designers: MewUI and GTK 4

Added 2026-08; the fifth and fourth backends respectively. They reuse the DDP transport,
handshake, and session lifecycle, but now split process and document ownership explicitly:
`MewUIDesignerHostClient` and `GtkDesignerHostClient` are lightweight per-document leases, while
their nested shared connection owns the single `DesignerHostProcessClient` child process. Every
RPC after open carries `documentId`; the child keeps a `documentId -> DocumentSession` map and
`session/close` removes only that document. This lets multiple windows of the same backend share
one host process without sharing editor state, version counters, native bounds or undo history.
They still have one architectural difference from the runtime-rendering designers that drives
everything else:

**the authoritative document is not a runtime object graph.**

- **MewUI**: the designer document is MXAML. The child process validates and transforms the
  `MxamlDocument` for every toolbox insertion, property/event edit, delete, rename and structural
  operation; build-time generation emits the C# layout partial. See
  [`mewui-designer.md`](mewui-designer.md) and [`mxaml.md`](mxaml.md).
- **GTK 4**: the document is GtkBuilder XML (`.ui`). The child validates and transforms the
  XML tree directly (`<child>/<object>/<property>`), preserving whitespace-free canonical form.

Consequences, all deliberate:

1. **Rendering stays backend-specific.** GTK uses native GTK snapshots; MewUI uses real MewUI
   offscreen frames and arranged bounds on macOS/Windows, and deliberately has no frame on Linux.
   The parent uses a model snapshot for pads and recovery in every case.
2. **Undo/redo lives in the child as whole-document snapshots**, matching the WPF backend's
   session-snapshot approach.
3. **Container validation is enforced in the child** (a `<child>` under a leaf widget, or a
   `.Children(...)` call on a non-container control, is rejected at edit time instead of
   producing documents the runtime refuses to load).
4. Deployment follows the standard Host layout (`AddIns/<Category>/<Name>/Host/`), so they are
   `OutOfProcessHost` kind for the addin-trim rules in `Directory.Build.targets`.

|---|---|---|---|---|
| Protocol DTOs + process lifecycle | `src/Main/Designer/Designer.Remote/` | `FormsDesignerHostClient : DesignerHostProcessClient, IDesignHostClient` | `WpfSurfaceHostClient : DesignerHostProcessClient, IDesignHostClient` | `UnoDesignClient : DesignerHostProcessClient, IDesignHostClient` |
| Geometry/rendering helpers | `src/Main/Designer/Designer.Presentation/` (`DesignViewport`, `DesignFramePresenter`, `SelectionAdornerLayer`, `GridlineOverlay`, `SnapGuideCalculator`) | used | used | used |
| Child-process bootstrap | `src/Main/Designer/Designer.Server/` (`DesignerChildHost` — the connect-back/JsonRpc/wait-for-shutdown boilerplate shared by WinForms and WPF children; Uno runs its own pump, see Part II) | `DesignerChildHost.Run` | `DesignerChildHost.Run` | own dispatcher pump |
| Canvas shell (toolbar/edge/theme/names) | `ICSharpCode.SharpDevelop.Widgets/Project/DesignerCanvas.cs` | `RemoteFormsDesignerControl : DesignerCanvas` | `WpfSurfaceDesignerControl : DesignerCanvas` | `UnoDesignSurfaceControl : DesignerCanvas` |
| Toolbox pad engine | `src/Main/Base/Project/Src/Gui/Pads/SharedToolbox.cs` (one ListBox + grouping/drag state machine, per-scope filter) | `WpfToolbox` facade | `WpfToolbox` facade | `WinUIXamlToolbox` facade |
| Child process | — | `FormsDesigner/Host/` (`DesignerHostService`, `SnapshotDesignerLoader`) | `WpfDesign.SurfaceHost/` (`WpfSurfaceHostService`, ProGPU headless render) | `WinUIXamlDesigner.UnoHost/` (`DesignHost`, Uno page runtime) |
| DevFlow actions | — | `FormsDesignerDevFlowActions.cs` | `WpfDesignDevFlowActions.cs` | `WinUIXamlDesignerDevFlowActions.cs` |

## WinForms — the reference OOP backend

The most complete and oldest OOP path; every other backend is measured against it.

### Architecture

```
OpenDevelop
  DesignerViewContent            — view host: snapshot construction, pads, undo, clipboard
    └─ RemoteFormsDesignerControl (: DesignerCanvas)   — surface, gestures, marquee, UIA tree
         ├─ DesignFramePresenter (PNG via BitmapImage/WIC)
         ├─ SelectionAdornerLayer (selection outline, single "se" handle visual)
         ├─ moveThumb / resizeThumb (real interactive WPF Thumbs, bubbling events)
         └─ FormsDesignerHostClient (: DesignerHostProcessClient, IDesignHostClient)
              └─ StreamJsonRpc + token → FormsDesigner.Host.exe
FormsDesigner.Host (child)
  DesignerChildHost.Run — shared connect-back/JsonRpc/wait-for-shutdown bootstrap (Designer.Server)
  DesignerHostService  — RPC target: session/version/flush + discrete design/* RPCs
  SnapshotDesignerLoader + DesignSurface (LibreWinForms) — the real controls
```

### Capabilities (protocol)

### Build gate for design hosts

`DesignerBuildCoordinator` is the common preflight for a designer that needs compiled project
code. Its cache key is the evaluated MSBuild target identity (project, solution configuration,
TFM, RID and target output), not the UI framework. It compares the oldest required output against
the project's compile inputs, `MSBuildAllProjects`, `project.assets.json`, and the recursive
`ProjectReference` closure; only then does it invoke the normal incremental `BuildService` build.

The remote Roslyn workspace revision invalidates only the coordinator's decision cache: unsaved
C#/VB buffers are not buildable, so it must not by itself trigger compilation. Plain XAML updates
are sent through the DDP source snapshot and do not enter that input set. A
failed unchanged fingerprint is remembered, preventing a source/design tab switch from repeatedly
starting the same failing build. A framework only declares whether it needs the full runtime graph
(`.deps.json` and `.runtimeconfig.json`, required by WinUI) or merely a current output assembly
(WPF). The coordinator serializes concurrent requests from multiple design views.

### Non-visual component tray (DDP)

`DesignerSessionState.TrayComponents` is the backend-neutral DDP contract for objects that can
be selected and edited but do not have a rectangle in the rendered design surface. Each
`DesignerTrayItem` carries the backend's normal selection id plus a display name and type. The
shared `DesignerCanvas` owns the row below the canvas and raises that id back to its host; it does
not introduce a tray-only selection RPC.

`DesignerElementNode.IsTrayComponent` preserves the same fact in an Outline's structural tree.
It must be set explicitly by a host: neither `IsVisible == false` nor zero geometry means an
object is non-visual. WPF currently publishes detached `ContextMenu` instances through this
contract. WinUI/Uno consumes the list already; its host needs an explicit resource/non-visual
object enumeration before it can publish further items. WinForms keeps its richer existing tray
editor for this MVP and now also maps `DesignerComponentInfo.IsTrayComponent` entries to this
list, so protocol consumers no longer need to understand the WinForms-only component shape.

- Implements the full `IDesignHostClient` core plus the optional
  `IDesignHostPropertyReset` / `IDesignHostDefaultEvent` / `IDesignHostLayout`
  (alignment/spacing/z-order — only an absolute-positioned CLR backend can back these).
- `IEventBindingHost` on the property proxy: double-click an event row in the Properties pad
  to create a handler stub (goes through `design/activate-default-event`).
- Bounds travel as `double` on the wire; the client rounds to `int` before sending (WinForms
  layout is integer).
- 1:1 identity model: components have generated names (`button1`, …) that are the stable IDs.

### Surface and input model

- Frame: PNG via `BitmapImage` (WIC). `Stretch.None` — the bitmap is exactly design-size × scale.
- Input: **bubbling** mouse events + two real interactive `Thumb` elements (`moveThumb` full-size
  transparent, `resizeThumb` 8×8). No `ScrollViewer` in the surface, so bubbling works (unlike the
  WinUI/WPF tunnel-event workarounds).
- Move/resize: drag deltas are surface pixels, divided by `viewport.Scale` before being added to
  design-space state; committed once on mouse-up via `design/set-bounds` / `design/apply-layout
  "move"` (one RPC per gesture, not per move).
- Only the **south-east** corner resizes (`"se"` single handle), with `Math.Max(8, …)` minimum
  size; no anchored-edge math, no snap, no alignment guides.
- No drag threshold — the Thumb semantics start dragging on press (WinUI uses 4 px, WPF 3 px).
- **Canvas margin (2026-08-19)**: `CanvasMargin = 24` keeps empty space on every side of the
  design (matching WPF's `CanvasPadding`), so the root's handles are reachable and the
  `EdgePattern` shows around the form — before this the WinForms canvas visibly had no border
  around the form while WPF/WinUI did. The margin is folded into the viewport's pan
  (`DesignViewport.Fit/Zoom(…, CanvasMargin, CanvasMargin)`), so the frame, guides and every
  `DesignToSurface`-based adorner stay aligned. **Selection-render fix (2026-08-19)**: selection
  adorner rendering was corrected to track the frame/selection under these new coordinates.

### WinForms-only features

- **Tab-order overlay**: `UpdateDesignGuides` draws the form gray frame + per-component dashed
  outline + name labels + tab-index badges.
- **Component locking**: per-component `Locked` state, locked components recolored
  (DodgerBlue → DarkOrange via `SelectionAdornerLayer.SelectionStroke`).
- **Marquee rubber-band select**: Shift/Ctrl extended selection, `IntersectsWith` on mouse-up.
- **UIA automation peer tree**: `RemoteDesignerAutomationPeer` + `RemoteComponentAutomationPeer`
  (~110 lines) — the only backend exposing an automation tree.
- Keyboard: Escape (select parent), Tab (tab-order rotation), Delete, arrow-key nudge (step 1,
  Shift = 10).
- Toolbox: legacy `System.Drawing.Design.ToolboxItem` drops with a hard-coded container list
  (Form/Panel/GroupBox/TabPage/UserControl).
- **Disconnected overlay**: `disconnectedOverlay` + Restart button on child death.
- Add Components dialog, image resource editor, localization model options, component library.
- **`.Designer.cs`/`.Designer.vb` do not open a design view (2026-08-19)**: both
  `CSharpFormsClaim` and `VbFormsClaim` reject
  `*.Designer.cs`/`*.Designer.vb` in `CanAttachTo` — the design view attaches only to the primary
  partial (`Foo.cs`/`Foo.vb`); opening the generated companion from the project browser stays a
  plain source view instead of spawning a second design view over the same form.

### Known bugs and limits (2026-08-18)

- ~~**Zoom was recently added but has scale holes**~~ — **fixed (2026-08-18)**: hit-testing,
  marquee comparison, toolbox-drop coordinates and the guides' sizes all go through
  `viewport.Scale`/`DesignToSurface` now.
- ~~**`RebuildViewport` is short-circuited by the frame-sequence guard in `Show`**~~ —
  **fixed (2026-08-18)**: zoom/fit re-derives the viewport via `ApplyViewport` without touching
  the already-decoded frame, so the guard no longer blocks it. The initial render is a literal
  100% zoom (the combo's default), not Fit. The stale "WinForms never scales or pans" comment
  was removed.
- `Stretch.None` + zoom is the same family of bug the WPF backend already hit (fixed there with
  `Stretch.Fill`); flagged in the WPF technote as a likely same-class latent bug.

## WPF — cut over to OOP (2026-08-17/18)

The WPF designer switched from the in-process `DesignSurface` to a DDP child on 2026-08-17/18.
The old in-process `Src/Designer/*` directory is gone; the engine lives in
`externals/WpfDesigner/` and is referenced by the child only.

### Architecture

```
OpenDevelop
  WpfViewContent                 — view host: snapshot, flush-on-save, rename sync
    └─ WpfSurfaceDesignerControl (: DesignerCanvas)
         ├─ DesignFramePresenter (BGRA32 via BitmapSource.Create — WIC-free)
         ├─ SelectionAdornerLayer (8 handles + name label)
         └─ WpfSurfaceHostClient (: DesignerHostProcessClient, IDesignHostClient)
              └─ StreamJsonRpc + token → WpfDesign.SurfaceHost.exe
WpfDesign.SurfaceHost (child)
  DesignerChildHost.Run — shared connect-back/JsonRpc/wait-for-shutdown bootstrap (Designer.Server)
  WpfSurfaceHostService — RPC target: open/update/flush + mutations + App.xaml merge + theme
  XamlDesignContext / DesignItem / DesignSurface (WpfDesigner engine)
  ProGpuWpfCompositionTarget — headless GPU render (RenderTarget → texture → ReadPixels)
  TryHitTestOwner — GPU hit-test index, falls back to VisualTreeHelper + ResolveOwner
  SurfaceTypeFinder — child-side type resolution from the snapshot's assembly paths
```

### Capabilities (protocol)

- Implements the full `IDesignHostClient` core plus the optional `IDesignHostBounds`,
  `IDesignHostHitTesting`, `IDesignHostPropertyReset`, `IDesignHostEventBinding` and
  `IDesignHostBindingPath`. `design/set-event` is a real operation now (bind and clear are
  covered by `WpfSurfaceHostRpcTests`); the earlier `NotSupportedException` is gone.
- Frame decode: deflate + base64 → BGRA32 via `BitmapSource.Create` (the macOS WIC avoidance
  workaround shared with WinUI/Uno).
- The element tree lands *exactly* where the rendered pixels are: a regression test asserts the
  rendered content sits within 1 px of the bounds the element tree reports.

### Surface and input model

- Input: **Preview (tunneling)** events — the same LibreWPF/`ScrollViewer` swallow problem the
  WinUI backend documents; bubbling events are unreliable here.
- 8 resize handles `{nw,n,ne,e,se,s,sw,w}`; `ApplyGesture` anchors the opposite edge/corner and
  clamps non-negative sizes. Handles are non-interactive visuals; the control's own Preview
  handlers do hit-testing via the shared `SelectionAdornerLayer.HandleAt`.
- Drag threshold 3 surface px (scaled); one `design/set-bounds` RPC per gesture on mouse-up; a
  rejected/adjusted result restores the adorner from the authoritative tree (`Show`).
- Root element (`RootElementId = ""`) is selectable and its page can be resized by handles, but
  cannot be moved (no container); empty string means root, not "no selection".
- Child-side `SetBounds` runs a real `PlacementOperation.Start(PlacementType.Resize)` with
  `CurrentContainerBehavior.SetPosition` (Canvas.Left/Top, Grid.Margin semantics), falling back
  to Width/Height.
- The frame image uses `Stretch.Fill` — the fix for a real zoom bug (`Stretch.None` + scaling
  left the image mis-sized under zoom).

### WPF-only features

- **Headless GPU render + GPU hit-test** in the child (ProGPU pipeline).
- **App.xaml resource merge**: `ParseAppResources` merges App.xaml into the root element's
  Resources (two real gotchas handled: `Application.Resources` vs bare `Style` wrapping).
- **`DesignerCodeRename`** (in `src/Main/Base/Project/Designer`): renaming an element, with F2 or in the
  Properties pad, also renames the uses of its field in the project's code, as one step of the designer's undo.
  It binds the sources itself (`MemberRename`), so it does not need a build and keeps unsaved editor text.
- **`DesignerSessionState.CreatedElementId`** (new shared field): WPF-specific need — a dropped
  toolbox element has no `x:Name` and cannot be looked up by name like WinForms/WinUI can.
- **`WpfToolbox.BuildToolboxItemInfo`** generates DDP DTOs. `AddProjectDlls` finds project
  controls through `Designer.Remote.ToolboxMetadataDiscovery` over the assemblies that MSBuild's
  `ResolveAssemblyReferences` reports, so the IDE reads metadata and does not load project
  assemblies to fill the Toolbox.
- **Design-theme enumeration (WPF-standard convention)**: the child's `ResolveThemes` walks the
  project assembly's manifest resources for embedded `themes/*.xaml` (excluding `generic.xaml`,
  the fallback default-style dictionary) and reports the file names — sans extension — via
  `DesignerSessionState.DesignThemes`/`SupportsThemeSwitch`. `SetTheme(name)` loads that embedded
  dictionary and merges it onto the open design's root. The theme combo is shown only when a
  project actually embeds themes (`ShowTheme = DesignThemes.Length > 0`). Verified by the
  `WpfThemeFixture` (Bright/Midnight/Solarized + generic) and the WpfThemeSample.
- **Grid-guide drag (WPF shape)**: `design/query-grid-guides` returns a Grid's live
  row/column track geometry (`DesignerGridTrackInfo` cumulative offsets + sizes); the host
  draws draggable divider guides over the frame — the WPF analogue of Uno's own Grid-guide
  overlay (which reads the live XAML text instead).
- **Whole-document Undo/Redo**: host-side `undoStack`/`redoStack` of flushed XAML text,
  restored via `session/update` — mirroring WinForms' `DesignerViewContent` remote undo; neither
  backend has live-element-tree transactional undo.
- **Multi-select + align/distribute/match-size** (2026-08-20): `od.wpf-designer.multi-select`/
  `align`/`distribute`/`match-size`/`undo`/`redo` DevFlow actions; multi-select drawing reuses
  the shared `SelectionAdornerLayer.SetSecondarySelection`, and alignment snapping reuses the
  shared `SnapGuideCalculator`.

### Legacy baggage (2026-08-18, re-checked 2026-12-08)

- ~~`WpfDesign.AddIn.csproj` ProjectReferences the three engine projects~~ — **closed
  (2026-12-08):** the add-in references no engine project. The unreachable engine-era files are
  deleted (`Commands/CutCopyPaste.cs`, `UndoRedo.cs`, `Remove.cs`, `ObjectEditor`, the old
  `ImageSourceEditor` with its `ChooseImageDialog` and `ProjectTools`, `SharpDevelopTranslations`),
  `WpfViewContent` dropped its never-shown engine `PropertyGridView`, and `WpfToolbox` lists the
  stock controls itself and uses the `DesignerToolboxItemInfo` DTO as the item payload instead of
  the engine's `CreateComponentTool`. That stock-control list repeats the engine's
  `BasicMetadata.Register` "popular controls"; keep the two in step.
- `ThumbnailViewPad` is backed by `ThumbnailViewPadViewModel` now; whether it shows a real
  thumbnail was not re-checked.
- `WpfPropertyPad.cs` is a 3-line stub — the shared Xceed PropertyGrid pad (`IHasPropertyContainer`)
  replaced it.
- ~~`MyTypeFinder.cs` is orphaned~~ — deleted; its child-side successor `SurfaceTypeFinder` is live.

## WinUI/Uno — the richest surface backend

The WinUI designer targets a **Uno Platform page** in a child process. It is the only backend
that renders a real cross-platform UI runtime and the origin of most shared-layer code (the
viewport math, the frame presenter, the selection adorner were extracted from here).

### Architecture

```
OpenDevelop
  WinUIXamlDesignerViewContent   — view host: XDocument editor (undo/dirty/save authority)
    └─ UnoDesignSurfaceControl (: DesignerCanvas)   — surface, gestures, zoom/pan, guides
         ├─ DesignFramePresenter (BGRA via BitmapSource.Create — WIC-free)
         ├─ SelectionAdornerLayer (8 handles + name label)
         ├─ ScrollViewer (zoom/pan viewport) — swallows bubbling events (see below)
         └─ UnoDesignClient (: DesignerHostProcessClient, IDesignHostClient)
              └─ StreamJsonRpc + token → UnoHost.exe
WinUIXamlDesigner.UnoHost (child)
  DesignHost / UnoDesignRuntimeHost — RPC target: capabilities, load, layout, theme,
                                      hit-test, app-resources, render
  Uno Platform page + XamlReader + layout pipeline
  ProGPU renderer (retired in-process profile reused for the child's rendering)
```

### Capabilities (protocol)

- Implements the `IDesignHostClient` core plus `IDesignHostTheme` / `IDesignHostExport` /
  `IDesignHostAppResources` (the only backend that supplies App.xaml/merged-resource content
  and re-renders per design theme).
- All six mutation RPCs are wired to real IDE call sites; the local `XDocument` (`editor`)
  remains the undo/dirty/save source of truth in every path — the discrete RPC only chooses how
  the render is refreshed (incremental render via an `IWinUIXamlIncrementalRender` capability
  with full-reload fallback).
- `design/rename` is landed as a ready-to-use capability only (no rename UI exists anywhere in
  the IDE yet).

### Surface and input model

- Input: **Preview (tunneling) events**; no mouse capture (LibreWPF stops delivering pointer
  events after `CaptureMouse`); **manual double-click detection** (`ClickCount` is not populated
  under LibreWPF; 500 ms / 8 px thresholds); `CancelStuckDrag` recovery when LibreWPF loses a
  mouse-up.
- 8 resize handles + move; drag threshold 4 surface px; deltas accumulated in surface pixels and
  divided by `viewport.Scale` in the runtime host (`OnSurfaceElementDragDelta`), with
  snap-to-guides applied before commit (8 design-unit tolerance) and the corrected delta (not the
  raw one) committed on mouse-up.
- **Multi-select group drag**: dashed secondary outlines, whole group translated by one delta.
- **Selection/guide offset fixed (2026-08-19)**: selection adorners, snap guides and grid-guide
  drags now map design→surface through a canvas-local viewport (`CanvasLocalViewport`, which folds
  `CanvasMargin` into the pan) instead of re-adding `origin + pan` a second time — previously the
  margin/pan was applied twice and overlays drifted off the rendered frame.
- `ScrollViewer`-based zoom/pan: Ctrl+wheel zoom-at-cursor, space/middle-button pan, scrollbars;
  design↔surface math = `DesignViewport` ± scroller offsets (`ToDesignPoint`/`DesignToSurfacePoint`).
- Frame: BGRA8 deflate+base64, decoded with `BitmapSource.Create` (WIC avoidance on macOS).

### WinUI/Uno-only features

- **Zoom/pan** with `MinZoom 0.1 / MaxZoom 16`, zoom combo sync (Fit / 25%–400%).
- **Gridlines**: 20-design-unit grid via the shared `GridlineOverlay` (plain `Line` shapes —
  tiled `DrawingBrush` does not render under LibreWPF-on-macOS, see
  `designer-gridlines-bug.md`).
- **Snap alignment guides**: orange guide lines from `ApplySnap` (align left/center/right,
  top/middle/bottom), `SetSnapGuides` draws them.
- **Grid row/column guide resize**: select a Grid, drag its row/column separators, commit
  `RowDefinitions`/`ColumnDefinitions` source edits (`GridGuideDragCommitted`).
- **Inline text editor**: double-click TextBlock/TextBox/Button → in-surface text edit
  (font scaled by viewport scale), Enter/focus-loss commits, Esc cancels; writes Text/Content
  through the incremental render path.
- **Design-theme combo**: the shared toolbar's theme combo is populated from the app's actual
  `ResourceDictionary.ThemeDictionaries` keys, hoisted by `AppResourceBuilder.GetThemeNames`
  from the App.xaml under design (`UnoDesignRuntimeHost.EnsureAppResourcesAsync` calls
  `SetDesignThemes`), so the combo lists the themes the app really carries — not a hardcoded
  Light/Dark pair. Selecting one fires `ThemeRequested` → `design/theme` (by name) and re-renders.
- **Design-size (device) presets**: Auto / Phone 390×844 / Tablet 768×1024 / Desktop 1280×720
  drive the child's page layout size.
- **Edge-drag page resize**: implemented in the shared `DesignSurface` (`DesignerCanvas` add-in),
  which raises `PageResizeRequested`; `UnoDesignRuntimeHost` answers it with `SetDesignSize`. The
  combo and DevFlow remain alternative routes. No journey test was found for the drag itself.

### Removed profile

The **ProGPU in-process profile** (`WinUIXamlDesigner.ProGPUHost`) was retired earlier (its
`SurfaceGeometry()` returned `default` and `ElementTree => null`) and **deleted on 2026-11-09**,
together with `WinUIXamlDesigner.LanguageServer.ProGpu`, `XamlStudio.Toolkit.ProGPU`, the
`UseProGpuWinUI` detection and `OD_WINUI_RUNTIME=progpu` (now an unrecognized value). Its only
real dependency was ProGPU's XAML compiler (`ProGPU.Xaml`, `.Xaml.Roslyn`, `.Xaml.Workspaces`,
`ProGPU.WinUI.Designer`), which upstream removed in ProGPU commit `2deb0316c`; the last published
version (preview.65) exists only on nuget.org. The OOP Uno host (and the Microsoft WinUI host on
Windows) is the only WinUI path. Mentions of the ProGPU host elsewhere in this document are history.

---

# Part III — Historical feature matrix across the three frameworks (2026-08 snapshot)

> **Historical snapshot, not the current product-parity verdict.** This table records the
> 2026-08 extraction state and is retained for protocol history. Later shared-canvas work
> superseded several interaction cells — notably WPF keyboard nudge and multi-selection.
> Use [Product-experience parity matrix](#product-experience-parity-matrix-reviewed-2026-10-20)
> for the current user-facing comparison, and dated entries in `in-process-analysis.md` for
> detailed evidence.

Legend: **✓** implemented and exercised · **~** partial (see note) · **✗** not implemented ·
**(–)** concept does not exist for this runtime.

## Protocol / out-of-process core

| Feature | WinForms | WPF | WinUI/Uno |
|---|---|---|---|
| Out-of-process child (real runtime objects never in IDE) | ✓ (oldest) | ✓ (2026-08-17/18) | ✓ |
| StreamJsonRpc + loopback TCP + random token | ✓ | ✓ | ✓ |
| Shared `DesignerHostProcessClient` lifecycle (spawn/pump/timeout/dispose) | ✓ | ✓ | ✓ |
| `session/open` / `session/update` snapshots | ✓ | ✓ | ✓ |
| `session/flush` → versioned edit set | ✓ | ✓ | ✓ |
| Envelope (SessionId/DocumentId/Generation/baseVersion) on every mutation | ✓ | ~ (partially — some RPCs omit session/document ids, see Part IV §contract drift) | ✓ |
| `design/set-property` | ✓ | ✓ | ✓ |
| `design/reset-property` | ✓ (optional capability) | ✓ (used by the attached-layout rows) | ✗ |
| `design/set-event` | ✓ (event rows + double-click create handler) | ✓ (event rows; double-click binds `d:`-style attribute then the IDE generates the code-behind method — see Part II) | ✓ (handler-name edits) |
| `design/hit-test` | ✓ (local hit-test first, RPC fallback) | ✓ (GPU hit-test + VisualTreeHelper fallback) | ✓ |
| `design/add-element` (toolbox drop) | ✓ | ✓ (`CreatedElementId` for unnamed drops) | ✓ (named-container drops; unnamed/root falls back to full reload) |
| `design/set-bounds` | ✓ (move + "se" resize, one RPC per gesture) | ✓ (8-handle `PlacementOperation`, one RPC per gesture) | ✓ (8 handles + snap, one RPC per gesture) |
| `design/delete-elements` | ✓ | ✓ | ✓ |
| `design/rename` | ✓ (rename UI exists) | ✗ (capability ready, no UI anywhere) | ~ (capability ready, no UI) |
| `design/apply-layout` (align/spacing/z-order) | ✓ (`IDesignHostLayout`) | ~ (align via `design/set-bounds-batch`, z-order via `design/set-z-order`; no single verb) | ✗ |
| `design/theme` (design-theme re-render) | ✗ (combo hidden — no theme concept in WinForms) | ✓ (enumerates embedded `themes/*.xaml`; combo per-project) | ✓ (combo from ThemeDictionaries keys) |
| `app/resources` (App.xaml/merged dictionaries) | ✗ (not applicable) | ~ (App.xaml merged into root Resources, child-side) | ✓ |
| Capability negotiation (optional interfaces feature-detected) | ✓ (Reset/DefaultEvent/Layout) | ~ (optional mutations feature-detected by protocol version) | ✓ (Theme/Export/AppResources) |
| Crash/restart recovery | ✓ (disconnected overlay + Restart) | ✓ (crash/restart covered by tests) | ✓ (lifecycle probes + status) |
| Safe mode (project code disabled) | ✓ (protocol-level) | planned (same protocol field) | ✓ (protocol-level) |

**Additions since this matrix (2026-08-18).** The protocol has grown to **v30**; every new method is
optional and feature-detected by protocol version, so a backend that does not answer the handshake
for a version keeps working. WPF-first additions: the Binding-editor mutations (v14–v16), Grid track
read/split/size and unit (v5 baseline, unit in v22), z-order and wrap/unwrap (v18/v19), the
string-collection editor (v20/v21), the brush editor (v23/v24, with `BrushResourceKeys` for its
resources tab), the Outline design-time flags (v25) and Outline drag and drop (`design/move-into`, v26) and Cut/Copy/Paste (`design/copy-elements`, `design/paste-elements`, v27). v28 adds the host-authoritative `DesignerElementNode.HasContentCollection` capability for safe same-parent WPF Duplicate. v29 adds `design/clone-into`, which gives WPF Outline Ctrl-drag copy an atomic, exact-target clone with unique names. v30 adds `design/paste-elements-at`, an exact Canvas paste that anchors the pasted bounds at the pointer. `in-process-analysis.md` carries the
per-feature 2026-10 slices; the per-designer docs carry the framework-specific behaviour.

## Canvas shell & presentation (shared)

**Zoom contract** (every frame-based canvas: WinForms, WPF, WinUI/Uno, MAUI): Fit is its own mode
(`DesignViewport.Fit`), every other zoom is ABSOLUTE (`DesignViewport.Zoom`, 1.0 = 100%, the
default), and the viewport is computed from the canvas host's / scroller's own size - never from a
ScrollViewer's ViewportWidth/Height, which changes with the scrollbars the scale itself causes.

`DesignerCanvasCapabilities` is the single toolbar visibility contract. Controls always retain
the canonical order `Zoom → Fit → Gridlines → Theme → Show Names → Design Size`; unsupported
controls are collapsed rather than left visible and inert. Refresh, Restart Host, Source, Delete,
Undo and Redo belong to document lifecycle or the IDE command system, not the canvas toolbar.

| Feature | WinForms | WPF | WinUI/Uno | MewUI | GTK 4 |
|---|---|---|---|---|---|
| Shared `DesignerCanvas` shell + toolbar | ✓ | ✓ | ✓ | ✓ | ✓ |
| Declared visible capabilities | Zoom, Fit | Zoom, Fit, Gridlines, Show Names, optional Theme | All six | Zoom, Fit, Gridlines | Zoom, Fit, Gridlines |
| Zoom combo (100% default, VS behavior) | ✓ (**fixed 2026-08-18**: viewport and hit-test scaling) | ✓ (Stretch.Fill fix landed) | ✓ (**2026-09-28**: absolute zoom + Fit mode, viewport from the scroller's own size — was fit-relative and oscillated on tall designs) | ✓ (safe projection) | ✓ (safe projection) |
| Fit | ✓ | ✓ | ✓ | ✓ (measured safe projection) | ✓ (measured native frame) |
| Gridlines toggle | ✗ (hidden) | ✓ (shared `GridlineOverlay`) | ✓ (shared `GridlineOverlay`) | ✓ (safe-projection brush) | ✓ (native-frame overlay brush) |
| Show names on selection (toolbar toggle, default on) | ✗ (hidden) | ✓ | ✓ | ✗ (hidden) | ✗ (hidden) |
| Design-theme combo (lists actual themes; Light/Dark default) | ✗ (hidden — not a WinForms concept) | ✓ (embedded `themes/*.xaml`, per-project) | ✓ (ThemeDictionaries keys) | ✗ (hidden) | ✗ (hidden) |
| Design-size (device) preset combo | ✗ (hidden — not a WinForms concept) | ✗ (hidden) | ✓ | ✗ (hidden) | ✗ (hidden) |
| Edge pattern around the design bitmap/projection | ✓ | ✓ | ✓ | ✓ | ✓ |
| Toolbar follows IDE theme (dark toolbar, light text) | ✓ | ✓ | ✓ | ✓ | ✓ |
| Shared `DesignViewport` coordinate math | ✓ | ✓ | ✓ | ✗ (not frame-based) | ✗ (not frame-based) |
| Shared `DesignFramePresenter` | ✓ PNG/WIC | ✓ BGRA/WIC-free | ✓ BGRA/WIC-free | ✗ | native GTK PNG via source-model view |
| Shared `SelectionAdornerLayer` | ✓ (single "se" handle visual, no label, recolor for locked) | ✓ (8 handles + label) | ✓ (8 handles + label) | ✗ | ✗ |
| Frame sequence backpressure (stale frames dropped) | ✓ | ✓ | ✓ | n/a | n/a |

## Selection & gestures

| Feature | WinForms | WPF | WinUI/Uno |
|---|---|---|---|
| Click-to-select | ✓ | ✓ | ✓ |
| Drag-move | ✓ (bubbling events + Thumb) | ✓ (Preview events) | ✓ (Preview events) |
| Resize handles | ~ **1** ("se" only, Thumb) | ✓ **8** (anchored opposite edge) | ✓ **8** |
| Root/page resize by handle | ✗ (form is the root) | ✓ (root element selectable + resizable) | ~ (page size via design-size combo only) |
| Drag threshold | ✗ (none — Thumb semantics) | ✓ (3 px) | ✓ (4 px) |
| Multi-select | ~ (marquee + Shift/Ctrl) | ✓ (Ctrl-click; the Align commands need two or more) | ✓ (group drag + dashed outlines) |
| Marquee rubber-band | ✓ | ✗ | ✗ |
| Keyboard nudge | ✓ (step 1, Shift=10) | ✓ (shared canvas / atomic bounds batch; superseded after this snapshot) | ✓ (step 1, Ctrl=10) |
| Keyboard: Escape parent / Tab rotation | ✓ | ✗ | ✗ |
| Double-click default event | ✓ (`ClickCount == 2`) | ✓ (binds `design/set-event`, then the IDE generates the code-behind method and opens it) | ~ (manual detection, 500 ms/8 px) |
| Snap guides / alignment | ✗ | ✓ (Snap to Raster and Snap to Guides toolbar toggles + the Align context commands) | ✓ (8 design-unit tolerance) |
| Grid row/column guide drag | ✗ (not applicable — no Grid layout) | ✓ (rails, Ctrl split, track resize and Pixel/Star/Auto unit commands) | ✓ |
| Inline text editing on surface | ✗ | ✓ (Enter commits, Shift+Enter inserts a newline for TextBlock.Text, Escape cancels) | ✓ |
| Group drag commit | ✗ | ✗ | ✓ |
| Selection sync: surface ↔ outline ↔ properties | ✓ | ✓ | ✓ |

## Backend-specific features

| Feature | WinForms | WPF | WinUI/Uno |
|---|---|---|---|
| Tab-order overlay | ✓ | (–) | (–) |
| Component lock state | ✓ | ✓ (design-time `d:IsLocked` via the Outline lock toggle; the surface skips a locked subtree) | (–) |
| UIA automation peer tree | ✓ | ✗ | ✗ |
| Add Components dialog / component library | ✓ | ✗ | ✗ |
| Toolbox: child-side reflection catalog (engine shared via `SharedToolbox`) | ✓ | ~ (child builds DTOs; IDE still feeds project dlls — Phase 4) | ✓ |
| Toolbox drop to surface | ✓ | ✓ | ✓ |
| Toolbox drop to XAML source | ✗ | ✓ | ✗ |
| Properties pad adapter | ✓ (`RemoteComponentPropertyProxy`, ICustomTypeDescriptor) | ✓ (`WpfSurfaceElementPropertyAdapter`) | ✓ (through the host) |
| A renamed element is renamed in the code | ✓ (the form's own file, in the host: `ComponentRename`) | ✓ (the project: `DesignerCodeRename`) | ✓ (the same) |
| App.xaml resources applied to design | ✗ (–) | ✓ (child-side merge) | ✓ |
| Render: PNG (WIC) vs BGRA (WIC-free) | PNG | BGRA | BGRA |
| Headless GPU render + GPU hit-test | ✗ | ✓ (ProGPU) | ✓ (render; hit-test via layout tree) |
| Export PNG (diagnostics/tests) | ~ | ✗ (not yet exposed) | ✓ (`IDesignHostExport`) |

## Testing & DevFlow probes

| Feature | WinForms | WPF | WinUI/Uno |
|---|---|---|---|
| Child-process RPC test suite | ✓ (`FormsDesignerHostClientTests`) | ✓ 27/27 (`WpfSurfaceHostRpcTests`, incl. five `DesignTheme_*`) | ✓ 3/3 (`UnoDesignHostRpcTests`) |
| `od.<x>-designer.surface-geometry` probe | ✓ (Frame=whole bitmap, Selection=element outline, Handle=derived corner, Element=element — shared `DesignerSurfaceGeometry` record, 2026-08-18) | ✓ (same shared shape; `frame` = whole bitmap since 2026-08-18, was `frame==element`) | ✓ (same shared shape) |
| Resize-drag integration tests | ✓ | ✓ (4-attempt retry loop — known flake) | ✓ |
| `query-element-screen-bounds` / `query-toolbox-item-bounds` | ✗ | ✓ | ✓ |
| Outline probes (`outline-status`/`outline-select`) | ✓ (direct on shared control) | ✓ (from DDP tree) | ✓ (child count + names) |
| `od.outline-pad.content` (shared, cross-designer) | ✓ | ✓ | ✓ — new 2026-08-18: reads the LIVE `DocumentOutlineControl` the Outline pad is showing, not any designer's internal tree; this is what caught WPF's `OutlineContent` bug (below), which a designer-side `outline-status`-style probe could not have caught since its own internal tree was already correct |
| Test fixtures: WinForms sample / Uno sample / WPF xaml | ✓ | ✓ (file restored in `finally`) | ✓ (copied sample dir, no pollution) |

## Known technical limits (shared)

| Limit | Effect | Workaround / status |
|---|---|---|
| LibreWPF: `ScrollViewer` swallows bubbling mouse events | bubbling handlers never fire under zoom/pan | WPF + WinUI use **Preview (tunneling)** events; WinForms has no ScrollViewer so bubbling stays correct |
| LibreWPF: `ClickCount` not populated | double-click detection fails | WinUI manual detection (500 ms / 8 px); WinForms relies on `ClickCount` (works — no ScrollViewer) |
| LibreWPF: `CaptureMouse` stops pointer delivery | drag with capture breaks | WinUI/WPF use Preview events without capture; WinForms uses `Thumb` (no capture needed) |
| macOS: WIC not usable for raw pixel frames | PNG decode is fine, BGRA `BitmapImage` is not | WPF + WinUI ship BGRA via `BitmapSource.Create`; WinForms keeps PNG/WIC |
| LibreWPF: implicit styles don't walk `BaseType` | subclasses miss themed styles | per-control `Loaded`-time style application (Xceed controls, combos) |
| LibreWPF: `SystemColors` static properties ignore resource overrides | theme brushes wrong on some controls | semantic theme keys overridden in `Theme.Light.xaml`/`Theme.Dark.xaml` |
| ~~WinForms zoom is scale-hole-riddled~~ | fixed 2026-08-18 | zoom state now lives in the shared `DesignerCanvas`/`DesignSurface` |
| ~~WPF engine references linger in the IDE csproj~~ | closed 2026-12-08 | `WpfDesign.AddIn.csproj` references no engine project (see the WPF "Legacy baggage" list) |
| ~~WPF `design/set-event` missing~~ | fixed | `WpfSurfaceHostClient` implements `IDesignHostEventBinding` |
| ~~WinUI edge-drag page resize~~ | implemented | shared `DesignSurface.PageResizeRequested` → `UnoDesignRuntimeHost.SetDesignSize` |
| `PointToScreen` vs DevFlow tree coordinates | DevFlow tree bounds have a ~(10, 63) offset vs screen coords | surface-geometry probes use `PointToScreen` (reliable); tests click with screen coords |

---

# Part IV — Known duplication and the further-convergence list (2026-08-18)

Everything below respects the "protocol yes, presentation no" red line: no backend's mouse-gesture
state machine is touched. The list is pure geometry/rendering helpers, contract alignment, test
scaffolding, and DevFlow plumbing.

## Contract drift (fix before extracting anything)

1. **`surface-geometry` `frame` semantics differ.** ~~WinForms/WinUI return the whole design
   bitmap; WPF returns the *selected element* (`frame == selection`, the same Rect twice).~~ **Done
   (2026-08-18):** the three probes now share one `DesignerSurfaceGeometry` record
   (`Designer.Presentation/DesignerSurfaceGeometry.cs`) with a unified shape — `frame` = the
   whole design bitmap, `element` = the selected element's bounds, `selection` = its outline,
   `handle` = the bottom-right corner (derived, no more real-Thumb probe on WinForms) — plus a
   shared `DesignerSurfaceGeometryProbe` (`ScreenBoundsOf`, `DesignRectToScreen`, `ToJson`) that
   the three `surface-geometry` DevFlow actions now call; the three resize-drag integration
   tests assert against `element` on all three backends. The WinForms zoom bug that made
   selection drift from the frame at scale ≠ 1 was fixed in the same pass
   (`RebuildViewport` no longer short-circuits through `Show`'s frame-sequence guard;
   hit-test/marquee/toolbox-drop coordinates now divide by `viewport.Scale`; guides and UIA
   bounds go through `DesignToSurface`).
2. **RPC parameter names differ across the three clients** even though the DTOs are shared:
   `version` (WinForms/Uno) vs `baseVersion` (WPF), `componentName` vs `elementName` vs
   `elementId`, `controlType` vs `itemXaml` vs `item`. "JSON field names are the contract" —
   then there are three contracts. **The `session/open` and `session/update` part is now done
   (2026-10-08):** all backends accept `DesignerDocumentRequest { Snapshot, Viewport }`; the
   public `IDesignHostClient` lifecycle methods expose the optional viewport as well, and the
   recoverable clients retain the last accepted viewport when reopening a crashed child.
   `UnoDesignHostRpcTests.SharedHost_RecoversEveryOpenDocumentAfterTheChildExits` covers an
   explicit viewport across a shared-child restart and a following source-only update.
   `design/add-element` and `design/delete-elements` now also use the common `proposedName` /
   `dropTarget` / `elementIds` fields, and theme/state mutations carry `baseVersion`.
   **Done at the name level (re-checked 2026-12-08):** every envelope of the five clients
   (`FormsDesignerHostClient`, `WpfSurfaceHostClient`, `UnoDesignClient`, `GtkDesignerHostClient`
   and `MewUIDesignerHostClient`, which sends most calls through the shared
   `DesignerDocumentRpcClient`) carries `sessionId`, `documentId`, `baseVersion` and
   `elementId`/`elementIds`; no `version`, `componentName`, `elementName` (as an element
   identifier), `controlType` or `itemXaml` field is left. What still differs is the set of
   operations each backend has (TableLayout tracks, Grid tracks, binding options, GtkGrid spans),
   which is intended. One small leftover: the GTK and MewUI grid-track calls name the axis flag
   `row` where Forms and WPF say `isRow`; renaming it needs each client and its host changed
   together in `../opendevelop-addins`.
3. ~~**WPF event-binding capability declaration.**~~ Done: `design/set-event` lives on the
   optional `IDesignHostEventBinding`. Forms, Uno, GTK, MewUI and (since the WPF event-binding
   work) WPF all opt in.
4. ~~**WinUI skips the handshake protocol-version check** (only echoes `SessionId`); WPF checks.~~
   **Done (2026-10-08):** every child returns the common `HostHandshake`; WinUI/Uno puts its
   toolbox/runtime capabilities in `HostHandshake.Capabilities` and reuses the shared client
   validation of protocol version, spawned PID and session echo.

## Shared helpers that should exist (Designer.Presentation / Designer.Remote)

1. **`SurfaceGeometry` as a named record + shared probe helper** — **done (2026-08-18)**: the
   three `(Rect Frame, Rect Selection, Point Handle)` tuple copies are replaced by the shared
   `DesignerSurfaceGeometry` record and `DesignerSurfaceGeometryProbe` in
   `Designer.Presentation` (`ScreenBoundsOf`, `DesignRectToScreen` with an optional scroll
   offset, `ToJson`); the three DevFlow `surface-geometry` actions each shrank to ~3 lines.
2. ~~**`DesignViewport.BaseOrigin`**~~ **Done (2026-10-08):** the clamped origin-plus-pan
   calculation is now one `DesignViewport.BaseOrigin` property, used by both coordinate conversion
   directions. Callers retain only their intentional framework-specific canvas placement.
3. **Zoom state machine in `DesignerCanvas`** — **done (re-checked 2026-12-08):** the zoom
   presets, fit mode and `RebuildViewport` exist only in the shell (`Widgets/Project/DesignerCanvas.cs`)
   and the shared `DesignSurface` (`DisplayBindings/DesignerCanvas/DesignSurface.cs`), which
   `RemoteFormsDesignerControl` and `WpfSurfaceDesignerControl` derive from and the Uno host uses
   directly (`UnoDesignSurfaceControl` no longer exists). Original finding: `ZoomPresets`/`ZoomLabels`/`fitMode`/`zoomScale`/
   `RebuildViewport` + the combo/fit handlers are byte-for-byte identical in
   `RemoteFormsDesignerControl` and `WpfSurfaceDesignerControl` (comments acknowledge the
   duplication), with a third variant in `UnoDesignSurfaceControl`. Move it into the shell (the
   shell already owns the combo); this also gives a place to fix the WinForms sequence-guard bug.
 4. ~~**Gridlines brush trio**: `CreateGridBrush`/`UpdateGridBrush`/`SetGridlines` +
    `GridCellSize = 20` are duplicated verbatim between `WpfSurfaceDesignerControl` and
    `UnoDesignSurfaceControl` (same gray `Color.FromRgb(0x80,0x80,0x80)`, same `TileMode.Tile`).
    The shell already owns `ShowGrid`/`GridRequested` — a `DesignGridlinesOverlay` in
    Designer.Presentation can be driven straight from it.~~ **Done (2026-08-20)**:
    `GridlineOverlay` in `Designer.Presentation` draws the grid as plain `Line` shapes
    (tiled `DrawingBrush` does not render under LibreWPF-on-macOS — see
    `designer-gridlines-bug.md`) and both WPF and WinUI/Uno surfaces use it.
5. **Deflate+base64 frame decode** — **done:** `Designer.Remote.DesignerFrameCodec` is the one
   codec (open task 7 below). Original finding: `WpfSurfaceDesignerControl.DecodeFrame` and
   `RenderCodec.Decode` are identical pure-managed code (the comment "duplicated per backend by
   design" is no longer justified — both decode the same BGRA wire format). One `FrameCodec` in
   Designer.Remote. The child-side compressors (`DesignHost`, `WpfSurfaceHostService`) are the
   same shape; unify them later in the same pass.
6. **Design-rect → screen-rect**: `PointToScreen(0,0)` + `PointToScreen(ActualWidth, ActualHeight)`
   appears in all three `SurfaceGeometry` implementations, both DevFlow `GetScreenBounds`
   actions, `QueryToolboxItemBounds`, and `OpenDevelopDevFlowActions` — a shared
   `BoundsToScreen(FrameworkElement)` helper.
7. **Client boilerplate** — **done for lifecycle** (open task 8 below); the per-mutation
   envelopes stay backend-specific until drift item 2 is finished. Original finding: `DocumentId` minting, `LocateChildDll`, and the `StartAsync` factory
   are triplicated in the three `*HostClient` classes; the per-mutation anonymous-object envelopes
   are hand-written 12+10+10 times. After the parameter-name unification (drift item 2), these can
   drop into `DesignerHostProcessClient` as template methods.
8. **Child DTO copies** — **done (2026-10-08, open task 9 below).** Original finding:
   **`DesignerHostService` bottom re-declares 11 private DTOs** that mirror
   `Designer.Remote/DesignerProtocol.cs` field-for-field (the child project doesn't reference the
   shared project). StreamJsonRpc only matches field names — make the child reference
   Designer.Remote and delete the copies. Same for the WPF/WinUI children where applicable.

## Test scaffolding

- **`ResizeDragTestBase`** — **done (re-checked 2026-12-08):** the base class exists
  (`tests/OpenDevelop.IntegrationTests/ResizeDragTestBase.cs`, with `RetryResizeHandleDragAsync`
  and `AssertGeometryGrew`); `AddInTests` derives from it, and `../opendevelop-addins` carries its
  own copy for `WinUIDesignerTests` since the WinUI designer moved there. Original finding:
  the three resize-drag integration tests share ~80% verbatim code —
  the `Bounds` local function, the 6-step drag loop, the growth-polling loop, and the
  `AssertSelectionTracksFrame`/`AssertHandleAtBottomRight` assertions are identical modulo action
  prefix, selection action, growth field, and deltas. A base class parameterizes those; the WPF
  `od.activate` + 4-attempt retry loop becomes an optional `RetryDragGestureAsync`, and WinUI
  gains the same robustness for free.

## DevFlow plumbing

- **`RegisterDevFlowActionsCommand`** — **mostly done (re-checked 2026-12-08):**
  `ICSharpCode.Core`'s `DevFlowActionRegistrationCommand` is the shared base, and only three
  in-tree classes remain (FormsDesigner, ILSpy, PackageManagement), all deriving from it. The WinUI
  designer's class of the same name in `../opendevelop-addins` is not an instance of the pattern:
  its `Run` registers the WinUI runtime hosts, so it correctly stays an `AbstractCommand`. Original
  finding: empty-`Run` classes duplicated across 11+ addins.
- **Action bodies** — **partly done (re-checked 2026-12-08):** the
  `FindRealizedContainer`/`WaitUntilHitTestableAt` hardening is shared now
  (`DisplayBindings/DesignerCanvas/DesignerToolboxHitTest.cs`) and both the WPF and WinUI toolbox
  bounds actions call it. For `query-*-screen-bounds` and `properties-pad.edit` the parts that were
  really the same are shared in `DesignerSurfaceGeometryProbe` (`Designer.Presentation`):
  `ScreenBoundsToJson` (the `x`/`y`/`width`/`height`/`centerX`/`centerY` answer; the Forms
  control-bounds action gained the two centre fields) and `ValueBindingError` (the validation
  error of a Properties pad row's value binding). Forms and WPF use both. The rest of each body is
  backend work (finding the element, converting the value, waiting for that designer's edit
  sequence) and stays per designer. WinUI and GTK keep their copies until `../opendevelop-addins`
  builds against an IDE release that has the two helpers. ~~The three outline probes should all go through one
  `DocumentOutlineControl.Snapshot()`.~~ **Done (2026-10-08):** Forms, WPF and WinUI status
  probes now project the same mounted, filtered Outline-pad tree through that API.

## Open task list (2026-08-18)

> **Re-triage (2026-12-08), by reading the code, no test run.** Closed since this list was
> written: P0-1 (the test asks a DevFlow action for the row), both P1-4 regressions at code
> level, P2-5, P2-6, P3-10, P3-11, P3-12 and drift item 2 (mutation payload names). The WPF
> engine reference (Part II "Legacy baggage") was removed the same day. Still open: P1-4's fresh
> full run and one follow-up in `../opendevelop-addins`; both were closed on 2026-12-09 (see "Priority"). Each item
> below carries its own note.
>
> **Earlier status (2026-10-12): needs re-triage.** The 2026-10 designer slices (see
> [in-process-analysis.md](in-process-analysis.md)) changed several areas below: the shared
> `DesignerCanvas`/toolbar gained the placement toggles, Grid-track unit commands and the shared
> gridline overlay (item 6's gridlines half), `DesignViewport` gained the Fit-with-margin correction,
> and the per-designer work added a large optional-mutation surface (collections, brush, Grid tracks,
> z-order/wrap, design-time flags, event-handler generation). Re-read each item against the current
> code before resuming; the P0/P1 items and Part IV's convergence list were written for the August
> state and have not all been re-checked since.

Everything still open, in dependency order; each item names the files to touch and the
acceptance check, so the list can be resumed by a fresh session at any point.

### P0 — Fixing red tests

1. **UI-tree bounds are offset from real rendering (~69 px).** **Worked around (re-checked
   2026-12-08):** the third fix option below was taken. The test no longer reads the row from the
   UI tree; it asks `od.property-pad.query-event-row-bounds` (`OpenDevelopDevFlowActions.cs`) for
   the row's real screen bounds. The DevFlow tree offset itself was not fixed, and the test was
   not re-run for this note. Original finding: `DoubleClickEventRow` fails
   because `FindUiTextBounds(uiTree, "Shown")` yields a point that hits the `ScrollViewer`
   gutter, never an event row. Measured by manual DevFlow reproduction against a live app
   (port 9299): clicking the tree's reported bounds always logs `double-click not on an
   EventItem`; clicking `treeY + 69` lands on the actual row (hit `LostFocus` at tree y=345
   while clicking screen y=414) and binds the handler successfully. The x axis appears correct
   to within a row. Suspects, in order: (a) DevFlow `LeXtudio.DevFlow.Agent.LibreWpf` 0.2.2
   computing `bounds` from a transform that drops the window's top chrome (title bar +
   tab/toolbar ≈ 62-69 px on this macOS layout); (b) the window's reported `PointToScreen`
   origin drifting after `od.activate`; (c) Xceed `PropertyGrid` row layout differing from
   what the visual tree reports. Fix options: compensate in `FindUiTextBounds` (verify the
   offset is stable across window positions/DPI), switch the double-click to window-relative
   `global:false` pointer events if the DevFlow client supports them reliably, or query a row
   by index via a new DevFlow action instead of screen coordinates.
   **Acceptance:** `WinFormsDesigner_DoubleClickEventRow_CreatesAndBindsHandler` passes
   consistently, and the handler it binds is `Form1_Shown`, not a neighbor row.

2. ~~**Decide the event-binding navigation behavior.**~~ **Decided (2026-08-18): keep the jump.**
   `DesignerViewContent.SetRemoteEvent`
   (src/AddIns/DisplayBindings/FormsDesigner/Project/Src/DesignerViewContent.cs:142-144)
   jumps to the source pane after binding a handler ("VS-style") — this stays as-is, on
   purpose, for all three designers, not just WinForms. Neither pane is hidden and the Properties
   pad keeps the selected design object (a document's designer owns it regardless of focus — see
   "One stable Properties selection in the Design/Source split"), so the jump reads only as "the
   editor moved to the newly-generated handler stub". What never changes is the designer's
   selection state itself: only the active view changes, and jumping to the new handler is the
   behavior a user actually wants after binding an event.
   **Acceptance:** `WinFormsDesigner_DoubleClickEventRow_CreatesAndBindsHandler` asserts the
   source pane becomes active after binding (not that it stays on the design pane); WinUI/WPF
   should do the same for their event-binding UI (WPF has `design/set-event` now; Part III's
   row is the 2026-08 snapshot).

### P1 — Wire and behavior parity leftovers

3. ~~**`design/hit-test` version parameter parity.**~~ Done: every backend now carries
   `baseVersion` in the read-only hit-test envelope. The value correlates the query with the
   caller's rendered document version; it does not itself mutate or reject a document.

4. **Full three-designer integration regression run.** This must use the xUnit v3 runner in
   `tests/OpenDevelop.IntegrationTests/TESTING.md`, not `dotnet test`. The latest macOS run
   (2026-10-20) completed 154 facts with 28 expected Windows-only skips and exposed two real
   regressions: LibreWinForms serializes a dropped `NumericUpDown` at 20px high rather than the
   stale 22px test baseline, and the WinUI toolbox-bounds action rejects an otherwise realized
   row because its shared hit-test helper assumes a `PresentationSource.RootVisual` shape that
   the docked LibreWPF Tools pad does not provide. Both require fixes and a fresh complete run.
   **Re-checked 2026-12-08:** both are fixed in code. The NumericUpDown test asserts the
   designing backend's own default (20 px for LibreWinForms, 23 px for Microsoft WinForms), and
   the shared `DesignerToolboxHitTest` no longer reads `PresentationSource.RootVisual`. The fresh
   complete run is still owed; the WinUI journeys now live in `../opendevelop-addins`.
   **Acceptance:** the documented v3 runner is green for the FormsDesigner, WinUIXamlDesigner
   and WpfDesigner journeys, with platform-limited Microsoft cases skipped only by their traits.

### P2 — Shared shell extraction (Part IV "Shared helpers")

5. ~~**`DesignViewport.BaseOrigin`.**~~ Done (2026-10-08, see Part IV "Shared helpers" item 2).
   Original task: extract the duplicated origin/scroll-offset math behind
   `DesignerSurfaceGeometryProbe.DesignRectToScreen` into the viewport itself (both WinForms
   `RemoteFormsDesignerControl` and WinUI `UnoDesignSurfaceControl` derive their scroll
   origin from it today).
   **Acceptance:** `DesignViewport` exposes `BaseOrigin`; both call sites use it.

6. ~~**Zoom state machine + gridlines brush into `DesignerCanvas`.**~~ Done: zoom state lives in
   the shell and the shared `DesignSurface`, gridlines in `GridlineOverlay` (Part IV "Shared
   helpers" items 3 and 4). Original task: move the zoom combo
   state machine (WinForms `ZoomLevel`, WPF, WinUI) and the design-grid brush into the shared
   `DesignerCanvas` so the three surfaces stop re-deriving them.
   **Acceptance:** `DesignerCanvas` owns zoom state; WinForms keeps its fixed zoom bugs
   fixed (Part II "Known bugs and limits" stays green).

7. ~~**`FrameCodec` sharing.**~~ Done: `Designer.Remote.DesignerFrameCodec` owns the
   deflate-BGRA32 wire format and dimension validation. WinForms, WPF and WinUI/Uno children
   emit it where appropriate, and WPF/WinUI/Forms presentation adapters decode the same frame
   shape; PNG remains an allowed host capability rather than a parallel protocol.

8. ~~**Client boilerplate convergence.**~~ Done: `DesignerHostProcessClient` owns launch,
   authenticated handshake, child-log pumping, timeout termination and shutdown. Its document
   lease counterpart (`DesignerDocumentHostClient`/`RecoverableDesignerDocumentHostClient`) owns
   identity, RPC rebinding and recovery snapshots. Forms, GTK, MewUI, WPF and WinUI/Uno retain
   only runtime-specific RPCs and compatibility-key policy; `SharedDesignerHostRecovery` owns
   restart ordering for all five.

9. ~~**Child-process DTO sharing policy.**~~ **Done (2026-10-08):** `FormsDesigner.Host` and
   `WinUIXamlDesigner.UnoHost` both ProjectReference `Designer.Remote` and consume its DDP DTOs
   directly. WinUI's local `DesignProtocol.cs` contains only non-serialized child-internal layout
   request types; no child keeps a duplicate of `DesignerSessionState`, `DesignerDocumentSnapshot`,
   `DesignerEditSet`, or `DesignerToolboxItemInfo`.

### P3 — Test and DevFlow plumbing

10. **`ResizeDragTestBase`.** The three resize-drag tests share ~80% verbatim (Part IV
    "Test scaffolding"): parameterize action prefix, selection action, growth field, deltas;
    make the WPF `od.activate` + retry loop an optional `RetryDragGestureAsync` and give
    WinUI the same robustness. **Partial (2026-10-08):** `OpenDevelopAppFixture` now owns the
    stepped native drag delivery and the common `element` / `selection` / `handle` geometry
    assertion; backend-specific selection, retry and persistence checks remain local.
    **Acceptance:** three tests inherit one base, no duplicated drag/assert loops.
    **Done (re-checked 2026-12-08):** `ResizeDragTestBase` exists and `AddInTests` derives from
    it; the WinUI tests in `../opendevelop-addins` use that repository's own copy.

11. **`RegisterDevFlowActionsCommand` collapse.** The empty `Run` classes are duplicated
    across 11+ addins; a shared base class or assembly attribute removes the pattern.
    **Acceptance:** no new addin adds a fourth copy.
    **Done (re-checked 2026-12-08):** `DevFlowActionRegistrationCommand` (`ICSharpCode.Core`) is
    the base of every empty registration command. The WinUI designer's `RegisterDevFlowActionsCommand`
    does real start-up work and is not one of them.

12. **Action-body convergence.** `query-toolbox-item-bounds`, `query-element-screen-bounds`,
    and `properties-pad.edit` are near-duplicates between WinUI and WPF; back-port the WPF
    `FindRealizedContainer`/`WaitUntilHitTestableAt` hardening into their shared implementation.
    **Done (outline portion, 2026-10-08):** Forms, WPF and WinUI now use
    `DocumentOutlineControl.Snapshot()` for the visible outline tree.
    **Done (2026-12-08):** the hardening is the shared `DesignerToolboxHitTest`, and the bounds
    answer and the Properties pad binding error are `DesignerSurfaceGeometryProbe.ScreenBoundsToJson`
    / `ValueBindingError` (Part IV "DevFlow plumbing").

### Done (2026-08-18)

- WinForms zoom correctness (`RemoteFormsDesignerControl`: `ApplyViewport`, scale-aware
  hit-test/marquee/toolbox-drop/guides/UIA bounds; initial 100% zoom).
- Unified `surface-geometry` contract: shared `DesignerSurfaceGeometry` +
  `DesignerSurfaceGeometryProbe` (`Designer.Presentation/DesignerSurfaceGeometry.cs`), three
  DevFlow actions down to ~3 lines each, three resize tests assert `element` semantics.
- RPC parameter names unified to the WPF superset: `version`/`requestVersion` → `baseVersion`,
  `componentName`/`elementName` → `elementId`, `elementNames` → `elementIds`,
  `parentName` → `parentId`, `controlType`/`itemXaml` → `item` (DTO) — WinForms and WinUI
  clients and child processes (client + `Program.cs` RPC wrapper + host), including a local
  `DesignerToolboxItemInfo` in `DesignerHostService.cs`; all four projects build, WinUI child
  RPC suite green.
- `OpenLensRenderer` crash: `resolving` is now a `ConcurrentDictionary` (was a plain
  `HashSet` mutated from the render pass and the async continuation — `AddIfNotPresent`
  threw `IndexOutOfRangeException` and killed the app mid-test).
- `OpenDevelopDevFlowActions.cs` was missing `using ICSharpCode.SharpDevelop.Widgets;` and
  `using ICSharpCode.SharpDevelop.Designer.Remote;` (wpftmp build would not compile).
- `designer-common.md` Part III matrix and Part II WinForms bug list updated to match.
- TS/JS addin direction decided (investigation closed): the legacy `TypeScriptBinding`
  (SharpDevelop 5.x) and its MonoDevelop port (`mrward/typescript-addin`) are the same
  codebase on two dead JS bridges (Noesis.Javascript x86 / V8.NET) and are not references.
  OpenDevelop's LSP infrastructure is already in place (`LanguageServices/Lsp/`,
  `LspServerRegistry.CreateDefault` registers `.ts/.tsx/.js/.jsx` →
  `typescript-language-server --stdio`; the F# addin shows the addin-side registration
  pattern). Decision made: use the TypeScript 7 Go language server (preview build,
  `@typescript/native-preview` or GA `typescript`, `tsc --lsp --stdio`) and swap the launch
  spec accordingly; 7.1 (Stable 2026-11-10) is API stabilization only, so the LSP client is
  not exposed to the remaining feature gaps. Recorded as P4 item 13 with acceptance
  criteria; the two legacy projects are marked for removal from `SharpDevelop.sln`.
- Open task list (P0-P4) and matching Priority section established in this file.
- **Solution build was red** after the `DesignerSurfaceGeometry` unification: two files were
  missing `using ICSharpCode.SharpDevelop.Designer.Presentation;`
  (`WinUIXamlDesigner.UnoDesignHost/UnoDesignRuntimeHost.cs`,
  `WinUIXamlDesigner.ProGPUHost/ProGpuRuntimeHost.cs` — the same class of miss as the
  `OpenDevelopDevFlowActions.cs` one already listed above), the retired ProGPU in-process
  profile's `SurfaceGeometry()` stub still returned the old `(Rect,Rect,Point)` tuple instead
  of the new `DesignerSurfaceGeometry` record, and `UnoDesignSurfaceControl.cs` had an
  ambiguous `Vector` reference (`System.Numerics.Vector` vs `System.Windows.Vector`, both
  `using`d) once its own `SurfaceGeometry()` needed to construct one. Fixed; full solution
  builds clean again.
- **Two more instances of the "root id is `""`, not "no selection"" bug** (the same class
  already fixed in `WpfSurfaceDesignerControl`/`WpfSurfaceHostService` for hit-testing and
  selection):
  - `WpfViewContent.OutlineContent` walked the OTHER open views and returned the SOURCE
    editor's `IOutlineContentHost` instead of its own - a leftover from the old in-process
    designer, which had no outline of its own to return. In the former tab model, the
    Outline pad showed the XAML text editor's LSP symbol list (one entry, e.g.
    `TextBlock [PaneTitle]`) instead of the designed element tree that
    `WpfViewContent.UpdateOutline` was building and nobody ever displayed. Fixed to
    `=> outline` (matching `FormsDesignerViewContent`/`WinUIXamlDesignerViewContent`, which
    both already just return their own).
  - `DocumentOutlineControl.SelectNodeById(string id)` used `string.IsNullOrEmpty(id)` as its
    "nothing to select" guard, so selecting the WPF root (id `""`) from the surface was
    silently swallowed and the Outline pad never highlighted it even after the root became
    selectable. Changed the parameter to `string?` and the guard to `id == null` - a real
    empty-string id (the WPF root) now works, and every other caller (WinForms/WinUI, which
    pass component/x:Name strings, never `""`) is unaffected.
  - Found by adding `od.outline-pad.content` (`OpenDevelopDevFlowActions.cs`), a new DevFlow
    probe that walks the LIVE `DocumentOutlineControl` the pad is actually showing (not any
    designer's internal tree) — the gap in Part III's own "Outline probes" row: a
    designer-side outline-status action can report a perfectly correct tree while the pad
    displays something else entirely, and no existing probe could have caught that
    divergence. Verified live: before the `OutlineContent` fix the probe reported
    `names: ["TextBlock [PaneTitle]"]`; after, it reports the full designed tree and tracks
    `selected` through a root selection made on the surface.
  - The then-current 12-test cross-designer regression was green after these fixes. This is
    historical only: the 2026-10-20 full `AddInTests` run found the two regressions recorded in
    P1-4 above, so it must not be treated as current verification.
- **WPF mouse-driven mutations were silently not marking the document dirty.**
  `WpfSurfaceDesignerControl`'s four mutation-commit paths (resize/move drag, toolbox drop,
  hit-test/select, Delete key) were fire-and-forget `async void` handlers that called their
  RPC wrapper with `.ConfigureAwait(true)`, trusting the WPF dispatcher's
  `SynchronizationContext` to resume the continuation on the UI thread. Proven unreliable
  live under LibreWPF on macOS: a real drag-resize genuinely committed and rendered (confirmed
  via `od.wpf-designer.surface-geometry` showing the correct new size), but the continuation
  resumed on a thread-pool thread instead (`Dispatcher.Thread.ManagedThreadId` differed from
  `Environment.CurrentManagedThreadId` at that point), so touching WPF objects afterward threw
  a cross-thread `InvalidOperationException` that the `async void` handler silently swallowed —
  `DocumentChanged` never reached `WpfViewContent`, so `MakeDirty()` was never called even
  though the edit had genuinely applied. A user could resize/move/drop/delete via the mouse,
  close the file without touching anything else, and silently lose the change. Fixed by
  converting all four commit methods (`CommitBounds`/`CommitDrop`/`HitTestAndSelect`/
  `CommitDelete`) to block synchronously via `.GetAwaiter().GetResult()` instead — every
  caller is already on the dispatcher thread (they're WPF routed-event handlers), so no
  `SynchronizationContext` capture is needed at all. Matches the already-proven-reliable
  pattern `WpfViewContent.LoadInternal`/`WpfDesignDevFlowActions` already use. Verified live:
  `od.file.is-dirty` now correctly returns `true` after a mouse-driven resize, and the saved
  XAML shows the exact expected `Width`/`Height`.
- **RESOLVED (2026-08-18) - WinUI/Uno resize-drag mutated the wrong element, plus two related
  coordinate/selection bugs, all traced to a single family of root causes and fixed.** Dragging
  a correctly-selected element's own resize handle (e.g. `PrimaryButton`) used to instead mutate
  its PARENT (`RootStack`, a `StackPanel`), adding an unexpected `Margin` attribute while leaving
  the intended child untouched. Reproduced with both `od.winui-designer.select` and a genuine
  mouse drag, ruling out a test-harness-only artifact. Root-caused via live diagnostics
  (temporary `Console.Error.WriteLine` calls in `UnoDesignSurfaceControl.BeginDrag`,
  `UnoDesignRuntimeHost.OnSurfaceElementDragStarted`/`OnSurfaceElementDragCommitted`, and
  `WinUIXamlDesignerViewContent.OnElementDragCommittedOnSurface` - same technique that found the
  WPF dirty-tracking bug above): the synthetic (and real) click on the reported resize-handle
  screen position never actually registered as landing on the handle at all
  (`dragHandle` came back empty from `HandleAt`), so `BeginDrag` silently fell back to treating
  the gesture as a plain element-drag, resolving whatever was under the mis-shifted point -
  `RootStack`, not `PrimaryButton`.

  **Root cause**: `UnoDesignSurfaceControl.ToDesignPoint(Point point)` - the single entry point
  every mouse handler (`OnMouseLeftButtonDown`, `OnMouseMove`, grid-guide dragging, etc.) uses to
  convert a WPF mouse event position into a design-space point - took `point` from
  `e.GetPosition(this)` (relative to the WHOLE surface control, toolbar row included) but only
  adjusted for the ScrollViewer's *scroll* offset, silently assuming `point` was already relative
  to the ScrollViewer (`scroller`) itself. `this`'s own origin sits above `scroller`'s by the
  shared toolbar's height (a fixed, non-scroll offset the formula never accounted for at all), so
  every mouse gesture on the WinUI/Uno canvas - not just resize - resolved to a design-space point
  shifted by that height. Confirmed by comparing `this`/`scroller`/`framePresenter` screen origins
  via a new diagnostic probe (`od.winui-designer.diagnose-screen-anchors`): the gap matched
  exactly. **Fixed** by translating the point into `scroller`'s coordinate space with
  `TranslatePoint` before applying scroll offset and running the viewport math - correct
  regardless of the toolbar's actual height, not a hardcoded constant. Verified live and via
  `WinUIXamlDesigner_ResizeDrag_Uno_SelectionAndHandleTrackRenderedElement` (then one method, since split per cell): `PrimaryButton` itself
  now gets the resized `Width`/`Height`, `RootStack` is untouched, and the exact-delta assertion
  passes (grew by the exact dragged distance).
  - **Fixed** - `WinUIXamlDesignerViewContent.RebuildOutline` cleared `SelectedElementName` on
    every edit. `DocumentOutlineControl.SetRoot` clears `Items` then re-selects the previous id
    via `SelectNodeById` - but under LibreWPF, `TreeView.SelectedItemChanged` for a freshly-added
    `TreeViewItem` doesn't always fire before `SetRoot` returns (its container isn't generated
    yet), while `Items.Clear()`'s own "nothing selected" `SelectedItemChanged` fires
    synchronously. That left a window where `OnOutlineSelectionChanged` had already nulled
    `SelectedElementName` from the clear, but the matching re-selection event was still queued -
    so `od.winui-designer.properties-pad.edit` reported `selectedName: null` immediately after a
    successful edit, even though the edit itself correctly targeted the still-selected element.
    Fixed by restoring `SelectedElementName` directly in `RebuildOutline` rather than trusting
    that event ordering. Verified live and via `WinUIDesigner_PropertiesPadEdit_UpdatesSourceAndRender`
    (green).
  - **Fixed** - `WinUIXamlHost.QueryElementScreenBounds` (used by every DevFlow action/test that
    drives a synthetic click/drag by element name, including the click-selection test below)
    computed the wrong screen point, via two compounding mistakes: (1) it ran `QueryElementBounds`'
    result through `PointToScreen` on `this` (`WinUIXamlHost`, the outer `ContentControl`) rather
    than the actual surface control or its scroll viewport - `this` sits ~26px above the surface
    control's own origin, which itself sits ~32px above the innermost rendered-frame element's
    origin (three different, non-interchangeable screen anchors, measured via
    `od.winui-designer.diagnose-screen-anchors`); (2) `QueryElementBounds`/`nodesByName` report
    element positions in DESIGN-space (verified: the exact same source the resize-drag's own
    `dragStartRect` uses, which live diagnostics showed printing design-local coordinates like
    `(0, 20, 89, 33)` for `PrimaryButton`), not surface-local pixels as an earlier, incorrect
    comment claimed - so the conversion needs the full design-to-surface viewport transform
    (`UnoDesignSurfaceControl.DesignToSurfacePoint`), not a bare `PointToScreen`. Fixed by routing
    through `IWinUIXamlDesignView.DesignToScreenPoint` → `DesignToSurfacePoint` →
    `scroller.PointToScreen` - the same pair `SurfaceGeometry()` itself already used correctly.
    Verified live: synthetic clicks driven from this probe's numbers went from never reaching the
    design surface's mouse handlers at all (`lastPick` stuck at `"no click yet"`) to reliably
    landing on and selecting the correct element on the first attempt.
  - **Now passing** - `WinUIDesigner_ClickOnDesignSurface_SelectsSourceElementInPropertiesPad`,
    which was still failing under `dotnet test` even after the first (incomplete) coordinate fix
    above, now passes reliably through the real test harness once the `QueryElementBounds`
    design-space fix (not just the anchor fix) was in place - confirming the click failure and
    the resize wrong-element bug shared the same underlying coordinate-conversion family, not two
    unrelated issues.

  Full regression check after all of the above: `WinUIXamlDesigner_ResizeDrag_...`,
  `WinUIDesigner_ClickOnDesignSurface_...`, `WinUIDesigner_PropertiesPadEdit_...`, and
  `WinUIDesigner_DragToolboxItemOntoDesignSurface_...` all green individually; full suite run
  pending as of this writing.

### P4 — TypeScript/JavaScript addin (rebuilt, not migrated)

13. **TS/JS support via the existing LSP infrastructure.** This work is implemented by the
    net10 `src/AddIns/BackendBindings/TypeScriptBinding/` addin, not by the obsolete
    `src/AddIns/BackendBindings/TypeScript/` project. Its autostart command locates a native
    TypeScript 7 `tsgo`/`tsc` binary (or `OD_TSGO_BIN`), launches it with `--lsp --stdio`, and
    registers `.ts`/`.tsx` as `typescript` and `.js`/`.jsx` as `javascript`; the addin also owns
    syntax highlighting, completion binding and outline registration.

    The old TypeScript project remains only in stale legacy solution files and may be removed
    from those indexes when they are deliberately maintained. `ICSharpCode.Scripting` is **not**
    removable: current PackageManagement production projects and tests still reference it.
    Treating it as dead would break those consumers. The active `OpenDevelop.Mvp.slnx` already
    contains the net10 TypeScript addin and does not include the old TypeScript or Scripting
    projects.

    **Current acceptance:** `.ts`/`.tsx`/`.js`/`.jsx` open in AvalonEdit through the net10
    TypeScriptBinding addin, with a native TypeScript 7 binary discoverable or explicitly
    supplied. Do not remove `ICSharpCode.Scripting` while PackageManagement consumes it.

### Done (2026-08-20)

- **Shared `GridlineOverlay`** (`Designer.Presentation`) — gridlines drawn as plain `Line`
  shapes because tiled `DrawingBrush` doesn't render under LibreWPF-on-macOS; adopted by both
  WPF and WinUI/Uno surfaces (see `designer-gridlines-bug.md`).
- **Shared `SnapGuideCalculator`** (`Designer.Presentation`) — pure geometry for drag-move
  alignment snapping, relocated from Uno's `ApplySnap` so WPF/WinForms can share it.
- **Shared `SelectionAdornerLayer.SetSecondarySelection`** — dashed secondary multi-select
  outlines, relocated from Uno's `secondaryBoxes` pattern for cross-backend multi-select.
- **Shared `DesignerChildHost`** (`Designer.Server`) — the child-side connect-back/JsonRpc/
  wait-for-shutdown bootstrap, extracted from the WinForms and WPF child `Program.cs` files;
  Uno keeps its own dispatcher pump.
- **Shared `SharedToolbox` pad engine** (`Base/Project/Src/Gui/Pads/SharedToolbox.cs`) — one
  ListBox + grouping/drag state machine with per-scope filtering, replacing the duplicated
  WPF/WinForms `WpfToolbox` and WinUI `WinUIXamlToolbox` state machines; each keeps a thin
  facade. WinForms routes through `SharedToolboxAccess` so a pure WinForms session's pad still
  shows content.
- **Design-theme combo in the shared toolbar** — the Light/Dark toggle button became a combo
  that lists the themes a project actually carries: WinUI/Uno hoists the app's
  `ResourceDictionary.ThemeDictionaries` keys (`AppResourceBuilder.GetThemeNames`), WPF
  enumerates embedded `themes/*.xaml` (`ResolveThemes`), WinForms hides it (no theme concept).
  `DesignerCanvas` gained `DesignTheme`/`SetDesignThemes`/`IsDarkTheme` and
  `ThemeRequested` now carries the theme name (`EventHandler<string>`).
- **Show-names toolbar toggle** — `DesignerCanvas.ShowNames`/`IsShowingNames` (default on);
  toggling hides the control-name label above the selection outline on all three backends.
- **WinForms canvas margin + selection-render fix** — `CanvasMargin = 24` (matching WPF's
  padding) so the root handles are reachable and the `EdgePattern` shows around the form;
  selection adorners track the frame under the new coordinates.
- **Uno selection/guide offset fix** — overlay geometry now maps through a canvas-local
  viewport (`CanvasLocalViewport`, margin folded into the pan) instead of double-applying
  origin+pan.
- **`.Designer.cs`/`.Designer.vb` no longer open a design view** — both secondary display
  bindings reject `*.Designer.*` in `CanAttachTo`; the design view attaches only to the
  primary partial.
- **Shared DDP transport/recovery primitives** (`Designer.Remote` and `Designer.Server`) —
  `DesignerFrameCodec`, `DesignerHostLaunchSpec`, `DesignerHostHandshakeValidator`,
  `DesignerDocumentRegistry`, `DesignerDocumentHostClient`,
  `RecoverableDesignerDocumentHostClient` and `SharedDesignerHostRecovery` now replace the
  former per-designer lifecycle copies. Contract tests cover codec, launch, handshake,
  registry, pooling and recovery; Forms, WPF and Uno add spawned-child coverage.

## Priority

As re-triaged on 2026-12-08 (the P0-P3 items not listed here are closed):

1. P1-4: closed on 2026-12-09 (macOS, LibreWPF/LibreWinForms). A full `AddInTests` run on
   2026-12-08 (159 tests, 17 failed, 19 skipped as Windows-only) ran at a load average above 20
   beside other builds and before the designers became Extensibility contributions (`8bfa41c6f0`).
   Its six designer failures were rerun one at a time on the reworked code: five pass as they are
   (`OpenXamlFile_LoadsDesignerWithToolboxAndOutline`,
   `WpfDesigner_TitleBarClickSelectsWindowAndDoubleClickOpensLoaded_LibreWpf`,
   `LibreWinFormsDesigner_DocumentOutline_ShowsControlTreeWithToolboxIcons`,
   `WinFormsDesigner_TitleBarClickSelectsFormAndDoubleClickOpensLoad_LibreWinForms`,
   `ContextMenu_GotoDefinition_InWinFormsForm_MovesToTheDesignerFileDeclaration`), and
   `OpenAppXaml_ShowsCodeEditorOutline` was a real regression from the WinAppVSCE server switch
   (`81e8a4ed75`: elements arrive as `Class` symbols named `Type (xName)`), fixed in `1184efd4d4`.
   The other eleven failures are outside the designers (find references, code actions, F#/VB and
   Razor language names, NuGet search, Database Explorer, CodeLens) and are not tracked here.
2. Done in `../opendevelop-addins` `35ed8dc8`: the GTK and MewUI bounds actions and WinUI's
   properties-pad edit use `ScreenBoundsToJson` and `ValueBindingError` (WinUI's bounds answers keep
   their own shape, which carries `name`). Verified against a local IDE: MewUI's
   `MewUIDesigner_RendersRealMewUIControlsWithLayoutBounds` passes through the shared bounds answer;
   GTK's toolbox-drag journey fails identically before and after the change (no pointer events
   reach a test-mode window that is not in front on macOS), so it says nothing about the helpers;
   called directly over DevFlow, GTK's `query-element-screen-bounds` and
   `toolbox.query-item-bounds` answer the shared shape (centre = origin + size / 2) and keep their
   own `success:false` errors for an unknown id or type.
   `opendevelop-addins` `70047598` moved its LibreWPF pins to 0.1.0-preview.69.121.1. The add-ins need an
   OpenDevelop release after `v5.9.8` for that anyway (the Designer contribution, protocol 72). The
   grid-track `row`/`isRow` follow-up no longer applies: GTK and MewUI use the IDE's generic design
   view (`757a241e`) and their own host clients are gone.
3. P4 is implemented by the `TypeScriptBinding` addin (see item 13); `ICSharpCode.Scripting`
   stays, because PackageManagement uses it.

The product-facing backlog (parity gaps between the five designers) is the
[functional-gap audit](#functional-gap-audit-2026-10-28) at the top of this file, not this list.

---

# Part V — Acceptance gates and references

## Acceptance gates

- The three real project types open the correct adapter and render, select, edit, save, and
  recover through the **same** `IDesignHostClient`.
- No DTO contains a WPF/WinUI/WinForms/runtime CLR object or a `System.Type`.
- Every mutation carries session/document/generation/base-version; a stale request is rejected
  and cannot overwrite newer source.
- A crash/timeout/rebuild recovers solely from host-owned state; project assemblies never
  load into OpenDevelop (WPF's `AddProjectDlls` IDE-side reflection is the one open violation).
- Selection authority is in the child; the host never runs a second selection model.
- Frame traffic is bounded and backpressured; no unbounded frame queue exists.
- Tests cover open/edit/flush/save races, stale versions, invalid XAML recovery, crash/restart,
  and simultaneous projects with incompatible runtimes.

## Shared shell contracts completed (2026-08-24)

- `DesignerSelectionController` is the common ordered multi-selection authority for all five
  designers. It exposes `SelectedIds`/`SelectedNodes`, an explicit primary selection, and
  Replace/Add/Toggle/Remove operations; it restores the entire set by stable id after a tree
  rebuild. Backends no longer keep a second host-side selection list.
- `DesignerPadController` is the runtime-neutral bridge from that selection set to Outline and
  Properties. Outline follows the primary selection, while Properties receives either one adapter
  or a `DesignerMultiPropertyAdapter` exposing the common-property intersection and broadcasting
  edits to every selected backend adapter; tree refresh, stable-id reselection,
  Outline-to-surface commits and the re-entry guard remain centralized.
- WPF, WinUI and WinForms publish their native surface selection sets into the controller. GTK 4
  and MewUI support the same programmatic contract plus Ctrl-click toggle selection. Native code is
  limited to hit testing, drawing adorners and constructing backend property adapters.
- `DesignerDevFlowResults` provides the stable JSON envelopes used by all five designers for
  selection, Toolbox filtering, failures and host restart results. Every multi-selection action
  now returns `success`, ordered `selectedIds`, `primarySelectedId` and `selectionCount`; tests
  parse that contract rather than backend-specific fields or strings.
- `SharedDesignerHostPoolTests` exercises forty acquire/release cycles with five concurrent
  documents and periodic invalidation. The acceptance condition is zero leaked leases and no more
  than one live connection after every recovery cycle.
- The live integration gate remains pad-based: GTK 4 and MewUI tests assert the actual Tools,
  Outline and Properties hosts, not only designer-internal state, and edit a common property
  through the realized Xceed `PropertyItem` while multiple elements are selected. The persisted
  source proves the edit reached every adapter. Representative WPF, WinUI and WinForms paths
  consume the same selection/Toolbox/DevFlow contracts.
- `DesignerChildHost` is also the common failure boundary: startup, transport and shutdown
  exceptions are written to the captured child log and become exit code 1. They never escape
  `Main` as a CoreCLR `abort()`, preventing disposable designer hosts from producing macOS crash
  dialogs while retaining the full diagnostic for host recovery. WPF additionally guards its
  main-thread dispatcher pump, which necessarily sits outside the common worker-host boundary.
- `DesignerCommandController` now owns the standard Undo/Redo/Delete registration shape for all
  five designers, stable command names, re-entrancy protection and capability snapshots. GTK 4
  and MewUI report authoritative `CanUndo`/`CanRedo` flags from each child document after every
  mutation instead of treating a live host as an always-enabled history stack; their routed UI
  commands use the same predicates as DevFlow and `IUndoHandler`.
- Rapid source/design/close transitions no longer leave AvalonEdit's delayed hover callback
  touching a disposed `DocumentHighlighter`: `CodeEditorView.Dispose` detaches its input/render
  handlers and the queued callback checks the view lifetime. The combined GTK→MewUI integration
  run is the regression gate because it repeatedly closes source-backed designer windows in one
  application process.
- `DesignerElementNode` now carries the same neutral `DesignerEventInfo` collection previously
  available only on the WinForms flat component snapshot. Properties-pad adapters can therefore
  expose backend events/signals through `ICustomTypeDescriptor` without loading runtime types in
  the IDE. `DesignerMultiPropertyAdapter` intersects both properties and events, reports mixed
  property values, broadcasts edits, and rolls back already-written targets if a later target
  rejects a multi-edit. Event binding is rejected unless every selected adapter supports it,
  preventing a silent partial binding.
- WinForms and WinUI retain their native metadata adapters; GTK 4 and MewUI now implement the same
  Xceed `IPropertyGridEventSource` plus UI-neutral `IEventBindingHost` path. WPF participates in
  the common property/multi-selection contract, but host-side event serialization remains an
  explicit backend gap rather than a shell exception.

## Visible-designer loading convention (async, no needless reload)

Every out-of-process designer backend's `ViewContent.LoadInternal` follows the same shape when a
visible designer needs a load. In the side-by-side workbench both panes initialize as they become
visible; moving focus between Source and Design neither hides a pane nor starts a reload. The same
rules also cover an explicit reload after source edits:

1. **Skip entirely when nothing changed.** Compare the incoming source text against the text used
   for the last successful load. If it's identical AND the out-of-process session is still alive,
   just re-assign `UserContent` to the existing canvas and return - no RPC at all. This is the
   fix for the common case of moving focus between panes without editing. The same holds while
   the load for that text is **still in flight**: keep the text the current load was started
   with until that attempt finishes (applied, failed or faulted), and return when an identical
   one arrives. Comparing only against the last *successful* load restarts a slow first load on
   every focus change - the host's Form window taking focus on Windows made the WinForms designer
   do exactly that in a loop.
2. **Never block the dispatcher on the acquire/open/update round-trip.** `LoadInternal` starts the
   async chain and returns immediately; it must not call `.GetAwaiter().GetResult()` on the
   acquire/open/update calls. Two ways to get the continuation back onto the dispatcher safely:
   marshal explicitly via `SD.MainThread.InvokeAsyncAndForget(...)` (`FormsDesignerViewContent
   .LoadRemoteDesigner`/`LoadRemoteDesignerAsync`), or simply omit `ConfigureAwait(false)` so the
   continuation naturally resumes on the dispatcher's captured `SynchronizationContext`
   (`WpfViewContent.LoadDesignerAsync`) - either is fine, pick whichever reads more naturally for
   the backend; do not mix them within one method.
3. **Show the shared loading chrome immediately**, before the round-trip starts, via
   `DesignerCanvas.SetLoading(true, message)`. Reuse the existing canvas instance (dimmed under
   the overlay) when one is already up from a previous load; only construct a bare placeholder
   `DesignerCanvas` for this view's very first load, when no real surface control exists yet.
   Clear it (`SetLoading(false)`) once the round-trip finishes, whether it succeeds or fails.
4. **Guard every applied result with a monotonic load-generation token**, the same
   compare-before-apply shape the codebase already uses for edit flushes
   (`remoteDocumentVersion`/`BaseVersion` in `FormsDesignerViewContent`/`WpfViewContent`'s
   `FlushAsync` calls). Increment a `long loadGeneration` field at the top of every load
   attempt, capture it locally, and check it still matches the field before touching
   `remoteControl`/`surfaceControl`/`UserContent` when the async work completes - a load that
   was superseded by a newer one (the user switched files/tabs again, or edited the source, while
   the previous acquire/open was still in flight) must discard its result instead of clobbering
   newer state. The same check doubles as the Dispose-race guard (also check `IsDisposed`/
   `disposing`).
5. **No DDP wire-protocol change is needed for any of this.** `DesignerSessionState` has no
   "still connecting" state and does not need one - loading is a pure client-side condition (an
   in-flight `Task`), not something the child host needs to know about.

`SharedDesignerHostBroker<T>`/`SharedDesignerHostPool<TKey,TConnection>` already keep one child
process alive across file opens/closes independently of any single ViewContent (their own gate
is re-entrancy-safe) - the reload-avoidance above is purely a ViewContent-layer concern; it does
not change how the shared broker/pool behaves.

## Window chrome and coordinate ownership (2026-10-02)

Two rules, learned by breaking them. Both are about where a designer may put things that are
not the design itself.

### Chrome belongs to the host, never to the canvas

The WinForms designer already does this, and its own code says why. `Form.DrawToBitmap` paints
the **outer window** - border and caption - into the frame bitmap, and the host then:

- subtracts `RootClientOffset` from an incoming surface point before comparing it against
  client-space control bounds (`HitTest`),
- adds the same offset back when reporting bounds (`SurfaceLocation`),
- on the portable host, reserves `PortableFormTitleBarHeight` (30) and paints a simulated title
  bar, applying the identical offset in both directions.

The canvas takes no part in any of that. So when a framework's toolkit cannot put its own
decoration in the pixels - a GTK window's title bar is drawn by the window manager and is not in
the widget tree at all - the answer is still the host: **the host synthesises the chrome into the
texture it renders and accounts for it in its own coordinate conversions.** Do not teach the
canvas about windows.

That mistake was made and reverted in `dba7025f4b` / `16836ded89`: a `RootIsWindow` flag, a
caption and border drawn by `DesignSurface`, and a protocol field, host flag, client property and
devflow field to feed it. It bought a title bar and cost correct hit-testing.

### The canvas has exactly one coordinate rule

> The host reports **surface** coordinates. The canvas maps surface <-> design with
> `DesignViewport.SurfaceToDesign` / `DesignToSurface`. Any conversion between surface and a
> framework's own client coordinates is the **host's** job.

Anything that moves the rendered content relative to the viewport that `SurfaceToDesign` maps
against breaks every mouse gesture by a fixed offset. It has now happened twice:

| Change | Offset | Symptom |
|---|---|---|
| reading raw `panX`/`panY` instead of `viewport.PanX/PanY` when placing `viewportCanvas` | 32px | bitmap, selection outline and click hit-testing all disagreed |
| shifting the content down by a caption inside `viewportCanvas`, so a title bar had room | 22px | every click resolved one caption too high in design space; clicking Run selected the window |

Both are documented above the `viewportCanvas` placement, because that is where the invariant is
enforced.

### Diagnosing an offset

A click that selects a neighbour, the parent, or nothing at all is almost always this, not a
broken backend. The procedure that located both cases:

1. `od.gtk-designer.bounds <id>` gives the element's **design**-space rect;
   `od.gtk-designer.query-element-screen-bounds <id>` gives its reported screen rect. If the
   screen rect is the design rect plus a constant and is **not scaled** by the zoom, the
   reported mapping is suspect.
2. Click a vertical line of points down the canvas with the DevFlow pointer action and record the
   selected id at each. Transitions should be monotonic and match the document order. A repeated
   band of the root between children, or a child appearing above one that precedes it in the
   document, means the mapping is off by a fixed amount.
3. Compare the reported `zoom` against the actual scale: the `DesignSurface` bounds from
   `GET /api/v1/ui/tree` divided by the design size. `zoom: 1` while the surface is 468px wide for
   an 800px design is a contradiction worth chasing.

Two gotchas when driving this by hand: `od.gtk-designer.hit-test` takes **canvas** coordinates,
not screen coordinates, and `od.gtk-designer.show-source` is a one-way switch to the source view
with no counterpart to switch back, so a later click lands in the text editor.

### Checklist for a designer that wants to show chrome

- [ ] The host composes the chrome into the frame it renders; the canvas is untouched.
- [ ] The frame it reports is the size of the bitmap **including** the chrome.
- [ ] `HitTest` subtracts the chrome offset before comparing against the framework's own bounds.
- [ ] Reported element bounds add it back, so selection outlines line up with the picture.
- [ ] The offset is a single named constant used in both directions, like
      `PortableFormTitleBarHeight`.

## References

- [`winforms-designer.md`](winforms-designer.md), [`wpf-designer.md`](wpf-designer.md),
  [`winui-designer.md`](winui-designer.md), [`xaml-services.md`](xaml-services.md).
- Existing code: `FormsDesigner/*`, `WpfDesign/*`, `WinUIXamlDesigner/*`,
  `src/Main/Designer/Designer.Remote/`, `src/Main/Designer/Designer.Presentation/`,
  `src/Main/ICSharpCode.SharpDevelop.Widgets/Project/DesignerCanvas.cs`.
- StreamJsonRpc: https://github.com/microsoft/vs-streamjsonrpc
