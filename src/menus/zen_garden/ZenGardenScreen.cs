using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 禅境花园（原版 `Board` 的 `GAMEMODE_ZEN_GARDEN`，界面逻辑集中在 `Lawn/ZenGarden.cpp`）。
///
/// 现在能玩的一圈：
///   · 四个花园页：阳光房 32 盆 / 蘑菇园 8 盆 / 水族馆 8 盆 / 智慧树；
///   · 盆栽：幼苗 → 小 → 中 → 成熟（浇水 3~5 次 + 肥料），需求气泡 / 夜行植物 /
///     每日需求（杀虫剂 / 留声机）；
///   · 工具：水壶（金水壶范围浇水）、肥料、杀虫剂、留声机、巧克力、手套（搬盆）、
///     卖钱牌、独轮车（跨页搬盆）、树肥料；
///   · 钱：浇水 / 成长 / 满足需求 / 成熟产币，点一下飞进右上角钱袋；
///   · 蜗牛臭臭：在阳光房捡钱、点醒、吃巧克力加速；
///   · 商店两页（工具 / 背景与树），存档在 `user://users/&lt;id&gt;/garden.json`。
///
/// 场景只有 `zen_garden_screen.tscn` 里的根级 `BG`（1066×600 宽屏图，4:3 居中裁回原版）
/// 和 `Stage`（800×600 居中棋盘，所有坐标 / 点击仍按 800 算）；
/// 其余节点（世界层 / 工具栏 / 钱袋 / 翻页 / 弹窗 / 提示）全部由本文件代码创建——
/// `src/garden/` 下**没有任何 .tscn**，盆栽 / 蜗牛 / 智慧树 / 钱都是纯代码节点，
/// 这条口径与源版一致，别为了省事新增场景文件（收口的场景对账会对不上）。
///
/// 与原版的差异（也写进 `docs/模块/禅境花园.md`）：
///   · 智慧树用 `treeofWisdom.reanim` 烘出来的 51 档生长动画（树顶云 / 7~15 秒唠叨 / 点树说话同原版）；
///   · 戴夫教程按 `ZenGarden::SetupForZenTutorial()` 复刻：2100~2104 五句、点花园任意处推进、
///     2102 送两盆（feedings=3）、点掉 2104 才出箭头并同帧离场；教程状态存 `garden.json`
///     （原版挂在 Board 上，本作花园 / 商店是两场景，去商店那一圈必须带过去）；
///   · 翻页 / 离开花园时地上没点的钱直接丢掉（原版 `LeaveGarden()` 的 `Die()`），只有飞行中的入账；
///   · 盆栽来源：教程 2102 送 2 盆金盏花、商店金盏花、战斗掉落的礼盒。
///
/// 移植自 `src/menus/zen_garden/zen_garden_screen.gd`（`extends Control`）。
/// 商店路径只认常量 `STORE_SCENE`（同批 E1 落地的 `StoreScreen`），不依赖它的类。
/// </summary>
public partial class ZenGardenScreen : Control
{
    //region 常量

    public const string START_MENU_SCENE = "res://src/menus/start_menu/start_menu.tscn";
    /// <summary>商店场景（同批 E1 的 `StoreScreen`；这里只用路径，不引类）</summary>
    public const string STORE_SCENE = "res://src/menus/store_screen/store_screen.tscn";
    public const string SELF_SCENE = "res://src/menus/zen_garden/zen_garden_screen.tscn";
    public const string UI_FONT = "res://assets/fonts/方正少儿_GBK.ttf";
    public const string DIALOG_BG = "res://assets/image/ui/ui_common/dialog_BG.png";
    public const string BUTTON_BG = "res://assets/image/ui/ui_common/button_BG.png";

    /// <summary>
    /// 戴夫整只（`REANIM_CRAZY_DAVE`，R2Ga 烘焙：每个动作一个 `Anim_CrazyDave_*` 播放器，
    /// 动画名与动作同名；原版教程里戴夫站在花园左下角）
    /// </summary>
    public const string DAVE_SCENE = "res://assets/reanim/dave/CrazyDave.scn";
    /// <summary>战斗教程那套「提示条 + 箭头」；花园只借它的箭头（`SeedPacketPick.xml` 那颗粒子）</summary>
    public const string TUTORIAL_ADVICE_SCENE = "res://src/battle/tutorial/tutorial_advice.tscn";
    public const string DAVE_BUBBLE = "res://pak/images/Store_SpeechBubble2.png";
    public const string DAVE_ENTER = "CrazyDave_enter";
    public const string DAVE_LEAVE = "CrazyDave_leave";
    public const string DAVE_IDLE = "CrazyDave_idle";
    public const string DAVE_SMALLTALK = "CrazyDave_smalltalk";
    public const string DAVE_MEDIUMTALK = "CrazyDave_mediumtalk";
    public const string DAVE_BLAHBLAH = "CrazyDave_blahblah";

    /// <summary>reanim 烘帧 fps；原版 `mAnimRate` 是帧/秒，Godot 倍速 = 原版速率 / 24</summary>
    public const float REANIM_FPS = 24.0f;
    /// <summary>原版 `CrazyDaveEnter()` / `CrazyDaveLeave()` 都是 24 fps，即倍速 1</summary>
    public const float RATE_DAVE_ENTER = 24.0f;
    /// <summary>原版说话 / 待机都是 12 fps，即倍速 0.5</summary>
    public const float RATE_DAVE_TALK = 12.0f;
    /// <summary>原版眨眼 `RATE_BLINK = 15`</summary>
    public const float RATE_DAVE_BLINK = 15.0f;
    public const float DAVE_BLINK_MIN = 4.0f;
    public const float DAVE_BLINK_MAX = 8.0f;
    /// <summary>原版 `PlayReanim(..., theBlendTime = 50)` ≈ 0.5 秒；出场 / 离场 / 说完转待机是 20 tick ≈ 0.2 秒</summary>
    public const float DAVE_TALK_BLEND = 0.5f;
    public const float DAVE_IDLE_BLEND = 0.2f;
    /// <summary>原版字数档：&lt; 23 smalltalk / &lt; 52 mediumtalk / 其余 blahblah</summary>
    public const int DAVE_MEDIUM_CHARS = 23;
    public const int DAVE_LONG_CHARS = 52;
    /// <summary>戴夫台词专用的 foley 声道（原版 `CrazyDaveStopSound()` 每次换句先停掉上一句）</summary>
    public const string DAVE_VOICE_CHANNEL = "crazy_dave_voice";

    /// <summary>
    /// 戴夫气泡：原版 `LawnApp::DrawCrazyDave()` 固定画在 `(285, 20)`，先画气泡再画戴夫；
    /// 文字框 `(aPosX + 25, aPosY + 6, 233, 144)`，「点击继续」居中在 `(aPosX + 139, aPosY + 140)`。
    /// </summary>
    public static readonly Vector2 DAVE_BUBBLE_POS = new(285.0f, 20.0f);
    public const string DAVE_CLICK_TEXT = "点击继续";
    public const float DAVE_CLICK_CENTER_X = 139.0f;
    public const float DAVE_CLICK_TOP = 140.0f;

    /// <summary>
    /// 教程状态：原版 `Board::mTutorialState` 的花园六态（`TUTORIAL_ZEN_GARDEN_*`）。
    /// 0 = `TUTORIAL_OFF`；其余与 `GardenSave.tutorial_state` 落盘值一一对应。
    /// </summary>
    public const int TUT_OFF = 0;
    public const int TUT_PICKUP_WATER = 1;
    public const int TUT_WATER_PLANT = 2;
    public const int TUT_KEEP_WATERING = 3;
    public const int TUT_VISIT_STORE = 4;
    public const int TUT_FERTILIZE = 5;
    public const int TUT_COMPLETED = 6;

    /// <summary>
    /// 首访戴夫教程的触发关：进度停在 5-5（刚通关 5-4、还没进 5-5）—— 按关卡 id 判，不写关号
    /// </summary>
    private static readonly StringName DAVE_TUTORIAL_LEVEL_ID = "pvz:adventure_05_05";

    public const string SFX_TAP = "res://pak/sounds/tap.ogg";
    public const string SFX_BLEEP = "res://pak/sounds/bleep.ogg";
    public const string SFX_GRAVE = "res://pak/sounds/gravebutton.ogg";
    public const string SFX_COIN = "res://pak/sounds/coin.ogg";
    public const string SFX_POINTS = "res://pak/sounds/points.ogg";
    public const string SFX_WATER = "res://pak/sounds/watering.ogg";
    public const string SFX_FERTILIZER = "res://pak/sounds/fertilizer.ogg";
    public const string SFX_BUG = "res://pak/sounds/bugspray.ogg";
    public const string SFX_PHONOGRAPH = "res://pak/sounds/phonograph.ogg";
    public const string SFX_GROW = "res://pak/sounds/plantgrow.ogg";
    public const string SFX_PLANT = "res://pak/sounds/plant.ogg";
    public const string SFX_CHIME = "res://pak/sounds/chime.ogg";
    public const string SFX_SHOVEL = "res://pak/sounds/shovel.ogg";
    /// <summary>
    /// 每浇到一盆的音效：原版 `ZenGarden::PlantWatered()` 里是 `FOLEY_SPAWN_SUN`，
    /// 查 `TodFoley.cpp` 的映射表挂的是 `SOUND_THROW`（和向日葵产阳光同一个采样）
    /// </summary>
    public const string SFX_SPAWN_SUN = "res://pak/sounds/throw.ogg";

    /// <summary>
    /// 浇水壶整只（`REANIM_ZENGARDEN_WATERINGCAN`，R2Ga 烘焙：`water` = 普通壶 0.80 秒，
    /// `water_area` = 金水壶范围浇水 0.85 秒——原版这两段是同一个 reanim 的前后两截帧）
    /// </summary>
    public const string WATER_CAN_SCENE = "res://assets/reanim/garden/watering_can/WateringCan.scn";
    public const string WATER_CAN_ANIM = "water";
    public const string WATER_CAN_ANIM_AREA = "water_area";
    /// <summary>
    /// 播放倍速：原版 `PlayReanim(..., theRate)` 的 `mAnimRate` 换成本项目 `play()` 的 speed，
    /// 口径见 `docs/模块/禅境花园.md`（`speed = mAnimRate × (N − 1) / (12 × N)`，N = 37 帧）：
    /// 普通壶走默认速率 12，金水壶原版给的是 8（倒水慢一点，正好铺满一片）。
    /// </summary>
    public const float WATER_CAN_SPEED = 0.97f;
    public const float WATER_CAN_SPEED_AREA = 0.65f;
    /// <summary>
    /// 普通壶的水画在植物右侧：原版 `AddReanimation(aPlantToFeed->mX + 32, aPlantToFeed->mY, ...)`，
    /// 与本作格宽无关（同一套「格子左上角」口径，直接照抄 32）
    /// </summary>
    public const float WATER_CAN_PLANT_OFFSET_X = 32.0f;
    /// <summary>普通壶画在植物层上两档；金水壶原版是 `RENDER_LAYER_ABOVE_UI`（压在工具栏之上）</summary>
    public const int WATER_CAN_Z = 12;
    public const int WATER_CAN_GOLD_Z = 210;
    /// <summary>金水壶一次最多浇几盆（`CRAZY_DAVE_2019`「一次最多浇灌四盆植物」）</summary>
    public const int GOLD_WATER_MAX_PLANTS = 4;

    //region 原版布局常数（坐标一律 800x600 棋盘口径，逐条对着 stabledecompile-master）

    /// <summary>工具栏一格 = `IMAGE_SHOVELBANK` 的 70x72（`GetShovelButtonRect()` 的宽高）</summary>
    public static readonly Vector2 TOOL_TILE = new(70.0f, 72.0f);

    /// <summary>只要有一个工具不可用，整排起点右移到 30（`GetZenButtonRect` 的 `theRect.mX = 30`）</summary>
    public const float TOOL_TRAY_INSET = 30.0f;

    /// <summary>
    /// 钱袋：`DrawUICoinBank()` 里 `aPosX = 450`、`aPosY = 599 - IMAGE_COINBANK->GetHeight()(31)`；
    /// 只在收到钱后出现 1000 tick（`ShowCoinBank()` 默认值 @100Hz = 10 秒），最后 15 tick 淡出
    /// </summary>
    public static readonly Vector2 COIN_BANK_POS = new(450.0f, 568.0f);
    public const float COIN_BANK_SECONDS = 10.0f;
    public const float COIN_BANK_FADE_SECONDS = 0.15f;

    /// <summary>钱袋里的金额：右对齐到 `aPosX + 116`，文字顶在 `aPosY + 24`（`DrawString` 的 y 是基线）</summary>
    public const float COIN_BANK_TEXT_RIGHT = 566.0f;
    public const float COIN_BANK_TEXT_TOP = 576.0f;

    /// <summary>点钱后飞向钱袋（`Coin::UpdateCollected()` 的 zen 分支：`aDestX = 442`、`aDestY = 558`）</summary>
    public static readonly Vector2 MONEY_TARGET = new(442.0f, 558.0f);

    /// <summary>底部提示条（`MESSAGE_STYLE_ZEN_GARDEN_LONG`：`aPosY = 514`、`aRectHeight = 55`、文字 -4）</summary>
    public static readonly Rect2 ADVICE_BAR = new(0.0f, 514.0f, 800.0f, 55.0f);
    public const float ADVICE_TEXT_LIFT = -4.0f;

    /// <summary>
    /// `MESSAGE_STYLE_HINT_TALL_LONG` / `_FAST`（`MessageWidget` 的 y = 476、高 100）：
    /// 原版「去商店」「继续冒险」「肥料不够」这三句用的不是花园底条，而是这条更高的提示。
    /// </summary>
    public static readonly Rect2 ADVICE_BAR_TALL = new(0.0f, 476.0f, 800.0f, 100.0f);

    /// <summary>
    /// 提示条停留时间（原版 tick / 100 = 秒）：`ZEN_GARDEN_LONG` 与 `HINT_TALL_LONG` 都是 1500 tick，
    /// `HINT_TALL_FAST` 是 500 tick。
    /// </summary>
    public const float ADVICE_SECONDS_LONG = 15.0f;
    public const float ADVICE_SECONDS_FAST = 5.0f;

    /// <summary>主菜单石按钮（`Board` 构造：`mMenuButton->Resize(628, -10, 163, 46)`，上半截在画布外）</summary>
    public static readonly Vector2 MENU_POS = new(628.0f, -10.0f);

    /// <summary>商店木牌（`mStoreButton->Resize(678, 33, 109, 40)`，图 109x57 按原尺寸画）</summary>
    public static readonly Vector2 STORE_POS = new(678.0f, 33.0f);

    /// <summary>翻页箭头（`DrawZenButtons`：`aButtonRect.mX = 564`，图再 +2）</summary>
    public static readonly Vector2 NEXT_POS = new(566.0f, 0.0f);

    public const string TOOL_TILE_IMAGE = "res://pak/images/ShovelBank.png";
    public const string COIN_BANK_IMAGE = "res://pak/images/coinbank.png";
    public const string NEXT_ARROW_IMAGE = "res://pak/images/Zen_NextGarden.png";
    public const string SHOP_SIGN_IMAGE = "res://pak/images/zenshopbutton.png";
    public const string SHOP_SIGN_HIGHLIGHT = "res://pak/images/zenshopbutton_highlight.png";
    /// <summary>
    /// 金水壶光圈（`IMAGE_ZEN_GOLDTOOLRETICLE`）。`pak/` 里这张是「彩色图 + `Zen_GoldToolReticle_`
    /// 遮罩」的一对，直接拿彩色图是**没有透明度的灰底方块**；已按遮罩当 alpha 烘成 RGBA 放进 `assets/`
    /// （`tools/bake_masked_image.py`）。
    /// </summary>
    public const string GOLD_RETICLE_IMAGE = "res://assets/image/garden/Zen_GoldToolReticle.png";
    /// <summary>石按钮场景（`DrawStoneButton` 的三段贴图，同战斗结算弹窗那两枚）</summary>
    public const string STONE_BUTTON_SCENE = "res://src/ui/widgets/pvz_stone_button.tscn";

