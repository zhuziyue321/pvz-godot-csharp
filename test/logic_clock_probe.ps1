# Logic clock probe: builds an Entity with NO animator and checks one-shot states still finish.
#
# Usage: powershell -ExecutionPolicy Bypass -File test/logic_clock_probe.ps1
# Expect:
#   probe: play_one=True ...
#   probe: finished=one count=1 state=back
#   probe: logic clock ok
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
$log = Join-Path $outDir "logic_clock_probe.log"
Remove-Item -LiteralPath $log, "$log.err" -Force -ErrorAction SilentlyContinue

Push-Location $root
try {
    $proc = Start-Process -FilePath $godot -PassThru -NoNewWindow `
        -ArgumentList @("--headless", "--path", ".", "test/logic_clock_probe.tscn") `
        -RedirectStandardOutput $log -RedirectStandardError "$log.err"
    $proc.WaitForExit(60000) | Out-Null
    if (-not $proc.HasExited) { $proc.Kill() }
    $code = $proc.ExitCode
} finally {
    Pop-Location
}

$text = @(Get-Content -LiteralPath $log -ErrorAction SilentlyContinue) + @(Get-Content -LiteralPath "$log.err" -ErrorAction SilentlyContinue)
$checks = @(
    @{ Name = "scene ran";      Pattern = "probe: play_one=" },
    @{ Name = "played w/o anim"; Pattern = "probe: play_one=True" },
    @{ Name = "clock finished"; Pattern = "probe: finished=one count=1 state=back" },
    @{ Name = "probe verdict";  Pattern = "probe: logic clock ok" }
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
