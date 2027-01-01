# Runs the entries of one lane of .github/ci/test-plan.json on one platform, from already compiled binaries.
#
#   pwsh .github/ci/run-test-plan.ps1 -Platform windows-x64 -Lane unit [-ThroughBatch 3]
#
# An entry runs when its batch is <= the through-batch and its status for the platform is 'observe' or 'required'.
# A failing 'required' entry fails the script (exit 1); a failing 'observe' entry is only reported (a ::warning::
# annotation and a row in the job summary). Nothing is restored or built here: the build job compiled everything once and
# the test job unpacked that workspace.
#
# Five rules keep a green lane meaningful:
#   * an 'xunit-exe' entry that exits 0 but reports no test total, or a total of 0, is a failure - a filter that matches
#     nothing, or a test assembly that never ran, is not a pass;
#   * a lane in which every entry failed fails the lane even when every entry is only 'observe' - the job would otherwise
#     be green while it exercised nothing;
#   * an entry whose test assembly was never produced fails, so a missing build step shows up as itself;
#   * an 'xunit-exe' entry that sets "noSkips": true fails on any skipped case (the WinUI Gallery entries: a failed clone or an
#     unbuilt host must not leave a green row that ran only part of the corpus);
#   * an 'xunit-exe' entry that exits 0 with every test skipped is a failure - xUnit counts a skip in the total, so a missing
#     checkout, host or payload would otherwise read as a pass (Get-TestSkipped; .github/ci/tests/verify-test-summary.ps1).
# Every entry's duration and test count land in the job summary so the plan's measuredSeconds can be kept honest.
param(
    [Parameter(Mandatory = $true)][string]$Platform,
    [Parameter(Mandatory = $true)][string]$Lane,
    [int]$ThroughBatch = -1,
    [string]$PlanPath = (Join-Path $PSScriptRoot 'test-plan.json')
)

$ErrorActionPreference = 'Stop'
$plan = Get-Content $PlanPath -Raw | ConvertFrom-Json
if ($ThroughBatch -lt 0) { $ThroughBatch = [int]$plan.throughBatch }
. (Join-Path $PSScriptRoot 'run-statuses.ps1')
$runStatuses = Get-RunStatuses $plan

function Get-Status($entry, [string]$platform) {
    $property = $entry.platforms.PSObject.Properties[$platform]
    if ($null -eq $property) { return 'excluded' }
    return [string]$property.Value
}

function Get-Command-Arguments($entry) {
    switch ($entry.kind) {
        'xunit-exe' {
            $arguments = @($entry.target)
            if ($entry.PSObject.Properties['args']) { $arguments += @($entry.args) }
            return [string[]]$arguments
        }
        'msbuild' { return [string[]]@('msbuild', $entry.target, '-t:Build') }
        default   { throw "Unknown kind '$($entry.kind)' for entry '$($entry.id)'" }
    }
}

# xUnit v3 prints one "Total: N; Errors: ...; Skipped: M; ..." line per assembly (semicolons; the regexes accept any separator); take the last one so a per-class summary cannot win.
function Get-TestTotal($entry, [string[]]$output) {
    if ($entry.kind -ne 'xunit-exe') { return -1 }
    $text = (@($output) | Select-Object -Last 400) -join "`n"
    $matches = [regex]::Matches($text, 'Total:\s*(\d+)')
    if ($matches.Count -eq 0) { return -1 }
    return [int]$matches[$matches.Count - 1].Groups[1].Value
}

# The skipped count of the same last summary line, or -1. xUnit counts a skipped case in 'Total', so an entry whose every case
# skipped (a missing checkout, host or payload) would otherwise read as a pass that exercised nothing.
function Get-TestSkipped($entry, [string[]]$output) {
    if ($entry.kind -ne 'xunit-exe') { return -1 }
    $text = (@($output) | Select-Object -Last 400) -join "`n"
    $found = [regex]::Matches($text, 'Total:\s*\d+[^\r\n]*?Skipped:\s*(\d+)')
    if ($found.Count -eq 0) { return -1 }
    return [int]$found[$found.Count - 1].Groups[1].Value
}

