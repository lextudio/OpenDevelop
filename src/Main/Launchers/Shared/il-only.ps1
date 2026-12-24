# Makes ReadyToRun assemblies plain IL ones, in place, and gives their number. Their precompiled code is for the desktop, and a runtime for
# another system refuses such a file.
#
#   il-only.ps1 <folder>
param([Parameter(Mandatory)][string]$Folder)

. "$PSScriptRoot/files.ps1"
$cliHeader = 14
$kept = 2, 6, $cliHeader  # The directories of resources, debug information and .NET.

function Write-Number([byte[]]$image, [long]$offset, $number) {
    [BitConverter]::GetBytes($number).CopyTo($image, $offset)
}

<# Removes the precompiled code's traces from the bytes of a file. False: there were none, or it is no assembly. #>
function Remove-PrecompiledCode([byte[]]$image) {
    if ($image.Length -lt 2 -or $image[0] -ne 0x4D -or $image[1] -ne 0x5A) { return $false }
    $pe = [long][BitConverter]::ToUInt32($image, 0x3C)
    $sections = [BitConverter]::ToUInt16($image, $pe + 6)
    $optional = $pe + 24
    $table = $optional + [BitConverter]::ToUInt16($image, $pe + 20)
    $is64Bit = [BitConverter]::ToUInt16($image, $optional) -eq 0x20B
    $directories = $optional + ($is64Bit ? 112 : 96)
    $address = [long][BitConverter]::ToUInt32($image, $directories + $cliHeader * 8)
    if ($address -eq 0) { return $false }
    $header = -1
    for ($i = 0; $i -lt $sections; $i++) {
        $section = $table + $i * 40 + 12
        $start = [long][BitConverter]::ToUInt32($image, $section)
        if ($start -le $address -and $address -lt $start + [BitConverter]::ToUInt32($image, $section + 4)) {
            $header = $address - $start + [BitConverter]::ToUInt32($image, $section + 8)
            break
        }
    }
    if ($header -lt 0 -or [BitConverter]::ToUInt32($image, $header + 64) -eq 0) { return $false }
    $flags = [long][BitConverter]::ToUInt32($image, $header + 16)
    Write-Number $image ($header + 16) ([uint32](($flags -band 0xFFFFFFFBL) -bor 1))  # not IL_LIBRARY, but ILONLY
    Write-Number $image ($header + 64) ([ulong]0)  # the managed native header
    for ($i = 0; $i -lt 16; $i++) {
        if ($i -notin $kept) { Write-Number $image ($directories + $i * 8) ([ulong]0) }
    }
    Write-Number $image ($pe + 4) ([ushort]($is64Bit ? 0xAA64 : 0x14C))
    return $true
}

$count = 0
foreach ($file in [IO.Directory]::GetFiles((Get-FullPath $Folder), '*', [IO.SearchOption]::AllDirectories)) {
    if ($file -like '*.dll') {
        $image = [IO.File]::ReadAllBytes($file)
        if (Remove-PrecompiledCode $image) {
            [IO.File]::WriteAllBytes($file, $image)
            $count++
        }
    }
}
$count
