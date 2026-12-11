using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 启动标题画面（TitleScreen）：首帧黑屏 → 草坪标题 + 草皮加载条
///
/// 参照 `../PvZ-Portable-main/src/Lawn/Widget/TitleScreen.cpp`（原版行号基准）：
///   · 背景 titlescreen.jpg、logo 从屏幕上方弹入、logo 下方一条草皮加载条；
///   · 加载条 = dirt 打底 + grass 按进度裁剪 + 前端滚动的草皮卷（SodRollCap）；
///   · 草条与「点击开始」按钮共用同一条 y 轴：按钮 y 由 counter 算出来，
///     草条始终 = 按钮 y - 17（所以整条草皮是**从屏幕下方滑入**的，不是原地出现）；
///   · 进度跨过 11% / 32% / 54% / 72% / 91% 时各冒一株小芽，最后一处是僵尸头；
///     逐帧数据照抄 reanim，见 `LoadBarReanimData`（18fps，播放到末帧保持）。
///
/// ★ 原版 `Update()` 跑在 **100Hz**、靠「帧计数 mTitleStateCounter」算位置；这里把那个计数
///   折成**浮点秒**（1 秒倒数），不再按 tick 步进，也不用 Tween 近似时序：
///   原版 `PvzpAnimateCurve` 的 EASE_IN = t²、BOUNCE = 1-|2t-1|（**冲过头再落回起点**），
///   所以 logo 最终停在 10、按钮最终停在 **534**（529 只是弹跳的最高点，不是终点）。
///   （counter 现在只服务 logo / 按钮 / 草条滑入；进度条本体见下面「条宽度」一条。）
///
/// ★ pivot 差异（最容易错位的一处）：
///   · `DrawImage` 系（标题背景 / logo / dirt / grass）原版坐标是**左上角**；
///   · reanim 子图也是**左上角**：`Reanimation::DrawTrack` 先把矩阵平移 (宽/2, 高/2)，
///     而 `BltMatrix` 的顶点本来就是 (-宽/2,-高/2)，两个半宽正好抵消 —— 平移量落在左上角，
///     旋转/缩放也绕左上角做。对应 Godot 的 `Sprite2D.centered = false`
///     （本项目所有 reanim 角色场景都是这个约定）；按中心摆会整体偏左上半个图。
///   · 唯一用**图片中心**的是草皮卷 SodRollCap：它是 `PvzpScaleRotateTransformMatrix`
///     直接给的矩阵（没有那段 pivot 平移），所以保持默认 `centered = true`。
///   · 旋转符号：原版矩阵在屏幕坐标里等价于「按 -rad 旋转」，Godot 的 `rotation`
///     因此要取相反数（草皮卷 aRotation = -rollLen/180*2π → Godot 用 +rollLen/180*2π）；
///     reanim 的 `&lt;kx&gt;` 因为 `MatrixFromTransform` 内部已取过负号，两负抵消 → 直接用 `kx`，
///     而 `&lt;ky&gt;` 与 `&lt;kx&gt;` 不等时是**斜切**（差 180° 即镜像），要用 Godot 的 `skew` 还原。
///
/// ★ 这里的进度条是**真实的**：`_pump_loading()` 每帧按时间预算把
///   `AssetPreloader.collect_stages()` 里的资源灌进 `AssetRegistry` 缓存 —— 等价于原版的
///   loading thread。加载完成后运行时不再有「第一次取某资源才读盘」的懒加载
///   （清单见 `src/core/resource/AssetPreloader.cs`）。
///
/// ★ 进度按**阶段耗时加权**：加载被拆成若干阶段（`AssetPreloader.collect_stages()` 的资源阶段
///   + 模组装载），每段单独计时；权重取**上次启动实测的该段耗时**
///   （存 `user://load_profile.ini`，首次启动退回「按条数」），段内按已完成条数取比例。
///   于是「条走过的比例」≈「时间过去的比例」，大资源不会一闪而过、小资源不会挤在一小段里。
///   模组一帧装一个（`ModLoader.install_step()`），段内比例按「本次装了几个」算 ——
///   条和「还有多少没装」是同一件事，不会出现「条都走完了还在装模组」。
///
/// ★ 表现基准是 `../stabledecompile-master/Lawn/Widget/TitleScreen.cpp`（原版行为），
///   Dream 只作实现参考。原版的 PopCap logo 段按需求**不实现**（首帧黑屏后直接进标题）。
///
/// ★ **条宽直连进度，不跟时间走**（按需求改制，原版不是这样）：
///   原版 `Update()` 后半段用 `mBarVel` 每 tick 累加宽度，靠「EASE_IN(进度) 对应宽度 − 当前宽度」
///   做加速度修正、再用 `minVel 0.2→0.01 / maxVel 2` 兜底 —— 效果是**条自己按时间爬**，
///   进度只是给它一个松散的牵引，加载早完了条还在走、加载卡住条也照样往前挪。
///   这里改成 `_cur_bar_width = 总宽 × 段内进度`（线性，不再走 EASE_IN 曲线）：
///   条停在哪一格就是加载到了哪一格，加载一完成条立刻满（见 `_update_bar()`）。
///   滑入的 1 秒里仍按原版不给宽度，滑入结束那一刻以当时的进度为零点重映射，
///   这样冒芽触发点还是按顺序一株一株冒，不会开场一起跳出来。
///
/// ★ 加载完成后**必须由玩家点击按钮**才进主菜单（原版 mLoadingThreadComplete 之后
///   等 ButtonDepress / MouseDown）。只有探针 / 无头跑批那几种场合跳过整段界面
///   （见 `_should_skip_animation()`），否则每一次 wait_scene("start_menu") 都会被卡住。
///
/// ★ 画面基准是 16:9 的 1066x600（`project.godot` 用 `canvas_items` + `keep_height`）：
///   窗口比例 16:9~4:3 任意，`Stage` 是居中固定的 1066x600 画布，窄窗口时左右对称裁掉，
///   所以画布里所有坐标都按 1066x600 写死（BAR_X / SPROUT_ORIGIN 已从原版 800 换到 1066）。
///   `Black` 与 `Stage` 之外只有全屏黑底，窗口比 16:9 还宽时露黑。
///   背景已换成 1066x600 自制扩图 `assets/image/ui/ui_title_screen/title_background.png`
///   （原版 titlescreen.jpg 只有 800x600，中心 800 保持 1:1、左右各补 133px）。
///   尺寸与 `Stage` 画布一致，`Bg` 用 `KEEP_ASPECT_CENTERED` 即 1:1 铺满，不再需要镜像补边。
/// </summary>
public partial class TitleScreen : Control
{
    public enum E_State
    {
        /// <summary>首帧之前：纯黑，让窗口先出来</summary>
        WaitFirstDraw,
        /// <summary>草坪标题 + logo 弹入 + 加载条滑入并推进</summary>
        Loading,
        /// <summary>加载完成，等玩家点「点击开始」</summary>
        Ready,
    }

