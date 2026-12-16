# Multiple startup projects

Status (2026-12-16): **implemented, with every project set to Start debugged**; the rest of this note is the original design, kept for the
parts that are not built yet. Where it says that one project is debugged, "Implementation status" is what holds. Visual Studio (VS) is the reference.

## Implementation status

Built (checked against the code, 2026-12-16):

- Model: `ISolution.StartupEntries`, `SetStartupEntries`, `HasMultipleStartupProjects` and `StartupAction`
  (`Start`, `StartWithoutDebugging`, `None`), stored in the solution's per-user preferences under `StartupEntries` as
  `<project key>|<action>` lines in solution order. Removing a project from the solution raises `StartupProjectChanged`.
  Assigning `StartupProject` returns to single mode.
- UI: `StartupProjectsDialog` (Configure Startup Projects): single project, or a grid of project and action for the
  startable projects.
- Run: `DebugCommands.StartMultiple` builds once, then starts the planned steps (`StartupRun.Plan`) one after another in solution order, each
  under the debugger or without it, as it is set; a failing project does not stop the rest. How several programs are debugged:
  [debugging.md](debugging.md), "Several programs at once".
- Joining: `StartupRun.IsStarting` holds only in what the run starts, also when that happens later (an extension's launcher, a device build), and
  until the run is stopped. Only there the debugger service adds a program instead of refusing a second one; it raises no `DebugStarting`
  for it, so a behavior that has to know whether its program was taken also looks at `StartupRun.JoinedCount`.
- One of a kind: Hot Reload goes to the first debugged project that supports it (`StartupRun.ChooseHotReloadProject`); one page is debugged,
  that of the first project that asks (`StartupRun.TryTakePageDebugger`), and the others open in the ordinary browser; one Android app is
  debugged, and another that starts at the same time runs without the debugger. Of several iOS Simulator apps only the first is started.
- Stop ends all. Restart of one of these projects restarts the whole run, with a build (`ProjectSessions.RestartAsync`).
- Toolbar: in multiple mode the launch target menu lists the entries with their actions (read-only) and opens Configure
  Startup Projects; devices and launch profiles are not offered (`LaunchTargetDropDownButton.RefreshMultiple`).
- DevFlow: `od.solution.set-startup-projects` and `od.project-browser.set-startup-project`.

Not built:

- Waiting for each entry to be ready before starting the next (entries start in order, without waiting).
- A refresh when a project's `IsStartable` changes because its debug options were edited (a class library given an external
  program, or a startup project whose program was cleared). `StartupProjectChanged` fires only for a changed startup setting
  or an added or removed project, so the tree and the toolbar keep the old answer until something else refreshes them.
- A marker in the project tree for every non-None entry, with the action. The single startup project is drawn bold; the
  multiple case was not checked in the running IDE.
- A packaged (MSIX) entry started without the debugger is not tracked by Stop (see packaged-winui-launch.md).
- More than one debugged page (`ExternalDebugSessions.Current` as a collection).

What is startable follows `IProject.IsStartable`, not the output type: a class library with an external program or a URL
configured as its start action is startable.

## Today (before Phase 1)

- `ISolution.StartupProject` (single `IProject`, `src/Main/Base/Project/Project/ISolution.cs:72`). Implemented in
  `src/Main/SharpDevelop/Project/Solution.cs:169-205`. Persisted as one GUID under the key `StartupProject` in the solution's
  per-user `Preferences` (`LoadPreferences`/`SavePreferences`, same store as `ActiveConfiguration`).
- If nothing is stored (or the project is gone) it falls back to the **first `IsStartable` project** (`AutoDetectStartupProject`).
  This is why a Client listed before a Server in the `.slnx` became the startup project.
- "Set as Startup Project" already exists: `SetAsStartupProject` (`ProjectNodeCommands.cs`) and
  `SetStartupProjectProjectBrowserCommand` (`ProjectBrowserAddInCommands.cs`); `ProjectNode` draws the startup project bold.
  `LaunchTargetDropDownButton` (toolbar) reads `StartupProject`.
- F5 / Ctrl+F5: `Execute.Run` (`DebugCommands.cs:41`) builds (`BuildBeforeExecute`), then calls exactly one of
  `StartupProject.Start(withDebugger)` / `StartWithHotReload`. Behaviors implement `Start`
  (`AspNetCoreProjectBehavior`, `AndroidDebugProjectBehavior`, `IosSimulatorProjectBehavior`, `WebBehavior`, `WixProject`, default).
- Debugging is singleton-shaped: `SD.Debugger` (`IDebuggerService`) runs one managed session; `ExternalDebugSessions.Current`
  holds one external (browser) session; `AspNetCoreProjectBehavior` pairs the two itself (managed server + browser, or standalone
  Blazor WASM = dev server + browser with no managed debugger). A second `Start` while one runs is declined
  (`DebugStarting` not raised).

## Model

New solution-level setting, stored in the same per-user preferences (the `.suo` equivalent; not in the `.sln`/`.slnx`):

```
StartupMode = Single | Multiple          // default Single (current behaviour)
StartupProject = <guid>                  // used when Single (unchanged key, backward compatible)
StartupProjects = [ { project: <guid>, action: Start | StartWithoutDebugging | None } ... ]   // ordered; used when Multiple
```

API (additive, `ISolution`):

```csharp
enum StartupAction { None, Start, StartWithoutDebugging }
sealed record StartupEntry(IProject Project, StartupAction Action);
bool HasMultipleStartupProjects { get; }
IReadOnlyList<StartupEntry> StartupProjectsConfiguration { get; }   // Single => one entry (StartupProject, Start)
void SetStartupProjects(IEnumerable<StartupEntry> entries);          // switches to Multiple
event EventHandler StartupProjectChanged;                            // reused for both modes
```

