# Verify ReanimView (segment MultiMesh renderer over baked .rbanim).
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File test/reanim_view_check.ps1

param(
    [string]$Godot = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'find_godot.ps1')
$exe = Resolve-GodotExe -Explicit $Godot -RepoRoot $root
if (-not $exe) {
    Write-Output "result=FAIL"
    Write-Output "reanim-view-check: godot executable not found"
    exit 1
}

$mutex = New-Object System.Threading.Mutex($false, "Local\pvz-godot-gate")
$locked = $mutex.WaitOne([TimeSpan]::FromMinutes(20))
if (-not $locked) {
    Write-Output "result=FAIL"
    Write-Output "reanim-view-check: gate lock timeout (20 min)"
    exit 1
}

$outDir = Join-Path $root "test/out"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$log = Join-Path $outDir "reanim_view_check.log"
$errLog = Join-Path $outDir "reanim_view_check.err"
Remove-Item -LiteralPath $log, $errLog -Force -ErrorAction SilentlyContinue

Push-Location $root
try {
    $ErrorActionPreference = "Continue"
    & $exe --headless --path $root "test/reanim_view_probe.tscn" 2> $errLog |
        Out-File -LiteralPath $log -Encoding utf8
    $code = $LASTEXITCODE
    $ErrorActionPreference = "Stop"
} finally {
    Pop-Location
    $mutex.ReleaseMutex()
    $mutex.Dispose()
}

$text = @(Get-Content -LiteralPath $log -Encoding UTF8 -ErrorAction SilentlyContinue)
$text | Where-Object { $_ -match 'reanim-view-probe:|result=' } | ForEach-Object { Write-Output $_.Trim() }
if (-not ($text -match 'result=')) {
    Write-Output "result=FAIL"
    Write-Output "reanim-view-check: probe produced no result (see $log, exit=$code)"
    exit 1
}
if ($text -match 'result=FAIL') { exit 1 }