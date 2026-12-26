#!/usr/bin/env pwsh
# Builds the iPad launcher with the IDE's files, from a desktop build for Release, into artifacts/ipad:
#   OpenDevelop.app  the application, not signed yet; sign.ps1 does that
#   files/           what was collected for it: ide/, dotnet/, programs/, runtime/ and OpenDevelop.iPad.Ide.dll
# Needs macOS, the iOS workload of the .NET SDK and the Xcode that goes with it.
#
#   build.ps1 [-NoSdk] [-Store] [-Configuration Release] [-IdeSource <folder>]
#
# -NoSdk leaves out the packed .NET SDK; the IDE then cannot build. -Store is for the App Store: without the agent that tests the IDE through a port,
# and only for iPads with an M1 or better and iPadOS 26. -IdeSource names another checkout whose desktop build is used.
param(
    [switch]$NoSdk,
    [switch]$Store,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [string]$IdeSource
)

. "$PSScriptRoot/../Shared/files.ps1"

$shared = Get-FullPath "$PSScriptRoot/../Shared"
$repository = Get-FullPath "$PSScriptRoot/../../../.."
$IdeSource = $IdeSource ? (Get-FullPath $IdeSource) : $repository
$output = "$repository/artifacts/ipad"
$files = "$output/files"
$ide = "$files/ide"
$app = "$output/OpenDevelop.app"
$dotnet = $env:DOTNET ? $env:DOTNET : 'dotnet'
if (-not $env:NUGET_PACKAGES) { $env:NUGET_PACKAGES = "$repository/artifacts/nuget-packages" }

function Invoke-Dotnet {
    & $dotnet @args | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0..1] -join ' ') failed." }
}

function Build-Project([string]$project, [string[]]$more = @()) {
    Invoke-Dotnet build $project '-c' 'Release' '-v:q' '-nologo' '-clp:ErrorsOnly;NoSummary' @more
}

<# Version, identity and whether an assembly was compiled without optimization; null for a file that is no assembly. #>
function Read-Assembly([string]$file) {
    $image = [Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($file))
    try {
        if (-not $image.HasMetadata) { return $null }
        $metadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($image)
        if (-not $metadata.IsAssembly) { return $null }
        $assembly = $metadata.GetAssemblyDefinition()
        $unoptimized = $false
        foreach ($handle in $assembly.GetCustomAttributes()) {
            $attribute = $metadata.GetCustomAttribute($handle)
            if ($attribute.Constructor.Kind -ne 'MemberReference') { continue }
            $type = $metadata.GetMemberReference([Reflection.Metadata.MemberReferenceHandle]$attribute.Constructor).Parent
            if ($type.Kind -ne 'TypeReference') { continue }
            if ($metadata.GetString($metadata.GetTypeReference([Reflection.Metadata.TypeReferenceHandle]$type).Name) -cne 'DebuggableAttribute') { continue }
            $value = $metadata.GetBlobBytes($attribute.Value)  # 1, 0 and the modes as a number
            $unoptimized = $value.Length -ge 6 -and ([BitConverter]::ToInt32($value, 2) -band [Diagnostics.DebuggableAttribute+DebuggingModes]::DisableOptimizations) -ne 0
        }
        return [pscustomobject]@{
            Version = $assembly.Version
            Id = $metadata.GetGuid($metadata.GetModuleDefinition().Mvid)
            Unoptimized = $unoptimized
        }
    }
    finally { $image.Dispose() }
}

<# Copies a library without its link to the code compiled ahead, which belongs to the runtime of the application. #>
function Copy-Interpreted([string]$file, [string]$folder) {
    $bytes = [IO.File]::ReadAllBytes($file)
    $headers = [Reflection.PortableExecutable.PEReader]::new([IO.MemoryStream]::new($bytes)).PEHeaders
    [BitConverter]::GetBytes([uint16][Reflection.PortableExecutable.Machine]::Arm64).CopyTo($bytes, $headers.CoffHeaderStartOffset)
    $flags = [int]$headers.CorHeader.Flags -band -bnot [int][Reflection.PortableExecutable.CorFlags]::ILLibrary -bor [int][Reflection.PortableExecutable.CorFlags]::ILOnly
    [BitConverter]::GetBytes($flags).CopyTo($bytes, $headers.CorHeaderStartOffset + 16)
    [Array]::Clear($bytes, $headers.CorHeaderStartOffset + 64, 8)  # the managed native header
    [IO.File]::WriteAllBytes("$folder/$([IO.Path]::GetFileName($file))", $bytes)
}

