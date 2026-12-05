# Build From Source

How to build OpenDevelop from this checkout, and how to reuse the release scripts
(`dist.windows.bat` / `dist.macos.sh`, and `dist.ps1` underneath them) while developing and testing -
not just when cutting a release.

For integration-test prerequisites and the authoritative runner command, see
[tests/OpenDevelop.IntegrationTests/TESTING.md](../../tests/OpenDevelop.IntegrationTests/TESTING.md).

## The scripts at a glance

All the logic lives in PowerShell (`pwsh` 7+); the `.bat` / `.sh` files are thin wrappers that only
locate `pwsh` and translate POSIX-style flags (`--skip-publish` → `-SkipPublish`, `--debug` →
`-Configuration Debug`). Windows PowerShell 5.1 is deliberately not accepted - both wrappers say so.

| Script | What it is for |
|---|---|
| `build/common.psm1` | Shared helpers used by `build.ps1` / `launch.ps1` / `dist.ps1`: `Find-DotNetHost`, `Find-VsMsBuild`, `Invoke-Native` (fail-on-non-zero, tees stdout to a temp log), `Set-DotNetEnv`, `Clear-RepoAddIns`, `Restore-Solution`, `Build-Solution`, `Get-PinnedGitVersionProperties`, `Remove-StaleMsBuildAssets`. |
| `build.ps1` | **The inner loop.** Build ONE project (or a shortcut/fuzzy name) correctly. See below. |
| `launch.ps1` / `launch.sh` | Build the whole solution and run the app; `-NoBuild`, `-BuildOnly`, `-Configuration`, files to open. |
| `dist.ps1` | The publish/packaging pipeline, split into selectable phases. Also the fastest way to refresh a payload after a one-project change. |
| `dist.windows.bat` / `dist.macos.sh` | Release entry points; wrappers around `dist.ps1` that also set up the local toolchain (macOS pins `SDKROOT` when the default `cc` cannot link). Repeated macOS payload runs use `rsync --delete --delete-excluded` to update `OpenDevelop.app` incrementally while removing stale files; AddIn exclusions are derived only from the current host publish, never a prior bundle. |
| `sync-openavalon-feed.ps1` | Download the pinned GitHub Packages closure into `artifacts/openavalon-feed` for local restores. |
| `release.macos.ps1` / `release.macos.sh` | Legacy manual macOS release helper; can publish a GitHub release. The current release workflow is `.github/workflows/release.yml`. |

Ignored on purpose: `debugbuild.bat`, `releasebuild.bat`, `clean.bat`, `buildSetupAndRunTests.bat`
and the repo-root `SharpDevelop.sln` are pre-`.slnx` legacy (hard-coded MSBuild 12.0 / `SharpDevelop.sln`)
and no longer describe this tree. Use the `.slnx` and the scripts above.

## Prerequisites

- **.NET 11 SDK.** `global.json` pins the SDK band (11.0.100) and the `LibreWPF.Sdk` MSBuild SDK version;
  build with the `dotnet` that resolves through it (the scripts call `Find-DotNetHost` for exactly this),
  not with an arbitrary host on `PATH`. .NET 10 alone does not build this tree. On macOS, do not use
  Homebrew's .NET SDK: set `DOTNET_ROOT=/usr/local/share/dotnet` for the system SDK, or to another
  explicitly selected non-Homebrew SDK root. `Find-DotNetHost` otherwise checks Homebrew before
  `/usr/local/share/dotnet`. Invoke that selected root's `dotnet` directly for manual commands.
- **Submodules.** `git submodule update --init --recursive`. `externals/*` (WpfDesigner, cps,
  XamlToCSharpGenerator, ...) are compiled sources; nothing builds without them.
- **Windows: Visual Studio with the MSBuild component.** Projects whose path contains `MicrosoftHost`
  cannot be built by `dotnet build` (below), and `Find-VsMsBuild` locates the right MSBuild via
  `vswhere`.
- **PowerShell 7+** for any `.ps1`; the `.bat`/`.sh` wrappers only need `pwsh` on `PATH` (or in the
  well-known Homebrew/Program Files locations).
