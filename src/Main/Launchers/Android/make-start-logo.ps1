# Makes the logo of the web version's start, which puts itself together, into an animated drawable of Android. Android's render thread plays such a
# drawable, so it moves on while the start of the IDE blocks the main thread. The pictures and times are those of index.html and page.css.
#
# The finished logo is the application's icon.
#
#   make-start-logo.ps1 <index.html> <output folder>     writes drawable/, animator/, interpolator/ and mipmap-anydpi/
param(
    [Parameter(Mandatory)][string]$Page,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference = 'Stop'

$html = [IO.File]::ReadAllText($Page)
$namespace = 'xmlns:android="http://schemas.android.com/apk/res/android"'
$invariant = [Globalization.CultureInfo]::InvariantCulture
function Format([double]$value) { $value.ToString('0.##', $invariant) }
function Write-Resource([string]$name, [string]$text) {
    $file = Join-Path $Output "$name.xml"
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file))
    [IO.File]::WriteAllText($file, $text)
}
# Animates one property; the piece keeps its first value until its time comes.
function Get-Animator([string]$property, [double]$from, [double]$to, [int]$at, [string]$more = 'android:duration="500" android:interpolator="@interpolator/start_piece"', [string]$attributes = '') {
    "<objectAnimator $attributes android:propertyName=`"$property`" android:valueType=`"floatType`" android:valueFrom=`"$(Format $from)`" android:valueTo=`"$(Format $to)`" android:startOffset=`"$at`" $more />"
}

# The picture is 200 wide on the page and 240 in its own units.
$moves = @{ cube = 'translateY', -40.8, 0; joint = 'translateY', -40.8, 0; pillar = 'translateY', 26.4, 0; beam = 'scale', 1.18, 1 }
$gradients = @{}
foreach ($match in [regex]::Matches($html, '<linearGradient id="(\w+)".*?stop-color="(#\w+)".*?stop-color="(#\w+)"')) {
    $gradients[$match.Groups[1].Value] = $match.Groups[2].Value, $match.Groups[3].Value
}

$groups = [Text.StringBuilder]::new()
$still = [Text.StringBuilder]::new()
$targets = [Text.StringBuilder]::new()
$pieces = [regex]::Matches($html, '<svg class="(\w+)" style="--at:([\d.]+)s"[^>]*>(.*?)</svg>')
if ($pieces.Count -eq 0 -or $gradients.Count -ne 3) { throw "$Page has no logo as this script knows it." }
for ($i = 0; $i -lt $pieces.Count; $i++) {
    $kind = $pieces[$i].Groups[1].Value
    $at = [int]([double]::Parse($pieces[$i].Groups[2].Value, $invariant) * 1000)
    $property, $from, $to = $moves[$kind]
    $start = $property -eq 'scale' ? "android:pivotX=`"120`" android:pivotY=`"120`" android:scaleX=`"$from`" android:scaleY=`"$from`"" : "android:translateY=`"$from`""
    [void]$groups.AppendLine("<group android:name=`"piece$i`" $start>")
    [void]$targets.AppendLine("<target android:name=`"piece$i`" android:animation=`"@animator/start_${kind}_$at`" />")
    $animator = $property -eq 'scale' `
        ? "<set $namespace>$(Get-Animator scaleX $from $to $at)$(Get-Animator scaleY $from $to $at)</set>" `
        : (Get-Animator $property $from $to $at -attributes $namespace)
    Write-Resource "animator/start_${kind}_$at" $animator
    Write-Resource "animator/start_show_$at" (Get-Animator fillAlpha 0 1 $at -attributes $namespace)
    $paths = [regex]::Matches($pieces[$i].Groups[3].Value, '<path class="(\w+)" d="([^"]+)"')
    for ($j = 0; $j -lt $paths.Count; $j++) {
        $data = $paths[$j].Groups[2].Value
        # The gradient goes from the top of the side to its bottom.
        $heights = [regex]::Matches($data, '[\d.]+ ([\d.]+)').ForEach({ [double]::Parse($_.Groups[1].Value, $invariant) }) | Measure-Object -Minimum -Maximum
        $first, $last = $gradients[$paths[$j].Groups[1].Value]
        $side = "<aapt:attr name=`"android:fillColor`"><gradient android:type=`"linear`" android:startX=`"0`" android:startY=`"$(Format $heights.Minimum)`" android:endX=`"0`" android:endY=`"$(Format $heights.Maximum)`" android:startColor=`"$first`" android:endColor=`"$last`" /></aapt:attr></path>"
        [void]$groups.AppendLine("<path android:name=`"side${i}_$j`" android:pathData=`"$data`" android:fillAlpha=`"0`">$side")
        [void]$still.AppendLine("<path android:pathData=`"$data`">$side")
        [void]$targets.AppendLine("<target android:name=`"side${i}_$j`" android:animation=`"@animator/start_show_$at`" />")
    }
    [void]$groups.AppendLine('</group>')
}

