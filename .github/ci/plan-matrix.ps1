# Turns .github/ci/test-plan.json into the job matrices of .github/workflows/ci.yml.
#
#   pwsh .github/ci/plan-matrix.ps1 [-ThroughBatch 3] [-Platforms windows-x64,windows-arm64]
#
# -Platforms limits the run to the named platforms (comma separated; empty = all).
#
# build_matrix : one include per platform that has an enabled entry (the job compiles once there).
# lane_matrix  : one include per (platform, job): the lanes of a platform that share a 'job' in the plan (the unit suites and
#                and the unstable integration lane are 'fast'; the stable lane and its second half are 'stable' and 'stable-2') run one after another in ONE job, because every job
#                has to download and unpack the platform's whole archive (measured: 70 minutes of that against 30 minutes of
#                tests across the lane jobs of one run). A lane without a 'job' is its own job. Jobs of different groups
#                (fast, designer) run in parallel once the build is done. A platform may name 'singleJob': every lane of
#                that platform that does not name 'standalone' then runs in ONE job with that name, so a scarce runner image
#                can be acquired once (no platform uses this now; macOS did and its merged job timed out). A 'standalone' lane
#                keeps its own job, for a device lane whose image and set-up the other lanes must not share. Each include
#                carries 'lanes' (in plan order) and the sum of their timeouts plus 30 minutes of preparation headroom; a
#                flag a lane asks for (needsNuGetCache, needsGtk) holds for the whole job, and 'needs_ios_simulator' says the
#                job hosts an iOS Simulator. A lane may also name 'runner': the device lanes need an image their platform's
#                default runner is not (the iOS Simulator lane needs Xcode 27), so the job runs there instead. Lanes that
#                share a job must name the same runner, because a job runs on one machine.
#
# Besides the two whole-run matrices, the outputs repeat them per packaging unit (a platform without 'buildFrom', with every
# platform that builds from it): run_<unit>, build_matrix_<unit> and lane_matrix_<unit>, where <unit> is the build platform's
# name with '-' as '_' (windows_x64, macos_arm64, linux_x64, linux_arm64). ci.yml calls ci-platform.yml once per unit, so a
# unit's lanes wait only for that unit's build; run_<unit> is 'false' (and its matrices empty) for a unit with nothing to run.
#
# A lane may name 'jobOn' (platform -> job): on those platforms it runs in that job instead of its 'job'. That is how a long
# lane is its own job only where it is long: integration-web is job 'designer-2' on Windows, beside the long LibreWPF
# designer job, and joins 'designer' on macOS and Linux, where the designer journeys take about 10 minutes. The debugger
# journeys (integration-debugger) join 'designer-2' on Windows too, where 'fast' is the longest job, and stay in 'fast' elsewhere.
# The WinForms menu journeys (integration-winforms-menu) join 'microsoft-designer' on Windows, the shortest job there.
#
# The outputs are written as JSON ('{"include":[...]}') to $GITHUB_OUTPUT. A plan that enables nothing fails.
param(
    [int]$ThroughBatch = -1,
    [string]$Platforms = '',
    [string]$SkipPlatforms = '',
    [string]$PlanPath = (Join-Path $PSScriptRoot 'test-plan.json')
)

$ErrorActionPreference = 'Stop'
$plan = Get-Content $PlanPath -Raw | ConvertFrom-Json
if ($ThroughBatch -lt 0) { $ThroughBatch = [int]$plan.throughBatch }
. (Join-Path $PSScriptRoot 'run-statuses.ps1')
$runStatuses = Get-RunStatuses $plan

