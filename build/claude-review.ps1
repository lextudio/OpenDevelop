<#
  Claude Code fallback reviewer. Mirrors the repository's OpenCode review artifact layout for
  environments where OpenCode is unavailable. The reviewer is read-only; Commit only runs after
  a saved CLAUDE_VERDICT: APPROVED for the exact staged tree.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidateSet('Launch','Read','Commit')] [string] $Action,
    [Parameter(Mandatory)] [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._-]*$')] [string] $Name,
    [string] $Directory = '.',
    [string] $PromptFile,
    [string] $Model = 'sonnet',
    [ValidateSet('low','medium','high')] [string] $Effort = 'low'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$directoryPath = if ([IO.Path]::IsPathRooted($Directory)) { $Directory } else { Join-Path $root $Directory }
$target = (Resolve-Path -LiteralPath $directoryPath).Path
$work = Join-Path $root 'tmp/opencode'; New-Item -ItemType Directory -Force -Path $work | Out-Null
function A([string]$suffix) { Join-Path $work "$Name$suffix" }
function Invoke-Git([string[]]$gitArgs) { $o = & git -C $target @gitArgs 2>&1; if ($LASTEXITCODE) { throw ($o | Out-String) }; ($o | Out-String).Trim() }
function Tree { $null = Invoke-Git @('diff','--cached','--check'); if (-not (Invoke-Git @('diff','--cached','--name-only'))) { throw 'Nothing is staged.' }; Invoke-Git @('write-tree') }
switch ($Action) {
 'Launch' {
   $prompt = if ($PromptFile) { $PromptFile } else { A '-prompt.txt' }
   if (-not (Test-Path $prompt)) { throw "Write the review prompt first: $prompt" }
   $tree = Tree; Set-Content -Path (A '-tree.txt') -Value $tree
   foreach ($suffix in @('-review.txt','-review.log','-approved-tree.txt','-message.txt')) { Remove-Item -LiteralPath (A $suffix) -Force -ErrorAction SilentlyContinue }
   $text = Get-Content -Raw $prompt
   $claudeArgs = @('--model',$Model,'--effort',$Effort,'--print','--permission-mode','dontAsk','--allowed-tools','Bash(git diff *),Bash(git status *),Bash(git show *),Bash(git log *),Bash(git write-tree)','--output-format','text',$text)
   Push-Location $target; try { & claude @claudeArgs 1> (A '-review.txt') 2> (A '-review.log'); $claudeExit = $LASTEXITCODE } finally { Pop-Location }
   if ($claudeExit) { exit $claudeExit }; Write-Output "Claude review saved to $(A '-review.txt')"
 }
 'Read' {
   $tree = Tree; $launchTree = (Get-Content -Raw -Path (A '-tree.txt') -ErrorAction Stop).Trim(); if ($tree -ne $launchTree) { throw "Staged tree changed since Launch ($launchTree -> $tree)." }
   $review = A '-review.txt'; if (-not (Test-Path $review)) { throw "Review output missing: $review" }
   $text = Get-Content -Raw $review
   $lines = @($text -split "`r?`n" | Where-Object { $_.Trim() }); $verdicts = @($lines | Where-Object { $_ -match '^CLAUDE_VERDICT:\s+(APPROVED|CHANGES_REQUESTED)\s*$' }); if ($verdicts.Count -ne 1 -or $lines[-1] -ne $verdicts[0]) { throw 'Review must end with exactly one terminal Claude verdict.' }
   if ($verdicts[0] -match 'CHANGES_REQUESTED') { Write-Output $text; exit 2 }
   if ($text -notmatch 'COMMIT_MESSAGE_BEGIN(?s:.*?)COMMIT_MESSAGE_END') { throw 'Approved review has no commit message block.' }
   Set-Content -Path (A '-approved-tree.txt') -Value $tree; Write-Output $text
 }
 'Commit' {
   $tree = Tree; if ((Get-Content -Path (A '-approved-tree.txt') -Raw -ErrorAction Stop).Trim() -ne $tree) { throw 'Staged tree changed after approval.' }
   $review = Get-Content -Raw (A '-review.txt'); $m = [regex]::Match($review,'COMMIT_MESSAGE_BEGIN\s*(?<m>.*?)\s*COMMIT_MESSAGE_END',[Text.RegularExpressions.RegexOptions]::Singleline)
   if (-not $m.Success) { throw 'Commit message block missing.' }; Set-Content -Path (A '-message.txt') -Value (($m.Groups['m'].Value.Trim()) + "`n")
   & git -C $target commit -F (A '-message.txt'); if ($LASTEXITCODE) { exit $LASTEXITCODE }; if ((Invoke-Git @('rev-parse','HEAD^{tree}')) -ne $tree) { throw 'Committed tree does not match the reviewed tree.' }; git -C $target status --short
 }
}