    /// <summary>
    /// 原版 `PvzpCurves` 里用到的两条：
    ///   EASE_IN = t²（`PvzpCurveQuad`）
    ///   BOUNCE  = 1-|2t-1|（`PvzpCurveBounce`，中点冲到终点、末尾又落回起点）
    /// </summary>
    public enum E_Curve
    {
        EaseIn,
        Bounce,
    }

    /// <summary>加载完成后进哪一屏（原版 LoadingCompleted → SelectorScreen）</summary>
    public const string START_MENU_PATH = "res://src/menus/start_menu/start_menu.tscn";

    /// <summary>进入 TITLESTATE_SCREEN 时的过场计数（原版 mTitleStateDuration = 100 tick = 1 秒）</summary>
    public const float COUNTER_SECONDS = 1.0f;

    /// <summary>加载条（原版 mTotalBarWidth / 16:9 基准 1066x600 下的居中坐标）</summary>
    public const float TOTAL_BAR_WIDTH = 314.0f;
    /// <summary>
    /// 草条左端：原版 mStartButton->mX = (mWidth - IMAGE_LOADBAR_DIRT->mWidth) / 2
    /// 基准从原版 800 扩到 16:9 的 1066 后 = (1066 - 321) / 2，居中位置随画布加宽
    /// </summary>
    public const float BAR_X = 372.5f;
    /// <summary>草条相对按钮的 y 偏移：原版 aGrassY = mStartButton->mY - 17</summary>
    public const float BAR_OFFSET_Y = -17.0f;
    /// <summary>dirt 相对草条的 y 偏移：原版 DrawImage(IMAGE_LOADBAR_DIRT, aGrassX, aGrassY + 18)</summary>
    public const float DIRT_OFFSET_Y = 18.0f;
    /// <summary>草皮贴图高度（原版 IMAGE_LOADBAR_GRASS->mHeight）</summary>
    public const float GRASS_HEIGHT = 33.0f;

    /// <summary>logo：counter 100→60 从 -150 落到 10（EASE_IN），60→50 冲到 15 再弹回 10（BOUNCE）</summary>
    public const float LOGO_Y_START = -150.0f;
    public const float LOGO_Y_LAND = 10.0f;
    public const float LOGO_Y_PEAK = 15.0f;
    /// <summary>按钮：counter 60→10 从 650 落到 534（EASE_IN），10→0 冲到 529 再弹回 534（BOUNCE）</summary>
    public const float BUTTON_Y_START = 650.0f;
    public const float BUTTON_Y_LAND = 534.0f;
    public const float BUTTON_Y_PEAK = 529.0f;

    /// <summary>
    /// 加载没完成时条最多走到 99%，避免「条满了却还没进主菜单」的错觉
    /// （条宽直连进度后这条几乎不会生效：进度 &lt; 1 时宽度本来就不到满）
    /// </summary>
    public const float BAR_LIMIT_BEFORE_DONE = 0.99f;
    /// <summary>冒芽触发点（原版 aTriggerPoint 的比例，乘条宽得到**像素**宽度）</summary>
    public static readonly float[] TRIGGER_RATIOS = { 0.11f, 0.32f, 0.54f, 0.72f, 0.91f };
    /// <summary>最后一个触发点换成僵尸头（原版 i == 4）</summary>
    public const int ZOMBIE_HEAD_TRIGGER = 4;
    /// <summary>
    /// 冒芽原点：原版 aPosX = 触发点像素 + 225，aPosY = 511
    /// 225 是原版 800 画面里「条起点 239 − 14」，换成 16:9 基准后同样取「BAR_X − 14」
    /// </summary>
    public static readonly Vector2 SPROUT_ORIGIN = new(BAR_X - 14.0f, 511.0f);

    /// <summary>
    /// 同时在途的线程加载请求上限
    ///
    /// 加载走 `ResourceLoader.load_threaded_request()`（后台线程），主线程只轮询状态 ——
    /// 二级界面 / 战斗界面那批场景单条就要几十到几百毫秒，同步灌会把加载条卡成幻灯片。
    /// 在途上限 &gt; 1 是为了让队列里始终有活干（个别资源类型不支持线程加载，会当场退回同步）。
    /// 预热门类扩到「战斗界面 / 动画场景 / 音效 / 图片全量」后清单九百多条（其中动画 115 份最重），
    /// 上限提到 8：绝大多数是小图小音效，单条耗时远小于线程调度开销，多开几条并发才吃得满盘。
    /// </summary>
    public const int MAX_IN_FLIGHT = 8;

    /// <summary>各阶段耗时的存档（**机器级**：同一台机的读盘速度，与登录哪个用户无关，所以不进 `user://&lt;用户名&gt;/`）</summary>
    public const string LOAD_PROFILE_PATH = "user://load_profile.ini";
    public const string LOAD_PROFILE_SECTION = "stage_ms";
    /// <summary>实测耗时与旧权重的混合比例：磁盘冷 / 热差异能有数倍，取一半压抖动（0 = 只用旧值，1 = 只用这次）</summary>
    public const float WEIGHT_BLEND = 0.5f;
    /// <summary>阶段还没有实测值时每条资源算多少权重（只用于比例 —— 首次启动就等价于「按条数」）</summary>
    public const float DEFAULT_ITEM_WEIGHT = 1.0f;
    /// <summary>模组阶段的阶段名（资源阶段用 `AssetPreloader.STAGE_*`，同一张表都写进 `load_profile.ini`）</summary>
    public const string STAGE_MODS = "模组装载";

    /// <summary>
    /// 按钮文案（原版是翻译键 [LOADING] / [CLICK_TO_START]，
    /// 本项目没有字符串表，直接写最终显示的中文，不把键名显示给玩家）
    /// </summary>
    public const string TEXT_LOADING = "正在加载...";
    public const string TEXT_CLICK_TO_START = "点击开始";

