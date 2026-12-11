# 双向射手分层动画探针：确认战斗里是「身体 + 前脑 + 后脑」三层，两个头都亮着。
#
# Usage: powershell -ExecutionPolicy Bypass -File test/split_pea_anim_probe.ps1
# Expect:
#   probe: layered=True
#   probe: visible body=True front=True back=True
#   probe: anchor moves=True
#   probe: split pea layered ok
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
$log = Join-Path $outDir "split_pea_anim_probe.log"
Remove-Item -LiteralPath $log, "$log.err" -Force -ErrorAction SilentlyContinue

Push-Location $root
try {
    $proc = Start-Process -FilePath $godot -PassThru -NoNewWindow `
        -ArgumentList @("--headless", "--path", ".", "test/split_pea_anim_probe.tscn") `
        -RedirectStandardOutput $log -RedirectStandardError "$log.err"
    $proc.WaitForExit(90000) | Out-Null
    if (-not $proc.HasExited) { $proc.Kill() }
    $code = $proc.ExitCode
} finally {
    Pop-Location
}

$text = @(Get-Content -LiteralPath $log -ErrorAction SilentlyContinue) + @(Get-Content -LiteralPath "$log.err" -ErrorAction SilentlyContinue)
$text | Where-Object { $_ -match 'probe:' } | ForEach-Object { Write-Output $_.Trim() }
$checks = @(
    @{ Name = "scene ran";       Pattern = "probe: layered=" },
    @{ Name = "layered";         Pattern = "probe: layered=True" },
    @{ Name = "both heads";      Pattern = "probe: visible body=True front=True back=True" },
    @{ Name = "anchor follows";  Pattern = "probe: anchor moves=True" },
    @{ Name = "probe verdict";   Pattern = "probe: split pea layered ok" }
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
