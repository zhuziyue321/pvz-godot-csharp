using Godot;

namespace Pvz;

/// <summary>
/// 性能显示（autoload: PerfOverlay）：左上角实时一行「FPS / MSPT」，设置页「性能显示」开关控制。
///
/// 为什么是 autoload：`GlobalUtils.change_scene()` 会把 `current_scene` 整棵换掉，
/// 挂在场景里的读数会跟着标题画面 / 主菜单 / 战斗来回销毁重建；做成常驻层才能「开关一次，全程都看」。
///
/// 两个数怎么来：
///   · FPS —— 引擎自己统计的 `Engine.get_frames_per_second()`（与编辑器调试器同一个口径，约 1 秒刷新一次）；
///   · MSPT —— 一帧的实际毫秒数，用 `Time.GetTicksUsec()` 相邻两帧的墙钟差算（含 vsync 等待，
///     不受 `Engine.time_scale` 影响），再做指数平滑，读数不跳。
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

    private Label _label;

    /// <summary>上一帧的时间戳（微秒）；0 = 刚打开，还没有可算的间隔</summary>
    private ulong _lastUsec;

    /// <summary>上一次刷文字的时间戳（微秒）；0 = 立刻刷</summary>
    private ulong _lastTextUsec;

    /// <summary>平滑后的帧耗时（毫秒）</summary>
    private double _frameMs;

    public override void _Ready()
    {
        Layer = LAYER;
        // 进关卡暂停时读数照样走（不然进度条一停这行就冻住）
        ProcessMode = ProcessModeEnum.Always;
        _label = UiStyle.label("", TEXT_SIZE, TEXT_COLOR);
        _label.AddThemeColorOverride("font_outline_color", TEXT_OUTLINE_COLOR);
        _label.AddThemeConstantOverride("outline_size", TEXT_OUTLINE_SIZE);
        _label.Position = TEXT_POSITION;
        _label.MouseFilter = Control.MouseFilterEnum.Ignore;
        AddChild(_label);
        Visible = false;
        SetProcess(true);
    }

    public override void _Process(double _delta)
    {
        if (!_is_enabled())
        {
            // 关掉：清空文字并连同时间戳一起清掉，下次打开从头算，避免把「关了多久」算进一帧
            if (Visible)
            {
                Visible = false;
                _label.Text = "";
            }
            _lastUsec = 0;
            _lastTextUsec = 0;
            _frameMs = 0.0;
            return;
        }
        Visible = true;
        var now = Time.GetTicksUsec();
        if (_lastUsec != 0)
        {
            var frameMs = (now - _lastUsec) / 1000.0;
            _frameMs = _frameMs <= 0.0 ? frameMs : _frameMs * (1.0 - SMOOTH) + frameMs * SMOOTH;
        }
        _lastUsec = now;
        // 第一帧还没量到间隔（_frameMs = 0）时先不写，免得闪一下「MSPT 0.0ms」
        if (_frameMs > 0.0 && (_lastTextUsec == 0 || now - _lastTextUsec >= UPDATE_INTERVAL_MSEC * 1000))
        {
            _lastTextUsec = now;
            _refresh_text();
        }
    }

    private bool _is_enabled()
    {
        return GameplaySettings.Instance != null && GameplaySettings.Instance.is_show_perf();
    }

    private void _refresh_text()
    {
        _label.Text = $"FPS {Engine.GetFramesPerSecond()}  MSPT {_frameMs:0.0}ms";
    }
}
