using Godot;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 主菜单（原版 `SelectorScreen`，实现见 `Lawn/Widget/GameSelector.cpp`）
///
/// 结构：天空底板 + 云 + 三块背景（左树 / 中房子 / 右墓碑板）+ 右侧木牌按钮 + 左上欢迎木牌。
/// 三块背景的坐标取自原版 reanim 滑入后的最终位置（对照 `../Dream/src/menus/start_menu/start_menu.tscn`），
/// 开场从屏幕下方滑上来对应原版 `anim_open`。
///
/// 云和叶子在原版里是逐帧 reanim：这里没有搬帧数据，云改成按各自速度横向漂（到边回卷），
/// 叶子改成小幅正弦摆动；差异待收口记入 `docs/备忘.md`。
///
/// 画面基准：16:9 的 1066x600（`canvas_items` + `keep_height`，窗口比例 16:9~4:3 任意）。
/// 左树 / 右墓碑板锚在**屏幕左右边缘**（水平方向贴边自适应，含按钮组 / 花 / 选项），
/// 中间房子 / 云在居中固定的 `Stage`（1066x600）里，窄窗口左右对称裁掉，
/// 木牌贴屏幕左上；`Backdrop` 是窗口比 16:9 还宽时的黑底兜底。
///
/// 状态：用户系统已接入（`UserManager` + `UserDialog`），木牌名字 / 冒险关卡号 /
/// 模式解锁 / 道具入口都按当前用户档算 ——
///   · 没开打冒险模式：Start Adventure 木牌，不显示关卡号
///   · 迷你游戏 / 解谜 / 生存 未解锁 → 置灰，点击给解锁提示
///   · 花园 / 图鉴 / 商店 未获得 → 整块隐藏
///
/// 二级界面接线（全部对标 `GameSelector::ButtonDepress`）：
///   · 冒险模式 → 僵尸手破土过场（`assets/reanim/Zombie_hand.scn`，R2Ga 从原版 reanim 转出）
///   · 三个模式 → 选关界面（`challenge_screen.tscn`，按页号进）
///   · 选项     → 场景内模态面板（`options_dialog.tscn`）
///   · 帮助     → 僵尸笔记页（`help_screen.tscn`）
///   · 花园 / 图鉴 / 商店 → 各自的框架场景（棋盘 / 图鉴 / 商品数据都没移植）
///   · 成就墙 → 左树底部基座（原版 `_HAS_ACHIEVEMENTS` 版本的 `mAchievementsButton`）
/// </summary>
public partial class StartMenu : Control
{
    //region 常量

    /// <summary>
    /// 三块背景滑入后的最终位置（原版 reanim 的末帧）
    ///
    /// 左树 / 右墓碑板**贴屏幕左右边缘**（.tscn 里锚左下 / 右下），宽度怎么变都贴边，
    /// 所以这里只记滑入终点的 y；中间房子锚在居中画布 `Stage` 的左下角（左沿 x=0
    /// 紧贴屏幕左沿，720 宽超出屏幕右侧的部分由正好盖在那里的墓碑板挡住），
    /// 坐标按 1066x600。
    /// </summary>
    public const float STAGE_W = 1066.0f;
    public const float STAGE_H = 600.0f;
    public const float BG_RIGHT_HOME_Y = 41.0f;
    public const float BG_LEFT_HOME_Y = -80.0f;
    public static readonly Vector2 BG_CENTER_HOME = new(0.0f, 250.0f);
    public static readonly Vector2 WOOD_SIGN_HOME = new(23.0f, -8.0f);
    /// <summary>「换用户」小木牌在 WoodSign 里的本地坐标（与 .tscn 的偏移一致）</summary>
    public static readonly Vector2 CHANGE_USER_HOME = new(2.5f, 134.8f);
    /// <summary>背景滑入耗时；木牌在背景到位后再落下来（原版 anim_open 的时序，单位秒）</summary>
    public const float SLIDE_TIME = 0.5f;
    public const float SIGN_DROP_TIME = 0.43f;
    public const float SIGN_BOUNCE_TIME = 0.13f;

    /// <summary>
    /// 成就墙进出：原版 `GameSelector::SlideTo(0, -600)` 的 75 tick @100Hz、`CURVE_EASE_IN_OUT`。
    /// 两屏同屏一起滑 —— 菜单整页上滑 600、成就墙从屏幕下沿补位（`mAchievementsWidget->Move(x, aNewY + 600)`）。
    /// </summary>
    public const float ACHIEVEMENTS_SLIDE_SECONDS = 0.75f;
    public const float ACHIEVEMENTS_SLIDE_DISTANCE = 600.0f;

    /// <summary>
    /// 未解锁的模式按钮 → 解锁提示（门槛取自原版：迷你游戏 3-2 / 解谜 4-6 / 生存 5-10）
    /// 换行是手写的：Godot 的自动换行按字符断行，中文会在词中间劈开（"迷你游/戏"）。
    /// </summary>
    public static readonly Dictionary<string, string> MODE_UNLOCK_TIP = new()
    {
        { "BG_Right/Menu/Button2", "通关冒险模式 3-2 后\n才能进入迷你游戏" },
        { "BG_Right/Menu/Button3", "通关冒险模式 4-6 后\n才能进入解谜模式" },
        { "BG_Right/Menu/Button4", "通关冒险模式 5-10 后\n才能进入生存模式" },
    };

    /// <summary>未获得的道具入口（花园 5-4 / 图鉴 2-4 / 商店 3-4）：没解锁就整块隐藏</summary>
    public static readonly string[] ITEM_BUTTON_PATHS =
    {
        "BG_Right/Item/TextureButton",
        "BG_Right/Item/TextureButton2",
        "BG_Right/Item/TextureButton3",
    };

    /// <summary>关卡号三个 Sprite2D 的基准本地坐标（照原版 `GameSelector::DrawOverlay` 的 +486/+509/+518 换算到 LevelText 内）</summary>
    public static readonly Vector2 LEVEL_FIRST_HOME = new(6.0f, 8.0f);
    public static readonly Vector2 LEVEL_SECOND_HOME = new(29.0f, 11.0f);
    public static readonly Vector2 LEVEL_SECOND_LOW_HOME = new(38.0f, 12.0f);

    /// <summary>
    /// 花园按钮上的水滴气泡（原版 `GameSelector.cpp:1078-1079`）：气泡图左上角在按钮 `+(106, 36)`，
    /// 水滴左上角在 `+(123, 45)` —— 两者都是图像左上角，Sprite2D 用 `Centered = false` 直接照抄。
    /// </summary>
    public static readonly Vector2 GARDEN_HINT_BUBBLE_HOME = new(106.0f, 36.0f);
    public static readonly Vector2 GARDEN_HINT_DROP_HOME = new(123.0f, 45.0f);

