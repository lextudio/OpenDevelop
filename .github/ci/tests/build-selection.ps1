$ErrorActionPreference = 'Stop'
$builder = Join-Path $PSScriptRoot '../build-binaries.ps1'
$planner = Join-Path $PSScriptRoot '../plan-matrix.ps1'
$directory = Join-Path ([System.IO.Path]::GetTempPath()) ('od-build-selection-' + [guid]::NewGuid())
New-Item -ItemType Directory -Path $directory | Out-Null
try {
    $planPath = Join-Path $directory 'plan.json'
    @'
{
  "throughBatch": 4,
  "platforms": {
    "windows-x64": {},
    "windows-arm64": { "buildFrom": "windows-x64" },
    "consumer": { "buildFrom": "windows-arm64" },
    "macos-arm64": {},
    "merged": { "runner": "macos-26", "singleJob": "macos" }
  },
  "lanes": {
    "unit": { "job": "fast", "timeoutMinutes": 10 },
    "archive": { "job": "fast", "timeoutMinutes": 30, "needsNuGetCache": true },
    "long": { "job": "slow", "timeoutMinutes": 60, "needsGtk": true },
    "alone": { "timeoutMinutes": 5 },
    "device": { "timeoutMinutes": 20, "runner": "xcode-27" },
    "solo": { "timeoutMinutes": 7, "standalone": true },
    "split": { "job": "own", "jobOn": { "macos-arm64": "slow" }, "timeoutMinutes": 9 }
  },
  "entries": [
    { "id": "early", "batch": 1, "lane": "archive", "project": "early.csproj", "platforms": { "windows-x64": "required" } },
    { "id": "arm", "batch": 4, "lane": "archive", "project": "arm.csproj", "platforms": { "windows-arm64": "observe" }, "additionalProjects": [{ "project": "fixture.csproj", "platforms": ["windows-x64"] }] },
    { "id": "transitive", "batch": 4, "lane": "archive", "project": "transitive.csproj", "platforms": { "consumer": "required" } },
    { "id": "mac", "batch": 4, "lane": "archive", "project": "mac.csproj", "platforms": { "macos-arm64": "observe" } },
    { "id": "unit-x64", "batch": 1, "lane": "unit", "project": "unit-x64.csproj", "platforms": { "windows-x64": "required" } },
    { "id": "unit-arm", "batch": 1, "lane": "unit", "project": "unit-arm.csproj", "platforms": { "windows-arm64": "observe" } },
    { "id": "unit-msbuild", "batch": 1, "lane": "unit", "kind": "msbuild", "target": "tests.proj", "platforms": { "macos-arm64": "observe" } },
    { "id": "mac-long", "batch": 4, "lane": "long", "project": "mac-long.csproj", "platforms": { "macos-arm64": "observe" } },
    { "id": "mac-alone", "batch": 4, "lane": "alone", "project": "mac-alone.csproj", "platforms": { "macos-arm64": "observe" } },
    { "id": "merged-unit", "batch": 1, "lane": "unit", "project": "merged-unit.csproj", "platforms": { "merged": "observe" } },
    { "id": "merged-device", "batch": 1, "lane": "device", "project": "merged-device.csproj", "platforms": { "merged": "observe" } },
    { "id": "merged-solo", "batch": 1, "lane": "solo", "project": "merged-solo.csproj", "platforms": { "merged": "observe" } },
    { "id": "split-both", "batch": 4, "lane": "split", "project": "split.csproj", "platforms": { "windows-x64": "observe", "macos-arm64": "observe" } }
  ]
}
'@ | Set-Content -LiteralPath $planPath

    # One build per platform compiles every lane's projects, unit suites included, for itself and for each platform that
    # takes its archive through 'buildFrom' (transitively).
    $archive = & pwsh -NoProfile -File $builder -Platform windows-x64 -List -PlanPath $planPath
    if ($LASTEXITCODE -ne 0) { throw 'Archive selection failed.' }
    foreach ($name in @('early.csproj', 'arm.csproj', 'fixture.csproj', 'transitive.csproj', 'unit-x64.csproj', 'unit-arm.csproj')) {
        if (-not ($archive | Where-Object { $_ -like "* $name *" })) { throw "Missing $name from the windows-x64 build." }
    }
    if ($archive | Where-Object { $_ -like '* mac.csproj *' }) { throw 'Unexpected mac.csproj in the windows-x64 build.' }
    $mac = & pwsh -NoProfile -File $builder -Platform macos-arm64 -List -PlanPath $planPath
    if ($LASTEXITCODE -ne 0 -or -not ($mac | Where-Object { $_ -like '* mac.csproj *' }) -or ($mac | Where-Object { $_ -like '* arm.csproj *' -or $_ -like '* transitive.csproj *' -or $_ -like '* fixture.csproj *' -or $_ -like '* unit-*.csproj *' })) {
        throw 'The macOS build must include its own projects and exclude the Windows ones.'
    }
    $early = & pwsh -NoProfile -File $builder -Platform windows-x64 -ThroughBatch 3 -List -PlanPath $planPath
    if ($LASTEXITCODE -ne 0 -or -not ($early | Where-Object { $_ -like '* early.csproj *' }) -or ($early | Where-Object { $_ -like '* arm.csproj *' })) {
        throw 'Build selection did not respect the batch limit.'
    }

    # Every (platform, lane) with an enabled entry is one test job on its build platform's archive: the unit lane of a
    # 'buildFrom' platform unpacks its provider's archive, and a lane of source-only entries (kind msbuild) still runs.
    $plannerOutput = (& pwsh -NoProfile -File $planner -PlanPath $planPath) -join "`n"
    if ($LASTEXITCODE -ne 0) { throw 'Planning failed.' }
    $lanes = [regex]::Match($plannerOutput, '(?m)^lane_matrix=(\{.*\})$').Groups[1].Value | ConvertFrom-Json
    $laneNames = @($lanes.include | ForEach-Object { $include = $_; $include.lanes | ForEach-Object { "$_/$($include.platform)<-$($include.build_platform)" } } | Sort-Object)
    foreach ($expected in @('unit/windows-x64<-windows-x64', 'unit/windows-arm64<-windows-x64', 'unit/macos-arm64<-macos-arm64')) {
        if ($expected -notin $laneNames) { throw "Missing lane $expected; planned: $($laneNames -join ', ')" }
    }
    if ($plannerOutput -match 'in_lane') { throw 'The planner must not emit in-place outputs any more.' }

    # Lanes that name the same 'job' run in ONE job (the archive is downloaded once), in plan order, with the sum of their
    # timeouts and the flags any of them asks for; a lane of another job, or with no job, is a job of its own.
    $mac = @($lanes.include | Where-Object { $_.platform -eq 'macos-arm64' } | Sort-Object job)
    if (($mac | ForEach-Object { $_.job }) -join ',' -ne 'alone,fast,slow') { throw "macOS must plan the jobs alone, fast and slow, got: $(($mac | ForEach-Object { $_.job }) -join ',')" }
    $fast = $mac | Where-Object { $_.job -eq 'fast' }
    if (($fast.lanes -join ',') -ne 'unit,archive') { throw "The fast job must run its lanes in plan order, got: $($fast.lanes -join ',')" }
    if ($fast.timeout -ne 70) { throw "A job's timeout is the sum of its lanes' timeouts plus 30 minutes of headroom (10+30+30), got $($fast.timeout)." }
    if (-not $fast.needs_nuget_cache -or $fast.needs_gtk) { throw 'The fast job takes needsNuGetCache from archive and has no GTK need.' }
    $slow = $mac | Where-Object { $_.job -eq 'slow' }
    if (-not $slow.needs_gtk -or $slow.needs_nuget_cache) { throw 'The slow job takes needsGtk from its lane only.' }
    # 'jobOn' moves a lane into another job on the named platforms only: split joins slow on macOS, after long, and keeps its
    # own job 'own' elsewhere.
    if (($slow.lanes -join ',') -ne 'long,split' -or $slow.timeout -ne 99) { throw "jobOn must put split into the macOS slow job after long (timeout 60+9+30), got: $($slow.lanes -join ',') / $($slow.timeout)" }
    $own = @($lanes.include | Where-Object { $_.job -eq 'own' })
    if ($own.Count -ne 1 -or $own[0].platform -ne 'windows-x64' -or ($own[0].lanes -join ',') -ne 'split') { throw 'Without a jobOn entry for the platform, a lane keeps its own job.' }
    # Per packaging unit (a platform without buildFrom): its build and every lane job whose archive it builds, so ci.yml can start a
    # unit's lanes as soon as that unit's build is done. The units' lane matrices partition the whole one.
    $unitLaneCount = 0
    foreach ($unit in @('windows-x64', 'macos-arm64', 'merged')) {
        $key = $unit -replace '-', '_'
        if ([regex]::Match($plannerOutput, "(?m)^run_$key=(.+)$").Groups[1].Value -ne 'true') { throw "Unit $unit must be marked to run." }
        $unitBuild = @(([regex]::Match($plannerOutput, "(?m)^build_matrix_$key=(\{.*\})$").Groups[1].Value | ConvertFrom-Json).include)
        if (($unitBuild | ForEach-Object { $_.name }) -join ',' -ne $unit) { throw "Unit $unit must build only itself, got: $(($unitBuild | ForEach-Object { $_.name }) -join ',')" }
        $unitLanes = @(([regex]::Match($plannerOutput, "(?m)^lane_matrix_$key=(\{.*\})$").Groups[1].Value | ConvertFrom-Json).include)
        if (@($unitLanes | Where-Object { $_.build_platform -ne $unit }).Count -gt 0) { throw "Unit $unit carries a lane job of another unit's archive." }
        $unitLaneCount += $unitLanes.Count
    }
    if ($unitLaneCount -ne @($lanes.include).Count) { throw "The units' lane matrices ($unitLaneCount jobs) must partition the whole lane matrix ($(@($lanes.include).Count))." }
    if (@(([regex]::Match($plannerOutput, '(?m)^lane_matrix_windows_x64=(\{.*\})$').Groups[1].Value | ConvertFrom-Json).include | Where-Object { $_.platform -eq 'consumer' }).Count -eq 0) {
        throw 'A transitive buildFrom platform belongs to its provider unit.'
    }
    if ($plannerOutput -match '(?m)^run_windows_arm64=') { throw 'A buildFrom platform is not a unit of its own.' }
    $alone = $mac | Where-Object { $_.job -eq 'alone' }
    if (($alone.lanes -join ',') -ne 'alone' -or $alone.timeout -ne 35) { throw 'A lane without a job is a job of its own.' }
    # A platform's jobs never mix: Windows x64 has only the 'fast' job's lanes it enables.
    $armJobs = @($lanes.include | Where-Object { $_.platform -eq 'windows-arm64' } | ForEach-Object { $_.job })
    if ($armJobs.Count -ne 1) { throw "windows-arm64 enables only the unit lane, expected one job, got: $($armJobs -join ',')" }

    # A platform that names 'singleJob' collapses its lanes into one job of that name, on the runner a lane names; the
    # lanes keep plan order and the timeout is their sum plus the 30-minute headroom (10+20+30). A 'standalone' lane keeps
    # its own job and the platform's runner, so the merged job never inherits its image or its workload.
    $merged = @($lanes.include | Where-Object { $_.platform -eq 'merged' })
    if ($merged.Count -ne 2) { throw "A 'singleJob' platform must plan the merged job plus one job per 'standalone' lane, got $($merged.Count)." }
    $mergedJob = $merged | Where-Object { $_.job -eq 'macos' }
    if (-not $mergedJob) { throw "The merged job must use the platform's 'singleJob' name, got: $(($merged | ForEach-Object { $_.job }) -join ',')" }
    if (($mergedJob.lanes -join ',') -ne 'unit,device') { throw "The merged job must run its non-standalone lanes in plan order, got $($mergedJob.lanes -join ',')." }
    if ($mergedJob.timeout -ne 60) { throw "The merged job's timeout is its lanes' budgets plus 30 minutes of headroom (10+20+30), got $($mergedJob.timeout)." }
    if ($mergedJob.runner -ne 'xcode-27') { throw "The merged job must run on the runner its lane names, got '$($mergedJob.runner)'." }
    $solo = $merged | Where-Object { $_.job -eq 'solo' }
    if (-not $solo -or ($solo.lanes -join ',') -ne 'solo' -or $solo.timeout -ne 37 -or $solo.runner -ne 'macos-26') {
        throw "A 'standalone' lane must keep its own job on the platform's runner, got '$($solo.job)' with lanes $($solo.lanes -join ','), timeout $($solo.timeout), runner '$($solo.runner)'."
    }

    # Lanes of one merged job must name the same runner, because the job runs on one machine.
    $conflict = Get-Content -LiteralPath $planPath -Raw | ConvertFrom-Json
    $conflict.lanes | Add-Member -NotePropertyName device2 -NotePropertyValue ([pscustomobject]@{ timeoutMinutes = 5; runner = 'macos-26' })
    $conflict.entries += [pscustomobject]@{ id = 'merged-conflict'; batch = 1; lane = 'device2'; project = 'merged-conflict.csproj'; platforms = [pscustomobject]@{ merged = 'observe' } }
    $conflictPath = Join-Path $directory 'conflict-plan.json'
    $conflict | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $conflictPath
    & pwsh -NoProfile -File $planner -PlanPath $conflictPath *> $null
    if ($LASTEXITCODE -eq 0) { throw 'A merged job must reject lanes that name different runners.' }

    # A platform whose only enabled entry runs from source (kind msbuild, no 'project') still gets a successful build: the
    # host from 'buildFirst' and nothing for the entry itself. A platform with no enabled entry at all is an error.
    $sourcePlan = Get-Content -LiteralPath $planPath -Raw | ConvertFrom-Json
    $sourcePlan.platforms | Add-Member -NotePropertyName solo -NotePropertyValue ([pscustomobject]@{})
    $sourcePlan.platforms | Add-Member -NotePropertyName empty -NotePropertyValue ([pscustomobject]@{})
    $sourcePlan | Add-Member -NotePropertyName buildFirst -NotePropertyValue @([pscustomobject]@{ project = 'host.csproj' })
    $sourcePlan.entries += [pscustomobject]@{ id = 'solo-msbuild'; batch = 1; lane = 'unit'; kind = 'msbuild'; target = 'solo.proj'; platforms = [pscustomobject]@{ solo = 'observe' } }
    $sourcePlanPath = Join-Path $directory 'source-plan.json'
    $sourcePlan | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $sourcePlanPath
    $solo = @(& pwsh -NoProfile -File $builder -Platform solo -List -PlanPath $sourcePlanPath | Where-Object { $_ -like 'dotnet *' })
    if ($LASTEXITCODE -ne 0 -or $solo.Count -ne 1 -or $solo[0] -notlike '* host.csproj *') {
        throw "A platform with only source-only entries must build just the host, got: $($solo -join ' | ')"
    }
    & pwsh -NoProfile -File $builder -Platform empty -List -PlanPath $sourcePlanPath *> $null
    if ($LASTEXITCODE -eq 0) { throw 'A platform with no enabled entry must fail the build.' }

    # Focus mode: 'required' entries drop out of the planner and the build alike, and OD_CI_FULL=true brings them back.
    $focusPlan = Get-Content -LiteralPath $planPath -Raw | ConvertFrom-Json
    $focusPlan | Add-Member -NotePropertyName focus -NotePropertyValue $true
    $focusPlanPath = Join-Path $directory 'focus-plan.json'
    $focusPlan | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $focusPlanPath
    $previousFull = $env:OD_CI_FULL
    try {
        $env:OD_CI_FULL = 'false'
        $focus = & pwsh -NoProfile -File $builder -Platform windows-x64 -List -PlanPath $focusPlanPath
        if ($LASTEXITCODE -ne 0 -or -not ($focus | Where-Object { $_ -like '* arm.csproj *' }) -or ($focus | Where-Object { $_ -like '* transitive.csproj *' -or $_ -like '* early.csproj *' -or $_ -like '* unit-x64.csproj *' })) {
            throw 'Focus mode must build the observe entries and leave the required ones out.'
        }
        $focusOutput = (& pwsh -NoProfile -File $planner -PlanPath $focusPlanPath) -join "`n"
        if ($LASTEXITCODE -ne 0) { throw 'Planning in focus mode failed.' }
        $buildNames = @(([regex]::Match($focusOutput, '(?m)^build_matrix=(\{.*\})$').Groups[1].Value | ConvertFrom-Json).include | ForEach-Object { $_.name })
        if (-not ('windows-x64' -in $buildNames -and 'macos-arm64' -in $buildNames)) { throw 'Focus mode dropped a build that observe entries need.' }
        # -Platforms limits the run to the named platforms (a dispatch input), so an unavailable platform cannot hold the
        # others back, and rejects a name the plan does not define.
        $macOnly = (& pwsh -NoProfile -File $planner -PlanPath $focusPlanPath -Platforms 'macos-arm64') -join "`n"
        if ($LASTEXITCODE -ne 0) { throw 'Planning for one platform failed.' }
        $macMatrix = [regex]::Match($macOnly, '(?m)^build_matrix=(\{.*\})$').Groups[1].Value | ConvertFrom-Json
        $macLanes = [regex]::Match($macOnly, '(?m)^lane_matrix=(\{.*\})$').Groups[1].Value | ConvertFrom-Json
        if (@($macMatrix.include | ForEach-Object { $_.name }) -join ',' -ne 'macos-arm64') { throw '-Platforms macos-arm64 must plan only the macOS build.' }
        if (@($macLanes.include | Where-Object { $_.platform -ne 'macos-arm64' }).Count -gt 0) { throw '-Platforms macos-arm64 must plan only macOS lanes.' }
        & pwsh -NoProfile -File $planner -PlanPath $focusPlanPath -Platforms 'no-such-platform' *> $null
        if ($LASTEXITCODE -eq 0) { throw '-Platforms must reject a platform the plan does not define.' }
        $env:OD_CI_FULL = 'true'
        $full = & pwsh -NoProfile -File $builder -Platform windows-x64 -List -PlanPath $focusPlanPath
        if ($LASTEXITCODE -ne 0 -or -not ($full | Where-Object { $_ -like '* transitive.csproj *' }) -or -not ($full | Where-Object { $_ -like '* unit-x64.csproj *' })) {
            throw 'OD_CI_FULL=true must bring the required entries back in focus mode.'
        }
    } finally {
        $env:OD_CI_FULL = $previousFull
    }
    # The real plan and workflow must agree on the WinUI jobs. A lane's "job" is only a name to the planner, and ci.yml gates its Gallery
    # clones, SDK install and Microsoft host build on matrix.job strings: a renamed job would still run, skip every such step, and stay
    # green (both lanes are observe + allowAllFailures). So plan the real test-plan.json and hold the job names, their lanes, the entry
    # split (Surface, host selection, Uno | Microsoft cell, WPF Gallery, three WinUI Gallery entries) and every job name ci.yml mentions.
    # A full plan: the plan's focus mode drops jobs whose entries are all required, and promoting an entry (the plan's documented next step)
    # must not make this contract check fail.
    $repoPlan = Join-Path $PSScriptRoot '../test-plan.json'
    $previousFullForRealPlan = $env:OD_CI_FULL
    $env:OD_CI_FULL = 'true'
    try { $realOutput = (& pwsh -NoProfile -File $planner -PlanPath $repoPlan) -join "`n" } finally { $env:OD_CI_FULL = $previousFullForRealPlan }
    if ($LASTEXITCODE -ne 0) { throw 'Planning the repository test-plan.json failed.' }
    $realJobs = @([regex]::Match($realOutput, '(?m)^lane_matrix=(\{.*\})$').Groups[1].Value | ConvertFrom-Json | ForEach-Object { $_.include })
    $winui = @($realJobs | Where-Object { $_.platform -eq 'windows-x64' -and $_.job -like 'winui*' } | Sort-Object job)
    if (($winui | ForEach-Object { $_.job }) -join ',' -ne 'winui,winui-microsoft') { throw "windows-x64 must plan the jobs winui and winui-microsoft, got: $(($winui | ForEach-Object { $_.job }) -join ',')" }
    $expectedLane = @{ 'winui' = 'integration-winui'; 'winui-microsoft' = 'integration-winui-microsoft' }
    $expectedEntries = @{ 'winui' = 3; 'winui-microsoft' = 5 }
    foreach ($job in $winui) {
        if (($job.lanes -join ',') -ne $expectedLane[$job.job]) { throw "Job $($job.job) must run lane $($expectedLane[$job.job]), got: $($job.lanes -join ',')" }
        if ($job.entries -ne $expectedEntries[$job.job]) { throw "Job $($job.job) must plan $($expectedEntries[$job.job]) entries, got $($job.entries)" }
        if (-not $job.needs_nuget_cache) { throw "Job $($job.job) needs the NuGet package folder (needsNuGetCache)." }
    }
    $realPlan = Get-Content -LiteralPath $repoPlan -Raw | ConvertFrom-Json
    $firstWinui = @($realPlan.entries | Where-Object { $_.lane -eq 'integration-winui' })[0]
    if ($firstWinui.id -ne 'winui-surface-designer-journeys') { throw "Surface must run first in the winui job (its real-pointer drag must not sit behind a leftover IDE window), got $($firstWinui.id)." }
    # The Gallery entries must run every case they select (noSkips): a failed clone or an unbuilt host would otherwise leave a green row
    # that exercised part of the corpus. Pin the exact set, so a typo of the key or a flag on an entry that skips by design is caught.
    $noSkipsIds = @($realPlan.entries | Where-Object { $_.PSObject.Properties['noSkips'] -and $_.noSkips -eq $true } | ForEach-Object { $_.id } | Sort-Object)
    $expectedNoSkips = @('winui-gallery-abstract-root', 'winui-gallery-basics', 'winui-gallery-render')
    if (($noSkipsIds -join ',') -ne ($expectedNoSkips -join ',')) { throw "noSkips must be set on exactly $($expectedNoSkips -join ', '), got: $($noSkipsIds -join ', ')" }
    $workflow = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../../workflows/ci-platform.yml') -Raw
    $plannedJobs = @($realJobs | ForEach-Object { $_.job } | Sort-Object -Unique)
    foreach ($name in @([regex]::Matches($workflow, "matrix\.job\s*[!=]=\s*'([^']+)'") | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)) {
        if ($name -notin $plannedJobs) { throw "ci-platform.yml tests matrix.job against '$name', which no lane of the plan names (planned jobs: $($plannedJobs -join ', '))." }
    }
    # ci.yml calls ci-platform.yml once per packaging unit: a unit of the real plan without a caller would build and test nothing, and
    # Release grade must wait for every caller.
    $caller = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../../workflows/ci.yml') -Raw
    foreach ($key in @([regex]::Matches($realOutput, '(?m)^run_([a-z0-9_]+)=') | ForEach-Object { $_.Groups[1].Value })) {
        foreach ($needle in "needs.plan.outputs.run_$key == 'true'", "needs.plan.outputs.build_matrix_$key }}", "needs.plan.outputs.lane_matrix_$key }}", "run_$($key): `${{ steps.matrix.outputs.run_$key }}") {
            if (-not $caller.Contains($needle)) { throw "ci.yml has no caller wiring for unit $key (missing: $needle)." }
        }
    }
    $gate = [regex]::Match($caller, '(?m)^  release-grade:\s*\n(?:.*\n)*?    needs: \[([^\]]+)\]').Groups[1].Value
    $callerJobs = @([regex]::Matches($caller, '(?m)^  ([a-z0-9-]+):\s*\n(?:    .*\n)*?    uses: \./\.github/workflows/ci-platform\.yml') | ForEach-Object { $_.Groups[1].Value })
    foreach ($job in @('plan') + $callerJobs) {
        if ($job -notin @($gate -split '[,\s]+' | Where-Object { $_ })) { throw "Release grade must need '$job' (needs: $gate)." }
    }
    if ($callerJobs.Count -ne @([regex]::Matches($realOutput, '(?m)^run_')).Count) { throw "ci.yml must have one ci-platform.yml caller per unit (callers: $($callerJobs -join ', '))." }
    Write-Host 'Build selection checks passed.'
} finally {
    Remove-Item -LiteralPath $directory -Recurse -Force
}
