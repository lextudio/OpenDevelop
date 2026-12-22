<#
  Installs the .NET 10 and .NET 11 runtimes of every architecture this Windows machine can run besides its own, each in the
  folder its programs look in: x86 in Program Files (x86)\dotnet, x64 on ARM64 in Program Files\dotnet\x64. The debugger
  journeys start x86 and x64 programs (net10) and run the debug adapter (net11) in the program's architecture.

  actions/setup-dotnet cannot do this for x86: it installs a foreign architecture in a subfolder of its own
  (Program Files\dotnet\x86), where neither a program file nor the IDE looks. The runner images happen to carry some of
  these runtimes, which is not something to rely on. The machine's own architecture is left to setup-dotnet.
#>
[CmdletBinding()]
param(
    [string[]]$Channels = @('10.0', '11.0')
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'This script installs Windows runtimes.' }

$machines = @{ x86 = 0x014c; x64 = 0x8664 }
$roots = [ordered]@{ x86 = Join-Path ${env:ProgramFiles(x86)} 'dotnet' }
if ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64') {
    $roots['x64'] = Join-Path $env:ProgramFiles 'dotnet\x64'
}

$installer = Join-Path ([System.IO.Path]::GetTempPath()) 'dotnet-install.ps1'
Invoke-WebRequest -Uri 'https://dot.net/v1/dotnet-install.ps1' -OutFile $installer -MaximumRetryCount 5 -RetryIntervalSec 5

foreach ($architecture in $roots.Keys) {
    $root = $roots[$architecture]
    # The oldest first: the last one installed leaves its dotnet.exe, and a newer host runs the older runtimes too
    foreach ($channel in $Channels) {
        & $installer -Channel $channel -Runtime dotnet -Architecture $architecture -InstallDir $root -NoPath
    }

    $dotnet = Join-Path $root 'dotnet.exe'
    if (-not (Test-Path -LiteralPath $dotnet)) { throw "No $architecture dotnet.exe in $root." }
    $bytes = [System.IO.File]::ReadAllBytes($dotnet)
    $machine = [System.BitConverter]::ToUInt16($bytes, [System.BitConverter]::ToInt32($bytes, 0x3c) + 4)
    if ($machine -ne $machines[$architecture]) { throw ('{0} is not {1} (machine 0x{2:x4}).' -f $dotnet, $architecture, $machine) }
    $installed = @(Get-ChildItem -LiteralPath (Join-Path $root 'shared\Microsoft.NETCore.App') -Directory | ForEach-Object Name)
    foreach ($channel in $Channels) {
        if (-not ($installed -like "$channel.*")) { throw "No $architecture .NET $channel runtime in ${root}: $($installed -join ', ')." }
    }
    Write-Host "$architecture runtimes in ${root}: $($installed -join ', ')"
}
