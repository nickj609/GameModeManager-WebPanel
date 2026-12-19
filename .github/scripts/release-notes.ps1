# Writes the panel's release notes, in GameModeManager's format: ## Features / ## Bug Fixes / ## Misc, then Full Changelog.
# Where they come from, first that exists:
#   1. docs/release-notes-<version>.md: notes written by hand for a big release (its "## " sections, as they are)
#   2. the pull requests merged since the last release: their "## Features" / "## Bug Fixes" / "## Misc" sections from the
#      template, gathered under one heading each. A pull request without them adds its title: under Bug Fixes when it starts
#      with Fix or Security, else under Features
#   3. the commit subjects since the last release (a release without pull requests, like a runtime patch: none at all)
# The release step adds the downloads and the runtime under these.
# Preview locally: .github\scripts\release-notes.ps1 -Version 1.3.0 -PreviousTag v1.2.0

param(
    [Parameter(Mandatory)][string]$Version,
    [string]$Repo = "nickj609/GameModeManager-WebPanel",
    [string]$Sha = "HEAD",
    [string]$PreviousTag,
    [string]$OutFile
)

$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$headings = @("Features", "Bug Fixes", "Misc")

# $null when gh isn't signed in or the request fails
function Get-GitHubJson([string]$Endpoint) {
    $previous = [Console]::OutputEncoding
    [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
    try {
        $text = & gh api $Endpoint 2>$null
        if ($LASTEXITCODE -ne 0 -or -not $text) { return $null }
        return (($text -join "`n") | ConvertFrom-Json)
    }
    catch { return $null }
    finally { [Console]::OutputEncoding = $previous }
}

# The bullets under each of the template's headings in a pull request's description; other headings (Checked) are left out
function Get-Sections([string]$Body) {
    $found = [ordered]@{}
    $Body = [regex]::Replace($Body, '(?s)<!--.*?-->', '').Replace("`r`n", "`n")
    foreach ($match in [regex]::Matches("$Body`n", '(?ms)^## ([^\n]+)\n(.*?)(?=^## |\z)')) {
        $name = $match.Groups[1].Value.Trim()
        $text = $match.Groups[2].Value.Trim()
        # Lines about the pull request itself ("No release: merging only updates the wiki") aren't changes
        $text = (($text -split "`n") | Where-Object { $_ -notmatch '^\s*-\s*No release\b' }) -join "`n"
        $text = $text.Trim()
        if ($headings -contains $name -and $text) { $found[$name] = $text }
    }
    return $found
}

$sha = (& git -C $repoRoot rev-parse $Sha).Trim()
if (-not $PreviousTag) {
    $PreviousTag = & gh release view --repo $Repo --json tagName --jq .tagName
    if ($LASTEXITCODE -ne 0 -or -not $PreviousTag) { throw "Could not read the latest release; pass -PreviousTag" }
}

$notes = ""
$handWritten = Join-Path $repoRoot "docs/release-notes-$Version.md"
if (Test-Path $handWritten) {
    $notes = (Get-Content $handWritten -Raw -Encoding UTF8).Replace("`r`n", "`n").Trim()
}
else {
    $groups = [ordered]@{}
    foreach ($name in $headings) { $groups[$name] = New-Object System.Collections.Generic.List[string] }

    # The pull requests behind the commits since the last release, oldest first, each once
    $compare = Get-GitHubJson "repos/$Repo/compare/$PreviousTag...$sha"
    $commits = if ($compare) { @($compare.commits) } else { @() }
    $pulls = [ordered]@{}
    foreach ($commit in $commits) {
        foreach ($pull in @(Get-GitHubJson "repos/$Repo/commits/$($commit.sha)/pulls")) {
            if ($pull -and $pull.merged_at -and -not $pulls.Contains([string]$pull.number)) { $pulls[[string]$pull.number] = $pull }
        }
    }

    foreach ($pull in $pulls.Values) {
        $sections = Get-Sections ([string]$pull.body)
        if ($sections.Count -gt 0) {
            foreach ($name in $sections.Keys) { $groups[$name].Add($sections[$name]) }
        }
        else {
            $name = if ($pull.title -match '^\s*(Fix|Fixes|Fixed|Security)\b') { "Bug Fixes" } else { "Features" }
            $groups[$name].Add("- $($pull.title.Trim()) (#$($pull.number))")
        }
    }

    # No pull requests: the commit subjects
    if ($pulls.Count -eq 0) {
        $subjects = if ($compare) { $commits | ForEach-Object { ($_.commit.message -split "`n")[0] } }
                    else { & git -C $repoRoot log "$PreviousTag..$sha" --no-merges --reverse --format="%s" }
        foreach ($subject in @($subjects)) {
            if (-not $subject) { continue }
            $name = if ($subject -match '^\s*(fix|fixes|fixed|security)\b') { "Bug Fixes" } else { "Misc" }
            $groups[$name].Add("- $($subject.Trim())")
        }
    }

    # Each line once: two pull requests can say the same thing ("Docs: README ...")
    $parts = foreach ($name in $headings) {
        $lines = @(($groups[$name] -join "`n") -split "`n" | Where-Object { $_.Trim() } | Select-Object -Unique)
        if ($lines.Count -gt 0) { "## $name`n$($lines -join "`n")" }
    }
    $notes = ($parts -join "`n`n").Trim()
}

if ($notes) { $notes += "`n`n" }
$notes += "**Full Changelog**: https://github.com/$Repo/compare/$PreviousTag...v$Version"

if ($OutFile) { [System.IO.File]::WriteAllText($OutFile, "$notes`n", (New-Object System.Text.UTF8Encoding $false)) }
else { $notes }
