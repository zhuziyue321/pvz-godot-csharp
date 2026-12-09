# Netplay room probe: one host process + one client process, checks the RPC chain.
#
# Usage: powershell -ExecutionPolicy Bypass -File test/netplay_probe.ps1
# Expect (missing line = broken link):
#   client: probe: state=3 / peer_joined / level_enter=pvz:adventure_01_01 / latency=*
#   host:   probe: peer_joined=* / latency=*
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
$hostLog = Join-Path $outDir "netplay_host.log"
$clientLog = Join-Path $outDir "netplay_client.log"
Remove-Item -LiteralPath $hostLog, "$hostLog.err", $clientLog, "$clientLog.err" -Force -ErrorAction SilentlyContinue

Push-Location $root
try {
    $hostProc = Start-Process -FilePath $godot -PassThru -NoNewWindow `
        -ArgumentList @("--headless", "--path", ".", "test/netplay_probe.tscn", "--", "--host") `
        -RedirectStandardOutput $hostLog -RedirectStandardError "$hostLog.err"
    Start-Sleep -Seconds 2
    $clientProc = Start-Process -FilePath $godot -PassThru -NoNewWindow `
        -ArgumentList @("--headless", "--path", ".", "test/netplay_probe.tscn", "--", "--join") `
        -RedirectStandardOutput $clientLog -RedirectStandardError "$clientLog.err"
    $clientProc.WaitForExit(30000) | Out-Null
    $hostProc.WaitForExit(30000) | Out-Null
    # probe quits itself after ~7s; a timeout means the scene failed to start
    foreach ($proc in @($clientProc, $hostProc)) {
        if (-not $proc.HasExited) { $proc.Kill() }
    }
} finally {
    Pop-Location
}

$hostText = @(Get-Content -LiteralPath $hostLog -ErrorAction SilentlyContinue) + @(Get-Content -LiteralPath "$hostLog.err" -ErrorAction SilentlyContinue)
$clientText = @(Get-Content -LiteralPath $clientLog -ErrorAction SilentlyContinue) + @(Get-Content -LiteralPath "$clientLog.err" -ErrorAction SilentlyContinue)
$checks = @(
    @{ Name = "host saw peer joined";  Lines = $hostText;   Pattern = "probe: peer_joined=" },
    @{ Name = "host measured latency"; Lines = $hostText;   Pattern = "probe: latency=" },
    @{ Name = "client connected";      Lines = $clientText; Pattern = "probe: state=3" },
    @{ Name = "client got enter level"; Lines = $clientText; Pattern = "probe: level_enter=pvz:adventure_01_01" },
    @{ Name = "host sent snapshot";    Lines = $hostText;   Pattern = "probe: snapshot_sent=True" },
    @{ Name = "client got snapshot";   Lines = $clientText; Pattern = "probe: snapshot z=1 p=1 b=1 co=1 s=50 w=2 c=1" },
    @{ Name = "host got selection";    Lines = $hostText;   Pattern = "probe: selection peer=\d+ cards=1" },
    @{ Name = "client got ready echo"; Lines = $clientText; Pattern = "probe: ready peer=\d+ ready=True" },
    @{ Name = "client got layout";     Lines = $clientText; Pattern = "probe: layout plan=2 cards=0" },
    @{ Name = "client got host cards"; Lines = $clientText; Pattern = "probe: selection peer=1 cards=1" },
    @{ Name = "client got start";      Lines = $clientText; Pattern = "probe: start_requested" }
)
$failed = @()
foreach ($check in $checks) {
    $hit = $check.Lines | Where-Object { $_ -match $check.Pattern }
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
