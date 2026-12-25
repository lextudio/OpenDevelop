# Packs the managed part of the .NET SDK for a tablet: the layout of a dotnet folder, and packages/ with what a WPF project needs.
#
#   pack-sdk.ps1 <output folder> <dotnet folder> <SDK version> <InProcessCsc.dll> <project.assets.json of WpfPackages.csproj> <OpenAvalon.Sdk version>
param(
    [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory)][string]$Dotnet,
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$Compiler,
    [Parameter(Mandatory)][string]$Assets,
    [Parameter(Mandatory)][string]$OpenAvalonSdk
)

. "$PSScriptRoot/../files.ps1"

# What a build in one process never uses: files by name, and paths below the SDK's folder.
$skippedNames = 'net472', '*.resources.dll', '*.dylib', '*.so', '*.exe'
$skippedPaths = 'FSharp', 'DotnetTools', 'Containers', 'TestHost*', 'Sdks/Microsoft.NET.Sdk.Razor', 'Sdks/*WebAssembly*',
    'Sdks/*StaticWebAssets*', 'SdkResolvers/*Workload*'

$Output = Get-FullPath $Output
$Dotnet = Get-FullPath $Dotnet
$restored = [IO.File]::ReadAllText((Get-FullPath $Assets)) | ConvertFrom-Json -AsHashtable
Clear-OwnFolder $Output '.packed'

$sdk = "$Output/sdk/$Version"
Copy-Folder "$Dotnet/sdk/$Version" $sdk { param($path, $name) (Test-Pattern $name $skippedNames) -or (Test-Pattern $path $skippedPaths) }
Copy-Into (Get-FullPath $Compiler) "$sdk/Roslyn"
foreach ($addition in ('InProcess.props', 'Imports/Microsoft.Common.props'), ('InProcess.targets', 'Microsoft.Common.targets')) {
    $folder = "$sdk/Current/$($addition[1])/ImportBefore"
    [void][IO.Directory]::CreateDirectory($folder)
    Copy-Into "$PSScriptRoot/$($addition[0])" $folder
}
$references = 'packs/Microsoft.NETCore.App.Ref'
$newest = [IO.DirectoryInfo]::new("$Dotnet/$references").GetDirectories().Name | Sort-Object { [version]$_.Split('-')[0] } | Select-Object -Last 1
Copy-Folder "$Dotnet/$references/$newest" "$Output/$references/$newest" { param($path) $path -clike 'ref/*.xml' }
# The compiler tasks look for the program beside the SDK. The launcher puts its own there, or answers in its place.
[IO.File]::Create("$Output/dotnet").Dispose()

# The templates of console programs, libraries and tests; those for the web and for Windows need what is not packed.
$common = [IO.Directory]::GetFiles("$Dotnet/templates", "microsoft.dotnet.common.itemtemplates.$Version.nupkg", [IO.SearchOption]::AllDirectories)
if ($common.Length -eq 0) { throw "$Dotnet has no templates of the SDK $Version" }
$templates = [IO.Path]::GetDirectoryName($common[0])
$folder = "$Output/templates/$([IO.Path]::GetFileName($templates))"
[void][IO.Directory]::CreateDirectory($folder)
foreach ($file in [IO.Directory]::GetFiles($templates, 'microsoft.dotnet.common.*.nupkg')) { Copy-Into $file $folder }

$packages = @("openavalon.sdk/$($OpenAvalonSdk.ToLowerInvariant())")
$packages += $restored['libraries'].Values.Where({ $_['type'] -ceq 'package' }).ForEach({ $_['path'] })
# Reference packs that the SDK downloads: "[11.0.1, 11.0.1]" is their version.
foreach ($framework in $restored['project']['frameworks'].Values) {
    foreach ($pack in $framework['downloadDependencies']) {
        $packages += "$($pack['name'].ToLowerInvariant())/$($pack['version'].Trim('[', ']').Split(',')[0])"
    }
}
$folders = @($restored['packageFolders'].Keys)
foreach ($package in $packages) {
    $source = $folders.ForEach({ [IO.Path]::Combine($_, $package) }).Where({ [IO.Directory]::Exists($_) }, 'First')
    if (-not $source) { throw "The package $package is not in $($folders -join ', ')" }
    # Nothing that was built runs on the tablet, so the native libraries can stay behind.
    Copy-Folder $source[0] "$Output/packages/$package" { param($path, $name) $name -cin 'native' -or $name -clike '*.nupkg' -or $name -clike '*.snupkg' }
}
"$($packages.Count) packages, $(& "$PSScriptRoot/../il-only.ps1" $Output) assemblies made IL only in $Output"