<# Puts a native library of the runtime pack into the application as a framework. #>
function Add-Framework([string]$library, [string]$name = $library, [string[]]$changes = @()) {
    $folder = "$app/Frameworks/$name.framework"
    [void][IO.Directory]::CreateDirectory($folder)
    [IO.File]::Copy("$pack/runtimes/ios-arm64/native/$library.dylib", "$folder/$name")
    & install_name_tool -id "@rpath/$name.framework/$name" @changes "$folder/$name" 2>$null  # it warns of the signature, which sign.ps1 renews
    if ($LASTEXITCODE -ne 0) { throw "$library was not renamed." }
    # As the application's own ones, which the iOS SDK describes.
    [IO.File]::Copy("$app/Frameworks/libcoreclr.framework/Info.plist", "$folder/Info.plist")
    foreach ($key in 'CFBundleExecutable', 'CFBundleName') { & plutil -replace $key -string $name "$folder/Info.plist" }
    & plutil -replace CFBundleIdentifier -string "$(& plutil -extract CFBundleIdentifier raw "$app/Info.plist").$name" "$folder/Info.plist"
    if ($LASTEXITCODE -ne 0) { throw "$name was not described." }
}

<# Removes the folders of a template package that match. #>
function Remove-Templates([string]$package, [string[]]$patterns) {
    $archive = [IO.Compression.ZipFile]::Open($package, 'Update')
    try {
        foreach ($entry in @($archive.Entries)) {
            if (Test-Pattern $entry.FullName $patterns.ForEach({ "content/$_/*" })) { $entry.Delete() }
        }
    }
    finally { $archive.Dispose() }
}

Write-Host "The IDE's files"
[void][IO.Directory]::CreateDirectory($files)
$leftOut = @(
    # They start other programs, which the iPad does not do; Chat and the Start Page have a process of their own.
    'AddIns/Misc/AndroidSdkManager', 'AddIns/Misc/Chat', 'AddIns/Misc/DeviceManager', 'AddIns/Misc/StartPage', 'AddIns/VersionControl'
    'AddIns/Analysis/UnitTesting', 'AddIns/BackendBindings/CSharpBinding/Interactive'
    # The designers have a host process; forms and XAML open as text.
    'AddIns/BackendBindings/BlueprintBinding', 'AddIns/DisplayBindings/DesignerCanvas', 'AddIns/DisplayBindings/FormsDesigner', 'AddIns/DisplayBindings/WpfDesign'
    # The App Store does not allow an application to install code that changes it (guideline 2.5.2).
    'AddIns/Misc/AddInManager2'
)
& "$shared/stage-ide.ps1" $IdeSource $ide -Configuration $Configuration -Without $leftOut
# Templates whose projects cannot be built: extensions and F# need programs. Copies of the first ones are in other add-ins.
foreach ($folder in [IO.Directory]::GetDirectories($ide, 'Bundled', [IO.SearchOption]::AllDirectories)) {
    foreach ($template in [IO.Directory]::GetDirectories($folder)) {
        if (Test-Pattern ([IO.Path]::GetFileName($template)) 'Extension*', '*-fsharp') { [IO.Directory]::Delete($template, $true) }
    }
}
foreach ($template in [IO.Directory]::GetDirectories("$ide/AddIns/BackendBindings/TypeScriptBinding/Templates", 'NodeProject*')) { [IO.Directory]::Delete($template, $true) }
if ($Store) { foreach ($library in 'LeXtudio.DevFlow.Agent.Core', 'LeXtudio.DevFlow.Agent.LibreWpf', 'Fizzler') { [IO.File]::Delete("$ide/$library.dll") } }
& "$shared/hide-entries.ps1" $ide "$shared/hidden-entries.txt", "$PSScriptRoot/hidden-entries.txt"
$built = "$IdeSource/src/Main/SharpDevelop/bin/$Configuration/net11.0-windows"
# The C# host, which runs in the IDE's process here, and the one library of it that the IDE does not have.
[void][IO.Directory]::CreateDirectory("$ide/RoslynHost")
Copy-Into "$built/RoslynHost/ICSharpCode.Roslyn.Host.dll" "$ide/RoslynHost"
Copy-Into "$built/RoslynHost/ICSharpCode.Designer.Server.dll" $ide
# The XAML language server, which runs there too, with the IDE's Roslyn. Projects for Microsoft's WPF cannot be built on the iPad.
$xaml = 'AddIns/LanguageServices/LibreWpfXamlLanguageServer'
[void][IO.Directory]::CreateDirectory("$ide/$xaml")
foreach ($library in 'LanguageServer', 'Workspace', 'Xaml') { Copy-Into "$IdeSource/$xaml/WinUiXaml.$library.dll" "$ide/$xaml" }
# .NET 11.0.1's interpreter takes the wrong catch block in methods that were compiled without optimization.
$unoptimized = [IO.Directory]::GetFiles($ide, '*.dll', [IO.SearchOption]::AllDirectories).Where({ [IO.Path]::GetFileName($_) -match '^(ICSharpCode|OpenDevelop|WinUiXaml)\.' -and (Read-Assembly $_).Unoptimized })
if ($unoptimized) { throw "These were compiled without optimization; build the IDE as doc/technotes/ipad-launcher.md says: $($unoptimized.ForEach({ [IO.Path]::GetRelativePath($ide, $_) }) -join ', ')" }