Rules:
- `StartupProject` keeps its meaning (the primary/first non-None entry) so existing callers (profiler, Android/iOS menus,
  PackageManagement `EnvDTE`, DevFlow) are unchanged; only `Execute` and the toolbar learn about the list.
- Order is the solution project order, as in VS; a project removed from the solution is dropped from the list; an empty
  effective list falls back to auto-detect.
- Only `IsStartable` projects are offered.
- Auto-detect improvement (small, independent): prefer the first startable project that is not referenced by another startable
  project (a Server hosting a Client wins over a Client listed first).
- Per-project action *None* means not started. The per-entry "Start" vs "Start without debugging" is honoured; F5 vs Ctrl+F5
  overrides as VS does: Ctrl+F5 runs every non-None entry without debugging, F5 uses each entry's action.

## UI

- **Solution Properties** page (Tools/Solution context menu > Properties, VS "Common Properties > Configure Startup Projects"):
  radio *Current selection / Single startup project (combo) / Multiple startup projects* plus a grid of
  `Project | Action (Start, Start without debugging, None)`. Written through `SetStartupProjects`. A new `ISolution`-scoped
  option panel; to be located/added in the existing dialog infrastructure (no solution-level options page exists today).
- **Set as Startup Project** (existing project context menu): switches to Single mode and sets `StartupProject`.
  Add **Debug > Start new instance / Start without debugging** on the project node as VS does (runs just that project once,
  does not change the setting).
- Toolbar `LaunchTargetDropDownButton`: in Multiple mode shows "Multiple Startup Projects" and keeps its own device/profile
  menus disabled; project-bold marker in the tree applies to every non-None entry.
- DevFlow: add `od.solution.startup-projects.get/set` so integration tests can configure it.

## Starting several debuggees

`Execute.Run` builds once (existing `BuildBeforeExecute`; whole solution build already covers every project), then:

1. Take entries with action != None in order. Single mode: one entry, identical to today.
2. Start them **sequentially, awaiting each entry's "started" signal** (managed debugger `DebugStarted`, or process started /
   URL ready for non-debug runs) before the next, so ports and dev-server proxies do not race. Failures are reported to the
   Debug output category and do not abort the others (VS behaviour); the entry is marked failed.
3. Because `SD.Debugger` and `ExternalDebugSessions.Current` are single, multiple *debugged* entries need the real work:
   - **Phase 1 (smallest shippable):** at most one entry may use the managed debugger; every other entry runs without
     debugging (own process, output tab, tracked for Stop). The settings page and F5 warn "only one project can be debugged;
     others start without debugging" when two entries say Start. Covers the key scenarios: standalone Blazor WASM
     (dev server + browser session, no managed debugger) plus an API server under the managed debugger; hosted Blazor
     (one startup project) unchanged.
   - **Phase 2:** make `IDebuggerService` multi-session (list of sessions, per-session threads/stack/locals pad scoping, a
     "debugged process" selector in Debug toolbar, breakpoints bound per session) and turn `ExternalDebugSessions.Current` into
     a collection. This touches the Debugger.AddIn (`WindowsDebugger`, SharpDbg adapter lifetime), Debug pads, and
     Run/Continue/Step routing (`HandlesExecutionCommands`) and is deliberately out of the first change.
   - Browser debug session for an ASP.NET project stays owned by `AspNetCoreProjectBehavior`: in Phase 1 it is the one
     "external" session; it only registers if no other entry already owns it, otherwise that entry opens the browser without
     attaching.
4. A small `StartupRun` object records the started entries (their `Process` / debug session handle) for Stop.

`IProject.Start(bool)` stays the extension point; behaviors get no new members in Phase 1. Entries needing a handle for Stop
use an optional new `IStartedProjectHandle IProject.StartTracked(bool debug)` default-implemented on top of `Start` (null handle
= cannot be stopped individually; falls back to process-tree kill of the child processes the behavior spawned).

## Stop

- Stop Debugging (Shift+F5) ends the managed session, the external session, and every non-debugged process/dev-server started
  by the current `StartupRun`, as VS stops all startup projects together. Existing coupling stays: stopping the managed
  debugger stops its page session (`OnPageDebugStopped`), stopping a standalone Blazor session stops its dev server + browser.
- Process of a non-debugged entry exiting on its own does not stop the others.
- Stop must be idempotent and enabled while any entry runs, so `IsEnabled` of the stop command checks `StartupRun.IsActive`
  in addition to `SD.Debugger.IsDebugging` / `ExternalDebugSessions.Current`.
- Restart (Ctrl+Shift+F5) = Stop + Execute with the same configuration.

## Persistence and migration

- Existing `StartupProject` key is untouched; `StartupMode` absent => Single. Downgrade-safe.
- Unit tests: `Solution` round trip, project removal pruning, Single <-> Multiple, auto-detect "not referenced" rule.
  Integration (one method at a time, per `TESTING.md`): standalone Blazor WASM + API under F5; Stop kills both.

## Open questions for review

1. Is Phase 1 (one managed debuggee, others run undebugged) acceptable for the first change, with the multi-session debugger
   as a separate later effort?
2. Should the "unreferenced project wins" auto-detect fix ship first, as its own small commit (it fixes the Client-first case
   without any UI)?
3. Sequential start with readiness waits (proposed) vs. VS's fire-all-at-once.
4. Does the Solution Properties page belong in the existing Options dialog infrastructure or as a new dialog opened from the
   solution node (VS style)?
