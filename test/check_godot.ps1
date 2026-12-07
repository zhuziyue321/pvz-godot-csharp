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
    "EditorSettings not instantiated yet",
    "resources still in use at exit"
)

$mutex = New-Object System.Threading.Mutex($false, "Local\pvz-godot-gate")
$locked = $mutex.WaitOne([TimeSpan]::FromMinutes(20))
if (-not $locked) {
    Write-Output "result=FAIL"
    Write-Output "gate: 等锁超时（20 分钟），可能有别的 Agent 卡在构建 / 导入"
    exit 1
}

Push-Location $root
$tmpImport = [System.IO.Path]::GetTempFileName()
$tmpImportOut = [System.IO.Path]::GetTempFileName()
$tmpSmoke = [System.IO.Path]::GetTempFileName()
$tmpSmokeOut = [System.IO.Path]::GetTempFileName()
try {
    # stderr / stdout 各自落文件，不用 2>&1：PowerShell 会把 stderr 每行包成 ErrorRecord 再格式化，
    # 长行被截成 "ERROR: EditorSe...n_adb_on_exit"。，按文本匹配必然误判。
    # 另注：PowerShell 5.1 里 "1> $f 2> $g" 这种双文件重定向会让原生命令根本不执行（$LASTEXITCODE 为空），
    # 只能走 "2> $f | Out-File"。
    $ErrorActionPreference = "Continue"
    & $godot --headless --path . --import 2> $tmpImport | Out-File -LiteralPath $tmpImportOut -Encoding utf8
    $importCode = $LASTEXITCODE
    $smokeCode = 0
    if ($Smoke) {
        & $godot --headless --path . --quit-after 120 2> $tmpSmoke | Out-File -LiteralPath $tmpSmokeOut -Encoding utf8
        $smokeCode = $LASTEXITCODE
    }
    $ErrorActionPreference = "Stop"

    if ($importCode -ne 0 -or $smokeCode -ne 0) {
        Write-Output "result=FAIL"
        Write-Output "gate: Godot 退出码 import=$importCode smoke=$smokeCode"
        exit 1
    }

    $all = @(
        (Get-Content -LiteralPath $tmpImport -Raw -Encoding UTF8),
        (Get-Content -LiteralPath $tmpImportOut -Raw -Encoding UTF8),
        (Get-Content -LiteralPath $tmpSmoke -Raw -Encoding UTF8),
        (Get-Content -LiteralPath $tmpSmokeOut -Raw -Encoding UTF8)
    ) -join "`n"
    # 只看"行首就是 ERROR"的行：PowerShell 把 stderr 包成 ErrorRecord 后，格式化出来的
    # "+ CategoryInfo ... (ERROR: xxx)" 这类行不是引擎输出，别拿来判失败。
    $errors = $all -split "`r?`n" | Where-Object { $_ -match '^\s*(ERROR:|SCRIPT ERROR|USER ERROR|FATAL:)' }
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
    Remove-Item -LiteralPath $tmpImport, $tmpImportOut, $tmpSmoke, $tmpSmokeOut -Force -ErrorAction SilentlyContinue
    $mutex.ReleaseMutex()
    $mutex.Dispose()
}
