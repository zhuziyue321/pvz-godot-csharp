# 三头 / 挂点被剪枝的分层动画探针：双向射手、三重射手、机枪射手都要真分层、每个头都亮、头跟着茎摆。
#
# Usage: powershell -ExecutionPolicy Bypass -File test/multi_head_anim_probe.ps1
# Expect:
#   probe: pvz:split_pea layered=True ...
#   probe: pvz:threepeater layered=True ...
#   probe: pvz:gatling_pea layered=True ...
#   probe: multi head layered ok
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
$log = Join-Path $outDir "multi_head_anim_probe.log"
Remove-Item -LiteralPath $log, "$log.err" -Force -ErrorAction SilentlyContinue

Push-Location $root
try {
    $proc = Start-Process -FilePath $godot -PassThru -NoNewWindow `
        -ArgumentList @("--headless", "--path", ".", "test/multi_head_anim_probe.tscn") `
        -RedirectStandardOutput $log -RedirectStandardError "$log.err"
    $proc.WaitForExit(180000) | Out-Null
    if (-not $proc.HasExited) { $proc.Kill() }
    $code = $proc.ExitCode
} finally {
    Pop-Location
}

$text = @(Get-Content -LiteralPath $log -ErrorAction SilentlyContinue) + @(Get-Content -LiteralPath "$log.err" -ErrorAction SilentlyContinue)
$text | Where-Object { $_ -match 'probe:' } | ForEach-Object { Write-Output $_.Trim() }
$checks = @(
    @{ Name = "split pea";    Pattern = "probe: pvz:split_pea layered=True heads=2 visible=True moves=True" },
    @{ Name = "threepeater";  Pattern = "probe: pvz:threepeater layered=True heads=3 visible=True moves=True follows=True" },
    @{ Name = "shoot window";  Pattern = "probe: pvz:threepeater shoot window=True" },
    @{ Name = "gatling pea";  Pattern = "probe: pvz:gatling_pea layered=True heads=1 visible=True moves=True" },
    @{ Name = "probe verdict"; Pattern = "probe: multi head layered ok" }
)
$failed = @()
foreach ($check in $checks) {
    $hit = $text | Where-Object { $_ -match [regex]::Escape($check.Pattern) }
    if ($hit) {
        Write-Output "ok: $($check.Name)"
    } else {
        $failed += $check.Name
    }
}
if ($failed.Count -eq 0) {
    Write-Output "result=PASS"
} else {
    Write-Output "result=FAIL"
    Write-Output ("probe: missing -> " + ($failed -join " / "))
    exit 1
}