    /// <summary>
    /// 冒险模式木牌的两套贴图：没开打（Start Adventure）/ 已开打（Adventure + 关卡号）
    /// 原版 `GameSelector::SyncProfile` 的 `mShowStartButton` 决定用哪套。
    /// </summary>
    public const string ADVENTURE_TEXTURE_PATH = "res://pak/reanim/SelectorScreen_Adventure_button.png";
    public const string ADVENTURE_HIGHLIGHT_PATH = "res://pak/reanim/SelectorScreen_Adventure_highlight.png";
    public const string START_ADVENTURE_TEXTURE_PATH = "res://pak/reanim/SelectorScreen_StartAdventure_Button1.png";
    public const string START_ADVENTURE_HIGHLIGHT_PATH = "res://pak/reanim/SelectorScreen_StartAdventure_Highlight.png";

    /// <summary>未解锁模式按钮的灰度（原版 `SetColor(Color(128,128,128))`）</summary>
    public static readonly Color LOCKED_TINT = new(0.5f, 0.5f, 0.5f, 1.0f);

    /// <summary>
    /// 没有任何用户时（首次启动的创建面板还没关掉）木牌上的兜底名字。
    /// 原版在 `GameSelector::Draw` 里画 `mPlayerInfo->mName + '!'`；有用户时一律读当前用户。
    /// </summary>
    public const string PLACEHOLDER_PLAYER_NAME = "玩家";

    /// <summary>
    /// 木牌名字的落点，口径照抄 `GameSelector::Draw`：
    ///   `aOffsetMatrix.Translate(170.5f - (int)(aStringWidth * 0.5f), 102.5f)`
    /// 注意这两个数是**屏幕坐标**（原版把名字当 woodsign1 的附件挂在「基础姿态」空间里，
    /// 木牌落定后 overlay ≈ 单位阵，offset 就是画面绝对位置），不是相对贴图左上角：
    /// woodsign1 轨道自身在 (22, -8)（再叠 reanim 的 0.5 位置），而本项目里木牌 Control
    /// 的原点就是贴图左上角，所以这里减掉贴图那一截，得到相对木牌的落点。
    /// </summary>
    public const float PLAYER_NAME_CENTER_X = 170.5f - 22.5f;
    public const float PLAYER_NAME_BASELINE_Y = 102.5f + 7.5f;

    /// <summary>用户面板场景（列表页；新建 / 删除确认两页由它自己按兄弟节点挂出来）</summary>
    public const string USER_DIALOG_SCENE = "res://src/menus/start_menu/user_dialog.tscn";
    /// <summary>二级界面（原版 `GameSelector::ButtonDepress` 各个分支的目标）</summary>
    public const string CHALLENGE_SCREEN_SCENE = "res://src/menus/challenge_screen/challenge_screen.tscn";
    public const string OPTIONS_DIALOG_SCENE = "res://src/menus/start_menu/options_dialog.tscn";
    public const string HELP_SCREEN_SCENE = "res://src/menus/help_screen/help_screen.tscn";
    public const string STORE_SCREEN_SCENE = "res://src/menus/store_screen/store_screen.tscn";
    public const string ALMANAC_SCREEN_SCENE = "res://src/menus/almanac_screen/almanac_screen.tscn";
    public const string ZEN_GARDEN_SCENE = "res://src/menus/zen_garden/zen_garden_screen.tscn";
    public const string ACHIEVEMENTS_SCENE = "res://src/menus/achievements/achievements_screen.tscn";

    /// <summary>道具入口 → 目标场景（顺序与 `ITEM_BUTTON_PATHS` 一致：花园 / 图鉴 / 商店）</summary>
    public static readonly Dictionary<string, string> ITEM_SCENES = new()
    {
        { "BG_Right/Item/TextureButton", ZEN_GARDEN_SCENE },
        { "BG_Right/Item/TextureButton2", ALMANAC_SCREEN_SCENE },
        { "BG_Right/Item/TextureButton3", STORE_SCREEN_SCENE },
    };

    /// <summary>模式按钮 → 选关界面的页号（原版 `GameSelector_MiniGame/Puzzle/Survival` 的 `ChallengePage`）</summary>
    public static readonly Dictionary<string, int> MODE_PAGES = new()
    {
        { "BG_Right/Menu/Button2", ChallengeDefs.PAGE_CHALLENGE },
        { "BG_Right/Menu/Button3", ChallengeDefs.PAGE_PUZZLE },
        { "BG_Right/Menu/Button4", ChallengeDefs.PAGE_SURVIVAL },
    };

    /// <summary>僵尸手破土过场（R2Ga 从 `pak/reanim/Zombie_hand.reanim` 转出的场景，动画名 `ALL_ANIMS`）</summary>
    public const string ZOMBIE_HAND_SCENE = "res://assets/reanim/Zombie_hand.scn";
    public const string ZOMBIE_HAND_ANIM = "ALL_ANIMS";
    /// <summary>
    /// 原版 `AddReanimation(-70, 10)` 是**屏幕坐标**；本项目把右墓碑板贴到屏幕右边缘
    /// （原版 800 画面里它在 x=71、y=41），所以手挂到 `BG_Right` 下并减掉这一截：
    /// (-70 - 71, 10 - 41)。这样手随墓碑板贴边，永远落在右半边。
    /// </summary>
    public static readonly Vector2 ZOMBIE_HAND_OFFSET = new(-141.0f, -31.0f);
    /// <summary>原版 `mStartCounter`：125 tick 播 evil laugh、450 tick 进关（100 tick/秒）</summary>
    public const float ADVENTURE_LAUGH_TIME = 1.25f;
    public const float ADVENTURE_HOLD_TIME = 4.5f;
    /// <summary>起程时冒险木牌每 20 tick 闪一次（原版 `mStartButton->SetColor(Color(128,128,128))` 的开关）</summary>
    public const float ADVENTURE_BLINK_INTERVAL = 0.2f;

