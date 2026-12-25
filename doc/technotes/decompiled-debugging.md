# Debugging decompiled code (ILSpy-generated source and PDB)

Status (2026-11-13): **implemented on both sides and released.** The `sharpdbg` change is `92a259a`, published by the run 43343602033 of
`publish-opendevelop-packages.yml` as `1.0.0-lextudio.43343602033.1` (both packages), and `SharpDbgCliVersion` / `SharpDbgAndroidAgentVersion` in
`Directory.Packages.props` point at it. `ExternalFrame_OpensDecompiledSource` passes against the published adapter. An older adapter (an older pin) ignores
`decompileExternalCode` and keeps decompiling by itself, so the IDE then behaves as before. Facts below were checked against the
code and, for the end-to-end behaviour, against a real IDE session on macOS. Anything marked *open* is not verified.

Related notes: [`debugging.md`](debugging.md) ("External-frame decompilation", the DAP backend and
SharpDbg bundling) and [`ilspy.md`](ilspy.md) (the decompiler host and its sequence points). This
note builds on both and does not repeat them.

The broader aim is for dependency stepping, stack-frame navigation and assembly exploration to
converge on a consistent source representation. Actual source and symbols, including Source Link
or embedded source when available, are preferable to decompilation; the scope and verified behavior
of this implementation are narrower than that long-term goal, as described below.

## Goal

Match Visual Studio's "decompile source to symbol files": when execution reaches code that has no
PDB (a framework or NuGet assembly), **ILSpy generates the decompiled source and a PDB for it**, and
the debugger uses that PDB, so the user can stop, **step into, step through and set breakpoints**
in the decompiled document, not merely look at it.

The feature is part of the [decompiler](decompiler.md), `src/AddIns/DisplayBindings/AssemblyProjects/Debugging` (until 2026-12-24 it was an add-in
of its own that compiled the decompiler's core files a second time). The option **Decompile code without symbols while debugging** (Tools > Options >
Decompiler, on by default) **switches the feature off completely**, as does disabling the decompiler:
no decompilation of any kind happens during debugging, by anyone. That requires the debug adapter
to stop decompiling on its own, which it does today (see "Why a client-side change is not enough").

Out of scope: debugging code that already has a PDB, Source Link, and the Android/iOS adapters
(they share the DAP seam but are verified separately; see [`debugging-mobile.md`](debugging-mobile.md)).

## What exists today (verified in code)

The rows that name ILSpyAddIn, and `ilspy://` documents below, describe the add-in that was deleted on 2026-12-24.

| Piece | Where | Behaviour |
|---|---|---|
| Adapter decompiles by itself | `../sharpdbg` `ManagedDebugger_FrameSourceInfo.cs` `GetSourceInfoAtFrame(frame, decompileIfNeeded)`, `Decompilation/PortablePdbWriter2.cs` | A module with `MetadataReader.HasSymbols == false` is decompiled with the adapter's own ILSpy and a PDB is written to `<LocalAppData>/Temp/SharpIdeSymbolCache/<asm>/<mvid>/<asm>.decompiled.pdb`, then loaded with `ModuleMetadataReader.TryLoadSymbols`. A cached file is loaded without decompiling. |
| `resolveStackFrame` | `ResolveStackFrameRequest.cs`, `DebugAdapter.cs:603` | Answers a frame again with the adapter's virtual `source.path` (`decompiled/<asm>/<mvid>/<asm>/<Type>.cs`), a line, and `decompiledSourceInfo`. |
| `decompiledSourceInfo` is conditional | `CreateDecompiledSourceInfo` | `null` unless a **user-code assembly** is on the physical caller chain (`FindCallingUserCodeAssemblyPath`). A stack made only of framework frames therefore gets no `DecompiledSource`. Measured 2026-11-12 with a thread started on `Monitor.Exit`. |
| IDE opens the decompiled type | `IDecompiledSourceNavigator` (Base), `AssemblyProjects/DecompiledCodeNavigator.cs`, `WindowsDebugger.OpenFrameAsync` | Uses the frame's `MethodToken` + `ILOffset` and the IDE's **own** sequence points. The adapter's line numbers are not used because the two sides decompile with different `DecompilerSettings`. |
| Stepping into decompiled code (old engine) | `ILSpyAddIn/ILSpySymbolSource.cs` | SharpDevelop's `ISymbolSource` implementation: fed ILSpy sequence points to the in-process debugger, active only with Just My Code off (`Handles` returns `!SD.Debugger.Options.EnableJustMyCode`). **Excluded from the build** (`ILSpyAddIn.csproj`: `Compile Remove="ILSpySymbolSource.cs"`); it targets `Debugger.Core`, which is gone. It is the precedent for the shape of this design: the ILSpy add-in supplies the symbols, so disabling it removes the feature. |
| IDE can write a PDB | `ILSpyAddIn/ILSpy/Commands/GeneratePdbContextMenuEntry.cs` | Wraps ICSharpCode.Decompiler's `PortablePdbWriter` for an assembly (the "Generate PDB" command). |
| Frame data on the client | `DapStackFrameInfo` (`Debugger.AddIn/Service/Dap/DapModels.cs`) | `FilePath`, `IsResolved`, `InstructionPointerReference`, `MethodToken`, `ILOffset`, `DecompiledSource`. |

