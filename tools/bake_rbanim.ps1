# Bake assets/reanim (.scn + .res) into compact assets/reanim_baked (.rbanim + atlas PNG).
#
# Usage (repo root; the tool itself is tools/RbanimBaker.cs):
#   powershell -ExecutionPolicy Bypass -File tools/bake_rbanim.ps1
#   powershell -ExecutionPolicy Bypass -File tools/bake_rbanim.ps1 -Only Zombie
#
# Output mirrors assets/reanim layout under assets/reanim_baked:
#   <...>/<Name>.rbanim + <...>/<Name>.atlas0.png (more atlasN.png if multi-page)

param(
    [string]$Only = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$godot = "C:\Users\zhuziyue321\Desktop\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64.exe"

if (-not (Test-Path -LiteralPath $godot)) {
    Write-Output "result=FAIL"
    Write-Output "Godot mono executable not found: $godot"
    exit 1
}
if (-not (Test-Path -LiteralPath (Join-Path $root "assets\reanim"))) {
    Write-Output "result=FAIL"
    Write-Output "assets/reanim not found"
    exit 1
}

if ($Only -ne "") {
    $env:RBANIM_ONLY = $Only
}

$tmpErr = [System.IO.Path]::GetTempFileName()
$tmpOut = [System.IO.Path]::GetTempFileName()
Push-Location $root
try {
    $ErrorActionPreference = "Continue"
    & $godot --headless --path . res://tools/rbanim_baker.tscn 2> $tmpErr |
        Out-File -LiteralPath $tmpOut -Encoding utf8
    $code = $LASTEXITCODE
    $ErrorActionPreference = "Stop"
    $log = @(
        (Get-Content -LiteralPath $tmpErr -Raw -Encoding UTF8),
        (Get-Content -LiteralPath $tmpOut -Raw -Encoding UTF8)
    ) -join "`n"
    $log -split "`r?`n" |
        Where-Object { $_ -match '\[rbanim\]|SCRIPT ERROR|ERROR:' } |
        ForEach-Object { Write-Output $_.Trim() }
} finally {
    Pop-Location
    Remove-Item -LiteralPath $tmpErr, $tmpOut -Force -ErrorAction SilentlyContinue
    Remove-Item Env:RBANIM_ONLY -ErrorAction SilentlyContinue
}
if ($code -ne 0) {
    Write-Output "result=FAIL"
    Write-Output "Godot bake exit code = $code"
    exit 1
}
Write-Output "result=PASS"