$enabled = @()
foreach ($entry in $plan.entries) {
    if ($entry.batch -gt $ThroughBatch) { continue }
    foreach ($property in $entry.platforms.PSObject.Properties) {
        if (Test-EntryRuns $plan $entry $property.Name $runStatuses) {
            $enabled += [pscustomobject]@{ Platform = $property.Name; Lane = [string]$entry.lane; Id = $entry.id }
        }
    }
}
if ($enabled.Count -eq 0) { throw "The plan enables nothing up to batch $ThroughBatch." }
$onlyPlatforms = @($Platforms -split '[,\s]+' | Where-Object { $_ })
if ($onlyPlatforms.Count -gt 0) {
    $unknown = @($onlyPlatforms | Where-Object { $null -eq $plan.platforms.PSObject.Properties[$_] })
    if ($unknown.Count -gt 0) { throw "Unknown platform(s) in -Platforms: $($unknown -join ', '). Defined: $(($plan.platforms.PSObject.Properties.Name) -join ', ')." }
    $enabled = @($enabled | Where-Object { $_.Platform -in $onlyPlatforms })
    if ($enabled.Count -eq 0) { throw "The plan enables nothing on $($onlyPlatforms -join ', ') up to batch $ThroughBatch." }
}

# -SkipPlatforms drops the named platforms (comma separated) after -Platforms is applied: the switch for a day on which one
# runner family (macOS) is unavailable or out of quota. ci.yml feeds it from the repository variable CI_SKIP_PLATFORMS (set it to
# macos-arm64 and every push skips macOS, clear it to restore) and from the dispatch input skip_platforms. A platform that
# another kept platform builds from ('buildFrom') cannot be skipped alone.
$skipPlatformList = @($SkipPlatforms -split '[,\s]+' | Where-Object { $_ })
if ($skipPlatformList.Count -gt 0) {
    $unknownSkip = @($skipPlatformList | Where-Object { $null -eq $plan.platforms.PSObject.Properties[$_] })
    if ($unknownSkip.Count -gt 0) { throw "Unknown platform(s) in -SkipPlatforms: $($unknownSkip -join ', '). Defined: $(($plan.platforms.PSObject.Properties.Name) -join ', ')." }
    $enabled = @($enabled | Where-Object { $_.Platform -notin $skipPlatformList })
    if ($enabled.Count -eq 0) { throw "Skipping $($skipPlatformList -join ', ') leaves nothing to run up to batch $ThroughBatch." }
    foreach ($kept in @($enabled.Platform | Select-Object -Unique)) {
        # Follow the buildFrom chain: any provider on it that is skipped would leave the kept platform without an archive.
        $provider = $kept; $hops = 0
        while ($hops++ -lt 10) {
            $from = $plan.platforms.PSObject.Properties[$provider].Value.PSObject.Properties['buildFrom']
            if (-not $from -or -not $from.Value) { break }
            $provider = [string]$from.Value
            if ($provider -in $skipPlatformList) { throw "Platform '$kept' builds from '$provider', which -SkipPlatforms drops; skip both or neither." }
        }
    }
}

# One build per *packaging* unit, not per runner. dist.windows.bat ships one Windows payload for x64 and ARM64
# (runtimes/ plus per-RID win-x64/win-arm64 folders and both launchers), so both Windows lanes consume the same archive;
# a platform names its provider with 'buildFrom' and the default is itself. macOS is a single osx-arm64 payload
# (dist.macos.sh) and builds for itself.
function Resolve-BuildPlatform([string]$platformName, [hashtable]$seen) {
    if ($seen.ContainsKey($platformName)) { throw "buildFrom chain loops at '$platformName'." }
    $seen[$platformName] = $true
    $platform = $plan.platforms.PSObject.Properties[$platformName]
    if ($null -eq $platform) { throw "Platform '$platformName' is used by an entry but not defined under 'platforms'." }
    $from = if ($platform.Value.PSObject.Properties['buildFrom']) { [string]$platform.Value.buildFrom } else { $platformName }
    if ($from -eq $platformName) { return $platformName }
    return Resolve-BuildPlatform $from $seen
}

