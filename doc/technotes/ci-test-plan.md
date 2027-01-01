# CI test plan

Goal: broaden GitHub Actions coverage of locally runnable tests on Windows x64, Windows ARM64 and macOS ARM64.
Introduce substantial groups in observe mode, inspect their actual runner results, and promote stable entries to
required per platform. `ci.yml` is the Debug build with tests; it builds no Release payload. Every platform the release
ships (Windows x64 and ARM64, macOS ARM64, Linux x64 and ARM64) has the same stages: a Debug build, the unit suites, the IDE
journeys, a Release build and a packaged-app check on its own runner (the table in `AGENTS.md`, "CI"). Linux joined the plan
on 2026-11-02 with the unit suites and the workbench and DevFlow journeys as `observe`.

## Current status (2026-11-02)

The checked-in plan uses batch 5 and `focus: true`. The numbers below count enabled **entry/platform pairs**,
not individual test cases. They describe the complete plan, not what a focus-mode run actually executes:

| Platform | Required | Observe | Default focus run |
| --- | ---: | ---: | --- |
| Windows x64 | 32 | 13 | Only the 13 observed entries run (five in the fast job, the three Surface, host-selection and Uno entries in the `winui` job, the five Microsoft-cell and Gallery entries in the `winui-microsoft` job); its build also supplies Windows ARM64. |
| Windows ARM64 | 25 | 10 | Only the 10 observed entries run. |
| macOS ARM64 | 26 | 11 | Only the 11 observed entries run. |
| Linux x64 | 0 | 11 | All 11 entries are observed (unit suites, workbench/DevFlow under Xvfb, the Android debugging journey), so all run. |
| Linux ARM64 | 0 | 10 | All 10 entries are observed (unit suites, workbench/DevFlow under Xvfb), so all run. |

**Focus mode skips every required entry. A green focus run does not prove that required coverage passed.** Use
`workflow_dispatch` with `full=true` to run both statuses before relying on the complete gate. Its `platforms` input
can select a comma-separated subset; an ARM64-only Windows run still builds the shared Windows x64 archive. A full run
also needs all relevant platforms selected to validate the whole matrix. The plan is the source of truth for individual
entries and per-platform statuses; counts above do not imply distinct tests, since a class can contain many cases.

