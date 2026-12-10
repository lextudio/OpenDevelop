#!/usr/bin/env pwsh
#
# Fails when a program that an add-in runs as its own process lacks an assembly its deps.json names.
#
# Such a program (a *.runtimeconfig.json with its *.dll beside it) resolves assemblies only from its own folder, so a
# file the packaging left out because the IDE has a copy makes it die at start-up, and the IDE shows only a feature that
# does not work. Releases shipped that way three times: the WinForms design host without LibreWinForms.ProGPU (issue 53),
# the XAML server of Microsoft WPF projects (issue 54) and the Razor server, both without Microsoft.CodeAnalysis.
#
# Programs that need Microsoft.WindowsDesktop.App are skipped off Windows, where nothing can start them.

[CmdletBinding()]
param([Parameter(Mandatory, Position = 0)][string]$AddInsRoot)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $AddInsRoot).Path
$problems = [System.Collections.Generic.List[string]]::new()
$checked = 0

foreach ($runtimeConfig in Get-ChildItem -LiteralPath $root -Recurse -File -Filter '*.runtimeconfig.json') {
    $folder = $runtimeConfig.DirectoryName
    $name = $runtimeConfig.Name -replace '\.runtimeconfig\.json$', ''
    $deps = Join-Path $folder "$name.deps.json"
    # A runtimeconfig without its program is a stray copy from a project reference.
    if (-not (Test-Path -LiteralPath (Join-Path $folder "$name.dll")) -or -not (Test-Path -LiteralPath $deps)) { continue }

    $options = (Get-Content -LiteralPath $runtimeConfig.FullName -Raw | ConvertFrom-Json -AsHashtable)['runtimeOptions']
    $frameworks = @($options['framework']) + @($options['frameworks']) | Where-Object { $_ } | ForEach-Object { $_['name'] }
    if (-not $IsWindows -and $frameworks -contains 'Microsoft.WindowsDesktop.App') { continue }

    $checked++
    $missing = [System.Collections.Generic.SortedSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($target in (Get-Content -LiteralPath $deps -Raw | ConvertFrom-Json -AsHashtable)['targets'].Values) {
        foreach ($library in $target.Values) {
            if (-not $library.ContainsKey('runtime')) { continue }
            foreach ($asset in $library['runtime'].Keys) {
                if ($asset -notlike '*.dll' -and $asset -notlike '*.exe') { continue } # "_._" and other markers
                $file = [System.IO.Path]::GetFileName($asset)
                if (-not (Test-Path -LiteralPath (Join-Path $folder $file)) -and -not (Test-Path -LiteralPath (Join-Path $folder $asset))) {
                    [void]$missing.Add($file)
                }
            }
        }
    }
    if ($missing.Count -gt 0) {
        $problems.Add("$([System.IO.Path]::GetRelativePath($root, $folder))/$name.dll lacks $($missing.Count): $($missing -join ', ')")
    }
}

if ($checked -eq 0) { throw "No add-in program with its own process was found under $root" }
if ($problems.Count -gt 0) {
    throw "Add-in programs that run as their own process lack assemblies they need:`n  $($problems -join "`n  ")"
}
Write-Host "    Own-process add-in programs: $checked complete"
