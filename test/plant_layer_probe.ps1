# 分层动画诊断：把 split_pea / threepeater / gatling_pea 三个场景的节点与动画轨道打出来。
#
# Usage: powershell -ExecutionPolicy Bypass -File test/plant_layer_probe.ps1
# 输出在 test/out/plant_layer_probe.log（每行 `dump:` 前缀）
param()

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$godot = "C:\Users\zhuziyue321\Desktop\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64.exe"
if (-not (Test-Path -LiteralPath $godot)) {
    Write-Output "result=FAIL"
    Write-Output "probe: godot mono executable not found: $godot"
    exit 1
}

$outDir = Join-Path $root "test/out"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$log = Join-Path $outDir "plant_layer_probe.log"
Remove-Item -LiteralPath $log, "$log.err" -Force -ErrorAction SilentlyContinue

Push-Location $root
try {
    $proc = Start-Process -FilePath $godot -PassThru -NoNewWindow `
        -ArgumentList @("--headless", "--path", ".", "test/plant_layer_probe.tscn") `
        -RedirectStandardOutput $log -RedirectStandardError "$log.err"
    $proc.WaitForExit(120000) | Out-Null
    if (-not $proc.HasExited) { $proc.Kill() }
    $code = $proc.ExitCode
} finally {
    Pop-Location
}

$text = @(Get-Content -LiteralPath $log -ErrorAction SilentlyContinue) + @(Get-Content -LiteralPath "$log.err" -ErrorAction SilentlyContinue)
$text | Where-Object { $_ -match 'dump:' } | ForEach-Object { Write-Output $_.Trim() }
$scenes = @($text | Where-Object { $_ -match 'dump: res://' })
if ($code -eq 0 -and $scenes.Count -ge 3) {
    Write-Output "result=PASS"
} else {
    Write-Output "result=FAIL"
    exit 1
}
