#requires -Version 5.1
<#
    Event-name drift check (C# era).

        powershell -ExecutionPolicy Bypass -File test/check_events.ps1

    Gate: every `public static readonly StringName XXX = "namespace.action";` in
    src/core/mod/CoreEvents.cs must be mentioned in docs/architecture (§4), and every key
    in the `SCHEMA` table must be a real event constant. Catches "documented 6 scenes,
    code has 7" style drift.

    Runtime behaviour is covered by test/event_bus_probe.tscn (port of the old GDScript
    probe): godot --headless --path . res://test/event_bus_probe.tscn

    This file is ASCII-only on purpose (PowerShell 5.1 reads BOM-less scripts as ANSI).
#>
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot -Parent
$coreEvents = Join-Path $project 'src/core/mod/CoreEvents.cs'
## docs/<architecture>.md: build the non-ASCII filename from code points so this
## script stays ASCII-only (PowerShell 5.1 reads BOM-less files as ANSI).
$archName = [string]::Concat([char]0x67B6, [char]0x6784, '.md')
$archDoc = Join-Path (Join-Path $project 'docs') $archName

if (-not (Test-Path -LiteralPath $coreEvents)) {
    Write-Host ('[events] missing: {0}' -f $coreEvents) -ForegroundColor Red
    Write-Host '[events] result=FAIL'
    exit 1
}
if (-not (Test-Path -LiteralPath $archDoc)) {
    Write-Host ('[events] missing: {0}' -f $archDoc) -ForegroundColor Red
    Write-Host '[events] result=FAIL'
    exit 1
}

$source = [System.IO.File]::ReadAllText($coreEvents)
$doc = [System.IO.File]::ReadAllText($archDoc)

## public static readonly StringName NAME = "event.name";
## (result keys such as KEY_IGNORED / KEY_FOUND have no dot and are skipped here)
$events = @{}
foreach ($m in [regex]::Matches($source, '(?m)public static readonly StringName [A-Z0-9_]+\s*=\s*"([a-z0-9_]+\.[a-z0-9_.]+)"')) {
    $events[$m.Groups[1].Value] = $true
}

## SCHEMA keys: lines like `{ "battle.plant_placing", new Array { ... } },`
## (also accepts `new Godot.Collections.Array` if the table is ever widened)
$schema = @{}
foreach ($m in [regex]::Matches($source, '(?m)^\s*\{\s*"([a-z0-9_.]+)"\s*,\s*new (?:Godot\.Collections\.)?Array')) {
    $schema[$m.Groups[1].Value] = $true
}

$missingInDoc = @()
foreach ($name in $events.Keys) {
    if (-not $doc.Contains($name)) {
        $missingInDoc += $name
    }
}

$schemaNotEvent = @()
foreach ($name in $schema.Keys) {
    if (-not $events.ContainsKey($name)) {
        $schemaNotEvent += $name
    }
}

Write-Host ('[events] constants        : {0}' -f $events.Count)
Write-Host ('[events] schema entries   : {0}' -f $schema.Count)
Write-Host ('[events] missing in docs  : {0}' -f $missingInDoc.Count)
Write-Host ('[events] schema not event : {0}' -f $schemaNotEvent.Count)

$failed = $false
if ($missingInDoc.Count -gt 0) {
    $failed = $true
    Write-Host '---- NOT DOCUMENTED (docs/architecture) ----' -ForegroundColor Red
    $missingInDoc | Sort-Object | ForEach-Object { Write-Host ('  {0}' -f $_) -ForegroundColor Red }
}
if ($schemaNotEvent.Count -gt 0) {
    $failed = $true
    Write-Host '---- SCHEMA KEY HAS NO CONSTANT ----' -ForegroundColor Red
    $schemaNotEvent | Sort-Object | ForEach-Object { Write-Host ('  {0}' -f $_) -ForegroundColor Red }
}

if ($failed) {
    Write-Host '[events] result=FAIL'
    exit 1
}

Write-Host '[events] result=PASS' -ForegroundColor Green
exit 0