### Why a client-side change is not enough

Both sides decompile today and nothing tells the adapter to stop. If the IDE merely wrote its own PDB
into the adapter's `SharpIdeSymbolCache` path, the adapter would load it only because of an
undocumented cache convention, and with ILSpy disabled the adapter would still decompile by itself.
The requirement "disabled ILSpy means no decompilation" therefore needs an adapter option, and the
IDE must hand the PDB over through a defined request rather than a shared folder.

## Design

Three parts, built and tested one after the other.

### 1. `../sharpdbg`: client-supplied symbols and a switch for self-decompilation

**Implemented in `sharpdbg` (`92a259a`, published 2026-11-13).** Tests:
`tests/SharpDbg.Cli.Tests/ClientSymbolsTests.cs` (declined symbols leave the frame unresolved and nothing is decompiled by the adapter;
supplied symbols resolve the frame), plus the existing `StackTraceTests`, `StepTests`, `AttachOptionsTests` and `ProtocolTests`
unchanged.

- **Launch/attach argument `decompileExternalCode`** (bool, default `true`). When `false`, `GetCachedOrGeneratePdb` neither reads
  the adapter's `SharpIdeSymbolCache` nor generates a PDB: it asks the client (below). The default keeps an older IDE and the other
  clients on today's behaviour. OpenDevelop always sends `false`, which is what makes "no ILSpy, no decompilation".
- **Event `symbolsNeeded { moduleName, modulePath, mvid }`**, raised when a frame's module has no symbols and the debugger needs them
  (a stop, a step that reaches the module, `resolveStackFrame`). The thread that needs them **waits**, exactly as it always waited
  while decompiling, until the client answers or `ClientSymbolsTimeout` (180 s) passes. This answers the earlier open question on
  holding a step: no new pause protocol is needed, because every call site was already synchronous.
- **Request `loadSymbols { mvid, pdbPath }`** answers it (empty `pdbPath` = the client has none; a timeout is remembered the same
  way). It may also arrive before the event, so a client can provide symbols up front. It is handled **outside** the request/runtime
  event lock, which the waiting thread holds.
- **No deadlock**: requests are dispatched one at a time on the connection's dispatch loop until a handler yields. With
  `decompileExternalCode=false`, `resolveStackFrame` and `stackTrace` therefore run their body on the thread pool after taking the
  lock (`RunOffDispatchLoopIfClientSymbols`), so the dispatch loop can deliver `loadSymbols`. Lock order is unchanged.
- Ending the session releases every waiter (`Dispose`). `initialize` reports `supportsClientSymbols: true`. A restart keeps the
  setting (`SubscribeToDebuggerEvents` re-applies it).
- Published and pinned (see the status line). Still to do: check `SharpDbg.AndroidAgent`, which has its own request switch
  (`AndroidDapServer.cs:152`) and does not take part yet.

### Original symbols before decompiled ones (implemented)

