[CmdletBinding()]
param(
    [string]$FeedPath = (Join-Path $PSScriptRoot 'artifacts/openavalon-feed'),
    [switch]$Force,
    [switch]$Plan
)

$ErrorActionPreference = 'Stop'

# This is the exact closure OpenAvalon publishes to lextudio GitHub Packages. Keep it explicit so a sync
# downloads exactly what the publish workflow produces. Every ProGPU.* package this checkout restores is in it,
# including ProGPU.Fonts.Inter/Noto and ProGPU.Media.Editing (published since the closure was widened); none comes
# from nuget.org, and NuGet.config maps ProGPU.* wholesale to the lextudio/local sources.
$openAvalonPackages = @(
    'LibreWPF.Interop', 'LibreWPF.ProGPU', 'LibreWPF.Sdk', 'LibreWPF.Transport', 'LibreWPF.Xaml.SourceGenerator',
    'LibreWinForms.ProGPU', 'LibreWinForms.Sdk', 'LibreWinForms.System.Windows.Forms', 'LibreWinForms.WindowsFormsIntegration',
    'ProGPU.Avalonia', 'ProGPU.Backend', 'ProGPU.Backend.Dawn', 'ProGPU.Backend.Dawn.Android', 'ProGPU.Backend.Dx12', 'ProGPU.Backend.Native', 'ProGPU.Native.Sdk', 'ProGPU.Compute',
    'ProGPU.DirectX', 'ProGPU.Layout', 'ProGPU.Media', 'ProGPU.Media.Scene', 'ProGPU.RichText', 'ProGPU.RichText.Native', 'ProGPU.Scene', 'ProGPU.SkiaSharp',
    'ProGPU.System.Drawing.Common', 'ProGPU.Text', 'ProGPU.Text.Shaping', 'ProGPU.Transpiler', 'ProGPU.Vector',
    'ProGPU.Virtualization', 'ProGPU.WinRT', 'ProGPU.WinUI',
    'ProGPU.Scene.Native', 'ProGPU.Media.Editing', 'ProGPU.Fonts.Inter', 'ProGPU.Fonts.Noto',
    'ProGPU.Android', 'ProGPU.Android.Media', 'ProGPU.iOS', 'ProGPU.Apple.Media'
)

function Get-XmlPropertyValue([string]$Path, [string]$PropertyName) {
    [xml]$xml = Get-Content -LiteralPath $Path -Raw
    $node = $xml.SelectSingleNode("//*[local-name()='$PropertyName']")
    if ($null -eq $node -or [string]::IsNullOrWhiteSpace($node.InnerText)) {
        throw "Could not find a non-empty $PropertyName property in $Path."
    }
    return $node.InnerText.Trim()
}

# The version a package is pinned to in Directory.Packages.props: a literal Version="x" or a $(Property)
# that Get-XmlPropertyValue can resolve.
function Get-CentralPackageVersion([string]$Path, [string]$PackageId) {
    [xml]$xml = Get-Content -LiteralPath $Path -Raw
    $node = $xml.SelectSingleNode("//*[local-name()='PackageVersion'][@Include='$PackageId']")
    $version = if ($null -ne $node) { $node.GetAttribute('Version').Trim() } else { '' }
    if ($version -match '^\$\((?<name>[^)]+)\)$') { $version = Get-XmlPropertyValue $Path $Matches['name'] }
    if ([string]::IsNullOrWhiteSpace($version)) { throw "Could not find a Version for $PackageId in $Path." }
    return $version
}

function Test-NuGetPackage([string]$Path, [string]$PackageId, [string]$Version) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $false }
    try {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive = [System.IO.Compression.ZipFile]::OpenRead($Path)
        try {
            $nuspec = $archive.Entries | Where-Object { $_.FullName -notmatch '/' -and $_.Name -like '*.nuspec' } | Select-Object -First 1
            if ($null -eq $nuspec) { return $false }
            $reader = [IO.StreamReader]::new($nuspec.Open())
            try { [xml]$manifest = $reader.ReadToEnd() } finally { $reader.Dispose() }
            $actualId = $manifest.SelectSingleNode("//*[local-name()='metadata']/*[local-name()='id']").InnerText.Trim()
            $actualVersion = $manifest.SelectSingleNode("//*[local-name()='metadata']/*[local-name()='version']").InnerText.Trim()
            return $actualId -eq $PackageId -and $actualVersion -eq $Version
        } finally { $archive.Dispose() }
    } catch { return $false }
}

