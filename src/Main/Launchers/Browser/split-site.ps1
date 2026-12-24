# Replaces the files of a site that are too large for its server with compressed parts. It comes after build-site.ps1 and before
# stamp-site.ps1.
#
#   split-site.ps1 <site>
#
# Cloudflare takes files of up to 25 MiB. Each part is a zstd file of its own, in the folder parts, which the server sends with
# `Content-Encoding: zstd`, so the browser unpacks it. Page/wwwroot/parts.js gets the list and puts the parts together again.
param([Parameter(Mandatory)][string]$Site)

. "$PSScriptRoot/../Shared/files.ps1"

$limit = 25MB
$partSize = 48MB  # Before the compression.
$place = '{/* split-site.ps1 */}'

$Site = Get-FullPath $Site
$script = "$Site/parts.js"
$text = [IO.File]::ReadAllText($script)
if ($text.Split($place).Length -ne 2) { throw "$script has its list already, or no place for it" }
$folder = "$Site/parts"
if ([IO.Directory]::Exists($folder)) { throw "$folder is there already" }

[string[]]$large = [IO.DirectoryInfo]::new($Site).EnumerateFiles('*', [IO.SearchOption]::AllDirectories).Where({ $_.Length -gt $limit }).FullName
[Array]::Sort($large, [StringComparer]::Ordinal)
[void][IO.Directory]::CreateDirectory($folder)
$buffer = [byte[]]::new($partSize)
$counts = foreach ($file in $large) {
    $stream = [IO.File]::OpenRead($file)
    try {
        for ($count = 0; ($read = $stream.ReadAtLeast($buffer, $partSize, $false)) -gt 0; $count++) {
            $part = [IO.File]::Create("$folder/$($large.IndexOf($file))-$count")
            try { $part.Write($buffer, 0, $read) } finally { $part.Dispose() }
        }
    }
    finally { $stream.Dispose() }
    $count
}
Push-Location $PSScriptRoot  # For the repository's global.json.
try {
    & ($env:DOTNET ? $env:DOTNET : 'dotnet') run compress.cs -- $folder
    if ($LASTEXITCODE -ne 0) { throw 'The parts were not compressed.' }
}
finally { Pop-Location }

$files = [ordered]@{}
for ($i = 0; $i -lt $large.Length; $i++) {
    $relative = $large[$i].Substring($Site.Length + 1).Replace('\', '/')
    $sent = 0
    $names = foreach ($number in 0..(@($counts)[$i] - 1)) {
        $part = "$folder/$i-$number"
        $content = [IO.File]::ReadAllBytes($part)
        if ($content.Length -gt $limit) { throw "A part of $relative is still $($content.Length) bytes" }
        $sent += $content.Length
        $name = 'parts/' + [Convert]::ToHexStringLower([Security.Cryptography.SHA256]::HashData($content)).Substring(0, 16)
        [IO.File]::Move($part, "$Site/$name", $true)
        $name
    }
    $files[$relative] = [ordered]@{ type = $relative -clike '*.wasm' ? 'application/wasm' : 'application/octet-stream'; parts = @($names) }
    '{0}: {1:0} MB, {2} parts of together {3:0} MB' -f $relative, ([IO.FileInfo]::new($large[$i]).Length / 1e6), @($names).Count, ($sent / 1e6)
    [IO.File]::Delete($large[$i])
}
[IO.File]::WriteAllText($script, $text.Replace($place, (ConvertTo-Json $files -Depth 5)))
