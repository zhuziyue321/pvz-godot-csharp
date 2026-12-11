#requires -Version 5.1
<#
    Resource path case gate.

        powershell -ExecutionPolicy Bypass -File test/check_case.ps1

    Godot logs "Case mismatch opening requested file" whenever a res:// path
    differs in case from the file on disk. On Windows the load still succeeds,
    so the noise hides; on a case-sensitive export target (Linux / Android) it
    is a hard miss. pak/ is read-only (repo red line 10), so references are the
    side that has to match the file names on disk.

    What is checked: every res:// literal in .cs / .tscn / .tres / .scn / .res /
    .godot / .cfg / .json / .gd, plus the path strings embedded in binary
    resources (.scn / .res are Godot binary RSRC files, path bytes are ASCII).

    What is not checked: docs/ (module docs are allowed to keep historical
    references), .import files (Godot-generated, pak/ side), and literally
    absent files (those are a different failure; this gate only catches a
    case-only mismatch, which is the one that silently works on Windows).

    result=PASS with case_mismatches=0 means every reference resolves with the
    exact case stored on disk.

    This file is ASCII-only on purpose (PowerShell 5.1 reads BOM-less scripts as
    ANSI, so non-ASCII text would be garbled).
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

$skipPrefixes = @('.git/', '.godot/', 'obj/', 'docs/')
$textExt = @('.cs', '.tscn', '.tres', '.godot', '.cfg', '.json', '.gd')
$binExt = @('.scn', '.res')

# exact-case set + lowercase fallback, both built from what is really on disk
$exact = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
$folded = New-Object 'System.Collections.Generic.Dictionary[string,string]' ([StringComparer]::Ordinal)

$rootFull = (Resolve-Path -LiteralPath $root).Path
$rootPrefix = $rootFull.Length + 1

$files = @(Get-ChildItem -LiteralPath $rootFull -Recurse -File -Force)
foreach ($f in $files) {
    $rel = $f.FullName.Substring($rootPrefix).Replace('\', '/')
    $skip = $false
    foreach ($p in $skipPrefixes) { if ($rel.StartsWith($p)) { $skip = $true } }
    if ($skip) { continue }
    [void]$exact.Add($rel)
    $low = $rel.ToLowerInvariant()
    if (-not $folded.ContainsKey($low)) { $folded[$low] = $rel }
}

$latin1 = [System.Text.Encoding]::GetEncoding(28591)
$rx = [regex]'res://([A-Za-z0-9_\-\./ %]+)'
$bad = New-Object 'System.Collections.Generic.List[object]'
$scanned = 0

foreach ($f in $files) {
    $rel = $f.FullName.Substring($rootPrefix).Replace('\', '/')
    $skip = $false
    foreach ($p in $skipPrefixes) { if ($rel.StartsWith($p)) { $skip = $true } }
    if ($skip) { continue }
    $ext = $f.Extension.ToLowerInvariant()
    $isText = $textExt -contains $ext
    $isBin = $binExt -contains $ext
    if (-not $isText -and -not $isBin) { continue }

    $scanned++
    if ($isBin) {
        # Latin1 keeps one byte == one char, so indexes line up with the raw bytes
        $text = $latin1.GetString([System.IO.File]::ReadAllBytes($f.FullName))
    } else {
        $text = [System.IO.File]::ReadAllText($f.FullName)
    }

    foreach ($m in $rx.Matches($text)) {
        $ref = $m.Groups[1].Value.TrimEnd('.', ',', ')', ']', ';')
        if ($ref.Length -eq 0) { continue }
        if ($ref.Contains('%') -or $ref.Contains('{') -or $ref.Contains('$')) { continue }
        if ($ref.EndsWith('/')) { continue }
        if ($exact.Contains($ref)) { continue }
        $low = $ref.ToLowerInvariant()
        if (-not $folded.ContainsKey($low)) { continue }
        $bad.Add([pscustomobject]@{ File = $rel; Ref = $ref; Actual = $folded[$low] })
    }
}

Write-Output ("scanned_files=$scanned  case_mismatches=" + $bad.Count)
$n = 0
foreach ($b in $bad) {
    if ($n -ge 40) { Write-Output ("... and " + ($bad.Count - $n) + " more"); break }
    Write-Output ("CASE " + $b.File + "  ref=res://" + $b.Ref + "  disk=res://" + $b.Actual)
    $n++
}

if ($bad.Count -eq 0) {
    Write-Output "result=PASS"
    exit 0
} else {
    Write-Output "result=FAIL"
    Write-Output "case mismatch: reference path case differs from the file on disk (pak/ is read-only - fix the reference side)"
    exit 1
}