# The receipt records what was verified: the id, the version and, for the OpenAvalon closure, the openavalon commit
# from the version pin. openavalon now publishes under a unique version per run, so a version bump alone
# publish apart; a receipt written for another commit no longer matches and the package is fetched again.
function Get-ReceiptText([string]$PackageId, [string]$Version, [string]$Closure) {
    if ([string]::IsNullOrWhiteSpace($Closure)) { return "$PackageId`n$Version" }
    return "$PackageId`n$Version`n$Closure"
}

function Test-VerifiedNuGetPackage([string]$Path, [string]$PackageId, [string]$Version, [string]$Closure) {
    $receipt = "$Path.verified"
    return (Test-NuGetPackage $Path $PackageId $Version) -and
        (Test-Path -LiteralPath $receipt -PathType Leaf) -and
        ((Get-Content -LiteralPath $receipt -Raw).Trim() -eq (Get-ReceiptText $PackageId $Version $Closure))
}

$globalJson = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'global.json') -Raw | ConvertFrom-Json
$sdkVersion = $globalJson.'msbuild-sdks'.'LibreWPF.Sdk'
if ([string]::IsNullOrWhiteSpace($sdkVersion)) { throw 'global.json does not pin LibreWPF.Sdk.' }

$libreWinFormsVersion = Get-XmlPropertyValue (Join-Path $PSScriptRoot 'Directory.Build.props') 'ProGpuWpfLibreWinFormsPackageVersion'
$proGpuVersion = Get-XmlPropertyValue (Join-Path $PSScriptRoot 'Directory.Build.props') 'ProGpuPackageVersion'
# LibreWPF and LibreWinForms share one version. ProGPU is versioned on its own since openavalon split it off
# (preview.70.<run>.<attempt> beside LibreWPF's preview.69.<run>.<attempt>), so every ProGPU.* package of the
# closure, and LibreWPF.Interop, which ProGPU builds, is fetched at ProGpuPackageVersion; both versions come
# from the same publish run.
if ($sdkVersion -ne $libreWinFormsVersion) {
    throw "The OpenAvalon package closure requires one LibreWPF/LibreWinForms version, but this checkout requests LibreWPF.Sdk $sdkVersion and LibreWinForms $libreWinFormsVersion. Update the package pins."
}
# openavalon now publishes under a unique version per run (preview.69.<run>.<attempt>), so the
# version alone distinguishes one publish from another and the openavalon commit receipt is no
# longer needed for cache-busting. Keep $closureCommit empty so the receipt is just id + version.
$closureCommit = ''
$libGhosttyVersion = Get-XmlPropertyValue (Join-Path $PSScriptRoot 'Directory.Packages.props') 'LibGhosttyNetVersion'
# The AvalonEdit and AvalonDock forks, which used to be submodules here, publish to the same GitHub
# Packages endpoint from their own workflows; their versions are the central pins.
$forkPackages = @(
    'ICSharpCode.AvalonEdit.LibreWPF',
    'ICSharpCode.AvalonEdit.TextMate.LibreWPF',
    'LeXtudio.Wpf.Toolkit',
    # The lextudio/WinAppVSCE fork's Surface payload (content only), used by the WinUI Surface design backend of the
    # WinUI designer add-in in opendevelop-addins, which restores it from this feed.
    'LeXtudio.WinUISurface',
    'Dirkster.AvalonDock.Core', 'Dirkster.AvalonDock.LibreWPF', 'Dirkster.AvalonDock.Serializer.Xml',
    # Themes.VS2013 depends on the VS theme package: synchronize the complete restore closure.
    'Dirkster.AvalonDock.Themes.VS.LibreWPF', 'Dirkster.AvalonDock.Themes.VS2013.LibreWPF',
    # The lextudio/vs-editor-api fork's MIT builds of the VS editor contract assemblies (Microsoft's ids).
    'Microsoft.VisualStudio.CoreUtility', 'Microsoft.VisualStudio.Text.Data', 'Microsoft.VisualStudio.Text.Logic', 'Microsoft.VisualStudio.Text.UI'
) | ForEach-Object { [pscustomobject]@{ Id = $_; Version = Get-CentralPackageVersion (Join-Path $PSScriptRoot 'Directory.Packages.props') $_ } }
# DevFlow, the in-process automation agent (and CliclickSharp, the pointer helper it ships), is published to the same
# endpoint, and the GitHub build of 0.3.1 is not the nuget.org one: it ships a native CliclickSharp.arm64.exe next to the
# x64 one, different build targets and a different Agent.Core.dll (9.9 MB against 7.7 MB). It is copied into the local
# feed like the rest, so it gets the same verification and refresh path, and consumed from there.
$devFlowPackages = @(
    'LeXtudio.DevFlow.Agent.Core', 'LeXtudio.DevFlow.Agent.LibreWpf'
) | ForEach-Object { [pscustomobject]@{ Id = $_; Version = Get-CentralPackageVersion (Join-Path $PSScriptRoot 'Directory.Packages.props') $_ } }
# The bundled fonts, published by lextudio/fonts.
$fontPackages = @(
    'LeXtudio.Fonts.OpenMono', 'LeXtudio.Fonts.OpenMonoNerd', 'LeXtudio.Fonts.MapleMonoCN'
) | ForEach-Object { [pscustomobject]@{ Id = $_; Version = Get-CentralPackageVersion (Join-Path $PSScriptRoot 'Directory.Packages.props') $_ } }
$wpfHotReloadPackages = @('WpfHotReload.Runtime') | ForEach-Object { [pscustomobject]@{ Id = $_; Version = Get-CentralPackageVersion (Join-Path $PSScriptRoot 'Directory.Packages.props') $_ } }
$sharpDbgPackages = @(
    'LeXtudio.SharpDbg.Cli', 'LeXtudio.SharpDbg.AndroidAgent'
) | ForEach-Object { [pscustomobject]@{ Id = $_; Version = Get-CentralPackageVersion (Join-Path $PSScriptRoot 'Directory.Packages.props') $_ } }
# lextudio's open-source Roslyn language server, one package per shipped RID. Skipped while the central pin is empty
# (not published yet), so a checkout without the pin keeps syncing.
[xml]$packagesProps = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Directory.Packages.props') -Raw
$roslynLanguageServerNode = $packagesProps.SelectSingleNode("//*[local-name()='RoslynLanguageServerVersion']")
$roslynLanguageServerVersion = if ($null -ne $roslynLanguageServerNode) { $roslynLanguageServerNode.InnerText.Trim() } else { '' }
$roslynLanguageServerPackages = @()
if (-not [string]::IsNullOrWhiteSpace($roslynLanguageServerVersion)) {
    $roslynLanguageServerPackages = @('win-x64', 'win-arm64', 'osx-arm64', 'linux-x64', 'linux-arm64') |
        ForEach-Object { [pscustomobject]@{ Id = "LeXtudio.Roslyn.LanguageServer.$_"; Version = $roslynLanguageServerVersion } }
}
# lextudio's fsautocomplete, the F# language server the F# Binding ships. Skipped while its central pin is empty.
$fsAutoCompleteNode = $packagesProps.SelectSingleNode("//*[local-name()='FsAutoCompleteVersion']")
$fsAutoCompleteVersion = if ($null -ne $fsAutoCompleteNode) { $fsAutoCompleteNode.InnerText.Trim() } else { '' }
$fsAutoCompletePackages = @()
if (-not [string]::IsNullOrWhiteSpace($fsAutoCompleteVersion)) {
    $fsAutoCompletePackages = @([pscustomobject]@{ Id = 'LeXtudio.FsAutoComplete'; Version = $fsAutoCompleteVersion })
}
# OpenDevelop.Node.Sdk, the MSBuild SDK of Node projects the TypeScript add-in ships. Skipped while its central pin is empty.
$nodeSdkNode = $packagesProps.SelectSingleNode("//*[local-name()='OpenDevelopNodeSdkVersion']")
$nodeSdkVersion = if ($null -ne $nodeSdkNode) { $nodeSdkNode.InnerText.Trim() } else { '' }
$nodeSdkPackages = @()
if (-not [string]::IsNullOrWhiteSpace($nodeSdkVersion)) {
    $nodeSdkPackages = @([pscustomobject]@{ Id = 'OpenDevelop.Node.Sdk'; Version = $nodeSdkVersion })
}
# Only the OpenAvalon closure carries the openavalon commit; the other packages are published separately.
$packages = @($openAvalonPackages | ForEach-Object { [pscustomobject]@{ Id = $_; Version = $(if ($_ -eq 'LibreWPF.Interop' -or $_.StartsWith('ProGPU.', [StringComparison]::Ordinal)) { $proGpuVersion } else { $sdkVersion }); Closure = $closureCommit } }) +
    [pscustomobject]@{ Id = 'LibGhostty.Net'; Version = $libGhosttyVersion; Closure = '' } +
    @($forkPackages + $devFlowPackages + $fontPackages + $wpfHotReloadPackages + $sharpDbgPackages + $roslynLanguageServerPackages + $fsAutoCompletePackages + $nodeSdkPackages | ForEach-Object { [pscustomobject]@{ Id = $_.Id; Version = $_.Version; Closure = '' } })

