# Battle command probe: entity id lookup, command funnel, host anim broadcast and client mirror.
#
# Usage: powershell -ExecutionPolicy Bypass -File test/battle_command_probe.ps1
# Expect:
#   probe: entity auto=... adopted=4242 found=True
#   probe: upstream_upload=True saw_plant=True
#   probe: broadcast count=1 state=shoot entity=4242
#   probe: mirror ok=True state=idle echo=0
#   probe: battle command ok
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
$log = Join-Path $outDir "battle_command_probe.log"
Remove-Item -LiteralPath $log, "$log.err" -Force -ErrorAction SilentlyContinue

Push-Location $root
try {
    $proc = Start-Process -FilePath $godot -PassThru -NoNewWindow `
        -ArgumentList @("--headless", "--path", ".", "test/battle_command_probe.tscn") `
        -RedirectStandardOutput $log -RedirectStandardError "$log.err"
    $proc.WaitForExit(60000) | Out-Null
    if (-not $proc.HasExited) { $proc.Kill() }
} finally {
    Pop-Location
}

$text = @(Get-Content -LiteralPath $log -ErrorAction SilentlyContinue) + @(Get-Content -LiteralPath "$log.err" -ErrorAction SilentlyContinue)
$checks = @(
    @{ Name = "scene ran";        Pattern = "probe: entity auto=" },
    @{ Name = "id adopted";       Pattern = "found=True" },
    @{ Name = "funnel rejects";   Pattern = "probe: execute_null=False" },
    @{ Name = "upstream upload";  Pattern = "probe: upstream_upload=True saw_plant=True" },
    @{ Name = "broadcast once";   Pattern = "probe: broadcast count=1 state=shoot entity=4242" },
    @{ Name = "mirror no echo";   Pattern = "probe: mirror ok=True state=idle echo=0" },
    @{ Name = "gates all null";   Pattern = "probe: gates_null=True" },
    @{ Name = "drop id seq";      Pattern = "probe: drop_id_next=100" },
    @{ Name = "bank snapshot";    Pattern = "probe: bank_snapshot_ok packets=0" },
    @{ Name = "bullet mirror";    Pattern = "probe: bullet_gate blocked=True mirror_created=True" },
    @{ Name = "bullet puppet";    Pattern = "probe: bullet_puppet stayed=True" },
    @{ Name = "coin puppet";      Pattern = "probe: coin_puppet stayed=True idle=True no_score=True gate=True" },
    @{ Name = "slot widths";      Pattern = "probe: slot_widths 6/2=3,3 7/2=3,4 5/3=1,2,2" },
    @{ Name = "slot compose";     Pattern = "probe: slot_compose cards=4 host=0:3 peer=3:1 owns=True" },
    @{ Name = "slot yield";       Pattern = "probe: slot_yield big_loses=True" },
    @{ Name = "probe verdict";    Pattern = "probe: battle command ok" }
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