    /// <summary>工具图标在格子里的偏移（`DrawZenButtons` 的各条 `DrawImage`，图标按原尺寸画、可出格）</summary>
    public static readonly Dictionary<int, Vector2> TOOL_ICON_OFFSET = new()
    {
        [(int)GardenDefs.Tool.WATERING_CAN] = new Vector2(-2.0f, -6.0f),
        [(int)GardenDefs.Tool.GOLD_WATERING_CAN] = new Vector2(-2.0f, -6.0f),
        [(int)GardenDefs.Tool.FERTILIZER] = new Vector2(-6.0f, -7.0f),
        [(int)GardenDefs.Tool.BUG_SPRAY] = new Vector2(0.0f, -1.0f),
        [(int)GardenDefs.Tool.PHONOGRAPH] = new Vector2(2.0f, 2.0f),
        [(int)GardenDefs.Tool.CHOCOLATE] = new Vector2(6.0f, 4.0f),
        [(int)GardenDefs.Tool.GLOVE] = new Vector2(-6.0f, -4.0f),
        [(int)GardenDefs.Tool.MONEY_SIGN] = new Vector2(-5.0f, -4.0f),
        [(int)GardenDefs.Tool.TREE_FOOD] = new Vector2(-6.0f, -7.0f),
        [(int)GardenDefs.Tool.WHEELBARROW] = new Vector2(-7.0f, -3.0f),
    };

    /// <summary>
    /// 光标原点：原版 `CursorObject::Update()` 把 `mX/mY` 定在鼠标左 25、上 35 的位置
    /// （`mLastMouseX - 25` / `mLastMouseY - 35`），`Draw()` 里各件的偏移都是相对这个点算的。
    /// 直接拿鼠标当原点会让所有手持物整体右下偏 25 / 35。
    /// </summary>
    public static readonly Vector2 CURSOR_ORIGIN = new(-25.0f, -35.0f);

    /// <summary>手持工具的光标偏移（`CursorObject::Draw`，相对 `CURSOR_ORIGIN`）</summary>
    public static readonly Dictionary<int, Vector2> TOOL_CURSOR_OFFSET = new()
    {
        [(int)GardenDefs.Tool.WATERING_CAN] = new Vector2(-3.0f, 12.0f),
        [(int)GardenDefs.Tool.FERTILIZER] = new Vector2(-15.0f, 0.0f),
        [(int)GardenDefs.Tool.BUG_SPRAY] = new Vector2(-9.0f, -1.0f),
        [(int)GardenDefs.Tool.PHONOGRAPH] = new Vector2(-17.0f, 10.0f),
        [(int)GardenDefs.Tool.CHOCOLATE] = new Vector2(-2.0f, -8.0f),
        [(int)GardenDefs.Tool.GLOVE] = new Vector2(-17.0f, 15.0f),
        [(int)GardenDefs.Tool.MONEY_SIGN] = new Vector2(-17.0f, -10.0f),
        [(int)GardenDefs.Tool.TREE_FOOD] = new Vector2(-15.0f, 0.0f),
    };

    /// <summary>金水壶光圈相对光标的偏移（`g->DrawImage(IMAGE_ZEN_GOLDTOOLRETICLE, -62, -37)`）</summary>
    public static readonly Vector2 GOLD_RETICLE_OFFSET = new(-62.0f, -37.0f);

    /// <summary>
    /// 抱着的那盆相对光标的偏移（`CURSOR_TYPE_PLANT_FROM_GLOVE`：有盆的花园 `DrawPottedPlant(-22, -38)`，
    /// 蘑菇园 / 水族馆 `(-10, -10)`；都是相对 `CURSOR_ORIGIN`）。
    /// </summary>
    public static readonly Vector2 CARRY_CURSOR_OFFSET = new(-22.0f, -38.0f);

    /// <summary>蘑菇园 / 水族馆抱盆的偏移（原版那两页 `DrawPottedPlant(g, -10, -10, ..., false)` 不画盆）</summary>
    public static readonly Vector2 CARRY_CURSOR_OFFSET_NO_POT = new(-10.0f, -10.0f);

    //endregion

    /// <summary>成就下标（原版 `AchievementId` 顺序，见 `AchievementsDefs.ENTRIES`）</summary>
    public const int TOWERING_WISDOM_ACHIEVEMENT = 18;
    public const int ZEN_PROFIT_ACHIEVEMENT = 24;

    /// <summary>`ZenProfit` 的门槛（原版 `mEarnedFromZenGarden == 100000`）</summary>
    public const int ZEN_PROFIT_TOTAL = 100000;

    /// <summary>`ToweringWisdom` 的门槛（原版 `Challenge::TreeOfWisdomFertilize` 的 `aTreeSize == 100`）</summary>
    public const int TOWERING_WISDOM_HEIGHT = 100;

    /// <summary>教程「去商店」那一步白送的肥料袋数（原版 `DoStoreScreen()` 的 `+5`）</summary>
    public const int ZEN_TUTORIAL_FERTILIZER = 5;

    /// <summary>`StorePages::STORE_PAGE_ZEN1` / `_ZEN2` 在本作商店页列表里的下标（0/1 页是普通货，2/3 是花园两页）</summary>
    public const int STORE_PAGE_ZEN1 = 2;
    public const int STORE_PAGE_ZEN2 = 3;

    //endregion

    private Control _stage = null;
    private TextureRect _bg = null;

    private GardenSave _save = null;
    private PlayerProfile _profile = null;
    private GardenDefs.Area _area = GardenDefs.Area.GREENHOUSE;
    private int _page = 0;
    private Godot.Collections.Array<int> _owned_areas = new();

    private Node2D _world = null;
    private Node2D _plant_layer = null;
    private Node2D _decor_layer = null;
    private Node2D _coin_layer = null;
    private readonly Dictionary<int, GardenPlant> _plants = new();
    private readonly List<Rect2> _cell_rects = new();
    private readonly List<GardenCoin> _coins = new();
    /// <summary>正在倒水的那几壶（原版 `GRIDITEM_STATE_ZEN_TOOL_GOLD_WATERING_CAN` 那格网格项）</summary>
    private readonly List<WateringAction> _watering = new();
    private GardenStinky _stinky = null;
    private GardenTree _tree = null;

    /// <summary>上一帧树能不能喂（`TreeOfWisdomCanFeed()`）；树肥料格压灰只在它翻转时刷一次</summary>
    private bool _tree_can_feed = true;

    /// <summary>教程里的戴夫（原版 `CrazyDaveEnter()` 的那只 reanim；对话期间才在场）</summary>
    private BattleCrazyDave.DaveAnimator _dave = null;
    private Node2D _dave_bubble = null;
    private Label _dave_label = null;
    private bool _dave_leaving = false;

    /// <summary>对话是否正开着（2100~2104 这一段；原版靠 `mCrazyDaveMessageIndex != -1` 判）</summary>
    private bool _dave_dialog_open = false;

    /// <summary>戴夫当前这条动画的名字（用来丢掉「上一句的尾巴」完成回调）</summary>
    private StringName _dave_anim_name = "";
    /// <summary>戴夫当前念到第几句（2100~2104；0 = 没开口）</summary>
    private int _dave_line = 0;

    /// <summary>闪烁计时（`GetFlashingColor(mMainCounter, 75)`：0.75 秒一个来回，灰度 55~255）</summary>
    private float _flash_clock = 0.0f;

    /// <summary>
    /// 教程箭头（原版 `Board::TutorialArrowShow()` 指水壶那一下，粒子 `PARTICLE_SEED_PACKET_PICK`）。
    /// 复用战斗教程的 `TutorialAdvice`：它那枚箭头就是 `SeedPacketPick.xml` 的唯一发射器。
    /// </summary>
    private TutorialAdvice _tutorial_arrow = null;

    private Control _ui = null;
    private Control _toolbar = null;
    private readonly Dictionary<int, ToolSlot> _tool_slots = new();
    /// <summary>工具栏里那枚「独轮车装着的那盆」小图（`DrawZenWheelBarrowButton`）</summary>
    private GardenPlant _barrow_preview = null;
    private string _barrow_key = "\u0000";
    private TextureRect _coin_bank = null;
    private Label _money_label = null;
    private ColorRect _advice_panel = null;
    private Label _advice_label = null;
    private float _coin_bank_left = 0.0f;
    private float _advice_pulse = 0.0f;
    private Label _tooltip = null;
    private TextureButton _next_button = null;
    private TextureButton _store_button = null;
    private PvzStoneButton _menu_button = null;
    private TextureRect _cursor = null;
    private TextureRect _cursor_reticle = null;

    private int _tool = -1;
    private GodotDictionary _carried = new();
    private int _carried_from_area = -1;
    private int _carried_from_cell = -1;
    private GardenPlant _carry_preview = null;

    private Control _dialog = null;
    private ColorRect _dialog_dim = null;
    private Label _dialog_title = null;
    private Label _dialog_body = null;
    private TextureButton _dialog_ok = null;
    private TextureButton _dialog_yes = null;
    private TextureButton _dialog_no = null;
    private Action _dialog_yes_action = null;

    private float _advice_left = 0.0f;
    private float _save_left = 0.0f;
    private bool _money_dirty = false;
    private bool _leaving = false;

    /// <summary>工具栏一格：底图 / 图标 / 数量 / 点击按钮</summary>
    private sealed class ToolSlot
    {
        public Control root = null;
        public TextureRect icon = null;
        public Label count = null;
        public Button button = null;
    }

    //region 生命周期

    public override void _Ready()
    {
        // 原版 `ZenGarden::` 进园 `Music::StartGameMusic()` → `MUSIC_TUNE_ZEN_GARDEN`
        SoundManager.Instance.play_music(MusicTracks.MUSIC_TUNE_ZEN_GARDEN);
        _stage = GetNodeOrNull<Control>("Stage");
        _bg = GetNodeOrNull<TextureRect>("BG");
        if (_stage == null || _bg == null)
        {
            // 场景里缺 Stage / BG（例如场景还没接线）时兜底：别整页空白。
            // BG 是根级的 1066x600 宽屏画布（与场景同口径），Stage 仍是 800x600 棋盘。
            Log.Error("禅境花园：场景缺 Stage / BG，改用代码画布");
            if (_bg == null)
            {
                _bg = new TextureRect
                {
                    Name = "BG",
                    MouseFilter = MouseFilterEnum.Ignore,
                };
                _bg.SetAnchorsPreset(LayoutPreset.Center);
                _bg.OffsetLeft = -533.0f;
                _bg.OffsetTop = -300.0f;
                _bg.OffsetRight = 533.0f;
                _bg.OffsetBottom = 300.0f;
                AddChild(_bg);
            }
            if (_stage == null)
            {
                _stage = new Control
                {
                    Name = "Stage",
                    MouseFilter = MouseFilterEnum.Ignore,
                };
                _stage.SetAnchorsPreset(LayoutPreset.Center);
                _stage.OffsetLeft = -400.0f;
                _stage.OffsetTop = -300.0f;
                _stage.OffsetRight = 400.0f;
                _stage.OffsetBottom = 300.0f;
                AddChild(_stage);
            }
        }

        _profile = UserManager.Instance != null ? UserManager.Instance.get_current_profile() : null;
        var user_dir = UserManager.Instance != null ? UserManager.Instance.get_current_user_dir() : "";
        _save = GardenSave.load_from_dir(user_dir);
        _owned_areas = GardenDefs.get_owned_areas(_save);
        _build_stage();
        _build_ui();
        _build_dialog();
        _area = _owned_areas.Count > 0 ? (GardenDefs.Area)_owned_areas[0] : GardenDefs.Area.GREENHOUSE;
        _page = 0;
        // 从花园 / 树页进的商店回来：原版 board 不销毁，回来还停在原来那一页
        if (GardenDefs.store_return_area >= 0)
        {
            var restore = _owned_areas.IndexOf(GardenDefs.store_return_area);
            if (restore >= 0)
            {
                _page = restore;
                _area = (GardenDefs.Area)_owned_areas[restore];
            }
            GardenDefs.store_return_area = -1;
        }
        _setup_tutorial();
        _rebuild_area();
        _refresh_toolbar();
        _refresh_money();
        Log.Info($"禅境花园：进入（{_owned_areas.Count} 个花园页 / {_count_plants()} 盆植物 / 余额 "
            + $"{(_profile != null ? BattleHud.format_money(_profile.coins) : "$0")}）");
    }

    private int _count_plants()
    {
        var total = 0;
        foreach (var area_int in _owned_areas)
        {
            var area = (GardenDefs.Area)area_int;
            var count = GardenDefs.get_cell_count(area);
            for (var i = 0; i < count; i++)
            {
                if (_save.has_plant(area, i))
                {
                    total += 1;
                }
            }
        }
        return total;
    }

    //endregion

    //region 场景搭建

    private void _build_stage()
    {
        // BG 是根级的 1066x600 宽屏图（4:3 时居中裁回原版 800），尺寸交给场景锚点，别再按 800 缩
        _bg.MouseFilter = MouseFilterEnum.Ignore;
        _world = new Node2D { Name = "World" };
        _stage.AddChild(_world);
        _plant_layer = new Node2D { Name = "Plants", ZIndex = 10 };
        _world.AddChild(_plant_layer);
        _decor_layer = new Node2D { Name = "Decor" };
        _world.AddChild(_decor_layer);
        _coin_layer = new Node2D { Name = "Coins", ZIndex = 60 };
        _world.AddChild(_coin_layer);
    }

