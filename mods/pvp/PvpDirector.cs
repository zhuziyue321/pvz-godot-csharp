using Godot;
using GodotArray = Godot.Collections.Array;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Pvz.Mods.Pvp;

/// <summary>
/// 对战导演：僵尸方的经济、落子、HUD 与胜负全在这里（核心不认识「对战」）。
///
/// 一局的形状（参照主机 / TV 版对战模式，控制方式按单屏改成键盘，见 `docs/模块/对战.md`）：
///   · 植物方：鼠标 + 阳光，照常种在左五列（限制在 `PvpLevel.get_cell_plant_reject_reason()`）；
///   · 僵尸方：键盘 + 大脑，右四列立墓碑 / 放僵尸；
///   · 墓碑每 `brain_interval` 秒冒一颗脑子（25），飞到右边计数里自动入账；
///   · **植物方胜利 = 打掉 3 个靶子僵尸**（每行右边缘一个，10 血、只有飞行物打得到，
///     见 `PvpTarget`）；任何僵尸走到房子 = 僵尸方胜（核心 `notify_house_reached()`）；
///   · 计时到点不是判胜，而是进**死斗**：墓碑停用、僵尸卡冷却缩到三分之一（原作的口径）。
///
/// 僵尸不放「波」：`PvpLevel.configure_flow()` 把 `spawn_waves` 关了，场上的僵尸只有这一条路进来，
/// 所以「清场判胜」不会误触发（`flow.all_waves_are_spawned` 永远为假）。
/// </summary>
public partial class PvpDirector : BattleMode
{
    #region 音效

    public const string SFX_PLACE = "res://pak/sounds/tap.ogg";

    public const string SFX_REJECT = "res://pak/sounds/buzzer.ogg";

    public const string SFX_BRAIN = "res://pak/sounds/slurp.ogg";

    public const string SFX_GRAVE = "res://pak/sounds/dirt_rise.ogg";

    #endregion

    /// <summary>结果横幅停留多久再交给流程（够看清是谁赢）</summary>
    public const float BANNER_SECONDS = 2.4f;

    private readonly List<PvpRules.CardSpec> _specs = new List<PvpRules.CardSpec>();

    private readonly List<SeedPacketState> _states = new List<SeedPacketState>();

    /// <summary>每座墓碑「离下一颗脑子还有几秒」（键 = 节点实例 id，碑没了就清掉）</summary>
    private readonly Dictionary<ulong, float> _grave_clocks = new Dictionary<ulong, float>();

    private BattleScreen _screen = null;

    private BattleMap _map = null;

    /// <summary>草坪层（`Control`：植物 / 僵尸 / 墓碑 / 光标 / 脑子都挂这里，坐标是棋盘坐标）</summary>
    private Node _lawn = null;

    private PvpZombieBar _bar = null;

    /// <summary>面板下沿那排三张靶纸（原版 `IMAGE_MP_TARGETS_UI`，打掉一个叉一张）</summary>
    private PvpTargetsBoard _targets_board = null;

    /// <summary>结算奖杯那一层（原版 `VSResultsMenu` 的奖杯 + 底座，赢家亮完才收）</summary>
    private Control _trophy = null;

    /// <summary>原版 `MP_PLANT_TROPHY` / `MP_ZOMBIE_TROPHY` / `MP_TROPHY_BASE`（各 96x96）</summary>
    private const float TROPHY_SIZE = 96.0f;

    /// <summary>底座贴图里有透明边：内容只占 y 20..78</summary>
    private const float TROPHY_BASE_TOP = 20.0f;

    private const float TROPHY_BASE_BOTTOM = 78.0f;

    /// <summary>奖杯内容底边在贴图里的位置（96x96 里 y 10..86）</summary>
    private const float TROPHY_CUP_BOTTOM = 86.0f;

    private const string TROPHY_PLANT = "res://mods/pvp/assets/image/pvp/plant_win_trophy.png";

    private const string TROPHY_ZOMBIE = "res://mods/pvp/assets/image/pvp/zombie_win_trophy.png";

    private const string TROPHY_BASE = "res://mods/pvp/assets/image/pvp/trophy_base.png";

    private PvpCellCursor _cursor = null;

    /// <summary>植物方的落子光标（黄框；只有「1P 选了僵尸、植物改键盘」时才建）</summary>
    private PvpCellCursor _plant_cursor = null;

    /// <summary>种植红线（`IMAGE_WALLNUT_BOWLINGSTRIPE`，贴第 5 / 第 6 列之间）</summary>
    private TextureRect _line = null;

    /// <summary>植物方键盘选中的卡槽下标（-1 = 没选）</summary>
    private int _plant_selected = -1;

    /// <summary>植物方键盘光标所在格</summary>
    private Vector2I _plant_cell = Vector2I.Zero;

    /// <summary>植物方卡槽：键盘选中态直接写它的 `selected_index`，HUD 每帧读它刷高亮</summary>
    private SeedBank _plant_bank = null;

    /// <summary>植物方键位提示（只有键盘种植物时才建）</summary>
    private Label _plant_hint = null;

    /// <summary>植物方归鼠标（默认），否则归键盘 —— 选边结果决定，见 `_build_plant_input()`</summary>
    private bool _plant_mouse = true;

    /// <summary>僵尸方归鼠标（= 1P 选了僵尸）</summary>
    private bool _zombie_mouse = false;

    /// <summary>已经把核心 `AutoCollector.force_sun` 打开（第一帧做一次就够）</summary>
    private bool _auto_sun_forced = false;

    private Label _banner = null;

    private Vector2I _cell = Vector2I.Zero;

    private int _selected = 0;

    private int _brains = 0;

    /// <summary>本局是不是泳池场景（6 行、中间两行是水）：决定水路口径与助战垫子</summary>
    private bool _pool_stage = false;

    /// <summary>本局有没有「助力垫子」这一支（泳池睡莲 / 屋顶花盆）</summary>
    private bool _has_under_plants = false;

    /// <summary>本轮要补的垫子卡（泳池 `pvz:lily_pad`、屋顶 `pvz:flower_pot`）</summary>
    private StringName _under_plant_id = PvpRules.UNDER_PLANT_ID;

    /// <summary>距下一次补助力垫子还有多少秒（泳池 / 屋顶才有，见 `_tick_under_plants()`）</summary>
    private float _under_plants_countdown = 0.0f;

    /// <summary>开局到现在走了多久（秒）：到 `PvpSettings.match_seconds` 进死斗</summary>
    private float _clock = 0.0f;

    /// <summary>死斗中：产资源卡停用、卡冷却缩短、掉落双份（电视版固定 `gVSSuddenDeathMode == 1`）</summary>
    private bool _sudden = false;

    /// <summary>本局植物方要打掉几个靶子（5 行 / 6 行都是 3）</summary>
    private int _targets_to_win = 3;

    /// <summary>每座墓碑的受击代理（键 = 墓碑实例 id）</summary>
    private readonly Dictionary<ulong, PvpGraveWard> _wards = new Dictionary<ulong, PvpGraveWard>();

    /// <summary>每行一个靶子僵尸（植物方的胜利条件）</summary>
    private readonly List<PvpTarget> _targets = new List<PvpTarget>();

    /// <summary>已经被打掉的靶子数（= 植物方的进度）</summary>
    private int _killed_targets = 0;

    private float _brain_interval = PvpSettings.DEFAULT_BRAIN_INTERVAL;

    private int _start_graves = PvpSettings.DEFAULT_START_GRAVES;

    /// <summary>距下一颗天降脑还有多少秒（与天降阳光同一套节拍，见 `PvpRules.next_sky_countdown`）</summary>
    private float _sky_countdown = 0.0f;

    /// <summary>天降已经掉了几颗（原版 `mNumSunsFallen`，决定下一颗的间隔）</summary>
    private int _sky_fallen = 0;

    /// <summary>已经入账的天降脑 / 墓碑脑（探针分开验两条产脑路径，玩法内只做日志）</summary>
    private int _sky_brains = 0;

    private int _grave_brains = 0;

    /// <summary>天降脑的横向落点 / 间隔抖动</summary>
    private readonly RandomNumberGenerator _rng = new RandomNumberGenerator();

    /// <summary>已经放出去几波旗帜卡（波次点数按它算，原作 `aWave / 3 + 1`）</summary>
    private int _flag_waves = 0;

    private bool _counting = false;

    private bool _finished = false;

    #region 对外查询（测试 / 探针用，玩法内不读）

    public int get_brains()
    {
        return _brains;
    }

    public int get_selected()
    {
        return _selected;
    }

    /// <summary>当前选中卡的价格（大脑；没卡时为 0）</summary>
    public int get_selected_cost()
    {
        return _specs.Count == 0 || _selected >= _specs.Count ? 0 : _specs[_selected].cost;
    }

    /// <summary>离死斗还有多久（秒；已经进死斗就是 0）</summary>
    public float get_time_left()
    {
        return _sudden ? 0.0f : Mathf.Max(0.0f, PvpSettings.match_seconds - _clock);
    }

    /// <summary>死斗已经打了多久（秒；没进死斗为 0）</summary>
    public float get_sudden_seconds()
    {
        return _sudden ? Mathf.Max(0.0f, _clock - PvpSettings.match_seconds) : 0.0f;
    }

    public bool is_sudden_death()
    {
        return _sudden;
    }

    public Vector2I get_cursor_cell()
    {
        return _cell;
    }

    public bool is_finished()
    {
        return _finished;
    }

    public int get_grave_count()
    {
        return _count_graves();
    }

