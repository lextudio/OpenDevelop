# OpenDevelop Addin SDK

## Status

The first usable SDK slice is implemented under `src/SDK/OpenDevelop.Addin.Sdk/` and packs as
`OpenDevelop.Addin.Sdk` `0.1.0-preview.1`. It is intentionally a *composable* MSBuild SDK: it adds
OpenDevelop deployment behavior to the project's chosen compile SDK instead of assuming that every
addin uses `Microsoft.NET.Sdk`. A WPF addin will ultimately use:

```xml
<Project Sdk="OpenAvalon.Sdk;OpenDevelop.Addin.Sdk/0.1.0-preview.1">
  <PropertyGroup>
    <OpenDevelopAddin>true</OpenDevelopAddin>
    <OpenDevelopAddinKind>InProcess</OpenDevelopAddinKind>
  </PropertyGroup>
</Project>
```

Until the package is published to the repository feed, `Directory.Build.targets` is a compatibility
shim: it discovers legacy addins from an `OutputPath` under `AddIns/` and imports the exact same SDK
targets. This avoids maintaining a second implementation during migration.

## Problem

The repo-root `AddIns/<Category>/<Name>/` deployment tree carries **~3.4 GB of managed
DLLs**, of which only **~300 MB is unique content** (823 distinct assemblies). Measured
waste: **89%** — thousands of byte-identical copies of Roslyn (×32), the WPF framework
assemblies (×33), MSBuild, Xceed.Wpf.Toolkit, etc.

Two distinct consumers share this tree, with conflicting needs:

| Consumer | Loads via | Needs local copies of |
|---|---|---|
| In-process addins | AddInTree → default AssemblyLoadContext | Nothing the base app provides (app-base resolution covers it) |
| Out-of-process hosts (`*/Host/` folders: FormsDesigner.Host, WpfDesign SurfaceHost, UnoHost) | Own process + own `deps.json` | Their full dependency closure (but NOT shared-framework assemblies, which the local `dotnet` install provides) |

A post-build hardlink dedup could hide the waste, but it treats the symptom: files are
written (multi-GB IO per full build) and then linked away. The right fix is to not emit
them at all.

## Existing infrastructure (do not duplicate)

`OpenDevelop.Addin.Sdk` owns `RemoveHostProvidedFilesFromAddInCopyLocal`. For every in-process
addin, it reads `OpenDevelop.host-assemblies.txt` from the host output and removes matching
`ReferenceCopyLocalPaths`, `None`, and `Content` items **before** MSBuild copies them. This is
normal development-build behavior, not just distribution cleanup: addin output follows the same
ownership model as runtime loading, with shared dependencies beside OpenDevelop.

`dist.ps1` supplies `OpenDevelopHostPublishManifest` for a package, which takes precedence over
the local host manifest. Semantics are **filename+extension match, version-blind, fail-open**
(manifest absent ⇒ no trim). `OpenDevelopHostPublishDir` remains a compatibility fallback for
callers that have only a directory, but normal builds never recursively scan the host directory.
`OpenDevelopAlwaysCopy` is the explicit escape hatch for a genuinely private colliding asset.

## Design

### Consumption model

* **New projects:** compose `OpenDevelop.Addin.Sdk` with `OpenAvalon.Sdk`,
  `Microsoft.NET.Sdk`, or another compile SDK. The Addin SDK owns deployment only.
* **Legacy projects:** the repository compatibility shim opts them in based on their existing
  `AddIns/` output path. Each project can then migrate without changing behavior.
* **Out-of-process programs:** set `OpenDevelopAddinKind=OutOfProcessHost`. They are never subjected
  to in-process host trimming because they have their own runtime/deps graph.
* **Supporting libraries deployed into an AddIn directory:** use
  `OpenDevelopAddinKind=InProcessDependency`. They are trimmed like the AddIn but are not required
  to own or deploy a `.addin` manifest.

The SDK also discovers and deploys `*.addin` beside the project, removing the repeated
`CopyAddInManifest` target from individual projects. An explicit `OpenDevelopAddinManifest` item is
supported for nonstandard layouts.

### F5 / debugger loop for in-process addins

An in-process addin is normally a class library, so it has no executable start target of its own.
The SDK now makes it startable without a project-system special case. For a project with
`OpenDevelopAddin=true` and `OpenDevelopAddinKind=InProcess`, it supplies the ordinary project
start properties when the project has not already set them:

