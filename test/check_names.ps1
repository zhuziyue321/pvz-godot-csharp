#requires -Version 5.1
<#
    Duplicate top-level C# class-name check (parallel-work gate).

        powershell -ExecutionPolicy Bypass -File test/check_names.ps1

    Two agents can each create a class with the same name in different folders and
    both build fine alone; the collision only shows up when both land. The check
    runs in about a second, so run it before starting and once in the handoff.

    Scope: top-level classes only (column 0). This repo uses file-scoped
    namespaces ("namespace Pvz;"), so nested helper classes are indented and are
    counted together with their outer class - which is what we want.

    This file is ASCII-only on purpose (PowerShell 5.1 reads BOM-less scripts as ANSI).
#>
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot -Parent

$skipDir = '\\(\.godot|obj|bin|\.git)\\'
$files = @(Get-ChildItem -LiteralPath $project -Recurse -Filter *.cs -File |
        Where-Object { $_.FullName -notmatch $skipDir })

$decls = @()
foreach ($f in $files) {
    $text = [System.IO.File]::ReadAllText($f.FullName)
    $ns = ''
    if ($text -match '(?m)^namespace\s+([A-Za-z0-9_.]+)\s*;') { $ns = $Matches[1] }
    $rel = $f.FullName.Substring($project.Length + 1)
    foreach ($m in [regex]::Matches($text, '(?m)^(?:public\s+|internal\s+)?(?:static\s+|sealed\s+|abstract\s+|partial\s+)*class\s+([A-Za-z_][A-Za-z0-9_]*)')) {
        $decls += [pscustomobject]@{ Namespace = $ns; Name = $m.Groups[1].Value; File = $rel }
    }
}

$dups = @($decls | Group-Object { '{0}|{1}' -f $_.Namespace, $_.Name } | Where-Object { $_.Count -gt 1 })

Write-Host ('[names] cs_files={0}  classes={1}  duplicates={2}' -f $files.Count, $decls.Count, $dups.Count)
if ($dups.Count -gt 0) {
    foreach ($g in $dups) {
        Write-Host ('  duplicate: {0}' -f $g.Name) -ForegroundColor Red
        $g.Group | ForEach-Object { Write-Host ('    {0}' -f $_.File) }
    }
    Write-Host '[names] result=FAIL'
    exit 1
}
Write-Host '[names] result=PASS' -ForegroundColor Green
exit 0