- **OpenAvalon package feed.** Run `pwsh ./sync-openavalon-feed.ps1` once with a GitHub credential that has
  `read:packages`: either the `gh` CLI (`gh auth login`, then
  `gh auth refresh -h github.com -s read:packages`) or a token in `OD_GITHUB_TOKEN` (or `GITHUB_TOKEN`)
  for contributors who do not have `gh`; `gh` is tried first, and the token is used when GitHub rejects the
  `gh` credential for packages. The script accepts no token argument on purpose - a credential
  on the command line is readable by every process. `build.ps1` and `dist.ps1` do this automatically;
  **`launch.ps1` / `launch.sh` and Visual Studio do not**, and a restore that runs before the first
  synchronization fails with `401 (Unauthorized)` from `nuget.pkg.github.com/lextudio` (see
  "Troubleshooting a 401" below). It downloads the
  required GitHub Packages closure into `artifacts/openavalon-feed` without writing a token to disk. The
  closure includes LibreWPF, LibreWinForms, ProGPU, AvalonEdit/AvalonDock, DevFlow, LibGhostty.Net,
  SharpDbg, and the other pinned lextudio packages listed in the script. Local builds use this feed;
  do not configure GitHub Packages credentials in `NuGet.config` or `NuGetPackageSourceCredentials_*`.
  CI restores directly from GitHub Packages with its own token. OpenAvalon publishes unique versions
  per run, so update all pins and sync to take a newer publish. For a same-version republish of another
  dependency, use `pwsh ./sync-openavalon-feed.ps1 -Force`; synchronization clears the corresponding
  extracted copies in `artifacts/nuget-packages`.
- **macOS:** `rsync` (the bundle script requires it), plus a working C toolchain. `LibreWPF.Sdk`
  compiles a native Win32-compat shim with `cc -dynamiclib`; `dist.macos.sh` probes for a linkable
  macOS SDK and pins `SDKROOT` if the default one is too old for the linker.

## First checkout

```bash
git clone --recurse-submodules https://github.com/lextudio/OpenDevelop.git
cd OpenDevelop
# For an existing clone instead: git submodule update --init --recursive
gh auth login
gh auth refresh -h github.com -s read:packages
pwsh ./sync-openavalon-feed.ps1
pwsh ./launch.ps1 -BuildOnly
```

Without `gh`, provide a token with `read:packages` through `OD_GITHUB_TOKEN` before the sync.
The token is for synchronization only. For macOS, set `DOTNET_ROOT` as described above before
running the build, and avoid inherited `DOTNET_HOST_PATH` and `MSBuildSDKsPath` from another SDK.
For normal builds, omit `-BuildOnly` to launch the IDE after the build.

## Troubleshooting a 401 from `nuget.pkg.github.com/lextudio`

A restore that fails this way is almost always one of two things:

1. **`artifacts/openavalon-feed` does not exist yet** (a fresh clone, or something ran `dotnet restore` or
   Visual Studio before any build script). Run `pwsh ./sync-openavalon-feed.ps1` once with a credential. The
   folder is git-ignored, so it never arrives with the clone.
2. **The credential lacks the `read:packages` scope** (a default `gh auth login` does not grant it; a
   personal access token needs it explicitly). With `gh`, run
   `gh auth refresh -h github.com -s read:packages`; with a token, create one with that scope and set
   `OD_GITHUB_TOKEN`.

`NuGet.config` also maps these packages to GitHub Packages for CI. Local restore must use the
synchronized feed, not a token in NuGet configuration. Check the sync output and the requested package
and version when restore cannot find a package; other public sources may still be needed.

## Why not a bare `dotnet build` - the three traps

`build.ps1` is not a convenience wrapper; a naive `dotnet build <csproj>` silently produces a
**broken** assembly in this repo in three distinct ways (each has cost a debugging session):

1. **GitVersion drift → version mismatch.** Every project links `src/Main/GlobalAssemblyInfo.cs`,
   which the GitVersion MSBuild task regenerates on *every* invocation and can compute a different
   revision between two runs minutes apart. The rebuilt assembly then references a host version that
   no longer exists on disk, so the AddIn silently fails to load and every one of its classes is
   reported as *"Cannot find class …"*. `build.ps1` pins `-p:GitVersion_*` to the values already in
   `GlobalAssemblyInfo.cs` (`-NoPinVersion` opts out).
