# What pack-ide.ps1, pack-sdk.ps1 and pack-licenses.ps1 share. Dot-source it.
. "$PSScriptRoot/../Shared/files.ps1"
Add-Type -AssemblyName System.Formats.Tar

$repository = Get-FullPath "$PSScriptRoot/../../../.."
$dotnet = $env:DOTNET ? $env:DOTNET : 'dotnet'
$longestLink = 100  # characters of a link's target

<# The folder of the SDK that the repository uses. #>
function Get-InstalledSdk {
    Push-Location $repository
    try {
        $version = "$(& $dotnet --version)".Trim()
        foreach ($line in & $dotnet --list-sdks) {
            if ($line.StartsWith("$version [", 'Ordinal')) { return [IO.Path]::Combine($line.Substring($version.Length + 2).TrimEnd(']'), $version) }
        }
    }
    finally { Pop-Location }
    throw "$dotnet does not list its SDK $version"
}

<# Packs a folder for the page: a ustar archive, in which a file with the content of an earlier one is a hard link to it.
Page/wwwroot/filesystem.js unpacks it. Gives a text with its size and what the links have saved. #>
function New-Archive([string]$folder, [string]$archive) {
    $start = $folder.Length + 1
    [string[]]$folders = [IO.Directory]::GetDirectories($folder, '*', [IO.SearchOption]::AllDirectories).ForEach({ $_.Substring($start).Replace('\', '/') })
    [Array]::Sort($folders, [StringComparer]::Ordinal)
    [string[]]$files = [IO.Directory]::GetFiles($folder, '*', [IO.SearchOption]::AllDirectories).ForEach({ $_.Substring($start).Replace('\', '/') }).Where({ $_ -cne '.staged' })
    # Files of one kind and name beside each other compress better.
    [string[]]$keys = foreach ($name in $files) {
        $file = [IO.Path]::GetFileName($name)
        "$($file.TrimStart('.').Contains('.') ? [IO.Path]::GetExtension($file) : '')`0$file`0$name"
    }
    [Array]::Sort($keys, $files, [StringComparer]::Ordinal)

    $first = @{}
    $saved = 0L
    $new = "$archive.new"  # never half an archive
    $tar = [Formats.Tar.TarWriter]::new([IO.File]::Create($new), [Formats.Tar.TarEntryFormat]::Ustar, $false)
    try {
        $add = {
            param([string]$type, [string]$name, [int]$mode)
            $entry = [Formats.Tar.UstarTarEntry]::new([Formats.Tar.TarEntryType]$type, $name)
            $entry.Mode = [IO.UnixFileMode]$mode
            $entry.ModificationTime = [DateTimeOffset]::UnixEpoch
            $entry
        }
        foreach ($name in $folders) { $tar.WriteEntry((& $add Directory "$name/" 0x1ED)) }  # rwxr-xr-x
        foreach ($name in $files) {
            $bytes = [IO.File]::ReadAllBytes("$folder/$name")
            $content = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
            if ($first.ContainsKey($content)) {
                $entry = & $add HardLink $name 0x1A4  # rw-r--r--
                $entry.LinkName = $first[$content]
                $saved += $bytes.Length
            }
            else {
                $entry = & $add RegularFile $name 0x1A4
                $entry.DataStream = [IO.MemoryStream]::new($bytes)
                if ($bytes.Length -gt 1024 -and $name.Length -le $longestLink) { $first[$content] = $name }
            }
            $tar.WriteEntry($entry)
        }
    }
    finally { $tar.Dispose() }
    [IO.File]::Move($new, $archive, $true)
    return "${archive}: $([IO.FileInfo]::new($archive).Length -shr 20) MB, and $($saved -shr 20) MB as links"
}
