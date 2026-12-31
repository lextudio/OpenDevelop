# Debugging migration plan

For ordinary C# Hot Reload / Edit and Continue under SharpDbg, see
[C# Edit and Continue](csharp-edit-and-continue.md).

For the current iOS Simulator and Android debugging work, see
[Mobile debugging: status and remaining work](debugging-mobile.md).

**Status update (2026-10-01): an x86 native-host debug session intermittently
hangs. Two SharpDbg Launch-mode bugs were found and fixed; the harness's
"stopped never arrives" turned out to be a harness bug.** The investigation
notes further down are kept as written, but read them with this summary:

1. *Resume gave up too early* - see "Cause of the intermittent IDE failure"
   just below.
2. *Attach raced the debuggee.* dbgshim's `RegisterForRuntimeStartup` holds
   the runtime only while its callback runs. `ClrDebugExtensions.OnRuntimeStartup`
   just completed a `TaskCompletionSource` and returned, and `Initialize` /
   `SetManagedHandler` / `DebugActiveProcess` ran afterwards on another thread
   - by then the runtime was already running, so a host that loads its library
   quickly could execute the breakpoint line before anything was bound (arm64
   harness: the program printed `result 41` and exited, 1 run in 3).
   `Automatic` now takes an `onStartup` callback, and both Launch
   (`PerformLaunch`) and Attach (`PerformAttach`) attach inside it through
   `ManagedDebugger.AttachAtRuntimeStartup`.
3. *The harness* read the adapter's stdout with `BeginOutputReadLine`. DAP
   messages carry no trailing newline, so the last message - the `stopped`
   event - sat in the line reader forever. `Invoke-DapLaunchRaw.ps1` pumps raw
   characters instead. With that harness and both fixes: x86 15/15, arm64
   15/15. The "deterministic failure" and the `OnStopped2` theory below are
   therefore void.

`DebuggerIntegrationTests.ClassLibrary_NativeStartProgramLoadingRuntimeLate_HitsLibraryBreakpoint(hostArchitecture: "x86")`
(the issue #14 regression, a native host that loads a class library late
through hostfxr) fails intermittently. The debuggee is the *native host*, and
the failure is not an assertion mismatch - the session never gets going. The
debuggee's own output says it is stuck before any user code runs:

```text
> NativeHost-x86.exe is a native program; debugging starts once it loads the .NET runtime.
NativeHost: native startup
The runtime has been configured to pause during startup and is awaiting a
Diagnostics IPC ResumeStartup command from a Diagnostic Port.
DOTNET_DiagnosticPorts=""
DOTNET_DefaultDiagnosticPortSuspend=1
Still waiting for NativeHost-x86.exe to load the .NET runtime. ...
```

**Cause of the intermittent IDE failure (found 2026-10-01).** In Launch mode
SharpDbg starts the debuggee with `DOTNET_DefaultDiagnosticPortSuspend=1` and
then `ClrDebugExtensions.Automatic` calls
`DiagnosticClientHelper.DiagnosticClientResumeRuntime`, which retried
`ResumeRuntime` only 5 times (50+100+200+400+800 ms, ~1.5s in all) before
giving up. A native host only opens the diagnostic port once it loads the
runtime through hostfxr, and an x86 host under a full test-class run can take
longer than 1.5s to get there - so the resume was never sent and the runtime
stayed parked on "awaiting ResumeStartup", exactly the output above. The fix
(in the `sharpdbg` checkout, `DiagnosticClientHelper.cs`) keeps retrying with a
backoff capped at 500 ms for as long as the debuggee process is alive. The
`Automatic` 5s wait for the runtime-startup callback starts only after the
resume succeeds, so it needs no change.

`Still waiting` is the notice `DapSession.ConfigurationDoneAsync` emits after
30s, so the runtime is still suspended when that prints. The test's 60s budget
then expires. Measured rate: three full-class runs gave 14/14, **13/14**,
14/14, while running that one theory in isolation gave 3/3. So roughly one run
in three, and never alone - it is timing- or interaction-dependent, not
deterministic. arm64 and x64 native hosts, and the managed-app theory, passed
in every run.

**Why there was no adapter evidence at all: the adapter logs nothing unless
asked.** `SharpDbg.Cli/Arguments.cs` accepts `--engineLogging=<path>`, and
`SharpDbg.Cli/Program.cs` only opens the writer when that argument is present
(`if (!string.IsNullOrEmpty(logPath))`). `DapSession.LaunchAdapter` passed
only `--interpreter=vscode`, so a session that went quiet produced no adapter
diagnostics whatsoever - not because they were missed, but because none were
written. `DapSession` now passes `--engineLogging` per session, writes to
`%TEMP%\OpenDevelop-DebugAdapter\sharpdbg-<timestamp>-pid<n>.log`, quotes the
tail in two places where a session fails or stalls (adapter death, and the
Launch-mode 30s notice), deletes the file when the session ends without
incident, and sweeps anything older than a day - `CleanupSession` does not run
when the IDE is killed outright, which is exactly how a test run ends, so
without the sweep a hard kill leaks one file per session.

**A 20-second harness for this class of problem** (much faster than the
~8 minute IDE class run) lives at
`%TEMP%\opencode\sharpdbg-repro\Invoke-DapLaunch.ps1`. It drives
`AddIns\Debugger\SharpDbg.Cli.dll` - the adapter the IDE actually loads, not
the one in the submodule's own output - through the same request sequence
`DapSession` sends (`initialize` with `adapterID: "sharpdbg"`, `launch` with
`env`, `setBreakpoints`, `setExceptionBreakpoints` with `user-unhandled`,
`configurationDone`; note there is no `justMyCode` on the `launch`), with
`--engineLogging` on, and prints the full DAP trace plus the engine log. Build
the fixture the same way the test does: `native_host.c` comes out of the test's
own `NativeHostSource` literal, compiled per architecture, against an AnyCPU
library so one build serves all three.

That harness reproduces a **deterministic, always-happens** failure in Launch
mode, for x86 *and* arm64, with both the debug and the release adapter build:

```text
Breakpoint bound at AddIn.cs:9 -> resolved to line 9, IL offset 5 in method 0x6000001
Event: BreakpointCorDebugManagedCallbackEventArgs
<nothing at all for the rest of the run>
```

The breakpoint **fires** - a bound breakpoint only fires once its IL offset has
actually executed - and the debuggee never prints its result line, so it is
parked on the breakpoint. `configurationDone` returns **success**, so
`ClrDebugExtensions.Automatic` completed: `RegisterForRuntimeStartup`
succeeded, the runtime-startup callback arrived, and its 5s wait was satisfied.
`OnStopped2` is subscribed once from `DebugAdapter.SubscribeToDebuggerEvents`
and `_debugger` is constructed once, so it cannot be null. The only missing
piece is that the DAP `stopped` event never reaches the client, and the
adapter says nothing about it.

Two conclusions here are **negative findings worth keeping**, because both
cost real time:

- **A stack dump's silence is not evidence.** `AsyncStepper.TryHandleBreakpoint`
  opens with `using (await _lock2.LockAsync())` on a non-reentrant
  `NeoSmart.AsyncLock` that is also taken *synchronously* at
  `AsyncStepper.cs:582` and `:594`, so a sync-over-async deadlock looked like
  the obvious culprit. `dotnet-stack report` shows no `AsyncStepper` frame and
  appears to refute it - but a **suspended `async Task` state machine lives on
  the heap and is invisible to a thread-stack dump**. Use
  `dotnet-dump collect` + `dumpasync`; it lists suspended async methods
  (`dumpstack` is WinDbg, not SOS - SOS spells it `clrstack`, and `clrstack -a`
  only walks the *current* thread).
- **The diagnostic-port resume is not the trigger, at least in isolation.** Run
  directly, the runtime starts normally every time - `System.Private.CoreLib`
  loads, the breakpoint binds - and `awaiting ResumeStartup` never appears.
  Repeating the harness with the adapter environment the IDE gives it
  (`DOTNET_ROOT`/`DOTNET_HOST_PATH` set, `DOTNET_ROOT*` cleared, exactly what
  `DapSession.UseDotNetHost` does) changes nothing. So the visible "awaiting
  ResumeStartup" in the IDE is a *symptom* of the same wedge, not its cause.

`dumpasync` on a wedged adapter shows the managed event pump **idle again**
(`ManagedDebugger+<ProcessRuntimeEventQueue>d__77` awaiting), with no
`AsyncStepper` async frame at all: the breakpoint handler ran to completion,
raised nothing, and logged nothing - the `catch` in `ManagedDebugger.OnAnyEvent`
that would log `Error handling event ...` never fired. So the remaining gap is
between `OnStopped2.Invoke` and the client receiving the event, and pinning it
down needs one log line inside SharpDbg's `OnStopped2` lambda around
`Protocol.SendEvent`.

**None of this is proven to be the IDE's x86 failure**, and the two are kept
separate on purpose. What they share is: Launch mode, the debuggee stopped on a
breakpoint that did fire, the client never told, and the adapter's event pump
silent. Attach mode behaves correctly in both - and that is the most useful
lead, because it is the one variable the harness and the IDE were not sharing
before it was found.

Fixing this means editing the `sharpdbg` checkout (`../sharpdbg`), and that has a
process cost worth stating: the pinned revision `93b25ac` is not on any remote
branch (`origin/main` is a single squashed root commit from 2026-08-05, and
`93b25ac` is 2026-09-15), so a fix means a new branch, a push, and a submodule
pointer bump here.

Also note that the "sharpdbg submodule and bundling" section below still says
to build `SharpDbg.Cli` only "if `SharpDbg.Cli.dll` is missing". That gate is
wrong and was removed: it froze each configuration at its first build, so a
Release payload kept a two-week-old adapter that still ran native hosts like
managed apps. The adapter is now built on every build; `dotnet build` is
incremental, so an unchanged adapter costs a no-op.

---

**Status update (2026-07-26): the DAP-backed engine itself is in place.**
The plan below originally called for a separate
`DapDebugger.AddIn` skeleton alongside the legacy `Debugger.AddIn`. In practice
the migration was done in place instead: `Debugger.AddIn`'s `WindowsDebugger`
now talks DAP directly (`Service/Dap/DapSession.cs`), `Debugger.Core` (ICorDebug)
is no longer referenced, and the standalone `DapDebugger.AddIn` project has been
removed - `OpenDevelop.Mvp.slnx` now builds `Debugger.AddIn.csproj` directly.
Known gaps versus the old ICorDebug engine: thread priority, per-frame module/argument
display toggles, Class Browser integration for the debuggee's loaded modules,
and the ObjectGraph visualizer (no live-object identity/cycle data over DAP).
Attach to process, Set Next Statement (DAP `gotoTargets`/`goto`) and Run to Cursor (a temporary breakpoint,
`RunToCursorCommand`) were gaps at first and have since been implemented.
The rest of this document is kept for historical background.

## Several programs at once

`WindowsDebugger` keeps a `DebugTarget` for every program it debugs. Each has a `DapSession`, and so an adapter process, of its own; they know
nothing of each other.

- **Stopping one stops all**, as in Visual Studio (Options > Debugging > Break all programs when one of them stops, `BreakAllProcesses`, on
  by default; off, the others run on, which a distributed app's health checks may need). `HandleStoppedAsync` sends `pause` to every other
  running program and marks it `BreakAllRequested`; its stop then only sets `PausedWithOthers`, without taking the focus. Continue goes on with
  the current program and those paused with it; Step moves only the current one.
- **Starting.** `Start` and the other commands of the IDE refuse a second program, except while a run of several startup projects starts them
  (`StartupRun.IsStarting`, see [multiple-startup-projects.md](multiple-startup-projects.md)). `IDebuggerService.StartProcessAsync` (used by
  `ProjectSessions`, for example for the services of an Aspire app) and Attach add one to those being debugged. A project's context menu has
  Debug > Start New Instance and Step Into New Instance, which build the project and start it as one more program inside a `StartupRun`; Step
  Into sets Break at Beginning, which the suspended-attach launch passes to SharpDbg as `stopAtEntry` on `attach`.
- **The current program.** The pads, the line marker, Continue and Step belong to one, `CurrentTarget`; the static `CurrentSession`,
  `CurrentThread` and `CurrentStackFrame` are its. `DebugFocus` decides which: the first; then one that stops while the current one runs. A
  program that is stopped, or was stepped less than a second ago, keeps its place, and one that stops meanwhile waits until it runs on. The
  Processes window lists them all, and a double click there chooses; so does the list on the Debug toolbar, shown while there are several.
- **Breakpoints** go to every program. Each adapter has its own ids and its own answer, kept in `DebugTarget.Breakpoints`; a breakpoint is shown
  as bound when one program has bound it.
- **Events.** `DebugStarting`, `DebugStarted` and `DebugStopped` mean the first program and the last. `IsProcessRunning` is the current one's.
- **Stop** ends all, Restart a program the IDE started itself; for one of `ProjectSessions` or of several startup projects it restarts the whole run.
- **Hot Reload** follows one program, the one started with it.

Tests: `DebugFocusTests`, and `TwoPrograms_AreDebuggedAtOnce_AndTheWindowsFollowOne`,
`StepIntoNewInstance_StopsAtItsEntry_AndPausesTheOtherProgram` and `MultipleStartupProjectsIntegrationTests` in the IDE.

## Session commands

- **Reattach to Process** (Debug menu, Shift+Alt+P). Attach stores the process's id, name and program file (`Debugger.LastAttachedProcess`).
  Reattach takes that process while it runs, otherwise the one running process with that name and program file; with several (programs run by
  the dotnet host all share its name) it opens the Attach dialog, and with none it says so.
- **Save Dump As** (Debug menu) writes a full heap dump of the current program through the diagnostics IPC (`DiagnosticsClient.WriteDumpAsync`),
  which works while the debugger holds it stopped; it stays stopped.
- **Force Run to Cursor** (editor context menu, Ctrl+Alt+F10). Run to Cursor stops at a breakpoint on the way, as in Visual Studio; the forced
  one continues past each breakpoint stop until the program reaches the line, then clears the temporary breakpoint.
- **Run console programs in the Terminal** (Options > Debugging, on by default; off in test mode, where the journeys read the output in the Debug window). A console program (PE subsystem `WindowsCui`) the IDE starts
  is started in a Terminal window instead, through `ITerminalHost.StartProgramAsync`, so it has a real terminal for its input; it waits
  suspended there as usual (`DOTNET_DefaultDiagnosticPortSuspend`) and the session attaches to the process id the terminal reports. The
  terminal starts with the IDE's environment, so `DapSession.TerminalEnvironment` passes what differs, and an empty value for variables the
  program must not have. Run Without Debugging does the same on macOS and Linux (`WindowsDebugger.CreateTerminalRequest`), where a program
  has no console window of its own; on Windows it keeps the console window, which waits for a key (`KeepConsoleOpen`).
- **Without processes** (a browser): a registered `IProgramProcessStarter` runs the adapter. Its `IProgramProcess.ProcessId` is null, so F5
  sends `launch` instead of attaching to a program started suspended. If that object is an `ITerminalProcessStarter` too, a console program
  gets its Terminal window first (`TerminalLaunchRequest.Starter`), then `launch` is sent. Such an application turns the options on or off
  that make no sense there (`Debugger.HotReload.Enabled`, `Debugger.RunConsoleProgramsInTerminal`).

Tests: `ForceRunToCursor_PassesTheBreakpointsOnTheWay`, `SaveDump_WritesTheStoppedProgram_WhichStaysStopped`,
`Reattach_FindsTheProgramAgain_OnceItRunsAgain`, `AConsoleProgram_RunsInTheTerminal_WhichTakesItsInput`; `TerminalEnvironment_*` in
`RemoteDapSessionTests`.

## Return values, object IDs, threads

These use extensions of SharpDbg; the IDE offers each only when the adapter reports the capability.

- **Return values.** After a step the adapter adds a scope with the presentation hint `returnValue`: what the calls of the step returned. The
  Locals window lists it first (`Program.Add returned`); `$ReturnValue` and `$ReturnValue1`... name the values in expressions.
- **Object IDs** (`supportsObjectIds`). *Make Object ID* on a value sends `createObjectId`; the object is then `$1` in any expression wherever the
  program stops, and its value ends in ` {$1}`, which is how the IDE knows to offer *Delete Object ID*. Only objects have an identity, not structs.
- **Frozen threads** (`supportsFreezeThreads`). *Freeze* and *Thaw* in the Threads window send `setThreadsFrozen`; a frozen thread stays suspended
  while the others run. A step of a frozen thread is refused, with the adapter's message in the Debug output.
- **Flagged threads** (IDE-only, no adapter request). The Flag column's check box, or *Flag* and *Unflag* in the Threads window's context
  menu, marks threads to find them again; *Show Flagged Threads Only* lists only those. Flags belong to the session (a new one starts with
  none) and stay across stops while the thread lives. Adapters without `supportsFreezeThreads` get a menu with only *Flag* and *Unflag*.
- **Switching threads.** `WindowsDebugger.SwitchToThreadAsync` makes a thread the one the windows show and the steps go on in.
- **Parallel Stacks** (`ParallelStackNode.Build`) merges the stacks of all threads from the outermost call on; `ParallelStacksPanel` lays them
  out. It asks for every thread's stack, so it refreshes only while it is seen.

- **Parallel Watch** (`Pads/ParallelWatchPad.cs`) evaluates its expressions in every call of the current method, on all threads, one after the other:
  a row for each call, a column for each expression. The calls are matched as in Parallel Stacks, by name and file.
- **Memory** (`Pads/MemoryPad.cs`) sends `readMemory` and `writeMemory`. An address (`0x...`) is used as it is; any other text is evaluated, and
  the result's `memoryReference` is where the object is. Rows that changed since the last stop are bold. An edit must keep the row's number of
  bytes, and only the changed ones are written.
- **Registers** (`Pads/RegistersPad.cs`) asks for the frame's `scopes` with `registers: true`, SharpDbg's own addition, so the Locals window and
  other clients do not get that scope. The top frame also has the vector and floating point control registers (`V0`-`V31` on ARM64,
  `XMM0`-`XMM15` on x64, none on x86); a vector's tooltip has it as doubles, floats and integers.
- **Snapshot points** (`supportsSnapshots`). A breakpoint with *Snapshot* set (`BreakpointBookmark.TakesSnapshot`, or *Insert Snapshot Point* in the
  editor) is sent with `snapshot: true`. The adapter then answers a hit with a `snapshotTaken` event, holding the call stack and two levels of
  variables, and the program runs on. `Snapshots` keeps the last 1000 until debugging is started again, `Pads/SnapshotsPad.cs` shows them.
  A snapshot point may take at most N snapshots in a session (`snapshotLimit`) and record expressions besides the variables
  (`snapshotExpressions`, shown first).
- **Breakpoint rules** (`supportsBreakpointRules`, SharpDbg's own extension). The breakpoint editor adds: *Filter* (Visual Studio syntax:
  `ThreadId`, `ThreadName`, `ProcessId`, `ProcessName`, `MachineName` with `=`/`!=`, `&`, `||`, `!`), sent as `filter`; *Wait for*, a
  breakpoint that stays inactive until another one has been hit in the session, sent as `waitFor` naming the other's `key`
  (`BreakpointBookmark.EnsureKey`); *Temporary*, which the IDE removes once it has stopped the program; and *Labels*, which only the
  Breakpoints window uses (a column and its search box). An adapter without the capability gets none of the rules, and the Output
  window says so. *Export Breakpoints* / *Import Breakpoints* on the Breakpoints window's toolbar write and read `BreakpointFile`'s
  JSON, with paths relative to the file's folder; an import adds only breakpoints whose line (or statement) has none.
- **Exceptions by module.** A row of Tools > Options > Debugging > Exceptions may name modules (`MyApp.*, !System.*`). Its types then
  stop only when thrown in a matching module, and they are sent as a `filterOptions` entry of the `all` filter with `modules`
  (`ExceptionBreakpointFilters.ModuleOptions`); the rows without modules form the filter's condition as before.
- **Dumps** (Debug > Debug Memory Dump, `WindowsDebugger.OpenDumpAsync`): `launch` with `dumpPath` instead of a program, and with
  `moduleSearchPaths` (the open solution's output folders and the dump's own) for assemblies that are no longer where the process had
  them. An assembly is only used when it is the very build of the dump. The session is stopped from the start, at the thread with the
  exception; everything that reads works as for a live program, and what would run or change it (a step, a property, an edit) is refused
  with a message. A dump can only be opened on the operating system and architecture it is from, with its runtime version installed or
  beside the app, and needs the heap (`DOTNET_DbgMiniDumpType=2` or more) to show objects.
- **Visual Basic.** In a frame of a Visual Basic module the adapter evaluates expressions as Visual Basic (`numbers(1)`, `name Is Nothing`), in every
  window that takes one. Values are still shown as in C# (`true`, `null`), and `Static` locals are not listed.
- **Disassembly** (`Pads/DisassemblyPad.cs`) sends `disassemble` with the frame's `instructionPointerReference`. The adapter disassembles the
  frame's method with Capstone, whose native library exists for Windows, macOS and glibc Linux. While the window has the keyboard
  focus, *Step Into* and *Step Over* send `granularity: "instruction"`, and a stop leaves the focus there. A click on the margin, or *Toggle Breakpoint*,
  sets a breakpoint on an instruction (`setInstructionBreakpoints`). These breakpoints belong to one run: they are not saved, and Restart drops
  them, because the addresses change. *Step Out* stays as it is. The key of
  *Toggle Breakpoint* needs an open source editor, as the command does; the margin does not. An adapter without `supportsInstructionBreakpoints` offers no such breakpoints.

Tests: `ParallelStacksTests`, and `MemoryRowTests`, `MemoryAndRegisters_ShowTheProgramsState_AndMemoryCanBeChanged`, `ReturnValueAndObjectId_ShowInTheLocalsWindow`,
`ParallelStacks_GroupThreads_AndAThreadCanBeFrozenAndSwitchedTo`, `FlaggedThreads_StayFlagged_AndCanBeShownAlone`, `ParallelWatch_EvaluatesInEveryCallOfTheCurrentMethod`,
`Disassembly_ShowsTheMethodOfTheSelectedFrame_WithItsSource`, `Disassembly_StepsByInstruction_AndStopsAtABreakpointOnOne` and `VisualBasicProgram_EvaluatesVisualBasicExpressions` in the IDE.

## Values and unreachable code in the editor

While the program is stopped, `InlineDebugInfo` shows in the method of the selected frame:

- after each line, up to the current statement, the values of the locals, parameters, fields and auto-properties it uses, orange when they
  changed since the last stop;
- in gray, the lines this call cannot reach any more: before the current statement unless a loop leads back, the other branches it did not take,
  and what follows a `return` or a `throw`. `catch` and `finally` blocks, lambdas and local functions stay as they are.

`StoppedMethod` works both out from the syntax alone (C# and Visual Basic; fading only in C#), because the IDE process has no Roslyn workspace and
the answer must not wait for the language server. So a condition is never judged, except a literal `while (true)` or `for (;;)`. Members are looked up only
in the type's part in that file, and a property with a body is never read. A method with `#if` is not faded. Both can be turned off in Tools > Options > Debugging.

`ValueHistory` keeps what each value was at the last stop it was seen at. The Locals, Autos, Watch and QuickWatch windows and the data tips use the same
history to show a changed value in red.

Tests: `StoppedMethodTests`, `ValueHistoryTests`, `InlineInfo_ShowsTheValuesAfterTheLines_AndFadesWhatWillNotRun`.

Pinned data tips (`Tooltips/PinnedDataTips.cs`) stay at the end of their lines and are read again at each stop. Each has a comment button
(✎): the text typed under it is kept with the tip in the solution's preferences (a fourth, escaped part of the entry; entries without one still
read) and shown under the tip in italics; an empty comment takes it away. `PinnedDataTips_StayOnTheirLines_AndFollowEachStop` and
`PinnedDataTipFormatTests` cover them.

## SharpDbg visualizers and regression coverage

The WPF Debugger add-in has these DAP-backed visualizers:

- **Text visualizer** for a non-empty scalar value.
- **XML visualizer** for a scalar whose adapter-rendered value begins with XML
  (the opening/closing DAP string quotes are removed before it is shown with XML
  syntax highlighting).
- **HTML visualizer** for a string that starts with an HTML doctype or element. It shows the text highlighted; *Open in browser* writes the
  page to a file in the temporary folder and opens that, because the IDE has no browser control.
- **JSON visualizer** for a string that is a JSON object or array (tree and formatted text), and **Image visualizer** for a `byte[]`.
- **Collection visualizer** for any DAP variable with a
  `variablesReference`; it shows the adapter's immediate children as Name,
  Value and Type rows. DAP cannot reliably distinguish a collection from an
  arbitrary expandable object, so this availability rule is deliberately broad.

`ObjectGraphVisualizer` is intentionally not compiled or registered. The old
implementation depended on ICorDebug object identity/address information to
walk cycles; standard DAP, including SharpDbg, does not expose an equivalent.
It must remain documented as unsupported unless SharpDbg gains an explicit
extension that provides stable object identity.

`DebuggerIntegrationTests.SharpDbgVisualizers_OfferAndRenderTextXmlAndCollectionValues`
is the end-to-end regression test. It starts the real bundled SharpDbg adapter,
stops `DebugTestApp` at a deterministic breakpoint, obtains the real
`ValueNode.VisualizerCommands`, and invokes the production command for each
visualizer. The DevFlow probe schedules inspection while the command's real
`ShowDialog()` modal loop is running, records the actual WPF window content,
then closes it. It asserts text content, XML syntax highlighting, and the two
DAP collection rows; this prevents an `evaluate`-only test from being mistaken
for visualizer coverage.

OpenDevelop should not port the SharpDevelop debugger engine as-is. The old
SharpDevelop addin is useful as a workbench integration reference, but its engine
is a Windows-era managed debugger built around CorDebug wrappers and WinForms UI.
The OpenDevelop target is a modern, cross-platform .NET SDK IDE, so the debugger
backend should be Debug Adapter Protocol (DAP), with `sharpdbg` bundled by
default.

## External-frame decompilation and the Eval console (SharpIDE v0.1.32 parity)

Two SharpIDE v0.1.32 features (2026-10-25) that OpenDevelop already has most of the groundwork
for. This note records what exists, the small gap on each side, and the tests that pin them.
The decompiler is described in `decompiler.md`.

**Changed on 2026-12-24:** ILSpyAddIn, whose part in this section is history, was replaced by the decompiler add-in. The seam
(`IDecompiledSourceNavigator`) is the same; its implementation is now `AssemblyProjects/DecompiledCodeNavigator.cs`, which shows a real file
instead of an `ilspy://` document.

### 1. Opening an external (decompiled) stack frame

Goal: with "Show External Code" on, double-clicking a call-stack frame that has no source (a
framework or NuGet frame without a PDB) opens the decompiled type in the ILSpy document tab and
puts the caret on the statement the frame is executing, instead of doing nothing.

#### What already exists

- `SharpDbg` returns external frames from `stackTrace` unresolved (no `source`,
  `presentationHint: subtle`, `isResolved: false`). The custom request `resolveStackFrame`
  (`ResolveStackFrameRequest.cs`) generates a decompiled PDB for the module on demand and answers
  with the frame again, now carrying `decompiledSourceInfo { typeFullName, assembly { assemblyPath,
  mvid }, callingUserCodeAssemblyPath }`. `decompiledSourceInfo` is null when no user-code
  assembly is on the physical caller chain.
- `instructionPointerReference` on every frame is `"0x" + methodToken + "+0x" + ilOffset`
  (`ManagedDebugger_RequestHandlers.cs`), but `methodToken` is an ICorDebugSharp `mdMethodDef`, so
  the string actually reads `0xmdMethodDef { Rid = 702, Type = mdtMethodDef, Value = 100663998,
  IsNil = False }+0x4` (offset decimal). That is an adapter formatting quirk; `DapSession` parses
  both this and the plain `0x<token>+0x<offset>` shape. It is the only place the method token and IL
  offset reach the client.
- `resolveStackFrame` answers with the adapter's own virtual `source.path`
  (`decompiled/<asm>/<mvid>/<asm>/<Type>.cs`) and line, **and** a PascalCase `DecompiledSourceInfo`
  object nested under the camelCase `decompiledSourceInfo`; the client reads both spellings and must
  test for `decompiledSourceInfo` before it trusts `source.path`.
- `DapSession.GetStackFramesAsync` already reads `presentationHint` (`IsExternalCode`) and the
  call-stack pad already hides external frames unless `ShowExternalCode` is set.
- ILSpyAddIn decompiles a type with `ILSpyDecompilerService.DecompileType` and keeps
  `DecompiledTypeResult.DebugSymbols` (`MethodDefToken` + IL-offset sequence points mapped to
  lines of **our** decompiled text). `NavigateToDecompiledEntityService` opens/reuses the
  `DecompiledViewContent` for an `ilspy://` virtual file.

#### The gap

`DapSession` never sends `resolveStackFrame`, ignores `decompiledSourceInfo` and
`instructionPointerReference`, and `CallStackPadViewModel` double-click returns early for a frame
without `FilePath`. Debugger.AddIn does not reference ILSpyAddIn, so it needs a seam.

#### Design

1. `DapStackFrameInfo` gains `IsResolved`, `InstructionPointerReference`, `MethodToken`,
   `ILOffset` and `DecompiledSource` (`AssemblyPath`, `TypeFullName`).
2. `DapSession.ResolveStackFrameAsync(frame)` sends `resolveStackFrame` and returns the refreshed
   `DapStackFrameInfo`. An error response (`success: false`) is thrown as
   `InvalidOperationException`; `WindowsDebugger.OpenFrameAsync` catches it, logs it, still makes the
   frame the active one and reports `Resolved = false` with nothing opened.
3. Seam in Base: `ICSharpCode.SharpDevelop.Debugging.IDecompiledSourceNavigator`
   (`Task<bool> NavigateAsync(string assemblyPath, string typeFullName, int methodToken, int
   ilOffset)`), built from the AddInTree path `/SharpDevelop/Services/DecompiledSourceNavigator`.
   ILSpyAddIn registers the implementation.
4. The ILSpy implementation takes the top-level type of `typeFullName` (text before the first
   `+`; nested types live in their declaring type's document), opens the document through
   `NavigateToDecompiledEntityService` and awaits its `DecompilationTask`. `DecompiledViewContent`
   keeps the `DebugSymbols` of its own decompile (so the type is decompiled once), the navigator
   finds the entry whose `MethodDefToken == methodToken` and the sequence point containing
   `ilOffset`, and jumps there. (`SD.ParserService.Parse` does not return an
   `ILSpyParseInformation` for these virtual files in the current host, so `ILSpySymbolSource`'s
   route is not used.) When no
   sequence point matches it falls back to the start of the method; when the method is missing it
   leaves the caret at the type.
5. `WindowsDebugger.OpenFrame(frame)` is the shared path for the double-click and the DevFlow
   action: normal source → `JumpToCurrentLine`; no source and unresolved → resolve, then call the
   navigator with the resolved frame's data. It never changes the current stack frame's
   `FilePath` (there is no real file), only the active frame id, so Locals/Watch still evaluate in
   that frame.

The adapter's own line numbers for the decompiled PDB are **not** used: the adapter and OpenDevelop
decompile with separate `DecompilerSettings`, so only the IL offset is portable between them.

#### Tests

`DebuggerFeatureIntegrationTests.ExternalFrame_OpensDecompiledSource` (fixture: the
`System.Linq` `Select` lambda in `tests/fixtures/DebugTestApp/Program.cs`) stops inside the lambda,
asks `od.debug.open-frame` for the first frame that has no file and asserts: the frame was
resolved, an `ilspy://` document is the active document, its text contains the declaring type,
and the caret line is non-zero and inside the document. The action exercises the same
`WindowsDebugger.OpenFrame` the double-click calls, not the final seam alone.

**Superseded for an adapter that supports it:** with a SharpDbg that understands `decompileExternalCode`, the ILSpy add-in generates
the decompiled files and the PDB itself, the frame resolves to a real file, and disabling ILSpy switches decompilation off:
see [`decompiled-debugging.md`](decompiled-debugging.md). That also covers the case this section cannot, a stack made only of framework
frames, where the adapter returns no `decompiledSourceInfo`. The text below still describes the route used with an adapter that decompiles
by itself (the pinned one until the package is moved).

### 2. Eval window

SharpIDE's Eval window is an editor with C# highlighting and completion that evaluates in the
current frame. OpenDevelop's equivalent is the **Debug Console** pad (`ConsolePadViewModel`):
`WindowsDebugger.EvaluateAsync(code, "repl")` evaluates through the DAP `evaluate` request.

#### Gaps

- The console never called `ConsolePadCore.SetHighlighting`, so input was plain text.
- **Completion never worked.** `ConsolePadViewModel` (and `AutoCompleteTextBox`, the Watch pad and
  breakpoint-condition editor) asked `DebuggerDotCompletion` for a binding from
  `SD.LanguageService.GetLanguageByExtension(".cs").CreateCompletionBinding(...)`. On the C# binding
  that method is a stub that always returns null (`CSharpLanguageBinding.cs`; completion for real
  editors is driven by `RoslynCodeCompletionBinding`, registered separately), so no completion
  window was ever shown, in any frame. An earlier revision of this note wrongly listed completion as
  already present.
- The console state was not observable from DevFlow.

#### Design

- Call `core.SetHighlighting("C#")` when the pad is created.
- Completion goes through the language-service contract that `RoslynCodeCompletionBinding` uses
  (`LanguageServiceRegistry`, `UpsertDocumentAsync`, `GetCompletionsAsync`), because these editors
  hold no file of their own. `DebuggerDotCompletion.GetCompletionsAsync(file, line, expression)`
  upserts a copy of the context frame's source file (the open editor's live text, else the file)
  with `expression;` inserted at the start of the frame's line, so the frame's locals and the
  enclosing type are in scope, asks for completions right after the expression, and always puts the
  file's current text back (`finally`, re-read so an edit made meanwhile is not reverted). `ShowCompletionAsync` then shows the window with
  `LanguageServiceCompletionItemList` unless the typed text changed meanwhile. The console, the
  Watch/condition `AutoCompleteTextBox` and the DevFlow action share it. A statement spanning several
  lines is entered at the frame's reported line, so context is best-effort there.
- The context frame (`WindowsDebugger.GetCompletionContextFrameAsync`) is the current frame when it
  has real source and is not external; otherwise the first caller with `!IsExternalCode` and a
  `FilePath`, so completion keeps working after an external frame is opened. That frame's own
  locals are not completable (they live in the decompiled code), but names of the user caller are.
- `od.debug.console-state` reports the pad's `Text` and the name of the highlighting attached to the
  real editor; `od.debug.console-eval` runs a command through the console's evaluate path and
  returns the console text; `od.debug.console-completions` returns the context frame and the
  completion labels for an expression; `od.debug.console-type-dot` types an expression ending in `.`
  into the console and reports whether the completion popup appeared, so a test reads state rather
  than pixels.

#### Tests

`DebuggerFeatureIntegrationTests.DebugConsole_HighlightsAndEvaluates`: stop at the `answer`
breakpoint, assert highlighting is attached, evaluate `answer + 1` through
`od.debug.console-eval` (the same `AcceptCommand` path) and assert `43` is appended to the
console. `ExternalFrame_ConsoleCompletionResolvesInTheNearestUserFrame` stops in the `Select` lambda,
checks `numbers.` completes to a list containing `Length` in that frame, opens the `System.Linq`
frame and checks the context is now the caller `Main` in `Program.cs` (a different line) and the
same expression still completes to `Length`. It then types `numbers.` into the console through
`od.debug.console-type-dot` (the code path typing `.` runs) and asserts the console editor shows a
completion popup with a selected item; the console's editor is created by
`SD.EditorControlService.CreateEditor`, i.e. the `CodeCompletionEditorAdapter` that implements
`ShowCompletionWindow` (the base adapter returns null).

#### Verification record

2026-10-25 (OpenDevelop master `545fa3e205` plus the working tree of this change, Debug, macOS,
SDK 10.0.200 from `/usr/local/share/dotnet` only): `ExternalFrame_OpensDecompiledSource` and
`DebugConsole_HighlightsAndEvaluates` each pass when run alone
(`-method OpenDevelop.IntegrationTests.DebuggerFeatureIntegrationTests.<name>`). The frame test lands
on the `ArraySelectIterator.Fill` statement (line 4303 of the decompiled `System.Linq.Enumerable`).

Caveat: both runs needed a local, uncommitted workaround for LibreWPF `0.1.0-preview.69`, whose
`PortableTextLine` throws `PlatformNotSupportedException` for any `TextFormattingMode.Display` text
(no shipped service implements `IPortableDisplayTextFormatting`; the earlier "declines to
SimpleTextLine" behaviour is gone), which crashes the IDE at startup. The workaround forced `Ideal`
through a coercing metadata override and was not kept. LibreWPF `0.1.0-preview.69.108.1` formats Display
text through the Ideal path, so no workaround is needed from that version on.

## What SharpDevelop did

SharpDevelop exposes debugging through `ICSharpCode.SharpDevelop.Debugging`.
The important shell contract is `IDebuggerService`, registered by the debugger
addin at `/SharpDevelop/Services`:

```xml
<Service id="ICSharpCode.SharpDevelop.Debugging.IDebuggerService"
         class="ICSharpCode.SharpDevelop.Services.WindowsDebugger" />
```

That service drives the existing Debug menu, breakpoint commands, editor
tooltips, debug layout changes, and debugger pads. The concrete implementation is
`WindowsDebugger` from `src/AddIns/Debugger/Debugger.AddIn/Service`. It wraps the
old `Debugger.Core` engine (`NDebugger`, CorDebug interop, PDB symbol source,
CorPublish attach support) and directly owns process state, stack frames,
threads, evaluations, module lists, current-line markers, and pad refreshes.

This design is tightly coupled to:

- Windows-only debugging APIs and COM interop.
- The old .NET Framework debugging model.
- WinForms dialogs and pad/tree models.
- Synchronous service methods that assume in-process debugger state.

For OpenDevelop, this means `Debugger.AddIn` should be mined for UI contracts and
commands, not used as the runtime engine.

## DAP launch shape

The launch shape is:

```text
dotnet SharpDbg.Cli.dll --interpreter=vscode
```

The DAP session sequence is:

1. `initialize`
2. `setBreakpoints` for all known editor breakpoints
3. `launch`
4. `configurationDone`
5. react to DAP events such as `stopped`, `continued`, `thread`, `output`, and
   `terminated`

## Target architecture

Keep the SharpDevelop-facing service name and the menu/pad integration points,
but replace `WindowsDebugger` with a DAP-backed implementation.

The compatibility boundary should be:

- Existing consumers keep using `SD.Debugger` and
  `ICSharpCode.SharpDevelop.Debugging.IDebuggerService`.
- `IDebuggerService` remains the public shell API for now, even if the
  implementation internally uses async DAP requests.
- The new implementation owns a `DapClient`, the adapter process, debugger state
  caches, and translation between SharpDevelop concepts and DAP concepts.
- Old `Debugger.Core` and CorDebug code are not part of the MVP backend.

The first DAP-backed service should support:

- Start debugging current SDK-style .NET project.
- Start without debugging by running the resolved output normally.
- Stop, continue, pause, step into, step over, step out.
- Breakpoints from the editor bookmark/breakpoint manager.
- Current execution location in the editor.
- Output window forwarding.
- Threads, call stack, locals, watches, modules at a basic level.
- Hover/evaluate support via DAP `evaluate`.

Attach, set-next-statement, exception settings, advanced symbol settings, and
legacy visualizers can come later.

## sharpdbg submodule and bundling

> Superseded for the adapter: `Debugger.AddIn` now restores `LeXtudio.SharpDbg.Cli` from GitHub
> Packages (or the synchronized local feed) and copies the package's publish closure, so no build
> target compiles the submodule. It remains checked out for local SharpDbg work and for the
> `publish-opendevelop-packages.yml` workflow that produces both `LeXtudio.SharpDbg.*` packages.

Add `sharpdbg` as a submodule under OpenDevelop:

```text
sharpdbg -> https://github.com/MattParkerDev/SharpDbg.git
```

Then add an OpenDevelop build target for it:

- Define `SharpDbgProject` pointing at
  `../sharpdbg/src/SharpDbg.Cli/SharpDbg.Cli.csproj`.
- Define `SharpDbgBinDir` pointing at
  `../sharpdbg/artifacts/bin/SharpDbg.Cli/$(ConfigurationLower)/`.
- Before building the main app, build `SharpDbg.Cli` if
  `SharpDbg.Cli.dll` is missing.
- After building the main app, copy the adapter output to
  `$(OutputPath)/Debugger/`.

Runtime resolution should prefer:

1. `Path.Combine(AppContext.BaseDirectory, "Debugger", "SharpDbg.Cli.dll")`
2. `../sharpdbg/artifacts/bin/SharpDbg.Cli/debug/SharpDbg.Cli.dll`
3. `../sharpdbg/artifacts/bin/SharpDbg.Cli/release/SharpDbg.Cli.dll`

This keeps developer builds and packaged builds using the same adapter.

## Project launch resolution

Do not use old SharpDevelop project output assumptions. For SDK-style projects,
resolve debug output with modern MSBuild:

```text
dotnet msbuild <project.csproj> -getProperty:TargetPath -p:Configuration=Debug
```

If `TargetPath` is missing or the file does not exist, run:

```text
dotnet build <project.csproj> -c Debug
```

Then query `TargetPath` again. Launch DAP with:

- `program`: resolved target DLL
- `cwd`: project directory or `RunWorkingDirectory` when available
- `console`: `internalConsole` for MVP
- `stopAtEntry`: `BreakAtBeginning`

Later, launch profiles should come from `launchSettings.json`, project
properties, and CPS data, not from old `.csproj.user` Debug tab assumptions.


### Source generators and analyzers (`DebugRoslynComponent`)

A library whose `Properties/launchSettings.json` has a `DebugRoslynComponent` profile (Visual Studio's Roslyn Component
template writes one) is startable: F5 compiles the profile's `targetProject` with the component loaded and stops at its
breakpoints. `RoslynComponentLaunch` asks the selected SDK's MSBuild for the compiler command line
(`-t:Compile -p:SkipCompilerExecution=true -p:ProvideCommandLineArgs=true -getItem:CscCommandLineArgs,VbcCommandLineArgs`,
with `NonExistentFile` set so an up-to-date project still runs the compile target), writes it to
`obj/opendevelop-roslyn-component.rsp` beside the target project, and starts that SDK's `Roslyn/bincore/csc.dll` (or
`vbc.dll`) with `/noconfig @<rsp>` under its own dotnet. The query runs off the UI thread; a failure is printed to the Debug
output. The compiler writes the target's `obj` output as a build would. `Project` profiles are read apart from these, so
the launch-target drop-down and `dotnet run`'s choice are unchanged. `RoslynComponentLaunchTests` and
`RoslynComponentProfile_StopsInTheSourceGenerator_WhileTheCompilerRunsIt` cover it.

## Migration phases

### Phase 1: backend skeleton

- Add the sharpdbg checkout (then an `externals/sharpdbg` submodule).
- Add main-app build targets that build and bundle `SharpDbg.Cli`.
- Add a small `DapClient` service.
- Add `DapDebuggerService : BaseDebuggerService`.
- Register `DapDebuggerService` in place of `WindowsDebugger` for MVP builds.
- Implement start, stop, continue, pause, step into, step over, step out.
- Forward adapter output to the Output pad.

Exit criteria: a simple SDK-style console app can hit a line breakpoint and
continue/step.

### Phase 2: editor and breakpoints

- Map SharpDevelop breakpoint bookmarks to DAP `setBreakpoints`.
- Resend breakpoints when the user toggles them during a session.
- Translate DAP stopped stack frame source/line to SharpDevelop current-line
  markers.
- Clear current-line markers on continue/stop.
- Implement hover/evaluate through DAP `evaluate`.

Exit criteria: source editor interaction feels like an IDE debugger, even if pads
are still minimal.

### Phase 3: pads

Migrate the existing debugger pads onto DAP data instead of `Debugger.Core` tree
nodes:

- Threads pad: DAP `threads`.
- Call stack pad: DAP `stackTrace`.
- Locals pad: DAP `scopes` + `variables`.
- Watch pad: DAP `evaluate`.
- Modules pad: DAP `modules` if supported by sharpdbg; otherwise hide or mark
  unavailable for MVP.
- Console/output pad: DAP `output` events.

Do not port old WinForms tree models. Build small WPF view models that reflect
DAP state.

Exit criteria: paused sessions show thread, stack, and local variable data.

### Phase 4: project-system integration

- Start debugging selected startup project from Solution Explorer.
- Respect SDK-style target framework and runtime identifier selection.
- Add launch profile selection after CPS project data is stable.
- Support project references by building through `dotnet build` on the selected
  startup project.
- Persist simple debug settings in OpenDevelop settings, not legacy
  SharpDevelop project upgrade/debug properties.

Exit criteria: real Uno SDK projects can be launched from OpenDevelop without
legacy Project Upgrade behavior.

### Phase 5: advanced features

- Attach to process if sharpdbg exposes the required DAP attach path.
- Exception break settings (built): "Pause on handled Exceptions" and its type list (**Tools > Options >
  Debugging**, the switch also in the Debug menu) become `setExceptionBreakpoints` in
  `ExceptionBreakpointFilters`; the type list is the condition of the `all` filter option. A change reaches
  programs being debugged at once. An adapter without `supportsExceptionFilterOptions` (the Android agent)
  pauses on every handled exception instead.
- Conditional breakpoints and logpoints.
- Run to cursor.
- Set next statement only if the adapter/runtime can support it correctly.
- Symbol settings and source lookup.
- Visualizers, starting with text/XML/object graph.

These should be feature-gated. The UI must not advertise old SharpDevelop
commands until the DAP backend actually supports them.

### Programs in another environment (containers)

`DapSession.StartElsewhereAsync` debugs a program where a command runs the adapter: it starts the command, such as
`container run -i --rm -v <adapter folder>:/opt/opendevelop/debugger:ro ... <image>`, with
`dotnet <adapter folder>/SharpDbg.Cli.dll --interpreter=vscode` added, and speaks DAP over its standard streams. The adapter then
launches the program itself. An extension asks for it with `Shell().StartDotNetDebuggingAsync(DotNetDebugLaunch)`; the IDE fills
in `${adapterFolder}`, so an extension never learns or picks the adapter. The call goes
`ShellExtensibility` -> `IExtensibilityHost` (over `IExtensibilityRpc` from the add-in host) -> `DebugAdapters.DotNetStarter` ->
`WindowsDebugger.StartElsewhereAsync`, which adds a target like any other, so pads, stepping and Restart are the same. The
Container Manager is the first user ([container-manager.md](container-manager.md)).

- `ToolEnvironment` of both records sets variables for the command itself, on this machine (such as `DOCKER_HOST`), on top of the
  IDE's; `Environment` is for the program there. Every command the debugger runs for the session gets them.
- Process ids and module paths belong to the other environment (`DapSession.RunsElsewhere`): `DebuggeeProcessId` stays null, and
  the adapter's question for symbols is answered with none. Source paths are the build's, so the PDBs' paths match the editor's.
- Stop waits up to three seconds for the command to end after the disconnect, so that the container is removed.
- The adapter loads `libdbgshim.so` (and `libcapstone.so` for disassembly) from its `runtimes/linux-*` folders. The macOS and
  Windows distributions drop everything for Linux but these files (`CopyContainerDebuggerFiles`, `$containerDebuggerFile` in
  `dist.ps1`, `container_debugger_args` in `build-application-bundle.sh`); the packaged-app checks look for them.
- Hot Reload: with `DotNetDebugLaunch.ProjectPath`, the project whose output the program is, a C# project gets the same Edit and
  Continue session as a local start (`WindowsDebugger.TryStartHotReloadElsewhere`). The baseline and the deltas are made on this
  machine from its assembly and PDB; the adapter applies them by module id. XAML adapters need an agent in the program and are
  not offered. Among several startup projects only the one the IDE chose gets it (`StartupRun.GetsHotReload`).

**A program that already runs there** (`Shell().AttachDotNetDebuggerAsync(DotNetDebugAttach)`, `DebugAdapters.DotNetAttacher`,
`WindowsDebugger.AttachElsewhereAsync`, `DapSession.AttachElsewhereAsync`). The adapter cannot be mounted into a running container,
so `Shell().PrepareDotNetDebugAdapterAsync` makes a folder with only what it needs on Linux (`LinuxAdapterFiles`, some 45 files of
the add-in's folder, kept in the settings folder by content) for the extension to copy.

- The adapter must run as the program's user. The runtime opens its debugger pipes in `/tmp` for that user only; the adapter waits
  silently when it cannot use them, so the IDE gives up after 15 seconds without a module and says why that may be.
- Stop disconnects with `terminateDebuggee: false`, and the attach request asks for `detachOnClientLoss`, so the program also goes on
  when the IDE is gone. Ending process 1 of a container from inside freezes it for good. An adapter older than that option ignores it.
- A program built by a Dockerfile has that build's source paths. Its symbols list `obj/.../<project>.AssemblyInfo.cs`, which names the
  project and shows where its folder was; `ElsewhereSourceMap` relates that folder, and those above it as far as their names agree, to
  the open solution's, both for what the adapter reports and for breakpoints. The paths are read when modules load, and breakpoints are sent again when a folder became known. Two
  projects of the same name, and code of no open project, are not guessed.
- Hot Reload works when the program was started with `DOTNET_MODIFIABLE_ASSEMBLIES=debug`, which cannot be set later, and its assembly
  is the build in an open project's output folder (same module id). Before it attaches, the IDE runs `sh` and `cat` through the
  extension's own command to read both (`ElsewhereProgram`); of the environment only that variable leaves the container. Otherwise the
  Debug output says why not (`No Hot Reload: ...`), and debugging goes on without it. The file there may have been replaced after the
  program started; the adapter then finds no module with that id and refuses the edit.

### The live visual tree (WPF)

`Pads/LiveVisualTreePad.cs` holds two windows with one view model: the Live Visual Tree (the running program's windows and their
elements, Just My XAML keeping those its own XAML made) and the Live Property Explorer. They read the program through the WPF Hot
Reload agent (`kind: "liveTree"` on its pipe, `AgentPipeHotReloadSession.SendLiveTreeAsync`), so they need a Hot Reload session, and
a program that is not paused. The agent's side is `WpfHotReloadAgent.LiveTree.cs` in the sibling repository `../WpfHotReload.Runtime`,
which OpenDevelop consumes as a source package; `OD_WPF_HOTRELOAD_AGENT` names a local build of the agent for a try.
The badge in the program's title bar has two buttons for them, shown under the pointer (`Pads/HotReloadBadgeButtons.cs`): the IDE asks the agent once a second
whether one was pressed (`liveTree`, action `badge`, answered without the program's UI thread), after `agent.badge` said that it has them. The Hot Reload session of a program that was started
without the debugger ends when that program does (`HotReloadService.EndSessionWith`).

- The agent numbers an element when it first meets it; the number is good for as long as the element and the program live.
- **Following the program.** The pipe only answers, it cannot notify. While one of the two windows is shown and the program runs, the
  IDE asks `poll` once a second, which gives a version number, and reads the tree again only when that differs from the version of the tree it
  shows. For the version the agent walks the tree only after a WPF layout (`LayoutUpdated` of one element fires for every layout of the
  thread) or when a window opened or closed. A change without a layout is not seen, nor is a property's new value alone:
  Refresh, or selecting the element, reads those. The agent does not log polls.
- `VisualDiagnostics.VisualTreeChanged` is not used: it needs an environment variable or Windows' developer mode.
- `LiveElement.Merge` changes the shown tree by element number, so expansion, selection and scroll position stay. The selected row
  is deselected before it is removed, because WPF selects the parent of a selected row that goes. `LiveProperty.Merge` does the
  same for the properties; a value that is typed and not yet set stays in its box.
- **Select Element** picks an element in the running program. `pickStart` makes the agent hook the program's `InputManager`: the
  element under the pointer is outlined, and the left click that picks it, press and release, does not reach the program. The right
  button and the keyboard still do, so a menu or a drop-down can be opened during a pick (`Shift+F10`, `Alt+Down`).
  - Meanwhile the IDE polls every 200 ms and says `picking` each time; the answer has the picked element's number and those
    above it. The tree selects the element, or the nearest one above it that Just My XAML shows.
  - It ends with the click, Esc in the program or in the IDE, the button, a pause, and the end of the session. A poll without
    `picking` ends it in the program (so does the first one after a pause), and so do 5 seconds without a poll.
  - Open popups are roots of the tree, after the windows (`PresentationSource.CurrentSources`). An open menu captures the mouse, so
    its window can report a click in the popup: the agent asks the popups at that screen position first.
  - `pickAt` is a click for tests, which starts at the hit test.
- An agent from before this gives the tree no version. The IDE then does not poll, Refresh works as before, and Select Element is
  disabled. Nothing is asked that such an agent does not know: it refuses with an exception, at which a debugger can stop the program.

## Open gaps

What other .NET debuggers offer and this one does not yet, with the reason, so the next round starts from here.

- **WSL launch profile** (`commandName: "WSL2"`, Windows only). Not started. It needs SharpDbg running inside the WSL
  distribution (a linux-x64 or linux-arm64 adapter started through `wsl.exe -d <distro> --`, speaking DAP over stdio),
  the project built for and run on the distribution's .NET, and every path mapped both ways between Windows (`C:\...`) and
  the distribution (`/mnt/c/...`): program, working directory, breakpoints, stack frames and loaded sources. It can only be
  tested on Windows with a WSL distribution installed; neither this repository's macOS development machine nor the CI
  runners have one, so it waits until such a machine is available. Until then `LaunchSettingsProfile` leaves `WSL2`
  profiles out, and the project starts on Windows as before.
- **Data breakpoints** (break when a value changes) and **time-travel debugging**: planned for 6.2. Both need runtime
  support SharpDbg does not have yet.
- Not planned: stepping back (historical debugging) and debugging .NET Framework programs.

## Things to avoid

- Do not port `Debugger.Core` as the main backend.
- Do not depend on Windows-only CorDebug/CorPublish code.
- Do not revive old Project Upgrade or .NET Framework debug property pages for
  SDK-style projects.
- Do not make the debugger service block the UI thread while waiting for DAP
  responses.
- Do not expose menu commands whose DAP implementation is missing.

## Initial file map

Useful SharpDevelop files:

- `src/Main/Base/Project/Debugging/IDebuggerService.cs`
- `src/Main/Base/Project/Debugging/BaseDebuggerService.cs`
- `src/AddIns/Debugger/Debugger.AddIn/Debugger.AddIn.addin`
- `src/AddIns/Debugger/Debugger.AddIn/Service/WindowsDebugger.cs`
- `src/AddIns/Debugger/Debugger.Core/`

Useful SharpDbg files:

- `../sharpdbg/src/SharpDbg.Cli/SharpDbg.Cli.csproj`