$build = @()
foreach ($platformName in @($enabled | ForEach-Object { Resolve-BuildPlatform $_.Platform @{} } | Sort-Object -Unique)) {
    $platform = $plan.platforms.PSObject.Properties[$platformName]
    if ($null -eq $platform) { throw "Build platform '$platformName' is not defined under 'platforms'." }
    $build += [ordered]@{ name = $platformName; runner = $platform.Value.runner; dotnet_architecture = $platform.Value.dotnetArchitecture }
}

# The job a lane runs in: its 'job' when the plan names one, else the lane itself.
function Get-LaneJob([string]$laneName, [string]$platformName = '') {
    $lane = $plan.lanes.PSObject.Properties[$laneName]
    if ($null -eq $lane) { throw "Lane '$laneName' is used by an entry but not defined under 'lanes'." }
    if ($platformName -and $lane.Value.PSObject.Properties['jobOn'] -and $lane.Value.jobOn.PSObject.Properties[$platformName]) {
        return [string]$lane.Value.jobOn.$platformName
    }
    if ($lane.Value.PSObject.Properties['job'] -and $lane.Value.job) { return [string]$lane.Value.job }
    return $laneName
}
function Test-LaneFlag([string]$laneName, [string]$flag) {
    $lane = $plan.lanes.PSObject.Properties[$laneName].Value
    return [bool]($lane.PSObject.Properties[$flag] -and $lane.$flag)
}
# A lane declares the device classes it may run with the OS family that hosts the device; the job needs the iOS Simulator
# set up when one of its lanes declares that class (the workflow boots it before the lanes start).
function Test-LaneDeviceClass([string]$laneName, [string]$className) {
    $lane = $plan.lanes.PSObject.Properties[$laneName].Value
    if (-not $lane.PSObject.Properties['deviceClasses']) { return $false }
    return [bool]($lane.deviceClasses.PSObject.Properties[$className])
}
# A platform that names 'singleJob' runs its non-standalone lanes in one job of that name, on one runner, so those lanes
# share one acquisition. No platform names it now: macOS did, and the merged job exceeded its timeout.
# A lane that names 'standalone' keeps its own job: a device lane needs a runner image (and a device set-up) the rest of the
# platform does not, and merging it would put that image's workload on the machine that runs every other lane.
function Get-PlatformSingleJob([string]$platformName) {
    $platform = $plan.platforms.PSObject.Properties[$platformName]
    if ($null -eq $platform) { throw "Platform '$platformName' is used by an entry but not defined under 'platforms'." }
    if ($platform.Value.PSObject.Properties['singleJob'] -and $platform.Value.singleJob) { return [string]$platform.Value.singleJob }
    return $null
}
function Test-LaneStandalone([string]$laneName) {
    $lane = $plan.lanes.PSObject.Properties[$laneName].Value
    return [bool]($lane.PSObject.Properties['standalone'] -and $lane.standalone)
}
function Get-EffectiveJob([string]$platformName, [string]$laneName) {
    if (Test-LaneStandalone $laneName) { return Get-LaneJob $laneName $platformName }
    $single = Get-PlatformSingleJob $platformName
    if ($single) { return $single }
    return Get-LaneJob $laneName $platformName
}
$laneOrder = @($plan.lanes.PSObject.Properties.Name)

