# 把 assets/reanim 下 R2Ga 烘出来的文本场景 / 动画重新烘成二进制（.tscn → .scn、.tres → .res）
#
# 为什么：文本场景里每条轨道都内嵌逐帧 Color 字面量，Zombie.tscn 文本 3.7 MB / 解析 4.4 s，
# 同样的资源存二进制只要 110 ms（约 40× 差价），体积也小四成。详见 docs/架构/资源.md §5.2。
#
# 用法（仓库根、先 dotnet build 过一遍，工具本体是 tools/BakeReanimBinary.cs）：
#   powershell -ExecutionPolicy Bypass -File tools/bake_reanim_binary.ps1
#   powershell -ExecutionPolicy Bypass -File tools/bake_reanim_binary.ps1 -KeepText   # 留着文本原件（只出新文件）
#
# 三步，顺序不能换：
#   1. 把 .tscn 里的动画引用 `.tres"` 改写成 `.res"`（Godot 按扩展名选加载器，二进制资源不能挂 .tres）
#   2. 进 Godot 逐个读进内存再 ResourceSaver.save() 出 .res / .scn
#   3. 仓库里引用老路径的 .cs / .md / .json 换成新后缀，默认删掉文本原件

param(
    [switch]$KeepText
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$godot = "C:\Users\zhuziyue321\Desktop\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64.exe"
$reanim = Join-Path $root "assets\reanim"

if (-not (Test-Path -LiteralPath $godot)) {
    Write-Output "result=FAIL"
    Write-Output "找不到 Godot mono 可执行文件：$godot"
    exit 1
}
if (-not (Test-Path -LiteralPath $reanim)) {
    Write-Output "result=FAIL"
    Write-Output "找不到 $reanim"
    exit 1
}

# 按原样读写：保留 BOM 与否，别把中文注释写坏
function Edit-Text([string]$path, [string]$pattern, [string]$replacement) {
    $bytes = [System.IO.File]::ReadAllBytes($path)
    $has_bom = ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF)
    $text = [System.IO.File]::ReadAllText($path)
    $new = [regex]::Replace($text, $pattern, $replacement)
    if ($new -ne $text) {
        $enc = New-Object System.Text.UTF8Encoding($has_bom)
        [System.IO.File]::WriteAllText($path, $new, $enc)
        return $true
    }
    return $false
}

# ---- 1. 场景里的动画引用 .tres → .res ----
$scene_files = Get-ChildItem -LiteralPath $reanim -Recurse -Filter *.tscn -File
$patched = 0
foreach ($file in $scene_files) {
    if (Edit-Text $file.FullName '\.tres"' '.res"') {
        $patched += 1
    }
}
Write-Output "1/3 场景引用改写：$patched / $($scene_files.Count) 份 .tscn 里还有 .tres 引用"

# ---- 2. 进 Godot 烘 ----
# stderr 单独落文件：引擎的 WARNING 会被 PowerShell 包成 ErrorRecord，配合 $ErrorActionPreference = "Stop"
# 会直接终止脚本（`2>&1 |` 那种写法在 Stop 下会炸）。照 test/check_godot.ps1 的口径处理。
$tmpErr = [System.IO.Path]::GetTempFileName()
$tmpOut = [System.IO.Path]::GetTempFileName()
Push-Location $root
try {
    $ErrorActionPreference = "Continue"
    & $godot --headless --path . res://tools/bake_reanim_binary.tscn 2> $tmpErr |
        Out-File -LiteralPath $tmpOut -Encoding utf8
    $code = $LASTEXITCODE
    $ErrorActionPreference = "Stop"
    $log = @(
        (Get-Content -LiteralPath $tmpErr -Raw -Encoding UTF8),
        (Get-Content -LiteralPath $tmpOut -Raw -Encoding UTF8)
    ) -join "`n"
    $log -split "`r?`n" |
        Where-Object { $_ -match '二进制烘焙|SCRIPT ERROR' } |
        ForEach-Object { Write-Output $_.Trim() }
} finally {
    Pop-Location
    Remove-Item -LiteralPath $tmpErr, $tmpOut -Force -ErrorAction SilentlyContinue
}
if ($code -ne 0) {
    Write-Output "result=FAIL"
    Write-Output "Godot 烘焙退出码 = $code"
    exit 1
}

# ---- 3. 换引用 + 删文本原件 ----
$ref_ext = @(".cs", ".md", ".json", ".tscn", ".tres", ".ps1")
$ref_files = @()
foreach ($dir in @("src", "test", "tools", "docs")) {
    $ref_files += Get-ChildItem -LiteralPath (Join-Path $root $dir) -Recurse -File |
        Where-Object { $ref_ext -contains $_.Extension.ToLower() -and $_.FullName -notmatch '\\obj\\|\\bin\\' }
}
$ref_changed = 0
foreach ($file in $ref_files) {
    $hit = Edit-Text $file.FullName '(assets/reanim[^"\s]*?)\.tscn' '$1.scn'
    $hit = (Edit-Text $file.FullName '(assets/reanim[^"\s]*?)\.tres' '$1.res') -or $hit
    if ($hit) {
        $ref_changed += 1
    }
}
Write-Output "3/3 外部引用改写：$ref_changed 个文件"

$text_left = @(Get-ChildItem -LiteralPath $reanim -Recurse -File | Where-Object { $_.Extension -in @(".tscn", ".tres") })
if (-not $KeepText) {
    foreach ($file in $text_left) {
        Remove-Item -LiteralPath $file.FullName -Force
    }
    Write-Output "3/3 已删除文本原件：$($text_left.Count) 份"
} else {
    Write-Output "3/3 保留文本原件：$($text_left.Count) 份（-KeepText）"
}

$scn = @(Get-ChildItem -LiteralPath $reanim -Recurse -File | Where-Object { $_.Extension -eq ".scn" })
$res = @(Get-ChildItem -LiteralPath $reanim -Recurse -File | Where-Object { $_.Extension -eq ".res" })
Write-Output "产物：.scn $($scn.Count) 份 / .res $($res.Count) 份"
Write-Output "result=PASS"
