# Collects the licenses and notices of the libraries in a tablet's application, with an index.html that lists them.
#
#   pack-licenses.ps1 <files> <graphs> <runtime packs> [-IdeSource <another checkout whose desktop build is used>]
#
# <files> is the folder with the application's own files (ide/, dotnet/ ...); the texts go into licenses/libraries there. <graphs> are the
# project.assets.json of the application and of what it brings along, <runtime packs> the folders of .NET's packs in it, both separated by commas.
# The source of every assembly and font has to be known, and so has its license. Otherwise this names what is missing and fails.
param(
    [Parameter(Mandatory)][string]$Files,
    [Parameter(Mandatory)][string]$Graphs,
    [Parameter(Mandatory)][string]$RuntimePacks,
    [string]$IdeSource
)

. "$PSScriptRoot/licenses.ps1"

$Files = Get-FullPath $Files
$source = $IdeSource ? (Get-FullPath $IdeSource) : $repository
$output = "$Files/licenses/libraries"
if ([IO.Directory]::Exists($output)) { [IO.Directory]::Delete($output, $true) }
[void][IO.Directory]::CreateDirectory($output)

foreach ($graph in $Graphs.Split(',')) { foreach ($package in Read-Graph (Get-FullPath $graph)) { [void]$packages.Add($package) } }
Read-Sources

$framework = [Collections.Generic.HashSet[string]]::new($ignoreCase)
Add-Section '.NET' 'The runtime and the libraries for the system of the tablet.' @(
    foreach ($pack in $RuntimePacks.Split(',')) {
        $pack = Get-FullPath $pack  # <name>/<version>
        foreach ($file in [IO.Directory]::GetFiles($pack, '*.dll', [IO.SearchOption]::AllDirectories)) { [void]$framework.Add([IO.Path]::GetFileName($file)) }
        $name = [IO.Path]::GetFileName([IO.Path]::GetDirectoryName($pack))
        $texts = [IO.Directory]::GetFiles($pack).ForEach({ [IO.Path]::GetFileName($_) }).Where({ $noticeFile.IsMatch($_) })
        if (-not ($texts -match '^license')) { $problems.Add("$pack contains no text of its license") }
        foreach ($file in Get-Sorted $texts) { Add-Text "$pack/$file" "runtime/$name/$file" }
    })

# The SDK has notices of its own, but not for the packages beside it.
$assemblies, $fonts = [Collections.Generic.HashSet[string]]::new(), [Collections.Generic.HashSet[string]]::new()
foreach ($folder in [IO.Directory]::GetDirectories($Files).ForEach({ [IO.Path]::GetFileName($_) }).Where({ $_ -cne 'dotnet' })) {
    foreach ($file in [IO.Directory]::GetFiles("$Files/$folder", '*', [IO.SearchOption]::AllDirectories)) {
        $name = [IO.Path]::GetFileName($file)
        if ($name -match '\.(ttf|otf|woff2?)$') { [void]$fonts.Add($name) }
        # Some old packages have assemblies with the names of the framework's own, which are the ones for the user's programs.
        elseif ($name -clike '*.dll' -and ($folder -ceq 'ide' -or -not $framework.Contains($name))) { [void]$assemblies.Add($name.Replace('.resources.dll', '.dll')) }
    }
}
if ([IO.Directory]::Exists("$Files/dotnet/packages")) {
    foreach ($folder in [IO.Directory]::GetDirectories("$Files/dotnet/packages").ForEach({ [IO.Directory]::GetDirectories($_) })) {
        $name = [regex]::Match([IO.File]::ReadAllText([IO.Directory]::GetFiles($folder, '*.nuspec')[0]), '<id>\s*(.+?)\s*</id>').Groups[1].Value
        [void]$packages.Add("$name/$([IO.Path]::GetFileName($folder))")
    }
}

Add-Fonts (Get-Sorted $fonts)
Add-Assemblies $assemblies $framework
$rows = Add-Packages
Write-Page 'OpenDevelop: licenses of the libraries' 'The projects and packages that this application contains, and the licenses and notices of each.' $rows
"${output}: $($packages.Count) packages, $([IO.Directory]::GetFiles($output, '*', [IO.SearchOption]::AllDirectories).Length) files"
