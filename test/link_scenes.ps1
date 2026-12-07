# 把 .tscn / .tres 里指向"已移植脚本"的 ext_resource 从 .gd 改成 .cs
# 用法：powershell -ExecutionPolicy Bypass -File test/link_scenes.ps1 [-DryRun]
# 规则：只改 path 以 .gd 结尾、且能找到对应 C# 类的 Script 引用；顺手去掉该行的 uid（uid 属于原 .gd，
#       留着会让 Godot 报 invalid UID）。其余字节原样不动。
# 匹配方式：先把 .gd 的 snake_case 文件名转 PascalCase 去查 C# 类名表，查不到再退回"同目录同名 .cs"。
param(
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

# 1) 扫 C# 类名 -> 文件路径
$classMap = @{}
$csFiles = @()
foreach ($base in @((Join-Path $root 'src'), (Join-Path $root 'mods'))) {
    if (Test-Path -LiteralPath $base) {
        $csFiles += Get-ChildItem -Path $base -Recurse -File -Filter *.cs
    }
}
foreach ($cs in $csFiles) {
    $m = [regex]::Match([System.IO.File]::ReadAllText($cs.FullName), 'partial\s+class\s+([A-Za-z_]\w*)')
    if ($m.Success) {
        $classMap[$m.Groups[1].Value] = $cs.FullName.Substring($root.Length + 1).Replace('\', '/')
    }
}

function ConvertTo-Pascal([string]$snake) {
    $parts = $snake -split '_'
    ($parts | ForEach-Object { if ($_.Length -gt 0) { $_.Substring(0,1).ToUpper() + $_.Substring(1) } }) -join ''
}

$changed = @()
$unmatched = @()

$files = Get-ChildItem -Path $root -Recurse -File |
    Where-Object { $_.Extension -in '.tscn', '.tres' -and $_.FullName -notmatch '\\\.godot\\' }

foreach ($f in $files) {
    $text = [System.IO.File]::ReadAllText($f.FullName)
    $orig = $text
    $fileUnmatched = New-Object System.Collections.ArrayList

    $text = [regex]::Replace($text, 'type="Script"(?: uid="[^"]*")? path="res://([^"]+)\.gd"', {
        param($m)
        $rel = $m.Groups[1].Value
        $dir = Split-Path -Path $rel -Parent
        $leaf = Split-Path -Path $rel -Leaf
        # Split-Path 会把手上的 / 归一成 \，后面按 / 拼路径、比前缀，先转回来
        if ($dir) { $dir = $dir.Replace('\', '/') }

        $cand = @()
        $pascal = ConvertTo-Pascal $leaf
        if ($classMap.ContainsKey($pascal)) { $cand += $classMap[$pascal] }
        if ($dir -and $dir -ne '.') { $same = "$dir/$leaf.cs" } else { $same = "$leaf.cs" }
        if (Test-Path -LiteralPath (Join-Path $root $same.Replace('/', '\'))) { $cand += $same }

        $hit = $cand | Select-Object -First 1
        if (-not $hit) {
            # 兜底：Agent 可能给类加了前缀（flower_button.gd -> StartMenuFlowerButton.cs）。
            # 限定"同目录 + 类名以 Pascal(gd 名) 结尾 + 唯一命中"，避免张冠李戴。
            if ($dir -and $dir -ne '.') { $prefix = "$dir/" } else { $prefix = '' }
            $loose = New-Object System.Collections.ArrayList
            foreach ($kv in $classMap.GetEnumerator()) {
                if ($kv.Key.EndsWith($pascal) -and $kv.Value.StartsWith($prefix)) {
                    [void]$loose.Add($kv.Value)
                }
            }
            if ($loose.Count -eq 1) { $hit = $loose[0] }
        }
        if ($hit) {
            return "type=`"Script`" path=`"res://$hit`""
        }
        [void]$fileUnmatched.Add($rel)
        return $m.Value
    })

    foreach ($u in $fileUnmatched) { $unmatched += "$($f.FullName.Substring($root.Length + 1))  <-  $u" }

    if ($text -ne $orig) {
        $rel = $f.FullName.Substring($root.Length + 1)
        if (-not $DryRun) {
            [System.IO.File]::WriteAllText($f.FullName, $text, (New-Object System.Text.UTF8Encoding($false)))
        }
        $changed += $rel
    }
}

$remain = 0
foreach ($f in $files) {
    $t = [System.IO.File]::ReadAllText($f.FullName)
    $remain += ([regex]::Matches($t, 'type="Script"(?: uid="[^"]*")? path="res://[^"]+\.gd"')).Count
}

Write-Output "linked=$($changed.Count) unchanged_gd_refs=$remain dry_run=$($DryRun.IsPresent)"
foreach ($c in $changed) { Write-Output "  + $c" }
Write-Output "still_gd_refs（含尚未移植，正常）：$($unmatched.Count) 处"