    public const string SFX_FLOWER_PATH = "res://pak/sounds/loadingbar_flower.ogg";
    public const string SFX_ZOMBIE_PATH = "res://pak/sounds/loadingbar_zombie.ogg";
    public const string SFX_CLICK_PATH = "res://pak/sounds/buttonclick.ogg";

    /// <summary>一帧长度（原版 TitleScreen 把 mAnimRate 从 12 改成 18）</summary>
    public const double FRAME_TIME = 1.0 / LoadBarReanimData.FRAME_RATE;

    private ColorRect _black;
    private TextureRect _bg;
    private TextureRect _logo;
    private Control _load_bar;
    private TextureRect _dirt;
    private Sprite2D _grass;
    private Sprite2D _sod_roll;
    private Node2D _sprouts;
    private Button _status;

    private E_State _state = E_State.WaitFirstDraw;
    private bool _finished;
    /// <summary>原版 mTitleStateCounter：1.0 → 0（秒），驱动 logo 与按钮/草条的位置</summary>
    private float _counter = COUNTER_SECONDS;

    /// <summary>条宽重映射的零点（滑入结束那一刻的进度）；-1 = 还没取过</summary>
    private float _bar_start_progress = -1.0f;

    /// <summary>预热清单与进度（`_groups` 是分阶段清单，`_paths` 是摊平后的派发队列）</summary>
    private Godot.Collections.Array<GodotDictionary> _groups = new();
    private readonly List<string> _paths = new();
    /// <summary>已派发条数（含还在后台线程里的）</summary>
    private int _loaded_index;
    /// <summary>已经派发出去、还没取回结果的路径（线程加载在途）</summary>
    private readonly List<string> _in_flight = new();
    /// <summary>模组是否已全部装完（`ModLoader.install_step()` 一次装一个）</summary>
    private bool _mods_installed;
    /// <summary>本次要装的模组个数 / 开始装之前的已装个数（后者用来把「本次装了几个」数出来）</summary>
    private int _mods_total;
    private int _mods_base;
    /// <summary>路径 → `_stages` 下标（回填阶段完成数 / 起停计时用；`collect_stages()` 已去重，一条路径只属一个阶段）</summary>
    private readonly Dictionary<string, int> _stage_of_path = new();
    /// <summary>进度阶段表：`{name, kind("paths"/"cards"/"mods"), count, weight, done, started}`</summary>
    private readonly List<Stage> _stages = new();
    /// <summary>各阶段权重之和（`_current_progress()` 的分母）</summary>
    private double _total_weight;
    /// <summary>本次运行的阶段耗时（毫秒）：阶段名 → ms，收尾时混进存档</summary>
    private readonly Dictionary<string, double> _stage_ms = new();
    /// <summary>阶段开始的时刻（`Time.get_ticks_msec()`）：阶段名 → ticks，阶段收尾时算差值</summary>
    private readonly Dictionary<string, ulong> _stage_started_msec = new();
    /// <summary>进入加载态的时刻（只在日志里报各段耗时）</summary>
    private ulong _load_start_msec;
    /// <summary>原版 mLoadingThreadComplete</summary>
    private bool _thread_complete;

    /// <summary>当前草皮可见宽度（像素）：= 总宽 × 加载进度（见 `_update_bar()`，不是按时间累加出来的）</summary>
    private float _cur_bar_width;
    /// <summary>哪些触发点已经冒过芽（防止同一触发点重复生成）</summary>
    private bool[] _triggered = System.Array.Empty<bool>();

    /// <summary>一条进度阶段（源版是 Dictionary；纯内部结构用强类型）</summary>
    private sealed class Stage
    {
        public string name;
        /// <summary>"paths" / "mods"</summary>
        public string kind;
        public int count;
        public double weight;
        public int done;
        public bool started;
    }

    /// <summary>一条 track 展开后的一帧位姿（时间轴已换成绝对秒）</summary>
    private sealed class Pose
    {
        public double t;
        public Vector2 pos;
        public float rot;
        public float skew;
        public Vector2 scale;
    }

    public override void _Ready()
    {
        // 原版 `Music::MusicTitleScreenInit()`：标题画面起就放 Crazy Dave 主题曲，
        // 一直放到进关为止（`SoundManager` 是 autoload，切场景不打断）
        SoundManager.Instance.play_music(MusicTracks.MUSIC_TUNE_TITLE_CRAZY_DAVE_MAIN_THEME);
        _black = GetNode<ColorRect>("Black");
        _bg = GetNode<TextureRect>("Stage/Bg");
        _logo = GetNode<TextureRect>("Stage/Logo");
        _load_bar = GetNode<Control>("Stage/LoadBar");
        _dirt = GetNode<TextureRect>("Stage/LoadBar/Dirt");
        _grass = GetNode<Sprite2D>("Stage/LoadBar/Grass");
        _sod_roll = GetNode<Sprite2D>("Stage/LoadBar/SodRollCap");
        _sprouts = GetNode<Node2D>("Stage/Sprouts");
        _status = GetNode<Button>("Stage/Status");

        _triggered = new bool[TRIGGER_RATIOS.Length];

        _load_bar.Visible = false;
        _status.Visible = false;
        _bg.Visible = false;
        _logo.Visible = false;
        _sod_roll.Visible = false;
        _black.Visible = true;

        _status.Pressed += _on_status_pressed;

        // 无头（CI / 探针）与探针跑批没有观看者：跳过 logo / 加载条动画，直接进主菜单。
        // 探针等 start_menu 的超时只有几秒，不能被这段启动动画吃掉。
        // 模组仍要装：探针可能就是要验模组改出来的行为（同步装完，没有加载条可推进）。
        if (_should_skip_animation())
        {
            ModLoader.Instance.prepare_install();
            ModLoader.Instance.install_all();
            _finish();
            return;
        }

        _groups = AssetPreloader.collect_stages();
        _paths.Clear();
        foreach (var group in _groups)
        {
            foreach (var path in group["paths"].AsGodotArray())
            {
                _paths.Add(path.AsString());
            }
        }
    }

