# Makes ide.tar for the page: the IDE's files of the last desktop build, with Services and Samples, changed by the Patcher.
#
#   pack-ide.ps1 <ide.tar> [-Configuration Release] [-IdeSource <another checkout whose desktop build is used>]
#
# Needs the page (Page/out), as its runtime has some of the assemblies already, and Services and Patcher, built for Release.
param([Parameter(Mandatory)][string]$Output, [string]$Configuration = 'Debug', [string]$IdeSource)

. "$PSScriptRoot/archive.ps1"

# The WPF design host. stage-ide.ps1 leaves hosts out.
$designHost = 'AddIns/DisplayBindings/WpfDesign/Host'
$leftOut = @(
    # They run other programs.
    'AddIns/Misc/AndroidSdkManager', 'AddIns/Misc/Chat', 'AddIns/Misc/DeviceManager', 'bin/Tools'
    'AddIns/BackendBindings/CSharpBinding/Interactive'
    # Their designers' hosts do not run in a page: forms open as text.
    'AddIns/BackendBindings/BlueprintBinding', 'AddIns/DisplayBindings/FormsDesigner'
    # For builds of add-ins, and for add-ins in a process of their own.
    'ExtensibilityBuild', 'ExtensibilityHost', 'SdkResolvers'
    # The page has its own.
    'data/fonts', 'AddIns/Analysis/UnitTesting/LibreWPF'
)
# The debug adapter, a program that Debugger.AddIn.dll starts on a desktop. The page debugs in the build worker, but the add-in looks
# for the adapter's file first, and the page knows by its name what is started.
$debugAdapter = 'SharpDbg.*', 'ICorDebugSharp*', 'Microsoft.Diagnostics.Runtime*', 'Gee.External.Capstone*', 'Azure.*', 'Microsoft.Identity*', 'System.ClientModel*'
# Its other half, native code, is linked into the page's runtime, and only the page's own copy finds it.
$inThePage = @('AddIns/Misc/Terminal/LibGhostty.Net.dll')

# Templates of File > New whose programs do not build or run in a page: add-ins of the user, `dotnet run` with a file, and Node.
$templates = @('FileBasedApp', 'ExtensionProject', 'ExtensionCommand', 'ExtensionOptions', 'ExtensionToolWindow').ForEach({ "Templates/Bundled/$_" }) + @(
    'AddIns/BackendBindings/TypeScriptBinding/Templates/NodeProject', 'AddIns/BackendBindings/TypeScriptBinding/Templates/NodeProjectTypeScript')

function Get-Existing([string]$path, [string]$hint) {
    if (-not [IO.Path]::Exists($path)) { throw "$path is missing: $hint" }
    return $path
}

$Output = Get-FullPath $Output
$source = $IdeSource ? (Get-FullPath $IdeSource) : $repository
$services = Get-Existing "$PSScriptRoot/Services/bin/Release/net11.0/OpenDevelop.Launchers.Browser.Services.dll" 'dotnet build Services/Services.csproj -c Release'
$patcher = Get-Existing "$PSScriptRoot/Patcher/bin/Release/net11.0/Patcher.dll" 'dotnet build Patcher/Patcher.csproj -c Release'
$ownHost = Get-Existing "$PSScriptRoot/DesignHost/bin/Release/net11.0/OpenDevelop.Launchers.Browser.DesignHost.dll" 'dotnet build DesignHost/DesignHost.csproj -c Release'
# The names of the assemblies in the page's runtime, which asks for a file of the IDE only when it has none itself.
$inPage = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($file in [IO.Directory]::GetFiles((Get-Existing "$PSScriptRoot/Page/out/wwwroot/_framework" 'dotnet publish Page/Page.csproj -c Release -o Page/out'))) {
    if ([IO.Path]::GetFileName($file) -cmatch '^(.+?)(\.[a-z0-9]{10})?\.wasm$') { [void]$inPage.Add("$($Matches[1]).dll") }
}

# build.ps1 goes on with the version in src/Main/GlobalAssemblyInfo.cs, also when a build without GitVersion has written 0.0.0 there.
$program = Get-Existing "$source/src/Main/SharpDevelop/bin/$Configuration/net11.0-windows/ICSharpCode.SharpDevelop.dll" 'is the IDE built?'
if ([Reflection.AssemblyName]::GetAssemblyName($program).Version.Major -eq 0) { throw 'The IDE has the version 0.0.0: delete src/Main/GlobalAssemblyInfo.cs and .vb, and build it again.' }

$ide = "$repository/artifacts/browser/ide"
& "$PSScriptRoot/../Shared/stage-ide.ps1" $source $ide -Configuration $Configuration -Without $leftOut
foreach ($file in [IO.Directory]::GetFiles("$ide/AddIns/Debugger")) {
    $name = [IO.Path]::GetFileName($file)
    if ($name -cne 'SharpDbg.Cli.dll' -and (Test-Pattern $name $debugAdapter)) { [IO.File]::Delete($file) }
}
& "$PSScriptRoot/../Shared/hide-entries.ps1" $ide "$PSScriptRoot/../Shared/hidden-entries.txt", "$PSScriptRoot/hidden-entries.txt"

foreach ($name in $templates) { [IO.Directory]::Delete((Get-Existing "$ide/$name" 'was the template renamed?'), $true) }

# The design host has the page's runtime for itself, in a worker, and there it finds only what is in its folder.
[void](Get-Existing "$source/$designHost/WpfDesign.SurfaceHost.dll" 'is the WPF designer built?')
[void][IO.Directory]::CreateDirectory("$ide/$designHost")
foreach ($file in [IO.Directory]::GetFiles("$source/$designHost")) {
    $name = [IO.Path]::GetFileName($file)
    # ProGPU.* and PrintingTools.* are leftovers of an older OpenAvalon in a folder that was built more than once.
    if ($name -clike '*.dll' -and -not $inPage.Contains($name) -and -not (Test-Pattern $name 'ProGPU.*', 'PrintingTools.*')) { Copy-Into $file "$ide/$designHost" }
}
Copy-Into $ownHost "$ide/$designHost"

# Before the Patcher, which would keep the desktop's precompiled code of what it changes.
"$(& "$PSScriptRoot/../Shared/il-only.ps1" $ide) assemblies made IL only"
Copy-Into $services $ide
Copy-Folder "$PSScriptRoot/Samples" "$ide/samples" { param($path, $name) $name -cin 'bin', 'obj' }
foreach ($arguments in ('ide', $ide, $services, "$PSScriptRoot/Patcher/blocking-calls.txt"), ('methods', $ide, "$PSScriptRoot/Patcher/shared-changes.txt")) {
    & $dotnet $patcher @arguments
    if ($LASTEXITCODE -ne 0) { throw "The IDE's assemblies were not changed." }
}
# After the Patcher, which follows references to them.
foreach ($file in [IO.Directory]::GetFiles($ide)) {
    if ($inPage.Contains([IO.Path]::GetFileName($file))) { [IO.File]::Delete($file) }
}
foreach ($path in $inThePage) { [IO.File]::Delete((Get-Existing "$ide/$path" 'is the Terminal add-in built?')) }
New-Archive $ide $Output