Build-Project "$PSScriptRoot/Ide/OpenDevelop.iPad.Ide.csproj" "-p:IdeFolder=$ide/"
Copy-Into "$PSScriptRoot/Ide/bin/Release/net11.0/OpenDevelop.iPad.Ide.dll" $files
# What a program of the user gets for itself: a console, and what runs it.
[void][IO.Directory]::CreateDirectory("$files/programs")
Build-Project "$PSScriptRoot/../Browser/Runtime/Console/System.Console.csproj"
Copy-Into "$PSScriptRoot/../Browser/Runtime/bin/System.Console.dll" "$files/programs"
Build-Project "$PSScriptRoot/Programs/OpenDevelop.iPad.Programs.csproj"
Copy-Into "$PSScriptRoot/Programs/bin/Release/net11.0/OpenDevelop.iPad.Programs.dll" "$files/programs"

Write-Host 'The application'
$project = "$PSScriptRoot/OpenDevelop.iPad.csproj"
$framework = 'net11.0-ios27.2'
& "$PSScriptRoot/make-icon.ps1" "$PSScriptRoot/../Browser/Page/wwwroot/index.html" "$PSScriptRoot/obj/Assets.xcassets"
# iPadOS takes an update only when its number is higher.
$number = "$(& git -C $repository rev-list --count HEAD)".Trim()
if ($LASTEXITCODE -ne 0) { throw 'The number of commits is not known.' }
$libraries = "$PSScriptRoot/obj/Libraries"
if ([IO.Directory]::Exists($libraries)) { [IO.Directory]::Delete($libraries, $true) }
[void][IO.Directory]::CreateDirectory($libraries)
$version = "$(& $dotnet --version)".Trim()
$sdks = (& $dotnet --list-sdks).Where({ $_.StartsWith("$version [") }, 'First')[0].Substring($version.Length + 2).TrimEnd(']')
# The application, the IDE and MSBuild share a process, which can have one version of each library: the newer one.
Invoke-Dotnet restore $project '-v:q' '-nologo' "-p:IdeFolder=$ide/"
$fromPackages = (& $dotnet msbuild $project -t:ComputeResolvedFilesToPublishList -getItem:ResolvedFileToPublish -p:Configuration=Release "-p:TargetFramework=$framework" "-p:IdeFolder=$ide/" | ConvertFrom-Json).Items.ResolvedFileToPublish
foreach ($library in $fromPackages.Where({ $_.Extension -ceq '.dll' -and $_.NuGetPackageId -and $_.NuGetPackageId -cnotlike 'Microsoft.NETCore.App.Runtime.*' })) {
    $newer = "$sdks/$version/$($library.Filename).dll"
    if ([IO.File]::Exists($newer) -and (Read-Assembly $newer).Version -gt (Read-Assembly $library.FullPath).Version) { Copy-Into $newer $libraries }
}
[void](& "$shared/il-only.ps1" $libraries)
# .NET for iOS refuses to create even the data of a file event, which Ide/FileWatchers.cs reports.
Build-Project "$PSScriptRoot/../Browser/Runtime/Watcher/System.IO.FileSystem.Watcher.csproj"
Copy-Into "$PSScriptRoot/../Browser/Runtime/bin/System.IO.FileSystem.Watcher.dll" $libraries
$system = $Store ? '26.0' : '17.0'
Build-Project $project '-f', $framework, "-p:IdeFolder=$ide/", "-p:SupportedOSPlatformVersion=$system", "-p:ApplicationDisplayVersion=$((Read-Assembly "$ide/OpenDevelop.dll").Version.ToString(3))", "-p:ApplicationVersion=$number"
$precompiled = (& $dotnet msbuild $project -getItem:PrecompiledFromIde "-p:TargetFramework=$framework" | ConvertFrom-Json).Items.PrecompiledFromIde.Identity
$bundle = "$PSScriptRoot/bin/Release/$framework/ios-arm64/OpenDevelop.iPad.app"

