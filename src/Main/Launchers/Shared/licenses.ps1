# Finds where the assemblies and fonts of a launcher come from, and collects the licenses and notices of those projects and packages.
# Dot-source it with $output, the folder of the texts, and $source, the checkout whose desktop build is used. What nobody knows goes into $problems.
. "$PSScriptRoot/files.ps1"

$repository = Get-FullPath "$PSScriptRoot/../../../.."
$legal = "$repository/legal"
$requiredLibraries = 'src/AddIns/Misc/PackageManagement/RequiredLibraries'
$ignoreCase = [StringComparer]::OrdinalIgnoreCase
if (-not $dotnet) { $dotnet = $env:DOTNET ? $env:DOTNET : 'dotnet' }
Push-Location $repository
try { $packageRoot = "$(& $dotnet nuget locals global-packages --list)".Split('global-packages:', 2)[1].Trim().TrimEnd('/', '\') } finally { Pop-Location }

# Texts for packages that name a license but do not contain it.
$standardTexts = @{ 'MIT' = 'MIT.txt'; 'Apache-2.0' = 'Apache-2.0.txt'; 'BSD-2-Clause' = 'BSD-2-Clause.txt'; 'Zlib' = 'Zlib.txt' }
# Packages without a license in their metadata; the answer comes from the project's own page.
$knownLicenses = @{
    'K4os.Compression.LZ4' = 'MIT'
    'LeXtudio.DevFlow.Agent.Core' = 'MIT'
    'LeXtudio.DevFlow.Agent.Wpf.OpenAvalon' = 'MIT'
    'StbImageSharp' = 'Public domain'
    'StbImageWriteSharp' = 'Public domain'
}
# By the start of the file's name. A text is a path in the repository, or in a package that the page uses.
$fontTexts = [ordered]@{
    'LibreWPF.FluentSymbols' = ('NOTICE.md', 'FluentSystemIcons-MIT.txt', 'Uno.Fonts-APACHE-2.0.txt', 'WPF-Samples-MIT.txt').ForEach({ "legal/LibreWPF.FluentSymbols/$_" })
    'MapleMono-CN' = ('LICENSE.txt', 'ResourceHanRounded-LICENSE.md', 'SourceHanSans-LICENSE.txt').ForEach({ "data/fonts/MapleMonoCN/$_" })
    'OpenMono-' = @('data/fonts/OpenMono/OFL.txt')
    'OpenMonoNerd-' = @('data/fonts/OpenMonoNerd/OFL.txt') + [IO.Directory]::GetFiles("$repository/data/fonts/OpenMonoNerd/licenses").ForEach({ "data/fonts/OpenMonoNerd/licenses/$([IO.Path]::GetFileName($_))" })
    'Roboto-' = @('Uno.Fonts.Roboto:OFL.txt')
}
# Their fonts are listed with their texts under Fonts.
$fontPackages = 'LeXtudio.Fonts.OpenMono', 'LeXtudio.Fonts.OpenMonoNerd', 'LeXtudio.Fonts.MapleMonoCN'
$noticeFile = [regex]::new('^(licen[cs]e|copying|copyright|(third-?party-?)?notices?|ofl)([._-].*)?$', 'IgnoreCase')

$problems = [Collections.Generic.List[string]]::new()
$sections = [Collections.Generic.List[object]]::new()
$byAssembly = @{}
$byProgram = @{}
$read = [Collections.Generic.HashSet[string]]::new()
$packages = [Collections.Generic.HashSet[string]]::new()
$projects = @{}

function ConvertTo-Html([string]$text) {
    return $text.Replace('&', '&amp;').Replace('<', '&lt;').Replace('>', '&gt;').Replace('"', '&quot;').Replace("'", '&#x27;')
}

function Get-Sorted($texts) {
    [string[]]$sorted = @($texts)
    [Array]::Sort($sorted, [StringComparer]::Ordinal)
    return $sorted
}

<# Copies a text into licenses/ under a name that a browser shows and does not download. Gives its address, or nothing when there is no such file. #>
function Add-Text([string]$source, [string]$target) {
    if (-not [IO.File]::Exists($source)) {
        $problems.Add("$source is missing")
        return
    }
    $extension = [IO.Path]::GetExtension($target)
    $target = $extension -in '.txt', '.json' ? $target.Substring(0, $target.Length - $extension.Length) + $extension.ToLowerInvariant() : "$target.txt"
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName("$output/$target"))
    [IO.File]::Copy($source, "$output/$target", $true)
    return $target
}

function Add-Section([string]$title, [string]$text, [string[]]$links) {
    $sections.Add(@{ Title = $title; Text = $text; Links = $links })
}

<# The files with a matching name below a folder, not in build output. #>
function Find-Files([string]$folder, [string[]]$patterns, [string]$skipped) {
    foreach ($pattern in $patterns) { [IO.Directory]::GetFiles($folder, $pattern) }
    foreach ($entry in [IO.DirectoryInfo]::new($folder).EnumerateDirectories()) {
        if ($entry.Name -cnotin 'bin', 'node_modules', '.git' -and $entry.FullName -cne $skipped -and -not $entry.LinkTarget) { Find-Files $entry.FullName $patterns $skipped }
    }
}

function Get-PackageFolder([string]$package) { return "$packageRoot/$($package.ToLowerInvariant())" }

<# The packages that NuGet restored: by the assemblies in them, in $byAssembly and $byProgram. Gives the names of all. #>
function Read-Graph([string]$graph) {
    $document = [Text.Json.JsonDocument]::Parse([IO.File]::ReadAllText($graph))
    try {
        $libraries = [Text.Json.JsonElement]::new()
        if (-not $document.RootElement.TryGetProperty('libraries', [ref]$libraries)) { return }
        foreach ($library in $libraries.EnumerateObject()) {
            if ($library.Value.GetProperty('type').GetString() -cne 'package') { continue }
            $library.Name
            if (-not $read.Add($library.Name)) { continue }  # Many projects have the same ones.
            foreach ($item in $library.Value.GetProperty('files').EnumerateArray()) {
                $path = $item.GetString()
                # Programs in packages have copies of their dependencies beside them, so they count only for what is found nowhere else.
                $table = $path -cmatch '^(lib|runtimes|analyzers|contentFiles)/.*\.dll$' ? $byAssembly : $path -cmatch '^tools/.*\.dll$' ? $byProgram : $null
                if ($null -ne $table) {
                    $name = [IO.Path]::GetFileName($path).ToLowerInvariant()
                    if (-not $table.ContainsKey($name)) { $table[$name] = [Collections.Generic.HashSet[string]]::new() }
                    [void]$table[$name].Add($library.Name)
                }
            }
        }
    }
    finally { $document.Dispose() }
}

function Get-Owner([string]$folder) {
    $text = [IO.File]::ReadAllText([IO.Directory]::GetFiles($folder, '*.nuspec')[0])
    if ($text -cmatch '(?s)<copyright>(.+?)</copyright>' -or $text -cmatch '(?s)<authors>(.+?)</authors>') { return [Net.WebUtility]::HtmlDecode($Matches[1].Trim()) }
    return ''
}

<# Reads the packages of the desktop build, for $byAssembly, and the projects, for $projects. #>
function Read-Sources {
    foreach ($graph in Find-Files "$source/src" 'project.assets.json' ([IO.Path]::GetFullPath("$source/src/Main/Launchers"))) { [void]@(Read-Graph $graph) }

    # The assemblies built from source, with the folder of the submodule, or nothing for OpenDevelop's own.
    foreach ($top in 'externals', 'src') {
        foreach ($file in Find-Files "$source/$top" '*.csproj', '*.vbproj', '*.fsproj') {
            $submodule = $top -ceq 'externals' ? ($file.Substring($source.Length + 1).Split([char[]]'/\')[0..1] -join '/') : ''
            foreach ($match in [regex]::Matches([IO.File]::ReadAllText($file), '<AssemblyName[^>]*>([^<$]+)<')) { $projects["$($match.Groups[1].Value).dll"] = $submodule }
            $projects["$([IO.Path]::GetFileNameWithoutExtension($file)).dll"] = $submodule
        }
    }
}

function Add-Fonts([string[]]$fonts) {
    $links = [Collections.Generic.List[string]]::new()
    foreach ($font in $fonts) {
        $start = @($fontTexts.Keys).Where({ $font.StartsWith($_, 'Ordinal') }, 'First')
        if (-not $start) {
            $problems.Add("The font $font is not in `$fontTexts")
            continue
        }
        foreach ($text in $fontTexts[$start[0]]) {
            $package, $name = $text.Split(':')
            if ($name) {
                $found = @($packages).Where({ $_.Split('/')[0] -ceq $package }, 'First')
                $file = $found ? "$(Get-PackageFolder $found[0])/$name" : "the package $package"
            }
            else {
                $file = "$repository/$text"
                $package = ($text -creplace '^(data/fonts|legal)/', '').Split('/')[0]
            }
            $link = Add-Text $file "fonts/$package/$([IO.Path]::GetFileName($file))"
            if ($link -and -not $links.Contains($link)) { $links.Add($link) }
        }
    }
    Add-Section 'Fonts' ($fonts.ForEach({ ConvertTo-Html $_ }) -join ', ') $links
}

<# Finds the package or project of each assembly. The packages go into $packages. #>
function Add-Assemblies([Collections.Generic.HashSet[string]]$assemblies, [Collections.Generic.HashSet[string]]$framework) {
    $bundled = [Collections.Generic.HashSet[string]]::new([string[]][IO.Directory]::GetFiles("$source/$requiredLibraries").ForEach({ [IO.Path]::GetFileName($_) }), $ignoreCase)
    $submodules, $libraries = [Collections.Generic.HashSet[string]]::new(), [Collections.Generic.HashSet[string]]::new()
    foreach ($name in Get-Sorted $assemblies) {
        $found = @($byAssembly[$name]).Where({ $_ -and [IO.Directory]::Exists((Get-PackageFolder $_)) })
        if ($found) { foreach ($package in $found) { [void]$packages.Add($package) } }
        elseif ($projects.ContainsKey($name)) { [void]$submodules.Add($projects[$name]) }
        elseif ($bundled.Contains($name)) { [void]$libraries.Add($name) }
        elseif ($framework.Contains($name)) { }
        elseif ($found = @($byProgram[$name]).Where({ $_ -and [IO.Directory]::Exists((Get-PackageFolder $_)) })) { foreach ($package in $found) { [void]$packages.Add($package) } }
        else { $problems.Add("$name comes from no known package or project. Is it left over from an earlier build?") }
    }
    foreach ($submodule in Get-Sorted $submodules) {
        if ($submodule) { Add-Section $submodule.Split('/')[1] 'Built from source.' @(Add-Text "$source/$submodule/LICENSE" "sources/$submodule/LICENSE") }
    }
    if ($libraries.Count -gt 0) {
        Add-Section ((Get-Sorted $libraries) -join ', ') 'Libraries of the package manager.' @(
            foreach ($name in 'COPYRIGHT.txt', 'LICENSE.txt') { Add-Text "$source/$requiredLibraries/$name" "sources/NuGet/$name" })
    }
    foreach ($package in Get-Sorted $packages) {
        if (-not [IO.Directory]::Exists((Get-PackageFolder $package))) {
            $problems.Add("$package is not in $packageRoot")
            [void]$packages.Remove($package)
        }
    }
}

<# The texts of $packages. Gives a row for each. #>
function Add-Packages {
    # The script of the desktop's payload collects the licenses.
    $graph = [IO.Path]::GetTempFileName()
    try {
        $listed = @{}
        foreach ($package in $packages) { $listed[$package] = @{ type = 'package' } }
        [IO.File]::WriteAllText($graph, (ConvertTo-Json @{ targets = @{ site = $listed } } -Depth 5))
        & "$repository/build/export-spdx-sbom.ps1" -AssetsFile $graph -PackageRoot $packageRoot -OutputPath "$output/packages.spdx.json"
    }
    finally { [IO.File]::Delete($graph) }

    $standard = [Collections.Generic.HashSet[string]]::new()
    $rows = foreach ($entry in (Get-Content -Raw -LiteralPath "$output/packages.spdx.json" | ConvertFrom-Json).packages) {
        $package = "$($entry.name)/$($entry.versionInfo)"
        $folder = Get-PackageFolder $package
        $texts = [IO.Directory]::GetFiles($folder, '*', [IO.SearchOption]::AllDirectories).ForEach({ $_.Substring($folder.Length + 1).Replace('\', '/') }).Where({
            $noticeFile.IsMatch([IO.Path]::GetFileName($_)) -or [IO.Path]::GetDirectoryName($_).Split([char[]]'/\').Where({ $_ -in 'licenses', 'notices' }) })
        $links = @(foreach ($text in Get-Sorted $texts) { Add-Text "$folder/$text" "packages/$package/$text" })
        $terms = $entry.licenseDeclared
        if ($terms -ceq 'NOASSERTION') {
            $terms = $knownLicenses[$entry.name]
            if (-not $terms) {
                $problems.Add("$package names no license: look for it and add it to `$knownLicenses")
                continue
            }
        }
        elseif ($terms -clike 'LicenseRef-*') { $terms = 'See the text' }
        if ($standardTexts.ContainsKey($terms)) { [void]$standard.Add($terms) }
        elseif ($terms -cne 'Public domain' -and -not $links -and $entry.name -cnotin $fontPackages) { $problems.Add("$package ($terms) contains no text of its license") }
        @{ Name = "$($entry.name) $($entry.versionInfo)"; Terms = $terms; Owner = Get-Owner $folder; Links = $links }
    }
    Add-Section 'Standard texts' 'Of the licenses that the packages below name.' @(
        foreach ($terms in Get-Sorted $standard) { Add-Text "$legal/$($standardTexts[$terms])" "texts/$($standardTexts[$terms])" })
    return $rows
}

function Format-Link([string]$address) { return "<a href=`"$(ConvertTo-Html $address)`">$(ConvertTo-Html $address)</a>" }

<# Writes index.html, unless something is missing. #>
function Write-Page([string]$title, [string]$introduction, $rows) {
    $lines = @(
        '<!DOCTYPE html>', '<html lang="en">', '<meta charset="utf-8">', "<title>$title</title>"
        '<style>body { font: 15px/1.5 sans-serif; max-width: 60em; margin: 2em auto; padding: 0 1em } td { vertical-align: top; padding: .2em 1em .2em 0; overflow-wrap: anywhere }</style>'
        '<h1>Licenses</h1>', "<p>$introduction</p>"
        foreach ($section in $sections) {
            "<h2>$(ConvertTo-Html $section.Title)</h2>", "<p>$($section.Text)</p>", '<ul>'
            foreach ($link in $section.Links) { "<li>$(Format-Link $link)</li>" }
            '</ul>'
        }
        '<h2>NuGet packages</h2>', "<p>Also as an SPDX list: $(Format-Link 'packages.spdx.json')</p>", '<table>'
        '<tr><th>Package<th>License<th>Copyright or authors<th>Texts</tr>'
        foreach ($row in $rows) {
            "<tr><td>$(ConvertTo-Html $row.Name)<td>$(ConvertTo-Html $row.Terms)<td>$(ConvertTo-Html $row.Owner)<td>$($row.Links.ForEach({ Format-Link $_ }) -join '<br>')</tr>"
        }
        '</table>', '</html>', ''
    )
    [IO.File]::WriteAllText("$output/index.html", $lines -join "`n")
    if ($problems.Count -gt 0) {
        [IO.Directory]::Delete($output, $true)  # Never a list that looks complete.
        throw "The licenses in $output are not complete:`n  $($problems -join "`n  ")"
    }
}
