#requires -Version 5.1
<#
    Event-bus runtime probe gate (needs the C# project built).

        powershell -ExecutionPolicy Bypass -File test/check_event_probe.ps1
        powershell -ExecutionPolicy Bypass -File test/check_event_probe.ps1 -NoImport

    Runs test/event_bus_probe.tscn headless and requires `events_probe failures=0`
    plus exit code 0. This is the runtime half of the event-contract check:
      · test/check_events.ps1  -> names vs docs vs SCHEMA (static)
      · this script            -> priority / cancel / snapshot / owner / guard /
                                  exception isolation / deferred / stats / typed
                                  payload / SCHEMA types (runtime)

    Build first (`test/check_csharp.ps1`); the scene lives in the project assembly.
    This file is ASCII-only on purpose (PowerShell 5.1 reads BOM-less scripts as ANSI).
#>
param(
    [switch]$NoImport
)

$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'find_godot.ps1')
$godot = Resolve-GodotExe -RepoRoot $project
if (-not $godot) {
    Write-Host '[probe] Godot not found (mono build required for C#).' -ForegroundColor Red
    Write-Host 'result=FAIL'
    exit 1
}

Push-Location $project
## native stderr (engine WARNING lines) must not become a terminating ErrorRecord
$prevEap = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
try {
    if (-not $NoImport) {
        & $godot --headless --path . --import 2>&1 | Out-Null
    }
    $output = & $godot --headless --path . res://test/event_bus_probe.tscn 2>&1 | Out-String
    $code = $LASTEXITCODE
} finally {
    $ErrorActionPreference = $prevEap
    Pop-Location
}

$m = [regex]::Match($output, 'events_probe failures=(\d+)')
if ($code -ne 0 -or -not $m.Success -or [int]$m.Groups[1].Value -ne 0) {
    Write-Host ('[probe] exit={0}  match={1}' -f $code, $m.Success) -ForegroundColor Red
    ($output -split "`r?`n") | Where-Object { $_ -match 'events_probe|SCRIPT ERROR|^ERROR:' } |
        Select-Object -Last 30 | ForEach-Object { Write-Host $_ }
    Write-Host 'result=FAIL'
    exit 1
}

Write-Host ('[probe] failures=0  godot={0}' -f (Split-Path $godot -Leaf))
Write-Host 'result=PASS' -ForegroundColor Green
exit 0