2. **Architecture stamping.** Without `-p:ProGpuWpfUseCurrentRuntimeIdentifier=false`,
   `LibreWPF.Sdk` falls back to the **build machine's** RID and emits an architecture-stamped
   assembly. It loads on the machine that built it, then throws *"The assembly architecture is not
   compatible with the current process architecture"* elsewhere - including in the x64 OpenDevelop
   process on an ARM64 machine, where it takes the app down at startup. `build.ps1` passes this by
   default; `-NativeRid` opts out.
3. **Projects `dotnet build` cannot build at all.** Anything under a `MicrosoftHost` folder is
   routed to Visual Studio's MSBuild: WinUI 3's `UseWinUI` pulls in `MrtCore.PriGen.targets`, whose
   tasks ship only with Visual Studio (`MSB4062` otherwise), and an unpackaged WinUI 3 app must be
   built RID-specific (one build per architecture). `build.ps1` detects this and builds both
   `win-x64` and `win-arm64` for the WinUI child, RID-less for the WinForms host - the same thing
   `dist.ps1`'s `designer-hosts` phase does.

## Inner loop: `build.ps1`

```bash
pwsh ./build.ps1 shell                       # the IDE host (src/Main/SharpDevelop)
pwsh ./build.ps1 base -Then shell            # a shared assembly, then the host, one pinned pass
pwsh ./build.ps1 unodesignhost -Kill         # one AddIn, killing file locks first
pwsh ./build.ps1 winui -List                 # what does this fuzzy name match? (builds nothing)
pwsh ./build.ps1 sln                         # the whole OpenDevelop.Mvp.slnx
pwsh ./build.ps1 shell -Configuration Release
```

Shortcuts: `shell`/`host`, `base`, `core`, `sln`/`all`. Anything else is resolved as a path or a
fuzzy match over every `*.csproj` under `src/`, preferring a project whose name *ends with* what you
typed (so `unodesignhost` picks the project, not its `.Remote`/`.Tests` siblings).

Rules that bite when you ignore them:

- **Shared assemblies are copied into every AddIn folder that references them.** Rebuilding
  `Main/Base`, `Main/Core`, `Main/Designer` or `ICSharpCode.SharpDevelop.Widgets` refreshes only the
  shared copy, so the app can still load a stale per-AddIn copy. `build.ps1` prints a warning; the
  reliable fix is a full `pwsh ./build.ps1 sln`.
- **A shared widget is not an AddIn.** `DesignerCanvas` and friends reach the distribution through
  the **host publish**, not through `AddIns/`, so `pwsh ./build.ps1 <addin>` cannot refresh them (the app
  then dies at document-open with a signature-level `MissingMethodException`). Use
  `pwsh ./dist.ps1 -From host`.
- **Build the *UnoDesignHost* project to change the WinUI designer client.**
  `UnoDesignSurfaceControl.cs` / `UnoDesignRuntimeHost.cs` live in `WinUIXamlDesigner.UnoDesignHost`,
  whose `OutputPath` is the deployed AddIn folder; the dependency edge runs
  `UnoDesignHost -> AddIn` (the opposite of the folder layout), so building the AddIn project alone
  leaves an old client DLL in place. Build `unodesignhost`.
- **A WPF designer change touches several assemblies.** `WpfSurfaceHostService.cs` is source-linked
  into two hosts (`WpfDesign.SurfaceHost` and `MicrosoftWpfDesign.SurfaceHost`), there is a third
  hand-maintained RPC wrapper (`MultiDocumentWpfSurfaceHostService.cs`), and the client AddIn is a
  plugin not referenced by the shell. See the matching sections of
  [wpf-designer.md](wpf-designer.md).
- **Kill before rebuilding deployed DLLs.** Out-of-process designer hosts outlive the IDE by design
  (`SharedDesignerHostPool`); a live process makes the copy step fail with `MSB3021`/`MSB3027`
  *after* a successful compile. `-Kill` stops `OpenDevelop`, `OpenDevelopARM64`, `dotnet` and
  `MSBuild` first.

`-ForDistribution` is required when the output will be dropped into a payload: it adds
`OpenDevelopDistributionBuild` / `OpenDevelopDistributionRidFamily` /
`ProGpuWpfCopyPackageRuntimeAssets`, without which the Addin SDK leaves other platforms' native
assets (`runtimes/linux-*/native/libglfw.so.3`, …) in `AddIns/` and the payload validator rejects the
result with *"Distribution payload contains build-only or foreign assets"*.

