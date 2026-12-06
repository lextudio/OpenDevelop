$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$verify = Join-Path $repoRoot 'build/verify-typography-payload.ps1'
$root = Join-Path ([IO.Path]::GetTempPath()) ('od-typography-' + [guid]::NewGuid().ToString('N'))
$required = @(
    foreach ($family in 'OpenMono', 'OpenMonoNerd') {
        foreach ($face in 'Regular', 'Bold', 'Italic', 'BoldItalic') { "data/fonts/$family/$family-$face.ttf" }
        "data/fonts/$family/OFL.txt"
    }
    foreach ($face in 'Regular', 'Bold', 'Italic', 'BoldItalic') { "data/fonts/MapleMonoCN/MapleMono-CN-$face.ttf" }
    'data/fonts/MapleMonoCN/LICENSE.txt'
    'data/fonts/MapleMonoCN/ResourceHanRounded-LICENSE.md'
    'data/fonts/MapleMonoCN/SourceHanSans-LICENSE.txt'
    'SOURCE-LICENSES/MapleMonoCN-OFL.txt'
    'SOURCE-LICENSES/ResourceHanRounded-LICENSE.md'
    'SOURCE-LICENSES/SourceHanSans-LICENSE.txt'
    'SOURCE-LICENSES/OpenMono-OFL.txt'
    'SOURCE-LICENSES/OpenMonoNerd-OFL.txt'
    foreach ($notice in 'codicons', 'devicons', 'fira-code-progress', 'font-awesome-extension', 'font-awesome', 'font-logos', 'hack-extra-glyphs', 'material-design', 'nerd-fonts', 'octicons', 'pomicons', 'power-symbols', 'powerline-extra', 'powerline-symbols', 'seti-ui', 'weather-icons') {
        "data/fonts/OpenMonoNerd/licenses/$notice.txt"
        "SOURCE-LICENSES/OpenMonoNerd/$notice.txt"
    }
)
try {
    foreach ($path in $required) {
        $file = Join-Path $root $path
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $file) | Out-Null
        [IO.File]::WriteAllText($file, 'test')
    }
    $entries = @($required | ForEach-Object { 'OpenDevelop-win/' + $_ })
    & $verify -PayloadRoot $root
    & $verify -Entries $entries -Prefix 'OpenDevelop-win/'
    foreach ($path in $required) {
        $file = Join-Path $root $path
        Remove-Item -LiteralPath $file
        $failed = $false
        try { & $verify -PayloadRoot $root } catch { $failed = $_.Exception.Message -like "Typography payload lacks $path" }
        if (-not $failed) { throw "Missing payload file was not rejected: $path" }
        [IO.File]::WriteAllText($file, 'test')
        $failed = $false
        try { & $verify -Entries @($entries | Where-Object { $_ -ne "OpenDevelop-win/$path" }) -Prefix 'OpenDevelop-win/' } catch { $failed = $_.Exception.Message -like "Typography archive lacks OpenDevelop-win/$path" }
        if (-not $failed) { throw "Missing archive entry was not rejected: $path" }
    }
    Write-Host "Typography payload checks passed: $($required.Count) required paths in directory and archive."
} finally {
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}
