# Shared by solution-load-bench.ps1 and profile-open.ps1: start OpenDevelop with DevFlow, call its actions, stop it.
$ErrorActionPreference = 'Stop'
$Repository = [IO.Path]::GetFullPath("$PSScriptRoot/../..")
$AppProject = Join-Path $Repository 'src/Main/SharpDevelop/SharpDevelop.csproj'
$ActionsAddress = "http://localhost:$($env:DEVFLOW_AGENT_PORT ?? 9299)/api/v1/invoke/actions/"
$Http = [Net.Http.HttpClient]::new()
$Http.Timeout = [Threading.Timeout]::InfiniteTimeSpan

# Calls a DevFlow action and returns its result. DevFlow wraps the action's JSON text: {"success":..,"returnValue":"<json>"}.
function Invoke-Action([string]$Name, [object[]]$Arguments = @(), [double]$Timeout = 3600) {
    $content = [Net.Http.StringContent]::new((ConvertTo-Json @{ args = $Arguments } -Compress), [Text.Encoding]::UTF8, 'application/json')
    $cancel = [Threading.CancellationTokenSource]::new([TimeSpan]::FromSeconds($Timeout))
    try {
        $response = $Http.PostAsync($ActionsAddress + $Name, $content, $cancel.Token).GetAwaiter().GetResult()
        $text = $response.EnsureSuccessStatusCode().Content.ReadAsStringAsync().GetAwaiter().GetResult()
    }
    finally { $cancel.Dispose() }
    $body = ConvertFrom-Json $text -Depth 100
    $result = $body.PSObject.Properties['returnValue'] ? $body.returnValue : $body.PSObject.Properties['result'] ? $body.result : $body
    if ($result -is [string]) { try { $result = ConvertFrom-Json $result -Depth 100 } catch { } }
    $result
}

function Get-DotnetRoot {
    if ($env:DOTNET_ROOT) { return $env:DOTNET_ROOT }
    $dotnet = Get-Item (Get-Command dotnet).Source
    Split-Path ($dotnet.ResolveLinkTarget($true)?.FullName ?? $dotnet.FullName)
}

function Start-App([string]$ConfigurationFolder, [string]$Log) {
    $root = Get-DotnetRoot
    $dotnet = Join-Path $root ($IsWindows ? 'dotnet.exe' : 'dotnet')
    $environment = @{
        DOTNET_ROOT = $root; DOTNET_HOST_PATH = $dotnet; PATH = $root + [IO.Path]::PathSeparator + $env:PATH
        OD_TEST_MODE = '1'; LANG = 'en_US.UTF-8'; LC_ALL = 'en_US.UTF-8'; DOTNET_CLI_TELEMETRY_OPTOUT = '1'
        OD_TEST_ILSPY_SETTINGS_FILE = Join-Path $ConfigurationFolder 'ILSpy.xml'
        OD_TEST_PROFILER_STORE = Join-Path $ConfigurationFolder 'profiling'
    }
    $arguments = 'run', '--project', "`"$AppProject`"", '-f', 'net11.0-windows', '--no-build', '--', "`"-configdir:$ConfigurationFolder`""
    Start-Process $dotnet $arguments -WorkingDirectory (Split-Path $AppProject) -Environment $environment -PassThru `
        -RedirectStandardOutput $Log -RedirectStandardError "$Log.err"
}

# Returns the seconds until the DevFlow agent answers.
function Wait-Ready([Diagnostics.Process]$App, [double]$Timeout = 300) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($clock.Elapsed.TotalSeconds -lt $Timeout) {
        if ($App.HasExited) { throw "OpenDevelop exited early (code $($App.ExitCode))" }
        try { Invoke-Action 'od.solution.status' -Timeout 5 | Out-Null; return $clock.Elapsed.TotalSeconds }
        catch { Start-Sleep -Milliseconds 500 }
    }
    throw 'The DevFlow agent did not come up'
}

function Stop-App([Diagnostics.Process]$App) {
    # The application is a child of 'dotnet run'.
    try { $App.Kill($true); $App.WaitForExit(15000) | Out-Null } catch { }
}

function New-TemporaryFolder([string]$Prefix) {
    [IO.Directory]::CreateTempSubdirectory($Prefix).FullName
}