    /// <summary>还立着的靶子数（植物方要把它打到 `TARGETS_TO_WIN` 以下）</summary>
    public int get_targets_alive()
    {
        var count = 0;
        foreach (var target in _targets)
        {
            if (target != null && GodotObject.IsInstanceValid(target) && target.is_alive())
            {
                count++;
            }
        }
        return count;
    }

    /// <summary>已经打掉的靶子数</summary>
    public int get_targets_killed()
    {
        return _killed_targets;
    }

    /// <summary>靶子清单（探针按行取用）</summary>
    public List<PvpTarget> get_targets()
    {
        return _targets;
    }

    /// <summary>场上墓碑的受击代理清单（探针验「碑能被打塌」用）</summary>
    public List<PvpGraveWard> get_grave_wards()
    {
        var list = new List<PvpGraveWard>();
        foreach (var ward in _wards.Values)
        {
            if (ward != null && GodotObject.IsInstanceValid(ward) && ward.is_alive())
            {
                list.Add(ward);
            }
        }
        return list;
    }

    /// <summary>僵尸卡张数（探针遍历用）</summary>
    public int get_card_count()
    {
        return _specs.Count;
    }

    /// <summary>第 `index` 张僵尸卡的键（探针按 key 找卡）</summary>
    public StringName get_card_key(int index)
    {
        return index >= 0 && index < _specs.Count ? _specs[index].key : new StringName();
    }

    /// <summary>
    /// 按当前死斗状态，这张卡放下后会拿到多长冷却（探针用，不改状态）：
    /// 死斗才缩，防守 / 铁门 / 垃圾桶不缩、灰烬 /2、其余 /3
    /// </summary>
    public float preview_cooldown(int index)
    {
        if (index < 0 || index >= _specs.Count)
        {
            return 0.0f;
        }
        var spec = _specs[index];
        var legacy = PvpSettings.balance_mode == (int)PvpRules.BalanceMode.Legacy;
        return _sudden ? spec.cooldown / PvpRules.sudden_cooldown_scale(spec.key, legacy) : spec.cooldown;
    }

    /// <summary>已经从天上收进账的脑（颗）</summary>
    public int get_sky_brain_count()
    {
        return _sky_brains;
    }

    /// <summary>已经从墓碑收进账的脑（颗）</summary>
    public int get_grave_brain_count()
    {
        return _grave_brains;
    }

    /// <summary>已经放出去几波旗帜卡（探针用）</summary>
    public int get_flag_wave_count()
    {
        return _flag_waves;
    }

    #endregion

    #region 装配

    /// <summary>
    /// 挂上导演：建卡表 / 面板 / 光标 / 开局墓碑
    ///
    /// 失败只让本局退化成「空场」（关卡照常走完），不抛异常挡住流程。
    /// </summary>
    public bool setup(BattleManager battle_manager, BattleLevel level_def, Node host_node)
    {
        if (!setup_mode(battle_manager, level_def, host_node))
        {
            return false;
        }
        _screen = host_node as BattleScreen;
        if (_screen == null)
        {
            Log.Error("[pvp] 宿主不是 BattleScreen，对战导演装不上");
            return false;
        }
        _map = manager.get_map();
        _lawn = manager.get_battlefield();
        if (_map == null || _lawn == null)
        {
            Log.Error("[pvp] 拿不到地图 / 草坪层，对战导演装不上");
            return false;
        }

        // 泳池：电视版 VS 的水路是「除蹦极外全员可下水」（`Zombie.cpp` 5949-5954），
        // 冒险那张白名单在这里换成 VS 口径；同时开「每 30 秒补垫子」的计时
        _pool_stage = _map.is_pool_stage();
        ZombieWaves.vs_pool_all = _pool_stage;
        var roof_stage = _map.is_roof_stage();
        _has_under_plants = _pool_stage || roof_stage;
        _under_plant_id = roof_stage ? PvpRules.UNDER_PLANT_POT_ID : PvpRules.UNDER_PLANT_ID;
        _under_plants_countdown = PvpRules.UNDER_PLANT_INTERVAL_SECONDS;

        // 选边结果决定谁用哪套设备：1P = 鼠标、2P = 键盘（没走选边就还是「鼠标种植物」）
        var pvp_level = level as PvpLevel;
        _plant_mouse = pvp_level == null || pvp_level.is_plant_mouse();
        _zombie_mouse = !_plant_mouse;
        _plant_bank = _screen.get_seed_bank();
        if (_plant_bank == null)
        {
            Log.Warn("[pvp] 拿不到植物卡槽，本局退回鼠标种植物");
            _plant_mouse = true;
            _zombie_mouse = false;
        }
        else
        {
            Log.Info($"[pvp] 输入路由：植物方 {(_plant_mouse ? "鼠标" : "键盘")} / 僵尸方 {(_zombie_mouse ? "鼠标" : "键盘")}");
        }

        _brains = PvpRules.starting_brains((PvpRules.BalanceMode)PvpSettings.balance_mode,
            manager != null && manager.is_night_stage());
        _brain_interval = PvpSettings.brain_interval;
        _start_graves = PvpSettings.start_graves;
        _clock = 0.0f;
        _sudden = false;
        _targets_to_win = PvpRules.targets_to_win(manager.get_row_count());
        _rng.Randomize();
        _sky_fallen = 0;
        _sky_brains = 0;
        _grave_brains = 0;
        _sky_countdown = (float)_rng.RandiRange(PvpRules.SKY_FIRST_MIN, PvpRules.SKY_FIRST_MAX)
            / PvpRules.SKY_TICKS_PER_SECOND;
        _flag_waves = 0;

        if (!_build_cards())
        {
            return false;
        }
        // 对战开局初始冷却（新平衡）：卡槽建好就先按 `SetPacketType()` 的 VS 分支压一轮
        _apply_vs_initial_cooldowns();
        if (!_build_bar())
        {
            return false;
        }
        _build_targets_board();
        _build_cursor();
        _build_plant_input();
        _build_banner();
        _build_line();
        if (manager != null)
        {
            manager.plant_removed += _on_plant_removed;
            manager.plant_placed += _on_plant_placed;
        }

        _cell = new Vector2I(PvpRules.ZOMBIE_MIN_COL + 2, Mathf.Max(0, manager.get_row_count() / 2));
        _sow_opening();
        _build_targets();
        _refresh_cursor_visual();
        _refresh_bar();
        if (!_plant_mouse)
        {
            // 键盘种植物：先替玩家选一张能用的卡，黄框摆到初始格
            _reselect_plant_card();
            _refresh_plant_cursor();
        }
        // 对战窗口打开：这一刻之后出生的普通小鬼（含巨人扔出来的）都要装自灭
        PvpRules.vs_active = true;
        return true;
    }

    /// <summary>离开战斗树就关窗口：下一局在 setup() 里重新置位</summary>
    public override void _ExitTree()
    {
        PvpRules.vs_active = false;
        ZombieWaves.vs_pool_all = false;
    }

    /// <summary>
    /// 天降阳光在本关一律自动收（原版是植物方去点）：键盘那家腾不出手去点，
    /// 鼠标那家这时可能正在右半边放僵尸。走核心的 `AutoCollector`（落地 0.35 秒后自己飞进卡槽），
    /// 与点 / 滑动同一条收集路径，只强制阳光这一路。
    ///
    /// 装配时 `AutoCollector` 还没建（`BattleScreen` 先建模式、后建辅助），所以放到第一帧做。
    /// </summary>
    private void _force_auto_sun()
    {
        _auto_sun_forced = true;
        var collector = _screen.get_auto_collector();
        if (collector == null)
        {
            Log.Warn("[pvp] 拿不到 AutoCollector，本局阳光仍按设置收");
            return;
        }
        collector.force_sun = true;
        Log.Info("[pvp] 阳光自动收集已强制打开（落地 0.35 秒后自己进卡槽）");
    }

    private bool _build_cards()
    {
        var registries = ModLoader.Instance.registries;
        _specs.Clear();
        var drafted = level is PvpLevel pvp_level ? pvp_level.get_draft_zombies() : null;
        _specs.AddRange(PvpRules.build_cards(registries, (PvpRules.BalanceMode)PvpSettings.balance_mode, drafted));
        if (_specs.Count <= 0)
        {
            Log.Error("[pvp] 僵尸卡一张都没建起来，对战导演装不上");
            return false;
        }
        _states.Clear();
        foreach (var spec in _specs)
        {
            var state = new SeedPacketState();
            if (!state.setup(spec.card))
            {
                Log.Error($"[pvp] 卡片装配失败：{spec.card.id}");
                return false;
            }
            _states.Add(state);
        }
        return true;
    }

    /// <summary>
    /// 对战开局初始冷却（`SeedPacket.cpp` 182-224 `SetPacketType()` 的 VS 分支，只有新平衡）：
    /// 普通僵尸 / 小喷菇 10 秒、路障 / 雪橇 / 潜水 / 海豚骑士 35 秒、冰车 / 投石车 20 秒、
    /// 南瓜头 0（夜晚阳光菇 0）；旧表（`msVSLegacyMode`）保留卡面冷却。
    /// </summary>
    private void _apply_vs_initial_cooldowns()
    {
        if ((PvpRules.BalanceMode)PvpSettings.balance_mode != PvpRules.BalanceMode.TvBalanced)
        {
            return;
        }
        bool night = manager != null && manager.is_night_stage();
        PvpRules.apply_vs_initial_cooldowns(_states, night);
        if (_plant_bank != null && _plant_bank.packets != null)
        {
            PvpRules.apply_vs_initial_cooldowns(_plant_bank.packets, night);
        }
    }