`WindowsDebugger.AnswerSymbolsNeededAsync` first looks for the PDB the module was built with (`Service/Dap/SymbolStore.cs`), and asks the
decompiler only when there is none:

1. The folders of Tools > Options > Debugging > Symbols: the file itself, or a folder laid out as a symbol server (`name/key/name`).
2. With *Download missing symbols from symbol servers* on, the copies downloaded before (`<config dir>/cache/Symbols`), then the servers in
   their order, by the Simple Symbol Query Protocol. `symbols.nuget.org` only answers with the `SymbolChecksum` header. The option is off until
   the user turns it on, because a request tells the server which library a program uses. An empty list means the default servers.

A PDB counts only when its id is the one in the module's debug directory. All servers together have 60 s, less than the adapter waits.

To the adapter every PDB from the IDE is a decompiled one, so it sends `decompiledSourceInfo` for these frames too. `DapSession` knows which
modules got an original PDB (`LoadOriginalSymbolsAsync`) and moves that to `DapStackFrameInfo.DecompiledFallback`. The source comes from the
PDB's own SourceLink, not from the adapter's `sourceLink` request, which asks every module: libraries of different repositories have the same
`/_/...` paths. When the source cannot be had, the frame falls back to the decompiled view.

Tests: `SymbolStoreTests`, and `ExternalFrame_OpensTheOriginalSource_WithSymbolsFromAServer` with a server on the test machine that has a PDB
made by the test (`SyntheticPdb`).

### 2. The add-in Decompiled symbols: the symbol provider (implemented)

Until 2026-12-24 both classes were in ILSpyAddIn. They use nothing of its user interface.

Decision (2026-11-12): **the decompiled sources are files on disk, as in Visual Studio**, not `ilspy://` virtual documents. The
debugger then reports a real, read-only file for a decompiled frame, and breakpoints, `JumpToCurrentLine` and stepping all use the
ordinary source-file paths. The line numbers are the PDB's own because the PDB and the files come from the same generation.

- **Seam in Base**: `ICSharpCode.SharpDevelop.Debugging.IDecompiledSymbolProvider` (`src/Main/Base/Project/Debugging/`), AddInTree path
  `/SharpDevelop/Services/DecompiledSymbolProvider`, one method
  `Task<string> GetSymbolsAsync(assemblyPath, mvid, progress, ct)` returning the PDB path or null. **No implementation registered
  (the add-in disabled), or one whose `IsEnabled` is false (the option is off), means nothing is decompiled while debugging.** `AssemblyProjectsExtension`
  registers `DecompiledSymbolProvider` there.
- **`DecompiledSymbolProvider`**: decompiles the whole module and writes `symbols-1.pdb` beside its files. Since 2026-12-24 the files are those the
  IDE shows for an open assembly (`src/AddIns/DisplayBindings/AssemblyProjects`), not a second set: one folder per assembly in the user's cache folder
  (`DecompiledCache.DefaultRoot`: `~/Library/Caches`, `%LOCALAPPDATA%` or `$XDG_CACHE_HOME`, then `OpenDevelop/Decompiled/<name>-<version>-<hash>`), where
  the hash is of the assembly's content, the decompiler and its settings. It is still a decompilation of its own when the files are there already, because the PDB needs the syntax trees. The document hash is of the bytes on disk; a file whose text differs from what the decompiler gives now is
  left out of the PDB and logged.
  - `.in-use` in each folder records the settings, the module version id, the PDB the user selected and the path of the assembly, so a file leads back to its assembly
    (`DecompiledCache.FindOrigin`) and can be decompiled again with the same settings (`DecompilerChoices.FromFingerprint`).
  - An assembly that is open in the IDE keeps its folder and settings, also when the program loads a copy of it or the options were changed since.
  - The folders the debugger was given are held until the IDE ends, so `Trim` cannot remove them. The former cache
    (`<config dir>/cache/DecompiledSymbols`) is deleted unless something in it was used in the last 7 days.
  - Requests for the same assembly and settings share one generation; a caller's `CancellationToken` ends only that caller's wait. A module with **no
    CodeView debug-directory entry** (a PDB must carry the PE's id) is refused before anything is decompiled; any other failure is retried twice.
  - When the debugger, a breakpoint, a bookmark or the last session opens a decompiled file, `OpenAssemblies.OpenAssemblyOfAsync` opens its assembly
    (`IWorkbench.ViewOpened`), which gives the tab its mark and the file its language service.
  - With the option off, a double-click on a frame without source says so in the status bar.
- **`DecompiledPdbWriter`**: derived from ICSharpCode.Decompiler's `PortablePdbWriter` through SharpDbg's `PortablePdbWriter2`
  (both MIT; the file header credits them). Differences from the stock writer: it takes the trees the files were written from instead of decompiling, names each document by the
  absolute path of its file (the stock names are relative and cannot be told apart between assemblies), and does not embed the source. It needs
  ICSharpCode.Decompiler's internal `DebugInfo` types, so `AssemblyProjects.csproj` references **Krafs.Publicizer 2.3.0** (build time only,
  MIT, version added to `Directory.Packages.props`) with the same `Publicize` item sharpdbg uses.
  **Trap:** Publicizer applies `[assembly: IgnoresAccessChecksTo]` through the SDK's generated assembly attributes, and this project sets
  `GenerateAssemblyInfo=false`, so the attribute was silently missing and the first run threw `MethodAccessException`. The attribute is
  now written explicitly in `DecompiledPdbWriter.cs`.