| Property | SDK value | Purpose |
|---|---|---|
| `StartAction` | `Program` | Makes an addin library startable from Run/Debug. |
| `StartProgram` | `$(OpenDevelopDebugHost)` | Starts a second OpenDevelop instance. The default resolves to `OpenDevelop` in `$(OpenDevelopHostBin)`. |
| `StartWorkingDirectory` | `$(OpenDevelopHostBin)` | Gives the child its normal host probing context. |
| `StartArguments` | `-addindir:<addin output> -configdir:<project>/.od-experimental-instance -devflow:off` | Loads the just-built addin, isolates the experimental profile, and avoids competing with the parent IDE's DevFlow port. |

Consequently, opening an addin project and pressing F5 starts an isolated OpenDevelop child that
loads the build output directly. Starting under the debugger also supports pending breakpoints in
the addin: the debugger binds them when the child loads the addin assembly. This works for an
addin living outside the OpenDevelop checkout as long as it supplies `OpenDevelopHostBin` (or the
consuming repository's `Directory.Build.targets` supplies the equivalent host location).

Every value is conditionally assigned. An addin may override `OpenDevelopDebugHost`,
`OpenDevelopDebugConfigDir`, `StartProgram`, `StartArguments`, or `StartWorkingDirectory`; the SDK
does not overwrite an explicit project choice. This loop intentionally applies only to
`InProcess` addins: an `OutOfProcessHost` already has its own executable and launch contract.

For an integration suite that must drive the child, set `OpenDevelopDebugDevFlowPort` (the Stride
suite supplies it through `OPENDEVELOP_ADDIN_TEST_DEVFLOW_PORT`). The SDK then emits
`-devflow:<port>` instead of `-devflow:off`; the child instance uses that dedicated endpoint while
the parent keeps its own port. This is an explicit test opt-in—ordinary F5 remains isolated and
does not expose DevFlow.

The real Stride addin exercises this path in
`StrideGameStudioIntegrationTests.StrideAddInProject_IsStartable_AndDebuggingBreaksInsideTheAddIn`.
The test opens the addin project, checks the evaluated start properties, sets a breakpoint in its
autostart command before launching, and verifies that a debug session stops in the addin source.
It needs only the Stride checkout and an installed OpenDevelop selected by `OPENDEVELOP_APP_PATH`:
the addin is deliberately **not** copied into the installed application's `AddIns` tree. The SDK
passes the addin output to the debug child through `-addindir:`.

### Baseline manifest

The host build writes `$(TargetDir)OpenDevelop.host-assemblies.txt` — newline-separated filenames
of every assembly in the app output. `TargetDir` is used deliberately: composing
`MSBuildProjectDirectory` with `OutDir` breaks when `OutDir` is already absolute. Addins require the
manifest as the readiness marker and use the corresponding host directory as the source of truth.
If it does not exist yet, trimming fails open; the repository build entry point builds the host
before the addin graph so ordinary full builds do not take that path.

### Trim rules (per addin project)

Delete from the project's `$(OutputPath)` top level any `.dll` whose filename appears in
the baseline manifest, unless:

1. **Host-process exemption** — the output folder is a standalone-host deployment
   (`…/Host/`). Hosts must stay self-contained; instead the SDK *later* trims only
   shared-framework assemblies from them (Phase 2, see below).
2. **Explicit allow-list** — `<OpenDevelopAlwaysCopy Include="SomeAssembly.dll"/>` opts a
   specific assembly back in (version-conflict escape hatch).
3. **Opt-out** — `-p:OpenDevelopTrimHostAssemblies=false` disables the SDK directly;
   the legacy `OpenDevelopTrimAddinCopyLocal` property is mapped by the repository shim.

Matching is filename+extension, version-blind — same as the dist target. Risk: an addin
needing a DIFFERENT version of a base-provided assembly silently loses it. Mitigation:
the escape list in (2); plus the integration suite exercises real load paths for every
major addin, and a mismatch surfaces immediately at AddInTree load.

The SDK reads the manifest itself; it does not enumerate the host directory for each addin.
That keeps the trim candidate set exact (a host build by-product absent from the final manifest
cannot cause an addin-private DLL with the same name to be deleted) and avoids repeating a full
host-closure scan across the distribution addin graph. Distribution asset pruning likewise removes
whole `ref/` and foreign-RID runtime directories with `RemoveDir`, rather than issuing one delete
operation per contained file.

### Why retain a post-Build delete after filtering CopyLocal?

Filtering item lists (RAR output / `GetCopyToOutputDirectoryItems`) avoids writing the shared
closure whenever the host manifest is ready. Addins do not all depend on the exe project, though,
so a freshly-created or partially-built host may not have produced that marker yet. In that case
the filter fails open, and the delete-pass after each addin's `Build` is the order-independent
cleanup for stale files (fails
open when the manifest is absent), covers transitive content flow (`GetCopyToOutputDirectoryItems`
propagation — the reason `ICSharpCode.WpfDesign.AddIn.dll` once appeared in six unrelated
folders) with zero extra targets, and costs nothing measurable next to the multi-GB copy
itself.

### Assembly conflicts

The default load context makes a private copy with the same simple assembly name as a host assembly
misleading: the host copy normally wins regardless of what sits in the addin folder. Therefore a
future SDK task must compare assembly identity and file hashes and fail with a useful diagnostic on
a mismatch. `OpenDevelopAlwaysCopy` is retained only as a temporary compatibility escape hatch; a
real side-by-side dependency requires an isolated `AssemblyLoadContext`, not merely another DLL.

### Host processes (out-of-process)

`…/Host/` folders remain exempt from parent-host assembly trimming. Distribution builds do,
however, remove compiler XML documentation, `ref/` assemblies, and runtime-native trees for other
operating systems. Portable LibreWPF implementations are restored from `lib/net10.0` before a WPF
child is deployed; reference-pack DLLs are not executable substitutes, and a child process cannot
resolve them from the parent application's base directory. Cross-host assembly dedup stays out of
scope until version unification and a shared probing path are proven.

### Distribution staging and parallel builds

Legacy addins use their deployment directory as `OutputPath`, so independent projects otherwise
write into the same `AddIns/` tree and cannot safely be built in parallel. During a distribution,
`dist.ps1` redirects ordinary in-process addins to one isolated staging directory per project,
then deploys each pruned closure back to its declared destination. Staging retains `ref/` assemblies
until the whole build graph completes, because they are still inputs to dependent projects; the
deployment copy explicitly excludes them. The default distribution setting is `-m:2`; use
`-AddInMaxCpuCount <n>` only for separately validated concurrency experiments, and
`-UseAddInStaging:$false` only as a diagnostic escape hatch.

### Startup hooks: three constraints, each of which aborts startup

An addin that must run code at startup (e.g. registering a XAML dialect) declares a `Class` codon.
Violating any one of these kills the app before a window appears:

1. **Instantiable.** `AddIn.CreateObject` needs a public parameterless constructor on a
   non-abstract type; a `static class` is abstract → `MissingMethodException`.
2. **An `ICommand`.** `/SharpDevelop/Workbench/AutostartAfterWorkbenchInitialized` casts every item to
   `System.Windows.Input.ICommand` → derive from `AbstractCommand`, or get `InvalidCastException`.
   Note the `Workbench/` segment (`CallHelper.cs`): a mistyped path such as
   `/SharpDevelop/AutostartAfterWorkbenchInitialized` is never built and fails **silently** - the
   codon simply never runs. The MAUI addin shipped that way, so its dialect was never registered
   and the WPF designer attached to MAUI pages as well.
3. **Late enough.** Addins reference host assemblies with `Private="false"`, so
   `ICSharpCode.SharpDevelop` only resolves once the workbench is up. Using the earlier
   `/SharpDevelop/Autostart` path JITs the call during `CoreStartup.RunInitialization` →
   `FileNotFoundException: ICSharpCode.SharpDevelop`.

```csharp
public sealed class RegisterMyDialect : AbstractCommand
{
    // CallHelper.RunWorkbenchInitializedCommands builds each codon and calls Execute -> Run().
    public override void Run() { MyDialect.Register(); }
}
```

### Building an out-of-tree addin against this tree

- Pin `OpenAvalon.Sdk` in the addin repo's **own** `global.json` (no `"sdk"` section): MSBuild reads
  `global.json` only from the build's entry point, so this repo's is never consulted (MSB4236).
- Add a `NuGet.config` with the local `OpenAvalon.*` feed and `packageSourceMapping` (nuget.org
  listed too); this repo's relative feed path does not apply from elsewhere.
- Pass `-p:OpenDevelopRoot=…/` explicitly, normalise it with `EnsureTrailingSlash`, and use forward
  slashes inside `Exists()` - MSBuild normalises separators in `ProjectReference` but not there, so a
  backslash fails silently on macOS/Linux (surfacing as MSB9008).
- Pin `StreamJsonRpc` to `Directory.Packages.props`' version so `[JsonRpcMethod]` type identity matches.
- A spawned child host is its own application: keep `Designer.Remote`/`Designer.Server` at
  `Private=true` there, unlike the in-process addin.

### Extensibility add-ins and references into the installed IDE (2026-12-07)

An out-of-tree add-in written against `OpenDevelop.Extensibility` builds through the SDK like the IDE's own:

```xml
<Project Sdk="OpenAvalon.Sdk;OpenDevelop.Addin.Sdk">
  <PropertyGroup>
    <OpenDevelopUseExtensibility>true</OpenDevelopUseExtensibility>
  </PropertyGroup>
  <ItemGroup>
    <!-- An assembly at the application root, by name. -->
    <OpenDevelopHostReference Include="ICSharpCode.Designer.Remote" />
    <!-- Another add-in's assembly, as AddInIdentity/Assembly.dll. -->
    <OpenDevelopAddInReference Include="ICSharpCode.UnitTesting/UnitTesting.dll" />
  </ItemGroup>
</Project>
```

- `OpenDevelopUseExtensibility` references the host's `OpenDevelop.Extensibility.dll` and imports the manifest
  generator the IDE ships in `ExtensibilityBuild/` (SharpDevelop.csproj deploys and publishes it). After the build,
  `$(AssemblyName).addin` is generated in the output, so the project needs no hand-written manifest. `PackOdAddin` stamps
  `OpenDevelopAddinReleaseVersion` into the generated Identity, and accepts the `OpenDevelop.Extensibility` dependency
  range as the host range. A project that still has a hand-written manifest gets the warning `OD0001`, like code that uses
  the AddIn-tree types: the compiler cannot give it for names in an XML file.
- Both reference kinds are `Private=false`: the IDE loads them, the package does not carry them. An add-in reference is
  found under `OpenDevelopHostAddInsDir` (the host's `AddIns/`, or the repository's in a source checkout) beside the
  manifest whose Identity is that name, so a same-named copy in another add-in's folder is not taken. It also becomes an
  `OpenDevelopAddInImports` entry, so the generated manifest imports that add-in's copy and makes it a preloaded
  dependency.
- `tests/OpenDevelop.AddinSdk.Tests/OpenDevelop.AddinSdk.References.Tests.proj` covers the resolution against a fake host.

### Translations of an add-in (2026-12-28)

The texts of an extension are in `.vsextension/string-resources.json`, and those of a language in a folder beside it
(`.vsextension/de/string-resources.json`). Instead of keeping the languages by hand, an add-in can have a translation project, which the
IDE opens in the Translator, and take the languages from its build:

```xml
<!-- translations/MyAddIn.transproj -->
<Project Sdk="LeXtudio.Translation.Sdk">
  <PropertyGroup>
    <Languages>de;fr;ja</Languages>
    <Termbase>MyAddIn.tbx</Termbase>
    <XliffFolder>xliff</XliffFolder>
    <TranslationRoot>..</TranslationRoot>
  </PropertyGroup>
  <ItemGroup>
    <!-- Optional: takes over the terms of OpenDevelop itself. The own Termbase has only words that are not in it. -->
    <PackageReference Include="OpenDevelop.Translations" Version="6.0.0" />
    <TranslationSource Include="../src/**/.vsextension/string-resources.json" Exclude="../src/**/bin/**;../src/**/obj/**" />
  </ItemGroup>
</Project>

<!-- src/MyAddIn.csproj -->
<OpenDevelopTranslationProject>../translations/MyAddIn.transproj</OpenDevelopTranslationProject>
```

- Nothing has to be installed: the IDE ships `LeXtudio.Translation.Sdk` with its Translator, and `OpenDevelop.Addin.SdkResolver`
  finds it, also in a build from the command line that has the IDE's `SdkResolvers` folder in
  `MSBUILDADDITIONALSDKRESOLVERSFOLDER`.
- The build of the add-in restores and builds the translation project, and copies the files it wrote. Culture folders in the sources
  are not used then. A project without any translation for the add-in gives a warning.
- `OpenDevelopTranslationRoot` is needed only when `TranslationRoot` is not the folder above the translation project's.
- `OpenDevelop.Translations` has the version of the release. `release.yml` packs it and pushes it to GitHub Packages once the draft is
  there (from 6.1 on; 6.0.0 was packed by hand); a new run of the same tag replaces it. The signed package for nuget.org is made from it by hand.
- `tests/OpenDevelop.AddinSdk.Tests/Translations` covers it. `doc/technotes/translations.md` describes the files.

### Out-of-process design hosts and the designer protocol (2026-12-07)

A design host that runs as its own process (`dotnet exec`) talks to the IDE through `ICSharpCode.Designer.Remote` and
`ICSharpCode.Designer.Server`. Its wire protocol must be the IDE's own, and a host may run on an older CLR major than
the IDE (the Microsoft WinUI child runs on the designed app's major). So the IDE carries the protocol, built from its
own commit, for every supported child TFM in `DesignerProtocol/<tfm>/` (today `net10.0` and `net11.0`;
`SharpDevelop.csproj` builds and deploys them, and publishes them into every payload). A host project opts in:

```xml
<Project Sdk="Microsoft.NET.Sdk;OpenDevelop.Addin.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <OpenDevelopAddinKind>OutOfProcessHost</OpenDevelopAddinKind>
    <OpenDevelopUseDesignerProtocol>true</OpenDevelopUseDesignerProtocol>
  </PropertyGroup>
</Project>
```

- The host references `DesignerProtocol/net<major of its TargetFramework>/` as shipped (`Private=true`) assemblies, and
  gets `StreamJsonRpc` and `MessagePack` at `OpenDevelopStreamJsonRpcVersion` / `OpenDevelopMessagePackVersion` (set in
  `Sdk.props` to this repository's pins; under central package management only the package names are added).
- A TFM the IDE does not carry fails the build with a message naming the missing `DesignerProtocol/<tfm>/`.
- A multi-targeted host builds each TargetFramework against its own flavour.
- `tests/OpenDevelop.AddinSdk.Tests/OpenDevelop.AddinSdk.DesignerProtocol.Tests.proj` covers the references, and that the
  SDK's package versions still match `Directory.Packages.props`.

### Architecture: addins are AnyCPU, and the SDK enforces it

OpenDevelop ships one payload that must run in whichever architecture the user's `dotnet` host
happens to be. An addin compiled for a single architecture therefore fails at **load** time, on the
user's machine — `System.IO.FileLoadException: … The assembly architecture is not compatible with
the current process architecture` — and never on the machine that built it. The build is perfectly
happy: a RID-specific build is legal, just wrong here.

Two traps produce such an addin without anyone asking for one:

* **An explicit `RuntimeIdentifier`**, in the project, on the command line or in an imported file.
  `OpenAvalon.Sdk` sets none, so a plain `dotnet build` is RID-less. Its predecessor `LibreWPF.Sdk`
  set the *build machine's* RID; `OpenDevelop.Addin.Sdk` still turns that off for an add-in that has
  not moved yet.
* **The apphost is architecture-specific even when the assembly is not.** An `OutOfProcessHost` is
  launched as `dotnet exec <host>.dll` by `DesignerHostProcessClient`, so its generated `.exe` is
  never executed — but it is the one architecture-stamped file the project produces. The SDK sets
  `UseAppHost=false` for that kind. Note this must be set unconditionally: the .NET SDK's own props
  default `UseAppHost` to `true` long before an SDK's `.targets` are imported, so an
  "only if unset" guard silently never fires.

`OpenDevelopValidateAddin` fails the build when `RuntimeIdentifier` is non-empty. Checking that
input beats inspecting PE headers after the fact, because the diagnostic can name the fix. An addin
that genuinely ships per-architecture builds opts out with
`OpenDevelopAllowRidSpecificAddin=true` and must then deploy one copy per architecture.

**Diagnosing a suspect assembly** — read the PE header rather than trusting the path or file size.
The `Machine` field sits four bytes past the PE signature, whose offset is the `e_lfanew` pointer at
`0x3C`:

| Value | Meaning |
|---|---|
| `0x014C` | AnyCPU / IL-only — correct for an addin |
| `0x8664` | x64 |
| `0xAA64` | ARM64 |

```powershell
$fs = [IO.File]::OpenRead($dll); $br = [IO.BinaryReader]::new($fs)
$fs.Position = 0x3C; $fs.Position = $br.ReadInt32() + 4
'0x{0:X4}' -f $br.ReadUInt16(); $fs.Dispose()
```

`dist.ps1`'s `Test-WindowsPayloadAssemblyArchitecture` runs this over every `.dll`/`.exe` in a
packaged payload and fails the package build on anything that is neither AnyCPU nor the target RID.
Files under a `runtimes/<rid>/` folder are exempt: that layout exists precisely to carry several
architectures side by side, and the host selects the right one at startup through `deps.json`
`runtimeTargets`.

One caveat that bit this repo: a stale `bin/`/`obj/` from an earlier build at a different RID is
enough to reintroduce a wrong-architecture assembly, because an incremental build sees the project
as up to date and copy-locals yesterday's output. If the payload check reports an assembly you
believe is AnyCPU, clean that project before investigating anything else.

## Rollout

| Phase | Scope | Expected effect |
|---|---|---|
| 1 (implemented) | Packable composable SDK, legacy shim, host manifest, automatic `.addin` deployment, in-process trim, host exemption, deployment test | Stop duplicating host assemblies |
| 2 (migration implemented) | Publish SDK; all 57 projects that deploy into `AddIns/` now explicitly declare their deployment kind; add assembly identity/hash conflict diagnostics | Remove per-project boilerplate safely |
| 3 (safe asset pruning implemented) | RID-aware native pruning, XML/reference removal, portable WPF child-runtime restoration; optional package/deployment manifest remains | Host folders shrink without breaking deps.json |

## Regression safety net

* The three out-of-process hosts are exercised end-to-end by existing integration tests
  (`FormsDesigner_*`, `WpfDesigner_*`, `WinUIDesigner_*`) — a broken host deployment
  fails loudly.
* In-process addin loading is exercised by nearly every suite fact (AddInTree parses
  every deployed `.addin` at startup; a missing assembly surfaces on first use).
* `StrideAddInProject_IsStartable_AndDebuggingBreaksInsideTheAddIn` covers the SDK's development
  loop against an out-of-repository addin: F5/debug starts an isolated child with `-addindir:`,
  retains a separate config directory, and binds a pending breakpoint when the addin module loads.
  It is conditional only on the local Stride checkout and installed OpenDevelop being available;
  the installed host does not carry a Stride addin payload.
* Bisection hatch: `-p:OpenDevelopTrimAddinCopyLocal=false`.

The focused build-level regression test is:

```bash
dotnet msbuild tests/OpenDevelop.AddinSdk.Tests/OpenDevelop.AddinSdk.Tests.proj -t:Build
```

It constructs a fake host and addin deployment, then asserts that a host-provided DLL is removed,
an addin-private DLL and runtime XML remain, the `.addin` manifest is deployed, and XML docs,
reference assemblies, and foreign native runtimes are removed. `dotnet pack
src/SDK/OpenDevelop.Addin.Sdk/OpenDevelop.Addin.Sdk.csproj` additionally verifies the NuGet/MSBuild
SDK package layout.

## Coordinated macOS release

`release.macos.ps1` (or `release.macos.sh`) releases a macOS DMG containing the local
`OpenDevelop.Addin.Sdk`. It creates a GitHub **draft** release, uploads the DMG, and only then
publishes the draft. The SDK is not pushed to NuGet.org: the installed application bundles both its
SDK files and an MSBuild SDK resolver, so external projects can use `Sdk="OpenDevelop.Addin.Sdk"`
against the matching installed IDE.

```sh
./release.macos.sh --version 0.1.0-preview.2 --prepare-only
./release.macos.sh --version 0.1.0-preview.2
```

The first form performs no remote mutation. The second requires an authenticated `gh` session (or
`GITHUB_TOKEN`). Releases reject a dirty worktree and an existing versioned artifact directory by
default; use `-AllowDirtyWorktree` only for an explicit exception.

## macOS distribution acceptance (2026-08-22)

The complete `dist.macos.sh` flow was rebuilt in Release mode, its packaged application passed the
10-second startup smoke test, and the DMG was regenerated. Compared with the previous checked local
artifact, the DMG changed from 223,329,764 to 173,454,366 bytes: 49,875,398 bytes (22.33%) smaller.
The second safe-asset-pruning pass alone reduced the preceding 197,868,390-byte DMG by another
24,414,024 bytes (12.34%). The resulting application is 454,132 KiB and its `AddIns/` payload is
318,656 KiB. It contains no `ref/` tree or foreign Windows/Linux runtime tree and retains only one
runtime XML file (`Decompiler/Layouts/ILSpy.xml`).
