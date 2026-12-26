# Collects the IDE's files for a platform without a desktop: the managed ones of the last desktop build.
#
#   stage-ide.ps1 <repository> <output folder> [-Configuration Debug] [-Without AddIns/Misc/Chat,data/fonts]
#
# The output folder is replaced. It gets the application's assemblies at its root, data/ and AddIns/. -Without names more folders to leave
# out, such as add-ins that the platform cannot run.
param(
    [Parameter(Mandatory)][string]$Repository,
    [Parameter(Mandatory)][string]$Output,
    [string]$Configuration = 'Debug',
    [string[]]$Without = @()
)

. "$PSScriptRoot/files.ps1"

# Programs and libraries of the desktop, and what only its processes use. The translated messages of the libraries are hundreds of
# megabytes that the IDE does not show.
$unwantedFiles = [regex]'\.(pdb|exe|dylib|so|xml\.gz)$|^CliclickSharp|^(Microsoft|System)\..*\.resources\.dll$'
$unwantedFolders = 'runtimes', 'ref', 'wwwroot.br', 'CliclickSharp'
# Of the desktop build's folder. publish/ is the whole IDE once more, after a run of dist.ps1. The hosts that a platform needs, it takes itself.
$unwantedInBuild = 'AddIns', 'data', 'RoslynHost', 'publish'
$wantedInBuild = 'bin', 'Current', 'DesignerProtocol', 'ExtensibilityBuild', 'ExtensibilityHost', 'LibreWPF', 'Roslyn', 'Roslynator', 'SdkResolvers', 'Sdks', 'Templates'
# Roslynator is loaded from the application's folder only; builds copy it into every add-in that refers to the C# service.
$unwantedInAddIns = 'Host', 'MicrosoftHost', 'fsautocomplete', 'net10.0', 'net10.0-windows', 'Roslynator'

<# Copies a folder. $skip gets the path of each folder below it, with slashes, and its name. #>
function Copy-Wanted([string]$source, [string]$target, [scriptblock]$skip, [string]$below = '') {
    $made = $false
    foreach ($entry in [IO.DirectoryInfo]::new($source).EnumerateFileSystemInfos()) {
        $name = $entry.Name
        $copy = [IO.Path]::Combine($target, $name)
        if ($entry -is [IO.DirectoryInfo]) {
            if ($name -cnotin $unwantedFolders -and -not (& $skip "$below$name" $name)) { Copy-Wanted $entry.FullName $copy $skip "$below$name/" }
        }
        elseif (-not $unwantedFiles.IsMatch($name)) {
            if (-not $made) {
                [void][IO.Directory]::CreateDirectory($target)
                $made = $true
            }
            [void]$entry.CopyTo($copy, $true)
        }
    }
}

$Repository = Get-FullPath $Repository
$Output = Get-FullPath $Output
$built = "$Repository/src/Main/SharpDevelop/bin/$Configuration/net11.0-windows"
$list = "$built/OpenDevelop.host-assemblies.txt"
if (-not [IO.File]::Exists($list)) { throw "$built has no complete desktop build of the IDE. Build it first: ./build.ps1 all" }
# A build deletes no folder that something else has left there, and it would be packed. Those with translations need no name.
$unknown = foreach ($folder in [IO.DirectoryInfo]::new($built).EnumerateDirectories()) {
    if ($folder.Name -cnotin ($unwantedFolders + $unwantedInBuild + $wantedInBuild) -and
        $folder.EnumerateFiles('*', 'AllDirectories').Where({ $_.Name -cnotlike '*.resources.dll' }, 'First')) { $folder.Name }
}
if ($unknown) {
    throw "$built has folders that are not known: $($unknown -join ', '). Delete them if they are leftovers. If the IDE needs them, name them in `$wantedInBuild of $PSCommandPath."
}
Clear-OwnFolder $Output

$excluded = @('AddIns/LanguageServices', 'AddIns/Debugger/android', 'AddIns/Debugger/ios') + ($Without -split ',').ForEach({ $_.TrimEnd('/') })  # From another shell a list is one text.
Copy-Wanted $built $Output { param($path) $path -cin $unwantedInBuild -or $path -cin $excluded }
Copy-Wanted "$Repository/data" "$Output/data" { param($path) "data/$path" -cin $excluded }
Copy-Wanted "$Repository/AddIns" "$Output/AddIns" { param($path, $folder) "AddIns/$path" -cin $excluded -or $folder -cin $unwantedInAddIns }

# The shell's own assemblies are loaded from the root, never from an add-in's folder.
$shell = [Collections.Generic.HashSet[string]]::new([string[]]-split [IO.File]::ReadAllText($list))
foreach ($file in [IO.Directory]::GetFiles("$Output/AddIns", '*', [IO.SearchOption]::AllDirectories)) {
    $library = [IO.Path]::GetFileName($file).Replace('.resources.dll', '.dll')
    if (($shell.Contains($library) -or $library -clike 'OpenAvalon.*') -and [IO.File]::Exists("$Output/$library")) { [IO.File]::Delete($file) }
}
