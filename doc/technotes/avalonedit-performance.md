# Editor memory and performance (AvalonEdit in OpenDevelop)

Status: research findings and the baseline for the optimisation work, 2026-12-18. The numbers in
"Baseline" are the ones to beat; "Results so far" lists what has been changed since, and
"Allocation while typing with the solution open: results" the allocation work of 2026-12-19.

This note records what an open text editor costs in OpenDevelop, where the time goes on large
files, what is kept alive after a tab is closed, and a ranked list of improvements. Each
improvement names the repository it belongs to:

- **AvalonEdit**: the editor fork, `../AvalonEdit` (`ICSharpCode.AvalonEdit.LibreWPF`, pinned at 6.3.1.129).
- **OpenDevelop**: this repository (mostly `src/AddIns/DisplayBindings/AvalonEdit.AddIn`).
- **LibreWPF / ProGPU**: `../openavalon`. Three of the largest costs are there, not in the editor.

## Summary

1. A small C# file (39 KB) costs 4.5-6 MB of managed heap per open tab. The text and AvalonEdit's
   own structures are about 0.3 MB of that. 2.5-3.5 MB is private copies of the editor font file.
2. Font copies are also the main leak: about 1.2 MB stays for every editor that was opened, and
   more copies appear while one editor is used.
3. On a 1 MB C# file a keystroke blocks the UI thread for 0.1-1.2 s. 77% of the line-building time
   is the semantic-token colorizer, which scans every token of the document for every visual line.
4. Diagnostics handling is quadratic. A 10 MB C# file with 78,000 diagnostics blocked the UI thread
   for up to 141 s at a time and added 1.1 GB of heap.
5. Two inputs end the process: a line longer than 1,048,576 characters, and (in the test instance)
   any visible line that holds six or more tab characters.
6. Plain text scales well: a 10 MB, 254,000-line text file opens in 1.2 s and types at 21-51 ms per key.

## Method

- macOS arm64, Debug build of `master` at `5394cabe48` (plus the working tree of that day),
  .NET 11 runtime from `/usr/local/share/dotnet`, window 1024x666.
- A separate instance: `OD_TEST_MODE=1 DEVFLOW_AGENT_PORT=9412 ./OpenDevelop -configdir:<scratch>`.
  No solution was open, so C# files were loose files in the miscellaneous workspace. Loose files
  report unresolved-reference errors, so the diagnostic counts below are higher than in a project.
- Driven over DevFlow: `od.open-file`, `od.editor.type-text` (routed text input, then `UpdateLayout`),
  `od.editor.icon-bar-line-point` (it calls `ScrollToLine` and `EnsureVisualLines`),
  `od.close-all-document-views`, `od.process.cpu`, `od.perf.timeline`, `od.editor.minimap`.
- Memory: `dotnet-gcdump collect` (it forces a full GC, so only reachable objects count), compared
  between snapshots by type. `dotnet-gcdump report` prints the base size of small arrays and strings,
  not their real size, so rope leaves are computed as count x 536 bytes. Paths to GC roots were read
  from the `.gcdump` graph with a small program on top of the `MemoryGraph` classes that ship in the
  `dotnet-gcdump` tool. `dotnet-dump collect` did not work: `createdump` hung on this macOS version.
- CPU: `dotnet-trace collect --format Speedscope`, inclusive time per frame on the UI thread.
- "Type ms" is the wall time of one `od.editor.type-text` call for one character: the document
  change, synchronous handlers and one layout pass. It excludes the GPU frame and the DevFlow
  round trip is included (about 10 ms).
- Each number is one run. Treat differences below about 20% as noise.

Test files: `CodeEditor.cs` (39 KB, 990 lines) repeated to 100 KB, 1 MB and 10 MB as `.cs` and `.txt`;
a generated self-contained C# file of 1 MB (39,330 lines); a text file of 100 lines of 10,800
characters each; a JSON array on one line (1.25 MB) and pretty-printed (0.8 MB, 63,000 lines).

## Baseline

Measured on 2026-12-18 before any optimisation, to compare against later. Differences from the
first round ("Method" above), which the remaining sections still report:

- A real project was open: `PerfLib.slnx`, one class library in a git repository, with twelve
  39 KB files (`Small0.cs` - `Small11.cs`, 1,581 lines each), `Mid200k.cs` (7,881 lines) and
  `Big1m.cs` (39,206 lines). All files are generated, build with 0 errors, and indent with
  at most five tabs.
- Debug build of `master` between `5394cabe48` and `89a557b08d`; nothing under
  `AvalonEdit.AddIn`, the language-service client or the package pins changed in that range.
- Typing: 3 runs of 30 single characters, 2 s apart, at a comment in the middle of the file
  (`od.editor.type-text`); then 60 characters in one call; then 5 Enter keys. "CPU per key" is the
  process CPU time (`od.process.cpu`, all threads) over a run divided by 30, so it includes the
  background work each key starts.
- Scrolling: 60 steps of `POST /api/v1/ui/actions/scroll` on the editor's `ZoomScrollViewer`,
  50 ms apart, with `deltaY` 120 (about 7 lines) and 800 (about 50 lines).
- RPC counts: `dotnet-trace --providers StreamJsonRpc:0xffffffffffffffff:5` while typing 5 keys
  6 s apart, counted with a small `TraceEvent` program.

### Memory

Eleven small tabs opened and closed, three times in one process (`dotnet-gcdump`, reachable objects):

| | Cycle 1 | Cycle 2 | Cycle 3 |
|---|---|---|---|
| Heap per open tab | 6.1 MB | 5.2 MB | 5.1 MB |
| Heap after closing all (before the next cycle) | 261.5 MB | 276.0 MB | 293.5 MB |
| Font-file arrays over 1 MB still reachable after closing all | 11 | 23 | 35 |
| `CodeEditor` objects after closing all | 1 | 1 | 1 |

- About one font copy stays per editor opened (+12 per cycle of eleven tabs, the same in all
  three), and the heap after closing grows by 1.3-1.6 MB per tab opened and closed.
- Per tab: font arrays 2.42 MB (about 60%), `HeightTreeNode` 139 KB, glyph-run caches about 250 KB,
  `DocumentLine` 89 KB, and from OpenLens 146 `TextBlock`s and 361 `OpenLensItem`s.
- A repeat with twelve tabs in a fresh process gave 4.3 MB per tab (246.5 MB before, 298.1 MB with twelve tabs,
  247.3 MB after closing and two collections).
- After closing all tabs, `RemoteLanguageService.buffers` still held the full text of every file
  that had been open (root path: static `CSharpLanguageServiceHost.csharpLanguageService`). This
  confirms leak L3 by measurement.
- Physical memory (`top`, MEM column) for the same twelve tabs: 799 MB -> 995 MB open -> 985 MB
  closed -> 1,014 MB open -> 1,008 MB closed. So the first twelve tabs cost about 16 MB each and
  almost none of it comes back when they close. `footprint` and `vmmap` hang on this process, so
  the native part is not broken down.

### Typing

Wall time of one key in ms; three runs each.

| File | Open, until idle | Median | p90 | Max | CPU per key | 60-char burst, per char | Enter |
|---|---|---|---|---|---|---|---|
| `Small0.cs` 39 KB | 3.1 s (1.2 s CPU) | 22 / 28 / 28 | 73 / 71 / 61 | 112 / 95 / 73 | 306 / 250 / 239 | 1.2 | 15-57, one 885 |
| `Mid200k.cs` 200 KB | 5.1 s (1.4 s CPU) | 41 / 36 / 36 | 82 / 81 / 67 | 230 / 124 / 87 | 258 / 226 / 207 | 2.1 | 30-69 |
| `Big1m.cs` 1 MB | 8.2 s (2.6 s CPU) | 110 / 101 / 100 | 186 / 155 / 207 | 225 / 230 / 223 | 447 / 355 / 379 | 7.2 | 90-145 |
| Text, 10 MB, 254,000 lines | 14.3 s (6.9 s CPU) | 16 / 12 / 5 | 23 / 18 / 14 | 51 / 26 / 23 | 175 / 98 / 78 | 0.7 | 9-21 |
| Text, 100 lines of 10,800 characters | 118 s (21 s CPU) | 128 / 127 / 118 | 140 / 134 / 140 | 2,484 / 142 / 147 | 358 / 372 / 219 | 93 | 10-114 |

