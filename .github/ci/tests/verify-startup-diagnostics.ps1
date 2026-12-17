#!/usr/bin/env pwsh
# The start-up smoke check of dist.ps1 against stand-ins for the packaged app: one that renders, one that hangs before it
# logs anything, and one behind a launcher. PowerShell is a .NET program, so dotnet-stack reads it as it reads the IDE.
# The functions come from dist.ps1 itself, not from a copy. Without dotnet-stack the stacks are not checked, only the message
# that says how to get them.
$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$work = Join-Path ([System.IO.Path]::GetTempPath()) ('od-startup-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
$pwsh = (Get-Process -Id $PID).Path

function Assert([bool]$condition, [string]$message, [string]$output) {
    if (-not $condition) { Write-Host $output; throw $message }
}

try {
    $errors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $repoRoot 'dist.ps1'), [ref]$null, [ref]$errors)
    if ($errors) { throw "dist.ps1 does not parse: $($errors[0])" }
    $function = $ast.Find({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Test-PackagedAppStartup' }, $true)
    if (-not $function) { throw 'dist.ps1 has no Test-PackagedAppStartup' }

    # The check ends its process with "exit 1", so each case runs in one of its own.
    $runner = Join-Path $work 'run.ps1'
    @(
        'param([string]$App, [int]$Timeout)'
        '$ErrorActionPreference = "Stop"'
        ". '$(Join-Path $repoRoot 'build/startup-diagnostics.ps1')'"
        $function.Extent.Text
        "Test-PackagedAppStartup -FilePath '$pwsh' -ArgumentList '-NoProfile', '-File', `$App -TimeoutSeconds `$Timeout"
    ) | Set-Content -LiteralPath $runner

    function Invoke-Case([string]$name, [string]$script, [int]$timeout) {
        $app = Join-Path $work "$name.ps1"
        Set-Content -LiteralPath $app -Value $script
        $output = (& $pwsh -NoProfile -File $runner -App $app -Timeout $timeout *>&1 | Out-String)
        return [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = $output }
    }

    $ready = Invoke-Case 'ready' "'startup/main-window-rendered'; Start-Sleep 60" 30
    Assert ($ready.ExitCode -eq 0 -and $ready.Output -match 'smoke test passed') 'an app that renders must pass' $ready.Output
    Assert ($ready.Output -notmatch 'startup diagnostics') 'a pass must print no diagnostics' $ready.Output

    $pidFile = Join-Path $work 'hang.pid'
    $hang = Invoke-Case 'hang' "Set-Content -LiteralPath '$pidFile' `$PID; [Threading.Thread]::Sleep(120000)" 6
    Assert ($hang.ExitCode -eq 1) 'an app that hangs must fail' $hang.Output
    Assert ($hang.Output -match 'did not render its main window within 6 seconds') 'the failure must name the timeout' $hang.Output
    Assert ($hang.Output -match 'the app wrote no log') 'the missing log must be reported' $hang.Output
    $hasTool = (Get-Command dotnet-stack -CommandType Application -ErrorAction SilentlyContinue) -or
        (Test-Path (Join-Path $HOME ('.dotnet/tools/dotnet-stack' + ($IsWindows ? '.exe' : ''))))
    if ($hasTool) { Assert ($hang.Output -match 'Thread\.Sleep') 'the stacks must name the call that hangs' $hang.Output }
    else { Assert ($hang.Output -match 'dotnet-stack is not installed') 'the missing tool must be named' $hang.Output }
    Assert (-not (Get-Process -Id ([int](Get-Content $pidFile)) -ErrorAction SilentlyContinue)) 'the hung app must be stopped' $hang.Output

    # A launcher only waits: the process that matters is the dotnet it started.
    $dotnet = (Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1)?.Source
    if ($dotnet) {
        $child = Join-Path $work 'child.fsx'
        Set-Content -LiteralPath $child -Value 'System.Threading.Thread.Sleep 120000'
        $launcher = Invoke-Case 'launcher' "Set-Location '$work'; & '$dotnet' fsi '$child'" 8
        Assert ($launcher.ExitCode -eq 1) 'a launcher whose app never renders must fail' $launcher.Output
        Assert ($launcher.Output -match 'startup diagnostics: process \d+ \(dotnet\)') 'the app behind a launcher must be reported' $launcher.Output
    }
    else { Write-Host 'Start-up diagnostics: the launcher case needs dotnet and was skipped' }
    Write-Host "Start-up diagnostics: passed (stacks $($hasTool ? 'checked' : 'not checked, dotnet-stack is missing'))"
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

# The cases above end with a child that exits 1, and GitHub's pwsh shell ends a step with the last exit code.
exit 0
