# Integration test organization

The suite optimizes expensive boundaries, in this order:

1. one `OpenDevelopAppFixture` and one application process for the assembly;
2. one solution open for a complete read-only workflow;
3. one build, test run, coverage run, or debug launch for all assertions that can observe it;
4. a separate fixture project only when the project shape is itself the behavior under test.

## Scenario rules

- A fact is a user journey, not a single assertion. After opening or building, assert the command
  result, model state, rendered UI state, output, diagnostics, and persistence in that same fact.
- Use `EnsureSolutionOpenAsync` for read-only continuation on a fixture. Use
  `ReopenSolutionAsync` only when reopening is the behavior or the reset is required for isolation.
- Keep destructive scenarios on a temporary copy and combine all mutations that form one journey.
- Do not rely on fact ordering or state left by another fact. Sharing happens inside a fact; the
  application process may be shared across facts, but correctness must not depend on execution order.
- Split a fact only when the next assertion needs a contradictory initial state, a different project
  shape, or recovery from a deliberately corrupted state.
- `FixtureTestCaseOrderer` is the canonical execution contract. It first fixes the test-class
  workflow order, then orders scenarios inside mixed classes by fixture and lifecycle stage. Never
  rely on declaration order, file order, or xUnit's default order.
- New test classes and fixture-name patterns must be added to the orderer. Unknown classes and
  scenarios sort last by their fully-qualified method name, so their order is still deterministic.

## Fixture policy

The long-term fixture set is organized by project shape rather than feature name:

- `SolutionExplorerFixture`: general C# solution, editor, tree, search, build, diagnostics and
  Roslyn scenarios. Prefer extending this fixture over adding another ordinary C# application.
- `SampleTestProject` plus `CoverageLib`: test discovery/execution and coverage. Coverage needs a
  referenced library because the self-hosted test assembly is intentionally not instrumented.
- `DebugTestApp`: deterministic executable and source lines for debugger journeys.
- `FSharpFixture` and `VBFixture`: language-specific project systems; these cannot be represented
  by the C# fixture.
- WPF and WinForms samples: designer-specific project systems and generated-code behavior.
- `RuntimeUpgradeApp` and `NuGetFixture`: mutable templates copied to temporary
  directories. They exist to protect tracked files and provide isolated external state. The Git add-in
  tests' repository is written from code (`GitFixtureTemplate.cs`), not copied, so no checked-in file can be missing.

`SlnxFixture` should only cover multi-project `.slnx` parsing that the general fixture cannot cover.
Before adding a fixture, document the project-shape difference that prevents extending one above.

## Running

Build the application first because the fixture launches it with `--no-build`, then use the xUnit v3
in-process runner:

```bash
dotnet build src/Main/SharpDevelop/SharpDevelop.csproj -c Debug --no-restore
dotnet run --project tests/OpenDevelop.IntegrationTests/OpenDevelop.IntegrationTests.csproj -- -class OpenDevelop.IntegrationTests.DebuggerIntegrationTests -parallel none
```

Do not use `dotnet test` for this project.

