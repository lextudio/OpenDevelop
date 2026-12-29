# Makes licenses/ in the site: the licenses and notices of everything that the site sends, with an index.html that lists them.
#
#   pack-licenses.ps1 <site> [-IdeSource <another checkout whose desktop build is used>]
#
# It starts from the files of the site: the source of each assembly and font has to be known, and so has its license. Otherwise it names what
# is missing and fails, and the site must not be published. Needs the whole site and the obj folders of the build that made it.
param([Parameter(Mandatory)][string]$Site, [string]$IdeSource)

. "$PSScriptRoot/archive.ps1"
. "$PSScriptRoot/../Shared/licenses.ps1"

$patchLists = 'https://github.com/lextudio/OpenDevelop/tree/master/src/Main/Launchers/Browser/Patcher'

$Site = Get-FullPath $Site
$source = $IdeSource ? (Get-FullPath $IdeSource) : $repository
$output = "$Site/licenses"
if ([IO.Directory]::Exists($output)) { [IO.Directory]::Delete($output, $true) }
[void][IO.Directory]::CreateDirectory($output)

# The assemblies in the runtimes, those in the IDE's folder, and the fonts. The SDK has notices of its own.
$inRuntimes, $names = [Collections.Generic.HashSet[string]]::new(), [Collections.Generic.HashSet[string]]::new()
foreach ($file in [IO.Directory]::GetFiles($Site, '*', [IO.SearchOption]::AllDirectories)) {
    if ($file.StartsWith([IO.Path]::Combine($Site, 'git', ''), 'Ordinal')) { continue }  # Not an assembly: git of LeXtudio.WebGit.
    $name = [IO.Path]::GetFileName($file)
    # A runtime's assembly: Name.<fingerprint>.wasm. dotnet.native.wasm is the runtime itself.
    if ($name -clike '*.wasm' -and $name -cnotlike 'dotnet.native.*') { [void]$inRuntimes.Add(($name -creplace '(\.[a-z0-9]{10})?\.wasm$', '.dll')) }
    else { [void]$names.Add($name) }
}
$archive = [Formats.Tar.TarReader]::new([IO.File]::OpenRead("$Site/ide.tar"), $false)
try {
    while ($entry = $archive.GetNextEntry()) {
        if ($entry.EntryType -ne 'Directory') { [void]$names.Add([IO.Path]::GetFileName($entry.Name)) }
    }
}
finally { $archive.Dispose() }
$assemblies = [Collections.Generic.HashSet[string]]::new([string[]]@($names).Where({ $_ -clike '*.dll' }).ForEach({ $_.Replace('.resources.dll', '.dll') }))
$fonts = Get-Sorted @($names).Where({ $_ -match '\.(ttf|otf|woff2?)$' })

foreach ($name in 'Page', 'CSharp', 'Build') {
    $graph = "$PSScriptRoot/$name/obj/project.assets.json"
    # They also bring native code, which is linked into the runtime, and scripts.
    if ([IO.File]::Exists($graph)) { foreach ($package in Read-Graph $graph) { [void]$packages.Add($package) } }
    else { $problems.Add("$graph is missing: build the site first") }
}
Read-Sources

Add-Section 'OpenDevelop' 'The IDE, the page and the parts that both contain as source.' @(
    Add-Text "$repository/LICENSE" 'LICENSE'
    Add-Text "$repository/THIRD-PARTY-NOTICES.md" 'THIRD-PARTY-NOTICES.md'
    Add-Text "$legal/Apache-2.0.txt" 'sources/MonoDevelop.AspNetCore-Apache-2.0.txt')

$sdk = Get-InstalledSdk
$installed = Get-FullPath "$sdk/../.."
Add-Section '.NET SDK' ('With MSBuild, NuGet and the C#, Visual Basic and F# compilers. Some assemblies of the .NET SDK and NuGet were changed so ' +
    "that they run in a browser; <a href=`"$patchLists`">the lists of the changes</a> name every method.") @(
    foreach ($name in 'LICENSE.txt', 'ThirdPartyNotices.txt') { Add-Text "$installed/$name" "dotnet-sdk/$name" })
if ([IO.File]::ReadAllText("$sdk/Microsoft.NETCoreSdk.BundledVersions.props") -cnotmatch '<BundledNETCoreAppPackageVersion>(.+?)<') { throw 'The SDK does not name its runtime' }
$version = $Matches[1]
$runtime = "$installed/packs/Microsoft.NETCore.App.Runtime.Mono.browser-wasm/$version"
Add-Section '.NET runtime for the browser' 'In the page and in its workers.' @(
    foreach ($name in 'LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT') { Add-Text "$runtime/$name" "dotnet-runtime/$name" })
$tools = @([IO.Directory]::GetDirectories("$installed/packs", 'Microsoft.NET.Runtime.Emscripten.*.Sdk.*').ForEach({ "$_/$version/tools/emscripten" }).Where({ [IO.Directory]::Exists($_) }))
if ($tools.Count -ne 1) { $problems.Add("$installed/packs has $($tools.Count) versions of Emscripten for .NET $version, not one") }
else {
    Add-Section 'Emscripten' 'Its C and C++ libraries are part of the runtime.' @(
        Add-Text "$($tools[0])/LICENSE" 'emscripten/LICENSE'
        foreach ($name in 'libc/musl/COPYRIGHT', 'compiler-rt/LICENSE.TXT', 'libcxx/LICENSE.TXT', 'libcxxabi/LICENSE.TXT', 'libunwind/LICENSE.TXT') {
            Add-Text "$($tools[0])/system/lib/$name" "emscripten/$name"
        })
}
# Every assembly of the framework is in the runtime's folder.
$framework = [Collections.Generic.HashSet[string]]::new([string[]][IO.Directory]::GetFiles($runtime, '*.dll', [IO.SearchOption]::AllDirectories).ForEach({ [IO.Path]::GetFileName($_) }), $ignoreCase)

Add-Fonts $fonts
# Some old packages have assemblies with the names of the framework's own, which are the ones in a runtime.
foreach ($name in $inRuntimes) {
    if (-not $framework.Contains($name)) { [void]$assemblies.Add($name) }
}
Add-Assemblies $assemblies $framework
$rows = Add-Packages
$gitPackage = @($packages).Where({ $_ -clike 'LeXtudio.WebGit/*' })[0]
if (-not $gitPackage) { $problems.Add('git comes from no package') }
else {
    $address = "https://github.com/lextudio/web-git/releases/tag/v$($gitPackage.Split('/')[1])"
    Add-Section 'git' "A program of its own, which the page only sends messages. It has the GPL 2. Its source, with the changes for a browser: <a href=`"$address`">$address</a>" @(
        foreach ($name in 'git.txt', 'zlib.txt') { Add-Text "$(Get-PackageFolder $gitPackage)/licenses/$name" "git/$name" })
}

Write-Page 'OpenDevelop in the browser: licenses' 'What OpenDevelop in the browser consists of, and the licenses and notices of each part.' $rows
"${output}: $($packages.Count) packages, $([IO.Directory]::GetFiles($output, '*', [IO.SearchOption]::AllDirectories).Length) files"