    /// <summary>原版音效对应关系（`pak/sounds/` 文件名即原版资源名）</summary>
    public const string SFX_BLEEP = "res://pak/sounds/bleep.ogg";              // 悬停：FOLEY_BLEEP
    public const string SFX_TAP = "res://pak/sounds/tap.ogg";                  // 普通按钮：SOUND_TAP
    public const string SFX_GRAVEBUTTON = "res://pak/sounds/gravebutton.ogg";  // 模式木牌：SOUND_GRAVEBUTTON
    public const string SFX_ROLL_IN = "res://pak/sounds/roll_in.ogg";          // 开场滚动：SOUND_ROLL_IN
    public const string SFX_LIMBS_POP = "res://pak/sounds/limbs_pop.ogg";      // 点花：FOLEY_LIMBS_POP
    public const string SFX_DIRT_RISE = "res://pak/sounds/dirt_rise.ogg";      // 僵尸手破土：FOLEY_DIRT_RISE
    public const string SFX_EVILLAUGH = "res://pak/sounds/evillaugh.ogg";      // 起程奸笑：SOUND_EVIL_LAUGH
    public const string SFX_LOSEMUSIC = "res://pak/sounds/losemusic.ogg";      // 起程停乐：SOUND_LOSEMUSIC

    /// <summary>每朵云横向漂移的速度（像素/秒），顺序与场景里 `Cloud` 下的子节点一致</summary>
    public static readonly float[] CLOUD_SPEEDS = { 6.0f, 9.0f, 4.5f, 7.5f, 5.0f, 3.0f };

    //endregion

    //region 节点

    /// <summary>16:9 固定画布：窗口比例变窄时左右对称裁掉，画布内的坐标永远按 1066x600 算</summary>
    private Control _stage;
    private TextureRect _bg_right;
    private TextureRect _bg_left;
    private TextureRect _bg_center;
    private Control _cloud_layer;
    private Control _wood_sign;
    private TextureRect _wood_sign_board;
    private TextureButton _change_user_button;
    private Label _player_name_label;
    private Control _flower_group;
    private Control _leaf_group;

    private TextureButton _adventure_button;
    private Control _level_text;
    private Sprite2D _level_first;
    private Sprite2D _level_second;
    private Sprite2D _level_second_low;

    private Control _message_box;
    private Label _message_label;
    private TextureButton _message_ok;
    private TextureButton _message_yes;
    private TextureButton _message_no;

    /// <summary>花园入口上的「有植物渴了」水滴气泡</summary>
    private Node2D _garden_water_hint;

    /// <summary>
    /// 菜单整页的滑动容器：成就墙进场时整页上滑 600（原版 `GameSelector` 自己 `SlideTo`，
    /// 成就墙贴着它的下沿一起进）。黑底 `Backdrop` 和模态弹窗不进来 —— 它们不跟菜单滑。
    /// </summary>
    private Control _menu_slide;
    /// <summary>挂在菜单里的成就墙（原版 `mAchievementsWidget`）；非空 = 成就页已挂上（含滑动中）</summary>
    private AchievementsScreen _achievements_screen;
    /// <summary>两屏滑动剩余秒数；成就页 y = lerp(from, to)，菜单 y = 成就页 y - 600</summary>
    private float _achievements_slide_left;
    private float _achievements_from;
    private float _achievements_to;
    /// <summary>这一趟是退场（滑完就把成就墙卸掉、按钮解禁）</summary>
    private bool _achievements_leaving;

    //endregion

    /// <summary>当前弹窗「是」按钮要做的事（普通提示时为空）</summary>
    private Action _confirm_action;
    /// <summary>Cloud 下的云朵贴图（场景顺序即漂移顺序）</summary>
    private readonly List<TextureRect> _clouds = new();
    /// <summary>用户切换列表（从 `user_dialog.tscn` 实例化，常驻本场景；新建 / 删除确认页是它的兄弟节点）</summary>
    private UserDialog _user_dialog;
    /// <summary>选项面板（同样是场景内模态，常驻本场景）</summary>
    private OptionsDialog _options_dialog;
    /// <summary>僵尸手过场是否正在播（进行中整屏按钮不可点，对应原版 `DisableButtons(true)`）</summary>
    private bool _starting_game;
    /// <summary>过场已播时长（秒，对应原版 `mStartCounter`）</summary>
    private float _adventure_elapsed;
    /// <summary>奸笑是否已播（原版只在 counter == 125 时播一次）</summary>
    private bool _adventure_laugh_played;
    /// <summary>木牌闪烁的累计时间</summary>
    private float _adventure_blink;
    /// <summary>过场里的僵尸手节点</summary>
    private Node2D _adventure_hand;

    public override void _Ready()
    {
        // 主菜单沿用标题曲（原版 `MusicTitleScreenInit()` 起的那首，回菜单时被别的曲子顶掉就换回来）
        SoundManager.Instance.make_sure_music(MusicTracks.MUSIC_TUNE_TITLE_CRAZY_DAVE_MAIN_THEME);
        _stage = GetNode<Control>("Stage");
        _bg_right = GetNode<TextureRect>("BG_Right");
        _bg_left = GetNode<TextureRect>("BG_Left");
        _bg_center = GetNode<TextureRect>("Stage/BG_Center");
        _cloud_layer = GetNode<Control>("Stage/Cloud");
        _wood_sign = GetNode<Control>("WoodSign");
        _wood_sign_board = GetNode<TextureRect>("WoodSign/TextureRect");
        _change_user_button = GetNode<TextureButton>("WoodSign/ChangeUserButton");
        _player_name_label = GetNode<Label>("WoodSign/TextureRect/Label");
        _flower_group = GetNode<Control>("BG_Right/Flower");
        _leaf_group = GetNode<Control>("BG_Right/Leaf");

        _adventure_button = GetNode<TextureButton>("BG_Right/Menu/Button1");
        _level_text = GetNode<Control>("BG_Right/Menu/Button1/LevelText");
        _level_first = GetNode<Sprite2D>("BG_Right/Menu/Button1/LevelText/FirstNumber");
        _level_second = GetNode<Sprite2D>("BG_Right/Menu/Button1/LevelText/SecondNumber");
        _level_second_low = GetNode<Sprite2D>("BG_Right/Menu/Button1/LevelText/SecondNumberLow");

        _message_box = GetNode<Control>("MessageBox");
        _message_label = GetNode<Label>("MessageBox/Frame/Body");
        _message_ok = GetNode<TextureButton>("MessageBox/Frame/Ok");
        _message_yes = GetNode<TextureButton>("MessageBox/Frame/Yes");
        _message_no = GetNode<TextureButton>("MessageBox/Frame/No");

        _collect_clouds();
        // 菜单内容收进整页滑动容器（成就墙进场时整页上滑 600）；模态弹窗留在根上、不跟着滑
        _build_menu_slide();
        _user_dialog = AssetRegistry.instantiate(USER_DIALOG_SCENE) as UserDialog;
        if (_user_dialog != null)
        {
            _user_dialog.Name = "UserDialog";
            AddChild(_user_dialog);
        }
        else
        {
            Log.Error($"主菜单：用户面板场景加载失败（{USER_DIALOG_SCENE}）");
        }
        _options_dialog = AssetRegistry.instantiate(OPTIONS_DIALOG_SCENE) as OptionsDialog;
        if (_options_dialog != null)
        {
            _options_dialog.Name = "OptionsDialog";
            AddChild(_options_dialog);
        }
        else
        {
            Log.Error($"主菜单：选项面板场景加载失败（{OPTIONS_DIALOG_SCENE}）");
        }
        UserManager.Instance.CurrentUserChanged += _on_current_user_changed;
        _apply_player_state();
        _wire_buttons();
        _start_leaf_sway();
        var open_tween = _play_open_animation();
        _play_sfx(SFX_ROLL_IN);
        // 原版在选关界面打开后没有档案就弹「NEW USER」；headless / 探针没有观看者，
        // 直接建面板（顺带让门禁跑到这段 UI 代码），窗口里等入场动画结束再弹。
        if (UserManager.Instance.get_current_profile() == null && _user_dialog != null)
        {
            if (DisplayServer.GetName() == "headless")
            {
                _user_dialog.open_create();
            }
            else
            {
                open_tween.Finished += _user_dialog.open_create;
            }
        }
        Log.Info("主菜单：已进入（用户系统 + 全部二级界面入口已接入）");
        // 停在这里的几秒正好把「下一关会出场的僵尸」读进缓存：一份僵尸场景解析 2~5 s，
        // 等进关再读，开场「展示僵尸」就得干等几秒才看得到僵尸（见 `BattleScreen.warm_adventure_level_zombies`）。
        // headless（跑批 / 门禁）不预热：进程会被 `--quit-after` 掐断，那时线程还在解析 3.8 MB 的场景，
        // 退出时引擎会刷一串假的 `Parse Error`（真机退出同理，但没人看日志）。
        if (DisplayServer.GetName() != "headless")
        {
            BattleScreen.warm_adventure_level_zombies();
        }
    }

