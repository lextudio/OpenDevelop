# What the scripts of the launchers share. Dot-source it.
$ErrorActionPreference = 'Stop'

<# The full path of an argument: .NET does not know PowerShell's current folder. #>
function Get-FullPath([string]$path) {
    return [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($path)))
}

<# Makes an empty folder, with a marker. One that no script made is left alone. #>
function Clear-OwnFolder([string]$folder, [string]$marker = '.staged') {
    $file = [IO.Path]::Combine($folder, $marker)
    if ([IO.Directory]::Exists($folder)) {
        if ([IO.Directory]::GetFileSystemEntries($folder).Length -gt 0 -and -not [IO.File]::Exists($file)) {
            throw "$folder is not a folder of this script; it is not replaced."
        }
        [IO.Directory]::Delete($folder, $true)
    }
    [void][IO.Directory]::CreateDirectory($folder)
    [IO.File]::Create($file).Dispose()
}

<# Copies a file into a folder, with its time. #>
function Copy-Into([string]$file, [string]$folder) {
    [IO.File]::Copy($file, [IO.Path]::Combine($folder, [IO.Path]::GetFileName($file)), $true)
}

<# Copies a folder. $skip gets the path of each file and folder below it, with slashes, and its name. #>
function Copy-Folder([string]$source, [string]$target, [scriptblock]$skip, [string]$below = '') {
    [void][IO.Directory]::CreateDirectory($target)
    foreach ($entry in [IO.DirectoryInfo]::new($source).EnumerateFileSystemInfos()) {
        if ($skip -and (& $skip ($below + $entry.Name) $entry.Name)) { continue }
        $copy = [IO.Path]::Combine($target, $entry.Name)
        if ($entry -is [IO.DirectoryInfo]) { Copy-Folder $entry.FullName $copy $skip "$below$($entry.Name)/" }
        else { [void]$entry.CopyTo($copy, $true) }
    }
}

<# Whether a text matches one of the patterns; * also stands for slashes. #>
function Test-Pattern([string]$text, [string[]]$patterns) {
    foreach ($pattern in $patterns) {
        if ($text -clike $pattern) { return $true }
    }
    return $false
}
