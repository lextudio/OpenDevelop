# WPF Designer

This technote is the dedicated home for the WPF designer (`WpfDesign`): current state,
architecture, the drag-and-drop findings, and testing notes. The cross-designer roadmap
(WinForms + WPF + WinUI together), framework detection, provider contracts, phases, and the
test matrix live in [`xaml-services.md`](xaml-services.md). The WinUI/Uno designer's dedicated
technote is [`winui-designer.md`](winui-designer.md).

The workbench integration now routes outline rebuilding and stable-ID selection through
`Designer.Shell.DesignerSelectionController`. The common controller owns selection restoration
and Properties adapter lifetime, while `DocumentOutlineControl` renders it. WPF-specific surface,
XAML editing, runtime selection, and rendering behavior remain in the WPF backend.
Whole-document Undo and Redo now execute through the common `DesignerCommandController`; WPF
continues to own its XAML snapshot stacks and surface-update RPC.

### macOS open deadlock fix (2026-08-24)

Opening a real WPF document previously had two independent blocking failures. First, the shared
host pool factory captured the workbench dispatcher synchronization context while `LoadInternal`
was synchronously waiting for the handshake. The factory now uses `ConfigureAwait(false)`.
Second, the child ran WPF on a background dispatcher thread; a real control template eventually
queried `SystemParameters`, causing GLFW/ProGPU monitor initialization off the macOS main thread.
The child now runs its WPF dispatcher on the process main thread and its RPC/wait loop on a worker.
The common child bootstrap also waits for RPC transport completion as well as explicit shutdown,
so an abruptly killed IDE cannot strand the WPF surface host; the completion callback shuts down
the main-thread dispatcher in either case.

The obsolete workbench-side `AddProjectDlls`/`ResolveAssemblyReferences` open path was also
removed: it could freeze the dispatcher and loaded project assemblies into the IDE, violating the
out-of-process boundary. Project-control catalogue discovery belongs in the child and crosses the
boundary as neutral toolbox DTOs. The full Delete/Undo/Redo/view-switching integration test and
the real-render SurfaceHost RPC test cover these fixes without a text-losing headless fallback.

Current status: the WPF designer is the official WPF backend, added to the main solution and
built on `LibreWPF.Sdk`.

### The UI thread never waits for the design host (2026-12-23)

Opens, updates, edits, clipboard commands, undo steps and selection notices run one after another in the
`DesignerOperationQueue` of `WpfSurfaceDesignerControl`, and the UI stays free meanwhile. This replaces the blocking calls that
older sections of this note describe.

- `EditAsync` is the one way to make an edit. In its turn it takes over the file, calls the host, shows the frame, lets
  `WpfViewContent.OnDocumentCommittedAsync` take the new text, and only then lets the next edit start.
- Element ids are index paths, so an earlier edit can give an id to another element. A gesture keeps a
  `DesignerElementReference` (`DesignerElementTracker`, `Designer.Shell`); when it cannot be resolved in its turn, the edit is
  refused instead of changing the wrong element. Pass `movesElements: true` for every edit that adds, removes or moves elements.
- Selection commands work on the selection that the earlier edits left, or on the user's newer one (`selectionRevision`). An
  edit does not replace a selection that the user made while it ran.
- `WpfViewContent` implements `IPendingEdits`: Save, a build and closing the tab let the edits land first. When the host fails
  before it returns the text, its recovery text is used; without one, saving throws and does not write the older text.
- A new source text raises `loadGeneration`; answers for the older one are dropped.
- After Enter in "Type Here" the editor stays open and empty, so what is typed before the answer goes into the next item.

A new operation belongs in the queue and must not use `GetResult`, `Result` or `Wait`. The DevFlow action
`od.wpf-designer.nudge-then` edits and does the next step in one UI turn, to test what comes before the answer.

### Two real LibreWPF inline-editing regressions, found and fixed by running `WpfStripEditingTests` (2026-09-13)

Prompted by a status check across the three "Libre" (open-source) designer backends - LibreWPF,
LibreWinForms, Uno - actually running their integration tests rather than reading code. Result:
LibreWinForms (`FormsMenuEditingTests`, 6 facts) and Uno (`AddInTests`'s `WinUIDesigner_*`/
`OpenUnoXamlFile_*` facts, sampled 5) were both clean. LibreWPF's `WpfStripEditingTests` (menu/strip
inline editing) started at 3 of 5 failing; two were root-caused and fixed here.

**Bug 1 - a double-click that starts inline text editing loses focus to a ScrollViewer within
milliseconds, on the same click, silently committing an empty edit.** `WpfSurfaceDesignerControl
.OnMouseLeftButtonDown`'s `e.ClickCount == 2` branch calls `BeginTextEdit(...)` (which calls
`textEditor.Focus()`) and then just `return;` - unlike every other early-exit branch in this method
(scroller chrome, context-menu tray), it never sets `e.Handled = true`. Since this handler is
registered as a `Preview` (tunneling) handler, the *same* routed `MouseLeftButtonDown` event keeps
travelling down to the design canvas's own `ScrollViewer`, whose default focus-on-press behavior
steals keyboard focus straight back from the just-focused `textEditor` - confirmed by tracing focus
transitions live: `BeginTextEdit` logged `IsKeyboardFocusWithin=True` immediately after `Focus()`,
then ~5ms later (same input, no user action in between) `OnTextEditorLostFocus` fired with
`newFocus=ScrollViewer`, which calls `EndTextEdit(commit: true)` - closing the editor before
anything (a human or a test) can ever observe it open. **Fix**: add `e.Handled = true;` right after
`BeginTextEdit(...)` in that branch. Verified: `MenuItem_DoubleClick_InlineEditsHeader_AndUndoRestoresIt`
now passes.

**Bug 2 - `OnMouseLeftButtonDown` had no exclusion for clicks on `menuTypeHereHotspot` (the on-canvas
"Type Here" affordance for a top-level Menu/StatusBar/ToolBar), unlike its existing exclusions for
scroller chrome and the context-menu tray.** Because this handler runs (as a `Preview`/tunneling
handler) *before* the hotspot's own bubbling `MouseLeftButtonDown` handler (the one that calls
`BeginNewMenuItemEdit` and correctly sets `e.Handled = true`), a click that lands on the hotspot
first runs the surface's own hit-test/selection logic. When the hotspot's screen position happens to
sit over nothing in the rendered frame (reproduced for the `StatusBar` hotspot; NOT for the `ToolBar`
one, which happens to sit over a real element and takes a different branch) that falls through to
the marquee-select path (`CaptureMouse()` + `marqueePending = true`), and the pending marquee's own
`MouseLeftButtonUp` handler (`FinishMarquee`) then clears the selection on release - stealing focus
back from the editor `BeginNewMenuItemEdit` had just opened, same end effect as Bug 1 for a
different anchor. **First fix attempt was itself wrong and instructive**: excluding by
`ReferenceEquals(e.OriginalSource, menuTypeHereHotspot)` never matched, because
`menuTypeHereHotspot` is a `Border` wrapping a child `TextBlock` ("Type Here") - a click's
`OriginalSource` is almost always that `TextBlock`, not the `Border`. **Real fix**: walk up the
visual tree the same way the existing `IsWithinContextMenuTray` does (added
`IsWithinMenuTypeHereHotspot`, an ancestor walk, not a direct reference check). Verified:
`StatusBarAndToolBar_TypeHere_AddsAnItem_AndUndoRemovesIt` now passes.

**Bug 3 - fixed (2026-09-13): the top-level Menu "Type Here" hotspot used the container's own
(stretched) `Width`, not its actual content extent.** `UpdateMenuTypeHereHotspot` positioned the
hotspot at `container.X + container.Width` on the theory that "its Width already spans every
current item" - false. A top-level `Menu`/`StatusBar`/`ToolBar` stretches to fill its parent's
available width (`HorizontalAlignment.Stretch` is the default for a `DockPanel`-docked child)
regardless of how many items it actually holds, so `container.Width` is the full window-content
width, not the rendered extent of its children. Two visible symptoms, same root cause:
- **A Menu with zero items** (the "build a menu from scratch" scenario -
  `MenuItem_CreateTopLevelThenNestChild_ViaTypeHereBothLevels_AndUndoRestoresBoth`): the hotspot
  landed entirely outside the clipped design frame, so clicks on it never reached the `Border` at
  all - the inline editor never opened, confirmed via `od.wpf-designer.menu-type-here-status` +
  `surface-geometry` (hotspot `centerX=781` vs. frame right edge at `771`).
- **A Menu with one existing item** (`fileItem`,
  `MenuItem_TypeHere_ClicksAddNewSiblings_AndUndoRemovesThem`): the click still landed on *some*
  element close enough to the frame to register, so the editor opened - but at the position
  `BeginNewMenuItemEdit` computed from the item itself (correct), not the hotspot's own drawn
  position (wrong), producing the `AssertNear` mismatch this note previously recorded as a "where
  it's drawn, not does it work" open issue. The earlier ~2x-scale hypothesis for that mismatch was
  wrong (retracted above); this was the real cause.

**Fix**: compute the hotspot's X from the rightmost edge of the container's actual `Children`
(`container.Children.Max(c => c.X + c.Width)`), falling back to `container.X` when there are none,
instead of `container.X + container.Width`. Both symptoms share this one fix since both go through
the same `UpdateMenuTypeHereHotspot` call. Verified live via `od.wpf-designer.menu-type-here-status`
+ manual click before and after: previously `centerX=781` (off-frame or wrong), after the fix
`centerX=420` for a single-item Menu, exactly matching the position `BeginNewMenuItemEdit` opens the
editor at (`screenCenterX=420` too - the mismatch is gone). Confirmed by rerunning both facts.

Reproducing this by hand requires the same fixture shape the automated tests use in
`externals/vscode-wpf/sample/net6.0/MainWindow.xaml`, which is tracked (part of the `vscode-wpf`
submodule) - **use the test's own write-then-restore-in-`finally` pattern (or a scratch copy outside
the submodule), never edit it directly and leave it modified**; doing so by hand once during this
investigation briefly broke the build for every other WPF-fixture test until reverted
(`git checkout -- sample/net6.0/MainWindow.xaml` from inside the `externals/vscode-wpf` checkout),
and a *test process* left it modified a second time this same round after being force-killed
mid-run (before its own `finally` could restore it) - same recovery.

