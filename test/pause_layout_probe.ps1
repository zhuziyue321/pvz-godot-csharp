# 暂停面板落位探针：三档各跑一次，把 Overlay / 对话框 / Panel 的矩形打出来
#   · base  —— 1066x600（桌面基准）
#   · phone —— 窗口 16:9 之外的比例 + Expand（模拟安卓全屏：视口 1333x600）
#   · zero  —— 把 Overlay 压成 (0,0) 尺寸（复现「暂停面板缩在屏幕左上角」）
#
# Usage: powershell -ExecutionPolicy Bypass -File test/pause_layout_probe.ps1
param()

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$godot = "C:\Users\zhuziyue321\Desktop\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64.exe"
if (-not (Test-Path -LiteralPath $godot)) {
    Write-Output "result=FAIL"
    Write-Output "pause_probe: godot mono executable not found: $godot"
    exit 1
}

$outDir = Join-Path $root "test/out"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$cases = @(
    @{ name = "base";  env = @{} },
    @{ name = "phone"; env = @{ PVZ_PROBE_SCALE = "expand" } },
    @{ name = "zero";  env = @{ PVZ_PROBE_ZERO = "1" } }
)

$ok = $true
Push-Location $root
try {
    foreach ($case in $cases) {
        Remove-Item Env:PVZ_PROBE_SCALE, Env:PVZ_PROBE_ZERO, Env:PVZ_PROBE_TAG -ErrorAction SilentlyContinue
        Set-Item -Path "Env:PVZ_PROBE_TAG" -Value $case.name
        foreach ($key in $case.env.Keys) { Set-Item -Path "Env:$key" -Value $case.env[$key] }
        $log = Join-Path $outDir "pause_layout_probe_$($case.name).log"
        Remove-Item -LiteralPath @($log, "$log.err") -Force -ErrorAction SilentlyContinue
        $proc = Start-Process -FilePath $godot -PassThru -NoNewWindow `
            -ArgumentList @("--path", ".", "--resolution", "1066x600", "test/pause_layout_probe.tscn") `
            -RedirectStandardOutput $log -RedirectStandardError "$log.err"
        $proc.WaitForExit(120000) | Out-Null
        if (-not $proc.HasExited) { $proc.Kill() }
        Write-Output "[$($case.name)]"
        $lines = @((Get-Content $log -ErrorAction SilentlyContinue) | Where-Object { $_ -match 'pause_probe:' })
        if ($lines.Count -lt 3) { $ok = $false }
        $lines | ForEach-Object { Write-Output ("  " + $_.Trim()) }
    }
} finally {
    Remove-Item Env:PVZ_PROBE_SCALE, Env:PVZ_PROBE_ZERO, Env:PVZ_PROBE_TAG -ErrorAction SilentlyContinue
    Pop-Location
}

$pngs = @(Get-ChildItem -Path (Join-Path $outDir "pause_layout_probe_*.png") -ErrorAction SilentlyContinue)
if ($ok -and $pngs.Count -ge 3) {
    foreach ($png in $pngs) { Write-Output "png=$($png.FullName)" }
    Write-Output "result=PASS"
}
else {
    Write-Output "result=FAIL"
    exit 1
}