# An entry that sets "noSkips": true must run every case it selects: a skip in it (a Gallery checkout that failed to clone, a
# host that was not built) means part of the corpus was never exercised, which the all-skipped rule alone misses when only some
# cases skip. True when such an entry's summary reports at least one skipped case.
function Test-SkipsForbidden($entry, [int]$skipped) {
    return $entry.PSObject.Properties['noSkips'] -and [bool]$entry.noSkips -and $skipped -gt 0
}

# The names of the failed tests in the TRX file of an entry. An entry that was killed or never started has no readable one.
function Get-FailedTests([string]$trx) {
    if (-not (Test-Path -LiteralPath $trx)) { return }
    try { $document = [xml](Get-Content -LiteralPath $trx -Raw) } catch { return }
    $document.SelectNodes("//*[local-name()='UnitTestResult'][@outcome='Failed']") | ForEach-Object { $_.testName } | Sort-Object -Unique
}

# An entry's budget: its own timeoutMinutes, else the lane's entryTimeoutMinutes, else none (0).
function Get-EntryTimeoutSeconds($entry, $laneDefinition) {
    if ($entry.PSObject.Properties['timeoutMinutes']) { return [int]([double]$entry.timeoutMinutes * 60) }
    if ($laneDefinition -and $laneDefinition.PSObject.Properties['entryTimeoutMinutes']) { return [int]([double]$laneDefinition.entryTimeoutMinutes * 60) }
    return 0
}

# Prints complete lines appended to a log file since the last call; keeps a trailing partial line for the next call.
function Read-NewLines($state, [System.Collections.Generic.List[string]]$lines, [switch]$Final) {
    $state.Text += $state.Reader.ReadToEnd()
    $parts = $state.Text -split "`r?`n"
    $complete = if ($Final) { $parts.Count } else { $parts.Count - 1 }
    for ($i = 0; $i -lt $complete; $i++) {
        if ($Final -and $i -eq $parts.Count - 1 -and $parts[$i] -eq '') { break }
        Write-Host $parts[$i]
        $lines.Add($parts[$i])
    }
    $state.Text = if ($Final) { '' } else { $parts[$parts.Count - 1] }
}

# The shared NuGet package folder must not change while a lane runs. Fixture builds in wpf-hot-reload-journeys have failed
# with MSB3030 for files of openavalon.runtime that the unpacked cache did contain; report the first entry after which any
# file of that package has vanished, and which ones, so the culprit is named in the log.
function Get-PackageFileSet([string]$name) {
    $root = $env:NUGET_PACKAGES
    if (-not $root) { return $null }
    $folder = Join-Path $root $name
    if (-not (Test-Path -LiteralPath $folder)) { return $null }
    $set = [System.Collections.Generic.HashSet[string]]::new()
    foreach ($file in Get-ChildItem -LiteralPath $folder -Recurse -File -ErrorAction SilentlyContinue) { [void]$set.Add($file.FullName.Substring($folder.Length)) }
    return ,$set
}

# A hung entry is often a modal error dialog the IDE raised, which only the screen shows; capture it before the kill.
# Best effort: a failed capture is reported and never changes the entry's outcome.
function Save-Screenshot([string]$path) {
    try {
        if ($IsMacOS) {
            $captureOutput = & screencapture -x $path 2>&1
            if ($LASTEXITCODE -ne 0 -or $captureOutput) { Write-Host "screencapture exit ${LASTEXITCODE}: $captureOutput" }
        }
        elseif ($IsWindows) {
            Add-Type -AssemblyName System.Windows.Forms, System.Drawing
            $bounds = [System.Windows.Forms.SystemInformation]::VirtualScreen
            $bitmap = [System.Drawing.Bitmap]::new($bounds.Width, $bounds.Height)
            $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
            try {
                $graphics.CopyFromScreen($bounds.Left, $bounds.Top, 0, 0, $bitmap.Size)
                $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
            }
            finally { $graphics.Dispose(); $bitmap.Dispose() }
        }
        else { return }
        if (Test-Path $path) { Write-Host "Saved a screenshot of the hung entry: $path ($((Get-Item $path).Length) bytes)" }
        else { Write-Host "::warning::The screenshot was not written: $path" }
    }
    catch { Write-Host "::warning::Could not capture the screen: $($_.Exception.Message)" }
}

