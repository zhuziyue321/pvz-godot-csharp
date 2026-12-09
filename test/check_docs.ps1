#requires -Version 5.1
<#
    Docs consistency check.

        powershell -ExecutionPolicy Bypass -File test/check_docs.ps1

    Catches:
      1. a .gd file left in src/ or test/        (repo red line: GDScript does not live here)
      2. a nav doc that still points at GDScript, or at a src/ test/ path that no
         longer exists. Nav docs = docs/README.md, docs/<module>/README.md,
         docs/rules, docs/verify, docs/arch. These are the pages a reader follows
         before editing code, so a dead path or a .gd ref here fails the gate.
      3. a module doc that is not listed in the module index
      4. memo.md over its own cap (30 active one-line entries)

    Module docs under docs/<module>/ are allowed to keep historical refs
    ("ported from xxx.gd"); their dead paths are counted into module_stale=<n>
    and reported, but do not fail the gate.

    Historical archives (memo folder, parallel-*.md, port.md) are exempt.

    This file is ASCII-only on purpose (PowerShell 5.1 reads BOM-less scripts as ANSI);
    the non-ASCII file and directory names are built from code points.
#>
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot -Parent
$docs = Join-Path $project 'docs'
## modules dir: 模块      memo dir: 备忘
$moduleDirName = [string]::Concat([char]0x6A21, [char]0x5757)
$memoDirName = [string]::Concat([char]0x5907, [char]0x5FD8)
## nav docs: 规范 / 验证 / 架构
$rulesName = [string]::Concat([char]0x89C4, [char]0x8303, '.md')
$verifyName = [string]::Concat([char]0x9A8C, [char]0x8BC1, '.md')
$archName = [string]::Concat([char]0x67B6, [char]0x6784, '.md')
## architecture dir: 架构  + 模组.md / 资源.md
$archDirName = [string]::Concat([char]0x67B6, [char]0x6784)
$archModName = [string]::Concat([char]0x6A21, [char]0x7EC4, '.md')
$archResName = [string]::Concat([char]0x8D44, [char]0x6E90, '.md')
$archDir = Join-Path $docs $archDirName
$moduleDir = Join-Path $docs $moduleDirName
$moduleIndex = Join-Path $moduleDir 'README.md'
$readme = Join-Path $docs 'README.md'
$memo = Join-Path $docs ($memoDirName + '.md')

$failures = @()
$moduleStale = 0
$memoItems = 0

## 1) no .gd files under src/ or test/
$gdFiles = @(Get-ChildItem -LiteralPath (Join-Path $project 'src'), (Join-Path $project 'test') `
        -Recurse -Filter *.gd -File -ErrorAction SilentlyContinue)
foreach ($f in $gdFiles) {
    $failures += ('gd file in repo: {0}' -f $f.FullName)
}

## 2) nav docs: no GDScript refs, every src/ test/ path must exist
##    (scenario.gd is a runtime switch the title screen probes, not a script ref)
$gdAllow = @('test/inject/scenario.gd')
$gdPattern = '(?:src|test)/[A-Za-z0-9_\-/\.]+\.gd(?![A-Za-z0-9_])'
$pathPattern = '(?:src|test)/[A-Za-z0-9_\-/\.]+\.(?:cs|tscn|ps1|json|cfg)'
$navFiles = @()
foreach ($p in @($readme, $moduleIndex, (Join-Path $docs $rulesName),
                 (Join-Path $docs $verifyName), (Join-Path $docs $archName),
                 (Join-Path $archDir $archModName), (Join-Path $archDir $archResName))) {
    if (Test-Path -LiteralPath $p) { $navFiles += $p }
}
foreach ($f in $navFiles) {
    $text = [System.IO.File]::ReadAllText($f)
    foreach ($m in [regex]::Matches($text, $gdPattern)) {
        if ($gdAllow -contains $m.Value) { continue }
        $failures += ('gd ref in nav doc: {0} -> {1}' -f (Split-Path $f -Leaf), $m.Value)
    }
    foreach ($m in [regex]::Matches($text, $pathPattern)) {
        $rel = $m.Value
        if ($rel -match '[*<>]') { continue }
        if (-not (Test-Path -LiteralPath (Join-Path $project ($rel -replace '/', '\')))) {
            $failures += ('missing path in nav doc: {0} -> {1}' -f (Split-Path $f -Leaf), $rel)
        }
    }
}

## 3) every module doc is listed in the module index (module dir README.md)
if (Test-Path -LiteralPath $moduleIndex) {
    $index = [System.IO.File]::ReadAllText($moduleIndex)
    foreach ($doc in @(Get-ChildItem -LiteralPath $moduleDir -Filter *.md -File)) {
        if ($doc.Name -eq 'README.md') { continue }
        if (-not $index.Contains($doc.BaseName)) {
            $failures += ('module doc not in index: {0}.md' -f $doc.BaseName)
        }
    }
} else {
    $failures += 'missing module index: docs/<module>/README.md'
}

## 4) module docs: count dead paths / lingering .gd refs (report only)
if (Test-Path -LiteralPath $moduleDir) {
    foreach ($doc in @(Get-ChildItem -LiteralPath $moduleDir -Filter *.md -File)) {
        $text = [System.IO.File]::ReadAllText($doc.FullName)
        foreach ($m in [regex]::Matches($text, $pathPattern + '|' + $gdPattern)) {
            $rel = $m.Value
            if ($rel -match '[*<>]') { continue }
            if ($gdAllow -contains $rel) { continue }
            if (-not (Test-Path -LiteralPath (Join-Path $project ($rel -replace '/', '\')))) { $moduleStale++ }
        }
    }
}

## 5) memo.md must stay inside its own cap (30 active one-line entries)
if (Test-Path -LiteralPath $memo) {
    $lines = [System.IO.File]::ReadAllLines($memo, [System.Text.Encoding]::UTF8)
    $bar = [char]0xFF5C
    $memoItems = @($lines | Where-Object { $_.StartsWith('- ') -and $_.Contains($bar) }).Count
    if ($memoItems -gt 30) {
        $failures += ('memo over cap: {0} active items (max 30)' -f $memoItems)
    }
}

if (-not (Test-Path -LiteralPath $readme)) {
    $failures += 'missing: docs/README.md'
}

Write-Host ('[docs] gd_files={0}  module_stale={1}  memo_items={2}  failures={3}' -f `
        $gdFiles.Count, $moduleStale, $memoItems, $failures.Count)
if ($failures.Count -gt 0) {
    $failures | ForEach-Object { Write-Host ('  {0}' -f $_) -ForegroundColor Red }
    Write-Host '[docs] result=FAIL'
    exit 1
}
Write-Host '[docs] result=PASS' -ForegroundColor Green
exit 0
