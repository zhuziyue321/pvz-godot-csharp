# Godot 资源导入 / 无头冒烟门禁
# 用法：
#   powershell -ExecutionPolicy Bypass -File test/check_godot.ps1            # 只看导入
#   powershell -ExecutionPolicy Bypass -File test/check_godot.ps1 -Smoke     # 导入后跑 120 帧
#
# 与 check_csharp.ps1 共用同一把命名互斥锁：并发调用会排队，不会同时写 .godot/。
# 未移植的模块仍会有「找不到 .gd / 缺脚本」的 ERROR，这些按已知项过滤，不算失败。
param(
    [switch]$Smoke
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$godot = "C:\Users\zhuziyue321\Desktop\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64.exe"
if (-not (Test-Path -LiteralPath $godot)) {
    Write-Output "result=FAIL"
    Write-Output "gate: 找不到 Godot mono 可执行文件：$godot"
    exit 1
}

# 已知项：未移植模块的 GDScript 缺失警告 + --import 下编辑器工具自身的噪声
$knownPatterns = @(
    "\.gd'? resulted in error 'File not found'",
    "Failed loading resource: .*\.gd",
    "referenced non-existent resource",
    "invalid UID:",
    "Plugin is not attached to debugger",
    "Unable to start the timer because it's not inside the scene tree",
    "EditorSettings not instantiated yet"
)

$mutex = New-Object System.Threading.Mutex($false, "Local\pvz-godot-gate")
$locked = $mutex.WaitOne([TimeSpan]::FromMinutes(20))
if (-not $locked) {
    Write-Output "result=FAIL"
    Write-Output "gate: 等锁超时（20 分钟），可能有别的 Agent 卡在构建 / 导入"
    exit 1
}

Push-Location $root
try {
    # Windows PowerShell 5.1 会把原生命令的 stderr 当成 NativeCommandError 终止脚本，
    # 临时放开这一项，退出码与输出自己判断。
    $ErrorActionPreference = "Continue"
    $importOut = & $godot --headless --path . --import 2>&1 | Out-String
    $importCode = $LASTEXITCODE
    $all = $importOut
    $smokeCode = 0
    if ($Smoke) {
        $smokeOut = & $godot --headless --path . --quit-after 120 2>&1 | Out-String
        $smokeCode = $LASTEXITCODE
        $all = $importOut + "`n" + $smokeOut
    }
    $ErrorActionPreference = "Stop"

    if ($importCode -ne 0 -or $smokeCode -ne 0) {
        Write-Output "result=FAIL"
        Write-Output "gate: Godot 退出码 import=$importCode smoke=$smokeCode"
        exit 1
    }

    $errors = $all -split "`r?`n" | Where-Object { $_ -match "ERROR:|SCRIPT ERROR" }
    $real = @()
    foreach ($line in $errors) {
        $known = $false
        foreach ($p in $knownPatterns) {
            if ($line -match $p) { $known = $true; break }
        }
        if (-not $known) { $real += $line }
    }

    if ($real.Count -eq 0) {
        Write-Output "known_errors=$($errors.Count)  real_errors=0"
        Write-Output "result=PASS"
    } else {
        $real | Select-Object -First 40 | ForEach-Object { Write-Output $_ }
        Write-Output "known_errors=$($errors.Count)  real_errors=$($real.Count)"
        Write-Output "result=FAIL"
        exit 1
    }
} finally {
    Pop-Location
    $mutex.ReleaseMutex()
    $mutex.Dispose()
}
