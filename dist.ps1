#!/usr/bin/env pwsh
#
# dist.ps1 — build a framework-dependent OpenDevelop distribution for local testing.
# Mirrors the CI steps in .github/workflows/ci.yml and release.yml. Replaces the former dist.macos.ps1
# and dist.windows.ps1, which were ~85% identical and drifted apart every time one side was touched.
#
# The whole publish/patch/AddIn-build pipeline is platform-neutral and lives here once. Only the
# final packaging stage differs, and it is isolated in Invoke-*Payload / Invoke-*Archive:
#
#   macOS   -> OpenDevelop.app bundle, then a compressed OpenDevelop-macos.dmg
#   Windows -> one platform-neutral OpenDevelop-win payload directory (both launchers, both RID
#              trees), then a solid OpenDevelop-win.7z
#   Linux   -> one native OpenDevelop-<rid> payload directory, then OpenDevelop-<rid>.tar.xz
#
# Windows and Linux are not ZIPed on purpose: the same dependency closure sits in the application
# root and in every out-of-process child host, and a ZIP stores each copy in full (63% of both
# payloads was duplicate bytes). A solid 7z block and tar's hardlink entries pay for a copy once.
#
# Note the app runs on LibreWPF (portable WPF) on Windows too — SharpDevelop.csproj strips the
# Microsoft.WindowsDesktop.App runtime framework on EVERY platform — which is why the LibreWinForms
# deps.json patch and the LibreWPF.Transport overlay below are not macOS-specific. The Win32
# compatibility shims (kernel32.dll, user32.dll, ...) the macOS bundle carries are native assets of
# OpenAvalon.Runtime for macOS and Linux only and must NOT appear on Windows, where those names
# belong to the real OS DLLs; that split is handled by OpenDevelopDistributionRidFamily, not here.
#
# Windows: one package per architecture, not "Any CPU". ProGPU/LibreWPF ship real native
# libraries (glfw3.dll, wgpu_native.dll, vcruntime140_cor3.dll, DirectX/Vulkan interop shims, ...),
# and a native DLL is inherently architecture-specific - there is no "Any CPU" for P/Invoke'd code.
# Without an explicit -p:RuntimeIdentifier, the SDK implicitly resolves native assets for whatever
# architecture the machine RUNNING this script happens to be (dotnet --info's own RID), which is
# how a previous run on an ARM64 dev machine silently produced only a win-arm64 package. Passing
# -RuntimeIdentifiers explicitly (default: both) makes the output deterministic regardless of the
# build machine's own architecture, and produces a correct package for each target.
#
# Usage: ./dist.ps1 [-SkipPublish] [-Configuration Debug|Release]
#   -SkipPublish            reuse existing publish output (faster iteration on packaging)
#   -Configuration Debug    package the Debug configuration instead of Release.
#
# On macOS this is normally reached through ./dist.macos.sh, which only locates pwsh.
#
[CmdletBinding()]
param(
    [switch]$SkipPublish,
    # CI restores the same packages directly from GitHub Packages using its ephemeral token. The
    # local-feed synchronizer intentionally uses an interactive gh credential and must not run there.
    [switch]$SkipFeedSync,
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    # Run ONLY these phases. Order given does not matter; they always execute in canonical order
    # (see -ListPhases). This is what makes patching a published payload cheap: rebuild one AddIn
    # with ./build.ps1, then re-run just -Phase payload instead of the whole pipeline.
    [string[]]$Phase = @(),

    # Run this phase and every phase after it.
    [string]$From,

    # Print the phases for this platform and exit.
    [switch]$ListPhases,

    # Distribution AddIns build in isolated project staging directories so their legacy shared
    # deployment OutputPath no longer forces serial MSBuild execution.
    [ValidateRange(1, 64)]
    [int]$AddInMaxCpuCount = 2,
    # The isolated staging path has a cold, whole-AddIns build validation at -m:2. Keep it on
    # for normal distributions; callers can still use -UseAddInStaging:$false while diagnosing.
    [switch]$UseAddInStaging = $true,

    # Stop anything holding the payload open before touching it. The smoke phase leaves a
    # "dotnet exec OpenDevelop.dll" process behind if it did not shut down cleanly, and the
    # out-of-process designer hosts outlive the IDE by design (SharedDesignerHostPool), so the
    # next payload phase fails on "Access to the path ...\<AddIn>.dll is denied".
    [switch]$Kill
)

# Payload bitness validation is shared with the CI build job.
. (Join-Path $PSScriptRoot 'build/payload-architecture.ps1')
. (Join-Path $PSScriptRoot 'build/startup-diagnostics.ps1')

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
Import-Module (Join-Path $repoRoot 'build/common.psm1') -Force

$config = $Configuration
$tfm = 'net11.0-windows'
$sln = Join-Path $repoRoot 'OpenDevelop.Mvp.slnx'
$hostProject = Join-Path $repoRoot 'src/Main/SharpDevelop/SharpDevelop.csproj'
$dotnet = Find-DotNetHost
$patchScript = Join-Path $repoRoot 'build/patch-librewinforms-deps.ps1'
$spdxScript = Join-Path $repoRoot 'build/export-spdx-sbom.ps1'
$openAvalonRoot = Join-Path (Split-Path -Parent $repoRoot) 'openavalon'
$windowsX64CanonicalFeed = Join-Path $openAvalonRoot 'artifacts/canonical-winforms-feed-x64'
$windowsArm64CanonicalFeed = Join-Path $openAvalonRoot 'artifacts/canonical-winforms-feed'
$nugetGlobalPackages = $null

# The Addin SDK's OpenDevelopPruneAddinDeploymentAssets target drops runtimes/win*, linux* and
# unix* only for the 'osx' family; on Windows those win* assets are exactly what the payload needs.
$distributionPlatform = if ($IsWindows) { 'windows' } elseif ($IsMacOS) { 'macos' } elseif ($IsLinux) { 'linux' } else { throw "dist.ps1: unsupported host OS." }
$linuxRid = if ($distributionPlatform -eq 'linux') { switch ([System.Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture) { ([System.Runtime.InteropServices.Architecture]::X64) { 'linux-x64' } ([System.Runtime.InteropServices.Architecture]::Arm64) { 'linux-arm64' } default { throw "dist.ps1: Linux distributions require a native x64 or ARM64 host." } } } else { $null }
# The debug adapter also runs inside a Linux container, mounted from here, so these few ELF files ship on Windows too
# (Debugger.AddIn.csproj, CopyContainerDebuggerFiles). Matched against paths with forward slashes.
$containerDebuggerFile = '(^|/)addins/debugger/runtimes/linux-(musl-)?(x64|arm64)/native/lib(dbgshim|capstone)\.so$'
$ridFamily = switch ($distributionPlatform) { 'windows' { 'win' } 'macos' { 'osx' } 'linux' { 'linux' } }

# ONE platform-neutral payload: the app is AnyCPU and apphost-free, and every architecture's
# native/runtime assets live under runtimes/<rid>/ in the same tree. Script-scoped because the
# payload / smoke / archive phases are separately runnable and all three refer to them.
$payloadRoot = switch ($distributionPlatform) { 'windows' { Join-Path $repoRoot 'OpenDevelop-win' } 'linux' { Join-Path $repoRoot "OpenDevelop-$linuxRid" } default { $null } }
# Windows ships a solid 7z and Linux a tar.xz, not a ZIP: the same dependency closure sits at the
# application root and inside each out-of-process child host, and a ZIP stores every copy in full
# (measured on v5.7.0: 2443 MB of payload, 908 MB of unique content, 828 MB of ZIP). A solid LZMA
# stream - and tar's hardlink entries, for the Linux payload - pay for a duplicate once.
$archivePath = switch ($distributionPlatform) { 'windows' { Join-Path $repoRoot 'OpenDevelop-win.7z' } 'linux' { Join-Path $repoRoot "OpenDevelop-$linuxRid.tar.xz" } default { $null } }
$publishDir = Join-Path $repoRoot "src/Main/SharpDevelop/bin/$Configuration/$tfm/publish"
$depsJson = Join-Path $publishDir 'OpenDevelop.deps.json'

function Get-NuGetGlobalPackages {
    # Needed by both the host publish and the AddIns build when they run as separate phases.
    # A complete distribution invokes this from host, AddIns and (on Windows) designer-host
    # phases. The cache location cannot change within this script process, so avoid starting the
    # dotnet CLI and resolving its SDK graph more than once.
    if ($script:nugetGlobalPackages) { return $script:nugetGlobalPackages }
    $line = & $dotnet nuget locals global-packages --list | Select-String '^global-packages: '
    if (-not $line) { throw 'dist.ps1: cannot determine the NuGet global-packages directory' }
    # A trailing directory separator escapes the closing quote when this value is forwarded to
    # the external dependency-patching script on Windows. Keep it as a canonical directory path
    # without a terminal separator.
    $script:nugetGlobalPackages = (($line.Line -replace '^global-packages:\s*', '').Trim().TrimEnd([char[]]@('\', '/')))
    return $script:nugetGlobalPackages
}

function Write-DistributionLegalFiles {
    param([Parameter(Mandatory)][string]$Destination)

    foreach ($legalFile in 'LICENSE', 'THIRD-PARTY-NOTICES.md') {
        Copy-Item -LiteralPath (Join-Path $repoRoot $legalFile) -Destination (Join-Path $Destination $legalFile) -Force
    }
    $sourceNotices = Join-Path $Destination 'SOURCE-LICENSES'
    if (Test-Path -LiteralPath $sourceNotices) { Remove-Item -LiteralPath $sourceNotices -Recurse -Force }
    New-Item -ItemType Directory -Path $sourceNotices -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $repoRoot 'legal/Apache-2.0.txt') -Destination (Join-Path $sourceNotices 'MonoDevelop.AspNetCore-Apache-2.0.txt') -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot 'externals/WpfDesigner/LICENSE') -Destination (Join-Path $sourceNotices 'WpfDesigner-MIT.txt') -Force
    # Bundled typography: the OFL texts and the Nerd Fonts icon-set notices. The fonts themselves
    # ship under data/fonts and are registered by FontService at startup.
    Copy-Item -LiteralPath (Join-Path $repoRoot 'data/fonts/OpenMono/OFL.txt') -Destination (Join-Path $sourceNotices 'OpenMono-OFL.txt') -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot 'data/fonts/OpenMonoNerd/OFL.txt') -Destination (Join-Path $sourceNotices 'OpenMonoNerd-OFL.txt') -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot 'data/fonts/MapleMonoCN/LICENSE.txt') -Destination (Join-Path $sourceNotices 'MapleMonoCN-OFL.txt') -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot 'data/fonts/MapleMonoCN/ResourceHanRounded-LICENSE.md') -Destination (Join-Path $sourceNotices 'ResourceHanRounded-LICENSE.md') -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot 'data/fonts/MapleMonoCN/SourceHanSans-LICENSE.txt') -Destination (Join-Path $sourceNotices 'SourceHanSans-LICENSE.txt') -Force
    $openMonoNerdLicenses = Join-Path $sourceNotices 'OpenMonoNerd'
    New-Item -ItemType Directory -Path $openMonoNerdLicenses -Force | Out-Null
    Copy-Item -Path (Join-Path $repoRoot 'data/fonts/OpenMonoNerd/licenses/*') -Destination $openMonoNerdLicenses -Force
    [xml]$packageVersions = Get-Content -LiteralPath (Join-Path $repoRoot 'Directory.Packages.props') -Raw
    # The VS editor contract assemblies are the lextudio/vs-editor-api fork's MIT builds; the package carries the
    # repository's MIT LICENSE at its root. Take it from the restored package, not from a checkout.
    $vsEditorVersion = @($packageVersions.Project.ItemGroup.PackageVersion | Where-Object { $_.Include -eq 'Microsoft.VisualStudio.Text.Data' })[0].Version
    $vsEditorLicense = Join-Path (Join-Path (Join-Path (Get-NuGetGlobalPackages) 'microsoft.visualstudio.text.data') $vsEditorVersion) 'LICENSE'
    if (-not (Test-Path -LiteralPath $vsEditorLicense)) {
        throw "Microsoft.VisualStudio.Text.Data $vsEditorVersion lacks its LICENSE. Restore the verified package before creating a distribution."
    }
    Copy-Item -LiteralPath $vsEditorLicense -Destination (Join-Path $sourceNotices 'vs-editor-api-MIT.txt') -Force
    # Toolkit for WPF (Ms-PL community edition) is the lextudio/wpftoolkit fork's package; its Ms-PL text is license.md
    # at the package root. Same rule: from the restored package.
    $toolkitVersion = @($packageVersions.Project.ItemGroup.PackageVersion | Where-Object { $_.Include -eq 'LeXtudio.Wpf.Toolkit' })[0].Version
    $toolkitLicense = Join-Path (Join-Path (Join-Path (Get-NuGetGlobalPackages) 'lextudio.wpf.toolkit') $toolkitVersion) 'license.md'
    if (-not (Test-Path -LiteralPath $toolkitLicense)) {
        throw "LeXtudio.Wpf.Toolkit $toolkitVersion lacks its license.md. Restore the verified package before creating a distribution."
    }
    Copy-Item -LiteralPath $toolkitLicense -Destination (Join-Path $sourceNotices 'Toolkit-for-WPF-Ms-PL.txt') -Force
    $ghosttyVersion = [string]$packageVersions.Project.PropertyGroup.LibGhosttyNetVersion
    $ghosttyNotices = Join-Path (Join-Path (Join-Path (Get-NuGetGlobalPackages) 'libghostty.net') $ghosttyVersion) 'THIRD-PARTY-NOTICES'
    if (-not (Test-Path -LiteralPath $ghosttyNotices)) {
        throw "LibGhostty.Net $ghosttyVersion lacks THIRD-PARTY-NOTICES. Restore the verified package before creating a distribution."
    }
    $destinationNotices = Join-Path $Destination 'THIRD-PARTY-NOTICES'
    if (Test-Path -LiteralPath $destinationNotices) { Remove-Item -LiteralPath $destinationNotices -Recurse -Force }
    New-Item -ItemType Directory -Path $destinationNotices -Force | Out-Null
    # LiteralPath intentionally is not used here: it would treat the asterisk as part of a
    # filename and leave the native notices out of a release.
    Get-ChildItem -LiteralPath $ghosttyNotices -Force | Copy-Item -Destination $destinationNotices -Recurse -Force
    $nugetRoot = Get-NuGetGlobalPackages
    # The SharpDbg adapter and the Android agents are not OpenDevelop projects: they arrive as
    # LeXtudio.SharpDbg.* packages (built by the SharpDbg repository's own workflow) and therefore
    # appear in no src/**/project.assets.json. Their packages would be silently absent from the SBOM,
    # so feed the restore graphs the packages carry into the manifest as well. The agents' runtime
    # packs come with the Android workload rather than a NuGet cache, which is why their metadata is
    # a fallback root instead of a normal package lookup.
    $sharpDbgCliVersion = [string]$packageVersions.Project.PropertyGroup.SharpDbgCliVersion
    $sharpDbgAgentVersion = [string]$packageVersions.Project.PropertyGroup.SharpDbgAndroidAgentVersion
    if (-not $sharpDbgCliVersion -or -not $sharpDbgAgentVersion) {
        throw 'Directory.Packages.props must define SharpDbgCliVersion and SharpDbgAndroidAgentVersion.'
    }
    $sharpDbgCliRoot = Join-Path (Join-Path $nugetRoot 'lextudio.sharpdbg.cli') $sharpDbgCliVersion.ToLowerInvariant()
    $sharpDbgAgentRoot = Join-Path (Join-Path $nugetRoot 'lextudio.sharpdbg.androidagent') $sharpDbgAgentVersion.ToLowerInvariant()
    foreach ($required in @(
        (Join-Path $sharpDbgCliRoot 'LICENSE.txt'),
        (Join-Path $sharpDbgCliRoot 'spdx/project.assets.json'),
        (Join-Path $sharpDbgAgentRoot 'spdx/assets')
    )) {
        if (-not (Test-Path -LiteralPath $required)) {
            throw "The LeXtudio.SharpDbg.* packages are not restored ($required is missing). Build the debugger add-in, or run ./sync-openavalon-feed.ps1, before creating a distribution."
        }
    }
    Copy-Item -LiteralPath (Join-Path $sharpDbgCliRoot 'LICENSE.txt') -Destination (Join-Path $destinationNotices 'SharpDbg-LICENSE.txt') -Force
    # fsautocomplete, the F# language server the F# Binding ships, arrives the same way (LeXtudio.FsAutoComplete, built by
    # the lextudio/FsAutoComplete fork) whenever FsAutoCompleteVersion is set; it carries its own restore graph and its
    # dependencies' license metadata, because this host restores none of them.
    $fsAutoCompleteVersion = ([string]$packageVersions.Project.PropertyGroup.FsAutoCompleteVersion).Trim()
    $fallbackPackageRoots = @(Join-Path $sharpDbgAgentRoot 'spdx/packages')
    $iosAgentAssets = @()
    # The agent for physical iOS devices ships in the macOS payload only (CopyIosDebugAgent), once its pin is set
    if (Test-Path -LiteralPath (Join-Path $Destination 'AddIns/Debugger/ios')) {
        $iosAgentVersion = ([string]$packageVersions.Project.PropertyGroup.SharpDbgIosAgentVersion).Trim()
        $iosAgentSpdx = Join-Path $nugetRoot "lextudio.sharpdbg.iosagent/$($iosAgentVersion.ToLowerInvariant())/spdx"
        if (-not $iosAgentVersion -or -not (Test-Path -LiteralPath (Join-Path $iosAgentSpdx 'assets'))) {
            throw 'The payload has an iOS debug agent, but the LeXtudio.SharpDbg.IosAgent package it should come from is not restored.'
        }
        $iosAgentAssets = @(Get-ChildItem -LiteralPath (Join-Path $iosAgentSpdx 'assets') -Recurse -File -Filter 'project.assets.json' | ForEach-Object FullName)
        $fallbackPackageRoots += Join-Path $iosAgentSpdx 'packages'
    }
    $fsAutoCompleteAssets = @()
    if ($fsAutoCompleteVersion) {
        $fsAutoCompleteRoot = Join-Path (Join-Path $nugetRoot 'lextudio.fsautocomplete') $fsAutoCompleteVersion.ToLowerInvariant()
        foreach ($required in @('LICENSE.md', 'spdx/project.assets.json', 'spdx/packages')) {
            if (-not (Test-Path -LiteralPath (Join-Path $fsAutoCompleteRoot $required))) {
                throw "LeXtudio.FsAutoComplete $fsAutoCompleteVersion is not restored ($required is missing). Build the F# Binding add-in, or run ./sync-openavalon-feed.ps1, before creating a distribution."
            }
        }
        Copy-Item -LiteralPath (Join-Path $fsAutoCompleteRoot 'LICENSE.md') -Destination (Join-Path $destinationNotices 'FsAutoComplete-LICENSE.md') -Force
        $fsAutoCompleteAssets = @(Join-Path $fsAutoCompleteRoot 'spdx/project.assets.json')
        $fallbackPackageRoots += Join-Path $fsAutoCompleteRoot 'spdx/packages'
    }
    $assetsFiles = @(
        (Join-Path $repoRoot 'src/Main/SharpDevelop/obj/project.assets.json'),
        (Join-Path $sharpDbgCliRoot 'spdx/project.assets.json')
    ) + $iosAgentAssets + $fsAutoCompleteAssets + @(Get-ChildItem -LiteralPath (Join-Path $repoRoot 'src/AddIns') -Recurse -File -Filter 'project.assets.json' | ForEach-Object FullName) + @(
        Get-ChildItem -LiteralPath (Join-Path $sharpDbgAgentRoot 'spdx/assets') -Recurse -File -Filter 'project.assets.json' | ForEach-Object FullName
    )
    $missingAssets = @($assetsFiles | Where-Object { -not (Test-Path -LiteralPath $_) })
    if ($missingAssets.Count -gt 0) {
        throw "Cannot generate SPDX manifest; restore did not produce $($missingAssets -join ', '). " +
            "The SharpDbg entries come from the LeXtudio.SharpDbg.* packages restored by the debugger add-in."
    }
    try {
        & $spdxScript -AssetsFile $assetsFiles -PackageRoot $nugetRoot -FallbackPackageRoot $fallbackPackageRoots -OutputPath (Join-Path $Destination 'THIRD-PARTY.spdx.json') -NoticeDirectory (Join-Path $destinationNotices 'NuGet')
    }
    catch {
        throw "SPDX manifest generation failed: $($_.Exception.Message)"
    }
}

