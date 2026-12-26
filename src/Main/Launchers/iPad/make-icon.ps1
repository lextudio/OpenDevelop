# Makes the application's icon, an asset catalog, from the logo of the web version's start page, and beside it start-logo.txt.
#
#   make-icon.ps1 <index.html> <output folder>     replaces the folder, whose name has to end with .xcassets
param(
    [Parameter(Mandatory)][string]$Page,
    [Parameter(Mandatory)][string]$Output
)

. "$PSScriptRoot/../Shared/files.ps1"

$background = '#1A1559'  # as in ../Android/StartTheme.xml
$html = [IO.File]::ReadAllText((Get-FullPath $Page))
$gradients = [regex]::Matches($html, '<linearGradient .*?</linearGradient>', 'Singleline').Value -join "`n"
# The side of a piece names its gradient with its class; the picture is 240 wide.
$sides = [regex]::Matches($html, '<path class="(\w+)" d="([^"]+)"').ForEach({ "<path fill=`"url(#$($_.Groups[1].Value))`" d=`"$($_.Groups[2].Value)`"/>" }) -join "`n"
if (-not $gradients -or -not $sides) { throw "$Page has no logo as this script knows it." }

$Output = Get-FullPath $Output
if ([IO.Directory]::Exists($Output)) { [IO.Directory]::Delete($Output, $true) }

$icon = "$Output/AppIcon.appiconset"
[void][IO.Directory]::CreateDirectory($icon)
[IO.File]::WriteAllText("$icon/Contents.json", '{"images":[{"idiom":"universal","platform":"ios","size":"1024x1024","filename":"logo.png"}],"info":{"author":"xcode","version":1}}')
[IO.File]::WriteAllText("$icon/logo.svg", "<svg xmlns=`"http://www.w3.org/2000/svg`" width=`"1024`" height=`"1024`" viewBox=`"-60 -60 360 360`"><defs>$gradients</defs><rect x=`"-60`" y=`"-60`" width=`"360`" height=`"360`" fill=`"$background`"/>$sides</svg>")
# The App Store refuses an icon with a channel for transparency, and JPEG has none.
foreach ($step in ('svg', 'jpeg'), ('jpeg', 'png')) {
    & sips -s format $step[1] -s formatOptions 100 "$icon/logo.$($step[0])" --out "$icon/logo.$($step[1])" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'The icon was not drawn.' }
    [IO.File]::Delete("$icon/logo.$($step[0])")
}

# The pieces of the logo for StartPicture.cs, which puts them together.
$lines = [regex]::Matches($html, '<linearGradient id="(\w+)".*?stop-color="(#\w+)".*?stop-color="(#\w+)"|<svg class="(\w+)" style="--at:([\d.]+)s"|<path class="(\w+)" d="([^"]+)"|<i style="left:([\d.]+)%;top:([\d.]+)%;--at:([\d.]+)s">').ForEach({
    $values = $_.Groups.Where({ $_.Success }).Value | Select-Object -Skip 1
    $name = switch -Wildcard ($_.Value) { '<l*' { 'gradient' } '<s*' { 'piece' } '<p*' { 'side' } default { 'spark' } }
    "$name $($values -join '|')"
})
[IO.File]::WriteAllLines([IO.Path]::Combine([IO.Path]::GetDirectoryName($Output), 'start-logo.txt'), [string[]]$lines)
