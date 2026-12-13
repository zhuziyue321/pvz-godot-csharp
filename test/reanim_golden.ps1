# Render golden baseline: dump every visible Sprite's effective z / tree order / texture /
# region to JSON, then diff field-by-field before and after the reanim refactor.
#
#   -Update   rewrite test/golden/reanim/*.json (only after confirming the new look is right)
#   default   capture and compare against the baseline; any drift -> result=FAIL
#             (float tolerance 0.002)
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File test/reanim_golden.ps1 -Update
#   powershell -ExecutionPolicy Bypass -File test/reanim_golden.ps1
#
# Captured manifests land in test/out/reanim_golden/*.json; the "golden: case=..." line
# prints the distinct z values so the ordering can be eyeballed.
param(
    [switch]$Update,
    [string]$Godot = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'find_godot.ps1')
$exe = Resolve-GodotExe -Explicit $Godot -RepoRoot $root
if (-not $exe) {
    Write-Output "result=FAIL"
    Write-Output "golden: godot executable not found (pass -Godot or set `$env:GODOT)"
    exit 1
}

## Same cross-process gate as check_csharp / check_godot / stress_run: don't touch .godot/
## while another agent is importing or building.
$mutex = New-Object System.Threading.Mutex($false, "Local\pvz-godot-gate")
$locked = $mutex.WaitOne([TimeSpan]::FromMinutes(20))
if (-not $locked) {
    Write-Output "result=FAIL"
    Write-Output "golden: gate lock timeout (20 min)"
    exit 1
}

$outDir = Join-Path $root "test/out"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$log = Join-Path $outDir "reanim_golden.log"
$errLog = Join-Path $outDir "reanim_golden.err"
Remove-Item -LiteralPath $log, $errLog -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath (Join-Path $outDir "reanim_golden") -Recurse -Force -ErrorAction SilentlyContinue

$env:PVZ_GOLDEN_MODE = if ($Update) { "update" } else { "check" }

Push-Location $root
try {
    ## Native stderr + ErrorActionPreference=Stop aborts the pipeline before the engine even
    ## starts (same trap stress_run.ps1 works around), so loosen it for the launch only.
    $ErrorActionPreference = "Continue"
    & $exe --headless --path $root --fixed-fps 60 "test/reanim_golden_probe.tscn" 2> $errLog |
        Out-File -LiteralPath $log -Encoding utf8
    $code = $LASTEXITCODE
    $ErrorActionPreference = "Stop"
} finally {
    Pop-Location
    Remove-Item Env:\PVZ_GOLDEN_MODE -ErrorAction SilentlyContinue
    $mutex.ReleaseMutex()
    $mutex.Dispose()
}

$text = @(Get-Content -LiteralPath $log -Encoding UTF8 -ErrorAction SilentlyContinue)
$text | Where-Object { $_ -match 'golden:|result=' } | ForEach-Object { Write-Output $_.Trim() }
if (-not ($text -match 'result=')) {
    Write-Output "result=FAIL"
    Write-Output "golden: probe produced no result (see $log, exit=$code)"
    exit 1
}

if ($Update) {
    $baseline = Join-Path $root "test/golden/reanim"
    New-Item -ItemType Directory -Force -Path $baseline | Out-Null
    Get-ChildItem -LiteralPath (Join-Path $outDir "reanim_golden") -Filter *.json |
        Copy-Item -Destination $baseline -Force
    Write-Output "baseline=$baseline"
}

if ($text -match 'result=FAIL') { exit 1 }