function Test-DistributionLegalFiles {
    param([Parameter(Mandatory)][string]$Destination)

    & (Join-Path $repoRoot 'build/verify-typography-payload.ps1') -PayloadRoot $Destination
    foreach ($legalFile in 'LICENSE', 'THIRD-PARTY-NOTICES.md', 'THIRD-PARTY.spdx.json', 'SOURCE-LICENSES/MonoDevelop.AspNetCore-Apache-2.0.txt', 'SOURCE-LICENSES/WpfDesigner-MIT.txt', 'SOURCE-LICENSES/vs-editor-api-MIT.txt', 'SOURCE-LICENSES/Toolkit-for-WPF-Ms-PL.txt', 'SOURCE-LICENSES/OpenMono-OFL.txt', 'SOURCE-LICENSES/OpenMonoNerd-OFL.txt', 'SOURCE-LICENSES/OpenMonoNerd/nerd-fonts.txt', 'THIRD-PARTY-NOTICES/Ghostty/LICENSE', 'THIRD-PARTY-NOTICES/WindowsTerminal/LICENSE', 'THIRD-PARTY-NOTICES/WindowsTerminal/NOTICE.md', 'THIRD-PARTY-NOTICES/SharpDbg-LICENSE.txt', 'THIRD-PARTY-NOTICES/NuGet/NOTICE.md', 'THIRD-PARTY-NOTICES/NuGet/SPDX-Zlib.txt') {
        $legalPath = Join-Path $Destination $legalFile
        if (-not (Test-Path -LiteralPath $legalPath)) { throw "Distribution payload lacks required legal file: $legalPath" }
    }
    # The bundled F# language server ships only with FsAutoCompleteVersion set, and then its license must ship too.
    if ((Test-Path -LiteralPath (Join-Path $Destination 'AddIns/BackendBindings/FSharpBinding/fsautocomplete/fsautocomplete.dll')) -and
        -not (Test-Path -LiteralPath (Join-Path $Destination 'THIRD-PARTY-NOTICES/FsAutoComplete-LICENSE.md'))) {
        throw "Distribution payload ships fsautocomplete without THIRD-PARTY-NOTICES/FsAutoComplete-LICENSE.md: $Destination"
    }

    # The three Android agents are native payloads restored from a package; verify the ABI of the
    # copies that actually ship (ELF class/machine) and the runtime notices beside them.
    & (Join-Path $repoRoot 'build/verify-android-debug-agent.ps1') -AgentRoot (Join-Path $Destination 'AddIns/Debugger/android')
}

function Assert-HostPublishExists {
    # The addins phase rebuilds (and first deletes) AddIns/, so all it needs is a host publish to
    # build against. It must not compare versions: leftover add-ins from an earlier build at a
    # different commit (for example before a release tag moved the version) are exactly what it is
    # about to replace, and refusing them there made a full run fail before it could do so.
    if (-not (Test-Path $publishDir)) {
        throw "dist.ps1: host publish output not found at $publishDir. Run './dist.ps1 -Phase host' first (or omit -Phase to run everything)."
    }
}

function Assert-HostPublished {
    # Every phase that packages or extends an EXISTING AddIns/ tree. Fail with an actionable
    # message instead of silently assembling a payload around a missing or stale host.
    Assert-HostPublishExists
    Assert-HostAddinAssemblyMatch -HostPublish $publishDir -AddInRoot (Join-Path $repoRoot 'AddIns')
}

function Get-AssemblyReferenceVersion {
    <#
      The version an assembly was compiled against for a given assembly name, read from its own
      metadata. Returns $null when the assembly does not reference it (or cannot be read).
    #>
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Name)

    $stream = [IO.File]::OpenRead($Path)
    $pe = $null
    try {
        $pe = [System.Reflection.PortableExecutable.PEReader]::new($stream)
        if (-not $pe.HasMetadata) { return $null }
        $reader = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        foreach ($handle in $reader.AssemblyReferences) {
            $reference = $reader.GetAssemblyReference($handle)
            if ([string]::Equals($reader.GetString($reference.Name), $Name, [StringComparison]::OrdinalIgnoreCase)) {
                return $reference.Version
            }
        }
        return $null
    } catch {
        return $null
    } finally {
        if ($pe) { $pe.Dispose() }
        $stream.Dispose()
    }
}

