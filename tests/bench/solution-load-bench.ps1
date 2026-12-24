#!/usr/bin/env pwsh
<#
.SYNOPSIS
Solution-load benchmark for OpenDevelop.

.DESCRIPTION
Each run starts a fresh OpenDevelop (isolated -configdir, DevFlow on), opens a solution through
DevFlow `od.open-solution`, and records:

  open_call_ms      wall time until the solution is open (current solution set and published)
  ui_*              (open window only) a probe thread calls a trivial UI-thread action (`od.solution.status`) every
                    50 ms; its latency is the UI thread's responsiveness while loading.
                    ui_max_stall_ms = longest single wait, ui_blocked_ms = summed time the UI
                    thread was unresponsive for more than 100 ms. DevFlow gives up on a
                    UI-thread call after ~10 s, so a fully frozen UI shows as ~10 s samples.
  milestones        PerfTimeline marks of the solution-open scope (ms since the open began),
                    e.g. projects-evaluated, solution-opened-handlers-done, roslyn-*.
  ready_ms          first appearance of the readiness milestone (-ReadyMark, default:
                    the Roslyn bulk push finishing), polled until -Timeout.
  rss / heap        working set and managed heap after the load (from od.perf.timeline).

.PARAMETER Cold
Delete the solution's .od/ caches (Roslyn snapshots, reference cache) before each run.

.PARAMETER PostOpenSeconds
Keep probing the UI thread this long after the open (post-open work).

.PARAMETER OpenMode
begin: od.open-solution-begin and polling (measures the UI thread); blocking: od.open-solution.

.EXAMPLE
tests/bench/solution-load-bench.ps1 ~/src/aspire/Aspire.slnx -Runs 3 -Cold -Out result.json
#>
param(
    [Parameter(Mandatory)][string]$Solution,
    [int]$Runs = 3,
    [switch]$Cold,
    [double]$Timeout = 900,
    [string]$ReadyMark = 'projects-pushed',
    [double]$Settle = 5,
    [double]$PostOpenSeconds = 60,
    [string]$Out,
    [string]$LogFolder,
    [string]$Label = '',
    [ValidateSet('begin', 'blocking')][string]$OpenMode = 'begin'
)
. "$PSScriptRoot/bench-common.ps1"
$stallThreshold = 100
$Solution = (Resolve-Path $Solution).ProviderPath
if (-not $LogFolder) { $LogFolder = New-TemporaryFolder 'od-bench-logs-' }

function Write-Progress-Line([string]$Text) { [Console]::Error.WriteLine($Text) }

# A thread of its own, so that its calls run while this one waits for the open. Samples are "start;latency" in ms.
function Start-UiProbe {
    $probe = @{ Samples = [Collections.Concurrent.ConcurrentQueue[double[]]]::new(); Clock = [Diagnostics.Stopwatch]::StartNew(); Stop = $false }
    $probe.Job = Start-ThreadJob -ArgumentList $probe, "$PSScriptRoot/bench-common.ps1" {
        param($probe, $common)
        . $common
        while (-not $probe.Stop) {
            $start = $probe.Clock.Elapsed.TotalMilliseconds
            try { Invoke-Action 'od.solution.status' | Out-Null } catch { }
            $probe.Samples.Enqueue([double[]]($start, ($probe.Clock.Elapsed.TotalMilliseconds - $start)))
            Start-Sleep -Milliseconds 50
        }
    }
    $probe
}

function Add-ProbeSummary($Result, $Probe, [string]$Prefix, [double]$From, [double]$To) {
    $latencies = @($Probe.Samples.ToArray() | Where-Object { $_[0] -gt $From -and $_[0] -le $To } | ForEach-Object { $_[1] } | Sort-Object)
    if ($latencies.Count -eq 0) { return }
    $Result["${Prefix}_samples"] = $latencies.Count
    $Result["${Prefix}_max_stall_ms"] = [long][Math]::Round($latencies[-1])
    $Result["${Prefix}_p95_ms"] = [long][Math]::Round($latencies[[Math]::Floor(0.95 * ($latencies.Count - 1))])
    $Result["${Prefix}_blocked_ms"] = [long][Math]::Round(($latencies | Where-Object { $_ -gt $stallThreshold } | Measure-Object -Sum).Sum)
}

