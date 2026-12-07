using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 战斗 HUD（原版 `Board` 上那一圈常驻 UI）：卡槽 + 铲子 + 菜单 + 波次进度条 + 大字提示。
///
/// **一个独立场景**（`src/battle/hud/battle_hud.tscn`），不再散在战斗场景里拼 Label。
/// 内部所有坐标都是原版 800x600 棋盘坐标，`Board` 这个容器由宿主用
/// `place_at(origin)` 摆到底图左上角（800x600 底图在 1066x600 视口里是 (133, 0)）。
///
/// 逐元素照原版 `Board::Draw*` / `SeedPacket.cpp`：
///   · 卡槽 `SeedBank.png` 446x87 在 (0,0)；卡片 y=8；卡槽 &gt; 6 时右端延长
///     （`Board::GetSeedBankExtraWidth()`，见 `SeedBankWidget`）；
///   · 铲子 `ShovelBank.png` 70x72 在 (456 + extra, 0)（`Board::GetShovelButtonRect()`），
///     底板上叠 `Shovel_hi_res.png` 0.5 倍画在 (+5, +5)（`Board::DrawShovel()`）；
///     拿起铲子时这块图标不画、改由光标带着走（`CursorObject` 落点 = 鼠标 - (25, 35)，
///     里面再 0.5 倍画在 (22, -22)，合起来铲子左上角 = 鼠标 + (-3, -57)）；
///   · 菜单按钮木牌三段 `button_left/middle/right` 总宽 117、高 46，在 (681, -10)
///     （`Board::Board()` 的 `mMenuButton-&gt;Resize(681, -10, 117, 46)`，`mDrawStoneButton`）；
///     按下时三段与文字整体 +1 像素、换 down 那一组图；
///   · 波次进度条 `FlagMeter.png` 在 (600, 575)：底帧 (0,0,158,27)，进度帧 (0,27,158,27)，
///     进度段右端固定、往左长 0~143；每 10 波画一面旗（`FlagMeterParts.png` 三帧：
///     僵尸头 / 杆 / 旗，画在进度段**之上**），插旗那一波旗子按 `FLAG_RAISE_TIME` 100 tick
///     从 0 升到 14 像素（`Board::DrawProgressMeter()` 的 `aHeight`）；「关卡进度」小牌子
///     `FlagMeterLevelProgress.png` 在 (638, 589)；第一波发出来之前整条不画
///     （`Board::DrawProgressMeter()` / `HasProgressMeter()`）；
///     进度段的**长度**由宿主给（`set_meter_ratio()`，源头是 `BattleFlow.get_meter_progress()`：
///     连续刻度，见 `Board::UpdateProgressMeter()`）；
///   · 右下角关卡名 `DrawLevel()`：`FONT_HOUSEOFTERROR16`、色 (224,187,98)、右对齐到 x=593、
///     基线 y=595（有进度条时；没有时右对齐到 780），画在 `TopHudLayer`；
///   · 「一大群僵尸即将来袭」`APPROACHING.png` 图心对齐原版红字那条带（基线 330），
///     在旗帜波**之前** 7.5 秒就出现（`MESSAGE_STYLE_HUGE_WAVE`）；最后一波 `FinalWave.png`
///     按 `REANIM_FINAL_WAVE` 的关键帧从 3.905 倍缩到 1 倍、图心落 (220, 290)，2.17 秒后收。
///     两张图挂场景自己的 `TopHudLayer`（CanvasLayer 9），见下。
///
/// 层：本 HUD 挂在 `HudLayer`(-1)，与卡槽栏同层——原版卡槽 / 铲子 / 菜单木牌确实画在
/// `RENDER_LAYER_UI_BOTTOM`(100000)，比草坪 / 植物 / 僵尸（200000~307000）**低**，所以那几件留在
/// `Board` 下不动。进度条 / 钱库 / 大字不一样：原版分别在 `RENDER_LAYER_UI_TOP`(700000) /
/// `RENDER_LAYER_COIN_BANK`(600000)，压在草坪之上、让给 `CursorObject`，所以它们挪进场景自己的
/// `TopHudLayer`（CanvasLayer 9，见下）。`z_index` 只在同一 CanvasLayer 内比较，跨层只看 `layer`。
///
/// 本类只做表现与点击：卡槽状态在 `SeedBank`（`src/core/card/seed_bank.gd`），
/// 波次状态在 `BattleFlow`，宿主每帧/每波把值写进来。种植 / 出怪还没接，
/// 所以铲子只切「拿在手上」的光标（见 `docs/模块/卡槽.md`）。
///
/// 草坪上不画任何自造文字：原版战斗画面只有卡槽阳光 / 卡片价 / 菜单木牌字，
/// 波次与「一大群僵尸即将来袭」走 `APPROACHING.png` / `FinalWave.png` 图片。
///
/// 移植自 `src/battle/hud/battle_hud.gd`（`extends Control`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleHud : Control
{
	/// <summary>
	/// 卡槽拿起一张卡（index, card）
	/// </summary>
	[Signal]
	public delegate void packet_selectedEventHandler(int index, CardDef card);

	/// <summary>
	/// 放下手里的卡
	/// </summary>
	[Signal]
	public delegate void packet_deselectedEventHandler();

	/// <summary>
	/// 点了一张现在不能用的卡（原因已拼好）
	/// </summary>
	[Signal]
	public delegate void packet_rejectedEventHandler(int index, string reason);

	/// <summary>
	/// 点了右上角的菜单按钮（暂停菜单由宿主弹）
	/// </summary>
	[Signal]
	public delegate void menu_pressedEventHandler();

	/// <summary>
	/// 铲子状态变了（true = 拿在手上）
	/// </summary>
	[Signal]
	public delegate void shovel_toggledEventHandler(bool held);

	/// <summary>
	/// 原版棋盘尺寸（`BOARD_WIDTH` / `BOARD_HEIGHT`）
	/// </summary>
	public static readonly Vector2 BOARD_SIZE = new Vector2(800.0f, 600.0f);

	/// <summary>
	/// 卡槽栏场景
	/// </summary>
	public const string SEED_BANK_SCENE = "res://src/battle/card/seed_bank_ui.tscn";

	/// <summary>
	/// 铲子底板贴图；按钮上的图标与跟手光标用同一张 `Shovel_hi_res.png`（`IMAGE_SHOVEL_HI_RES`，
	/// 见 `Board::DrawShovel()` 与 `CursorObject::Draw()`），不是低清 `Shovel.png`。
	/// </summary>
	public const string SHOVEL_BANK_TEXTURE = "res://pak/images/ShovelBank.png";

	/// <summary>
	/// 菜单木牌三段（按下态另有一组）
	/// </summary>
	public static readonly Godot.Collections.Array<string> MENU_NORMAL_TEXTURES = new Godot.Collections.Array<string>
	{
		"res://pak/images/button_left.png",
		"res://pak/images/button_middle.png",
		"res://pak/images/button_right.png",
	};

	public static readonly Godot.Collections.Array<string> MENU_DOWN_TEXTURES = new Godot.Collections.Array<string>
	{
		"res://pak/images/button_down_left.png",
		"res://pak/images/button_down_middle.png",
		"res://pak/images/button_down_right.png",
	};

	/// <summary>
	/// 木牌三段宽（36 + 46 + 35 = 117，正好原版菜单按钮宽）
	/// </summary>
	public static readonly Godot.Collections.Array<float> MENU_SEGMENT_WIDTHS = new Godot.Collections.Array<float> { 36.0f, 46.0f, 35.0f };

	/// <summary>
	/// 按下时图与字整体右移 / 下移 1 像素（原版 `DrawStoneButton()` 的 `aImageX++` / `aFontX++`）
	/// </summary>
	public static readonly Vector2 MENU_PRESS_OFFSET = new Vector2(1.0f, 1.0f);

	/// <summary>
	/// 木牌文字色：原版 `FONT_DWARVENTODCRAFT18GREENINSET`（绿字 + 深绿内嵌边），
	/// 悬停换 `...18BRIGHTGREENINSET`；这里与 `PvzStoneButton` 的石按钮取同一组色
	/// </summary>
	public static readonly Color MENU_TEXT_COLOR = new Color(0.62f, 1.0f, 0.5f, 1.0f);

	public static readonly Color MENU_TEXT_HOVER = new Color(0.82f, 1.0f, 0.62f, 1.0f);

	/// <summary>
	/// 铲子底板位置（`GetShovelButtonRect()` 的 x；y 跟卡槽的 0）
	/// </summary>
	public const float SHOVEL_BANK_X = 456.0f;

	/// <summary>
	/// 铲子图标在底板上的落点与缩放（原版 `DrawShovel()`：`TodDrawImageScaledF(IMAGE_SHOVEL_HI_RES, x + 5, y + 5, 0.5, 0.5)`）
	/// </summary>
	public static readonly Vector2 SHOVEL_ICON_OFFSET = new Vector2(5.0f, 5.0f);

	public const float SHOVEL_ICON_SCALE = 0.5f;

	/// <summary>
	/// 光标子件（原版 `CursorObject`）自身相对鼠标的落点：`CursorObject::Update()`
	/// 里 `mX = 鼠标X - 25`、`mY = 鼠标Y - 35`（贴图画在这个小控件里，不是直接贴鼠标）
	/// </summary>
	public static readonly Vector2 CURSOR_OBJECT_OFFSET = new Vector2(-25.0f, -35.0f);

	/// <summary>
	/// 铲子在光标子件里的落点（`CursorObject::Draw()`：
	/// `TodDrawImageScaledF(IMAGE_SHOVEL_HI_RES, 22, -22, 0.5, 0.5)`，pos 是左上角）
	/// </summary>
	public static readonly Vector2 SHOVEL_CURSOR_LOCAL = new Vector2(22.0f, -22.0f);

	/// <summary>
	/// 铲子光标（左上角）相对鼠标的偏移 = 光标子件偏移 + 子件内落点 = (-3, -57)
	/// </summary>
	public static readonly Vector2 SHOVEL_CURSOR_OFFSET = CURSOR_OBJECT_OFFSET + SHOVEL_CURSOR_LOCAL;

	/// <summary>
	/// 进度条底板在图集里的帧高（原版上下两帧各 27 高）
	/// </summary>
	public const float METER_FRAME_HEIGHT = 27.0f;

	/// <summary>
	/// 进度段最大长度（原版 `aClipWidth` 上限 143）
	/// </summary>
	public const float METER_FILL_MAX = 143.0f;

	/// <summary>
	/// 进度段右端 x（原版 `aCelWidth - aClipWidth + 593` 的右端 = 600 内 151）
	/// </summary>
	public const float METER_FILL_RIGHT = 151.0f;

	/// <summary>
	/// 僵尸头可走的最右 / 最左 x（原版 `158 - headProgress + 580`，相对底板 -22）
	/// </summary>
	public const float METER_HEAD_RIGHT = 138.0f;

	public const float METER_HEAD_LEFT = 3.0f;

	/// <summary>
	/// 旗帜可走的最右 / 最左 x（原版 `aFlagsPosEnd = 590 + 158` → 148、`606` → 6）
	/// </summary>
	public const float METER_FLAG_RIGHT = 148.0f;

	public const float METER_FLAG_LEFT = 6.0f;

	/// <summary>
	/// 旗帜升起的高度（原版 `aHeight = 14`）
	/// </summary>
	public const float FLAG_RAISE = 14.0f;

	/// <summary>
	/// 每几波插一面旗（原版 `GetNumWavesPerFlag()`，冒险模式 10）
	/// </summary>
	public const int WAVES_PER_FLAG = 10;

	/// <summary>
	/// 插旗那一波旗子升起用多久（原版 `FLAG_RAISE_TIME` = 100 tick）
	/// </summary>
	public const float FLAG_RAISE_SECONDS = 1.0f;

	/// <summary>
	/// 「一大群僵尸即将来袭」的显示时长（原版 `MessageWidget` 的 750 tick = 7.5 秒）
	/// </summary>
	public const float HUGE_WAVE_WARNING_TIME = 7.5f;

	/// <summary>
	/// 大字入场的时长（原版逐字 reanim 走完约 0.25 秒，这里整图走同一段）
	/// </summary>
	public const float BANNER_INTRO_SECONDS = 0.25f;

	/// <summary>
	/// 大字结尾滑出的时长（原版 `mSlideOffTime = 字长 + 100` tick，中文整图按 1 秒）
	/// </summary>
	public const float BANNER_OUTRO_SECONDS = 1.0f;

	/// <summary>
	/// 最后一波的存活时长（原版 reanim 第 26 帧 alpha 归零：26 / 12fps ≈ 2.17 秒）
	/// </summary>
	public const float FINAL_WAVE_TIME = 2.17f;

	/// <summary>
	/// `REANIM_FINAL_WAVE` 的动画原点（原版 `AddReanimation(0, 30, ...)`）
	/// </summary>
	public static readonly Vector2 FINAL_WAVE_ORIGIN = new Vector2(0.0f, 30.0f);

	/// <summary>
	/// `REANIM_FINAL_WAVE` 的逐帧变换（x / y 是**图心**相对原点的偏移，s 是缩放，a 是 alpha；12fps）
	/// </summary>
	public static readonly Godot.Collections.Array<GodotDictionary> FINAL_WAVE_FRAMES = new Godot.Collections.Array<GodotDictionary>
	{
		new GodotDictionary
		{
			{ (Variant)"x", (Variant)(-302.7f) },
			{ (Variant)"y", (Variant)144.0f },
			{ (Variant)"s", (Variant)3.905f },
			{ (Variant)"a", (Variant)0.0f },
		},
		new GodotDictionary
		{
			{ (Variant)"x", (Variant)(-270.4f) },
			{ (Variant)"y", (Variant)151.2f },
			{ (Variant)"s", (Variant)3.727f },
			{ (Variant)"a", (Variant)0.13f },
		},
		new GodotDictionary
		{
			{ (Variant)"x", (Variant)(-235.2f) },
			{ (Variant)"y", (Variant)159.0f },
			{ (Variant)"s", (Variant)3.531f },
			{ (Variant)"a", (Variant)0.25f },
		},
		new GodotDictionary
		{
			{ (Variant)"x", (Variant)(-196.1f) },
			{ (Variant)"y", (Variant)167.7f },
			{ (Variant)"s", (Variant)3.314f },
			{ (Variant)"a", (Variant)0.38f },
		},
		new GodotDictionary
		{
			{ (Variant)"x", (Variant)(-151.3f) },
			{ (Variant)"y", (Variant)177.6f },
			{ (Variant)"s", (Variant)3.065f },
			{ (Variant)"a", (Variant)0.5f },
		},
		new GodotDictionary
		{
			{ (Variant)"x", (Variant)(-98.2f) },
			{ (Variant)"y", (Variant)189.4f },
			{ (Variant)"s", (Variant)2.77f },
			{ (Variant)"a", (Variant)0.63f },
		},
		new GodotDictionary
		{
			{ (Variant)"x", (Variant)(-31.4f) },
			{ (Variant)"y", (Variant)204.3f },
			{ (Variant)"s", (Variant)2.398f },
			{ (Variant)"a", (Variant)0.75f },
		},
		new GodotDictionary
		{
			{ (Variant)"x", (Variant)60.8f },
			{ (Variant)"y", (Variant)224.7f },
			{ (Variant)"s", (Variant)1.885f },
			{ (Variant)"a", (Variant)0.88f },
		},
		new GodotDictionary
		{
			{ (Variant)"x", (Variant)220.1f },
			{ (Variant)"y", (Variant)260.1f },
			{ (Variant)"s", (Variant)1.0f },
			{ (Variant)"a", (Variant)1.0f },
		},
	};

	/// <summary>
	/// 上面那张表的帧间隔（reanim 12fps）
	/// </summary>
	public const float FINAL_WAVE_FRAME_TIME = (1.0f / 12.0f);

	/// <summary>
	/// 关卡名文字色：原版 `Color(224, 187, 98)`
	/// </summary>
	public static readonly Color LEVEL_TEXT_COLOR = new Color(0.878f, 0.733f, 0.384f, 1.0f);

	/// <summary>
	/// 关卡名基线（原版 `DrawLevel()` 的 `aPosY = 595`）
	/// </summary>
	public const float LEVEL_TEXT_BASELINE = 595.0f;

	/// <summary>
	/// 关卡名右端：有进度条时原版把 `aPosX` 从 780 挪到 593
	/// </summary>
	public const float LEVEL_TEXT_RIGHT = 593.0f;

	public const float LEVEL_TEXT_RIGHT_NO_METER = 780.0f;

	/// <summary>
	/// 铲子教学期图标闪灰的周期（原版 `GetFlashingColor(mMainCounter, 75)`）
	/// </summary>
	public const int SHOVEL_FLASH_TICKS = 75;

	/// <summary>
	/// 钱库在戴夫说话时的 x（原版 `DrawUICoinBank()`：`450 - mX`，mX 为 0 时就是 450）
	/// </summary>
	public const float COIN_BANK_DAVE_X = 450.0f;

	/// <summary>
	/// 卡槽栏出现 / 收起的滑入时长（原版 `TimeSeedBankOnStart` → `TimeSeedBankOnEnd`
	/// 4000 → 4250 tick = 0.25 秒，`CalcPosition()` 走 `CURVE_EASE_IN_OUT`）
	/// </summary>
	public const float SEED_BANK_SLIDE_TIME = 0.25f;

	/// <summary>
	/// 卡槽栏收起时的 y：整条底板正好藏到屏幕上沿外（原版 `CutScene::StartLevelIntro()`：
	/// `mSeedBank-&gt;Move(SEED_BANK_OFFSET_X, -IMAGE_SEEDBANK-&gt;GetHeight() + WIDESCREEN_OFFSETY)`）
	/// </summary>
	public const float SEED_BANK_HIDDEN_Y = -87.0f;

	/// <summary>
	/// 钱库（左下角 `coinbank.png` 128x31 在 `(57, 599 - 31)`，原版 `Board::DrawUICoinBank()`）
	/// </summary>
	public const float COIN_BANK_X = 57.0f;

	/// <summary>
	/// 原版 `DrawUICoinBank()` 画在 `(57, 599 - 31)`，底边贴 599
	/// </summary>
	public const float COIN_BANK_BOTTOM = 599.0f;

	/// <summary>
	/// 原版 `ShowCoinBank()` 默认亮 1000 tick = 10 秒，最后 15 tick（0.15 秒）淡出
	/// </summary>
	public const float COIN_BANK_SHOW_SECONDS = 10.0f;

	public const float COIN_BANK_FADE_SECONDS = 0.15f;

	/// <summary>
	/// 钱数文字色：原版 `Color(180, 255, 90)`，右端对齐 `x + 116`、基线 `y + 24`
	/// </summary>
	public static readonly Color COIN_BANK_TEXT_COLOR = new Color(0.706f, 1.0f, 0.353f, 1.0f);

	/// <summary>
	/// 逻辑卡槽（阳光 / 冷却 / 选中的卡）
	/// </summary>
	private SeedBank _bank = null;

	/// <summary>
	/// 卡槽栏控件（运行时从 `seed_bank_ui.tscn` 实例化）
	/// </summary>
	private SeedBankWidget _seed_bank_ui = null;

	/// <summary>
	/// 已建好的旗帜（{pole, flag, wave}）
	/// </summary>
	private Godot.Collections.Array<GodotDictionary> _flags = new Godot.Collections.Array<GodotDictionary> {  };

	/// <summary>
	/// 当前波次 / 总波数（进度条用）
	/// </summary>
	private int _wave = 0;

	private int _wave_total = 0;

	/// <summary>
	/// 进度段占整条的比例（0~1；由宿主每帧写，源头是 `BattleFlow.get_meter_progress()`）
	/// </summary>
	private float _meter_ratio = 0.0f;

	/// <summary>
	/// 波次标记变化时才重建旗帜（避免每帧 free / new）
	/// </summary>
	private int _flags_built_for = 0;

	/// <summary>
	/// 进度条是否允许出现（宿主给；原版 `HasProgressMeter()`：第一波发出来之前不画）
	/// </summary>
	private bool _progress_enabled = false;

	/// <summary>
	/// 没有波次也要显示进度条（拉霸：条画的是阳光进度）
	/// </summary>
	private bool _progress_forced = false;

	/// <summary>
	/// 本关进度条画不画旗（宿主给；原版 `ProgressMeterHasFlags()`，1-1 首周目不画）
	/// </summary>
	private bool _flags_enabled = true;

	/// <summary>
	/// 大字（来袭 / 最后一波）的补间，出场时要先掐掉
	/// </summary>
	private Tween _banner_tween = null;

	private Tween _final_wave_tween = null;

	/// <summary>
	/// 两张大字各自在场景里的基准位置（入场 / 出场动画从这儿加减）
	/// </summary>
	private Vector2 _approach_base = Vector2.Zero;

	private Vector2 _final_wave_base = Vector2.Zero;

	/// <summary>
	/// 大字入场动作随机（原版 `Rand() % 3` 挑 FADE_ON / SLIDE_ON / SLIDE_DOWN）
	/// </summary>
	private RandomNumberGenerator _rng;

	/// <summary>
	/// 铲子教学期图标闪灰（原版 `mChallenge-&gt;mChallengeState == 15` 那一段）
	/// </summary>
	private bool _shovel_flashing = false;

	private float _flash_seconds = 0.0f;

	/// <summary>
	/// 戴夫在说话（钱库改画到右侧，原版 `DrawUICoinBank()` 的 `aPosX = 450 - mX`）
	/// </summary>
	private bool _dave_talking = false;

	/// <summary>
	/// 关卡名复用的字体度量（`_ready` 里取一次，见 `_layout_level_label()`）
	/// </summary>
	private Font _level_font = null;

	private int _level_font_size = 16;

	/// <summary>
	/// 铲子是否拿在手上
	/// </summary>
	private bool _shovel_held = false;

	/// <summary>
	/// 铲子是否已解锁（通关 1-4 之前原版不画这块按钮；由宿主进关时给）
	/// </summary>
	private bool _shovel_enabled = true;

	/// <summary>
	/// 选卡界面是否占着卡槽位置（期间卡片与铲子都不画）
	/// </summary>
	private bool _chooser_mode = false;

	/// <summary>
	/// 失败过场是否在进行（原版 `CutScene::StartZombiesWon()`：只收菜单木牌与铲子，卡槽照画）
	/// </summary>
	private bool _zombies_won_mode = false;

	/// <summary>
	/// 卡槽栏是否已经落到屏幕上（原版过场里它一直在屏幕上方，见 `introduce_seed_bank()`）
	/// </summary>
	private bool _seed_bank_revealed = false;

	/// <summary>
	/// 卡槽栏没落下时也单独画铲子（1-5 首周目铲子教学：教完才把传送带放下来）
	/// </summary>
	private bool _shovel_independent = false;

	/// <summary>
	/// 卡槽栏落下的补间（重复调用时先掐掉旧的）
	/// </summary>
	private Tween _seed_bank_tween = null;

	/// <summary>
	/// 木牌三段 / 文字的原始位置（按下态整体 +1 像素，抬起要还原）
	/// </summary>
	private Godot.Collections.Array<Vector2> _menu_base_positions = new Godot.Collections.Array<Vector2> {  };

	private Vector2 _menu_label_base = Vector2.Zero;

	/// <summary>
	/// 钱库还剩多少 tick 要亮（原版 `mCoinBankFadeCount`；&lt;= 0 不画）
	/// </summary>
	private float _coin_bank_left = 0.0f;

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:256");
	}

	#region 装配

	/// <summary>
	/// 建卡槽栏并把卡槽宽度告诉铲子（铲子位置 = 456 + 卡槽延长宽）
	///
	/// 选卡完成后会用玩家选出的卡组重调一次（`SeedBank` 换内容），所以旧的卡槽栏要先摘掉，
	/// 不能叠加两份。
	/// </summary>
	public bool setup(SeedBank bank)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:298");
	}

	/// <summary>
	/// 选卡界面打开 / 关闭：卡片 / 铲子 / 菜单木牌都由选卡界面自己画在同一批位置上，
	/// HUD 这边先藏起来（原版过场 `CutScene::StartLevelIntro()`：`mShowShovel = false`、
	/// Board 的 `mMenuButton-&gt;mBtnNoDraw = true`；底板与阳光数仍留在屏幕上）
	/// </summary>
	public void set_chooser_mode(bool active)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:332");
	}

	/// <summary>
	/// 失败过场（原版 `CutScene::StartZombiesWon()`）：`mMenuButton-&gt;mBtnNoDraw = true`、
	/// `mShowShovel = false`，卡槽与阳光数照画 —— 与选卡那种「卡片一起收」不同
	/// </summary>
	public void set_zombies_won_mode(bool active)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:339");
	}

	/// <summary>
	/// 把「选卡界面占屏」这一状态贴到卡槽卡片 / 铲子 / 菜单木牌上
	/// </summary>
	public void _apply_chooser_state()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:347");
	}

	/// <summary>
	/// 摆到棋盘位置：HUD 内部一律用原版 800x600 坐标，这里只给底图左上角
	///
	/// `TopHudLayer` 是 CanvasLayer，不受 `Board` 那个 Control 的平移影响，得单独挪同样的距离
	/// （层内坐标仍是原版 800x600，与 `Board` 下的兄弟节点是同一套值）。
	/// </summary>
	public void place_at(Vector2 origin)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:359");
	}

	#endregion

	#region 卡槽转发

	public SeedBankWidget get_seed_bank_widget()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:366");
	}

	/// <summary>
	/// 教程指着某张卡：那张卡按原版 `GetFlashingColor()` 刷灰度；传空 = 全部不闪
	/// </summary>
	public void set_tutorial_flash(StringName plant_id)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:371");
	}

	/// <summary>
	/// 某张植物卡在屏幕上的矩形（教程箭头摆位用）；没有这张卡返回空矩形
	/// </summary>
	public Rect2 get_card_rect(StringName plant_id)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:377");
	}

	/// <summary>
	/// 键盘选第 [param index] 槽（0 起，默认键 1~0）：与点卡同一条路。
	///
	/// 选卡界面占着卡槽、或卡槽还藏在屏幕上方时不响应（那两段时间卡片本来就不在画面上）。
	/// </summary>
	public void activate_packet(int index)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:386");
	}

	/// <summary>
	/// 卡槽条整块在**视口坐标**里的矩形；还没建返回空矩形
	/// 阳光判定「这一下点击算卡槽的」（原版 `Board::MouseHitTest()` 里 `mSeedBank-&gt;MouseHitTest()`
	/// 排在 Coin 之前，整条木条都算卡槽区，不只是卡片本身）。
	///
	/// 必须用 `get_global_transform_with_canvas()` 而不是 `get_global_rect()`：本栏在 `HudLayer`，
	/// 阳光在 `SunLayer`，各自画布层在拉伸（800x600 → 1066 视口）后不是同一套坐标；
	/// 两边都换算到视口坐标才能直接比较。
	/// </summary>
	public Rect2 get_seed_bank_rect()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:400");
	}

	/// <summary>
	/// 铲子按钮在**视口坐标**里的矩形（1-5 铲子教学箭头摆位用）；没解锁 / 没建返回空矩形
	///
	/// 与 `get_seed_bank_rect()` 同一套换算：箭头在 `UILayer`，铲子在 `HudLayer`，
	/// 两边都先换成视口坐标再比较。
	/// </summary>
	public Rect2 get_shovel_rect()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:411");
	}

	/// <summary>
	/// 暴雨夜黑幕要**留洞**的 UI 矩形（视口坐标）：卡槽条 / 铲子按钮 / 菜单木牌
	///
	/// 原版是黑幕铺满整屏后由 `DrawUIBottom()` / `DrawTopRightUI()` 把 UI 补画一遍；
	/// 本作这三件在 `HudLayer`(-1)（黑幕下面），所以由黑幕反过来在它们身上不画。
	/// 每帧现取（`StormWeather` 每帧调），窗口缩放后跟着 `place_at()` 的位置走。
	/// </summary>
	public Godot.Collections.Array<Rect2> get_storm_blackout_rects()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:425");
	}

	/// <summary>
	/// 卡槽栏整条藏到屏幕上沿外（原版 `CutScene::StartLevelIntro()`：底板 / 阳光数 / 卡片一起藏）
	/// </summary>
	public void hide_seed_bank()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:440");
	}

	/// <summary>
	/// 卡槽栏从屏幕上方落到 (0,0)（原版 `CutScene::AnimateBoard()` 的 `TimeSeedBankOnStart ~ End`：
	/// 250 tick、`CURVE_EASE_IN_OUT`；固定卡组关卡这一拍整体后移到草皮铺完、开打之前）
	/// </summary>
	public void introduce_seed_bank()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:449");
	}

	/// <summary>
	/// 卡槽栏是否已经落到位（宿主据此决定要不要再放一次）
	/// </summary>
	public bool is_seed_bank_revealed()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:466");
	}

	/// <summary>
	/// 僵尸迷阵：单独显隐一张卡（第一次配对后才露出升级 / 刷新；有弹坑才露填坑）
	/// </summary>
	public void set_packet_visible(int index, bool value)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:471");
	}

	/// <summary>
	/// 僵尸迷阵：把一张卡换成专用卡面（刷新盘面 / 填补弹坑）
	/// </summary>
	public void set_packet_face(int index, string texture_path)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:477");
	}

	public void _kill_seed_bank_tween()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:482");
	}

	public void _on_packet_selected(int index, CardDef card)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:488");
	}

	#endregion

	#region 进度条（原版 `Board::DrawProgressMeter`）

	/// <summary>
	/// 僵王模式（5-10）：进度条变血条，常显、不画僵尸头与旗帜
	/// </summary>
	private bool _boss_mode = false;

	/// <summary>
	/// 僵王血条填充比（原版 `Board::UpdateProgressMeter()`：`150 * (max - cur) / max`，
	/// 所以是**从空往右涨**的「已打掉多少」，满格 = 僵王已倒地）
	/// </summary>
	private float _boss_ratio = 0.0f;

	/// <summary>
	/// 切成僵王血条（进关时由宿主按 `is_final_boss` 给）
	///
	/// 原版 `DrawProgressMeter()` 在 `IsFinalBossLevel()` 时只画底帧 + 进度段 + 关卡进度小牌，
	/// 不画僵尸头与旗帜，**也不改颜色**；长度由 `UpdateProgressMeter()` 的僵王分支给
	/// （`150 * (maxHealth - currHealth) / maxHealth`，见 `set_boss_health()`）。
	/// </summary>
	public void set_boss_mode(bool active)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:506");
	}

	/// <summary>
	/// 刷僵王血条（宿主每 `HUD_REFRESH_INTERVAL` 调一次）
	///
	/// 原版是「打掉多少涨多少」：满血时 0 格、倒地时满格，所以比例取反
	/// </summary>
	public void set_boss_health(int current, int maximum)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:523");
	}

	/// <summary>
	/// 每波写一次：进度段长度 + 僵尸头位置 + 旗帜升降
	/// </summary>
	public void set_wave(int wave, int total)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:537");
	}

	/// <summary>
	/// 写进度段长度（0~1；宿主每帧喂 `BattleFlow.get_meter_progress()`）
	///
	/// 原版进度段是**连续**长的：倒计时在走、本波僵尸在掉血，条就一点点往左爬，
	/// 不是发一波跳一格。跳格由流程给刻度（见 `BattleFlow._step_meter()`），这里只负责画。
	/// </summary>
	public void set_meter_ratio(float ratio)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:552");
	}

	/// <summary>
	/// 本关进度条画不画旗（宿主按 `BattleFlow.progress_meter_has_flags()` 给；1-1 首周目没有）
	/// </summary>
	public void set_flags_enabled(bool enabled)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:562");
	}

	/// <summary>
	/// 进度条整体显隐（原版 `HasProgressMeter()`：没有波次的模式不画）
	/// </summary>
	public void set_progress_visible(bool value)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:571");
	}

	/// <summary>
	/// 没有波次也要把进度条摆出来（拉霸：进度条画的是「已收集阳光 / 2000」，第一波之前就该在）
	/// </summary>
	public void set_progress_forced(bool forced)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:579");
	}

	/// <summary>
	/// 原版 `HasProgressMeter()` 还要求 `mProgressMeterWidth != 0`：第一波出来之前整条不画
	/// </summary>
	public void _sync_progress_visible()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:587");
	}

	public void _refresh_progress()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:592");
	}

	/// <summary>
	/// 旗帜高度照原版：插旗那一波按 `FLAG_RAISE_TIME` 从 0 升到 14（`aHeight`），过了就停在 14
	/// </summary>
	public void _apply_flag_heights()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:608");
	}

	/// <summary>
	/// 按总波数重建旗帜：第 10/20/30… 波各一面，位置照原版线性插值
	/// </summary>
	public void _rebuild_flags()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:617");
	}

	public TextureRect _make_flag_part(Texture2D texture, int cel, Vector2 pos)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:640");
	}

	/// <summary>
	/// 右下角关卡名（原版 `Board::DrawLevel()`）
	///
	/// 文字、字体色、基线都在原版那三行里：`FONT_HOUSEOFTERROR16`、`Color(224, 187, 98)`、
	/// 右对齐到 `aPosX`（有进度条 593、没有 780）、基线 595。这里由宿主给整串文字
	/// （冒险是「关卡1-1」，生存是「白天 - 3面旗帜完成」这类）。
	/// </summary>
	public void set_level_name(string text)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:658");
	}

	/// <summary>
	/// 取一次字体度量，之后按基线摆（Label 的 y 是顶边，原版给的是基线）
	/// </summary>
	public void _layout_level_label()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:665");
	}

	/// <summary>
	/// 右端跟着进度条走：原版 `DrawLevel()` 里 `HasProgressMeter()` 决定 593 / 780
	/// </summary>
	public void _place_level_label()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:674");
	}

	#endregion

	#region 钱库（原版 `Board::DrawUICoinBank()`）

	/// <summary>
	/// 写钱数：顺便让左下角那块亮起来（原版 `ScoreCoin()` → `ShowCoinBank()`）
	/// </summary>
	public void set_coins(int amount, bool show = true)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:688");
	}

	/// <summary>
	/// 戴夫在说话时钱库让位：原版 `DrawUICoinBank()` 里 `mCrazyDaveState != OFF` 或禅境花园
	/// 会把 `aPosX` 挪到 `450 - mX`（mX = 棋盘的屏幕平移，这里棋盘内是 0）
	/// </summary>
	public void set_dave_talking(bool active)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:696");
	}

	public void _place_coin_bank()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:701");
	}

	/// <summary>
	/// 亮 10 秒，最后 0.15 秒淡掉
	/// </summary>
	public void show_coin_bank(float seconds = COIN_BANK_SHOW_SECONDS)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:707");
	}

	public void hide_coin_bank()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:713");
	}

	public bool is_coin_bank_visible()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:718");
	}

	public string get_coin_bank_amount_text()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:722");
	}

	/// <summary>
	/// 原版 `anAlpha = ClampInt(255 * mCoinBankFadeCount / 15, 0, 255)`
	/// </summary>
	public void _apply_coin_bank_alpha(int alpha)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:727");
	}

	/// <summary>
	/// 原版 `LawnApp::GetMoneyString()`：显示值 = 金币数 × 10，`$` + 千分位
	/// </summary>
	public static string format_money(int coins)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:732");
	}

	#endregion

	#region 大字提示

	/// <summary>
	/// 两张图都在 `TopHudLayer`（CanvasLayer 9），比世界层的草坪高一层，不会被植物 / 僵尸挡住。
	///
	/// 原版「一大群僵尸即将来袭」是 `MESSAGE_STYLE_HUGE_WAVE`：纯红 28 号字、基线 y=330、
	/// 屏幕居中，每个字随机走 FADE_ON / SLIDE_ON / SLIDE_DOWN 三种入场（约 0.25 秒），
	/// 收尾再按字逐个滑出（`mSlideOffTime = 字长 + 100` tick）；整段 750 tick = 7.5 秒，
	/// 而且在旗帜波**之前**就出现（`mHugeWaveCountDown = 750`，走完才发波）。
	///
	/// 中文版把这句话做成了整张笔画字 `APPROACHING.png`，拆不出单字，所以入场 / 出场
	/// 沿用同一套三种动作，只是作用在整张图上（差异记在 `docs/模块/战斗.md`）。
	/// </summary>
	public void show_huge_wave_warning(float seconds = HUGE_WAVE_WARNING_TIME)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:754");
	}

	/// <summary>
	/// 原版最后一波：`REANIM_FINAL_WAVE` 在 UI 之上播（`Board::NextWaveComing()`：
	/// `AddReanimation(0, 30, RENDER_LAYER_ABOVE_UI, ...)`）。
	///
	/// reanim 的变换是**图心**：从 3.905 倍缩到 1 倍、图心从 (-302.7, 174) 走到 (220.1, 290.1)，
	/// 走完停住，第 26 帧（2.17 秒）alpha 归零。这里逐帧照抄那张关键帧表。
	/// </summary>
	public void show_final_wave(float seconds = FINAL_WAVE_TIME)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:766");
	}

	/// <summary>
	/// 第 `index` 帧的图心（场景坐标 = reanim 原点 + 关键帧偏移）
	/// </summary>
	public Vector2 _final_wave_center(int index)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:794");
	}

	/// <summary>
	/// 大字整图的入场 + 出场：入场动作三选一，收尾反向滑走，最后自己收起来
	/// </summary>
	public void _play_banner_motion(Control node, Vector2 @base, float seconds)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:800");
	}

	public void _kill_banner_tween()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:845");
	}

	public void _kill_final_wave_tween()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:851");
	}

	#endregion

	#region 铲子 / 菜单

	/// <summary>
	/// 铲子解锁开关（通关 1-4 之前原版不画这块按钮；解锁 = 按钮出现且能点）
	/// </summary>
	public void set_shovel_enabled(bool enabled)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:860");
	}

	public bool is_shovel_held()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:872");
	}

	/// <summary>
	/// 铲子教学期：图标按原版 `Board::DrawShovel()` 里的 `GetFlashingColor()` 刷灰闪
	/// （`mChallenge-&gt;mChallengeState == 15` 那一段；箭头指向铲子时由教程导演开）。
	/// </summary>
	public void set_shovel_flashing(bool active)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:878");
	}

	public void clear_shovel()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:886");
	}

	/// <summary>
	/// 卡槽栏还藏着时是否单独画铲子（1-5 首周目铲子教学用；教完开战时宿主会关掉）
	/// </summary>
	public void set_shovel_independent(bool independent)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:895");
	}

	public void _on_shovel_clicked()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:902");
	}

	/// <summary>
	/// 键盘铲子（默认 Q）：与点铲子按钮同一条路（拿起 / 放下）。
	///
	/// 按钮此刻不可见就不响应：没解锁、选卡界面占着卡槽、卡槽还没落下来
	/// 这三种情况下原版也没有这块按钮可点。
	/// </summary>
	public void toggle_shovel()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:914");
	}

	/// <summary>
	/// 铲子按钮显隐：没解锁不画；选卡界面占着卡槽时不画；卡槽栏还没落下来时也不画
	/// （原版过场里 `mShowShovel = false`，与卡槽被藏到屏幕外是同一段时间）。
	/// 例外：1-5 首周目铲子教学期间 `_shovel_independent = true`，卡槽藏着也先画铲子。
	/// </summary>
	public void _sync_shovel_visible()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:923");
	}

	/// <summary>
	/// 原版 `Board::DrawShovel()`：铲子拿在手上时底板上那块图标不画（光标已经带着铲子了）
	/// </summary>
	public void _sync_shovel_visual()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:929");
	}

	public void _on_menu_pressed()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:936");
	}

	/// <summary>
	/// 悬停换亮绿字；拖出按钮时同时复位按下态
	/// （原版 `GameButton::IsButtonDown()` 要求 `mIsDown &amp;&amp; mIsOver`，移出就回到抬起外观）
	/// </summary>
	public void _on_menu_mouse_exited()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:942");
	}

	public void _set_menu_hover(bool hover)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:947");
	}

	/// <summary>
	/// 木牌按下 / 抬起换图，并把图与字整体挪 1 像素（原版 `DrawStoneButton()`）
	/// </summary>
	public void _set_menu_down(bool down)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:953");
	}

	#endregion

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/battle_hud.gd:965");
	}
}
