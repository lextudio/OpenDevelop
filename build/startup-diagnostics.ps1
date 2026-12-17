# What a packaged app that never showed its main window is doing. Dot-sourced by dist.ps1 (Test-PackagedAppStartup).
#
# The app's log cannot say it: the log file opens only when the core starts, after the fonts, the WPF application and the
# splash, and a start that stops before that leaves no log at all (v6.0.0-rc5, Windows, first release run). The managed stack
# of every thread names the place, whatever that is: a deadlock, a wait, a modal dialog.

function Get-StartupProcessTree {
    # The process itself and its .NET descendants: the launcher only waits for the "dotnet exec OpenDevelop.dll" it started.
    param([Parameter(Mandatory)][int]$ProcessId)
    $all = @(Get-Process -ErrorAction SilentlyContinue | ForEach-Object {
        $parent = try { $_.Parent } catch { $null }
        [pscustomobject]@{ Process = $_; Id = $_.Id; ParentId = if ($parent) { $parent.Id } else { -1 } }
    })
    $tree = [System.Collections.Generic.List[object]]::new()
    $level = @($all | Where-Object Id -EQ $ProcessId)
    while ($level.Count -gt 0) {
        foreach ($entry in $level) { $tree.Add($entry) }
        $ids = @($level.Id)
        $known = @($tree.Id)
        $level = @($all | Where-Object { $_.ParentId -in $ids -and $_.Id -notin $known -and $_.Process.ProcessName -match '^(dotnet|OpenDevelop)' })
    }
    return @($tree | ForEach-Object Process)
}

function Write-StartupHangDiagnostics {
    <#
      Prints the state and the managed thread stacks of the process and its children. Best effort: it never throws, and it
      never changes the outcome of the check that calls it. It writes no memory dump, because a dump holds the environment
      of the process, secrets included.
    #>
    param(
        [Parameter(Mandatory)][int]$ProcessId,
        [int]$MaximumLines = 600
    )
    $previousRollForward = $env:DOTNET_ROLL_FORWARD
    try {
        # The tool may target an older .NET than the one installed.
        $env:DOTNET_ROLL_FORWARD = 'Major'
        $tool = (Get-Command dotnet-stack -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1)?.Source
        if (-not $tool) {
            # A global tool just installed is on PATH only for later shells.
            $installed = Join-Path $HOME ('.dotnet/tools/dotnet-stack' + ($IsWindows ? '.exe' : ''))
            if (Test-Path -LiteralPath $installed) { $tool = $installed }
        }
        foreach ($process in Get-StartupProcessTree -ProcessId $ProcessId) {
            # CPU time that still grows means a slow or spinning start; none means that it waits for something.
            $before = $process.TotalProcessorTime.TotalSeconds
            Start-Sleep -Seconds 3
            $process.Refresh()
            if ($process.HasExited) { Write-Host "startup diagnostics: process $($process.Id) has exited meanwhile"; continue }
            $after = $process.TotalProcessorTime.TotalSeconds
            $state = '{0} threads, {1:F1} s of CPU time, {2:F1} s of it in the last 3 s' -f $process.Threads.Count, $after, ($after - $before)
            if ($IsWindows) { $state += ", window '$($process.MainWindowTitle)', responding: $($process.Responding)" }
            Write-Host "startup diagnostics: process $($process.Id) ($($process.ProcessName)): $state"

            if (-not $tool) {
                Write-Host 'startup diagnostics: no thread stacks, dotnet-stack is not installed (dotnet tool install --global dotnet-stack)'
                continue
            }
            $base = Join-Path ([System.IO.Path]::GetTempPath()) "opendevelop-startup-stacks-$([guid]::NewGuid().ToString('N'))"
            $report = Start-Process -FilePath $tool -ArgumentList 'report', '--process-id', $process.Id `
                -RedirectStandardOutput "$base.out" -RedirectStandardError "$base.err" -PassThru
            if (-not $report.WaitForExit(60000)) {
                $report.Kill($true)
                Write-Host "startup diagnostics: dotnet-stack did not finish within 60 seconds for process $($process.Id)"
            }
            Write-Host "startup diagnostics: thread stacks of process $($process.Id), innermost frame first:"
            foreach ($file in "$base.out", "$base.err") {
                if (Test-Path -LiteralPath $file) { Get-Content -LiteralPath $file -TotalCount $MaximumLines | Write-Host }
                Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue
            }
        }
    }
    catch {
        Write-Host "startup diagnostics failed: $($_.Exception.Message)"
    }
    finally {
        $env:DOTNET_ROLL_FORWARD = $previousRollForward
    }
}
