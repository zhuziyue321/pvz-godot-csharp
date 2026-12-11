# 烘焙种子包卡面：把每张卡的静态卡面离屏渲染成 50x70 透明 PNG
# 产物：assets/image/card_faces/{plant_<id>|zombie_<id>}.png（要提交）
#
# 用法：
#   powershell -ExecutionPolicy Bypass -File tools/bake_card_faces.ps1
#   powershell -ExecutionPolicy Bypass -File tools/bake_card_faces.ps1 -NoBuild   # 脚本没改时跳过编译
#
# 口径：探针 test/CardFaceBakeProbe.cs 直接用运行时那张 seed_packet_ui.tscn（藏底板 / 价格 / 遮罩），
# 现役代码算缩放 / 落点 / 补头层，和游戏里看到的卡面逐像素同源。
# 必须在窗口模式跑：无头没有渲染设备，截出来是空图（脚本会先拦一次）。
# 新加的植物 / 僵尸卡跑一遍本脚本；不跑也不会坏 —— 运行时找不到烘焙图会回落动画器。
param(
    [switch]$NoBuild
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$godot = "C:\Users\zhuziyue321\Desktop\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64.exe"
if (-not (Test-Path -LiteralPath $godot)) {
    Write-Output "result=FAIL"
    Write-Output "bake: 找不到 Godot mono 可执行文件：$godot"
    exit 1
}

$mutex = New-Object System.Threading.Mutex($false, "Local\pvz-godot-gate")
$locked = $mutex.WaitOne([TimeSpan]::FromMinutes(20))
if (-not $locked) {
    Write-Output "result=FAIL"
    Write-Output "bake: 等锁超时（20 分钟），可能有别的任务卡在构建 / 导入"
    exit 1
}

Push-Location $root
# 日志落 test/out（.gitignore 里已忽略），和别的跑批脚本一致
$outDir = Join-Path $root "test/out"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$logPath = Join-Path $outDir "bake_card_faces.log"
$errPath = Join-Path $outDir "bake_card_faces.err"
$tmpImport = Join-Path $outDir "bake_card_faces.import.log"
try {
    if (-not $NoBuild) {
        $build = & dotnet build --nologo 2>&1 | Out-String
        if ($LASTEXITCODE -ne 0) {
            Write-Output $build
            Write-Output "result=FAIL"
            Write-Output "bake: dotnet build 失败"
            exit 1
        }
    }

    # Godot 会往 stderr 刷引擎告警（大小写不一致之类），别让 ErrorActionPreference 把整轮跑挂掉
    $ErrorActionPreference = "Continue"

    # 先把新脚本 / 场景导入，否则窗口模式跑不起来探针
    & $godot --headless --path . --import 2> $tmpImport | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Write-Output "result=FAIL"
        Write-Output "bake: 首次 --import 失败"
        exit 1
    }

    # 窗口模式：逐卡渲染 + 写 PNG（探针自己 Quit，退出码 0 = 无失败）
    & $godot --path . res://test/card_face_bake_probe.tscn 2> $errPath | Out-File -LiteralPath $logPath -Encoding utf8
    $bakeCode = $LASTEXITCODE

    # 新 PNG 进导入缓存（运行时 ResourceLoader.Exists 才为真）
    & $godot --headless --path . --import 2> $tmpImport | Out-Null
    $importCode = $LASTEXITCODE

    $baked = (Get-ChildItem -LiteralPath (Join-Path $root "assets/image/card_faces") -Filter *.png -ErrorAction SilentlyContinue).Count
    $log = Get-Content -LiteralPath $logPath -Raw -Encoding UTF8 -ErrorAction SilentlyContinue
    Write-Output $log
    if ($bakeCode -ne 0 -or $importCode -ne 0) {
        Write-Output (Get-Content -LiteralPath $errPath -Raw -Encoding UTF8 -ErrorAction SilentlyContinue)
        Write-Output "result=FAIL"
        Write-Output "bake: 退出码 bake=$bakeCode import=$importCode"
        exit 1
    }
    Write-Output "bake: $baked 张卡面 -> assets/image/card_faces"
    Write-Output "result=PASS"
}
finally {
    Pop-Location
    $mutex.ReleaseMutex()
}
