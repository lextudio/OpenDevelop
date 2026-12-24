# Puts the files of a site into a folder that is named after their content, all but index.html, which names the folder, and licenses/,
# which has an address that stays. It is the last step for a site to publish, and adds Site/_headers for its server.
#
#   stamp-site.ps1 <site>
#
# A page then never mixes files of two versions, and a server may let browsers keep everything in the folder for good. index.html must
# be asked for each time. A tab with an earlier version goes on working while the server still has that version's folder.
param([Parameter(Mandatory)][string]$Site)

. "$PSScriptRoot/../Shared/files.ps1"

$Site = Get-FullPath $Site
$content = [Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA256)

function Add-Folder([string]$folder) {
    [string[]]$files = [IO.Directory]::GetFiles($folder)
    [Array]::Sort($files, [StringComparer]::Ordinal)
    foreach ($file in $files) {
        $content.AppendData([Text.Encoding]::UTF8.GetBytes($file.Substring($Site.Length + 1).Replace('\', '/') + "`0"))
        $stream = [IO.File]::OpenRead($file)
        try { $content.AppendData([Security.Cryptography.SHA256]::HashData($stream)) } finally { $stream.Dispose() }
    }
    [string[]]$folders = [IO.Directory]::GetDirectories($folder)
    [Array]::Sort($folders, [StringComparer]::Ordinal)
    foreach ($below in $folders) { Add-Folder $below }
}
Add-Folder $Site
$version = 'v-' + [Convert]::ToHexStringLower($content.GetHashAndReset()).Substring(0, 12)

$index = "$Site/index.html"
$text = [IO.File]::ReadAllText($index)
$first = '<link rel="stylesheet"'  # A base address counts from where it stands.
if ($text.Split($first).Length -ne 2 -or $text.Contains('<base')) { throw "$index is stamped already, or has no place for the version" }
$entries = [IO.DirectoryInfo]::new($Site).GetFileSystemInfos()
[void][IO.Directory]::CreateDirectory("$Site/$version")
foreach ($entry in $entries) {
    if ($entry.Name -cnotin 'index.html', 'licenses') { $entry.MoveTo("$Site/$version/$($entry.Name)") }
}
[IO.File]::WriteAllText($index, $text.Replace($first, "<base href=`"$version/`">`n`t$first"))
Copy-Into "$PSScriptRoot/Site/_headers" $Site
$version
