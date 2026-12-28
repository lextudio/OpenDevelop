#requires -Version 7
<#
.SYNOPSIS
    Signs OpenDevelop.app or its disk image with the team's Developer ID; the image is also checked by Apple and gets its ticket.

.DESCRIPTION
    dist.ps1 calls it around the disk image when OD_MAC_SIGN_TEAM is set. Needed once on the Mac, by the owner of the account:
    - the certificate "Developer ID Application" with its key in the login keychain (in OpenDevelop: Tools > Sign Mac Application);
    - a profile for Apple's check, in the keychain too: xcrun notarytool store-credentials <profile>.
    No password or key is ever an argument or a variable here.
    -Team - signs without a certificate, to try the layout; such an application does not get past Apple's check.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory, ParameterSetName = 'Application')][string]$Application,
    [Parameter(Mandatory, ParameterSetName = 'DiskImage')][string]$DiskImage,
    [Parameter(Mandatory)][string]$Team,
    [Parameter(ParameterSetName = 'DiskImage')][string]$NotaryProfile
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Invoke-Tool([string]$program, [string[]]$arguments) {
    $output = & $program @arguments 2>&1
    if ($LASTEXITCODE) { throw "$([IO.Path]::GetFileName($program)) $($arguments[0]) failed:`n$($output -join "`n")" }
    $output
}

$identity = '-'
$options = @('--force', '--timestamp=none')
if ($Team -ne '-') {
    $line = @(Invoke-Tool '/usr/bin/security' @('find-identity', '-v', '-p', 'codesigning')) -match "`"Developer ID Application: .*\($([regex]::Escape($Team))\)`""
    if (-not $line) { throw "This Mac has no valid certificate 'Developer ID Application' of the team $Team." }
    $identity = [regex]::Match($line[0], '[0-9A-F]{40}').Value
    # A signature without a team must not have the hardened runtime: the program could not load its own libraries
    $options = @('--force', '--timestamp', '--options', 'runtime')
}

if ($DiskImage) {
    Invoke-Tool '/usr/bin/codesign' (@('--sign', $identity) + $options.Where({ $_ -notin '--options', 'runtime' }) + $DiskImage) | Out-Null
    if ($Team -eq '-') { return }
    if (-not $NotaryProfile) { throw 'A profile of notarytool is needed (OD_MAC_NOTARY_PROFILE): macOS refuses a signed application that Apple has not checked.' }
    Write-Host '==> Apple checks the disk image, usually some minutes...'
    $answer = Invoke-Tool '/usr/bin/xcrun' @('notarytool', 'submit', $DiskImage, '--keychain-profile', $NotaryProfile, '--wait', '--output-format', 'json') | Where-Object { $_ -is [string] } | Join-String -Separator "`n" | ConvertFrom-Json
    if ($answer.status -ne 'Accepted') {
        $log = Invoke-Tool '/usr/bin/xcrun' @('notarytool', 'log', $answer.id, '--keychain-profile', $NotaryProfile)
        throw "Apple's answer: $($answer.status)`n$($log -join "`n")"
    }
    Invoke-Tool '/usr/bin/xcrun' @('stapler', 'staple', $DiskImage) | Out-Null
    Invoke-Tool '/usr/bin/xcrun' @('stapler', 'validate', $DiskImage) | Out-Null
    Invoke-Tool '/usr/sbin/spctl' @('--assess', '--type', 'open', '--context', 'context:primary-signature', $DiskImage) | Out-Null
    Write-Host "Signed, checked by Apple, with its ticket: $DiskImage"
    return
}

# .NET compiles code while it runs, and is the one that is installed on the Mac, signed by Microsoft
$entitlements = Join-Path $PSScriptRoot 'OpenDevelop.entitlements'
$bytes = [byte[]]::new(16)
function Get-MachOType([string]$file) {
    $stream = [IO.File]::OpenRead($file)
    try {
        if ($stream.Read($bytes, 0, 16) -lt 16) { return 0 }
        $magic = [BitConverter]::ToUInt32($bytes, 0)
        # One with several architectures; a class file of Java has the same start and a larger number there
        if ($magic -eq 3199925962 -and $bytes[4] -eq 0 -and $bytes[5] -eq 0 -and $bytes[6] -eq 0 -and $bytes[7] -le 20) {
            $entry = [byte[]]::new(4)
            [void]$stream.Read($entry, 0, 4)
            [Array]::Reverse($entry)
            $stream.Position = [BitConverter]::ToUInt32($entry, 0)
            [void]$stream.Read($bytes, 0, 16)
            $magic = [BitConverter]::ToUInt32($bytes, 0)
        }
        if ($magic -eq 4277009103) { return [BitConverter]::ToInt32($bytes, 12) }
        return 0
    }
    finally { $stream.Dispose() }
}

$code = @(Get-ChildItem (Join-Path $Application 'Contents/Resources') -Recurse -File -Force | Where-Object { -not $_.LinkTarget } |
    ForEach-Object { $type = Get-MachOType $_.FullName; if ($type) { [pscustomobject]@{ Path = $_.FullName; IsProgram = $type -eq 2; Hash = (Get-FileHash $_.FullName).Hash } } })
Write-Host "==> Signing $($code.Count) programs and libraries..."
foreach ($group in $code | Group-Object Hash) {
    $first = $group.Group[0]
    # codesign writes a new file, so equal files are linked again as deduplicate-runtime-files.sh linked them
    $rights = $first.IsProgram ? @('--entitlements', $entitlements) : @()
    Invoke-Tool '/usr/bin/codesign' (@('--sign', $identity) + $options + $rights + $first.Path) | Out-Null
    foreach ($same in $group.Group | Select-Object -Skip 1) {
        Remove-Item -LiteralPath $same.Path
        Invoke-Tool '/bin/ln' @($first.Path, $same.Path) | Out-Null
    }
}
Invoke-Tool '/usr/bin/codesign' (@('--sign', $identity) + $options + '--entitlements' + $entitlements + $Application) | Out-Null
Invoke-Tool '/usr/bin/codesign' @('--verify', '--deep', '--strict', $Application) | Out-Null
Write-Host "Signed: $Application"
