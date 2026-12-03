$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ('od-razor-test-' + [guid]::NewGuid().ToString('N'))
$feed = Join-Path $root 'feed'
$destination = Join-Path $root 'payload'
New-Item -ItemType Directory -Path $feed -Force | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem
try {
    $files = @('roslyn-language-server.dll', 'Targets/Microsoft.CSharpExtension.DesignTime.targets',
        'Microsoft.VisualStudioCode.RazorExtension.dll', 'Microsoft.CodeAnalysis.Razor.Workspaces.dll',
        'Microsoft.CodeAnalysis.Remote.Razor.dll', 'Microsoft.CodeAnalysis.Razor.Compiler.dll',
        'Microsoft.AspNetCore.Razor.Utilities.Shared.dll', 'Microsoft.CodeAnalysis.ExternalAccess.RazorCompiler.dll')
    foreach ($rid in @('win-x64', 'win-arm64')) {
        $package = Join-Path $feed "LeXtudio.Roslyn.LanguageServer.$rid.1.0.0.nupkg"
        $zip = [IO.Compression.ZipFile]::Open($package, [IO.Compression.ZipArchiveMode]::Create)
        try {
            $entry = $zip.CreateEntry("LeXtudio.Roslyn.LanguageServer.$rid.nuspec")
            $writer = [IO.StreamWriter]::new($entry.Open())
            try { $writer.Write("<package><metadata><id>LeXtudio.Roslyn.LanguageServer.$rid</id><version>1.0.0</version></metadata></package>") } finally { $writer.Dispose() }
            foreach ($file in $files) {
                $entry = $zip.CreateEntry("tools/net10.0/$rid/$file")
                $writer = [IO.StreamWriter]::new($entry.Open())
                try { $writer.Write($rid) } finally { $writer.Dispose() }
            }
            $entry = $zip.CreateEntry('ThirdPartyNotices.rtf')
            $writer = [IO.StreamWriter]::new($entry.Open())
            try { $writer.Write('notice') } finally { $writer.Dispose() }
        } finally { $zip.Dispose() }
    }
    $script = Join-Path $PSScriptRoot '../stage-razor-server.ps1'
    & $script -Destination $destination -FeedPath $feed -Version '1.0.0' -Rids @('win-x64', 'win-arm64')
    $manifest = Get-Content -LiteralPath (Join-Path $destination 'razor-language-server.manifest.json') -Raw | ConvertFrom-Json
    foreach ($rid in @('win-x64', 'win-arm64')) {
        $expected = (Get-FileHash -Algorithm SHA256 (Join-Path $feed "LeXtudio.Roslyn.LanguageServer.$rid.1.0.0.nupkg")).Hash
        if ($manifest.rids.$rid.artifactSha256 -ne $expected) { throw "Incorrect hash for $rid" }
        if (-not (Test-Path (Join-Path $destination "extensions/$rid/Microsoft.VisualStudioCode.RazorExtension.dll"))) { throw "Missing extension for $rid" }
        if (-not (Test-Path (Join-Path $destination "licenses/$rid/ThirdPartyNotices.rtf"))) { throw "Missing notices for $rid" }
    }
    Remove-Item -LiteralPath (Join-Path $feed 'LeXtudio.Roslyn.LanguageServer.win-arm64.1.0.0.nupkg')
    $failed = $false
    try { & $script -Destination $destination -FeedPath $feed -Version '1.0.0' -Rids @('win-x64', 'win-arm64') } catch { $failed = $true }
    if (-not $failed -or -not (Test-Path (Join-Path $destination 'server/win-arm64/roslyn-language-server.dll'))) { throw 'Missing package did not preserve the previous payload' }
    $failed = $false
    try { & $script -Destination $destination -FeedPath $feed -Version '../bad' -Rids @('win-x64') } catch { $failed = $true }
    if (-not $failed) { throw 'Invalid package version was accepted' }
    Write-Host 'Razor payload staging passed.'
} finally {
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}
