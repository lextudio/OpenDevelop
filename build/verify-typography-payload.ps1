param(
    [string]$PayloadRoot,
    [string[]]$Entries,
    [string]$Prefix = ''
)

$ErrorActionPreference = 'Stop'
$required = @(
    foreach ($family in 'OpenMono', 'OpenMonoNerd') {
        foreach ($face in 'Regular', 'Bold', 'Italic', 'BoldItalic') {
            "data/fonts/$family/$family-$face.ttf"
        }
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
foreach ($path in $required) {
    if ($PayloadRoot) {
        if (-not (Test-Path -LiteralPath (Join-Path $PayloadRoot $path) -PathType Leaf)) { throw "Typography payload lacks $path" }
    } elseif ($Entries -notcontains "$Prefix$path") {
        throw "Typography archive lacks $Prefix$path"
    }
}
