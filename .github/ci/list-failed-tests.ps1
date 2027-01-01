# Lists the failed tests of the 'observe' entries of a whole run in the job summary, those that are new first. An observed entry does not
# fail its job, and one that was red before hides a test that fails since today.
#
# -Current is a folder with the *.failed-tests.json that run-test-plan.ps1 wrote for each lane, and -Previous the file that this script
# wrote in an earlier run (it may be missing). -Output gets the entries of this run, for the next one.
#   NEW            the entry ran before and this test did not fail
#   again          it failed before, too
#   no comparison  the entry did not run before, or there is no earlier file
# It only reports: neither the job nor the release-grade marker depends on it.
param(
    [Parameter(Mandatory)][string]$Current,
    [string]$Previous,
    [Parameter(Mandatory)][string]$Output
)

$ErrorActionPreference = 'Stop'

# An entry that failed without the name of a test (a timeout, no test ran) counts as one failure of that kind.
function Get-Failures($entry) {
    if ($entry.outcome -eq 'passed') { return }
    if (@($entry.failed).Count -gt 0) { return $entry.failed }
    return "(no test named: $($entry.outcome))"
}

$entries = @(Get-ChildItem -LiteralPath $Current -Recurse -File -Filter '*.failed-tests.json' | Sort-Object FullName |
    ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json })
ConvertTo-Json $entries -Depth 4 | Set-Content -LiteralPath $Output

$before = @{}
if ($Previous -and (Test-Path -LiteralPath $Previous)) {
    foreach ($entry in Get-Content -LiteralPath $Previous -Raw | ConvertFrom-Json) {
        # One that the lane had no time for did not run.
        if ($entry.outcome -ne 'skipped') { $before["$($entry.platform) $($entry.entry)"] = @(Get-Failures $entry) }
    }
}

$order = 'NEW', 'no comparison', 'again'
$rows = @(foreach ($entry in $entries | Where-Object mode -eq 'observe') {
    $key = "$($entry.platform) $($entry.entry)"
    foreach ($test in Get-Failures $entry) {
        $state = if (-not $before.ContainsKey($key)) { 'no comparison' } elseif ($before[$key] -ccontains $test) { 'again' } else { 'NEW' }
        [pscustomobject]@{ State = $state; Platform = $entry.platform; Entry = $entry.entry; Test = $test }
    }
}) | Sort-Object { $order.IndexOf($_.State) }, Entry, Test, Platform

$rows = @($rows)
$new = @($rows | Where-Object State -eq 'NEW').Count
$lines = @('### Failed observed tests', '', "$($rows.Count) failed, $new of them new; $($entries.Count) entries reported on $(@($entries.platform | Sort-Object -Unique).Count) platforms.")
if ($before.Count -eq 0) { $lines += 'There is no earlier run to compare with.' }
if ($rows.Count -gt 0) {
    $lines += '', '| | Entry | Platform | Test |', '|---|---|---|---|'
    foreach ($row in $rows) { $lines += "| $($row.State) | $($row.Entry) | $($row.Platform) | $(($row.Test -replace '\s+', ' ').Replace('|', '\|').Replace('<', '&lt;')) |" }
}
$lines | ForEach-Object { Write-Host $_ }
if ($env:GITHUB_STEP_SUMMARY) { $lines | Add-Content -Path $env:GITHUB_STEP_SUMMARY }
if ($new -gt 0) { Write-Host "::warning title=New failures::$new observed tests fail that did not fail in the run before; the summary of this job names them." }