- Measured on macOS: `System.Private.CoreLib` (1744 files, a 2 MB PDB) takes about 20 s, `System.Linq` (21 files) a few seconds.
- **Loop entry** (2026-12-22): a loop whose condition is compiled below its body is entered by a branch, which the decompiler counts as part of
  the body's first statement. A breakpoint there sat on the branch and stopped once instead of in every iteration (228 of the 1033 methods of
  `System.Linq`). Both PDB writers now start the statement after the branch (`LeaveOutLoopEntryBranches`). Raise the number in
  `DecompiledSymbolProvider.PdbName` whenever the PDB is written differently, and `DecompiledCache.FormatVersion` whenever the files are.
- *Open*: a partial PDB for only the requested type, and an option to turn the feature off while keeping the add-in.

### 3. Debugger add-in: wiring (implemented)

- `DapSession` sends `decompileExternalCode: false` in the three launch/attach argument sets (an adapter that does not know it ignores
  it), raises `SymbolsNeeded(session, e)` for the `symbolsNeeded` event and answers with `LoadSymbolsAsync(mvid, pdbPath)`. With no
  subscriber it answers at once with no PDB, so the adapter never waits for its timeout.
- `WindowsDebugger.SessionSymbolsNeeded` asks the provider (`AddInTree.BuildItems<IDecompiledSymbolProvider>`), reports progress in the
  Debug output, and **always** answers in a `finally`, with the PDB or with nothing; failures are logged, never shown as a modal dialog.
  While a module is decompiled the status bar shows how far it is, with a button to cancel. The adapter then gets the answer "none" and does not
  ask for that module again in this session, so its frames stay without source until the program is started again; it counts as no failure.
- **Client request lock.** `DapClient.SendRequestAsync` serialises requests with a lock, so `loadSymbols` sent through it queued behind
  the `resolveStackFrame` that was waiting for it (a 30 s timeout, mistaken at first for a slow decompile). `DapClient.SendAnswerAsync`
  sends an answer without that lock; `LoadSymbolsAsync` uses it. It is only for answers to something the adapter is waiting for.
- `ResolveStackFrameAsync` waits up to 4 minutes (the default request timeout is 30 s) because the adapter may be waiting for the
  decompile; the adapter's own limit is 3 minutes.
- A frame resolved this way carries the PDB's document name, an ordinary absolute path, so `WindowsDebugger.HasSourceFile` is true and
  `OpenFrameAsync` ends in `JumpToCurrentLine`. The older `IDecompiledSourceNavigator` / `decompiledSourceInfo` path remains for an
  adapter that decompiles by itself.