    /// <summary>
    /// 僵尸卡槽第 [param index] 张的状态（探针推进 / 检查冷却用；越界返回 null）
    /// </summary>
    public SeedPacketState get_packet_state(int index)
    {
        return index >= 0 && index < _states.Count ? _states[index] : null;
    }

    private bool _build_bar()
    {        var overlay = _screen.get_ui_overlay();
        if (overlay == null)
        {
            Log.Error("[pvp] 拿不到战斗界面覆盖层，僵尸面板装不上");
            return false;
        }
        _bar = new PvpZombieBar { Name = "PvpZombieBar" };
        overlay.AddChild(_bar);
        if (!_bar.setup(_specs, _states))
        {
            _bar.QueueFree();
            _bar = null;
            return false;
        }
        // 鼠标打僵尸时：点卡槽直接换卡（键盘那套仍走 Z / X）
        _bar.card_clicked += _on_bar_card_clicked;
        return true;
    }

    /// <summary>
    /// 僵尸面板下沿的靶子进度板（原版 `IMAGE_MP_TARGETS_UI`）：三张靶纸，打掉一个盖一枚叉。
    ///
    /// 右边那条空边只有 133 px，面板占 122 px，所以贴在面板**下面**、宽度对齐面板；
    /// 面板长到贴底（BP 卡多）时往上收一点，不掉出画布。
    /// </summary>
    private void _build_targets_board()
    {
        var overlay = _screen != null ? _screen.get_ui_overlay() : null;
        if (overlay == null)
        {
            return;
        }
        var board = new PvpTargetsBoard { Name = "PvpTargetsBoard" };
        overlay.AddChild(board);
        if (!board.setup(_targets_to_win))
        {
            board.QueueFree();
            return;
        }
        var bottom = _bar != null && GodotObject.IsInstanceValid(_bar) ? _bar.get_panel_bottom() : 0.0f;
        var view = _screen.GetViewportRect().Size;
        var max_y = view.Y - PvpTargetsBoard.HEIGHT - 8.0f;
        // 僵尸卡槽条现在横钉在右上角（446x87），进度板就挂在它右下角、贴屏幕右边
        board.Position = new Vector2(view.X - PvpTargetsBoard.WIDTH - 8.0f, Mathf.Min(bottom + 4.0f, max_y));
        _targets_board = board;
    }

    private void _build_cursor()
    {
        _cursor = new PvpCellCursor { Name = "PvpCellCursor" };
        _lawn.AddChild(_cursor);
    }

    /// <summary>
    /// 种植红线（分界）：原版 `Board::DrawBackdrop()` 的对战分支在 `(512, 73)` 画
    /// `IMAGE_WALLNUT_BOWLINGSTRIPE`，正好压在第 5 / 第 6 列之间（= 植物 6 列 / 僵尸 3 列的分界）。
    /// 跟保龄球那根红线同一张图、同一套摆法：挂在草坪层最底下，随地图一起平移。
    /// </summary>
    private void _build_line()
    {
        if (_line != null && IsInstanceValid(_line))
        {
            return;
        }
        var lawn = _map != null ? _map.get_lawn() : null;
        if (lawn == null)
        {
            Log.Warn("[pvp] 拿不到草坪层，种植红线不画");
            return;
        }
        var texture = AssetRegistry.get_texture(PvpRules.LINE_TEXTURE);
        if (texture == null)
        {
            Log.Error($"[pvp] 种植红线贴图缺失（{PvpRules.LINE_TEXTURE}）");
            return;
        }
        _line = new TextureRect
        {
            Name = "PvpPlantLine",
            Texture = texture,
            Position = PvpRules.LINE_POSITION,
            Size = texture.GetSize(),
            MouseFilter = Control.MouseFilterEnum.Ignore,
            ZIndex = -1,
        };
        lawn.AddChild(_line);
        lawn.MoveChild(_line, 0);
    }

    /// <summary>
    /// 键盘种植物那一套：草地上再来一个黄框、左下角一行键位提示，并把植物卡槽的鼠标点击关掉
    /// （鼠标这时候归僵尸方，点植物卡会把卡抓到手上，两边的操作就串了）。
    /// 只有「1P 选了僵尸」才建；默认那套什么都不做。
    /// </summary>
    private void _build_plant_input()
    {
        if (_plant_mouse)
        {
            return;
        }
        _plant_cursor = new PvpCellCursor { Name = "PvpPlantCellCursor", plant_side = true };
        _lawn.AddChild(_plant_cursor);
        _plant_cell = new Vector2I(1, Mathf.Max(0, manager.get_row_count() / 2));
        _screen.set_seed_bank_clickable(false);
        _bar.set_hint_default("点卡 选卡 · 点草坪 放僵尸");

        var view = _screen.GetViewportRect().Size;
        _plant_hint = UiStyle.label("方向键 选框 · Z / X 换卡 · 回车 种植", 12, UiStyle.TEXT_MUTED);
        _plant_hint.Name = "PvpPlantHint";
        _plant_hint.Position = new Vector2(12.0f, view.Y - 26.0f);
        _plant_hint.Size = new Vector2(460.0f, 20.0f);
        _plant_hint.AddThemeColorOverride("font_outline_color", new Color(0.0f, 0.0f, 0.0f, 0.9f));
        _plant_hint.AddThemeConstantOverride("outline_size", 4);
        _screen.get_ui_overlay()?.AddChild(_plant_hint);
    }

    private void _build_banner()
    {
        var view = _screen.GetViewportRect().Size;
        _banner = UiStyle.label("", 44);
        _banner.HorizontalAlignment = HorizontalAlignment.Center;
        _banner.VerticalAlignment = VerticalAlignment.Center;
        _banner.Position = new Vector2(0.0f, view.Y * 0.34f);
        _banner.Size = new Vector2(view.X, 90.0f);
        _banner.AddThemeConstantOverride("outline_size", 10);
        _banner.AddThemeColorOverride("font_outline_color", new Color(0.0f, 0.0f, 0.0f, 0.85f));
        _banner.Visible = false;
        _banner.MouseFilter = Control.MouseFilterEnum.Ignore;
        _screen.get_ui_overlay().AddChild(_banner);
    }

    /// <summary>
    /// 开局布置（照电视版 `CutScene::PlaceLawnItems()` 的对战分支）：
    ///   · 第 1 行与倒数第 2 行：第 8 列一座墓碑（正好替那一行的靶子挡子弹）+ 第 0 列一株免费向日葵；
    ///   · 泳池：两条水行第 0~3 列各预铺一张睡莲；
    ///   · 设置里的「开局墓碑数」是**这两座之外**的额外随机碑（默认 0，即电视版原样）。
    ///
    /// 送的那株向日葵不计阳光、直接 `spawn_plant_at()`（与关卡预摆睡莲同一条路），
    /// 它照常产阳光、照常被吃。
    /// </summary>
    private void _sow_opening()
    {
        var rows = manager.get_row_count();
        if (rows <= 0)
        {
            return;
        }

        foreach (var offset in PvpRules.OPENING_ROWS)
        {
            var lane = offset >= 0 ? offset : rows + offset;
            if (lane < 0 || lane >= rows || !_map.can_use_row(lane))
            {
                continue;
            }
            if (manager.get_grave_at(lane, PvpRules.OPENING_GRAVE_COL) == null)
            {
                _dress_grave(manager.spawn_grave_at(lane, PvpRules.OPENING_GRAVE_COL, false));
            }
            var at = manager.get_plant_at(lane, PvpRules.OPENING_PLANT_COL);
            // 屋顶这一格「有植物」其实可能只是花盆：盆上空着照样要种向日葵
            if (at == null || at.id == PvpRules.UNDER_PLANT_POT_ID)
            {
                // `from_host: true` 借用「叠层」口径：屋顶预先铺了花盆，向日葵要种在盆上
                // （普通路径会判「这一格已有植物」直接跳过）。垫着盆时它会自己抬 5 px。
                var sown = manager.spawn_plant_at(PvpRules.OPENING_PLANT_ID, lane, PvpRules.OPENING_PLANT_COL, 0, true);
                if (sown == null)
                {
                    Log.Warn($"[pvp] 开局向日葵没种上（{lane}, {PvpRules.OPENING_PLANT_COL}），上面是 {at?.id}");
                }
            }
        }

        // 泳池：两条水行的第 0~3 列各预铺一张睡莲（`CutScene::PlaceLawnItems()` 188-192）
        if (_pool_stage && _map != null)
        {
            var pads = 0;
            foreach (var lane in _map.pool_rows)
            {
                for (var col = 0; col < PvpRules.OPENING_UNDER_PLANT_COLUMNS; col++)
                {
                    if (manager.get_plant_at(lane, col) != null)
                    {
                        continue;
                    }
                    if (manager.spawn_plant_at(PvpRules.UNDER_PLANT_ID, lane, col) != null)
                    {
                        pads++;
                    }
                }
            }
            Log.Info($"[pvp] 开局泳池：预铺睡莲 {pads} 张（第 0~{PvpRules.OPENING_UNDER_PLANT_COLUMNS - 1} 列）");
        }

        _sow_extra_graves(Mathf.Max(0, _start_graves));
        Log.Info($"[pvp] 开局：{PvpRules.OPENING_GRAVES} 座固定碑（第 8 列）+ 每行一株向日葵 + 额外碑 {_start_graves} 座");
    }