# The dotnet processes below the entry's process (that one included; on Linux it is xvfb-run), the nearest first: the test
# process, then the fresh test processes and the builds that it started and may be waiting for.
function Get-DotNetTree([int]$rootId) {
    $found = foreach ($candidate in @(Get-Process -Name dotnet -ErrorAction SilentlyContinue)) {
        $ancestor = $candidate
        for ($depth = 0; $ancestor -and $depth -lt 20; $depth++) {
            if ($ancestor.Id -eq $rootId) { [pscustomobject]@{ Process = $candidate; Depth = $depth }; break }
            $ancestor = try { $ancestor.Parent } catch { $null }
        }
    }
    return @($found | Sort-Object Depth | ForEach-Object { $_.Process })
}

# The managed stacks of the test process, of the dotnet processes it started, and of every IDE still running when an entry's
# budget ends: the log stops at the last thing that worked, and only the stacks say what the process is waiting for. Those of
# the test process are printed too. The workflow installs dotnet-stack; without it this does nothing.
function Save-Stacks([string]$logBase, [int]$rootId) {
    try {
        $tool = Get-Command dotnet-stack -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if (-not $tool) { return }
        $tests = @(Get-DotNetTree $rootId)
        $ides = @(Get-Process -Name OpenDevelop -ErrorAction SilentlyContinue)
        $deadline = [DateTime]::UtcNow.AddMinutes(4)
        foreach ($hung in @($tests | Select-Object -First 1) + $ides + @($tests | Select-Object -Skip 1)) {
            if ([DateTime]::UtcNow -gt $deadline) { Write-Host '::warning::No time left for the stacks of the other processes.'; break }
            $path = "$logBase.timeout-stacks-$($hung.Id).log"
            $report = Start-Process -FilePath $tool.Source -ArgumentList 'report', '--process-id', $hung.Id -RedirectStandardOutput $path -PassThru
            if (-not $report.WaitForExit(60000)) { $report.Kill($true); Write-Host "::warning::dotnet-stack did not finish for process $($hung.Id)." }
            if (Test-Path $path) {
                Write-Host "Saved the stacks of the hung process $($hung.ProcessName) $($hung.Id): $path ($((Get-Item $path).Length) bytes)"
                if ($tests.Count -gt 0 -and $hung.Id -eq $tests[0].Id) { Get-Content -LiteralPath $path -TotalCount 1500 | ForEach-Object { Write-Host $_ } }
            }
        }
    }
    catch { Write-Host "::warning::Could not capture the stacks: $($_.Exception.Message)" }
}

