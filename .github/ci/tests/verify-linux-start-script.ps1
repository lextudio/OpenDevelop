<#
  build/linux/start-opendevelop.sh picks the .NET that runs the packaged Linux application, or says what to install. The
  packaging checks start OpenDevelop.dll themselves, so only this test runs the script. The .NETs here are small shell scripts
  that answer --list-runtimes and --list-sdks and otherwise print how they were called.
#>
$ErrorActionPreference = 'Stop'
if ($IsWindows) { throw 'The start script needs a Unix shell.' }
$root = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
$scratch = Join-Path (& readlink -f ([IO.Path]::GetTempPath())) ('od start ' + [Guid]::NewGuid().ToString('N'))
$script:failures = 0

function Write-Program([string]$Path, [string]$Text) {
    New-Item -ItemType Directory -Path (Split-Path -Parent $Path) -Force | Out-Null
    [IO.File]::WriteAllText($Path, "#!/bin/sh`n$Text`n")
    & chmod +x $Path
}

function Add-DotNet([string]$Folder, [string[]]$Runtimes, [string[]]$Sdks) {
    $runtimeLines = $Runtimes | ForEach-Object { "echo 'Microsoft.NETCore.App $_ [/somewhere]'" }
    $sdkLines = $Sdks | ForEach-Object { "echo '$_ [/somewhere]'" }
    Write-Program (Join-Path $Folder 'dotnet') (@(
        'if [ "$1" = --list-runtimes ]; then', $runtimeLines, 'exit 0; fi'
        'if [ "$1" = --list-sdks ]; then', $sdkLines, 'exit 0; fi'
        'echo "started=$0"; echo "root=$DOTNET_ROOT"; echo "path=$PATH"'
        'for a in "$@"; do echo "argument=$a"; done; exit 7'
    ) | ForEach-Object { $_ } | Join-String -Separator "`n")
}
function New-Case {
    $case = Join-Path $scratch ([Guid]::NewGuid().ToString('N'))
    foreach ($folder in 'app', 'bin', 'home', 'system') { New-Item -ItemType Directory -Path (Join-Path $case $folder) -Force | Out-Null }
    & cp (Join-Path $root 'build/linux/start-opendevelop.sh') (Join-Path $case 'app/OpenDevelop')
    # Only these programs are on PATH, so that a .NET of this machine is not found.
    foreach ($name in 'bash', 'dirname', 'readlink', 'grep', 'head') {
        & ln -s (Get-Command $name -CommandType Application | Select-Object -First 1).Source (Join-Path $case "bin/$name")
    }
    return $case
}

function Start-Case([string]$Case, [hashtable]$Environment = @{}) {
    $info = [Diagnostics.ProcessStartInfo]::new((Join-Path $Case 'app/OpenDevelop'))
    'first', 'with space' | ForEach-Object { $info.ArgumentList.Add($_) }
    $info.RedirectStandardOutput = $info.RedirectStandardError = $true
    $info.Environment.Clear()
    $info.Environment['PATH'] = Join-Path $Case 'bin'
    $info.Environment['HOME'] = Join-Path $Case 'home'
    $info.Environment['OPENDEVELOP_START_SYSTEM_ROOT'] = Join-Path $Case 'system'
    foreach ($entry in $Environment.GetEnumerator()) { $info.Environment[$entry.Key] = $entry.Value }
    $process = [Diagnostics.Process]::Start($info)
    $errorText = $process.StandardError.ReadToEndAsync()
    $output = $process.StandardOutput.ReadToEnd()
    $process.WaitForExit()
    return [pscustomobject]@{ Code = $process.ExitCode; Output = $output; Error = $errorText.Result }
}

function Assert-True([string]$What, [bool]$Condition, $Result) {
    if ($Condition) { return }
    $script:failures++
    Write-Host "FAILED: $What`n  exit $($Result.Code)`n  output: $($Result.Output)`n  error: $($Result.Error)"
}

function Assert-Started([string]$What, $Result, [string]$Folder) {
    Assert-True $What ($Result.Code -eq 7 -and $Result.Output.Contains("started=$Folder/dotnet`n")) $Result
}

try {
    $case = New-Case
    $lib = Join-Path $case 'system/usr/lib/dotnet'
    Add-DotNet $lib '11.0.1' '11.0.101'
    & ln -s "$lib/dotnet" (Join-Path $case 'bin/dotnet')
    $result = Start-Case $case
    Assert-Started 'the .NET on PATH starts it' $result $lib
    Assert-True 'the .NET on PATH needs no variables' $result.Output.Contains("root=`n") $result
    Assert-True 'the arguments are passed on' $result.Output.Contains("argument=$case/app/OpenDevelop.dll`nargument=first`nargument=with space`n") $result

    $case = New-Case
    $own = Join-Path $case 'home/.dotnet'
    Add-DotNet $own '11.0.1' '11.0.101'
    $result = Start-Case $case
    Assert-Started 'a .NET in the home folder is found without PATH' $result $own
    Assert-True 'programs started later find the same .NET' ($result.Output.Contains("root=$own`n") -and $result.Output.Contains("path=${own}:")) $result

    Add-DotNet (Join-Path $case 'system/usr/lib/dotnet') '10.0.4' '10.0.200'
    Assert-Started 'a .NET without the .NET 11 runtime is passed over' (Start-Case $case) $own
    Add-DotNet (Join-Path $case 'system/usr/lib/dotnet') '11.0.1' @()
    Assert-Started 'a .NET with an SDK goes before one without' (Start-Case $case) $own

    $chosen = Join-Path $case 'chosen'
    Add-DotNet $chosen '11.0.2' '11.0.102'
    Assert-Started 'DOTNET_ROOT goes first' (Start-Case $case @{ DOTNET_ROOT = $chosen }) $chosen

    $case = New-Case
    $elsewhere = Join-Path $case 'system/opt/net'
    Add-DotNet $elsewhere '11.0.1' @()
    New-Item -ItemType Directory -Path (Join-Path $case 'system/etc/dotnet') | Out-Null
    [IO.File]::WriteAllText((Join-Path $case 'system/etc/dotnet/install_location'), "/opt/net`n")
    Assert-Started 'the registered folder is used, and OpenDevelop itself reports the missing SDK' (Start-Case $case) $elsewhere

    $case = New-Case
    $old = Join-Path $case 'system/usr/share/dotnet'
    Add-DotNet $old '11.0.0-preview.5.1' '11.0.100-preview.5.1'
    $shown = Join-Path $case 'shown'
    Write-Program (Join-Path $case 'bin/zenity') "printf '%s\n' `"`$@`" > '$shown'"
    $result = Start-Case $case
    Assert-True 'no usable .NET: exit code 1 and what to install' ($result.Code -eq 1 -and $result.Error.Contains('dotnet-sdk-11.0') -and $result.Error.Contains($old)) $result
    Assert-True 'no window without a desktop' (-not (Test-Path -LiteralPath $shown)) $result
    $result = Start-Case $case @{ WAYLAND_DISPLAY = 'wayland-0' }
    Assert-True 'started from the desktop, a window shows it' ($result.Code -eq 1 -and (Test-Path -LiteralPath $shown) -and [IO.File]::ReadAllText($shown).Contains('dotnet-sdk-11.0')) $result
} finally {
    # Remove-Item -Force also touches what the links point to.
    & rm -rf $scratch
}
if ($script:failures -gt 0) { throw "$script:failures checks of the Linux start script failed." }
Write-Host 'The checks of the Linux start script passed.'