## Build and run the app: `launch.ps1` / `launch.sh`

```bash
pwsh ./launch.ps1                       # restore, build the solution, then run
pwsh ./launch.ps1 -NoBuild              # just (re)run the last build output
pwsh ./launch.ps1 -BuildOnly            # build, do not launch (what the integration tests expect)
pwsh ./launch.ps1 -Configuration Release
pwsh ./launch.ps1 SomeFile.xaml         # files to open on launch
./launch.sh --build-only           # macOS wrapper for the same thing
DEVFLOW_DISABLE=1 ./launch.sh      # run without the DevFlow agent
```

In order, it: clears the repo-root `AddIns/` (so stale output from earlier revisions cannot be
loaded), restores the solution, builds the **host project first** (so the AddIn baseline manifest
exists before any AddIn's post-build trim runs), builds the solution, removes stale MSBuild
`.targets`/`.props` copies that would confuse in-process evaluation, re-applies the restore-selected
LibreWPF transport runtime, sets the MSBuild environment variables the app's in-process MSBuild
hosting needs, and finally `dotnet run --no-build`s the host.

Two things it deliberately does **not** do:

- It does not build the **Microsoft designer hosts** (`FormsDesigner/MicrosoftHost`,
  `WinUIXamlDesigner.MicrosoftHost`). Those need Visual Studio's MSBuild and come from
  `pwsh ./dist.ps1 -Phase designer-hosts` (Windows) or `pwsh ./build.ps1 <MicrosoftHost project>`. Tests that
  assert the Microsoft backends require them.
- It does not produce a distribution. `launch.ps1` output is a **development** tree, correct for the
  machine/architecture that built it. Packaging is `dist.ps1` (next).

To open the running app under the test agent's conditions, set `OD_TEST_MODE=1` (the window shows
without stealing focus) - see [devflow.md](devflow.md) and
[integration-testing.md](integration-testing.md).

## Using `dist.ps1` as a development tool

`dist.ps1` is the release pipeline, but it is also the fastest way to rebuild and re-verify a
payload. It runs as ordered phases:

```
restore -> host -> addins -> designer-hosts (Windows only) -> payload -> smoke -> archive
```

```bash
pwsh ./dist.ps1 -ListPhases                 # phases for this platform, plus worked examples
pwsh ./dist.ps1 -Configuration Debug        # package a Debug build for local testing
pwsh ./dist.ps1 -Phase payload              # re-assemble OpenDevelop-win from what is already built
pwsh ./dist.ps1 -Phase payload,smoke        # ...and verify it actually starts
pwsh ./dist.ps1 -From payload               # payload, smoke and archive
pwsh ./dist.ps1 -Phase addins,payload       # rebuild all AddIns, then re-assemble
pwsh ./dist.ps1 -Phase host                 # just the host publish
./dist.windows.bat --phase payload     # the .bat wrapper forwards flags too
./dist.windows.bat --from payload      # payload, smoke, then the .7z
./dist.windows.bat --debug             # Debug configuration
./dist.windows.bat -AddInMaxCpuCount 4 # native PowerShell parameter; increase only after validation
./dist.macos.sh --skip-publish         # macOS equivalent
```

- `-Phase` and `-From` are mutually exclusive; `-Phase` always executes in canonical order regardless
  of the order you list names in.
