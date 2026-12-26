# Checks the Markdown pages people read (README, CONTRIBUTING, docs/ ...): every table row has as many cells as its header and
# no empty line cuts a table in two, every link to a file, a picture, another wiki page or a heading finds it, and every
# ```json example can be read. A "|" inside a cell has to be written "\|", in `code` too: without it GitHub cuts the row there.
# Links in the panel's own pages (src) to its wiki are checked too. Links to other sites aren't.
# Run from anywhere:  .github/scripts/check-docs.ps1
# Runs on Windows PowerShell 5.1 and PowerShell 7.

$ErrorActionPreference = "Stop"
$repo = (Resolve-Path ([IO.Path]::Combine($PSScriptRoot, "..", ".."))).Path
$site = "https://github.com/nickj609/GameModeManager-WebPanel"
$problems = New-Object Collections.Generic.List[string]
$headings = @{}

function Get-CellCount([string]$row) {
    $inner = $row.Trim() -replace '^\|', '' -replace '(?<!\\)\|$', ''
    return [regex]::Matches($inner, '(?<!\\)\|').Count + 1
}

# The #names GitHub gives a page's headings: small letters, spaces as "-", other marks left out, "-1" on the second of a name
function Get-Anchors([string]$path) {
    if ($headings.ContainsKey($path)) { return $headings[$path] }
    $names = New-Object Collections.Generic.List[string]
    $inFence = $false
    foreach ($line in [IO.File]::ReadAllLines($path)) {
        if ($line -match '^\s*```') { $inFence = -not $inFence; continue }
        if ($inFence -or $line -notmatch '^#{1,6}\s+(.+?)\s*#*$') { continue }
        $text = $Matches[1] -replace '\[([^\]]*)\]\([^)]*\)', '$1'
        $name = ([regex]::Replace($text.ToLowerInvariant(), '[^\p{L}\p{M}\p{N}\p{Pc}\- ]', '')) -replace ' ', '-'
        $unique = $name
        for ($n = 1; $names.Contains($unique); $n++) { $unique = "$name-$n" }
        $names.Add($unique)
    }
    $headings[$path] = $names
    return $names
}

# Null when the link finds its file (and heading), else what's missing. Links to other sites aren't looked at
function Get-LinkProblem([string]$link, [string]$page) {
    $target, $anchor = $link -split '#', 2
    $target = [Uri]::UnescapeDataString($target)
    if ($target.StartsWith("$site/wiki/")) { $file = [IO.Path]::Combine($repo, "docs", "wiki", $target.Substring("$site/wiki/".Length)) }
    elseif ($target.StartsWith("$site/blob/main/")) { $file = Join-Path $repo $target.Substring("$site/blob/main/".Length) }
    elseif ($target.StartsWith("$site/raw/main/")) { $file = Join-Path $repo $target.Substring("$site/raw/main/".Length) }
    elseif ($target -match '^[a-z]+:') { return $null }
    elseif ($target -eq "") { $file = $page }
    else { $file = Join-Path ([IO.Path]::GetDirectoryName($page)) $target }

    # On the wiki a page links to another by its name, without .md
    if (Test-Path -LiteralPath "$file.md") { $file = "$file.md" }
    if (-not (Test-Path -LiteralPath $file)) { return "no file for the link $link" }
    if ($anchor -and $file -like "*.md" -and -not (Get-Anchors (Resolve-Path -LiteralPath $file).Path).Contains([Uri]::UnescapeDataString($anchor))) { return "no heading for the link $link" }
    return $null
}

$pages = @(Get-ChildItem $repo -Filter *.md) + @(Get-ChildItem (Join-Path $repo "docs") -Filter *.md -Recurse)
$tables = 0; $links = 0; $examples = 0
foreach ($page in $pages) {
    $name = $page.FullName.Substring($repo.Length + 1).Replace('\', '/')
    $lines = @([IO.File]::ReadAllLines($page.FullName))
    $fence = $null; $json = $null; $cells = 0
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        if ($line -match '^\s*```(\w*)') {
            if ($null -eq $fence) {
                $fence = $Matches[1]
                $json = if ($fence -eq "json") { New-Object Text.StringBuilder } else { $null }
            }
            else {
                if ($null -ne $json) {
                    # A part of a file ("Panel": { ... }) counts too
                    $examples++
                    $text = $json.ToString().Trim().TrimEnd(',')
                    if (-not $text.StartsWith("{") -and -not $text.StartsWith("[")) { $text = "{ $text }" }
                    try { [void]($text | ConvertFrom-Json) }
                    catch { $problems.Add("${name}:$($i + 1): the json example above can't be read: $($_.Exception.Message)") }
                }
                $fence = $null; $json = $null
            }
            continue
        }
        if ($null -ne $fence) {
            if ($null -ne $json) { [void]$json.AppendLine($line) }
            continue
        }

        # A table starts at a header row with a |---| row under it
        if ($line -match '^\s*\|') {
            if ($cells -eq 0 -and $i + 1 -lt $lines.Count -and $lines[$i + 1] -match '^\s*\|[\s:|-]+$') { $cells = Get-CellCount $line; $tables++ }
            elseif ($cells -gt 0 -and (Get-CellCount $line) -ne $cells) { $problems.Add("${name}:$($i + 1): $(Get-CellCount $line) cells, the table has $cells`: $($line.Substring(0, [Math]::Min(90, $line.Length)))") }
            # No table above it: an empty line cut the table in two, and GitHub shows the rest as plain text. Said once
            elseif ($cells -eq 0) { $problems.Add("${name}:$($i + 1): a table row without a table, is there an empty line above it? $($line.Substring(0, [Math]::Min(90, $line.Length)))"); $cells = Get-CellCount $line }
        }
        else { $cells = 0 }

        # Links and pictures. A link in `code` is an example
        $text = [regex]::Replace($line, '`[^`]*`', '')
        foreach ($link in [regex]::Matches($text, '\]\(<?([^()\s<>]*(?:\([^()]*\)[^()\s<>]*)*)>?\)')) {
            $links++
            $problem = Get-LinkProblem $link.Groups[1].Value $page.FullName
            if ($problem) { $problems.Add("${name}:$($i + 1): $problem") }
        }
    }
}

foreach ($file in Get-ChildItem ([IO.Path]::Combine($repo, "src", "GmmPanel")) -Recurse -Include *.cshtml, *.cs | Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }) {
    foreach ($link in [regex]::Matches([IO.File]::ReadAllText($file.FullName), [regex]::Escape("$site/wiki/") + '[^\s"''<>{}]+')) {
        $links++
        $problem = Get-LinkProblem $link.Value $file.FullName
        if ($problem) { $problems.Add("$($file.FullName.Substring($repo.Length + 1).Replace('\', '/')): $problem") }
    }
}

Write-Host "Docs checked: $($pages.Count) pages, $tables tables, $links links, $examples json examples"
if ($problems.Count -gt 0) {
    $problems | ForEach-Object { Write-Host "  $_" }
    exit 1
}
Write-Host "All good."