    public override void _Process(double delta)
    {
        _drift_clouds((float)delta);
        if (_achievements_slide_left > 0.0f)
        {
            _advance_achievements_slide((float)delta);
        }
        if (_starting_game)
        {
            _update_adventure_transition((float)delta);
        }
    }

    //region 整页滑动（成就墙进出）

    /// <summary>
    /// 把菜单的视觉内容收进一个整屏容器（原版 `GameSelector` 整个 widget 一起 `Move`）
    ///
    /// 只收菜单本身：黑底 `Backdrop`（窗口比 16:9 宽时的兜底）和之后挂的模态弹窗留在根上。
    /// 容器和根同尺寸同锚点，子节点的锚点算出来的矩形不变，只是整体能一起平移。
    /// </summary>
    private void _build_menu_slide()
    {
        _menu_slide = new Control { Name = "Slide", MouseFilter = MouseFilterEnum.Ignore };
        _menu_slide.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(_menu_slide);
        foreach (var child in GetChildren())
        {
            if (child == _menu_slide || child.Name == "Backdrop")
            {
                continue;
            }
            child.Reparent(_menu_slide, false);
        }
    }

    /// <summary>
    /// 按原版路径找节点：菜单内容收进 `Slide` 后，同一串路径在根下已经找不到，
    /// 先按根找、找不到再落到容器里（滑动前后都能用）。
    /// </summary>
    private T _find<T>(string path) where T : Node
    {
        var node = GetNodeOrNull<T>(path);
        if (node == null && _menu_slide != null)
        {
            node = _menu_slide.GetNodeOrNull<T>(path);
        }
        return node;
    }

    /// <summary>
    /// 推进一步两屏滑动：成就页 y 从 `_achievements_from` 到 `_achievements_to`，菜单同步 = 成就页 y - 600。
    /// 曲线跟成就页自己那套一致（`CURVE_EASE_IN_OUT` = 两层 smoothstep），位移整像素。
    /// </summary>
    private void _advance_achievements_slide(float delta)
    {
        _achievements_slide_left = Mathf.Max(_achievements_slide_left - delta, 0.0f);
        float t = 1.0f - _achievements_slide_left / ACHIEVEMENTS_SLIDE_SECONDS;
        float page_y = Mathf.Round(Mathf.Lerp(_achievements_from, _achievements_to,
            AchievementsScreen.TodEaseInOut(t)));
        if (_achievements_screen != null)
        {
            _achievements_screen.Position = new Vector2(0.0f, page_y);
        }
        if (_menu_slide != null)
        {
            _menu_slide.Position = new Vector2(0.0f, page_y - ACHIEVEMENTS_SLIDE_DISTANCE);
        }
        if (_achievements_slide_left > 0.0f)
        {
            return;
        }
        if (_achievements_leaving)
        {
            _close_achievements_screen();
        }
    }

    private void _start_achievements_slide(float from, float to, bool leaving)
    {
        _achievements_from = from;
        _achievements_to = to;
        _achievements_slide_left = ACHIEVEMENTS_SLIDE_SECONDS;
        _achievements_leaving = leaving;
    }

    /// <summary>成就页点了「返回」/ ESC：两屏反向滑回原位（原版 `SlideTo(0, 0)`）</summary>
    private void _on_achievements_exit_requested()
    {
        if (_achievements_screen == null || _achievements_leaving || _achievements_slide_left > 0.0f)
        {
            return;
        }
        _start_achievements_slide(_achievements_screen.Position.Y, ACHIEVEMENTS_SLIDE_DISTANCE, true);
    }

    /// <summary>退场滑完：卸掉成就墙、菜单回位、按钮解禁（原版 `DisableButtons(false)`）</summary>
    private void _close_achievements_screen()
    {
        if (_achievements_screen != null)
        {
            _achievements_screen.ExitRequested -= _on_achievements_exit_requested;
            _achievements_screen.QueueFree();
            _achievements_screen = null;
        }
        _achievements_leaving = false;
        if (_menu_slide != null)
        {
            _menu_slide.Position = Vector2.Zero;
        }
        _set_buttons_disabled(false);
        Log.Info("主菜单：成就墙已关闭");
    }

    //endregion

    //region 状态（当前用户）