    /// <summary>设置里那几座额外随机碑（固定那 2 座之外；摆不下就少摆）</summary>
    private void _sow_extra_graves(int count)
    {
        if (count <= 0)
        {
            return;
        }
        var rows = manager.get_row_count();
        var cols = Mathf.Max(1, BattleMap.COLUMNS - PvpRules.ZOMBIE_MIN_COL);
        var placed = 0;
        var tries = 0;
        var used = new HashSet<Vector2I>();
        while (placed < count && tries < 80)
        {
            tries++;
            var lane = _rng.RandiRange(0, Mathf.Max(0, rows - 1));
            var col = PvpRules.ZOMBIE_MIN_COL + _rng.RandiRange(0, cols - 1);
            if (!used.Add(new Vector2I(col, lane)))
            {
                continue;
            }
            if (!_map.can_use_row(lane))
            {
                continue;
            }
            // 泳池：碑立不到水里（电视版 `CanPlantAt(SEED_ZOMBIE_GRAVESTONE)` 的水面分支）
            if (_map.is_pool_row(lane))
            {
                continue;
            }
            if (manager.get_grave_at(lane, col) != null)
            {
                continue;
            }
            var grave = manager.spawn_grave_at(lane, col, false);
            if (grave == null)
            {
                continue;
            }
            _dress_grave(grave);
            placed++;
        }
        Log.Info($"[pvp] 额外墓碑 {placed} 座（要 {count} 座）");
    }

    /// <summary>
    /// 给一座对战墓碑换电视版的碑身动画（`REANIM_VS_GRAVESTONE`）。
    /// 必须在升起开始前调：开局 / 额外碑在 `spawn_grave_at()` 之后立刻换，
    /// 玩家点卡放下的那一座同理；换装失败会退回静态贴图（不会变空气）。
    /// </summary>
    private void _dress_grave(GraveStone grave)
    {
        if (grave == null || !GodotObject.IsInstanceValid(grave))
        {
            return;
        }
        if (!grave.attach_anim_body(PvpRules.GRAVE_SCENE, PvpRules.GRAVE_DIRT_TEXTURE))
        {
            Log.Warn($"[pvp] 第 {grave.lane} 行第 {grave.col} 列的墓碑动画装不上，用静态贴图");
        }
    }

    /// <summary>
    /// 每行右边缘立一个靶子僵尸（原作 `Board::AddMPTarget()`）：
    /// 站最右列（x = 列左沿 + 26 + `20 / (行数 - 行)` 的透视微调）、行顶往上 54 的 reanim 原点；
    /// 植物方打掉 3 个就赢。
    /// </summary>
    private void _build_targets()
    {
        _targets.Clear();
        _killed_targets = 0;
        var rows = manager.get_row_count();
        var col = BattleMap.COLUMNS - 1;
        var scale = manager.level != null ? manager.level.zombie_scale : 1.0f;
        for (var lane = 0; lane < rows; lane++)
        {
            if (!_map.can_use_row(lane))
            {
                continue;
            }
            var cell = _map.get_cell_rect(col, lane);
            var target = new PvpTarget { Name = $"PvpTarget{lane}" };
            _lawn.AddChild(target);
            if (!target.setup(lane, col, cell, rows, scale))
            {
                Log.Error($"[pvp] 第 {lane} 行的靶子建不出来");
                target.QueueFree();
                continue;
            }
            var captured = target;
            target.died += () => _on_target_died(captured);
            _targets.Add(target);
        }
        Log.Info($"[pvp] 靶子 {_targets.Count} 个（每行一个，打掉 {_targets_to_win} 个植物方胜）");
    }

    #endregion

    #region 每帧

    public override void _Process(double delta)
    {
        if (_screen == null || !GodotObject.IsInstanceValid(_screen) || manager == null)
        {
            return;
        }
        if (!_auto_sun_forced)
        {
            _force_auto_sun();
        }
        if (_finished)
        {
            return;
        }
        // 僵尸进屋那一刻核心已经判 LOSE：这里只补一条横幅
        if (flow_is_lost())
        {
            _on_zombie_won();
            return;
        }
        if (!flow_is_running())
        {
            _refresh_bar();
            _refresh_cursor_visual();
            _refresh_plant_cursor();
            return;
        }
        if (!_counting)
        {
            _counting = true;
            _clock = 0.0f;
            hint(_zombie_mouse ? PvpRules.HINT_START_MOUSE_ZOMBIE : PvpRules.HINT_START);
            Log.Info($"[pvp] 开打：死斗倒计时 {PvpSettings.match_seconds} 秒 / 产脑 {_brain_interval:0.#} 秒 / 开局碑 {_start_graves}");
        }

        var step = (float)delta;
        _clock += step;
        if (!_sudden && _clock >= PvpSettings.match_seconds)
        {
            _enter_sudden_death();
        }
        for (var index = 0; index < _states.Count; index++)
        {
            _states[index].advance(step);
        }
        _tick_graves(step);
        _tick_sky(step);
        _tick_under_plants(step);
        _sync_grave_wards();
        _update_target_blocking();
        _refresh_bar();
        _refresh_cursor_visual();
        _refresh_plant_cursor();
    }

    /// <summary>
    /// 计时到点：进死斗。电视版只开 `gVSSuddenDeathMode == 1` 这一档
    /// （产资源卡停用 + 冷却缩短 + 掉落双份 + 阳光 / 脑 ÷3）。
    /// </summary>
    private void _enter_sudden_death()
    {
        _sudden = true;
        hint(PvpRules.HINT_SUDDEN);
        _show_banner("死斗！", new Color(1.0f, 0.72f, 0.28f));
        _hide_banner_later(2.0f);
        _disable_resource_cards();
        _apply_sudden_economy();
        Log.Info("[pvp] 进入死斗：冷却冲刺（产资源卡停用 / 冷却缩短 / 掉落双份）");
    }

    /// <summary>
    /// 死斗经济加速（原作 `Board::UpdateSunSpawning` 的 VS 分支，`gVSSuddenDeathMode == 1`）：
    /// 阳光 / 脑的天降间隔 ÷3，且每次掉两份（`aSpawnCount = 2`）。
    ///
    /// 植物方的阳光走核心 `SkySunSpawner`，僵尸方的脑走本导演的 `_sky_*`，两边同一口径。
    /// </summary>
    private void _apply_sudden_economy()
    {
        _sky_countdown /= PvpRules.SKY_SUDDEN_SCALE;
        var spawner = _screen != null ? _screen.get_sun_spawner() : null;
        if (spawner != null && GodotObject.IsInstanceValid(spawner))
        {
            spawner.set_sudden_scale(PvpRules.SKY_SUDDEN_SCALE, PvpRules.SKY_SUDDEN_RUSH_COUNT);
        }
        // 植物方卡冷却：原作 `Plant::GetRefreshTime()` 对两边卡一视同仁
        var bank = _screen != null ? _screen.get_seed_bank() : null;
        if (bank != null)
        {
            bank.cooldown_scale_selector = new System.Func<CardDef, float>((card) => PvpRules.sudden_cooldown_scale(
                card.id, PvpSettings.balance_mode == (int)PvpRules.BalanceMode.Legacy));
        }
    }

    /// <summary>死斗的「产资源卡先停用」：墓碑卡 + 植物方向日葵（原作 `IsMPResourceProducer`）</summary>
    private void _disable_resource_cards()
    {
        foreach (var spec in _specs)
        {
            if (PvpRules.is_resource_card(spec.key))
            {
                _disable_zombie_card(spec.key);
            }
        }
        _disable_plant_card(PvpSettings.is_night()
            ? PvpDraftRules.LOCKED_PLANT_NIGHT
            : PvpDraftRules.LOCKED_PLANT_DAY);
    }

    /// <summary>停僵尸方一张卡（冷却拉满，卡面自然变灰）</summary>
    private void _disable_zombie_card(StringName key)
    {
        for (var index = 0; index < _specs.Count; index++)
        {
            if (_specs[index].key == key && _states[index].is_ready())
            {
                _states[index].start_cooldown(PvpRules.DISABLED_COOLDOWN_SECONDS);
            }
        }
    }

    /// <summary>把植物方一张产资源卡停用（冷却拉满；原作 `IsMPResourceProducer` 直接拒操作）</summary>
    private void _disable_plant_card(StringName card_id)
    {
        var bank = _screen != null ? _screen.get_seed_bank() : null;
        if (bank == null)
        {
            return;
        }
        foreach (SeedPacketState packet in bank.packets)
        {
            if (packet != null && packet.card != null && packet.card.id == card_id)
            {
                packet.start_cooldown(PvpRules.DISABLED_COOLDOWN_SECONDS);
            }
        }
    }

    /// <summary>横幅亮一会儿自己收（死斗提示用；结果横幅不收）</summary>
    private async void _hide_banner_later(float seconds)
    {
        await wait(seconds);
        if (!GodotObject.IsInstanceValid(this) || _finished)
        {
            return;
        }
        if (_banner != null && GodotObject.IsInstanceValid(_banner))
        {
            _banner.Visible = false;
        }
    }

    private void _refresh_bar()
    {
        if (_bar == null || !GodotObject.IsInstanceValid(_bar))
        {
            return;
        }
        _bar.refresh(_states, _brains, _status_text(), _selected, _sudden);
        if (_targets_board != null && GodotObject.IsInstanceValid(_targets_board))
        {
            _targets_board.set_progress(_killed_targets);
        }
    }

    /// <summary>面板底下那行：靶子进度 + 计时（死斗时改成正着走）</summary>
    private string _status_text()
    {
        var clock = _sudden
            ? "死斗 " + _format_clock(_clock - PvpSettings.match_seconds)
            : _format_clock(PvpSettings.match_seconds - _clock);
        // 进度交给面板下沿的靶纸板；板子没建起来（缺贴图）才退回文字
        if (_targets_board != null && GodotObject.IsInstanceValid(_targets_board))
        {
            return clock;
        }
        return $"靶 {_killed_targets}/{_targets_to_win} · {clock}";
    }