# Runs 'dotnet <arguments>' printing its output as it arrives and, past the budget, kills the whole process tree (the
# fixture's IDE included). '& dotnet' printed nothing until exit, so a hang ended in a lane timeout that cancelled the job
# and lost every result; this way a hung entry costs only its budget and the next entry still runs. .NET copies the two
# streams to files itself (no PowerShell callback runs off the pipeline thread), and this loop tails them.
#
# A Linux runner has no display, and the integration entries start the IDE's window: there each entry runs under its own
# xvfb-run (installed by install-linux-prerequisites.sh). The Xvfb server is a child of that process tree, so the budget
# kill below takes it down with the entry.
function Save-FailureDiagnostics([string]$entryId, [datetime]$since, [string]$directory) {
    # A failed entry usually leaves its explanation in a log the test output does not repeat: the IDE's own log and the
    # out-of-process designer hosts' logs (a host that died at startup shows up in the test only as "designerLoaded":false).
    # Print the tail of every such file written during this entry and keep the whole file with the uploaded TestResults.
    try {
        $target = Join-Path $directory "$entryId-diagnostics"
        New-Item -ItemType Directory -Force -Path $target | Out-Null
        # Where the logs can be: the .NET temp folder (on Windows a different root than the runner's RUNNER_TEMP), the runner's
        # temp folder, and OD_TEST_LOG_DIR, which the CI run uploads as the logs-<job> artifact (the fixture writes the IDE's own
        # log there). Each is read one level deep; a file seen through two of them is listed once.
        $roots = @([System.IO.Path]::GetTempPath(), $env:TEMP, $env:TMPDIR, $env:RUNNER_TEMP, $env:OD_TEST_LOG_DIR) |
            Where-Object { $_ -and (Test-Path -LiteralPath $_) } | ForEach-Object { (Resolve-Path -LiteralPath $_).Path } | Select-Object -Unique
        $temp = $roots -join '; '
        $files = @(foreach ($root in $roots) {
            $inLogDirectory = $env:OD_TEST_LOG_DIR -and ((Resolve-Path -LiteralPath $env:OD_TEST_LOG_DIR -ErrorAction SilentlyContinue).Path -eq $root)
            Get-ChildItem -Path $root -File -ErrorAction SilentlyContinue |
                Where-Object { $_.LastWriteTime -ge $since -and ($inLogDirectory -and $_.Extension -eq '.log' -or $_.Name -like 'OpenDevelop*.log' -or $_.Name -like '*host*.log' -or $_.Name -like 'opendevelop-*.log' -or $_.Name -like 'od-winui-hotreload-*.log') }
        }) | Sort-Object FullName -Unique
        Write-Host "::group::diagnostics for failed entry $entryId ($($files.Count) log file(s) written since it started, from $temp)"
        foreach ($file in $files) {
            if (-not $env:OD_TEST_LOG_DIR -or $file.DirectoryName -ne (Resolve-Path -LiteralPath $env:OD_TEST_LOG_DIR -ErrorAction SilentlyContinue).Path) {
                Copy-Item -LiteralPath $file.FullName -Destination $target -Force -ErrorAction SilentlyContinue
            }
            Write-Host "----- $($file.Name) ($($file.Length) bytes, last 120 lines) -----"
            Get-Content -LiteralPath $file.FullName -Tail 120 -ErrorAction SilentlyContinue | ForEach-Object { Write-Host $_ }
        }
        # CPU and display state, for the entries that fail on load or on input delivery rather than on an assertion.
        $state = @("DISPLAY=$env:DISPLAY", "WAYLAND_DISPLAY=$env:WAYLAND_DISPLAY", "XDG_SESSION_TYPE=$env:XDG_SESSION_TYPE")
        if (-not $IsWindows) {
            $state += '--- top processes by CPU ---'
            # The application, not PowerShell's ps alias.
            $ps = Get-Command ps -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
            if ($ps) {
                $rows = @(& $ps.Source -eo pid,pcpu,pmem,etime,comm 2>$null)
                $state += @($rows | Select-Object -First 1)
                $state += @($rows | Select-Object -Skip 1 | Sort-Object { try { [double](($_.Trim() -split '\s+')[1]) } catch { 0 } } -Descending | Select-Object -First 12)
            }
        }
        $state | Set-Content -LiteralPath (Join-Path $target 'environment.txt')
        $state | ForEach-Object { Write-Host $_ }
    }
    catch {
        Write-Host "Could not collect diagnostics for ${entryId}: $($_.Exception.Message)"
    }
    finally {
        Write-Host '::endgroup::'
    }
}