    /// <summary>
    /// 按当前用户档摆主菜单状态（原版 `GameSelector::SyncProfile`）：
    /// 木牌名字 / 冒险木牌与关卡号 / 三个模式是否置灰 / 花园图鉴商店入口是否显示。
    /// 切换用户后 `UserManager.current_user_changed` 会再调一次。
    /// </summary>
    private void _apply_player_state()
    {
        var profile = UserManager.Instance.get_current_profile();

        _player_name_label.Text = (profile != null ? profile.name : PLACEHOLDER_PLAYER_NAME) + "!";
        _layout_player_name();
        _apply_adventure_state(profile);
        _apply_mode_lock_state();
        _apply_item_lock_state(profile);
        _apply_garden_water_hint(profile);
    }

    /// <summary>
    /// 木牌名字按原版基线定位（`GameSelector::Draw` 的 170.5 / 102.5）。
    /// 原版是按字符串实测宽度居中后直接画在基线上，Label 没有「基线对齐」，所以这里
    /// 用同一套度量把绘制矩形反推出来：左端 = 中心 - 宽度/2，上端 = 基线 - ascent，
    /// 竖直 TOP 对齐下 Label 的基线正好落在框顶 + ascent。
    /// </summary>
    private void _layout_player_name()
    {
        var font = _player_name_label.GetThemeFont("font");
        if (font == null)
        {
            return;
        }
        var font_size = _player_name_label.GetThemeFontSize("font_size");
        var text = _player_name_label.Text;
        var text_width = font.GetStringSize(text, HorizontalAlignment.Left, -1, font_size).X;
        var ascent = font.GetAscent(font_size);
        _player_name_label.Size = new Vector2(text_width, ascent + font.GetDescent(font_size));
        _player_name_label.Position = new Vector2(
            PLAYER_NAME_CENTER_X - text_width * 0.5f,
            PLAYER_NAME_BASELINE_Y - ascent);
    }

    /// <summary>
    /// 冒险木牌：没开打用 Start Adventure（不显示关卡号）；开打后换成 Adventure 木牌并填本周目关卡号。
    /// 关卡号的分页口径与原版一致：大关 = (level-1)/10+1，小关 = (level-1)%10+1；
    /// 小关是 10 时右边要画「10」两个数字（原版 aSub == 10 的分支）。
    /// </summary>
    private void _apply_adventure_state(PlayerProfile profile)
    {
        var started = profile != null && profile.is_adventure_started();
        _adventure_button.TextureNormal = AssetRegistry.get_texture(
            started ? ADVENTURE_TEXTURE_PATH : START_ADVENTURE_TEXTURE_PATH);
        var highlight = AssetRegistry.get_texture(
            started ? ADVENTURE_HIGHLIGHT_PATH : START_ADVENTURE_HIGHLIGHT_PATH);
        _adventure_button.TextureHover = highlight;
        _adventure_button.TexturePressed = highlight;

        _level_text.Visible = started;
        if (!started)
        {
            return;
        }
        var stage = profile.get_adventure_stage();
        var sub_level = profile.get_adventure_sub_level();

        // 原版的 1px 微调：大关 1 往下 1px、大关 4 往左 1px；小关 3 往左 1px（只动小关数字）
        var area_offset = Vector2.Zero;
        if (stage == 1)
        {
            area_offset.Y += 1.0f;
        }
        else if (stage == 4)
        {
            area_offset.X -= 1.0f;
        }
        var sub_offset = Vector2.Zero;
        if (sub_level == 3)
        {
            sub_offset.X -= 1.0f;
        }

        _level_first.Position = LEVEL_FIRST_HOME + area_offset;
        _level_first.Frame = Mathf.Clamp(stage, 0, 9);
        _level_second.Position = LEVEL_SECOND_HOME + sub_offset;
        _level_second_low.Position = LEVEL_SECOND_LOW_HOME + sub_offset;
        if (sub_level >= 10)
        {
            _level_second.Frame = 1;
            _level_second_low.Visible = true;
            _level_second_low.Frame = 0;
        }
        else
        {
            _level_second.Frame = sub_level;
            _level_second_low.Visible = false;
        }
    }

    /// <summary>三个模式按钮：解锁 = 原版存档里的 `mHasUnlocked*` 标记，或已通关过冒险模式</summary>
    private void _apply_mode_lock_state()
    {
        foreach (var path in MODE_UNLOCK_TIP.Keys)
        {
            var button = _find<TextureButton>(path);
            if (button == null)
            {
                continue;
            }
            button.Modulate = _is_mode_unlocked(path) ? Colors.White : LOCKED_TINT;
        }
    }

    /// <summary>花园 / 图鉴 / 商店：没拿到就整块隐藏（原版 CanShowZenGarden / CanShowAlmanac / CanShowStore）</summary>
    private void _apply_item_lock_state(PlayerProfile profile)
    {
        var garden = profile != null && profile.is_garden_unlocked();
        var almanac = profile != null && profile.is_almanac_unlocked();
        var shop = profile != null && profile.is_shop_unlocked();
        _set_item_visible(ITEM_BUTTON_PATHS[0], garden);
        _set_item_visible(ITEM_BUTTON_PATHS[1], almanac);
        _set_item_visible(ITEM_BUTTON_PATHS[2], shop);
    }

    private void _set_item_visible(string path, bool visible_state)
    {
        var item = _find<Control>(path);
        if (item != null)
        {
            item.Visible = visible_state;
        }
    }

    /// <summary>
    /// 花园入口上的水滴气泡（原版 `GameSelector::Draw`：`ZenGarden::PlantsNeedWater()` 为真时
    /// 在花园按钮上画 `IMAGE_PLANTSPEECHBUBBLE` + `IMAGE_WATERDROP`）。
    /// 贴图直接挂在按钮下面，解锁状态变了只切可见。
    ///
    /// 坐标照 `Lawn/Widget/GameSelector.cpp:1076-1080`：气泡 `(+106, +36)`、水滴 `(+123, +45)`，
    /// 都是**图像左上角**（`Graphics::DrawImage` 的语义）。Sprite2D 默认以中心为原点，所以两枚都
    /// 关掉居中、位置直接写原版数值；按钮的 offset 尺寸 = `SelectorScreen_ZenGarden.png` 191×163，
    /// 原版按钮 widget 原点就在这张图的左上角（`Resize(0,0,130,130)` + `mClip=false` 也是从图左上画起）。
    /// </summary>
    private void _apply_garden_water_hint(PlayerProfile profile)
    {
        var button = _find<Control>(ITEM_BUTTON_PATHS[0]);
        if (button == null)
        {
            return;
        }
        if (_garden_water_hint == null)
        {
            _garden_water_hint = new Node2D { Name = "GardenWaterHint" };
            var bubble = new Sprite2D
            {
                Texture = AssetRegistry.get_texture("res://pak/images/plantspeechbubble.png"),
                Centered = false,
                Position = GARDEN_HINT_BUBBLE_HOME,
            };
            var drop = new Sprite2D
            {
                Texture = AssetRegistry.get_texture("res://pak/images/waterdrop.png"),
                Centered = false,
                Position = GARDEN_HINT_DROP_HOME,
            };
            _garden_water_hint.AddChild(bubble);
            _garden_water_hint.AddChild(drop);
            button.AddChild(_garden_water_hint);
        }
        var show = profile != null && profile.is_garden_unlocked() && _garden_needs_water();
        _garden_water_hint.Visible = show;
    }

