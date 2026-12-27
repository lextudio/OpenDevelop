# Makes ide.tar for the page: the IDE's files of the last desktop build, with Services and Samples, changed by the Patcher.
#
#   pack-ide.ps1 <ide.tar> [-Configuration Release] [-IdeSource <another checkout whose desktop build is used>]
#
# Needs the page (Page/out), as its runtime has some of the assemblies already, and Services and Patcher, built for Release.
param([Parameter(Mandatory)][string]$Output, [string]$Configuration = 'Debug', [string]$IdeSource)

. "$PSScriptRoot/archive.ps1"

# The design hosts, and what starts them in a worker. stage-ide.ps1 leaves hosts out.
$designHosts = @(
    @{ Folder = 'AddIns/DisplayBindings/WpfDesign/Host'; Program = 'WpfDesign.SurfaceHost.dll'; Starter = 'DesignHost' }
    @{ Folder = 'AddIns/DisplayBindings/FormsDesigner/Host'; Program = 'FormsDesigner.Host.dll'; Starter = 'FormsHost' }
)
$leftOut = @(
    # They run other programs.
    'AddIns/Misc/AndroidSdkManager', 'AddIns/Misc/Chat', 'AddIns/Misc/DeviceManager', 'bin/Tools'
    'AddIns/BackendBindings/CSharpBinding/Interactive'
    # Its designer's host does not run in a page.
    'AddIns/BackendBindings/BlueprintBinding'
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
foreach ($designHost in $designHosts) {
    $name = $designHost.Starter
    $designHost.Starter = Get-Existing "$PSScriptRoot/$name/bin/Release/net11.0/OpenDevelop.Launchers.Browser.$name.dll" "dotnet build $name/$name.csproj -c Release"
}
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

# A design host has the page's runtime for itself, in a worker, and there it finds only what is in its folder, and those of the IDE's own
# files that its shared.txt names (designer.js).
$waiting = [IO.File]::ReadAllLines("$PSScriptRoot/Patcher/blocking-calls.txt").ForEach({ $_.Split('|')[0].Trim() })  # Changed for the page's thread.
foreach ($designHost in $designHosts) {
    $folder = $designHost.Folder
    [void](Get-Existing "$source/$folder/$($designHost.Program)" 'is the designer built?')
    [void][IO.Directory]::CreateDirectory("$ide/$folder")
    $shared = foreach ($file in [IO.Directory]::GetFiles("$source/$folder", '*.dll')) {
        $name = [IO.Path]::GetFileName($file)
        # ProGPU.* and PrintingTools.* are leftovers of an older OpenAvalon in a folder that was built more than once.
        if ($inPage.Contains($name) -or (Test-Pattern $name 'ProGPU.*', 'PrintingTools.*')) { continue }
        try { $version = [Reflection.AssemblyName]::GetAssemblyName($file).FullName }
        catch [BadImageFormatException] { continue }  # A library of the desktop.
        $common = "$ide/$name"
        if ($name -cnotin $waiting -and [IO.File]::Exists($common) -and [Reflection.AssemblyName]::GetAssemblyName($common).FullName -ceq $version) { $name }
        else { Copy-Into $file "$ide/$folder" }
    }
    [IO.File]::WriteAllLines("$ide/$folder/shared.txt", [string[]]$shared)
    Copy-Into $designHost.Starter "$ide/$folder"
}

# Before the Patcher, which would keep the desktop's precompiled code of what it changes.
"$(& "$PSScriptRoot/../Shared/il-only.ps1" $ide) assemblies made IL only"
Copy-Into $services $ide
Copy-Folder "$PSScriptRoot/Samples" "$ide/samples" { param($path, $name) $name -cin 'bin', 'obj' }
foreach ($arguments in ('ide', $ide, $services, "$PSScriptRoot/Patcher/blocking-calls.txt"), ('methods', $ide, "$PSScriptRoot/Patcher/shared-changes.txt", "$PSScriptRoot/Patcher/ide-changes.txt")) {
    & $dotnet $patcher @arguments
    if ($LASTEXITCODE -ne 0) { throw "The IDE's assemblies were not changed." }
}
# After the Patcher, which follows references to them.
foreach ($file in [IO.Directory]::GetFiles($ide)) {
    if ($inPage.Contains([IO.Path]::GetFileName($file))) { [IO.File]::Delete($file) }
}
foreach ($path in $inThePage) { [IO.File]::Delete((Get-Existing "$ide/$path" 'is the Terminal add-in built?')) }
New-Archive $ide $Output
