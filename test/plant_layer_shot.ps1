# 分层动画出图：三株植物按两个相位摆一排，截一张 PNG 到 test/out/plant_layer_shot.png
#
# Usage: powershell -ExecutionPolicy Bypass -File test/plant_layer_shot.ps1
param()

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$godot = "C:\Users\zhuziyue321\Desktop\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64.exe"
if (-not (Test-Path -LiteralPath $godot)) {
    Write-Output "result=FAIL"
    Write-Output "shot: godot mono executable not found: $godot"
    exit 1
}

$outDir = Join-Path $root "test/out"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$png = Join-Path $outDir "plant_layer_shot.png"
Remove-Item -LiteralPath $png -Force -ErrorAction SilentlyContinue
$log = Join-Path $outDir "plant_layer_shot.log"
Remove-Item -LiteralPath $log, "$log.err" -Force -ErrorAction SilentlyContinue

Push-Location $root
try {
    $proc = Start-Process -FilePath $godot -PassThru -NoNewWindow `
        -ArgumentList @("--path", ".", "--resolution", "280x230", "test/plant_layer_shot.tscn") `
        -RedirectStandardOutput $log -RedirectStandardError "$log.err"
    $proc.WaitForExit(120000) | Out-Null
    if (-not $proc.HasExited) { $proc.Kill() }
} finally {
    Pop-Location
}

$text = @(Get-Content -LiteralPath $log -ErrorAction SilentlyContinue) + @(Get-Content -LiteralPath "$log.err" -ErrorAction SilentlyContinue)
$text | Where-Object { $_ -match 'shot:' } | ForEach-Object { Write-Output $_.Trim() }
if ((Test-Path -LiteralPath $png) -and ((Get-Item -LiteralPath $png).Length -gt 1000)) {
    Write-Output "png=$png"
    Write-Output "result=PASS"
}
else {
    Write-Output "result=FAIL"
    exit 1
}