Latest checked state: the push run for `f405f23b06` ([40702681819](https://github.com/lextudio/OpenDevelop/actions/runs/40702681819))
was cancelled, so it did not validate that commit. The manual Windows ARM64 focus run for its parent `ddd19ef9ec`
([40701241603](https://github.com/lextudio/OpenDevelop/actions/runs/40701241603)) was in progress at the timestamp above:
Plan and the Windows x64 build had passed; the ARM64 integration jobs had not finished. It does not cover the later
WSL-watchdog change or establish a full-matrix result. Recheck the run before using its conclusion.

The latest completed, non-cancelled run in that sequence, [40680604340](https://github.com/lextudio/OpenDevelop/actions/runs/40680604340)
for `182bbc4fa6`, failed in the macOS and Windows ARM64 designer jobs. On macOS, four observed designer entries failed
and the all-failed guard made the lane red; on Windows ARM64, the one scheduled MewUI entry failed. Later commits add
input and desktop diagnostics and change watchdog handling, but they need their own hosted confirmation.

### Priorities

* Inspect current hosted run summaries, screenshots, desktop/input diagnostics and per-entry TRX; do not infer that an
  observed entry passed from a green job. On macOS investigate pointer delivery and designer interaction failures. On
  Windows ARM64 verify the WSL watchdog, foreground handling, debugger stop and MewUI editing against fresh results.
* Promote an observed entry only after the last two completed hosted runs for that platform pass it; then verify the
  promotion. Run the full matrix, including required entries, before treating the current master as fully gated.
* Continue adding missing runnable suites. `AddInTests`, Microsoft designer backends and environment-dependent SDK,
  runtime-upgrade and performance scenarios still need separate prerequisites and budgets.

## Linux x64 + ARM64 rollout (packaging in CI and release; test lanes not enabled)

Linux needs two independently verified deliverables: a CI lane that proves the portable application starts and its
supported journeys work, and a distributable payload. The current matrix has a deliberately dormant `linux-x64`
slot in `.github/ci/verify-bitness.ps1`, but `test-plan.json` has no platform definition. `dist.ps1` has a
Linux-specific distribution branch (`dist.linux.sh`), not a matrix flag, and both `ci.yml` and `release.yml` now call it
on native runners. Test lanes are the part still to be enabled.

**Progress (2026-10-28):** the first shared prerequisites now recognize both `linux-x64` and `linux-arm64`:
the Terminal package verifier asserts the two native `.so` files for each RID and, on every enabled native build,
verifies the complete five-RID GitHub Packages `LibGhostty.Net` closure (Windows x64/ARM64, macOS ARM64, and both Linux RIDs). The bitness
verifier is usable before Linux is enabled in the plan and rejects the other Linux architecture from a release payload.
The packager now passes its exact target RID into the AddIn SDK before it prunes the opposite Linux architecture;
an OS-family-only pruning rule remains insufficient. `dist.linux.sh` selects the native host architecture, stages an
independent payload and emits its matching ZIP. Linux is still not an enabled platform or a release asset: native-runner
smoke evidence is required before either architecture can claim CI coverage.

The first native evidence came from a separate observational `Linux package smoke` workflow (since removed): it ran
`dist.linux.sh` inside Xvfb on `ubuntu-24.04` and `ubuntu-24.04-arm`, verified the matching ZIP exists, and retained it
as a short-lived artifact. Once both architectures were green (see below) those steps lived for a while in a `package-linux` job of
`ci.yml`; Release builds do not belong in the Debug CI, so they now run only in `release.yml` (Windows, macOS and Linux, one
native runner per Linux architecture, each followed by the lean packaged-app check; macOS and Linux build and check in one job, Windows is built once and checked on x64 and ARM64 runners in parallel). A tag is gated on a *release-grade*
`ci.yml` run for the commit: the `Release grade` job uploads a `release-grade` artifact only when the run executed the
full plan (not focus mode unless `full=true`, no `through_batch`/`platforms`; a run that skipped platforms qualifies only for a release that skips the same ones) and its plan and build jobs passed. The release's draft attaches `OpenDevelop-linux-x64.tar.xz` and `OpenDevelop-linux-arm64.tar.xz`. The CI invocation skips the
developer-only local-feed synchronizer and restores directly from GitHub Packages with the workflow's short-lived
package credential.

**Current validation blocker and fix (2026-10-28):** run
[40735321391](https://github.com/lextudio/OpenDevelop/actions/runs/40735321391) proved the GitHub Packages credential
fix on both native runners: restore passed after the source key and its Actions credential were renamed from
`lextudio-github` to `lextudio_github`. NuGet derives the credential environment-variable name from that key, and the
dash was not portable to Linux/macOS process environments, so the former cold restore silently ignored the short-lived
workflow credential. No package authorization change is required.

The same run then exposed two shared compilation closures rather than an architecture-specific Terminal or IDE failure:
the Microsoft WPF designer host targets the Windows Desktop Runtime, while `PackageManagement.Cmdlets` brings Microsoft
`System.Drawing.Common`, which conflicts with LibreWinForms' ProGPU implementation. The latter is **not** a Windows
PowerShell 2 feature: its old detection name was misleading and the application had used it with embedded PowerShell 7.
The Package Manager Console now uses a `pwsh` session hosted by the cross-platform Terminal, so Linux must exercise that
session rather than claim the old embedded Cmdlets assembly works. Linux distribution builds currently exclude the
Microsoft WPF designer closure and the legacy Cmdlets project, retain the LibreWPF design host and ordinary Package
Management addin, and the packaging job verifies the deployed script and its exported package functions in the packaged
payload. The cross-platform integration suite separately exercises the actual Package Manager Console entry point
through Terminal, including its interactive banner, dot-sourced functions, and project-keyed session behavior; it is
the authority for the host/PTY journey rather than the packaging shell check.

The first native ZIP run (`808b3b3ec5`) reached the final payload audit on both architectures, but exposed a verifier
scope defect: SPDX attribution copies under `THIRD-PARTY-NOTICES` retain NuGet `runtimes/linux-*` directory names and
were incorrectly classified as loadable foreign native assets. The audit now excludes that text-only notice subtree
while continuing to reject an opposite-RID tree anywhere in the deployed payload itself.

The follow-up native run reached the ZIP startup smoke on both RIDs. That smoke now opts into a
`startup/main-window-rendered` stdout marker emitted from the workbench's first `ContentRendered` event, rather than
mistaking process liveness for a rendered application. If startup still exits, the smoke prints the packaged app's
immediately-flushed `OpenDevelop.log`; this is required diagnostic evidence for a splash-path failure that otherwise
returns status 0 with empty stdout/stderr.

**Startup failures behind the status-0 exit (2026-10-28):** the push run for `2b867db82c`,
[40776325996](https://github.com/lextudio/OpenDevelop/actions/runs/40776325996), is the failure this section explains.
Both native RIDs built and passed the payload bitness checks, then the packaged app exited with status 0 before the
first-render marker, and neither the redirected output nor the application log exposed a cause. Reproducing that smoke
locally under `xvfb-run` with Microsoft's stock .NET runtime, the same one `actions/setup-dotnet` installs, found four
independent causes. They surfaced one after another, because each hid the next. Ubuntu's distro-built runtime is not a
faithful reproduction: its RID graph and runtime identifier differ, and it got past the first cause.

1. **GLFW was never loaded.** Silk.NET locates `libglfw.so.3` under `runtimes/<rid>/native` only by mapping the machine's
   distro RID (`ubuntu.24.04-x64`, ...) to `linux-x64` through the runtime's RID graph. Stock runtimes carry no distro
   RIDs, so the directory was never probed, no window could be created and the startup block shut the app down with
   status 0 and no output. The payload now also keeps `libglfw.so.3` at the application root, where Silk.NET's
   base-directory probe finds it.
2. **The Win32 compatibility shims were missing.** `LibreWPF.Sdk` builds them on Linux as `<name>.dll.so` and
   `lib<name>.dll.so`; the payload script copied the macOS names (`<name>.dll`) and silently skipped them. AvalonDock
   calls `kernel32` from the docking manager's `Loaded` handler, so the main window never rendered. The script now copies
   the Linux names and fails when one is absent, as the macOS bundle script already does.
3. **Restore hit NU1301 without a package token.** The public `ProGPU.WinUI.Designer`, `ProGPU.Xaml` and
   `ProGPU.WinUI.Themes.Fluent` preview.65 packages floor `ProGPU.Layout`, `ProGPU.Virtualization` and `ProGPU.WinRT` at
   preview.65, which neither GitHub Packages nor the synchronized feed carries. Those transitive floors made NuGet probe
   `lextudio_github`, which answers 401 without a credential. The three are pinned at preview.69 centrally and referenced
   directly from the ProGPU design host, so they resolve from the local feed. This matters to local developers; CI
   restores with its token.
4. **The hosted runners have no graphics backend.** wgpu-native aborts with SIGABRT (status 134) at
   `wgpuInstanceCreateSurface`: wgpu-core unwraps the surface from the first initialised backend instance, which is
   absent when no backend started. The workflow installed `libgl1` but no Vulkan loader or driver. It now installs
   `libvulkan1` and `mesa-vulkan-drivers` (Mesa's software Vulkan). Restricting wgpu to Vulkan with the drivers hidden
   (`WGPU_BACKEND=vulkan VK_DRIVER_FILES=/nonexistent`) reproduces the identical panic and exit status locally.

Run [40800159403](https://github.com/lextudio/OpenDevelop/actions/runs/40800159403) (the former `linux-package.yml`
on `ci-probe-linux`) is the first green native Linux package build: both `linux-x64` and `linux-arm64` passed the payload audit,
the startup smoke and the ZIP upload. The causes were diagnosed from the packaged app's own log and from a startup hook
that prints first-chance exceptions (`DOTNET_STARTUP_HOOKS`), which is a quick way to see what the startup block
swallows. Linux still has no test lanes: it is packaged and started in CI and release, not yet an enabled platform in
the test plan.

Known local-only trap, not seen on the runners: `dotnet publish` of the host can fail with `Could not find a part of the
path .../publish/pt-BR/...`. MSBuild's `Copy` task keeps its directory cache with `StringComparer.OrdinalIgnoreCase`, so
within one invocation it never creates both the app's lowercase `pt-br` satellite folder (from
`data/resources/StringResources.pt-br.resx`) and the packages' `pt-BR` folders on a case-sensitive filesystem. Why the
runners avoid it is not established. Pre-creating `publish/pt-BR` works around it. Renaming the resx files would also
touch the language registry (`LanguageDefinition.xml`), so it is a separate localization change.

### Release format decision

Start with framework-dependent, architecture-specific ZIP archives:
`OpenDevelop-linux-x64.zip` and `OpenDevelop-linux-arm64.zip`. Each contains the host, `AddIns/`, `data/`,
legal files and a small `OpenDevelop` launcher. This matches the current Windows/macOS choice to rely on an installed
.NET runtime, is transparent to inspect, and gives us stable GitHub Release assets before committing to a desktop-store
integration. The launcher should fail early with actionable prerequisites (the required .NET runtime, display/session
requirements, and any native libraries that LibreWPF reports missing).

Use ZIP deliberately to match ProjectRover's portable-release convention and to keep extraction tooling uniform for
users and automation. Do not make AppImage, Flatpak, Snap, a `.deb`, or an `.rpm` the first release artifact. Each
introduces a different runtime/sandbox/desktop-integration ownership model. After the ZIP has repeatable smoke and
integration evidence, choose one installer format as a separate product/distribution project; it must not silently
replace the ZIP.

**Superseded (2026-10-30):** the first shipped Linux archives are `tar.xz`, and Windows moved from `.zip` to a solid
`.7z`. The ZIP kept the format "uniform", but it also stored the payload's duplicate dependency closures in full: the
same assembly or native library sits in the application root and in every out-of-process child host, and 64% of the
Linux payload (63% of the Windows one) was duplicate bytes - 498 MB of ZIP for 504 MB of unique Linux content, 828 MB
for 908 MB on Windows. The payload is now hardlinked before `tar` (a repeat becomes a name-only hardlink entry) and
compressed with `xz -9e`; Windows uses 7-Zip's solid LZMA2 block for the same reason. The no-installer constraint and
the reasoning against AppImage/Flatpak/Snap/deb/rpm are unchanged - only the container format moved.

### Phases and gates

1. **Packaging spike, local only.** Add an explicit Linux branch to `dist.ps1` (or a narrow wrapper) with
   `ridFamily=linux`, a Linux payload root per RID, archive creation, runtime-asset pruning that keeps only the target
   `linux-*` tree, and a launch smoke script. `linux-x64` and `linux-arm64` must be built as separate native closures;
   do not create ARM64 by re-zipping an x64 payload. Reuse the existing SPDX/notices generation and AddIn staging; do
   not copy macOS `.app`/DMG assumptions. Record the exact native closure and the output of a clean `tar -tzf` audit
   for each architecture.
2. **CI build evidence.** Define `linux-x64` and `linux-arm64` in the test plan, each with a runner proven to execute
   its declared RID natively, and teach `build-binaries.ps1`, `package-workspace.ps1`, terminal-asset verification,
   and bitness checks the Linux layout. Runner selection is an explicit prerequisite: use an available hosted ARM64
   Linux label if it supplies a native ARM64 process, otherwise provision a maintained ARM64 runner; never call an
   emulated x64 run ARM64 coverage. Begin with a build plus archive/payload integrity check. No existing
   Windows/macOS lane changes status in this step.
3. **Observe-first product smoke.** Add short, isolated Linux integration lanes for x64 and ARM64. Each unpacks its
   own workspace, starts the actual packaged payload under a deterministic display backend, verifies first-window
   readiness and a clean shutdown, and uploads logs/core dumps/screenshots on failure. Add only platform-safe tests
   initially: base, VSEditor compatibility, profiler data-layer and Terminal native-asset/launch checks. Do not mark
   an architecture's entries required until two completed native runs for that architecture pass.
4. **Capability probes before broad coverage.** Separately establish runner prerequisites for LibreWPF graphics,
   GTK/GIR, terminal `libghostty`, debugger attach, D-Bus/portal behavior and pointer injection. Each unavailable
   capability becomes an explicit excluded entry with its reason, not a skipped success. Add designer journeys only
   after GTK installation and native frame rendering are independently proven.
5. **Promote and release.** Promote proven entries from `observe` to `required` per architecture; run a full selected
   Linux matrix plus packaged-payload verification. Then add a matrix-driven `Package Linux` job to `release.yml`,
   upload both `OpenDevelop-linux-x64.zip` and `OpenDevelop-linux-arm64.zip`, make `draft` require the enabled
   Linux jobs, verify each checksum/contents, and include both assets in release notes. A tag must not publish either
   Linux asset until its matching native gate is green. If ARM64 infrastructure is not yet available, do not create a
   misleading ARM64 asset: record it as a release prerequisite and keep the x64 asset's scope explicit.

### Non-goals for the first release

No container GUI workaround, AppImage/Flatpak/Snap packaging, or automatic system dependency installation. Those are
useful follow-ups only after each Linux architecture produces repeatable evidence. Linux's model-only MewUI preview
remains an advertised capability limit; it must not block non-visual MXAML coverage or be reported as visual-designer
parity.

## Rollout history (2026-10-26 to 2026-10-28)

The following entries describe results at the time of each run, not the current status of a lane or commit.
The workbench, debugger, coverage, ARM64 unit, new-project, profiler, reference, LibreWPF, LibreWinForms, MewUI and GTK
journeys were initially added as observations and subsequently measured on hosted runners. Designer journeys temporarily
modify `src/Samples` and restore the original files in cleanup; run them serially in an isolated checkout or archive,
because interruption can leave a sample modified. GTK needs native runtime and GIR metadata: Homebrew GTK 4 and
libadwaita on macOS, MSYS2 UCRT64 on Windows x64 and CLANGARM64 on Windows ARM64. The Windows setup checks both DLL
architectures and metadata before launch. The Windows SDK-selection theory is excluded from the new-project entry because
one row installs an SDK over the network; its other rows need a separately budgeted path.

* **First hosted run (master `69bd9a4a50`, run 40429072140) failed before any new lane ran.** Both Build jobs stopped in
  `verify-terminal-assets.ps1`: the approved LibGhostty.Net 1.0.2 sha512 was stale, because the lextudio GitHub Packages
  payload changed (it, the local cache and the local feed agree; nuget.org's same-version package differs, and
  `NuGet.config` source mapping keeps LibGhostty.Net off nuget.org). It surfaced only now because the plan edit changed the
  NuGet cache key and the old cache held the previous package. Re-record the approved hash whenever the fork republishes
  1.0.2. The same run showed the four `PortableTextCompatibilityTests` cases failing on Windows with "The calling thread
  must be STA" (xUnit v3 theories run on the MTA pool); the test body now runs on an STA thread on Windows. Both fixes are
  in `757a9803fe`.
* **Second hosted run (`757a9803fe`, run 40431285339) is the first with every new lane.** Two Build/setup failures were
  transient and passed on re-run: GitVersion's `Global\gitversion...` named mutex on macOS (first time in ~14 macOS
  builds) and `setup-dotnet` crashing with 0xC0000005 on Windows ARM64. Results by platform:
  * **Windows (x64 and ARM64): every integration entry failed in ~10 s**, because the IDE exited during start-up with
    `PlatformNotSupportedException: Portable media requires a registered portable window host`. The cause was
    `PortableTextCompatibility.Initialize` (from `f087230955`) selecting LibreWPF's portable media backend
    unconditionally; on Windows the SDK bootstrap keeps Windows MIL and registers no portable window host. Fixed in
    `980e1b6a7c`; Windows results are still to be read. The lanes looked green only because of `allowAllFailures`.
  * **macOS ARM64: most entries pass, and a failed entry is usually one or two cases out of many** (an entry fails if any
    case fails; LibreWPF editing lost 1 of 30). Remaining cases: real pointer input not delivered on the hosted runner
    (Terminal pad 3, MewUI and GTK drag-drop, LibreWPF Ctrl-click, one debugger case); the new-project dialog (3,
    `KeyNotFoundException: 'net10.0'`, the runner's SDK set differs); 17 debugger cases where debugging starts but no
    breakpoint is hit; and two designer property round trips. `vseditorcompat-tests-arm` passed 141/141 but exited 1:
    34 `[UIFact]` dispatchers each made `WeakEventTable` wait 300 ms at exit, past the xUnit v3 runner's 11 s limit;
    fixed in `a57cd78dd7` with the WPF compat switch.
  * Windows ARM64 `base-tests-arm`: two hot-reload end-to-end cases fail (WinUI ARM64 and WPF); they pass on x64.
  * Entries that passed on macOS in this run (candidates once repeated): all five workbench classes, solution folder,
    project options, T4, Task List, project reload, Razor, Add Reference, fixture isolation, Profiler journeys, WPF
    designer assembly lock, code coverage, GTK nested edit, LibreWinForms editor, and the Base, XamlDom and Profiler units.
* **Third hosted run (`980e1b6a7c`, run 40444468212): Windows integration runs for real.** Windows x64 passed all five
  workbench classes and 11/11 `integration-core` entries; Windows ARM64 passed the workbench and 9/10 core entries;
  code coverage passed everywhere; the debugger classes passed 14/14 twice on Windows x64 and lost one case each on
  Windows ARM64. `vseditorcompat-tests-arm` now exits in a second. Five jobs hit their timeout (shown as cancelled):
  both Windows designer jobs (still running correct but slow journeys), and macOS core, GTK and hot reload (macOS hot
  reload for the second run in a row; macOS core took about 7 minutes of tests in the previous run, so something hung;
  cancelled jobs keep no log). The breakpoint failures are macOS only. `integration-designer` was therefore split:
  `integration-librewpf-designer` (60 minutes) holds the two LibreWPF entries, and
  `integration-mewui-winforms-designer` (45 minutes) holds MewUI and LibreWinForms. Both were folded into
  `integration-designer` right after, when the archive lanes were merged by reliability (see "Lanes").
* **First run with the merged lanes and entry budgets (`d84d34c4e7`, run 40461019311).** 13 jobs and 341 runner-minutes,
  against 26 jobs and 590 runner-minutes (five of them cancelled at their lane timeout) on run 40444468212; the nine lane
  jobs started together instead of queueing. Every job finished and no entry reached its budget. `integration-stable`
  passed 19/19 entries on macOS ARM64 and 17/17 on Windows x64; on Windows ARM64 only `add-reference-journey` failed, for
  the second run in a row, because the Add Reference dialog never gets native focus there
  (`"nativeFocused":false,"foregrounded":false`, `AddReferenceTests.cs:81`) - a foreground limitation of that runner, the
  counterpart of macOS's undelivered pointer input. The macOS entries that used to hang ended in minutes this time
  (Hot Reload 139 s, GTK 56 s, MewUI 97 s, Terminal 94 s) with ordinary case failures. On Windows x64 the debugger
  classes, Hot Reload, MewUI and both GTK entries passed. Measured maxima against budgets: LibreWPF editing 1561 s (35
  min), debugger 472 s (10 min, the tightest), feature debugger 513 s (12), GTK 496 s (12), MewUI 427 s (10), workbench
  314 s (8), Profiler journeys 378 s (10); the slowest lane, Windows designer, took 59 of its 80 minutes.
  Promotion followed in the next change, under the rule below: the `integration-stable` entries became `required` on
  macOS ARM64 and Windows x64 (`add-reference-journey` stays `observe` on Windows ARM64) and the lane lost its
  `allowAllFailures`; the push of that change is the confirming run, since a docs-only push triggers no CI.
* **First gated run (`aafaf5b745`, run 40470967407): the promotion held.** With `integration-stable` required on macOS
  ARM64 (19 entries) and Windows x64 (17) and no `allowAllFailures`, both jobs passed, so those 36 entry/platform pairs now
  gate `master`. Every other lane job passed as well; no entry in the two Windows designer jobs reached its budget (no
  `timeout` row; LibreWPF editing took 1423 s and 1574 s of its 35 minutes). The run first
  failed in `unit` on one `profiler-tests` case, `CaptureTests.Capture_CarriesTheRuntimeCountersAlignedWithTheSamples`
  (`mode: Allocation`), whose last `gc-heap-size` point was 0 (`CaptureTests.cs:134`, `heap.Last > 0`); a re-run of that
  job passed. Three local macOS captures of the same fixture showed every `gc-heap-size` payload with `Count=1` and a
  positive mean, but none reproduced the zero, so the cause (an empty end-of-session interval included) is still open.
  It is the only `required` entry that has failed so far; if it fails again, make the test print the whole counter
  series before changing it.
* **Windows ARM64 promoted next.** On Windows ARM64 the other 18 `integration-stable` entries passed on runs
  40444468212, 40461019311 and 40470967407 (the first run had no IDE there), so they are `required` too;
  `add-reference-journey` failed on all four runs and stays `observe`. The confirming run (`8e11e823c1`, run
  40482781106) passed all 13 jobs, so 54 entry/platform pairs now gate the workflow. `profiler-tests` passed there,
  so the new `gc-heap-size` series message has not been seen yet.
* **Windows observe entries promoted (2026-10-27).** On Windows x64, `base-tests` and `xamldom-tests-microsoftwpf`
  passed runs 40495471973, 40501928801 and 40514802977; `debugger-journeys`, `debugger-feature-journeys` and
  `wpf-hot-reload-journeys` passed those three and 40524161593; `librewinforms-designer-editor`,
  `mewui-designer-journeys`, `gtk-designer-journeys` and `gtk-designer-nested-journey` passed 40495471973 and
  40524161593, the two runs that completed the designer lane. On Windows ARM64, `librewinforms-designer-editor` and
  `gtk-designer-nested-journey` passed those same two. Those 11 pairs are `required`.
  At that point focus mode left Windows x64 with only `librewpf-designer-editing` and no in-place unit job (that entry
  was promoted later the same day, below).
* **macOS debugger unblocked and promoted (2026-10-27).** Every debugger attach on the hosted macOS runner hung inside
  `ICorDebug.DebugActiveProcess`: macOS authorizes `task_for_pid` through `system.privilege.taskport`, and on the runner
  nobody answers that prompt (a developer Mac caches it, so it never reproduced locally). `ci.yml` now enables developer
  tools and allows that right in the macOS lane (`a24f882e56`). Runs 40582707365 and 40595645276 then passed
  `debugger-journeys`, `debugger-feature-journeys`, `wpf-hot-reload-journeys`, `base-tests-arm`,
  `librewinforms-designer-editor` and `gtk-designer-nested-journey` on macOS ARM64, so those 6 pairs are `required`.
* **LibreWPF editing promoted on Windows; macOS templates fixed (2026-10-27).** After `8357403143`/`11191d5759` (selection no
  longer waits on a dead or reopening WPF child) and `ee763d3e7f` (the binding tests ignore the GPU-less software fallback
  warning), `librewpf-designer-editing` passed all 30 cases on Windows x64 and ARM64 in runs 40595645276 and 40606824351,
  so both pairs are `required`. `cc569fd5a8` installs SDK templates only from the runtime-matching `templates/` folder (the
  macOS image keeps .NET 8, 9 and 10 side by side, and an older pack won); `new-project-dialog-macos` then passed in run
  40606824351 and, after passing 40615707034 too, is `required` on macOS ARM64,
  its only platform, so it moved to `integration-stable`.
* **Windows ARM64 unblocked and promoted (2026-10-28).** The windows-11-arm image logs in to the first-logon privacy
  page (screenshot in the uploaded logs), so every pointer journey saw no foreground window; the "Prepare the Windows
  desktop" step ported from AvalonDock (`32fd2eda79`, `357e9326bb`) clears it and keeps `wsl.exe` windows away. The lane
  runs the x64 build's output, whose PDBs name `D:\a\...`: `e2dc739e95` maps that path onto the ARM64 workspace, and
  `1966db2a72` builds the ARM64 WinUI Hot Reload fixture on x64 and runs the WPF one through dotnet. After that every
  ARM64 integration entry passed run 40656190581; runs 40662664664 and 40671568295, the last two completed, then passed
  `base-tests-arm`, `add-reference-journey`, `debugger-feature-journeys` and `gtk-designer-journeys` on Windows ARM64, so
  those four are `required` there. `debugger-journeys` and `mewui-designer-journeys` each failed once in 40662664664 (a
  stop racing the adapter's stdin, fixed by `c7497292df`; an items-editor save, now logged in full by `82ba0c62ce`) and
  stay `observe` for one more green run. The first three promoted entries stay in `integration-unstable` (see "Lanes").
* **Desktop diagnostics and targeted runs (2026-10-28).** macOS lanes report input readiness and TCC decisions, probe
  native click delivery and sample window geometry (`0ee0b96365`, `4db0e6098a`, `9f9947628b`, `2d89e992ab`).
  `ddd19ef9ec` adds the `platforms` dispatch input, so an unavailable platform no longer holds up other selected jobs.
  `f405f23b06` narrows the Windows watchdog to WSL update processes and attempts the ARM64 update once before starting
  it; this is intended to stop update windows taking focus without killing unrelated WSL probes, but its push run was
  cancelled and the change still needs hosted verification.
* **Next:** inspect per-entry results and durations across multiple hosted runs, fix failures by platform, and promote
  stable entries to required. Continue expanding the remaining runnable suites, prioritizing high-value integration
  journeys; record exclusions and prerequisites before scheduling environment-dependent tests.

## Shape: compile once, test in parallel lanes

`.github/workflows/ci.yml` is the one workflow. `.github/ci/test-plan.json` is the only place that decides what runs.

```
plan  ->  build (per platform)  ->  test (per platform x job, in parallel; a job runs its lanes one after another)
          compile once, upload       download, unpack, run the lanes' test assemblies
```

* **plan** (`plan-matrix.ps1`) reads the plan and emits the two job matrices. A packaging platform gets a build job when
  an enabled archive lane needs it; a (platform, job) pair gets a test job when one of its lanes has an enabled entry (and a
  platform that names `singleJob` plans one job for its non-`standalone` lanes). Focus and platform filters apply before
  the matrices are created. Entries can normally be enabled in the plan; new system prerequisites can require workflow changes.
* **build** (`build-binaries.ps1`, `package-workspace.ps1`) is the only job that restores and compiles, with one exception: the `winui` and `winui-microsoft` jobs
  build the Microsoft design hosts themselves (a best-effort step running the integration project's
  `BuildMicrosoftDesignerHostsForIntegrationTests` target), because only Visual Studio MSBuild can build them and the build job does not. It builds every
  distinct `project` of an enabled entry, prints per-project durations and output sizes in the job summary, then packs
  the whole workspace (sources and all build outputs, no `.git`, no `node_modules`) and uploads it as one archive
  (zstd when the runner's `tar` supports it, gzip otherwise; the upload does not compress a second time). Refuses to pack
  a `NuGet.config` that holds a clear-text credential.
* **test** (`run-test-plan.ps1`) unpacks the archive and runs the lane's entries, each `xunit-exe`
  one also writing a TRX (`-trx <results>/<entry>.trx`, which is how xUnit v3 spells it; `--report-trx` is the Microsoft
  Testing Platform option and is rejected). The workflow publishes those as a check (`dorny/test-reporter`, guarded by
  `continue-on-error` so a fork PR's read-only token cannot fail a lane) and uploads them as an artifact: `xunit-exe`
  runs the compiled xUnit v3 assembly directly (`dotnet <dll> [args]`, so the integration classes are
  `-class <name> -parallel none`), `msbuild` runs the AddIn SDK assertion projects with `-t:Build`. Nothing is restored
  or built there by the runner (the Microsoft host build of the `winui` and `winui-microsoft` jobs is the one exception). Some integration journeys restore temporary fixture projects using the populated package
  cache; those restores can consult configured feeds. The workflow does not write credentials into the workspace archive.
  Windows ARM64 maps the original x64 build workspace path to its own checkout for paths embedded in build outputs and PDBs.
* There is no in-place lane any more (until 2026-11-02 `unit` compiled in its own job with `buildsInLane`). It reported a
  few minutes earlier, but it compiled the same tree a second time and tested a build no other lane used; Windows ARM64
  could not use it at all. The unit suites are now one more lane on the build archive.

The package folder travels as an artifact, not an `actions/cache` entry (changed 2026-11-02). It used to be a cache entry keyed by
`Directory.Packages.props`, `global.json`, `NuGet.config`, the test plan, fixture projects and the requested batch, saved by the
build job and restored by the lanes with `fail-on-cache-miss: true`. The repository's cache is capped at 10 GB
(`gh api repos/<repo>/actions/cache/storage-limit`) and the four per-platform entries were 3.4-4.3 GB each (about 14.4 GB), so
GitHub evicted one whenever all four were saved. Run 41457885169 lost the Windows entry that way: its builds finished at 17:11
but `Build (macos-arm64)` waited 2.3 hours for a runner, every lane `needs` the whole build matrix, and the macOS build's own cache
save at 19:38 evicted the oldest entry, so every Windows lane failed at "Restore the NuGet package cache" before running a test.
Now the build job packs the folder (`package-workspace.ps1 -Kind NuGetCache`, no per-platform trimming) and uploads it as
`nuget-<platform>` (1-day retention, like the workspace archive); a lane with `needsNuGetCache` downloads and unpacks it before
the Terminal asset verifier. The IDE host is not self-contained - it resolves its LibreWPF assemblies from the global packages
folder at run time, which the first integration lane run showed as a start-up `FileNotFoundException` for `PresentationFramework` -
so the lanes that start it still need the folder. The cost is that the build job restores every package from the feeds on each run
(it was 1 second of cache restore plus a 4 GB read before) and that each lane downloads about as much as it used to restore;
the gain is that nothing depends on the 10 GB budget or on how long a lane waits for a runner.

## What makes a green lane mean something

`run-test-plan.ps1` refuses five shapes that used to pass silently:

* an `xunit-exe` entry that exits 0 but prints no test total, or a total of 0 - a filter that matches nothing, or an
  assembly that never ran, is a failure (a `::warning` while the entry is only `observe`, a `::error` once `required`);
* a lane in which every entry failed, whatever their modes say, unless its definition explicitly sets `allowAllFailures`
  for observe-first rollout or a tracked host defect. Such a lane can be green with no passing tests, so its entry summary
  must be checked before promotion;
* an entry whose test assembly was never produced - the build step is named in the error;
* an `xunit-exe` entry that exits 0 with every test skipped (xUnit counts a skip in the total, so a missing checkout, host or
  payload would otherwise pass): `Get-TestSkipped` reads the summary's `Skipped` count, and
  `.github/ci/tests/verify-test-summary.ps1` checks it against the real summary format;
* an `xunit-exe` entry that sets `"noSkips": true` and exits 0 with any case skipped. The all-skipped rule misses a corpus that
  runs only in part (a partial checkout, a host that was not built), so an entry that must exercise every case it selects opts
  in to this stricter rule (`Test-SkipsForbidden`). The three WinUI Gallery entries (`winui-gallery-basics`,
  `winui-gallery-abstract-root`, `winui-gallery-render`) set it; `wpf-gallery-corpus` (an opt-in full-sweep case skips by
  design), `winui-microsoft-cell` (its Gallery cases skip by design: it pins `OD_WINUI_GALLERY_ROOT` to a missing path) and
  `winui-uno-cell` (two device journeys skip off their OS) do not. `build-selection.ps1` pins exactly which entries carry it.

Every entry also has a time budget: its own `timeoutMinutes`, else its lane's `entryTimeoutMinutes` (5 minutes in the
integration lanes). Past it, `run-test-plan.ps1` kills the entry's process tree (the IDE the fixture started included),
records `timeout` and runs the next entry; a `required` entry that times out fails the job. Just before the kill it saves a
full-screen `<entry>.timeout.png` (`screencapture -x` on macOS, the virtual screen through System.Drawing on Windows), since
a hang is often a modal error dialog only the screen shows; a failed capture is reported (for example macOS's "could not
create image from display" without Screen Recording permission) and never changes the outcome. The output is printed as it
arrives and kept as `<entry>.out.log`/`.err.log` with the TRX files. Before this, output appeared only when the process
exited and nothing stopped a hung entry, so a hang ran into the lane timeout, which cancels the job and loses every
result of it (cancelled jobs keep no log). Budgets come from measured durations: the default covers every entry that
took under about three minutes, and longer ones carry their own (`workbench-tests` 20 and `workbench-extension-tests` 15, `profiler-journeys` 10, debugger
classes 10 and 12, WPF Hot Reload 8, LibreWPF editing 35, MewUI 10, GTK journeys 12). The lane `timeoutMinutes` is only
the safety net: the slowest preparation (about 21 minutes) plus the lane's measured tests plus one budget.

`observe` means an individual failure does not fail the job; a lane with `allowAllFailures` can also stay green when no
entry passes. So read "Failed observed tests" in the summary of the `Release grade` job (`list-failed-tests.ps1`): `NEW` did not
fail in the run before, `again` did, and `no comparison` means that its entry did not run there. Look at each `NEW` first; one can
hide in an entry that was red already. The list never fails the job.

Jobs run on separate fresh machines, so they cannot interfere through ports (the DevFlow port), config directories, temp
files or a shared IDE instance. Inside a job the lanes, and inside a lane the entries, run one after another on the one
machine; an integration entry starts its own IDE process, waits for it to exit and kills its whole process tree if it
overruns its budget. Putting several lanes in one job adds no kind of sharing that entries of one lane did not already have
(same machine, same ports, same temp area, strictly one after another), but it does mean a leftover process of one entry can
now reach the entries of the next lane too; that is why the `fast` group keeps the 'observe' lane
(`integration-unstable`) last: its pointer journeys leave IDE windows behind, and those must not sit in front of a designer
drag or the Simulator lane.

What a platform may build and how its lanes must run is the packaging contract, not a CI preference: one Windows payload
serves x64 and ARM64, macOS ships osx-arm64 only. [`dual-architecture-packaging.md`](dual-architecture-packaging.md)
states it, and its "CI: the same contract, enforced instead of hoped for" section maps it to the checks that live in this
workflow (`buildFrom`, the archive rules per platform, the payload scan and the per-lane RID/architecture check).

## Skipping a platform (no runners, quota)

When GitHub has no runners for a family (macOS ran out of minutes), set the repository variable `CI_SKIP_PLATFORMS` to a comma
separated platform list (`gh variable set CI_SKIP_PLATFORMS --body macos-arm64`). `ci.yml` hands it, together with the dispatch
input `skip_platforms`, to `plan-matrix.ps1 -SkipPlatforms`, which drops those platforms' build and lane jobs after `-Platforms`
is applied, so every push and pull request runs without them; `gh variable delete CI_SKIP_PLATFORMS` restores the full run.
A platform that another kept platform builds from (`windows-x64` for Windows ARM64) cannot be skipped alone, and a run with
anything skipped is still release-grade, but only for a release that skips the same platforms: `release-grade.ps1` writes the skipped list
into the marker (`skipped: macos-arm64`), and `release.yml` reads the same variable (plus a dispatch input `skip_platforms`), leaves out the
macOS build, verification and `OpenDevelop-macos.dmg`, counts only CI runs whose skipped platforms it skips too (a macOS-free run cannot
vouch for a release that ships macOS), and notes in the draft that macOS is missing. Only macOS can be skipped in a release for now.
`.github/ci/tests/verify-skip-platforms.ps1` checks the matrices in the Plan job.

## Device journeys (emulator and Simulator)

A device journey needs a runner that hosts the device, and only two hosted image families do:

| Journey | Runtime | Runner | Why |
| --- | --- | --- | --- |
| iOS Simulator (`IosSimulatorDebuggingIntegrationTests`) | iPhone simulator, `xcode-27` image | own `mobile-ios` job on `macos-arm64` (the lane names `xcode-27` and `standalone`) | A simulator is a native macOS process, so no virtualisation is involved; the .NET 11 iOS workload set pins `Microsoft.NET.Sdk.iOS` 27.x, which needs Xcode 27, and no `macos-26` image carries it. The image's default is Xcode 27.1, but the workload pack requires exactly 27.0, so the job `xcode-select`s `/Applications/Xcode_27.app` before it starts a simulator. |
| Android emulator (`AndroidDebuggingIntegrationTests`) | headless `google_apis` x86_64 AVD | `linux-x64` on `ubuntu-latest` | The emulator needs KVM. The hosted Linux x86_64 runners provide it; macOS arm64 and `ubuntu-26.04-arm` have no nested virtualisation. |

Each journey stays in its own lane (`mobile-ios`, `mobile-android`) because each needs a runner the rest of the plan does not
use; on macOS the Simulator lane is `standalone`, so it keeps its own job on the Simulator image while the platform's other
lanes run in the `fast`, `stable`, `stable-2` and `designer` jobs as on Windows and Linux, and Linux runs its own `mobile-android` job. A lane declares what it may run as a
class-to-OS-family map:

```json
"deviceClasses": { "AndroidDebuggingIntegrationTests": "linux" }
```

`verify-no-device-journeys.ps1` (run by the `plan` job, which sparse-checks out the integration test sources for it) scans
those sources for classes that use `simctl`, `avdmanager`, the `emulator` binary or `adb`, then fails when

* an entry runs one of them from a lane that does not declare it (by `-class` or `-method`),
* a declared class name does not exist in the sources, so a rename cannot silently allow a different class,
* a lane's job would run on a runner image of another OS family (the lane's own `runner`, else the platform's), or
* an integration-test entry uses no `-class`/`-method` selector, or filters with `-namespace` or any `-trait` other than `Runtime=<WinUI cell>` (accepted only on Windows entries, where the Uno
  iOS Simulator and Android Emulator journeys skip themselves), which could run a device journey by accident.

A class that mixes device and other journeys (`AddInTests`) therefore cannot be listed by `-class` or `-method`; its WinUI
cells are selected by `-trait Runtime=<cell>` instead (Windows entries only), or move its device journeys into a class of their own. The hermetic unit tests about devices stay in `base-tests` and are fine: they
parse `adb devices` or `simctl` text, build launch scripts, or drive a fake `adb` shell script, and they need no emulator.

Each lane job provisions its own device in front of the journey:

* **Both**: install the .NET 11 SDK into `~/.dotnet` with `dotnet-install.sh --no-path` and add the platform workload
  through the SDK's own workload set. `setup-dotnet` is deliberately not used: it repoints `DOTNET_ROOT`/`PATH`, which
  would change the runtime the archive's net10.0 test host runs on. `SdkRootCandidates.WithSdk11` finds `~/.dotnet`, and
  the journeys register it with `od.sdk.add-custom-root` - the same opt-in as Tools > Options > .NET SDK.
* **`mobile-android`**: enable `/dev/kvm` (the image ships it root-only), install JDK 17, install the emulator and the
  `android-35;google_apis;x86_64` system image, boot the `opendevelop-ci` AVD headless, and fail fast on `-accel-check`
  or a boot that never reaches `sys.boot_completed`. The job must not run `install-linux-prerequisites.sh
  --reclaim-disk`, which deletes `/usr/local/lib/android`.
* **`mobile-ios`**: boot the first available iPhone simulator with `simctl bootstatus -b`, so the IDE's "booted iPhone
  first" choice is unambiguous; also print `xcodebuild -version`. The pointer/desktop diagnostics in that job are gated
  off for this lane; the debugger-attach authorization stays on, because SharpDbg attaches to the simulator app.

Both lanes start with `allowAllFailures: true`, the bootstrap exception described under "Lanes": a lane whose only entry
failed would otherwise be red from its first run, before there is anything to learn from it. Drop the flag and promote
each entry to `required` after two green runs.

**A skipped journey is not a passing one.** xUnit reports a skip in the total; an entry in which every test skipped is now
recorded as failed, but a lane with `allowAllFailures` stays green around it. Read the entry's own result and its test count
in the job summary rather than the lane's colour; the entry notes say which prerequisites make the journey skip.

## How an entry is enabled

* `batch` orders the rollout; `throughBatch` is the highest batch that runs. `workflow_dispatch` can override it once
  (`through_batch`) to try the next batch without a commit.
* Per platform a status is `observe` (runs; a failure is an annotation and a row in the job summary, the job stays
  green), `required` (a failure fails the job) or `excluded` (does not run, `reason` says why). A platform missing from an
  entry is excluded.
* A new batch starts as `observe`. Promote an entry to `required` on a platform once the last two hosted runs that
  completed it there both passed (read the per-entry tables in the job summaries: with `observe` a green run does not mean
  the tests passed; a cancelled job does not count as a run), and put the measured duration into `measuredSeconds`. The
  push that promotes it is the confirming run: if the entry fails there, set it back to `observe` instead of retrying.
* An entry names its `lane`, `kind`, `target` (the test assembly or project), `args`, and the `project` the build job
  compiles for it. A lane is defined once under `lanes` with its timeout. An optional `env` (name -> value) is set for that
  entry's test process only (for example the `OD_WINUI_RUNTIME` pin of a WinUI cell); `-trait Runtime=<WinUI cell>` selections
  are accepted by the device-journey guard on Windows entries only.
* `additionalProjects` names fixture projects that the entry needs built before the archive is created. Optional
  `platforms` refer to the build platform: both Windows architectures consume the `windows-x64` archive. The WPF Hot
  Reload entry builds the LibreWPF application and class-library host on both build platforms, plus the Microsoft WPF
  class-library host on Windows.

## Lanes

Preparing a lane job costs more than most entries: downloading and unpacking the workspace archive and restoring the
NuGet cache took 11-15 minutes on Windows (up to 21) and 3-12 minutes on macOS on run 40444468212, against 1-2 minutes of
tests for code coverage and the ARM64 unit suites. So entries share as few jobs as possible, grouped by how reliable they
have been, and a lane is split only for a real environment need or a timeout.

Since 2026-11-02 that is made explicit by the lane's `job` in the plan: lanes of one platform with the same `job` run in one
CI job, one after another, on the one unpacked archive. `unit` and `integration-unstable` are job
`fast` (unit first, so its result arrives within minutes); `integration-stable` is job `stable` and `integration-stable-2` (its second half, from `workbench-tests` on) is job `stable-2`, split on 2026-12-03 because the one lane measured about 66 minutes on Windows x64 (run 47133139321) and spent its 65-minute budget, skipping the required `code-coverage-journeys` (each half is about 33 minutes plus preparation; a platform with few entries in a half pays the preparation for little, as Linux does for its three `stable-2` entries); `integration-designer` is job `designer` (which also needs the GTK runtimes); `integration-winui` is job `winui` (Surface, host selection and Uno, 120 minutes) and `integration-winui-microsoft` is job `winui-microsoft` (the Microsoft cell and both Gallery corpora; Windows x64 only, 320 minutes; both lanes are `allowAllFailures` and all their entries `observe`; the Microsoft lane's two Galleries are cloned by ci.yml). Run 41395236804 spent 70 minutes of its lane jobs on downloading and unpacking against 30 minutes
of tests, Windows ARM64 alone paying 11-15 minutes three times for 16 minutes of tests; each platform with a designer lane now pays it four times (`fast`, `stable`, `stable-2` and `designer`; the split of 2026-12-03 added the middle two), and Windows x64 pays it a fifth and a sixth time for `winui` and `winui-microsoft` in a full run (fewer in a focus run, where a lane without an observed entry is not scheduled).
A job's timeout is the sum of its lanes' timeouts plus 30 minutes of headroom for the
preparation that sits outside every lane budget.
Each lane still keeps its own budget: `run-test-plan.ps1` starts no further entry once the lane's `timeoutMinutes` are spent
(they are reported as skipped, which fails a `required` entry and only warns for an `observe` one), so a slow lane cannot eat
the lanes after it. A failing lane, or one whose script throws, does not stop the next one, and the step fails if any lane
failed.

macOS briefly merged its lanes into one `macos` job through `singleJob` (runs 42173315312 and 42246598022 had lost jobs to
"runner lost communication" and unacquired runners), but the merged job exceeded its timeout, so macOS is split into `fast`
and `designer` again (and, since 2026-12-03, `stable` and `stable-2` as every platform). The Simulator lane stays `standalone` in its own `mobile-ios` job on `xcode-27`: its SDK 11, iOS
workload and booted simulator must not sit on the machine that runs the GUI lanes. The `singleJob` mechanism remains
available, but no platform names it.

* `unit` runs the unit suites (Base, VSEditorCompat, XamlDom, Profiler, the AddIn SDK projects) on every platform from
  that platform's build archive; an entry gets 10 minutes so one hang cannot use up the lane.
* `integration-stable` holds the entries that passed on every hosted run in which the IDE started: the five workbench
  classes, the stable core journeys (solution folder, project options, T4, Task List, project reload, the Windows Terminal
  journey, Razor, the Windows and macOS new-project dialogs, fixture isolation, Profiler journeys, the WPF designer
  assembly lock), code coverage, and the VSEditorCompat, XamlDom and Profiler suites on the ARM64 platforms. Its
  entries are `required` on the platforms where each is enabled (each passed on the last two hosted runs that completed it there;
  the results are recorded above), and the lane has no `allowAllFailures`. `new-project-dialog-macos` joined later: it
  failed on the hosted runner until `cc569fd5a8` and moved here after two green runs. `add-reference-journey` is `required` on
  all three platforms since 2026-10-28 but still runs in `integration-unstable` (see below and "Focus mode").
* `integration-unstable` holds entries with known hosted failures or under investigation, such as the macOS Terminal pad
  (pointer input). Some of its entries are `required` where they pass: WPF Hot Reload on macOS ARM64 and Windows x64, and
  `base-tests-arm` and `add-reference-journey` on every platform. Those last two would belong in `integration-stable` under
  the rule below, but stay until a full run has re-measured that lane (55-minute timeout) with them added.
  Entries run in plan order, and Hot Reload is last so a hang there cannot hide the others. Move an entry to
  `integration-stable` under the same two-run rule.
* `integration-debugger` holds the two debugger journey classes (`debugger-journeys`, `debugger-feature-journeys`). They
  left `integration-unstable` on 2026-12-22 when both outgrew their 15- and 20-minute budgets on Windows: the classes had
  grown to 37 and 43 cases at 20-30 s each, and runs 50977446898 and 50995110671 killed them while they were still
  finishing journeys. Their budgets are now 25 and 30 minutes, and on Windows the lane runs in `designer-2` (after
  `integration-web`, about 10 minutes there) instead of lengthening `fast`, which already took 55 minutes; elsewhere it
  stays in `fast`.
* `integration-designer` holds every designer journey (LibreWPF editing and property editors, LibreWinForms, MewUI and
  both GTK entries) and installs the GTK runtime (`needsGtk`, 3.5 minutes on Windows). Entries in a lane run one after
  another, so the LibreWPF journeys that edit `src/Samples` in place still never share the sample with a running test.
  On Windows the 30 LibreWPF editing journeys alone took 24-28 minutes (budget 35 minutes). The GTK journeys class grew from 12 to
  35 journeys; on run 41379926317 both Windows jobs killed `gtk-designer-journeys` at its old 12-minute budget while it was
  still progressing (the app log shows 20 journeys started in 11 minutes, 35 seconds each on average; ARM64 the same), so the
  entry now measures 1250 seconds with a 28-minute budget and the lane's timeout is 100 minutes (about 15 minutes of
  preparation, 3.5 for GTK, 25-28 LibreWPF, 21 GTK, 7 MewUI and 2 WinForms plus the nested GTK journey). If the lane
  outgrows this again, split the GTK entries into their own lane rather than raising it further. The setup uses Homebrew on
  macOS and architecture-specific MSYS2 environments on Windows, verifying the Windows DLLs and GIR metadata.
* `integration-winforms-menu` holds the WinForms menu and strip editing journeys (`winforms-menu-editing`). On Windows it runs in
  `microsoft-designer`, elsewhere in `designer`. In run 51821557531 the Windows ARM64 `designer` job was the last to end (29.9 minutes
  against 10.6 for `microsoft-designer`), with 7.6 minutes in this one entry, so moving it shortens the whole run by about 7 minutes.

Merging the former nine archive lanes into these three changed no build input: `build-binaries.ps1 -List` produces the
same 23 Windows x64 and 21 macOS ARM64 projects before and after.

### Focus mode

While many entries still fail, the plan's top-level `"focus": true` runs only the `observe` entries on each platform: a
`required` one has already passed on the last two hosted runs that completed it, so rerunning it on every push mostly buys
the 11-15 minutes of lane preparation again. `.github/ci/run-statuses.ps1` holds the rule, and `plan-matrix.ps1`,
`build-binaries.ps1` and `run-test-plan.ps1` all use it, so a skipped entry is neither scheduled, built nor run. With it,
`integration-stable` was left with no entry at all on the platforms that had promoted everything (6 integration jobs instead of 9; observe entries added since, such as `project-lifecycle` on Windows, schedule it again), and the
build lists shrank from 23 to 15 Windows x64 and from 21 to 14 macOS ARM64 lines when focus mode was introduced
(each later promotion shrinks them further). `add-reference-journey` moved to
`integration-unstable` for that reason while it was `observe` on Windows ARM64 only (it would otherwise have kept
`integration-stable` alive for one known failure); it is `required` everywhere now and stays in `integration-unstable`
for the reason given under "Lanes". A promoted entry stops running too, so run full once before trusting master again
(`gh workflow run ci.yml --ref <branch> -f full=true`), and set `"focus": false` to go back to full runs when the
failures are under control. Focus mode does not gate anything: the `required` entries are not checked while it is on.

Both architectures of one OS cover the same entries in a focus run, apart from entries that genuinely depend on the
architecture (`excluded` with a reason, such as the Android emulator journey that needs the KVM only Linux x86_64 runners
have). Applied per platform, the rule did not: `debugger-journeys`, `addinsdk-tests`, `addinsdk-staging-tests` and
`xamldom-tests-microsoftwpf` were `required` on Windows x64 (skipped) but `observe` on Windows ARM64 (run), so only ARM64
ran them and its fast job looked slow for work x64 never did. `Test-EntryRuns` therefore keeps a `required` entry running
while another architecture of the same OS (the platform name before `-`) still observes it; other OSes do not count, or
focus mode would skip nothing. The entries that listed no ARM64 status at all (Razor highlighting, WPF Hot Reload and the
WinUI entries on Windows; the XSG end-to-end, SDK-at-startup and net11 project entries on Linux) start as `observe` there,
and the WinUI setup steps of `ci.yml` (Microsoft host build, Windows App Runtime, Windows SDK, the Gallery clones) run on
Windows ARM64 too. `.github/ci/tests/verify-arch-parity.ps1` (run by the plan job) fails the plan when an entry runs on one
architecture of an OS but not the other, in focus mode or a full run, unless it is `excluded` there with a reason.

## Current plan (Windows x64)

* Lane `unit`: `OpenDevelop.Base.Tests`, `OpenDevelop.VSEditorCompat.Tests`, `OpenDevelop.XamlDom.Tests.LibreWPF` and
  `.MicrosoftWPF`, `OpenDevelop.Profiler.Tests`, and the two `OpenDevelop.AddinSdk*.proj` builds (run with `dotnet msbuild -t:Build` as
  `doc/technotes/addin-sdk.md` says; `dotnet build` of the same file fails because its restore changes what the asserted
  targets see). They need no IDE process.
* Lanes `integration-stable`, `integration-stable-2`, `integration-unstable` and `integration-designer`: the integration entries, grouped as
  described under "Lanes". Lane `integration-winui` (Windows x64 only, job `winui`): the WinUI Surface, host-selection and Uno entries; lane `integration-winui-microsoft` (job `winui-microsoft`): the Microsoft
  cell and the real WinUI-Gallery and WPF-Gallery corpora, all `observe` (the cells are selected by `-trait Runtime=<cell>`, so the `AddInTests` WinUI journeys run there). Host selection and the Microsoft entries need the Microsoft design hosts, so both jobs run a best-effort step that builds them with Visual Studio MSBuild.
* Lanes `mobile-ios` and `mobile-android`: the iOS Simulator and Android emulator debugging journeys. Each needs the one
  runner image family that hosts its device (see "Device journeys"); either way the lane is its own job (`mobile-ios` is
  its own `standalone` job on macOS, `mobile-android` is the linux-x64 job). Both run `observe` and are the reason
  plan entries may now declare `deviceClasses`.

Not planned yet: the rest of `AddInTests` beyond the WinUI cells above (about 15 minutes, its own lane), and the heavy or environment-bound ones named in
`tests/OpenDevelop.IntegrationTests/TESTING.md` (dotnetup SDK installs, runtime upgrade, performance gates, probes).
The Profiler tests and the Terminal journey are plan entries now; `profiler.yml` and `terminal-cross-platform.yml` were
deleted with that fold. The Profiler shares the `unit` lane (its data layer attaches to a real process and needs no IDE
host), and the Terminal journey runs in the integration lanes and gets its `win-x64` add-in from `buildLast`, the way its own
workflow built it. Every platform still has observed entries (Windows x64 has thirteen, among them the eight entries of
`integration-winui` and `integration-winui-microsoft`); Linux runs observed entries only.
The `platformNotes` in the plan record each decision.

## The archives

Every lane consumes the workspace archive. The first full run measured the raw workspace at about 14 GB (`AddIns` 12.2 GB: every
add-in carries ~550 MB because the RID-less build copies the native libraries of every system, and `.pdb` files are 4.2 GB
of it), packed to 5.3 GB, and the test jobs spent 4 to 6 minutes downloading and unpacking it. `package-workspace.ps1 -Platform windows-x64` therefore leaves
out what Windows can never load: `.so`, `.dylib`, `.a`, `.lib`, the `runtimes/<linux|osx|android|ios|tvos|maccatalyst|browser>*`
folders and the `.pdb` files under `AddIns/` (the fixtures' `.pdb` files stay, the debugger tests read them). The same
exclusions apply to the NuGet cache archive (`nuget-<platform>`). The Linux branch keeps only the matching `linux-x64`
or `linux-arm64` RID tree, so an archive cannot accidentally give an ARM64 runner x64 native dependencies. The job
summaries print the on-disk and archived sizes and the pack time; record the new numbers here once a run has produced
them.

## The build

The build job builds, in this order: the plan's `buildFirst` projects (the host, `src/Main/SharpDevelop`), then every
distinct `project` of an enabled entry with that entry's `buildArgs`.

* **The host goes first.** Its build writes `OpenDevelop.host-assemblies.txt`, which every add-in build uses to trim the
  assemblies the host already ships (`src/SDK/OpenDevelop.Addin.Sdk`). The integration test project does not reference the
  host, so on a clean checkout it would build the add-ins before that manifest exists and every add-in would carry its
  own ~550 MB of copy-local dependencies: the first CI run measured `AddIns` at 13 GB, against 3.4 GB on a developer
  machine. `tests/OpenDevelop.IntegrationTests/TESTING.md` says the same ("build the application first").
* **Fixtures are not built with the integration project** (`-p:BuildIntegrationFixtures=false`): that target builds every
  fixture inside one MSBuild process, where `UnoHotReloadFixture` (`Uno.Sdk/6.6.42`) clashes with the SDK version already
  resolved (MSB4240, so no `InitializeComponent` is generated). A lane that needs a fixture lists the fixture's own
  `.csproj` as an entry `project`, which builds in a process of its own.
* `build-binaries.ps1 -List` prints these commands without running them; use it to check a plan edit.

The job initialises the submodules the build reaches: cps, WPF Toolkit, the standalone WpfDesigner and WinAppVSCE
submodules, and the small debugger, coverage and XAML ones. The build uses the repository's LibreWPF SDK pin (`0.1.0-preview.69` in `global.json`) and the configured package
source mappings. AvalonEdit and AvalonDock are consumed as packages rather than initialized as submodules here.

Measured on the first runs (windows-2025): the integration project build takes about ten minutes and the four unit test
projects about two more; the numbers for the archive (size, pack, upload, download, unpack) come from the next run's job
summaries and belong in this section once known.

## The IDE did not start on the Windows runner

Two defects stopped the IDE during start-up on Windows, one after the other.

* `FileNotFoundException: Could not load file or assembly 'PresentationFramework, Version=11.0.0.0'`. The file was in the
  host folder, but the Windows `deps.json` registered the LibreWPF assemblies only inside the `LibreWPF.Transport` package
  entry. A script added app-local entries until the move to `OpenAvalon.Sdk`, whose packages use the normal NuGet layout;
  `build-binaries.ps1` still fails a Windows build whose host manifest or folder lacks `PresentationFramework.dll`.
* `PlatformNotSupportedException: Portable media requires a registered portable window host; Windows MIL window creation
  is not permitted`, from `Window.Show`. The SDK bootstrap compiled into `OpenDevelop.dll` (`ManagedPortable` renderer
  mode) registers the portable window host only off Windows and leaves Windows on Windows MIL, but
  `PortableTextCompatibility.Initialize` selected the portable media backend unconditionally. The message comes only from
  "no host registered and backend is Portable"; a registered host that fails to activate throws a different
  `InvalidOperationException`. Fixed in `980e1b6a7c` by leaving a non-portable backend alone; run 40444468212
  confirmed it (the IDE starts on both Windows architectures). Remove `allowAllFailures` from a lane once its
  entries are promoted under the rule above.

How the second one was found, for the next host-start problem: search the built host folder's DLL metadata for the API
that changes the state (`SelectMediaBackend`, `ProGpuWpfNativeMediaServices`), decompile the SDK bootstrap actually
compiled into `OpenDevelop.dll` with `ilspycmd`, and compare with the LibreWPF package versions in use rather than with the
`../openavalon` working tree. The removed `diagnose-host.ps1` step (git history) inspected assembly resolution (`COREHOST_TRACE`, trusted platform
assemblies), not media or windowing state.