# Lights that run over the joints.
$sparks = [regex]::Matches($html, '<i style="left:([\d.]+)%;top:([\d.]+)%;--at:([\d.]+)s">')
for ($i = 0; $i -lt $sparks.Count; $i++) {
    $x, $y, $at = $sparks[$i].Groups[1..3].ForEach({ [double]::Parse($_.Value, $invariant) })
    $x = Format ($x * 2.4); $y = Format ($y * 2.4); $delay = 1800 + [int]($at * 1000)
    [void]$groups.AppendLine("<path android:name=`"spark$i`" android:pathData=`"M$x,${y}m-21.6,0a21.6,21.6 0 1,0 43.2,0a21.6,21.6 0 1,0 -43.2,0z`" android:fillAlpha=`"0`"><aapt:attr name=`"android:fillColor`"><gradient android:type=`"radial`" android:centerX=`"$x`" android:centerY=`"$y`" android:gradientRadius=`"21.6`"><item android:offset=`"0`" android:color=`"#FFFFFFFF`" /><item android:offset=`"0.3`" android:color=`"#80B9B0FF`" /><item android:offset=`"0.7`" android:color=`"#00B9B0FF`" /></gradient></aapt:attr></path>")
    [void]$targets.AppendLine("<target android:name=`"spark$i`" android:animation=`"@animator/start_spark_$delay`" />")
    Write-Resource "animator/start_spark_$delay" @"
<objectAnimator $namespace android:startOffset="$delay" android:duration="2400" android:repeatCount="infinite" android:interpolator="@android:interpolator/linear">
<propertyValuesHolder android:propertyName="fillAlpha" android:valueType="floatType">
<keyframe android:fraction="0" android:value="0" /><keyframe android:fraction="0.15" android:value="0.9" /><keyframe android:fraction="0.45" android:value="0" /><keyframe android:fraction="1" android:value="0" />
</propertyValuesHolder>
</objectAnimator>
"@
}

Write-Resource 'animator/start_float' (Get-Animator translateY 0 -8.4 1800 'android:duration="5000" android:repeatCount="infinite" android:repeatMode="reverse" android:interpolator="@android:interpolator/fast_out_slow_in"' $namespace)
Write-Resource 'interpolator/start_piece' "<pathInterpolator $namespace android:controlX1=`"0.2`" android:controlY1=`"0.9`" android:controlX2=`"0.3`" android:controlY2=`"1.15`" />"
Write-Resource 'drawable/start_logo_picture' @"
<vector $namespace xmlns:aapt="http://schemas.android.com/aapt" android:width="200dp" android:height="200dp" android:viewportWidth="240" android:viewportHeight="240">
<group android:name="logo">
$groups</group>
</vector>
"@
# An icon is 108 wide, of which Android may cut off all but a circle of 66 in the middle.
Write-Resource 'drawable/start_icon_picture' @"
<vector $namespace xmlns:aapt="http://schemas.android.com/aapt" android:width="108dp" android:height="108dp" android:viewportWidth="432" android:viewportHeight="432">
<group android:translateX="96" android:translateY="96">
$still</group>
</vector>
"@
Write-Resource 'mipmap-anydpi/start_icon' @"
<adaptive-icon $namespace>
<background android:drawable="@color/start_background" />
<foreground android:drawable="@drawable/start_icon_picture" />
</adaptive-icon>
"@
Write-Resource 'drawable/start_logo' @"
<animated-vector $namespace android:drawable="@drawable/start_logo_picture">
<target android:name="logo" android:animation="@animator/start_float" />
$targets</animated-vector>
"@
