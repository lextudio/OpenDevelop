# Makes sdk.tar for the page: the managed part of the .NET SDK, with compilers that need no process, changed by the Patcher. Beside it comes
# sdk-outline.tar, which stands for it until a project opens.
#
#   pack-sdk.ps1 <sdk.tar>
#
# It packs the SDK that `dotnet --version` names in the repository's folder. DOTNET is the program, if it is not `dotnet`. Needs the Patcher,
# built for Release.
param([Parameter(Mandatory)][string]$Output)

. "$PSScriptRoot/archive.ps1"

# What a build in one process never uses: files by name, and paths below the SDK's folder.
$skippedNames = 'net4*', '*.resources.dll', '*.pdb', '*.dylib', '*.so', '*.exe'
$skippedPaths = 'DotnetTools', 'Containers', 'TestHost*', 'runtimes', 'Sdks/Microsoft.NET.Sdk.Razor', 'Sdks/*WebAssembly*',
    'Sdks/*StaticWebAssets*', 'SdkResolvers/*Workload*'

<# Builds a task for the SDK, against the same SDK, and gives its assembly. #>
function Build-Task([string]$project) {
    Push-Location $repository
    try {
        & $dotnet build $project -c Release -v:q -nologo '-clp:NoSummary' | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "$project was not built." }
    }
    finally { Pop-Location }
    return "$project/bin/Release/net11.0/$([IO.Path]::GetFileName($project)).dll"
}

$Output = Get-FullPath $Output
$patcher = "$PSScriptRoot/Patcher/bin/Release/net11.0/Patcher.dll"
if (-not [IO.File]::Exists($patcher)) { throw "$patcher is missing: dotnet build Patcher/Patcher.csproj -c Release" }
$source = Get-InstalledSdk
$version = [IO.Path]::GetFileName($source)
$installed = Get-FullPath "$source/../.."
$packed = "$repository/artifacts/browser/sdk"
Clear-OwnFolder $packed

$sdk = "$packed/sdk/$version"
Copy-Folder $source $sdk { param($path, $name) (Test-Pattern $name $skippedNames) -or (Test-Pattern $path $skippedPaths) }
Copy-Into (Build-Task (Get-FullPath "$PSScriptRoot/../Shared/InProcessCsc")) "$sdk/Roslyn"
Copy-Into (Build-Task "$PSScriptRoot/Sdk/InProcessFsc") "$sdk/FSharp"
$imports = "$sdk/Current/Imports/Microsoft.Common.props/ImportBefore"
[void][IO.Directory]::CreateDirectory($imports)
Copy-Into "$PSScriptRoot/Sdk/Browser.props" $imports

if ([IO.File]::ReadAllText("$sdk/Microsoft.NETCoreSdk.BundledVersions.props") -cnotmatch '<BundledNETCoreAppPackageVersion>(.+?)<') { throw 'The SDK does not name its runtime' }
$runtime = $Matches[1]
$references = "packs/Microsoft.NETCore.App.Ref/$runtime"
Copy-Folder "$installed/$references" "$packed/$references" { param($path, $name) $name -clike '*.xml' -and $name -cne 'FrameworkList.xml' }
# The IDE takes a folder for an SDK's when it has these. They are never run.
$framework = "shared/Microsoft.NETCore.App/$runtime"
[void][IO.Directory]::CreateDirectory("$packed/$framework")
[IO.File]::Create("$packed/$framework/.version").Dispose()
[IO.File]::WriteAllText("$packed/dotnet", "#!/bin/sh`n")
# The templates of console programs and libraries. Those for the web and for Windows make projects that a page cannot build or run.
Copy-Folder "$installed/templates/$runtime" "$packed/templates/$runtime" { param($path, $name) $name -notlike 'microsoft.dotnet.common.*' }
if ([IO.Directory]::GetFileSystemEntries("$packed/templates/$runtime").Length -lt 2) { throw 'The SDK has not both packages microsoft.dotnet.common.*templates' }
# Nor does it run tests, see README.md.
foreach ($package in [IO.Directory]::GetFiles("$packed/templates/$runtime")) {
    $archive = [IO.Compression.ZipFile]::Open($package, 'Update')
    try {
        $tests = @($archive.Entries.Where({ Test-Pattern $_.FullName 'content/MSTest-*', 'content/NUnit-*', 'content/XUnit-*', 'content/Playwright-*' }))
        if ($tests.Count -eq 0) { throw "$package has no templates of tests: were they renamed?" }
        foreach ($entry in $tests) { $entry.Delete() }
    }
    finally { $archive.Dispose() }
}

# Before the Patcher, which would keep the desktop's precompiled code of what it changes.
"$(& "$PSScriptRoot/../Shared/il-only.ps1" $packed) assemblies made IL only"
& $dotnet $patcher methods $sdk "$PSScriptRoot/Patcher/sdk-changes.txt" "$PSScriptRoot/Patcher/shared-changes.txt"
if ($LASTEXITCODE -ne 0) { throw "The SDK's assemblies were not changed." }

# The names that the IDE asks for when it starts, as empty files, and the templates, which File > New reads before a project needs the SDK.
$outline = "$repository/artifacts/browser/sdk-outline"
Clear-OwnFolder $outline
foreach ($name in 'dotnet', "$framework/.version", "sdk/$version/Microsoft.Build.NuGetSdkResolver.dll") {
    if (-not [IO.File]::Exists("$packed/$name")) { throw "The SDK has no $name" }
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName("$outline/$name"))
    [IO.File]::Create("$outline/$name").Dispose()
}
Copy-Folder "$packed/templates" "$outline/templates"
[void](New-Archive $outline "$([IO.Path]::GetDirectoryName($Output))/sdk-outline.tar")
New-Archive $packed $Output