    private static bool _garden_needs_water()
    {
        var dir = UserManager.Instance.get_current_user_dir();
        if (string.IsNullOrEmpty(dir))
        {
            return false;
        }
        var save = GardenSave.load_from_dir(dir);
        return save != null && save.plants_need_water();
    }

    /// <summary>
    /// 模式是否已解锁：原版看冒险模式进度标记（3-2 / 4-6 / 5-10 的礼物），
    /// 或已经通关过冒险模式（`GameSelector::SyncProfile` 的 HasFinishedAdventure 分支）。
    /// </summary>
    private bool _is_mode_unlocked(string button_path)
    {
        var profile = UserManager.Instance.get_current_profile();
        if (profile == null)
        {
            return false;
        }
        switch (button_path)
        {
            case "BG_Right/Menu/Button2":
                return profile.is_minigames_unlocked();
            case "BG_Right/Menu/Button3":
                return profile.is_puzzle_mode_unlocked();
            case "BG_Right/Menu/Button4":
                return profile.is_survival_mode_unlocked();
        }
        return false;
    }

    //endregion

    //region 入场动画

    /// <summary>
    /// 开场：三块背景从屏幕下沿滑上来，木牌随后从上方砸下来并弹一下（原版 anim_open）
    /// 返回这条 Tween：首次启动要等它播完再弹「建立新用户」。
    /// </summary>
    private Tween _play_open_animation()
    {
        // 左树 / 右墓碑板的 x 由锚点负责贴边，这里只动 y（"position:y" 不会碰 x 的锚点值）
        _bg_right.Position = new Vector2(_bg_right.Position.X, _screen_height());
        _bg_left.Position = new Vector2(_bg_left.Position.X, BG_LEFT_HOME_Y + 80.0f);
        _bg_center.Position = BG_CENTER_HOME + new Vector2(0.0f, 60.0f);
        // 木牌先藏在屏幕上沿外，等三块背景到位再落下来
        _wood_sign.Position = new Vector2(WOOD_SIGN_HOME.X, WOOD_SIGN_HOME.Y - 173.0f);

        var tween = CreateTween().SetParallel(true);
        tween.TweenProperty(_bg_right, "position:y", BG_RIGHT_HOME_Y, SLIDE_TIME);
        tween.TweenProperty(_bg_left, "position:y", BG_LEFT_HOME_Y, SLIDE_TIME);
        tween.TweenProperty(_bg_center, "position", BG_CENTER_HOME, SLIDE_TIME);
        tween.TweenProperty(_wood_sign, "position", WOOD_SIGN_HOME, SIGN_DROP_TIME).SetDelay(SLIDE_TIME);
        tween.TweenProperty(_wood_sign_board, "position", new Vector2(0.0f, -7.0f), SIGN_BOUNCE_TIME)
            .SetDelay(SLIDE_TIME + SIGN_DROP_TIME);
        tween.TweenProperty(_change_user_button, "position", CHANGE_USER_HOME + new Vector2(0.0f, -7.0f),
            SIGN_BOUNCE_TIME).SetDelay(SLIDE_TIME + SIGN_DROP_TIME);
        tween.TweenProperty(_wood_sign_board, "position", Vector2.Zero, SIGN_BOUNCE_TIME)
            .SetDelay(SLIDE_TIME + SIGN_DROP_TIME + SIGN_BOUNCE_TIME);
        tween.TweenProperty(_change_user_button, "position", CHANGE_USER_HOME, SIGN_BOUNCE_TIME)
            .SetDelay(SLIDE_TIME + SIGN_DROP_TIME + SIGN_BOUNCE_TIME);
        return tween;
    }

    /// <summary>画布高（原版 `mApp->mHeight` = 600）：Stage 固定 1066x600，取不到就回落到常量</summary>
    private float _screen_height()
    {
        if (_stage.Size.Y > 0.0f)
        {
            return _stage.Size.Y;
        }
        return STAGE_H;
    }

    /// <summary>云：各自按固定速度往左漂，漂出左边界就从右边界外回卷</summary>
    private void _collect_clouds()
    {
        foreach (var child in _cloud_layer.GetChildren())
        {
            if (child is TextureRect cloud)
            {
                _clouds.Add(cloud);
            }
        }
    }

    private void _drift_clouds(float delta)
    {
        var stage_w = _stage.Size.X > 0.0f ? _stage.Size.X : STAGE_W;
        for (var i = 0; i < _clouds.Count; i++)
        {
            var cloud = _clouds[i];
            cloud.Position -= new Vector2(CLOUD_SPEEDS[i % CLOUD_SPEEDS.Length] * delta, 0.0f);
            if (cloud.Position.X + cloud.Size.X < 0.0f)
            {
                cloud.Position = new Vector2(stage_w, cloud.Position.Y);
            }
        }
    }

    /// <summary>叶子：每片绕自己的 pivot 小幅摆动（原版是 anim_grass 的 reanim，这里用正弦近似）</summary>
    private void _start_leaf_sway()
    {
        foreach (var child in _leaf_group.GetChildren())
        {
            if (child is TextureRect leaf && leaf.PivotOffset != Vector2.Zero)
            {
                _sway_leaf(leaf);
            }
        }
    }

    private void _sway_leaf(TextureRect leaf)
    {
        var base_rotation = leaf.Rotation;
        var amplitude = (float)GD.RandRange(0.02, 0.05);
        var duration = (float)GD.RandRange(1.6, 3.2);
        var tween = leaf.CreateTween().SetLoops();
        tween.TweenProperty(leaf, "rotation", base_rotation + amplitude, duration)
            .SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
        tween.TweenProperty(leaf, "rotation", base_rotation - amplitude, duration)
            .SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
    }

    //endregion

    //region 按钮接线

