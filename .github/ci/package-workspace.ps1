# Packs what test jobs need into archives that they unpack at the same absolute paths.
#
#   pwsh .github/ci/package-workspace.ps1 -Platform windows-x64 -Directory $env:RUNNER_TEMP/archive
#   pwsh .github/ci/package-workspace.ps1 -Platform windows-x64 -Kind NuGetCache -Directory $env:RUNNER_TEMP/nuget-archive
#   pwsh .github/ci/package-workspace.ps1 -Extract [-Kind NuGetCache] -Directory $env:RUNNER_TEMP/archive
#
# Kind Workspace (default) is the repository with every build output, without git metadata, unpacked into -Root (the workspace).  Kind NuGetCache
# is the global packages folder ($env:NUGET_PACKAGES or ~/.nuget/packages): the IDE host is not self-contained, it
# resolves the LibreWPF assemblies from there at run time, so a lane that starts the IDE needs it.  Both are only valid on
# a runner of the same OS with the same workspace location and user profile; the workflow guarantees that.
#
# -Platform follows the packaging model. windows-* keeps both Windows RID trees, because dist.windows.bat ships one
# payload for x64 and ARM64, and drops the other systems' native libraries (.so, .dylib, .a, .lib and
# runtimes/<linux|osx|android|ios|tvos|maccatalyst|browser>*) plus the .pdb files under AddIns/ (the fixtures' own .pdb
# files stay: the debugger tests read them). macos-* ships osx-arm64 only (dist.macos.sh), so it also drops the Windows
# RID trees and per-RID win-* folders. Linux archives are architecture-specific too: they retain only their matching
# linux-* runtime tree rather than making a Linux x64 archive accidentally validate ARM64 assets.
#
# zstd is used when this machine's tar supports it (bsdtar on the runners does), gzip otherwise; -Extract finds
# whichever file is there.  Packing refuses a NuGet.config that holds a clear-text credential.
param(
    [Parameter(Mandatory = $true)][string]$Directory,
    [ValidateSet('Workspace', 'NuGetCache')][string]$Kind = 'Workspace',
    [string]$Platform = '',
    [switch]$Extract,
    [string]$Root = ''
)

$ErrorActionPreference = 'Stop'

function Get-Compression([string]$file) {
    if ($file -like '*.zst') { return [string[]]@('--zstd') }
    return [string[]]@('-z')
}

function Get-NuGetCache-Path {
    if ($env:NUGET_PACKAGES) { return $env:NUGET_PACKAGES }
    return (Join-Path $HOME '.nuget/packages')
}

function Get-Size-Megabytes([string]$path) {
    $bytes = (Get-ChildItem -LiteralPath $path -Recurse -File -Force -ErrorAction SilentlyContinue | Measure-Object -Property Length -Sum).Sum
    return [int][math]::Round($bytes / 1MB)
}

if (-not $Root) { $Root = if ($Kind -eq 'NuGetCache') { Get-NuGetCache-Path } else { (Get-Location).Path } }
$archiveName = if ($Kind -eq 'NuGetCache') { 'nuget' } else { 'workspace' }

New-Item -ItemType Directory -Force -Path $Directory | Out-Null
New-Item -ItemType Directory -Force -Path $Root | Out-Null

