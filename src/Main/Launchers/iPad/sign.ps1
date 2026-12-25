#!/usr/bin/env pwsh
# Signs what build.ps1 made, artifacts/ipad/OpenDevelop.app, for a registered iPad.
#
#   sign.ps1 [-BundleId <id>]
#
# Uses the installed provisioning profile of exactly that id and this Mac's certificate for it. Creates and renews nothing. Without -BundleId
# the application keeps the id of its project. It prints nothing of the profile but its last day.
param([string]$BundleId)

. "$PSScriptRoot/../Shared/files.ps1"

$app = Get-FullPath "$PSScriptRoot/../../../../artifacts/ipad/OpenDevelop.app"
if (-not [IO.File]::Exists("$app/Info.plist")) { throw "$app is missing. Build it with build.ps1." }
if (-not $BundleId) { $BundleId = & plutil -extract CFBundleIdentifier raw "$app/Info.plist" }

$work = [IO.Directory]::CreateTempSubdirectory('od-sign-').FullName
try {
    $chosen = $null
    $expired = $null
    foreach ($file in Get-ChildItem "$HOME/Library/Developer/Xcode/UserData/Provisioning Profiles", "$HOME/Library/MobileDevice/Provisioning Profiles" -Filter *.mobileprovision -ErrorAction Ignore) {
        & security cms -D -i $file.FullName -o "$work/profile.plist" 2>$null
        if ($LASTEXITCODE -ne 0) { continue }
        $id = & plutil -extract Entitlements.application-identifier raw "$work/profile.plist" 2>$null
        if ("$id" -notmatch '^[^.]+\.(.+)$' -or $Matches[1] -cne $BundleId) { continue }
        $end = [DateTimeOffset]::Parse((& plutil -extract ExpirationDate raw "$work/profile.plist"))
        if ($end -le [DateTimeOffset]::Now) { $expired = $end; continue }
        if (-not $chosen -or $end -gt $lastDay) {
            $chosen = $file.FullName
            $lastDay = $end
            [IO.File]::Copy("$work/profile.plist", "$work/chosen.plist", $true)
        }
    }
    if (-not $chosen) {
        throw ($expired ? "The provisioning profile for $BundleId expired on $($expired.ToString('yyyy-MM-dd')). Renew it in Xcode." : "This Mac has no provisioning profile for $BundleId. Make one in Xcode.")
    }

    # The certificates that the profile allows, and of these the one whose private key is here.
    $allowed = for ($i = 0; $i -lt [int](& plutil -extract DeveloperCertificates raw "$work/chosen.plist"); $i++) {
        [Convert]::ToHexString([Security.Cryptography.SHA1]::HashData([Convert]::FromBase64String((& plutil -extract "DeveloperCertificates.$i" raw "$work/chosen.plist"))))
    }
    $certificate = (& security find-identity -v -p codesigning).ForEach({ if ($_ -match '\b([0-9A-F]{40})\b') { $Matches[1] } }).Where({ $_ -cin $allowed }, 'First')
    if (-not $certificate) { throw "This Mac has no valid certificate of the profile for $BundleId." }

    & plutil -extract Entitlements xml1 -o "$work/entitlements.plist" "$work/chosen.plist"
    & plutil -replace CFBundleIdentifier -string $BundleId "$app/Info.plist"
    [IO.File]::Copy($chosen, "$app/embedded.mobileprovision", $true)

    function Add-Signature([string]$path, [string[]]$more = @()) {
        $answer = & codesign --force --sign $certificate[0] --timestamp=none @more $path 2>&1
        if ($LASTEXITCODE -ne 0) { throw "$([IO.Path]::GetFileName($path)) was not signed: $($answer -replace '[0-9A-F]{40}', '<id>')" }
    }
    # From the inside to the outside.
    foreach ($library in @(Get-ChildItem "$app/Frameworks" -Directory -Filter *.framework) + @(Get-ChildItem $app -Recurse -File -Filter *.dylib)) { Add-Signature $library.FullName }
    Add-Signature $app '--entitlements', "$work/entitlements.plist"
    & codesign --verify --deep --strict $app
    if ($LASTEXITCODE -ne 0) { throw 'The signature is not valid.' }
    "Signed as $BundleId; the profile is valid until $($lastDay.ToString('yyyy-MM-dd'))"
}
finally { [IO.Directory]::Delete($work, $true) }