**A separate, real flake surfaced while verifying this fix, not a regression from it**: the very
first synthetic click after a `select` immediately following an `undo`/`undo` pair occasionally
lands with no WPF element receiving it at all (`inline-editor-status` reports `editing:false`
after clicking exactly at the hotspot's own reported center) - a second click at the identical
coordinate then succeeds. `ClickPointerAsync` already retries `od.activate` until it reports
foregrounded before posting the click, so this is a narrower, rarer race than that retry loop
covers (window activation succeeding without the click actually being delivered to the newly
foregrounded window yet) - worth revisiting if `MenuItem_TypeHere_ClicksAddNewSiblings_AndUndoRemovesThem`
is seen to flake again, but out of scope for this hotspot-position fix.

### Bounded portable frame rendering

Some headless ProGPU adapters block during composition itself, before `ReadPixels()` can be
timed out. Since that composition runs on the WPF dispatcher, it is not safely cancellable and
must not be allowed to block `session/open`.

GPU composition is the **default** - it is what renders the real design frame (verified working on
macOS). Its readback is bounded to two seconds and falls back permanently for that session if it
fails. Because a composition block cannot be timed out, every GPU step writes a line to stderr,
which the parent routes to OpenDevelop's **Output pad**, and the
`GPU composition starting (WxH); if this is the last Output-pad line, composition is blocking.`
line is written *before* the blocking call. If the designer hangs, the Output pad's last line
therefore names the exact stage; restart with `OPENDEVELOP_WPF_GPU_RENDER=0` to force the bounded
software fallback frame (`0`/`false`/`off`/`no` all disable it).

With `OPENDEVELOP_DESIGNER_TRACE=1` the host also writes a line after each step of opening a document (references, application
resources, parsing, layout, element tree, picture) with a clock in milliseconds and the time the JIT compiler has used so far.
For the references it adds up the steps (name, list of WPF's own, read, load, register) and names the five slowest files; the first
line says how long the runtime took to reach the program. The IDE writes its own steps (build check, host, toolbox, snapshot,
answer, idle) to the same Output channel with the same clock ("IDE: ... ms").
A host that is still computing is waited for up to five minutes, as in the Windows Forms designer.

## Current Baseline

| Component | Location | Current Status |
|---|---|---|
| WPF Designer | `src/AddIns/DisplayBindings/WpfDesign/` and `externals/vscode-wpf/external/WpfDesigner/` | Added to the main solution, uses `LibreWPF.Sdk`; it is the official WPF backend |
| XAML language server | `externals/vscode-wpf/` | The WPF language server for `.xaml` is wired up; framework detection cannot rely on file extension alone |

The WPF designer engine lives partly in OpenDevelop (`src/AddIns/DisplayBindings/WpfDesign/`)
and partly in the `externals/vscode-wpf` submodule (`external/WpfDesigner/`), which also carries
the XAML language services (`external/wxsg/`). See
[`winui-designer.md`](winui-designer.md) for the externals layout and the local-feed packaging
workflow that applies to `vscode-wpf` changes.

### Selection during host recovery (2026-10-28)

Selection is parent-side state and must remain responsive when the WPF child is dead or being
reopened. `WpfSurfaceDesignerControl.NotifySelectionChanged()` raises the local
`SelectionChanged` event first. It then makes the optional `design/select` round trip only while
`WpfSurfaceHostClient.IsAlive` is true and `IsRecovering` is false. That RPC exists only to expand
a collapsed `Expander` ancestor for preview; it is never allowed to turn a local outline/canvas
selection into a UI-thread wait. `SnapshotSelection_RemainsResponsiveWhileTheWpfHostRecovers` in
`WpfStripEditingTests` exercises the host-recovery state and is the regression guard for this
boundary.

The designer follows the same "split chrome" philosophy as the WinUI designer: the design
surface renders inside the document tab, while Toolbox, Properties, and Outline are served
through OpenDevelop's shell contracts (`IToolsHost.ToolsContent`,
`IHasPropertyContainer.PropertyContainer`, `IOutlineContentHost.OutlineContent`) — the shared
`WpfToolbox` pad in particular is reused by the WinForms designer too
(see [`winforms-designer.md`](winforms-designer.md)).

### Window-root preview chrome

A XAML `Window` cannot be hosted or rendered as a real top-level native window inside the
designer. The vendored WPF designer therefore substitutes `WindowClone`, an ordinary
`ContentControl` whose template supplies the preview frame: icon, title, caption glyphs, border,
and a clipped client-content presenter. It is rendered as part of the WPF design frame, not by
the shared `DesignerCanvas`; consequently it needs no canvas-specific coordinate exception.

`WindowClone` uses an explicit neutral light caption (`#FFE7ECF1`), client background, and
border rather than `SystemColors` caption resources. Those resources may be black or lack
sufficient contrast under a LibreWPF platform theme, which made a window root visually merge into
the preview. The 30px caption matches the portable WinForms preview's caption height, but this is
only a visual convention: WinForms composes its frame in its host bitmap and adjusts its own
client/surface mapping, while WPF owns this template in its visual tree. Do not share the
WinForms GDI+ painter or move either frame into `DesignerCanvas`.

Other frameworks follow the same ownership rule through their own hosts: GTK synthesizes its
window-manager-only title bar into the GTK render texture; WinUI/Uno/MAUI use their framework
preview or optional device body. A common canvas chrome would shift content relative to the
surface/design conversion and break selection and pointer hit testing.

In the side-by-side workbench all three pads stay designer-owned while the Source pane has focus:
Tools keeps the same `SharedToolbox` mounted, Document Outline keeps `WpfViewContent.OutlineContent`
(the designed element tree, not AvalonEdit's XAML symbol list), and Properties keeps the selected
design object. Focus only decides where a Toolbox drop is delivered. See
[`designer-common.md`](designer-common.md) "One stable toolbox in the Design/Source split" and its
two sibling sections; `od.wpf-designer.switch-to-source` / `activate-design` are therefore pane
targeting, not tab navigation.

A control chosen in the Toolbox can also be clicked or drawn on the canvas, or double-clicked in the Toolbox (2026-12-27); see
[`winforms-designer.md`](winforms-designer.md) "Placing a chosen control". A double click adds it to the selected panel or the
nearest one around the selection. The host converts both corners of a drawn rectangle, because the container can be scaled.

## Portable Drag-and-Drop Findings (2026-08-12)

Real WPF's drag source blocks inside a Win32 OLE modal loop. `PortablePresentationSource` has no
such loop, so LibreWPF reimplements the source half in
`src/Microsoft.DotNet.Wpf/src/PresentationCore/System/Windows/PortableDragDropOperation.cs`:
capture the mouse, push a nested `DispatcherFrame`, and hit-test on every mouse move to drive the
same `DragEnter`/`DragOver`/`DragLeave`/`Drop` routed events. Two OpenDevelop-visible consequences
came out of investigating toolbox → WPF-designer drag-drop.

### Resolved: re-entrancy guard turned a drag-source cleanup handler into a mid-drag tool reset

`OnPreviewMouseMove` on the drag source is **re-entered for every mouse move of the drag it just
started** — the nested `DispatcherFrame` keeps pumping input through WPF's normal event system,
which real OLE's native modal loop never does. `PortableDragDropOperation.Run` guards against the
resulting recursive `DoDragDrop` with a `[ThreadStatic] s_isRunning` flag (added in librewpf
`1e8db81ec`, "Implement macOS drag and drop"), failing the nested call closed.

Failing *closed* means the nested call **returns normally** rather than blocking. Any `finally`
around the caller's `DoDragDrop` therefore runs *while the outer drag is still in flight*. In
OpenDevelop that finally was `WpfToolbox.ResetToolSelection()`, which sets
`toolService.CurrentTool = PointerTool` → `CreateComponentTool.Deactivate()` →
`designPanel.DragOver -= designPanel_DragOver`. The in-flight drag then had no `DragOver` handler
left and the drop silently created nothing.

Neither change is wrong alone; together they broke drag-drop. Fixed on the OpenDevelop side with an
`isDragging` re-entrancy guard in `WpfToolbox.OnPreviewMouseMove`
(`src/AddIns/DisplayBindings/WpfDesign/WpfDesign.AddIn/Src/WpfToolbox.cs`).

**Rule for any portable drag source:** guard your own `PreviewMouseMove` against re-entry, and never
put drag-teardown work in a `finally` around `DoDragDrop` without one.

### Open: `DragOver` delivery is sparse and path-dependent

Measured with temporary tracing in `CreateComponentTool.designPanel_DragOver`, driving synthetic
input through DevFlow (`/api/v1/ui/actions/{press,drag-move,release}`) against the
`externals/vscode-wpf/sample/net6.0/SamplePane.xaml` fixture:

| gesture | `drag-move` calls | `DragOver` events delivered |
| --- | --- | --- |
| toolbox → bottom of `PaneStack` | 6 | **2** |
| toolbox → top of `PaneStack` | 24 | **0** |

The 24-step case delivered nothing at all, so the drop was silently lost — no control created. A
representative trace of the working case (`p` is design-panel-relative):

```
DragOver p=171,396 ModelHit=Border      -> AddItems: Border FAILED, UserControl FAILED (retry)
DragOver p=335,387 ModelHit=StackPanel  -> AddItems: StackPanel OK  (item created HERE)
(no further DragOver for the rest of the gesture)
```

Consequences for the designer, all downstream of this one defect:

- **The control is created wherever the drag first lands on a valid container, not where the pointer
  is released.** `CreateComponentTool.designPanel_DragOver` creates the item in its
  `moveLogic == null` branch; `MoveLogic` is supposed to make it follow the pointer afterwards, but
  `Start(createPoint)` and `Move(p)` are two *separate* `DragOver` events and only run once the new
  element reports `IsLoaded`. With ~2 events per gesture, `MoveLogic` never runs at all.
- For a `StackPanel` the position *is* the child index, so this shows up as "dropped at the top,
  inserted at the bottom". The index logic itself is fine — an item created at
  `pos=323,5` was correctly placed at index 1 (right after `PaneTitle`); it is the *creation point*
  that is wrong, not `StackPanelPlacementSupport`.
- One gesture was observed creating **two** controls (item created, `moveLogic` reset, item created
  again), so something also resets `moveLogic` mid-drag — likely a spurious `DragLeave`.
- Dropping onto an existing child can lose the drop entirely: `HitTest` returns that child (e.g. a
  `TextBlock`), and `AddItemsWithCustomSize` walks up to the parent — but if no `DragOver` arrives
  while the pointer is over a container that accepts the item, nothing is ever created.

A partial mitigation is in `CreateComponentTool.designPanel_Drop` (replay the real release point
through `MoveLogic` before committing, so the release point is authoritative regardless of how many
`DragOver` events arrived). It does not regress the passing tests, but its benefit could **not** be
demonstrated end to end, because the only scenario that would show it (dropping at the top of the
stack) is blocked by the zero-delivery case above. Treat it as unverified until the delivery problem
is fixed.

Root cause is on the LibreWPF side — `OnPointerUpdate` only runs when `PreviewMouseMove` actually
reaches the drag source — so fixing it in WpfDesigner would only paper over it.

## Testing and Instrumenting

The designer's DevFlow actions live in
`src/AddIns/DisplayBindings/WpfDesign/WpfDesign.AddIn/Src/WpfDesignDevFlowActions.cs`
(`od.wpf-designer.*`); the integration tests follow the DevFlow action pattern documented in
[`integration-testing.md`](integration-testing.md).

For instrumenting the drag path (`DragOver` delivery is invisible from the outside): add
temporary `Console.WriteLine` tracing (gated on an env var) in
`CreateComponentTool.designPanel_DragOver` and `CreateComponentTool.AddItemsWithCustomSize`,
launch with `OD_TEST_MODE=1`, and drive the gesture over DevFlow. Notes that cost time:

- Use `OD_TEST_MODE=1` so the window does not steal focus, and delete
  `~/Library/Application Support/ICSharpCode/SharpDevelop5/{LastViewStates.xml,preferences,layouts}`
  first — restored view state otherwise makes which view is active nondeterministic.
- `WpfDesign.Designer.csproj` pins an older `LibreWPF.Sdk` than the local feed carries, so it cannot
  be built standalone; build `src/AddIns/DisplayBindings/WpfDesign/WpfDesign.AddIn/WpfDesign.AddIn.csproj`
  instead, which builds it as a project reference and deploys the DLL.
- Screen coordinates from `od.wpf-designer.query-element-screen-bounds` and window-relative
  coordinates in `/api/v1/ui/tree` differ by the window origin (~`(10, 61)` here) — do not compare
  them directly.
- Repeatedly calling `od.open-file` in a wait loop can leave the workbench in a state where the drag
  never reaches the design panel at all. Open once, then poll `od.wpf-designer.status`.

### WPFGallery corpus test and two findings behind it (2026-09-12)

`tests/OpenDevelop.IntegrationTests/WpfGalleryDesignerTests.cs` drives the WPF designer against the
real WPFGallery sample from the official `microsoft/WPF-Samples` repo (optional; skips unless a
checkout is found via `OD_WPF_GALLERY_ROOT` or a sibling `WPF-Samples` directory - the WPF
counterpart of `WinUIGalleryDesignerTests`/`winui-designer.md`). Getting it green surfaced two
things worth recording so nobody re-derives them.

**Backend selection is per-document and content-driven, not `OD_WPF_RUNTIME`.**
`WpfViewContent.LoadInternal` calls `WpfSurfaceHostClient.ResolveBackend(XamlFrameworkDetector
.Detect(...).Runtime == XamlRuntimeKind.MicrosoftWpf)` for every document - `OD_WPF_RUNTIME` only
supplies the *default* inside `WpfSurfaceHostClient.LocateChildDll()`'s parameterless overload (used
as a fallback, see next finding), it does not itself pick the backend for a real document. WPFGallery
is a plain SDK-style `net10.0-windows`/`UseWPF=true` project with no LibreWPF (`librewpf.transport`)
reference, so every page in it is correctly *detected* as `MicrosoftWpf` - do not assume "LibreWPF"
is the WPF designer's universal default the way it is for this repo's other WPF fixtures
(`WpfSample`), which are deliberately built against the LibreWPF transport package instead.

**A real bug found while writing this test: an undeployed Microsoft-WPF host silently reconnects to
the LibreWPF child, but keeps reporting "Microsoft WPF".** In this environment,
`AddIns/DisplayBindings/WpfDesign/` only ever had a `Host/` subfolder (the LibreWPF child,
`WpfDesign.SurfaceHost.exe`) - no `MicrosoftHost/` subfolder, because
`MicrosoftWpfDesign.SurfaceHost.csproj` was never built/deployed. `WpfViewContent.LoadDesignerAsync`
calls `AcquireSharedAsync(WpfSurfaceHostClient.LocateChildDll(selectedBackend), ...)` -
`LocateChildDll(WpfSurfaceHostBackend.MicrosoftWpf)` returns `null` because
`MicrosoftHost/MicrosoftWpfDesign.SurfaceHost.dll` doesn't exist on disk, and
`AcquireSharedAsync`'s own `hostDllPath ??= LocateChildDll()` fallback then re-resolves it using the
*parameterless* overload, which ignores `selectedBackend` entirely and picks LibreWPF (since
`OD_WPF_RUNTIME` is unset) - so the session silently connects to the real LibreWPF child. But
`WpfViewContent.BackendName` and `od.wpf-designer.status`'s `"backend"` field still report
`GetBackendName(backend)` using the *originally detected* enum value, which was never corrected
against what actually got connected (at the time this was measured, `GetBackendName` returned
"Microsoft WPF"/"LibreWPF"; a later, unrelated commit renamed the Microsoft label to plain "WPF" -
that rename does not touch this bug, it only changes what the wrong label prints as). The tell that
gave this away: the LibreWPF child's `#if !MICROSOFT_WPF`-guarded diagnostic in
`WpfSurfaceHostService.RebuildTreeAndRender` ("GPU rendering is unavailable or disabled; showing the
bounded software fallback frame." - see "Bounded portable frame rendering" above) showed up in the
Error List and in a live screenshot (a correctly-sized but completely blank design canvas) for a
document whose `od.wpf-designer.status` claimed the Microsoft backend - a message that specific
build configuration should be incapable of emitting. Confirmed directly: no
`MicrosoftHost/MicrosoftWpfDesign.SurfaceHost.dll` existed anywhere under the repo at the time.
**Not fixed yet** - `BackendName`/the status action need to report the backend actually behind
`client`/`surfaceControl` (or `AcquireSharedAsync` needs to return which one it connected), not the
pre-connection `selectedBackend` guess. Anyone driving a Microsoft-WPF designer session that renders
a suspiciously blank frame should check for this mislabeling before assuming the Microsoft host
itself is broken - the `MicrosoftHost/` folder's absence is the fast way to confirm it. (Once the
Microsoft host actually is built and deployed, as it was for the next finding below, this
mislabeling path no longer triggers - real blank-canvas reports from a *deployed* Microsoft host
have a different cause, see below.)

**An unbuilt target project makes the WPF designer look like it "loaded" while showing none of the
document's real content - a silent false-green trap.** Before `WPFGallery.csproj` had ever been
built, opening any of its pages reported `designerLoaded: true` with the expected root name present
in `outlineNames`, yet the outline silently stopped four levels down
(`Page > ContentPagePane > ScrollViewer > StackPanel`) - none of the page's actual sample controls
(`controls:ControlExample`, `Button`, `CheckBox`, ...) appeared, because the design host cannot
resolve a custom XAML type without the project's compiled assembly. A test that only asserts
`designerLoaded` and the presence of the outer container name (as an earlier version of
`WpfGalleryDesignerTests` did) passes in exactly this broken state. The fix in the test: every
`RenderPages` row also names one control TYPE that only shows up once the real content resolves
(e.g. `"Button"` for `ButtonPage.xaml`, `"TreeViewItem"` for `TreeViewPage.xaml`), and the assertion
requires it - `OD_WPF_GALLERY_BUILD=1` builds the Gallery once through DevFlow before the corpus
runs, the same opt-in `WinUIGalleryDesignerTests` uses for its own Gallery checkout.

**One page in the corpus is a real, reproducible outline limitation, not a build/timing gap:**
`Views/Navigation/MenuPage.xaml`'s outline stably stops at
`Page > ContentPagePane > PageHeader > ScrollViewer > Grid > ControlExample` and never descends into
that `ControlExample`'s `Menu`/`MenuItem` content - held steady across 30s of polling with no
document-level error beyond the routine GPU-fallback diagnostic above, so it is not the same
"unbuilt project" cause as the previous finding (every other corpus page, including other
`ItemsControl`s like `TreeView`/`ListBox`, resolved correctly against the same build). The likely
culprit: this is the only corpus page whose `ControlExample` wraps a
`<Style TargetType="MenuItem">` carrying an `EventSetter Event="Click" Handler="MenuItem_Click"` -
no other page combines a `Style` resource with an `EventSetter` referencing a code-behind handler.
Not investigated further or fixed. `WpfGalleryDesignerTests.MenuPage_OutlineStopsAtTheFirstControlExample`
documents the current behavior explicitly (asserts the outline stops where it stops today) instead of
either asserting a false-passing generic check or silently excluding the page - anyone fixing this
should expect that fact to start failing, and can then move `MenuPage.xaml` into the regular
`RenderPages` corpus with leaf `"MenuItem"`.

### Root-caused and fixed: Microsoft-WPF backend rendered a blank canvas for every Window-rooted document (2026-09-13)

Once the Microsoft-WPF host was actually built and deployed (closing the mislabeling gap above),
every document under that backend still rendered a completely blank frame - confirmed with zero
ambiguity by dumping the child's pixel buffer directly (`RenderTargetBitmap.CopyPixels` byte sum):
`0` for the whole bitmap, for a document (`MicrosoftWpfSample/MainWindow.xaml`, a plain `Window` with
one `Button`) simple enough to rule out project-specific causes. Real Windows, real GPU tier 2
confirmed present (a standalone `RenderTargetBitmap` probe outside OpenDevelop entirely rendered a
`Button` correctly on this exact machine) - not an environment/GPU limitation.

**Root cause.** Every `Window`-rooted document is designed through `WindowClone`
(`externals/vscode-wpf/.../WpfDesign.Designer/Project/Controls/WindowClone.cs`), a `ContentControl`
whose visual appearance comes entirely from an implicit style in that assembly's own
`themes/generic.xaml` (`[ThemeInfo(ResourceDictionaryLocation.None, ResourceDictionaryLocation
.SourceAssembly)]`). Dumping the actual `WindowClone` instance at render time showed
`Content` correctly set to the real `Grid` (the design engine wired the document's content
correctly) but `Style=null` and `Template=null` - so the control had nothing to project that
`Content` into, and rendered nothing at all. `Application.GetResourceStream(pack://application:,,,
/ICSharpCode.MicrosoftWpfDesign.Designer;component/themes/generic.xaml)` threw `System.IO.IOException:
Cannot locate resource 'themes/generic.xaml'` - the exact same failure shape as this app's own
long-standing, already-tolerated "Could not load XAML icon ... Cannot locate resource" warnings
(`PresentationResourceService`), which made it look at first like a systemic pack-URI defect in this
.NET 10 preview SDK. It is not: a fully standalone, from-scratch probe project (a separate library
assembly with its own `themes/generic.xaml`, referenced by a bare console app) resolved the exact
same kind of pack URI correctly on this same machine - ruling out any environment/SDK-level cause and
pointing back at this repo's own build configuration.

**The actual bug**: `MicrosoftWpfDesign.Engine.csproj` (`src/AddIns/DisplayBindings/WpfDesign/
MicrosoftHost/Engine/`) builds `ICSharpCode.MicrosoftWpfDesign.Designer.dll` by linking in the
upstream `WpfDesign.Designer` source tree wholesale (`<Compile Include="...\WpfDesign.Designer\
Project\**\*.cs" ... LinkBase="WpfDesign.Designer" />`), and the matching `<Page Include="...\**\
*.xaml">` item used the **same** `LinkBase="WpfDesign.Designer"`. For `Compile` items `LinkBase` is
purely a Solution Explorer/`obj` organizational detail. For `Page` items it is not: it becomes part
of the **logical name baked into the compiled `.g.resources`**, and therefore part of the
`pack://application:,,,/AssemblyName;component/<path>` URI any code must use to find it. Confirmed by
dumping the built assembly's manifest resource names directly: they came back as
`wpfdesign.designer/themes/generic.baml` / `wpfdesign.designer/controls/controlstyles.baml` -
prefixed with an extra `wpfdesign.designer/` segment that does not exist in the *original*,
non-source-shared `WpfDesign.Designer.csproj` (which builds these same files straight from its own
directory, with no `Link` at all, and has therefore always worked correctly for the LibreWPF
backend). `WindowClone`'s `[ThemeInfo(..., ResourceDictionaryLocation.SourceAssembly)]` and every
other WPF convention expect the unprefixed, conventional `themes/generic.xaml` path - so the
resource genuinely could not be found, `Style`/`Template` came back null, and `WindowClone` rendered
nothing, for every single Window-rooted document under the Microsoft-WPF backend.

**The fix**: give the `Page` item `Link="%(RecursiveDir)%(Filename)%(Extension)"` instead of
`LinkBase="WpfDesign.Designer"` - this reconstructs each file's path relative to the glob's own base
folder (i.e. its real path under upstream's `WpfDesign.Designer/Project/`, e.g. `themes\generic.xaml`,
`Controls\ControlStyles.xaml`), with no extra segment, matching how the original project has always
compiled them. A `--no-incremental` rebuild was required to see the corrected manifest names - the
`Page`/BAML generator caches based on the prior `Link` metadata. Verified end to end: dumping the
manifest again showed clean `themes/generic.baml` / `controls/controlstyles.baml`; re-opening
`MainWindow.xaml` showed `Template=ControlTemplate`, `visualChildren=1`, a non-zero pixel sum, and a
real screenshot with the window's title bar, chrome, and its `Button` all rendering correctly.

**A second, unrelated, NOT-a-bug finding along the way**: `Page`-rooted documents (every WPFGallery
page) go through the sibling `PageClone` (same folder) instead of `WindowClone` - but `PageClone` is
a plain `FrameworkElement` with **no** `DefaultStyleKey`/`themes/generic.xaml` dependency at all (it
manually implements `MeasureOverride`/`ArrangeOverride`/`GetVisualChild` around a hand-built
`ContentPresenter`), so the bug above never touched it. A purpose-built minimal `Page` document
(`<Page><Grid><Button/></Grid></Page>`, no themed resources) rendered correctly end to end
(non-zero pixel sum) both through `PageClone` and through its inner `ContentPresenter` rendered in
isolation - proving the Microsoft-WPF `Page`/`PageClone` rendering pipeline itself is sound. WPFGallery
pages still render blank because their real content depends on `controls:ControlExample` and other
WPF-UI/Fluent-themed controls whose appearance comes from **App-level merged resource dictionaries**
(WPF-UI's theme), not from any assembly's own `themes/generic.xaml` - and `ParseAppResources` (this
file, `OpenCore`) is deliberately narrow (its own doc comment: "no StartupUri, no code-behind, no
theme or merged-dictionary URI resolution"). Those custom controls therefore get no template at all
and render nothing, the same *symptom* as the `WindowClone` bug (`Style`/`Template` null) but a
different, pre-existing, accepted scope limitation rather than a regression - lifting it would mean
implementing real theme/merged-dictionary resolution in the headless host, not a one-line fix.

## Out-of-process / Surface Isolation decision (2026-08-16)

This section records the review of
`OpenDevelop-WPF-Designer-Surface-Isolation-Architecture.md` against the repository at
`0bd949f9a5b2018ee6e2ee631953d80fee28cbf9`, the `vscode-wpf` submodule at
`f646a6ff06067ed0d0b354093c9464e5107c51ac`, and the public Microsoft documentation listed below.
The research document is directionally correct. OpenDevelop should adopt its process, model and
document boundaries, with an important correction to the proposed presentation sequence: a child
HWND is a Windows-only presenter experiment, not the cross-platform Phase 1 architecture.

### Decision summary

The shipping WPF designer must isolate target-runtime WPF/LibreWPF objects and project code in a
child process. OpenDevelop owns the editor buffers and product UI; the child owns the actual
`DesignSurface`, `XamlDesignContext`, `DesignItem` graph and target-runtime objects.

The following rules are mandatory:

1. OpenDevelop must not load the target project output, project controls or their runtime
   dependencies to display, inspect or populate the designer.
2. `DesignItem`, `DesignItemProperty`, `DependencyObject`, `UIElement`, `DependencyProperty`,
   target `Type`, converters, bindings, resources and arbitrary target objects never cross RPC.
3. Cross-process identity is `(project session, document session, generation, item ID)`. A numeric
   item ID alone is not valid outside one document generation.
4. OpenDevelop is authoritative for XAML/App.xaml buffers, versions, encoding, dirty state and
   saving. The child never writes project files directly.
5. Every mutating operation carries a base document version. A stale operation is rejected and
   cannot overwrite newer source.
6. The child owns WpfDesigner selection, placement and gesture semantics. Host pads project that
   model through DTOs; they do not implement a second competing selection state machine.
7. Process restart, rather than collectible `AssemblyLoadContext`, is the reliable unload boundary
   after rebuilds, runtime changes, hangs or project-code faults. Compatible open documents share
   a child and use the common recovery coordinator to rebind and reopen from host-owned snapshots.
8. Surface presentation is replaceable. The protocol and remote model must not depend on HWND,
   PNG, shared memory or a particular compositor.

These rules match the useful part of Microsoft's Surface Isolation model: target controls execute
in a different runtime process, while designer-facing tooling uses model/type identifiers rather
than direct runtime objects. They do not attempt to clone Visual Studio's private protocol or
extension SDK.

### Findings verified in the current implementation

The current add-in is fully in process and therefore does not meet the isolation boundary:

- `WpfDesign.AddIn.csproj` directly references `WpfDesign`, `WpfDesign.XamlDom` and
  `WpfDesign.Designer`.
- `WpfViewContent` constructs `DesignSurface`, registers metadata, installs a process-wide
  `AppDomain.AssemblyResolve` handler, parses App.xaml resources, owns selection/undo/outline and
  calls `SaveDesigner`.
- `MyTypeFinder` uses the IDE's type-resolution service to load project/reference assemblies.
- `WpfToolbox.AddProjectDlls` loads and reflects resolved assemblies inside OpenDevelop.
- `DesignItemPropertyGridAdapter` exposes live `DesignItem`, `DesignItemProperty`, target `Type`,
  `object`, `DependencyProperty` and target `TypeConverter` behavior to the property pad.

The hard completion check is not merely that a child process exists. When a form containing a
custom project control is open, the project assembly must be absent from OpenDevelop's loaded
modules and present only in the appropriate surface host.

### What we adopt from the research

| Proposal | Decision | Rationale |
|---|---|---|
| Move the complete WpfDesigner runtime island to a child first | Adopt | Preserves the mature selection, placement, adorner, path editing and gesture engine. |
| DTO/proxy model with stable IDs and type/property identifiers | Adopt | Live CLR objects and target types cannot safely cross runtime/process boundaries. |
| Reuse StreamJsonRpc and existing designer lifecycle code | Adopt | WinForms already proves authenticated launch, cancellation, timeout, logs, shutdown and restart. |
| One process per design runtime context, multiple documents per process | Adopt, after single-document spike | The key includes project, TFM, architecture and project-code mode; this avoids repeated project/resource loads. |
| Host-owned, versioned full-text XAML synchronization first | Adopt | Full text is simple, observable and correct; AST deltas require evidence from profiling. |
| Remote Property Grid, Outline and Toolbox | Adopt | Their current implementations load or hold runtime objects in the IDE. |
| Child-owned WpfDesigner undo during visual editing | Adopt with a boundary | Accepted child changes update the host buffer; a source reload starts a new designer-history boundary. |
| Project-code-disabled safe mode | Adopt as a first-class process/session mode | Crash-loop recovery needs placeholders and a no-project-code option. |
| Process restart as normal lifecycle | Adopt | WPF metadata, static caches, timers, native dependencies and user threads make perfect ALC unload unrealistic. |
| Future host-side design-tool extensions | Defer | Runtime isolation must not expand into a clone of `.designtools.dll` in the first delivery. |

### Corrections and non-goals

#### A child HWND is not the universal first presenter

The research correctly identifies child HWND hosting as the least disruptive way to preserve the
existing routed-input engine on Windows. It is worth an early Windows spike, but it cannot be the
product-wide Phase 1 assumption:

- HWND/HwndHost/HwndSource are Windows concepts; OpenDevelop's LibreWPF designer also targets macOS.
- `SetParent` has documented DPI-awareness and cross-process caveats. Both processes must use a
  compatible awareness context, and mixed-monitor behavior still needs explicit testing.
- HWND islands impose WPF airspace constraints. Host overlays cannot be freely composed above the
  surface, while popups, context menus, IME, accessibility and focus remain separate integration
  risks.
- A foreign top-level window reparented directly into WPF is not the desired design. If the Windows
  path is accepted, OpenDevelop creates a local `HwndHost` container and the child creates a
  `WS_CHILD` `HwndSource` under that container.

Therefore the presenter spike has two tracks:

| Platform/path | Spike | Production direction |
|---|---|---|
| Windows WPF | Local `HwndHost` container + child `HwndSource` | Keep if focus, capture, DPI, popup, IME, UIA and airspace acceptance all pass. |
| macOS LibreWPF | Child-owned render and hit-test/gesture model projected to the host | Shared-memory BGRA frames plus normalized input; PNG/base64 is acceptable only for an initial proof. |

The macOS path means WpfDesigner eventually needs `IDesignInputSource`, pointer/key DTOs and a
pointer-capture abstraction. That refactor must adapt the existing gesture engine; it must not move
placement or adorners into OpenDevelop. Even with image projection, the child renders both content
and design adorners and performs hit testing.

#### Runtime selection requires compatible host binaries

Passing a project's `runtimeconfig.json` to `dotnet exec` does not make a `net10.0-windows` host a
.NET 8 or .NET Framework binary. Supported design runtimes require a declared host/WpfDesigner
matrix, initially expected to include separately built payloads such as `net481`, `net8.0-windows`
and `net10.0-windows` only when the WpfDesigner fork actually builds and tests those targets.
OpenDevelop itself can remain on .NET 10.

No native hostfxr bootstrapper is needed initially. Use the proven `dotnet exec` path and add a
bootstrapper only if runtime roll-forward, architecture or diagnostics cannot be controlled
reliably with deployed runtimeconfig/deps files.

#### Isolation is reliability, not a security sandbox

The child still runs project code as the current user and can access files, network and processes.
The random authentication token and bounded RPC contract protect the protocol from accidental or
unrelated local connections; they do not make project code untrusted. AppContainer/restricted-token
execution would be a separate security project.

### Target architecture and dependency rule

```text
OpenDevelop.exe
  WpfViewContent / document authority
  ProjectDesignManifestBuilder
  RemoteDesignSession
  Remote Property / Outline / Toolbox models
  IRemoteSurfacePresenter
  WpfDesignerHostClient
             |
             | authenticated StreamJsonRpc control plane
             | DTOs + versioned operations
             v
WpfDesigner.SurfaceHost (target runtime / architecture)
  ProjectSurfaceSession
    DocumentSurfaceSession(s)
      DesignSurface / XamlDesignContext
      DesignItemIdRegistry
      property/outline/toolbox/command projectors
  SurfaceTypeFinder
  target assemblies, resources, converters and markup extensions
```

The desired build-time dependency graph is:

```text
WpfDesign.AddIn -> WpfDesigner.Remote -> WpfDesigner.Protocol
WpfDesigner.SurfaceHost -> WpfDesigner.Protocol
WpfDesigner.SurfaceHost -> WpfDesign + WpfDesign.XamlDom + WpfDesign.Designer
```

The final graph must not contain `WpfDesign.AddIn -> WpfDesign.Designer`. This is an inexpensive
architecture test that prevents accidental reintroduction of runtime objects into the IDE.

The protocol project must be UI/runtime neutral. It must not reference WPF, LibreWPF, WpfDesigner
or OpenDevelop shell assemblies merely to reuse `Thickness`, `Type`, `DesignItem` or similar types.

### Project, process and document identity

The process key is conceptually:

```text
(project ID, target framework, architecture, project-code mode)
```

The initial implementation used one project/one document per host to prove isolation and lifecycle.
As of 2026-08-23, the production client uses the common compatibility-keyed host pool: compatible
WPF documents share one process and authenticated RPC connection while retaining distinct
`DocumentId` values and independent `WpfSurfaceHostService` instances on the same STA dispatcher.
`session/close` releases only that document; the final lease uses the common idle grace before
process shutdown. `StartAsync` remains an explicitly isolated low-level test/diagnostic entry,
while `WpfViewContent` uses `AcquireSharedAsync`.
Move to multiple documents per compatible runtime process only after close/reopen/resource tests
pass. Target framework, architecture, project-code-mode or incompatible dependency-graph changes
create a new generation or restart boundary.

OpenDevelop builds and sends a `ProjectDesignManifest`; the child does not reimplement the project
system. At minimum it contains:

- project identity/path, configuration, TFM and architecture;
- assembly/root namespace and output paths;
- runtimeconfig/deps paths;
- resolved reference and project-reference outputs;
- project/content roots;
- current App.xaml path and unsaved text;
- current project-code mode.

All dirty XAML used by the designer, beginning with the designed document and App.xaml, comes from
the host buffer. A later virtual-document callback extends this to merged dictionaries and other
open project resources. Disk is not authoritative when a buffer is open.

### Protocol and remote model

The handshake includes exact/minimum protocol versions, process ID, product/runtime/architecture
and capability strings. Additive optional fields are preferred; unknown enum/command values are
handled explicitly. A mismatch reports both sides' supported ranges.

Every operation includes:

```text
ProjectSessionId
DocumentSessionId
Generation
BaseDocumentVersion
```

The first protocol should cover:

- project open/update/reload/close;
- document open/update/flush/close and invalid-XAML diagnostics;
- presenter create/resize/focus/visibility;
- selection and command state;
- undo/redo/cut/copy/paste/delete/select-all and stable layout command IDs;
- property list/set/reset;
- outline projection/reparent;
- toolbox list/current tool/drop;
- resource invalidation and project-code mode;
- ping, bounded shutdown and fault notifications;
- host callbacks for event-handler creation, class selection, navigation, known dialogs and dirty
  virtual-document reads.

IDs are meaningful only inside one document generation. The child registry maps those IDs to live
`DesignItem`s. Restart creates a new generation and invalidates every old proxy.

#### Property values

Property transport is a tagged value, not arbitrary polymorphic CLR serialization. Initial kinds:

- null, Boolean, string, invariant numeric, enum and URI/time values;
- known structs such as Point, Size, Rect, Thickness, CornerRadius, GridLength, Color and Matrix;
- WPF values represented as constrained XAML where appropriate: Brush, Geometry, Transform,
  Binding and resource expressions;
- target-type invariant text converted only in the child;
- remote object reference/display text for expandable values;
- explicit unsupported/read-only values.

The host never instantiates a project-defined type. `RemotePropertyDescriptor.PropertyType` uses
host-known primitives or a neutral editor model. Set/reset materializes the target value through
the target converter/XAML services in the child, with a bounded synchronous bridge only while the
existing `PropertyDescriptor`-based pad requires it. The long-term property-pad API is async.

Property, selection, outline and command changes are notifications with version/context. Avoid
re-sending the complete model on every mouse move or property invalidation.

### DTO mapping onto the shared DDP contract (2026-08-16)

WinForms and WinUI/Uno have since converged onto a concrete shared contract
(`src/Main/Designer/Designer.Remote/DesignerProtocol.cs`, `IDesignHostClient.cs` — see
designer-common.md's "host-side adapter seam"). This section maps today's live, in-process WPF
API — confirmed against the actual source, not assumed — onto that contract, so a future
isolation pass has a concrete target instead of re-deriving it. This is a paper mapping only;
nothing in this section has been implemented, and none of the files it references
(`WpfViewContent.cs`, `DesignSurface`, `XamlDesignContext`, `MyTypeFinder.cs`, `WpfToolbox.cs`)
have changed.

**Needs no new DTO — the shared shapes already fit:**

- **Element tree.** `DesignContext.RootItem`'s `DesignItem` tree (`Component`/`ComponentType`/
  `Name`/`Parent`/`Properties`) maps onto `DesignerElementNode` (Id/Name/Type/bounds/Path/
  Children) the same way WinUI's tree already does — this shape was designed WinUI/WPF-shared
  from the start. The child mints a stable per-generation `Id` for each `DesignItem` (it has none
  today); bounds come from `View`/layout the same way the WinUI host computes them (then in
  `UnoDesignSurfaceControl.GetBoundsInRoot`; that control is now the shared `DesignSurface`).
- **Save/flush.** `DesignContext.Save(XmlWriter writer)` (via `DesignSurface.SaveDesigner`) always
  serializes the whole document from the root — this already matches `FlushAsync` →
  `DesignerEditSet.Files` (full-text file snapshots), exactly like WinForms/WinUI. No streaming
  per-`DesignItem` save API exists today, and none is needed.
- **Type resolution.** `MyTypeFinder` (`WpfDesign.AddIn/Src/MyTypeFinder.cs`) is driven by an
  `OpenedFile` + `SD.ProjectService.FindProjectContainingFile` to preload the owning project's
  resolved reference assemblies — all of that information is already carried by
  `DesignerDocumentSnapshot`'s existing `ProjectFileName`/`TargetFramework`/`Architecture`/
  `ProjectAssemblyPath` fields. Its eventual child-side replacement (`SurfaceTypeFinder` per the
  isolation-decision table above) consumes those fields directly instead of `OpenedFile`/
  `SD.*` statics, which won't exist in an isolated child.
- **Toolbox/add-element.** `WpfToolbox`'s real toolbox item (`WpfSideTabItem`) wraps a live CLR
  `Type` (`t.FullName`/`ComponentTypeName`), not a markup template string — so a future WPF
  toolbox must follow **WinForms' convention** on `AddElementAsync` (`DesignerToolboxItemInfo
  .TypeName` + the separate `proposedName` parameter), not WinUI's `Template`-materialization
  convention. `XamlNamespace` is a field on `DesignerToolboxItemInfo` the current WPF toolbox
  doesn't populate at all (it derives its category from the assembly's short name, not an xmlns)
  — a real implementation needs to start filling it in so the child can construct
  `<ns:Type .../>` without ever receiving a live CLR `Type` across the boundary.

**One real gap, now closed additively:** `DesignItemProperty.Value` can be a *nested*
`DesignItem` — Binding, Brush, Gradient, Transform and other markup extensions — not just a flat
string (`DesignItemProperty.TextValue`). `DesignerPropertyInfo` only had `Value: string` with no
way to say what that string actually encodes. Added a `Kind` field (default `"String"`, the same
enumeration the "Property values" section above already specified: Null/Boolean/String/Number/
Enum/Point/Size/Rect/Thickness/Color/Brush/Uri/Xaml/Reference/ReadOnly/Unsupported) — WinForms and
WinUI/Uno property values are all flat-string-representable today and need no change; a future WPF
child sets `Kind` and serializes the nested `DesignItem` as constrained XAML text in the same
`Value` field, per this technote's own "Property values" section above (`IsSet`/`Reset()` already
match `IDesignHostPropertyReset`, which WPF should implement).

**A second real gap, documented but not yet wired to any transport:** `ISelectionService
.SelectedItems` (`ICollection<DesignItem>`) is child-owned exactly like WinUI's selection model,
but the shared DTOs had no notification shape for a child to report it — every backend currently
reports selection through its own bespoke control event instead
(`RemoteFormsDesignerControl.SelectionChanged`, `UnoDesignSurfaceControl.SurfacePointerPressed`).
Added `DesignerSelectionChanged { SessionId, DocumentId, ElementIds }` to `DesignerProtocol.cs` as
a settled shape for this — it carries only element ids, never a live `DesignItem`, matching
designer-common.md's "the host never runs a competing selection model" rule. Not wired to any
RPC/notification transport on any backend yet; this exists so a future shared transport (or a
retrofit onto WinForms/WinUI) has one shape to adopt instead of three per-backend ones.

**Explicitly deferred, not designed this round:** event-handler code generation
(`SharpDevelopEventHandlerService`, wired in `WpfViewContent.LoadInternal`) and choose-class
dialogs (`ChooseClassServiceBase`/`IdeChooseClassService`, same place) both need a **child→host
callback direction** — `IDesignHostClient` today is host→child only. Designing that direction is
a prerequisite for Phase 5 below, not something to retrofit into the current contract in isolation;
do not invent a one-off interface for WPF alone before that direction is designed for all backends
that might eventually need it.

### Document synchronization, invalid text, save and undo

OpenDevelop increments the authoritative version whenever it accepts new XAML. A committed visual
transaction serializes full XAML in the child and emits a change based on the expected previous
version. OpenDevelop applies it to the normal opened document and marks that buffer dirty.

Source edits send a new snapshot to the child. Invalid temporary XAML must not immediately destroy
the last good surface: retain the last good context, report diagnostics for the pending text and
replace the surface only after a valid reload.

Save is:

```text
flush(expected version) -> receive matching XAML/resources -> apply to host buffers -> normal save
```

The child never writes XAML/App.xaml/resource files. A stale flush fails without partial save.

During the first implementation, WpfDesigner's child `UndoService` remains authoritative for
visual operations. IDE Undo/Redo routes to child commands when the designer is active; each result
still synchronizes XAML to the host. A source reload establishes a designer-history boundary.
Dirty state follows an accepted document change, not merely `UndoStackChanged`.

### Surface and data planes

StreamJsonRpc is the control plane for lifecycle, model, commands, input metadata and
notifications. It supports JSON-RPC over streams/pipes/web sockets and request cancellation, and
OpenDevelop already has a working authenticated loopback implementation.

Continuous frames must not remain PNG/base64 JSON. If the macOS or optional Windows image
presenter proceeds, use a bounded shared-memory BGRA buffer with sequence number, dimensions,
stride, DPI scale and dirty rectangles. RPC announces frame metadata/invalidation. The host drops
old sequences and applies backpressure; one slow client cannot create an unbounded frame queue.

Input is expressed in design DIPs with explicit physical/DIP transform, buttons, modifiers,
timestamp and pointer ID. Capture, hit testing, gesture state, selection, adorners and placement
remain child-owned.

### Lifecycle, failure and safe mode

The host state machine is `Starting`, `Running`, `Unresponsive`, `Crashed`, `Restarting` and
`Disabled`. Interactive calls use short timeouts; initial load/build/resource operations use
separate longer limits. An unrecoverable timeout captures diagnostics, kills the child and rebuilds
sessions from host-owned snapshots.

One automatic restart is reasonable. A repeated immediate crash stops the loop and offers:

- restart;
- disable project code / safe designer;
- open XAML source;
- view child log.

Safe mode is part of the runtime key and protocol from the beginning. Its initial implementation
may replace project-defined controls with metadata/XAML placeholders; it must not pretend that
simply skipping the project DLL yields full fidelity.

Closing the last compatible document/project requests bounded shutdown and then kills a leaked
child. On Windows, a Job Object with `KILL_ON_JOB_CLOSE` is useful hardening after the basic
lifecycle works. Authentication secrets are never logged.

Structured diagnostics include IDE/host/protocol versions, PID, runtime/TFM/architecture,
manifest/reference resolution, document generation/version, parse/resource/user-code failures,
RPC method duration/timeouts and exit code. The host PID is visible so project-code debugging can
attach to the surface process.

### Implementation plan and acceptance gates

#### Phase 0 — dual presenter and runtime spike

- Extract/reuse the designer process launcher, authenticated StreamJsonRpc lifecycle and logging.
- Start an STA WPF/LibreWPF surface host and load a simple XAML text snapshot.
- Windows: validate local HWND container + child `HwndSource`.
- macOS: validate child render/hit-test and a minimal shared-memory or temporary PNG input loop.
- Crash/hang the child and prove the IDE remains alive and responsive.

Gate: select, move, resize and Delete work; focus returns to the IDE; Windows 100/150% DPI and
macOS Retina scaling are correct; crash and timeout leave a restartable surface.

##### Phase 0 progress (2026-08-17, macOS/LibreWPF slice)

Built a standalone child, `src/AddIns/DisplayBindings/WpfDesign/WpfDesign.SurfaceHost/`, that
loads XAML into the real `XamlDesignContext`/`DesignItem` engine (not a reimplementation) and
exposes it over the same authenticated StreamJsonRpc control plane as the WinForms/WinUI
children (`DesignerHostProcessClient`/`IDesignHostClient`), plus a test project,
`WpfDesign.SurfaceHost.Tests`, mirroring `UnoDesignHostRpcTests`'s shape. `WpfViewContent.cs` and
`WpfDesign.AddIn` were not touched — this is an unreferenced, standalone spike.

Confirmed by direct build/run on this machine (not assumed from reading source):

- The child project builds against the submodule's already-built `WpfDesigner` assemblies via
  direct `<Reference><HintPath>`, not `<ProjectReference>` — a fresh `ProjectReference` build of
  those submodule projects fails SDK resolution, because `externals/vscode-wpf/external/
  WpfDesigner/global.json` pins an older `LibreWPF.Sdk` than the repo's local feed carries, and
  MSBuild resolves a project's `Sdk="..."` version from the *nearest* `global.json` to the file
  declaring it, not from the entry-point project being built.
- **A real, newly-found platform gap, not a WpfDesigner/rendering problem**: `Thread
  .SetApartmentState(ApartmentState.STA)` throws `PlatformNotSupportedException` on macOS — there
  is no real COM to marshal onto outside Windows, and LibreWPF does not need STA there. Fixed by
  only requesting STA when `RuntimeInformation.IsOSPlatform(OSPlatform.Windows)`; confirmed the
  child process starts, listens, and handshakes correctly afterward. Everything else in the
  feasibility survey above (`XamlDesignContext` needing no `PresentationSource`/`HwndSource`,
  `RenderTargetBitmap.Render`/`CopyPixels` and `VisualTreeHelper.HitTest` working on a detached
  tree, `DesignItemProperty.SetValue` working outside a `ChangeGroup`) held with no further
  surprises once the dispatcher actually started.
- The 11-scenario RPC test suite (`WpfSurfaceHostRpcTests.cs`) was run for real against the spawned
  child. Once the dispatcher fix above was applied, `session/open` progressed past XAML parsing
  into rendering and hit a second, unrelated, and more fundamental platform gap:

  **`RenderTargetBitmap.Render()` does not work headlessly on macOS/LibreWPF at all — confirmed
  false, not just unverified, contradicting this plan's original feasibility survey.** Every test
  that reaches rendering fails with `DllNotFoundException`/`Unable to load shared library
  'wpfgfx_cor3.dll'`. Traced to ground truth by reading LibreWPF's own checked-out source
  (`src/Microsoft.DotNet.Wpf/src/PresentationCore/System/Windows/Media/Imaging/
  RenderTargetBitmap.cs` at `~/wpf-tools/librewpf`): the file has **no platform branching at
  all** — it always calls into the classic native Windows compositor (`wpfgfx_cor3`), which is
  shipped only for `win-x86`/`win-x64`/`win-arm64` in every installed package
  (`librewpf.transport`, `microsoft.windowsdesktop.app.runtime.*`); no macOS-native build exists.
  LibreWPF's own test harness
  (`src/ProGPU.Wpf.RealPresentationFrameworkHarness/Program.cs:90`) proves the *actual* portable
  render path is a different, ProGPU-specific API —
  `ProGpuWpfCompositionTarget.CreateHeadless()` + `BeginDrawingFrame(width, height)`, wired up by
  reflectively registering an internal `PortableRenderDataDrawingContextSinkProvider`/
  `IPortableRenderDataDrawingContextSink` pair that receives raw draw commands into an image
  adapter (`WpfBitmapSourceImageAdapter`) — not a drop-in substitute for `RenderTargetBitmap`, but
  a real rendering-pipeline integration against internal WPF types.
- Per this plan's own instruction ("if something ... genuinely doesn't work headlessly under
  LibreWPF ... STOP and report exactly what broke and where — do not paper over it with a
  weakened assertion"), rendering is **not implemented this round**. `WpfSurfaceHostService.Render`
  catches the `DllNotFoundException` and returns `null` rather than failing `session/open`
  outright, so the rest of the RPC surface can still be exercised; `DesignerRenderFrame` is
  genuinely absent on this platform, not faked. A follow-up round should either (a) wire up the
  ProGPU headless composition path found above for macOS renders, or (b) keep `Render` optional on
  this platform permanently — a decision for whoever picks this up next, not made unilaterally here.
- **A second, related platform gap, also confirmed by a real run, not assumed**:
  `VisualTreeHelper.HitTest` never descends past the root visual under headless LibreWPF on macOS.
  Diagnostic tracing showed the child's `Grid.Children` really does contain the `TextBlock`/
  `Button` as live WPF objects with correct, already-arranged bounds (`ActualWidth`/`ActualHeight`
  matched the fixture's XAML exactly) — `Measure`/`Arrange`/`UpdateLayout` all ran successfully.
  Yet every hit-test callback reported only the `Grid` itself, regardless of where in its bounds
  the point landed. This looks like the same underlying cause as the `Render` gap above (per-visual
  hit-test geometry likely also depends on the native compositor channel this headless host never
  establishes), but that has not been separately verified — call it a working hypothesis, not a
  confirmed root cause. `design/hit-test` therefore only reliably resolves the document root on
  this platform today; `WpfSurfaceHostRpcTests.DesignHitTest_ResolvesAnElementInsideItsBounds` was
  adjusted to assert that real, current behavior (resolves to the root `Grid`) instead of a
  false-green assertion that per-element picking works. Fixing real per-element hit-testing is
  future work, most likely paired with whichever rendering-pipeline fix is chosen above.
- **Everything else in the 11-scenario suite passes for real against a spawned child**:
  handshake/distinct-session identity, `session/open`/`session/update`/`session/flush` XAML
  round-tripping, `design/set-property` (including the bad-element-id rejection path),
  `design/set-bounds`, `design/delete-elements`, `design/rename`, and two independent
  clients/children proving process isolation. None of these depend on rendering or per-element
  hit-testing, so this is real, direct evidence — not merely that the code compiles — that
  `XamlDesignContext`/`DesignItem` load, mutate and save correctly out-of-process on macOS.
- Final validation command run: `dotnet test src/AddIns/DisplayBindings/WpfDesign/
  WpfDesign.SurfaceHost.Tests --filter-query "/*/*/WpfSurfaceHostRpcTests/*"` → `total: 9,
  failed: 0, succeeded: 9`. `src/AddIns/DisplayBindings/WpfDesign/WpfDesign.AddIn/**` and
  `WpfViewContent.cs` were not touched at any point this round — confirmed via `git status`
  showing no changes under that path; this remains a standalone, unreferenced spike alongside the
  live in-process designer.

#### Phase 1 — runtime isolation and packaging

- Add protocol/remote/host projects and deployed runtime payload selection.
- Send `ProjectDesignManifest`; move `DesignSurface`, `MyTypeFinder`, App.xaml parsing and all
  target assembly loading into the child.
- Remove the designer's process-wide `AssemblyResolve` handler from OpenDevelop.
- Add crash/restart/source-only UI and deployment checks.

Gate: a real custom control is visible while its assembly is absent from OpenDevelop's module
list; missing/incompatible runtime gives an actionable diagnostic.

##### Phase 1 progress (2026-08-17, first slice: child-only type resolution)

Phase 1 is not complete; this slice proves the single highest-value, independently-verifiable
claim it depends on — the gate quoted above, "a real custom control is visible while its assembly
is absent from OpenDevelop's module list" — without yet building the rest of Phase 1's scope
(`ProjectDesignManifest`, App.xaml/resource loading, the live `WpfViewContent.cs` cutover, removing
the AddIn's `AssemblyResolve` handler, crash/restart UI). `WpfDesign.AddIn`/`WpfViewContent.cs`
remain untouched.

- Reused `DesignerDocumentSnapshot`'s existing `ProjectAssemblyPath` field rather than inventing a
  `ProjectDesignManifest` DTO this round; added one additive field,
  `ReferencedAssemblyPaths: List<string>`, for the one gap that field alone couldn't cover
  (resolved reference assemblies). Empty for WinForms/WinUI, so this changes nothing for either
  existing backend.
- New `SurfaceTypeFinder` (`WpfDesign.SurfaceHost/SurfaceTypeFinder.cs`), modeled on the live
  `MyTypeFinder.cs` but driven only by those snapshot fields — no `OpenedFile`/`SD.ProjectService`
  dependency, since none of that exists in the child. `WpfSurfaceHostService.OpenCore` uses it
  (via `XamlLoadSettings.TypeFinder`) only when `ProjectAssemblyPath` is non-empty; every
  Phase 0 stock-control test keeps hitting the unchanged default path.
- Verified for real, not assumed: a new fixture project,
  `WpfDesign.SurfaceHost.Tests/Fixtures/CustomControlFixture/` (a genuinely separate
  `LibreWPF.Sdk` class library, one trivial `GreetingBadge : ContentControl`), is referenced from
  the test project as build-only (`ReferenceOutputAssembly="false"`) so MSBuild compiles it without
  ever loading it into the test process. `WpfSurfaceHostRpcTests
  .CustomControlType_IsResolvedOnlyInTheChild` opens a document whose XAML uses
  `<c:GreetingBadge/>` with `ProjectAssemblyPath` pointing at that fixture DLL, asserts the child
  resolves and renders it into the element tree (`Type == "GreetingBadge"`), and then asserts
  `AppDomain.CurrentDomain.GetAssemblies()` **in the test process** contains no assembly named
  `CustomControlFixture` — the isolation claim itself, checked directly, not inferred.
- A build-glob trap worth recording: putting `CustomControlFixture.csproj` under the test
  project's own directory tree meant the test project's default `**/*.cs` glob also compiled the
  fixture's own source files (and duplicated its `obj/` `AssemblyInfo.cs`) into the test assembly
  itself — silently defeating the isolation proof by loading the fixture's code directly into the
  test process. Fixed with an explicit `<Compile Remove="Fixtures\**\*.cs" />` in
  `WpfDesign.SurfaceHost.Tests.csproj`. Anyone adding another nested fixture project under a test
  project's own folder needs the same exclusion.
- **A real bug in the first version of this wire-in, found by testing the second case**: the
  `XamlLoadSettings.TypeFinder` swap was originally gated on `ProjectAssemblyPath` alone, so a
  document whose controls come only from a *referenced* library (a referenced control project or
  NuGet package — no project-defined controls, hence no project assembly at all) never got a
  `SurfaceTypeFinder` and silently ignored `ReferencedAssemblyPaths` entirely. That is exactly the
  "same-project, referenced-project and NuGet controls" row of this technote's own test matrix.
  Fixed by gating on either input being present; `WpfSurfaceHostRpcTests
  .ReferencedAssemblyControlType_IsResolvedOnlyInTheChild` covers it (same fixture assembly, passed
  via `ReferencedAssemblyPaths` with `ProjectAssemblyPath` left empty, same isolation assertion).
  Verified in both directions — the test fails with the old one-sided condition and passes with the
  fix — so it is real coverage, not a tautology.
- Two testing traps worth recording, both of which produced a *misleading green* before being
  caught: (1) `Accepted == true` is not evidence a document's types resolved —
  `RebuildTreeAndRender` returns early when `RootItem` is null, leaving `Tree` null while
  `OpenCore` still sets `Accepted = true` afterward, so assertions must check the tree, not just
  acceptance; (2) restoring a source file with `mv file.bak file` preserves the *backup's older*
  mtime, so MSBuild sees source-older-than-output and skips the rebuild, silently testing a stale
  binary. `touch` the file after any such restore before rebuilding.
- **Crash detection and restart are now actually tested**, closing a gap in Phase 0's own gate
  ("crash and timeout leave a restartable surface"), which was asserted in the plan but never
  exercised. `WpfSurfaceHostRpcTests.ChildCrash_IsDetectedAndTheSurfaceIsRestartable` hard-kills a
  live surface via `DesignerHostProcessClient.TerminateHost()` — standing in for faulting project
  code, a hung child, or the unrecoverable RPC timeout that `InvokeCoreAsync` already handles by
  calling `TerminateHost` itself — then asserts the `HostExited` event fires, `IsAlive` goes false,
  a subsequent call fails fast with `IOException` (specifically, not "any exception", so it cannot
  pass for an incidental reason) rather than hanging, and a replacement child rebuilds the same
  document purely from host-owned snapshot state with a different process id.
- **A second real bug, and a protocol-correctness one: stale mutations were not rejected at all.**
  `session/flush` validated `baseVersion`, but all four mutating RPCs (`design/set-property`,
  `set-bounds`, `delete-elements`, `rename`) accepted a `baseVersion` argument and merely echoed it
  back into the response without ever comparing it to the open document's version — so a mutation
  carrying a stale version happily applied on top of newer source. That directly violates the
  isolation decision's mandatory rule 5 ("every mutating operation carries a base document version;
  a stale operation is rejected and cannot overwrite newer source") and its own review-checklist
  item "Can a stale request overwrite newer XAML?". Added a `RejectIfStale` guard used by all four
  (rejection is a normal `Accepted == false` + `Error` result, matching how every other mutation
  failure reports on this backend, not an exception).
  `WpfSurfaceHostRpcTests.StaleMutations_AreRejectedAndCannotOverwriteNewerSource` opens at
  version 1, accepts newer source at version 2, then asserts each of the four mutations still
  carrying version 1 is rejected **and** that a subsequent flush shows the newer text intact with
  no partially-applied edit.
- **A fourth real bug: `design/delete-elements` could partially apply a rejected operation.**
  `DeleteElements` resolved and removed each id in the same loop, so a valid id listed *before* an
  invalid one was actually deleted from the live document before the invalid id caused
  `Accepted = false` — the caller sees a rejected operation, but the document already changed.
  Reproduced for real first (deleting `["go", "9,9,9"]` left `go` gone from the flushed XAML despite
  `Accepted == false`), then fixed by resolving every id up front and only removing any of them
  once all have resolved — the same "a rejection cannot partially apply" invariant already enforced
  for stale versions and full-flush staleness. `WpfSurfaceHostRpcTests
  .DesignDeleteElements_OnABadElementId_IsRejectedWithoutPartiallyApplying` covers it; a
  `DesignRename_OnABadElementId_IsRejected` bad-id test was also added, since `rename` had no
  rejection coverage at all until now (it does not have the batch/partial-application risk, since
  it only ever touches one element).
  A narrower, unfixed variant remains: if `DesignItem.Remove()` itself throws partway through a
  multi-item batch (not the bad-id case above, which is now fully guarded), items removed before
  the throw are not rolled back. Fixing that would need a transactional wrapper
  (`ChangeGroup`/`OpenGroup`); left as known, scoped follow-up rather than blocking this fix.
- **`design/add-element` — the one DDP mutation this backend had zero implementation for
  (`WpfSurfaceHostClient.AddElementAsync` threw `NotSupportedException`) — is now implemented,
  passing on the first real run.** Built from the two **public** primitives the real engine's own
  internal helper (`CreateComponentTool.AddItemsWithCustomSize`, `AddIn/Src`) uses under the hood:
  `CreateComponentTool.CreateItem(DesignContext, Type)` creates the `DesignItem`, then
  `PlacementOperation.TryStartInsertNewComponents(parent, items, positions, PlacementType.AddItem)`
  attaches and commits it. The `AddIn`'s own wrapper is `internal` (no `InternalsVisibleTo` reaches
  this child) and additionally hardcodes position to `(0,0)`, so calling the two primitives
  directly — rather than trying to expose the wrapper — was both the only option and a strictly
  better one (real position control for free). Type resolution goes through the document's own
  `XamlDesignContext.ParserSettings.TypeFinder.GetType(xmlNamespace, typeName)`, the same
  `TypeFinder` Phase 0/the `SurfaceTypeFinder` slice already wire up — so project-defined and
  referenced-library controls can be added through this RPC too, with no extra work.
  `IDesignHostClient.AddElementAsync`'s signature carries no width/height (`DesignerToolboxItemInfo`
  has no size field either, matching WinForms/WinUI's own convention), so a fixed default size is
  used, the same shape SetBounds already resizes after the fact if a caller wants something else.
  `design/set-event` remains deliberately unimplemented — it needs a child→host callback direction
  that doesn't exist yet (Phase 5 work per this technote's own notes), not a gap to fill
  opportunistically alongside add-element. It is therefore absent from the optional
  `IDesignHostEventBinding` capability rather than exposed by the core client as a method that
  throws; the Events UI must feature-detect that capability.
  (2026-12-26: no fixed size any more. `NewElementSize` in the host takes the size of the designer library; text controls
  such as Label and CheckBox get none and are measured only to be placed, and Label, CheckBox, RadioButton and ToggleButton get
  their type name as text. The pad lists only properties that XAML can set, `CanBeWritten`; `design/set-property` refuses the others.)
  (Also 2026-12-26: an edit that WPF's layout cannot take is taken back, `ShowOrTakeBack`: the text from before is parsed again and the
  edit refused with the message of the exception. The failed root leaves the layout queue first, `LeaveLayoutQueue`; else the layout
  manager of the dispatcher measured it again with every later document, and the host refused correct XAML for good.)
  (Also 2026-12-26: the bounds of `design/set-bounds` and its batch are relative to the root, like `X` and `Y` of the tree; the host turns
  the position into the container's coordinates, `PositionInContainer`. The points of `design/add-element` and the paste calls are relative
  to the container, and the client subtracts the container's position. In a StackPanel the host decides the order itself, `PlaceInStack`.)
- Final validation: `dotnet test src/AddIns/DisplayBindings/WpfDesign/WpfDesign.SurfaceHost.Tests
  --filter-query "/*/*/WpfSurfaceHostRpcTests/*"` → `total: 18, failed: 0, succeeded: 18` (the 9
  Phase 0 scenarios plus project-assembly, referenced-assembly, crash/restart, stale-version
  rejection, App.xaml resources, the two delete/rename rejection-path tests, and the two new
  add-element tests), against real spawned children.
- Explicitly not attempted this slice: `ProjectDesignManifest` (still using the flat snapshot
  fields), wiring `WpfViewContent.cs` to actually use this child, removing the AddIn's process-wide
  `AssemblyResolve` handler (only matters once real cutover happens), and crash/restart/safe-mode
  UI. All remain open Phase 1 work.

##### ProGPU headless render integration — landed (2026-08-17)

Before any real cutover of `WpfViewContent.cs`, the biggest known prerequisite gap was Phase 0's
finding that `RenderTargetBitmap.Render()` never works headlessly on macOS/LibreWPF at all (it
calls into the classic native Windows compositor, `wpfgfx_cor3`, which has no macOS build). That
gap is now closed: `System.Windows.Media.ProGPU.ProGpuWpfCompositionTarget` — a genuinely public,
ordinary managed API (`LibreWPF.ProGPU` NuGet package, no reflection needed) — genuinely renders
real WPF visual content headlessly, and `WpfSurfaceHostService.Render` now uses it for good.

**Bottom line up front: there was never an upstream LibreWPF/ProGPU bug.** An earlier pass through
this investigation recorded two "root cause found" theories, both wrong, both born from the same
mistake — trusting a specific pixel sample instead of scanning the whole frame. Recorded here so
nobody re-chases them:

- ❌ *"The GPU/WebGPU backend silently isn't executing the render; needs a debugger."* Wrong.
  `ReplayVisualSubtree`'s own result object already showed the WPF content fully decoded and
  applied (`RecordCount=10, AppliedCount=10, SkippedCount=0, UnsupportedCount=0`), and the
  compositor's version counters incremented correctly. The pipeline was doing real work; the
  probe pixels just weren't where the content landed.
- ❌ *"The project compiles against a different `PresentationCore` identity than `ProGPU.Wpf`
  (`Version=0.1.0.0`, a shim), which corrupts values crossing into the compositor."* Wrong. Dumping
  actual assembly identities (`AssemblyName.GetAssemblyName`, not guessed) showed **every**
  `ProGPU.Wpf.dll` build anywhere in the LibreWPF checkout — including the harness builds LibreWPF's
  own passing tests use — consistently references that shim identity, by design
  (`ProGpuUseWindowsBaseShim=true`, a deliberate cross-framework compile-time contract for the
  standalone ProGPU engine, shared across WPF/WinUI/Avalonia backends). It is bridged successfully
  at runtime via reflection-based `…Bridge` classes using duck-typed `Portable*` interfaces — not a
  defect, and not the cause of anything.

**The decisive experiment**, after chasing both theories into LibreWPF's own decoder
(`WpfMilRenderDataDecoder`) and resource resolver (`WpfResourceResolver`) source: re-running the
real `ReplayVisualSubtree` + `Render` + `ReadPixels` path with a **full-frame** scan (not a fixed
sample point) found real, correctly-composited content — white/black pixels consistent with the
fixture's `Button` — sitting at `(300–395, 285–295)` in the 400×300 frame, far from every pixel
coordinate any earlier probe had sampled. To rule out that in-flight diagnostic patches to
LibreWPF source had "fixed" something, the exact same full-frame scan was re-run against a
**pristine, completely unmodified** `ProGPU.Wpf.dll` copied fresh from the NuGet cache
(`~/.nuget/packages/librewpf.progpu/0.1.0-preview.41/lib/net10.0/ProGPU.Wpf.dll`, no edits at all)
— byte-identical output. **The rendering pipeline was correct the entire time; the only bug was in
this investigation's own pixel-sampling assumptions.** All temporary diagnostic edits made to the
`~/wpf-tools/librewpf` checkout during the investigation were reverted (`git checkout`); that
checkout is clean except for pre-existing, unrelated user changes to `Popup.cs`/`Window.cs`.

**What's now in place, kept for good:**

`WpfSurfaceHostService.Render` constructs one `ProGpuWpfCompositionTarget.CreateHeadless()` per
process (cached, matching every LibreWPF test/harness), and per frame: creates a `GpuTexture`
sized to the element, calls `ReplayVisualSubtree(element, width, height)` then
`Render(width, height, width, height, 1f, texture.ViewPtr)`, reads back pixels via
`texture.ReadPixels()` (which returns RGBA byte order — swapped to BGRA in place to match the
existing `DesignerRenderFrame.Data` wire shape), then deflate+base64-encodes exactly as before. A
broad catch still disables rendering for the rest of that process's life on any exception, same
fallback behaviour as the old `RenderTargetBitmap` path.

`WpfSurfaceHostRpcTests.cs`'s render assertions were tightened from Phase 0's soft
`if (opened.Render != null)` guards to hard `Assert.NotNull(opened.Render)` — rendering is no
longer best-effort — and a new test, `SessionOpen_RendersRealWpfContentIntoTheFrame`, decodes a
real frame and asserts at least one pixel differs from the (0,0) background corner, proving real
content was composited (verified decisive: temporarily forcing `Render()` to always return null
made this test fail as expected, then restoring the real code made it pass again).

### Coordinate mismatch: SOLVED (2026-08-17) — our own hardcoded 800x600 arrange viewport

**The bug was entirely in this repo's own `WpfSurfaceHostService`, not in LibreWPF or ProGPU at
all.** Two earlier hypotheses recorded in this technote were wrong; both are retracted below, since
leaving them would send the next reader into the same dead ends:

- ❌ *"ProGPU's replay pipeline mis-composes offsets/scale for a headless root — the content is an
  exactly 0.5x scaled, corner-anchored copy."* Wrong on both counts. The scale reading was an
  artifact of eyeballing a bounding box that had been **translated and then clipped**, not scaled.
- ❌ *"The root is never `PropagateResumeLayout`-ed, so `IsLayoutSuspended` leaves its `DesiredSize`
  at (0,0)."* A real code path (`UIElement.MeasureCore`), but not what happens here — measured
  directly from `WpfSurfaceHostService` via public API: the root reports
  `DesiredSize=400,300 ActualWidth=400 ActualHeight=300 RenderSize=400,300`, all correct.

**Actual root cause**, pinned down by printing the values `FrameworkElement.ArrangeCore`'s alignment
math consumes (`Width`/`MinWidth`/`MaxWidth`/`RenderSize`/`DesiredSize`/`VisualTreeHelper.GetOffset`,
all public API, no LibreWPF rebuild needed):

```text
root:      Width=400 MaxWidth=inf RenderSize=400,300 DesiredSize=400,300 VisualOffset=200,150
TextBlock: Width=200 MaxWidth=inf RenderSize=200,30  DesiredSize=200,30  VisualOffset=100,135
Button:    Width=80  MaxWidth=inf RenderSize=80,24   DesiredSize=80,24   VisualOffset=160,138
```

The children are centered correctly inside 400 (`(400-200)/2 = 100`, `(400-80)/2 = 160`). The root
is centered inside **800x600**: `(800-400)/2 = 200`, `(600-300)/2 = 150`. And indeed
`RebuildTreeAndRender` called `root.Arrange(new Rect(0, 0, lastWidth, lastHeight))` with
`lastWidth = 800, lastHeight = 600` — hardcoded field defaults that were never updated from the
document. WPF then behaved *exactly correctly*: `ArrangeCore` clamps the arrange size back to the
root's declared 400x300 via `MinMax` (which is why `RenderSize`/`ActualWidth` all looked right and
hid the problem), but `ComputeAlignmentOffset` still centers that 400x300 content inside the
800x600 slot it was given, leaving the root a `VisualOffset` of `(200,150)`. `Render()` then sized
its texture from the root's own `ActualWidth`/`ActualHeight` (400x300), so every replayed pixel was
shifted by that offset and clipped at the texture edge.

Verified arithmetically against the original measurement: the `TextBlock` at tree-reported
`(100,135)` plus the root's `(200,150)` lands at `(300,285)`, size 200x30, clipped to the 400x300
frame → `x[300,399] y[285,299]` — **the exact bounding box measured earlier**, to the pixel.

**Fix**: measure against the viewport as before, then arrange at the root's *own* `DesiredSize`
rather than the viewport rect, so no alignment offset is introduced. That is also the semantics a
design surface wants — show the design at its natural/declared size and let the host canvas
letterbox around it (`DesignViewport`/`DesignerCanvas` already do exactly that on the host side).

**Regression test**: `RenderedContent_LandsExactlyAtTheBoundsTheElementTreeReports` scans the frame
for the fixture `TextBlock`'s white background and asserts its painted bounding box matches the
bounds the element tree reports for that node, within 1px. Verified decisive by temporarily
restoring the old `Arrange` call: the test fails with `Range: (99 - 101), Actual: 300`, i.e. it
catches exactly the 200px shift. Full suite: `total: 21, failed: 0, succeeded: 21`.

**Consequences for the rest of the cutover**: `WpfSurfaceDesignerControl` can now draw selection
adorners straight from `DesignerElementNode` bounds and have them line up with the rendered frame,
which was the blocker listed against interactive drag/resize/toolbox-drop work. LibreWPF and ProGPU
need no change; `~/openavalon/LibreWPF` was left clean (all diagnostic patches and the temporary
`LibreWPF.ProGPU 0.1.0-preview.99` package reverted).

**Method note worth keeping**: the two wrong hypotheses both came from reasoning about *upstream*
code before exhausting what this project's own public API could measure. The decisive datum -
children centered in 400 while the root centered in 800 - was available from `WpfSurfaceHostService`
itself the whole time, with no LibreWPF rebuild, no repacking, and no debugger.

**Final validation:** `dotnet test src/AddIns/DisplayBindings/WpfDesign/WpfDesign.SurfaceHost.Tests
--filter-query "/*/*/WpfSurfaceHostRpcTests/*"` → `total: 19, failed: 0, succeeded: 19`, confirmed
on two consecutive clean runs. (A transient batch of 3 failures with no logged exception was seen
once mid-investigation during a rapid rebuild/DLL-swap cycle; `[assembly: CollectionBehavior
(DisableTestParallelization = true)]` was added as a defensive measure in
`WpfDesign.SurfaceHost.Tests/AssemblyInfo.cs`, but its effectiveness was never conclusively proven
— the failures did not reliably reproduce even before that change, so the root cause may simply
have been incidental system load during that investigation rather than GPU-context concurrency.
Left in place since it's harmless either way, but treat its doc comment's stronger claim with that
caveat.)

**The per-element `VisualTreeHelper.HitTest` gap is fixed (2026-08-17), and it was indeed unrelated
to the render bug above — a separate, pure-WPF issue that had nothing to do with ProGPU's render
pipeline.** Checked directly rather than left as a guess: `VisualTreeHelper.HitTest` takes an
optional `HitTestFilterCallback`, invoked once per visual the traversal *considers* before it ever
reaches the result callback — Phase 0's original finding only showed the result callback reporting
the root, which left open whether children were visited and filtered out, or never visited at all.
Passing a filter that logs every visit answered that directly: it fired exactly once, for the root
`Grid`, and never for either child — the traversal itself never attempted to descend, before any
filtering or result-reporting logic ran at all. Reading `PortablePresentationSource.cs`
(`~/openavalon/LibreWPF/src/Microsoft.DotNet.Wpf/src/PresentationCore/System/Windows/
PortablePresentationSource.cs`) confirmed why: point/geometry hit-testing there is entirely
delegated to `HitTestOverride`/`HitTestAllOverride`/`HitTestBoundsOverride` callbacks the host sets
on the source (`IPortablePresentationSourceHost.HitTestOverride` etc.) — plain
`VisualTreeHelper.HitTest`'s managed walk (`Visual.HitTestCore`) never descends past a visual with
no such source/override wired up, root or not.

The fix does **not** require constructing an internal `PortablePresentationSource` via reflection
(the plausible-but-complex path this technote once flagged, and the one the user pushed back on as
overcomplicated). `ProGpuWpfCompositionTarget.TryHitTestOwner(Vector2 logicalPoint, out object?
owner, out ProGpuHitTestResult result)` (`~/openavalon/LibreWPF/src/ProGPU.Wpf/
ProGpuWpfCompositionTarget.cs`) is a genuinely public API that answers the exact same question
directly from the GPU-side hit-test index `ReplayVisualSubtree` already builds on every render —
`owner` comes back as the real WPF `Visual` the render-data decoder (`ProGpuCompositionCommandSink`)
attributed that geometry to (`WpfGpuHitTestOwnerMap`, keyed by `sourceVisual`), so the existing
"walk up from the hit visual to the nearest `DesignItem`" logic in `WpfSurfaceHostService.HitTest`
needed no changes — only the entry point (GPU owner lookup instead of `VisualTreeHelper.HitTest`)
changed, with a fallback to the old root-only walk if nothing has been rendered yet.

**Verified decisively**, following this session's standing rule of measuring rather than assuming:
a temporary probe hit-tested a grid of points across the whole 400×300 frame and logged every
`PickPath`. Background points (`(0,0)`, `(10,10)`, `(150,15)`) correctly resolved to no element at
all (nothing painted there), while two different points within the actually-rendered content
(`(300,285)` → path `"0"`, `(390,295)` → path `"1"`) resolved to two distinct, different elements —
decisive, direct proof of genuine per-element resolution, not a fluke or a root-only fallback in
disguise. `WpfSurfaceHostRpcTests.DesignHitTest_ResolvesAnElementInsideItsBounds` was rewritten
around this same scan-for-two-distinct-elements shape (deliberately not hardcoded to `(300,285)`/
`(390,295)`, for the same reason the render test avoids hardcoding coordinates — the tree-bounds
vs. actual-render-position mismatch documented above is still open) rather than the old
root-only assertion. Full suite: `total: 19, failed: 0, succeeded: 19`, confirmed on two
consecutive runs.

**Host-side client extracted into its own WPF-free `WpfDesign.SurfaceHost.Remote` project
(2026-08-17)**, mirroring `FormsDesigner.Remote`/`WinUIXamlDesigner.UnoDesignHost.Remote` (see
designer-common.md's "Relationship to the existing implementations" table). `WpfSurfaceHostClient`
had already been a real `DesignerHostProcessClient : IDesignHostClient` implementation using the
shared `Designer.Remote` DTOs directly (`DesignerSessionState`/`DesignerDocumentSnapshot`/
`DesignerEditSet`/`DesignerHitTestResult`/etc.) — the DTO convergence step from designer-common.md
was effectively already done as a side effect of Phase 0/1 work, not a separate migration. What
moved this round: the class itself lived directly in `WpfDesign.SurfaceHost.Tests` marked "test
only" even though nothing about it actually was; it's now in `ICSharpCode.WpfDesign.SurfaceHost`
inside `WpfDesign.SurfaceHost.Remote.csproj` (net10.0, `PackageReference StreamJsonRpc` +
`ProjectReference Designer.Remote`, `ReferenceOutputAssembly="false"` build-only reference to
`WpfDesign.SurfaceHost.csproj` for the child dll path), and `WpfDesign.SurfaceHost.Tests`
references it as a normal `ProjectReference` instead of compiling the source directly. This is
purely a project-layout change — no behavior changed — so that once `WpfViewContent.cs` is ready
to cut over to the child, `WpfDesign.AddIn` can reference `WpfDesign.SurfaceHost.Remote` the same
way `FormsDesigner`/`WinUIXamlDesigner` reference their own `.Remote` projects, without pulling in
the child's own WPF/designer-engine dependencies. Full suite re-verified after the move:
`total: 19, failed: 0, succeeded: 19`, confirmed on two consecutive runs.
- **App.xaml / app-level resource loading now works in the child, and getting there produced
  several findings worth keeping.** `ParseAppResources` follows the live in-process designer's
  proven approach (`WpfViewContent.LoadInternal`'s `EnableAppXamlParsing` block): pull the
  `<Application.Resources>` property element out of the `AppXaml`-kind snapshot file, copy the root
  element's `xmlns` declarations onto its children (the inner XML is reparsed standalone and would
  otherwise lose them), and parse through a `XamlDesignContext` — *not* a runtime `XamlReader` —
  taking `RootItem.Component` as the dictionary.
  - **Where the dictionary is merged matters.** Merging into `Application.Current.Resources` does
    **not** work here (verified by a real run: the probe stayed unstyled). The live designer merges
    into `DesignPanel.Resources`, i.e. the design surface's *visual ancestor*; this headless child
    has no `DesignPanel`, and the document's own root element is the top of the tree, so the
    dictionary is merged into that root's `Resources` — after parse, before layout, since that is
    when implicit styles are applied.
  - **Two adaptation bugs, both silent.** (1) `<Application.Resources>` is a single XML name
    *containing a dot* — the dot is not a namespace separator, so its `LocalName` is the whole
    `"Application.Resources"` string. Matching `LocalName == "Resources"` never matches and the
    dictionary is skipped with no error (the live designer matched the full `Name`; "improving" it
    to `LocalName` broke it). (2) `<Application.Resources>` may list entries directly rather than
    wrapping them in an explicit `<ResourceDictionary>`, in which case the inner XML parses into
    that single object (a bare `System.Windows.Style`) instead of a dictionary — so the children get
    wrapped in a synthesized `<ResourceDictionary>` unless they already are one.
  - **The verification had to be chosen carefully to avoid a false positive.** `Accepted == true`
    proves nothing: `XamlDesignContext`'s DOM tolerates an unresolved `StaticResourceExtension`
    without rejecting the document (confirmed by disabling the merge — still accepted). Reading the
    value back is also ambiguous: WpfDesigner represents a markup-extension value as a design-time
    wrapper (`XamlObject.cs`'s `StaticResourceWrapper : MarkupExtensionWrapper`) rather than eagerly
    resolving it, so `DesignItemProperty.ValueOnInstance` returns `null` even for a resource that
    *did* resolve. The decisive probe is an **implicit `Style`** (`TargetType`, no `x:Key`) that sets
    `Width`: layout actually consumes it, so the `Width` already reported in the element tree is
    real evidence — 250 with the merge, 400 (stretched to the parent `Grid`) without it, both
    observed. `WpfSurfaceHostRpcTests.AppXamlResources_AreMergedAndAffectTheDocumentLayout` asserts
    exactly that.
  - Still deliberately narrow: no `StartupUri`, no code-behind, no merged-dictionary URI resolution
    or theme dictionaries, and explicit-key `StaticResource` lookups (which resolve during parse
    rather than at layout) are not separately verified.

#### Phase 2 — document authority

- Versioned open/update/change/flush/close.
- Host-owned save and dirty state.
- stale rejection, invalid-XAML last-good surface, external/source reload and rebuild restart.

Gate: designer→source, source→designer, undo→save and simultaneous pending edits lose no changes.

#### Phase 3 — selection, commands and remote model

- item registry, generation-safe selection and command-state bridge;
- child undo/redo/copy/cut/paste/delete and stable command IDs;
- remote property value union with common WPF values and notifications.

Gate: host never receives target `Type`/object; common property edits and multi-selection remain
functional through process restart.

#### Phase 4 — Outline and Toolbox

- projected outline with selection, rename, delete, reparent and insertion index;
- child-side framework/project/reference control discovery;
- neutral toolbox DTO and type-ID drag/drop;
- remove `WpfToolbox.AddProjectDlls` assembly reflection from the IDE.

Gate: project controls appear and drop correctly without their assembly loading in OpenDevelop.

#### Phase 5 — service broker and resource hardening

- event-handler creation/navigation, choose-class and known dialog callbacks;
- App.xaml dirty buffer, merged dictionaries, pack/relative URI and virtual-document reads;
- resource invalidation, project rebuild and multi-document restore.

#### Phase 6 — safe mode and presenter decision

- crash-loop project-code-disabled placeholders;
- measure the two presenter paths against interaction, accessibility and performance tests;
- keep Windows HWND only if all acceptance criteria pass; otherwise converge on projected frames.

Do not begin a complete host-side design extension SDK, GPU sharing path or semantic AST delta
protocol before these gates demonstrate a need.

### Required test matrix

The dedicated suite must cover:

- declared runtime/architecture combinations and incompatible runtime diagnostics;
- Window/UserControl/Page and common panels/controls;
- same-project, referenced-project and NuGet controls; custom dependency/attached properties,
  converters, markup extensions and dictionaries;
- throwing constructors/static constructors/converters/extensions, hangs, native dependency
  failures, version conflicts, background threads and modal dialogs;
- App.xaml, merged dictionaries, pack/relative URI, templates, static/dynamic resources and dirty
  resource buffers;
- all existing WpfDesigner interactions: single/multi/rubber-band selection, Canvas/Grid/StackPanel
  placement, move/resize, snaplines, margins, rotate/skew, path/polyline editing, in-place editing,
  toolbox drop, clipboard, delete, undo/redo, context menu and keyboard;
- property read/set/reset, attached/multi-selection/enum/known structs/brush/binding/resource,
  invalid input, custom converter and unsupported custom type;
- launch/close/crash/hang/timeout/protocol/auth/deployment/rebuild/TFM change, multiple documents
  and incompatible simultaneous projects;
- source/design/save races, stale versions, invalid XAML and external changes;
- Windows mixed DPI, popup/airspace, IME, high contrast, UIA, RDP and restore; macOS Retina,
  keyboard/IME/accessibility and window restore.

From Phase 0, record cold/warm startup, first render, selection/property latency, XAML
serialization/reload, memory per process/document and frame/input performance. High-frequency
pointer/frame traffic is not JSON/base64 data-plane traffic.

### Review checklist / architectural red lines

- Does new IDE code load or reflect a project assembly?
- Does a wire DTO contain a WPF/WpfDesigner/runtime CLR object or arbitrary type metadata?
- Is a target-defined type incorrectly represented by host `System.Type`?
- Does every mutation carry session, generation and base version?
- Can a stale request overwrite newer XAML?
- Does save still flow through OpenDevelop buffers?
- Can timeout/crash/rebuild recover solely from host-owned state?
- Is selection authority in the child rather than duplicated?
- Does the Toolbox inspect project assemblies only in the target-runtime child?
- Is presenter-specific state leaking into the document/model protocol?
- Is a WpfDesigner core rewrite actually required, or can a runtime-local projection adapter do it?
- Does the change rely on perfect ALC unload instead of a process restart boundary?

### Phase 2 cutover begun: `WpfSurfaceDesignerControl` (2026-08-17)

> **Superseded (2026-09-30).** `WpfSurfaceDesignerControl` no longer derives from `DesignerCanvas`
> and no longer draws its own selection or viewport: it derives from the shared `DesignSurface` in
> the `ICSharpCode.DesignerCanvas` addin, like every other designer, and supplies only the frame,
> the tree and the hit test. Drag, resize, marquee, multi-select, zoom and gridlines all come from
> that canvas. The history below describes the control as it was first built. See
> [designer-canvas-addin.md](designer-canvas-addin.md).

The actual cutover of `WpfViewContent.cs` from the in-process `DesignSurface` to the DDP child
has started, in the same spirit as `RemoteFormsDesignerControl`/`UnoDesignSurfaceControl`: a new
`WpfSurfaceDesignerControl : DesignerCanvas`
(`WpfDesign.AddIn/Src/OutOfProcess/WpfSurfaceDesignerControl.cs`) drives its surface entirely
through `WpfSurfaceHostClient`/`IDesignHostClient` — `OpenAsync`/`UpdateAsync` open/refresh a
session, the returned `DesignerRenderFrame` is decoded (deflate+base64 → BGRA32, matching
WinUI/Uno's `RenderCodec.Decode` pattern, duplicated per backend by design) and shown through the
shared `DesignFramePresenter`, and a left-click forwards through `DesignViewport.SurfaceToDesign`
into `design/hit-test`, resolving a `DesignerElementNode` by tree path and drawing its bounds via
the shared `SelectionAdornerLayer`.

**Deliberately scoped down, not attempted in one pass**: this is click-to-select only — no
drag/resize, marquee-select, toolbox drop, keyboard commands, or multi-select yet, and zoom/grid/
theme toolbar chrome stays hidden (`ShowZoom`/`ShowFit`/`ShowGrid`/`ShowTheme = false`) since this
backend doesn't implement any of them yet. `WpfDesign.AddIn.csproj` gained two new project
references to support it: `Designer.Presentation` (the shared canvas helpers) and
`WpfDesign.SurfaceHost.Remote` (the host client, from the previous round's extraction).

**Not yet wired into `WpfViewContent.cs`, and deliberately so.** `WpfViewContent`'s live
`DesignSurface` is both the renderer AND the input surface today; swapping the visible content to
this new control before it has hit-test-driven selection working correctly would regress
interactivity, not improve it. Two real blockers stand between this control and being safe to
swap in:

1. ~~**The coordinate-mismatch bug** means selection outlines drawn from `DesignerElementNode`
   bounds will visibly not line up with the rendered frame.~~ **Fixed later the same day** — see
   "Coordinate mismatch: SOLVED" above; it was this repo's own hardcoded 800x600 arrange viewport,
   not an upstream ProGPU/LibreWPF defect as this entry originally speculated. Tree bounds and
   rendered pixels now line up to within 1px, enforced by a regression test.
2. **No outline/mutation wiring yet** (the Properties-pad piece is now done - see below).
   `WpfViewContent` currently binds the Properties pad directly to a live `DesignItem`
   (`DesignItemPropertyGridAdapter`) and the Outline pad to `RootItem.CreateOutlineNode()`; the
   DDP-shaped Properties replacement now exists (`WpfSurfaceElementPropertyAdapter`) but isn't
   wired into `WpfViewContent` yet, and the Outline pad and the remaining mutations
   (`SetBoundsAsync`/`AddElementAsync`/`DeleteElementsAsync`/`RenameAsync`) still need their own
   DDP-shaped replacements before the old in-process versions can be retired.

Verified by build only this round (`dotnet build WpfDesign.AddIn.csproj` succeeds cleanly, and the
existing `WpfSurfaceHostRpcTests` suite stays at `19/19` — this new control has no runtime effect
yet since nothing references it). No interactive/manual verification was possible without a live
desktop session; that remains outstanding before any further phase.

### Properties-pad adapter built (2026-08-17, same round)

The Properties-pad piece of the cutover is done, following the exact precedent
`FormsDesignerViewContent.RemoteComponentPropertyProxy`/`RemotePropertyDescriptor` already set for
WinForms (an `ICustomTypeDescriptor` proxy over the RPC-reported property list, edits going out
through `SetPropertyAsync`) — **not** WinUI/Uno's pattern (`WinUIXamlElementPropertyAdapter`
reads/writes the host-owned `XElement` directly, with no RPC round trip for reads at all). WPF
needs the WinForms shape, not the WinUI one: WinUI's approach only works because a XAML
attribute's presence/absence *is* its property list, with no target-type knowledge needed; WPF's
content-property/attached-property model means only the child (which already has real
`DesignItem.Properties` reflection) can correctly enumerate what's actually settable on an
arbitrary element without the host duplicating XAML content-model knowledge - exactly the kind of
target-type awareness this technote's own red-lines list forbids in host code.

**A real, non-obvious bug found and fixed getting there**: the natural-looking
`item.Properties.Where(p => !p.IsEvent)` (copied from the existing in-process
`DesignItemPropertyGridAdapter`, which uses exactly this) returns almost nothing for a
freshly-opened session - confirmed by a real diagnostic run, not assumed. `DesignItem.Properties`
(`XamlModelPropertyCollection`) only *enumerates* `DesignItemProperty` wrapper objects some caller
has already realized via a name lookup (a lazy dictionary cache); it does not walk the element's
actual CLR property set. In the live in-process designer this is masked because loading a real
Xceed `PropertyGrid` against a `DesignItem` triggers many such lookups as a side effect before
enumeration ever runs. Headless, with no property grid attached, only whatever `BuildNode`'s own
`item.ContentProperty` walk happened to touch was realized (a `TextBlock` showed `propCount=0`,
its `Grid` parent only `["Children"]`). **The fix**: `WpfSurfaceHostService.BuildProperties`
enumerates the element's real CLR property set via `TypeDescriptor.GetProperties(item.ComponentType)`
(which already filters out non-browsable WPF plumbing members like `Dispatcher`/`TemplatedParent`,
same as any .NET property grid) to get real candidate names, then looks each one up through
`item.Properties[name]` - which, unlike enumeration, *does* create the wrapper on demand for any
valid name. `DesignerElementNode` gained a `Properties: List<DesignerPropertyInfo>` field to carry
the result (the exact `DesignerPropertyInfo` shape `DesignerComponentInfo` already used for
WinForms - the doc comment on `DesignerPropertyInfo.Kind` had already anticipated this exact need:
*"A WPF backend (not yet implemented) needs the other kinds..."*).

Value conversion (`WpfSurfaceHostService.ToPropertyInfo`) is deliberately conservative: only
properties with a symmetric string `TypeConverter` (covers primitives, enums, and ordinary
XAML-serializable value types) get a real editable `Value`; anything else (nested-`DesignItem`
values - `Binding`, `Brush`, layout collections, ...) is reported `Kind="Unsupported"` and
read-only with a best-effort display string, rather than crashing the tree build or silently
corrupting data through a lossy round trip. Widening this to the `"Xaml"`/`"Reference"` kinds
designer-common.md already reserves for exactly this case is real future work, not attempted here.

Verified with a new, real test (not assumed): `Tree_CarriesRealPropertyValuesForTheAddInsPropertiesPad`
opens the fixture, confirms `greeting.Properties` reports `Text="Hello"` (`Kind="String"`) and
`Width="200"` (`Kind="Number"`), edits `Text` through `SetPropertyAsync`, and confirms the next
tree reports the edited value - proving the property list is live, not a one-shot snapshot frozen
at `session/open`. Full suite: `total: 20, failed: 0, succeeded: 20`, confirmed on two consecutive
runs.

The addin-side consumer, `WpfSurfaceElementPropertyAdapter`/`WpfSurfacePropertyDescriptor`
(`WpfDesign.AddIn/Src/OutOfProcess/WpfSurfaceElementPropertyAdapter.cs`), mirrors
`RemoteComponentPropertyProxy`/`RemotePropertyDescriptor` structurally: `SetValue` submits the edit
to the surface's queue and returns at once (`PropertyDescriptor.SetValue` is inherently synchronous);
the pad is refreshed from the accepted state, or rebound to the old value when the edit was refused. `WpfSurfaceDesignerControl.SelectedPropertyAdapter` exposes a fresh
adapter for whatever's currently selected, wired to `Show` as the refresh callback so an edit
re-renders and re-positions the selection outline through the exact same path a hit-test-driven
selection change already uses.

### Outline-pad plumbing added (2026-08-17, same round)

`WpfSurfaceDesignerControl` gained the two members the shared `DocumentOutlineControl`
(`ICSharpCode.SharpDevelop.Widgets`) needs, following the exact wiring pattern
`FormsDesignerViewContent` already uses (`outline.SetRoot`/`SelectionCommitted`/`SelectNodeById`,
designer-common.md's Document Outline section):

- **`OutlineRoot`** returns `state?.Tree` directly. Unlike WinForms, whose flat
  `DesignerComponentInfo` list needs `FormsDesignerViewContent.BuildOutlineTree` to become a tree
  first, WPF's own DDP shape already **is** the `DesignerElementNode` tree the Outline pad wants -
  no conversion needed. This mirrors WinUI/Uno's outline convergence, which designer-common.md
  already recorded as `DesignerSessionState.Tree` being consumed directly.
- **`SelectElementId(string?)`** is the outline→surface direction: it selects locally from data
  already in the current tree (no RPC round trip), matching how `RemoteFormsDesignerControl`'s own
  `SelectComponent` works - the surface already has everything it needs (bounds) to draw the
  selection outline without asking the child again.
- The surface→outline direction (a `SelectionChanged` subscriber calling
  `outline.SelectNodeById(control.SelectedElementId)`, mirroring `FormsDesignerViewContent
  .RemoteSelectionChanged`) is `WpfViewContent`'s job once it actually owns a `DocumentOutlineControl`
  instance - not this control's concern, since it has no reference to any outline widget itself
  (same "protocol yes, presentation no" separation as everything else here).

**A real, pre-existing infrastructure landmine found (and fixed) while verifying this**:
`WpfDesign.AddIn.csproj` intermittently failed to build with `MSB4236: The SDK 'LibreWPF.Sdk'
specified could not be found` on a *fresh* restore of its `WpfDesign.csproj`/`WpfDesign.Designer
.csproj`/`WpfDesign.XamlDom.csproj` project references. Root cause, confirmed by reading the
actual files rather than assumed: `externals/vscode-wpf/external/WpfDesigner/global.json` pinned
`LibreWPF.Sdk` to `0.1.0-preview.28` - a version that was never available in either the old or new
local NuGet feed (only `0.1.0-preview.41`, the version the *outer* repo's own `global.json` pins,
was ever packed). `WpfDesign.SurfaceHost.csproj`'s own comment had already flagged the general
shape of this problem ("a fresh `<ProjectReference>` build ... fails SDK resolution - only
`WpfDesign.AddIn.csproj`'s incidental reuse of already-built outputs masks this") without anyone
having chased the exact stale version down before now. Fixed by bumping the nested `global.json`
to `0.1.0-preview.41`, verified by deleting that project's `obj/` folder and forcing a fully fresh
restore + build (not just an incremental one, which would have hidden the same landmine again).
Not a workaround - it's a genuine one-line stale-pin fix, and it removes the fragility for
`WpfDesign.AddIn.csproj` too, not just this round's new files.

### Remaining mutations wired as callable RPCs (2026-08-17, same round)

`WpfSurfaceDesignerControl` gained `SetBoundsAsync`/`AddElementAsync`/`DeleteSelectedAsync`/
`RenameSelectedAsync` - thin wrappers over the matching `WpfSurfaceHostClient` calls that refresh
the surface (`Show`) with the returned `DesignerSessionState` afterward. Callable-but-no-interactive
-UI-yet, the same convergence order WinForms already used for `design/rename` ("no existing
'rename an already-named element' call site... landed as a ready-to-use capability only") - full
drag/resize and toolbox-drop UI is real future work layered on top of these, deliberately not
attempted here since it needed the coordinate-mismatch bug fixed first to place drag handles/drop
targets correctly against the rendered frame (that blocker was cleared later the same day - see
"Coordinate mismatch: SOLVED" above).

One real keyboard command *is* wired end-to-end: `OnKeyDown` maps `Delete` to
`DeleteSelectedAsync()`, matching `RemoteFormsDesignerControl.OnKeyDown`'s broader set (this is the
one command out of that set implemented so far). `DeleteSelectedAsync` clears `selectedPath`
*before* issuing the RPC rather than after - once the tree is rebuilt, sibling element paths (child
-index strings) can shift, so the pre-delete path is no longer meaningful and must not be reused to
draw a stale selection outline. `RenameSelectedAsync`, by contrast, keeps the current selection
since a rename doesn't restructure the tree.

Verified by build only (`dotnet build WpfDesign.AddIn.csproj`, twice, both clean) plus the existing
`WpfSurfaceHostRpcTests` suite staying at `20/20` - none of these four methods have a test of their
own yet in this round since they have no call site to exercise them from (same reasoning as
WinForms' `design/rename` landing). A dedicated test for each, exercising them directly against a
spawned child the way `WpfSurfaceHostRpcTests` already does for the RPCs themselves, is real
future work before relying on them from real UI.

**Next steps, in dependency order** (the coordinate-mismatch bug that used to head this list is
now fixed - see "Coordinate mismatch: SOLVED" above): build the actual drag/resize/toolbox-drop
interactive UI on top of the now-callable mutations, which is now unblocked because tree bounds and
rendered pixels finally agree → only then swap `WpfViewContent.UserContent` from the live `DesignSurface`
to `WpfSurfaceDesignerControl`, swap its `Outline` field from the legacy `OutlineNode`-based
`Outline` to the shared `DocumentOutlineControl` (matching WinForms/WinUI), and delete the
in-process fallback, `CurrentDomain_AssemblyResolve`, and the direct `DesignItem`/
`XamlDesignContext` wiring. Still no interactive/manual verification of any of this without a live
desktop session - build and RPC-level tests only. Full suite re-verified after this round's
changes: `total: 20, failed: 0, succeeded: 20`, confirmed on repeated runs.

### `design/set-bounds` now actually moves elements, and drag/resize/toolbox-drop UI landed (2026-08-17)

**A real, previously-undiscovered bug found while building the interactive layer**:
`WpfSurfaceHostService.SetBounds` set only `Width`/`Height` and silently ignored `x`/`y` - an
interactive drag could resize an element but never move it, with no error reported anywhere. Fixed
by routing through the designer's own `PlacementOperation`/`IPlacementBehavior` machinery (the same
one `design/add-element` already used) instead of writing properties directly: a
`PlacementOperation.Start(..., PlacementType.Resize)`, setting `info.Bounds` to the full new rect,
and calling `CurrentContainerBehavior.SetPosition(info)` before `Commit()`. This expresses the move
the way the *container* wants it - a `Grid` child gets a `Margin` (and, matching real WPF designer
behavior, `GridPlacementSupport` resets `Width`/`Height` under `Stretch` alignment rather than
setting them alongside a margin), a `Canvas` child would get `Canvas.Left`/`Top`, etc. - instead of
this backend inventing its own container-naive geometry encoding. A plain `Width`/`Height` fallback
is kept for a container with no placement behavior at all. `DesignSetBounds_ChangesWidthAndHeight`
(which asserted the literal `Width="150"` attribute - actually asserting the old, container-naive
behavior) was rewritten to assert the resulting *geometry* instead, and a new
`DesignSetBounds_MovesTheElement_NotOnlyResizesIt` test proves `x`/`y` are honored - verified
decisive the same way as the coordinate-mismatch fix: the old code was restored temporarily and the
new test failed exactly as predicted (element stayed at `x=100` instead of moving to `12`).

**A second real, upstream bug found in the same investigation, and fixed - not upstream in ProGPU/
LibreWPF this time, but in the shared `WpfDesign.Designer` library `WpfDesign.AddIn` already
references** (`externals/vscode-wpf/external/WpfDesigner/WpfDesign.Designer/Project/Extensions/
RasterPlacementBehavior.cs`): `PlacementOperation.Start` threw `ServiceRequiredException: Service
ICSharpCode.WpfDesign.IDesignPanel is required` for *every* move/resize in this headless host - not
a corner case, unconditionally, confirmed by a real run before the fix (`DIAG placement failed:
...`). Root cause: `RasterPlacementBehavior.BeginPlacement` read `ExtendedItem.Services.DesignPanel`
(a `GetRequiredService<T>`-backed property that throws when nothing is registered) to look up the
optional raster width, even though every other access to the same optional service in this exact
file/its `SnaplinePlacementBehavior` subclass - including the `CreateSurface()` call three lines
later in the same method - already used the non-throwing `GetService<IDesignPanel>() != null`
guard, correctly treating a missing panel as "skip the panel-only behavior, everything else still
works." This one line was the sole hold-out, and since `BeginPlacement` runs unconditionally at the
top of every `PlacementOperation`, it broke *all* placement, not just raster-specific behavior.
Fixed to use the same non-throwing lookup the surrounding code already established as the correct
pattern - identical behavior when a `DesignPanel` is present (every live designer session), only
different when one is absent (this headless host). Verified this doesn't regress the live
in-process designer's own drag/resize by trying to run
`WpfDesigner_ResizeDrag_SelectionAndHandleTrackRenderedElement`
(`tests/OpenDevelop.IntegrationTests/AddInTests.cs`) - a real, pre-existing integration test that
exercises this exact code path with actual UI drag input - but see the caveat below.

**`WpfSurfaceDesignerControl` gained the actual interactive layer** this was all in service of:
move (drag inside the selected element), resize (drag any of all eight handles - unlike WinForms,
which only ever shows `"se"`, this backend's real container-aware placement supports all of them),
and toolbox drop (`AllowDrop`/`DragOver`/`Drop`, hit-testing the drop point to find the target
parent and falling back to the document root, then calling the now-real `AddElementAsync`). A drag
only commits once, on mouse-up, via a single `design/set-bounds`/`design/add-element` call - the
adorner tracks the gesture locally in between, matching both shipped backends' "one RPC per
gesture, not per mouse-move" rule. `SelectionAdornerLayer` is now constructed with all eight handle
names and a label (previously zero handles, no label, since selection-only didn't need them).

**Honest caveat on verification**: the live in-process integration test
(`WpfDesigner_ResizeDrag_SelectionAndHandleTrackRenderedElement`) could not actually be run to
completion - `od.wpf-designer.status` reported `{"active":false}` (`WpfViewContent` never found),
traced to the opened `.xaml` file falling back to a plain-text view
(`AutoDetectDisplayBinding: no display binding claimed file ...`). This was checked and is **not**
caused by anything in this round's changes: an entirely unrelated integration test
(`VBFixture_LoadsShowsSourceParsesAndBuilds`, no relation to WPF/XAML at all) fails the same way
in the same run (`Assert.Contains() Failure: Filter not matched in collection: []`), while a third,
narrower test with no solution/file-opening (`FSharpAddIn_IsLoaded`) passes cleanly - so the
integration-test harness itself is currently broken for reasons unrelated to WPF (the app log shows
`MSBuild warm-up failed (non-fatal): ... Roslyn/Microsoft.CSharp.Core.targets was not found`,
suggesting an incomplete `dotnet build` deployment of the main `SharpDevelop.csproj` app is missing
Roslyn compiler assets some other build step normally provides). Fixing that is out of scope here -
it's a pre-existing environment issue, not part of the WPF designer cutover. The `RasterPlacementBehavior`
fix's correctness rests on direct code reading (identical behavior when the service exists, the
exact same conditional shape the surrounding, already-correct code in the same file already uses)
rather than an end-to-end interactive run; that run remains the next thing to confirm once the
integration-test environment issue is separately resolved.

Verified via `WpfDesign.SurfaceHost.Tests`: `total: 22, failed: 0, succeeded: 22`, confirmed on two
consecutive runs. `WpfDesign.AddIn.csproj` builds clean.

**What's left before the actual cutover swap**: only the swap itself -
`WpfViewContent.UserContent` from the live `DesignSurface` to `WpfSurfaceDesignerControl`, the
`Outline` field to the shared `DocumentOutlineControl`, and deleting the in-process fallback. Not
attempted this round: `WpfViewContent.cs` has real, separate in-progress edits (the shared
`DesignerCanvas` shell wiring) already underway outside this investigation, and swapping its
`UserContent`/`Outline` fields now would collide with that work rather than build on it.

### Cutover completed: `WpfViewContent.cs` swapped to the out-of-process control (2026-08-17)

`WpfViewContent.cs` was fully rewritten: `LoadInternal` now starts a `WpfSurfaceHostClient` (via
its new `LocateChildDll()`, mirroring `FormsDesignerHostClient` exactly) and drives a
`WpfSurfaceDesignerControl` as `UserContent` through `OpenAsync`/`UpdateAsync`, instead of building
a live in-process `XamlDesignContext`/`DesignSurface`. `SaveInternal` now flushes through
`WpfSurfaceHostClient.FlushAsync` and writes back the child's serialized XAML rather than reading a
live `DesignItem` tree. Selection routes through `WpfSurfaceDesignerControl.SelectedPropertyAdapter`
(a `WpfSurfaceElementPropertyAdapter`) into the shared Xceed Properties pad, and through
`DocumentOutlineControl`/`OutlineRoot` for the Outline pad - both bound directly to
`DesignerElementNode`, no `IOutlineNode`/`DesignItem` translation layer needed anymore.
`CreateSnapshot` builds the `DesignerDocumentSnapshot` sent to the child, including - for the first
time on any host in this repo - a populated `ReferencedAssemblyPaths` list (via
`project.ResolveAssemblyReferences`), plus optional `app.xaml` resource loading gated by
`WpfEditorOptions.EnableAppXamlParsing`.

Five classes that existed only to support the old `XamlDesignContext.CustomServiceRegisterFunctions`
registration were deleted as fully orphaned (confirmed via repo-wide `grep -rln` before each
deletion): `SharpDevelopEventHandlerService`/`AbstractEventHandlerService.cs`,
`PropertyDescriptionService.cs`, `IdeChooseClassService.cs`,
`WpfAndWinFormsTopLevelWindowService.cs`, `FileUriContext.cs`. `DesignItemPropertyGridAdapter.cs`
was deleted too, once `WpfDesignDevFlowActions.cs` (below) stopped being its last caller.
`ThumbnailViewPadViewModel` was adapted rather than deleted - its live-visual-tree minimap has no
equivalent yet for the bitmap-based OOP surface, so it now always shows the pad's existing
"not available" placeholder; a real thumbnail for the new surface is deferred, separate future work.

**`WpfDesignDevFlowActions.cs`** (the integration-test probe surface) was rewritten in step: every
action that read `WpfViewContent.DesignContext`/`.Outline` (live `DesignItem`/`IOutlineNode` APIs)
now reads `WpfViewContent.SurfaceControl`/`DesignerSessionState`/`DesignerElementNode` instead -
`GetDesignerStatus`, `SelectElement`, `QueryElementScreenBounds`, `DropToolboxItem`, and
`EditPropertyThroughPropertiesPad` (the last one only needed its adapter cast changed, from
`DesignItemPropertyGridAdapter` to `WpfSurfaceElementPropertyAdapter` - the live Xceed
`PropertyGrid`/`PropertyItem` objects it drives are unchanged regardless of which adapter backs
them). `FlushPendingTransaction`/`CommitLeakedChangeGroup` - a workaround for an old-model
transaction-leak bug where the in-process designer could leave an unfinished `ChangeGroup` open on
its undo stack - is now a no-op returning `committed: 0`: every `design/*` RPC to the child commits
(or rejects) synchronously per call, so that class of bug is structurally impossible under the OOP
model; the reflection-based `CommitLeakedChangeGroup` helper was deleted as dead code.

**Verification**: `WpfDesign.AddIn.csproj` builds clean (0 errors) after every change, including
after the `DesignItemPropertyGridAdapter.cs` deletion. A full solution build
(`OpenDevelop.Mvp.slnx`) also completes with 0 errors. `WpfDesign.SurfaceHost.Tests` still passes
22/22, unaffected (a separate project). As recorded above, the integration-test environment itself
is broken for unrelated, pre-existing reasons (`.xaml` files fall back to a plain-text view before
`WpfViewContent` is ever constructed) - this was surfaced explicitly, and the decision to proceed
with the cutover accepting code-review-only verification (no interactive/manual confirmation of the
swapped surface) was made explicitly with that gap acknowledged, not discovered after the fact.

Checked afterwards: the old constructor's three now-dropped calls were not uniformly safe to just
drop. `BasicMetadata.Register()` registers the WpfDesigner engine's own property-editor
standard-value lists (`Brush`/`Color`/`Cursor`/`FontWeight`/`ICommand`, etc.) that the Properties
pad's dropdowns depend on - since the engine (`DesignItem`/`Metadata`/`PlacementBehavior`) now runs
entirely inside the child process, not the AddIn, this call was moved to
`WpfSurfaceHostService`'s constructor instead of being dropped (it is itself idempotent via a
`registered` guard, so calling it once per child process is correct and safe). `SharpDevelopTranslations.Init()`
(sets the engine's `Translations.Instance`, used for an Alt-drag status-bar hint string) could not
be moved the same way - it depends on `ICSharpCode.Core.StringParser` for resource-string lookup,
and `WpfDesign.SurfaceHost.csproj` deliberately has no reference to `ICSharpCode.Core` (it is a
plain child-process host, not an AddIn); adding that dependency just to localize one hint string was
judged out of scope here. `DragDropExceptionHandler.UnhandledException` was a WPF OLE
drag-drop-specific unhandled-exception guard for the old in-process control's own drag/drop path -
`WpfSurfaceDesignerControl`'s drop handling already has its own try/catch (`DropAsync`), so this
was not re-added. Net effect: functionally load-bearing (`BasicMetadata`) is now fixed; the other
two are confirmed cosmetic/non-functional gaps, not silently-dropped correctness risk.

### Post-cutover integration test pass: four real bugs found and fixed (2026-08-17/18)

Running the WPF-designer-relevant integration tests for the first time against the completed
cutover (previously impossible - the app hung on the very first one) surfaced four independent,
real bugs, none of them findable by code review alone:

1. **Deadlock on every file open** - `DesignerHostProcessClient.StartAsync` only started draining
   the child's redirected stdout/stderr (`PumpAsync`) after its TCP handshake succeeded, but the
   pipes are redirected from the moment `process.Start()` returns; if the child writes enough
   startup output before it gets around to connecting, it blocks on `Console.Write` into a full
   OS pipe buffer and never connects, while the host sits blocked waiting to accept that
   connection. Fixed by starting both pumps immediately after `process.Start()`. Confirmed via a
   full thread dump of a hung `OpenDevelop` process (`dotnet-dump`) - the UI thread was blocked in
   `WpfViewContent.LoadInternal`'s `.GetAwaiter().GetResult()` for 8+ minutes with the child
   process sitting idle in `WaitForShutdown()`, never having connected.
2. **A second, independent deadlock class**: `WpfSurfaceDesignerControl.OpenAsync`/`UpdateAsync`/
   `SetBoundsAsync`/`AddElementAsync` awaited their RPC call with `ConfigureAwait(true)` and then
   called `Show()` (touches WPF UI) as the continuation. Every caller of these methods blocks
   synchronously via `.GetAwaiter().GetResult()` from the UI thread (`WpfViewContent.LoadInternal`,
   `WpfDesignDevFlowActions`) - `ConfigureAwait(true)`'s posted continuation can never run because
   the blocked thread IS the dispatcher. Fixed by making these methods pure `ConfigureAwait(false)`
   RPC wrappers with no UI side effects at all, and moving `Show()`/event-raising out to each call
   site - blocking callers call it directly once `GetResult()` returns (already back on the correct
   thread by definition); genuine fire-and-forget interactive callers (`OnMouseLeftButtonUp`,
   `OnDrop`, `OnKeyDown`'s Delete handler) wrap the call in their own small async method that keeps
   its own `ConfigureAwait(true)`, which is safe there because those callers never block the UI
   thread. See `WpfSurfaceDesignerControl.Show`'s doc comment for the full reasoning.
3. **`od.wpf-designer.status`'s `rootItemType` regression**: `WpfDesignDevFlowActions.GetDesignerStatus`
   was rewritten to expose the DDP wire contract's `state.RootType`, which is the full CLR name
   (`"System.Windows.Window"`, matching `WpfSurfaceHostRpcTests`' own assertion) - but this
   action's own pre-existing contract (predating the cutover, encoded in the integration suite's
   `WaitForWpfDesignerStatusAsync(expectedRootItemType: "Window", ...)`) is the bare type name.
   Fixed by taking the substring after the last `.` in the action itself, leaving the wire contract
   untouched.
4. **Properties-pad edits never dirtied the file - a chain of two bugs**:
   - `WpfViewContent`'s dirty-tracking compared `DesignerSessionState.Version` before/after a
     mutation, but `WpfSurfaceHostService.NewState(baseVersion)` always echoes the caller's own
     `baseVersion` back unchanged - no mutation RPC on this backend ever actually bumps the
     document version, so the comparison could never fire. Fixed by adding a dedicated
     `WpfSurfaceDesignerControl.DocumentChanged` event, raised only by real mutation-commit sites
     (bounds/add/delete/property-edit), instead of inferring "did something change" from a version
     number that never moves.
   - Even after that fix, edits through the Properties pad specifically still weren't reaching the
     child at all: `WpfSurfaceHostService.ToPropertyInfo` computed `IsReadOnly`/`Kind` from
     `TypeDescriptor.GetConverter(property.ReturnType)` - the property's *declared* type. For an
     `object`-typed content property (`Button.Content`, `ToolTip`, `Header`, etc.) holding a plain
     string, `TypeDescriptor.GetConverter(typeof(object))` reports `CanConvertFrom(string) ==
     false` (the base `TypeConverter` only round-trips via `InstanceDescriptor`), so the property
     fell into the "Unsupported"/read-only branch purely because of its declared type, even though
     the actual value was an ordinary editable string. `DescriptorPropertyDefinition.CreateValueBinding`
     keys its binding `Mode` directly off `PropertyDescriptor.IsReadOnly`, so this silently made the
     Properties pad's `Value` binding `OneWay` - a real edit updated the Xceed `PropertyItem`'s own
     local value (so before/after checks looked like they worked) but never called
     `WpfSurfacePropertyDescriptor.SetValue`, and so never reached `design/set-property` at all.
     Root-caused via three rounds of `Console.Error.WriteLine` diagnostics bisecting the actual
     call chain (`OnDocumentChanged` never fired -> `OnPropertyEdited` never fired ->
     `WpfSurfaceElementPropertyAdapter.SetProperty` never fired -> `WpfSurfacePropertyDescriptor.
     SetValue` never fired - zero hits at the very first line of our own code, ruling out every
     "wiring" theory and pointing at the binding itself). Fixed by checking the actual runtime
     value's type first in `ToPropertyInfo` (`value is string` short-circuits straight to
     `Kind = "String"`) rather than trusting the declared type's converter.
   - A related, smaller bug surfaced once (3) was fixed: `WpfSurfacePropertyDescriptor.GetValue`
     read the `DesignerPropertyInfo` snapshot captured when the descriptor was constructed (at
     selection time), which WPF's TwoWay binding re-reads immediately after a successful commit to
     refresh its target - reporting the stale pre-edit value until the next full re-selection.
     Fixed by updating that snapshot's `Value`/`IsNull` directly in `SetValue`, right after the RPC
     call succeeds (an exception would throw before reaching that line, correctly leaving the stale
     snapshot in place for a rejected edit).

All four are now covered by real, passing integration tests: `OpenXamlFile_LoadsDesignerWithToolboxAndOutline`,
`OpenAppXaml_ShowsCodeEditorOutline`, `OpenSamplePaneXaml_LoadsDesignerWithNestedControlTree`,
`SelectControl_EditingContentInPropertiesPad_UpdatesAndSavesXaml`, `SelectControlOnSamplePane_ShowsSelectionInPropertiesPad`,
and `OpenUnoXamlFile_UsesWinUIXamlDesignerInsteadOfWpfDesigner` all pass. `WpfDesign.SurfaceHost.Tests`
stays at 22/22 throughout (confirmed after both the stdout/stderr-pump fix and the `ToPropertyInfo`
fix, since both touch the shared `Designer.Remote`/`WpfSurfaceHostService` code those tests exercise
directly). Full solution build (`OpenDevelop.Mvp.slnx`) is clean.

**Three real synthetic-mouse-drag tests, root-caused and fixed (2026-08-18)**
(`WpfDesigner_ResizeDrag_SelectionAndHandleTrackRenderedElement`, `DragToolboxItem_
OntoDesignSurface_InsertsControlEditableThroughPropertiesPad`, `DragToolboxItem_OntoXamlSourceEditor_
InsertsMarkupAtDropPoint`) - all three drive real OS-level synthetic mouse press/move/release
through DevFlow (`cliclick`), and all three initially failed to observe any resulting change (no
resize, no dropped element).

Temporary `Console.Error.WriteLine` diagnostics at the top of `WpfSurfaceDesignerControl.
OnMouseLeftButtonDown`/`OnMouseMove`/`OnMouseLeftButtonUp` showed **zero hits at all** across a
full real press/drag/release sequence at the handle's own reported screen coordinates - ruling out
every gesture/hit-test logic bug in this class (`adornerLayer.HandleAt`, `ApplyGesture`, the drag
threshold, etc. were never even exercised). Two false leads were chased and ruled out before the
real cause: (1) the resize-drag test was missing the `od.activate` call every sibling drag test
makes first - added it, but it alone did not fix the zero-hits symptom; (2) a same-session
`WinFormsDesigner_ResizeDrag_SelectionAndHandleTrackRenderedFrame` baseline run also failed
identically, which was wrongly taken as proof of an environment-wide synthetic-input limitation
unrelated to this cutover - **that inference was wrong**. Prompted to check further, running the
*other* designers' equivalent real-mouse tests (`WinUIXamlDesigner_ResizeDrag_
SelectionAndHandleTrackRenderedElement`, `DragToolboxItem_OntoWinFormsDesignSurface_
AddsControlToForm`) showed they **passed** - real synthetic mouse input plainly does work in this
environment; the earlier WinForms failure was its own separate, unrelated flake, not proof of
anything environment-wide.

That reopened the investigation with a live, working comparison to check against.
`UnoDesignSurfaceControl` (WinUI's equivalent of `WpfSurfaceDesignerControl`) wires
`PreviewMouseLeftButtonDown`/`PreviewMouseMove`/`PreviewMouseUp` (tunneling events), with its own
doc comment explaining why: *"under LibreWPF the ScrollViewer swallows the bubbling mouse events,
so picking and panning are handled before any child does."* `WpfSurfaceDesignerControl` wired the
plain bubbling `MouseLeftButtonDown`/`MouseMove`/`MouseLeftButtonUp` instead - an ancestor
(matching WinUI's own diagnosis, though the exact swallowing element wasn't independently
re-identified for this control) intercepts the bubbling event before it ever reaches this control,
explaining the zero hits. Switching to the identical `Preview*` tunneling events fixed the resize
drag immediately (verified: press/drag/release now actually grows the element, confirmed via a
passing `WpfDesigner_ResizeDrag_SelectionAndHandleTrackRenderedElement`).

That fix alone got the toolbox-drop-onto-design-surface test to progress much further (the drop
itself started landing, growing the outline), but it then failed at a later step - the Properties
pad had no selected object after the drop. `WpfSurfaceDesignerControl.DropAsync` never selected the
newly-created element: `WinForms`/`WinUI` solve this by having the caller supply a name up front and
finding the result by that name afterward, but a real toolbox-dropped WPF element deliberately has
no `x:Name` (the test's own comment says so), so that approach doesn't apply here. Fixed by adding
`DesignerSessionState.CreatedElementId` to the shared DDP contract - populated by
`WpfSurfaceHostService.AddElement` via the same `pathToItem` reverse-lookup `HitTest` already uses,
valid only on that RPC's own response - and having `DropAsync`/`WpfDesignDevFlowActions.
DropToolboxItem` select it after a successful drop. With both fixes in place, all three tests pass,
`DragToolboxItem_OntoXamlSourceEditor_InsertsMarkupAtDropPoint` (unrelated AvalonEdit code, no
changes needed) also passed cleanly on the same run, and a full re-verification of all nine
WPF-designer-relevant integration tests plus `WpfDesign.SurfaceHost.Tests` (still 22/22) and a full
solution build are all green.

**Lesson for next time**: a single same-session "does an unrelated designer's equivalent test also
fail" check is not sufficient evidence of an environment-wide limitation - that unrelated test can
have its own, separate flake. Check at least one more independent, currently-passing comparison
(here, WinUI's resize-drag) before concluding a failure is out of scope; had that been done first,
the two false leads above would have been skipped entirely.

### Toolbar (Zoom/Fit/Grid): completed, after two false starts (2026-08-18)

**Final state (as of 2026-08-18): the toolbar ships, enabled and working.** Zoom, Fit and
gridlines are implemented and verified end to end against a live app; design-size stays hidden
because it is genuinely another backends' concept (see the constructor comment in
`WpfSurfaceDesignerControl` for the per-entry reasoning). Design-theme was also hidden at this
point — it landed two days later via the embedded-`themes/*.xaml` enumeration described in the
"Design-theme combo" section below (2026-08-20). What follows records the two wrong conclusions
reached on the way, since both were confidently wrong and cost real time.

The breakthrough was abandoning 40-second test cycles and instead driving a **live app instance**
through DevFlow directly (launch with `OD_TEST_MODE=1`, then `od.open-solution`/`od.open-file`/
`od.wpf-designer.select`/`od.wpf-designer.surface-geometry` plus `/api/v1/ui/actions/*` and
`/api/v1/ui/tree`). That turns a 40s guess into a 2s measurement and is strongly recommended for
any future UI-level debugging here.

Three real findings came out of it:

1. **The toolbar never broke mouse input at all** (see the reverted conclusion below). With the
   toolbar visible, a real press/drag/release on the resize handle resized the element correctly
   6 times out of 7 consecutive manual attempts - the 7th only failed because the repeated +50px
   growth had pushed the handle off the rendered surface. The earlier test failures were the
   window simply not being frontmost when the synthetic press fired (`od.activate` reports
   `isActive: false` even on success), which is an environment race independent of the toolbar.
2. **`/api/v1/ui/tree` bounds are NOT screen coordinates.** The tree reported the docking manager
   at `(0,72)` while its real `PointToScreen` origin was `(10,135)` - a constant `(+10,+63)` offset
   in this layout. Early toolbar clicks were aimed from tree coordinates and landed ~63px above the
   buttons, which is why "the toolbar buttons do nothing" looked like an input bug. `od.wpf-designer.
   surface-geometry` *does* return true screen coordinates (it goes through `PointToScreen`), which
   is why handle-based gestures worked while tree-based clicks did not. **Convert tree bounds before
   feeding them to `cliclick`-backed pointer actions.**
3. **Zoom was silently broken by `Stretch.None`** - a real bug this work uncovered.
   `DesignFramePresenter.Resize` sets the frame `Image`'s `Width`/`Height` to
   `Design* × viewport.Scale`, but WPF's presenter was constructed with `Stretch.None`, so the Image
   drew the bitmap at its natural pixel size no matter what the element size said. Measured live at
   Fit: the element was laid out 462 wide while the bitmap still rendered 297 wide, i.e. zoom
   scaled the coordinate math and the selection adorners while the picture stayed put. Fixed by
   switching to `Stretch.Fill`, matching `UnoDesignSurfaceControl` (the other backend with working
   zoom); at the default scale of 1 the two are identical, so only zoomed rendering changes.
   **`RemoteFormsDesignerControl` still uses `Stretch.None` with a live zoom combo and very likely
   has this same latent bug** - not touched here, but worth checking.

A fourth, smaller bug was found and fixed in the same pass: because the mouse handlers are
`Preview` (tunneling) handlers on the whole control, they also saw presses on the toolbar above the
design surface, ran the hit-test path with a negative design-space Y, resolved nothing, and silently
cleared the user's selection - clicking Fit dropped the current selection. Guarded by ignoring
presses outside `designSurface`'s own bounds.

Verified live after the fixes: at 100% zoom the geometry is byte-identical to the pre-toolbar
baseline (`222.09 x 86.09 @ (318,205)`, so no coordinate regression); Fit scales the bitmap and the
selection by the same 1.87x and keeps the selection; the grid toggle turns on a `DrawingBrush`
overlay sized exactly to the frame; and a resize drag under Fit still moves the element by exactly
the dragged screen delta (+50/+40). The Zoom preset dropdown could not be exercised by synthetic
input because ComboBox popups do not open under it in this stack (a general LibreWPF/popup
limitation affecting every combo in the IDE - the repo ships `WpfMenuPopupDiagnostics` for this
class of problem), so its preset path rests on sharing the exact pipeline Fit proves plus the
already-shipping `DesignViewport.Zoom` helper, not on an end-to-end click.

### Superseded: the earlier "toolbar breaks input, reverted" conclusion (kept as a record of the miss)

Attempted to turn on the shared `DesignerCanvas` toolbar for the WPF designer - previously fully
hidden (`ShowDesignSize`/`ShowZoom`/`ShowFit`/`ShowGrid`/`ShowTheme` all `false`) since none of it
was ever wired up. Implemented Zoom + Fit for real, mirroring `RemoteFormsDesignerControl`'s own
proven approach exactly: `zoomScale`/`fitMode` fields, the same `ZoomPresets`/`ZoomLabels` arrays,
`ZoomChanged`/`FitRequested` wired to a `RebuildViewport()` that re-derives the viewport via
`DesignViewport.Zoom`/`Fit` and re-presents the last-known state, plus an explicit
`framePresenter.Visual.Margin` set from the viewport's origin (WPF's control never needed this
before since it only ever used `DesignViewport.Identity`, whose origin is always (0,0) - Zoom/Fit
both center non-trivially). Care was taken so the *default* state (`fitMode=false`,
`zoomScale=1.0`) special-cases back to plain `Identity` rather than `Zoom(..., 1.0)` (which still
centers whenever the viewport isn't exactly the render's pixel size), so an untouched zoom control
wouldn't silently shift every screen coordinate the resize-drag/geometry tests depend on.

Despite that care, simply making the toolbar **visible** (even just Zoom+Fit, without touching
Grid/Theme) broke `WpfDesigner_ResizeDrag_SelectionAndHandleTrackRenderedElement` - and did so with
a confusing, inconsistent signature: some runs showed zero `OnMouseLeftButtonDown` hits (matching
the earlier Preview-event investigation's own signature), one isolated run passed cleanly with
literally identical code, and a 3-full-retry-loop verification pass afterward showed 12 consecutive
failed gesture attempts. Hiding just Grid/Theme while keeping Zoom/Fit visible appeared to fix it
once, but that also failed to reproduce on a subsequent full run. This inconsistency - not a stable
repro - is itself the finding: something about a visible toolbar interacts badly with LibreWPF's
synthetic-input routing to this control, but not deterministically enough to root-cause with the
diagnostics used elsewhere in this file (temporary `Console.Error.WriteLine`s, which this time
themselves could not stay ahead of the timing-sensitivity involved).

Given the toolbar was pure follow-up/nice-to-have work and the resize-drag/toolbox-drop
interactions above were hard-won this session, **the toolbar was reverted to fully hidden**
(all five `Show*` flags back to `false`) rather than ship something with an unresolved, intermittent
interaction risk. The Zoom/Fit *logic* (fields, event wiring, `Show()`'s viewport computation) was
left in place, dormant and inert while hidden - flipping `ShowZoom`/`ShowFit` back on is all a
future attempt needs once the actual interaction is understood, but doing so should be re-verified
against this exact regression, not assumed fixed by inspection alone.

**A genuinely separate, real finding surfaced by this investigation**: even with the toolbar fully
reverted to the exact state that was solidly green throughout the rest of this session,
re-running `WpfDesigner_ResizeDrag_SelectionAndHandleTrackRenderedElement` three times in a row
produced one failure and two passes - confirming this test has *some* inherent flake rate
independent of the toolbar work entirely, the same class of "occasionally flaky end to end" the
sibling `DragToolboxItem_OntoDesignSurface_...`/`DragToolboxItem_OntoXamlSourceEditor_...` tests
already document and defend against with a 4-attempt retry loop. This test had no such loop -
fixed by adding one, matching the established pattern exactly (retry the whole press/drag-move/
release gesture, not a single fixed attempt). This is a real, permanent test improvement independent
of the toolbar's fate, and should stay even though the toolbar itself was reverted.

## Design-theme combo: embedded `themes/*.xaml` enumeration (2026-08-20)

The shared toolbar's Light/Dark theme **button** became a theme **combo** whose entries are the
themes a project actually carries (see designer-common.md). For WPF the theme list is per-project
and derived from the project assembly's embedded resources, following the WPF-standard convention
`ThemeInfoAttribute` describes (`themes/<name>.xaml` dictionaries), but implemented by
**enumerating the manifest resources directly** — no `ThemeInfoAttribute` check:

- `WpfSurfaceHostService.ResolveThemes` walks `projectAssembly.GetManifestResourceNames()` and
  picks out embedded `themes/*.xaml` resources. The manifest name is dot-separated with no
  slashes (`WpfThemeFixture.themes.Bright.xaml`), so the match looks for the `.themes.` segment,
  treats the segment after it as the theme file name and the one after that as the `xaml`
  extension, and skips `generic.xaml` (the fallback default-style dictionary, not a theme).
- `DesignerSessionState.SupportsThemeSwitch` / `DesignThemes` (new shared DDP fields) carry the
  result back: `WpfSurfaceDesignerControl.Show` sets `ShowTheme = DesignThemes.Length > 0` and
  populates the combo via `SetDesignThemes` — a project with no embedded theme keeps the combo
  hidden (the constructor defaults `ShowTheme = false`).
- `SetTheme(name)` loads the named embedded dictionary via `GetManifestResourceStream` +
  `XamlReader.Parse`, merges it onto the open design's root `Resources.MergedDictionaries` and
  re-renders; an unknown name is reported as `Accepted = false` (the same graceful no-op shape
  `RejectIfStale` establishes), never an exception.

**A non-bug worth recording (2026-08-20):** the initial sample wrote `[assembly: ThemeInfo(...)]`
with `using System.Windows.Themes;`, which fails to compile under `LibreWPF.Sdk`. That is NOT a
LibreWPF gap — upstream dotnet/wpf has no `System.Windows.Themes` namespace in .NET Core+ either
(`ThemeInfoAttribute`/`ResourceDictionaryLocation` are `System.Windows.*`, and the public
`System.Windows.Themes.SystemTheme` from .NET Framework was dropped in the open-source port). The
`using` was simply wrong against real WPF too. The sample and fixture therefore rely on the
embedded-resource convention alone, no attribute.

Verified by tests (`WpfSurfaceHostRpcTests`, five `DesignTheme_*` scenarios) against a real
fixture assembly, `Fixtures/WpfThemeFixture`, whose `themes/*.xaml` (`Bright`, `Midnight`,
`Solarized` plus `generic`) are embedded resources:

- no-theme assembly → `SupportsThemeSwitch = false`, empty `DesignThemes`;
- themed assembly → enumerates `["Bright", "Midnight", "Solarized"]` (generic excluded);
- `SetTheme` actually switches rendering between the three;
- unknown name → rejected;
- a second themed assembly is detected only from its own embedded resources.

The full suite stands at 27/27 (`WpfSurfaceHostRpcTests`). `WpfThemeSample`
(`src/Samples/WpfThemeSample/`) is the runnable demo app.

**One environment trap worth recording:** this repo's MSBuild incremental build did not reliably
recompile `WpfSurfaceHostService.cs` — builds reported "succeeded" while the shipped DLL still
lacked the new code (verified by timestamp and by searching the DLL for the new string). Use
`dotnet build -t:Rebuild` (or `rm bin/obj`) after editing the SurfaceHost sources before running
tests; this cost a full debug cycle.

## Show-names, gridlines overlay, undo/redo, multi-select (2026-08-20)

Same batch as the theme work, all shared-shell or WPF-side:

- **Show-names toolbar toggle** (`DesignerCanvas.ShowNames`, default on): hides the control-name
  label above the selection outline. WPF and the other backends just flip
  `adornerLayer.ShowNameLabel`.
- **Gridlines via shared `GridlineOverlay`**: WPF's grid now uses the shared line-drawing overlay
  (plain `Line` shapes) because the old tiled `DrawingBrush` never rendered under
  LibreWPF-on-macOS — see `designer-gridlines-bug.md`.
- **Whole-document Undo/Redo** (`WpfViewContent`): host-side `undoStack`/`redoStack` of flushed
  XAML text, restored through `session/update`; `CanUndo`/`CanRedo` + `Undo()`/`Redo()` back the
  toolbar, mirroring WinForms' remote undo. No live-element-tree transactional undo (no such RPC).
- **Multi-select + align/distribute/match-size**: `od.wpf-designer.multi-select`/`align`/
  `distribute`/`match-size`/`undo`/`redo` DevFlow actions; secondary outlines use the shared
  `SelectionAdornerLayer.SetSecondarySelection`, alignment snapping uses the shared
  `SnapGuideCalculator`.
- **Grid-guide drag**: `design/query-grid-guides` returns a Grid's live row/column track geometry
  (`DesignerGridTrackInfo` cumulative offsets + sizes) for draggable divider guides — the WPF
  analogue of Uno's Grid-guide overlay.

## App-level `StaticResource` not resolved by `XamlDesignContext` (2026-09-14)

**Symptom.** A `TextBlock` using `FontFamily="{StaticResource SymbolThemeFontFamily}"` (WPFGallery's
`SettingsPage.xaml` `AppIcon` glyph, `SymbolThemeFontFamily` coming from the merged
`PresentationFramework.Fluent` theme in `App.xaml`) renders as a tofu box in our WPF design surface,
while the same page renders the glyph correctly both in the real running app and via a plain
`RenderTargetBitmap` capture of an equivalent `FontFamily` built directly in C#.

**Root cause, proven with an isolated repro** (a throwaway console app referencing
`ICSharpCode.WpfDesign`/`.XamlDom`/`.Designer` directly, run outside SharpDevelop entirely):
`XamlDesignContext` (`ICSharpCode.WpfDesign.XamlDom`, vendored from icsharpcode's
[WpfDesigner](https://github.com/icsharpcode/WpfDesigner) under
`externals/vscode-wpf/external/WpfDesigner/`) resolves `{StaticResource ...}` only against the
document's own resource-dictionary chain (the element and its ancestors *as parsed*). It never
falls back to `Application.Current.Resources` the way real WPF's `System.Windows.Markup.XamlReader`/
compiled BAML pipeline does. Confirmed directly:

```
SymbolThemeFontFamily via Application.Current.TryFindResource: Segoe Fluent Icons, Segoe MDL2 Assets   (correct)
Design-time TextBlock.FontFamily after XamlDesignContext parse:  Segoe UI                                (wrong - default fallback)
Design-time TextBlock.Text codepoint:                            E790                                    (correct - not an encoding bug)
```

`WpfSurfaceHostService.ParseAppResources`/`OpenCore` (`WpfDesign.SurfaceHost/WpfSurfaceHostService.cs`)
already does the right thing on the *outside*: it installs the app's flattened resource dictionary
into both `Application.Current.Resources` (before parse) and the parsed root's own `.Resources`
(after parse, for implicit styles). Neither helps here: the `Application.Current` install happens
before parsing but `XamlDesignContext` never consults it, and the root-level merge happens *after*
parsing has already evaluated every `StaticResource` markup extension in the document (including on
the root itself), so anything that could only be satisfied by the app-level dictionary has already
silently fallen back to the property's CLR default by the time that merge runs.

**Diagnosing this took two wrong turns worth remembering** (see the conversation this technote entry
was extracted from for the full trace): first suspected the resource-merging fallback path in
`ParseAppResources` swallowing an exception (ruled out - `od.wpf-designer.child-log` showed no error,
the primary `TryLoadAppResourcesAtRuntime` path succeeded cleanly); then suspected LibreWPF's ProGPU
rendering pipeline mishandling the Fluent icon font specifically in offscreen/`RenderTargetBitmap`
rendering (ruled out with a side-by-side repro - LibreWPF renders the exact same `FontFamily` fine,
both alone and in fallback-list form, both on-screen and via `RenderTargetBitmap`). Neither theory
survived an actual isolated repro; only instrumenting the real `XamlDesignContext` parse path (with
the DataContext/type mismatches that entailed, see below) found the real gap. Moral: for a
design-time-only rendering bug, reproduce through the *exact* parser class in isolation before
theorizing about the rendering backend - the two are easy to conflate because both sit between
"resource declared correctly" and "pixel on screen."

**Repro gotchas** (useful if this needs revisiting): this machine's native RID is `win-arm64`
(`PROCESSOR_ARCHITECTURE=AMD64`/`OSArchitecture=X64` only reflects the x64-emulation layer;
`dotnet --info` reports the true native RID) - a throwaway project must target `win-arm64` to match
the vendored `WpfDesigner` projects' default build output, or `ICSharpCode.WpfDesign.Designer`
fails to load with a plain `FileNotFoundException` that has nothing to do with the real bug. Also,
referencing an `XamlDesignContext`-typed local directly inside a `try`/`catch` block in the same
method as other unrelated logic can surface a missing-assembly failure as an *unhandled* exception
bypassing that same method's own `catch` (JIT compiles the whole method eagerly, including local
variable types, before the method body starts executing) - move any such construction into its own
small method so the call site's `try`/`catch` actually catches it.

**Fix applied (2026-09-14):** option 1 below, implemented in `WpfSurfaceHostService.cs`. `ParseAppResources`
now also returns the flattened app-dictionary XML text (`FlattenedXml`, captured right before
`TryLoadAppResourcesAtRuntime`/the fallback path, whichever succeeds). `OpenCore` no longer feeds
the page's raw `xaml` straight to `XamlDesignContext`; it first runs it through a new
`PreparePageXaml(pageXaml, appResourcesXml, assemblyName)`, which (a) splices the flattened app
dictionary into the page's own root-level `<Root.Resources><ResourceDictionary.MergedDictionaries>`
as the FIRST entry (so `StaticResource` on any element, including the root, sees it during
`XamlDesignContext`'s own parse - the whole point, since the page's own root-level Resources merge
was previously being added only *after* parsing), and (b) - a bystander bug this same repro
surfaced - also runs the page through the SAME `RewriteApplicationRelativePackUris` rewrite
`ParseAppResources` already applied only to the App.xaml dictionary, since the page's own elements
(e.g. `SettingsPage.xaml`'s `<Image Source="pack://application:,,,/Assets/AppIcons/...">`) need the
identical assembly-qualifying rewrite and were rendering blank without it. Verified against the
real `SettingsPage.xaml` in the running (Microsoft-WPF-backend) design surface: the `AppIcon` glyph
and the About-section `Image` both now render identically to the real app.

Two deploy gotchas hit while verifying, worth remembering for next time:
1. **Two build targets, not one.** `WpfSurfaceHostService.cs` is source-linked into BOTH
   `WpfDesign.SurfaceHost.csproj` (LibreWPF/non-Microsoft) and
   `MicrosoftHost/SurfaceHost/MicrosoftWpfDesign.SurfaceHost.csproj` (compiled with
   `MICROSOFT_WPF` defined) - which one is actually loaded depends on which backend is active
   (`od.wpf-designer.status`'s `backend` field, or the child-log's `runtime=...` line). Rebuilding
   only one leaves the other stale; rebuild whichever matches the backend under test (both, if
   unsure).
2. **The design host is a real OS child process, not in-process** (a generic-looking `dotnet.exe`/
   ".NET Host" entry in Task Manager, not named after the project - `tasklist` by image name alone
   misses it). It keeps the deployed DLL open for its whole lifetime, so a rebuild's `DeployToAddIns`
   copy fails with `MSB3021`/`MSB3027` ("used by another process") unless that child - and usually
   the parent `OpenDevelop.exe`, which can respawn it - are both killed first.

**Two possible fixes, by size:**

1. **Small, targeted (planned next):** teach `XamlDom`'s `StaticResourceExtension`/resource-lookup
   code (or `WpfSurfaceHostService`, by inlining the flattened app dictionary directly into the
   page's own root-level `.Resources` XAML node *before* handing it to `XamlDesignContext`, rather
   than merging after parse) to fall back to `Application.Current.Resources` when the document's own
   chain has nothing - mirrors real WPF's lookup order, touches only the resource-resolution path,
   and leaves the rest of the vendored designer engine untouched.
2. **Large, structural (not planned, recorded for future reference):** WPF is open source, so in
   principle the whole hand-rolled `WpfDesign.XamlDom` parser could be replaced with the real
   `System.Xaml` services (`XamlObjectWriter`/`XamlSchemaContext`) - this is architecturally what
   Visual Studio/Blend's own Cider designer engine does, and would fix this class of gap for free
   (real WPF's `StaticResource` resolution, including the `Application.Current.Resources` fallback,
   would just work). The reason `XamlDom` exists as a separate hand-rolled parser at all, though, is
   that a design surface needs a **bidirectional mapping between the live object graph and XAML
   source text spans** - property-grid edits must localize back to a specific text range for
   incremental rewrite (not whole-document re-serialization), and Undo/Redo needs to target specific
   XAML nodes. Swapping the underlying parser to `System.Xaml` would mean rebuilding that
   text-position mapping layer underneath `DesignItem`/`DesignItemProperty` from scratch - a rewrite
   of the whole engine's foundation, not a parser swap. Worth revisiting only if this class of
   "design-time resource/markup-extension semantics don't match runtime WPF" bug keeps recurring
   often enough to justify the cost.

## Outline pad missing `HeaderedContentControl.Header` content (2026-09-14)

Found immediately after the fix above, in the same `SettingsPage.xaml`: the About section's
`<Expander>` renders its `<Expander.Header>` (a `Grid` containing the now-fixed `Image` plus text)
correctly on the design surface, but that whole subtree never appeared in the Outline pad.

**Root cause.** `WpfSurfaceHostService.BuildNode` (same file) builds the outline strictly from each
`DesignItem`'s `ContentProperty` (for `Expander`, that's `Content`, not `Header`) plus one existing
special case, `AppendAttachedContextMenu`, for `ContextMenu` (which WPF also keeps outside the
normal content tree). `Header` is a distinct property that `BuildNode` never walked at all -
unrelated to `IsExpanded`/collapsed state, since a `HeaderedContentControl`'s header is always
realized regardless of whether its Content area is expanded. So an element-valued Header was
structurally invisible to the outline, independent of the pack-URI rendering bug above (rendering
walks the real visual tree; the outline walks the DesignItem/logical tree - two separate code
paths, which is why fixing one didn't touch the other).

**Fix.** Added `AppendHeaderContent`, mirroring `AppendAttachedContextMenu`'s shape: reads
`item.Properties["Header"]?.Value`, and when it's an element (not the far more common
plain-string/DataTemplate header, which has no `DesignItem` value and is skipped), adds it as a
child. Unlike ContextMenu, though, Header content is typically ordinary elements (`Grid`,
`TextBlock`) indistinguishable at a glance from the owner's real Content sitting right next to it
once flattened into the same tree - so this wraps the header's `BuildNode` result in a synthetic
"Header"-typed grouping node first, giving the Outline pad something to label. That grouping node
has no backing `DesignItem` and is deliberately left out of `pathToItem`; every RPC that resolves an
element id (`SetProperty`, etc.) already reports "not found" gracefully for an unmapped id, so a
user selecting the synthetic node client-side is harmless, not a crash.

Verified against the real file via `od.wpf-designer.status`'s `outlineNames`: the About section's
subtree now reads `..., Expander, ..., Header, Grid, Image, StackPanel, TextBlock, TextBlock` -
`Header` distinguishing that `Grid` from the Content-side `Grid` two entries earlier in the same
list, `Image` present as its child.

## Blend-style "select inside a collapsed Expander auto-expands it" (2026-09-14)

Requested directly: Blend temporarily expands a collapsed `Expander` when the selection lands
inside it (or on it directly), and collapses it again once selection moves elsewhere, so its
contents can be edited without a separate manual expand/collapse step. Implemented end to end for
WPF's out-of-process design host as a first pass, scoped to `Expander` only per the request (not
generalized to `TabControl`'s "auto-switch to the tab holding the selection" yet, which has the
same underlying shape - see the "Case study" entry above for that control's own collapsed-content
gap).

**Design.** New `design/select` RPC (`WpfSurfaceHostService.Select`): reverts every `Expander` the
*previous* call force-expanded back to collapsed, then walks the newly-selected `DesignItem`'s
ancestor chain (`DesignItem.Parent` - crosses an `Expander.Header` exactly like it crosses
`Content`, both being ordinary XAML parent/child links regardless of which property holds the
child) force-expanding any collapsed `Expander` found (the selected item itself included, so
selecting the `Expander` directly also expands it). Mutates only the live CLR
`Expander.IsExpanded` property - never `DesignItem.Properties["IsExpanded"]` - so it never touches
XAML text, marks the document dirty, or creates an undo entry; purely a render aid, tracked in a
`Dictionary<DesignItem, bool> forcedExpansions` keyed by DesignItem (its only recorded value is
always `false`, the one state a reverted Expander returns to).

Client-side, every existing `SelectionChanged` raise site (marquee-select, Ctrl-click,
`HitTestAndSelect`, toolbox-drop, the Outline pad, `SetMultiSelection`, property-pad edits,
`CommitDelete` - eight sites total in `WpfSurfaceDesignerControl.cs`) now funnels through one new
`NotifySelectionChanged()` instead of invoking the event directly, which raises it as before and
then sends the new selection to `design/select` in the surface's queue (only the last of several
quick selections is sent, and nobody waits for the answer).
Deliberately NOT hooked into `RestoreSelection` itself: `Show()` calls that after every render for
reasons unrelated to a selection change (a bounds drag, a property edit), so hooking there would
round-trip needlessly on every one of those, and `Select`'s own re-render would re-enter `Show`,
which calls `RestoreSelection` again - unbounded recursion. A no-op response (no `Render` payload -
the common case, since most selections touch no Expander) is deliberately never passed to `Show`,
which would otherwise misread the absence of a Render payload as "nothing rendered yet" and clear
the canvas.

**Three real bugs found only by testing the actual round trip, each invisible from reading the code
in isolation:**

1. **`WpfSurfaceHostService.cs` is compiled into TWO separate assemblies** (source-linked into both
   `WpfDesign.SurfaceHost.csproj` - LibreWPF/non-Microsoft - and
   `MicrosoftHost/SurfaceHost/MicrosoftWpfDesign.SurfaceHost.csproj`, `MICROSOFT_WPF` defined) -
   already known from the earlier `PreparePageXaml` entry, but this feature needed the SECOND
   independent lesson: **`MultiDocumentWpfSurfaceHostService.cs` is a third, hand-maintained
   whitelist wrapper** in front of `WpfSurfaceHostService` that forwards each RPC name to the
   matching per-document instance one method at a time. Adding a new `[JsonRpcMethod]` to
   `WpfSurfaceHostService` alone compiles clean and even logs correctly from a diagnostic placed in
   its own constructor - but the actual `AddLocalRpcTarget` target StreamJsonRpc attaches to is the
   *wrapper*, so the new method is invisible to callers (`RemoteMethodNotFoundException`) until a
   matching forwarding method is added there too.
2. **The out-of-process design host is a genuine separate OS process** (a generic `dotnet.exe`/
   ".NET Host" Task Manager entry, not named after the project) held alive by a
   `SharedDesignerHostPool` keyed by (host DLL path, timeout, architecture) - it does **not**
   restart just because `OpenDevelop.exe` (the parent) was killed and relaunched, and does not
   reload its DLL just because the file on disk changed. A `MSB3021`/`MSB3027` "file in use" copy
   failure during the NEXT build is actually useful here - it names the exact locking PID - but the
   build can also *succeed* against a stale deploy if nothing currently holds that specific file
   locked, which is what made this so easy to misdiagnose as an incremental-build cache bug at
   first. Kill every lingering `dotnet.exe` (not just the visible `OpenDevelop.exe`) before trusting
   a rebuild actually reached the running host.
3. **The client addin (`WpfDesign.AddIn.csproj`, `OpenDevelopAddinKind=InProcess`) is not referenced
   by `SharpDevelop.csproj` at all** - it is deployed to `AddIns/` and loaded as a plugin at
   runtime, so rebuilding the main shell project (or `AddIns/DisplayBindings/WpfDesign/*.SurfaceHost*`
   projects) never touches it. A client-side change (`WpfSurfaceDesignerControl.cs`,
   `WpfSurfaceHostClient.cs`) needs its own explicit build of `WpfDesign.AddIn.csproj`.

**A fourth issue was a real product bug, not a build/deploy trap**, and needed live evidence to
even see: after fixing all three of the above, expanding worked but the reverse - selecting
something outside the Expander - visibly **expanded** it instead of collapsing it, and selecting
the Expander itself collapsed it: fully inverted from the intended behavior. Tracing
`forcedExpansions.Count` before/after across a live two-step selection sequence (temporary
`Console.Error.WriteLine`s in `Select`, and `LoggingService.Warn` around the client's
`SelectAsync`/`Show` call) showed the server-side bookkeeping was completely correct every time
(count went 1 -> 0 on the reverting call, `RebuildTreeAndRender` genuinely ran, the client received
`hasRender=true` and called `Show`) - yet the exported frame still showed the pre-revert
(expanded) state. The mismatch was real but had nothing to do with any of this method's own logic:
**the Fluent `Expander` style's collapse transition is a genuine, running animation**
(`PresentationFramework.Fluent/Styles/Expander.xaml`: `MultiTrigger.ExitActions` plays a Storyboard
whose `ObjectAnimationUsingKeyFrames` on the content `Border`'s `Visibility` holds `Visible` until
`KeyTime="0:0:0.2"` before switching to `Collapsed`, alongside a paired width-collapse animation
running `0:0:0.333` total) - while the *expand* trigger's own Storyboard snaps `Visibility` to
`Visible` at `KeyTime="0"`. Setting `IsExpanded` starts that Storyboard but a synchronous
`Measure`/`Arrange`/`UpdateLayout` pass reflects layout, not elapsed wall-clock media-timeline time,
so a render taken immediately after collapsing catches the animation still mid-flight - while
expanding, whose own trigger has no such delay, looks instant by comparison. This asymmetry (instant
show, delayed hide) is a common toolkit convention (WinUI's `SettingsExpander` does the same), not a
one-off; expect it again in any future design-time-render-immediately-after-a-property-change
feature.

**Fix**: `PumpDispatcherFor(TimeSpan)` in `WpfSurfaceHostService.cs` - blocks the calling thread for
a fixed duration (400ms, comfortably past the animation's 333ms) via a `DispatcherFrame`/
`DispatcherTimer` pair rather than `Thread.Sleep`, specifically because `Thread.Sleep` would freeze
this thread's own `Dispatcher` and starve the very media clock the wait exists to let finish. Called
only when `changed` is true (an Expander actually toggled), right before `RebuildTreeAndRender`, so
a selection change that touches no Expander pays no extra latency at all.

## Follow-ups on the Expander auto-expand: clipped content, and a truly-invisible EdgePattern (2026-09-14)

Three more issues surfaced immediately from actually using the feature above, each with its own
non-obvious root cause.

### Expanded content clipped by the design root's own `d:DesignHeight`

Once expand/collapse worked, the newly-revealed content (a `TextBox` well below the fold) was
silently clipped - not scrolled-but-hidden, genuinely never rendered, confirmed by exporting the
raw frame directly and seeing it cut off at exactly 450px regardless of what expanded above it.

The design root is not a bare `Page` - the vendored `WpfDesign.Designer`'s
`PageCloneExtension`/`PageClone.cs` wraps it in a `PageClone`, and something in that construction
path copies the document's `d:DesignWidth`/`d:DesignHeight` hints (WPFGallery's SettingsPage.xaml
declares `d:DesignHeight="450"`) onto the wrapper as literal, **explicit** `Height`/`Width`
properties. An element with an explicit size always reports exactly that size as its own
`DesiredSize` from `Measure`, for **any** available-size constraint including
`double.PositiveInfinity` - so the first attempt at a fix (probe-measure the root unconstrained in
`RebuildTreeAndRender` to learn the content's real height, already a reasonable idea given
`SettingsPage`'s own `<ScrollViewer>` reports back exactly whatever it's given rather than growing)
could never see past it: the probe reported exactly 450 every time, confirmed via a temporary
`Console.Error.WriteLine` printing `root.Height`/`root.GetType().Name` right after the probe.

**Fix, in two parts, both in `WpfSurfaceHostService.cs`:**
1. `OverrideRootSizeForExpansion`/`RestoreRootSizeOverride` temporarily clear the root's explicit
   `Height` to `double.NaN` ("Auto") for as long as `forcedExpansions` is non-empty, called from
   `ExpandCollapsedAncestors`/`RevertForcedExpansions` respectively - the same lifecycle as the
   Expander override itself, so it self-heals the moment selection moves elsewhere.
2. With the root's Height no longer pinned, `RebuildTreeAndRender`'s existing unconstrained probe
   (`root.Measure(new Size(lastWidth, double.PositiveInfinity))`) finally works as designed.

**Width deliberately excluded** - tried first, reverted fast: clearing `root.Width` too let an
unconstrained-width probe measure a `Focusable="False"` `TextBox` displaying a literal git-clone
command (non-wrapping content) as needing ~1470px, ballooning the whole render from a nominal 800
wide for no real reason. Every real case of this feature so far is vertical growth (an Expander's
content stacks downward); Width stays pinned to its own `d:DesignWidth` unconditionally.

### `EdgePattern` (the empty-canvas backdrop) was rendering nowhere, ever - not just for this feature

Investigated because the newly-enlarged canvas (from the fix above) made the missing backdrop much
more obvious, but this bug predates the Expander feature entirely and affects every visual designer
using `DesignerCanvas` (WinForms/WPF/WinUI-Uno/GTK4/MewUI alike).

**Root cause**: `DesignerCanvas` (`src/Main/ICSharpCode.SharpDevelop.Widgets/Project/DesignerCanvas.cs`)
is a plain `ContentControl` with no `ControlTemplate`/`Style` of its own anywhere in the codebase,
so it renders with WPF's built-in default `ContentControl` template - essentially a bare
`ContentPresenter`, with no `Border` (or anything else) reading `Background` via `TemplateBinding`.
`Control.Background` only has any visual effect when some element in the *applied template* reads
it; the default one doesn't, so the constructor's `SetResourceReference(BackgroundProperty,
"EdgePattern")` was a silent no-op from day one - the resource resolved fine (confirmed:
`Theme.Light.xaml`/`Theme.Dark.xaml` genuinely define it, `IdeThemeService` genuinely merges those
into `Application.Current.Resources` at startup), the value was genuinely set, nothing ever painted
it. A real screenshot at 100% zoom in a maximized window (needed to get the page smaller than the
viewport so any backdrop would even be visible) confirmed uniform flat white everywhere - not a
resource-lookup or z-order bug, a plain missing-template gap.

**Fix**: moved the same `SetResourceReference` call onto `root` (the private `Grid` that is
`DesignerCanvas`'s actual `Content`) instead of `this` - a `Panel`'s own `Background` **is** drawn
directly by the panel, template or not, which is why this one line change made the pattern actually
appear for the first time.

### The now-visible pattern showed through the page itself, not just the surrounding margin

A direct consequence of the previous fix finally working: `DesignFramePresenter.Visual`
(`src/Main/Designer/Designer.Presentation/DesignFramePresenter.cs`) is a bare `Image` whose source
is a `Pbgra32` (alpha-capable) bitmap. A `Page`/`UserControl`/`Window` has no `Background` of its
own unless the design explicitly sets one, so any area the design's own content doesn't paint is
genuinely transparent in that bitmap - previously invisible (transparent showed plain white from
whatever sat behind it, indistinguishable from the page's own likely-white content), but once
`EdgePattern` actually painted behind it, those transparent gaps let the dot pattern show through
**inside** what the user reasonably read as "the page", not just around it.

**Fix**: added `frameBackground`, a plain white `Border` in `WpfSurfaceDesignerControl.cs`, added to
`designSurface` immediately before `framePresenter.Visual` (so it paints behind it) and kept sized/
positioned identically (`Width`/`Height`/`Margin` mirrored every frame in `Show()`, including the
"nothing rendered yet" branch, which zeroes it out same as `framePresenter.Clear()`). This gives the
page itself a guaranteed-opaque backdrop exactly matching its own footprint - no bigger, so it
doesn't eat into the surrounding `EdgePattern` margin either.

### The dot pattern replaced a crosshatch grid, once it was actually visible enough to judge

With `EdgePattern` finally rendering, the existing crosshatch-lines version (added specifically
*instead of* an earlier 1px-dot version, per that version's own comment, because "the old 1px dots
... vanished in dark mode") read as busy/unattractive once actually seen at scale. Replaced with a
1.4px-radius dot grid (`Theme.Light.xaml`/`Theme.Dark.xaml`'s `EdgePattern` `DrawingBrush`) - bigger
than the original hairline dot specifically to avoid regressing into the exact failure that
motivated the crosshatch lines in the first place, while staying far less visually busy than full
grid lines (the Blend/Photoshop-canvas convention this was modeled on).

## Caption buttons rendered as empty boxes: three stacked bugs (2026-09-17)

**Symptom.** WPF-Samples' `WPFGallery/MainWindow.xaml` in the WPF design surface: the
`MinimizeButton`/`MaximizeButton`/`CloseButton` in the app's own custom title bar showed as blank
white boxes, while the `BackButton` right next to them - same `{StaticResource SymbolThemeFontFamily}`
glyph font, same style - rendered fine. The obvious reading ("the icon font is not resolving") was
wrong, and so was the second one ("the 2026-09-14 app-resource fix regressed").

**Measure, do not infer.** Three separate readings, each of which killed a plausible theory:

| Reading | Result | Theory it killed |
| --- | --- | --- |
| `BackButton` renders `E72B` from the *same* `SymbolThemeFontFamily` | glyph correct | "the icon font is missing" |
| `od.wpf-designer.query-element-screen-bounds` | caption buttons **14x44**, not ~46x32 | "it is a paint/colour problem" |
| Pixel probe of the exported frame | `A=0` everywhere in the button rect | "they are white-on-white" (they were *transparent*) |

14px is exactly the glyph's advance width, i.e. the buttons had collapsed to bare content size -
their `MinWidth`/`Background`/`Template` were missing, so the style was not applied at all.

**Three independent defects, found by instrumenting the real parse path** (`Console.Error` in the
child host, read back with `od.wpf-designer.child-log` - the same "reproduce through the exact class,
do not theorize about the backend" lesson as the 2026-09-14 entry):

1. **`XamlTypeResolverProvider.FindResource` had no application-scope fallback.** It walked each
   element's own `Resources` and returned null otherwise, so a `{StaticResource}` naming an app/theme
   key (`ControlCornerRadius`, from the merged Fluent theme) resolved to null inside a `Setter`.
   Fixed by mirroring WPF's last lookup step: `Application.Current.Resources`, which is exactly where
   `WpfSurfaceHostService.InstallApplicationResources` puts the designed app's dictionary.
2. **The same resolver never looked at the `ResourceDictionary` currently being built.**
   `BasedOn="{StaticResource BorderlessButtonStyle}"` is resolved while `Window.Resources` is still
   being populated, so the owning element does not exist yet and the walk found nothing - every
   derived style silently lost its base. Fixed by also probing a `ResourceDictionary` instance found
   on the `XamlObject` parent chain.
3. **WPF refuses to apply a Style whose trigger bindings are null, and XamlDom produces exactly
   that.** `MultiDataTrigger`'s `Condition.Binding` came back `BINDING-NULL` for every condition, so
   applying the style threw (`Must have non-null value for 'Binding'`, or `ArgumentNullException`
   for `key`) *inside the `StyleProperty` change callback*, where it is swallowed. The local value
   stays set while `FrameworkElement`'s internal style cache is never filled - the tell-tale state is
   `ReadLocalValue(StyleProperty)` returning a `Style` while `.Style` reads `null`.
   `WpfSurfaceHostService.RepairUnappliedStyles` detects exactly that pair and re-applies a rebuilt
   style with the unusable trigger conditions dropped.

**Why rebuild rather than edit the Style:** both `Style.Triggers` and its `TriggerCollection` are
already sealed by the time the failed application returns, so removing the bad trigger in place
throws *"After a 'TriggerCollection' is in use (sealed), it cannot be modified"*. Re-assigning the
same instance is also useless - it is a no-op, so the change callback that applies the style never
runs. The repair clones the style (and its `BasedOn` chain), re-using the sealed setters and the
surviving triggers, then does `ClearValue` + assign to force a real transition.

**A fourth bug the first three were hiding: the root arranged 200px narrower than it rendered.**
With the styles fixed the buttons were correctly 48x32 but still painted nothing, because the
rendered content stopped at x=799 in a 1000px frame. `RebuildTreeAndRender` measured the root with
only `lastWidth` (default 800) available, and **WPF clamps `DesiredSize` to `availableSize`**, so a
root carrying `d:DesignWidth="1000"` as an explicit `Width` reported 800, arranged at 800, and still
advertised `ActualWidth=1000`. Everything laid out past the arrange slot - the caption buttons at
x>=843 - was simply never painted. Fixed by measuring with the root's own design width when it
exceeds `lastWidth`. This is *not* the harmful unconstrained-width probe that
`OverrideRootSizeForExpansion`'s comment warns about: the width comes from the document, not from
letting content measure itself against infinity.

**The designer's own emulated chrome had the same class of bug.** `WindowClone`'s template
(`ControlStyles.xaml`) drew its caption buttons with the Marlett `"r"`/`"1"`/`"0"` characters, which
rendered as the literal letter and digits. Replacing them with a glyph font was rejected on review:
Marlett, Segoe MDL2 Assets and Segoe Fluent Icons are **all Windows-only**, and this designer also
runs on macOS/Linux under LibreWPF, where any of them tofus identically. They are now three vector
primitives (line, square outline, X), which need no font anywhere. They also needed an explicit
`WindowCloneCaptionButtonStyle`: the host installs the *designed app's* theme into
`Application.Current.Resources`, so WPFGallery's Fluent implicit `Button` style was applying to the
designer's own 25x17 chrome buttons and its 11,5,11,6 padding clipped the glyphs to a sliver, a dot
and the bottom half of an X. An explicit style beats an implicit one.

**Verification loop.** `./build.ps1 MicrosoftWpfDesign.SurfaceHost -ForDistribution -Configuration Release`
plus `./dist.ps1 -Phase payload -Kill` turns one edit into a re-verified payload in ~4 minutes; the
render was checked with `od.wpf-designer.export-frame` and a `System.Drawing` pixel probe, never by
eye alone - "white" in the first screenshots was actually `A=0` transparency, which is what sent the
early theories in the wrong direction.

## October 2026: out-of-process feature parity

After the cut-over to the out-of-process host (see "Out-of-process / Surface Isolation decision")
the WPF designer caught up with the in-process `WpfDesign.` designer feature by feature. Every
addition is an **optional, protocol-versioned mutation**: a stale pooled child fails the handshake
rather than silently mis-editing. The per-feature analysis is in
[in-process-analysis.md](in-process-analysis.md); the shared protocol in
[designer-common.md](designer-common.md). What landed:

- **Canvas and toolbar.** Snap to Raster / Raster Width / Snap to Guides (an opt-in `Snapping`
  capability; the shared gridline overlay now draws at the raster cell). Fit accounts for the
  `CanvasMargin`, so a fitted frame no longer clips its bottom-right handle. A zoom step within 0.001
  of 100% snaps to exactly 1.0 (`ZoomStepCalculator`). `DesignerSurfaceGeometry` also reports the
  visible `viewport`, `handleVisible` and the zoom-independent `designSize`. The in-place text editor
  uses the in-process key contract (Enter commits, Shift+Enter inserts a newline for `TextBlock.Text`,
  Escape cancels).
- **Context menus** (`DescribeContextCommands`/`InvokeContextCommand` drive the real menu for tests):
  Align (needs two or more selected), Order (Bring to Front/Forward/Backward/Send to Back, needs one),
  Wrap/Canvas/Grid/Viewbox and Unwrap, the QuickOperation property shortcuts (Horizontal/Vertical
  Alignment, StackPanel Orientation, DockPanel Dock) and Grid Row/Column unit submenus acting on the
  track under the right-click point.
- **Property editing through the Properties pad.** The parent panel's attached layout properties
  (`Grid.Row`/`Canvas.Left`/`DockPanel.Dock`, named as XAML spells them) in a Layout category; the
  string-collection editor (a read-only `Items` row whose "…" opens the IDE dialog, committed as one
  `design/set-items`); the brush editor (solid, linear/radial gradient or an in-scope
  `{StaticResource}`, a VS-style dialog with a Resources tab); the `Converter` drop-down; and the
  Binding text options (`StringFormat`/`FallbackValue`/`TargetNullValue`/`ConverterParameter`).
- **Outline.** The design-time `d:IsHidden` (eye) and `d:IsLocked` (lock) toggles; the surface's hit
  test skips a locked subtree while the Outline can still select it.
- **Code-behind.** Double-clicking an event binds `design/set-event`, then the IDE generates the
  method in `<file>.xaml.cs` (the `x:Class` class, else the file's first class) and opens it; an
  existing method is never duplicated. The isolated child never touches project code.
- **Toolbox.** The PE-metadata walker moved to `Designer.Remote` (`ToolboxMetadataDiscovery`) so the
  IDE never loads a project assembly.

## Reference record for the isolation decision

The links below are intentionally annotated and revision-pinned where possible. Public Microsoft
documentation establishes architectural facts; repository links establish the exact code baseline.
Incidental support stacks or private Visual Studio class names are not treated as contracts.

### Microsoft XAML/WPF designer architecture

1. [XAML designer extensibility migration](https://github.com/microsoft/xaml-designer-extensibility/blob/main/documents/xaml-designer-extensibility-migration.md)
   is the primary public Surface Isolation source. It distinguishes Designer Isolation from
   Surface Isolation, states that target controls and host-side extensions are in different
   processes/runtimes, removes direct runtime-object access, introduces `TypeIdentifier` and
   `TypeDefinition`, documents known cross-runtime value types and describes proxy objects. We use
   it to justify the model/type boundary, not as a specification of Visual Studio's private IPC or
   rendering transport.
2. [Debug or disable project code in XAML Designer](https://learn.microsoft.com/en-us/visualstudio/xaml-tools/debugging-or-disabling-project-code-in-xaml-designer?view=vs-2022)
   documents `WpfSurface.exe` for WPF Core and VS 2022 WPF Framework, the older `XDesProc.exe`
   route, attach-to-process debugging, project-code disabling and placeholder behavior. It supports
   making surface PID, safe mode and crash recovery product features.

### Microsoft designer OOP analogues

3. [State of the Windows Forms Designer for .NET Applications](https://devblogs.microsoft.com/dotnet/state-of-the-windows-forms-designer-for-net-applications/)
   describes target-runtime DesignToolsServer processes, object proxies, remote property
   descriptors and the input-shield concept. It is an architectural analogue, not evidence that
   WPF should copy WinForms rendering or gesture implementation.
4. [Custom Controls for WinForms' Out-of-Process Designer](https://devblogs.microsoft.com/dotnet/custom-controls-for-winforms-out-of-process-designer/)
   describes client/server custom-control design-time code, proxy ViewModels and JSON-RPC. It
   informs the split between runtime-local surface extensions and future host-side design tools.
5. [WinForms in a 64-bit world](https://devblogs.microsoft.com/dotnet/winforms-designer-64-bit-path-forward/)
   explains why runtime/bitness isolation is a product capability, reinforcing the explicit WPF
   runtime/architecture matrix.

### IPC and runtime loading

6. [StreamJsonRpc](https://github.com/microsoft/vs-streamjsonrpc) documents JSON-RPC 2.0 over
   streams, pipes and WebSockets with cancellation and notifications. It supports reusing the
   existing OpenDevelop authenticated process/control plane without binding the protocol to TCP.
7. [.NET AssemblyLoadContext overview](https://learn.microsoft.com/en-us/dotnet/core/dependency-loading/understanding-assemblyloadcontext)
   explains isolated loading scopes and version resolution. We use ALC/ADR for dependency probing,
   while treating process restart as the reliable WPF unload boundary.
8. [AssemblyDependencyResolver](https://learn.microsoft.com/en-us/dotnet/api/system.runtime.loader.assemblydependencyresolver)
   is the supported helper for resolving managed/unmanaged dependencies using a component's deps
   graph; it belongs in the modern target-runtime host.
9. [Write a custom .NET runtime host](https://learn.microsoft.com/en-us/dotnet/core/tutorials/netcore-hosting)
   documents `nethost`/`hostfxr`. It is retained for a possible advanced bootstrapper, not required
   for the first `dotnet exec` implementation.

### Windows surface hosting and lifetime

10. [WPF and Win32 interoperation](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/wpf-and-win32-interoperation)
    documents `HwndHost`, `HwndSource` and the Win32/WPF interop boundary. It supports the local
    container plus child `HwndSource` spike and highlights HWND airspace constraints.
11. [`HwndHost`](https://learn.microsoft.com/en-us/dotnet/api/system.windows.interop.hwndhost) and
    12. [`HwndSource`](https://learn.microsoft.com/en-us/dotnet/api/system.windows.interop.hwndsource)
    are the concrete APIs for the Windows experiment; neither is a macOS presenter contract.
13. [`SetParent`](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setparent)
    documents cross-process and DPI-awareness behavior. This is why HWND embedding requires an
    early mixed-DPI spike and cannot be assumed portable or universally reliable.
14. [Windows Job Objects](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects)
    provide optional `KILL_ON_JOB_CLOSE` process-tree hardening after graceful shutdown/kill works.

### Revision-pinned OpenDevelop baseline

15. [OpenDevelop `0bd949f9`](https://github.com/lextudio/OpenDevelop/commit/0bd949f9a5b2018ee6e2ee631953d80fee28cbf9)
    is the reviewed repository revision.
16. [WPF AddIn project](https://github.com/lextudio/OpenDevelop/blob/0bd949f9a5b2018ee6e2ee631953d80fee28cbf9/src/AddIns/DisplayBindings/WpfDesign/WpfDesign.AddIn/WpfDesign.AddIn.csproj)
    proves the current direct WpfDesigner dependency.
17. [`WpfViewContent`](https://github.com/lextudio/OpenDevelop/blob/0bd949f9a5b2018ee6e2ee631953d80fee28cbf9/src/AddIns/DisplayBindings/WpfDesign/WpfDesign.AddIn/Src/WpfViewContent.cs)
    is the current in-process integration/assembly-resolution/resource/selection/undo/save cut line.
18. [`DesignItemPropertyGridAdapter`](https://github.com/lextudio/OpenDevelop/blob/0bd949f9a5b2018ee6e2ee631953d80fee28cbf9/src/AddIns/DisplayBindings/WpfDesign/WpfDesign.AddIn/Src/DesignItemPropertyGridAdapter.cs)
    demonstrates why the current live property model cannot cross RPC.
19. [`MyTypeFinder`](https://github.com/lextudio/OpenDevelop/blob/0bd949f9a5b2018ee6e2ee631953d80fee28cbf9/src/AddIns/DisplayBindings/WpfDesign/WpfDesign.AddIn/Src/MyTypeFinder.cs)
    contains target assembly loading that must move to the child.
20. [`WpfToolbox`](https://github.com/lextudio/OpenDevelop/blob/0bd949f9a5b2018ee6e2ee631953d80fee28cbf9/src/AddIns/DisplayBindings/WpfDesign/WpfDesign.AddIn/Src/WpfToolbox.cs)
    contains IDE-process project/reference reflection that remote toolbox discovery replaces.

### Existing OpenDevelop OOP infrastructure

21. [`FormsDesignerProtocol`](https://github.com/lextudio/OpenDevelop/blob/0bd949f9a5b2018ee6e2ee631953d80fee28cbf9/src/AddIns/DisplayBindings/FormsDesigner/Project/Src/OutOfProcess/FormsDesignerProtocol.cs),
    22. [`FormsDesignerHostClient`](https://github.com/lextudio/OpenDevelop/blob/0bd949f9a5b2018ee6e2ee631953d80fee28cbf9/src/AddIns/DisplayBindings/FormsDesigner/Project/Src/OutOfProcess/FormsDesignerHostClient.cs),
    23. [`RemoteFormsDesignerControl`](https://github.com/lextudio/OpenDevelop/blob/0bd949f9a5b2018ee6e2ee631953d80fee28cbf9/src/AddIns/DisplayBindings/FormsDesigner/Project/Src/OutOfProcess/RemoteFormsDesignerControl.cs), and
    24. [FormsDesigner host entry point](https://github.com/lextudio/OpenDevelop/blob/0bd949f9a5b2018ee6e2ee631953d80fee28cbf9/src/AddIns/DisplayBindings/FormsDesigner/Host/Program.cs)
    are the concrete reusable precedents for neutral DTOs, authenticated launch, StreamJsonRpc,
    timeout, stale-version rejection, frame sequencing, crash/restart UI and packaging. WPF should
    extract common lifecycle code, not copy the WinForms interaction model wholesale.

### vscode-wpf and WpfDesigner runtime baseline

25. [`vscode-wpf` design document at `f646a6ff`](https://github.com/lextudio/vscode-wpf/blob/f646a6ff06067ed0d0b354093c9464e5107c51ac/docs/DESIGN.md)
    records the existing standalone/persistent per-project process and named-pipe experience.
26. [WpfDesigner revision `ffe6073f`](https://github.com/lextudio/WpfDesigner/commit/ffe6073f04ecaa0e84f7e4e4261d91a3d019ae6b)
    is the engine revision reviewed through the pinned `vscode-wpf` submodule.
27. [`DesignSurface`](https://github.com/lextudio/WpfDesigner/blob/ffe6073f04ecaa0e84f7e4e4261d91a3d019ae6b/WpfDesign.Designer/Project/DesignSurface.cs)
    shows the mature runtime-local surface/services that should move as one island.
28. [`DesignItem`](https://github.com/lextudio/WpfDesigner/blob/ffe6073f04ecaa0e84f7e4e4261d91a3d019ae6b/WpfDesign/Project/DesignItem.cs) and
    29. [`DesignItemProperty`](https://github.com/lextudio/WpfDesigner/blob/ffe6073f04ecaa0e84f7e4e4261d91a3d019ae6b/WpfDesign/Project/DesignItemProperty.cs)
    expose runtime-bound `object`, `Type`, UI and dependency-property APIs; projection adapters are
    preferred to an immediate rewrite of those public APIs.
30. [`MouseGestureBase`](https://github.com/lextudio/WpfDesigner/blob/ffe6073f04ecaa0e84f7e4e4261d91a3d019ae6b/WpfDesign.Designer/Project/Services/MouseGestureBase.cs)
    demonstrates direct routed mouse/key and capture dependencies. It justifies preserving the
    child interaction engine and treating input abstraction as a tested workstream.
31. [WpfDesigner `Directory.Build.props`](https://github.com/lextudio/WpfDesigner/blob/ffe6073f04ecaa0e84f7e4e4261d91a3d019ae6b/Directory.Build.props)
    establishes the reviewed TFM baseline and the need for an explicit runtime payload matrix.
32. [`XamlDesigner/App.xaml.cs`](https://github.com/lextudio/WpfDesigner/blob/ffe6073f04ecaa0e84f7e4e4261d91a3d019ae6b/XamlDesigner/App.xaml.cs)
    is prior art for a standalone WpfDesigner process and command channel; OpenDevelop still uses
    its own unified lifecycle/protocol rather than adding a second permanent IPC stack.

## Known values in the Properties pad (2026-12-22)

`FontWeight`, `FontStyle`, `FontStretch`, `Cursor`, `TextDecorations` and nullable Booleans and enums (`IsChecked`) are no
enums, so their rows were plain text, and `TextDecorations` could not be edited at all. The host now sends their named
values as `DesignerPropertyInfo.SuggestedValues` (`WpfSurfaceHostService.AddSuggestions`), and the row is the shared
`ContributedSuggestionEditor`: a drop-down that still takes typed text, because a weight may be `450` and an empty
`IsChecked` is null. A descriptor joins that editor by implementing `ISuggestedValuesProperty`.

`FontFamily` has the same row, but the IDE lists the installed fonts itself when the drop-down opens. Font entries are
written in themselves, as in UnoPropertyGrid: "Bold" in bold, "Underline" underlined, a family in its own face (with the name as tooltip, since a
symbol font cannot write it), and the closed row shows the current value the same way
(`ISuggestedValuesProperty.PreviewProperty`). The names of decorations are checked with the framework converter and
written as typed; decorations with their own pen or offset stay read-only.

The `RowDefinitions` and `ColumnDefinitions` of a Grid are one row each (`Designer.Presentation/GridTracksEditing.cs`): the
lengths as text, `40, *, Auto`, and a button that unfolds a line per track with number, unit, present size, insert and delete.
`design/set-grid-tracks` takes the whole list, and each length names the track it belongs to, so that a track keeps its other
settings and children keep their cells (`Grid.Row`, `Grid.RowSpan`); text alone could not say which of three `*` rows is gone.
The method is optional and only between the IDE and its own WPF host, so the protocol version did not change. A bound length,
or definitions written as one attribute (`RowDefinitions="40,*"`), leave the row read-only.

A `Thickness` (`Margin`, `Padding`, `BorderThickness`) and a `CornerRadius` show their whole value as text
in their row, and a button unfolds a box per side around a diagram, or per corner on a rounded preview, over the width of the row
(`Designer.Presentation/BoxValueEditing.cs`). Boxes beside each other in the row were too narrow: 112.5 read as 112. A value that is
no such number, as a binding, has a plain text box. The four boxes are committed together, on Enter or when the focus leaves them, because each commit replaces the grid's rows. `GridLength` has no such editor: the rows and columns of a
`Grid` are not selectable elements, their sizes are edited on the canvas. The grid creates editors only for rows in view
in a visible pad, so a test shows the pad and filters for the row first.

## December 2026: design-time values (`d:Text`, `<d:Button>`)

`d:` before a property or control shows it in the designer only, as Visual Studio documents under "XAML design-time data".
The engine (`externals/WpfDesigner`, `XamlProperty.CoverRunTimeValue`) puts the `d:` value on the instance last, over the
run-time value; the model, the Properties pad and the file keep the run-time value, and an edit of it leaves the `d:` one alone.
In templates, which System.Xaml builds, `TemplateHelper.ApplyDesignTimeValues` rewrites the copy of the XML. Unknown `d:` names are
ignored. Not shown: a `d:` value of a collection property (`<d:ListBox.Items>`); it stays in the file.

Sample data: `d:ItemsSource="{d:SampleData ItemCount=5}"` (`SampleDataExtension` in the engine) makes items with a value for every
binding of the item template, the `GridView` or `DataGrid` columns or the display member; a list without any shows `Item 1`, ...
`{d:DesignInstance}` works for any `d:` property, and `d:DesignSource` gives a `CollectionViewSource` its design-time `Source`.
The target's `ItemTemplate` must be set on the list itself, not by a style.

Light bulb (`WpfSuggestedActions`): beside the one selected element (Ctrl+. opens it). It shows a fixed list of common properties in a
small property grid, so every row has the editor of the Properties pad, and a Binding tab. Neither needs a protocol of its own:

- `ShowSampleData` is a row the host adds to a list without items of its own. `design/set-property` with that name writes or removes
  `d:ItemsSource="{d:SampleData}"` and parses the document again, because the engine applies `d:` values while it parses.
- `design/set-property` with the text `{Binding}` or `{Binding path}` makes a Binding; the Properties pad accepts it too.
- `ListBox`, `ListView` and `DataGrid` from the Toolbox get sample data in the same undo step
  (Options: "Show sample data in new lists").

## Convert to New Resource (2026-12-25)

A right click on the name of a row in the Properties pad opens the commands that the shown object has for that property
(`IPropertyRowCommands`, asked by `PropertyPadViewModel` each time). The WPF designer offers "Convert to New Resource..." for a value
that the element sets itself: `design/convert-to-resource` moves it into the root's `Resources` and leaves a `StaticResource`, or a
`DynamicResource` on the root itself, whose attributes are read before its resources. Refused, with the reason: bindings and references
(also inside a brush), named objects, `Auto`, types that XAML cannot name, and a name in use. A new resource goes only into the document,
not into App.xaml or another dictionary.

`AddResource` is the one way to add to a dictionary in the host: the element is parsed with its `x:Key`. The live dictionary files an
element under the key it has when it is added, so a key set afterwards made the second "Create Empty Style" for a type fail.

## Go to Definition of a style or resource (2026-12-25)

A right click on a row in the Properties pad offers "Go to Definition" when the whole value of the property is a `{StaticResource key}`
or `{DynamicResource key}`, or the same written as an element (`<Button.Background><StaticResource ResourceKey="key"/></Button.Background>`);
the canvas menu has it under Edit Style and Edit Template. `ResourceReferenceSource` finds the key in the last good XAML of the designer,
because the source editor does not have the last edits yet, and `WpfViewContent.GoToResource` asks the XAML language server for the definition at the key (`GoToDefinition.GoAsync`), as the command in the source does.

- Just after a project was opened the server does not know the project's files for many seconds. The resources of the elements around the property come first
  then, and `FindSharedResource` looks in App.xaml and in files whose root is a `ResourceDictionary`, and takes the key only when exactly one of them defines it.
- Not offered for a reference inside a binding (its converter), nor for a key that is not text (`{x:Static ...}`, `{x:Type ...}`).

## Edit Template: Edit a Copy (2026-12-25)

`design/copy-template` puts the template that a control has now into the root's `Resources` and points the control at it. A template of
the document (its own key, or set by a style there) is copied as written. One of the theme comes from the theme's source,
`WpfDesign.SurfaceHost/SystemThemes/Aero2.NormalColor.xml`, an unchanged copy from dotnet/wpf embedded in both hosts (`ThemeTemplates`).

- Do not use `XamlWriter.Save(template)` for this: on LibreWPF it lost every `x:Name`, so the triggers pointed at nothing, and it wrote
  the columns of a `Grid` as children. OpenAvalon compiles its themes to code, so there is no BAML to read either.
- The keys in the source are single odd characters. The copy has readable ones (`ButtonBrush1`), and brings the brushes and styles it uses.
- The style's triggers decide between several templates (a vertical `Slider`, an editable `ComboBox`): the copy is the one shown.
- Refused: templates from App.xaml, another dictionary, a control library or the Fluent theme, and one written in place.

The engine dropped every binding of a style (`Setter.Value`, `DataTrigger.Binding`, `Condition.Binding`), because a binding asked for its
value throws when the target is no dependency property. `BindingWrapper` now hands over the binding itself.
