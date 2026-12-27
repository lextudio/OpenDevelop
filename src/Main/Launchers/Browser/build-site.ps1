# Builds the whole site into Page/out/wwwroot, after the desktop build (./build.ps1). DOTNET is the program, if it is not `dotnet`.
#
#   build-site.ps1 [-Aot] [-Configuration Release] [-IdeSource <another checkout whose desktop build is used>]
#
# -Aot compiles the page and the C# worker ahead of time: slow to build (many minutes, several GB of memory), fast to use.
# -Configuration names the desktop build whose files are taken, Debug if it is not given. Only a Debug build has the actions that Tests needs.
param([switch]$Aot, [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug', [string]$IdeSource)

. "$PSScriptRoot/../Shared/files.ps1"

$site = "$PSScriptRoot/Page/out/wwwroot"
$ide = @("-p:IdeConfiguration=$Configuration")
$compiled = $Aot ? @('-p:RunAOTCompilation=true') : @()
$from = $IdeSource ? @{ IdeSource = Get-FullPath $IdeSource } : @{}
if ($IdeSource) {
    # What the C# worker and Services are compiled against has to be the build that the page gets.
    $built = "$(Get-FullPath $IdeSource)/src/Main/SharpDevelop/bin/$Configuration/net11.0-windows"
    $ide += "-p:RoslynHostFolder=$built/RoslynHost/", "-p:IdeFolder=$built/"
}

function Invoke-Dotnet([string]$command, [string]$project, [string[]]$options) {
    $arguments = @($command, $project, '-c', 'Release', '-v:q', '--nologo', '-clp:NoSummary;ErrorsOnly') + $options
    "> dotnet $arguments"
    & ($env:DOTNET ? $env:DOTNET : 'dotnet') @arguments
    if ($LASTEXITCODE -ne 0) { throw "Failed: dotnet $arguments" }
}

Push-Location $PSScriptRoot
try {
    foreach ($name in 'Console', 'FileVersion', 'Process', 'Watcher') { Invoke-Dotnet build "Runtime/$name" }
    # Files of an earlier publish would stay. A page mixed with those of another OpenAvalon, or of the other way to compile, does not start.
    foreach ($folder in 'Page/obj', 'Page/out', 'CSharp/obj', 'CSharp/out', 'Build/obj', 'Build/out', 'WindowsForms/obj', 'WindowsForms/bin') {
        if ([IO.Directory]::Exists("$PSScriptRoot/$folder")) { [IO.Directory]::Delete("$PSScriptRoot/$folder", $true) }
    }
    Invoke-Dotnet publish Page/Page.csproj (@('-f', 'net11.0-browser', '-o', 'Page/out') + $compiled)
    Invoke-Dotnet publish CSharp/CSharpWorker.csproj (@('-o', 'CSharp/out') + $ide + $compiled)
    Invoke-Dotnet publish Build/BuildWorker.csproj '-o', 'Build/out'
    foreach ($name in 'CSharp', 'Build') { Copy-Folder "$PSScriptRoot/$name/out/wwwroot" "$site/$($name.ToLowerInvariant())" }
    Invoke-Dotnet build TabDebugger/TabDebugger.csproj
    [void][IO.Directory]::CreateDirectory("$site/debugger")
    foreach ($name in 'Mono.Cecil', 'Mono.Cecil.Rocks', 'OpenDevelop.Launchers.Browser.TabDebugger') {
        [IO.File]::Copy("$PSScriptRoot/TabDebugger/bin/Release/net11.0/$name.dll", "$site/debugger/$name.dll", $true)
    }
    # Windows Forms, for the tabs of its programs: what the page does not have itself.
    Invoke-Dotnet build WindowsForms/WindowsForms.csproj
    [void][IO.Directory]::CreateDirectory("$site/forms")
    $inPage = [IO.Directory]::GetFiles("$site/_framework", '*.wasm').ForEach({ [IO.Path]::GetFileName($_) -creplace '(\.[a-z0-9]{10})?\.wasm$', '.dll' })
    $forms = [IO.Directory]::GetFiles("$PSScriptRoot/WindowsForms/bin/Release/net11.0-windows", '*.dll').ForEach({ [IO.Path]::GetFileName($_) }).Where({ $_ -cnotin $inPage })
    foreach ($name in $forms) { [IO.File]::Copy("$PSScriptRoot/WindowsForms/bin/Release/net11.0-windows/$name", "$site/forms/$name", $true) }
    [IO.File]::WriteAllText("$site/forms/files.json", (ConvertTo-Json @($forms)))
    Invoke-Dotnet build Services/Services.csproj $ide
    Invoke-Dotnet build DesignHost/DesignHost.csproj
    Invoke-Dotnet build FormsHost/FormsHost.csproj
    Invoke-Dotnet build Patcher/Patcher.csproj
    '> pack-ide.ps1'
    ./pack-ide.ps1 "$site/ide.tar" -Configuration $Configuration @from
    '> pack-sdk.ps1'
    ./pack-sdk.ps1 "$site/sdk.tar"
    '> pack-licenses.ps1'
    ./pack-licenses.ps1 $site @from
}
finally { Pop-Location }
