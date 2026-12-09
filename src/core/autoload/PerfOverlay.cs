using Godot;

namespace Pvz;

/// <summary>
/// 性能显示（autoload: PerfOverlay）：左上角实时一行「FPS / MSPT」，设置页「性能显示」开关控制。
///
/// 为什么是 autoload：`GlobalUtils.change_scene()` 会把 `current_scene` 整棵换掉，
/// 挂在场景里的读数会跟着标题画面 / 主菜单 / 战斗来回销毁重建；做成常驻层才能「开关一次，全程都看」。
///
/// 两个数怎么来：
///   · FPS —— 引擎自己统计的 `Engine.GetFramesPerSecond()`（与编辑器调试器同一个口径，约 1 秒刷新一次）；
///   · MSPT —— 这一帧主线程真正干活的时间（毫秒）：从本帧最早的帧回调（物理 tick / process 开头）掐表，
///     到 `RenderingServer.FramePreDraw`（提交绘制前的最后一刻）为止。开着 vsync 时相邻帧的墙钟差会被
///     刷新率对齐成 16.7ms（60Hz）/ 33.3ms（30Hz），帧再省也永远显示同一个数；这里要的是「这帧用掉了多少
///     预算」，所以掐的是干活那段，不是等 vsync 那段。
///     口径代价：不含 vsync 等待、GPU 与绘制提交本身 —— 卡在显卡上的情况这个数不会跟着涨，要看得看 FPS。
///
/// 帧起点的取法：物理 tick 在 process 之前跑，谁先到谁当起点（同一帧只记第一次，多步物理只认第一步）；
/// 暂停时 process 回调照常（本节点 `PROCESS_MODE_ALWAYS`），读数会掉到接近 0 —— 暂停确实没干活。
///
/// 文字每 [constant UPDATE_INTERVAL_MSEC] 毫秒才刷一次（数字串太密会抖得看不清），
/// 开关关掉时不更新、不显示（`visible = false`），也不留半行残字。
/// </summary>
public partial class PerfOverlay : CanvasLayer
{
    /// <summary>
    /// 画布层号：压在所有场景（0）之上，但在设置面板（128）之下 —— 开面板时读数被面板挡住也不碍事
    /// </summary>
    public const int LAYER = 100;

    /// <summary>左上角留白（像素，1066x600 基准）</summary>
    public static readonly Vector2 TEXT_POSITION = new(8.0f, 4.0f);

    /// <summary>字号（比正文小一号，压在阳光数上方不抢眼）</summary>
    public const int TEXT_SIZE = 14;

    /// <summary>黑描边宽度（压在浅色草坪 / 阳光面板上也看得清）</summary>
    public const int TEXT_OUTLINE_SIZE = 4;

    public static readonly Color TEXT_COLOR = new(1.0f, 1.0f, 1.0f, 1.0f);

    public static readonly Color TEXT_OUTLINE_COLOR = new(0.0f, 0.0f, 0.0f, 0.85f);

    /// <summary>文字刷新间隔（毫秒）</summary>
    public const ulong UPDATE_INTERVAL_MSEC = 200;

    /// <summary>MSPT 平滑系数（新帧占的比例）</summary>
    public const double SMOOTH = 0.1;

    /// <summary>小于这个值（毫秒）时多显示一位小数 —— 帧很省时常在 1ms 以下，一位小数全是 0.0</summary>
    public const double TWO_DECIMALS_BELOW = 10.0;

    private Label _label;

    /// <summary>上一帧刷文字的时间戳（微秒）；0 = 立刻刷</summary>
    private ulong _lastTextUsec;

    /// <summary>平滑后的帧耗时（毫秒）</summary>
    private double _frameMs;

    /// <summary>本次打开后是否已经采到样本（没样本时直接吃第一帧，别拿 0 去平滑）</summary>
    private bool _hasSample;

    /// <summary>本帧起点的时间戳（微秒）；0 = 这一帧还没记过起点</summary>
    private ulong _frameStartUsec;

    public override void _Ready()
    {
        Layer = LAYER;
        // 进关卡暂停时读数照样走（不然进度条一停这行就冻住）
        ProcessMode = ProcessModeEnum.Always;
        // 提交绘制前的最后一刻：掐表到这儿收（再往后就是渲染 / 等 vsync，不算「干活」）
        RenderingServer.FramePreDraw += _on_frame_pre_draw;
        _label = UiStyle.label("", TEXT_SIZE, TEXT_COLOR);
        _label.AddThemeColorOverride("font_outline_color", TEXT_OUTLINE_COLOR);
        _label.AddThemeConstantOverride("outline_size", TEXT_OUTLINE_SIZE);
        _label.Position = TEXT_POSITION;
        _label.MouseFilter = Control.MouseFilterEnum.Ignore;
        AddChild(_label);
        Visible = false;
        SetProcess(true);
        SetPhysicsProcess(true);
    }

    public override void _PhysicsProcess(double _delta)
    {
        // 物理 tick 在 process 之前跑，是这一帧最早的干活点
        if (_is_enabled())
        {
            _mark_frame_start();
        }
    }

    public override void _Process(double _delta)
    {
        if (!_is_enabled())
        {
            // 关掉：清空文字并连同采样一起清掉，下次打开从头算
            if (Visible)
            {
                Visible = false;
                _label.Text = "";
            }
            _lastTextUsec = 0;
            _frameMs = 0.0;
            _hasSample = false;
            _frameStartUsec = 0;
            return;
        }
        Visible = true;
        _mark_frame_start();
        if (!_hasSample)
        {
            return;
        }
        var now = Time.GetTicksUsec();
        if (_lastTextUsec == 0 || now - _lastTextUsec >= UPDATE_INTERVAL_MSEC * 1000)
        {
            _lastTextUsec = now;
            _refresh_text();
        }
    }

    /// <summary>记下这一帧的起点（同一帧只认第一次：物理先到就物理说了算，后面 process 不覆盖）</summary>
    private void _mark_frame_start()
    {
        if (_frameStartUsec == 0)
        {
            _frameStartUsec = Time.GetTicksUsec();
        }
    }

    /// <summary>
    /// 提交绘制前收表：`FramePreDraw` 到帧起点 = 这一帧主线程实际用掉的毫秒数（不含 vsync 等待与 GPU）。
    /// </summary>
    private void _on_frame_pre_draw()
    {
        if (_frameStartUsec == 0)
        {
            return;
        }
        var workMs = (Time.GetTicksUsec() - _frameStartUsec) / 1000.0;
        _frameStartUsec = 0;
        if (!_is_enabled())
        {
            return;
        }
        _frameMs = _hasSample ? _frameMs * (1.0 - SMOOTH) + workMs * SMOOTH : workMs;
        _hasSample = true;
    }

    private bool _is_enabled()
    {
        return GameplaySettings.Instance != null && GameplaySettings.Instance.is_show_perf();
    }

    private void _refresh_text()
    {
        var mspt = _frameMs < TWO_DECIMALS_BELOW ? $"{_frameMs:0.00}" : $"{_frameMs:0.0}";
        _label.Text = $"FPS {Engine.GetFramesPerSecond()}  MSPT {mspt}ms";
    }
}
