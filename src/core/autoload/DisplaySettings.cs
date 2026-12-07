using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using Godot.Collections;

namespace Pvz;

/// <summary>
/// 画面比例（autoload: DisplaySettings）
///
/// 移植自 `src/core/autoload/display_settings.gd`：
///   · 视口高度恒为 600，屏幕比例只等于改视口宽度；
///   · 可选 4:3 ~ 16:9（800x600 ~ 1066x600）；
///   · 窗口化时先把窗口本身改成所选比例，改不动才退回 KEEP 补边；
///   · 存档在 `user://settings.cfg` 的 [display] 段。
/// </summary>
public partial class DisplaySettings : Node
{
    /// <summary>屏幕比例被改动后发出（参数是新下标）</summary>
    [Signal]
    public delegate void RatioChangedEventHandler(int index);

    public const string SAVE_PATH = "user://settings.cfg";
    public const string SECTION = "display";
    /// <summary>存档里存的键（存宽度而不是下标：以后往中间插预设，老档也不会错位）</summary>
    public const string KEY_WIDTH = "width";

    /// <summary>视口基准高度（原版 mApp-&gt;mHeight，全项目坐标都按它算）</summary>
    public const int BASE_HEIGHT = 600;
    /// <summary>改窗口时的高度下限 / 屏幕可用区四周留的余量（任务栏 + 标题栏）</summary>
    public const int MIN_WINDOW_HEIGHT = 360;
    public const int SCREEN_MARGIN = 80;

    /// <summary>可选项文案与视口宽度，一一对应、从小到大（4:3 → 16:9）</summary>
    public static readonly string[] RATIO_LABELS = { "4:3", "3:2", "16:10", "16:9" };
    public static readonly int[] RATIO_WIDTHS = { 800, 900, 960, 1066 };
    /// <summary>默认项：16:9（1066x600）</summary>
    public const int DEFAULT_INDEX = 3;

    public static DisplaySettings Instance { get; private set; }

    private int _index = DEFAULT_INDEX;

    public override void _EnterTree()
    {
        Instance = this;
    }

    public override void _ExitTree()
    {
        if (Instance == this)
        {
            Instance = null;
        }
    }

    public override void _Ready()
    {
        _index = ResolveIndex(ReadSavedWidth());
        apply();
        Log.Info($"画面：屏幕比例 {get_ratio_label()}，视口 {RATIO_WIDTHS[_index]} × {BASE_HEIGHT}");
    }

    //region 读取

    /// <summary>可选比例的下拉文案，如「4:3（800 × 600）」</summary>
    public Godot.Collections.Array<string> get_options()
    {
        var options = new Godot.Collections.Array<string>();
        for (var i = 0; i < RATIO_WIDTHS.Length; i++)
        {
            options.Add($"{RATIO_LABELS[i]}（{RATIO_WIDTHS[i]} × {BASE_HEIGHT}）");
        }
        return options;
    }

    /// <summary>当前选中项下标（名字不能叫 get_index()：Node 自带同签名方法）</summary>
    public int get_ratio_index()
    {
        return _index;
    }

    /// <summary>当前比例文案，如「16:9」</summary>
    public string get_ratio_label()
    {
        return RATIO_LABELS[_index];
    }

    /// <summary>当前视口尺寸（也就是游戏画面实际占的区域，不含黑边）</summary>
    public Vector2I get_viewport_size()
    {
        return new Vector2I(RATIO_WIDTHS[_index], BASE_HEIGHT);
    }

    //endregion

    //region 修改

    /// <summary>选中第 index 个比例：立即生效并落盘；越界自动夹回合法范围</summary>
    public void set_ratio_index(int index)
    {
        var clamped = Mathf.Clamp(index, 0, RATIO_WIDTHS.Length - 1);
        if (clamped == _index)
        {
            return;
        }
        _index = clamped;
        apply();
        Save();
        EmitSignal(SignalName.RatioChanged, _index);
        CoreEvents.emit(CoreEvents.SETTINGS_RATIO_CHANGED, new GodotDictionary
        {
            { "index", _index },
            { "label", get_ratio_label() },
            { "width", RATIO_WIDTHS[_index] },
        });
        Log.Info($"画面：屏幕比例改为 {get_ratio_label()}，视口 {RATIO_WIDTHS[_index]} × {BASE_HEIGHT}");
    }