    private void _wire_buttons()
    {
        _wire_menu_button("BG_Right/Menu/Button1", _on_adventure_pressed);
        foreach (var path in MODE_UNLOCK_TIP.Keys)
        {
            _wire_menu_button(path, () => _on_mode_pressed(path));
        }
        _wire_menu_button("BG_Right/Option/TextureButton", _on_options_pressed);
        _wire_menu_button("BG_Right/Option/TextureButton2", _on_help_pressed);
        _wire_menu_button("BG_Right/Option/TextureButton3", _on_quit_pressed);
        _wire_menu_button("WoodSign/ChangeUserButton", _on_change_user_pressed);
        _wire_menu_button("BG_Left/AchievementsButton", _on_achievements_pressed);
        foreach (var path in ITEM_BUTTON_PATHS)
        {
            _wire_menu_button(path, () => _on_item_pressed(path));
        }

        foreach (var flower in _flower_group.GetChildren())
        {
            if (flower is TextureButton button)
            {
                button.Pressed += () => _play_sfx(SFX_LIMBS_POP);
            }
        }

        _message_ok.Pressed += _on_message_ok_pressed;
        _message_yes.Pressed += _on_message_yes_pressed;
        _message_no.Pressed += _on_message_no_pressed;
        _message_box.Visible = false;
    }

    /// <summary>接一个菜单按钮：按下音效 + 悬停音效（未解锁的模式按钮悬停不响，原版 ButtonMouseEnter 同口径）</summary>
    private void _wire_menu_button(string path, Action action)
    {
        var button = _find<TextureButton>(path);
        if (button == null)
        {
            Log.Warn($"主菜单：找不到按钮 {path}");
            return;
        }
        button.Pressed += action;
        // 未解锁的模式按钮悬停不响（原版 ButtonMouseEnter 提前 return）。
        // 模式按钮的状态会随切换用户变化，所以这里绑一个每次现判的回调，不把结果焊死在接线时。
        if (MODE_UNLOCK_TIP.ContainsKey(path))
        {
            button.MouseEntered += () => _on_mode_hover(path);
        }
        else
        {
            button.MouseEntered += () => _play_sfx(SFX_BLEEP);
        }
    }

    private void _on_mode_hover(string button_path)
    {
        if (_is_mode_unlocked(button_path))
        {
            _play_sfx(SFX_BLEEP);
        }
    }

    private void _play_sfx(string path)
    {
        SoundManager.Instance.play_sfx_with_pool(AssetRegistry.get_audio(path));
    }

    //endregion

    //region 入口

    /// <summary>
    /// 冒险模式（原版 `ClickedAdventure`）：停乐 → 僵尸手破土 → 木牌闪烁 → 进关。
    /// 过场播完（原版该进关的那一刻）直接 `BattleLauncher.enter()` 切战斗场景；
    /// 只有取不到进关参数（没用户 / 关卡脚本坏了）才留在菜单给提示。
    /// </summary>
    private void _on_adventure_pressed()
    {
        if (_starting_game)
        {
            return;
        }
        _play_sfx(SFX_GRAVEBUTTON);
        _start_adventure();
    }

    /// <summary>三个模式：进对应的选关页（原版 `GameSelector_MiniGame/Puzzle/Survival`）</summary>
    private void _on_mode_pressed(string button_path)
    {
        _play_sfx(SFX_GRAVEBUTTON);
        if (!_is_mode_unlocked(button_path))
        {
            _show_tip(MODE_UNLOCK_TIP.GetValueOrDefault(button_path, ""));
            return;
        }
        var page = MODE_PAGES.GetValueOrDefault(button_path, ChallengeDefs.PAGE_CHALLENGE);
        // 三页共用 challenge_screen.tscn，页号走静态字段带过去（原版同）
        ChallengeScreen.requested_page = page;
        Log.Info($"主菜单：打开选关页（requested_page={page}）");
        GlobalUtils.Instance.change_scene(CHALLENGE_SCREEN_SCENE);
    }

    /// <summary>选项（原版 `GameSelector_Options` → `DoNewOptions`，是场景内弹窗不是切场景）</summary>
    private void _on_options_pressed()
    {
        _play_sfx(SFX_TAP);
        if (_options_dialog != null)
        {
            _options_dialog.open();
        }
    }

    /// <summary>帮助（原版 `GameSelector_Help` → 僵尸笔记页）</summary>
    private void _on_help_pressed()
    {
        _play_sfx(SFX_TAP);
        GlobalUtils.Instance.change_scene(HELP_SCREEN_SCENE);
    }

    private void _on_quit_pressed()
    {
        _play_sfx(SFX_TAP);
        _show_confirm("你确定要退出游戏吗？", _quit_game);
    }

    /// <summary>木牌上的「换用户」：打开用户面板（列表由面板自己按当前用户重建）</summary>
    private void _on_change_user_pressed()
    {
        _play_sfx(SFX_TAP);
        if (_user_dialog != null)
        {
            _user_dialog.open_list();
        }
    }

    /// <summary>
    /// 左侧底座（原版 `_HAS_ACHIEVEMENTS` 的 `mAchievementsButton`）→ 成就墙
    ///
    /// 原版 `GameSelector::ShowAchievementsScreen()`：`SlideTo(0, -600)` + `DisableButtons(true)`，
    /// 不切场景 —— 成就墙是 `GameSelector` 的子 widget，贴着菜单下沿一起顶上来。
    /// 这里照做：成就墙挂成子节点（`hosted`），两层一起滑；返回时反向滑完再卸掉。
    /// </summary>
    private void _on_achievements_pressed()
    {
        if (_achievements_screen != null || _achievements_slide_left > 0.0f)
        {
            return;
        }
        _play_sfx(SFX_TAP);
        var page = AssetRegistry.instantiate(ACHIEVEMENTS_SCENE) as AchievementsScreen;
        if (page == null)
        {
            Log.Error($"主菜单：成就墙场景加载失败（{ACHIEVEMENTS_SCENE}）");
            return;
        }
        page.Name = "AchievementsScreen";
        page.hosted = true;   // 必须在 AddChild 之前：_Ready 里据此不自己滑
        page.ExitRequested += _on_achievements_exit_requested;
        // 先禁菜单按钮再挂页：`_set_buttons_disabled` 会把树里所有 TextureButton 都禁掉，
        // 页里的「返回」「更多 / 顶部」不能被它顺手关掉（原版 `DisableButtons` 只盖 GameSelector）
        _set_buttons_disabled(true);
        _achievements_screen = page;
        AddChild(page);
        page.Position = new Vector2(0.0f, ACHIEVEMENTS_SLIDE_DISTANCE);
        _start_achievements_slide(ACHIEVEMENTS_SLIDE_DISTANCE, 0.0f, false);
        Log.Info("主菜单：打开成就墙");
    }