- Stepping into external code needs Just My Code off, as before; the IDE currently starts sessions with it on, so what this changes today is
  the explicit "open external frame" and the exception Break path (issue #27), not stepping by default. *Open*: an option to enable it.

### 4. Breakpoints in decompiled source (implemented 2026-12-22)

Until then a breakpoint in a decompiled file was accepted by the editor and never hit. What it takes:

- **Unoptimized library code.** In optimized code some statements have no place for a breakpoint (`0x80131345`), and variables are gone. Two
  options of Tools > Options > Debugging existed but did nothing, and now cover the two kinds of code:
  - *Suppress JIT optimization* (on by default) sends `suppressJitOptimization` with launch and attach. The adapter sets
    `CORDEBUG_JIT_DISABLE_OPTIMIZATION` on every module that is not the user's while it loads. It reaches what the runtime compiles: NuGet
    packages, and the framework's generics over the program's types. It does not reach code compiled ahead of time: the native code of
    `Enumerable.Range` is the same with and without the flag.
  - *Suppress NGEN optimization* starts the program with `DOTNET_ReadyToRun=0`, so the framework is compiled at run time too. Now off by
    default, because every start pays for it (MSBuild evaluating a project: 0.6 s to 1.4 s). It cannot work for attach.

  A breakpoint that has no place reports this reason in the adapter's answer.
- **Late binding.** A module that gets symbols after it was loaded now binds the breakpoints that waited for them (`LoadMissingSymbols`).
- **The next session.** Nothing asks for a module's symbols before the program stops in it. Before the breakpoints of a decompiled file are sent,
  the IDE therefore asks for the file's module and PDB (`IDecompiledSymbolProvider.GetSymbolsOfSourceAsync`, which generates the PDB if there is none) and sends
  `loadSymbols`; the adapter uses what it was given as the module loads.
- **One document.** `WindowsDebugger.HasSourceFile` accepts the decompiled file on disk, so a frame, a stop and a step are shown in it. They used to
  open the `ilspy://` view, where a breakpoint has no effect, or, for a stop and a step, nothing. `ilspy://` remains the fallback.

*Open*: breakpoints set in the `ilspy://` view itself; symbols for a module on demand from the Modules window; modules without a file (loaded from
memory, single-file apps) and those without a CodeView entry; programs in a container and on Android, which get no decompiled source.

## Compatibility and rollout

| IDE | Adapter | Result |
|---|---|---|
| new | new (published, pinned) | This design. |
| new | older pin (ignores `decompileExternalCode`) | The adapter still decompiles by itself; the IDE keeps using `decompiledSourceInfo` + `IDecompiledSourceNavigator`. Verified: `ExternalFrame_OpensDecompiledSource` passes. |
| old | new | The default `true` keeps today's behaviour. |

Release: done (the two packages are published and pinned). `SharpDbg.AndroidAgent` has its own request switch
(`AndroidDapServer.cs:152`) and does not take part yet.

Local testing of a `sharpdbg` change before it is published: build `../sharpdbg` and copy `SharpDbg.{Application,Infrastructure,Cli}.dll/.pdb` over `AddIns/Debugger/`. Any
build of `Debugger.AddIn` (and building the integration project) puts the packaged adapter back, so copy again right before a run.

## Tests

- **sharpdbg** (`tests/SharpDbg.Cli.Tests/ClientSymbolsTests.cs`, 6 tests): decline, supply, supply up front, timeout, disconnect while
  waiting, and a step that reaches external code. The whole suite (146) passes.
- **Unit** (`tests/OpenDevelop.Base.Tests`):
  `DecompiledSymbolProviderTests` (the PDB's documents are the files the IDE shows and their hashes match the bytes, a statement has the same place in
  both, a breakpoint's file gets its symbols unasked, an open assembly keeps its files after a changed option, held folders survive `Trim`, a missing
  assembly, a cancelled wait, a module without a CodeView entry, retries) and `DapSymbolsNeededTests` (with a fake adapter: no subscriber
  means an immediate empty answer; the answer is not queued behind the request waiting for it).
- **Integration** (one method at a time): `DebuggerFeatureIntegrationTests.ExternalFrame_OpensDecompiledSource` accepts either route (the
  `ilspy://` document of an adapter that decompiles by itself, or the file in the folder of decompiled assemblies).
- **Breakpoints**: `DecompiledBreakpointTests` (sharpdbg), `DecompiledSymbolProviderTests`, and the journey
  `DebuggerFeatureIntegrationTests.DecompiledSource_BreakpointIsHit_NowAndInTheNextSession`.
- **Live, by hand** (macOS, DevFlow with a mutation lease): a thread whose whole stack is framework code (`Monitor.Exit`), the case
  `decompiledSourceInfo` could not handle. `od.debug.open-frame` resolved the `Exit_Slowpath` frame in about 24 s including the decompile of
  `System.Private.CoreLib`, the active document was the cached `Monitor.cs`, caret on line 122, the statement the frame executes.
- **Suspended** (`DebuggerFeatureIntegrationTests.ExternalFrame_WithDecompilingWhileDebuggingOff_DecompilesNothing`): with the option off nothing is decompiled while
  debugging, by anyone. **Suspending is a run-time state, not a removal**: `AddIn.Suspended` (ICSharpCode.Core) makes `Codon.BuildItem`, through which everything in the
  AddIn tree is built, return nothing for that add-in's codons, as if their conditions failed. Nothing is unloaded (assemblies stay loaded, what was built earlier stays),
  it takes effect at once with no restart, and it is separate from the persisted, startup-time `Enabled` (whose setter also changes `Action`). **It is remembered across
  restarts until the add-in is resumed explicitly**: `AddInManager.Suspend`/`Resume` write a `<Suspend addin='identity'/>` element to the AddIn configuration file
  (`AddIns.xml`, which `Enable`/`Disable` rewrite without dropping it), and `CoreStartup.RunInitialization` applies it right after the AddIns are loaded, before anything
  (the services registration included) is built from the tree. What the add-in contributed at startup while it was suspended is only built again after a restart that follows
  the resume. The symbol provider is looked up in the tree at the moment it is needed, so a suspended add-in is absent for this feature at once. DevFlow:
  `od.addin.suspend identity [suspended]`; `od.addins` reports `suspended`. The **AddIn manager** (AddInManager2) shows it: an installed, loaded AddIn that is suspended gets a
  "Suspended" label and its Suspend button reads "Resume" (`OfflineAddInsViewModel.IsSuspended`/`SwitchSuspension`, `IAddInSetup.SwitchAddInSuspension`); the manager itself, an AddIn
  without identity and one that is not loaded cannot be suspended, as for disabling, and suspending one that others depend on asks first. The list shows the state as it is when it
  is opened and after its own button; a change made elsewhere (DevFlow) appears when the manager is reopened. The test suspends the add-in, opens the first external frame and asserts that no file was resolved, that the status bar says why (an
  adapter that decompiles by itself would have returned its virtual `decompiled/...` path), the active document is unchanged, no symbols of the module were written to the cache,
  and the adapter's own `SharpIdeSymbolCache` was not written; it resumes the add-in in a `finally`. It skips when the SharpDbg the application loads does not support
  `decompileExternalCode`. Unit tests: `AddInSuspensionTests` (the tree) and `AddInSuspensionPersistenceTests` (remembered, still suspended after a simulated restart,
  `Resume` forgets it, enabling or disabling another add-in keeps it, resuming one leaves the others).
- Not covered: the Break button itself (a modal dialog that `OD_TEST_MODE` auto-answers; it needs a non-test-mode launch and a real click,
  which a locked screen prevents).

## Open questions

1. ~~Can the stepper be held while the client supplies symbols?~~ Yes: it already blocked on decompilation (part 1).
2. ~~Do breakpoints set in a decompiled file bind after `loadSymbols`?~~ They did not; see part 4.
3. Whole-module versus per-type PDB generation for very large modules.
4. Should stepping into external code be an explicit opt-in, as in Visual Studio, and how does it interact with the Just My Code option?
5. ~~Whether a user can switch the feature off without disabling the whole ILSpy add-in.~~ Yes: the symbols are an extension of their own,
   "Decompiled symbols".