$lanes = @()
foreach ($group in @($enabled | Group-Object { "$($_.Platform)|$(Get-EffectiveJob $_.Platform $_.Lane)" } | Sort-Object Name)) {
    $platformName = $group.Group[0].Platform
    $jobName = Get-EffectiveJob $platformName $group.Group[0].Lane
    # The lanes this job runs, in the order the plan defines them (the quick unit suites first).
    [string[]]$laneNames = @($group.Group | ForEach-Object { $_.Lane } | Sort-Object -Unique | Sort-Object { $laneOrder.IndexOf($_) })
    $platform = $plan.platforms.PSObject.Properties[$platformName].Value
    # A lane may name the image its job runs on; the device lanes need one their platform's default is not. Lanes that
    # share a job must agree, because the job runs on one machine.
    $runnerOverrides = @($laneNames | ForEach-Object {
        $definition = $plan.lanes.PSObject.Properties[$_].Value
        if ($definition.PSObject.Properties['runner'] -and $definition.runner) { [string]$definition.runner }
    } | Sort-Object -Unique)
    if ($runnerOverrides.Count -gt 1) {
        throw "The lanes of job '$jobName' on '$platformName' name different runners ($($runnerOverrides -join ', ')); a job runs on one machine."
    }
    $item = [ordered]@{
        platform = $platformName; job = $jobName; lanes = $laneNames
        # The archive this job unpacks: the packaging unit it belongs to (see Resolve-BuildPlatform).
        build_platform = (Resolve-BuildPlatform $platformName @{})
        runner = if ($runnerOverrides.Count -eq 1) { $runnerOverrides[0] } else { $platform.runner }
        dotnet_architecture = $platform.dotnetArchitecture
        # The lanes' own budgets plus headroom for what sits outside every one of them: the archive download and unpack and
        # the installs (11-15 minutes on Windows), and the summary and upload steps that must still run after the last lane.
        timeout = [int](($laneNames | ForEach-Object { [int]$plan.lanes.PSObject.Properties[$_].Value.timeoutMinutes } | Measure-Object -Sum).Sum) + 30
        needs_cliclick = [bool]($platform.PSObject.Properties['needsCliclick'] -and $platform.needsCliclick)
        needs_nuget_cache = [bool]@($laneNames | Where-Object { Test-LaneFlag $_ 'needsNuGetCache' }).Count
        needs_gtk = [bool]@($laneNames | Where-Object { Test-LaneFlag $_ 'needsGtk' }).Count
        needs_ios_simulator = [bool]@($laneNames | Where-Object { Test-LaneDeviceClass $_ 'IosSimulatorDebuggingIntegrationTests' }).Count
        entries = $group.Count
    }
    $lanes += $item
}

$buildJson = (@{ include = $build } | ConvertTo-Json -Compress -Depth 5)
$laneJson = (@{ include = $lanes } | ConvertTo-Json -Compress -Depth 5)

Write-Host "ThroughBatch=$ThroughBatch RunStatuses=$($runStatuses -join ',') Platforms=$(if ($onlyPlatforms.Count -gt 0) { $onlyPlatforms -join ',' } else { 'all' }) Skipped=$(if ($skipPlatformList.Count -gt 0) { $skipPlatformList -join ',' } else { 'none' })"
Write-Host "build_matrix=$buildJson"
Write-Host "lane_matrix=$laneJson"
$unitLines = @()
foreach ($unit in @($plan.platforms.PSObject.Properties | Where-Object { -not ($_.Value.PSObject.Properties['buildFrom'] -and $_.Value.buildFrom) } | ForEach-Object { $_.Name })) {
    $key = $unit -replace '-', '_'
    $unitBuild = @($build | Where-Object { $_.name -eq $unit })
    $unitLanes = @($lanes | Where-Object { $_.build_platform -eq $unit })
    $unitLines += "run_$key=$(if ($unitBuild.Count -gt 0) { 'true' } else { 'false' })"
    $unitLines += "build_matrix_$key=$(ConvertTo-Json -InputObject @{ include = $unitBuild } -Compress -Depth 5)"
    $unitLines += "lane_matrix_$key=$(ConvertTo-Json -InputObject @{ include = $unitLanes } -Compress -Depth 5)"
}
$unitLines | ForEach-Object { Write-Host $_ }
if ($env:GITHUB_OUTPUT) {
    Add-Content -Path $env:GITHUB_OUTPUT -Value "build_matrix=$buildJson"
    Add-Content -Path $env:GITHUB_OUTPUT -Value "lane_matrix=$laneJson"
    $unitLines | ForEach-Object { Add-Content -Path $env:GITHUB_OUTPUT -Value $_ }
}