    private static string _format_clock(float seconds)
    {
        var total = Mathf.Max(0, Mathf.CeilToInt(seconds));
        return $"{total / 60}:{total % 60:00}";
    }

    /// <summary>墓碑产脑：每座碑各记各的表，碑被清掉后那一格计时也扔掉</summary>
    private void _tick_graves(float delta)
    {
        var graves = manager.get_graves();
        if (graves == null || graves.Count == 0)
        {
            _grave_clocks.Clear();
            return;
        }
        var alive = new HashSet<ulong>();
        foreach (var grave in graves)
        {
            if (grave == null || !GodotObject.IsInstanceValid(grave) || !grave.is_risen())
            {
                continue;
            }
            var key = grave.GetInstanceId();
            alive.Add(key);
            // `_grave_clocks` 存的是「距下一颗还差几秒」。第一次看到这块碑按原版构造函数起算：
            // `mLaunchCounter = RandRangeInt(300, mLaunchRate / 2)` —— 3 秒到半个节拍之间出第一颗
            var left = (_grave_clocks.TryGetValue(key, out var stored) ? stored : _first_brain_delay()) - delta;
            while (left <= 0.0f)
            {
                _spawn_brain(grave);
                // 原版 `AddCoin()` 那一拍把 `mGraveJustGotShotCounter` 顶到 255（满亮），
                // 之后每 tick −3 自己灭：碑在产脑后再亮 0.85 秒
                grave.pulse_body_flash(1.0f);
                // 原版 `mLaunchCounter = RandRangeInt(mLaunchRate - 150, mLaunchRate)`：
                // 每颗之间 28.5~30 秒（默认节拍 30 秒），只会提前不会拖后
                left += _rng.RandfRange(
                    Mathf.Max(_brain_interval - PvpRules.GRAVE_BRAIN_JITTER, 1.0f), _brain_interval);
            }
            _grave_clocks[key] = left;
            // 电视版 `UpdateMPGraveStone()`：产脑前 1 秒（`mLaunchCounter <= 100`）碑身越闪越亮，
            // 挨打那一发（`mGraveJustGotShotCounter`）优先；两路每帧取较大值写进同一个 additive 层
            if (grave.has_anim_body())
            {
                var glow = left <= 1.0f ? 1.0f - Mathf.Max(left, 0.0f) : 0.0f;
                var hit = _wards.TryGetValue(key, out var ward) && ward != null && GodotObject.IsInstanceValid(ward)
                    ? ward.get_flash()
                    : 0.0f;
                grave.set_body_flash(Mathf.Max(glow, hit));
            }
        }
        if (_grave_clocks.Count == 0)
        {
            return;
        }
        var stale = new List<ulong>();
        foreach (var key in _grave_clocks.Keys)
        {
            if (!alive.Contains(key))
            {
                stale.Add(key);
            }
        }
        foreach (var key in stale)
        {
            _grave_clocks.Remove(key);
        }
    }

    /// <summary>
    /// 新碑的第一颗脑子还差几秒：原版 `GridItem` 构造 `mLaunchCounter = RandRangeInt(300, mLaunchRate / 2)`
    /// （3 秒 ~ 半个节拍）
    /// </summary>
    private float _first_brain_delay()
    {
        var max = Mathf.Max(_brain_interval * 0.5f, PvpRules.GRAVE_BRAIN_FIRST_MIN);
        return _rng.RandfRange(PvpRules.GRAVE_BRAIN_FIRST_MIN, max);
    }

    /// <summary>
    /// 给每座立起来的墓碑挂一个受击代理（350 血，见 `PvpGraveWard`）：
    /// 新碑补挂、被拆的收摊 —— 墓碑因此成为植物方可以用子弹磨掉的「僵尸方资产」。
    /// </summary>
    private void _sync_grave_wards()
    {
        var graves = manager.get_graves();
        if (graves == null)
        {
            return;
        }
        var alive = new HashSet<ulong>();
        foreach (var grave in graves)
        {
            if (grave == null || !GodotObject.IsInstanceValid(grave) || !grave.is_risen() || grave.is_dying())
            {
                continue;
            }
            var key = grave.GetInstanceId();
            alive.Add(key);
            if (_wards.TryGetValue(key, out var existing) && existing != null && GodotObject.IsInstanceValid(existing))
            {
                continue;
            }
            var ward = new PvpGraveWard { Name = $"PvpGraveWard{key}" };
            _lawn.AddChild(ward);
            if (!ward.setup(grave, PvpRules.GRAVE_HP))
            {
                Log.Warn($"[pvp] 第 {grave.lane} 行第 {grave.col} 列的墓碑挂不上受击代理");
                ward.QueueFree();
                continue;
            }
            var captured = grave;
            ward.broken += () => _on_grave_broken(captured);
            _wards[key] = ward;
        }
        if (_wards.Count == 0)
        {
            return;
        }
        var stale = new List<ulong>();
        foreach (var key in _wards.Keys)
        {
            var ward = _wards[key];
            if (!alive.Contains(key) || ward == null || !GodotObject.IsInstanceValid(ward))
            {
                stale.Add(key);
            }
        }
        foreach (var key in stale)
        {
            var ward = _wards[key];
            _wards.Remove(key);
            if (ward != null && GodotObject.IsInstanceValid(ward) && ward.is_alive())
            {
                ward.QueueFree();
            }
        }
    }

    /// <summary>一行有立着的墓碑：本行靶子就收不了子弹（原作 `Projectile::FindCollisionTarget()`）</summary>
    private void _update_target_blocking()
    {
        if (_targets.Count == 0)
        {
            return;
        }
        var blocked_rows = new HashSet<int>();
        var graves = manager.get_graves();
        if (graves != null)
        {
            foreach (var grave in graves)
            {
                if (grave != null && GodotObject.IsInstanceValid(grave) && grave.is_risen() && !grave.is_dying())
                {
                    blocked_rows.Add(grave.lane);
                }
            }
        }
        foreach (var target in _targets)
        {
            if (target != null && GodotObject.IsInstanceValid(target))
            {
                target.set_blocked_by_grave(blocked_rows.Contains(target.lane));
            }
        }
    }

    /// <summary>墓碑被打塌：`resource_drop` 开着就掉一颗脑子（原作 `gVSResourseDropMode`）</summary>
    private void _on_grave_broken(GraveStone grave)
    {
        if ((PvpSettings.resource_drop & 1) == 0 || _finished)
        {
            return;
        }
        if (grave == null || !GodotObject.IsInstanceValid(grave))
        {
            return;
        }
        var at = grave.Position + new Vector2(34.0f, -40.0f);
        _spawn_brain_at(at);
    }

    /// <summary>每株种下来就补对战「新平衡」的植物本体调整（投手打空 / 三线边路 / 地刺穿透）</summary>
    private void _on_plant_placed(Plant plant)
    {
        PvpRules.apply_vs_plant_side(plant, (PvpRules.BalanceMode)PvpSettings.balance_mode);
    }

    /// <summary>向日葵被吃 / 被炸：`resource_drop` 开着就掉 15 阳光（原作向日葵也进资源掉落表）</summary>
    private void _on_plant_removed(Plant plant)
    {
        if ((PvpSettings.resource_drop & 2) == 0 || _finished)
        {
            return;
        }
        if (plant == null || !GodotObject.IsInstanceValid(plant) || plant.id != PvpRules.SUNFLOWER_ID)
        {
            return;
        }
        var bank = _screen != null ? _screen.get_seed_bank() : null;
        if (bank == null)
        {
            return;
        }
        bank.add_sun(PvpRules.SUN_DROP_VALUE);
        _play(SFX_BRAIN, -6.0f);
        Log.Info($"[pvp] 向日葵倒下，掉 {PvpRules.SUN_DROP_VALUE} 阳光");
    }

    private void _spawn_brain(GraveStone grave)
    {
        var start = grave.Position + new Vector2(6.0f, -26.0f);
        _spawn_brain_from(start, false);
    }

    private void _spawn_brain_at(Vector2 start)
    {
        _spawn_brain_from(start, false);
    }

    /// <summary>
    /// 天降脑的节拍器：与核心的 `SkySunSpawner` 同一串拍子（首颗 4.25~7 秒，之后
    /// `min(950, 425 + n*10) + Rand(275)` tick），死斗期间间隔 ÷3，模式 1 每次掉两份。
    /// 位置照原作：x 500~799、y 60，从右半屏落下来。
    /// </summary>
    /// <summary>
    /// 助战垫子（电视版 `Challenge::UpdateVSAddPlants()`，`Challenge.cpp` 388-411）：
    /// 泳池每 30 秒（`3000` tick）给每一行补一张睡莲 —— 第 0 列没有就补第 0 列，
    /// 否则补在「最左那张右边还空着的睡莲」的右边一格，垫子链一格一格往右长。
    ///
    /// 屋顶的 `SEED_FLOWERPOT` 是同一支，本作还没有屋顶对战场景。
    /// 本作把左六列当植物区分界线，所以只铺到第 5 列（电视版铺满整条草坪）。
    /// </summary>
    private void _tick_under_plants(float delta)
    {
        if (!_has_under_plants)
        {
            return;
        }
        _under_plants_countdown -= delta;
        if (_under_plants_countdown > 0.0f)
        {
            return;
        }
        _under_plants_countdown = PvpRules.UNDER_PLANT_INTERVAL_SECONDS;
        add_under_plants();
    }