A test that needs an add-in's contributions **absent** does not restart anything: the DevFlow action `od.addin.suspend <identity> [false]` suspends (or resumes) an
add-in at run time (`AddInManager.Suspend`/`Resume`, `AddIn.Suspended`). Nothing is unloaded: `Codon.BuildItem`, through which everything in the AddIn tree is built,
builds nothing from a suspended add-in, so whatever is looked up in the tree **when it is needed** is absent. What was built at startup (menus, pads, singletons) is not
affected. The suspension is **remembered across restarts** (a `<Suspend addin='...'/>` in the configuration directory's `AddIns.xml`, which is private to the run) until the
add-in is resumed, so a test resumes it in a `finally` (see `DebuggerFeatureIntegrationTests.ExternalFrame_WithIlspySuspended_DecompilesNothing`).

Building `SharpDevelop.csproj` is **not** sufficient on its own. The addins are runtime-discovered
plugins, not ProjectReferences of the app, so building only the app leaves their `AddIns/...`
folders empty - and an undeployed addin fails its tests with symptoms that read like product bugs
("no language service for file", a DevFlow action returning 404, "runtime host is not installed",
an empty `SimpleViewContent` instead of an editor). Building **this test project** deploys
everything the suite needs: it builds the addins, the out-of-process designer hosts, the fixture
apps that tests assume are prebuilt, and packs the local NuGet feed fixture. Prefer
`dotnet build tests/OpenDevelop.IntegrationTests/...` over building the app alone.

Only .NET 10 and 11 are covered; no older SDK or runtime is installed or tested.

`NewProjectDialogIntegrationTests.NewSolutionDialog_StillCreatesAWorkingProject_WhenTheSelectedSdkIsUnusable`
(issue #19) checks that an unusable SDK selection (an empty SDK 9 folder, or the bare string `10.0`)
is never used and the new project is still created.

`SdkSelectedAtStartupIntegrationTests` covers the other half of issue #19. The IDE's in-process MSBuild
is initialised once, early in startup, and then stays on that SDK, and the shared app
instance is long running, so changing the SDK at run time cannot reach that path. This test starts
its **own** IDE process (own `-configdir`, own `DEVFLOW_AGENT_PORT`) with a root holding exactly one SDK
(`IsolatedSdkRoot`, built from the installed SDK 10 or 11 with links, nothing downloaded) already
persisted as the selected SDK, opens a net10.0 project, and requires that the effective SDK is the
selected one, the project loads with items, the Output pad's **Build** channel holds no
`Microsoft.CSharp.Core.targets` error, and the build succeeds. It skips when the machine has no stable
SDK of that major. Set `OD_IT_IDE_DLL` to the `OpenDevelop.dll` of another IDE build to run it against
that build.

`EditorOptionsAtStartupIntegrationTests` covers the editor options the settings file holds when the IDE starts: the indentation
settings are values of the editor option registry and `CodeEditorOptions` is their name for the IDE, the file and the editor control.
Each fact starts its **own** IDE (own `-configdir` holding a hand-written `CodeEditorOptions`, own port) because the file at startup is
the state under test. It requires that what was stored is what the IDE class, the registry, the active VS text view and the AvalonEdit
control all read, that an option not stored takes the IDE's default and not the editor's, and that a change from the IDE side or from
the registry side reaches all of them and the settings content. It was written for a defect only this level shows: the stored
`CodeEditorOptions` were replaced by defaults before they were read. Removing the guard in `CodeEditorOptions.OnPropertyChanged` that
suppresses persisting while loading makes both facts fail (expected 3, actual 4; expected True, actual False), which is the check that
the facts detect it.

`Net11ProjectIntegrationTests` covers net11.0 projects, each test in its own IDE.
`Net11Project_LoadsButFailsToBuild_WhenOnlySdk10IsSelected` selects an SDK 10 only root and expects
the build to fail with NETSDK1045. `Net11Project_BuildsAndRuns_WhenSdk11IsSelected` selects an SDK 11
only root and requires the project to build and run to completion on the .NET 11 runtime.
`RuntimeUpgradeIntegrationTests` retargets a net10.0 project to net11.0 and checks it builds and
debugs on both sides.

`ScriptDebuggingIntegrationTests` covers JavaScript/TypeScript debugging over CDP, each fact in its own IDE with
`OD_WORKSPACE_TRUST=1` and the generated fixture pre-trusted in that config directory's `workspace-trust.json`: a Node
folder workspace (main file, TypeScript source maps compiled by `tsc`, a `.vscode/launch.json` node configuration), an
ASP.NET Core page with a fingerprinted `MapStaticAssets` script under the managed debugger, and a standalone Blazor
WebAssembly app started with `dotnet run`. Fixtures are written under the real temp path (macOS `/var` and `/tmp` are
links into `/private`, which breaks Razor namespaces and file mapping). The two browser facts carry
`[Trait("Category", "Browser")]`, need an installed Chrome, Edge, Chromium or Arc, and skip otherwise; they kill every
debug browser they started, because a leftover single-instance Arc makes the next attach fail. They also skip while your own Arc is
open; set `CHROME_PATH` to another Chromium browser (for example the one Playwright downloaded) to run them beside it.

`MultipleStartupProjectsIntegrationTests` runs F5 in its own IDE on a generated solution of four console programs: every project set to
Start is debugged, and Restart and Stop are for the whole run.

Tests carrying `[Trait("DesignerBackend", "Microsoft")]` exercise the Microsoft WinForms/WPF
backends, which only exist on Windows. They skip themselves elsewhere (see
`AddInTests.MicrosoftDesignerBackendsAvailable`), so an unfiltered run is correct on every
platform. On Windows, run them via the csproj's own MSBuild target - not `dotnet run` with the
runtime variables set by hand:

```powershell
dotnet msbuild tests/OpenDevelop.IntegrationTests/OpenDevelop.IntegrationTests.csproj -t:RunMicrosoftDesignerIntegration
```

That target is a complete, fresh-checkout-safe entry point (Visual Studio installed is the one
real prerequisite it cannot route around). It first builds the Microsoft out-of-process design
hosts (WPF/WinForms) via Visual Studio's own MSBuild - `dotnet build`/`dotnet run` on this project
deliberately never touches them - then sets `OD_FORMS_RUNTIME`/`OD_WPF_RUNTIME=microsoft` and runs the
`DesignerBackend=Microsoft`-traited tests. Skipping that first step does not skip the tests: every
one of them still runs and fails at first render with "Could not locate the ... design host under
this assembly's MicrosoftHost subfolder" - which reads exactly like a real designer regression, not
a missing prerequisite. The tell that it is the latter: it fails every WPF/WinForms
`DesignerBackend=Microsoft` test at once, all with the identical error, the moment any of them opens
a designer - one missing build step presenting as simultaneous "backends", not
independent bugs. (The Microsoft WinUI host and its journeys moved with the WinUI designer to
`../opendevelop-addins`.)

## When the IDE stops answering

A DevFlow request that times out while the IDE process lives writes `od-hang-<time>-pid<pid>.log` to `OD_TEST_LOG_DIR` (the
temp folder's `od-test-logs` by default): the running processes and the managed stack of every thread. The failure message
repeats the UI thread's stack. It needs `dotnet-stack` (`dotnet tool install --global dotnet-stack`), which CI installs. On CI,
`run-test-plan.ps1` also saves the stacks (`<entry>.timeout-stacks-<pid>.log`) before it kills an entry that used up its budget.