    /// <summary>当前用户切换 / 改名 / 删除后重算整屏状态（原版 `GameSelector::SyncProfile`）</summary>
    private void _on_current_user_changed(string _user_name)
    {
        _apply_player_state();
    }

    /// <summary>花园 / 图鉴 / 商店（原版 `GameSelector_Store / Almanac / ZenGarden`）</summary>
    private void _on_item_pressed(string button_path)
    {
        _play_sfx(SFX_TAP);
        var scene_path = ITEM_SCENES.GetValueOrDefault(button_path, "");
        if (string.IsNullOrEmpty(scene_path))
        {
            Log.Warn($"主菜单：道具入口 {button_path} 没有配场景");
            return;
        }
        GlobalUtils.Instance.change_scene(scene_path);
    }

    //endregion

    //region 僵尸手过场

    /// <summary>原版 `ClickedAdventure`：`AddReanimation(-70, 10, REANIM_ZOMBIE_HAND)` + `PlayFoley(FOLEY_DIRT_RISE)`</summary>
    private void _start_adventure()
    {
        _starting_game = true;
        _adventure_elapsed = 0.0f;
        _adventure_laugh_played = false;
        _adventure_blink = 0.0f;
        _set_buttons_disabled(true);
        _message_box.Visible = false;
        _play_sfx(SFX_LOSEMUSIC);
        _play_sfx(SFX_DIRT_RISE);

        _adventure_hand = AssetRegistry.instantiate(ZOMBIE_HAND_SCENE) as Node2D;
        if (_adventure_hand == null)
        {
            Log.Error($"主菜单：僵尸手场景加载失败（{ZOMBIE_HAND_SCENE}）");
            _finish_adventure();
            return;
        }
        _adventure_hand.Position = ZOMBIE_HAND_OFFSET;
        _bg_right.AddChild(_adventure_hand);
        var player = _adventure_hand.GetNodeOrNull<AnimationPlayer>("AnimLib");
        if (player != null)
        {
            player.Play(ZOMBIE_HAND_ANIM);
        }
        else
        {
            Log.Warn("主菜单：僵尸手场景里没有 AnimLib");
        }
    }

    /// <summary>过场推进：奸笑 → 木牌闪烁 → 到点收尾（原版 `Update` 里 `mStartCounter` 的那段）</summary>
    private void _update_adventure_transition(float delta)
    {
        _adventure_elapsed += delta;
        if (!_adventure_laugh_played && _adventure_elapsed >= ADVENTURE_LAUGH_TIME)
        {
            _adventure_laugh_played = true;
            _play_sfx(SFX_EVILLAUGH);
        }
        _adventure_blink += delta;
        if (_adventure_blink >= ADVENTURE_BLINK_INTERVAL)
        {
            _adventure_blink = 0.0f;
            var dark = _adventure_button.Modulate == LOCKED_TINT;
            _adventure_button.Modulate = dark ? Colors.White : LOCKED_TINT;
        }
        if (_adventure_elapsed >= ADVENTURE_HOLD_TIME)
        {
            _finish_adventure();
        }
    }

    /// <summary>
    /// 过场播完（原版这一刻 `PreNewGame`）：取进关参数 → 交给 `BattleLauncher` 切战斗场景。
    /// 取参数失败（没有用户 / 关卡脚本坏了）就留在主菜单提示，不硬切。
    /// </summary>
    private void _finish_adventure()
    {
        _starting_game = false;
        if (GodotObject.IsInstanceValid(_adventure_hand))
        {
            _adventure_hand.QueueFree();
            _adventure_hand = null;
        }
        _adventure_button.Modulate = Colors.White;
        _set_buttons_disabled(false);
        _enter_adventure_level();
    }

    /// <summary>
    /// 进关：冒险进度 → 进关参数 → 战斗场景
    ///
    /// 取参数失败（没有用户 / 关卡脚本坏了）就留在主菜单提示，不硬切（原版同）。
    /// </summary>
    private void _enter_adventure_level()
    {
        var entry = AdventureProgress.build_entry();
        if (entry.Count == 0)
        {
            _show_tip("没有可用的冒险存档\n（先建立一位用户）");
            return;
        }
        var scene_name = entry["scene_id"].AsString();
        var scene = BattleScenes.find(ModLoader.Instance.registries, entry["scene_id"]);
        if (scene != null)
        {
            scene_name = scene.display_name;
        }
        Log.Info(string.Format("主菜单：进入第 {0} 关 / 周目 {1} / {2} / {3} 波 / 首波 {4:0} 秒",
            entry["level"].AsInt32(), entry["round"].AsInt32(), scene_name,
            entry["wave_count"].AsInt32(), entry["first_wave_delay"].AsDouble()));
        if (!BattleLauncher.enter(entry))
        {
            _show_tip("进关失败\n（关卡参数不可用，详见日志）");
        }
    }

    /// <summary>过场期间整屏按钮不可点（原版 `DisableButtons(true)`）</summary>
    private void _set_buttons_disabled(bool disabled)
    {
        foreach (var node in FindChildren("*", "TextureButton", true, false))
        {
            if (node is TextureButton button)
            {
                button.Disabled = disabled;
            }
        }
    }

    //endregion

    private void _quit_game()
    {
        Log.Info("主菜单：玩家确认退出游戏");
        GetTree().Quit();
    }

    //region 提示弹窗

    /// <summary>单按钮提示</summary>
    private void _show_tip(string text)
    {
        _confirm_action = null;
        _message_label.Text = text;
        _message_ok.Visible = true;
        _message_yes.Visible = false;
        _message_no.Visible = false;
        _message_box.Visible = true;
    }

    /// <summary>双按钮确认（「是」执行 <paramref name="on_yes"/>）</summary>
    private void _show_confirm(string text, Action on_yes)
    {
        _confirm_action = on_yes;
        _message_label.Text = text;
        _message_ok.Visible = false;
        _message_yes.Visible = true;
        _message_no.Visible = true;
        _message_box.Visible = true;
    }

    private void _on_message_ok_pressed()
    {
        _play_sfx(SFX_TAP);
        _message_box.Visible = false;
    }

    private void _on_message_yes_pressed()
    {
        _play_sfx(SFX_TAP);
        _message_box.Visible = false;
        var action = _confirm_action;
        _confirm_action = null;
        action?.Invoke();
    }

    private void _on_message_no_pressed()
    {
        _play_sfx(SFX_TAP);
        _confirm_action = null;
        _message_box.Visible = false;
    }

    //endregion
}