    /// <summary>补一轮助力垫子（探针直接调这一支，省得等 30 秒）；返回这一轮铺了几张</summary>
    public int add_under_plants()
    {
        if (!_has_under_plants || manager == null || _map == null)
        {
            return 0;
        }
        var placed = 0;
        var rows = manager.get_row_count();
        for (var lane = 0; lane < rows; lane++)
        {
            if (!_map.can_use_row(lane))
            {
                continue;
            }
            // 睡莲只铺水里；花盆每行都铺（屋顶整条草坪都要盆）
            if (_pool_stage && !_map.is_pool_row(lane))
            {
                continue;
            }
            var col = _under_plant_col(lane, _under_plant_id);
            if (col < 0 || col > PvpRules.PLANT_MAX_COL)
            {
                continue;
            }
            if (!string.IsNullOrEmpty(
                manager.get_plant_place_reject_reason(_under_plant_id, lane, col)))
            {
                continue;
            }
            if (manager.spawn_plant_at(_under_plant_id, lane, col) != null)
            {
                placed++;
            }
        }
        if (placed > 0)
        {
            Log.Info($"[pvp] 助战垫子：铺了 {placed} 张睡莲");
        }
        return placed;
    }

    /// <summary>
    /// 这一行该补垫子的列（`Challenge::GetUnderPlantCol()`）：
    /// 第 0 列没睡莲就是 0；否则取「最左那张右边空着的睡莲」的右边一格。没得补返回 -1。
    /// </summary>
    private int _under_plant_col(int lane, StringName under_id)
    {
        var has_base = false;
        var target = -1;
        for (var col = 0; col <= PvpRules.PLANT_MAX_COL; col++)
        {
            if (!_has_under_plant(lane, col, under_id))
            {
                continue;
            }
            if (col == 0)
            {
                has_base = true;
            }
            if (!_has_under_plant(lane, col + 1, under_id) && (target == -1 || col + 1 < target))
            {
                target = col + 1;
            }
        }
        return has_base ? target : 0;
    }

    /// <summary>
    /// 这一格有没有「垫子」那一层（睡莲 / 花盆）。原版问的是 `GetTopPlantAt(PLANT_ORDER_FOOT)`，
    /// 也就是**不看上面种了什么**：盆里种了向日葵，这一格仍然算有盆。
    /// </summary>
    private bool _has_under_plant(int lane, int col, StringName under_id)
    {
        foreach (var plant in manager.get_plants_at(lane, col))
        {
            if (plant != null && GodotObject.IsInstanceValid(plant) && plant.id == under_id)
            {
                return true;
            }
        }
        return false;
    }

    private void _tick_sky(float delta)
    {
        if (_finished)
        {
            return;
        }
        _sky_countdown -= delta;
        if (_sky_countdown > 0.0f)
        {
            return;
        }
        // 死斗：每次掉两份（原作模式 1 的 `aSpawnCount = 2`）
        var count = _sudden ? PvpRules.SKY_SUDDEN_RUSH_COUNT : 1;
        for (var index = 0; index < count; index++)
        {
            _spawn_sky_brain();
        }
        _sky_fallen++;
        var next = PvpRules.next_sky_countdown(_sky_fallen, _rng);
        _sky_countdown = _sudden ? next / PvpRules.SKY_SUDDEN_SCALE : next;
    }

    private void _spawn_sky_brain()
    {
        var x = (float)_rng.RandiRange(PvpRules.SKY_X_MIN, PvpRules.SKY_X_MAX);
        _spawn_brain_from(new Vector2(x, PvpRules.SKY_START_Y), true);
    }

    private void _spawn_brain_from(Vector2 start, bool from_sky)
    {
        var origin = _map.get_battle_origin();
        var target = _bar != null && GodotObject.IsInstanceValid(_bar)
            ? _bar.get_brain_icon_center() - origin
            : start;
        var drop = new PvpBrainDrop { Name = "PvpBrainDrop" };
        _lawn.AddChild(drop);
        if (from_sky)
        {
            drop.setup_sky(start, target, PvpRules.SKY_FALL_SECONDS);
        }
        else
        {
            drop.setup(start, target);
        }
        var sky = from_sky;
        drop.collected += value => _on_brain_collected(value, sky);
    }

    private void _on_brain_collected(int value, bool from_sky)
    {
        if (_finished)
        {
            return;
        }
        _brains += value;
        if (from_sky)
        {
            _sky_brains++;
        }
        else
        {
            _grave_brains++;
        }
        _play(SFX_BRAIN);
    }

    #endregion

    #region 键盘