    /// <summary>
    /// 本次启动是否需要跳过启动动画
    ///
    /// 两种场合跳过：无头跑批 / 命令行 --scenario=（C# 版没有编辑器注入的 .gd 探针，原来那条已删）。
    /// 判定必须与 `DebugChannel` 注入 autopilot 的条件一致，否则探针会卡在标题画面。
    /// </summary>
    private bool _should_skip_animation()
    {
        if (DisplayServer.GetName() == "headless")
        {
            return true;
        }
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            if (arg.StartsWith("--scenario="))
            {
                return true;
            }
        }
        foreach (var arg in OS.GetCmdlineArgs())
        {
            if (arg.StartsWith("--scenario="))
            {
                return true;
            }
        }
        return false;
    }

    public override void _Process(double delta)
    {
        if (_finished)
        {
            return;
        }
        switch (_state)
        {
            case E_State.WaitFirstDraw:
                _enter_loading();
                break;
            case E_State.Loading:
                // 真实加载每帧都推进（原版的 loading thread 与 UI 帧无关）
                _thread_complete = _pump_loading();
                // counter（入场动画）按秒走，条宽按加载进度走
                _advance_time((float)delta);
                _apply_layout();
                break;
            case E_State.Ready:
                // 加载完就停在这里等玩家点按钮，不再自己往下走
                break;
        }
    }

    /// <summary>
    /// 过场计数倒数 + 进度条刷新
    ///
    /// counter 是**入场动画**的时间轴（logo / 按钮 / 草条滑入），到点后条宽按加载进度刷新 ——
    /// 条本身不再跟时间走，只有这段 1 秒滑入还按秒算。
    /// </summary>
    private void _advance_time(float delta)
    {
        if (_counter > 0.0f)
        {
            _counter = Mathf.Max(_counter - delta, 0.0f);
        }
        if (_state != E_State.Loading || _counter > 0.0f)
        {
            return;
        }
        _update_bar();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_finished || !@event.IsPressed())
        {
            return;
        }
        if (!(@event is InputEventMouseButton || @event is InputEventKey))
        {
            return;
        }
        if (_state == E_State.Ready)
        {
            GetViewport().SetInputAsHandled();
            Log.Info($"标题画面：任意点击 / 按键进入主菜单（{@event.GetClass()}）");
            _finish();
        }
    }

    //region 状态迁移

    private void _enter_loading()
    {
        _state = E_State.Loading;
        _black.Visible = false;
        _bg.Visible = true;
        _logo.Visible = true;
        _load_bar.Visible = true;
        _status.Visible = true;
        // 加载中按钮不可点（原版 mStartButton->mDisabled = true）
        _status.Disabled = true;
        _status.MouseFilter = Control.MouseFilterEnum.Ignore;
        _status.Text = TEXT_LOADING;

        _counter = COUNTER_SECONDS;
        _thread_complete = false;
        _in_flight.Clear();
        _loaded_index = 0;
        _mods_installed = false;
        // 待装模组的队列现在就排好：进度条的权重表要含它们，否则资源一读完进度就报 1.0；
        // 建实例 / 补依赖这点耗时也正好落在 logo 与草条滑入的那一秒里（原版这段时间也只跑后台线程）
        _mods_base = _installed_mod_count();
        _mods_total = ModLoader.Instance.prepare_install();
        _build_stages();
        _load_start_msec = Time.GetTicksMsec();
        _cur_bar_width = 0.0f;
        _bar_start_progress = -1.0f;
        _dirt.Position = new Vector2(0.0f, DIRT_OFFSET_Y);
        _apply_layout();
    }

    /// <summary>原版 mStartButton->Resize(mStartButton->mX, aButtonY, ...) + aGrassY = mY - 17</summary>
    private void _set_button_y(float button_y)
    {
        _status.Position = new Vector2(BAR_X, button_y);
        _load_bar.Position = new Vector2(BAR_X, button_y + BAR_OFFSET_Y);
    }

    private void _enter_ready()
    {
        if (_state == E_State.Ready)
        {
            return;
        }
        _state = E_State.Ready;
        // 条走满：换文案 + 放开按钮（原版 mStartButton->mLabel = [CLICK_TO_START] / SetDisabled(false)）
        _status.Text = TEXT_CLICK_TO_START;
        _status.Disabled = false;
        _status.MouseFilter = Control.MouseFilterEnum.Stop;
        Log.Info($"标题画面：资源加载完成（{_paths.Count} 条，{_elapsed_sec():F2} s，缓存 {AssetRegistry.get_cached_count()} 条），等待玩家点击开始");
        CoreEvents.emit(CoreEvents.CORE_TITLE_SCREEN_READY, new GodotDictionary
        {
            { "resource_count", _paths.Count },
            { "cached_count", AssetRegistry.get_cached_count() },
        });
        _log_stage_timing();
        _save_stage_ms();
        // 角色动画（`assets/reanim` 整目录）已经在加载条里读完了，这里不再往后台队列里补：
        // 进关 / 选卡 / 图鉴命中缓存直接建，第一只僵尸、第一张卡都不再现读场景。
    }

    /// <summary>点「点击开始」：播按钮音效后进主菜单（原版 ButtonDepress → LoadingCompleted）</summary>
    private void _on_status_pressed()
    {
        if (_state != E_State.Ready || _finished)
        {
            return;
        }
        _play_sfx(SFX_CLICK_PATH);
        Log.Info("标题画面：点击「点击开始」按钮，进入主菜单");
        _finish();
    }

    /// <summary>进入主菜单（只做一次）</summary>
    private void _finish()
    {
        if (_finished)
        {
            return;
        }
        _finished = true;
        SetProcess(false);
        Log.Info($"标题画面：加载完成（预热 {_loaded_index}/{_paths.Count} 条资源，缓存 {AssetRegistry.get_cached_count()} 条），进入主菜单");
        // `--scenario=` 跑批：由驱动接管（自己决定进主菜单还是直接进关），不再走正常切换
        if (ScenarioRunner.try_run(this))
        {
            return;
        }
        GlobalUtils.Instance.change_scene(START_MENU_PATH);
    }

    //endregion

    //region 过场计时 + 进度条

    /// <summary>
    /// 刷新条宽：**宽度 = 总宽 × 进度**，条停在哪就是加载到哪（不按时间累加）
    ///
    /// 对比原版 `TitleScreen::Update()` 后半段：原版 `mCurBarWidth += mBarVel` 是时间积分，
    /// 进度只通过「EASE_IN(进度) 宽度 − 当前宽度」的加速度松散牵引，所以条会按自己的节奏爬 ——
    /// 加载早就完了条还在走、某一条卡住条也照样往前挪。这里改成直接映射：
    ///   · 零点在滑入结束那一帧取（`_bar_start_progress`），段内进度线性映射到 0~总宽；
    ///     这样冒芽触发点还是按 11/32/54/72/91% 的顺序一株一株来，不会开场一次性跳出来。
    ///   · 加载线程一完成就置满并进 Ready —— 条满 = 加载真的完，不会再出现「满了还在等」。
    ///   · 不再用 EASE_IN 曲线（曲线会让条位和真实进度不成比例，与「直连进度」相矛盾）。
    /// </summary>
    private void _update_bar()
    {
        var progress = _current_progress();

        if (_bar_start_progress < 0.0f)
        {
            // 滑入刚结束：以此刻的进度为零点（已经加载完就记 1.0，下面直接置满）
            _bar_start_progress = progress;
        }

        var loading_percent = 1.0f;
        if (_bar_start_progress < 1.0f)
        {
            loading_percent = (progress - _bar_start_progress) / (1.0f - _bar_start_progress);
        }
        loading_percent = Mathf.Clamp(loading_percent, 0.0f, 1.0f);
        if (!_thread_complete)
        {
            loading_percent = Mathf.Min(loading_percent, BAR_LIMIT_BEFORE_DONE);
        }

        var prev_width = _cur_bar_width;
        _cur_bar_width = TOTAL_BAR_WIDTH * loading_percent;
        _fire_triggers(prev_width);

        if (_thread_complete)
        {
            _cur_bar_width = TOTAL_BAR_WIDTH;
            _enter_ready();
        }
    }

    /// <summary>原版 Draw() 里每帧算的 logo y / 按钮 y（counter 已折成秒：1.0 → 0）</summary>
    private void _apply_layout()
    {
        if (_state == E_State.WaitFirstDraw)
        {
            return;
        }

        float logo_y;
        if (_counter > 0.6f)
        {
            logo_y = _animate_curve(1.0f, 0.6f, _counter,
                LOGO_Y_START, LOGO_Y_LAND, E_Curve.EaseIn);
        }
        else
        {
            logo_y = _animate_curve(0.6f, 0.5f, _counter,
                LOGO_Y_LAND, LOGO_Y_PEAK, E_Curve.Bounce);
        }
        _logo.Position = new Vector2(_logo.Position.X, Mathf.Round(logo_y));

        float button_y;
        if (_counter > 0.1f)
        {
            button_y = _animate_curve(0.6f, 0.1f, _counter,
                BUTTON_Y_START, BUTTON_Y_LAND, E_Curve.EaseIn);
        }
        else
        {
            button_y = _animate_curve(0.1f, 0.0f, _counter,
                BUTTON_Y_LAND, BUTTON_Y_PEAK, E_Curve.Bounce);
        }
        _set_button_y(Mathf.Round(button_y));

        // 条的视觉只跟 mCurBarWidth 走，滑入阶段（counter > 0）原版也在画草皮卷
        _apply_bar_visual();
    }

    /// <summary>
    /// 原版 `PvzpAnimateCurve`：时间轴上取曲线值，两端夹住
    /// （注意 BOUNCE 在 t &gt;= 1 时原版返回的是**起点**，所以按钮最终停在 534 而不是 529）
    /// </summary>
    private static float _animate_curve(float t_start, float t_end, float t_age,
        float p_start, float p_end, E_Curve curve)
    {
        var t = (t_age - t_start) / (t_end - t_start);
        if (t <= 0.0f)
        {
            return p_start;
        }
        if (t >= 1.0f)
        {
            return curve == E_Curve.Bounce ? p_start : p_end;
        }
        var warped = curve == E_Curve.EaseIn ? t * t : 1.0f - Mathf.Abs(2.0f * t - 1.0f);
        return (p_end - p_start) * warped + p_start;
    }

    //endregion

    //region 加载与进度条

    /// <summary>
    /// 把清单灌进 AssetRegistry；返回是否已全部加载完
    ///
    /// 走 `ResourceLoader.load_threaded_request()`（后台线程），主线程每帧只做两件事：
    /// 收已完成的结果（塞进 `AssetRegistry` 缓存）、把队列补到 `MAX_IN_FLIGHT`。
    /// 这样加载条与 logo 动画不会因为一条大场景读完而卡一下。
    /// 个别资源类型不支持线程加载（返回非 OK / 状态是 FAILED）时，当场退回同步读那一条，
    /// 最终结果与以前的逐条同步 `warm_up()` 完全一致。
    /// </summary>
    private bool _pump_loading()
    {
        // 1. 收取已完成的
        var still = new List<string>();
        foreach (var path in _in_flight)
        {
            var status = ResourceLoader.LoadThreadedGetStatus(path);
            if (status == ResourceLoader.ThreadLoadStatus.InProgress)
            {
                still.Add(path);
            }
            else if (status == ResourceLoader.ThreadLoadStatus.Loaded)
            {
                AssetRegistry.cache_resource(path, ResourceLoader.LoadThreadedGet(path));
                _on_path_completed(path);
            }
            else
            {
                // 失败 / 资源无效：退回同步读（取不到时 AssetRegistry 自己会 Log.error）
                AssetRegistry.get_resource(path);
                _on_path_completed(path);
            }
        }
        _in_flight.Clear();
        _in_flight.AddRange(still);
        // 2. 补派发，直到在途数到上限或清单派完
        while (_in_flight.Count < MAX_IN_FLIGHT && _loaded_index < _paths.Count)
        {
            var path = _paths[_loaded_index];
            _loaded_index += 1;
            _on_path_dispatched(path);
            if (ResourceLoader.LoadThreadedRequest(path) == Error.Ok)
            {
                _in_flight.Add(path);
            }
            else
            {
                AssetRegistry.get_resource(path);
                _on_path_completed(path);
            }
        }
        if (_in_flight.Count > 0 || _loaded_index < _paths.Count)
        {
            return false;
        }
        // 3. 资源清单灌完再跑模组的全局 install()：**一帧装一个**，
        // 装好一个段内比例就往前走一截
        if (!_mods_installed)
        {
            // 只有真要装模组才计时（待装 0 个时这一段不存在，别往存档里写一条假的 0）
            if (_mods_total > 0 && !_stage_started_msec.ContainsKey(STAGE_MODS))
            {
                _stage_started_msec[STAGE_MODS] = Time.GetTicksMsec();
            }
            _mods_installed = ModLoader.Instance.install_step();
            if (_mods_installed)
            {
                _finish_stage(STAGE_MODS);
            }
        }
        return _mods_installed;
    }

    /// <summary>从进入加载态到现在的秒数（只在日志里报各段耗时）</summary>
    private float _elapsed_sec()
    {
        return (Time.GetTicksMsec() - _load_start_msec) / 1000.0f;
    }

    /// <summary>
    /// 当前总体进度 = Σ(阶段权重 × 段内完成比例) / 权重总和
    ///
    /// ★ 段内比例用**读完**的条数（`_on_path_completed()` 回填）而不是已派发条数：派发是抢在后台线程
    ///   前面跑的，按它算会在最后几条大资源还在读时就把进度报成 1.0，条提前贴满。
    /// </summary>
    private float _current_progress()
    {
        if (_total_weight <= 0.0)
        {
            return 1.0f;
        }
        var done = 0.0;
        foreach (var stage in _stages)
        {
            if (stage.count <= 0)
            {
                continue;
            }
            var finished = System.Math.Min(_stage_done(stage), stage.count);
            done += stage.weight * finished / stage.count;
        }
        return Mathf.Clamp((float)(done / _total_weight), 0.0f, 1.0f);
    }

    /// <summary>某一阶段已完成的条目数（资源阶段由 `_on_path_completed()` 回填，另两段现算）</summary>
    private int _stage_done(Stage stage)
    {
        if (stage.kind == "mods")
        {
            // 收尾了就直接算满：某个模组 `install()` 失败时 `installed_mods` 不会 +1，
            // 按计数算会让条永远差一点、`_enter_ready()` 永远等不到
            if (_mods_installed)
            {
                return stage.count;
            }
            return _installed_mod_count() - _mods_base;
        }
        return stage.done;
    }

    //region 阶段计时与加权

    /// <summary>
    /// 组进度阶段表：`AssetPreloader.collect_stages()` 的资源阶段 + 模组装载
    ///
    /// 权重取**上次启动实测的该段耗时**（`user://load_profile.ini`）；没有实测值时按「已实测阶段的
    /// 平均每条耗时」折算 —— 一个实测都没有就退化成「每条 1 权重」，即表现与旧版「按条数」一致。
    /// </summary>
    private void _build_stages()
    {
        _stages.Clear();
        _stage_of_path.Clear();
        _stage_ms.Clear();
        _stage_started_msec.Clear();
        var saved = _load_stage_ms();
        // 反推「每条资源大约多少毫秒」：给没有实测值的阶段（新加的路径组 / 新开的模组）兜一个量纲一致的值
        var known_ms = 0.0;
        var known_items = 0;
        foreach (var group in _groups)
        {
            var group_name = group["name"].AsString();
            if (saved.ContainsKey(group_name))
            {
                known_ms += saved[group_name];
                known_items += group["paths"].AsGodotArray().Count;
            }
        }
        if (saved.ContainsKey(STAGE_MODS) && _mods_total > 0)
        {
            known_ms += saved[STAGE_MODS];
            known_items += _mods_total;
        }
        var ms_per_item = known_items > 0 ? known_ms / known_items : DEFAULT_ITEM_WEIGHT;
        foreach (var group in _groups)
        {
            var group_name = group["name"].AsString();
            var group_paths = group["paths"].AsGodotArray();
            var index = _stages.Count;
            // 阶段自带「每条多少毫秒」的兜底（目前只有动画场景有）：没有实测值时按它加权，
            // 否则会退化成「一条算 1」，把最贵的一段压成一条细窄的条宽（见 AssetPreloader.ANIM_ITEM_MS）
            var item_ms = group.ContainsKey("item_ms") ? group["item_ms"].AsDouble() : ms_per_item;
            _stages.Add(new Stage
            {
                name = group_name,
                kind = "paths",
                count = group_paths.Count,
                weight = _stage_weight(saved, group_name, group_paths.Count, item_ms),
                done = 0,
                started = false,
            });
            foreach (var path in group_paths)
            {
                _stage_of_path[path.AsString()] = index;
            }
        }
        if (_mods_total > 0)
        {
            _stages.Add(new Stage
            {
                name = STAGE_MODS,
                kind = "mods",
                count = _mods_total,
                weight = _stage_weight(saved, STAGE_MODS, _mods_total, ms_per_item),
                done = 0,
                started = false,
            });
        }
        _total_weight = 0.0;
        foreach (var stage in _stages)
        {
            _total_weight += stage.weight;
        }
    }

    /// <summary>一个阶段的权重（毫秒）：有实测用实测，没有就按条数折算；下限 1 毫秒，避免分母为 0</summary>
    private static double _stage_weight(Dictionary<string, double> saved, string stage_name, int count, double ms_per_item)
    {
        var weight = count * ms_per_item;
        if (saved.ContainsKey(stage_name))
        {
            weight = saved[stage_name];
        }
        return System.Math.Max(weight, 1.0);
    }

    /// <summary>一条资源派发出去：它所在阶段的计时从这一条开始算</summary>
    private void _on_path_dispatched(string path)
    {
        if (!_stage_of_path.TryGetValue(path, out var index))
        {
            return;
        }
        var stage = _stages[index];
        if (stage.started)
        {
            return;
        }
        stage.started = true;
        _stage_started_msec[stage.name] = Time.GetTicksMsec();
    }

    /// <summary>一条资源读完（线程取回或退回同步读）：段内计数 +1；该段最后一条读完就记这一段的耗时</summary>
    private void _on_path_completed(string path)
    {
        if (!_stage_of_path.TryGetValue(path, out var index))
        {
            return;
        }
        var stage = _stages[index];
        stage.done += 1;
        if (stage.done >= stage.count)
        {
            _finish_stage(stage.name);
        }
    }

    /// <summary>记一段的耗时并打一行日志（同一段只记一次：开始时刻取走就不再重复）</summary>
    private void _finish_stage(string stage_name)
    {
        if (!_stage_started_msec.TryGetValue(stage_name, out var started))
        {
            return;
        }
        var ms = (double)(Time.GetTicksMsec() - started);
        _stage_started_msec.Remove(stage_name);
        _stage_ms[stage_name] = ms;
        Log.Info($"标题画面：阶段「{stage_name}」完成（{ms / 1000.0:F2} s）");
    }

    /// <summary>读上次启动实测的各阶段耗时（毫秒）：机器级存档，没有 / 读失败就返回空表</summary>
    private static Dictionary<string, double> _load_stage_ms()
    {
        var result = new Dictionary<string, double>();
        var config = new ConfigFile();
        if (config.Load(LOAD_PROFILE_PATH) != Error.Ok)
        {
            return result;
        }
        if (!config.HasSection(LOAD_PROFILE_SECTION))
        {
            return result;
        }
        foreach (var stage_key in config.GetSectionKeys(LOAD_PROFILE_SECTION))
        {
            result[stage_key] = config.GetValue(LOAD_PROFILE_SECTION, stage_key).AsDouble();
        }
        return result;
    }

    /// <summary>把本次实测混进存档（旧值与本次各半）：下次启动的加载条就按这次的耗时加权</summary>
    private void _save_stage_ms()
    {
        if (_stage_ms.Count == 0)
        {
            return;
        }
        var config = new ConfigFile();
        config.Load(LOAD_PROFILE_PATH);
        foreach (var pair in _stage_ms)
        {
            var measured = pair.Value;
            var weight = measured;
            if (config.HasSectionKey(LOAD_PROFILE_SECTION, pair.Key))
            {
                weight = Mathf.Lerp((float)config.GetValue(LOAD_PROFILE_SECTION, pair.Key).AsDouble(), (float)measured, WEIGHT_BLEND);
            }
            config.SetValue(LOAD_PROFILE_SECTION, pair.Key, weight);
        }
        var err = config.Save(LOAD_PROFILE_PATH);
        if (err != Error.Ok)
        {
            Log.Error($"标题画面：阶段耗时存档写不进去（{LOAD_PROFILE_PATH}，err={(int)err}），下次启动仍按旧权重");
        }
    }

    /// <summary>各阶段耗时汇总成一行（挑「哪一段最贵」时看这条）</summary>
    private void _log_stage_timing()
    {
        if (_stage_ms.Count == 0)
        {
            return;
        }
        var parts = new List<string>();
        var total = 0.0;
        foreach (var pair in _stage_ms)
        {
            total += pair.Value;
            parts.Add($"{pair.Key} {pair.Value / 1000.0:F2}s");
        }
        Log.Info($"标题画面：各阶段耗时 {string.Join(" / ", parts)}（阶段合计 {total / 1000.0:F2} s / 全程 {_elapsed_sec():F2} s）");
    }

    //endregion

    /// <summary>
    /// 已经装好的模组个数（`installed_mods` 里值为 true 的条数）
    ///
    /// 不能用 `installed_mods.size()`：运行期关掉的模组会留一个 `false` 在那张表里。
    /// </summary>
    private int _installed_mod_count()
    {
        var count = 0;
        foreach (var value in ModLoader.Instance.installed_mods.Values)
        {
            if (value.AsBool())
            {
                count += 1;
            }
        }
        return count;
    }

    /// <summary>条的外观：grass 裁剪宽度 + 前端滚动的草皮卷（原版 Draw 里那段）</summary>
    private void _apply_bar_visual()
    {
        if (_cur_bar_width >= TOTAL_BAR_WIDTH)
        {
            // 原版满了之后走另一个分支：整张 grass 不裁剪地画在 aGrassX（左上角对齐）
            _grass.Visible = true;
            _grass.Position = Vector2.Zero;
            _grass.RegionRect = new Rect2(0.0f, 0.0f, TOTAL_BAR_WIDTH, GRASS_HEIGHT);
            _sod_roll.Visible = false;
            return;
        }

        // 原版 ClipRect(240, aGrassY, mCurBarWidth, ...)：grass 从 239 开始画，
        // 但可见区域从 240 起 —— 也就是最左 1px 永远被裁掉。
        // 这里用 region 裁纹理达到同样效果（region 起点 1 = 屏幕 240）
        _grass.Visible = _cur_bar_width > 0.0f;
        _grass.Position = new Vector2(1.0f, 0.0f);
        _grass.RegionRect = new Rect2(1.0f, 0.0f, Mathf.Max(_cur_bar_width, 0.0f), GRASS_HEIGHT);

        // 草皮卷：原版 PvzpScaleRotateTransformMatrix 的平移量是**图片中心**（Sprite2D 默认 centered）
        var roll_len = _cur_bar_width * 0.94f;
        var roll_scale = Mathf.Lerp(1.0f, 0.5f, Mathf.Clamp(_cur_bar_width / TOTAL_BAR_WIDTH, 0.0f, 1.0f));
        _sod_roll.Visible = true;
        _sod_roll.Position = new Vector2(11.0f + roll_len, -3.0f - 35.0f * roll_scale + 35.0f);
        // 原版 aRotation = -rollLen / 180 * 2π 传给 PvzpScaleRotateTransformMatrix；
        // 那个矩阵在屏幕坐标里等价于「按 -rad 旋转」，所以 Godot 的 rotation 要取 +rollLen/180*2π
        _sod_roll.Rotation = roll_len / 180.0f * Mathf.Tau;
        _sod_roll.Scale = new Vector2(roll_scale, roll_scale);
    }

    /// <summary>条跨过触发点时冒芽（原版 Update 末尾那段循环）</summary>
    private void _fire_triggers(float prev_width)
    {
        for (var i = 0; i < TRIGGER_RATIOS.Length; i++)
        {
            if (_triggered[i])
            {
                continue;
            }
            var trigger_width = TOTAL_BAR_WIDTH * TRIGGER_RATIOS[i];
            if (prev_width < trigger_width && _cur_bar_width >= trigger_width)
            {
                _triggered[i] = true;
                _spawn_trigger(i, trigger_width);
            }
        }
    }

    //endregion

    //region 冒芽 / 僵尸头

    /// <summary>原版 AddReanimation 那一整段：定位、翻转、缩放、音效</summary>
    private void _spawn_trigger(int index, float trigger_width)
    {
        var pos = new Vector2(trigger_width + SPROUT_ORIGIN.X, SPROUT_ORIGIN.Y);
        if (index == ZOMBIE_HEAD_TRIGGER)
        {
            // 原版：僵尸头位置比芽再左移 20px，并且这一处叠两声
            _spawn_reanim(pos + new Vector2(-20.0f, 0.0f), LoadBarReanimData.ZOMBIE_TRACKS, false, Vector2.One);
            _play_sfx(SFX_FLOWER_PATH);
            _play_sfx(SFX_ZOMBIE_PATH);
            return;
        }
        // i == 1 / 3 水平翻转；i == 2 上移 5px 并放大 1.1x1.3（原版 OverrideScale）
        var flip = index == 1 || index == 3;
        var extra_scale = Vector2.One;
        if (index == 2)
        {
            pos.Y -= 5.0f;
            extra_scale = new Vector2(1.1f, 1.3f);
        }
        _spawn_reanim(pos, LoadBarReanimData.SPROUT_TRACKS, flip, extra_scale);
        _play_sfx(SFX_FLOWER_PATH);
    }

    /// <summary>起一段 reanim：轨道数组顺序 = 原版 track 顺序 = 绘制顺序</summary>
    private void _spawn_reanim(Vector2 pos, Godot.Collections.Array<GodotDictionary> tracks, bool flip, Vector2 extra_scale)
    {
        var root = new Node2D();
        root.Position = pos;
        root.Scale = new Vector2(flip ? -1.0f : 1.0f, 1.0f) * extra_scale;
        _sprouts.AddChild(root);
        foreach (var track in tracks)
        {
            var texture = AssetRegistry.get_texture(track["image"].AsString());
            if (texture == null)
            {
                continue;
            }
            var sprite = new Sprite2D();
            sprite.Texture = texture;
            // 原版 reanim 子图的 (x,y) 是**左上角**（见文件头 pivot 说明）
            sprite.Centered = false;
            sprite.Visible = false;
            root.AddChild(sprite);
            _play_track(sprite, track["frames"].AsGodotArray());
        }
    }

    /// <summary>
    /// 播一条 track：缺省字段沿用上一帧（原版 ReanimationFillInMissingData）
    ///
    /// 时间轴 = 每个关键帧的**绝对帧号 × FRAME_TIME**。原版第一帧之前该 track 的 `&lt;f&gt;` 是 -1
    /// （不画），所以第一段关键帧到点才「显形并直接贴到位姿」，不能从 (0,0)/1 倍尺寸插值过去
    /// —— 否则小芽会先从原点长一遍，看起来就是「花和芽的位置略偏」。
    ///
    /// 位姿换算：原版 `MatrixFromTransform` 用 `&lt;kx&gt;`/`&lt;ky&gt;` 两个角，`kx == ky` 时是纯旋转，
    /// 不等时是斜切（差 180° 就是镜像）。Godot 对应 `rotation = kx`、`skew = ky - kx`
    /// （与 `animation/` 里 R2Ga 转换出来的 `.tres` 用的是同一套字段）。
    /// </summary>
    private void _play_track(Sprite2D sprite, Godot.Collections.Array frames)
    {
        var timeline = new List<Pose>();
        var cur_pos = Vector2.Zero;
        var cur_kx = 0.0f;
        var cur_ky = 0.0f;
        var cur_scale = Vector2.One;
        var prev_frame = 0;
        foreach (var key_variant in frames)
        {
            var key = key_variant.AsGodotDictionary();
            var frame_no = key.ContainsKey("f") ? key["f"].AsInt32() : prev_frame;
            if (key.ContainsKey("x"))
            {
                cur_pos.X = (float)key["x"].AsDouble();
            }
            if (key.ContainsKey("y"))
            {
                cur_pos.Y = (float)key["y"].AsDouble();
            }
            if (key.ContainsKey("rot"))
            {
                cur_kx = (float)key["rot"].AsDouble();
            }
            if (key.ContainsKey("rot2"))
            {
                cur_ky = (float)key["rot2"].AsDouble();
            }
            if (key.ContainsKey("sx"))
            {
                cur_scale.X = (float)key["sx"].AsDouble();
            }
            if (key.ContainsKey("sy"))
            {
                cur_scale.Y = (float)key["sy"].AsDouble();
            }
            timeline.Add(new Pose
            {
                t = frame_no * FRAME_TIME,
                pos = cur_pos,
                rot = Mathf.DegToRad(cur_kx),
                skew = Mathf.DegToRad(cur_ky - cur_kx),
                scale = cur_scale,
            });
            prev_frame = frame_no;
        }

        if (timeline.Count == 0)
        {
            return;
        }

        // 一条 tween 串到底：等到首帧 → 贴位姿并显形 → 逐段插值
        var tween = CreateTween();
        var first = timeline[0];
        if (first.t > 0.0)
        {
            tween.TweenInterval(first.t);
        }
        tween.TweenCallback(Callable.From(() =>
        {
            _apply_pose(sprite, first);
            sprite.Visible = true;
        }));

        // 原版在两帧之间线性插值，注意中间帧缺省时沿用上一帧（timeline 已按此展开）
        for (var i = 1; i < timeline.Count; i++)
        {
            var from = timeline[i - 1];
            var to = timeline[i];
            var wait = to.t - from.t;
            if (wait <= 0.0)
            {
                var pose = to;
                tween.TweenCallback(Callable.From(() => _apply_pose(sprite, pose)));
                continue;
            }
            var from_pose = from;
            var to_pose = to;
            tween.TweenMethod(Callable.From<float>(t =>
            {
                sprite.Position = from_pose.pos.Lerp(to_pose.pos, t);
                sprite.Rotation = Mathf.Lerp(from_pose.rot, to_pose.rot, t);
                sprite.Skew = Mathf.Lerp(from_pose.skew, to_pose.skew, t);
                sprite.Scale = from_pose.scale.Lerp(to_pose.scale, t);
            }), 0.0, 1.0, wait);
        }
    }

    private static void _apply_pose(Sprite2D sprite, Pose pose)
    {
        sprite.Position = pose.pos;
        sprite.Rotation = pose.rot;
        sprite.Skew = pose.skew;
        sprite.Scale = pose.scale;
    }

    private void _play_sfx(string path)
    {
        var stream = AssetRegistry.get_audio(path);
        if (stream == null)
        {
            return;
        }
        SoundManager.Instance.play_sfx_with_pool(stream);
    }

    //endregion
}
