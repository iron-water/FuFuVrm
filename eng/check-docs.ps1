#requires -Version 7.0
<#
.SYNOPSIS
  Check local project documentation offline. Use -PublicOnly in a clean clone.
  This is a structure and publication-boundary check, not a scientific review.
#>
[CmdletBinding()]
param([switch]$PublicOnly)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$issues = [Collections.Generic.List[string]]::new()
$pages = @{}
$edges = @{}
$names = @{}
function Relative([string]$path) { [IO.Path]::GetRelativePath($root, $path).Replace('\', '/') }
function Issue($rule, $file, $message) { $issues.Add("[$rule] ${file}: $message") }

# Also catch private files staged with git add -f. The root package README is public.
$tracked = @(git -C $root -c core.quotepath=false ls-files --cached)
if ($LASTEXITCODE) { throw 'Cannot inspect the Git index.' }
foreach ($file in $tracked) {
    if ($file -ne 'README.md' -and $file -match '^docs/|\.md$') {
        Issue 'privacy' $file 'Private material is in the Git index.'
    }
}
$required = @('README.md')
if (!$PublicOnly) {
    $required += 'AGENTS.md','docs/README.md','docs/user-directives.md','docs/decisions.md',
        'docs/ai-development-guide.md','docs/runtime-baseline.md'
    $required += 'design','operations','research','FOR-HUMANS','HUMAN-FEEDBACK','archive' |
        ForEach-Object { "docs/$_/README.md" }
}
foreach ($file in $required) {
    if (!(Test-Path -LiteralPath (Join-Path $root $file) -PathType Leaf)) {
        Issue 'entry' $file 'Missing entry point.'
    }
}
$files = @(Get-ChildItem -LiteralPath $root -File -Filter '*.md' | Where-Object { !$PublicOnly -or $_.Name -eq 'README.md' })
if (!$PublicOnly -and (Test-Path -LiteralPath "$root/docs")) {
    $files += Get-ChildItem -LiteralPath "$root/docs" -Recurse -File -Filter '*.md'
}
foreach ($file in $files) {
    $key = Relative $file.FullName
    # Imported originals and historical records are immutable; keep their indexes live.
    if ($key -match '^docs/(archive|HUMAN-FEEDBACK)/' -and $file.Name -ne 'README.md') { continue }
    $pages[$key] = $file.FullName
    $edges[$key] = [Collections.Generic.List[string]]::new()
    if ($file.Name -ne 'README.md') {
        if ($names.ContainsKey($file.Name)) { Issue 'dup-name' $key $names[$file.Name] }
        $names[$file.Name] = $key
    }
    $lines = [IO.File]::ReadAllLines($file.FullName)
    if ($key -ne 'README.md') {
        $head = ($lines | Select-Object -First 6) -join "`n"
        $date = [datetime]::MinValue
        if ($head -notmatch '(?m)^date: (\d{4}-\d{2}-\d{2}) *$' -or
            ![datetime]::TryParseExact($Matches[1], 'yyyy-MM-dd', [cultureinfo]::InvariantCulture, 'None', [ref]$date)) {
            Issue 'header' $key 'Expected date: YYYY-MM-DD in first six lines.'
        }
        if ($head -notmatch '(?m)^status: (current|draft|reference|hypothesis|paused|historical) *$') {
            Issue 'header' $key 'Missing or unknown status in first six lines.'
        }
    }
    $fence = $null
    $number = 0
    foreach ($line in $lines) {
        $number++
        if ($fence) {
            if ($line -match "^\s*$fence\s*$") { $fence = $null }
            continue
        }
        if ($line -match '^\s*(`{3,}|~{3,})') { $fence = $Matches[1]; continue }
        # Inline/image links and reference definitions; anchors and remote availability are out of scope.
        $text = $line -replace '`[^`]*`', ''
        foreach ($m in [regex]::Matches($text, '(?:\]\(\s*|^\s*\[[^\]]+\]:\s*)(?:<([^>]+)>|([^\s)]+))')) {
            $url = $m.Groups[1].Value + $m.Groups[2].Value
            if ($url -match '^(https?:|mailto:|#)') { continue }
            $path = [uri]::UnescapeDataString(($url -split '[?#]')[0]).Replace('\', '/')
            $where = "${key}:$number"
            if ([IO.Path]::IsPathRooted($path) -or $path -match '^[a-z]+:') {
                Issue 'links' $where "Absolute target: $url"; continue
            }
            $full = [IO.Path]::GetFullPath($path, $file.DirectoryName)
            $dest = Relative $full
            if ($dest -match '^\.\.(/|$)' -or !(Test-Path -LiteralPath $full)) {
                Issue 'links' $where "Unresolved or outside repository: $url"; continue
            }
            if ($key -eq 'README.md' -and $dest -ne 'README.md' -and $dest -match '^docs(/|$)|\.md$') {
                Issue 'privacy' $where 'Package README must not depend on private documentation.'
            }
            $edges[$key].Add($dest)
        }
    }
}
$seen = @{}
$queue = [Collections.Generic.Queue[string]]::new()
$queue.Enqueue('README.md')
if (!$PublicOnly) { $queue.Enqueue('AGENTS.md') }
while ($queue.Count) {
    $key = $queue.Dequeue()
    if ($seen[$key] -or !$pages.ContainsKey($key)) { continue }
    $seen[$key] = $true
    foreach ($dest in $edges[$key]) { if ($pages.ContainsKey($dest)) { $queue.Enqueue($dest) } }
}
foreach ($key in $pages.Keys) {
    if (!$seen[$key]) { Issue 'orphan' $key 'Not reachable from root entry points.' }
}
if (!$PublicOnly) {
    # Frozen user input is not rewritten to conform to the house Markdown style.
    # Check the original byte hashes instead (sha256sum format, relative to each manifest).
    $inbox = Join-Path $root 'docs/HUMAN-FEEDBACK'
    if (Test-Path -LiteralPath $inbox -PathType Container) {
        foreach ($manifest in Get-ChildItem -LiteralPath $inbox -Filter SHA256SUMS.txt -File -Recurse) {
            $ref = Relative $manifest.FullName
            $entries = [IO.File]::ReadAllLines($manifest.FullName)
            if (!$entries.Count) { Issue 'integrity' $ref 'Empty manifest.' }
            foreach ($entry in $entries) {
                if ($entry -notmatch '^([a-f0-9]{64})  (.+)$') {
                    Issue 'integrity' $ref 'Invalid manifest line.'; continue
                }
                $hash, $name = $Matches[1], $Matches[2]
                if ($name -match '(^|[/\\])\.\.([/\\]|$)|:|^[/\\]') {
                    Issue 'integrity' $ref 'Expected a relative filename inside the snapshot.'; continue
                }
                $source = Join-Path $manifest.DirectoryName $name
                if (!(Test-Path -LiteralPath $source -PathType Leaf) -or
                    (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $hash) {
                    Issue 'integrity' $ref "Missing or modified original: $name"
                }
            }
        }
    }
    foreach ($dir in 'src','samples','tests','eng','.github') {
        if (!(Test-Path -LiteralPath "$root/$dir")) { continue }
        foreach ($file in Get-ChildItem -LiteralPath "$root/$dir" -File -Recurse) {
            if ($file.FullName -eq $PSCommandPath -or $file.Extension -notin '.cs','.ps1','.csproj','.axaml','.yml','.yaml','.props','.targets' -or
                $file.FullName -match '[/\\](bin|obj)[/\\]') { continue }
            foreach ($m in [regex]::Matches([IO.File]::ReadAllText($file.FullName), '(?<![\w/.-])docs[/\\][\w./\\-]+\.md\b')) {
                if (!(Test-Path -LiteralPath (Join-Path $root $m.Value) -PathType Leaf)) {
                    Issue 'coderef' (Relative $file.FullName) $m.Value
                }
            }
        }
    }
}
$issues | Sort-Object | ForEach-Object { Write-Host $_ }
Write-Host "docs: publicOnly=$PublicOnly checked=$($pages.Count) frozen=$($files.Count-$pages.Count) issues=$($issues.Count)"
if ($issues.Count) { exit 1 }
exit 0
