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
/// 角落 HUD（卡槽栏 / 铲子 / 菜单 / 进度条 / 钱库 / 关卡名）都绑在**棋盘**上（`_layout_corners()`）：
/// 棋盘本身就是视口居中的 800x600，所以宽屏下卡槽仍贴着草坪左上角、菜单 / 进度条 /
/// 关卡名贴着草坪右上角，不会甩到屏幕两侧边缘。中央元素（大字 / 进度条长度锚点）同理。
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
///     按 `REANIM_FINAL_WAVE` 的关键帧从 3.905 倍缩到 1 倍、缩放后左上角落 (220, 290)（锚点也在左上角），2.17 秒后收。
///     两张图挂场景自己的 `TopHudLayer`（CanvasLayer 9），见下。
///
/// 层：本 HUD 挂在 `HudLayer`(1)，**在世界层之上**——有意偏离原版 `RENDER_LAYER_UI_BOTTOM`(100000)：
/// 原版卡槽栏落在草坪上方不重叠的条带里（800 宽、种子栏只到 x=446），层低看不出来；本作宽屏后
/// 草坪右沿的灌木（第 0 丛 `(710,-20)`）和镜头右移都会伸进卡槽区，抬到世界层之上才不会被草盖。
/// 卡槽 / 铲子 / 菜单木牌都留在 `Board` 下；进度条 / 钱库 / 大字原版走 `RENDER_LAYER_UI_TOP`(700000) /
/// `RENDER_LAYER_COIN_BANK`(600000)，压在草坪之上、让给 `CursorObject`，所以挪进场景自己的
/// `TopHudLayer`（CanvasLayer 9）。`z_index` 只在同一 CanvasLayer 内比较，跨层只看 `layer`。
/// 设置页「卡槽栏使用世界层」可把宿主 `HudLayer` 换回 `LAYER_HUD_WORLD`(-1，原版 `CanvasLayerCardSlot`
/// 同值；恢复被阳光 / 雾 / 植物盖住的表现），本场景节点不动，只由宿主改层号。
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
	/// 道具栏点了某一格（`pvz:item` 的 id；拿起来 / 放下由 `BattleItems` 决定）
	/// </summary>
	[Signal]
	public delegate void item_pressedEventHandler(StringName item_id);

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
	/// 菜单木牌宽（三段之和）
	/// </summary>
	public const float MENU_WIDTH = 117.0f;

	/// <summary>
	/// 菜单木牌右沿离棋盘右沿的距离（原版 4:3 下按钮在 681..798，棋盘宽 800 → 2）
	/// </summary>
	public const float MENU_RIGHT_INSET = 2.0f;

	/// <summary>
	/// 道具栏纵向位置：与铲子底板同一条线（都从 y = 0 起，格高同铲子的 72）
	/// </summary>
	public const float ITEM_BAR_Y = 0.0f;

	/// <summary>
	/// 道具栏与铲子按钮之间的横向留白（贴紧一点，铲子右边一格接一格）
	/// </summary>
	public const float ITEM_BAR_GAP = 2.0f;

	/// <summary>
	/// 进度条宽（原版 `FlagMeter.png` 158）
	/// </summary>
	public const float METER_WIDTH = 158.0f;

	/// <summary>
	/// 进度条右沿离棋盘右沿的距离（原版 4:3 下在 600..758，棋盘宽 800 → 42）
	/// </summary>
	public const float METER_RIGHT_INSET = 42.0f;

	/// <summary>
	/// 关卡名右端离棋盘右沿的距离：有进度条时原版右端 593（800 - 593）
	/// </summary>
	public const float LEVEL_RIGHT_INSET_WITH_METER = 207.0f;

	/// <summary>
	/// 没有进度条时原版右端 780（800 - 780）
	/// </summary>
	public const float LEVEL_RIGHT_INSET_NO_METER = 20.0f;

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
	/// 铲子底板宽（`ShovelBank.png` 70x72；`battle_hud.tscn` 的 `Board/ShovelButton/Bg` 同值）
	/// </summary>
	public const float SHOVEL_BANK_WIDTH = 70.0f;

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
	/// 进度条上的自定义文字（水族馆「N/1000 阳光」）：颜色照原版 `Color(224,187,98)`、字号 12
	/// </summary>
	public static readonly Color METER_TEXT_COLOR = new Color(224.0f / 255.0f, 187.0f / 255.0f, 98.0f / 255.0f);

	public const int METER_TEXT_SIZE = 12;

	/// <summary>
	/// 旗帜升起的高度（原版 `aHeight = 14`）
	/// </summary>
	public const float FLAG_RAISE = 14.0f;

	/// <summary>
	/// 每几波插一面旗（原版 `GetNumWavesPerFlag()`，冒险模式 10）
	/// </summary>
	public const int WAVES_PER_FLAG = 10;

	/// <summary>
	/// 一面旗在 `_flags` 里的两个部件键（旗杆 / 旗面都要收，见 `_rebuild_flags()`）
	/// </summary>
	private static readonly string[] FLAG_PARTS = { "pole", "flag" };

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
	/// `REANIM_FINAL_WAVE` 的逐帧变换（x / y 是**缩放后图片左上角**相对原点的偏移，s 是缩放，a 是 alpha；12fps）
	///
	/// 原版 `Reanimation::DrawTrack()` 先把矩阵平移到 cel 中心再叠帧变换（`T(x,y) · S(s) · T(w/2,h/2)`），
	/// 算下来 cel 的左上角正好落在 (x,y)、缩放也以这个角为锚点 —— 不是图心。照图心理解会把整段动画
	/// 往左上挪半个图宽（最后一帧落到 (220,290) 图心 = 贴着草坪左沿），所以这里按左上角用。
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
	/// 进度条右端的小僵尸头画不画（原版 `DrawProgressMeter()`：画文字那几支画完就 return，
	/// 僵王关整段跳过；其余关卡都画。由 `set_meter_text()` 按「有没有文字」维护）
	/// </summary>
	private bool _head_visible = true;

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

	private Control _board = null;

	private Control _seed_bank_slot = null;
	private Control _shovel_button = null;
	private TextureRect _shovel_icon = null;
	private Button _shovel_click = null;
	private TextureRect _shovel_cursor = null;
	private Control _menu_button = null;
	private Button _menu_click = null;
	/// <summary>
	/// 道具栏（手套 / 锤子 / 手推车）：代码建在 `Board` 下，位置随菜单木牌走（`_layout_corners()`）
	/// </summary>
	private ItemBar _item_bar = null;
	private Godot.Collections.Array<TextureRect> _menu_segments = new();
	private Label _menu_label = null;
	private Control _progress = null;
	private TextureRect _progress_fill = null;
	private TextureRect _progress_head = null;
	private Label _meter_label = null;
	private Control _flag_layer = null;
	private CanvasLayer _top_hud_layer = null;
	private TextureRect _approach = null;
	private TextureRect _final_wave = null;
	private Label _level_label = null;
	private Control _coin_bank = null;
	private Label _coin_bank_amount = null;
	private bool _boss_mode = false;
	private float _boss_ratio = 0.0f;

	public override void _Ready()
	{
		_board = GetNode<Control>("Board");
		_seed_bank_slot = GetNode<Control>("Board/SeedBankSlot");
		_shovel_button = GetNode<Control>("Board/ShovelButton");
		_shovel_icon = GetNode<TextureRect>("Board/ShovelButton/Icon");
		_shovel_click = GetNode<Button>("Board/ShovelButton/Click");
		_shovel_cursor = GetNode<TextureRect>("CursorLayer/ShovelCursor");
		_menu_button = GetNode<Control>("Board/MenuButton");
		_menu_click = GetNode<Button>("Board/MenuButton/Click");
		_menu_segments = new Godot.Collections.Array<TextureRect>
		{
			GetNode<TextureRect>("Board/MenuButton/Left"),
			GetNode<TextureRect>("Board/MenuButton/Middle"),
			GetNode<TextureRect>("Board/MenuButton/Right"),
		};
		_menu_label = GetNode<Label>("Board/MenuButton/Label");
		_progress = GetNode<Control>("TopHudLayer/ProgressMeter");
		_progress_fill = GetNode<TextureRect>("TopHudLayer/ProgressMeter/Fill");
		_progress_head = GetNode<TextureRect>("TopHudLayer/ProgressMeter/ZombieHead");
		_flag_layer = GetNode<Control>("TopHudLayer/ProgressMeter/Flags");
		_top_hud_layer = GetNode<CanvasLayer>("TopHudLayer");
		_approach = GetNode<TextureRect>("TopHudLayer/ApproachImage");
		_final_wave = GetNode<TextureRect>("TopHudLayer/FinalWaveImage");
		_level_label = GetNode<Label>("TopHudLayer/LevelLabel");
		_coin_bank = GetNode<Control>("TopHudLayer/CoinBank");
		_coin_bank_amount = GetNode<Label>("TopHudLayer/CoinBank/Amount");

		_menu_click.Pressed += _on_menu_pressed;
		_menu_click.ButtonDown += () => _set_menu_down(true);
		_menu_click.ButtonUp += () => _set_menu_down(false);
		_menu_click.MouseEntered += () => _set_menu_hover(true);
		_menu_click.MouseExited += _on_menu_mouse_exited;
		_shovel_click.Pressed += _on_shovel_clicked;
		// 木牌按下态要整体挪 1 像素，先记下原位
		_menu_base_positions.Clear();
		foreach (var segment in _menu_segments)
		{
			_menu_base_positions.Add(segment.Position);
		}
		_menu_label_base = _menu_label.Position;
		// 按钮上的铲子图标：原版 0.5 倍画在底板 (5,5)（116x125 → 58x62.5）
		if (_shovel_icon.Texture != null)
		{
			_shovel_icon.Position = SHOVEL_ICON_OFFSET;
			_shovel_icon.Size = _shovel_icon.Texture.GetSize() * SHOVEL_ICON_SCALE;
		}
		// 光标在 CursorLayer(10)，与 UILayer 同层：不设 z 会被金币(140) / 战利品(130) / 房名(110) 盖住
		_shovel_cursor.ZIndex = RenderLayers.UI_CURSOR;
		_shovel_cursor.Hide();
		_approach.Hide();
		_final_wave.Hide();
		_level_label.Hide();
		_progress.Hide();
		_coin_bank.Position = new Vector2(COIN_BANK_X, COIN_BANK_BOTTOM - _coin_bank.Size.Y);
		_coin_bank_amount.AddThemeColorOverride("font_color", COIN_BANK_TEXT_COLOR);
		_place_coin_bank();
		_create_meter_label();
		// 两张大字的基准位置：入场 / 出场动画都从这儿加减，别直接写死
		_approach_base = _approach.Position;
		_final_wave_base = _final_wave.Position;
		_approach.PivotOffset = _approach.Size * 0.5f;
		// FinalWave 的帧变换锚在左上角（见 `FINAL_WAVE_FRAMES`），缩放要绕这个角，不能绕图心
		_final_wave.PivotOffset = Vector2.Zero;
		_rng ??= new RandomNumberGenerator();
		_rng.Randomize();
		_layout_level_label();
		_create_item_bar();
		hide_coin_bank();
		// 过场里卡槽整条在屏幕上方，由宿主在对应时机 `introduce_seed_bank()` 放下来
		hide_seed_bank();
		SetProcess(true);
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
		if (_seed_bank_ui != null)
		{
			if (IsInstanceValid(_seed_bank_ui))
			{
				_seed_bank_slot.RemoveChild(_seed_bank_ui);
				_seed_bank_ui.QueueFree();
			}
			_seed_bank_ui = null;
		}
		_bank = bank;
		var count = bank != null ? bank.get_count() : 0;
		if (bank != null && count > 0)
		{
			var instance = AssetRegistry.instantiate(SEED_BANK_SCENE);
			_seed_bank_ui = instance as SeedBankWidget;
			if (_seed_bank_ui == null)
			{
				Log.Error($"战斗 HUD：卡槽栏场景实例化失败（{SEED_BANK_SCENE}）");
				if (instance != null)
				{
					instance.Free();
				}
				return false;
			}
			_seed_bank_slot.AddChild(_seed_bank_ui);
			_seed_bank_ui.setup(bank);
			_seed_bank_ui.packet_selected += _on_packet_selected;
			_seed_bank_ui.packet_deselected += () => EmitSignal(SignalName.packet_deselected);
			_seed_bank_ui.packet_rejected += (int index, string reason) =>
				EmitSignal(SignalName.packet_rejected, index, reason);
		}
		else
		{
			Log.Warn("战斗 HUD：本关没有可用卡片，卡槽栏只占位");
		}
		// 卡槽栏重建后是新节点，选卡界面还占着屏时要按当前状态重贴一次
		_apply_chooser_state();
		// 角落 HUD 的位置随「卡槽延长」重算（绑棋盘，不绑屏幕边缘）
		_layout_corners();
		return true;
	}

	/// <summary>
	/// 选卡界面打开 / 关闭：卡片 / 铲子 / 菜单木牌都由选卡界面自己画在同一批位置上，
	/// HUD 这边先藏起来（原版过场 `CutScene::StartLevelIntro()`：`mShowShovel = false`、
	/// Board 的 `mMenuButton->mBtnNoDraw = true`；底板与阳光数仍留在屏幕上）
	/// </summary>
	public void set_chooser_mode(bool active)
	{
		_chooser_mode = active;
		_apply_chooser_state();
	}

	/// <summary>
	/// 失败过场（原版 `CutScene::StartZombiesWon()`）：`mMenuButton->mBtnNoDraw = true`、
	/// `mShowShovel = false`，卡槽与阳光数照画 —— 与选卡那种「卡片一起收」不同
	/// </summary>
	public void set_zombies_won_mode(bool active)
	{
		if (_zombies_won_mode == active)
		{
			return;
		}
		_zombies_won_mode = active;
		_apply_chooser_state();
	}

	/// <summary>
	/// 把「选卡界面占屏」这一状态贴到卡槽卡片 / 铲子 / 菜单木牌上
	/// </summary>
	public void _apply_chooser_state()
	{
		if (_seed_bank_ui != null && IsInstanceValid(_seed_bank_ui))
		{
			_seed_bank_ui.set_packets_visible(!_chooser_mode);
		}
		if (_menu_button != null)
		{
			_menu_button.Visible = !_chooser_mode && !_zombies_won_mode;
		}
		if (_item_bar != null && IsInstanceValid(_item_bar))
		{
			// 道具栏与菜单木牌同进同出：选卡 / 失败过场里收起来
			_item_bar.set_bar_visible(!_chooser_mode && !_zombies_won_mode);
		}
		_sync_shovel_visible();
	}

	/// <summary>
	/// 道具栏节点（`BattleScreen` 建 `BattleItems` 时接过去推冷却 / 接点击）
	/// </summary>
	public ItemBar get_item_bar()
	{
		return _item_bar;
	}

	/// <summary>
	/// 道具栏：三件道具各一格，**与铲子同大（70x72）接在铲子右边**、同一条 y=0 线上
	///
	/// 建在 `Board` 下而不是 `TopHudLayer`：它要和卡槽 / 铲子 / 菜单用同一套 800x600 棋盘坐标，
	/// 宽屏铺开时跟着草坪走（见 `_layout_corners()`）。
	/// </summary>
	private void _create_item_bar()
	{
		_item_bar = new ItemBar
		{
			Name = "ItemBar",
		};
		_board.AddChild(_item_bar);
		if (!_item_bar.setup())
		{
			Log.Warn("战斗 HUD：道具栏一格都没建出来（注册表里没有道具？）");
		}
		_item_bar.slot_pressed += item_id => EmitSignal(SignalName.item_pressed, item_id);
		_item_bar.set_bar_visible(!_chooser_mode && !_zombies_won_mode);
		_layout_corners();
		Log.Info($"战斗 HUD：道具栏 {_item_bar.get_slot_count()} 格，"
			+ $"{(int)_item_bar.Size.X}x{(int)_item_bar.Size.Y} @ ({_item_bar.Position.X:0},{_item_bar.Position.Y:0})，"
			+ $"显示 {_item_bar.Visible}");
	}

	/// <summary>
	/// 摆到棋盘位置：HUD 内部一律用原版 800x600 坐标，这里只给底图左上角
	///
	/// `TopHudLayer` 是 CanvasLayer，不受 `Board` 那个 Control 的平移影响，得单独挪同样的距离
	/// （层内坐标仍是原版 800x600，与 `Board` 下的兄弟节点是同一套值）。
	///
	/// **角落 HUD**（卡槽栏 / 铲子 / 菜单 / 进度条 / 钱库 / 关卡名）全部绑在棋盘坐标上，
	/// 见 `_layout_corners()`：棋盘本身在视口里居中，所以宽屏下它们跟着草坪走，不贴屏幕边缘。
	/// </summary>
	public void place_at(Vector2 origin)
	{
		_board.Position = origin;
		_top_hud_layer.Offset = origin;
		_layout_corners();
	}

	/// <summary>
	/// 角落 HUD 的横向摆位：**全部按棋盘坐标**（0..800），纵向本来就与棋盘上沿对齐
	///
	/// 原版 800x600 的坐标原样使用：卡槽 0、铲子 456、菜单 681、进度条 600、
	/// 关卡名右端 593 / 780、钱库 57。这些节点都是 `Board` / `TopHudLayer` 的子节点，
	/// 棋盘居中后它们自然贴着草坪的左右上角，不再被拉到屏幕左右边缘。
	/// 铲子的 x 还要跟着卡槽延长宽走（`GetShovelButtonRect()` 的 456 + extra）。
	/// </summary>
	public void _layout_corners()
	{
		if (_board == null)
		{
			return;
		}
		var extra = SeedBankWidget.get_extra_width(_bank != null ? _bank.get_slot_count() : 0);
		_seed_bank_slot.Position = new Vector2(0.0f, _seed_bank_slot.Position.Y);
		_shovel_button.Position = new Vector2(SHOVEL_BANK_X + extra, _shovel_button.Position.Y);
		_menu_button.Position = new Vector2(
			BOARD_SIZE.X - MENU_RIGHT_INSET - MENU_WIDTH, _menu_button.Position.Y);
		if (_item_bar != null && IsInstanceValid(_item_bar))
		{
			// 与铲子同尺寸的一排，紧接在铲子按钮右边、同一条 y=0 线上。
			// 卡片多（extra 大）时铲子被推到很右边，整条会出棋盘右沿 —— 这里夹一下，保证整排可见；
			// 夹进来后可能会压住菜单木牌左半边（用户确认接受）。
			var left = Mathf.Max(
				Mathf.Min(SHOVEL_BANK_X + extra + SHOVEL_BANK_WIDTH + ITEM_BAR_GAP, BOARD_SIZE.X - _item_bar.Size.X),
				0.0f);
			_item_bar.place(left, ITEM_BAR_Y);
		}
		_progress.Position = new Vector2(
			BOARD_SIZE.X - METER_RIGHT_INSET - METER_WIDTH, _progress.Position.Y);
		_place_coin_bank();
		_place_level_label();
	}

	#endregion

	#region 卡槽转发

	public SeedBankWidget get_seed_bank_widget()
	{
		return _seed_bank_ui;
	}

	/// <summary>
	/// 教程指着某张卡：那张卡按原版 `GetFlashingColor()` 刷灰度；传空 = 全部不闪
	/// </summary>
	public void set_tutorial_flash(StringName plant_id)
	{
		if (_seed_bank_ui != null && IsInstanceValid(_seed_bank_ui))
		{
			_seed_bank_ui.set_tutorial_flash(plant_id);
		}
	}

	/// <summary>
	/// 整排卡一起闪（打僵尸攒到第一颗阳光后的提示），关掉时传 false
	/// </summary>
	public void set_tutorial_flash_all(bool active)
	{
		if (_seed_bank_ui != null && IsInstanceValid(_seed_bank_ui))
		{
			_seed_bank_ui.set_tutorial_flash_all(active);
		}
	}

	/// <summary>
	/// 某张植物卡在屏幕上的矩形（教程箭头摆位用）；没有这张卡返回空矩形
	/// </summary>
	public Rect2 get_card_rect(StringName plant_id)
	{
		if (_seed_bank_ui == null || !IsInstanceValid(_seed_bank_ui))
		{
			return new Rect2();
		}
		return _seed_bank_ui.get_card_rect(plant_id);
	}

	/// <summary>
	/// 键盘选第 [param index] 槽（0 起，默认键 1~0）：与点卡同一条路。
	///
	/// 选卡界面占着卡槽、或卡槽还藏在屏幕上方时不响应（那两段时间卡片本来就不在画面上）。
	/// </summary>
	public void activate_packet(int index)
	{
		if (_chooser_mode || !_seed_bank_revealed)
		{
			return;
		}
		if (_seed_bank_ui != null && IsInstanceValid(_seed_bank_ui))
		{
			_seed_bank_ui.activate_packet(index);
		}
	}

	/// <summary>
	/// 卡槽条整块在**视口坐标**里的矩形；还没建返回空矩形
	/// 阳光判定「这一下点击算卡槽的」（原版 `Board::MouseHitTest()` 里 `mSeedBank->MouseHitTest()`
	/// 排在 Coin 之前，整条木条都算卡槽区，不只是卡片本身）。
	///
	/// 必须用 `get_global_transform_with_canvas()` 而不是 `get_global_rect()`：本栏在 `HudLayer`，
	/// 阳光在 `SunLayer`，各自画布层在拉伸（800x600 → 1066 视口）后不是同一套坐标；
	/// 两边都换算到视口坐标才能直接比较。
	/// </summary>
	public Rect2 get_seed_bank_rect()
	{
		if (_seed_bank_ui == null || !IsInstanceValid(_seed_bank_ui))
		{
			return new Rect2();
		}
		var xform = _seed_bank_ui.GetGlobalTransformWithCanvas();
		return new Rect2(xform * Vector2.Zero, Vector2.Zero).Expand(xform * _seed_bank_ui.Size);
	}

	/// <summary>
	/// 铲子按钮在**视口坐标**里的矩形（1-5 铲子教学箭头摆位用）；没解锁 / 没建返回空矩形
	///
	/// 与 `get_seed_bank_rect()` 同一套换算：箭头在 `UILayer`，铲子在 `HudLayer`，
	/// 两边都先换成视口坐标再比较。
	/// </summary>
	public Rect2 get_shovel_rect()
	{
		if (_shovel_button == null || !IsInstanceValid(_shovel_button))
		{
			return new Rect2();
		}
		if (!_shovel_button.Visible)
		{
			return new Rect2();
		}
		var xform = _shovel_button.GetGlobalTransformWithCanvas();
		return new Rect2(xform * Vector2.Zero, Vector2.Zero).Expand(xform * _shovel_button.Size);
	}

	/// <summary>
	/// 暴雨夜黑幕要**留洞**的 UI 矩形（视口坐标）：卡槽条 / 铲子按钮 / 菜单木牌
	///
	/// 原版是黑幕铺满整屏后由 `DrawUIBottom()` / `DrawTopRightUI()` 把 UI 补画一遍；
	/// 本作这三件在 `HudLayer`(1)，已经在世界层之上；黑幕（世界层）盖不到它们，挖洞作为兜底。
	/// 每帧现取（`StormWeather` 每帧调），窗口缩放后跟着 `place_at()` 的位置走。
	/// </summary>
	public Godot.Collections.Array<Rect2> get_storm_blackout_rects()
	{
		var rects = new Godot.Collections.Array<Rect2>();
		var bank = get_seed_bank_rect();
		if (bank.Size.X > 0.0f)
		{
			rects.Add(bank);
		}
		var shovel = get_shovel_rect();
		if (shovel.Size.X > 0.0f)
		{
			rects.Add(shovel);
		}
		if (_menu_button != null && IsInstanceValid(_menu_button) && _menu_button.Visible)
		{
			var xform = _menu_button.GetGlobalTransformWithCanvas();
			rects.Add(new Rect2(xform * Vector2.Zero, Vector2.Zero).Expand(xform * _menu_button.Size));
		}
		return rects;
	}

	/// <summary>
	/// 卡槽栏整条藏到屏幕上沿外（原版 `CutScene::StartLevelIntro()`：底板 / 阳光数 / 卡片一起藏）
	/// </summary>
	public void hide_seed_bank()
	{
		_kill_seed_bank_tween();
		_seed_bank_revealed = false;
		_seed_bank_slot.Position = new Vector2(_seed_bank_slot.Position.X, SEED_BANK_HIDDEN_Y);
		_sync_shovel_visible();
	}

	/// <summary>
	/// 卡槽栏从屏幕上方落到 (0,0)（原版 `CutScene::AnimateBoard()` 的 `TimeSeedBankOnStart ~ End`：
	/// 250 tick、`CURVE_EASE_IN_OUT`；固定卡组关卡这一拍整体后移到草皮铺完、开打之前）
	/// </summary>
	public void introduce_seed_bank()
	{
		if (_seed_bank_revealed)
		{
			return;
		}
		_kill_seed_bank_tween();
		_seed_bank_revealed = true;
		// 卡槽一露面就回到常规显隐：教学期那面「单独画的铲子」不再抢戏
		_shovel_independent = false;
		if (SEED_BANK_SLIDE_TIME <= 0.0f)
		{
			_seed_bank_slot.Position = new Vector2(_seed_bank_slot.Position.X, 0.0f);
		}
		else
		{
			_seed_bank_tween = CreateTween();
			_seed_bank_tween.TweenProperty(_seed_bank_slot, "position:y", 0.0f, SEED_BANK_SLIDE_TIME)
				.SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
		}
		_sync_shovel_visible();
	}

	/// <summary>
	/// 卡槽栏是否已经落到位（宿主据此决定要不要再放一次）
	/// </summary>
	public bool is_seed_bank_revealed()
	{
		return _seed_bank_revealed;
	}

	/// <summary>
	/// 卡槽栏接不接鼠标点击（对战模组：鼠标归僵尸方时关掉，植物改键盘选中）
	/// </summary>
	public void set_seed_bank_clickable(bool value)
	{
		if (_seed_bank_ui != null && IsInstanceValid(_seed_bank_ui))
		{
			_seed_bank_ui.set_clickable(value);
		}
	}

	/// <summary>
	/// 僵尸迷阵：单独显隐一张卡（第一次配对后才露出升级 / 刷新；有弹坑才露填坑）
	/// </summary>
	public void set_packet_visible(int index, bool value)
	{
		if (_seed_bank_ui != null)
		{
			_seed_bank_ui.set_packet_visible(index, value);
		}
	}

	/// <summary>
	/// 僵尸水族馆：在卡面中央叠一张静态图（购买奖杯）
	/// </summary>
	public void set_packet_center_icon(int index, string texture_path, Vector2 max_size)
	{
		if (_seed_bank_ui != null)
		{
			_seed_bank_ui.set_packet_center_icon(index, texture_path, max_size);
		}
	}

	/// <summary>
	/// 僵尸迷阵：把一张卡换成专用卡面（刷新盘面 / 填补弹坑）
	/// </summary>
	public void set_packet_face(int index, string texture_path)
	{
		if (_seed_bank_ui != null)
		{
			_seed_bank_ui.set_packet_face(index, texture_path);
		}
	}

	public void _kill_seed_bank_tween()
	{
		if (_seed_bank_tween != null && GodotObject.IsInstanceValid(_seed_bank_tween))
		{
			_seed_bank_tween.Kill();
		}
		_seed_bank_tween = null;
	}

	public void _on_packet_selected(int index, CardDef card)
	{
		EmitSignal(SignalName.packet_selected, index, card);
	}

	#endregion

	#region 进度条（原版 `Board::DrawProgressMeter`）

	/// <summary>
	/// 切成僵王血条（进关时由宿主按 `is_final_boss` 给）
	///
	/// 原版 `DrawProgressMeter()` 在 `IsFinalBossLevel()` 时只画底帧 + 进度段 + 关卡进度小牌，
	/// 不画僵尸头与旗帜，**也不改颜色**；长度由 `UpdateProgressMeter()` 的僵王分支给
	/// （`150 * (maxHealth - currHealth) / maxHealth`，见 `set_boss_health()`）。
	/// </summary>
	public void set_boss_mode(bool active)
	{
		_boss_mode = active;
		if (active)
		{
			_progress_enabled = true;
			_progress_head.Hide();
			_flag_layer.Hide();
			// 等 `set_boss_health()` 拿到真实血量再画，避免开战前闪一条空槽
			_progress.Hide();
			return;
		}
		_sync_progress_visible();
		if (_progress.Visible)
		{
			_refresh_progress();
		}
	}

	/// <summary>
	/// 刷僵王血条（宿主每 `HUD_REFRESH_INTERVAL` 调一次）
	///
	/// 原版是「打掉多少涨多少」：满血时 0 格、倒地时满格，所以比例取反
	/// </summary>
	public void set_boss_health(int current, int maximum)
	{
		if (maximum <= 0)
		{
			// 还没登场 / 已经退场：整条不画（原版 `mProgressMeterWidth` 为 0）
			_progress.Hide();
			return;
		}
		_boss_ratio = Mathf.Clamp(1.0f - (float)current / maximum, 0.0f, 1.0f);
		if (!_boss_mode)
		{
			return;
		}
		_progress_enabled = true;
		_sync_progress_visible();
		_refresh_progress();
	}

	/// <summary>
	/// 每波写一次：进度段长度 + 僵尸头位置 + 旗帜升降
	/// </summary>
	public void set_wave(int wave, int total)
	{
		var previous_wave = _wave;
		_wave = Mathf.Max(wave, 0);
		_wave_total = Mathf.Max(total, 0);
		// 波数变了要重建旗帜；波号往回跳（生存换阶）时旗子得重新躺下
		if (_flags_built_for != _wave_total || _wave < previous_wave)
		{
			_rebuild_flags();
		}
		_sync_progress_visible();
		_refresh_progress();
	}

	/// <summary>
	/// 进度条上的文字（原版 `DrawProgressMeter()` 的 `%d/%d SUN` 一支，比如水族馆「250/1000 阳光」、
	/// 拉霸「1250/2000 太阳」）
	///
	/// 传空串 = 不显示。**有文字就不画小僵尸头**：原版 `DrawProgressMeter()` 里这几支
	/// （僵尸迷阵 / 观星 / 拉霸 / 水族馆 / 我是僵尸）画完文字就直接 `return`，走不到画头那一段。
	/// </summary>
	public void set_meter_text(string text)
	{
		if (_meter_label == null || !IsInstanceValid(_meter_label))
		{
			return;
		}
		var value = text ?? "";
		var head_visible = value.Length == 0;
		if (_meter_label.Text == value && _head_visible == head_visible)
		{
			return;
		}
		_meter_label.Text = value;
		_meter_label.Visible = value.Length > 0;
		_head_visible = head_visible;
		if (_progress.Visible)
		{
			_refresh_progress();
		}
	}

	/// <summary>进度条文字（探针 / 回归用）</summary>
	public string get_meter_text()
	{
		return _meter_label != null && IsInstanceValid(_meter_label) ? _meter_label.Text : "";
	}

	/// <summary>整条进度条现在画不画（探针 / 回归用）</summary>
	public bool is_progress_visible()
	{
		return _progress != null && IsInstanceValid(_progress) && _progress.Visible;
	}

	/// <summary>
	/// 进度条右端的小僵尸头现在画不画（探针 / 回归用；原版文字口径 / 僵王关不画头）
	/// </summary>
	public bool is_meter_head_visible()
	{
		return _progress_head != null && IsInstanceValid(_progress_head) && _progress_head.Visible;
	}

	/// <summary>
	/// 进度条上现在挂着几个旗子部件（探针 / 回归用；「不画旗」的关必须是 0）
	/// </summary>
	public int get_flag_part_count()
	{
		return _flag_layer != null && IsInstanceValid(_flag_layer) ? _flag_layer.GetChildCount() : -1;
	}

	/// <summary>
	/// 建进度条文字：挂在 `ProgressMeter` 里，跟着整条一起显隐
	///
	/// 字框取整条的上半截（`0..16`，Dream `flag_progress_bar.tscn` 的 `ProgressText` 同口径）：
	/// 底条内部只有中间那条 8px 绿进度段（`FlagMeter.png` 第二帧 y=9..17），字框压得太低就会
	/// 让金棕字整个骑在绿段上糊掉；原版基线 589（本地 14）用本工程的 12 号中文字会溢出到绿段上，
	/// 所以按 Dream 抬高 3px，落在深色内框里。
	/// </summary>
	private void _create_meter_label()
	{
		if (_meter_label != null)
		{
			return;
		}
		_meter_label = new Label
		{
			Name = "MeterText",
			MouseFilter = Control.MouseFilterEnum.Ignore,
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Center,
			Text = "",
		};
		_meter_label.SetAnchorsPreset(Control.LayoutPreset.TopWide);
		_meter_label.OffsetLeft = 0.0f;
		_meter_label.OffsetTop = 0.0f;
		_meter_label.OffsetRight = 0.0f;
		_meter_label.OffsetBottom = 16.0f;
		var font = _level_label != null ? _level_label.GetThemeFont("font") : null;
		if (font != null)
		{
			_meter_label.AddThemeFontOverride("font", font);
		}
		_meter_label.AddThemeFontSizeOverride("font_size", METER_TEXT_SIZE);
		_meter_label.AddThemeColorOverride("font_color", METER_TEXT_COLOR);
		// 原版是 `TodDrawString()` 一行金棕字、**没有描边**。这里也别加：12 号中文字笔画只有 1px，
		// 描 1px 就把笔画整个吃掉（拉霸「1250/2000 太阳」实机变成一团深色疙瘩），
		// 压在绿色进度段上时靠色相差分辨，和原版一样。
		_progress.AddChild(_meter_label);
		_meter_label.Visible = false;
	}

	/// <summary>
	/// 写进度段长度（0~1；宿主每帧喂 `BattleFlow.get_meter_progress()`）
	///
	/// 原版进度段是**连续**长的：倒计时在走、本波僵尸在掉血，条就一点点往左爬，
	/// 不是发一波跳一格。跳格由流程给刻度（见 `BattleFlow._step_meter()`），这里只负责画。
	/// </summary>
	public void set_meter_ratio(float ratio)
	{
		var value = Mathf.Clamp(ratio, 0.0f, 1.0f);
		if (Mathf.IsEqualApprox(value, _meter_ratio))
		{
			return;
		}
		_meter_ratio = value;
		if (_progress.Visible && !_boss_mode)
		{
			_refresh_progress();
		}
	}

	/// <summary>
	/// 本关进度条画不画旗（宿主按 `BattleFlow.progress_meter_has_flags()` 给；1-1 首周目没有）
	/// </summary>
	public void set_flags_enabled(bool enabled)
	{
		if (_flags_enabled == enabled)
		{
			return;
		}
		_flags_enabled = enabled;
		_rebuild_flags();
		_refresh_progress();
	}

	/// <summary>
	/// 进度条整体显隐（原版 `HasProgressMeter()`：没有波次的模式不画）
	/// </summary>
	public void set_progress_visible(bool value)
	{
		_progress_enabled = value;
		_sync_progress_visible();
		if (_progress.Visible)
		{
			_refresh_progress();
		}
	}

	/// <summary>
	/// 没有波次也要把进度条摆出来（拉霸：进度条画的是「已收集阳光 / 2000」，第一波之前就该在）
	/// </summary>
	public void set_progress_forced(bool forced)
	{
		_progress_forced = forced;
		_sync_progress_visible();
		if (_progress.Visible)
		{
			_refresh_progress();
		}
	}

	/// <summary>
	/// 原版 `HasProgressMeter()` 还要求 `mProgressMeterWidth != 0`：第一波出来之前整条不画
	/// </summary>
	public void _sync_progress_visible()
	{
		_progress.Visible = _progress_enabled && (_wave > 0 || _boss_mode || _progress_forced);
		_place_level_label();
	}

	public void _refresh_progress()
	{
		var ratio = _boss_mode ? _boss_ratio : Mathf.Clamp(_meter_ratio, 0.0f, 1.0f);
		var clip = METER_FILL_MAX * ratio;
		// 进度段是「同一张图的零宽切片按 1:1 铺开」：`Fill` 的 `expand_mode` 必须是 IgnoreSize，
		// 否则 TextureRect 的最小尺寸会把它顶回 158×27，零宽切片被横向拉伸成一条黑杠，从进度段
		// 原位置一直拖出条外（任何低进度的关都看得到）
		_progress_fill.Visible = clip >= 0.5f;
		_progress_fill.Position = new Vector2(METER_FILL_RIGHT - clip, _progress_fill.Position.Y);
		_progress_fill.Size = new Vector2(clip, METER_FRAME_HEIGHT);
		if (_progress_fill.Texture is AtlasTexture atlas)
		{
			atlas.Region = new Rect2(METER_FILL_RIGHT - clip, METER_FRAME_HEIGHT, clip, METER_FRAME_HEIGHT);
		}
		if (_boss_mode)
		{
			return;
		}
		// 文字口径（僵尸迷阵 / 拉霸 / 水族馆 / 我是僵尸）不画小僵尸头，见 `set_meter_text()`；
		// 观星没有文字，照普通关画头
		_progress_head.Visible = _head_visible;
		_progress_head.Position = new Vector2(Mathf.Lerp(METER_HEAD_RIGHT, METER_HEAD_LEFT, ratio),
			_progress_head.Position.Y);
		_apply_flag_heights();
	}

	/// <summary>
	/// 旗帜高度照原版：插旗那一波按 `FLAG_RAISE_TIME` 从 0 升到 14（`aHeight`），过了就停在 14
	/// </summary>
	public void _apply_flag_heights()
	{
		foreach (var entry in _flags)
		{
			var flag = entry["flag"].As<TextureRect>();
			if (flag == null)
			{
				continue;
			}
			flag.Position = new Vector2(flag.Position.X, -3.0f - FLAG_RAISE * entry["rise"].AsSingle());
		}
	}

	/// <summary>
	/// 按总波数重建旗帜：第 10/20/30… 波各一面，位置照原版线性插值
	/// </summary>
	public void _rebuild_flags()
	{
		// 清上一批：旗杆和旗面**都要收**（只收杆会把旗面留在场上——拉霸 / 1-1 这类
		// 「不画旗」的关第一次 `set_wave` 已经按默认建过一批，关掉旗后就会剩一排红脑旗挂在条上）
		foreach (var entry in _flags)
		{
			foreach (var key in FLAG_PARTS)
			{
				var part = entry[key].As<Node>();
				if (IsInstanceValid(part))
				{
					part.QueueFree();
				}
			}
		}
		_flags.Clear();
		_flags_built_for = _wave_total;
		if (!_flags_enabled || _wave_total < WAVES_PER_FLAG)
		{
			return;
		}
		var texture = AssetRegistry.get_texture("res://pak/images/FlagMeterParts.png");
		if (texture == null)
		{
			return;
		}
		for (var mark = WAVES_PER_FLAG; mark <= _wave_total; mark += WAVES_PER_FLAG)
		{
			var x = Mathf.Lerp(METER_FLAG_RIGHT, METER_FLAG_LEFT,
				Mathf.Clamp((float)mark / _wave_total, 0.0f, 1.0f));
			var pole = _make_flag_part(texture, 1, new Vector2(x, -4.0f));
			var flag = _make_flag_part(texture, 2, new Vector2(x, -3.0f));
			// `rise` 0→1 对应旗子从 0 升到 14（已经在后面的波直接立好）
			var rise = mark <= _wave ? 1.0f : 0.0f;
			_flags.Add(new GodotDictionary
			{
				{ "pole", pole }, { "flag", flag }, { "wave", mark }, { "rise", rise },
			});
		}
		_apply_flag_heights();
	}

	public TextureRect _make_flag_part(Texture2D texture, int cel, Vector2 pos)
	{
		var atlas = new AtlasTexture
		{
			Atlas = texture,
			Region = new Rect2(cel * 25.0f, 0.0f, 25.0f, 25.0f),
		};
		var rect = new TextureRect
		{
			Texture = atlas,
			Position = pos,
			Size = new Vector2(25.0f, 25.0f),
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
		_flag_layer.AddChild(rect);
		return rect;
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
		_level_label.Text = text;
		_level_label.Visible = !string.IsNullOrEmpty(text);
		_place_level_label();
	}

	/// <summary>
	/// 取一次字体度量，之后按基线摆（Label 的 y 是顶边，原版给的是基线）
	/// </summary>
	public void _layout_level_label()
	{
		_level_font = _level_label.GetThemeFont("font");
		_level_font_size = _level_label.GetThemeFontSize("font_size");
		_level_label.HorizontalAlignment = HorizontalAlignment.Right;
		_level_label.AddThemeColorOverride("font_color", LEVEL_TEXT_COLOR);
		_place_level_label();
	}

	/// <summary>
	/// 右端跟着进度条走：原版 `DrawLevel()` 里 `HasProgressMeter()` 决定 593 / 780；
	/// 这里按「棋盘右沿往回缩」算，间距仍是原版那 207 / 20
	/// </summary>
	public void _place_level_label()
	{
		if (_level_font == null)
		{
			return;
		}
		var inset = _progress.Visible ? LEVEL_RIGHT_INSET_WITH_METER : LEVEL_RIGHT_INSET_NO_METER;
		var right = BOARD_SIZE.X - inset;
		var top = LEVEL_TEXT_BASELINE - _level_font.GetAscent(_level_font_size);
		_level_label.OffsetLeft = 0.0f;
		_level_label.OffsetRight = right;
		_level_label.OffsetTop = top;
		_level_label.OffsetBottom = top + _level_font.GetHeight(_level_font_size);
	}

	#endregion

	#region 钱库（原版 `Board::DrawUICoinBank()`）

	/// <summary>
	/// 写钱数：顺便让左下角那块亮起来（原版 `ScoreCoin()` → `ShowCoinBank()`）
	/// </summary>
	public void set_coins(int amount, bool show = true)
	{
		_coin_bank_amount.Text = format_money(amount);
		if (show)
		{
			show_coin_bank();
		}
	}

	/// <summary>
	/// 戴夫在说话时钱库让位：原版 `DrawUICoinBank()` 里 `mCrazyDaveState != OFF` 或禅境花园
	/// 会把 `aPosX` 挪到 `450 - mX`（mX = 棋盘的屏幕平移，这里棋盘内是 0）
	/// </summary>
	public void set_dave_talking(bool active)
	{
		_dave_talking = active;
		_place_coin_bank();
	}

	public void _place_coin_bank()
	{
		// 常态按棋盘坐标 x = 57（草坪左下角）；戴夫说话让位时挪到原版的 450
		var x = _dave_talking ? COIN_BANK_DAVE_X : COIN_BANK_X;
		_coin_bank.Position = new Vector2(x, COIN_BANK_BOTTOM - _coin_bank.Size.Y);
	}

	/// <summary>
	/// 亮 10 秒，最后 0.15 秒淡掉
	/// </summary>
	public void show_coin_bank(float seconds = COIN_BANK_SHOW_SECONDS)
	{
		_coin_bank_left = Mathf.Max(seconds, COIN_BANK_FADE_SECONDS);
		_coin_bank.Visible = true;
		_apply_coin_bank_alpha(255);
	}

	public void hide_coin_bank()
	{
		_coin_bank_left = 0.0f;
		_coin_bank.Visible = false;
	}

	public bool is_coin_bank_visible()
	{
		return _coin_bank.Visible;
	}

	public string get_coin_bank_amount_text()
	{
		return _coin_bank_amount.Text;
	}

	/// <summary>
	/// 原版 `anAlpha = ClampInt(255 * mCoinBankFadeCount / 15, 0, 255)`
	/// </summary>
	public void _apply_coin_bank_alpha(int alpha)
	{
		var color = _coin_bank.Modulate;
		color.A = Mathf.Clamp((float)alpha / 255.0f, 0.0f, 1.0f);
		_coin_bank.Modulate = color;
	}

	/// <summary>
	/// 原版 `LawnApp::GetMoneyString()`：显示值 = 金币数 × 10，`$` + 千分位
	/// </summary>
	public static string format_money(int coins)
	{
		var digits = (Mathf.Max(coins, 0) * 10).ToString();
		var output = "";
		for (var i = digits.Length - 1; i >= 0; i--)
		{
			output = digits[i] + output;
			var placed = digits.Length - i;
			if (placed % 3 == 0 && i > 0)
			{
				output = "," + output;
			}
		}
		return "$" + output;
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
		_kill_final_wave_tween();
		_final_wave.Hide();
		_approach.Show();
		_play_banner_motion(_approach, _approach_base, seconds);
	}

	/// <summary>
	/// 原版最后一波：`REANIM_FINAL_WAVE` 在 UI 之上播（`Board::NextWaveComing()`：
	/// `AddReanimation(0, 30, RENDER_LAYER_ABOVE_UI, ...)`）。
	///
	/// reanim 的变换给的是**缩放后图片的左上角**（锚点也是左上角）：从 3.905 倍缩到 1 倍、
	/// 左上角从 (-302.7, 174) 走到 (220.1, 290.1)，走完停住，第 26 帧（2.17 秒）alpha 归零。
	/// 最后一帧落在 (220,290)~(561,370)，横向正好压在草坪中线上。这里逐帧照抄那张关键帧表。
	/// </summary>
	public void show_final_wave(float seconds = FINAL_WAVE_TIME)
	{
		_kill_banner_tween();
		_approach.Hide();
		_final_wave.Show();
		_final_wave.Scale = Vector2.One;
		var scale = FINAL_WAVE_FRAMES[0]["s"].AsSingle();
		_final_wave.Scale = new Vector2(scale, scale);
		_final_wave.Modulate = new Color(1.0f, 1.0f, 1.0f, FINAL_WAVE_FRAMES[0]["a"].AsSingle());
		_final_wave.Position = _final_wave_corner(0);
		_final_wave_tween = CreateTween();
		for (var i = 1; i < FINAL_WAVE_FRAMES.Count; i++)
		{
			var next_scale = FINAL_WAVE_FRAMES[i]["s"].AsSingle();
			_final_wave_tween.SetParallel(true);
			_final_wave_tween.TweenProperty(_final_wave, "position",
				_final_wave_corner(i), FINAL_WAVE_FRAME_TIME);
			_final_wave_tween.TweenProperty(_final_wave, "scale",
				new Vector2(next_scale, next_scale), FINAL_WAVE_FRAME_TIME);
			_final_wave_tween.TweenProperty(_final_wave, "modulate:a",
				FINAL_WAVE_FRAMES[i]["a"].AsSingle(), FINAL_WAVE_FRAME_TIME);
		}
		_final_wave_tween.SetParallel(false);
		_final_wave_tween.TweenInterval(Mathf.Max(seconds
			- FINAL_WAVE_FRAME_TIME * (FINAL_WAVE_FRAMES.Count - 1), 0.0f));
		_final_wave_tween.TweenCallback(Callable.From(() => _final_wave.Hide()));
	}

	/// <summary>
	/// 第 `index` 帧图片左上角的位置（场景坐标 = reanim 原点 + 关键帧偏移）
	/// </summary>
	public Vector2 _final_wave_corner(int index)
	{
		var frame = FINAL_WAVE_FRAMES[Mathf.Clamp(index, 0, FINAL_WAVE_FRAMES.Count - 1)];
		return FINAL_WAVE_ORIGIN + new Vector2(frame["x"].AsSingle(), frame["y"].AsSingle());
	}

	/// <summary>
	/// 大字整图的入场 + 出场：入场动作三选一，收尾反向滑走，最后自己收起来
	/// </summary>
	public void _play_banner_motion(Control node, Vector2 @base, float seconds)
	{
		_kill_banner_tween();
		node.PivotOffset = node.Size * 0.5f;
		node.Scale = Vector2.One;
		node.Position = @base;
		node.Modulate = new Color(1.0f, 1.0f, 1.0f, 1.0f);
		var motion = _rng.RandiRange(0, 2);
		var intro = Mathf.Min(BANNER_INTRO_SECONDS, seconds * 0.5f);
		var outro = Mathf.Min(BANNER_OUTRO_SECONDS, seconds * 0.5f);
		var hold = Mathf.Max(seconds - intro - outro, 0.0f);
		_banner_tween = CreateTween();
		switch (motion)
		{
			case 0:
				// 原版 REANIM_TEXT_FADE_ON：淡入 + 从中间横向张开
				node.Modulate = new Color(1.0f, 1.0f, 1.0f, 0.0f);
				node.Scale = new Vector2(0.2f, 1.0f);
				_banner_tween.SetParallel(true);
				_banner_tween.TweenProperty(node, "modulate:a", 1.0f, intro);
				_banner_tween.TweenProperty(node, "scale", Vector2.One, intro);
				break;
			case 1:
				// 原版 REANIM_TEXT_SLIDE_ON：从下方升上来
				node.Position = @base + new Vector2(0.0f, 46.0f);
				_banner_tween.TweenProperty(node, "position", @base, intro)
					.SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.Out);
				break;
			default:
				// 原版 REANIM_TEXT_SLIDE_DOWN：从上方落下来
				node.Position = @base - new Vector2(0.0f, 46.0f);
				_banner_tween.TweenProperty(node, "position", @base, intro)
					.SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.In);
				break;
		}
		_banner_tween.SetParallel(false);
		_banner_tween.TweenInterval(hold);
		switch (motion)
		{
			case 0:
				_banner_tween.TweenProperty(node, "modulate:a", 0.0f, outro);
				break;
			case 1:
				_banner_tween.TweenProperty(node, "position", @base - new Vector2(0.0f, 40.0f), outro);
				break;
			default:
				_banner_tween.TweenProperty(node, "position", @base + new Vector2(0.0f, 40.0f), outro);
				break;
		}
		_banner_tween.TweenCallback(Callable.From(() =>
		{
			node.Position = @base;
			node.Scale = Vector2.One;
			node.Modulate = new Color(1.0f, 1.0f, 1.0f, 1.0f);
			node.Hide();
		}));
	}

	public void _kill_banner_tween()
	{
		if (_banner_tween != null && GodotObject.IsInstanceValid(_banner_tween))
		{
			_banner_tween.Kill();
		}
		_banner_tween = null;
	}

	public void _kill_final_wave_tween()
	{
		if (_final_wave_tween != null && GodotObject.IsInstanceValid(_final_wave_tween))
		{
			_final_wave_tween.Kill();
		}
		_final_wave_tween = null;
	}

	#endregion

	#region 铲子 / 菜单

	/// <summary>
	/// 铲子解锁开关（通关 1-4 之前原版不画这块按钮；解锁 = 按钮出现且能点）
	/// </summary>
	public void set_shovel_enabled(bool enabled)
	{
		if (_shovel_enabled == enabled)
		{
			return;
		}
		_shovel_enabled = enabled;
		if (!_shovel_enabled && _shovel_held)
		{
			// 锁上时手上还拿着铲子：一并放下，别留一个看不见的按钮在手里
			_shovel_held = false;
			_sync_shovel_visual();
			EmitSignal(SignalName.shovel_toggled, false);
		}
		_sync_shovel_visible();
	}

	public bool is_shovel_held()
	{
		return _shovel_held;
	}

	/// <summary>
	/// 铲子教学期：图标按原版 `Board::DrawShovel()` 里的 `GetFlashingColor()` 刷灰闪
	/// （`mChallenge->mChallengeState == 15` 那一段；箭头指向铲子时由教程导演开）。
	/// </summary>
	public void set_shovel_flashing(bool active)
	{
		if (_shovel_flashing == active)
		{
			return;
		}
		_shovel_flashing = active;
		if (!active)
		{
			_shovel_icon.Modulate = new Color(1.0f, 1.0f, 1.0f, 1.0f);
		}
	}

	public void clear_shovel()
	{
		if (!_shovel_held)
		{
			return;
		}
		_shovel_held = false;
		_sync_shovel_visual();
		EmitSignal(SignalName.shovel_toggled, false);
	}

	/// <summary>
	/// 卡槽栏还藏着时是否单独画铲子（1-5 首周目铲子教学用；教完开战时宿主会关掉）
	/// </summary>
	public void set_shovel_independent(bool independent)
	{
		if (_shovel_independent == independent)
		{
			return;
		}
		_shovel_independent = independent;
		_sync_shovel_visible();
	}

	public void _on_shovel_clicked()
	{
		if (!_shovel_enabled)
		{
			return;
		}
		_shovel_held = !_shovel_held;
		_sync_shovel_visual();
		EmitSignal(SignalName.shovel_toggled, _shovel_held);
	}

	/// <summary>
	/// 键盘铲子（默认 Q）：与点铲子按钮同一条路（拿起 / 放下）。
	///
	/// 按钮此刻不可见就不响应：没解锁、选卡界面占着卡槽、卡槽还没落下来
	/// 这三种情况下原版也没有这块按钮可点。
	/// </summary>
	public void toggle_shovel()
	{
		if (!_shovel_button.Visible)
		{
			return;
		}
		_on_shovel_clicked();
	}

	/// <summary>
	/// 铲子按钮显隐：没解锁不画；选卡界面占着卡槽时不画；卡槽栏还没落下来时也不画
	/// （原版过场里 `mShowShovel = false`，与卡槽被藏到屏幕外是同一段时间）。
	/// 例外：1-5 首周目铲子教学期间 `_shovel_independent = true`，卡槽藏着也先画铲子。
	/// </summary>
	public void _sync_shovel_visible()
	{
		_shovel_button.Visible = _shovel_enabled && !_chooser_mode
			&& !_zombies_won_mode && (_seed_bank_revealed || _shovel_independent);
	}

	/// <summary>
	/// 原版 `Board::DrawShovel()`：铲子拿在手上时底板上那块图标不画（光标已经带着铲子了）
	/// </summary>
	public void _sync_shovel_visual()
	{
		_shovel_cursor.Visible = _shovel_held;
		_shovel_icon.Visible = !_shovel_held;
		if (_shovel_held)
		{
			_shovel_cursor.GlobalPosition = GetGlobalMousePosition() + SHOVEL_CURSOR_OFFSET;
		}
	}

	public void _on_menu_pressed()
	{
		EmitSignal(SignalName.menu_pressed);
	}

	/// <summary>
	/// 悬停换亮绿字；拖出按钮时同时复位按下态
	/// （原版 `GameButton::IsButtonDown()` 要求 `mIsDown && mIsOver`，移出就回到抬起外观）
	/// </summary>
	public void _on_menu_mouse_exited()
	{
		_set_menu_hover(false);
		_set_menu_down(false);
	}

	public void _set_menu_hover(bool hover)
	{
		_menu_label.AddThemeColorOverride("font_color",
			hover ? MENU_TEXT_HOVER : MENU_TEXT_COLOR);
	}

	/// <summary>
	/// 木牌按下 / 抬起换图，并把图与字整体挪 1 像素（原版 `DrawStoneButton()`）
	/// </summary>
	public void _set_menu_down(bool down)
	{
		var paths = down ? MENU_DOWN_TEXTURES : MENU_NORMAL_TEXTURES;
		var offset = down ? MENU_PRESS_OFFSET : Vector2.Zero;
		for (var i = 0; i < _menu_segments.Count; i++)
		{
			if (i < paths.Count)
			{
				_menu_segments[i].Texture = AssetRegistry.get_texture(paths[i]);
			}
			if (i < _menu_base_positions.Count)
			{
				_menu_segments[i].Position = _menu_base_positions[i] + offset;
			}
		}
		_menu_label.Position = _menu_label_base + offset;
	}

	#endregion

	public override void _Process(double delta)
	{
		var dt = (float)delta;
		if (_shovel_held)
		{
			_shovel_cursor.GlobalPosition = GetGlobalMousePosition() + SHOVEL_CURSOR_OFFSET;
		}
		// 插旗那一波：旗子按 100 tick 从 0 升到 14（原版 `mFlagRaiseCounter` 100 → 0）
		if (_flags.Count > 0)
		{
			var rise_step = dt / FLAG_RAISE_SECONDS;
			foreach (var entry in _flags)
			{
				if (entry["rise"].AsSingle() >= 1.0f)
				{
					continue;
				}
				if (entry["wave"].AsInt32() <= _wave)
				{
					entry["rise"] = Mathf.Min(entry["rise"].AsSingle() + rise_step, 1.0f);
				}
			}
			_apply_flag_heights();
		}
		// 铲子教学：图标按原版 `GetFlashingColor(mMainCounter, 75)` 刷灰
		if (_shovel_flashing)
		{
			_flash_seconds += dt;
			var age = (int)(_flash_seconds * 100.0f) % SHOVEL_FLASH_TICKS;
			var half = SHOVEL_FLASH_TICKS / 2;
			var gray = Mathf.Clamp(55.0f + 200.0f * Mathf.Abs(half - age) / half, 0.0f, 255.0f);
			_shovel_icon.Modulate = new Color(gray / 255.0f, gray / 255.0f, gray / 255.0f, 1.0f);
		}
		if (_coin_bank_left > 0.0f)
		{
			_coin_bank_left = Mathf.Max(_coin_bank_left - dt, 0.0f);
			if (_coin_bank_left <= 0.0f)
			{
				hide_coin_bank();
			}
			else
			{
				_apply_coin_bank_alpha((int)Mathf.Clamp(
					255.0f * _coin_bank_left / COIN_BANK_FADE_SECONDS, 0.0f, 255.0f));
			}
		}
	}
}
