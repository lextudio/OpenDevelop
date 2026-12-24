#!/usr/bin/env pwsh
<#
.SYNOPSIS
Writes a Windows icon from square PNG files, one image of the icon for each file.

.DESCRIPTION
The PNG files go into the icon as they are, which Windows reads since Vista. Their size is read from their header.
#>
param(
    [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory, ValueFromRemainingArguments)][string[]]$Images
)
$ErrorActionPreference = 'Stop'

$files = @(foreach ($image in $Images) { , [IO.File]::ReadAllBytes($image) })
$stream = [IO.File]::Create($Output)
$writer = [IO.BinaryWriter]::new($stream)
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1) # an icon, not a cursor
    $writer.Write([uint16]$files.Count)
    $offset = 6 + 16 * $files.Count
    foreach ($file in $files) {
        if ([BitConverter]::ToUInt32($file, 0) -ne 0x474E5089) { throw 'write-ico.ps1: every image must be a PNG file' }
        $size = [Buffers.Binary.BinaryPrimitives]::ReadInt32BigEndian([byte[]]$file[16..19])
        if ($size -gt 256) { throw "write-ico.ps1: ${size}px is too large for an icon" }
        $writer.Write([byte]($size % 256)) # width and height, 0 for 256
        $writer.Write([byte]($size % 256))
        $writer.Write([uint16]0)  # no palette
        $writer.Write([uint16]1)  # planes
        $writer.Write([uint16]32) # bits for a pixel
        $writer.Write([uint32]$file.Length)
        $writer.Write([uint32]$offset)
        $offset += $file.Length
    }
    foreach ($file in $files) { $writer.Write([byte[]]$file) }
}
finally { $writer.Dispose() }
