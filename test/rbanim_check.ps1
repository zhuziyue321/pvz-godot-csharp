# Verify assets/reanim_baked (.rbanim + atlas PNG) against source assets/reanim scenes.
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File test/rbanim_check.ps1
#
# Samples every source AnimationPlayer at several times and compares sprite properties with
# the baked .rbanim data; also checks atlas sizes / pixels / 1px extrusion.

param(
    [string]$Godot = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'find_godot.ps1')
$exe = Resolve-GodotExe -Explicit $Godot -RepoRoot $root
if (-not $exe) {
    Write-Output "result=FAIL"
    Write-Output "rbanim-check: godot executable not found"
    exit 1
}

$mutex = New-Object System.Threading.Mutex($false, "Local\pvz-godot-gate")
$locked = $mutex.WaitOne([TimeSpan]::FromMinutes(20))
if (-not $locked) {
    Write-Output "result=FAIL"
    Write-Output "rbanim-check: gate lock timeout (20 min)"
    exit 1
}

$outDir = Join-Path $root "test/out"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$log = Join-Path $outDir "rbanim_check.log"
$errLog = Join-Path $outDir "rbanim_check.err"
Remove-Item -LiteralPath $log, $errLog -Force -ErrorAction SilentlyContinue

Push-Location $root
try {
    $ErrorActionPreference = "Continue"
    & $exe --headless --path $root "test/rbanim_check_probe.tscn" 2> $errLog |
        Out-File -LiteralPath $log -Encoding utf8
    $code = $LASTEXITCODE
    $ErrorActionPreference = "Stop"
} finally {
    Pop-Location
    $mutex.ReleaseMutex()
    $mutex.Dispose()
}

$text = @(Get-Content -LiteralPath $log -Encoding UTF8 -ErrorAction SilentlyContinue)
$text | Where-Object { $_ -match 'rbanim-check:|result=' } | ForEach-Object { Write-Output $_.Trim() }
if (-not ($text -match 'result=')) {
    Write-Output "result=FAIL"
    Write-Output "rbanim-check: probe produced no result (see $log, exit=$code)"
    exit 1
}
if ($text -match 'result=FAIL') { exit 1 }