    private void _build_ui()
    {
        _ui = new Control
        {
            Name = "UI",
            Size = new Vector2(800, 600),
            MouseFilter = MouseFilterEnum.Ignore,
            ZIndex = 100,
        };
        _stage.AddChild(_ui);

        // 工具栏：只按原版摆「能用的」格子，位置由 `_layout_tool_tray()` 按 `GetZenButtonRect`
        // 的规则（全可用从 0 起，否则整排右移 30，每格 70）现算
        _toolbar = new Control
        {
            Name = "Toolbar",
            Size = new Vector2(800, TOOL_TILE.Y),
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _ui.AddChild(_toolbar);
        for (var i = 0; i < GardenDefs.TOOLBAR.Length; i++)
        {
            _build_tool_slot(i, GardenDefs.TOOLBAR[i]);
        }

        // 钱袋（`DrawUICoinBank`）：只在收到钱后出现 10 秒，金额绿色右对齐在袋子右侧
        _coin_bank = new TextureRect
        {
            Name = "CoinBank",
            Texture = AssetRegistry.get_texture(COIN_BANK_IMAGE),
            Position = COIN_BANK_POS,
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false,
        };
        _ui.AddChild(_coin_bank);

        _money_label = _make_label(_ui, new Vector2(COIN_BANK_POS.X, COIN_BANK_TEXT_TOP),
            new Vector2(COIN_BANK_TEXT_RIGHT - COIN_BANK_POS.X, 18), 15, new Color(0.706f, 1.0f, 0.353f));
        _money_label.HorizontalAlignment = HorizontalAlignment.Right;
        _money_label.Visible = false;

        // 翻页箭头（`DrawZenButtons` 的 NEXT_GARDEN：x = 564 + 2，y 跟随工具栏）
        _next_button = new TextureButton
        {
            TextureNormal = AssetRegistry.get_texture(NEXT_ARROW_IMAGE),
            Position = NEXT_POS,
            IgnoreTextureSize = true,
            StretchMode = TextureButton.StretchModeEnum.Keep,
            FocusMode = FocusModeEnum.None,
            MouseDefaultCursorShape = CursorShape.PointingHand,
        };
        _next_button.Size = _next_button.TextureNormal.GetSize();
        _next_button.Pressed += _on_next_pressed;
        _ui.AddChild(_next_button);

        // 商店木牌（`IMAGE_ZENSHOPBUTTON` + 悬停 / 按下的高亮版）
        _store_button = new TextureButton
        {
            TextureNormal = AssetRegistry.get_texture(SHOP_SIGN_IMAGE),
            TextureHover = AssetRegistry.get_texture(SHOP_SIGN_HIGHLIGHT),
            TexturePressed = AssetRegistry.get_texture(SHOP_SIGN_HIGHLIGHT),
            Position = STORE_POS,
            IgnoreTextureSize = true,
            StretchMode = TextureButton.StretchModeEnum.Keep,
            FocusMode = FocusModeEnum.None,
            MouseDefaultCursorShape = CursorShape.PointingHand,
        };
        _store_button.Size = _store_button.TextureNormal.GetSize();
        _store_button.Pressed += _on_store_pressed;
        _ui.AddChild(_store_button);

        // 主菜单：原版是石块三段按钮（`mDrawStoneButton`），不画图标、字写「主菜单」
        var stone = AssetRegistry.instantiate(STONE_BUTTON_SCENE) as PvzStoneButton;
        if (stone != null)
        {
            stone.Name = "MenuButton";
            stone.Position = MENU_POS;
            stone.label_text = LawnStrings.get("MAIN_MENU_BUTTON");
            stone.Pressed += _on_back_pressed;
            _ui.AddChild(stone);
            _menu_button = stone;
        }
        else
        {
            Log.Error("花园：石按钮场景实例化失败，主菜单按钮缺失");
        }

        // 底部提示条（`MESSAGE_STYLE_ZEN_GARDEN_LONG`：半透明黑板 + 居中浅黄字，字呼吸 192~255）
        _advice_panel = new ColorRect
        {
            Name = "AdviceBar",
            Position = ADVICE_BAR.Position,
            Size = ADVICE_BAR.Size,
            Color = new Color(0, 0, 0, 0.5f),
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false,
        };
        _ui.AddChild(_advice_panel);

        _advice_label = _make_label(_ui, ADVICE_BAR.Position + new Vector2(12.0f, ADVICE_TEXT_LIFT),
            ADVICE_BAR.Size + new Vector2(-24.0f, 0.0f), 26, new Color(0.992f, 0.961f, 0.678f));
        _advice_label.HorizontalAlignment = HorizontalAlignment.Center;
        _advice_label.VerticalAlignment = VerticalAlignment.Center;
        _advice_label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        // 底板已经是半透明黑，原版这行字本身不带描边
        _advice_label.AddThemeConstantOverride("outline_size", 0);
        _advice_label.Visible = false;

        // 悬停气泡（`ToolTipWidget`：米白底 + 1px 黑框 + 居中黑字）
        _tooltip = new Label
        {
            Name = "Tooltip",
            Position = Vector2.Zero,
            MouseFilter = MouseFilterEnum.Ignore,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            ZIndex = 210,
            Visible = false,
        };
        _tooltip.AddThemeFontOverride("font", AssetRegistry.get_font(UI_FONT));
        _tooltip.AddThemeFontSizeOverride("font_size", 15);
        _tooltip.AddThemeColorOverride("font_color", Colors.Black);
        var tip_style = new StyleBoxFlat
        {
            BgColor = new Color(1.0f, 1.0f, 0.784f),
            BorderColor = Colors.Black,
            ContentMarginLeft = 6.0f,
            ContentMarginRight = 6.0f,
            ContentMarginTop = 2.0f,
            ContentMarginBottom = 2.0f,
        };
        tip_style.SetBorderWidthAll(1);
        _tooltip.AddThemeStyleboxOverride("normal", tip_style);
        _ui.AddChild(_tooltip);

        // 教程箭头：原版 `ShowTutorialArrowOnWateringCan()` 用的是战斗里那颗粒子（`SeedPacketPick.xml`），
        // 这里直接复用 `TutorialAdvice` 的箭头（提示条自己不用，保持隐藏）
        var advice_scene = AssetRegistry.instantiate(TUTORIAL_ADVICE_SCENE) as TutorialAdvice;
        if (advice_scene != null)
        {
            advice_scene.Name = "TutorialArrow";
            advice_scene.ZIndex = 150;
            advice_scene.MouseFilter = MouseFilterEnum.Ignore;
            _ui.AddChild(advice_scene);
            _tutorial_arrow = advice_scene;
        }
        else
        {
            Log.Warn("花园：教程箭头场景实例化失败，教程只留底部提示");
        }

        // 手持工具的光标（`CursorObject::Draw`：工具图按各自偏移贴在指针上，金色水壶多一圈光圈）
        _cursor_reticle = new TextureRect
        {
            Name = "ToolReticle",
            Texture = AssetRegistry.get_texture(GOLD_RETICLE_IMAGE),
            MouseFilter = MouseFilterEnum.Ignore,
            ZIndex = 199,
            Visible = false,
        };
        _ui.AddChild(_cursor_reticle);

        _cursor = new TextureRect
        {
            Name = "ToolCursor",
            MouseFilter = MouseFilterEnum.Ignore,
            ZIndex = 200,
            Visible = false,
        };
        _ui.AddChild(_cursor);
    }

    private void _build_tool_slot(int index, int tool)
    {
        var slot = new ToolSlot();
        slot.root = new Control
        {
            Name = $"Slot{index}",
            Position = Vector2.Zero,
            Size = TOOL_TILE,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _toolbar.AddChild(slot.root);

        var bg = new TextureRect
        {
            Texture = AssetRegistry.get_texture(TOOL_TILE_IMAGE),
            Position = Vector2.Zero,
            Size = TOOL_TILE,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        slot.root.AddChild(bg);

        // 图标按原图尺寸画、位置用原版偏移（80x80 的图标本来就会出格，别缩进格子里）
        slot.icon = new TextureRect
        {
            Texture = AssetRegistry.get_texture(GardenDefs.TOOL_TEXTURES[tool]),
            Position = TOOL_ICON_OFFSET.GetValueOrDefault(tool, Vector2.Zero),
            MouseFilter = MouseFilterEnum.Ignore,
        };
        slot.root.AddChild(slot.icon);

        // 数量 `x%d`：右对齐到格内 (64, 65)，白色小屋字体（`FONT_HOUSEOFTERROR16`）
        slot.count = new Label
        {
            Position = new Vector2(0.0f, 0.0f),
            Size = new Vector2(64.0f, 18.0f),
            HorizontalAlignment = HorizontalAlignment.Right,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        slot.count.AddThemeFontOverride("font", AssetRegistry.get_font(UI_FONT));
        slot.count.AddThemeFontSizeOverride("font_size", 16);
        slot.count.AddThemeColorOverride("font_color", new Color(1, 1, 1));
        slot.count.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0));
        slot.count.AddThemeConstantOverride("outline_size", 3);
        slot.root.AddChild(slot.count);

        slot.button = new Button
        {
            Flat = true,
            Size = TOOL_TILE,
            FocusMode = FocusModeEnum.None,
            MouseDefaultCursorShape = CursorShape.PointingHand,
        };
        slot.button.Pressed += () => _on_tool_slot_pressed(tool);
        slot.root.AddChild(slot.button);

        _tool_slots[tool] = slot;
    }

    //endregion

    //region 花园页

    private void _rebuild_area()
    {
        // 原版 `TreeOfWisdomNextGarden()` 先 `TreeOfWisdomLeave()`：在途的那袋树肥料结算掉再走
        _flush_tree();
        _discard_ground_coins();
        _clear_watering();
        _clear_area_nodes();
        _tree_can_feed = true;
        _hide_tutorial_arrow();
        _cell_rects.Clear();
        _bg.Texture = AssetRegistry.get_texture(GardenDefs.AREA_BACKGROUNDS[(int)_area]);
        // 顶栏三件（商店 / 主菜单 / 翻页箭头）：教程期间按状态藏，见 `_refresh_top_buttons()`
        _refresh_top_buttons();
        _tool = -1;
        _update_cursor();
        if (_area == GardenDefs.Area.TREE)
        {
            _build_tree();
        }
        else
        {
            _build_cells_and_plants();
            if (_area == GardenDefs.Area.GREENHOUSE && _save.is_tool_bought(GardenDefs.Tool.SNAIL))
            {
                _build_stinky();
            }
            if (_area == GardenDefs.Area.GREENHOUSE)
            {
                _build_dave();
            }
        }
        _refresh_toolbar();
    }

    private void _clear_area_nodes()
    {
        foreach (var child in _plant_layer.GetChildren())
        {
            child.QueueFree();
        }
        _plants.Clear();
        foreach (var child in _decor_layer.GetChildren())
        {
            child.QueueFree();
        }
        if (_stinky != null && IsInstanceValid(_stinky))
        {
            _stinky.QueueFree();
        }
        _stinky = null;
        if (_tree != null && IsInstanceValid(_tree))
        {
            _tree.QueueFree();
        }
        _tree = null;
        if (_dave_bubble != null && IsInstanceValid(_dave_bubble))
        {
            _dave_bubble.QueueFree();
        }
        _dave_bubble = null;
        _dave_label = null;
        if (_dave != null && IsInstanceValid(_dave))
        {
            _dave.QueueFree();
        }
        _dave = null;
        _dave_leaving = false;
        _dave_dialog_open = false;
        _dave_line = 0;
    }

    private void _build_cells_and_plants()
    {
        var cells = GardenDefs.get_cells(_area);
        for (var i = 0; i < cells.Length; i++)
        {
            _cell_rects.Add(new Rect2(cells[i], GardenDefs.CELL_SIZE));
            var data = _save.get_plant(_area, i);
            if (data.Count > 0)
            {
                _spawn_plant(i, data);
            }
        }
    }

    private GardenPlant _spawn_plant(int cell, GodotDictionary data)
    {
        var plant = new GardenPlant
        {
            Position = GardenDefs.get_cells(_area)[cell],
            Name = $"Plant{cell}",
        };
        _plant_layer.AddChild(plant);
        plant.setup(_area, cell, data);
        plant.coin_requested += _on_plant_coin_requested;
        plant.visual_changed += _on_plant_visual_changed;
        _plants[cell] = plant;
        return plant;
    }

    private void _remove_plant_node(int cell)
    {
        if (_plants.TryGetValue(cell, out var plant))
        {
            _plants.Remove(cell);
            if (IsInstanceValid(plant))
            {
                plant.QueueFree();
            }
        }
    }

    private void _build_stinky()
    {
        _stinky = new GardenStinky { Name = "Stinky" };
        _stinky.setup(_save.stinky_pos, _get_coins, MONEY_TARGET, _get_occupied_cells);
        _world.AddChild(_stinky);
    }

    /// <summary>
    /// 教程里的戴夫：原版 `ZenGarden::SetupForZenTutorial()` → `CrazyDaveEnter()`（先铺
    /// `anim_idle_handing` 底再播 `anim_enter`）+ `CrazyDaveTalkIndex(2100)`。
    ///
    /// 用战斗那套 `DaveAnimator`（同一只角色，手动推进才能把眨眼 / 嘴型覆盖压在动画写入之后），
    /// 说话动作按原版字数档挑 smalltalk / mediumtalk / blahblah，说完回 `anim_idle`。
    /// 气泡固定画在 `(285, 20)`，`_dave_dialog_open` 期间遮住整个花园的点击（只用来推进对话）。
    /// </summary>
    private void _build_dave()
    {
        if (_save.tutorial_done || !_dave_dialog_open || _dave != null)
        {
            return;
        }
        var animator = new BattleCrazyDave.DaveAnimator { Name = "DaveBody", ZIndex = 30 };
        _world.AddChild(animator);
        if (!animator.setup_scene(DAVE_SCENE, "花园戴夫", true))
        {
            Log.Warn("花园：戴夫角色建不起来，教程只用底部提示");
            animator.QueueFree();
            _dave_dialog_open = false;
            _refresh_top_buttons();
            _refresh_toolbar();
            return;
        }
        _dave = animator;
        animator.animation_finished += _on_dave_anim_finished;
        animator.setup_blink(RATE_DAVE_BLINK / REANIM_FPS,
            (float)GD.RandRange(DAVE_BLINK_MIN, DAVE_BLINK_MAX));
        // 出场 / 离场期间不眨眼（原版只在 IDLING / TALKING 数眨眼计时）
        animator.sleeping = true;
        // 原版 `CrazyDaveEnter()`：`SetBasePoseFromAnim("anim_idle_handing")`
        animator.set_base_pose("CrazyDave_idle_handing");
        animator.play(DAVE_ENTER, false, RATE_DAVE_ENTER / REANIM_FPS);
        _build_dave_bubble();
        // 原版紧接着 `CrazyDaveTalkIndex(2100)`：说话动作会顶掉出场动画，第一句当场就念
        _dave_line = 2100;
        _dave_say_line(2100);
        _refresh_top_buttons();
    }

    /// <summary>
    /// 原版 `ZenGarden::AdvanceCrazyDaveDialog()`：
    /// 2100→2101→2102（切到 2102 时送两盆）→2103→2104；点掉 2104 那一下先出箭头，
    /// `AdvanceCrazyDaveText()` 找不到 2105，同帧 `CrazyDaveLeave()`。
    /// </summary>
    private void _dave_advance()
    {
        if (!_dave_dialog_open || _dave == null || !IsInstanceValid(_dave) || _dave_leaving)
        {
            return;
        }
        if (_dave_line >= 2104)
        {
            // 先指水壶（原版 `ShowTutorialArrowOnWateringCan()` 在 `AdvanceCrazyDaveText()` 之前）
            _show_tutorial_arrow_on_watering_can();
            _dave_leave();
            return;
        }
        _dave_line += 1;
        _dave_say_line(_dave_line);
        // 原版判的是「推进后 index == 2102 且一盆都没有」——也就是 2102 这句话露出来的这一拍
        if (_dave_line == 2102 && _save.count_plants() == 0)
        {
            _give_tutorial_marigolds();
        }
    }

    /// <summary>念一句：换文字、挑说话动作、放语音（原版 `CrazyDaveTalkMessage()`）</summary>
    private void _dave_say_line(int index)
    {
        if (_dave_bubble == null || !IsInstanceValid(_dave_bubble) || _dave_label == null)
        {
            return;
        }
        var text = LawnStrings.get($"CRAZY_DAVE_{index}");
        _dave_label.Text = text;
        _dave_bubble.Visible = true;
        var count = 0;
        foreach (var ch in text)
        {
            if (!char.IsWhiteSpace(ch))
            {
                count += 1;
            }
        }
        _play_dave_talk(count);
        _play_dave_voice(count);
    }

    /// <summary>原版按字数挑动作，都是「播一次停在末帧」+ 50 tick 混合</summary>
    private void _play_dave_talk(int count)
    {
        if (_dave == null || !IsInstanceValid(_dave))
        {
            return;
        }
        _dave.sleeping = false;
        var anim = count < DAVE_MEDIUM_CHARS
            ? DAVE_SMALLTALK
            : (count < DAVE_LONG_CHARS ? DAVE_MEDIUMTALK : DAVE_BLAHBLAH);
        _dave_anim_name = anim;
        _dave.play(anim, false, RATE_DAVE_TALK / REANIM_FPS, 0.0f, DAVE_TALK_BLEND);
    }

    /// <summary>
    /// 语音：原版 `FOLEY_CRAZY_DAVE_SHORT / LONG / EXTRALONG` 各三条随机一条；
    /// 每句开头先停掉上一句（命名声道天然「新句顶旧句」）。
    /// </summary>
    private void _play_dave_voice(int count)
    {
        SoundManager.Instance.stop_sfx_channel(DAVE_VOICE_CHANNEL);
        var folder = count < DAVE_MEDIUM_CHARS
            ? "short"
            : (count < DAVE_LONG_CHARS ? "long" : "extralong");
        var stream = AssetRegistry.get_audio($"res://pak/sounds/crazydave{folder}{GD.RandRange(1, 3)}.ogg");
        if (stream != null)
        {
            SoundManager.Instance.play_sfx_channel(DAVE_VOICE_CHANNEL, stream);
        }
    }

    /// <summary>
    /// 送两盆金盏花（原版 `InitializePottedPlant(MARIGOLD)` + `mFeedingsPerGrow = 3`
    /// + `AddPottedPlant()` 带 `DoPlantingEffects()`）。本作只按原版固定 3 次，不带花色随机。
    /// </summary>
    private void _give_tutorial_marigolds()
    {
        if (_save.first_visit)
        {
            return;
        }
        var placed = 0;
        for (var cell = 0; cell < GardenDefs.get_cell_count(GardenDefs.Area.GREENHOUSE) && placed < 2; cell++)
        {
            if (_save.has_plant(GardenDefs.Area.GREENHOUSE, cell))
            {
                continue;
            }
            var data = GardenSave.make_new_plant("pvz:marigold", 3);
            _save.set_plant(GardenDefs.Area.GREENHOUSE, cell, data);
            if (_area == GardenDefs.Area.GREENHOUSE)
            {
                _spawn_plant(cell, data);
            }
            _play_sfx(SFX_PLANT);
            placed += 1;
        }
        _save.first_visit = true;
        _save.save();
        _refresh_toolbar();
    }

    /// <summary>
    /// 原版 `UpdateCrazyDave()`：说话播完 → `anim_idle`（20 tick 混合）；离场播完就收节点。
    /// 出场被第一句的说话动作顶掉了，正常情况下不会收到 `enter` 的完成。
    /// </summary>
    private void _on_dave_anim_finished(StringName anim_name)
    {
        // 已经换到下一句了：上一句 / 出场动画的完成回调不要再来改状态
        if (_dave == null || !IsInstanceValid(_dave) || anim_name != _dave_anim_name)
        {
            return;
        }
        if (anim_name == DAVE_SMALLTALK || anim_name == DAVE_MEDIUMTALK || anim_name == DAVE_BLAHBLAH)
        {
            _play_dave_idle();
            return;
        }
        if (anim_name == DAVE_LEAVE)
        {
            _dave.QueueFree();
            _dave = null;
        }
    }

    private void _play_dave_idle()
    {
        if (_dave == null || !IsInstanceValid(_dave))
        {
            return;
        }
        _dave_anim_name = DAVE_IDLE;
        _dave.play(DAVE_IDLE, true, RATE_DAVE_TALK / REANIM_FPS, 0.0f, DAVE_IDLE_BLEND);
    }

    /// <summary>
    /// 戴夫气泡：原版固定 `(285, 20)`、280x183 原尺寸，文字框 `(+25, +6)` 233x144，
    /// 底下居中一行「点击继续」。原版先画气泡、最后画戴夫，所以气泡的层要压在戴夫下面。
    /// </summary>
    private void _build_dave_bubble()
    {
        _dave_bubble = new Node2D
        {
            Name = "DaveBubble",
            ZIndex = 25,
            Position = DAVE_BUBBLE_POS,
        };
        var sprite = new Sprite2D
        {
            Texture = AssetRegistry.get_texture(DAVE_BUBBLE),
            Centered = false,
        };
        _dave_bubble.AddChild(sprite);
        _dave_label = new Label
        {
            Position = new Vector2(25, 6),
            Size = new Vector2(233, 144),
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _dave_label.AddThemeFontOverride("font", AssetRegistry.get_font(UI_FONT));
        _dave_label.AddThemeFontSizeOverride("font_size", 16);
        _dave_label.AddThemeColorOverride("font_color", Colors.Black);
        _dave_label.AddThemeConstantOverride("outline_size", 0);
        _dave_bubble.AddChild(_dave_label);

        // `TodDrawString(_S("click to continue"), aPosX + 139, aPosY + 140, FONT_PICO129, ...)`
        var click = new Label
        {
            Text = DAVE_CLICK_TEXT,
            Position = new Vector2(DAVE_CLICK_CENTER_X - 50.0f, DAVE_CLICK_TOP - 6.0f),
            Size = new Vector2(100.0f, 16.0f),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        click.AddThemeFontOverride("font", AssetRegistry.get_font(UI_FONT));
        click.AddThemeFontSizeOverride("font_size", 12);
        click.AddThemeColorOverride("font_color", Colors.Black);
        click.AddThemeConstantOverride("outline_size", 0);
        _dave_bubble.AddChild(click);

        _dave_bubble.Visible = false;
        _world.AddChild(_dave_bubble);
    }

    private void _dave_leave()
    {
        if (_dave == null || !IsInstanceValid(_dave) || _dave_leaving)
        {
            return;
        }
        _dave_leaving = true;
        _dave_dialog_open = false;
        SoundManager.Instance.stop_sfx_channel(DAVE_VOICE_CHANNEL);
        if (_dave_bubble != null && IsInstanceValid(_dave_bubble))
        {
            _dave_bubble.QueueFree();
        }
        _dave_bubble = null;
        _dave_label = null;
        _dave.sleeping = true;
        _refresh_toolbar();
        _refresh_top_buttons();
        if (_dave.play(DAVE_LEAVE, false, RATE_DAVE_ENTER / REANIM_FPS, 0.0f, DAVE_IDLE_BLEND))
        {
            return;
        }
        _dave.QueueFree();
        _dave = null;
    }

    private void _build_tree()
    {
        _tree = new GardenTree { Name = "TreeOfWisdom" };
        _tree.setup(_save.tree_height);
        // 树肥料播完那一拍才真长高（原版 `TreeOfWisdomToolUpdate()`）：存档 / 音效 / 成就都跟着这一拍
        _tree.grew += _on_tree_grew;
        _world.AddChild(_tree);
        _world.MoveChild(_tree, 0);
    }

    /// <summary>
    /// 树长高 1 英尺（原版 `Challenge::TreeOfWisdomGrow()`）：落盘树高、播 `FOLEY_PLANTGROW`，
    /// 长到 100 英尺那一锹发 `ToweringWisdom`（`aTreeSize == 100`，不是 ≥100）。
    /// </summary>
    private void _on_tree_grew(int feet)
    {
        if (_tree == null || !IsInstanceValid(_tree))
        {
            return;
        }
        _save.tree_height = _tree.height;
        _play_sfx(SFX_GROW);
        if (feet == TOWERING_WISDOM_HEIGHT)
        {
            _give_achievement(TOWERING_WISDOM_ACHIEVEMENT, $"天天向上（智慧树长到 {feet} 英尺）");
        }
        _refresh_toolbar();
        _save_now();
    }

    /// <summary>
    /// 原版 `TreeOfWisdomLeave()`：翻页 / 进商店 / 离园时，在途的那袋树肥料直接结算成长，
    /// 不然那 1 英尺会跟着树节点一起被丢掉。
    /// </summary>
    private void _flush_tree()
    {
        if (_tree != null && IsInstanceValid(_tree))
        {
            _tree.flush_pending_feed();
        }
    }

    /// <summary>蜗牛找钱用：只交还活着的钱币</summary>
    private List<GardenCoin> _get_coins()
    {
        var alive = new List<GardenCoin>();
        foreach (var coin in _coins)
        {
            if (IsInstanceValid(coin))
            {
                alive.Add(coin);
            }
        }
        return alive;
    }

    /// <summary>当前页哪些格位有植物（蜗牛溜达加权用）</summary>
    private HashSet<int> _get_occupied_cells()
    {
        var cells = new HashSet<int>();
        foreach (var cell in _plants.Keys)
        {
            cells.Add(cell);
        }
        return cells;
    }

    //endregion

    //region 输入

    public override void _Input(InputEvent @event)
    {
        // 原版 `Board::MouseDown()` 最先就把点击交给 `Challenge::MouseDown()`：戴夫对话期间
        // 连落在工具格 / 顶栏那些 Control 上的左键也只推进对话。放在 `_Input`（GUI 之前）
        // 才能盖住 Control 的命中，`_UnhandledInput` 那层已经晚了。
        if (!_dave_dialog_open)
        {
            return;
        }
        if (@event is InputEventMouseButton mouse && mouse.Pressed
            && mouse.ButtonIndex == MouseButton.Left)
        {
            _dave_advance();
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        // 退出键：原版 `Board::KeyDown(KEYCODE_ESCAPE)` 的花园 / 智慧树分支
        if (@event is InputEventKey key && key.Pressed && !key.Echo && key.Keycode == Key.Escape)
        {
            GetViewport().SetInputAsHandled();
            _on_escape_pressed();
            return;
        }
        if (_dialog != null && _dialog.Visible)
        {
            return;
        }
        if (@event is InputEventMouseButton mouse)
        {
            if (!mouse.Pressed)
            {
                return;
            }
            if (mouse.ButtonIndex == MouseButton.Right)
            {
                _cancel_tool();
                GetViewport().SetInputAsHandled();
                return;
            }
            if (mouse.ButtonIndex == MouseButton.Left)
            {
                _handle_left_click(_stage.GetLocalMousePosition());
                GetViewport().SetInputAsHandled();
                return;
            }
        }
    }

    /// <summary>
    /// 退出键（`Esc`）：原版 `Board::KeyDown()` 里 `GAMEMODE_CHALLENGE_ZEN_GARDEN` / `GAMEMODE_TREE_OF_WISDOM`
    /// 那两支 —— `TryToSaveGame(); mApp->DoBackToMain();`，落盘后直接回主菜单（`ShowGameSelector()`）。
    /// 原版这条**不看**手上有没有工具、不弹确认、也不放音效（`SOUND_GRAVEBUTTON` 是
    /// `Board::MouseDown` 里点 `mMenuButton` 那一下的事，`MouseUp` 才 `BOARDRESULT_QUIT` → `DoBackToMain`），
    /// 所以这里不经过 `_on_back_pressed()`。
    /// 原版花园里没有弹窗；卖盆确认是本作自拟的，开着时 `Esc` 先当「取消」用。
    /// </summary>
    private void _on_escape_pressed()
    {
        if (_dialog != null && _dialog.Visible)
        {
            _close_dialog();
            return;
        }
        Log.Info("花园：Esc 退出（存档后回主菜单）");
        _leave_garden();
    }

    public override void _Process(double delta)
    {
        var d = (float)delta;
        _follow_cursor();
        _prune_coins();
        _tick_advice(d);
        _tick_coin_bank(d);
        _tick_tooltip();
        _save_left -= d;
        if (_save_left <= 0.0f)
        {
            _save_left = 8.0f;
            _save_now();
        }
        _tutorial_watch_fertilizer();
        _tick_tutorial_flash(d);
        _tick_tree_feedable();
        if (_money_dirty)
        {
            _money_dirty = false;
            UserManager.Instance.save_users();
        }
    }

    /// <summary>
    /// 树肥料格的压灰跟着 `TreeOfWisdomCanFeed()` 变（刚施肥那 4 秒、上一袋在播时压灰）——
    /// 状态自己会走，工具栏不是每帧重排，所以这里只盯这一个布尔值，变了才刷一次。
    /// </summary>
    private void _tick_tree_feedable()
    {
        if (_area != GardenDefs.Area.TREE || _tree == null || !IsInstanceValid(_tree))
        {
            return;
        }
        var can_feed = _tree.can_feed();
        if (can_feed == _tree_can_feed)
        {
            return;
        }
        _tree_can_feed = can_feed;
        _refresh_toolbar();
    }

    private void _follow_cursor()
    {
        var mouse = _stage.GetLocalMousePosition();
        if (_cursor.Visible)
        {
            _cursor.Position = mouse + CURSOR_ORIGIN + TOOL_CURSOR_OFFSET.GetValueOrDefault(_tool, Vector2.Zero);
        }
        if (_cursor_reticle.Visible)
        {
            _cursor_reticle.Position = mouse + CURSOR_ORIGIN + GOLD_RETICLE_OFFSET;
        }
        if (_carry_preview != null && IsInstanceValid(_carry_preview))
        {
            // `GardenPlant` 的原点是格子左上角，原版把盆栽画在 `CURSOR_ORIGIN + CARRY_CURSOR_OFFSET`；
            // 蘑菇园 / 水族馆不画盆，偏移换成 (-10, -10)
            _carry_preview.Position = mouse + CURSOR_ORIGIN
                + (_area == GardenDefs.Area.GREENHOUSE ? CARRY_CURSOR_OFFSET : CARRY_CURSOR_OFFSET_NO_POT);
        }
        // 原版 `TreeOfWisdomMouseOn()`：拿树肥料指着树时树身加一层白（<18 英尺更亮）
        if (_tree != null && IsInstanceValid(_tree) && _area == GardenDefs.Area.TREE)
        {
            var over = _tool == (int)GardenDefs.Tool.TREE_FOOD
                && _tree.can_hit(_stage.GetLocalMousePosition());
            _tree.set_hover(over);
        }
        // 原版 `Board::HighlightPlantsForMouse()`：持金水壶时范围内所有盆叠白
        _update_gold_water_highlight();
    }

    private void _handle_left_click(Vector2 point)
    {
        // 原版 `ZenGarden::MouseDownZenGarden()`：`mCrazyDaveMessageIndex != -1` 时，
        // 点花园任何位置都只推进对话（钱 / 植物 / 空地一概点不动），这里照同一口径
        if (_dave_dialog_open)
        {
            _dave_advance();
            return;
        }
        for (var i = _coins.Count - 1; i >= 0; i--)
        {
            var coin = _coins[i];
            if (IsInstanceValid(coin) && coin.contains_point(point))
            {
                // 原版 `Coin::MouseDown()`：一拍里就 `ShowCoinBank()`
                _show_coin_bank();
                coin.collect_to(MONEY_TARGET);
                _play_sfx(SFX_COIN);
                return;
            }
        }
        if (_area == GardenDefs.Area.TREE)
        {
            _handle_tree_click(point);
            return;
        }
        if (_stinky != null && IsInstanceValid(_stinky) && point.DistanceTo(_stinky.Position) < 56.0f)
        {
            if (_tool == (int)GardenDefs.Tool.CHOCOLATE
                && _save.get_tool_num(GardenDefs.Tool.CHOCOLATE) > 0)
            {
                _save.use_tool_num(GardenDefs.Tool.CHOCOLATE);
                _stinky.feed_chocolate();
                _play_sfx(SFX_CHIME);
                _refresh_toolbar();
                _drop_feeding_tool();
                return;
            }
            _stinky.wake_up();
            _save_advice("臭臭醒了，它会自己捡地上的钱。");
            return;
        }
        var cell = _cell_at(point);
        if (cell < 0)
        {
            if (_carried.Count > 0 && _area != GardenDefs.Area.TREE)
            {
                _save_advice("把植物放在花盆格子里面。");
            }
            // 喂食类工具点到格位外照样放下（原版 `ZenGarden::MouseDownWithTool()` 走完
            // `MouseDownWithFeedingTool()` 无条件 `ClearCursor()`）；点钱 / 点戴夫不经过这里，工具不放下
            _drop_feeding_tool();
            return;
        }
        if (_carried.Count == 0 && !_plants.ContainsKey(cell) && !_save.has_plant(_area, cell))
        {
            _drop_feeding_tool();
            return;
        }
        if (_plants.TryGetValue(cell, out var plant) && IsInstanceValid(plant))
        {
            if (_tool == (int)GardenDefs.Tool.GLOVE)
            {
                _pick_up_plant(plant);
                return;
            }
            if (_tool == (int)GardenDefs.Tool.MONEY_SIGN)
            {
                _confirm_sell(plant);
                return;
            }
            if (_tool == (int)GardenDefs.Tool.CHOCOLATE)
            {
                if (plant.feed_chocolate())
                {
                    _save.use_tool_num(GardenDefs.Tool.CHOCOLATE);
                    _play_sfx(SFX_CHIME);
                    _refresh_toolbar();
                    _save_now();
                }
                else
                {
                    _save_advice("只有成熟又开心的植物才吃巧克力。");
                }
                _drop_feeding_tool();
                return;
            }
            if (_tool == (int)GardenDefs.Tool.WATERING_CAN || _tool == (int)GardenDefs.Tool.GOLD_WATERING_CAN)
            {
                // 金水壶是「买没买」的事，不是工具格里多一格：原版 `DoFeedingTool()` 判的是
                // `mPurchases[STORE_ITEM_GOLD_WATERINGCAN]`，手上永远是同一支水壶
                _start_watering(plant, _save.is_tool_bought(GardenDefs.Tool.GOLD_WATERING_CAN), point);
                _drop_feeding_tool();
                return;
            }
            if (_tool == (int)GardenDefs.Tool.FERTILIZER)
            {
                _apply_consumable(plant, GardenDefs.Tool.FERTILIZER, SFX_FERTILIZER);
                _drop_feeding_tool();
                return;
            }
            if (_tool == (int)GardenDefs.Tool.BUG_SPRAY)
            {
                _apply_consumable(plant, GardenDefs.Tool.BUG_SPRAY, SFX_BUG);
                _drop_feeding_tool();
                return;
            }
            if (_tool == (int)GardenDefs.Tool.PHONOGRAPH)
            {
                if (plant.satisfy(GardenDefs.Tool.PHONOGRAPH))
                {
                    _play_sfx(SFX_PHONOGRAPH);
                    _save_now();
                }
                else
                {
                    plant.flash_bubble();
                    _save_advice("它现在不想听音乐。");
                }
                _drop_feeding_tool();
                return;
            }
            plant.flash_bubble();
            _save_advice(_plant_status_text(plant));
            return;
        }
        if (_carried.Count > 0)
        {
            _place_carried((int)_area, cell);
        }
    }

    private int _cell_at(Vector2 point)
    {
        for (var i = 0; i < _cell_rects.Count; i++)
        {
            if (_cell_rects[i].HasPoint(point))
            {
                return i;
            }
        }
        return -1;
    }

    private void _handle_wheelbarrow_click()
    {
        if (!_save.is_tool_bought(GardenDefs.Tool.WHEELBARROW))
        {
            _save_advice("还没有独轮车，去商店买一辆。");
            return;
        }
        if (_carried.Count > 0)
        {
            if (_save.get_wheelbarrow().Count == 0)
            {
                _save.set_wheelbarrow(_carried);
                _carried = new GodotDictionary();
                _carried_from_area = -1;
                _carried_from_cell = -1;
                _clear_carry_preview();
                _set_tool(-1);
                _save_now();
                _refresh_toolbar();
                _save_advice("植物放进独轮车里了，可以翻页后再拿出来。");
            }
            else
            {
                _save_advice("独轮车已经有一盆植物了。");
            }
            return;
        }
        var stored = _save.get_wheelbarrow();
        if (stored.Count == 0)
        {
            _save_advice("独轮车是空的。用手套把植物搬过来，或者把手里这盆放进去。");
            return;
        }
        _save.set_wheelbarrow(new GodotDictionary());
        _start_carry(stored, -1, -1);
        _set_tool((int)GardenDefs.Tool.GLOVE);
        _save_now();
        _refresh_toolbar();
    }

    private void _handle_tree_click(Vector2 point)
    {
        if (_tree == null || !_tree.can_hit(point))
        {
            return;
        }
        if (_tool == (int)GardenDefs.Tool.TREE_FOOD)
        {
            // 原版 `Board::MouseDown()` → `TreeOfWisdomTool()`：点完一律 `ClearCursor()`
            _drop_feeding_tool();
            if (_save.get_tool_num(GardenDefs.Tool.TREE_FOOD) <= 0)
            {
                _save_advice("没有树肥料了，去商店买一袋。");
                return;
            }
            // `TreeOfWisdomCanFeed()`：刚施肥那 4 秒 / 上一袋还没播完都不接
            if (!_tree.can_feed() || !_tree.feed())
            {
                return;
            }
            _save.use_tool_num(GardenDefs.Tool.TREE_FOOD);
            _play_sfx(SFX_FERTILIZER);
            _refresh_toolbar();
            _save_now();
            return;
        }
        _tree.talk();
    }

    //endregion

    //region 工具

    private void _on_tool_slot_pressed(int tool)
    {
        // 对话期间整排工具都被戴夫盖住（原版 `Challenge::MouseDown` 在 `Board::MouseDown` 最前面就 return）
        if (_dave_dialog_open)
        {
            return;
        }
        _play_sfx(SFX_TAP);
        if (!_tool_available(tool))
        {
            _save_advice(_tool_unavailable_text(tool));
            return;
        }
        if (tool == (int)GardenDefs.Tool.WHEELBARROW)
        {
            _handle_wheelbarrow_click();
            return;
        }
        if (tool == (int)GardenDefs.Tool.GLOVE && _carried.Count > 0 && _tool == tool)
        {
            _cancel_tool();
            return;
        }
        _set_tool(_tool != tool ? tool : -1);
    }

    private void _set_tool(int tool)
    {
        _tool = tool;
        // 原版拿起水壶就收箭头（`TUTORIAL_ZEN_GARDEN_PICKUP_WATER → WATER_PLANT` 时 `TutorialArrowRemove()`），
        // 底部提示同时换成「点击一株幼苗」
        if (tool == (int)GardenDefs.Tool.WATERING_CAN || tool == (int)GardenDefs.Tool.GOLD_WATERING_CAN)
        {
            _hide_tutorial_arrow();
            if (_save.tutorial_state == TUT_PICKUP_WATER && !_save.tutorial_done)
            {
                _set_tut(TUT_WATER_PLANT);
                _save_advice(LawnStrings.get("ADVICE_ZEN_GARDEN_WATER_PLANT"), ADVICE_SECONDS_LONG);
                _save.save();
            }
        }
        // 原版光标感知：拿着巧克力时蜗牛会停步 / 藏 Zzz
        if (_stinky != null && IsInstanceValid(_stinky))
        {
            _stinky.set_cursor_chocolate(tool == (int)GardenDefs.Tool.CHOCOLATE);
        }
        _refresh_toolbar();
        _update_cursor();
    }

    private void _cancel_tool()
    {
        if (_tool == (int)GardenDefs.Tool.GLOVE && _carried.Count > 0)
        {
            _return_carried();
        }
        _set_tool(-1);
    }

    private bool _tool_available(int tool)
    {
        if (tool == (int)GardenDefs.Tool.TREE_FOOD)
        {
            return _area == GardenDefs.Area.TREE;
        }
        if (_area == GardenDefs.Area.TREE)
        {
            return false;
        }
        return _tool_in_tray(tool);
    }

    /// <summary>
    /// 原版 `Board::CanUseGameObject()` 的花园口径：只认「买没买 / 还剩几个」，**跟当前是哪页无关**
    /// （买了蘑菇园才能翻页，树肥料只在智慧树页出现）。工具栏按这条决定摆哪几格。
    /// </summary>
    private bool _tool_in_tray(int tool)
    {
        switch ((GardenDefs.Tool)tool)
        {
            case GardenDefs.Tool.WATERING_CAN:
                return true;
            case GardenDefs.Tool.FERTILIZER:
            case GardenDefs.Tool.BUG_SPRAY:
            case GardenDefs.Tool.CHOCOLATE:
                return _save.get_tool_num((GardenDefs.Tool)tool) > 0;
            case GardenDefs.Tool.PHONOGRAPH:
            case GardenDefs.Tool.GLOVE:
            case GardenDefs.Tool.WHEELBARROW:
                return _save.is_tool_bought((GardenDefs.Tool)tool);
            case GardenDefs.Tool.MONEY_SIGN:
                // 原版要 `HasFinishedAdventure()`；花园入口本身就要求通关冒险 / 等级 45，这里直接放行
                return true;
            default:
                return false;
        }
    }

    /// <summary>这一格这一页画不画：智慧树页只有树肥料，别的页不放树肥料</summary>
    private bool _tray_tool_visible(int tool)
    {
        if (_area == GardenDefs.Area.TREE)
        {
            return tool == (int)GardenDefs.Tool.TREE_FOOD;
        }
        if (tool == (int)GardenDefs.Tool.TREE_FOOD)
        {
            return false;
        }
        return _tool_in_tray(tool);
    }

    private string _tool_unavailable_text(int tool)
    {
        switch ((GardenDefs.Tool)tool)
        {
            case GardenDefs.Tool.FERTILIZER:
                return "肥料用完了，去商店买一包吧。";
            case GardenDefs.Tool.BUG_SPRAY:
                return "杀虫剂用完了，去商店买一瓶吧。";
            case GardenDefs.Tool.CHOCOLATE:
                return "没有巧克力。";
            case GardenDefs.Tool.PHONOGRAPH:
                return "还没有留声机，去商店买一台。";
            case GardenDefs.Tool.GLOVE:
                return "还没有手套，去商店买一副。";
            case GardenDefs.Tool.WHEELBARROW:
                return "还没有独轮车，去商店买一辆。";
            case GardenDefs.Tool.TREE_FOOD:
                return "树肥料要在商店买。";
            default:
                return "现在用不了这个工具。";
        }
    }

    /// <summary>
    /// 按原版 `Board::GetZenButtonRect()` 排工具栏：格子 70x72 贴顶；
    /// 水壶到独轮车**只要有一个不可用**，整排起点就是 30，否则从 0 起；每格间隔 70。
    /// </summary>
    private void _layout_tool_tray()
    {
        // 原版的 usability 循环不含树肥料（它自己那条 `theObjectType == TREE_FOOD` 单独判 30）；
        // 但翻页箭头算在内：连一个别的花园都没有时整排要右移
        var all_usable = _owned_areas.Count > 1;
        foreach (var tool in GardenDefs.TOOLBAR)
        {
            if (tool == (int)GardenDefs.Tool.TREE_FOOD)
            {
                continue;
            }
            if (!_tray_tool_visible(tool))
            {
                all_usable = false;
                break;
            }
        }
        var x = all_usable ? 0.0f : TOOL_TRAY_INSET;
        foreach (var tool in GardenDefs.TOOLBAR)
        {
            var slot = _tool_slots[tool];
            var visible = _tray_tool_visible(tool);
            slot.root.Visible = visible;
            if (!visible)
            {
                continue;
            }
            if (tool == (int)GardenDefs.Tool.TREE_FOOD)
            {
                x = TOOL_TRAY_INSET;
            }
            slot.root.Position = new Vector2(x, 0.0f);
            x += TOOL_TILE.X;
        }
        _refresh_barrow_preview();
    }

    private void _refresh_toolbar()
    {
        _layout_tool_tray();
        var gold = _save.is_tool_bought(GardenDefs.Tool.GOLD_WATERING_CAN);
        foreach (var kv in _tool_slots)
        {
            var tool = kv.Key;
            var slot = kv.Value;
            if (!_tray_tool_visible(tool))
            {
                continue;
            }
            var texture_path = tool == (int)GardenDefs.Tool.WATERING_CAN && gold
                ? GardenDefs.TOOL_TEXTURES[(int)GardenDefs.Tool.GOLD_WATERING_CAN]
                : GardenDefs.TOOL_TEXTURES[tool];
            var texture = AssetRegistry.get_texture(texture_path);
            slot.icon.Texture = texture;
            slot.icon.Position = TOOL_ICON_OFFSET.GetValueOrDefault(tool, Vector2.Zero);
            slot.icon.Size = texture.GetSize();
            slot.icon.Visible = tool != _tool;
            // 戴夫对话期间工具格不接点击（原版连工具都点不动，只推进对话）
            slot.button.Disabled = _dave_dialog_open;
            // 只剩 0 个的消耗品按 `SetColorizeImages(Color(128,128,128))` 压灰（只有树肥料会走到）；
            // 原版树肥料还多一条 `!TreeOfWisdomCanFeed()`（刚施肥那 4 秒 / 上一袋在播）也压灰
            var charges = tool == (int)GardenDefs.Tool.FERTILIZER || tool == (int)GardenDefs.Tool.BUG_SPRAY
                || tool == (int)GardenDefs.Tool.CHOCOLATE || tool == (int)GardenDefs.Tool.TREE_FOOD;
            var dim = charges && _save.get_tool_num((GardenDefs.Tool)tool) <= 0;
            if (tool == (int)GardenDefs.Tool.TREE_FOOD && _tree != null && IsInstanceValid(_tree) && !_tree.can_feed())
            {
                dim = true;
            }
            slot.icon.Modulate = dim ? new Color(0.5f, 0.5f, 0.5f, 1.0f) : Colors.White;
            // 数量右对齐到格内 x = 64；原版 `TodDrawString` 的 y 是基线 65，Label 按顶边摆就是 49
            slot.count.Position = new Vector2(0.0f, 49.0f);
            if (charges && tool != _tool)
            {
                slot.count.Text = $"x{_save.get_tool_num((GardenDefs.Tool)tool)}";
                slot.count.Visible = true;
            }
            else
            {
                slot.count.Visible = false;
            }
        }
    }

    /// <summary>
    /// 独轮车里那盆植物（原版 `DrawZenWheelBarrowButton()`）：整只车图 + 小一号的盆栽，
    /// 车空 / 正抱着这盆时不画。
    /// </summary>
    private void _refresh_barrow_preview()
    {
        var stored = _save.get_wheelbarrow();
        // 拿着「从独轮车里拿出来的那盆」时车是空的（原版换成了 WHEELBARROW 光标）
        var from_barrow = _carried.Count > 0 && _carried_from_area < 0;
        var show = _tray_tool_visible((int)GardenDefs.Tool.WHEELBARROW) && stored.Count > 0 && !from_barrow;
        var key = show
            ? $"{gd_str(stored.GetValueOrDefault("species", ""))}:{gd_str(stored.GetValueOrDefault("stage", ""))}"
                + $":{gd_str(stored.GetValueOrDefault("condition", ""))}"
            : "";
        if (key == _barrow_key)
        {
            return;
        }
        _barrow_key = key;
        if (_barrow_preview != null && IsInstanceValid(_barrow_preview))
        {
            _barrow_preview.QueueFree();
        }
        _barrow_preview = null;
        if (!show)
        {
            return;
        }
        var slot = _tool_slots[(int)GardenDefs.Tool.WHEELBARROW];
        var preview = new GardenPlant
        {
            Name = "BarrowPlant",
            Position = new Vector2(16.25f, 30.0f),
            Scale = new Vector2(0.5f, 0.5f),
            ZIndex = 4,
        };
        preview.suppress_bubble = true;
        slot.root.AddChild(preview);
        preview.setup((GardenDefs.Area)(-1), -1, stored);
        preview.SetProcess(false);
        _barrow_preview = preview;
    }

    private void _update_cursor()
    {
        _cursor.Visible = false;
        _cursor_reticle.Visible = false;
        // 抱着盆栽时只画那盆（原版 `CURSOR_TYPE_PLANT_FROM_GLOVE` 不叠工具图）
        if (_tool < 0 || _carried.Count > 0)
        {
            return;
        }
        if (!GardenDefs.TOOL_TEXTURES.TryGetValue(_tool, out var texture_path))
        {
            return;
        }
        var gold = _tool == (int)GardenDefs.Tool.WATERING_CAN
            && _save.is_tool_bought(GardenDefs.Tool.GOLD_WATERING_CAN);
        if (gold)
        {
            texture_path = GardenDefs.TOOL_TEXTURES[(int)GardenDefs.Tool.GOLD_WATERING_CAN];
        }
        var texture = AssetRegistry.get_texture(texture_path);
        _cursor.Texture = texture;
        _cursor.Size = texture.GetSize();
        _cursor.Visible = true;
        _cursor_reticle.Visible = gold;
    }

    /// <summary>
    /// 一次浇水动作的现场。原版点下去只是往棋盘上放一格
    /// `GRIDITEM_ZEN_TOOL`（`ZenGarden::MouseDownWithFeedingTool`），
    /// `GridItem::ZenToolUpdate()` 等 reanim 播满一个循环才 `DoFeedingTool()` 结算——
    /// 所以「点下去」和「真浇到」之间隔着一整段倒水动画，这里照抄这个节奏。
    /// </summary>
    private sealed class WateringAction
    {
        public ReanimAnimator node;
        public bool gold;
        public Vector2 point;
        public GardenPlant target;
    }

    /// <summary>
    /// 拿起水壶点一下：先在点击处（金水壶，原版 `aZenTool->mPosX = x`）或植物右侧
    /// （普通壶 `AddReanimation(mX + 32, mY)`）播 `REANIM_ZENGARDEN_WATERINGCAN`，
    /// 播完一个循环才结算，见 `_settle_watering()`。
    /// 金水壶看的是**买没买**（`mPurchases[STORE_ITEM_GOLD_WATERINGCAN]`），与手上那格工具无关。
    ///
    /// `point` / 植物的 `Position` 都是 `Stage` 的 800×600 局部坐标（= 原版的棋盘坐标），
    /// 这条动画要挂在 `_world` 下，所以别再混用 `GlobalPosition` / `GetGlobalMousePosition()`：
    /// 那是根视口 1066×600 的画布坐标，`Stage` 居中后左边多一条 133px 黑边，
    /// 直接塞进 `Position` 会让整只水壶右移一条黑边（金水壶画在指针上时看着最明显）。
    /// </summary>
    private void _start_watering(GardenPlant target, bool gold, Vector2 point)
    {
        var animator = new ReanimAnimator
        {
            Name = "WateringCan",
            // 金水壶原版 `mRenderOrder = RENDER_LAYER_ABOVE_UI`，倒水动画压在工具栏之上；
            // 普通壶是植物层再往上两档
            ZIndex = gold ? WATER_CAN_GOLD_Z : WATER_CAN_Z,
            Position = gold
                ? point
                : target.Position + new Vector2(WATER_CAN_PLANT_OFFSET_X, 0.0f),
        };
        _world.AddChild(animator);
        if (!animator.setup_scene(WATER_CAN_SCENE, "花园浇水壶"))
        {
            animator.QueueFree();
            return;
        }
        var action = new WateringAction { node = animator, gold = gold, point = point, target = target };
        animator.animation_finished += _ => _settle_watering(action);
        _watering.Add(action);
        animator.play(gold ? WATER_CAN_ANIM_AREA : WATER_CAN_ANIM, false,
            gold ? WATER_CAN_SPEED_AREA : WATER_CAN_SPEED);
        _play_sfx(SFX_WATER);
    }

    /// <summary>
    /// 原版 `Board::IsPlantInGoldWateringCanRange()`：以指针为基准，
    /// x ∈ [指针 − 70, 指针 + 90)、y ∈ ±80 的 160×160 矩形，判的是植物中心（`mX + 40` / `mY + 40`）
    /// </summary>
    public static bool in_gold_water_range(Vector2 point, Vector2 center)
    {
        return center.X >= point.X - 70.0f && center.X < point.X + 90.0f
            && center.Y >= point.Y - 80.0f && center.Y < point.Y + 80.0f;
    }

    /// <summary>
    /// 倒水动画播完 → 结算。普通壶只浇点中的那盆；金水壶把范围内**缺水**的盆一起浇掉，
    /// 跟点中的那盆缺不缺水无关（原来喷的那套「不需要浇水 / 这里没有需要浇水的盆」原版没有，
    /// 原版点空也照播动画，所以这里不再给提示）。
    /// </summary>
    private void _settle_watering(WateringAction action)
    {
        _watering.Remove(action);
        if (action.node != null && IsInstanceValid(action.node))
        {
            action.node.QueueFree();
        }
        var watered = 0;
        if (action.gold)
        {
            watered = _water_gold_area(action.point);
        }
        else if (action.target != null && IsInstanceValid(action.target)
            && action.target.satisfy(GardenDefs.Tool.WATERING_CAN))
        {
            watered = 1;
        }
        if (watered > 0)
        {
            _save_now();
            _tutorial_on_water();
        }
    }

    /// <summary>
    /// 金水壶：把范围里缺水的盆一起浇掉，每浇到一盆播一次 `FOLEY_SPAWN_SUN`
    /// （原版 `ZenGarden::PlantWatered()`；位置在 `DoFeedingTool` 的循环里）。
    ///
    /// 本作格宽 75（原版 80），同一个 160×160 窗口按行距能罩到三行，原版按 2×2 只能到四盆，
    /// 所以这里按「离指针近的」截前 [constant GOLD_WATER_MAX_PLANTS] 盆，对齐
    /// `CRAZY_DAVE_2019` 的「一次最多浇灌四盆植物」。
    /// </summary>
    private int _water_gold_area(Vector2 point)
    {
        var hits = new List<GardenPlant>();
        foreach (GardenPlant plant in _plants.Values)
        {
            if (plant == null || !IsInstanceValid(plant) || plant.get_need() != GardenDefs.Need.WATER)
            {
                continue;
            }
            if (in_gold_water_range(point, _cell_center(plant)))
            {
                hits.Add(plant);
            }
        }
        if (hits.Count > GOLD_WATER_MAX_PLANTS)
        {
            hits.Sort((a, b) => _cell_center(a).DistanceSquaredTo(point)
                .CompareTo(_cell_center(b).DistanceSquaredTo(point)));
            hits.RemoveRange(GOLD_WATER_MAX_PLANTS, hits.Count - GOLD_WATER_MAX_PLANTS);
        }
        var watered = 0;
        foreach (GardenPlant plant in hits)
        {
            if (!plant.satisfy(GardenDefs.Tool.WATERING_CAN))
            {
                continue;
            }
            watered += 1;
            SoundManager.Instance.play_foley(AssetRegistry.get_audio(SFX_SPAWN_SUN), 0.0f, "foley_spawn_sun");
        }
        return watered;
    }

    /// <summary>
    /// 格的判定中心：植物原点是格子左上角，`Position` 与 `Stage` / `_world` 同一套 800×600 局部坐标
    /// （别再拿 `GlobalPosition` 跟指针比，那是带 133px 黑边的画布坐标）。
    /// </summary>
    private static Vector2 _cell_center(GardenPlant plant)
    {
        return plant.Position + GardenDefs.CELL_SIZE * 0.5f;
    }

    /// <summary>
    /// 换页 / 重开页时收掉还在倒的那几壶：原版换页也不留那格 `GRIDITEM_ZEN_TOOL`，
    /// 留着会让结算落到新一页的盆上（或已经 `QueueFree` 的旧盆上）
    /// </summary>
    private void _clear_watering()
    {
        foreach (WateringAction action in _watering)
        {
            if (action.node != null && IsInstanceValid(action.node))
            {
                action.node.QueueFree();
            }
        }
        _watering.Clear();
    }

    /// <summary>
    /// 持金水壶时把范围内的植物叠白（原版 `Board::HighlightPlantsForMouse()` 每帧给
    /// `mHighlighted` 置位，`Plant::Draw()` 走 `Color(255, 255, 255, 196)` 的 additive）。
    /// 不看需求：范围内**所有**盆都亮，真浇的时候才筛「缺水」。
    /// </summary>
    private void _update_gold_water_highlight()
    {
        var active = _tool == (int)GardenDefs.Tool.WATERING_CAN
            && _save != null && _save.is_tool_bought(GardenDefs.Tool.GOLD_WATERING_CAN);
        var point = _stage.GetLocalMousePosition();
        foreach (GardenPlant plant in _plants.Values)
        {
            if (plant != null && IsInstanceValid(plant))
            {
                plant.set_highlight(active && in_gold_water_range(point, _cell_center(plant)));
            }
        }
    }

    /// <summary>
    /// 原版 `MouseDownWithFeedingTool()` 结尾无条件 `ClearCursor()`：喂食类工具点一下就用掉
    /// （浇一次 / 施一次肥 / 喷一次 / 放一次曲子 / 喂一次巧克力），工具不会一直握在手上。
    /// 点钱 / 点戴夫 / 点工具格不走这条路（原版 `Board::MouseDown()` 在这几条上提前 return），
    /// 所以手上那件工具不会被顺手放下。
    /// </summary>
    private void _drop_feeding_tool()
    {
        if (_tool == (int)GardenDefs.Tool.WATERING_CAN
            || _tool == (int)GardenDefs.Tool.FERTILIZER
            || _tool == (int)GardenDefs.Tool.BUG_SPRAY
            || _tool == (int)GardenDefs.Tool.PHONOGRAPH
            || _tool == (int)GardenDefs.Tool.CHOCOLATE
            // 树肥料也归这条：原版 `TreeOfWisdomTool()` 结尾无条件 `ClearCursor()`
            || _tool == (int)GardenDefs.Tool.TREE_FOOD)
        {
            _set_tool(-1);
        }
    }

    private void _apply_consumable(GardenPlant target, GardenDefs.Tool tool, string sfx)
    {
        if (_save.get_tool_num(tool) <= 0)
        {
            _save_advice(_tool_unavailable_text((int)tool));
            return;
        }
        if (!target.satisfy(tool))
        {
            target.flash_bubble();
            _save_advice("它现在不需要这个。");
            return;
        }
        _save.use_tool_num(tool);
        _play_sfx(sfx);
        _refresh_toolbar();
        _save_now();
        if (tool == GardenDefs.Tool.FERTILIZER)
        {
            // 原版 `ZenGarden::DoFeedingTool()` 末尾的教程分支：全出苗 → 完成；否则肥料用光 → 补 5 袋
            _tutorial_on_fertilizer();
        }
    }

    //endregion

    //region 搬盆 / 卖盆

    private void _pick_up_plant(GardenPlant plant)
    {
        _start_carry(plant.get_data(), (int)_area, plant.cell);
        _save.erase_plant(_area, plant.cell);
        _remove_plant_node(plant.cell);
        _save_now();
    }

    private void _start_carry(GodotDictionary data, int from_area, int from_cell)
    {
        _carried = data.Duplicate(true);
        _carried_from_area = from_area;
        _carried_from_cell = from_cell;
        _clear_carry_preview();
        _carry_preview = new GardenPlant
        {
            suppress_bubble = true,
            // 原版看的是 background：蘑菇园 / 水族馆连盆都不画
            suppress_pot = _area != GardenDefs.Area.GREENHOUSE,
        };
        _world.AddChild(_carry_preview);
        _carry_preview.setup(_area, -1, _carried);
        _carry_preview.Modulate = new Color(1, 1, 1, 0.78f);
        _carry_preview.ZIndex = 80;
        _carry_preview.SetProcess(false);
        _save_advice("拿着这盆植物，翻页或点空花盆放下；右键放回原处。");
        // 抱着盆的时候原版只画那盆（`CURSOR_TYPE_PLANT_FROM_GLOVE`），不叠手套
        _update_cursor();
    }

    private void _clear_carry_preview()
    {
        if (_carry_preview != null && IsInstanceValid(_carry_preview))
        {
            _carry_preview.QueueFree();
        }
        _carry_preview = null;
    }

    private void _place_carried(int area_int, int cell)
    {
        if (_carried.Count == 0)
        {
            return;
        }
        var area = (GardenDefs.Area)area_int;
        var species = new StringName(gd_str(_carried.GetValueOrDefault("species", "")));
        if (!GardenDefs.area_accepts(area, species))
        {
            _save_advice(_area_reject_text(area_int, species));
            return;
        }
        if (_save.has_plant(area, cell))
        {
            _save_advice("这个花盆已经有植物了。");
            return;
        }
        _save.set_plant(area, cell, _carried);
        _carried = new GodotDictionary();
        _carried_from_area = -1;
        _carried_from_cell = -1;
        _clear_carry_preview();
        _set_tool(-1);
        _spawn_plant(cell, _save.get_plant(area, cell));
        _play_sfx(SFX_PLANT);
        _save_now();
    }

    private string _area_reject_text(int area_int, StringName species)
    {
        var area = (GardenDefs.Area)area_int;
        if (area == GardenDefs.Area.AQUARIUM)
        {
            return LawnStrings.get("ZEN_ONLY_AQUATIC_PLANTS");
        }
        if (area == GardenDefs.Area.MUSHROOM)
        {
            return "蘑菇园只收蘑菇和夜行植物。";
        }
        if (GardenDefs.is_aquatic(species))
        {
            return "水生植物要放到水族馆里。";
        }
        return "这盆植物不能放在这里。";
    }

    private void _return_carried()
    {
        if (_carried.Count == 0)
        {
            return;
        }
        if (_carried_from_area >= 0 && _carried_from_cell >= 0
            && !_save.has_plant((GardenDefs.Area)_carried_from_area, _carried_from_cell))
        {
            var area = (GardenDefs.Area)_carried_from_area;
            var cell = _carried_from_cell;
            _save.set_plant(area, cell, _carried);
            if (area == _area)
            {
                _spawn_plant(cell, _save.get_plant(area, cell));
            }
            _carried = new GodotDictionary();
            _carried_from_area = -1;
            _carried_from_cell = -1;
            _clear_carry_preview();
            _save_now();
            _refresh_toolbar();
            return;
        }
        if (_save.get_wheelbarrow().Count == 0)
        {
            _save.set_wheelbarrow(_carried);
            _carried = new GodotDictionary();
            _carried_from_area = -1;
            _carried_from_cell = -1;
            _clear_carry_preview();
            _save_now();
            _refresh_toolbar();
            return;
        }
        foreach (var area_int in _owned_areas)
        {
            var area = (GardenDefs.Area)area_int;
            if (area == GardenDefs.Area.TREE)
            {
                continue;
            }
            if (GardenDefs.area_accepts(area, new StringName(gd_str(_carried.GetValueOrDefault("species", "")))))
            {
                var cell = _save.find_empty_cell(area);
                if (cell >= 0)
                {
                    _save.set_plant(area, cell, _carried);
                    _carried = new GodotDictionary();
                    _clear_carry_preview();
                    _save_now();
                    _refresh_toolbar();
                    return;
                }
            }
        }
        _save_advice("没有地方放这盆植物了。");
    }

    private void _confirm_sell(GardenPlant plant)
    {
        var price = GardenDefs.sell_price(plant.get_data());
        var species_name = _species_display_name(new StringName(gd_str(plant.get_data().GetValueOrDefault("species", ""))));
        var cell = plant.cell;
        _show_confirm(LawnStrings.get("ZEN_SELL_LINES"),
            $"戴夫愿意用 {BattleHud.format_money(price)} 买下这盆{species_name}。\n卖掉之后就找不回来了。",
            () => _do_sell(cell, price));
    }

    private void _do_sell(int cell, int price)
    {
        if (!_plants.TryGetValue(cell, out var plant) || !IsInstanceValid(plant))
        {
            return;
        }
        _save.erase_plant(_area, cell);
        _remove_plant_node(cell);
        if (_profile != null)
        {
            _profile.add_coins(price);
            _money_dirty = true;
        }
        _refresh_money();
        // 原版 `MouseDownWithMoneySign()` 卖完也 `ShowCoinBank()`
        _show_coin_bank();
        _play_sfx(SFX_POINTS);
        _save_advice($"卖出去了，+{BattleHud.format_money(price)}。");
        _save_now();
    }

    private string _species_display_name(StringName species)
    {
        var def = PlantRegistry.find(ModLoader.Instance.registries, species);
        return def != null ? def.display_name : species.ToString();
    }

    //endregion

    //region 钱 / 蜗牛 / 树

    private void _on_plant_coin_requested(int kind, Vector2 world_position)
    {
        var coin = new GardenCoin();
        coin.setup(kind, world_position + new Vector2((float)GD.RandRange(-16, 16), (float)GD.RandRange(-6, 6)));
        coin.scored += _on_coin_scored;
        _coin_layer.AddChild(coin);
        _coins.Add(coin);
    }

    private void _on_coin_scored(int value)
    {
        if (_profile == null)
        {
            return;
        }
        _profile.add_coins(value);
        _money_dirty = true;
        _refresh_money();
        _show_coin_bank();
        _play_sfx(SFX_COIN);
        // 原版 `PlayerInfo::mEarnedFromZenGarden` 满 100000 发 `ZenProfit`（成就墙外的一条）
        _save.zen_earned += value;
        if (_save.zen_earned >= ZEN_PROFIT_TOTAL)
        {
            _give_achievement(ZEN_PROFIT_ACHIEVEMENT, $"隐性大亨（花园累计赚到 {_save.zen_earned}）");
        }
    }

    /// <summary>
    /// 记一条成就（同 `PlantBombComponent._give_achievement()`：没有档案 / 已达成就静默跳过）
    /// </summary>
    private void _give_achievement(int index, string message)
    {
        if (_profile == null || _profile.has_achievement(index))
        {
            return;
        }
        _profile.give_achievement(index);
        UserManager.Instance.save_users();
        Log.Info($"成就：{message}");
    }

    /// <summary>
    /// 翻页 / 离开花园时的结算：原版 `LeaveGarden()` 只给**正在飞进钱袋**的钱 `ScoreCoin`，
    /// 地上没点的直接 `Die()` 丢掉。这里飞钱自己到点就入账，所以本函数只负责清掉地上的。
    /// </summary>
    private void _discard_ground_coins()
    {
        foreach (var coin in _coins)
        {
            if (!IsInstanceValid(coin) || coin.is_picked)
            {
                continue;
            }
            coin.QueueFree();
        }
        _coins.Clear();
    }

    private void _prune_coins()
    {
        for (var i = _coins.Count - 1; i >= 0; i--)
        {
            if (!IsInstanceValid(_coins[i]))
            {
                _coins.RemoveAt(i);
            }
        }
    }

    private void _refresh_money()
    {
        if (_money_label == null)
        {
            return;
        }
        _money_label.Text = _profile != null ? BattleHud.format_money(_profile.coins) : "$0";
    }

    /// <summary>
    /// 原版 `Board::ShowCoinBank()`：收到钱（`Coin::MouseDown`）/ 卖盆时才让钱袋现身，
    /// 默认挂 1000 tick（10 秒）后自己淡出，最后 15 tick 从 255 线性掉到 0
    /// </summary>
    private void _show_coin_bank()
    {
        _coin_bank_left = COIN_BANK_SECONDS;
        _refresh_money();
        _coin_bank.Visible = true;
        _money_label.Visible = true;
        _money_label.Modulate = Colors.White;
    }

    private void _tick_coin_bank(float delta)
    {
        if (_coin_bank_left <= 0.0f)
        {
            return;
        }
        _coin_bank_left -= delta;
        if (_coin_bank_left <= 0.0f)
        {
            _coin_bank_left = 0.0f;
            _coin_bank.Visible = false;
            _money_label.Visible = false;
            return;
        }
        var alpha = Mathf.Clamp(_coin_bank_left / COIN_BANK_FADE_SECONDS, 0.0f, 1.0f);
        _coin_bank.Modulate = new Color(1, 1, 1, alpha);
        _money_label.Modulate = new Color(1, 1, 1, alpha);
    }

    private void _on_plant_visual_changed()
    {
        _save_now();
    }

    //endregion

    //region 页 / 商店 / 返回

    private void _on_next_pressed()
    {
        // 对话期间翻页箭头不画、也不接（原版 `DrawZenButtons` 挂在 `mMenuButton->mDisabled` 上）
        if (_owned_areas.Count <= 1 || _dave_dialog_open)
        {
            return;
        }
        _play_sfx(SFX_TAP);
        _save_plant_nodes();
        if (_stinky != null && IsInstanceValid(_stinky))
        {
            _save.stinky_pos = _stinky.Position;
        }
        _page = (_page + 1) % _owned_areas.Count;
        _area = (GardenDefs.Area)_owned_areas[_page];
        _rebuild_area();
        _save_now();
    }

    private void _on_store_pressed()
    {
        _play_sfx(SFX_TAP);
        // 原版 `TreeOfWisdomOpenStore()` / `ZenGarden::DoStoreScreen()`：进店前先结算在途的树肥料；
        // 普通花园落 zen1 页，树页落 zen2 页（`StorePages::STORE_PAGE_ZEN2`）
        _flush_tree();
        // 原版 `ZenGarden::OpenStore()`：`VISIT_STORE` 时 `mPurchases[FERTILIZER] = OFFSET + 5`
        // （白送 5 袋，不是加购），然后进商店；回来由 `_setup_tutorial()` 接到 `FERTILIZE_PLANTS`
        if (_save.tutorial_state == TUT_VISIT_STORE && !_save.tutorial_done)
        {
            _save.add_tool_num(GardenDefs.Tool.FERTILIZER, ZEN_TUTORIAL_FERTILIZER);
            _refresh_toolbar();
        }
        GardenDefs.zen_store_return = true;
        GardenDefs.store_open_page = _area == GardenDefs.Area.TREE ? STORE_PAGE_ZEN2 : STORE_PAGE_ZEN1;
        // 原版 board 不销毁，买完回来还停在原来那一页（树页 → 树页）
        GardenDefs.store_return_area = (int)_area;
        _save_now();
        GardenDefs.store_return_scene = SELF_SCENE;
        GlobalUtils.Instance.change_scene(STORE_SCENE);
    }

    private void _on_back_pressed()
    {
        // 原版 `COMPLETED` 时主菜单按钮的标签是「继续」，点它走 `FinishZenGardenToturial()`：
        // 存档 → 直接进冒险下一关（不是回主菜单）
        if (_save != null && !_save.tutorial_done && _save.tutorial_state == TUT_COMPLETED)
        {
            _play_sfx(SFX_GRAVE);
            _finish_tutorial_to_adventure();
            return;
        }
        _play_sfx(SFX_GRAVE);
        _leave_garden();
    }

    /// <summary>
    /// 原版 `LawnApp::FinishZenGardenToturial()`：`TryToSaveGame()` → board result WON →
    /// `KillBoard()` → `PreNewGame(GAMEMODE_ADVENTURE)`，也就是回冒险存档的下一关。
    /// </summary>
    private void _finish_tutorial_to_adventure()
    {
        if (_leaving)
        {
            return;
        }
        _leaving = true;
        _save.tutorial_done = true;
        _set_tut(TUT_OFF);
        if (_carried.Count > 0)
        {
            _return_carried();
        }
        _save_plant_nodes();
        _discard_ground_coins();
        _save_now();
        var entry = AdventureProgress.build_entry();
        if (entry.Count > 0 && BattleLauncher.enter(entry))
        {
            return;
        }
        Log.Error("花园：教程完成后进不了冒险下一关，回主菜单");
        GlobalUtils.Instance.change_scene(START_MENU_SCENE);
    }

    private void _leave_garden()
    {
        if (_leaving)
        {
            return;
        }
        _leaving = true;
        // 原版 `LeaveGarden()` 之前 TreeOfWisdomLeave() 已经把在途那袋结算成长
        _flush_tree();
        if (_carried.Count > 0)
        {
            _return_carried();
        }
        _save_plant_nodes();
        if (_stinky != null && IsInstanceValid(_stinky))
        {
            _save.stinky_pos = _stinky.Position;
        }
        _discard_ground_coins();
        _save_now();
        GlobalUtils.Instance.change_scene(START_MENU_SCENE);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest || what == NotificationPredelete)
        {
            if (_save != null && !_leaving)
            {
                _save_plant_nodes();
                _save.save();
            }
        }
    }

    //endregion

    //region 存档

    private void _save_plant_nodes()
    {
        foreach (var kv in _plants)
        {
            if (IsInstanceValid(kv.Value))
            {
                _save.set_plant(_area, kv.Key, kv.Value.get_data());
            }
        }
    }

    private void _save_now()
    {
        if (_save == null)
        {
            return;
        }
        _save_plant_nodes();
        if (_stinky != null && IsInstanceValid(_stinky))
        {
            _save.stinky_pos = _stinky.Position;
        }
        _save.save();
        if (_money_dirty)
        {
            _money_dirty = false;
            UserManager.Instance.save_users();
        }
    }

    //endregion

    //region 新手引导 / 提示

    /// <summary>
    /// 教程入口判定 + 跨场景续接（原版 `GameSelector::ShouldDoZenTuturialBeforeAdventure()` /
    /// `ZenGarden::SetupForZenTutorial()`）。
    ///
    /// 触发条件照 GameSelector 那条：**没通关冒险、正好停在 45 关、一盆都没有**。
    /// 本作的花园入口就是主菜单那枚按钮，等价于 `GameSelector_ZenGarden` 的分支；
    /// 45 关颁奖后自动进园那条入口本作还没有（`AwardScreen` 那段未接，见文档 §8）。
    ///
    /// 状态清理：原版 `mTutorialState` 挂在 Board 上，退出花园就没了，重进是一个全新的
    /// `TUTORIAL_OFF`；本作只有「去商店 → 回来」这一圈必须续上（`GardenDefs.zen_store_return`），
    /// 其余中途退出（拿了水壶没浇、浇了没去商店……）一律按原版丢掉。
    /// </summary>
    private void _setup_tutorial()
    {
        var st = _save.tutorial_state;
        if (_save.tutorial_done)
        {
            if (st != TUT_OFF)
            {
                _set_tut(TUT_OFF);
                _save.save();
            }
            return;
        }
        // 上次停在「继续」还没点就退出：原版新 board 不会再演，直接按已完成收尾
        if (st == TUT_COMPLETED)
        {
            _save.tutorial_done = true;
            _set_tut(TUT_OFF);
            _save.save();
            return;
        }
        var returning_from_store = GardenDefs.zen_store_return;
        GardenDefs.zen_store_return = false;
        if (st == TUT_VISIT_STORE)
        {
            // 商店那一圈回来（肥料已到手）→ 转施肥；原版 `AddStinky()` 在这一步白送臭臭
            _set_tut(TUT_FERTILIZE);
            if (!_save.is_tool_bought(GardenDefs.Tool.SNAIL))
            {
                _save.buy_tool(GardenDefs.Tool.SNAIL);
            }
            _save.save();
            _save_advice(LawnStrings.get("ADVICE_ZEN_GARDEN_FERTILIZE"), ADVICE_SECONDS_LONG);
            return;
        }
        if (returning_from_store && st == TUT_FERTILIZE)
        {
            // 教程里又进了一次商店：原版只在 `VISIT_STORE` 那一刻给提示，这次不重复
            return;
        }
        if (st != TUT_OFF)
        {
            Log.Info($"花园：教程停在第 {st} 步后退出，重进按原版丢弃教程状态");
            _set_tut(TUT_OFF);
            _save.save();
        }
        _dave_dialog_open = _profile != null
            && _profile.finished_adventure == 0
            && BattleLevels.resolve_id(_profile.level) == DAVE_TUTORIAL_LEVEL_ID
            && _save.count_plants() == 0;
        if (_dave_dialog_open)
        {
            Log.Info("花园：进入戴夫教程（2100~2104）");
        }
    }

    /// <summary>写教程状态（`GardenSave.tutorial_state`，1~6 见 `TUT_*` 常量）</summary>
    private void _set_tut(int state)
    {
        _save.tutorial_state = state;
    }

    /// <summary>
    /// 顶栏三件（商店木牌 / 主菜单石按钮 / 翻页箭头）的显隐与可用。
    ///
    /// 原版口径（`ZenGarden::SetupForZenTutorial()`）：
    ///   · 教程一开始就把商店 / 主菜单 `mDisabled + mBtnNoDraw`，主菜单标签改成 `CONTINUE_BUTTON`；
    ///   · 翻页箭头在 `DrawZenButtons()` 里只在 `!mMenuButton->mDisabled` 时才画，所以教程期间也翻不了页；
    ///   · 到 `VISIT_STORE` 才把商店放出来并闪烁（`GetFlashingColor(mMainCounter, 75)`）；
    ///   · 到 `COMPLETED` 才把主菜单放出来（同样闪烁），点它 `FinishZenGardenToturial()` 直接回冒险。
    ///
    /// `SetupForZenTutorial()` 在这份反编译里**有**调用点：`GameSelector.cpp` 的两个入口
    /// （冒险按钮 / 主菜单花园按钮，`ShouldDoZenTuturialBeforeAdventure()`）与 45 关颁奖后
    /// （`AwardScreen.cpp`），不是死代码。
    /// </summary>
    private void _refresh_top_buttons()
    {
        var st = _save != null ? _save.tutorial_state : TUT_OFF;
        var tutorial = _save != null && !_save.tutorial_done && st != TUT_OFF;
        var showing_dialog = _dave_dialog_open;

        // 商店木牌在树页也画（原版 `Board::Board()` 给花园 / 树两种模式都建 `mStoreButton`，
        // 点它走 `TreeOfWisdomOpenStore()`，落 zen2 页）
        var store_visible = !showing_dialog
            && (!tutorial || st >= TUT_VISIT_STORE);
        _store_button.Visible = store_visible;
        _store_button.Disabled = !store_visible;

        var menu_visible = !showing_dialog && (!tutorial || st == TUT_COMPLETED);
        if (_menu_button != null)
        {
            _menu_button.Visible = menu_visible;
            _menu_button.set_action_enabled(menu_visible);
            _menu_button.label_text = menu_visible && tutorial && st == TUT_COMPLETED
                ? LawnStrings.get("CONTINUE_BUTTON")
                : LawnStrings.get("MAIN_MENU_BUTTON");
        }

        _next_button.Visible = _owned_areas.Count > 1 && menu_visible;
    }

    /// <summary>
    /// 悬停气泡（`Board::UpdateToolTip()` 的花园分支）：工具格的气泡居中在 `(格 x + 35, 格 y + 72)`，
    /// 翻页箭头在 `(599, 52)`；别处一律先收起
    /// </summary>
    private void _tick_tooltip()
    {
        if (_tooltip == null)
        {
            return;
        }
        var mouse = _stage.GetLocalMousePosition();
        var label = "";
        var anchor = Vector2.Zero;
        foreach (var kv in _tool_slots)
        {
            var slot = kv.Value;
            if (!slot.root.Visible || !new Rect2(slot.root.Position, TOOL_TILE).HasPoint(mouse))
            {
                continue;
            }
            label = LawnStrings.get(_tool_tooltip_key(kv.Key));
            anchor = new Vector2(slot.root.Position.X + 35.0f, slot.root.Position.Y + 72.0f);
            break;
        }
        if (string.IsNullOrEmpty(label) && _next_button.Visible
            && new Rect2(_next_button.Position, _next_button.Size).HasPoint(mouse))
        {
            label = LawnStrings.get("NEXT_GARDEN_TOOLTIP");
            anchor = new Vector2(599.0f, _next_button.Position.Y + 52.0f);
        }
        if (string.IsNullOrEmpty(label))
        {
            _tooltip.Visible = false;
            return;
        }
        _tooltip.Text = label;
        var size = _tooltip.GetCombinedMinimumSize();
        _tooltip.Size = size;
        _tooltip.Position = new Vector2(
            Mathf.Clamp(anchor.X - size.X * 0.5f, 0.0f, 800.0f - size.X),
            anchor.Y);
        _tooltip.Visible = true;
    }

    private static string _tool_tooltip_key(int tool)
    {
        switch ((GardenDefs.Tool)tool)
        {
            case GardenDefs.Tool.WATERING_CAN:
                return "WATERING_CAN_TOOLTIP";
            case GardenDefs.Tool.FERTILIZER:
                return "FERTILIZER_TOOLTIP";
            case GardenDefs.Tool.BUG_SPRAY:
                return "BUG_SPRAY_TOOLTIP";
            case GardenDefs.Tool.PHONOGRAPH:
                return "PHONOGRAPH_TOOLTIP";
            case GardenDefs.Tool.CHOCOLATE:
                return "CHOCOLATE_TOOLTIP";
            case GardenDefs.Tool.GLOVE:
                return "GLOVE_TOOLTIP";
            case GardenDefs.Tool.MONEY_SIGN:
                return "MONEY_SIGN_TOOLTIP";
            case GardenDefs.Tool.WHEELBARROW:
                return "WHEELBARROW_TOOLTIP";
            case GardenDefs.Tool.TREE_FOOD:
                return "TREE_FERTILIZER_TOOLTIP";
            default:
                return "";
        }
    }

    /// <summary>
    /// 原版 `ShowTutorialArrowOnWateringCan()`：箭头钉在 `GetZenButtonRect(WATERING_CAN)` 的
    /// `(x + 10, y + 10)`，底部提示换成「点击并拾起喷壶」，并把教程状态推到 `PICKUP_WATER`。
    /// </summary>
    private void _show_tutorial_arrow_on_watering_can()
    {
        if (_save.tutorial_done || _tutorial_arrow == null || !IsInstanceValid(_tutorial_arrow))
        {
            return;
        }
        var slot = _tool_slots[(int)GardenDefs.Tool.WATERING_CAN];
        _tutorial_arrow.point_at_shovel(slot.root.Position + new Vector2(10.0f, 10.0f));
        _save_advice(LawnStrings.get("ADVICE_ZEN_GARDEN_PICK_UP_WATER"), ADVICE_SECONDS_LONG);
        _set_tut(TUT_PICKUP_WATER);
        _save.save();
        _refresh_top_buttons();
    }

    /// <summary>收起教程箭头（原版 `Board::TutorialArrowRemove()`）</summary>
    private void _hide_tutorial_arrow()
    {
        if (_tutorial_arrow != null && IsInstanceValid(_tutorial_arrow))
        {
            _tutorial_arrow.hide_pointer();
        }
    }

    /// <summary>
    /// 原版 `ZenGarden::PlantWatered()`：第一次浇到（`WATER_PLANT`）转 `KEEP_WATERING` 并换提示；
    /// 之后再浇不重复刷同一条（原版只在那一次判状态）。
    /// </summary>
    private void _tutorial_on_water()
    {
        if (_save.tutorial_done || _save.tutorial_state != TUT_WATER_PLANT)
        {
            return;
        }
        _set_tut(TUT_KEEP_WATERING);
        _save_advice(LawnStrings.get("ADVICE_ZEN_GARDEN_KEEP_WATERING"), ADVICE_SECONDS_LONG);
        _save.save();
    }

    /// <summary>
    /// 原版 `ZenGarden::Update()`：`KEEP_WATERING` 期间只要有盆开始要肥料，
    /// 就把商店木牌放出来、提示「去商店」（`MESSAGE_STYLE_HINT_TALL_LONG`）。
    /// </summary>
    private void _tutorial_watch_fertilizer()
    {
        if (_save.tutorial_done || _save.tutorial_state != TUT_KEEP_WATERING)
        {
            return;
        }
        foreach (GardenPlant plant in _plants.Values)
        {
            if (IsInstanceValid(plant) && plant.get_need() == GardenDefs.Need.FERTILIZER)
            {
                _set_tut(TUT_VISIT_STORE);
                _save_advice(LawnStrings.get("ADVICE_ZEN_GARDEN_VISIT_STORE"), ADVICE_SECONDS_LONG, true);
                _refresh_top_buttons();
                _save.save();
                return;
            }
        }
    }

    /// <summary>
    /// 原版 `ZenGarden::DoFeedingTool()` 的教程分支（只在 `FERTILIZE_PLANTS` 且用的是肥料时）：
    /// 所有盆都离开幼苗 → `COMPLETED` + 「继续冒险」；否则肥料用光就再补 5 袋 + 「肥料不够」。
    /// 判定顺序与原版一致：先看全出苗，再看袋数。
    /// </summary>
    private void _tutorial_on_fertilizer()
    {
        if (_save.tutorial_done || _save.tutorial_state != TUT_FERTILIZE)
        {
            return;
        }
        if (_all_tutorial_plants_grown())
        {
            _tutorial_complete();
            return;
        }
        if (_save.get_tool_num(GardenDefs.Tool.FERTILIZER) <= 0)
        {
            _save.add_tool_num(GardenDefs.Tool.FERTILIZER, ZEN_TUTORIAL_FERTILIZER);
            _save_advice(LawnStrings.get("ADVICE_ZEN_GARDEN_NEED_MORE_FERTILIZER"), ADVICE_SECONDS_FAST, true);
            _refresh_toolbar();
            _save.save();
        }
    }

    /// <summary>原版 `AllPlantsHaveBeenFertilized()`：一盆幼苗都不剩（空园也算真，同原版空循环）</summary>
    private bool _all_tutorial_plants_grown()
    {
        var count = GardenDefs.get_cell_count(GardenDefs.Area.GREENHOUSE);
        for (var cell = 0; cell < count; cell++)
        {
            var data = _save.get_plant(GardenDefs.Area.GREENHOUSE, cell);
            if (data.Count == 0)
            {
                continue;
            }
            if (data.GetValueOrDefault("stage", 0).AsInt32() == (int)GardenDefs.Stage.SPROUT)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// 原版 `TUTORIAL_ZEN_GARDEN_COMPLETED`：提示「现在你只能做这些了」、主菜单石按钮出现并闪烁、
    /// 标签改成「继续」。`tutorial_done` 等玩家真点「继续」时才落（`_finish_tutorial_to_adventure`）。
    /// </summary>
    private void _tutorial_complete()
    {
        _set_tut(TUT_COMPLETED);
        _save_advice(LawnStrings.get("ADVICE_ZEN_GARDEN_CONTINUE_ADVENTURE"), ADVICE_SECONDS_FAST, true);
        _hide_tutorial_arrow();
        _refresh_top_buttons();
        _save.save();
        Log.Info("花园：教程完成（等玩家点「继续」回冒险）");
    }

    private string _plant_status_text(GardenPlant plant)
    {
        switch (plant.get_need())
        {
            case GardenDefs.Need.WATER:
                return $"{_species_display_name(new StringName(gd_str(plant.data.GetValueOrDefault("species", ""))))}想喝水了。";
            case GardenDefs.Need.FERTILIZER:
                return "它想要肥料。";
            case GardenDefs.Need.BUG_SPRAY:
                return "它有虫了，需要杀虫剂。";
            case GardenDefs.Need.PHONOGRAPH:
                return "它想听点音乐。";
            default:
                return "它现在很满足。";
        }
    }

    /// <summary>
    /// 提示条说一句（原版 `Board::DisplayAdvice(..., MESSAGE_STYLE_ZEN_GARDEN_LONG)`：
    /// 通栏半透明黑板 + 居中浅黄字，到时长自己收）。
    ///
    /// `tall = true` 走 `MESSAGE_STYLE_HINT_TALL_LONG` / `_FAST`：`y = 476`、高 100 的另一条样式，
    /// 教程的「去商店」「继续冒险」「肥料不够」三句用它；其余还是花园底条。
    /// </summary>
    private void _save_advice(string text, float seconds = ADVICE_SECONDS_LONG, bool tall = false)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }
        var rect = tall ? ADVICE_BAR_TALL : ADVICE_BAR;
        _advice_panel.Position = rect.Position;
        _advice_panel.Size = rect.Size;
        _advice_label.Position = rect.Position + new Vector2(12.0f, tall ? 0.0f : ADVICE_TEXT_LIFT);
        _advice_label.Size = rect.Size + new Vector2(-24.0f, 0.0f);
        _advice_label.Text = text;
        _advice_panel.Visible = true;
        _advice_label.Visible = true;
        _advice_left = seconds;
        _advice_pulse = 0.0f;
        _apply_advice_alpha();
    }

    /// <summary>
    /// 教程期按钮闪烁（原版 `Board::DrawTopRightUI()`：`VISIT_STORE` 闪商店、`COMPLETED` 闪主菜单，
    /// 都是 `GetFlashingColor(mMainCounter, 75)` —— 0.75 秒一个来回，灰度 55~255）。
    /// </summary>
    private void _tick_tutorial_flash(float delta)
    {
        _flash_clock += delta;
        var st = _save != null ? _save.tutorial_state : TUT_OFF;
        var done = _save == null || _save.tutorial_done;
        var flash_store = !done && st == TUT_VISIT_STORE;
        var flash_menu = !done && st == TUT_COMPLETED;
        _store_button.Modulate = flash_store ? _flashing_color() : Colors.White;
        if (_menu_button != null)
        {
            _menu_button.Modulate = flash_menu ? _flashing_color() : Colors.White;
        }
    }

    private Color _flashing_color()
    {
        var t = _flash_clock % 0.75f;
        var gray = Mathf.Clamp(55.0f + 200.0f * Mathf.Abs(0.375f - t) / 0.375f, 0.0f, 255.0f) / 255.0f;
        return new Color(gray, gray, gray, 1.0f);
    }

    /// <summary>`MessageWidget::Draw()` 的呼吸：`TodAnimateCurve(75, 0, counter % 75, 192, 255)`</summary>
    private void _apply_advice_alpha()
    {
        var t = (_advice_pulse % TutorialAdvice.PULSE_SECONDS) / TutorialAdvice.PULSE_SECONDS;
        var bounce = 1.0f - Mathf.Abs(2.0f * t - 1.0f);
        var warped = 2.0f * bounce - bounce * bounce;
        var alpha = Mathf.Lerp(TutorialAdvice.ALPHA_MIN, TutorialAdvice.ALPHA_MAX, warped) / 255.0f;
        var color = _advice_label.Modulate;
        color.A = alpha;
        _advice_label.Modulate = color;
    }

    private void _tick_advice(float delta)
    {
        if (_advice_left > 0.0f)
        {
            _advice_left -= delta;
            if (_advice_left <= 0.0f)
            {
                _advice_panel.Visible = false;
                _advice_label.Visible = false;
                return;
            }
        }
        if (!_advice_label.Visible)
        {
            return;
        }
        _advice_pulse += delta;
        _apply_advice_alpha();
    }

    //endregion

    //region 弹窗

    private void _build_dialog()
    {
        _dialog = new Control
        {
            Name = "GardenDialog",
            Size = new Vector2(800, 600),
            MouseFilter = MouseFilterEnum.Stop,
            ZIndex = 300,
            Visible = false,
        };
        _ui.AddChild(_dialog);

        _dialog_dim = new ColorRect
        {
            Color = new Color(0, 0, 0, 0.45f),
            Size = new Vector2(800, 600),
            MouseFilter = MouseFilterEnum.Stop,
        };
        _dialog.AddChild(_dialog_dim);

        var frame = new TextureRect
        {
            Texture = AssetRegistry.get_texture(DIALOG_BG),
            Position = new Vector2(238.5f, 145.0f),
            Size = new Vector2(323, 310),
            MouseFilter = MouseFilterEnum.Stop,
            Name = "Frame",
        };
        _dialog.AddChild(frame);

        _dialog_title = _make_label(frame, new Vector2(30, 16), new Vector2(263, 34), 18, new Color(1.0f, 0.93f, 0.45f));
        _dialog_body = _make_label(frame, new Vector2(34, 56), new Vector2(255, 188), 16, new Color(0.96f, 0.94f, 0.82f));
        _dialog_body.AutowrapMode = TextServer.AutowrapMode.WordSmart;

        _dialog_ok = _make_dialog_button(frame, new Vector2(101, 258), "确定");
        _dialog_ok.Pressed += _close_dialog;
        _dialog_yes = _make_dialog_button(frame, new Vector2(24, 258), "是");
        _dialog_yes.Pressed += _on_dialog_yes;
        _dialog_no = _make_dialog_button(frame, new Vector2(178, 258), "否");
        _dialog_no.Pressed += _close_dialog;
    }

    private TextureButton _make_dialog_button(Control parent, Vector2 pos, string text)
    {
        var button = new TextureButton
        {
            TextureNormal = AssetRegistry.get_texture(BUTTON_BG),
            Position = pos,
            Size = new Vector2(120, 40),
            FocusMode = FocusModeEnum.None,
        };
        parent.AddChild(button);
        var label = _make_label(button, Vector2.Zero, button.Size, 18, new Color(0.15f, 0.42f, 0.12f));
        label.Text = text;
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.VerticalAlignment = VerticalAlignment.Center;
        return button;
    }

    private void _show_confirm(string title, string body, Action on_yes)
    {
        _dialog_title.Text = title;
        _dialog_body.Text = body;
        _dialog_ok.Visible = false;
        _dialog_yes.Visible = true;
        _dialog_no.Visible = true;
        _dialog_yes_action = on_yes;
        _dialog.Visible = true;
    }

    private void _on_dialog_yes()
    {
        var action = _dialog_yes_action;
        _dialog_yes_action = null;
        _close_dialog();
        action?.Invoke();
    }

    private void _close_dialog()
    {
        _dialog.Visible = false;
    }

    //endregion

    //region 小件

    private Label _make_label(Control parent, Vector2 pos, Vector2 size, int font_size, Color color)
    {
        var label = new Label
        {
            Position = pos,
            Size = size,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        label.AddThemeFontOverride("font", AssetRegistry.get_font(UI_FONT));
        label.AddThemeFontSizeOverride("font_size", font_size);
        label.AddThemeColorOverride("font_color", color);
        label.AddThemeColorOverride("font_outline_color", new Color(0.05f, 0.05f, 0.05f));
        label.AddThemeConstantOverride("outline_size", 4);
        parent.AddChild(label);
        return label;
    }

    private void _play_sfx(string path)
    {
        SoundManager.Instance.play_sfx_with_pool(AssetRegistry.get_audio(path));
    }

    /// <summary>等价 GDScript `str(value)`：字符串 / StringName 原样，其余走 Variant 的文本形式</summary>
    private static string gd_str(Variant value)
    {
        if (value.VariantType == Variant.Type.Nil)
        {
            return "";
        }
        if (value.VariantType == Variant.Type.String || value.VariantType == Variant.Type.StringName)
        {
            return value.AsString();
        }
        return value.ToString();
    }

    //endregion
}
