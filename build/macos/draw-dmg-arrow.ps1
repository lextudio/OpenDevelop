#!/usr/bin/env pwsh
<#
.SYNOPSIS
Draws the DMG drag arrow between the two icon slots, in place. macOS only (uses sips).

.DESCRIPTION
build-dmg.sh positions the app and Applications icons by percentage, so the arrow that tells the user
to drag one onto the other has to be placed from the same numbers, after the background has been
scaled to the window size. Keeping it here instead of baked into images/social.png means the arrow
follows the percentages rather than drifting when the layout or the artwork changes; the artwork only
has to keep the light panel that the icons and the arrow are read against.

Style: solid block, near black. It reads on the light panel without borrowing the product colour,
which belongs to the icons rather than to a movement hint.

The picture is changed as an uncompressed BMP, which needs no image library.
#>
param(
    [Parameter(Mandatory)][string]$Background,
    [Parameter(Mandatory)][int]$AppIconX,
    [Parameter(Mandatory)][int]$ApplicationsIconX,
    [Parameter(Mandatory)][int]$IconsY,
    [int]$IconSize = 84
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

# Clear space between an icon and the arrow, so neither touches it.
$pad = 10
# Solid block: half of this shaft, then a head this wide and, above and below the middle, this tall.
$halfShaft = 6
$headWidth = 22
$halfHead = 15
# Near black. The panel behind the slots is light (measured L 183-223 at the current 10%/30%), so no
# shadow or outline is needed.
$shade = [byte]10

$left = $AppIconX + ($IconSize -shr 1) + $pad
$right = $ApplicationsIconX - ($IconSize -shr 1) - $pad

# An arrow squeezed below this would read as a dash, and would mean the layout lost the room the
# wider spacing exists to provide. Leave the background alone rather than draw a lie.
if ($right - $left -lt 40) {
    [Console]::Error.WriteLine("draw-dmg-arrow.ps1: only $($right - $left)px between the icon slots; leaving the background unchanged")
    exit 0
}

$bitmap = Join-Path ([IO.Path]::GetTempPath()) "dmg-arrow-$([guid]::NewGuid().ToString('N')).bmp"
try {
    sips -s format bmp $Background --out $bitmap | Out-Null
    $bytes = [IO.File]::ReadAllBytes($bitmap)
    $pixels = [BitConverter]::ToInt32($bytes, 10)
    $width = [BitConverter]::ToInt32($bytes, 18)
    $height = [BitConverter]::ToInt32($bytes, 22) # negative when the top row comes first
    $pixelBytes = [BitConverter]::ToInt16($bytes, 28) / 8
    if ($pixelBytes -notin 3, 4) { throw "draw-dmg-arrow.ps1: sips wrote a bitmap with $pixelBytes bytes for a pixel" }
    $rowBytes = [Math]::Ceiling($width * $pixelBytes / 4) * 4
    $rows = [Math]::Abs($height)
    if ($left -lt 0 -or $right -ge $width -or $IconsY - $halfHead -lt 0 -or $IconsY + $halfHead -ge $rows) {
        throw "draw-dmg-arrow.ps1: the arrow does not fit into $Background (${width}x$rows)"
    }

    $headLeft = $right - $headWidth
    for ($dy = -$halfHead; $dy -le $halfHead; $dy++) {
        $y = $IconsY + $dy
        $row = $pixels + $rowBytes * ($height -gt 0 ? $rows - 1 - $y : $y)
        # The head narrows to its point at $right.
        $from = [Math]::Abs($dy) -le $halfShaft ? $left : $headLeft
        $to = $right - [int][Math]::Round($headWidth * [Math]::Abs($dy) / $halfHead)
        for ($x = $from; $x -le $to; $x++) {
            $at = $row + $x * $pixelBytes
            $bytes[$at] = $bytes[$at + 1] = $bytes[$at + 2] = $shade
            if ($pixelBytes -eq 4) { $bytes[$at + 3] = 255 }
        }
    }
    [IO.File]::WriteAllBytes($bitmap, $bytes)
    # A BMP carries no colour profile: name it again, or Finder shows other colours on a wide-gamut display.
    sips -s format png --embedProfile '/System/Library/ColorSync/Profiles/sRGB Profile.icc' $bitmap --out $Background | Out-Null
}
finally { Remove-Item $bitmap -ErrorAction SilentlyContinue }

"draw-dmg-arrow.ps1: arrow drawn x $left..$right at y $IconsY over $Background"