if ($NoSdk) {
    if ([IO.Directory]::Exists("$files/dotnet")) { [IO.Directory]::Delete("$files/dotnet", $true) }
}
else {
    Write-Host 'The packed .NET SDK'
    Build-Project "$shared/InProcessCsc/InProcessCsc.csproj"
    Invoke-Dotnet restore "$shared/Sdk/WpfPackages.csproj" '-v:q' '-nologo'
    $openAvalon = ([IO.File]::ReadAllText("$repository/global.json") | ConvertFrom-Json).'msbuild-sdks'.'OpenAvalon.Sdk'
    & "$shared/Sdk/pack-sdk.ps1" "$files/dotnet" ([IO.Path]::GetDirectoryName($sdks)) $version "$shared/InProcessCsc/bin/Release/net11.0/InProcessCsc.dll" "$shared/Sdk/obj/project.assets.json" $openAvalon -Web
    foreach ($file in 'LICENSE.txt', 'ThirdPartyNotices.txt') { Copy-Into "$sdks/../$file" "$files/dotnet" }
    # F#, the tools for Playwright and gRPC are programs, and Blazor for the browser needs a workload.
    foreach ($package in [IO.Directory]::GetFiles("$files/dotnet/templates", '*.projecttemplates.*.nupkg', [IO.SearchOption]::AllDirectories)) {
        Remove-Templates $package '*-FSharp*', 'Playwright-*', 'GrpcService-*', 'BlazorWasm*', 'BlazorWebWorker-*', 'ComponentsWebAssembly-*'
    }

    # The IDE and MSBuild share a process, which can have one version of each library: the newer one.
    $sdk = "$files/dotnet/sdk/$version"
    $removed = 0
    foreach ($file in [IO.Directory]::GetFiles($sdk, '*.dll')) {
        $name = [IO.Path]::GetFileNameWithoutExtension($file)
        $other = "$ide/$name.dll"
        if (-not [IO.File]::Exists($other)) { continue }
        [IO.File]::Delete($name -cin $precompiled -or (Read-Assembly $other).Version -gt (Read-Assembly $file).Version ? $file : $other)
        $removed++
    }
    Write-Host "$removed libraries were in the IDE and in the SDK; the newer ones are kept"
    # On a desktop the IDE writes this at its start; here its folder is read-only. Without it no project with an SDK from a package opens.
    [IO.File]::WriteAllText("$ide/SdkResolvers/Microsoft.Build.NuGetSdkResolver/Microsoft.Build.NuGetSdkResolver.xml", "<SdkResolver>
  <Path>../../../dotnet/sdk/$version/Microsoft.Build.NuGetSdkResolver.dll</Path>
</SdkResolver>
")
    foreach ($name in $precompiled) {
        $file = "$sdk/Roslyn/bincore/$name.dll"
        if ([IO.File]::Exists($file) -and (Read-Assembly $file).Version -gt (Read-Assembly "$ide/$name.dll").Version) {
            throw "The compiler of the SDK $version needs a newer $name than the IDE has. Use the SDK that goes with the IDE's Roslyn."
        }
    }
}
# .NET ends the application when code that was compiled ahead is not from the library that it finds.
foreach ($name in $precompiled) {
    if ((Read-Assembly "$bundle/$name.dll").Id -ne (Read-Assembly "$ide/$name.dll").Id) { throw "$name in the application is not the IDE's. Delete $PSScriptRoot/obj and build again." }
}

# The second runtime, for the programs of the user (Ide/ProgramRuntime.cs). Its libraries are copies, because the application's own have lost the
# code that was compiled ahead; the runtime has another name, because the system loads a library once.
$pack = (& $dotnet msbuild $project -t:ResolveFrameworkReferences -getItem:ResolvedRuntimePack "-p:TargetFramework=$framework" | ConvertFrom-Json).Items.ResolvedRuntimePack.
    Where({ $_.FrameworkName -ceq 'Microsoft.NETCore.App' }).PackageDirectory
if (-not $pack) { throw 'The .NET runtime for iOS was not found.' }
if ([IO.Directory]::Exists("$files/runtime")) { [IO.Directory]::Delete("$files/runtime", $true) }
[void][IO.Directory]::CreateDirectory("$files/runtime")
foreach ($library in [IO.Directory]::GetFiles("$pack/runtimes/ios-arm64/lib/net11.0", '*.dll')) { Copy-Interpreted $library "$files/runtime" }

# The Help menu opens the notices from here; the texts of the fonts are beside them in the IDE's folder.
if ([IO.Directory]::Exists("$files/licenses")) { [IO.Directory]::Delete("$files/licenses", $true) }
Copy-Folder "$repository/legal" "$files/licenses"
foreach ($file in 'LICENSE', 'THIRD-PARTY-NOTICES.md') { Copy-Into "$repository/$file" "$files/licenses" }
Copy-Folder "$pack/" "$files/licenses/dotnet" { param($path) $path -cnotlike '*.TXT' }

# iPadOS refuses an application that holds programs or libraries of macOS.
$magic = [byte[]]::new(4)
foreach ($file in [IO.Directory]::GetFiles($files, '*', [IO.SearchOption]::AllDirectories)) {
    $stream = [IO.File]::OpenRead($file)
    $length = $stream.Read($magic, 0, 4)
    $stream.Dispose()
    if ($length -eq 4 -and [Convert]::ToHexString($magic) -cin 'CFFAEDFE', 'CEFAEDFE', 'CAFEBABE') { [IO.File]::Delete($file) }
}

if ([IO.Directory]::Exists($app)) { [IO.Directory]::Delete($app, $true) }
foreach ($folder in $bundle, $files) {
    & cp -cR "$folder/." $app  # clones, which take no space; .NET would lose the links of the frameworks
    if ($LASTEXITCODE -ne 0) { throw "$folder was not copied." }
}
if ($Store) {
    # A later version cannot ask for a better device than the first one: https://developer.apple.com/library/archive/qa/qa1623/
    & plutil -replace UIRequiredDeviceCapabilities -json '["arm64", "ipad-minimum-performance-m1"]' "$app/Info.plist"
    # All encryption is that of the system, through .NET.
    & plutil -replace ITSAppUsesNonExemptEncryption -bool false "$app/Info.plist"
    if ($LASTEXITCODE -ne 0) { throw 'The settings for the App Store were not written.' }
}
# The second runtime and its debugger. The App Store takes a library only as a framework.
Add-Framework 'libcoreclr' 'ProgramRuntime'
# A runtime looks for this one library beside itself.
[IO.File]::Move("$app/runtime/System.Private.CoreLib.dll", "$app/Frameworks/ProgramRuntime.framework/System.Private.CoreLib.dll")
Add-Framework 'libmscordaccore'
Add-Framework 'libmscordbi' 'libmscordbi' '-change', '@rpath/libmscordaccore.dylib', '@rpath/libmscordaccore.framework/libmscordaccore'
$loose = [IO.Directory]::GetFiles($app, '*.dylib', [IO.SearchOption]::AllDirectories)
if ($loose) { throw "The App Store does not take these: $($loose.ForEach({ [IO.Path]::GetRelativePath($app, $_) }) -join ', ')" }
& du -sh $app "$app/Frameworks" "$app/ide" "$app/dotnet" "$app/runtime"