function Get-Mark($Marks, [string]$Name) { ($Marks | Where-Object name -EQ $Name | Select-Object -First 1).ms }

function Get-OpenMarks($Timeline) { @($Timeline.scopes.'solution-open' | Where-Object { $_ }) }

function Measure-Run([int]$Index) {
    if ($Cold) {
        foreach ($cache in 'roslyn-solution-snapshots', 'roslyn-reference-cache') {
            Remove-Item (Join-Path (Split-Path $Solution) '.od' $cache) -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
    $configuration = New-TemporaryFolder 'od-bench-'
    $app = Start-App $configuration (Join-Path $LogFolder "run$Index.log")
    $probe = $null
    try {
        $startup = Wait-Ready $app
        Start-Sleep -Seconds $Settle # let startup work drain so it does not pollute the open
        $probe = Start-UiProbe
        # In-process input-latency probe (od.ui-latency.*): what a key press would wait for.
        # The DevFlow probe above also includes DevFlow's own dispatcher queuing.
        Invoke-Action 'od.ui-latency.start' -Timeout 30 | Out-Null
        Start-Sleep -Milliseconds 500
        $opened = $probe.Clock.Elapsed.TotalMilliseconds
        $clock = [Diagnostics.Stopwatch]::StartNew()
        # blocking: one DevFlow call for the whole load. DevFlow runs one UI action at a time, so the probe
        # queues behind it: this measures the action, not the UI thread.
        # begin: start the load, then wait until it is the current solution. DevFlow is free in between,
        # so the probe's latency is the UI thread's.
        $answer = Invoke-Action ($OpenMode -eq 'blocking' ? 'od.open-solution' : 'od.open-solution-begin') $Solution
        if (-not $answer.success) { throw "open failed: $(ConvertTo-Json $answer -Compress)" }
        if ($OpenMode -eq 'begin') {
            while ($true) {
                if ($clock.Elapsed.TotalSeconds -gt $Timeout) { throw 'The solution did not open' }
                try { if ((Invoke-Action 'od.solution.status' -Timeout 60).path -eq $Solution) { break } } catch { }
                Start-Sleep -Milliseconds 100
            }
        }
        $openTime = $clock.Elapsed.TotalMilliseconds
        $inputOpen = Invoke-Action 'od.ui-latency.read' $true -Timeout 30
        # Poll the timeline for the readiness milestone.
        $timeline = $null
        $ready = $null
        while ($clock.Elapsed.TotalSeconds -lt $Timeout) {
            # The UI thread can stay busy after the open returns (Roslyn snapshot phase);
            # a timed-out poll is not a failed run - try again until the deadline.
            try { $timeline = Invoke-Action 'od.perf.timeline' -Timeout ([Math]::Clamp($Timeout - $clock.Elapsed.TotalSeconds, 1, 60)) }
            catch { continue }
            $hit = Get-OpenMarks $timeline | Where-Object { $_.name.Contains($ReadyMark) } | Select-Object -First 1
            if ($hit) { $ready = $hit.ms; break }
            Start-Sleep -Seconds 1
        }
        # Keep probing after the open: post-open work (Solution Explorer, language service, pads)
        # runs on the UI thread too.
        while ($clock.Elapsed.TotalMilliseconds -lt $openTime + 1000 * $PostOpenSeconds) { Start-Sleep -Milliseconds 500 }
        $inputPost = Invoke-Action 'od.ui-latency.read' $true -Timeout 30
        Invoke-Action 'od.ui-latency.stop' -Timeout 30 | Out-Null
        $probe.Stop = $true
        Wait-Job $probe.Job -Timeout 10 | Out-Null

        $result = [ordered]@{
            run = $Index
            startup_s = [Math]::Round($startup, 1)
            open_call_ms = [long][Math]::Round($openTime)
            ready_ms = $ready
            rss_mb = $timeline.workingSetMB
            heap_mb = $timeline.managedHeapMB
            milestones = @(Get-OpenMarks $timeline | Select-Object name, ms, detail)
        }
        # UI responsiveness only during the open call itself, for a like-for-like number
        Add-ProbeSummary $result $probe 'ui' -1 ($opened + $openTime)
        Add-ProbeSummary $result $probe 'post' ($opened + $openTime) ([double]::MaxValue)
        foreach ($key in 'count', 'maxMs', 'p95Ms', 'p99Ms', 'stalledMs') {
            $result["input_open_$key"] = $inputOpen.$key
            $result["input_post_$key"] = $inputPost.$key
        }
        $result
    }
    finally {
        if ($probe) { $probe.Stop = $true }
        Stop-App $app
        if ($probe) { Remove-Job $probe.Job -Force -ErrorAction SilentlyContinue }
        Remove-Item $configuration -Recurse -Force -ErrorAction SilentlyContinue
    }
}

$results = @(for ($i = 1; $i -le $Runs; $i++) {
    Write-Progress-Line "run $i/$Runs ..."
    $r = Measure-Run $i
    Write-Progress-Line ("  open call $($r.open_call_ms) ms | projects-evaluated $(Get-Mark $r.milestones 'projects-evaluated') ms" +
        " | handlers-done $(Get-Mark $r.milestones 'solution-opened-handlers-done') ms | ready $($r.ready_ms) ms" +
        " | UI during open: p95 $($r.ui_p95_ms) ms, max $($r.ui_max_stall_ms) ms" +
        " | after open: p95 $($r.post_p95_ms) ms, max $($r.post_max_stall_ms) ms, blocked $($r.post_blocked_ms) ms | RSS $($r.rss_mb) MB")
    Write-Progress-Line ("  input latency (in-process, Input priority): during open p95 $($r.input_open_p95Ms) / max $($r.input_open_maxMs) ms," +
        " stalled $($r.input_open_stalledMs) ms | after open p95 $($r.input_post_p95Ms) / max $($r.input_post_maxMs) ms, stalled $($r.input_post_stalledMs) ms")
    $r
})

function Get-Median([scriptblock]$Value) {
    $values = @($results | ForEach-Object $Value | Where-Object { $null -ne $_ } | Sort-Object)
    if ($values.Count -eq 0) { return $null }
    [long][Math]::Round(($values[[Math]::Floor(($values.Count - 1) / 2)] + $values[[Math]::Floor($values.Count / 2)]) / 2)
}

$summary = [ordered]@{
    label = $Label
    solution = $Solution
    cold = [bool]$Cold
    runs = $results.Count
    median_open_call_ms = Get-Median { $_.open_call_ms }
    median_projects_evaluated_ms = Get-Median { Get-Mark $_.milestones 'projects-evaluated' }
    median_handlers_done_ms = Get-Median { Get-Mark $_.milestones 'solution-opened-handlers-done' }
    median_ready_ms = Get-Median { $_.ready_ms }
    median_ui_max_stall_ms = Get-Median { $_.ui_max_stall_ms }
    median_ui_blocked_ms = Get-Median { $_.ui_blocked_ms }
    median_post_max_stall_ms = Get-Median { $_.post_max_stall_ms }
    median_post_blocked_ms = Get-Median { $_.post_blocked_ms }
    median_input_open_max_ms = Get-Median { $_.input_open_maxMs }
    median_input_open_stalled_ms = Get-Median { $_.input_open_stalledMs }
    median_input_post_max_ms = Get-Median { $_.input_post_maxMs }
    median_input_post_stalled_ms = Get-Median { $_.input_post_stalledMs }
    median_rss_mb = Get-Median { $_.rss_mb }
    logs = $LogFolder
}
ConvertTo-Json $summary
if ($Out) {
    $summary.results = $results
    ConvertTo-Json $summary -Depth 100 | Set-Content $Out
}