function Invoke-Entry([string[]]$arguments, [int]$timeoutSeconds, [string]$logBase, $environment = $null) {
    if ($IsLinux -and -not $env:DISPLAY) {
        $startInfo = [System.Diagnostics.ProcessStartInfo]::new('xvfb-run')
        foreach ($argument in @('-a', '--server-args=-screen 0 1280x1024x24', 'dotnet')) { $startInfo.ArgumentList.Add($argument) }
    } else {
        $startInfo = [System.Diagnostics.ProcessStartInfo]::new('dotnet')
    }
    foreach ($argument in $arguments) { $startInfo.ArgumentList.Add($argument) }
    # An entry's 'env' (name -> value) is set for this process tree only, so a pin such as OD_WINUI_RUNTIME cannot leak into the next entry.
    if ($environment) { foreach ($variable in $environment.PSObject.Properties) { $startInfo.Environment[$variable.Name] = [string]$variable.Value } }
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $process = [System.Diagnostics.Process]::Start($startInfo)
    $sinks = @(); $copies = @(); $states = @()
    foreach ($pair in @(@($process.StandardOutput, "$logBase.out.log"), @($process.StandardError, "$logBase.err.log"))) {
        $sink = [System.IO.FileStream]::new($pair[1], 'Create', 'Write', 'ReadWrite')
        $sinks += $sink
        $copies += $pair[0].BaseStream.CopyToAsync($sink)
        $states += [pscustomobject]@{ Reader = [System.IO.StreamReader]::new([System.IO.FileStream]::new($pair[1], 'Open', 'Read', 'ReadWrite')); Text = '' }
    }
    $lines = [System.Collections.Generic.List[string]]::new()
    $deadline = if ($timeoutSeconds -gt 0) { [DateTime]::UtcNow.AddSeconds($timeoutSeconds) } else { [DateTime]::MaxValue }
    $timedOut = $false
    while (-not $process.WaitForExit(2000)) {
        foreach ($sink in $sinks) { $sink.Flush() }
        foreach ($state in $states) { Read-NewLines $state $lines }
        if ([DateTime]::UtcNow -gt $deadline) {
            $timedOut = $true
            Write-Host "::warning::Budget of ${timeoutSeconds}s exceeded; killing the process tree."
            Save-Screenshot "$logBase.timeout.png"
            Save-Stacks $logBase $process.Id
            try { $process.Kill($true) } catch { Write-Host "Kill failed: $($_.Exception.Message)" }
            $null = $process.WaitForExit(30000)
            break
        }
    }
    $null = [System.Threading.Tasks.Task]::WaitAll([System.Threading.Tasks.Task[]]$copies, 30000)
    foreach ($sink in $sinks) { $sink.Flush(); $sink.Dispose() }
    foreach ($state in $states) { Read-NewLines $state $lines -Final; $state.Reader.Dispose() }
    $exitCode = if ($timedOut -or -not $process.HasExited) { -1 } else { $process.ExitCode }
    return [pscustomobject]@{ ExitCode = $exitCode; TimedOut = $timedOut; Output = $lines.ToArray() }
}

# xUnit v3 writes a TRX per assembly with '-trx <file>'; the workflow uploads the folder and renders it as a check.
$resultsDirectory = if ($env:OD_TEST_RESULTS) { $env:OD_TEST_RESULTS } else { 'TestResults' }
New-Item -ItemType Directory -Force -Path $resultsDirectory | Out-Null
$laneDefinition = $plan.lanes.PSObject.Properties[$Lane]
$laneDefinition = if ($laneDefinition) { $laneDefinition.Value } else { $null }

$selected = @($plan.entries | Where-Object {
    $_.batch -le $ThroughBatch -and $_.lane -eq $Lane -and (Test-EntryRuns $plan $_ $Platform $runStatuses)
})
Write-Host "Platform=$Platform Lane=$Lane ThroughBatch=$ThroughBatch -> $($selected.Count) entries: $(($selected | ForEach-Object { $_.id }) -join ', ')"
if ($selected.Count -eq 0) { throw "The plan enables nothing in lane '$Lane' for $Platform up to batch $ThroughBatch." }

