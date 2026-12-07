# C# 版编译门禁：dotnet build 成功即 result=PASS
# 用法：powershell -ExecutionPolicy Bypass -File test/check_csharp.ps1
#
# 多个 Agent 并发调用安全：用跨进程命名互斥锁排队（锁名与 check_godot.ps1 共用，
# 避免 dotnet 构建与 Godot 导入同时写 .godot/ 打架）。
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

$mutex = New-Object System.Threading.Mutex($false, "Local\pvz-godot-gate")
$locked = $mutex.WaitOne([TimeSpan]::FromMinutes(20))
if (-not $locked) {
    Write-Output "result=FAIL"
    Write-Output "gate: 等锁超时（20 分钟），可能有别的 Agent 卡在构建 / 导入"
    exit 1
}

Push-Location $root
try {
    $output = & dotnet build --nologo 2>&1 | Out-String
    if ($LASTEXITCODE -eq 0) {
        Write-Output "result=PASS"
    } else {
        Write-Output $output
        Write-Output "result=FAIL"
        exit 1
    }
} finally {
    Pop-Location
    $mutex.ReleaseMutex()
    $mutex.Dispose()
}
