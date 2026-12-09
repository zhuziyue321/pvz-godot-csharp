#requires -Version 5.1
<#
    Docs consistency check.

        powershell -ExecutionPolicy Bypass -File test/check_docs.ps1

    Catches the three drifts that actually bit us:
      1. a .gd file left in src/ or test/      (repo red line: GDScript does not live here)
      2. docs still pointing at a deleted mod-layer / probe .gd script
         (test/event_bus_probe.tscn once pointed at test/event_bus_probe.gd;
          test/check_events.ps1 once read src/core/mod/core_events.gd)
      3. a module doc that is not listed in docs/README.md (agents cannot find it)

    Historical archives (docs/memo/, docs/parallel-*.md, docs/port.md) are exempt:
    they describe the GDScript era on purpose.

    This file is ASCII-only on purpose (PowerShell 5.1 reads BOM-less scripts as ANSI);
    the two non-ASCII directory names are built from code points.
#>
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot -Parent
$docs = Join-Path $project 'docs'
## modules dir: 模块
$moduleDirName = [string]::Concat([char]0x6A21, [char]0x5757)
## memo dir: 备忘
$memoDirName = [string]::Concat([char]0x5907, [char]0x5FD8)
$moduleDir = Join-Path $docs $moduleDirName
$readme = Join-Path $docs 'README.md'

$failures = @()

## 1) no .gd files under src/ or test/
$gdFiles = @(Get-ChildItem -LiteralPath (Join-Path $project 'src'), (Join-Path $project 'test') `
        -Recurse -Filter *.gd -File -ErrorAction SilentlyContinue)
foreach ($f in $gdFiles) {
    $failures += ('gd file in repo: {0}' -f $f.FullName)
}

## 2) current docs must not reference deleted mod-layer / probe scripts
$stalePattern = '(?:src/core/mod/[A-Za-z0-9_]+|test/[A-Za-z0-9_]+)\.gd'
$docFiles = @(Get-ChildItem -LiteralPath $docs -Recurse -Filter *.md -File)
## archive name prefixes: 并行 (parallel) / 移植 (port)
$parallelPrefix = [string]::Concat([char]0x5E76, [char]0x884C)
$portPrefix = [string]::Concat([char]0x79FB, [char]0x690D)
foreach ($doc in $docFiles) {
    if ($doc.FullName -match ('\\' + [regex]::Escape($memoDirName) + '\\')) { continue }
    if ($doc.Name.StartsWith($parallelPrefix)) { continue }
    if ($doc.Name.StartsWith($portPrefix)) { continue }
    $text = [System.IO.File]::ReadAllText($doc.FullName)
    foreach ($m in [regex]::Matches($text, $stalePattern)) {
        $failures += ('stale script ref: {0} -> {1}' -f $doc.Name, $m.Value)
    }
}

## 3) every module doc is listed in docs/README.md
if (Test-Path -LiteralPath $readme) {
    $index = [System.IO.File]::ReadAllText($readme)
    foreach ($doc in @(Get-ChildItem -LiteralPath $moduleDir -Filter *.md -File)) {
        if (-not $index.Contains($doc.BaseName)) {
            $failures += ('module doc not in index: {0}.md' -f $doc.BaseName)
        }
    }
} else {
    $failures += 'missing: docs/README.md'
}

Write-Host ('[docs] gd_files={0}  stale_refs={1}  failures={2}' -f $gdFiles.Count, ($failures.Count - $gdFiles.Count), $failures.Count)
if ($failures.Count -gt 0) {
    $failures | ForEach-Object { Write-Host ('  {0}' -f $_) -ForegroundColor Red }
    Write-Host '[docs] result=FAIL'
    exit 1
}

Write-Host '[docs] result=PASS' -ForegroundColor Green
exit 0
