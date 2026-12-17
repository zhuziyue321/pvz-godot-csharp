# Window-mode pixel probe for ReanimView shader/UV orientation.
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File test/reanim_pixel_check.ps1

param(
    [string]$Godot = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'find_godot.ps1')
$exe = Resolve-GodotExe -Explicit $Godot -RepoRoot $root
if (-not $exe) {
    Write-Output "result=FAIL"
    Write-Output "reanim-pixel-check: godot executable not found"
    exit 1
}

$mutex = New-Object System.Threading.Mutex($false, "Local\pvz-godot-gate")
$locked = $mutex.WaitOne([TimeSpan]::FromMinutes(20))
if (-not $locked) {
    Write-Output "result=FAIL"
    Write-Output "reanim-pixel-check: gate lock timeout (20 min)"
    exit 1
}

$outDir = Join-Path $root "test/out"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$log = Join-Path $outDir "reanim_pixel_check.log"
$errLog = Join-Path $outDir "reanim_pixel_check.err"
Remove-Item -LiteralPath $log, $errLog -Force -ErrorAction SilentlyContinue

Push-Location $root
try {
    $ErrorActionPreference = "Continue"
    & $exe --path $root --fixed-fps 60 --disable-vsync "test/reanim_pixel_probe.tscn" 2> $errLog |
        Out-File -LiteralPath $log -Encoding utf8
    $code = $LASTEXITCODE
    $ErrorActionPreference = "Stop"
} finally {
    Pop-Location
    $mutex.ReleaseMutex()
    $mutex.Dispose()
}

$text = @(Get-Content -LiteralPath $log -Encoding UTF8 -ErrorAction SilentlyContinue)
$text | Where-Object { $_ -match 'pixel:|result=' } | ForEach-Object { Write-Output $_.Trim() }
if (-not ($text -match 'pixel: checks=')) {
    Write-Output "result=FAIL"
    Write-Output "reanim-pixel-check: probe produced no result (see $log, exit=$code)"
    exit 1
}
if ($text -match 'pixel: FAIL' -or $text -match 'fail=[1-9]') { exit 1 }
Write-Output "result=PASS"