Write-Host "OpenAvalon local feed: $FeedPath"
Write-Host "OpenAvalon package version: $sdkVersion, ProGPU $proGpuVersion ($($openAvalonPackages.Count) packages); LibGhostty.Net $libGhosttyVersion; $($forkPackages.Count) AvalonEdit/AvalonDock fork packages; $($devFlowPackages.Count) DevFlow packages; $($fontPackages.Count) font packages; $($sharpDbgPackages.Count) SharpDbg packages; $($roslynLanguageServerPackages.Count) Roslyn language-server packages; $($fsAutoCompletePackages.Count) fsautocomplete packages; $($nodeSdkPackages.Count) Node SDK packages"
if ($Plan) {
    $packages | ForEach-Object { Write-Host "  $($_.Id) $($_.Version)" }
    exit 0
}

if (-not $Force -and (@($packages | Where-Object {
    -not (Test-VerifiedNuGetPackage (Join-Path $FeedPath "$($_.Id).$($_.Version).nupkg") $_.Id $_.Version $_.Closure)
}).Count -eq 0)) {
    Write-Host 'Local package feed is already complete.'
    # This script is dot-sourced by build.ps1/dist.ps1.  `exit` here would terminate the
    # invoking build instead of merely skipping an unnecessary authenticated download.
    return
}