$results = @()
$packageBaseline = Get-PackageFileSet 'openavalon.runtime'
if ($packageBaseline) { Write-Host "openavalon.runtime: $($packageBaseline.Count) files before the lane starts." }
# A lane's timeoutMinutes is its budget even when several lanes share one CI job (whose own timeout is only the sum of them
# plus headroom): once it is spent, the entries not started yet are skipped, so a slow lane cannot use up the time of the
# lanes after it. A skipped 'required' entry fails the lane, an 'observe' one only warns.
$laneWatch = [System.Diagnostics.Stopwatch]::StartNew()
$laneBudgetSeconds = if ($laneDefinition -and $laneDefinition.PSObject.Properties['timeoutMinutes']) { [int]([double]$laneDefinition.timeoutMinutes * 60) } else { 0 }
foreach ($entry in $selected) {
    $status = Get-Status $entry $Platform
    if ($laneBudgetSeconds -gt 0 -and $laneWatch.Elapsed.TotalSeconds -gt $laneBudgetSeconds) {
        $level = if ($status -eq 'required') { 'error' } else { 'warning' }
        Write-Host "::$($level) title=$($entry.id) ($status)::not started: the $Lane lane's $($laneDefinition.timeoutMinutes)-minute budget is spent."
        $results += [pscustomobject]@{ Id = $entry.id; Status = $status; Outcome = 'skipped'; Seconds = 0; Tests = -1; Planned = $entry.measuredSeconds; Note = 'lane budget spent' }
        continue
    }
    # Typed, because a function's one-element array result is unrolled to a string and would be splatted as characters.
    [string[]]$arguments = Get-Command-Arguments $entry
    if ($entry.kind -eq 'xunit-exe') { $arguments += @('-trx', (Join-Path $resultsDirectory "$($entry.id).trx")) }
    $target = if ($entry.kind -eq 'xunit-exe') { $entry.target } else { $null }
    if ($target -and -not (Test-Path $target)) {
        # The build job should have produced it; say so plainly instead of letting dotnet print a vague error.
        Write-Host "::error title=$($entry.id)::The test assembly '$target' does not exist; the build job did not produce it."
        $results += [pscustomobject]@{ Id = $entry.id; Status = $status; Outcome = 'failed'; Seconds = 0; Tests = 0; Planned = $entry.measuredSeconds; Note = 'assembly missing' }
        continue
    }
    $timeoutSeconds = Get-EntryTimeoutSeconds $entry $laneDefinition
    $budget = if ($timeoutSeconds -gt 0) { " (budget ${timeoutSeconds}s)" } else { '' }
    Write-Host "::group::$($entry.id) [$status]$budget dotnet $($arguments -join ' ')"
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    $entryStarted = Get-Date
    $entryEnvironment = if ($entry.PSObject.Properties['env']) { $entry.env } else { $null }
    $run = Invoke-Entry $arguments $timeoutSeconds (Join-Path $resultsDirectory $entry.id) $entryEnvironment
    $exit = $run.ExitCode
    $output = $run.Output
    $watch.Stop()
    Write-Host '::endgroup::'
    if ($packageBaseline) {
        $now = Get-PackageFileSet 'openavalon.runtime'
        $gone = @($packageBaseline | Where-Object { -not $now -or -not $now.Contains($_) })
        if ($gone.Count -gt 0) {
            Write-Host "::warning title=$($entry.id)::openavalon.runtime lost $($gone.Count) files while this entry ran, for example: $(($gone | Select-Object -First 5) -join ', ')"
            $packageBaseline = $now
        }
    }

    $seconds = [int][math]::Round($watch.Elapsed.TotalSeconds)
    $tests = Get-TestTotal $entry $output
    $skipped = Get-TestSkipped $entry $output
    $note = ''
    $outcome = if ($exit -eq 0) { 'passed' } else { 'failed' }
    if ($exit -ne 0) { Save-FailureDiagnostics $entry.id $entryStarted $resultsDirectory }
    if ($run.TimedOut) {
        $outcome = 'timeout'
        $note = "killed after ${timeoutSeconds}s"
        $level = if ($status -eq 'required') { 'error' } else { 'warning' }
        Write-Host "::$($level) title=$($entry.id) (${status})::exceeded its ${timeoutSeconds}s budget and was killed; its output up to then is above and in $($entry.id).out.log."
    }
    elseif ($exit -eq 0 -and $entry.kind -eq 'xunit-exe' -and $tests -le 0) {
        $outcome = 'failed'
        $note = if ($tests -lt 0) { 'no test total' } else { '0 tests' }
        $level = if ($status -eq 'required') { 'error' } else { 'warning' }
        Write-Host "::$($level) title=$($entry.id) (${status})::The run exited 0 but exercised nothing ($(if ($tests -lt 0) { 'it printed no test total' } else { 'it ran 0 tests' }))."
    }
    elseif ($exit -eq 0 -and $entry.kind -eq 'xunit-exe' -and $tests -gt 0 -and $skipped -eq $tests) {
        $outcome = 'failed'
        $note = 'every test skipped'
        $level = if ($status -eq 'required') { 'error' } else { 'warning' }
        Write-Host "::$($level) title=$($entry.id) (${status})::The run exited 0 but all $tests tests were skipped, so it exercised nothing (a missing checkout, host or payload)."
    }
    elseif ($exit -eq 0 -and $entry.kind -eq 'xunit-exe' -and (Test-SkipsForbidden $entry $skipped)) {
        $outcome = 'failed'
        $note = "$skipped skipped (noSkips)"
        $level = if ($status -eq 'required') { 'error' } else { 'warning' }
        Write-Host "::$($level) title=$($entry.id) (${status})::The run exited 0 but $skipped of $tests tests were skipped, and this entry must run every case it selects (a missing checkout, host or payload)."
    }
    elseif ($exit -ne 0 -and $status -eq 'observe') {
        Write-Host "::warning title=$($entry.id) (observe)::exit code $exit after ${seconds}s; not failing the job because the entry is only observed on $Platform."
    }
    elseif ($exit -ne 0) {
        Write-Host "::error title=$($entry.id)::exit code $exit after ${seconds}s."
    }
    $results += [pscustomobject]@{ Id = $entry.id; Status = $status; Outcome = $outcome; Seconds = $seconds; Tests = $tests; Planned = $entry.measuredSeconds; Note = $note }
}

