#requires -Version 7
<#
.SYNOPSIS
    Renders the notes of a release from .github/release-notes.template.md.

.DESCRIPTION
    The published releases (v5.6.0 onward) share one body: a downloads badge, "Changes since <previous>" with a few
    hand-written bullets, the Highlight and Known issues boilerplate, and a Full Changelog link. The boilerplate lives in
    the template; this script fills in the rest.

    The bullets come from doc/releases/<tag>.md when it exists (write them there before tagging). Otherwise the bullets
    GitHub generates for the range are used, and when there are none, a TODO line, so a draft never looks finished when it
    is not. The previous version of a final tag is the highest final tag below it; a release candidate compares with the highest tag below it, candidates included.
    A notes file may name another one in its first line: <!-- since: v5.1-archival SharpDevelop 5.1 --> (tag, then its name).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Tag,
    [string]$Repo = $env:GITHUB_REPOSITORY,
    [string]$Output = 'release-notes.md',
    [string]$TemplatePath = (Join-Path $PSScriptRoot '../release-notes.template.md'),
    [string]$NotesDirectory = 'doc/releases'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($Tag -notmatch '^v(\d+)\.(\d+)\.(\d+)(-[0-9A-Za-z.-]+)?$') { throw "Tag '$Tag' is not vMAJOR.MINOR.PATCH[-suffix]." }
$current = [version]"$($Matches[1]).$($Matches[2]).$($Matches[3])"
$candidate = [bool]$Matches[4]

# A final tag compares with the highest final tag below it. A release candidate compares with the highest tag below it,
# candidates included (v6.0.0-rc2 -> v6.0.0-rc1), ordered by version, then a suffix after the final tag of the same
# version, then the suffix's own natural order.
$currentSuffix = $Matches[4]
function Get-TagOrder([string]$name) {
    if ($name -notmatch '^v(\d+)\.(\d+)\.(\d+)(-[0-9A-Za-z.-]+)?$') { return $null }
    [pscustomobject]@{ Name = $name; Version = [version]"$($Matches[1]).$($Matches[2]).$($Matches[3])"; Suffix = $Matches[4] }
}
function Test-Below($candidate, $version, $suffix) {
    if ($candidate.Version -ne $version) { return $candidate.Version -lt $version }
    if (-not $suffix) { return [bool]$candidate.Suffix }
    if (-not $candidate.Suffix) { return $false }
    return [string]::Compare($candidate.Suffix.PadLeft(40), $suffix.PadLeft(40), [StringComparison]::OrdinalIgnoreCase) -lt 0
}
$previous = git tag --list 'v*' |
    ForEach-Object { Get-TagOrder $_ } |
    Where-Object { $_ } |
    Where-Object { $candidate -or -not $_.Suffix } |
    Where-Object { Test-Below $_ $current $currentSuffix } |
    Sort-Object { $_.Version }, { if ($_.Suffix) { 0 } else { 1 } }, { "$($_.Suffix)".PadLeft(40) } -Descending |
    ForEach-Object { $_.Name } |
    Select-Object -First 1

$notesFile = Join-Path $NotesDirectory "$Tag.md"
$source = 'placeholder'
$previousName = $previous
$bullets = ''
if (Test-Path $notesFile) {
    $bullets = (Get-Content $notesFile -Raw).Trim()
    $source = 'file'
    if ($bullets -match '^<!-- since: (\S+) (.+?) -->\s*') {
        $previous = $Matches[1]
        $previousName = $Matches[2]
        $bullets = $bullets.Substring($Matches[0].Length)
        git rev-parse --verify --quiet "refs/tags/$previous" | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "$notesFile compares with the tag '$previous', which does not exist." }
    }
}
elseif ($previous -and $Repo) {
    $generated = gh api -X POST "repos/$Repo/releases/generate-notes" -f tag_name=$Tag -f previous_tag_name=$previous --jq .body
    if ($LASTEXITCODE -eq 0) {
        $lines = @($generated -split "`n" | Where-Object { $_ -match '^\* ' })
        if ($lines.Count -gt 0) { $bullets = $lines -join "`n"; $source = 'generated' }
    }
}
if (-not $bullets) {
    $since = if ($previous) { " since $previous" } else { '' }
    $bullets = "* TODO: describe what changed$since. This draft was not published automatically; edit it, then publish. (Next time, write the bullets in $notesFile before tagging.)"
}

$heading = if ($previous) { "## Changes since $previousName" } else { '## Changes' }
$changelog = if ($previous) { "**Full Changelog**: https://github.com/$Repo/compare/$previous...$Tag" } else { '' }

$body = (Get-Content $TemplatePath -Raw).
    Replace('{{REPO_LOWER}}', ($Repo ?? '').ToLowerInvariant()).
    Replace('{{TAG}}', $Tag).
    Replace('{{CHANGES_HEADING}}', $heading).
    Replace('{{CHANGES}}', $bullets).
    Replace('{{FULL_CHANGELOG}}', $changelog)
if ($body -match '\{\{[A-Z_]+\}\}') { throw "The template still has an unfilled placeholder: $($Matches[0])" }
Set-Content -Path $Output -Value $body.TrimEnd() -Encoding utf8NoBOM

Write-Host "notes: $Output  tag=$Tag  previous=$previous  bullets=$source"
if ($env:GITHUB_OUTPUT) {
    "previous=$previous" | Add-Content $env:GITHUB_OUTPUT
    "bullets=$source" | Add-Content $env:GITHUB_OUTPUT
}