function Assert-HostAddinAssemblyMatch {
    <#
      Fails when an add-in under AddIns\ was compiled against a NEWER ICSharpCode.SharpDevelop than
      the host publish being assembled. `-Phase payload` reuses whatever publish is on disk, so
      building add-ins from a newer commit and packaging them with an older host produces an app
      that dies at startup in CoreStartup.RunInitialization with TypeLoadException - an add-in
      calling an interface the older host does not define (e.g.
      IProjectFileNestingProvider from a designer's file-nesting command).

      Only "add-in newer than host" is refused: a host that is newer than an add-in is the normal
      incremental case after `-Phase host`, and is what running the phases in order gives you.
    #>
    param([Parameter(Mandatory)][string]$HostPublish, [Parameter(Mandatory)][string]$AddInRoot)

    $hostAssembly = Join-Path $HostPublish 'ICSharpCode.SharpDevelop.dll'
    if (-not (Test-Path -LiteralPath $hostAssembly) -or -not (Test-Path -LiteralPath $AddInRoot)) { return }
    $hostVersion = [System.Reflection.AssemblyName]::GetAssemblyName($hostAssembly).Version

    $newer = [System.Collections.Generic.List[object]]::new()
    foreach ($assemblyFile in Get-ChildItem -LiteralPath $AddInRoot -Recurse -Filter '*.dll' -File) {
        $referenced = Get-AssemblyReferenceVersion -Path $assemblyFile.FullName -Name 'ICSharpCode.SharpDevelop'
        if ($null -ne $referenced -and $referenced -gt $hostVersion) {
            $newer.Add([pscustomobject]@{ Path = $assemblyFile.FullName; Version = $referenced })
        }
    }
    if ($newer.Count -eq 0) { return }

    $details = ($newer | Select-Object -First 5 | ForEach-Object { "  $($_.Path) was built against $($_.Version)" }) -join [Environment]::NewLine
    throw ("dist.ps1: $($newer.Count) add-in(s) under $AddInRoot were built against a newer ICSharpCode.SharpDevelop " +
        "than the host publish ($hostVersion):`n$details`n" +
        "Rebuild both sides from one commit - './dist.ps1 -From host' (host, addins, payload, ...) instead of '-Phase payload' " +
        "(the addins phase deletes and rebuilds AddIns/, so './dist.ps1 -From addins' also clears this when the host is current) - " +
        "or the app will fail at startup with TypeLoadException in an add-in command.")
}

function New-TempDir {
    $p = Join-Path ([System.IO.Path]::GetTempPath()) ("opendevelop-" + [System.Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $p | Out-Null
    return $p
}

function Get-ProcessLockingPath {
    <#
      Best-effort answer to "why is this directory not empty?" on Windows. Enumerates the modules
      mapped into each running process and returns the ones loaded from inside $Directory. Loaded
      AddIn DLLs are exactly what keeps the AddIns deployment root undeletable, and naming the
      holder is far more actionable than Remove-Item's "The directory is not empty" (which hides
      that a child handle, not the directory, is the problem). A file merely opened as data (a log,
      a .pdb) will not appear here, so callers must still cope with an empty result.
    #>
    param([Parameter(Mandatory)][string]$Directory)

    $separators = [char[]]@([System.IO.Path]::DirectorySeparatorChar, [System.IO.Path]::AltDirectorySeparatorChar)
    $prefix = [System.IO.Path]::GetFullPath($Directory).TrimEnd($separators) + [System.IO.Path]::DirectorySeparatorChar
    $holders = @()
    foreach ($proc in Get-Process -ErrorAction SilentlyContinue) {
        try {
            foreach ($module in $proc.Modules) {
                $file = $module.FileName
                if ($file -and $file.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) {
                    $holders += [pscustomobject]@{ Id = $proc.Id; Name = $proc.ProcessName; File = $file }
                }
            }
        }
        catch {
            # Access denied / bitness mismatch / process exited mid-enumeration. The lock, if any,
            # is reported by whichever process we can still read.
        }
    }
    return $holders
}

function Remove-RepoGeneratedDirectory {
    <#
      PowerShell's Remove-Item -Recurse enumerates the AddIns deployment file-by-file. On macOS
      that is disproportionately slow for its multi-gigabyte dependency closure. Distribution
      still needs an empty tree (an incremental project build may otherwise leave a removed
      package/RID asset behind), so retain the exact clean-state contract but use the native
      recursive unlink implementation there. The relative-path check makes this intentionally
      incapable of deleting the repository root or anything outside it.
    #>
    param([Parameter(Mandatory)][string]$Directory)

    if (-not (Test-Path -LiteralPath $Directory)) { return }
    $directorySeparators = [char[]]@([System.IO.Path]::DirectorySeparatorChar, [System.IO.Path]::AltDirectorySeparatorChar)
    $repoFullPath = [System.IO.Path]::GetFullPath($repoRoot).TrimEnd($directorySeparators)
    $fullPath = [System.IO.Path]::GetFullPath($Directory).TrimEnd($directorySeparators)
    $relativePath = [System.IO.Path]::GetRelativePath($repoFullPath, $fullPath)
    $parentPrefix = '..' + [System.IO.Path]::DirectorySeparatorChar
    if ($relativePath -eq '.' -or $relativePath -eq '..' -or $relativePath.StartsWith($parentPrefix, [System.StringComparison]::Ordinal) -or [System.IO.Path]::IsPathRooted($relativePath)) {
        throw "dist.ps1: refusing to remove non-generated repository directory: $fullPath"
    }

    if ($IsWindows) {
        # Remove-Item -Recurse deletes children first, so if a single child is still open it aborts
        # and reports the TOP directory as "The directory is not empty" - never "file in use". The
        # AddIns deployment root is full of DLLs a lingering out-of-process designer host, a reused
        # MSBuild node, or antivirus/indexer can still hold briefly, and that transient handle is
        # exactly the failure being worked around. Retry with backoff, using robocopy /MIR from an
        # empty directory between attempts to clear read-only attributes and long-path skeletons a
        # plain Remove-Item can leave behind, then fail with the actual lock holder named.
        $attempts = 6
        for ($attempt = 1; $attempt -le $attempts; $attempt++) {
            try {
                Remove-Item -LiteralPath $fullPath -Recurse -Force -ErrorAction Stop
                return
            }
            catch {
                if ($attempt -eq $attempts) { break }
                Start-Sleep -Milliseconds (200 * $attempt)
                if (Test-Path -LiteralPath $fullPath) {
                    $empty = New-TempDir
                    try {
                        & robocopy.exe $empty $fullPath /MIR /COPY:DAT /DCOPY:DAT /XJ /R:0 /W:0 /NFL /NDL /NJH /NJS /NP | Out-Null
                    }
                    finally {
                        Remove-Item -LiteralPath $empty -Recurse -Force -ErrorAction SilentlyContinue
                    }
                }
            }
        }

        $advice = "Stop OpenDevelop and every lingering dotnet/MSBuild process (out-of-process designer hosts survive the IDE), then re-run with -Kill."
        $holders = @(Get-ProcessLockingPath -Directory $fullPath | Sort-Object Id -Unique)
        if ($holders.Count -gt 0) {
            $detail = ($holders | ForEach-Object { "  PID $($_.Id) $($_.Name): $($_.File)" }) -join [Environment]::NewLine
            throw "dist.ps1: could not remove generated directory because process(es) still have files open inside it:`n$detail`n$advice`nDirectory: $fullPath"
        }
        throw "dist.ps1: could not remove generated directory after $attempts attempts (no lock holder identified; antivirus/indexer may be holding it): $fullPath`n$advice"
    }

    # rm -rf on macOS/Linux fails with "Directory not empty" when another process writes into the tree while it is being
    # deleted: typically another build deploying AddIns into the same checkout. A short race clears on a retry; a
    # writer that keeps going is named instead of reported as a bare rm failure.
    $attempts = 4
    for ($attempt = 1; $attempt -le $attempts; $attempt++) {
        & /bin/rm -rf -- $fullPath 2>$null
        if (-not (Test-Path -LiteralPath $fullPath)) { return }
        if ($attempt -lt $attempts) {
            Write-Host "==> $fullPath is still being written to; retrying removal ($attempt/$($attempts - 1))..." -ForegroundColor Yellow
            Start-Sleep -Milliseconds (500 * [math]::Pow(2, $attempt - 1))
        }
    }

    $details = @()
    $lsof = Get-Command lsof -ErrorAction SilentlyContinue
    if ($lsof) {
        $open = @(& $lsof.Source -n +D $fullPath 2>$null | Select-Object -Skip 1 | ForEach-Object {
            $columns = $_ -split '\s+', 9
            if ($columns.Count -ge 9) { "  PID $($columns[1]) $($columns[0]): $($columns[8])" }
        } | Sort-Object -Unique | Select-Object -First 10)
        if ($open.Count -gt 0) { $details += "Processes with files open inside it:"; $details += $open }
    }
    $recent = @(Get-ChildItem -LiteralPath $fullPath -Recurse -File -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.LastWriteTime -gt (Get-Date).AddMinutes(-2) } |
        Sort-Object LastWriteTime -Descending | Select-Object -First 5 |
        ForEach-Object { "  $($_.LastWriteTime.ToString('HH:mm:ss')) $($_.FullName)" })
    if ($recent.Count -gt 0) { $details += "Files written in the last two minutes:"; $details += $recent }
    $builds = @(& /bin/ps -axo pid=,command= 2>$null | Where-Object { $_ -match 'MSBuild|dotnet (build|msbuild|publish)' -and $_ -notmatch 'dist\.ps1' } |
        Select-Object -First 5 | ForEach-Object { "  " + $_.Trim().Substring(0, [math]::Min(160, $_.Trim().Length)) })
    if ($builds.Count -gt 0) { $details += "Build processes running now:"; $details += $builds }
    $advice = "Another build is probably writing into this checkout. Wait for it (or stop it), or package from a separate git worktree, then re-run."
    throw ("dist.ps1: could not remove generated directory after $attempts attempts: $fullPath`n" + (($details + $advice) -join [Environment]::NewLine))
}

function Sync-WindowsDirectoryMirror {
    <#
      robocopy /MIR has the same important correctness property as deleting a generated payload
      before Copy-Item: target files no longer present in the source are removed. Unlike a fresh
      recursive copy it retains unchanged host files, making `-Phase payload` cheap after an
      AddIn-only rebuild. Robocopy exit codes 0..7 describe successful copy/difference states;
      only 8 and above are errors.
    #>
    param(
        [Parameter(Mandatory)][string]$Source,
        [Parameter(Mandatory)][string]$Destination,
        [Parameter(Mandatory)][string]$Description,
        [string[]]$ExcludeDirectories = @(),
        [string[]]$ExcludeFiles = @()
    )

    if (-not $IsWindows) { throw 'Sync-WindowsDirectoryMirror is Windows-only.' }
    if (-not (Test-Path -LiteralPath $Source -PathType Container)) {
        throw "dist.ps1: mirror source does not exist: $Source"
    }

    Write-Host "==> Synchronizing $Description..."
    # /MIR reports every purged file as EXTRA even with /NFL and /NDL. Keep normal release output
    # compact, but retain the detailed robocopy report when a locked file or I/O failure occurs.
    $logPath = Join-Path ([System.IO.Path]::GetTempPath()) ("opendevelop-robocopy-" + [Guid]::NewGuid().ToString('N') + '.log')
    try {
        $exclusions = @()
        if ($ExcludeDirectories.Count -gt 0) { $exclusions += '/XD'; $exclusions += $ExcludeDirectories }
        if ($ExcludeFiles.Count -gt 0) { $exclusions += '/XF'; $exclusions += $ExcludeFiles }
        & robocopy.exe $Source $Destination /MIR /COPY:DAT /DCOPY:DAT /XJ /R:2 /W:1 /NFL /NDL /NJH /NJS /NP @exclusions "/LOG:$logPath" | Out-Null
        $robocopyExitCode = $LASTEXITCODE
        if ($robocopyExitCode -ge 8) {
            $diagnostics = if (Test-Path -LiteralPath $logPath) {
                (Get-Content -LiteralPath $logPath -Tail 120) -join [Environment]::NewLine
            } else { '(robocopy did not create a log)' }
            throw "dist.ps1: robocopy failed while synchronizing $Description (exit code $robocopyExitCode). " +
                  "Something may still have the payload open. Re-run with -Kill, or stop OpenDevelop/dotnet first.`n$diagnostics"
        }
    }
    finally {
        Remove-Item -LiteralPath $logPath -Force -ErrorAction SilentlyContinue
    }
}


function Write-DistributionStepElapsed {
    param(
        [Parameter(Mandatory)][System.Diagnostics.Stopwatch]$Stopwatch,
        [Parameter(Mandatory)][string]$Step
    )
    $Stopwatch.Stop()
    Write-Host ("    {0}: {1:N1}s" -f $Step, $Stopwatch.Elapsed.TotalSeconds)
    $Stopwatch.Restart()
}

# Get-PinnedGitVersionProperties now lives in build/common.psm1, shared with build.ps1.

function Build-Launchers {
    <#
      The distribution payload is AnyCPU/apphost-free - OpenDevelop.dll is started as
      "dotnet exec OpenDevelop.dll" - EXCEPT for the one file that unavoidably has to be
      architecture-specific: the native apphost the user actually double-clicks. src/Main/
      OpenDevelop.Launcher is exactly that: a tiny apphost whose only job is to hand off to
      "dotnet exec OpenDevelop.dll" using a dotnet.exe guaranteed to match its own architecture
      (see that project's Program.cs header comment for why no path-guessing is needed - hostfxr
      already solved that just by starting this very process).

      Built twice, once per Windows architecture, and only the resulting .exe is kept per pass -
      renaming an apphost after publish is safe (verified empirically: the companion
      .dll/.deps.json/.runtimeconfig.json paths are baked in at publish time, not re-derived from
      the exe's own on-disk filename at runtime), so the win-x64 pass becomes OpenDevelop.exe and
      the win-arm64 pass becomes OpenDevelopARM64.exe. The companion trio itself (named
      OpenDevelop.Bootstrap.* - deliberately not "OpenDevelop", which is already the real IDE's own
      managed entry point sitting in the same folder) is copied from just ONE pass: the launcher
      project has zero PackageReferences, so there is nothing RID-conditional that could differ
      between the two builds' copies.
    #>
    param(
        [Parameter(Mandatory)][string]$RepoRoot,
        [Parameter(Mandatory)][string]$DotNet,
        [ValidateSet('Debug', 'Release')]
        [string]$Configuration = 'Release',
        [Parameter(Mandatory)][string]$PayloadRoot
    )

    $launcherProject = Join-Path $RepoRoot 'src/Main/OpenDevelop.Launcher/OpenDevelop.Launcher.csproj'
    $ridToExeName = [ordered]@{ 'win-x64' = 'OpenDevelop.exe'; 'win-arm64' = 'OpenDevelopARM64.exe' }
    $companionCopied = $false

    foreach ($rid in $ridToExeName.Keys) {
        $publishDir = New-TempDir
        try {
            Write-Host "==> Building launcher ($rid)..."
            Invoke-Native $DotNet publish $launcherProject -c $Configuration --self-contained false `
                "-r" $rid "-o" $publishDir

            $builtExe = Join-Path $publishDir 'OpenDevelop.Bootstrap.exe'
            if (-not (Test-Path -LiteralPath $builtExe)) {
                throw "Build-Launchers: expected launcher apphost not found: $builtExe"
            }
            Copy-Item -LiteralPath $builtExe -Destination (Join-Path $PayloadRoot $ridToExeName[$rid]) -Force

            if (-not $companionCopied) {
                foreach ($companionExtension in '.dll', '.deps.json', '.runtimeconfig.json') {
                    $companionFile = Join-Path $publishDir "OpenDevelop.Bootstrap$companionExtension"
                    if (-not (Test-Path -LiteralPath $companionFile)) {
                        throw "Build-Launchers: expected launcher companion file not found: $companionFile"
                    }
                    Copy-Item -LiteralPath $companionFile -Destination $PayloadRoot -Force
                }
                $companionCopied = $true
            }
        } finally {
            Remove-Item -Recurse -Force $publishDir -ErrorAction SilentlyContinue
        }
    }
}

function Test-WindowsLaunchersCurrent {
    <#
      Launchers are independent of the host/AddIn payload and are expensive to publish twice on
      every `-Phase payload`. Reuse them only when every launcher input predates every required
      output. The normal payload validation still checks both PE machine types afterwards.
    #>
    param(
        [Parameter(Mandatory)][string]$RepoRoot,
        [Parameter(Mandatory)][string]$PayloadRoot
    )

    $requiredOutputs = @(
        'OpenDevelop.exe', 'OpenDevelopARM64.exe', 'OpenDevelop.Bootstrap.dll',
        'OpenDevelop.Bootstrap.deps.json', 'OpenDevelop.Bootstrap.runtimeconfig.json'
    ) | ForEach-Object { Join-Path $PayloadRoot $_ }
    if (@($requiredOutputs | Where-Object { -not (Test-Path -LiteralPath $_ -PathType Leaf) }).Count -gt 0) {
        return $false
    }

    $launcherRoot = Join-Path $RepoRoot 'src/Main/OpenDevelop.Launcher'
    # bin/ and obj/ are outputs from the preceding launcher publish; treating them as inputs would
    # make their fresh timestamps invalidate this cache forever.
    $inputs = @(Get-ChildItem -LiteralPath $launcherRoot -Recurse -File | Where-Object {
        $relative = $_.FullName.Substring($launcherRoot.Length).TrimStart('\', '/').Replace('\', '/')
        -not ($relative.StartsWith('bin/', [System.StringComparison]::OrdinalIgnoreCase) -or
              $relative.StartsWith('obj/', [System.StringComparison]::OrdinalIgnoreCase))
    })
    foreach ($relativeInput in 'Directory.Build.props', 'Directory.Build.targets', 'global.json', 'NuGet.config') {
        $input = Join-Path $RepoRoot $relativeInput
        if (Test-Path -LiteralPath $input -PathType Leaf) { $inputs += Get-Item -LiteralPath $input }
    }
    $newestInput = ($inputs | Measure-Object -Property LastWriteTimeUtc -Maximum).Maximum
    $oldestOutput = (($requiredOutputs | ForEach-Object { Get-Item -LiteralPath $_ }) |
        Measure-Object -Property LastWriteTimeUtc -Minimum).Minimum
    return $newestInput -le $oldestOutput
}

function Test-PackagedAppStartup {
    <#
      Launch the packaged app and require its WPF workbench to finish rendering. A distribution
      that is missing or mismatching a runtime assembly does not fail the build — it throws at
      boot, which is exactly what the deps.json patch exists to prevent. Merely remaining alive
      for a few seconds is insufficient: workbench XAML is loaded after add-in startup, well after
      the process has become live. Dump the captured output on an early exit or readiness timeout
      so the cause is visible without re-running by hand.

      The payload is apphost-free, so callers pass the user's dotnet host and the app dll - EXCEPT
      when testing a launcher (OpenDevelop.exe/OpenDevelopARM64.exe): that process itself spawns a
      CHILD "dotnet exec OpenDevelop.dll" and waits on it, so $FilePath's own window (if any) is
      not where the real WPF window/file locks live. Pass -KillProcessTree in that case so cleanup
      (below) reaches the child too - otherwise it becomes an orphan still holding the payload's
      files open, which corrupts the archive step this function's own file-lock comment is about.
    #>
    param(
        [Parameter(Mandatory)][string]$FilePath,
        [string[]]$ArgumentList = @(),
        [string]$WorkingDirectory,
        [switch]$KillProcessTree,
        [int]$TimeoutSeconds = 45
    )
    $tag = [System.Guid]::NewGuid().ToString('N')
    # Start-Process rejects using ONE file for both streams; keep two.
    $outLog = Join-Path ([System.IO.Path]::GetTempPath()) "opendevelop-smoke-$tag.out.log"
    $errLog = Join-Path ([System.IO.Path]::GetTempPath()) "opendevelop-smoke-$tag.err.log"

    $startArgs = @{
        FilePath               = $FilePath
        RedirectStandardOutput = $outLog
        RedirectStandardError  = $errLog
        PassThru               = $true
    }
    if ($ArgumentList.Count -gt 0) { $startArgs.ArgumentList = $ArgumentList }
    if ($WorkingDirectory) { $startArgs.WorkingDirectory = $WorkingDirectory }
    # ContentRendered is the only readiness event that proves the workbench itself, rather than
    # merely the process, reached the display. Enable its terse stdout marker only for this smoke
    # launch so ordinary GUI sessions do not gain a console-side protocol.
    $previousStartupMarker = $env:OPENDEVELOP_STARTUP_MARKER
    $startedAt = [DateTime]::UtcNow
    try {
        $env:OPENDEVELOP_STARTUP_MARKER = '1'
        $proc = Start-Process @startArgs
    } finally {
        $env:OPENDEVELOP_STARTUP_MARKER = $previousStartupMarker
    }

    $ready = $false
    for ($i = 0; $i -lt $TimeoutSeconds; $i++) {
        Start-Sleep -Seconds 1
        if ($proc.HasExited) { break }
        # WorkbenchStartup emits this only after the main Window has loaded and rendered. Reading
        # both redirected streams also preserves the diagnostic when a framework writes an
        # unhandled exception directly to stderr instead of the application logger.
        $startupOutput = foreach ($log in $outLog, $errLog) {
            if (Test-Path -LiteralPath $log) {
                Get-Content -LiteralPath $log -Raw -ErrorAction SilentlyContinue
            }
        }
        if ($startupOutput -match 'startup/main-window-rendered') {
            $ready = $true
            break
        }
        # A launcher forwards its "dotnet exec" child's output whenever it was itself started with
        # standard handles (as here), so the same marker covers the launcher path.
    }
    if (-not $ready) {
        $reason = if ($proc.HasExited) {
            "exited during startup (status $($proc.ExitCode))"
        } else {
            "did not render its main window within $TimeoutSeconds seconds"
        }
        Write-Host "dist.ps1: packaged app $reason" -ForegroundColor Red
        foreach ($log in $outLog, $errLog) {
            if (Test-Path $log) { Get-Content $log -TotalCount 160 | Write-Host }
        }
        # The package intentionally has no .config, so its default logger writes an immediately
        # flushed startup trace here. stdout can be empty when the WPF splash catches an exception
        # and shuts down cleanly; include this file before failing so a native CI runner preserves
        # the actual cause instead of only reporting exit code 0.
        $applicationLog = Join-Path ([System.IO.Path]::GetTempPath()) 'OpenDevelop.log'
        # An older file is an earlier run's: say that there is no log instead of printing a misleading one.
        if ((Test-Path -LiteralPath $applicationLog) -and (Get-Item -LiteralPath $applicationLog).LastWriteTimeUtc -ge $startedAt) {
            Write-Host "dist.ps1: packaged application log ($applicationLog):"
            Get-Content -LiteralPath $applicationLog -TotalCount 240 | Write-Host
        } else {
            Write-Host 'dist.ps1: the app wrote no log, so it stopped before its core started (fonts, WPF application or splash)'
        }
        if (-not $proc.HasExited) {
            Write-StartupHangDiagnostics -ProcessId $proc.Id
            # Do not leave it running: it keeps the payload's files open.
            try { $proc.Kill($true) } catch {}
        }
        Remove-Item -Force $outLog, $errLog -ErrorAction SilentlyContinue
        exit 1
    }

    # Ask the message loop to shut down before forcing the process, so the app releases its file
    # locks; on Windows a still-locked payload can otherwise be captured half-written by the archive.
    try { $proc.CloseMainWindow() | Out-Null } catch {}
    Start-Sleep -Seconds 2
    if (-not $proc.HasExited) {
        if ($KillProcessTree) {
            # taskkill /T reaches the whole tree (the launcher AND the "dotnet exec" child it
            # spawned and is blocked on); Stop-Process alone only ever touches $proc.Id itself.
            & taskkill /PID $proc.Id /T /F | Out-Null
        } else {
            Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
        }
    }
    Remove-Item -Force $outLog, $errLog -ErrorAction SilentlyContinue
    Write-Host 'Packaged app startup smoke test passed'
}


# The payload is one download for every architecture, so every IL-only assembly in it must be
# AnyCPU: an ARM64-only one cannot even be loaded by an x64 OpenDevelop ("The assembly architecture
# is not compatible with the current process architecture"). Exempt are:
#   - runtimes\ and per-RID win-x64/win-arm64/win-x86 folders, which exist precisely to carry
#     several architectures side by side for the host to pick from;
#   - mixed-mode C++/CLI assemblies (not ILOnly, e.g. DirectWriteForwarder.dll), architecture-
#     specific by nature and selected through the patched deps.json.
# A violation is almost always stale Debug output from a developer build - clean that project.

function Get-ExpectedHotReloadFiles {
    # Relative to the directory holding OpenDevelop.dll. Each framework addin builds its agents and
    # deploys them beside itself (the agent projects' DeployAgentToAddIn); the solution build brings
    # them in through those addins' non-referencing ProjectReferences. (The WinUI agent and its TAPs
    # moved out with the WinUI designer add-in, to the opendevelop-addins repository.)
    if (-not $IsWindows) { return @('AddIns/DisplayBindings/WpfDesign/HotReload/librewpf/WpfHotReload.Agent.dll') }
    return @(
        'AddIns\DisplayBindings\WpfDesign\HotReload\librewpf\WpfHotReload.Agent.dll',
        'AddIns\DisplayBindings\WpfDesign\HotReload\microsoft\WpfHotReload.Agent.dll'
    )
}

function Test-WindowsDistributionPayload {
    param([Parameter(Mandatory)][string]$PayloadRoot)

    $app = Join-Path $PayloadRoot 'OpenDevelop.dll'
    if (-not (Test-Path -LiteralPath $app)) { throw "Distribution payload has no OpenDevelop.dll: $PayloadRoot" }
    Test-DistributionLegalFiles -Destination $PayloadRoot
    # OpenDevelop.dll itself is AnyCPU and apphost-free: it is started as "dotnet exec OpenDevelop.dll".
    # The launcher (Build-Launchers) supplies the ONE file that is unavoidably architecture-specific -
    # the native apphost the user double-clicks - as two separate files, one per Windows
    # architecture, so the platform-neutral payload can still be a single download. Verify both are
    # present and actually built for the architecture their name promises: a launcher of the wrong
    # PE machine type would fail with a bare "not a valid Win32 application" and no other clue.
    foreach ($launcherSpec in @(
        @{ Name = 'OpenDevelop.exe'; ExpectedMachine = 0x8664 },
        @{ Name = 'OpenDevelopARM64.exe'; ExpectedMachine = 0xAA64 }
    )) {
        $launcherPath = Join-Path $PayloadRoot $launcherSpec.Name
        if (-not (Test-Path -LiteralPath $launcherPath)) {
            throw "Distribution payload is missing the launcher: $launcherPath"
        }
        $stream = [System.IO.File]::OpenRead($launcherPath)
        try {
            $reader = [System.IO.BinaryReader]::new($stream)
            $stream.Position = 0x3c
            $peOffset = $reader.ReadInt32()
            $stream.Position = $peOffset
            if ($reader.ReadUInt32() -ne 0x00004550) { throw "Not a PE executable: $launcherPath" }
            $machine = $reader.ReadUInt16()
            if ($machine -ne $launcherSpec.ExpectedMachine) {
                throw "Wrong launcher architecture: $launcherPath has machine 0x$('{0:X4}' -f $machine), expected 0x$('{0:X4}' -f $launcherSpec.ExpectedMachine)."
            }
        } finally { $stream.Dispose() }
    }
    Test-PayloadAssemblyArchitecture -PayloadRoot $PayloadRoot
    foreach ($companionExtension in '.dll', '.deps.json', '.runtimeconfig.json') {
        $companionPath = Join-Path $PayloadRoot "OpenDevelop.Bootstrap$companionExtension"
        if (-not (Test-Path -LiteralPath $companionPath)) {
            throw "Distribution payload is missing the launcher's companion file: $companionPath"
        }
    }
    # Every supported architecture's native WPF runtime must be present side by side; the host picks
    # the matching one from deps.json runtimeTargets at startup.
    foreach ($rid in 'win-x64', 'win-arm64') {
        $native = Join-Path $PayloadRoot "runtimes\$rid\native\PresentationNative_cor3.dll"
        if (-not (Test-Path -LiteralPath $native)) {
            throw "Distribution payload is missing the $rid WPF native runtime: $native"
        }
    }
    # The WPF designer's LibreWPF host is a separate application with its own base directory, so the IDE's
    # folder cannot supply the managed WPF payload it starts against. v5.9.6 shipped it without
    # PresentationFramework and the designer failed with FileNotFoundException 11.0.0.0.
    $wpfDesignerHost = Join-Path $PayloadRoot 'AddIns\DisplayBindings\WpfDesign\Host'
    foreach ($assembly in 'PresentationFramework.dll', 'PresentationCore.dll', 'WindowsBase.dll', 'System.Xaml.dll') {
        $assemblyPath = Join-Path $wpfDesignerHost $assembly
        if (-not (Test-Path -LiteralPath $assemblyPath)) {
            throw "Distribution payload's WPF designer host is missing $assembly`: $wpfDesignerHost"
        }
    }
    Test-AddinSdkInPayload -PayloadRoot $PayloadRoot
    Test-AddinOwnSdksInPayload -PayloadRoot $PayloadRoot
    $addIns = Join-Path $PayloadRoot 'AddIns'
    if (-not (Test-Path -LiteralPath $addIns)) { throw "Distribution payload has no AddIns directory: $PayloadRoot" }
    if (@(Get-ChildItem -LiteralPath $addIns -Recurse -File -Filter '*.addin').Count -eq 0) { throw "Distribution payload has no addin manifests: $addIns" }
    $razorRoot = Join-Path $addIns 'LanguageServices/RazorLanguageServer'
    $razorManifestPath = Join-Path $razorRoot 'razor-language-server.manifest.json'
    if (Test-Path -LiteralPath $razorRoot -PathType Container) {
      if (-not (Test-Path -LiteralPath $razorManifestPath -PathType Leaf)) { throw 'Windows Razor payload is incomplete: manifest is missing.' }
      $razorManifest = Get-Content -LiteralPath $razorManifestPath -Raw | ConvertFrom-Json
      if ($razorManifest.schemaVersion -ne 2) { throw 'Windows Razor payload requires a schema 2 manifest.' }
      foreach ($rid in 'win-x64', 'win-arm64') {
        $entry = $razorManifest.rids.$rid
        if ($null -eq $entry -or $entry.artifactSha256 -notmatch '^[0-9a-fA-F]{64}$') { throw "Windows Razor manifest lacks a valid $rid entry." }
        if ($entry.entryPoint -cne "server/$rid/roslyn-language-server.dll" -or
            $entry.extension -cne "extensions/$rid/Microsoft.VisualStudioCode.RazorExtension.dll" -or
            $entry.designTimeTargets -cne "server/$rid/Targets/Microsoft.CSharpExtension.DesignTime.targets") {
            throw "Windows Razor manifest has incorrect paths for $rid."
        }
        foreach ($path in @("server/$rid/roslyn-language-server.dll", "server/$rid/Targets/Microsoft.CSharpExtension.DesignTime.targets", "extensions/$rid/Microsoft.VisualStudioCode.RazorExtension.dll", "licenses/$rid/ThirdPartyNotices.rtf")) {
            if (-not (Test-Path -LiteralPath (Join-Path $razorRoot $path) -PathType Leaf)) { throw "Windows Razor payload is missing $path" }
        }
      }
    }

    # The WPF designer ships two mutually-exclusive out-of-process hosts - LibreWPF's own
    # portable runtime (Host\) and the genuine Microsoft WPF host that runs against the
    # machine's installed .NET Desktop Runtime (MicrosoftHost\). WpfSurfaceHostClient
    # deliberately refuses to fall back from one to the other at runtime (see
    # WpfSurfaceHostClient.StartAsync/AcquireSharedAsync), so a distribution missing either one
    # would leave that backend's projects unable to open a designer at all - fail the package
    # build now instead of shipping that silently.
    # Checked as .dll, not .exe: out-of-process hosts no longer generate an apphost (UseAppHost=false
    # in Directory.Build.targets) because DesignerHostProcessClient launches them as
    # "dotnet exec <host>.dll". The managed assembly is what actually has to be present.
    $wpfDesignRoot = Join-Path $addIns 'DisplayBindings\WpfDesign'
    foreach ($hostSpec in @(
        @{ SubDir = 'Host';          Exe = 'WpfDesign.SurfaceHost.dll';          Backend = 'LibreWPF' },
        @{ SubDir = 'MicrosoftHost'; Exe = 'MicrosoftWpfDesign.SurfaceHost.dll'; Backend = 'Microsoft WPF' }
    )) {
        $hostExe = Join-Path $wpfDesignRoot "$($hostSpec.SubDir)\$($hostSpec.Exe)"
        if (-not (Test-Path -LiteralPath $hostExe)) {
            throw "Distribution payload is missing the $($hostSpec.Backend) design host: $hostExe. " +
                "Both WPF designer backends must be built and deployed - check that every " +
                "src/AddIns/DisplayBindings/WpfDesign/MicrosoftHost/*.csproj project is referenced " +
                "by OpenDevelop.Mvp.slnx."
        }
    }

    # The Windows Forms designer has its own genuine-Microsoft-framework backend, not referenced by
    # OpenDevelop.Mvp.slnx (WinForms.MicrosoftHost needs the .NET Desktop Runtime). It is built by a
    # dedicated Build-MicrosoftDesignerHosts step, not the normal solution build, so verify its output
    # lands in the payload the same way the WPF check above does - a silent gap here is exactly how
    # this backend went unbuilt/unshipped before.
    $formsDesignerHostExe = Join-Path $addIns 'DisplayBindings\FormsDesigner\MicrosoftHost\MicrosoftFormsDesigner.Host.dll'
    if (-not (Test-Path -LiteralPath $formsDesignerHostExe)) {
        throw "Distribution payload is missing the Microsoft Windows Forms design host: $formsDesignerHostExe. " +
            "Check that Build-MicrosoftDesignerHosts built " +
            "src/AddIns/DisplayBindings/FormsDesigner/MicrosoftHost/Host/MicrosoftFormsDesigner.Host.csproj."
    }
    # Hot Reload is offered only when the matching agent is found beside the IDE, so a missing
    # agent fails no build of its own - it just quietly disables the feature. Check for every one.
    foreach ($hotReloadFile in Get-ExpectedHotReloadFiles) {
        $path = Join-Path $PayloadRoot $hotReloadFile
        if (-not (Test-Path -LiteralPath $path)) {
            throw "Distribution payload is missing a Hot Reload agent file: $path. The WPF designer addin builds and deploys it."
        }
    }

    # PDBs, reference assemblies and foreign native assets are build-time artifacts. Their
    # presence means either an SDK target or the staging copy regressed, and makes the final archive
    # needlessly architecture/OS-agnostic rather than deployable.
    $forbidden = Get-ChildItem -LiteralPath $PayloadRoot -Recurse -File | Where-Object {
        $relative = $_.FullName.Substring($PayloadRoot.Length).Replace('\', '/').ToLowerInvariant()
        # SPDX and notice generation preserves the NuGet package layout under THIRD-PARTY-NOTICES,
        # including its runtimes directories; those are text-only attribution copies, so a notice for
        # another OS is not a foreign native asset. Same scope correction the Linux payload audit
        # already carries. Binaries under the notices tree are still rejected.
        $isNotice = $relative -match '(^|/)third-party-notices/'
        # The device-side Android debug agents are ELF files that ship by design (verify-android-debug-agent.ps1 checks them).
        $isAndroidDebugAgent = $relative -match '^/addins/debugger/android/'
        if ($relative -match $containerDebuggerFile) { return $false }
        ($_.Extension -in '.pdb', '.dylib', '.so', '.lib', '.exp' -and -not ($isAndroidDebugAgent -and $_.Extension -eq '.so')) -or
        $relative -match '/ref/' -or
        # Only the host mirror's own 32-bit tree is dead weight: the one inside an add-in is what
        # the debugger and designers load when the user works on a 32-bit application.
        $relative -match '^/runtimes/win-x86/' -or
        (-not $isNotice -and $relative -match '/runtimes/(linux|unix|osx)')
    }
    if ($forbidden) {
        $sample = ($forbidden | Select-Object -First 12 -ExpandProperty FullName) -join [Environment]::NewLine
        throw "Distribution payload contains build-only or foreign assets:$([Environment]::NewLine)$sample"
    }
}

function Get-SevenZipPath {
    # The Windows images have 7-Zip installed outside PATH; prefer that over a PATH hit so a
    # different 7z on the machine cannot change the archive.
    foreach ($root in $env:ProgramFiles, ${env:ProgramFiles(x86)}) {
        if (-not $root) { continue }
        $candidate = Join-Path $root '7-Zip\7z.exe'
        if (Test-Path -LiteralPath $candidate) { return $candidate }
    }
    $command = Get-Command 7z -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }
    throw 'dist.ps1: 7-Zip is required to build OpenDevelop-win.7z, and no 7z.exe was found in Program Files or PATH.'
}

function Get-ArchiveEntries {
    param([Parameter(Mandatory)][string]$ArchivePath)
    $listing = & (Get-SevenZipPath) l -slt -ba $ArchivePath
    if ($LASTEXITCODE -ne 0) { throw "7-Zip could not list $ArchivePath" }
    return @($listing | Where-Object { $_ -like 'Path = *' } | ForEach-Object { $_.Substring('Path = '.Length).Trim().Replace('\', '/') })
}

function Test-WindowsDistributionArchive {
    param([Parameter(Mandatory)][string]$ArchivePath)

    $entries = Get-ArchiveEntries -ArchivePath $ArchivePath
    $prefix = 'OpenDevelop-win/'
    & (Join-Path $repoRoot 'build/verify-typography-payload.ps1') -Entries $entries -Prefix $prefix
    if (-not ($entries -contains "${prefix}OpenDevelop.dll")) { throw "Archive lacks ${prefix}OpenDevelop.dll: $ArchivePath" }
    foreach ($legalFile in 'LICENSE', 'THIRD-PARTY-NOTICES.md', 'THIRD-PARTY.spdx.json', 'SOURCE-LICENSES/MonoDevelop.AspNetCore-Apache-2.0.txt', 'SOURCE-LICENSES/WpfDesigner-MIT.txt', 'SOURCE-LICENSES/vs-editor-api-MIT.txt', 'SOURCE-LICENSES/Toolkit-for-WPF-Ms-PL.txt', 'SOURCE-LICENSES/OpenMono-OFL.txt', 'SOURCE-LICENSES/OpenMonoNerd-OFL.txt', 'SOURCE-LICENSES/OpenMonoNerd/nerd-fonts.txt', 'THIRD-PARTY-NOTICES/Ghostty/LICENSE', 'THIRD-PARTY-NOTICES/WindowsTerminal/LICENSE', 'THIRD-PARTY-NOTICES/WindowsTerminal/NOTICE.md', 'THIRD-PARTY-NOTICES/SharpDbg-LICENSE.txt', 'THIRD-PARTY-NOTICES/NuGet/NOTICE.md', 'THIRD-PARTY-NOTICES/NuGet/SPDX-Zlib.txt') {
        if (-not ($entries -contains "${prefix}$legalFile")) {
            throw "Archive lacks required legal file ${prefix}${legalFile}: $ArchivePath"
        }
    }
    if (($entries -contains "${prefix}AddIns/BackendBindings/FSharpBinding/fsautocomplete/fsautocomplete.dll") -and
        -not ($entries -contains "${prefix}THIRD-PARTY-NOTICES/FsAutoComplete-LICENSE.md")) {
        throw "Archive ships fsautocomplete without THIRD-PARTY-NOTICES/FsAutoComplete-LICENSE.md: $ArchivePath"
    }
    foreach ($launcherName in 'OpenDevelop.exe', 'OpenDevelopARM64.exe') {
        if (-not ($entries -contains "${prefix}${launcherName}")) {
            throw "Archive is missing the launcher ${launcherName}: $ArchivePath"
        }
    }
    foreach ($companionExtension in '.dll', '.deps.json', '.runtimeconfig.json') {
        $companionPath = "${prefix}OpenDevelop.Bootstrap$companionExtension"
        if (-not ($entries -contains $companionPath)) {
            throw "Archive is missing the launcher's companion file ${companionPath}: $ArchivePath"
        }
    }
    if (-not ($entries | Where-Object { $_ -like "${prefix}AddIns/*.addin" })) { throw "Archive lacks addin manifests: $ArchivePath" }
    # The smoke run launches the packaged app, which writes this manifest with this machine's SDK
    # path. The archive phase removes it again; if it is back, a release would break every
    # SDK-style project on another machine (issue #21).
    $runtimeManifest = "${prefix}SdkResolvers/Microsoft.Build.NuGetSdkResolver/Microsoft.Build.NuGetSdkResolver.xml"
    if ($entries -contains $runtimeManifest) {
        throw "Archive carries a runtime-written SDK resolver manifest ($runtimeManifest): its absolute SDK path only exists on the machine that built it. $ArchivePath"
    }
    # Mirror the designer-host checks in Test-WindowsDistributionPayload - they must survive the
    # staging/archive round-trip, not just be present in the staged payload dir.
    $expected = @(
        "${prefix}AddIns/DisplayBindings/WpfDesign/Host/WpfDesign.SurfaceHost.dll",
        "${prefix}AddIns/DisplayBindings/WpfDesign/MicrosoftHost/MicrosoftWpfDesign.SurfaceHost.dll",
        "${prefix}AddIns/DisplayBindings/FormsDesigner/MicrosoftHost/MicrosoftFormsDesigner.Host.dll"
    )
    $razorPrefix = "${prefix}AddIns/LanguageServices/RazorLanguageServer/"
    if ($entries -contains "${razorPrefix}razor-language-server.manifest.json") {
        $expected += "${razorPrefix}razor-language-server.manifest.json"
        foreach ($rid in 'win-x64', 'win-arm64') {
            foreach ($path in @("server/$rid/roslyn-language-server.dll", "server/$rid/Targets/Microsoft.CSharpExtension.DesignTime.targets", "extensions/$rid/Microsoft.VisualStudioCode.RazorExtension.dll")) {
                $expected += "${razorPrefix}$path"
            }
        }
    }
    foreach ($path in $expected) {
        if (-not ($entries -contains $path)) {
            throw "Archive is missing a designer host: $path ($ArchivePath)"
        }
    }
    foreach ($hotReloadFile in Get-ExpectedHotReloadFiles) {
        $path = $prefix + $hotReloadFile.Replace('\', '/')
        if (-not ($entries -contains $path)) {
            throw "Archive is missing a Hot Reload agent file: $path ($ArchivePath)"
        }
    }
    $forbidden = $entries | Where-Object {
        $name = $_.ToLowerInvariant()
        # Same scope correction as the staged payload: a runtimes directory under
        # THIRD-PARTY-NOTICES is an attribution copy of a package layout, not a foreign binary.
        $isNotice = $name -match '(^|/)third-party-notices/'
        # Same exemption as the staged payload: the device-side Android debug agents are shipped ELF files.
        $isAndroidDebugAgent = $name -match '/addins/debugger/android/'
        if ($name -match $containerDebuggerFile) { return $false }
        $name.EndsWith('.pdb') -or $name.EndsWith('.dylib') -or ($name.EndsWith('.so') -and -not $isAndroidDebugAgent) -or
        $name.EndsWith('.lib') -or $name.EndsWith('.exp') -or
        $name -match '/ref/' -or
        # Same scope as the staged-payload rule: only the payload root's own 32-bit tree.
        $name -match '^opendevelop-win/runtimes/win-x86/' -or
        (-not $isNotice -and $name -match '/runtimes/(linux|unix|osx)')
    }
    if ($forbidden) { throw "Archive contains build-only or foreign assets:$([Environment]::NewLine)$(($forbidden | Select-Object -First 12) -join [Environment]::NewLine)" }
}

# ---------------------------------------------------------------------------------------------
# Shared pipeline (one AnyCPU pass - see Invoke-DistributionPipeline below)
# ---------------------------------------------------------------------------------------------
#
# Restore runs up front inside Invoke-DistributionPipeline with
# -p:ProGpuWpfUseCurrentRuntimeIdentifier=false, so every project's obj/project.assets.json has a
# RID-less target. On Windows this also seeds LibreWPF.Sdk resolution for the AvalonEdit submodule,
# whose own global.json has no "msbuild-sdks" entry and shadows the repo-root one for every project
# beneath it (otherwise MSB4236 "The SDK 'LibreWPF.Sdk' specified could not be found").

# ---------------------------------------------------------------------------------------------
# Platform packaging
# ---------------------------------------------------------------------------------------------

function Copy-AddinSdkIntoPayload {
    <#
      Makes the Addin SDK part of the installed IDE, as the macOS bundle and the Linux payload already
      do (build/macos/build-application-bundle.sh, build/linux/build-application-payload.sh): the SDK
      files under Sdks/OpenDevelop.Addin.Sdk/Sdk and the MSBuild SDK resolver under
      SdkResolvers/OpenDevelop.Addin.SdkResolver, with the resolver manifest. An add-in project that
      says Sdk="OpenDevelop.Addin.Sdk" then builds against the installed IDE, so no SDK is published
      separately (doc/technotes/addin-github-releases.md). The resolver is built with the host
      (SharpDevelop.csproj references it for build order only), so its output must already exist.
    #>
    param(
        [Parameter(Mandatory)][string]$RepoRoot,
        [Parameter(Mandatory)][string]$PayloadRoot,
        [Parameter(Mandatory)][string]$Configuration
    )
    $sdkSource = Join-Path $RepoRoot 'src/SDK/OpenDevelop.Addin.Sdk/Sdk'
    $resolverSource = Join-Path $RepoRoot "src/SDK/OpenDevelop.Addin.SdkResolver/bin/$Configuration/netstandard2.0"
    if (-not (Test-Path -LiteralPath $sdkSource -PathType Container) -or
        -not (Test-Path -LiteralPath (Join-Path $resolverSource 'OpenDevelop.Addin.SdkResolver.dll'))) {
        throw "dist.ps1: the OpenDevelop Addin SDK or its resolver was not built ($resolverSource). Build SharpDevelop.csproj first."
    }
    $sdkTarget = Join-Path $PayloadRoot 'Sdks/OpenDevelop.Addin.Sdk/Sdk'
    $resolverTarget = Join-Path $PayloadRoot 'SdkResolvers/OpenDevelop.Addin.SdkResolver'
    foreach ($target in $sdkTarget, $resolverTarget) {
        if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $target | Out-Null
    }
    Copy-Item -Path (Join-Path $sdkSource '*') -Destination $sdkTarget -Recurse -Force
    Copy-Item -Path (Join-Path $resolverSource '*.dll') -Destination $resolverTarget -Force
    [System.IO.File]::WriteAllText(
        (Join-Path $resolverTarget 'OpenDevelop.Addin.SdkResolver.xml'),
        "<SdkResolver><Path>OpenDevelop.Addin.SdkResolver.dll</Path></SdkResolver>`n")
    Write-HostAssemblyManifest -PayloadRoot $PayloadRoot
}

function Write-HostAssemblyManifest {
    <#
      OpenDevelop.host-assemblies.txt at the application root: the file names of the host's own
      assemblies, which is what the dev build writes from SharpDevelop's TargetDir *.dll. The Addin SDK
      (Sdk.targets) finds it next to Sdks/ in an installed IDE and drops exactly those names from an
      add-in's output, so a package built against the installed IDE carries no second copy of the host.
    #>
    param([Parameter(Mandatory)][string]$PayloadRoot)
    $names = @(Get-ChildItem -LiteralPath $PayloadRoot -File -Filter '*.dll' | ForEach-Object { $_.Name } | Sort-Object -Unique)
    if ($names.Count -eq 0) { throw "dist.ps1: no host assemblies at the root of $PayloadRoot to list." }
    [System.IO.File]::WriteAllText((Join-Path $PayloadRoot 'OpenDevelop.host-assemblies.txt'), (($names -join "`n") + "`n"))
}

function Test-AddinSdkInPayload {
    param([Parameter(Mandatory)][string]$PayloadRoot)
    foreach ($required in @(
        'Sdks/OpenDevelop.Addin.Sdk/Sdk/Sdk.props',
        'Sdks/OpenDevelop.Addin.Sdk/Sdk/Sdk.targets',
        'SdkResolvers/OpenDevelop.Addin.SdkResolver/OpenDevelop.Addin.SdkResolver.dll',
        'SdkResolvers/OpenDevelop.Addin.SdkResolver/OpenDevelop.Addin.SdkResolver.xml',
        'OpenDevelop.host-assemblies.txt')) {
        if (-not (Test-Path -LiteralPath (Join-Path $PayloadRoot $required))) {
            throw "Distribution payload is missing the Addin SDK file '$required' (add-in projects could not use Sdk=""OpenDevelop.Addin.Sdk""): $PayloadRoot"
        }
    }
}

function Test-AddinOwnSdksInPayload {
    <#
      Every MSBuild SDK an add-in ships in its own Sdks/<Name>/ folder (OpenDevelop.Node.Sdk in TypeScriptBinding) must
      reach the payload whole. v6.0.0-rc6 shipped OpenDevelop.Node.Sdk/Sdk empty: the by-name dedup took Sdk.props and
      Sdk.targets for copies of the host's Addin SDK, and no Node project could load. Copies of an SDK the host itself
      carries (Sdks/<Name> at the payload root) are deduplicated on purpose and are not checked.
    #>
    param([Parameter(Mandatory)][string]$PayloadRoot)
    $addInsSource = (Resolve-Path (Join-Path $repoRoot 'AddIns')).Path
    $sdkDirs = @(Get-ChildItem -LiteralPath $addInsSource -Recurse -Directory -Filter 'Sdks' |
        ForEach-Object { Get-ChildItem -LiteralPath $_.FullName -Directory })
    foreach ($sdkDir in $sdkDirs) {
        if (Test-Path -LiteralPath (Join-Path $PayloadRoot "Sdks/$($sdkDir.Name)")) { continue }
        foreach ($file in @(Get-ChildItem -LiteralPath $sdkDir.FullName -Recurse -File)) {
            $relative = $file.FullName.Substring($addInsSource.Length).TrimStart('\', '/')
            if (-not (Test-Path -LiteralPath (Join-Path (Join-Path $PayloadRoot 'AddIns') $relative))) {
                throw "Distribution payload is missing the add-in SDK file 'AddIns/$($relative.Replace('\', '/'))' (projects using that SDK could not load): $PayloadRoot"
            }
        }
    }
}

function RemoveRuntimeWrittenSdkResolverManifest {
    <#
      The app writes SdkResolvers/Microsoft.Build.NuGetSdkResolver/*.xml into its own directory on
      startup, naming the SDK of that machine by absolute path. Packaging copies a publish folder
      that may already carry one, and the smoke phase then launches the packaged app, which writes
      a fresh one - so the archive phase must strip it again or every release ships the build
      machine's SDK path and every SDK-style project load fails elsewhere with "A manifest file
      exists, but the path to the SDK Resolver DLL file could not be found" (issue #21). The
      installed app rewrites the manifest from the local SDK on first launch.
    #>
    param([Parameter(Mandatory)][string]$PayloadRoot)
    $stale = Join-Path $PayloadRoot 'SdkResolvers/Microsoft.Build.NuGetSdkResolver'
    if (Test-Path -LiteralPath $stale) { Remove-Item -LiteralPath $stale -Recurse -Force }
}

function Invoke-MacPayload {
    Write-Host "==> Building framework-dependent .app bundle ($config)..."
    $env:DIST_CONFIG = $config
    # Out-Host for the same reason as Invoke-MacArchive: this function's output is its return value.
    & bash (Join-Path $repoRoot 'build/macos/build-application-bundle.sh') | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "build-application-bundle.sh exited with code $LASTEXITCODE" }
    Write-DistributionLegalFiles -Destination (Join-Path $repoRoot 'OpenDevelop.app/Contents/Resources/app')
    Test-DistributionLegalFiles -Destination (Join-Path $repoRoot 'OpenDevelop.app/Contents/Resources/app')

    # Same as the Windows payload: out-of-process hosts resolve only from their own deps.json,
    # which declares some packages (System.Windows.Extensions, ...) only under runtimes/win.
    # Without the patch the host cannot load them on macOS even though the file is present.
    $bundleAddIns = Join-Path $repoRoot 'OpenDevelop.app/Contents/Resources/app/AddIns'
    # `dotnet nuget locals global-packages --list` is process startup plus SDK resolution. All
    # child manifests use the same cache, so resolve it once rather than repeating it for every
    # out-of-process host manifest in the bundle.
    $nugetPackageRoot = Get-NuGetGlobalPackages
    $childDepsPaths = @(Get-ChildItem -LiteralPath $bundleAddIns -Recurse -File -Filter '*.deps.json' | Where-Object {
        Test-Path -LiteralPath ($_.FullName -replace '\.deps\.json$', '.runtimeconfig.json')
    } | ForEach-Object FullName)
    if ($childDepsPaths.Count -gt 0) {
        & $patchScript -DepsPath $childDepsPaths -NugetPackageRoot $nugetPackageRoot -Quiet
    }
    # Dependency manifest patching can replace runtime DLLs inside child-host folders. Run the
    # byte-identical-file pass afterwards so those copies do not undo the bundle's space saving.
    & bash (Join-Path $repoRoot 'build/macos/deduplicate-runtime-files.sh') (Join-Path $repoRoot 'OpenDevelop.app/Contents/Resources/app') | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "deduplicate-runtime-files.sh exited with code $LASTEXITCODE" }

    & (Join-Path $repoRoot 'build/verify-own-process-closure.ps1') $bundleAddIns
    Test-AddinOwnSdksInPayload -PayloadRoot (Join-Path $repoRoot 'OpenDevelop.app/Contents/Resources/app')

    # Hot Reload is offered only when its addin finds the agent beside itself, so a missing agent
    # fails no build of its own - it just quietly disables the feature. Check for every one.
    foreach ($hotReloadFile in Get-ExpectedHotReloadFiles) {
        if (-not (Test-Path -LiteralPath (Join-Path $repoRoot "OpenDevelop.app/Contents/Resources/app/$hotReloadFile"))) {
            throw "App bundle is missing a Hot Reload agent file: $hotReloadFile. The WPF designer addin builds and deploys it."
        }
    }
    return (Join-Path $repoRoot 'OpenDevelop.app')
}

function Invoke-MacSmoke {
    Write-Host '==> Smoke-testing packaged app...'
    Test-PackagedAppStartup -FilePath $dotnet -ArgumentList @((Join-Path $repoRoot 'OpenDevelop.app/Contents/Resources/app/OpenDevelop.dll'))
}

function Invoke-MacArchive {
    Write-Host '==> Building .dmg...'
    RemoveRuntimeWrittenSdkResolverManifest -PayloadRoot (Join-Path $repoRoot 'OpenDevelop.app/Contents/Resources/app')
    Test-DistributionLegalFiles -Destination (Join-Path $repoRoot 'OpenDevelop.app/Contents/Resources/app')
    Push-Location $repoRoot
    try {
        # Out-Host: this function's pipeline output is its return value ($artifact), so without it
        # the script's progress and retry lines were swallowed - a failure showed only hdiutil's
        # final stderr line - and $artifact became those lines plus the .dmg path.
        $sign = Join-Path $repoRoot 'build/macos/sign-application.ps1'
        if ($env:OD_MAC_SIGN_TEAM) { & $sign -Application OpenDevelop.app -Team $env:OD_MAC_SIGN_TEAM | Out-Host }
        & bash (Join-Path $repoRoot 'build/macos/build-dmg.sh') OpenDevelop.app OpenDevelop-macos.dmg | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "build-dmg.sh exited with code $LASTEXITCODE" }
        if ($env:OD_MAC_SIGN_TEAM) { & $sign -DiskImage OpenDevelop-macos.dmg -Team $env:OD_MAC_SIGN_TEAM -NotaryProfile $env:OD_MAC_NOTARY_PROFILE | Out-Host }
        else { Write-Warning 'The disk image is not signed: set OD_MAC_SIGN_TEAM and OD_MAC_NOTARY_PROFILE for a release (build/macos/sign-application.ps1).' }
    }
    finally {
        Pop-Location
    }

    return (Join-Path $repoRoot 'OpenDevelop-macos.dmg')
}

function Test-LinuxDistributionPayload {
    param([Parameter(Mandatory)][string]$PayloadRoot)

    $app = Join-Path $PayloadRoot 'OpenDevelop.dll'
    if (-not (Test-Path -LiteralPath $app)) { throw "Linux distribution payload has no OpenDevelop.dll: $PayloadRoot" }
    Test-DistributionLegalFiles -Destination $PayloadRoot

    # The Addin SDK and the host assembly list it trims against (build-application-payload.sh).
    foreach ($required in 'Sdks/OpenDevelop.Addin.Sdk/Sdk/Sdk.targets', 'SdkResolvers/OpenDevelop.Addin.SdkResolver/OpenDevelop.Addin.SdkResolver.dll', 'OpenDevelop.host-assemblies.txt') {
        if (-not (Test-Path -LiteralPath (Join-Path $PayloadRoot $required))) { throw "Linux distribution payload is missing the Addin SDK file '$required': $PayloadRoot" }
    }
    Test-AddinOwnSdksInPayload -PayloadRoot $PayloadRoot
    if (-not (Select-String -LiteralPath (Join-Path $PayloadRoot 'OpenDevelop.host-assemblies.txt') -Pattern '^ICSharpCode\.SharpDevelop\.dll$' -Quiet)) {
        throw "Linux distribution payload's OpenDevelop.host-assemblies.txt does not list ICSharpCode.SharpDevelop.dll: $PayloadRoot"
    }

    $addIns = Join-Path $PayloadRoot 'AddIns'
    if (-not (Test-Path -LiteralPath $addIns)) { throw "Linux distribution payload has no AddIns directory: $PayloadRoot" }
    if (@(Get-ChildItem -LiteralPath $addIns -Recurse -File -Filter '*.addin').Count -eq 0) {
        throw "Linux distribution payload has no addin manifests: $addIns"
    }

    # Linux supports the portable LibreWPF design host. The genuine Microsoft WPF host targets the
    # Windows Desktop Runtime and therefore cannot run on Linux; making its absence explicit
    # prevents a later staging change from silently advertising a backend the payload cannot use.
    $portableWpfHost = Join-Path $addIns 'DisplayBindings/WpfDesign/Host/WpfDesign.SurfaceHost.dll'
    if (-not (Test-Path -LiteralPath $portableWpfHost)) {
        throw "Linux distribution payload is missing the LibreWPF design host: $portableWpfHost"
    }
    $microsoftWpfHost = Join-Path $addIns 'DisplayBindings/WpfDesign/MicrosoftHost/MicrosoftWpfDesign.SurfaceHost.dll'
    if (Test-Path -LiteralPath $microsoftWpfHost) {
        throw "Linux distribution payload includes the Windows-only Microsoft WPF design host: $microsoftWpfHost"
    }

    # The regular Package Management addin is portable. Its legacy embedded-PowerShell Cmdlets
    # closure brings Microsoft System.Drawing.Common, which is incompatible with LibreWinForms'
    # ProGPU fork. The supported Linux console is a pwsh session hosted by Terminal, so this old
    # assembly is intentionally excluded from Linux distributions.
    $packageManagement = Join-Path $addIns 'Misc/PackageManagement/PackageManagement.dll'
    if (-not (Test-Path -LiteralPath $packageManagement)) {
        throw "Linux distribution payload is missing the Package Management addin: $packageManagement"
    }
    $legacyCmdlets = Join-Path $addIns 'Misc/PackageManagement/PackageManagement.Cmdlets.dll'
    if (Test-Path -LiteralPath $legacyCmdlets) {
        throw "Linux distribution payload includes Windows PowerShell 2 Cmdlets: $legacyCmdlets"
    }

    # Link-time inputs and the macOS input helper are not runtime assets. The macOS bundle already
    # deletes them; on Linux the AddIn build copied CliclickSharp into every addin folder and the
    # publish root (51 files, 172 MB raw) before this check existed.
    $unshippable = Get-ChildItem -LiteralPath $PayloadRoot -Recurse -File | Where-Object {
        $_.Extension -in '.lib', '.exp' -or $_.Name -like 'CliclickSharp*'
    }
    if ($unshippable) {
        throw "Linux distribution payload contains link-time or macOS-only assets:$([Environment]::NewLine)$(($unshippable | Select-Object -First 8 -ExpandProperty FullName) -join [Environment]::NewLine)"
    }
    # 32-bit ARM is none of the two supported Linux architectures; the RID-less publish still
    # carries its native tree and it must not reach either archive.
    $wrongArm = Get-ChildItem -LiteralPath $PayloadRoot -Recurse -Directory -Filter 'linux-arm' -ErrorAction SilentlyContinue
    if ($wrongArm) {
        throw "Linux distribution payload contains 32-bit ARM native assets: $($wrongArm[0].FullName)"
    }
}

# ---------------------------------------------------------------------------------------------
# Shared managed closure for the out-of-process hosts
# ---------------------------------------------------------------------------------------------

function Test-IsDesignerHostDeps {
    <#
      Only a directory Designer.Remote starts as its own application is eligible, because only that
      launch passes --additionalprobingpath (DesignerHostLaunchSpec). A deps.json alone does not
      qualify: an in-process add-in's manifest describes a directory loaded into THIS process,
      whose probing path is fixed at start-up, and deleting files there breaks the add-in.
    #>
    param([Parameter(Mandatory)][string]$DepsPath, [Parameter(Mandatory)][string]$PayloadRoot)
    $directory = Split-Path -Parent $DepsPath
    $relative = $directory.Substring($PayloadRoot.Length).Replace('\', '/')
    if (-not ($relative -match '/MicrosoftHost(/|$)' -or $relative -match '/Host$')) { return $false }
    $runtimeConfig = $DepsPath.Substring(0, $DepsPath.Length - '.deps.json'.Length) + '.runtimeconfig.json'
    return Test-Path -LiteralPath $runtimeConfig
}

function Get-ManagedDepsAsset {
    param([Parameter(Mandatory)][string]$DepsPath)
    $manifest = Get-Content -LiteralPath $DepsPath -Raw | ConvertFrom-Json -AsHashtable
    if ($manifest -isnot [hashtable] -or -not $manifest['targets']) { return }
    foreach ($librarySet in $manifest['targets'].Values) {
        if ($librarySet -isnot [hashtable]) { continue }
        foreach ($library in $librarySet.Keys) {
            $body = $librarySet[$library]
            if ($body -isnot [hashtable]) { continue }
            foreach ($section in 'runtime', 'resources') {
                $assets = $body[$section]
                if ($assets -isnot [hashtable]) { continue }
                foreach ($asset in $assets.Keys) {
                    [pscustomobject]@{ Library = $library; Asset = $asset }
                }
            }
        }
    }
}

function Resolve-ManagedAssetPath {
    <#
      hostpolicy resolves a deps asset to <app base>/<asset>, and to the file name copied flat
      beside the host when the package layout is not preserved. Satellite resources keep their
      culture folder, so <culture>/<file> is the third shape a payload can hold.
    #>
    param([Parameter(Mandatory)][string]$Directory, [Parameter(Mandatory)][string]$Asset)
    $candidates = @(
        (Join-Path $Directory $Asset),
        (Join-Path $Directory (Split-Path -Leaf $Asset))
    )
    $parts = $Asset -split '[\\/]'
    if ($parts.Count -ge 2) {
        $candidates += (Join-Path $Directory (Join-Path $parts[-2] $parts[-1]))
    }
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }
    return $null
}

function Share-ManagedPayloadAssets {
    <#
      Every out-of-process host is its own application with its own deps.json, so the build gives
      it a private copy of the whole shared dependency closure: 1535 MB of the v5.7.0 Windows
      payload was byte-identical copies, and 272 MB of it belongs to files this step can move.

      Windows only: a ZIP and a 7z have no hardlink entry, so the tar.xz payload's Linux copy is
      already free (build/linux/deduplicate-runtime-files.sh collapses it into shared
      inodes). Sharing there would only add store copies.

      hostpolicy falls back to an additional probing path for a deps asset that is missing from
      the app base, expecting <library>/<version>/<asset path as written in deps>. Libraries that
      more than one host carries move there once and the other copies go away; the launch spec
      passes the path to the child (absolute - a relative one resolves against the child's
      working directory, which nothing controls).

      The payload root keeps its own flat closure on purpose: it is started by the user's command
      line ('dotnet OpenDevelop.dll'), which cannot know an absolute probing path.
    #>
    param([Parameter(Mandatory)][string]$PayloadRoot, [Parameter(Mandatory)][string]$RootDepsName)

    # Off by default: the packaged designer host cannot yet resolve a shared assembly
    # ('ICSharpCode.Designer.Remote' was not found with the probing path in place), so a payload
    # that uses this must prove the designer journeys first. The mechanism stays here, behind an
    # explicit opt-in, until that resolution is fixed and verified.
    if ($env:OD_SHARE_MANAGED_CLOSURE -ne '1') {
        Write-Host '    shared closure: disabled (set OD_SHARE_MANAGED_CLOSURE=1 to enable)'
        return @()
    }

    $rootDepsPath = Join-Path $PayloadRoot $RootDepsName
    $copies = [System.Collections.Generic.List[object]]::new()
    foreach ($deps in Get-ChildItem -LiteralPath $PayloadRoot -Recurse -File -Filter '*.deps.json') {
        if ($deps.FullName -eq $rootDepsPath) { continue }
        if (-not (Test-IsDesignerHostDeps -DepsPath $deps.FullName -PayloadRoot $PayloadRoot)) { continue }
        foreach ($asset in Get-ManagedDepsAsset -DepsPath $deps.FullName) {
            $path = Resolve-ManagedAssetPath -Directory $deps.DirectoryName -Asset $asset.Asset
            if ($null -eq $path) { continue }
            $copies.Add([pscustomobject]@{
                StoreRelative = ($asset.Library + '/' + $asset.Asset).Replace('\', '/')
                Path          = $path
                Hash          = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
            })
        }
    }

    # One physical file name can be declared by several library identities in one directory - the
    # same assembly shipped as an implementation (Version=5.7.1.0) and, under a different library
    # id, as a reference assembly (Version=5.7.0.0). Sharing one of them deletes the other copy's
    # bytes and leaves whatever survived, which is how the packaged WPF designer ended up loading a
    # reference assembly and failing with "could not load ICSharpCode.Designer.Remote". A name that
    # resolves to more than one content hash in the same directory is never shared.
    $ambiguous = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($byDirectory in ($copies | Group-Object { Split-Path -Parent $_.Path })) {
        foreach ($byName in ($byDirectory.Group | Group-Object { Split-Path -Leaf $_.Path })) {
            if (@($byName.Group.Hash | Sort-Object -Unique).Count -gt 1) {
                [void]$ambiguous.Add($byName.Group[0].Path)
            }
        }
    }
    $copies = @($copies | Where-Object { -not $ambiguous.Contains($_.Path) })

    # The same library identity can resolve to different bytes in different hosts - one host ships
    # the implementation of an assembly, another ships the reference assembly of the same package -
    # and the store path is the identity, so it can hold only one of them. The copy that loses is
    # then loaded where the other is required: the packaged WPF designer died with
    # "Could not load file or assembly 'ICSharpCode.Designer.Remote, Version=5.7.1.0'" even though
    # every probe path existed and the identity count was unchanged, because the first host seen
    # (directory enumeration order, which MSBuild's parallel AddIn builds do not stabilise) had
    # put its copy in the store for both identities. An identity that resolves to more than one
    # content hash is therefore never shared: every host keeps its own copy, which is always right.
    $hashesByIdentity = @{}
    foreach ($copy in $copies) {
        if (-not $hashesByIdentity.ContainsKey($copy.StoreRelative)) {
            $hashesByIdentity[$copy.StoreRelative] = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
        }
        [void]$hashesByIdentity[$copy.StoreRelative].Add($copy.Hash)
    }
    $conflictingIdentities = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($identity in $hashesByIdentity.Keys) {
        if ($hashesByIdentity[$identity].Count -gt 1) {
            [void]$conflictingIdentities.Add($identity)
        }
    }
    if ($conflictingIdentities.Count -gt 0) {
        $copies = @($copies | Where-Object { -not $conflictingIdentities.Contains($_.StoreRelative) })
        Write-Host ("    shared closure: keeping {0} file(s) whose library identity has more than one content across hosts" -f $conflictingIdentities.Count)
    }

    # path -> every library identity that resolves to it, computed once (scanning the copy list
    # inside the loop would be quadratic over a payload with thousands of assets).
    $identitiesByPath = @{}
    foreach ($copy in $copies) {
        if (-not $identitiesByPath.ContainsKey($copy.Path)) {
            $identitiesByPath[$copy.Path] = [System.Collections.Generic.List[string]]::new()
        }
        if (-not $identitiesByPath[$copy.Path].Contains($copy.StoreRelative)) {
            $identitiesByPath[$copy.Path].Add($copy.StoreRelative)
        }
    }

    $storeRoot = Join-Path $PayloadRoot 'shared/managed'
    $sharedIdentities = [System.Collections.Generic.List[string]]::new()
    $sharedLibraries = 0
    $storedBytes = 0L
    $removedBytes = 0L
    foreach ($hashGroup in ($copies | Group-Object Hash)) {
        $paths = $hashGroup.Group | Group-Object Path
        if ($paths.Count -lt 2) { continue }
        # The same bytes can be declared under several library identities (one assembly at two
        # versions, or a package asset and a flat copy), and every one of them needs its own
        # probe path once the files are gone.
        foreach ($path in $paths) {
            $file = $path.Group[0].Path
            # Every identity that maps to this file needs its own probe path: one host can declare
            # the same assembly under two library ids (implementation and reference), and another
            # host only one of them. Building the store from the identities of the hash group left
            # an identity without a file once the copies were gone.
            foreach ($identity in ($identitiesByPath[$file] | Sort-Object -Unique)) {
                $target = Join-Path $storeRoot $identity
                if (-not $sharedIdentities.Contains($identity)) { $sharedIdentities.Add($identity) }
                if (Test-Path -LiteralPath $target -PathType Leaf) { continue }
                New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
                Copy-Item -LiteralPath $file -Destination $target
                $storedBytes += (Get-Item -LiteralPath $target).Length
                $sharedLibraries++
            }
            $removedBytes += (Get-Item -LiteralPath $file).Length
            Remove-Item -LiteralPath $file -Force
        }
    }
    if ($sharedLibraries -gt 0) {
        Write-Host ("    shared closure: {0} probe paths in {1:N1} MB, {2:N1} MB of host copies removed" -f $sharedLibraries, ($storedBytes / 1MB), ($removedBytes / 1MB))
    }
    return @($sharedIdentities)
}

function Test-SharedManagedPayload {
    <#
      Static proof for what sharing removed: every probe path it created must exist, because the
      per-host copy is gone and hostpolicy will look here. Declared assets that no host ever
      carried are not this check's business - the payload has always had those (a WinForms host's
      deps names WPF assemblies it does not ship) and they are not resolvable either way.
    #>
    param([Parameter(Mandatory)][string]$PayloadRoot, [string[]]$SharedIdentities = @())

    $storeRoot = Join-Path $PayloadRoot 'shared/managed'
    $missing = [System.Collections.Generic.List[string]]::new()
    foreach ($identity in $SharedIdentities) {
        $probePath = Join-Path $storeRoot $identity
        if (-not (Test-Path -LiteralPath $probePath -PathType Leaf)) {
            $missing.Add($identity)
        }
    }
    if ($missing.Count -gt 0) {
        throw "Shared closure is missing probe paths the hosts now depend on:$([Environment]::NewLine)$(($missing | Select-Object -First 10) -join [Environment]::NewLine)"
    }
}

function Remove-LinkTimeDepsAssets {
    param([Parameter(Mandatory)][string]$PayloadRoot)
# Deleting the files is not enough: hostpolicy validates every asset a deps manifest names and
# refuses to start when one is missing. A designer host died with "an assembly specified in
# WpfDesign.SurfaceHost.deps.json was not found: progpu_native_compression.lib", because the
# package declares its link-time inputs as native assets. Nothing loads them at run time, so
# remove the entries from every manifest as well.
$strippedManifests = 0
foreach ($manifestFile in Get-ChildItem -LiteralPath $payloadRoot -Recurse -File -Filter '*.deps.json') {
    $manifest = Get-Content -LiteralPath $manifestFile.FullName -Raw | ConvertFrom-Json -AsHashtable
    if ($manifest -isnot [hashtable] -or -not $manifest['targets']) { continue }
    $changed = $false
    foreach ($librarySet in $manifest['targets'].Values) {
        if ($librarySet -isnot [hashtable]) { continue }
        foreach ($library in $librarySet.Values) {
            if ($library -isnot [hashtable]) { continue }
            foreach ($section in 'runtime', 'native', 'runtimeTargets') {
                $assets = $library[$section]
                if ($assets -isnot [hashtable]) { continue }
                foreach ($asset in @($assets.Keys)) {
                    if ($asset -match '\.(lib|exp)$') { $assets.Remove($asset); $changed = $true }
                }
            }
        }
    }
    if ($changed) {
        $manifest | ConvertTo-Json -Depth 64 | Set-Content -LiteralPath $manifestFile.FullName -Encoding utf8NoBOM
        $strippedManifests++
    }
}
if ($strippedManifests -gt 0) { Write-Host "    link-time inputs: stripped from $strippedManifests dependency manifests" }
}

function Invoke-LinuxPayload {
    Assert-HostPublished
    $env:DIST_CONFIG = $config; $env:DIST_LINUX_RID = $linuxRid
    & bash (Join-Path $repoRoot 'build/linux/build-application-payload.sh') | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "build-application-payload.sh exited with code $LASTEXITCODE" }
    Write-DistributionLegalFiles -Destination $payloadRoot
    Remove-LinkTimeDepsAssets -PayloadRoot $payloadRoot
    Test-LinuxDistributionPayload -PayloadRoot $payloadRoot
    & (Join-Path $repoRoot 'build/verify-own-process-closure.ps1') (Join-Path $payloadRoot 'AddIns')
    & (Join-Path $repoRoot '.github/ci/verify-bitness.ps1') -Platform $linuxRid -PayloadRoot $payloadRoot -PayloadOnly
    return $payloadRoot
}
function Invoke-LinuxSmoke { Test-PackagedAppStartup -FilePath $dotnet -ArgumentList @((Join-Path $payloadRoot 'OpenDevelop.dll')) -WorkingDirectory $payloadRoot }

function Test-LinuxDistributionArchive {
    param([Parameter(Mandatory)][string]$ArchivePath)

    $entries = @(& tar -tf $ArchivePath)
    if ($LASTEXITCODE -ne 0) { throw "tar could not list the Linux archive: $ArchivePath" }
    $prefix = (Split-Path -Leaf $payloadRoot) + '/'
    & (Join-Path $repoRoot 'build/verify-typography-payload.ps1') -Entries $entries -Prefix $prefix
    if (-not ($entries -contains "${prefix}OpenDevelop.dll")) {
        throw "Linux archive lacks ${prefix}OpenDevelop.dll: $ArchivePath"
    }
    if (-not ($entries | Where-Object { $_ -like "${prefix}AddIns/*.addin" })) {
        throw "Linux archive lacks addin manifests: $ArchivePath"
    }
    # The smoke phase launches the packaged app, which writes this manifest with this machine's SDK
    # path; the archive phase removes it again. If it is back, every SDK-style project on another
    # machine fails to load (issue #21).
    $runtimeManifest = "${prefix}SdkResolvers/Microsoft.Build.NuGetSdkResolver/Microsoft.Build.NuGetSdkResolver.xml"
    if ($entries -contains $runtimeManifest) {
        throw "Linux archive carries a runtime-written SDK resolver manifest ($runtimeManifest): its absolute SDK path only exists on the machine that built it. $ArchivePath"
    }
    # The same rules the staged payload is validated against, re-checked on the archive: tar would
    # happily carry a stale copy that a later payload phase re-introduced.
    $forbidden = $entries | Where-Object {
        $_.EndsWith('.pdb') -or $_.EndsWith('.lib') -or $_.EndsWith('.exp') -or
        $_ -match '(^|/)CliclickSharp' -or
        $_ -match '/runtimes/linux-arm/'
    }
    if ($forbidden) {
        throw "Linux archive contains build-only or foreign assets:$([Environment]::NewLine)$(($forbidden | Select-Object -First 8) -join [Environment]::NewLine)"
    }
}

function Invoke-LinuxArchive {
    Write-Host '==> Building .tar.xz...'
    RemoveRuntimeWrittenSdkResolverManifest -PayloadRoot $payloadRoot
    Remove-Item -LiteralPath $archivePath -Force -ErrorAction SilentlyContinue

    # Byte-identical files - one dependency closure copied into the app base and into every child
    # host - are hardlinked first: tar records a hardlink as a name-only entry, so the duplicate
    # costs a few bytes instead of its full size. A ZIP cannot express that, which is why a payload
    # of 1360 MB (504 MB once duplicates are collapsed) produced a 498 MB archive.
    & bash (Join-Path $repoRoot 'build/linux/deduplicate-runtime-files.sh') $payloadRoot | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "deduplicate-runtime-files.sh exited with code $LASTEXITCODE" }

    Push-Location $repoRoot
    try {
        # xz -9e (LZMA2) measured 26% smaller than `zip -9` on this payload's assemblies.
        & bash (Join-Path $repoRoot 'build/linux/build-application-archive.sh') (Split-Path -Leaf $payloadRoot) $archivePath | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "build-application-archive.sh exited with code $LASTEXITCODE" }
    }
    finally {
        Pop-Location
    }
    Test-LinuxDistributionArchive -ArchivePath $archivePath
    return $archivePath
}

function Invoke-WindowsPayload {
    <#
      Assembles OpenDevelop-win/ from artifacts that ALREADY exist on disk: the host publish
      output and the built AddIns/ tree. It compiles nothing except the launchers, so it is the
      cheap phase to re-run after rebuilding one AddIn with ./build.ps1 - and doing that is
      strictly better than hand-copying a DLL into the payload, because the by-name dedup and the
      out-of-process-host exemptions below are applied consistently every time.
    #>
    Assert-HostPublished

    Write-Host "==> Assembling the platform-neutral distribution payload ($config)..."
    # Keep the exact-clean-output contract without needlessly deleting and re-copying an unchanged
    # host publish closure. data/ and AddIns/ have different authoritative sources and are synced
    # below, so exclude them here instead of purging/recreating thousands of unchanged files.
    $payloadStepStopwatch = [System.Diagnostics.Stopwatch]::StartNew()
    # The app writes SdkResolvers\Microsoft.Build.NuGetSdkResolver\*.xml at startup, naming the SDK of
    # whatever machine it ran on by absolute path. A publish folder that has been launched once -
    # which a build machine's does - therefore carries a manifest that is wrong everywhere else, and
    # shipping it makes every SDK-style project load fail with "A manifest file exists, but the path
    # to the SDK Resolver DLL file could not be found". v5.6.3 shipped exactly that (the CI runner's
    # C:\Program Files\dotnet\sdk\10.0.401). Only that resolver is dropped: the app rewrites it from the
    # local SDK on first launch, while SdkResolvers/ may legitimately carry packaged resolvers such as
    # OpenDevelop.Addin.SdkResolver, which the macOS bundle and Linux payload both ship.
    $staleResolvers = Join-Path $payloadRoot 'SdkResolvers/Microsoft.Build.NuGetSdkResolver'
    if (Test-Path -LiteralPath $staleResolvers) { Remove-Item -LiteralPath $staleResolvers -Recurse -Force }
    Sync-WindowsDirectoryMirror -Source $publishDir -Destination $payloadRoot -Description 'host publish into Windows payload' `
        -ExcludeDirectories @('AddIns', 'data', 'Microsoft.Build.NuGetSdkResolver') `
        -ExcludeFiles @('OpenDevelop.exe', 'OpenDevelopARM64.exe', 'OpenDevelop.Bootstrap.dll', 'OpenDevelop.Bootstrap.deps.json', 'OpenDevelop.Bootstrap.runtimeconfig.json')
    if (Test-Path -LiteralPath $staleResolvers) {
        throw "dist.ps1: the Windows payload still carries $staleResolvers after the host mirror. " +
              "The app writes that manifest at runtime, naming one machine's SDK by absolute path, so shipping it breaks every SDK-style project on any other machine (issue #21)."
    }
    Write-DistributionStepElapsed $payloadStepStopwatch 'host mirror'

    # `dotnet publish` may preserve symbol/reference files from a Debug (and occasionally a
    # cached Release) build. They are neither loaded by the framework-dependent app nor useful
    # to an end user, but previously dominated the Windows archive. Do this in staging so the
    # verified publish directory remains available for diagnostics and incremental builds.
    $hostBuildOnlyFiles = Get-ChildItem -LiteralPath $payloadRoot -Recurse -File | Where-Object {
        $relative = $_.FullName.Substring($payloadRoot.Length).Replace('\', '/').ToLowerInvariant()
        $_.Extension -eq '.pdb' -or $relative -match '/ref/' -or
        ($_.Extension -eq '.xml' -and (Test-Path -LiteralPath (Join-Path $_.DirectoryName "$($_.BaseName).dll")))
    }
    Remove-Item -LiteralPath $hostBuildOnlyFiles.FullName -Force -ErrorAction SilentlyContinue
    $hostReferenceDirs = Get-ChildItem -LiteralPath $payloadRoot -Recurse -Directory -Filter ref -ErrorAction SilentlyContinue
    foreach ($referenceDir in $hostReferenceDirs) { Remove-Item -LiteralPath $referenceDir.FullName -Recurse -Force }
    if (Test-WindowsLaunchersCurrent -RepoRoot $repoRoot -PayloadRoot $payloadRoot) {
        Write-Host '==> Reusing current Windows launchers (inputs unchanged)...'
    }
    else {
        Write-Host '==> Building launchers (one native apphost per Windows architecture)...'
        Build-Launchers -RepoRoot $repoRoot -DotNet $dotnet -Configuration $config -PayloadRoot $payloadRoot
    }
    Write-DistributionStepElapsed $payloadStepStopwatch 'host cleanup and launchers'

    # A RID-less publish carries EVERY platform's native tree (linux/osx/unix) as well as Windows.
    # The other platforms are dead weight in the Windows package, so drop everything except the
    # RIDs this payload can actually launch: the launchers are x64 and ARM64 only, and both RIDs'
    # native trees are required because one payload serves both. win-x86 comes from the RID-less
    # publish and no 32-bit process is ever started from this tree.
    $keptWindowsRids = @('win', 'win-x64', 'win-arm64')
    foreach ($runtimesDir in Get-ChildItem -LiteralPath $payloadRoot -Recurse -Directory -Filter 'runtimes' -ErrorAction SilentlyContinue) {
        foreach ($ridDir in Get-ChildItem -LiteralPath $runtimesDir.FullName -Directory -ErrorAction SilentlyContinue) {
            if ($keptWindowsRids -contains $ridDir.Name) { continue }
            Remove-Item -LiteralPath $ridDir.FullName -Recurse -Force
        }
    }

    Write-DistributionStepElapsed $payloadStepStopwatch 'runtime pruning'

    # OpenDevelop locates its addins and data at runtime by walking UP from the executable looking
    # for data/resources/languages/LanguageDefinition.xml (SharpDevelopMain.FindApplicationRootPath),
    # then loading *.addin from <root>/AddIns. The payload must therefore contain data/ and AddIns/
    # next to the executable so the walk resolves on the first step.
    Sync-WindowsDirectoryMirror -Source (Join-Path $repoRoot 'data') -Destination (Join-Path $payloadRoot 'data') -Description 'data into Windows payload'
    Write-DistributionLegalFiles -Destination $payloadRoot
    Write-DistributionStepElapsed $payloadStepStopwatch 'data mirror'
    Copy-AddinSdkIntoPayload -RepoRoot $repoRoot -PayloadRoot $payloadRoot -Configuration $config
    Write-DistributionStepElapsed $payloadStepStopwatch 'Addin SDK'


    # AddIn build outputs carry their full dependency closures. Anything already supplied by the
    # published host resolves from the application base directory, so skip those files by name
    # instead of copying ~2 GB and pruning afterwards. This also keeps stale XML docs, satellite
    # resources and native helpers from an old developer build out of the payload. The incremental
    # payload path intentionally retains AddIns/ and data/ across runs, so they must not contribute
    # names here: only the host-owned part of the payload is eligible for copy-local de-duplication.
    $hostFiles = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    Get-ChildItem -LiteralPath $payloadRoot -Recurse -File | ForEach-Object {
        $relative = $_.FullName.Substring($payloadRoot.Length).TrimStart('\', '/').Replace('\', '/')
        if (-not ($relative.StartsWith('AddIns/', [System.StringComparison]::OrdinalIgnoreCase) -or
                  $relative.StartsWith('data/', [System.StringComparison]::OrdinalIgnoreCase))) {
            [void]$hostFiles.Add($_.Name)
        }
    }

    $addInsSource = (Resolve-Path (Join-Path $repoRoot 'AddIns')).Path
    $addInsTarget = Join-Path $payloadRoot 'AddIns'

    # OpenDevelopAddinKind=OutOfProcessHost projects (WinForms/WPF design-surface hosts) run
    # as their own separate "dotnet exec" child process with its own working directory - unlike an
    # InProcess addin, they cannot resolve a same-named dependency from files sitting beside the
    # app dll, so the by-name dedup below must not strip files out of their deployment folders.
    # Missing this once (FormsDesigner's Host\ folder losing PresentationFramework.dll, every
    # ProGPU.*.dll, System.Windows.Forms.dll, ...) made the WinForms designer's child host crash
    # before completing its handshake, surfacing only as an opaque
    # "System.TimeoutException: The operation has timed out" with no further detail. Keep this in
    # sync with each OutOfProcessHost project's own DeployToAddIns destination.
    $outOfProcessHostDirs = @(
        'DisplayBindings\FormsDesigner\Host',
        'DisplayBindings\FormsDesigner\MicrosoftHost',
        'DisplayBindings\WpfDesign\Host',
        'DisplayBindings\WpfDesign\MicrosoftHost',
        'LanguageServices\XamlLanguageServer.Wpf',
        'LanguageServices\LibreWpfXamlLanguageServer'
    )

    # The same holds for any other program that runs as its own process from an addin folder, e.g.
    # the SharpDbg.Cli debug adapter beside the in-process Debugger addin: stripping its
    # ICSharpCode.Decompiler/Microsoft.CodeAnalysis/Newtonsoft.Json (all also in the host) made it
    # exit with code 1 and no output, so every debug session "stopped" as soon as it started. A
    # *.runtimeconfig.json marks such a program; keep exactly the assets its deps.json lists, both
    # the managed ones and the per-RID native ones it has to load for itself.
    # Project references also copy-local stray OpenDevelop/MSBuild/Roslyn.Host runtimeconfigs into
    # in-process addin folders; those programs are host files and run from the payload root, so
    # they are skipped - honouring them would duplicate the host's whole closure into each folder.
    $ownProcessDependencies = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($runtimeConfig in Get-ChildItem -LiteralPath $addInsSource -Recurse -File -Filter '*.runtimeconfig.json') {
        $appDir = $runtimeConfig.DirectoryName
        $appName = $runtimeConfig.Name -replace '\.runtimeconfig\.json$', ''
        # A stray copy has no program beside it (FormsDesigner\ carries Host\'s runtimeconfig and would
        # otherwise pull 119 host files into the in-process addin folder)
        if ($hostFiles.Contains("$appName.dll") -or -not (Test-Path -LiteralPath (Join-Path $appDir "$appName.dll"))) { continue }
        $deps = Join-Path $appDir "$appName.deps.json"
        if (-not (Test-Path -LiteralPath $deps)) { continue }
        $targets = (Get-Content -LiteralPath $deps -Raw | ConvertFrom-Json).targets
        foreach ($target in $targets.PSObject.Properties.Value) {
            foreach ($library in $target.PSObject.Properties.Value) {
                # runtime assets are copied flat into the folder, but a runtimeTargets asset keeps
                # its runtimes\<rid>\... path - dbgshim's three per-RID dbgshim.dll are exactly that
                # case, and they sit under a folder the filter above deliberately keeps. Record both
                # spellings of every asset: this set is only ever read with Contains against a real
                # file's full path, so an entry that does not exist costs nothing and neither layout
                # can be missed. Covering runtimeTargets is what stops the adapter's natives from
                # depending on their name not colliding with the host publish.
                foreach ($section in @($library.runtime, $library.runtimeTargets)) {
                    if (-not $section) { continue }
                    foreach ($asset in $section.PSObject.Properties.Name) {
                        if ($asset -like '#*') { continue } # "#_Imports" is a marker, not an asset
                        [void]$ownProcessDependencies.Add((Join-Path $appDir ([System.IO.Path]::GetFileName($asset))))
                        if ($asset -like '*/*') {
                            [void]$ownProcessDependencies.Add((Join-Path $appDir ($asset -replace '/', '\')))
                        }
                    }
                }
            }
        }
    }

    # An add-in that runs in another process (the extensibility add-in host) lists the host-shared
    # files it must carry in <assembly>.alwayscopy (OpenDevelopAlwaysCopy, written by the Addin SDK):
    # that process does not load from the application base directory, so the by-name dedup below
    # must keep them (Text Templating lost System.CodeDom.dll and could not run a template).
    $alwaysCopyFiles = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($list in Get-ChildItem -LiteralPath $addInsSource -Recurse -File -Filter '*.alwayscopy') {
        foreach ($line in Get-Content -LiteralPath $list.FullName) {
            if (-not [string]::IsNullOrWhiteSpace($line)) {
                [void]$alwaysCopyFiles.Add((Join-Path $list.DirectoryName $line.Trim()))
            }
        }
    }

    # Index source files once. The old filter issued one Test-Path for every XML document and a
    # nine-entry pipeline for every candidate; that became the dominant cost after copy itself was
    # incremental. An in-memory DLL index and short-circuiting loop retain the exact filter rules.
    $allAddInFiles = @(Get-ChildItem -LiteralPath $addInsSource -Recurse -File)
    $addInDllPaths = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($file in $allAddInFiles) {
        if ($file.Extension -eq '.dll') { [void]$addInDllPaths.Add($file.FullName) }
    }
    $addInFiles = foreach ($file in $allAddInFiles) {
        $name = $file.Name
        $relative = $file.FullName.Substring($addInsSource.Length).TrimStart('\', '/')
        # The Android debug agents are device-side ELF payloads (Debugger/android/<abi>/*.so) that ship on every
        # platform; every other host-native .so is dropped from the Windows payload.
        $isAndroidDebugAgent = $relative -match '^Debugger[\\/]android[\\/]'
        # An MSBuild SDK an add-in ships (Sdks/<Name>/Sdk/Sdk.props, Sdk.targets) is found by its folder, not by name
        # from the application base directory, so the by-name dedup must not strip it just because the host's own
        # Sdks/OpenDevelop.Addin.Sdk has files of the same names (v6.0.0-rc6 shipped an empty OpenDevelop.Node.Sdk).
        # A copy of an SDK the host itself carries (Sdks/OpenDevelop.Addin.Sdk) is still deduplicated.
        $isOwnSdk = $relative -match '(^|[\\/])Sdks[\\/]([^\\/]+)[\\/]' -and
            -not (Test-Path -LiteralPath (Join-Path $payloadRoot "Sdks/$($Matches[2])"))
        $isContainerDebuggerFile = ('addins/' + $relative.Replace('\', '/')) -match $containerDebuggerFile
        if ($name -like '*.pdb' -or $name -like '*.dylib' -or ($name -like '*.so' -and -not $isAndroidDebugAgent -and -not $isContainerDebuggerFile) -or
            $name -like 'LeXtudio.DevFlow.*' -or $name -like 'CliclickSharp*') { continue }
        if (-not $isContainerDebuggerFile -and $relative -match '(^|[\\/])(ref|runtimes[\\/](linux|unix|osx))([\\/]|$)') { continue }
        if ($file.Extension -eq '.xml' -and $addInDllPaths.Contains([System.IO.Path]::ChangeExtension($file.FullName, '.dll'))) { continue }

        $relativeDir = Split-Path -Parent $relative
        $isOutOfProcessHost = $false
        foreach ($hostDir in $outOfProcessHostDirs) {
            if ($relativeDir -eq $hostDir -or $relativeDir.StartsWith("$hostDir\", [System.StringComparison]::OrdinalIgnoreCase)) {
                $isOutOfProcessHost = $true
                break
            }
        }
        # The agent folder carries its own LICENSE.TXT / THIRD-PARTY-NOTICES.TXT per runtime, whose names collide with the
        # host's files; they are not host copies and must ship beside the agents (build/verify-android-debug-agent.ps1).
        if ($isAndroidDebugAgent -or $isOwnSdk -or -not $hostFiles.Contains($name) -or $isOutOfProcessHost -or $ownProcessDependencies.Contains($file.FullName) -or $alwaysCopyFiles.Contains($file.FullName)) { $file }
    }

    $expectedAddInFiles = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $copiedAddInCount = 0
    $unchangedAddInCount = 0
    foreach ($file in $addInFiles) {
        $relative = $file.FullName.Substring($addInsSource.Length).TrimStart('\', '/')
        [void]$expectedAddInFiles.Add($relative)
        $destination = Join-Path $addInsTarget $relative
        $existing = Get-Item -LiteralPath $destination -ErrorAction SilentlyContinue
        if ($existing -and $existing.Length -eq $file.Length -and $existing.LastWriteTimeUtc -eq $file.LastWriteTimeUtc) {
            $unchangedAddInCount++
            continue
        }
        $destinationDir = Split-Path -Parent $destination
        if (-not (Test-Path -LiteralPath $destinationDir)) {
            New-Item -ItemType Directory -Path $destinationDir -Force | Out-Null
        }
        Copy-Item -LiteralPath $file.FullName -Destination $destination -Force
        $copiedAddInCount++
    }
    $removedAddInCount = 0
    if (Test-Path -LiteralPath $addInsTarget) {
        Get-ChildItem -LiteralPath $addInsTarget -Recurse -File -Force | ForEach-Object {
            $relative = $_.FullName.Substring($addInsTarget.Length).TrimStart('\', '/')
            if (-not $expectedAddInFiles.Contains($relative)) {
                Remove-Item -LiteralPath $_.FullName -Force
                $removedAddInCount++
            }
        }
        Get-ChildItem -LiteralPath $addInsTarget -Recurse -Directory -Force |
            Sort-Object { $_.FullName.Length } -Descending |
            ForEach-Object {
                if (-not (Get-ChildItem -LiteralPath $_.FullName -Force | Select-Object -First 1)) {
                    Remove-Item -LiteralPath $_.FullName -Force
                }
            }
    }
    Write-Host "    AddIns: copied $copiedAddInCount, unchanged $unchangedAddInCount, stale removed $removedAddInCount"
    [xml]$razorPackages = Get-Content -LiteralPath (Join-Path $repoRoot 'Directory.Packages.props') -Raw
    $razorVersion = $razorPackages.Project.PropertyGroup.RoslynLanguageServerVersion | Select-Object -First 1
    if (-not [string]::IsNullOrWhiteSpace($razorVersion)) {
        & (Join-Path $repoRoot 'build/stage-razor-server.ps1') -Destination (Join-Path $addInsTarget 'LanguageServices/RazorLanguageServer') `
            -FeedPath (Join-Path $repoRoot 'artifacts/openavalon-feed') -NuGetPackageRoot (Get-NuGetGlobalPackages) -Version $razorVersion -Rids @('win-x64', 'win-arm64')
    }
    Write-DistributionStepElapsed $payloadStepStopwatch 'AddIn synchronization'

    # Link-time inputs are not runtime assets. ProGPU.Native.Sdk carries a .lib beside every native
    # DLL and the RID-less publish repeats that whole sdk/ tree in the app base and in both
    # out-of-process designer hosts: 580 MB of this payload. CoreCLR never loads a .lib (the macOS
    # bundle already deletes the equivalent .a files, which its own deps.json still lists), so they
    # only ever reach a release by accident.
    $linkTimeInputs = @(Get-ChildItem -LiteralPath $payloadRoot -Recurse -File | Where-Object { $_.Extension -in '.lib', '.exp' })
    if ($linkTimeInputs.Count -gt 0) {
        Remove-Item -LiteralPath $linkTimeInputs.FullName -Force
        $removedLinkTimeBytes = ($linkTimeInputs | Measure-Object -Property Length -Sum).Sum
        Write-Host ("    link-time inputs: removed {0} files, {1:N1} MB" -f $linkTimeInputs.Count, ($removedLinkTimeBytes / 1MB))
    }

    Remove-LinkTimeDepsAssets -PayloadRoot $payloadRoot
    Write-DistributionStepElapsed $payloadStepStopwatch 'link-time input pruning'

    # Out-of-process AddIns have their own deps.json and their own application base directory.
    # Patch every staged dependency manifest, not only OpenDevelop.deps.json, so the Forms/WPF
    # designer hosts and language-service children also select the matching x64/ARM64 mixed-mode
    # LibreWPF and ProGPU runtime assemblies.
    $payloadDepsPaths = @(Get-ChildItem -LiteralPath $payloadRoot -Recurse -File -Filter '*.deps.json' | Where-Object {
        $relative = $_.FullName.Substring($payloadRoot.Length).TrimStart('\', '/')
        $relative -eq 'OpenDevelop.deps.json' -or
        ($outOfProcessHostDirs | Where-Object { $relative.StartsWith("$_\", [System.StringComparison]::OrdinalIgnoreCase) })
    } | ForEach-Object FullName)
    if ($payloadDepsPaths.Count -gt 0) {
        & $patchScript -DepsPath $payloadDepsPaths -NugetPackageRoot (Get-NuGetGlobalPackages) -WindowsX64PackageRoot $windowsX64CanonicalFeed -WindowsArm64PackageRoot $windowsArm64CanonicalFeed -Quiet
    }
    Write-DistributionStepElapsed $payloadStepStopwatch 'dependency manifest patching'

    $appPath = Join-Path $payloadRoot 'OpenDevelop.dll'
    if (-not (Test-Path $appPath)) { throw "dist.ps1: packaged app not found: $appPath" }
    $sharedIdentities = Share-ManagedPayloadAssets -PayloadRoot $payloadRoot -RootDepsName 'OpenDevelop.deps.json'
    Test-SharedManagedPayload -PayloadRoot $payloadRoot -SharedIdentities $sharedIdentities
    Test-WindowsDistributionPayload -PayloadRoot $payloadRoot
    Write-DistributionStepElapsed $payloadStepStopwatch 'payload validation'
    Write-Host "Payload ready: $payloadRoot"

    return $payloadRoot
}

function Invoke-WindowsSmoke {
    if (-not (Test-Path $payloadRoot)) {
        throw "dist.ps1: no payload to smoke-test at $payloadRoot. Run './dist.ps1 -Phase payload' first."
    }
    $appPath = Join-Path $payloadRoot 'OpenDevelop.dll'

    Write-Host '==> Smoke-testing packaged app...'
    Test-PackagedAppStartup -FilePath $dotnet -ArgumentList @($appPath) -WorkingDirectory $payloadRoot

    # Also exercise the ACTUAL double-click path end to end, not just "dotnet exec": the launcher
    # matching this build machine's own architecture is the one this machine can run directly.
    $hostArchitectureLauncher = if ([System.Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -eq
        [System.Runtime.InteropServices.Architecture]::Arm64) { 'OpenDevelopARM64.exe' } else { 'OpenDevelop.exe' }
    Write-Host "==> Smoke-testing the $hostArchitectureLauncher launcher..."
    Test-PackagedAppStartup -FilePath (Join-Path $payloadRoot $hostArchitectureLauncher) -WorkingDirectory $payloadRoot -KillProcessTree
}

function Invoke-WindowsArchive {
    if (-not (Test-Path $payloadRoot)) {
        throw "dist.ps1: no payload to archive at $payloadRoot. Run './dist.ps1 -Phase payload' first."
    }

    Write-Host '==> Building .7z...'
    RemoveRuntimeWrittenSdkResolverManifest -PayloadRoot $payloadRoot
    Remove-Item -LiteralPath $archivePath -Force -ErrorAction SilentlyContinue

    # 7-Zip has no hardlink entries, so the saving comes from one solid LZMA2 block: files are
    # ordered by name, which puts the copies of one assembly or native library - the application
    # root and every out-of-process child host each carry it - next to each other, so the repeat
    # costs a few bytes instead of its full size. The dictionary stays at 256 MB because adjacency,
    # not window size, is what makes the repeat cheap, and a bigger one only raises the memory a
    # user needs in order to extract the archive.
    $sevenZip = Get-SevenZipPath
    $listDirectory = New-TempDir
    $listPath = Join-Path $listDirectory 'payload-files.txt'
    Get-ChildItem -LiteralPath $payloadRoot -Recurse -File |
        Sort-Object Name, FullName |
        ForEach-Object { $_.FullName.Substring($repoRoot.Length).TrimStart('\', '/') } |
        Set-Content -LiteralPath $listPath -Encoding utf8NoBOM
    try {
        Push-Location $repoRoot
        try {
            & $sevenZip a -t7z -mx=9 -mmt=on -ms=on -md=256m -bso0 -bsp0 $archivePath "@$listPath"
            if ($LASTEXITCODE -ne 0) { throw "7-Zip exited with code $LASTEXITCODE while creating $archivePath" }
        }
        finally {
            Pop-Location
        }
    }
    finally {
        Remove-Item -LiteralPath $listDirectory -Recurse -Force -ErrorAction SilentlyContinue
    }
    Test-WindowsDistributionArchive -ArchivePath $archivePath

    return $archivePath
}

function Invoke-RestorePhase {
    Write-Host '==> Restoring solution...'
    # Restore in the configuration that will be built: the Uno SDK decides at restore time whether a project
    # gets the dev-only DevServer package (Optimize != true), and a Release build of a Debug-restored
    # graph then fails with UNOB0019.
    Restore-Solution -DotNet $dotnet -Solution $sln -ExtraProperties @('-p:ProGpuWpfUseCurrentRuntimeIdentifier=false', "-p:Configuration=$config")

    # The hot-reload agents are built through the IDE's deployment targets rather than being
    # solution entries.  The later distribution build deliberately uses --no-restore, so make
    # their assets explicit here instead of allowing a missing project.assets.json to fail the
    # AddIns phase.
    $hotReloadAgent = Join-Path $repoRoot 'src/Main/HotReload/WpfHotReload.Agent/WpfHotReload.Agent.csproj'
    Write-Host '==> Restoring LibreWPF hot-reload agent...'
    Invoke-Native $dotnet restore $hotReloadAgent '-p:ProGpuWpfUseCurrentRuntimeIdentifier=false'

    $microsoftHotReloadAgent = Join-Path $repoRoot 'src/Main/HotReload/WpfHotReload.Agent.Microsoft/WpfHotReload.Agent.Microsoft.csproj'
    Write-Host '==> Restoring Microsoft WPF hot-reload agent...'
    Invoke-Native $dotnet restore $microsoftHotReloadAgent '-p:ProGpuWpfUseCurrentRuntimeIdentifier=false'
}

function Invoke-HostPhase {
    # One AnyCPU pass: no -p:RuntimeIdentifier anywhere, so the output is a single RID-less
    # (platform-neutral) payload that carries every architecture's assets under runtimes/.
    #
    # Clear the shared intermediate output so publish cannot reuse artifacts left by a previous
    # build (of this RID, or of a differently-RID'd pass before this one). This distribution
    # intentionally remains framework-dependent and uses the installed .NET runtime; the
    # SDK-generated apphost is only the native entry point and does not bundle that runtime.
    Write-Host '==> Cleaning intermediate outputs...'
    $hostObj = Join-Path $repoRoot "src/Main/SharpDevelop/obj/$config/$tfm"
    Remove-RepoGeneratedDirectory $hostObj

    # Ensure clean state for ICSharpCode.Core.Presentation — its .g.resources (WPF theme
    # resource blob) can otherwise stale-cross from a previous build and produce a 12-byte
    # corrupt file that crashes at boot with EndOfStreamException in
    # FindResource/LoadThemedDictionary. Clear obj/ and bin/ entirely (not just the $config
    # subfolder) since an explicit -p:RuntimeIdentifier can binplace this project's output
    # under an additional RID-suffixed subfolder that the plain "$sub/$config" path misses.
    $corePres = Join-Path $repoRoot 'src/Main/ICSharpCode.Core.Presentation'
    foreach ($sub in 'obj', 'bin') {
        $dir = Join-Path $corePres $sub
        Remove-RepoGeneratedDirectory $dir
    }

    Write-Host "==> Publishing framework-dependent AnyCPU app ($config)..."
    Remove-RepoGeneratedDirectory $publishDir
    Invoke-Native $dotnet publish $hostProject -c $config --self-contained false `
        "-p:OpenDevelopDistributionBuild=true" `
        "-p:PublishDir=$publishDir" `
        "-p:ProGpuWpfUseCurrentRuntimeIdentifier=false"

    if (-not (Test-Path $publishDir)) {
        throw "dist.ps1: host publish directory not found: $publishDir"
    }

    # NuGet conflict resolution omits LibreWinForms from the standard publish closure.
    # Patch the final manifest and copy its matching runtime files.
    & $patchScript $depsJson (Get-NuGetGlobalPackages) -WindowsX64PackageRoot $windowsX64CanonicalFeed -WindowsArm64PackageRoot $windowsArm64CanonicalFeed
}

function Invoke-AddInsPhase {
    Assert-HostPublishExists

    # The developer solution deliberately contains test projects. Their Build hooks compile
    # independent sample applications (including a second, incompatible Uno SDK graph), none of
    # which belong in a distributable payload. Build a short-lived filtered solution rather than
    # letting those test-only hooks contaminate the release closure.
    $distributionSolution = Join-Path $repoRoot ".opendevelop-distribution-$([guid]::NewGuid().ToString('N')).slnx"
    $solutionText = Get-Content -LiteralPath $sln -Raw
    $solutionText = [regex]::Replace($solutionText, '(?m)^\s*<Project Path="tests/OpenDevelop\.(?:IntegrationTests|Base\.Tests)/OpenDevelop\.[^"]+\.csproj" />\s*\r?\n', '')
    if ($distributionPlatform -eq 'linux') {
        # These projects are deliberate Windows-only closures: the Microsoft WPF designer host
        # requires the Windows Desktop Runtime, and the legacy embedded-PowerShell Cmdlets pull
        # the incompatible Microsoft System.Drawing.Common implementation. The portable LibreWPF
        # designer, regular Package Management addin and Terminal-hosted pwsh console remain in
        # the Linux payload.
        foreach ($projectPath in @(
            'src/AddIns/DisplayBindings/WpfDesign/MicrosoftHost/Core/MicrosoftWpfDesign.Core.csproj',
            'src/AddIns/DisplayBindings/WpfDesign/MicrosoftHost/XamlDom/MicrosoftWpfDesign.XamlDom.csproj',
            'src/AddIns/DisplayBindings/WpfDesign/MicrosoftHost/Engine/MicrosoftWpfDesign.Engine.csproj',
            'src/AddIns/DisplayBindings/WpfDesign/MicrosoftHost/SurfaceHost/MicrosoftWpfDesign.SurfaceHost.csproj',
            'src/AddIns/Misc/PackageManagement/Cmdlets/Project/PackageManagement.Cmdlets.csproj'
        )) {
            $solutionText = [regex]::Replace($solutionText, '(?m)^\s*<Project Path="' + [regex]::Escape($projectPath) + '" />\s*\r?\n', '')
        }
    }
    Set-Content -LiteralPath $distributionSolution -Value $solutionText -NoNewline

    # Copy-local filtering only needs filename+extension matching, not a writable clone of the
    # published host. Generate that exact file-name set once and let Directory.Build.targets read
    # it in every add-in project. This replaces a full publish-tree copy plus a recursive glob per
    # add-in, while keeping the verified publish output immutable.
    $hostPublishManifestDirectory = New-TempDir
    $hostPublishManifest = Join-Path $hostPublishManifestDirectory 'OpenDevelop.host-publish-files.txt'
    Get-ChildItem -LiteralPath $publishDir -Recurse -File |
        ForEach-Object { $_.Name } |
        Sort-Object -Unique |
        Set-Content -LiteralPath $hostPublishManifest
    try {
        # AddIns/ is an ignored deployment directory, not source. A partial or cross-platform
        # build used to leave .so/.dylib, ref/, package build props and stale assemblies here;
        # later package runs then copied them even though the current solution never produced
        # them. Start every distribution build with a genuinely empty deployment root.
        Write-Host '==> Cleaning generated AddIn deployment root...'
        $generatedAddIns = Join-Path $repoRoot 'AddIns'
        Remove-RepoGeneratedDirectory $generatedAddIns
        New-Item -ItemType Directory -Path $generatedAddIns | Out-Null

        Write-Host '==> Building distribution AddIns without shared runtime copies...'
        $addInProperties = @(
            '-p:OpenDevelopDistributionBuild=true',
            "-p:OpenDevelopDistributionRidFamily=$ridFamily",
            "-p:OpenDevelopDistributionRuntimeIdentifier=$linuxRid",
            "-p:OpenDevelopHostPublishManifest=$hostPublishManifest",
            '-p:ProGpuWpfCopyPackageRuntimeAssets=false',
            '-p:ProGpuWpfUseCurrentRuntimeIdentifier=false',
            # A solution build unsets Configuration for a ProjectReference to a project the solution
            # does not list, so ~20 such projects (DesignerCanvas, Designer.Shell, Widgets, TreeView,
            # SharpDevelop.EnvDTE, ...) built as Debug - reusing whatever a developer's last Debug
            # build left in obj\Debug, which on an ARM64 machine is ARM64. That is how ARM64-only
            # add-ins reached the AnyCPU payload. Let every reference build as the distribution's own
            # configuration instead of keeping the solution and that list in sync by hand.
            '-p:ShouldUnsetParentConfigurationAndPlatform=false'
        )
        if ($UseAddInStaging) {
            # Keep the experimental closure outside AddIns/. It must be cleaned once, before the
            # project graph starts: cleaning a leaf in BuildDependsOn is unsafe because MSBuild
            # can schedule another build request for that same project while a dependent is still
            # consuming its reference assembly.
            $stagingRoot = Join-Path $repoRoot "obj/OpenDevelopDistributionStaging/$config/"
            Remove-RepoGeneratedDirectory $stagingRoot
            New-Item -ItemType Directory -Path $stagingRoot | Out-Null
            $addInProperties += "-p:OpenDevelopDistributionStagingRoot=$stagingRoot"
            Write-Host "==> Using isolated AddIn staging: $stagingRoot"
        }
        Build-Solution -DotNet $dotnet -Solution $distributionSolution -Configuration $config -ExtraProperties ($addInProperties + (Get-PinnedGitVersionProperties -GlobalAssemblyInfoPath (Join-Path $repoRoot 'src/Main/GlobalAssemblyInfo.cs'))) -MaxCpuCount $AddInMaxCpuCount
    }
    finally {
        Remove-Item -Recurse -Force $hostPublishManifestDirectory -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $distributionSolution -Force -ErrorAction SilentlyContinue
    }

    # The solution traversal may copy reference assemblies over the original PublishDir through
    # cached project state. Restore the authoritative package runtime payload after the build.
    & $patchScript $depsJson (Get-NuGetGlobalPackages) -WindowsX64PackageRoot $windowsX64CanonicalFeed -WindowsArm64PackageRoot $windowsArm64CanonicalFeed
}

function Invoke-DesignerHostsPhase {
    Assert-HostPublished
    Write-Host '==> Building Microsoft-framework designer hosts (VS MSBuild)...'
    Build-MicrosoftDesignerHosts -RepoRoot $repoRoot -Configuration $config `
        -PinnedGitVersionProperties (Get-PinnedGitVersionProperties -GlobalAssemblyInfoPath (Join-Path $repoRoot 'src/Main/GlobalAssemblyInfo.cs'))

    # These build straight into AddIns/ too, so re-assert the authoritative deps payload for the
    # same reason the AddIns phase does.
    & $patchScript $depsJson (Get-NuGetGlobalPackages) -WindowsX64PackageRoot $windowsX64CanonicalFeed -WindowsArm64PackageRoot $windowsArm64CanonicalFeed
}

function Get-DistributionPhases {
    # Canonical order. "designer-hosts" needs Visual Studio's MSBuild and is Windows-only.
    if ($IsWindows) { return @('restore', 'host', 'addins', 'designer-hosts', 'payload', 'smoke', 'archive') }
    return @('restore', 'host', 'addins', 'payload', 'smoke', 'archive')
}

function Resolve-SelectedPhases {
    $all = Get-DistributionPhases

    foreach ($name in (@($Phase) + @($From) | Where-Object { $_ })) {
        if ($all -notcontains $name) {
            throw "dist.ps1: unknown phase '$name'. Valid phases for this platform: $($all -join ', ')"
        }
    }

    if ($Phase.Count -gt 0 -and $From) {
        throw 'dist.ps1: pass either -Phase or -From, not both.'
    }
    if ($Phase.Count -gt 0) {
        # Preserve canonical order regardless of the order the caller listed them in.
        return @($all | Where-Object { $Phase -contains $_ })
    }
    if ($From) {
        return @($all[$all.IndexOf($From)..($all.Count - 1)])
    }
    if ($SkipPublish) {
        # Back-compat: -SkipPublish means "reuse existing build output, just package it".
        return @($all | Where-Object { $_ -notin @('restore', 'host', 'addins', 'designer-hosts') })
    }
    return $all
}

function Invoke-DistributionPipeline {
    $selected = Resolve-SelectedPhases
    Write-Host "==> Phases: $($selected -join ' -> ')"

    # Direct dist.ps1 callers need the same isolated, tokenless local feed as the platform wrappers.
    $env:NUGET_PACKAGES = Join-Path $repoRoot 'artifacts/nuget-packages'
    if (-not $SkipFeedSync) { & (Join-Path $repoRoot 'sync-openavalon-feed.ps1') }

    if ($Kill) {
        Write-Host '==> Stopping OpenDevelop and lingering build servers / design hosts...'
        Get-Process OpenDevelop, OpenDevelopARM64, dotnet, MSBuild -ErrorAction SilentlyContinue |
            Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 1
    }

    $artifact = $null
    foreach ($name in $selected) {
        $phaseStopwatch = [System.Diagnostics.Stopwatch]::StartNew()
        switch ($name) {
            'restore'        { Invoke-RestorePhase }
            'host'           { Invoke-HostPhase }
            'addins'         { Invoke-AddInsPhase }
            'designer-hosts' { Invoke-DesignerHostsPhase }
            'payload'        { $artifact = if ($IsWindows) { Invoke-WindowsPayload } elseif ($IsMacOS) { Invoke-MacPayload } else { Invoke-LinuxPayload } }
            'smoke'          { if ($IsWindows) { Invoke-WindowsSmoke } elseif ($IsMacOS) { Invoke-MacSmoke } else { Invoke-LinuxSmoke } }
            'archive'        { $artifact = if ($IsWindows) { Invoke-WindowsArchive } elseif ($IsMacOS) { Invoke-MacArchive } else { Invoke-LinuxArchive } }
        }
        $phaseStopwatch.Stop()
        Write-Host ("==> Phase '{0}' completed in {1:N1}s" -f $name, $phaseStopwatch.Elapsed.TotalSeconds)
    }

    if (-not $artifact) {
        $artifact = if ($IsMacOS) { Join-Path $repoRoot 'OpenDevelop.app' } else { $payloadRoot }
    }
    return $artifact
}

if ($ListPhases) {
    Write-Host "Phases for this platform (canonical order):"
    Get-DistributionPhases | ForEach-Object { "  $_" }
    Write-Host ''
    Write-Host 'Examples:'
    Write-Host '  ./dist.ps1                        # everything (unchanged default)'
    Write-Host '  ./dist.ps1 -Phase payload         # re-assemble OpenDevelop-win from what is already built'
    Write-Host '  ./dist.ps1 -Phase payload,smoke   # ...and verify it starts'
    Write-Host '  ./dist.ps1 -From payload          # payload, smoke and archive'
    Write-Host '  ./dist.ps1 -Phase addins,payload  # rebuild AddIns, then re-assemble'
    Write-Host ''
    Write-Host 'To patch a published payload after changing ONE project:'
    Write-Host '  ./build.ps1 <project> -Configuration Release'
    Write-Host '  ./dist.ps1 -Phase payload'
    exit 0
}

$artifact = Invoke-DistributionPipeline

Write-Host ''
Write-Host "Done: $artifact"
