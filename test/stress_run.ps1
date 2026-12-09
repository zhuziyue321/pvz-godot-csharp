# 压力测试：无头跑 test/stress_probe.tscn（每种实体 1000 个），把分段计时打到控制台并落盘
# 用法：
#   powershell -ExecutionPolicy Bypass -File test/stress_run.ps1
#   powershell -ExecutionPolicy Bypass -File test/stress_run.ps1 -ProbeArgs "--count=200 --frames=10 --scenarios=zombie"
#   powershell -ExecutionPolicy Bypass -File test/stress_run.ps1 -ProbeArgs "--no-anim"   # 对照：关掉动画推进
#
# 口径：--headless 不计渲染；--fixed-fps 60 让每帧 delta 恒为 1/60，逻辑步长与实机一致。
# 探针参数走环境变量 STRESS_ARGS 传（Windows 下命令行引号会把数组揉成一个字符串）。
# 与 check_csharp.ps1 / check_godot.ps1 共用同一把命名互斥锁，避免与导入 / 构建抢 .godot/。
param(
    [switch]$NoBuild,
    [string]$ProbeArgs = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$godot = "C:\Users\zhuziyue321\Desktop\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64.exe"
if (-not (Test-Path -LiteralPath $godot)) {
    Write-Output "result=FAIL"
    Write-Output "gate: 找不到 Godot mono 可执行文件：$godot"
    exit 1
}

$mutex = New-Object System.Threading.Mutex($false, "Local\pvz-godot-gate")
$locked = $mutex.WaitOne([TimeSpan]::FromMinutes(20))
if (-not $locked) {
    Write-Output "result=FAIL"
    Write-Output "gate: 等锁超时（20 分钟），可能有别的任务卡在构建 / 导入"
    exit 1
}

Push-Location $root
$outDir = Join-Path $PSScriptRoot "out"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$logPath = Join-Path $outDir "stress_probe.log"
$errPath = Join-Path $outDir "stress_probe.err"
try {
    if (-not $NoBuild) {
        $build = & dotnet build --nologo 2>&1 | Out-String
        if ($LASTEXITCODE -ne 0) {
            Write-Output $build
            Write-Output "result=FAIL"
            exit 1
        }
    }

    $ErrorActionPreference = "Continue"
    $godotArgs = @("--headless", "--path", $root, "--fixed-fps", "60", "res://test/stress_probe.tscn")
    $env:STRESS_ARGS = $ProbeArgs
    & $godot @godotArgs 2> $errPath | Out-File -LiteralPath $logPath -Encoding utf8
    $code = $LASTEXITCODE
    $ErrorActionPreference = "Stop"

    Get-Content -LiteralPath $logPath -Encoding UTF8 | Where-Object { $_ -match '\[Stress\]' }
    # 退出期的引擎噪声不算：无头下僵尸啃食音效在节点释放时会被报「资源仍在用」，
    # 与压力测试本身无关（chomp.ogg 的 playback / OggPacketSequence）。
    $realErrors = @(Get-Content -LiteralPath $errPath -Encoding UTF8 -ErrorAction SilentlyContinue |
        Where-Object { $_ -match '^\s*(ERROR:|SCRIPT ERROR|USER ERROR|FATAL:)' } |
        Where-Object { $_ -notmatch 'still in use at exit|ObjectDB instances were leaked' })
    Write-Output "exit_code=$code  real_errors=$($realErrors.Count)  log=$logPath"
    if ($code -ne 0 -or $realErrors.Count -gt 0) {
        $realErrors | Select-Object -First 20 | ForEach-Object { Write-Output $_ }
        Write-Output "result=FAIL"
        exit 1
    }
    Write-Output "result=PASS"
} finally {
    Pop-Location
    Remove-Item Env:\STRESS_ARGS -ErrorAction SilentlyContinue
    $mutex.ReleaseMutex()
    $mutex.Dispose()
}