# Two ways to authenticate, because the GitHub CLI is not something every contributor has: gh (the shortest
# path) or a token in the environment. Environment variables only - a -Token parameter would put the
# credential on the command line, where every process on the machine can read it.
# gh comes first; the environment token is the fallback, and whichever one GitHub rejects for packages (an
# under-scoped token is common) is skipped for the other before the sync gives up.
$gh = Get-Command gh -ErrorAction SilentlyContinue
$environmentToken = if (-not [string]::IsNullOrWhiteSpace($env:OD_GITHUB_TOKEN)) {
    $env:OD_GITHUB_TOKEN.Trim()
} elseif (-not [string]::IsNullOrWhiteSpace($env:GITHUB_TOKEN)) {
    $env:GITHUB_TOKEN.Trim()
} else {
    $null
}

$credentials = [System.Collections.Generic.List[object]]::new()
if ($null -ne $gh) {
    $ghToken = (& $gh.Source auth token --hostname github.com 2>$null | Out-String).Trim()
    $ghLogin = if ([string]::IsNullOrWhiteSpace($ghToken)) { '' } else { (& $gh.Source api user --jq '.login' 2>$null | Out-String).Trim() }
    if (-not [string]::IsNullOrWhiteSpace($ghToken) -and -not [string]::IsNullOrWhiteSpace($ghLogin)) {
        $credentials.Add([pscustomobject]@{ Source = 'gh'; Login = $ghLogin; Token = $ghToken })
    }
}
if (-not [string]::IsNullOrWhiteSpace($environmentToken)) {
    # Basic auth needs a user name; ask GitHub whose token this is. A token that may not read /user
    # (a fine-grained token without that permission) still works for packages with the conventional
    # x-access-token name.
    $environmentLogin = ''
    try {
        $userClient = [System.Net.Http.HttpClient]::new()
        $userClient.Timeout = [TimeSpan]::FromSeconds(30)
        $userClient.DefaultRequestHeaders.Authorization = [System.Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $environmentToken)
        $userClient.DefaultRequestHeaders.UserAgent.ParseAdd('OpenDevelop-openavalon-feed-sync')
        try {
            $environmentLogin = [string](($userClient.GetStringAsync('https://api.github.com/user').GetAwaiter().GetResult() | ConvertFrom-Json).login)
        } finally {
            $userClient.Dispose()
        }
    } catch {
        $environmentLogin = ''
    }
    if ([string]::IsNullOrWhiteSpace($environmentLogin)) {
        $environmentLogin = 'x-access-token'
    }
    if (-not ($credentials | Where-Object { $_.Token -eq $environmentToken })) {
        $credentials.Add([pscustomobject]@{ Source = 'environment'; Login = $environmentLogin; Token = $environmentToken })
    }
}
if ($credentials.Count -eq 0) {
    throw 'No usable GitHub credential to read lextudio GitHub Packages. Either run gh auth login followed by gh auth refresh -h github.com -s read:packages, or set OD_GITHUB_TOKEN (or GITHUB_TOKEN) to a token that has the read:packages scope.'
}