Push-Location $Root
try {
    if ($Extract) {
        $archive = @(Get-ChildItem -Path $Directory -Filter "$archiveName.tar.*" -File)
        if ($archive.Count -ne 1) { throw "Expected exactly one $archiveName.tar.* in $Directory, found $($archive.Count)." }
        [string[]]$compression = Get-Compression $archive[0].Name
        & tar -x @compression -f $archive[0].FullName
        if ($LASTEXITCODE -ne 0) { throw "tar -x failed with exit code $LASTEXITCODE" }
        Write-Host "Extracted $($archive[0].FullName) into $Root"
        return
    }

    # A credential must never travel in the archive.
    foreach ($config in Get-ChildItem -Path . -Filter NuGet.config -Recurse -File -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notmatch '[\\/](\.git|node_modules)[\\/]' }) {
        if ((Get-Content $config.FullName -Raw) -match 'ClearTextPassword') {
            throw "$($config.FullName) holds a clear-text credential; scrub it before packaging."
        }
    }

    [string[]]$exclusions = @()
    # The project-local global packages folder is cached and transferred separately as NuGetCache.
    # Including it here duplicates several GB into every workspace artifact and every test lane.
    if ($Kind -eq 'Workspace') { $exclusions += @('--exclude=.git', '--exclude=node_modules', '--exclude=.vs', '--exclude=.nuget', '--exclude=artifacts/nuget-packages') }
    # A NuGetCache archive is a faithful copy of the packages folder: the Terminal package verifier needs the native assets of
    # all five RIDs in it, so the per-platform trimming below applies to the workspace only.
    if ($Kind -ne 'Workspace') { }
    elseif ($Platform -like 'windows-*') {
        # The Windows package is one payload for x64 and ARM64 (dist.windows.bat), so both win RID trees stay: a lane on
        # either architecture exercises the same unified layout.
        $exclusions += @('--exclude=*.so', '--exclude=*.so.*', '--exclude=*.dylib', '--exclude=*.a', '--exclude=*.lib')
        foreach ($rid in @('linux', 'osx', 'android', 'ios', 'tvos', 'maccatalyst', 'browser')) { $exclusions += "--exclude=runtimes/$rid*" }
        if ($Kind -eq 'Workspace') { $exclusions += '--exclude=AddIns/*.pdb' }
    }
    elseif ($Platform -like 'macos-*') {
        # dist.macos.sh ships an osx-arm64-only payload, so the Windows RID trees the shared build produced are never
        # loaded here and only cost download time.
        foreach ($rid in @('win', 'linux', 'android', 'ios', 'tvos', 'maccatalyst', 'browser')) { $exclusions += "--exclude=runtimes/$rid*" }
        foreach ($folder in @('win-x64', 'win-arm64', 'win-x86')) { $exclusions += "--exclude=**/$folder/*" }
    }
    elseif ($Platform -like 'linux-*') {
        $targetRid = if ($Platform -eq 'linux-x64') { 'linux-x64' } else { 'linux-arm64' }
        $foreignRid = if ($targetRid -eq 'linux-x64') { 'linux-arm64' } else { 'linux-x64' }
        # Do not exclude unix*: it is a valid NuGet RID fallback for Linux native dependencies.
        foreach ($rid in @('win', 'osx', 'android', 'ios', 'tvos', 'maccatalyst', 'browser')) { $exclusions += "--exclude=runtimes/$rid*" }
        $exclusions += "--exclude=runtimes/$foreignRid*"
        foreach ($folder in @('win-x64', 'win-arm64', 'win-x86', 'osx-arm64', 'osx-x64', $foreignRid)) { $exclusions += "--exclude=**/$folder/*" }
    }

    $before = Get-Size-Megabytes '.'
    $tarVersion = (& tar --version 2>&1 | Out-String)
    $name = if ($tarVersion -match 'zstd') { "$archiveName.tar.zst" } else { "$archiveName.tar.gz" }
    $output = Join-Path $Directory $name
    [string[]]$compression = Get-Compression $name

    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    # tar writes to its standard output, not to the file: it skips its own output file, which it recognises by the device and
    # file number, and the Windows tar shortens those, so in a tree of this size it took some other file for the archive. It
    # then left that file out with only a warning and exit code 0 (run 48741530514 lost a fixture's source file that way), and
    # packing again only lost another one (run 48796656008). It must not compress
    # that output itself: bsdtar fills up what it writes to a pipe with zeros, which its zstd reader takes for a damaged frame, and
    # the last part of the archive is lost (runs 48809470589 and 48828142767). So bsdtar writes a plain archive, where the zeros are
    # harmless, and a second one ("@-" reads an archive from standard input) compresses it into the file. The entries of an archive
    # have no device and file number, so that one skips none. GNU tar has no "@-" and reads its own padded output correctly.
    $tar = (Get-Command tar -CommandType Application | Select-Object -First 1).Source
    $isBsdTar = $tarVersion -match 'bsdtar'
    function Start-Tar([string[]]$arguments, [switch]$ReadsInput) {
        $start = [System.Diagnostics.ProcessStartInfo]::new($tar)
        $start.WorkingDirectory = (Get-Location).ProviderPath
        $start.UseShellExecute = $false
        $start.RedirectStandardInput = $ReadsInput
        $start.RedirectStandardOutput = -not $ReadsInput
        $start.RedirectStandardError = $true
        foreach ($argument in $arguments) { $start.ArgumentList.Add($argument) }
        return [System.Diagnostics.Process]::Start($start)
    }
    $packer = Start-Tar (@('-c') + $(if ($isBsdTar) { @() } else { $compression }) + @('-f', '-') + $exclusions + @('.'))
    $packerErrors = $packer.StandardError.ReadToEndAsync()
    $processes = @($packer)
    $errors = @($packerErrors)
    if ($isBsdTar) {
        $compressor = Start-Tar (@('-c') + $compression + @('-f', $output, '@-')) -ReadsInput
        $processes += $compressor
        $errors += $compressor.StandardError.ReadToEndAsync()
        $target = $compressor.StandardInput.BaseStream
    }
    else { $target = [System.IO.File]::Create($output) }
    $copyError = $null
    try { $packer.StandardOutput.BaseStream.CopyTo($target, 1MB) } # until tar has closed its end
    catch { $copyError = $_; $packer.Kill() } # the compressor stopped reading: its own message says why
    finally { try { $target.Dispose() } catch { if (-not $copyError) { $copyError = $_ } } }
    foreach ($process in $processes) { $process.WaitForExit() }
    [string[]]$lines = @($errors | ForEach-Object { $_.Result -split '\r?\n' } | Where-Object { $_ })
    $lines | Write-Host
    foreach ($process in $processes) { if ($process.ExitCode -ne 0) { throw "tar -c failed with exit code $($process.ExitCode)" } }
    if ($copyError) { throw $copyError }
    if ($lines -match 'archive to itself') { throw 'tar left files out of the archive.' }
    # Reading the archive once here costs less than every test job failing on it.
    & $tar -t @compression -f $output | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "The archive cannot be read back: tar -t failed with exit code $LASTEXITCODE" }
    $watch.Stop()
    $megabytes = [int][math]::Round((Get-Item $output).Length / 1MB)
    $line = "Packed the $Kind into ${output}: $before MB on disk, $megabytes MB archived, in $([int]$watch.Elapsed.TotalSeconds)s (platform '$Platform')"
    Write-Host $line
    if ($env:GITHUB_STEP_SUMMARY) { Add-Content -Path $env:GITHUB_STEP_SUMMARY -Value "### $Kind archive`n`n$line" }
}
finally { Pop-Location }