    /// <summary>恢复默认（16:9）；已经是默认也再 apply() 一次（把窗口改回 16:9）</summary>
    public void reset_ratio()
    {
        set_ratio_index(DEFAULT_INDEX);
        apply();
    }

    /// <summary>
    /// 把当前比例写给引擎：视口尺寸 + 窗口尺寸 + 拉伸方式。
    /// 窗口化且改得动 → EXPAND 铺满；改不动 → KEEP 补边；全屏 / 最大化 → EXPAND。
    /// </summary>
    public void apply()
    {
        var window = GetWindow();
        if (window == null)
        {
            return;
        }
        window.ContentScaleMode = Window.ContentScaleModeEnum.CanvasItems;
        window.ContentScaleSize = get_viewport_size();
        var resized = FitWindowToRatio();
        var locked = window.Mode == Window.ModeEnum.Windowed && !resized;
        window.ContentScaleAspect = locked
            ? Window.ContentScaleAspectEnum.Keep
            : Window.ContentScaleAspectEnum.Expand;
    }

    /// <summary>
    /// 窗口化时把窗口本身改成所选比例（视口就正好等于比例尺寸，画面铺满、没有黑边）。
    /// 返回窗口现在是否已经是目标比例。
    /// </summary>
    private bool FitWindowToRatio()
    {
        var window = GetWindow();
        if (window == null || window.Mode != Window.ModeEnum.Windowed)
        {
            return false;
        }
        var usable = DisplayServer.ScreenGetUsableRect(window.CurrentScreen);
        if (usable.Size.X <= 0 || usable.Size.Y <= 0)
        {
            return false;
        }
        var target = get_viewport_size();
        // 沿用当前窗口高度（默认 600 → 4:3 就是 800x600），再夹进屏幕可用区
        var maxHeight = Mathf.Max(usable.Size.Y - SCREEN_MARGIN, MIN_WINDOW_HEIGHT);
        var height = Mathf.Clamp(window.Size.Y, MIN_WINDOW_HEIGHT, maxHeight);
        var width = Mathf.RoundToInt((float)height * target.X / target.Y);
        if (width > usable.Size.X)
        {
            width = usable.Size.X;
            height = Mathf.RoundToInt((float)width * target.Y / target.X);
        }
        var size = new Vector2I(width, height);
        if (window.Size != size)
        {
            window.Size = size;
        }
        // 编辑器内嵌运行时窗口尺寸由编辑器接管，赋值会被忽略 —— 读回来对不上就是改不动
        return window.Size == size;
    }

    //endregion

    //region 存档

    private void Save()
    {
        var cfg = new ConfigFile();
        // 先读回原有内容（同文件里还有 [keybindings] / [audio] 段）
        cfg.Load(SAVE_PATH);
        cfg.SetValue(SECTION, KEY_WIDTH, RATIO_WIDTHS[_index]);
        var err = cfg.Save(SAVE_PATH);
        if (err != Error.Ok)
        {
            Log.Warn($"画面：写入 {SAVE_PATH} 失败({(int)err})");
        }
    }

    /// <summary>读存档里的宽度；没有 / 非法值返回 -1</summary>
    private static int ReadSavedWidth()
    {
        var cfg = new ConfigFile();
        if (cfg.Load(SAVE_PATH) != Error.Ok)
        {
            return -1;
        }
        if (!cfg.HasSectionKey(SECTION, KEY_WIDTH))
        {
            return -1;
        }
        var width = cfg.GetValue(SECTION, KEY_WIDTH).AsInt32();
        return width > 0 ? width : -1;
    }

    /// <summary>宽度 → 下标：精确命中就用它，否则取最近的一项</summary>
    private static int ResolveIndex(int width)
    {
        if (width <= 0)
        {
            return DEFAULT_INDEX;
        }
        var best = DEFAULT_INDEX;
        var bestDistance = -1;
        for (var i = 0; i < RATIO_WIDTHS.Length; i++)
        {
            var distance = Mathf.Abs(RATIO_WIDTHS[i] - width);
            if (bestDistance < 0 || distance < bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }
        return best;
    }

    //endregion
}