# Keep the credential entirely in this process: it is never placed in NuGet.config, an environment
# variable, a command argument, or stdout. GitHub Packages' NuGet endpoint uses HTTP Basic auth.
$token = $null
$client = $null
try {
    $index = $null
    $rejected = [System.Collections.Generic.List[string]]::new()
    foreach ($credential in $credentials) {
        $client = [System.Net.Http.HttpClient]::new()
        $client.Timeout = [TimeSpan]::FromMinutes(15)
        $credentialBytes = [Text.Encoding]::UTF8.GetBytes("$($credential.Login):$($credential.Token)")
        $client.DefaultRequestHeaders.Authorization = [System.Net.Http.Headers.AuthenticationHeaderValue]::new('Basic', [Convert]::ToBase64String($credentialBytes))
        $client.DefaultRequestHeaders.UserAgent.ParseAdd('OpenDevelop-openavalon-feed-sync')
        try {
            $index = $client.GetStringAsync('https://nuget.pkg.github.com/lextudio/index.json').GetAwaiter().GetResult() | ConvertFrom-Json
            $token = $credential.Token
            break
        } catch {
            $rejected.Add("$($credential.Source) credential: $($_.Exception.Message)")
            $client.Dispose()
            $client = $null
        }
    }
    if ($null -eq $client) {
        throw "Could not read lextudio GitHub Packages with any available credential ($($rejected -join '; ')). Grant the GitHub CLI package access with gh auth refresh -h github.com -s read:packages, or set OD_GITHUB_TOKEN (or GITHUB_TOKEN) to a token with the read:packages scope."
    }

    $flatContainer = @($index.resources | Where-Object { $_.'@type' -like 'PackageBaseAddress/*' } | Select-Object -First 1).'@id'
    if ([string]::IsNullOrWhiteSpace($flatContainer)) {
        throw 'The lextudio GitHub Packages service index did not expose a NuGet flat-container endpoint.'
    }
    if (-not $flatContainer.EndsWith('/')) { $flatContainer += '/' }

    New-Item -ItemType Directory -Force -Path $FeedPath | Out-Null
    foreach ($package in $packages) {
        $packageId = [string]$package.Id
        $packageVersion = [string]$package.Version
        $packageClosure = [string]$package.Closure
        $id = $packageId.ToLowerInvariant()
        $version = $packageVersion.ToLowerInvariant()
        $fileName = "$packageId.$packageVersion.nupkg"
        $destination = Join-Path $FeedPath $fileName
        if (-not $Force -and (Test-VerifiedNuGetPackage $destination $packageId $packageVersion $packageClosure)) {
            Write-Host "Already present: $fileName"
            continue
        }

        $versionsUri = "$flatContainer$id/index.json"
        $publishedVersions = ($client.GetStringAsync($versionsUri).GetAwaiter().GetResult() | ConvertFrom-Json).versions
        if ($publishedVersions -notcontains $packageVersion) {
            throw "GitHub Packages does not contain $packageId $packageVersion. Available versions include: $(($publishedVersions | Select-Object -Last 5) -join ', '). Update this checkout to a published package closure before syncing."
        }
        $base = "$flatContainer$id/$version/$id.$version.nupkg"
        $temporary = "$destination.partial"
        Remove-Item -LiteralPath $temporary -Force -ErrorAction SilentlyContinue
        try {
            # GitHub Packages exposes a NuGet flat container but, unlike nuget.org, does not
            # publish its optional .sha512 sidecar. HTTPS authenticates the transfer; opening the
            # archive below verifies that the downloaded bytes form a complete NuGet ZIP. Stream
            # large native packages to disk and retry transient network failures.
            $downloaded = $false
            for ($attempt = 1; $attempt -le 3 -and -not $downloaded; $attempt++) {
                try {
                    $response = $client.GetAsync($base, [Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
                    try {
                        $response.EnsureSuccessStatusCode() | Out-Null
                        $source = $response.Content.ReadAsStream()
                        $target = [IO.File]::Open($temporary, [IO.FileMode]::Create, [IO.FileAccess]::Write, [IO.FileShare]::None)
                        try { $source.CopyTo($target) } finally { $target.Dispose(); $source.Dispose() }
                        $downloaded = $true
                    } finally { $response.Dispose() }
                } catch {
                    Remove-Item -LiteralPath $temporary -Force -ErrorAction SilentlyContinue
                    if ($attempt -eq 3) { throw }
                    Start-Sleep -Seconds $attempt
                }
            }
            if (-not (Test-NuGetPackage $temporary $packageId $packageVersion)) { throw "Downloaded file is not the expected NuGet package: $fileName." }
            Move-Item -LiteralPath $temporary -Destination $destination -Force
            # NuGet reuses a version it has already extracted without asking its source again, so a package restored
            # earlier (DevFlow came from nuget.org) or republished under the same version would keep its old contents.
            # NuGet.config makes this checkout's artifacts/nuget-packages the global packages folder: drop the extracted
            # copy so the next restore extracts the file just copied.
            $extracted = Join-Path $PSScriptRoot "artifacts/nuget-packages/$id/$version"
            if (Test-Path -LiteralPath $extracted) {
                Remove-Item -LiteralPath $extracted -Recurse -Force
                Write-Host "Cleared the extracted copy of $packageId $packageVersion"
            }
            [IO.File]::WriteAllText("$destination.verified", (Get-ReceiptText $packageId $packageVersion $packageClosure) + "`n", [Text.UTF8Encoding]::new($false))
            Write-Host "Synced: $fileName"
        } finally {
            Remove-Item -LiteralPath $temporary -Force -ErrorAction SilentlyContinue
        }
    }
} catch {
    $detail = $_.Exception.Message
    if ($detail -notlike 'Could not read lextudio GitHub Packages*' -and $detail -match '401|403|Unauthorized|Forbidden') {
        throw "Could not read lextudio GitHub Packages with the credential in use. With gh: gh auth refresh -h github.com -s read:packages. With a token: make sure OD_GITHUB_TOKEN (or GITHUB_TOKEN) has the read:packages scope and is not expired."
    }
    throw
} finally {
    if ($null -ne $client) { $client.Dispose() }
    $token = $null
}