function Format-Tests($tests) { if ($tests -lt 0) { '-' } else { $tests } }

$lines = @("### $Lane on $Platform (through batch $ThroughBatch)", '', '| Entry | Mode | Result | Seconds | Tests | Planned | Note |', '|---|---|---|---|---|---|---|')
foreach ($r in $results) { $lines += "| $($r.Id) | $($r.Status) | $($r.Outcome) | $($r.Seconds) | $(Format-Tests $r.Tests) | $($r.Planned) | $($r.Note) |" }
$lines | ForEach-Object { Write-Host $_ }
if ($env:GITHUB_STEP_SUMMARY) { $lines | Add-Content -Path $env:GITHUB_STEP_SUMMARY }

# For the list of failed observed tests at the end of the run (list-failed-tests.ps1): every entry of this lane, also those that passed.
$report = foreach ($r in $results) {
    $failed = @(if ($r.Outcome -ne 'passed') { Get-FailedTests (Join-Path $resultsDirectory "$($r.Id).trx") })
    [pscustomobject]@{ platform = $Platform; entry = $r.Id; mode = $r.Status; outcome = $r.Outcome; note = $r.Note; failed = $failed }
}
ConvertTo-Json @($report) -Depth 4 | Set-Content -LiteralPath (Join-Path $resultsDirectory "$Lane.failed-tests.json")

$requiredFailures = @($results | Where-Object { $_.Status -eq 'required' -and $_.Outcome -ne 'passed' })
if ($requiredFailures.Count -gt 0) {
    Write-Host "Required entries failed: $(($requiredFailures | ForEach-Object { $_.Id }) -join ', ')"
    exit 1
}
$passed = @($results | Where-Object { $_.Outcome -eq 'passed' })
# A lane whose definition says 'allowAllFailures' is known broken for one tracked reason (see the plan); its failures stay
# visible as warnings and in the summary, but they do not paint master red while the fix is not ours.
$allowAllFailures = [bool]($plan.lanes.PSObject.Properties[$Lane].Value.PSObject.Properties['allowAllFailures'] -and $plan.lanes.PSObject.Properties[$Lane].Value.allowAllFailures)
if ($results.Count -gt 0 -and $passed.Count -eq 0 -and -not $allowAllFailures) {
    Write-Host "::error title=$Lane::$($results.Count) entries ran and none passed; a lane that exercises nothing is not a pass, whatever its modes say."
    exit 1
}
exit 0