- In a project the 1 MB C# file is steady at about 100 ms per key. The 1.1 s keys of the first
  round came from the loose file's diagnostics, not from the file size.
- One key in a 39 KB file costs 240-300 ms of CPU across the process although the UI thread is
  blocked for under 30 ms: the rest is the background work in the next table.
- The long-line file needs two minutes to become idle after opening and 93 ms per character even
  in a burst, so its cost is per line length, not per request.

### Language-service traffic per key

Five keys in `Small0.cs` (39 KB), one tab open and twelve tabs open:

| Per key | 1 tab | 12 tabs |
|---|---|---|
| Requests | 33 | 74 |
| `textDocument/didChange` with the full text | 10 | 24 |
| `roslyn/document/status` | 10 | 24 |
| `textDocument/documentSymbol` | 2 | 13 |
| `textDocument/diagnostic` | 3 | 6 |
| `roslyn/lens/document` | 2 | 2 |
| completion, semantic tokens, highlight, code action, inlay hint | 1 each | 1 each |
| Bytes sent | 555 KB | 1.3 MB |
| Bytes received | 423 KB | 851 KB |

The code audit below estimated 5-6 full-text sends per key; the measured number is 10, and it
grows with the number of open tabs because the OpenLens refresh reaches every open editor.

### Scrolling

Wall time of one scroll request in ms and process CPU per step.

| File | Step | Median | p90 | Max | CPU per step |
|---|---|---|---|---|---|
| `Small0.cs` | 7 lines | 18 | 47 | 104 | 82 |
| `Small0.cs` | 50 lines | 21 | 52 | 83 | 69 |
| `Mid200k.cs` (see note) | 7 lines | 21 | 39 | 109 | 97 |
| `Mid200k.cs` (see note) | 50 lines | 25 | 64 | 174 | 97 |
| `Big1m.cs` (see note) | 7 lines | 20.5 | 36 | 70 | 70 |
| `Big1m.cs` (see note) | 50 lines | 27 | 49 | 87 | 91 |

Note: the `Mid200k.cs` and `Big1m.cs` scroll rows were taken after 13:56, when another build of the
shared output folder had picked up the then uncommitted semantic-colorizer change (improvement 2). They
are not a clean baseline for that change; every other number in this section is. Text files could
not be scrolled: they contain lines with six tabs (crash C2).

### Repeating the measurement

The scripts and the test project are kept outside the repository, in the shared notes folder of
the session group under `avalonedit-perf-tools/` (`run.sh` starts the instance, `expA.py` memory
cycles, `expB.py` typing, `expScroll.py` scrolling, `rpcrun.sh` and `rpc/` the request counts,
`snap.sh`, `diff.py` and `roots.sh` the heap comparisons, `alive.sh` the crash check, `proj/` the
project). They hold absolute scratch paths that need adjusting.

## Results so far

Same scripts, same project, same machine as "Baseline". Commits: `1af65119b6` (colorizer) and
`0ff9663b1e` (text sent once).

| Change | Measure | Before | After |
|---|---|---|---|
| Improvement 2: the semantic colorizer finds a line's tokens by binary search (`TokenRangeIndex`) | `Big1m.cs`, median ms per key, three runs | 110 / 101 / 100 | 30 / 26 / 27 |
| | p90 | 186 / 155 / 207 | 50 / 42 / 58 |
| | 60-char burst, per char | 7.2 | 2.6 |
| | Enter | 90-145 | 33-69, one 966 |
| | `Small0.cs`, median ms per key (no change expected) | 22 / 28 / 28 | 19 / 36 / 22 |
| Part of improvement 6: `RemoteLanguageService.UpsertDocumentAsync` skips a text the host already answered for | full-text sends per key, 1 tab / 12 tabs | 10 / 24 | 1 / 1 |
| | requests per key, 1 tab / 12 tabs | 33 / 74 | 14 / 28 |
| | bytes sent per key, 1 tab / 12 tabs | 555 KB / 1.3 MB | 57 KB / 60 KB |

The remaining requests with twelve tabs are 13 `documentSymbol` and 6 `diagnostic` per key: the
OpenLens refresh still reaches every open editor (improvement 7).

### Large-file mode (improvement 8)

A file loaded with more than 3,000,000 characters is opened in large-file mode
(`AvalonEdit.AddIn/Src/LargeFileMode.cs`). The features that read the whole text after an edit or a
caret move do not run for it: semantic colouring, live diagnostics, OpenLens, links and inlay
hints, symbol highlighting, the Task List comment scan, the parser (folding, outline), the context
action bulb, automatic inline completion and completion on a typed character. TextMate colouring
stays, and so does everything asked for explicitly (Ctrl+Space, Go to Definition). A notice over
the editor says so. The mode is decided when a file is loaded, not while it is edited. Reloading
such a file replaces the text without the character-level diff.

`cs10m.cs` (10 MB, 254,000 lines; the file that had 77,862 diagnostics), Debug build:

| Measure | Before | Large-file mode |
|---|---|---|
| Open call, first file of the session | 3.5 s | 3.2 s |
| Open call, later | | 1.0 s |
| Until idle | not idle after 324 s | 9-13 s for the first file of the session, 3.1 s later |
| Longest UI block while it settles | 141 s | 0.8-1.2 s for the first file, 22 ms later |
| Typing, ms per key | UI blocked | 11-24 |
| Enter | | 43-53 ms |
| Diagnostics listed | 77,862 | 0 |

Two things found on the way, both with the Profiler's summary of a `dotnet-trace` capture
(`od.profiler.insights.file`):

- `InlineBookmarkGlyphGenerator.OnRedrawRequested` took 69% of the CPU of opening the file. The
  bookmark margin asks for a redraw once per bookmark added, and each request read every bookmark:
  quadratic in the entity bookmarks of a large file. The check now runs once per dispatcher pass.
  This is not specific to large-file mode.
- **The slow first keys are partly the test harness.** The first four calls of a DevFlow action in a
  session each spend 0.8-1.1 s in `DevFlowAgentServiceBase.DiscoverActionDefinitions` (reflection
  over the registered actions): 67% of the samples while typing five keys, with the editor's own
  work at 11 ms on the fifth. The "first three keys" figures in "Large files: time" (1,114-1,187 ms
  on the 1 MB C# file) include this and overstate what a user sees; the later keys are the ones to
  compare. Call the typing action a few times before measuring.

## Measured with the Profiler add-in

The same scenarios were then measured with OpenDevelop's own Profiler add-in (`../opendevelop-addins/Profiler`,
not released yet), to see what it finds and where it falls short. Setup: the installed
`/Applications/OpenDevelop.app` (6.0.0) started with `-devflow:9413 -configdir:<scratch> -addindir:<the unpacked
Profiler.AddIn.odaddin>`, which is how the add-in's integration tests load it; it was not installed
through the AddIn Manager and the user's own profile was not touched. That instance attached to the
Debug test instance (which already had the two changes of "Results so far") and was driven through
its `od.profiler.*` DevFlow actions; the report views were read through `od.profiler.report` and the
CSV export, not looked at on screen.

### What it found