    public override void _Input(InputEvent @event)
    {
        if (@event is not InputEventKey key || !key.Pressed || key.Echo)
        {
            return;
        }
        if (!_can_accept_input())
        {
            return;
        }
        // 同一套键位，谁在键盘上就操作谁：僵尸方（默认）或植物方（1P 选了僵尸）
        var handled = _zombie_mouse ? _handle_plant_key(key) : _handle_zombie_key(key);
        if (handled)
        {
            // 吃掉：方向键交给 GUI 焦点 / 回车点按钮会把键盘这一方的操作抢走
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        // 鼠标归僵尸方时：光标跟着鼠标走、左键落子。GUI（卡槽 / 面板）吃掉的不算
        if (!_zombie_mouse || !_can_accept_input())
        {
            return;
        }
        if (@event is InputEventMouseMotion)
        {
            _track_mouse_cell();
            return;
        }
        if (@event is not InputEventMouseButton button || !button.Pressed || button.ButtonIndex != MouseButton.Left)
        {
            return;
        }
        if (!_track_mouse_cell())
        {
            return;
        }
        GetViewport().SetInputAsHandled();
        _try_place();
    }

    private bool _handle_zombie_key(InputEventKey key)
    {
        switch (key.Keycode)
        {
            case Key.Up:
                _move_cursor(0, -1);
                return true;
            case Key.Down:
                _move_cursor(0, 1);
                return true;
            case Key.Left:
                _move_cursor(-1, 0);
                return true;
            case Key.Right:
                _move_cursor(1, 0);
                return true;
            case Key.Z:
                _cycle_card(-1);
                return true;
            case Key.X:
                _cycle_card(1);
                return true;
            case Key.Enter:
            case Key.KpEnter:
                _try_place();
                return true;
            default:
                return false;
        }
    }

    /// <summary>键盘种植物：与僵尸那一套同键位（方向键选框 / Z、X 换卡 / 回车种下）</summary>
    private bool _handle_plant_key(InputEventKey key)
    {
        switch (key.Keycode)
        {
            case Key.Up:
                _move_plant_cursor(0, -1);
                return true;
            case Key.Down:
                _move_plant_cursor(0, 1);
                return true;
            case Key.Left:
                _move_plant_cursor(-1, 0);
                return true;
            case Key.Right:
                _move_plant_cursor(1, 0);
                return true;
            case Key.Z:
                _cycle_plant_card(-1);
                return true;
            case Key.X:
                _cycle_plant_card(1);
                return true;
            case Key.Enter:
            case Key.KpEnter:
                _try_plant();
                return true;
            default:
                return false;
        }
    }

    /// <summary>鼠标打僵尸：光标跟着鼠标，落在草坪外 / 植物区就收起来（点也不落子）</summary>
    private bool _track_mouse_cell()
    {
        if (_map == null || _lawn == null)
        {
            return false;
        }
        // 视口/画布口径见 `BattleMap` 的坐标出口：鼠标点草坪一律走 `mouse_cell()`
        var cell = _map.mouse_cell();
        if (cell.X < PvpRules.ZOMBIE_MIN_COL || cell.Y < 0 || cell.Y >= manager.get_row_count())
        {
            if (_cursor != null && GodotObject.IsInstanceValid(_cursor))
            {
                _cursor.hide_cell();
            }
            return false;
        }
        _cell = cell;
        _refresh_cursor_visual();
        return true;
    }

    /// <summary>鼠标点了僵尸卡：直接换成那一张（与 Z / X 同效）</summary>
    private void _on_bar_card_clicked(int index)
    {
        if (!_zombie_mouse || !_can_accept_input() || index < 0 || index >= _specs.Count || index == _selected)
        {
            return;
        }
        _selected = index;
        _play(SFX_PLACE, -8.0f);
        _refresh_bar();
        _refresh_cursor_visual();
    }

    private bool _can_accept_input()
    {
        if (_finished || !_counting || !flow_is_running())
        {
            return false;
        }
        if (GetTree() == null || GetTree().Paused)
        {
            return false;
        }
        return _screen != null && GodotObject.IsInstanceValid(_screen) && _screen.is_operation_allowed();
    }

    private void _move_cursor(int dx, int dy)
    {
        var rows = manager.get_row_count();
        var max_col = BattleMap.COLUMNS - 1;
        var col = Mathf.Clamp(_cell.X + dx, PvpRules.ZOMBIE_MIN_COL, max_col);
        var lane = Mathf.Clamp(_cell.Y + dy, 0, Mathf.Max(0, rows - 1));
        var next = new Vector2I(col, lane);
        if (next == _cell)
        {
            return;
        }
        _cell = next;
        _refresh_cursor_visual();
    }

    private void _cycle_card(int delta)
    {
        if (_specs.Count == 0)
        {
            return;
        }
        _selected = ((_selected + delta) % _specs.Count + _specs.Count) % _specs.Count;
        _play(SFX_PLACE, -8.0f);
        _refresh_bar();
    }

    private void _try_place()
    {
        if (_specs.Count == 0)
        {
            return;
        }
        var spec = _specs[_selected];
        var lane = _cell.Y;
        var col = _cell.X;
        if (col < PvpRules.ZOMBIE_MIN_COL)
        {
            _reject(PvpRules.HINT_LEFT_ONLY);
            return;
        }
        if (!_map.can_use_row(lane))
        {
            _reject(PvpRules.HINT_NO_ROW);
            return;
        }
        if (!_states[_selected].is_ready())
        {
            _reject(_states[_selected].cooldown_left > 1000.0f
                ? PvpRules.HINT_CARD_DISABLED
                : PvpRules.HINT_COOLDOWN);
            return;
        }
        if (_brains < spec.cost)
        {
            _reject(PvpRules.HINT_NO_BRAIN);
            return;
        }
        if (spec.is_grave)
        {
            // 死斗里产资源卡停用（墓碑卡）
            if (_sudden)
            {
                _reject(PvpRules.HINT_SUDDEN_NO_GRAVE);
                return;
            }
            _place_grave(lane, col, spec);
            return;
        }
        _place_zombie(lane, col, spec);
    }

    private void _place_grave(int lane, int col, PvpRules.CardSpec spec)
    {
        if (_count_graves() >= PvpRules.MAX_GRAVES)
        {
            _reject(PvpRules.HINT_GRAVE_FULL);
            return;
        }
        // 泳池：碑立不到水里（电视版 `CanPlantAt(SEED_ZOMBIE_GRAVESTONE)` 的水面分支）
        if (_map.is_pool_row(lane))
        {
            _reject(PvpRules.HINT_GRAVE_WATER);
            return;
        }
        if (manager.get_grave_at(lane, col) != null)
        {
            _reject(PvpRules.HINT_GRAVE_TAKEN);
            return;
        }
        var grave = manager.spawn_grave_at(lane, col);
        if (grave == null)
        {
            _reject(PvpRules.HINT_GRAVE_TAKEN);
            return;
        }
        _dress_grave(grave);
        _pay(spec);
        _play(SFX_GRAVE);
    }

    private void _place_zombie(int lane, int col, PvpRules.CardSpec spec)
    {
        // 旗帜卡不放「一只」：电视版 `GamepadControls.cpp` 1316 放 `ZOMBIE_FLAG` 走的是
        // 「一大波僵尸」横幅 + `SOUND_HUGE_WAVE` + `Board::SpawnZombieWave()` 那一支
        if (spec.zombie_id == PvpRules.FLAG_ID)
        {
            _place_flag_wave(spec);
            return;
        }
        // 场地合法性（原版 `AddZombieInRow()` 前面那两道：`CanAddZombie` 里问
        // `ZombieTypeCanWalkOnRoof()` / `ZombieTypeCanGoInPool()`）
        if (_map != null && _map.is_roof_stage() && !ZombieWaves.can_walk_roof(spec.zombie_id))
        {
            _reject(PvpRules.HINT_ZOMBIE_ROOF);
            return;
        }
        if (_map != null && _map.is_pool_row(lane) && !ZombieWaves.can_enter_pool(spec.zombie_id))
        {
            _reject(PvpRules.HINT_ZOMBIE_WATER);
            return;
        }
        var x = _map.get_plant_anchor(col, lane).X - 30.0f;
        var zombie = manager.spawn_summoned_zombie(spec.zombie_id, lane, new Vector2(x, 0.0f), 0);
        if (zombie == null)
        {
            _reject("这只僵尸放不下");
            return;
        }
        // 对战专属的僵尸特调（气球贴地飞 / 越植物爬升 / 370 飞血 / 0.3 速；新平衡下啃防守卡翻倍）
        PvpRules.apply_vs_zombie_balance(zombie, (PvpRules.BalanceMode)PvpSettings.balance_mode);
        _pay(spec);
        _play(SFX_PLACE);
    }

    /// <summary>
    /// 旗帜卡 = 「放一波」（不是放一只）。
    ///
    /// 电视版 `GamepadControls.cpp` 1316-1323：放下 `ZOMBIE_FLAG` 这一支只做三件事 ——
    /// `DisplayAdviceAgain("[ADVICE_HUGE_WAVE]")`（一大波僵尸横幅）、`PlaySample(SOUND_HUGE_WAVE)`、
    /// `mBoard->SpawnZombieWave()`；其余僵尸才走 `AddZombieInRow(..., ZOMBIE_WAVE_VS, ...)`。
    /// 而 `Board::IsFlagWave()` 在 `GAMEMODE_MP_VS` 下直接 `return true`（Board.cpp 4302），
    /// 所以这一波按 `PickZombieWaves()` 的旗帜波口径出：`min(points,8)` 只普通 + 1 只旗帜 +
    /// `points×2.5` 点数按权重买来的僵尸（见 [method PvpRules.build_flag_wave]）。
    /// 僵尸照 `SpawnZombieWave()` 逐只 `AddZombie` 的走法从右缘随机行进来，按
    /// [constant PvpRules.VS_FLAG_STAGGER_SECONDS] 错开。
    /// </summary>
    private async void _place_flag_wave(PvpRules.CardSpec spec)
    {
        if (manager == null || !GodotObject.IsInstanceValid(manager))
        {
            return;
        }
        var registries = ModLoader.Instance != null ? ModLoader.Instance.registries : null;
        var roster = PvpRules.build_flag_wave(_flag_waves, registries);
        // 旗帜波是随机行乱放：先按本关场地剔掉「这一关根本走不了」的（屋顶的冰车 / 雪橇、
        // 水路的蹦极），不然会出现一只卡在原地不动的僵尸
        if (_map != null)
        {
            var legal = new List<StringName>();
            foreach (var id in roster)
            {
                if (_map.is_roof_stage() && !ZombieWaves.can_walk_roof(id))
                {
                    Log.Info($"[pvp] 旗帜波剔掉 {id}：上不了屋顶");
                    continue;
                }
                if (_map.is_pool_stage() && !ZombieWaves.can_enter_pool(id))
                {
                    Log.Info($"[pvp] 旗帜波剔掉 {id}：不能下水");
                    continue;
                }
                legal.Add(id);
            }
            roster = legal;
        }
        var mode = (PvpRules.BalanceMode)PvpSettings.balance_mode;
        _pay(spec);
        _flag_waves += 1;

        if (_screen != null && GodotObject.IsInstanceValid(_screen))
        {
            var hud = _screen.get_battle_hud();
            if (hud != null && GodotObject.IsInstanceValid(hud))
            {
                hud.show_huge_wave_warning();
            }
        }
        _play(BattleScreen.SFX_HUGE_WAVE, -4.0f);
        Log.Info($"[pvp] 旗帜卡：第 {_flag_waves} 波 {roster.Count} 只（{string.Join("、", roster.ConvertAll(id => id.ToString()))}）");

        var rows = manager.get_row_count();
        foreach (var zombie_id in roster)
        {
            if (!GodotObject.IsInstanceValid(this) || _finished || manager == null || !GodotObject.IsInstanceValid(manager))
            {
                return;
            }
            var lane = rows > 0 ? _rng.RandiRange(0, rows - 1) : 0;
            var jitter = _rng.RandfRange(PvpRules.VS_FLAG_SPAWN_JITTER_MIN, PvpRules.VS_FLAG_SPAWN_JITTER_MAX);
            var zombie = manager.spawn_zombie(zombie_id, lane, jitter, 0);
            if (zombie != null)
            {
                PvpRules.apply_vs_zombie_balance(zombie, mode);
            }
            await wait(PvpRules.VS_FLAG_STAGGER_SECONDS);
        }
    }

    private void _pay(PvpRules.CardSpec spec)
    {
        _brains = Mathf.Max(0, _brains - spec.cost);
        // 死斗冷却：防守/铁门/垃圾桶不缩、灰烬 /2、其余 /3（原作 `Plant::GetRefreshTime()`）
        var legacy = PvpSettings.balance_mode == (int)PvpRules.BalanceMode.Legacy;
        var cooldown = _sudden ? spec.cooldown / PvpRules.sudden_cooldown_scale(spec.key, legacy) : spec.cooldown;
        _states[_selected].start_cooldown(cooldown);
        _refresh_bar();
    }

    private void _reject(string text)
    {
        if (_bar != null && GodotObject.IsInstanceValid(_bar))
        {
            _bar.show_hint(text);
        }
        _play(SFX_REJECT, -4.0f);
    }

    #endregion

    #region 光标与胜负

    private void _refresh_cursor_visual()
    {
        if (_cursor == null || !GodotObject.IsInstanceValid(_cursor))
        {
            return;
        }
        if (!flow_is_running() || _finished || _map == null)
        {
            _cursor.hide_cell();
            return;
        }
        _cursor.set_cell(_map.get_cell_rect(_cell.X, _cell.Y), _can_pay_selected());
    }

    /// <summary>当前选中的卡「钱够、冷却好、这一行能放」——只用来决定光标颜色</summary>
    private bool _can_pay_selected()
    {
        if (_specs.Count == 0 || _selected >= _specs.Count)
        {
            return false;
        }
        if (!_states[_selected].is_ready() || _brains < _specs[_selected].cost)
        {
            return false;
        }
        return _map == null || _map.can_use_row(_cell.Y);
    }

    private int _count_graves()
    {
        if (manager == null)
        {
            return 0;
        }
        var graves = manager.get_graves();
        if (graves == null)
        {
            return 0;
        }
        var count = 0;
        foreach (var grave in graves)
        {
            if (grave != null && GodotObject.IsInstanceValid(grave))
            {
                count++;
            }
        }
        return count;
    }

    /// <summary>
    /// 一个靶子被打掉了：累计到 3 个就是植物方胜（原作 `GetMPTargetCount() &lt;= 2` 那条）
    /// </summary>
    private void _on_target_died(PvpTarget target)
    {
        if (_finished)
        {
            return;
        }
        _killed_targets++;
        var lane = target != null && GodotObject.IsInstanceValid(target) ? target.lane : -1;
        Log.Info($"[pvp] 第 {lane} 行靶子倒下：{_killed_targets}/{_targets_to_win}");
        _refresh_bar();
        if (_killed_targets >= _targets_to_win)
        {
            _on_plant_won();
        }
    }

    private void _on_plant_won()
    {
        if (_finished)
        {
            return;
        }
        _finished = true;
        _show_trophy(true);
        _show_banner("植物方胜利！", new Color(0.65f, 1.0f, 0.6f));
        _hide_cursor();
        Log.Info($"[pvp] 靶子打穿 {_killed_targets} 个：植物方胜（僵尸方剩 {_brains} 大脑）");
        _finish_after_banner();
    }

    private void _on_zombie_won()
    {
        if (_finished)
        {
            return;
        }
        _finished = true;
        _show_trophy(false);
        _show_banner("僵尸方胜利！", new Color(1.0f, 0.58f, 0.55f));
        _hide_cursor();
        Log.Info("[pvp] 僵尸进屋：僵尸方胜");
    }

    private async void _finish_after_banner()
    {
        await wait(BANNER_SECONDS);
        if (!GodotObject.IsInstanceValid(this) || !GodotObject.IsInstanceValid(_screen))
        {
            return;
        }
        if (flow_is_running())
        {
            finish_flow();
        }
    }

    /// <summary>
    /// 结算奖杯（原版 `VSResultsMenu`：绿奖杯 / 紫奖杯放在一只底座上，从下面升上来）。
    ///
    /// 本作没有单独的 VS 结算菜单，就在战斗层上压一层淡黑 + 把奖杯升到横幅上方，
    /// 横幅亮 2.4 秒后照旧走 `finish_flow()` 进本体结算。素材是电视版
    /// `MP_PLANT_TROPHY` / `MP_ZOMBIE_TROPHY` / `MP_TROPHY_BASE`（96x96 各一张）。
    /// </summary>
    private void _show_trophy(bool plant_won)
    {
        var overlay = _screen != null ? _screen.get_ui_overlay() : null;
        if (overlay == null || _trophy != null)
        {
            return;
        }
        var base_tex = AssetRegistry.get_texture(TROPHY_BASE);
        var cup_tex = AssetRegistry.get_texture(plant_won ? TROPHY_PLANT : TROPHY_ZOMBIE);
        if (base_tex == null || cup_tex == null)
        {
            Log.Warn("[pvp] 奖杯贴图取不到，结算只留横幅");
            return;
        }

        var view = _screen.GetViewportRect().Size;
        var layer = new Control
        {
            Name = "PvpTrophy",
            Size = view,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        overlay.AddChild(layer);

        var dim = new ColorRect
        {
            Name = "Dim",
            Color = new Color(0.0f, 0.0f, 0.0f, 0.42f),
            Size = view,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        layer.AddChild(dim);

        // 底座 + 奖杯：贴图都是 96x96，但四周有透明边（底座内容 y 20..78、奖杯内容 y 10..86），
        // 所以按「奖杯内容底边压在底座内容顶边」算，别用贴图边对边（会空 30 px）
        var rise = new Control { Name = "Rise", MouseFilter = Control.MouseFilterEnum.Ignore };
        layer.AddChild(rise);
        var mid_x = view.X * 0.5f;
        var base_top = view.Y * 0.34f - 8.0f - TROPHY_BASE_BOTTOM;
        rise.AddChild(new TextureRect
        {
            Name = "Base",
            Texture = base_tex,
            Position = new Vector2(mid_x - TROPHY_SIZE * 0.5f, base_top),
            Size = new Vector2(TROPHY_SIZE, TROPHY_SIZE),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        });
        rise.AddChild(new TextureRect
        {
            Name = "Cup",
            Texture = cup_tex,
            Position = new Vector2(mid_x - TROPHY_SIZE * 0.5f, base_top + TROPHY_BASE_TOP - TROPHY_CUP_BOTTOM),
            Size = new Vector2(TROPHY_SIZE, TROPHY_SIZE),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        });
        _trophy = layer;
        // 横幅要压在暗幕上面（`_show_banner` 紧接着才亮字），所以把它提到最前
        if (_banner != null && GodotObject.IsInstanceValid(_banner))
        {
            _banner.MoveToFront();
        }

        // 原版是奖杯从底下升上来（`TodAnimateCurve(0, 50, …)` 的线性位移），升到位停住
        rise.Position = new Vector2(0.0f, view.Y * 0.5f);
        var tween = CreateTween();
        tween.TweenProperty(rise, "position", Vector2.Zero, 0.55f)
            .SetTrans(Tween.TransitionType.Back)
            .SetEase(Tween.EaseType.Out);
    }

    private void _show_banner(string text, Color color)    {
        if (_banner == null || !GodotObject.IsInstanceValid(_banner))
        {
            return;
        }
        _banner.Text = text;
        _banner.AddThemeColorOverride("font_color", color);
        _banner.Visible = true;
    }

    private void _hide_cursor()
    {
        if (_cursor != null && GodotObject.IsInstanceValid(_cursor))
        {
            _cursor.hide_cell();
        }
        if (_plant_cursor != null && GodotObject.IsInstanceValid(_plant_cursor))
        {
            _plant_cursor.hide_cell();
        }
    }

    #endregion

    #region 植物方键盘

    /// <summary>方向键：黄框在植物区（前 [member PvpRules.PLANT_MAX_COL] 列）里挪</summary>
    private void _move_plant_cursor(int dx, int dy)
    {
        var rows = manager.get_row_count();
        var col = Mathf.Clamp(_plant_cell.X + dx, 0, PvpRules.PLANT_MAX_COL);
        var lane = Mathf.Clamp(_plant_cell.Y + dy, 0, Mathf.Max(0, rows - 1));
        var next = new Vector2I(col, lane);
        if (next == _plant_cell)
        {
            return;
        }
        _plant_cell = next;
        _refresh_plant_cursor();
        _screen?.set_plant_preview_cell(_plant_cell);
    }

    /// <summary>Z / X：换一张还能用的卡（用不了的跳过，一张都没有就蜂鸣）</summary>
    private void _cycle_plant_card(int delta)
    {
        if (_plant_bank == null || _plant_bank.packets.Count == 0)
        {
            return;
        }
        var count = _plant_bank.packets.Count;
        for (var step = 1; step <= count; step++)
        {
            var index = ((_plant_selected + delta * step) % count + count) % count;
            if (index == _plant_selected || !_plant_bank.can_use(index))
            {
                continue;
            }
            _select_plant_card(index);
            _play(SFX_PLACE, -8.0f);
            return;
        }
        _play(SFX_REJECT, -4.0f);
    }

    /// <summary>
    /// 把第 [param index] 张卡设成选中：写 `bank.selected_index` 让卡槽自己高亮，
    /// 再让核心把落格幽灵换成这张卡。不走 `SeedBank.select()` 的「同一张再点就放下」。
    /// </summary>
    private void _select_plant_card(int index)
    {
        _plant_selected = index;
        if (_plant_bank != null && _plant_bank.selected_index != index)
        {
            _plant_bank.select(index);
        }
        _screen?.show_plant_preview(index);
        _screen?.set_plant_preview_cell(_plant_cell);
        _refresh_plant_cursor();
    }

    /// <summary>种下的那张进了冷却：换一张还能用的；一张都没有就收掉选中与幽灵</summary>
    private void _reselect_plant_card()
    {
        if (_plant_bank == null || _plant_bank.packets.Count == 0)
        {
            return;
        }
        if (_plant_selected >= 0 && _plant_selected < _plant_bank.packets.Count && _plant_bank.can_use(_plant_selected))
        {
            _select_plant_card(_plant_selected);
            return;
        }
        for (var index = 0; index < _plant_bank.packets.Count; index++)
        {
            if (_plant_bank.can_use(index))
            {
                _select_plant_card(index);
                return;
            }
        }
        _plant_selected = -1;
        _plant_bank.clear_selection();
        _screen?.clear_plant_preview();
        _refresh_plant_cursor();
    }

    /// <summary>回车：把选中的卡种在黄框那一格（扣阳光、进冷却、放不下就蜂鸣）</summary>
    private void _try_plant()
    {
        if (_screen == null || _plant_selected < 0)
        {
            _play(SFX_REJECT, -4.0f);
            return;
        }
        if (!_screen.try_plant_card_at(_plant_selected, _plant_cell))
        {
            _play(SFX_REJECT, -4.0f);
            return;
        }
        _reselect_plant_card();
    }

    private void _refresh_plant_cursor()
    {
        if (_plant_cursor == null || !GodotObject.IsInstanceValid(_plant_cursor))
        {
            return;
        }
        if (!flow_is_running() || _finished || _map == null)
        {
            _plant_cursor.hide_cell();
            return;
        }
        _plant_cursor.set_cell(_map.get_cell_rect(_plant_cell.X, _plant_cell.Y), _plant_can_place());
    }

    /// <summary>黄框颜色：「这一格能种」= 卡选中且买得起、这一行还能用</summary>
    private bool _plant_can_place()
    {
        if (_plant_bank == null || _plant_selected < 0 || _plant_selected >= _plant_bank.packets.Count)
        {
            return false;
        }
        if (!_plant_bank.can_use(_plant_selected))
        {
            return false;
        }
        return _map == null || _map.can_use_row(_plant_cell.Y);
    }

    #endregion

    private static void _play(string path, float volume_db = 0.0f)
    {
        var stream = AssetRegistry.get_audio(path);
        if (stream == null || SoundManager.Instance == null)
        {
            return;
        }
        SoundManager.Instance.play_sfx_with_pool(stream, volume_db);
    }
}
