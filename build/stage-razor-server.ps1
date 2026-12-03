[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Destination,
    [Parameter(Mandatory)][string]$FeedPath,
    [string]$NuGetPackageRoot,
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string[]]$Rids
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
if ($Version -notmatch '^[0-9A-Za-z][0-9A-Za-z.-]*$') { throw "Invalid Razor package version: $Version" }
if ($Rids.Count -eq 0 -or @($Rids | Select-Object -Unique).Count -ne $Rids.Count) { throw 'Razor RIDs must be non-empty and unique.' }
$extensionFiles = @(
    'Microsoft.VisualStudioCode.RazorExtension.dll', 'Microsoft.CodeAnalysis.Razor.Workspaces.dll',
    'Microsoft.CodeAnalysis.Remote.Razor.dll', 'Microsoft.CodeAnalysis.Razor.Compiler.dll',
    'Microsoft.AspNetCore.Razor.Utilities.Shared.dll', 'Microsoft.CodeAnalysis.ExternalAccess.RazorCompiler.dll'
)
$manifest = [ordered]@{ schemaVersion = 2; release = $Version; rids = [ordered]@{} }
$stage = Join-Path ([IO.Path]::GetTempPath()) ('od-razor-stage-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
try {
    foreach ($rid in $Rids) {
        if ($rid -notin @('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64', 'osx-arm64')) { throw "Unsupported Razor RID: $rid" }
        $package = Join-Path $FeedPath "LeXtudio.Roslyn.LanguageServer.$rid.$Version.nupkg"
        if (-not (Test-Path -LiteralPath $package -PathType Leaf) -and $NuGetPackageRoot) {
            $id = "lextudio.roslyn.languageserver.$rid"
            $package = Join-Path $NuGetPackageRoot "$id/$($Version.ToLowerInvariant())/$id.$($Version.ToLowerInvariant()).nupkg"
        }
        if (-not (Test-Path -LiteralPath $package -PathType Leaf)) { throw "Missing Razor package: $package" }
        $hash = (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash
        $prefix = "tools/net10.0/$rid/"
        $archive = [IO.Compression.ZipFile]::OpenRead($package)
        try {
            $nuspec = @($archive.Entries | Where-Object { $_.FullName -notmatch '/' -and $_.Name -like '*.nuspec' })
            if ($nuspec.Count -ne 1) { throw "Razor package must contain exactly one root nuspec: $package" }
            $reader = [IO.StreamReader]::new($nuspec[0].Open())
            try { [xml]$metadata = $reader.ReadToEnd() } finally { $reader.Dispose() }
            $actualId = $metadata.SelectSingleNode("//*[local-name()='metadata']/*[local-name()='id']").InnerText.Trim()
            $actualVersion = $metadata.SelectSingleNode("//*[local-name()='metadata']/*[local-name()='version']").InnerText.Trim()
            if ($actualId -ne "LeXtudio.Roslyn.LanguageServer.$rid" -or $actualVersion -ne $Version) {
                throw "Unexpected Razor package identity $actualId $actualVersion in $package"
            }
            foreach ($entry in $archive.Entries) {
                if ($entry.FullName -in @('README.md', 'ThirdPartyNotices.rtf')) {
                    $noticeDir = Join-Path $stage "licenses/$rid"
                    New-Item -ItemType Directory -Path $noticeDir -Force | Out-Null
                    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $noticeDir $entry.FullName))
                    continue
                }
                if (-not $entry.FullName.StartsWith($prefix, [StringComparison]::Ordinal) -or $entry.FullName.EndsWith('/')) { continue }
                $relative = $entry.FullName.Substring($prefix.Length)
                $root = [IO.Path]::GetFullPath((Join-Path $stage "server/$rid"))
                $target = [IO.Path]::GetFullPath((Join-Path $root $relative))
                if (-not $target.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::Ordinal)) { throw "Invalid package entry: $($entry.FullName)" }
                New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($target)) -Force | Out-Null
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target)
            }
        } finally { $archive.Dispose() }
        $server = Join-Path $stage "server/$rid"
        foreach ($required in @('roslyn-language-server.dll', 'Targets/Microsoft.CSharpExtension.DesignTime.targets') + $extensionFiles) {
            if (-not (Test-Path -LiteralPath (Join-Path $server $required) -PathType Leaf)) { throw "Razor package $rid lacks $required" }
        }
        $extensions = Join-Path $stage "extensions/$rid"
        New-Item -ItemType Directory -Path $extensions -Force | Out-Null
        foreach ($file in $extensionFiles) { Copy-Item -LiteralPath (Join-Path $server $file) -Destination $extensions }
        $manifest.rids[$rid] = [ordered]@{
            artifactSha256 = $hash; entryPoint = "server/$rid/roslyn-language-server.dll"
            extension = "extensions/$rid/Microsoft.VisualStudioCode.RazorExtension.dll"
            designTimeTargets = "server/$rid/Targets/Microsoft.CSharpExtension.DesignTime.targets"
            arguments = @('--stdio', '--telemetryLevel', 'off')
        }
    }
    $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $stage 'razor-language-server.manifest.json') -Encoding utf8
    if (Test-Path -LiteralPath $Destination) { Remove-Item -LiteralPath $Destination -Recurse -Force }
    New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($Destination)) -Force | Out-Null
    Move-Item -LiteralPath $stage -Destination $Destination
} finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
}