- `-SkipPublish` is kept as a synonym for `-From payload` ("reuse existing build output, just
  package it").
- `-Kill` stops anything holding the payload open first (a smoke run can leave a
  `dotnet exec OpenDevelop.dll` behind; designer hosts outlive the IDE), otherwise the next payload
  phase fails with an access-denied that now explains itself.
- Phases that consume earlier artifacts fail with an actionable message
  (*"Run 'pwsh ./dist.ps1 -Phase host' first"*) instead of assembling around a missing host.
- **The payload must carry nothing the app writes at run time.** The app's first launch writes
  `SdkResolvers/Microsoft.Build.NuGetSdkResolver/Microsoft.Build.NuGetSdkResolver.xml` into its own
  directory, naming that machine's SDK by absolute path, so it is only correct where it was written.
  Copying is not the only way it gets in: the `smoke` phase launches the *packaged* app, which
  writes a fresh one just before the archive is created. So every archive phase strips that one
  resolver first (`RemoveRuntimeWrittenSdkResolverManifest`) - before the `.7z`, the `.tar.xz` and
  the `.dmg`, after smoke - and each archive is then checked for it. The copy steps exclude it as well, and
  the packaged `OpenDevelop.Addin.SdkResolver` is a product file that is still shipped. v5.6.3
  shipped the CI runner's `C:\Program Files\dotnet\sdk\10.0.401` manifest and every SDK-style
  project load elsewhere failed with *"Could not load SDK Resolver. A manifest file exists, but the
  path to the SDK Resolver DLL file could not be found"* (issue #21); the macOS `.dmg` of the same
  release carried this machine's `10.0.302` path for the same reason.
- Every completed phase prints its elapsed time. Use a full run's per-phase timings to choose
  further optimizations rather than comparing only noisy end-to-end durations.

**The patch workflow** - roughly a minute instead of a full ~15-minute `dist.windows.bat`:

```bash
pwsh ./build.ps1 unodesignhost -ForDistribution -Configuration Release
pwsh ./dist.ps1 -Phase payload,smoke -Kill
```

Never hand-copy a DLL into `OpenDevelop-win/` instead: that skips the payload's by-name dedup and
its out-of-process-host exemptions, and has repeatedly produced a payload that looks patched but
crashes. The `payload` phase compiles nothing but the launchers and applies those rules every time.
On Windows it mirrors the unchanged host publish and `data` with `robocopy /MIR`; AddIns are updated
from the current filtered closure without recopying unchanged files, while stale files are removed.
The x64/ARM64 launchers are reused when their project and shared build inputs are unchanged, otherwise
they are rebuilt. Removed files therefore cannot survive an incremental run.

The Windows payload is architecture-neutral (`OpenDevelop.dll` is started as
`dotnet exec OpenDevelop.dll`) except for the one thing that must be architecture-specific: the
launcher the user double-clicks. `Build-Launchers` publishes `src/Main/OpenDevelop.Launcher` once per
Windows RID, producing `OpenDevelop.exe` (win-x64) and `OpenDevelopARM64.exe` (win-arm64) plus the
shared `OpenDevelop.Bootstrap.*` companion files. macOS packages `OpenDevelop.app` and then the DMG.

## Trying and shipping a LibreWPF change

The sibling `../openavalon` checkout owns LibreWPF source. OpenDevelop normally consumes the pinned
GitHub Packages closure from `artifacts/openavalon-feed`; do not rebuild that closure locally with
`rebuild-all.sh`, `repack-librewpf.*`, or `openavalon/dist.local.sh`.

To try a change, use the supported helper in `../openavalon`; it builds only the named assembly:

```bash
../openavalon/dev-overlay.sh <OpenDevelop-bin-dir> <Assembly>  # overwritten by the next build
../openavalon/dev-patch-feed.sh <Assembly>                    # patch the synchronized package
../openavalon/dev-patch-feed.sh --restore                     # restore original packages
```

To ship the change, publish the closure from `openavalon`, update `LibreWPF.Sdk` in `global.json`,
`ProGpuWpfLibreWinFormsPackageVersion` and `ProGpuPackageVersion` in `Directory.Build.props`, and
`ProGPU.System.Drawing.Common` in `Directory.Packages.props` to the same published version, then
run `pwsh ./sync-openavalon-feed.ps1`. The sibling repository's `AGENTS.md` owns publishing details.

## Release (brief)

- **Windows:** `dist.windows.bat` (Release) → `OpenDevelop-win.7z`, built from the phase pipeline
  above. `dist.ps1` validates the payload (addin manifests present, per-RID designer hosts present,
  no PDBs/`ref/`/foreign platform runtimes/link-time `.lib` inputs) before archiving, then lists the
  archive and repeats those checks on its entries.
  - Out-of-process designer hosts are separate applications, so each one used to carry a private
    copy of the whole shared dependency closure (1535 MB of the v5.7.0 payload). The payload phase
    now copies the byte-identical ones into `shared/managed/<library>/<version>/<asset>` once and
    deletes the per-host copies; `DesignerHostLaunchSpec` passes `--additionalprobingpath` with that
    directory to every child, and hostpolicy falls back to it for a deps asset missing from the app
    base. The payload root keeps its own flat closure: it is started by the user's command line
    (`dotnet OpenDevelop.dll`), which cannot know an absolute probing path. 7-Zip has no hardlink
    entry, which is why Windows needs this and Linux does not - `tar` records the Linux duplicates
    as name-only hardlink entries instead.
- **Linux:** `dist.linux.sh` (Release) → `OpenDevelop-linux-<rid>.tar.xz`. The duplicate files the
  payload carries are hardlinked first, so tar stores each repeat as a name-only entry, and xz
  compresses the rest. Both formats exist because the same dependency closure sits in the
  application root and in every out-of-process child host; a ZIP stored 63-64% of each payload more
  than once.
- **macOS:** the release workflow builds and checks the DMG. The Addin SDK ships inside the bundle
  rather than on NuGet.org - see [addin-sdk.md](addin-sdk.md). The older `release.macos.*` helper can
  publish directly and is not the current release workflow.

## Building before running the integration suite

Follow [the integration test guide](../../tests/OpenDevelop.IntegrationTests/TESTING.md) for the
required build, fixtures and xUnit v3 runner. Do not use `dotnet test` for this suite, run the full
suite only when needed, and do not build alongside a running integration suite. The separate
[integration-testing technote](integration-testing.md) describes its architecture and DevFlow probes.

## Troubleshooting

| Symptom | Cause / fix |
|---|---|
| `MSB3021` / `MSB3027` "file in use" while building an AddIn under `AddIns/` | A live OpenDevelop or an out-of-process designer host holds the deployed DLL. `-Kill`, or stop `OpenDevelop`/`dotnet`/`MSBuild`. |
| AddIn loads but *"Cannot find class …"* everywhere | GitVersion drift - a partial rebuild produced a version that no longer matches the host. Rebuild the whole solution (`pwsh ./build.ps1 sln`). |
| *"The assembly architecture is not compatible …"* | A build stamped the machine's RID. Rebuild with `-p:ProGpuWpfUseCurrentRuntimeIdentifier=false` (the scripts' default). |
| `MSB4236` "The SDK 'LibreWPF.Sdk' specified could not be found" | Known transient; retry once before investigating. |
| `MSB3202` project file not found | You used the stale root `SharpDevelop.sln`; use `OpenDevelop.Mvp.slnx` / the `.slnx`. |
| `MSB4062` `Microsoft.Build.Packaging.Pri.Tasks.dll` | You ran `dotnet build` on a `MicrosoftHost` project; use VS MSBuild (`build.ps1`/`dist.ps1` do this). |
| Payload validator: *"contains build-only or foreign assets"* | The AddIn was rebuilt without `-ForDistribution` (or the `runtimes/` tree was hand-edited). Rebuild with `-ForDistribution`, then `pwsh ./dist.ps1 -Phase payload`. |
| A pinned lextudio package is missing from restore | Synchronize `artifacts/openavalon-feed` with `pwsh ./sync-openavalon-feed.ps1`; verify the pinned version and package access. |
| Full parallel build races (`MC1000` on `ICSharpCode.Core.Presentation.dll`, `CS0006` on `ICSharpCode.Data.Core.dll`) | Build those two projects first, or build with `-m:1` (the scripts do). |
| 12-byte corrupt `.g.resources` crashing at boot | Clear `src/Main/ICSharpCode.Core.Presentation/{obj,bin}` and rebuild (what `dist.ps1`'s host phase does). |

## Related

- [Integration test guide](../../tests/OpenDevelop.IntegrationTests/TESTING.md) - authoritative build and runner instructions.
- [integration-testing.md](integration-testing.md) - the suite architecture and fixture model.
- [addin-sdk.md](addin-sdk.md) - AddIn deployment/trimming rules, the AnyCPU rule, and release
  packaging of the SDK.
- [devflow.md](devflow.md) - the DevFlow agent the tests drive.
- [wpf-designer.md](wpf-designer.md) / [winui-designer.md](winui-designer.md) /
  [designer-common.md](designer-common.md) - what to rebuild for each design host.
- `CLAUDE.md` - the short-form agent notes (overlaps this document; this one is the reference).
