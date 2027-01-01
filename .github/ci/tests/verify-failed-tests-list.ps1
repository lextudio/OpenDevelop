<#
  The list of failed observed tests (list-failed-tests.ps1): what it calls new, again and not comparable, and that run-test-plan.ps1 finds
  the names of the failed tests in a TRX file. The function is taken out of that script, which cannot be imported.
#>
$ErrorActionPreference = 'Stop'
$ci = Join-Path $PSScriptRoot '..'
$ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $ci 'run-test-plan.ps1'), [ref]$null, [ref]$null)
$function = $ast.Find({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Get-FailedTests' }, $true)
. ([scriptblock]::Create($function.Extent.Text))

$tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('od-failed-tests-' + [guid]::NewGuid())
New-Item -ItemType Directory -Path (Join-Path $tmp 'now/a'), (Join-Path $tmp 'now/b') | Out-Null
$savedSummary = $env:GITHUB_STEP_SUMMARY
function Assert-Equal($expected, $actual, [string]$what) {
    if (($expected -join "`n") -cne ($actual -join "`n")) { throw "${what}:`n$($actual -join "`n")`nexpected:`n$($expected -join "`n")" }
}
function Entry($platform, $entry, $outcome, $failed = @(), $mode = 'observe') {
    [pscustomobject]@{ platform = $platform; entry = $entry; mode = $mode; outcome = $outcome; note = ''; failed = @($failed) }
}
try {
    $trx = Join-Path $tmp 'x.trx'
    '<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results>' +
        '<UnitTestResult testName="T.B(text: &quot;a|b&quot;)" outcome="Failed" /><UnitTestResult testName="T.Good" outcome="Passed" />' +
        '<UnitTestResult testName="T.A" outcome="Failed" /><UnitTestResult testName="T.Left" outcome="NotExecuted" /></Results></TestRun>' | Set-Content -LiteralPath $trx
    Assert-Equal @('T.A', 'T.B(text: "a|b")') @(Get-FailedTests $trx) 'The failed tests of a TRX file'
    Set-Content -LiteralPath $trx -Value '<TestRun><Results>'
    Assert-Equal @() @(Get-FailedTests $trx) 'A TRX file that was cut off'
    Assert-Equal @() @(Get-FailedTests (Join-Path $tmp 'none.trx')) 'No TRX file'

    $previous = Join-Path $tmp 'previous.json'
    ConvertTo-Json -Depth 4 @(
        (Entry 'linux-x64' 'base' 'failed' 'T.Old', 'T.Repaired'), (Entry 'linux-arm64' 'base' 'passed'), (Entry 'linux-x64' 'late' 'skipped'),
        (Entry 'linux-x64' 'hangs' 'timeout'), (Entry 'windows-x64' 'hangs' 'passed')) | Set-Content -LiteralPath $previous
    # Two lanes, one of them with a single entry.
    ConvertTo-Json -Depth 4 @(
        (Entry 'linux-x64' 'base' 'failed' 'T.Old', 'T.B(text: "a|b")'), (Entry 'linux-arm64' 'base' 'failed' 'T.Old'), (Entry 'linux-x64' 'late' 'failed' 'T.Late'),
        (Entry 'linux-x64' 'hangs' 'timeout'), (Entry 'windows-x64' 'hangs' 'timeout'), (Entry 'linux-x64' 'must' 'failed' 'T.Required' 'required')
    ) | Set-Content -LiteralPath (Join-Path $tmp 'now/a/unit.failed-tests.json')
    ConvertTo-Json -Depth 4 @(, (Entry 'linux-x64' 'good' 'passed')) | Set-Content -LiteralPath (Join-Path $tmp 'now/b/unit.failed-tests.json')

    function Get-List([string]$before) {
        $env:GITHUB_STEP_SUMMARY = Join-Path $tmp 'summary.md'
        Remove-Item -LiteralPath $env:GITHUB_STEP_SUMMARY -ErrorAction SilentlyContinue
        $script:log = & (Join-Path $ci 'list-failed-tests.ps1') -Current (Join-Path $tmp 'now') -Previous $before -Output (Join-Path $tmp 'out.json') 6>&1 | ForEach-Object { "$_" }
        Get-Content -LiteralPath $env:GITHUB_STEP_SUMMARY
    }
    $list = @(Get-List $previous)
    Assert-Equal @('6 failed, 3 of them new; 7 entries reported on 3 platforms.') $list[2] 'The counts'
    Assert-Equal @(
        '| NEW | base | linux-x64 | T.B(text: "a\|b") |', '| NEW | base | linux-arm64 | T.Old |', '| NEW | hangs | windows-x64 | (no test named: timeout) |',
        '| no comparison | late | linux-x64 | T.Late |',
        '| again | base | linux-x64 | T.Old |', '| again | hangs | linux-x64 | (no test named: timeout) |') @($list | Select-Object -Skip 6) 'The list'
    if (-not ($log -match '^::warning title=New failures::3 ')) { throw 'New failures must give a warning.' }

    # What one run writes is what the next one compares with: the same failures are not new then.
    Copy-Item -LiteralPath (Join-Path $tmp 'out.json') -Destination $previous
    $list = @(Get-List $previous)
    Assert-Equal @('6 failed, 0 of them new; 7 entries reported on 3 platforms.') $list[2] 'The counts of the same run again'
    if ($log -match '^::warning') { throw 'Without a new failure there must be no warning.' }

    $list = @(Get-List (Join-Path $tmp 'none.json'))
    Assert-Equal 'There is no earlier run to compare with.' $list[3] 'Without an earlier run'
    if (@($list -match '^\| no comparison \|').Count -ne 6) { throw 'Without an earlier run nothing can be called new.' }
    Write-Host 'The list of failed observed tests names what is new.'
}
finally {
    $env:GITHUB_STEP_SUMMARY = $savedSummary
    Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
}