**CPU, nine keys in `Big1m.cs` over 25 s** (4,223 ms of sampled CPU, 2,764 ms of it on the UI thread):

| ms | Where |
|---|---|
| 1,727 | `ProGpuWpfWindowHost.OnRender`: `ReplayVisualSubtreeTracked` 974, `Present` 389, `DetectWpfSourceChanges` 327 |
| 508 | `TextView.MeasureOverride`, of which `BuildVisualLine` 479: `AddBlockAdornments` 163, `PortableTextLine.CreateCore` 147, `ConstructVisualElements` 87, `RunTransformers` 82 (TextMate 80) |
| 163 | `TextView.ArrangeOverride` |
| 119 | the DevFlow action that types the key |
| 65 | the semantic colorizer's refresh (was 925 ms of line building before the change) |

By self time: `Buffer.BulkMoveWithWriteBarrier` 1,106 ms (26% of all sampled CPU; 727 ms inside
`OnRender`, about 250 ms in JSON deserialisation of language-service answers on pool threads),
`DependencyObject.InsertEntry` 452 ms (374 ms inside `OnRender`), object `GetHashCode` 299 ms (the
render's invalidation tracker and `ConditionalWeakTable`).

So with the colorizer fixed, 62% of the UI thread's time during typing is LibreWPF composing the
frame, not the editor. `od.editor.type-text` does not see that time, which is why "ms per key" in
the tables above understates what a user feels.

**Allocations, five keys in `Small0.cs` over 16 s:** about 1.70 GB allocated (sampled, one sample per
100 KB). 1.47 GB of it is under `OnRender` (`ReplayVisualSubtreeTracked` 1,024 MB,
`DetectWpfSourceChanges` 248 MB, `Present` 198 MB); the editor's own `MeasureOverride` is 64 MB.
By type: `PortablePathSegment[]` 330 MB (path geometries exported again for the frame),
`RenderCommand[]` 191 MB, `PortableVisualState` 111 MB, `Point[]` 61 MB, `EffectiveValueEntry[]`
55 MB. An idle editor allocated 82 MB in 10 s.

**Heap after opening and closing twelve tabs:** 268.7 MB in 1.31 million objects. `Byte[]` is
157.9 MB in 7,675 arrays; the report's retainer list names `FontCollection` as holding 106.8 MB of
it, which is leak L4 in one click. New: the font name tables cost about 12 MB more (55,038
`LocalizedStrings` with their dictionaries, for 2,707 font faces). One `CodeEditor` is still alive,
as in "Baseline".

These add an improvement the first round missed, now the largest remaining cost of a keystroke:

- **Render only what changed (LibreWPF / ProGPU).** A frame replays the visual tree, exports path
  geometries again and snapshots the visual state of the whole window: about 190 ms of CPU and up to
  300 MB of allocation per key in these captures. Not analysed further here.

### Where the Profiler fell short

Each item says whether it was seen in the report data or only in the DevFlow probe.

1. **No bottom-up view.** The hot functions by self time are runtime helpers with 56 callers
   (`BulkMoveWithWriteBarrier`). Caller/Callee shows the immediate callers, which are helpers too.
   Finding that 727 ms of it belongs to the render needed a script over the exported call tree. An
   inverted tree ("who, in my code, pays for this") would answer it in the report.
   Done since: the report has a Bottom-Up view (`../opendevelop-addins` commit `32e43e90`, its name
   and icon in this repository's `16db51c670`). On the same capture its first row is
   `BulkMoveWithWriteBarrier` 1,106 ms with `VisualStateSnapshotBuilder.ToSnapshot` 254 ms as its
   heaviest caller. It also covers the "which type, allocated from where" half of item 6.
2. **Just My Code hides the result when the cost is in the framework.** With the default setting the
   1,727 ms of rendering is one row, `[External Code]` with 1,639 ms self, under `DoRender`. The
   framework list is fixed (`UserCode.FrameworkPrefixes` treats `ProGPU*` and `Presentation*` as
   external). A hint when external code holds most of the self time, or a per-module switch, would help.
3. **Truncated stacks become extra roots.** Deep visual-tree recursion exceeds the sampled stack
   depth, so `Root` has stray children such as `WpfVisualInvalidationTracker.VisitPortableDependencies`
   (38 ms) and `CallHelper.RunWorkbench` (12 ms). They should be grouped under one "truncated stack"
   node or attached where the frames match.
4. **Heap comparison is per type only.** Twelve leaked font arrays of 1.2 MB each disappear in
   `Byte[]`, whose net change was -43.8 MB. A size-class breakdown for arrays and strings (as
   `dotnet-gcdump report` prints) and an instance list that can be filtered by size would show them.
   The instance list holds only a limited number of the largest.
5. **One root path, and little about the root.** For the surviving editor the report shows
   `GC root (Handle) -> CodeEditorView -> CodeEditor`. It does not say which kind of handle, and it
   does not show the path that matters (static `Application` -> main window -> `FocusManager` focused
   element -> `TextArea`, found earlier with a script). Showing the handle kind, preferring static
   roots, and listing the other distinct paths would make "why is this alive" answerable.
6. **Allocation captures reuse the CPU report.** The report kind is `cpu`, and in the probe the
   kilobyte values sit in fields called `totalMs` and `selfMs`. Allocated types are leaves of the call
   tree, so "which type, allocated from where" again needs the bottom-up view of item 1.
7. **Nothing marks the user's actions on the timeline.** The capture knows nothing about the nine
   keys; a range has to be picked by eye from the CPU bins. A way to drop markers (from DevFlow or a
   hotkey) would let one key be selected exactly.
8. **Two sample counts.** The status line says "4,223 samples" (running threads) while the probe's
   `samples` field says 160,475 (every thread at every tick).
9. **Probe only:** `od.profiler.report` returns the rows that are on screen (15 functions), so
   automation needs the CSV export; `callerCallee` in the probe has names without the weights the
   panel shows; `od.profiler.heap.select-type` fails for a type outside the visible rows until
   `od.profiler.heap.filter` brings it in. The counters part of the report came back without charts
   for an attached capture.
10. **No native frames.** `Present` (389 ms) ends at the managed call into the GPU library. This is a
    limit of EventPipe sampling, worth stating in the report.

Done since (`../opendevelop-addins` commits `21ae425b` and the one after it, strings in this
repository's `0fd44445e1`), checked on the same captures:

- Item 2: the status text ends with "92% of this is in external code: turn off Just My Code to see
  it." The framework list is still fixed; there is no per-module switch.
- Item 3: cut-off stacks are put back when a capture is read. The CPU capture has 4 roots instead of
  31; 147 stacks were repaired, 75 ms of them under a `[Truncated Stack]` node because their callers
  are not known.
- Item 4: the Instances tab lists the selected type by size class, with the count difference when
  comparing. For `Byte[]` it shows 50 arrays of 1 MB or more, 16 more than in the earlier snapshot,
  and choosing the class lists them.
- Item 5: one path per kind of root, static fields first; static fields are roots now and a handle
  names its flags. The field's declaring type is not in the capture's event, so only the field name
  is shown.
- Item 6: the probe says `capture: allocation` and gives `total` and `self` beside the old names.
  The report kind stays `cpu`.
- Item 7: a Mark button in the capture window and `od.profiler.mark`; the report draws the markers
  on the timeline and `od.profiler.cpu.select-marker` selects from one to the next.
  `od.profiler.capture.begin` starts a capture without blocking the action queue, which a marker
  sent over DevFlow needs.
- Items 8 and 9: the probe has `shownSamples`, caller and callee weights, `od.profiler.report.rows`,
  and `od.profiler.heap.select-type` shows a type the filter hides.

Still open: item 10 (native frames; EventPipe sampling has none), the counters without charts for an
attached capture, and the views were again read through the probe, not looked at on screen.

What worked without friction: attaching to a running process for CPU, allocation and heap captures;
the session store; the CSV export; the heap report's retained sizes and retainer list; comparing two
heap captures. Not tried: the views on screen (flame graph, ring, timeline selection), launch and
project profiling, memory dumps, the heap contents scan.

### Typing in a small file after these changes: what is left is rendering

`Small0.cs` (39 KB) in the PerfLib solution, Debug build, 20 keys 1.5 s apart, `dotnet-trace` CPU
capture read with `od.profiler.insights.file`. The typing call itself takes 6-20 ms. Of the samples:

- 73% are on the UI thread, and 46% of all samples are under the window's render callback
  (`ViewImplementationBase.DoRender`), not in the editor or the language features.
- 38% of all samples are `BulkMoveWithWriteBarrier` (copying memory). A third of that comes from
  `PortableGeometryOperationsBridge.Export` -> `StreamGeometry.GetAsPathGeometry` ->
  `PathGeometry.ParsePathGeometryData`, and a quarter from `VisualStateSnapshotBuilder.ToSnapshot`.
- The first is reached every frame from `DrawingGroup.TryGetPortableDrawingGroupState`: the
  invalidation tracker asks each drawing group (every vector icon of the window) for its bounds,
  each bounds query exported the geometry again, and the new path object missed the converter's
  cache (`WpfPortablePathGeometryConverter.s_pathCache` is keyed by the path object). LibreWPF
  `dc489587e` keeps the export of a frozen geometry (parsed icon geometries are frozen). Committed
  locally, not published, and its effect in the IDE is not measured yet.
- AvalonEdit's own part (`BuildVisualLine`, `ArrangeOverride`, `AddBlockAdornments`) is about 12%.

**Idle.** With one small file open and nothing happening the process uses about 890 ms of CPU per
10 s (9% of a core). The capture shows the native window loop (`ProGpuWpfWindowHost.DoEvents`, 47%
of the running samples) and the per-frame `VisualStateSnapshotBuilder.ToSnapshot`: a frame is
produced for the caret blink and snapshots the whole visual tree. This is improvement 21.

### Typing with the solution open: every frame compiles the whole scene

Measured on 2026-12-19: `Small7.cs` in the PerfLib solution (OpenLens on), Debug build, AvalonEdit
6.3.1.131, the LibreWPF source after `6a444328a` overlaid with `dev-overlay.sh`, keys typed 0.25 s
apart. Frames and scene-cache counts come from `od.render.activity`, CPU shares from a
`dotnet-trace` sample capture (90 keys) read per UI-thread stack.

**Content that draws the same as before.** About 110 `RenderClose` calls happen per key. About 28 of
them hand over render data that is byte for byte what the visual already had: the line number,
folding, icon bar and change marker margins and the selection and caret layers each render again
about 4.6 times per key, unchanged. Two thirds of these also name the same resource objects; the
rest differ only in a new `TranslateTransform` or `PathGeometry` with equal values. Keeping the old
content when the new one is identical (same bytes, same resource objects, as WPF NT's
`RenderDataDiff` does for equal records) was tried in `UIElement.RenderClose` and
`DrawingVisual.RenderClose`. With an A/B switch the 30-key window presented 129 and 127 frames
without it and 127 and 114 with it, and allocation did not drop: within the noise. It was not
committed. The reason is below: the whole-scene compile and the hit-test rebuild cost the same with one changed visual
as with many; only the replay of the changed branches grows with what changed.

**Why every frame costs the same.** All frames report `scene cache miss: Root version changed` and
`page refused: GPU hit testing active`. ProGPU can keep each unchanged visual's compiled vertices
and draw calls as an incremental scene page and replay it (`Compositor.IncrementalPages.cs`), but:

1. `CanUseIncrementalScenePage` refuses every page while `CompositorOptions.EnableGpuHitTesting` is
   on, because a page holds draw data only, not the hit-test primitives the compile also produces.
   LibreWPF keeps it on: its mouse input asks the compositor's GPU hit-test index for the element
   under the pointer (`PortablePresentationSource.TryHitTestOverride`, LibreWPF `cafdafb30`) instead
   of WPF's own CPU hit test. ProGPU's WinUI and Avalonia hosts turn it off and hit-test on the CPU.
2. With GPU hit testing switched off for an experiment, every page was still refused, now as
   `Commands are not incremental-page owned`: a page needs a visual that implements
   `IIncrementalRenderCommandCache`. ProGPU's Avalonia and WinUI visuals do; LibreWPF's retained
   visuals do not. LibreWPF has never used incremental pages.

So any change, a typed character or a caret blink, makes the frame compile every visible visual
again and rebuild the hit-test primitives and index.

| UI-thread share while typing (of the samples not waiting) | |
|---|---:|
| The window's render callback (`ProGpuWpfWindowHost.OnRender`) | 48% |
| of which the whole-scene compile (`Compositor.CompileVisualTree`) | 19% |
| of which replaying the changed WPF branches into the retained scene | 18% |
| Layout | 13% |
| Hit-test primitives and index | about 1% |

The UI thread was busy (not waiting) for about 3.1 s over the 90 keys, about 35 ms per key, so the
whole-scene compile is about 6-7 ms per key.

Hit testing costs little CPU but much allocation: the per-frame hit-test primitive and path
segment arrays and index (`GpuHitTestIndex.Build`), and a new triangle `PathGeometry` for every
stroke join (`RenderCommandGeometryCache.CreateTrianglePath`), are about 18% of what is allocated
while typing; the compile's `RenderCommand[]` rentals are another 9%. These are improvements 22
and 23.

The same capture also shows AvalonEdit's `FoldingMargin` creating about 23 new
`FoldingMarginMarker` elements per key instead of reusing the ones it has (improvement 24).

### Allocation while typing with the solution open: results

Measured on 2026-12-19 with the setup of the previous section: `Small7.cs` in the PerfLib solution
(OpenLens on, 144 anchors), Debug build, 90 keys typed through DevFlow (`od.editor.type-text`), a
`dotnet-trace` capture of the runtime's sampled allocation events, summed by type and stack with a
small `TraceEvent` program. Each row is one run; the number of
frames a run draws varies, so treat differences below about 5-10% as noise.

| State | Allocated | GCs |
|---|---:|---:|
| Start of the series: the state of the previous section (AvalonEdit 6.3.1.131) | 1,035.8 MB | 156 |
| AvalonEdit 6.3.1.132 (improvement 24) | 889.7 MB | 136 |
| Git history lens blames a file once (`07c5495f30`) | 830.8 MB | 125 |
| Snapshot line table in one array (`40511a9999`): below the noise | 841.5 MB | 127 |
| OpenLens replaces one item per resolution (`24902345a7`) | 805.6 MB | 120 |
| `TextSpan`/`TextPosition` converters (`288dc8e96b`); about 40 MB of it is theirs, the rest fewer frames in this run | 652.1 MB | 97 |
| LibreWPF run 175 (improvement 22, `5ad22ca971`) | 601.7 MB | 92 |
| `SemanticToken` converter (`fd4cfcc38d`) | 533.9 MB | 82 |
| Lens snapshot reuse and blame stamp (`8f3b149ff7`, `bad3d70624`): about 14 MB, below the noise | 543.8 MB | 82 |
| ProGPU `fe9f9a7f1` overlaid (local, not published) | 501.3 MB | 76 |
| ProGPU `fe9f9a7f1` and `eab0a8bf6` overlaid (local, not published) | 492.6 MB | 76 |

About half the allocation and half the collections of the start of the series (about 48% less without the
unpublished ProGPU commits). What each change removed,
read from the stacks of the capture before and after it:

| Change | Where | Removed |
|---|---|---|
| `FoldingMargin` keeps its markers (improvement 24) | AvalonEdit `b8b1c70`, 6.3.1.132 | About 23 new elements per key and their layout and replay |
| The compositor republishes the last hit-test index when the hit content is unchanged; triangle joins are written without a `PathGeometry` (improvement 22) | ProGPU `f17c5694b`, LibreWPF run 175 | Hit-test types about 186 MB -> 115 MB; about a quarter of the frames reuse the index |
| The Git history lens blames the whole file once per file version (one `git blame --porcelain`) instead of one `git blame -L n,n` process per lens and pass | `07c5495f30`, `bad3d70624` | About 71 MB and the process launches |
| A document snapshot counts its lines before filling the line table | `40511a9999` | The list growth and copy (about 3 times the table) |
| A resolved lens replaces its anchor's items instead of a lookup of every item being rebuilt (quadratic in the items) | `24902345a7` | About 41 MB |
| `TextSpan`, `TextPosition` and `SemanticToken` read and write through converters instead of System.Text.Json's constructor binding; a token's classification name is decoded once | `288dc8e96b`, `fd4cfcc38d` | About 40 MB and about 30 MB |
| CodeLens requests for the same text share one snapshot | `8f3b149ff7` | 7.7 MB of line tables |
| `DrawingContext.Append` reserves its commands once; an empty target owns an exact array | ProGPU `fe9f9a7f1` (local) | `Append` 33.5 MB -> 19.3 MB |
| A changed hit-test index shares the previous index's unchanged primitive or path-segment array | ProGPU `eab0a8bf6` (local) | About 18 MB of `GpuPathSegment[]` |

Tried and not kept: returning the pooled command arrays when a retained visual finishes recording, and
reserving a retained visual's commands from its MIL record count before replay. Each saved only 2-5 MB of
`RenderCommand[]`: the arrays rented while growing became exact arrays of nearly the same total size,
because every new editor line visual has to hold its own glyph commands.

What is left at 492.6 MB, by type: `RenderCommand[]` about 50 MB (the retained copies of new visuals'
commands and the glyph-run replay), `GpuHitTestPrimitive[]` about 30 MB (the primitives really change while
typing), strings about 24 MB, then path geometry built for hit-test strokes. All of these are produced by
compiling and replaying the whole scene each frame, which improvement 23 addresses.

## Memory per open document

### A small C# file

Opening ten more copies of a 39 KB C# file (990 lines, 294 diagnostics each) added 45.6 MB of
reachable heap, so about 4.5 MB per tab. A second run with a 1,572-line file gave 6.1 MB per tab.
The process working set grew by about 14 MB per tab.

| Per tab (39 KB, 990 lines) | Bytes | Owner |
|---|---|---|
| Private copies of the font file (2-3 x 1.17-1.22 MB) | 2,500,000 | LibreWPF / ProGPU |
| Native text results kept per visible line (caret stops, cluster boxes, positioned glyphs, glyph runs and their caches) | ~500,000 | LibreWPF / ProGPU |
| Text markers, tasks, permanent anchors and diagnostics (294 of them) | ~200,000 | OpenDevelop |
| WPF element tree of the editor (bindings, effective values, brushes) | ~200,000 | OpenDevelop and AvalonEdit |
| Rope (152 leaves of 256 chars) | 89,000 | AvalonEdit |
| `HeightTreeNode` (88 B per line) | 87,000 | AvalonEdit |
| `TextAnchorNode` and `TextAnchor` | 78,000 | AvalonEdit, created by OpenDevelop |
| `DocumentLine` (56 B per line) | 55,000 | AvalonEdit |
| Event handlers (869) and weak references (2,162) | 100,000 | both |
| Semantic token array (`ColoredToken[]`, 24 B per token) | 12,000 | OpenDevelop |
| Foldings (161) and outline nodes (188) | 33,000 | OpenDevelop |

One-time costs on the first C# tab were about 20 MB: Roslyn syntax caches, the TextMate grammar
(about 0.7 MB of rules and theme tries, shared by all editors) and JIT metadata.

### What scales with the document

- **Lines: 144 bytes per line per view.** `DocumentLine` is 56 B and `HeightTreeNode` is 88 B.
  Measured on the 10 MB text file: 254,174 lines used 14.2 MB and 22.4 MB.
- **Text in the rope: 2.3 bytes per character** right after loading (536 B leaf plus a 48 B node per
  256 characters), up to about 4.6 after edits split leaves.
- **A second full copy of the text as a string (2 bytes per character)**, kept by the VS editor
  compatibility layer: `AvalonTextBuffer` keeps the `AvalonTextChange` of the initial load, whose
  inserted text is the whole document. Found by root path on the 10 MB text file (a 20 MB string).
- **A third copy for C# and VB files**: `RemoteLanguageService.buffers` holds the last text sent
  to the Roslyn host, one string per file.
- **Change markers**: `DefaultChangeWatcher` keeps the base version as another document (code audit;
  not active for the scratch files of this test, which are outside a repository).
- **Semantic tokens**: one `ColoredToken[]` for the whole document, 1.45 MB for the 1 MB C# file.
- **Undo**: `UndoStack.SizeLimit` is `int.MaxValue` and OpenDevelop never sets it. Each keystroke is
  its own group (about 200 B). A whole-document replace (reload, format) keeps the inserted text
  as a string for the life of the tab (code audit).
- **Highlighting state is bounded**: the TextMate colorizer caches tokens for at most 2,000 lines
  around the view and skips lines over 20,000 characters.
- **Visual lines are bounded** by the viewport (25 lines here), but see long lines below.

| File | Size | Lines | Reachable heap added |
|---|---|---|---|
| Text | 1.0 MB | 25,714 | 17 MB |
| Text | 10.0 MB | 254,173 | about 82 MB after GC (126 MB right after loading) |
| Text, 100 lines of 10,800 chars | 1.1 MB | 100 | 53 MB |
| C#, valid, 237 diagnostics | 1.0 MB | 39,330 | 152 MB |
| C#, 15,738 diagnostics | 1.0 MB | 25,714 | 107 MB |
| C#, 77,862 diagnostics | 10.0 MB | 254,173 | 1,094 MB |

The 1 MB C# file is 9 times as expensive as the 1 MB text file. The difference is:

- 75 MB of `char[]` buffers (four of 16.7 MB, one of 8.4 MB) sitting in the thread-local caches of
  `ArrayPool<char>.Shared`. They are left behind by serializing the full text to the Roslyn host on
  several threads. The pool gives them back only under memory pressure.
- 17-33 font copies (20-39 MB), see Leaks.
- The Roslyn-side string, the semantic tokens, 5,425 foldings and 6,645 outline nodes.

For the long-line file the 53 MB is native text data for the visible lines only: caret stops
(13.4 MB), glyphs (10.1 MB), cluster boxes (8.9 MB) and positioned glyphs (8.9 MB). The whole
10,800-character line is shaped, although about 60 characters are visible.

For the 10 MB C# file, 376 MB is `ProGPU.Scene.RenderCommand[]` (five arrays of 75 MB): the scene
holds a draw command for every one of the 78,000 markers, most likely the tick marks on the
enhanced scroll bar and the squiggles.

## Large files: time

| File | Open call | Until idle | CPU to idle | Type, ms per key | Enter |
|---|---|---|---|---|---|
| Text 1 MB | 0.86 s (first file of the session) | 5.8 s | 4.1 s | 17-48 | 11 ms |
| Text 10 MB | 1.2 s | 1.9 s | 3.8 s | 21-51 | 21 ms |
| Text, long lines, 1 MB | 0.06 s | 6.0 s | 6.1 s | 108-186 | 129 ms |
| JSON pretty, 0.8 MB | 0.10 s | 1.1 s | 0.5 s | 16-39 | 12 ms |
| JSON on one line, 1.25 MB | process exits | | | | |
| C# 1 MB, valid | 0.17 s | 16.5 s | 3.5 s | 1,114-1,187 for the first three keys, then 90-126 | 123 ms |
| C# 1 MB, 15,738 diagnostics | 0.44 s | 12.2 s | 7.6 s | 2,299, 1,168, 829, then 18-35 | 35 ms, then 8.3 s of CPU |
| C# 10 MB, 77,862 diagnostics | 3.5 s | not idle after 324 s | more than 320 s | UI blocked up to 141 s | |

Other measurements:

- Small file (39 KB C#): 47-91 ms per open call after the first; typing 10-23 ms per key, but
  130 ms of process CPU per keystroke (2.6 s for 20 keys) in follow-up work.
- Minimap on, same file: 19-31 ms per key and 4.8 s of CPU for 20 keys, so about +9 ms and +87% CPU.
- Scroll jump in the 1 MB text file: 11-15 ms in the call, 160-870 ms of CPU afterwards.

### Where the time goes

Sampled on the UI thread while typing five characters, three seconds apart.

**1 MB valid C# file** (22 s sample):

| Inclusive ms | Frame |
|---|---|
| 1,195 | `TextView.BuildVisualLine` |
| 925 | `LanguageServiceSemanticColorizer.ColorizeLine` |
| 316 | `DocumentLineTree.GetOffsetFromNode` (called from it) |
| 214 | `PortableTextLine.CreateCore` (LibreWPF shaping) |
| 97 | `EditingCommandHandler.CanPaste` (clipboard query on command requery) |
| 31 | `TextMateHighlightingColorizer.ColorizeLine` |

`LanguageServiceSemanticColorizer.ColorizeLine`
(`src/AddIns/DisplayBindings/AvalonEdit.AddIn/Src/LanguageServiceSemanticColorizer.cs:171`) runs
`foreach (var token in tokens)` over the whole document for each visual line. With about 60,000
tokens and 25 visible lines that is 1.5 million iterations per rebuild, and it reads `line.Offset`
(a tree walk) in the loop. TextMate, which people expect to be the expensive part, is 3% of it.

**1 MB C# file with 15,738 diagnostics** (28 s sample): 9,680 ms in
`LanguageDiagnosticsRenderer.Apply`, of which 9,337 ms is `TaskService.SetLiveTasks`
(`src/Main/Base/Project/Src/Services/Tasks/TaskService.cs:119`). For each new task it does
`old.FindIndex(...)` comparing `Line`, and `SDTask.Line` resolves a `TextAnchor` each time:
O(D^2) anchor lookups.

**10 MB C# file** (12 s sample): 7,476 ms in `LanguageDiagnosticsRenderer.Apply`: 4,300 ms in
`PermanentAnchorService.AddAnchor` -> `WeakCollection.Add` (a linear scan per add, so O(D^2)) and
2,922 ms in `SetLiveTasks`.

**Opening a small file** (eight opens, 30 s sample): `PortableTextLine.CreateCore` 390 ms,
`FileService.OpenFile` 369 ms, `AvalonEditViewContent..ctor` 184 ms, `CanPaste` 133 ms,
the context-action bulb popup timer 106 ms.

### What runs after each keystroke (code audit)

Each of these copies `document.Text` (2 bytes per character, on the large object heap above
42,000 characters) and sends the full text to the language service, on its own timer:

| Delay | Source | Work |
|---|---|---|
| at once | `LanguageDiagnosticsRenderer.OnTextChanged` | removes every marker, each with a redraw |
| 150 ms | `LanguageServiceSemanticColorizer` | full upsert, then whole-document semantic tokens |
| 450 ms, +2 s, +4 s | `LanguageDiagnosticsRenderer` | full upsert, diagnostics, and a `Document.Text == text` comparison that builds another copy |
| 500 ms | `CodeEditor` comment-tag timer | full copy and scan |
| 500 ms | `OpenLensRenderer` | full upsert and anchor discovery; `registry.RequestRefresh(new OpenLensRefreshEventArgs())` (`OpenLensRenderer.cs:239`) makes every open editor rediscover and re-resolve |
| 700 ms | `LanguageServerDecorations` | full upsert, links and inlay hints |
| 300 ms after any caret move | `LanguageServerDecorations` | full upsert even without an edit |
| 1.5 s | `InlineCompletionController` | full copy |
| on Enter | parser adapter | upsert, folding ranges, outline, another comment scan |

For Roslyn the upsert sends the full text over IPC (`RemoteLanguageService.UpsertDocumentAsync`)
with no same-version check. So one typing pause sends the document 5-6 times by this count (10
when measured, see "Baseline"); the OpenLens broadcast multiplies that by the number of open editors. The LSP path sends incremental changes,
but still sends an empty `didChange` for identical text.

There is no size guard in OpenDevelop for any of these features.

## Leaks and objects kept after a tab is closed

Method: open 12 files, close all, take two GC dumps, repeat twice.

| After | `CodeEditor` | `TextView` | `byte[]` over 1 MB |
|---|---|---|---|
| Start | 0 | 0 | 3 |
| 12 open | 12 | | 30 |
| Closed (round 1) | 1 | 3 | 19 |
| Closed (round 2) | 1 | 3 | 31 |
| Closed (round 3) | 1 | 3 | 43 |

**L1. Font file copies are never released: about 1.2 MB per editor opened, and more during use.**
Root path of 35 of the 43 arrays:

```
byte[] (1,172,308 bytes = OpenMono-Bold.ttf)
 <- ProGPU.Text.TtfFont
 <- Dictionary<TtfFont, IntPtr>
 <- ProGPU.Text.CoreTextGlyphMaskProvider   (static Lazy<IGlyphMaskProvider> NativeProvider)
```

The chain that creates them:

1. AvalonEdit creates one `TextFormatter` per `TextView`. Each formatter has its own
   `GlyphingCache` -> `TypefaceMap` -> `ShapeTypeface` -> `GlyphTypeface` instances.
2. LibreWPF `GlyphTypeface.GetPortableTextFont()` (`PresentationCore/System/Windows/Media/GlyphTypeface.cs:39`)
   reads the whole font file into a new `byte[]` per `GlyphTypeface` instance
   (`ConditionalWeakTable<GlyphTypeface, PortableTextFont>`). The CPU sample shows
   `File.ReadAllBytes` under `PortableTextLine.ResolveSourceStyles` on each first use.
3. ProGPU `CoreTextGlyphMaskProvider` (`external/ProGPU/src/ProGPU.Text/CoreTextGlyphMaskProvider.cs:24`)
   keys `_descriptors` and `_ctFonts` by `TtfFont` instance and never removes an entry, so the bytes
   and a native CoreText descriptor stay for the life of the process.

The `TypefaceMap` cache is size-limited and keyed by `Typeface`, and the colorizers create new
`Typeface` objects for bold and italic runs, so one editor produces new copies while it is used:
one session with the 1 MB C# file went from 12 to 29 such arrays, another reached 33.

**L2. The last closed editor stays alive, with its whole document.** Root path:

```
CodeEditor <- CodeEditorView <- ZoomScrollViewer <- TextArea
 <- EffectiveValueEntry[] <- WpfWorkbench (the main window)
```

The main window's focus scope (`FocusManager.FocusedElement`) still points at the closed
`TextArea`. It is one editor at most and it is released when another editor gets focus. But after
closing the 10 MB text file, its 254,177 `DocumentLine` objects and the 20 MB string were still
reachable: about 80 MB until the next file is opened.

Partly fixed since: `CodeEditor.DisposeTextEditor` takes the document out of the control, which
frees what hangs on the text view's document at once (managed heap after closing the 10 MB file:
196.0 MB before, 173.9 MB after). The editor object itself and, through its fields
(`CodeEditor.vsTextBuffer`, `LanguageServerDecorations.document`), the document lines and the 20 MB
string stay reachable. Removing one root only shows the next; there are four, each of which keeps
the last closed editor until something replaces it:

| Root | Where | State |
|---|---|---|
| The main window's focus scope points at the closed `TextArea` | OpenDevelop | Fixed (`dc61106f8a`): `DisposeTextEditor` clears it. |
| `AutomationProperties.Name` subscriptions in the static `DependencyObjectPropertyDescriptor._propertyMap`, added by `PortableAccessibilityPeerSource` for every published element and pruned only when an accessibility client asks for the tree | LibreWPF | Fixed in `../openavalon/LibreWPF` commit `3a5d7bad7` (local, not published): elements that left the root are forgotten one second after a layout change. |
| `WpfGpuHitTestOwnerMap` holds every visual drawn since the last full frame | LibreWPF | Same commit: owners are held weakly. |
| The macOS input method context: `MacOSTextInputAdapter.s_adapters` -> `CoreTextEditContext` -> `MacImeSupport` -> `TextArea` | AvalonEdit fork | Open. `MacImeSupport.Dispose` exists but nothing calls it; dispose the context when the text area is unloaded and attach again on the next focus. |

Each fix was checked by a heap dump in which its root path was gone and the next one appeared.
With the first three in place the editor is still held by the fourth, so closing the last file
frees nothing more until the AvalonEdit change ships and the LibreWPF commit is published.

The 20 MB string had a second cause, fixed in `dc61106f8a`: every `AvalonTextVersion` linked back
to its predecessor, so the buffer kept all its versions with the text of their edits, the whole
file from the initial load first. Versions link forward only now. Measured with the 10 MB file
open: 197.7 MB, and 176.7 MB after typing one character. Until the first edit the current version
still carries the initial text (improvement 12).

**L3. Roslyn buffers are not released on close (code audit).** `RemoteLanguageService` does not
implement `ILanguageServiceDocumentLifecycle`, so `LanguageServiceRegistry.NotifyDocumentClosed`
does nothing for C# and VB. `buffers` keeps one full string per file ever opened until the solution
closes, and the host keeps unsaved text of a tab closed without saving.

**L4. System fonts are loaded whole into managed memory.** After fallback fonts were touched, five
`byte[]` of 18.5 MB or more (about 92 MB) were reachable from the static
`MS.Internal.Text.TextInterface.FontCollection._systemFontCollection` through `PortableFontData`.
They are never released. This is not an editor leak, but the editor is the usual trigger.

**L5. Pooled buffers.** The 16.7 MB `char[]` buffers from full-text serialization (above) stay in
`ArrayPool` thread-local slots after the document is closed.

Not leaking: AvalonEdit's own subscriptions use weak event managers; the dispose chain
`AvalonEditViewContent.Dispose` -> `CodeEditor.Dispose` unsubscribes its static events, and the
editor count returned to 1 (L2) in every round. The TextMate colorizer subscribes to
`document.Changing/Changed` strongly, which is safe only because OpenDevelop disposes it.
Smaller items from the audit: `OpenLensRenderer.Dispose` can race a queued refresh
(`ObjectDisposedException`), `ParserServiceEntry` keeps the version chain of a closed document
until it leaves a 5-entry cache, and `TextMateGrammarService.caches` keeps a registry for every
theme visited.

## Crashes found while measuring

These were not the subject of the research, but both end the process and both sit on the path a
large file takes.

- **C1. A line longer than 1,048,576 characters.** Opening the 1.25 MB one-line JSON file exits the
  IDE within a second: `PlatformNotSupportedException: Native WPF text integration does not yet
  preserve invalid run length or paragraph input budget`, thrown at
  `PresentationCore/MS/internal/TextFormatting/PortableTextLine.cs:397` (`cp - first > (1 << 20) - length`),
  called from `TextView.BuildVisualLine`. AvalonEdit hands the formatter the whole line.
- **C2. A visible line with six or more tab characters.** `InvalidOperationException: Native text
  operation failed: InvalidArgument` from `ProGPU.Backend.Native.NativeTextParagraphSnapshot.Create`,
  called from `TextView.BuildVisualLine` in the editor's own layout pass. Reduced to a one-line
  file: six tabs followed by `x` ends a fresh instance as soon as the file is opened, as `.txt`,
  `.md` and inside a class in `.cs`. Five tabs and `x`, five tabs alone, and 24 spaces and `x` are
  fine; six tabs alone, seven tabs and `x`, and `x`, six tabs, `y` fail. So it is the number of
  tabs in the line, not their position or the language. The first round met it as "intermittent
  after scroll jumps" because the jump brought such a line into view. After it the error dialog
  fails with the same exception.
  A candidate in the ProGPU native source is the tab branch of the flow-paragraph layout, which
  returns `INVALID_ARGUMENT` when the glyph buffer sized by the requirements call is full
  (`src/ProGPU.Native/src/Text/Interop/progpu_native_text_shaping_interop.cpp:4243`); not verified.
  Not yet checked: whether a normal (not `OD_TEST_MODE`) window of the default size fails too. The
  test window gives the text view 344 px; code indented six levels is common, so a failure in
  every window would have been seen long ago.

Both are unhandled dispatcher exceptions, so unsaved work in other tabs is lost.

## What OpenDevelop adds on top of AvalonEdit

For a small file the editor control itself (rope, lines, height tree, visual lines) is about
0.3 MB and 10-20 ms per keystroke. On top of that:

- LibreWPF and ProGPU: 2.5-3.5 MB of font copies and about 0.5 MB of native text data per tab.
- OpenDevelop: about 0.4 MB of markers, anchors, foldings, outline, tokens and handlers per tab;
  two or three extra copies of the text; and almost all of the per-keystroke CPU (130 ms per key on
  a 39 KB file, seconds on a 1 MB file).

For a large C# file OpenDevelop's part dominates everything: the semantic colorizer, the
diagnostics path and the full-text sends.

## Ranked improvements

Gain and risk are estimates unless a measurement is named.

| # | Improvement | Where | Expected gain | Risk |
|---|---|---|---|---|
| 1 | Cap what one line hands to the formatter. Above a limit (for example 10,000 characters) render the first part and a "line truncated" marker element, or split `VisualLineText` into chunks. Must stay below the 1,048,576 budget. | AvalonEdit | Removes crash C1. Long-line typing from 108-186 ms toward the 20 ms of normal lines; 53 MB of glyph data for 100 long lines drops to a few MB. | Medium: caret, selection and column mapping past the cap. |
| 2 | Look up semantic tokens by line: binary-search the sorted `tokens` array for the line's start offset, then walk only that line's tokens. Read `line.Offset` once. | OpenDevelop | 925 of 1,195 ms of line building on a 1 MB C# file (77%); the 1.1 s keystrokes should fall to about 0.1-0.2 s. | Low. |
| 3 | Share font data between `GlyphTypeface` instances: cache `PortableTextFont` by font URI, face index and simulations instead of per instance; key the CoreText descriptor cache the same way or weakly. | LibreWPF / ProGPU | 2.5-3.5 MB per open tab, and leak L1 (1.2 MB per editor opened, 20-39 MB in one large-file session). | Low to medium: identity of the font snapshot is used for comparing faces. |
| 4 | Same leak, from the editor side: share one `TextFormatter` per formatting mode across all `TextView`s (`TextFormatterFactory`), and cache the bold/italic `Typeface` variants instead of `new Typeface(...)` per token in the TextMate and semantic colorizers and `TextMarkerService`. | AvalonEdit and OpenDevelop | Most of #3 without waiting for a LibreWPF publish run; fewer allocations per rendered line. | Low: formatters are used on the UI thread only. |
| 5 | Make the diagnostics path linear: index old tasks by (type, line, column, file, description) in `SetLiveTasks`; batch `PermanentAnchorService.AddAnchor` or replace the linear `WeakCollection.Add`; cap what is listed (for example the first 1,000 per file, with a count). Do not clear all markers on every text change. | OpenDevelop | 9.3 of 9.7 s per diagnostics pass at 15,738 diagnostics; removes the 141 s freezes of the 10 MB case and most of its 376 MB of render commands. | Low for the index; medium for a cap (the Errors pad shows fewer rows). |
| 6 | One document sync per editor instead of five. A per-document service remembers the `TextDocument.Version` it last sent; renderers ask it to "ensure synced". Skip identical versions in `RemoteLanguageService` and the LSP client, drop the upsert on caret move, compare versions instead of `Document.Text == text`. Then send Roslyn incremental changes. | OpenDevelop | About 5 times fewer full-text copies and IPC sends per typing pause; removes most of the 75 MB of pooled `char[]` buffers and the 130 ms of CPU per keystroke on small files. | Medium: a sync bug shows stale results. |
| 7 | **`git blame` cache done** (`07c5495f30`, see "Allocation while typing with the solution open: results"). Scope the OpenLens refresh broadcast: on a text change refresh only the editing file; refresh other editors on save or when the parse completes. Cache `git blame` per file and HEAD. | OpenDevelop | Per-pause cost no longer grows with the number of open tabs. | Low: reference counts in other files are stale until save. |
| 8 | **Done for size** (see "Large-file mode"); the longest-line threshold and the minimap are not part of it. Large-file mode. Above a size or longest-line threshold switch off semantic tokens, OpenLens, inlay hints, change markers, the minimap and diagnostics listing; keep TextMate. Use a line-level diff or plain replace in `CodeEditor.ReloadDocument` instead of the character-level diff. Tell the user in an info bar. | OpenDevelop | A 10 MB C# file would behave like the 10 MB text file (1.2 s to open, 21-51 ms per key) instead of not becoming idle. | Low: features switch off, nothing changes for normal files. |
| 9 | Release the closed editor: when a view content is disposed and the window's focused element is inside it, clear the focus scope; set `TextArea.Document` to null in `DisposeTextEditor`. | OpenDevelop | Leak L2: up to the whole last document (80 MB for a 10 MB file). | Low. |
| 10 | Implement `ILanguageServiceDocumentLifecycle` in `RemoteLanguageService`: drop the buffer and tell the host to go back to the file on disk. | OpenDevelop | Leak L3: 2 bytes per character per closed file, and correct results after "close without saving". | Medium: host protocol change. |
| 11 | Catch formatter exceptions per visual line in `BuildVisualLine` and render a placeholder line instead of letting the exception reach the dispatcher. | AvalonEdit | C1 and C2 stop ending the process. Does not fix their cause. | Low. |
| 12 | Do not keep the initial text in the VS compatibility buffer: let `AvalonTextChange` hold an `ITextSource` snapshot (the rope shares nodes) instead of a string, or drop old versions nobody holds. | OpenDevelop | 2 bytes per character per open document (20 MB for the 10 MB file). | Low to medium: consumers that read `OldText`/`NewText` late. |
| 13 | Give the undo stack a limit (for example 2,000 groups or a byte budget) and merge consecutive single-character inserts into one group. | OpenDevelop sets the limit; AvalonEdit merges | Bounded growth in long sessions; one reformat of a 1 MB file no longer pins 2 MB. | Low. |
| 14 | TextMate: keep a sparse start-state checkpoint (every 32nd line) outside the 2,000-line token window, redraw only the lines a background batch touched, resolve token styles once when a line is stored, and give each editor its own lock instead of the static `grammarLock`. | AvalonEdit | An edit near the top of a large file no longer re-tokenizes down to the viewport; fewer full redraws while a file loads. Not measured as a hot spot here (31 ms of 1,195). | Low to medium. |
| 15 | Rendering: binary search in `VisualLineTextSource.GetTextRun` and a forward cursor in `ColorizingTransformer.ChangeVisualElements` (both restart at element 0); invalidate only the layer in `InvalidateLayer`. | AvalonEdit | Lines with many tokens; caret and selection changes stop re-running measure. | Low for the search; medium for layer invalidation. |
| 16 | Cache `CanPaste`: do not query the pasteboard on every command requery. | AvalonEdit | 97-150 ms per sample window on the UI thread while typing and opening. | Low. |
| 17 | Minimap: redraw on a timer instead of on every text and scroll event, share the glyph cache, avoid `spans.LastOrDefault` per character. | OpenDevelop | The +87% CPU per keystroke with the minimap on. | Low. |
| 18 | Slimmer line nodes: move the two rarely used `collapsedSections` references of `HeightTreeNode` to a side table. | AvalonEdit | 16 of 144 bytes per line (4 MB on 254,000 lines). | Low. |
| 19 | Search panel: debounce re-search on text change, search the rope instead of `document.Text`, store offsets instead of `Match` objects. | AvalonEdit | Typing with the search panel open in a large file (code audit; not measured). | Low to medium. |
| 20 | Map font files instead of reading them into arrays; load system fallback fonts on demand. | LibreWPF | L4: about 92 MB after fallback fonts are used. | Medium. |
| 21 | Render only what changed: do not replay the whole visual tree, export path geometries again and snapshot every visual's state for each frame. | LibreWPF / ProGPU | About 190 ms of CPU and up to 300 MB of allocation per key in the Profiler captures; 62% of UI-thread time while typing after improvement 2. | High: the core of the renderer; needs its own investigation. |
| 22 | **Done** (ProGPU `f17c5694b`, LibreWPF run 175; `eab0a8bf6` shares unchanged arrays, not published yet). Hit-test allocations: let `GpuHitTestIndex.Build` reuse the previous frame's arrays, and stroke joins add their triangles without a new `PathGeometry` each. | ProGPU | About 18% of the allocation while typing (see "Typing with the solution open"); little CPU. | Low. |
| 23 | Incremental scene pages for LibreWPF: its retained visuals implement `IIncrementalRenderCommandCache`, and either pages carry their hit-test primitives or LibreWPF's input uses WPF's CPU hit test as the WinUI and Avalonia hosts do. | LibreWPF and ProGPU | Most of the whole-scene compile (19% of UI-thread time while typing, about 6-7 ms per key derived from that share) and its `RenderCommand[]` allocation. | High: pointer hit-test correctness; the CPU route reverses a design decision of the ProGPU port. |
| 24 | **Done** (AvalonEdit 6.3.1.132). `FoldingMargin` reuses its `FoldingMarginMarker` elements instead of creating new ones whenever the visual lines change. | AvalonEdit | About 23 fewer elements created, laid out and replayed per key. | Low. |

Suggested order: 2, 5 and 9 are small OpenDevelop changes with the largest measured effect. 1 and
11 need an AvalonEdit publish and remove the crash on long lines. 3 (or 4 as the editor-side
version) removes the largest per-tab cost and the main leak. 6 is the largest structural change
and should follow once 2 and 5 are in.

## Not covered

- Windows and Linux. The font-copy leak is in the macOS CoreText provider; the per-instance copy in
  `GetPortableTextFont` applies wherever the portable text stack is used.
- Split view, word wrap, and the search panel on large files.
- Native memory: physical memory grew by about 16 MB per small tab, of which 4-6 MB is managed.
  The rest (GPU buffers, CoreText) was not broken down: `footprint`, `vmmap` and `dotnet-dump`
  all hang on this process.
- Crash C2 in a normal window, and its cause in the native text code.
- Undo-stack growth over a long session and the change-marker margin in a git repository.
