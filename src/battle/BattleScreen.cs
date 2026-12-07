using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 战斗场景：进关后的装配宿主。
///
/// 职责只有三件（**战斗实体不在这里**）：
///   1. 按本关数据实例化**地图场景**（`scene.map_scene`，一图一个）并摆进 `MapSlot`；
///      装配交给 `BattleManager` —— 它调地图自己的 `BattleMap.activate()`
///      （见 `docs/模块/战斗.md` §2）；
///   2. 实例化**战斗 HUD**（`src/battle/hud/battle_hud.tscn`，原版那一圈 UI：卡槽 / 铲子 /
///      菜单 / 波次进度条 / 大字提示），把 `SeedBank` 交给它；暂停 / 失败结算这些
///      全屏面板挂在 `Overlay` 上（原版对应 NewOptionsDialog / 结算面板）；
///   3. 给关卡流程提供原子能力（选卡自动放行 / 结算 / 战斗段执行器），
///      再用 `BattleTimelineRunner` 跑 `BattleLevel.run_flow()`（流程写在关卡脚本里）。
///
/// 天降阳光也是一个挂在场景里的节点：`SunLayer`（世界层，坐标 = 原版 800x600 棋盘坐标）
/// + `SunLayer/SkySunSpawner`（节拍与生成，见 `docs/模块/阳光.md`）。
/// 本脚本只负责把管理器 / 场景数据 / 阳光层交给它，并在窗口尺寸变化时跟着棋盘重新摆位。
///
/// 层级照 Dream（`main_game_base.tscn` 的 `Suns` 4002 + `canvas_layer_card_slot.gd` 战斗期
/// `layer = -1`）：世界层 `SunLayer`（阳光 4002）→ `HudLayer`（CanvasLayer -1：卡槽栏 / 铲子
/// 按钮 / 菜单木牌 / 进度条）→ `UILayer`（CanvasLayer 10：手持物 4092 / 选卡 / 暂停 / 结算 4096）。
/// 原版 `Coin` 走 `RENDER_LAYER_COIN_BANK`(600000)：在卡槽栏（`RENDER_LAYER_UI_BOTTOM` 100000）
/// 之上、暂停类 `RENDER_LAYER_UI_TOP`(700000) 之下 —— 所以阳光必须盖住卡槽，但让给全屏面板。
/// `z_index` 只在同一个 CanvasLayer 内比较，跨层只看 `layer`。
///
/// 战斗画面上不挂自造文字：原版只有卡槽数字 / 菜单木牌字 / `APPROACHING` `FinalWave` 图片，
/// 所以本脚本不再往 HUD 甩「已拿起」「第 N 波」这类提示。唯一的一段文字是原版进关时的
/// `HOUSE_NAME` 档（「{用户名}的房子」，见 `_create_house_name_notice()`）。
///
/// 出怪：`ZombieSpawner` 订阅管理器的 `wave_started`，按 `ZombieWaves` 算出的清单放僵尸；
/// 清场判定归 `BattleManager`（最后一波发完 + 场上无存活僵尸 → `notify_battle_cleared()`）。
///
/// 进关链路：主菜单冒险过场 → `BattleLauncher.enter(entry)` → 本场景 `_ready()` 里 `take()`。
/// 退出：ESC / 右上菜单按钮 → 暂停面板 → 返回主菜单；
/// 胜利 / 失败由流程末尾的 `gain` 事件收尾：胜利先掉**本关战利品**（`gain_level_loot()`，
/// 见 `模块/战利品.md`），玩家点开、棋盘淡出完才 `finish_level()` 写进度。
/// 写完进度交给 `BattleManager.end_battle()` 发「战斗结束」事件，**本场景只在这个事件的
/// 回调 `_on_battle_ended()` 里切新场景**：颁奖屏（`AwardLauncher`）/ 下一关 / 主菜单。
///
/// 移植自 `src/battle/battle_screen.gd`（`extends Control`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleScreen : Control
{
	/// <summary>
	/// 回主菜单（与 `BattleLauncher.START_MENU_PATH` 同源）
	/// </summary>
	public const string START_MENU_SCENE = "res://src/menus/start_menu/start_menu.tscn";

	/// <summary>
	/// 战斗 HUD 场景（原版 `Board` 上的常驻 UI）
	/// </summary>
	public const string HUD_SCENE = "res://src/battle/hud/battle_hud.tscn";

	/// <summary>
	/// 图鉴场景（战斗暂停菜单里当覆盖层叠，原版是 `AlmanacDialog` 模态子对话框）
	/// </summary>
	public const string ALMANAC_SCENE = "res://src/menus/almanac_screen/almanac_screen.tscn";

	/// <summary>
	/// 选卡界面场景（原版 `SeedChooserScreen`，流程走到 `choose_card()` 时叠在 Overlay 上）
	/// </summary>
	public const string CHOOSER_SCENE = "res://src/battle/card/seed_chooser_screen.tscn";

	/// <summary>
	/// 戴夫推销卡槽的「是 / 否」框（原版 `DIALOG_STORE_PURCHASE`，见 `play_dave_sell()`）
	/// </summary>
	public const string DAVE_SELL_DIALOG_SCENE = "res://src/battle/dave/dave_sell_dialog.tscn";

	/// <summary>
	/// 选卡确认 → 面板滑出 / 镜头左移开始之间的静止段（原版 `CutScene::EndSeedChooser()` 把过场时间
	/// 设到 `TimeSeedChoserSlideOnEnd + 10` = 4260 tick，而滑出（`TimeSeedChoserSlideOffStart` = 4500）
	/// 与左移（`TimePanLeftStart` = 4500）都要等到 4500 才起，差 240 tick = 0.24 秒）
	/// </summary>
	public const float CHOOSER_CLOSE_DELAY = 0.24f;

	/// <summary>
	/// 生存模式守住一面旗后的停留（原版 `Board::FadeOutLevel()` 的 `mNextSurvivalStageCounter = 500`
	/// tick）：这段时间只有「更多僵尸即将到来！」，之后才重选卡、换下一阶
	/// </summary>
	public const float SURVIVAL_INTERLUDE_SECONDS = 5.0f;

	/// <summary>
	/// HUD 刷新间隔（秒）：波次倒计时每帧变，但没必要每帧重排 Label
	/// </summary>
	public const float HUD_REFRESH_INTERVAL = 0.1f;

	/// <summary>
	/// 出错时停留多久再回主菜单（让玩家看到原因）
	/// </summary>
	public const float ABORT_HOLD_TIME = 2.0f;

	/// <summary>
	/// 波次音效（原版 `SOUND_AWOOGA` / `SOUND_SIREN` / `SOUND_HUGE_WAVE` / `SOUND_FINALWAVE`）
	/// </summary>
	public const string SFX_AWOOGA = "res://pak/sounds/awooga.ogg";

	public const string SFX_SIREN = "res://pak/sounds/siren.ogg";

	public const string SFX_HUGE_WAVE = "res://pak/sounds/hugewave.ogg";

	public const string SFX_FINAL_WAVE = "res://pak/sounds/finalwave.ogg";

	/// <summary>
	/// 失败过场音效（原版 `SOUND_LOSEMUSIC` / `SOUND_CHOMP` ×2 / `SOUND_SCREAM`）
	/// </summary>
	public const string SFX_LOSE_MUSIC = "res://pak/sounds/losemusic.ogg";

	public const string SFX_CHOMP = "res://pak/sounds/chomp.ogg";

	public const string SFX_SCREAM = "res://pak/sounds/scream.ogg";

	/// <summary>
	/// 失败血字动画：原版 `REANIM_ZOMBIESWON`（`pak/reanim/ZombiesWon.reanim`，R2GA 烤成一条 1 秒整轴）
	///
	/// pak 里是 `ZombiesWon.jpg` + 同名 `_` 灰度蒙版，运行时不拼：蒙版已烘进 alpha 放
	/// `assets/reanim/effects/zombies_won/ZombiesWon.png`（与泳池水面同一套做法）。
	/// </summary>
	public const string ZOMBIES_WON_SCENE = "res://assets/reanim/effects/zombies_won/ZombiesWon.tscn";

	public static readonly StringName ZOMBIES_WON_ANIMATION = "ALL_ANIMS";

	/// <summary>
	/// 原版 `mAnimRate = 12`，reanim 数据是 24fps → 半速（12 帧血字放大正好 1 秒）
	/// </summary>
	public const float ZOMBIES_WON_ANIM_SPEED = 0.5f;

	/// <summary>
	/// 失败过场时间轴（原版 `CutScene.cpp` 的 `LostTime*`，单位秒 = tick / 1000）
	/// </summary>
	public const float ZOMBIES_WON_PAN_START = 1.5f;

	public const float ZOMBIES_WON_PAN_SECONDS = 2.0f;

	public const float ZOMBIES_WON_CHOMP_FIRST = 5.1f;

	public const float ZOMBIES_WON_CHOMP_SECOND = 5.6f;

	public const float ZOMBIES_WON_SPLASH_AT = 6.0f;

	public const float ZOMBIES_WON_SHAKE_START = 7.0f;

	public const float ZOMBIES_WON_SHAKE_END = 8.0f;

	public const float ZOMBIES_WON_END = 11.0f;

	/// <summary>
	/// 全屏压暗：原版 `fullscreen` 轨道（alpha 0 → 0.5，12 帧 @12fps ≈ 0.92 秒）画一张满屏黑。
	/// 另一条 `fullscreen2` 名字不是 `fullscreen`，`Reanimation::DrawTrack()` 直接 return false，不参与合成。
	/// </summary>
	public const float ZOMBIES_WON_FADE_ALPHA = 0.5f;

	public const float ZOMBIES_WON_FADE_SECONDS = 0.9167f;

	/// <summary>
	/// 压暗在 `FADE_Z_INDEX`(4095 胜利白场) 之下、血字之上；都压在 HUD / 手持物之上
	/// </summary>
	public const int ZOMBIES_WON_FADE_Z_INDEX = 4093;

	public const int ZOMBIES_WON_SPLASH_Z_INDEX = 4094;

	/// <summary>
	/// 失败结算对话框右上角的「主菜单」石按钮：原版 `GameOverDialog` 构造里
	/// `mMenuButton-&gt;Resize(635 - mX + wideScreenOffsetX, -10 - mY + wideScreenOffsetY, 163, 46)`
	/// —— 对话框局部坐标换算回屏幕后就是棋盘原点 + (635, -10)
	/// </summary>
	public static readonly Vector2 GAME_OVER_MENU_OFFSET = new Vector2(635.0f, -10.0f);

	/// <summary>
	/// 手持植物卡时，跟手预览相对鼠标的偏移（照原版 `CursorObject`）
	///
	/// 原版 `CursorObject::Update()` 把光标框摆在鼠标 `(-25, -35)`，`Draw()` 里植物再落在框内
	/// `(-10, PlantDrawHeightOffset - 10 - 15)` —— 合计约 `(-35, -60)`（地面植物 heightOffset = 0）。
	/// 植物锚点 = 格子左上（R2GA 场景原点就是 reanim 原点），所以悬停格子中心时它正对格子。
	/// 缩放保持 1.0：跟手这株必须和种下去的**一样大**，原版也不缩。
	/// </summary>
	public static readonly Vector2 HAND_PREVIEW_OFFSET = new Vector2(-35.0f, -60.0f);

	/// <summary>
	/// 僵尸卡放到草坪时的水平偏移（原版 `mPosX = GridToPixelX(col) - 30`，我是僵尸同口径）
	/// </summary>
	public const float ZOMBIE_CARD_PLACE_OFFSET = 30.0f;

	/// <summary>
	/// 进关「{用户名}的房子」白字（原版 `MessageWidget` 的 HOUSE_NAME 档）
	/// </summary>
	public const string HOUSE_NAME_NOTICE_SCENE = "res://src/battle/hud/house_name_notice.tscn";

	/// <summary>
	/// 没有用户档时的兜底名字（与主菜单的同名常量同口径）
	/// </summary>
	public const string PLACEHOLDER_PLAYER_NAME = "玩家";

	/// <summary>
	/// 「准备…安放…植物」：原版 `REANIM_READYSETPLANT`（`pak/reanim/StartReadySetPlant.reanim`），
	/// 由 R2GA 烤成一条整轴动画，三张字卡的出现 / 弹跳 / 缩放全在轨道里
	/// （转换口径见 `docs/模块/植物.md` §3，产物与其他一次性特效同放 `assets/reanim/effects/`）
	/// </summary>
	public const string READY_SET_SCENE = "res://assets/reanim/effects/ready_set_plant/StartReadySetPlant.tscn";

	/// <summary>
	/// R2GA 产物里的动画名：这条 reanim 没有 `anim_*` 分段，整条时间轴就叫 `ALL_ANIMS`
	/// </summary>
	public static readonly StringName READY_SET_ANIMATION = "ALL_ANIMS";

	/// <summary>
	/// 原版 `CutScene::Update()`：`AddReanimation(400, 324, RENDER_LAYER_SCREEN_FADE, REANIM_READYSETPLANT)`
	/// —— (400, 324) 是 reanim 自己的原点（三张字卡的偏移已烘在轨道里），按棋盘坐标量
	/// </summary>
	public static readonly Vector2 READY_SET_ORIGIN = new Vector2(400.0f, 324.0f);

	/// <summary>
	/// 整条时间轴时长（`StartReadySetPlant.tscn` 21 帧 @12fps = 1.75 秒；原版该段 1830 tick）
	/// </summary>
	public const float READY_SET_SECONDS = 1.75f;

	/// <summary>
	/// 原版 `SOUND_READYSETPLANT`，与字卡同时起
	/// </summary>
	public const string READY_SET_SOUND = "res://pak/sounds/readysetplant.ogg";

	/// <summary>
	/// 关卡结束的战利品（原版 `Coin` 的关卡奖励那几支，见 `模块/战利品.md`）
	/// </summary>
	public const string LOOT_SCENE = "res://src/battle/loot/loot_drop.tscn";

	/// <summary>
	/// 卡面场景：种子包类战利品直接掉整张卡（原版 `DrawSeedPacket()`，不套礼盒）
	/// </summary>
	public const string PACKET_SCENE = "res://src/battle/card/seed_packet_ui.tscn";

	/// <summary>
	/// 战利品掉在棋盘上的位置兜底（最后一只僵尸的位置取不到时 = 草坪中央）
	/// </summary>
	public static readonly Vector2 LOOT_FALLBACK_CELL = new Vector2(400.0f, 300.0f);

	/// <summary>
	/// 战利品在棋盘上的可落范围（点在屏幕外就点不到了）
	/// </summary>
	public const float LOOT_BOARD_X_MIN = 80.0f;

	public const float LOOT_BOARD_X_MAX = 720.0f;

	public const float LOOT_BOARD_Y_MIN = 140.0f;

	public const float LOOT_BOARD_Y_MAX = 540.0f;

	/// <summary>
	/// 种子包战利品落地时画多大（原版奖励就是 50x70 的整张卡，1 倍）
	/// </summary>
	public const float LOOT_SEED_SCALE = 1.0f;

	/// <summary>
	/// 等玩家点开战利品的轮询间隔（原版奖励**不会自己消失**，这里也不设超时）
	/// </summary>
	public const float LOOT_WAIT_STEP = 0.05f;

	/// <summary>
	/// 点开时飞散出来的币（原版 `Coin::FanOutCoins()`）：三种币各一个场景，按币种取
	/// </summary>
	public static readonly GodotDictionary COIN_SCENES = new GodotDictionary
	{
		{ (Variant)"gold", (Variant)"res://src/battle/coin/gold_coin.tscn" },
		{ (Variant)"silver", (Variant)"res://src/battle/coin/silver_coin.tscn" },
		{ (Variant)"diamond", (Variant)"res://src/battle/coin/diamond_coin.tscn" },
	};

	/// <summary>
	/// 散开初速（原版 `mVelX = 5*sinθ` / `mVelY = 5*cosθ`，每 tick）
	/// </summary>
	public const float COIN_FAN_SPEED = 5.0f;

	/// <summary>
	/// 钱袋在棋盘上的位置（原版 `UpdateCollected()` 里钱飞去的 `(49, 558)`，再补半个币的中心）
	/// </summary>
	public static readonly Vector2 COIN_BANK_BOARD_POS = new Vector2(79.0f, 580.0f);

	/// <summary>
	/// 结算前最多等飞在路上的币多久（原版是每枚当场 `AddCoins`，这里补一个上限防卡死）
	/// </summary>
	public const float COIN_SETTLE_MAX_WAIT = 3.0f;

	/// <summary>
	/// 小推车折的币从车头偏 (40, 40) 冒出来（原版 `Board::Update()` 的 `mScoreNextMowerCounter` 段）
	/// </summary>
	public static readonly Vector2 MOWER_COIN_OFFSET = new Vector2(40.0f, 40.0f);

	/// <summary>
	/// 僵尸掉钱（原版 `Board::DropLootPiece()`）：`Rand(30000)` 落在按僵尸价值放大的区间里
	/// </summary>
	public const int ZOMBIE_COIN_DROP_RANGE = 30000;

	/// <summary>
	/// 累计概率阈值（原版 `aChocolateChance + 250` / `+ 2500`；本作没有禅境花园 / 巧克力 / 商店升级，
	/// 所以盆栽与巧克力两支恒为 0，「钻石」那一支退回金币）
	/// </summary>
	public const int ZOMBIE_COIN_GOLD_CHANCE = 250;

	public const int ZOMBIE_COIN_SILVER_CHANCE = 2500;

	/// <summary>
	/// 首周目第 11 关（2-1）第 6 波后的第一枚钱必掉（原版把 `aDropHit` 直接写 1000）；
	/// 「哪一关 / 第几波之后」由关卡数据 `BattleLevel.first_coin_after_wave` 给
	/// </summary>
	public const int ZOMBIE_COIN_FIRST_HIT = 1000;

	/// <summary>
	/// 雪人僵尸倒地必掉的钻石数（原版 `DropLoot()`：`COIN_DIAMOND` × 4）
	/// </summary>
	public const int YETI_DIAMOND_COUNT = 4;

	/// <summary>
	/// 2-1 第一次捡到金 / 银币时的底部小提示（原版 `Coin::Collect()` 里的
	/// `DisplayAdvice(_S("[ADVICE_CLICKED_ON_COIN]"), MESSAGE_STYLE_HINT_FAST)`；
	/// 中文取自 `../Dream/data/strings/lawn_strings.txt`）
	/// </summary>
	public const string COIN_ADVICE_TEXT = "存钱来买更酷的道具吧！";

	/// <summary>
	/// 钱从僵尸胸前偏左冒出来（原版 `AddCoin(aCenterX - 40, aCenterY, ...)`）
	/// </summary>
	public static readonly Vector2 ZOMBIE_COIN_OFFSET = new Vector2(-40.0f, 0.0f);

	/// <summary>
	/// 掉在草坪上时落点高度的上下限（原版 `mGroundY` 钳在 80~521）
	/// </summary>
	public const float COIN_GROUND_Y_MIN = 80.0f;

	public const float COIN_GROUND_Y_MAX = 521.0f;

	/// <summary>
	/// 落地高度 = 出生点 + 45 + Rand(20)（原版 `COIN_MOTION_COIN`）
	/// </summary>
	public const float COIN_GROUND_DROP = 45.0f;

	public const int COIN_GROUND_JITTER = 20;

	/// <summary>
	/// 点开后棋盘淡出的总时长（原版 `mBoardFadeOutCounter = 600` tick）
	/// </summary>
	public const float LOOT_FADE_SECONDS = 6.0f;

	/// <summary>
	/// 淡出里「转白」的那一段（原版 `DrawFadeOut()` 只取 counter 200..0）
	/// </summary>
	public const float LOOT_FADE_WHITE_SECONDS = 2.0f;

	/// <summary>
	/// 淡出中途补一口 `SOUND_LIGHTFILL`（原版 counter == 300 那一拍，纸条关不播）
	/// </summary>
	public const float LOOT_LIGHTFILL_AT = 3.0f;

	/// <summary>
	/// 没用掉的小推车换金币：200 tick 后开换、每 40 tick 一辆（原版 `mScoreNextMowerCounter`）
	/// </summary>
	public const float MOWER_COIN_FIRST_DELAY = 2.0f;

	public const float MOWER_COIN_INTERVAL = 0.4f;

	/// <summary>
	/// 首周目这几关还不给推车换钱（原版 `CanDropLoot()`：冒险要到第 11 关）
	/// </summary>
	public const int MOWER_COIN_MIN_LEVEL = 11;

	/// <summary>
	/// 白场层号（压在战利品上面；颁奖屏已经是独立场景，不再叠在这一层）
	/// </summary>
	public const int FADE_Z_INDEX = 4095;

	/// <summary>
	/// 战利品落地那一拍的音效（原版 `FOLEY_SPAWN_SUN`，pak 没有对应 foley，用清脆的 chime）
	/// </summary>
	public const string SFX_LOOT_SPAWN = "res://pak/sounds/chime.ogg";

	/// <summary>
	/// 胜利音效（原版 `Board::FadeOutLevel()` → `FOLEY_WINMUSIC`，玩家点开战利品后才响）
	/// </summary>
	public const string SFX_WIN_MUSIC = "res://pak/sounds/winmusic.ogg";

	/// <summary>
	/// 淡出中途 / 推车换钱的音效（原版 `SOUND_LIGHTFILL` / `SOUND_POINTS`）
	/// </summary>
	public const string SFX_LIGHTFILL = "res://pak/sounds/lightfill.ogg";

	public const string SFX_POINTS = "res://pak/sounds/points.ogg";

	/// <summary>
	/// 进关参数（`AdventureProgress.build_entry()` 的形状）
	/// </summary>
	private GodotDictionary _entry = new GodotDictionary {  };

	/// <summary>
	/// 本关场景设置（地形 / 昼夜 / 底图 / 地图场景）
	/// </summary>
	private BattleSceneSetting _scene_setting = null;

	/// <summary>
	/// 本关定义（参数 + run_flow + 钩子）
	/// </summary>
	private BattleLevel _level_def = null;

	/// <summary>
	/// 本关地图（`scene.map_scene`；装配由战斗管理器调 `BattleMap.activate()` 完成）
	/// </summary>
	private BattleMap _map = null;

	/// <summary>
	/// 战斗 HUD（原版那一圈常驻 UI）
	/// </summary>
	private BattleHud _hud = null;

	/// <summary>
	/// 手持物系统（植物卡 / 铲子 / 以后的道具都从这里拿在鼠标上）
	/// </summary>
	private HandSystem _hand = null;

	/// <summary>
	/// 玉米加农炮的防误点：点炮身那一拍的时间 / 位置（原版 `mCobCannonCursorDelayCounter = 30` tick、半径 100）
	/// </summary>
	private int _cob_aim_ms = 0;

	private Vector2 _cob_aim_click = Vector2.Zero;

	/// <summary>
	/// 目标格子上的半透明幽灵（挂在草坪层里，随鼠标格子走）
	/// </summary>
	private PlantPlacementPreview _placement_preview = null;

	/// <summary>
	/// 手持物可操作格子的四角框提示（挂地形层，见 `OperationHintOverlay`）
	/// </summary>
	private OperationHintOverlay _operation_hints = null;

	/// <summary>
	/// 调试显示：植物 / 僵尸的碰撞箱与血量条（挂草坪层最上面，见 `EntityDebugOverlay`）
	/// </summary>
	private EntityDebugOverlay _debug_overlay = null;

	/// <summary>
	/// 自动收集（阳光 / 钱币）：外挂节点，掉落物本体不认识这个设置（见 `AutoCollector`）
	/// </summary>
	private AutoCollector _auto_collector = null;

	/// <summary>
	/// 「显示僵尸受伤」的伤害数字层：订阅 `entity.damaged`，僵尸本体不参与（见 `DamageNumberLayer`）
	/// </summary>
	private DamageNumberLayer _damage_numbers = null;

	/// <summary>
	/// 原版没有的键鼠扩展（滑动收集 / 卡槽 / 铲子 / 一键收集，见 `BattleExtras`）
	/// </summary>
	private BattleExtras _extra_input = null;

	/// <summary>
	/// 本场战斗的管理器（每场一个：流程 / 卡槽 / 地图 / 植物 / 僵尸 / 胜负都归它）
	/// </summary>
	private BattleManager _manager = null;

	/// <summary>
	/// 出怪执行器（每场一个：订阅波次信号，把本波僵尸放进场）
	/// </summary>
	private ZombieSpawner _spawner = null;

	/// <summary>
	/// 战斗段执行器（`battle_flow` 表里的流程实例；与 `_manager.get_flow()` 同一个对象）
	/// </summary>
	private BattleFlow _flow = null;

	/// <summary>
	/// 出战卡槽的逻辑状态（阳光 / 冷却 / 拿起的是哪张）
	/// </summary>
	private SeedBank _seed_bank = null;

	/// <summary>
	/// 流程驱动器
	/// </summary>
	private BattleTimelineRunner _timeline = null;

	/// <summary>
	/// 是否已经开始切场景（防重复退出；流程协程据此自行退出）
	/// </summary>
	private bool _leaving = false;

	/// <summary>
	/// 是否已经结算过（`gain` 与驱动器兜底都调 `finish_level()`，这里保证只结算一次）
	/// </summary>
	private bool _level_finished = false;

	/// <summary>
	/// 本关掉出来的战利品（结算面板显示用；没掉 / 失败时是 null）
	/// </summary>
	private LootDef _level_loot = null;

	/// <summary>
	/// 本关是不是重打（原版 `mIsReplay`）：掉奖励那一拍定格，结算 / 推车换钱都看它
	/// </summary>
	private bool _level_is_replay = false;

	/// <summary>
	/// 本关战利品入账的金币（写进通关记录；原版关卡奖励本身不给钱，模组战利品可以配）
	/// </summary>
	private int _level_coins = 0;

	/// <summary>
	/// 还在飞向钱袋、尚未记账的币数（结算前要等它们落袋）
	/// </summary>
	private int _coins_in_flight = 0;

	/// <summary>
	/// 本关已经掉过僵尸钱（原版 `mDroppedFirstCoin`：2-1 那枚「必掉」只给一次）
	/// </summary>
	private bool _first_coin_dropped = false;

	/// <summary>
	/// 本关已经弹过「存钱来买更酷的道具吧！」（原版 `mHelpDisplayed[ADVICE_CLICKED_ON_COIN]`，一局一次）
	/// </summary>
	private bool _coin_advice_shown = false;

	/// <summary>
	/// 最后一只僵尸倒下的位置（棋盘坐标；战利品就掉在那里，原版掉最后一只僵尸处）
	/// </summary>
	private Vector2 _last_zombie_death = Vector2.Zero;

	/// <summary>
	/// 场上还没被点开的战利品（退出关卡时要一起清掉）
	/// </summary>
	private LootDrop _loot_drop = null;

	/// <summary>
	/// 点开战利品后的全屏白场（原版 `mBoardFadeOutCounter` 那段）
	/// </summary>
	private ColorRect _fade_rect = null;

	/// <summary>
	/// HUD 累计时间
	/// </summary>
	private float _hud_accum = 0.0f;

	/// <summary>
	/// 暂停菜单里打开的图鉴覆盖层（原版 `AlmanacDialog` 的模态子对话框）
	/// </summary>
	private Control _almanac = null;

	/// <summary>
	/// 图鉴关掉之后要不要把暂停菜单亮回来（从暂停菜单进 = 要；从选卡界面进 = 不要）
	/// </summary>
	private bool _almanac_returns_to_pause = false;

	/// <summary>
	/// 确认框点「是」之后要执行的动作（`restart` / `menu`；空 = 没开着）
	/// </summary>
	private StringName _confirm_action = "";

	/// <summary>
	/// 本场选卡界面（`choose_card()` 期间存在，确认后销毁）
	/// </summary>
	private SeedChooserScreen _chooser = null;

	/// <summary>
	/// 教程（1-1 / 1-2 / 1-5）：提示条 + 箭头 + 草皮闪烁 + 进度计数，全在导演里
	/// </summary>
	private TutorialDirector _tutorial = null;

	/// <summary>
	/// 展示僵尸阶段摆在街道上的预览群（相机归位时清掉）
	/// </summary>
	private ZombiePreview _zombie_preview = null;

	/// <summary>
	/// 坚果保龄球：红线 + 发射（原版 `IsWallnutBowlingLevel()` 那一支）
	/// </summary>
	private BowlingMode _bowling = null;

	/// <summary>
	/// 打僵尸：墓碑放怪 / 锤子命中
	/// </summary>
	private WhackAZombieDirector _whack = null;

	/// <summary>
	/// 打僵尸：锤子光标（UILayer，屏幕坐标）
	/// </summary>
	private HammerCursor _hammer = null;

	/// <summary>
	/// 僵尸迷阵 / 旋风：整块三消盘面、拖动 / 旋转、配对结算、弹坑与升级包
	/// </summary>
	private BeghouledMode _beghouled = null;

	/// <summary>
	/// 砸罐子：罐子层 + 整关批次流程（挂在本场景下，不占战斗管理器）
	/// </summary>
	private ScaryPotDirector _pots = null;

	/// <summary>
	/// 砸罐子：草坪上还没捡的可用种子包（换批 / 退出时一起清）
	/// 我是僵尸：植物纸板盘 + 脑子 + 轮次流程
	/// </summary>
	private IzombieDirector _izombie = null;

	/// <summary>
	/// 拉霸：卡槽三格卷轴 + 拉杆 + 配对奖励（原版 `IsSlotMachineLevel()` 那一支）
	/// </summary>
	private SlotMachineMode _slot_machine = null;

	/// <summary>
	/// 玩家是否已被允许操作草坪（教程排在开战之前，靠 `allow_operation()` 放开）
	/// </summary>
	private bool _operation_allowed = false;

	/// <summary>
	/// 失败过场是否已经起过（`_on_battle_ended` 可能被补发，只起一次）
	/// </summary>
	private bool _zombies_won_started = false;

	/// <summary>
	/// 失败过场最后压在画面上的黑场（结算面板下面那层）
	/// </summary>
	private ColorRect _zombies_won_fade = null;

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:312");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:382");
	}

	/// <summary>
	/// 键盘：`空格` = 暂停 / 继续，`Esc` = 游戏菜单（本工程里两者落到同一块暂停面板）。
	///
	/// 原版 `Board::KeyDown()`：`RETURN` / `SPACE` → `DoPauseDialog()`（GAME PAUSED 弹窗），
	/// `ESCAPE` → `DoNewOptions(false)`（游戏菜单木牌面板）；本工程两种入口落到同一块暂停面板上。
	/// 卡槽 1~0 / 铲子 Q / 一键收集 A 这些**原版没有**的键，统一由 `BattleExtras` 自己收
	/// （见 `_create_assists()`），本函数只剩原版那两下。
	///
	/// 用 `_input` 而不是 `_unhandled_input`：面板里的按钮会持有焦点，空格会被 GUI 先当成
	/// 「按下当前焦点按钮」吃掉，导致「空格呼出 / 恢复」时好时坏（`../Dream` 同款处理）。
	/// </summary>
	public override void _Input(InputEvent @event)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:400");
	}

	/// <summary>
	/// 空格只在**正式开打**后当暂停键
	/// （开场过场 / 选卡自动放行期间不弹暂停；原版过场里也归过场）
	/// </summary>
	public bool _can_pause_by_key()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:422");
	}

	#region 外挂辅助（`BattleExtras` 问的几个只读条件 / 转发）

	/// <summary>
	/// 滑动收集的放行条件：没在离场 / 操作已放开 / 手上没东西 / 没开暂停面板 / 没开图鉴
	/// </summary>
	public bool _can_slide_collect()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:428");
	}

	/// <summary>
	/// 战斗快捷键的放行条件：没在离场 / 操作已放开 / 没开选卡 / 暂停 / 图鉴
	/// </summary>
	public bool _can_use_hotkeys()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:437");
	}

	/// <summary>
	/// 卡槽快捷键：第 [param slot] 槽（1 起）→ HUD 的点卡同一条路
	/// </summary>
	public void _activate_card_slot(int slot)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:444");
	}

	/// <summary>
	/// 铲子快捷键：→ HUD 的铲子按钮同一条路
	/// </summary>
	public void _toggle_shovel_hotkey()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:450");
	}

	#endregion

	#region 进关装配

	/// <summary>
	/// 校验进关参数、取场景 / 关卡定义、实例化地图；失败时提示并回主菜单
	/// </summary>
	public bool _setup_level()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:458");
	}

	/// <summary>
	/// 实例化本关地图场景并摆进 `MapSlot`（装配交给战斗管理器，保证层序：地图 &lt; HUD &lt; 手持物）
	/// </summary>
	public bool _create_map()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:477");
	}

	/// <summary>
	/// 建出战卡槽：本关卡组（解锁进度 / 关卡固定卡组）+ 初始阳光
	///
	/// 卡槽只做「显示 / 拿起 / 冷却」，种植由地图的 `Lawn` 层接（届时调 `SeedBank.try_use()`）。
	/// </summary>
	public void _create_seed_bank()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:495");
	}

	/// <summary>
	/// 建战斗 HUD：卡槽 / 铲子 / 菜单 / 波次进度条 / 大字提示
	/// </summary>
	public bool _create_hud()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:525");
	}

	/// <summary>
	/// 把 HUD / 阳光层摆到棋盘位置（底图按原图比例居中，800x600 在 1066x600 视口里左沿是 133）
	/// </summary>
	public void _place_layers()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:554");
	}

	/// <summary>
	/// 进关的「{用户名}的房子」白字：原版 `CutScene::StartLevelIntro()` 在过场一开始就
	/// `DisplayAdvice(aHouseMessage, MESSAGE_STYLE_HOUSE_NAME)`（2.5 秒后淡出，时长见 `HouseNameNotice`）。
	///
	/// 原版对生存 / 挑战模式改显挑战名，那些模式还没移植，这里先只做冒险关卡。
	/// </summary>
	public void _create_house_name_notice()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:573");
	}

	/// <summary>
	/// 生存模式「已完成几面旗」：原版按**已完成阶数**算，不算本阶正在打的进度
	/// </summary>
	public string _survival_flags_text()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:599");
	}

	/// <summary>
	/// 进关房屋名 = 当前用户名 + 场地后缀
	/// （原版 `TodReplaceString(aHouseMessage, "{PLAYER}", mApp-&gt;mPlayerInfo-&gt;mName)`）
	/// </summary>
	public string _house_name_text()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:610");
	}

	/// <summary>
	/// 场地后缀照原版 `CutScene::StartLevelIntro()` 按背景类型选：
	/// `[PLAYERS_HOUSE]`（前院）/ `[PLAYERS_BACKYARD]`（后院）/ `[PLAYERS_ROOF]`（屋顶）
	/// </summary>
	public string _house_name_suffix()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:618");
	}

	/// <summary>
	/// 造战斗段执行器并套参数；开打由流程事件决定，这里只准备实例
	///
	/// 波次的「什么时候发生什么」全在 `BattleFlow` 里（原版 `Board::UpdateZombieSpawning()`），
	/// 本脚本只把它的提示信号接到 HUD / 音效上：大波预告、首波 / 旗帜波警报、最后一波大字与音效。
	/// </summary>
	public bool _create_flow()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:634");
	}

	/// <summary>
	/// 右下角关卡名（原版 `Board::DrawLevel()`：`[LEVEL] + GetStageString()`）
	///
	/// 冒险 = 「关卡1-1」；生存 = 挑战名 + 「 - N面旗帜完成」（原版 `GetSurvivalFlagsCompleted()`）；
	/// 迷你游戏 / 其它挑战直接用关卡显示名。
	/// </summary>
	public string _level_name_text()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:660");
	}

	/// <summary>
	/// 原版 `[FLAGS_COMPLETED]`：`{FLAGS}面旗帜完成`，`{FLAGS}` 由 `Pluralize` 给「1轮 / N轮」
	/// </summary>
	public string _flags_completed_text(int flags)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:674");
	}

	/// <summary>
	/// 建本场战斗的管理器：把已经装配好的流程 / 卡槽 / 地图交给它，事件从它转发
	///
	/// 管理器每场一个、挂在战斗场景下（随场景销毁），是战斗状态的唯一出口：
	/// 植物 / 僵尸、阳光、波次、胜负都从它的信号走，本脚本只把事件接到 HUD。
	/// </summary>
	public bool _create_manager()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:684");
	}

	/// <summary>
	/// 建本关的「模式节点」：只有某些关 / 某个模式才成立的东西都住进各自的目录
	/// （`src/battle/bowling` / `pot` / `whack` / `izombie` / `tutorial` / `boss`）。
	///
	/// 本函数只做「按关卡开关建节点 + 交给它管理器 / 关卡 / 宿主」；模式内部的流程与表现
	/// 全在节点里。加新迷你游戏时**不要**往本脚本里加分支，照这些节点写一个新的。
	/// </summary>
	public void _create_modes()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:730");
	}

	/// <summary>
	/// 显示 / 隐藏保龄球红线（1-5 戴夫台词「我们去玩保龄球！」念到时显示；幂等）
	/// </summary>
	public void show_bowling_stripe(bool visible = true)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:748");
	}

	/// <summary>
	/// 建出怪执行器：本关允许种类取 `_level_def.allowed_zombies`，每波由关卡的
	/// `on_wave_started()` 先跑（本脚本的回调连在它前面），再由它放僵尸。
	///
	/// 失败只告警不中断：没有出怪时 `BattleManager` 的清场判定会卡在「本场没出过怪」，
	/// 表现为打不完，但地图 / 卡槽仍可用，比直接退出关卡好排查。
	/// </summary>
	public void _create_spawner()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:758");
	}

	/// <summary>
	/// 天降阳光：节点本身在 `battle_screen.tscn` 的 `SunLayer` 下，这里把这一场的
	/// 管理器 / 场景数据 / 阳光层 / 「本关掉不掉天降」交给它，再注入点击优先级策略
	///
	/// `drop_sky_sun == false`（夜晚关 / 传送带关）只是不掉**天空**阳光，
	/// 向日葵产的照样要落 —— 所以不能像以前那样连 `setup()` 都跳过。
	/// </summary>
	public void _create_sun_spawner()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:773");
	}

	/// <summary>
	/// 阳光这一下能不能吃左键（原版 `Board::MouseHitTest()` 的先后：手持物 → 卡槽条 → 阳光）
	///
	/// 拿卡 / 铲子时不归阳光：事件落空后由 `HandSystem._unhandled_input` 接走，这一下是种 / 铲
	/// （原版 Coin 那时根本不在命中列表里）。点在卡槽条整条木条上也归卡槽（原版先问
	/// `mSeedBank-&gt;MouseHitTest()`），否则阳光飘到卡槽上方那一小会儿会把选卡点掉。
	///
	/// [param at_world] 是 800x600 世界画布（相机之前）里的点，卡槽矩形是屏幕坐标，先换过去。
	/// </summary>
	public bool _can_pick_sun(Vector2 at_world)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:789");
	}

	/// <summary>
	/// 子弹 × 僵尸的碰撞层（原版 `Projectile::CheckForCollision()`）：每帧在战斗场景里跑一遍
	///
	/// 子弹自己只管飞，命中判定收在这一层，见 `BulletCollision` 的说明。
	/// </summary>
	public void _create_bullet_collision()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:805");
	}

	/// <summary>
	/// 植物产阳光：植物发事件（位置 / 面值 / 宿主），这里交给阳光生成器落一颗
	///
	/// 走事件而不是让植物直接找阳光层：植物不认识 UI 层，阳光层也不认识植物（红线 6）。
	/// </summary>
	public void _connect_sun_requests()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:815");
	}

	public void _on_sun_spawn_requested(GodotDictionary payload)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:822");
	}

	/// <summary>
	/// 金盏花产钱：板坐标 → 屏幕坐标，落一枚会弹跳的 `COIN_MOTION_COIN` 钱
	///
	/// 与僵尸掉钱同一套落地 / 撞边 / 淡出（`CoinBase.setup_ground()`）；区别只是出生点来自植物。
	/// </summary>
	public void _on_coin_spawn_requested(GodotDictionary payload)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:834");
	}

	/// <summary>
	/// 吸金菇：挑离它最近的一枚「已经能捡」的钱，让它飞进钱袋
	///
	/// 原版 `FindGoldMagnetTarget()`：全场找 `mCoinAge &gt;= 50`、还没被收、值钱的最近一枚。
	/// 本作的币挂在 `UILayer`（屏幕坐标，节点原点 = 币心），盘面坐标要减掉棋盘原点再比距离。
	/// 吸到就回填 `found = true`，让植物那边播 `anim_attract`。
	/// </summary>
	public void _on_coin_magnet_requested(GodotDictionary payload)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:869");
	}

	/// <summary>
	/// 模仿者变身：植物只发事件，换株的记账（占格 / z 序 / 事件）由管理器做
	/// </summary>
	public void _on_plant_morph_requested(GodotDictionary payload)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:896");
	}

	public override void _ExitTree()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:905");
	}

	/// <summary>
	/// 建手持物系统：挂进 `UILayer`（CanvasLayer 10），z 只跟同层的全屏面板比较
	///
	/// 层级照原版 `Board::Draw()`：`mSeedBank-&gt;Draw()`（Board.cpp 8771）之后才画
	/// `mCursorObject-&gt;Draw()`（9583），所以跟手的植物要**盖住卡槽 / 铲子 / 菜单**。
	/// 卡槽栏在 `HudLayer`（CanvasLayer -1），层号已经低于本层，跟手的植物自然压在它上面；
	/// 同层里 `Overlay` 的 4096 仍压住手持物（`HandSystem` 自己取 4092）。
	/// 手持物本身是屏幕坐标的东西（原版 `CursorObject` 只减宽屏偏移、不跟镜头），
	/// 挂进 `UILayer` 正好免掉相机变换；落格幽灵 `PlantPlacementPreview` 仍留在草坪层跟着地图走。
	/// 卡 / 铲子的「拿起 → 点草坪 → 触发」都走这里；具体做什么由 `HeldItem.callback` 决定。
	/// </summary>
	public bool _create_hand()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:919");
	}

	/// <summary>
	/// 打僵尸：墓碑放怪机关 + 锤子光标
	///
	/// 机关挂在本场景下（只跑逻辑，不画东西）；光标挂 `UILayer`，与手持物同一套屏幕坐标。
	/// 光标显示条件每帧现问 `_can_show_hammer()`：拿着卡片 / 铲子时让位，空手才露锤子。
	/// </summary>
	public void _create_whack_system()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:933");
	}

	/// <summary>
	/// 僵尸迷阵 / 旋风：整块盘面逻辑挂在本场景下（只跑逻辑，画面件自己挂草坪层）
	/// </summary>
	public void _create_beghouled_system()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:951");
	}

	public BeghouledMode get_beghouled()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:966");
	}

	/// <summary>
	/// 建砸罐子的罐子层（原版 `Challenge` 的 `ScaryPotterPopulate` / 开罐那套）
	///
	/// 挂在本场景下（不是 `UILayer`）：罐子是棋盘坐标的东西，跟着地图走。
	/// 真正摆罐要等流程的 `spawn_pots()`；这里只装好、接上信号。
	/// </summary>
	public void _create_pot_system()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:974");
	}

	/// <summary>
	/// 建我是僵尸的导演（纸板植物盘 / 脑子 / 一轮吃完判定 / 整关流程）
	///
	/// 与砸罐子同一分工：逻辑挂在场景下，场上东西由导演摆；不再画额外 UI。
	/// </summary>
	public void _create_izombie_system()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:988");
	}

	/// <summary>
	/// 拉霸（关卡 `run_flow()` 的 `begin_slot_machine()` 调）：机身 / 卷轴 / 拉杆整套
	///
	/// 必须在 HUD 与卡槽都装配好之后才建（`SlotMachineView` 要往卡槽控件上挂），
	/// 所以不放在 `_ready` 的 `_create_modes()` 里，而由关卡流程在合适时机喊一声。
	/// </summary>
	public void setup_slot_machine()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1003");
	}

	#region 解谜模式转发（关卡脚本只认这几个名字，实现全在导演里）

	/// <summary>
	/// 砸罐子：摆第 [param index] 批罐子（流程 `spawn_pots()` 调）
	/// </summary>
	public void spawn_pot_batch(int index, GodotArray batches = null)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1018");
	}

	/// <summary>
	/// 砸罐子整关：开打 → 一批批清 → 批间清场 / 戴夫台词 / 摆下一批 → 判胜
	/// </summary>
	public void run_pot_battle(GodotArray batches = null, GodotArray dialogs = null, bool endless = false)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1024");
	}

	/// <summary>
	/// 我是僵尸整关：摆盘 → 放 5 颗脑子 → 玩家放僵尸吃脑 → 普通关吃完判胜 / 无尽关换轮
	/// </summary>
	public void run_izombie_battle(bool endless = false)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1030");
	}

	#endregion

	/// <summary>
	/// 锤子光标现在该不该露：操作已放开、空手、没被选卡 / 暂停 / 图鉴 / 设置挡着
	/// </summary>
	public bool _can_show_hammer()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1039");
	}

	/// <summary>
	/// 空手点草坪：
	///   · 打僵尸 → 挥锤砸僵尸（原版 `CURSOR_TYPE_HAMMER` 分支）；
	///   · 砸罐子 → 抡锤砸罐子（原版 `Board::MouseDown()` 的 `GRIDITEM_SCARY_POT` 分支）；
	///   · 其它关 → 不接（种植物 / 铲子走手持物的回调）。
	///
	/// 用 `_unhandled_input`：卡槽 / 阳光 / 面板 / 草坪上的种子包先吃掉的点击不会落到这里。
	/// </summary>
	public override void _UnhandledInput(InputEvent @event)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1054");
	}

	/// <summary>
	/// 找落点处「已经就绪」的玉米加农炮（占两格，按 140 宽的碰撞框判，不按格找）
	/// </summary>
	public Plant _find_ready_cob_cannon(Vector2 board_point)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1094");
	}

	/// <summary>
	/// 把一株就绪的玉米加农炮端进手里：手持物换成「瞄准光标」，下一次点草坪就开炮
	/// </summary>
	public bool _begin_cob_aim(Plant cannon, Vector2 click_point)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1109");
	}

	/// <summary>
	/// 玉米炮的瞄准光标：原版 `IMAGE_COBCANNON_TARGET`（`CobCannon_target.png`）
	/// </summary>
	public CanvasItem _make_cob_target_preview()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1128");
	}

	/// <summary>
	/// 瞄准光标点草坪：按点中的位置开炮（落点取鼠标点，不吸附格心）
	/// </summary>
	public bool _on_hand_fire_cob(HeldItem item, Vector2 at)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1136");
	}

	/// <summary>
	/// 建「目标格子半透明幽灵」：挂进草坪层（与植物同一套 800x600 坐标），换卡 / 收起由卡的回调驱动
	///
	/// 没有地图（装配失败）时没有格子可算，直接不建。
	/// </summary>
	public void _create_placement_preview()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1163");
	}

	/// <summary>
	/// 「这一格能不能用这张卡」的统一出口：模式节点回答，普通关退回管理器
	///
	/// `PlantPlacementPreview` 与 `_can_plant_hint` 都走这里，省得各自记一套模式分支。
	/// </summary>
	public string _placement_reject_reason(int card_index, int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1177");
	}

	/// <summary>
	/// 本关是不是允许把卡槽里的僵尸卡放到草坪（只有 `BattleLevel.can_place_zombie_cards` 的关）
	/// </summary>
	public bool _allows_zombie_card_placement()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1191");
	}

	/// <summary>
	/// 卡槽第 [param card_index] 张是不是僵尸卡（我是僵尸 / 测试沙盒的选卡第二页）
	/// </summary>
	public bool _is_zombie_card(int card_index)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1196");
	}

	/// <summary>
	/// 僵尸卡落点判定：系统规则（冷却 / 阳光 / 行列 / 草皮）先判，再问关卡有没有额外限制
	///
	/// 僵尸不占格子，也不管那一格有没有植物 —— 它落在那一列，照常往前走 / 吃。
	/// </summary>
	public string _zombie_card_place_reject_reason(int card_index, int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1206");
	}

	/// <summary>
	/// 收起目标格子幽灵（放下卡 / 换铲子 / 种下之后）
	/// </summary>
	public void _clear_placement_preview()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1235");
	}

	/// <summary>
	/// 建「可操作格子」四角框提示：挂地形层（泳池水面之后、植物之下），坐标与地图同一套
	///
	/// 开关在 `GameplaySettings` 里（默认关）；拿 / 放由它自己订阅 `HandSystem` 的信号驱动，
	/// 宿主不用在每个入口再喊一遍。
	/// </summary>
	public void _create_operation_hints()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1244");
	}

	/// <summary>
	/// 建「碰撞箱 / 血量条」调试显示：挂草坪层末尾、`z_index` 压在实体之上
	///
	/// 开关在 `GameplaySettings`（默认全关，设置页「调试显示」分组）；全关时不重画。
	/// 放在 `_create_operation_hints()` 之后建，子节点顺序也在植物 / 僵尸之后，双保险压得住。
	/// </summary>
	public void _create_debug_overlay()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1259");
	}

	/// <summary>
	/// 建「原版没有」的战斗辅助：自动收集 / 伤害数字 / 额外键鼠
	///
	/// 三件都是外挂节点：设置的读取、计时、判定都在各自文件里，本体不出现设置分支。
	/// `BattleExtras` 只拿宿主给的四个回调（能不能滑动 / 能不能用快捷键 / 激活卡槽 / 拿铲子），
	/// 走的是和点卡 / 点按钮完全相同的 HUD 方法，所以音效、蜂鸣、阳光红闪这些表现都不另写。
	/// </summary>
	public void _create_assists()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1275");
	}

	/// <summary>
	/// 跑关卡流程（后台协程；`run_flow()` 自己 await 每一步，不阻塞 _ready）
	/// </summary>
	public void _run_level_flow()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1297");
	}

	#endregion

	#region 调试 / 模组用的宿主能力

	/// <summary>
	/// 本场战斗的管理器（模组没有场景引用，靠它拿 `get_zombies()` 这类公开接口）
	///
	/// 玩法代码仍走各自注入的引用，不从这里取；`_manager` 建好之前返回 null。
	/// </summary>
	public BattleManager get_battle_manager()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1307");
	}

	/// <summary>
	/// 模式节点（教程 / 保龄球 / 砸罐子 / 我是僵尸…）读宿主这几样东西；别让它们直接摸私有字段
	/// </summary>
	public BattleHud get_battle_hud()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1312");
	}

	public BattleMap get_battle_map()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1316");
	}

	public SeedBank get_seed_bank()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1320");
	}

	public HandSystem get_hand_system()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1324");
	}

	public SkySunSpawner get_sun_spawner()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1328");
	}

	public Control get_ui_overlay()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1332");
	}

	/// <summary>
	/// 本关定义（模式节点读自己的开关与配置，别让它们从管理器里摸）
	/// </summary>
	public BattleLevel get_battle_level()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1337");
	}

	/// <summary>
	/// 玩家操作是否已放开（教程 / 过场里是锁着的）
	/// </summary>
	public bool is_operation_allowed()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1342");
	}

	/// <summary>
	/// 手持植物的跟手预览（砸罐子的可用种子包用它；与卡槽拿卡同一套）
	/// </summary>
	public CanvasItem make_plant_preview(CardDef card)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1347");
	}

	/// <summary>
	/// 本场是不是该收手了（离场 / 已结算）；模式里的等待循环靠它兜底退出
	/// </summary>
	public bool is_battle_over()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1352");
	}

	#endregion

	#region 流程事件用的宿主能力（`BattleLevel` 与 `timeline/` 只认这几个方法）

	/// <summary>
	/// 当前战斗段执行器
	/// </summary>
	public BattleFlow get_battle_flow()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1359");
	}

	/// <summary>
	/// 流程是否已被取消（退出关卡 / 切场景）；事件与关卡脚本在每个 await 后都该问一次
	/// </summary>
	public bool is_flow_cancelled()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1364");
	}

	/// <summary>
	/// 展示僵尸：把本关整关出怪表摆到街道上（原版 `CutScene::PlaceStreetZombies()`）
	///
	/// 出怪表取 `ZombieSpawner` 开场预生成的整关清单；清单取不到（出怪系统没起来 /
	/// 关卡是手写事件）才退回事件传入的 `zombie_ids`。镜头右移由流程事件接着调。
	/// </summary>
	public void show_zombie_preview(Godot.Collections.Array<StringName> zombie_ids)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1372");
	}

	/// <summary>
	/// 镜头右移看预览僵尸（事件在摆好僵尸并停留后调，对齐 Dream `move_look_zombie`）
	/// </summary>
	public void move_camera_look_zombie()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1397");
	}

	public void _clear_zombie_preview()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1403");
	}

	/// <summary>
	/// 立本关的墓碑（`BattleEventSpawnGraves`）：交给管理器摆，升起动画自己走，不阻塞流程
	/// </summary>
	public void spawn_graves(Godot.Collections.Array<GodotDictionary> entries)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1411");
	}

	/// <summary>
	/// 选卡：弹原版 `SeedChooserScreen`，等玩家把卡槽填满后确认（`Let's Rock!`）
	///
	/// 选完把卡组重填进 `SeedBank`（冷却从这里重新起算，与原版 `CloseSeedChooser()` 同口径），
	/// 再对齐原版 `CutScene` 的收尾节奏：确认后画面再停 0.24 秒，然后**面板滑出与镜头左移并行**
	/// （都是 `TimeSeedChoserSlideOffStart` = 4500 tick 起）—— 面板 0.25 秒滑完，镜头 1.5 秒停稳。
	///
	/// [param preselect] 非空 = 这次用这份预选（生存旗间重选卡时传当前卡组；
	/// 原版 `InitSurvivalStage()` 每次重开选卡界面都保留上一阶选的卡）。
	/// </summary>
	public void begin_choose_card(Godot.Collections.Array<CardDef> preselect = null)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1425");
	}

	/// <summary>
	/// 弹选卡界面并等确认；返回按卡槽顺序排好的卡（空数组 = 没选出东西 / 界面起不来）
	///
	/// 确认之后**不销毁面板**：滑出要等 0.24 秒才起、而且与镜头左移并行，
	/// 收尾统一交给 `begin_choose_card()` 的 `_close_seed_chooser()` / `_free_chooser()`。
	/// </summary>
	public GodotArray _run_seed_chooser(Godot.Collections.Array<CardDef> preselect = null)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1468");
	}

	/// <summary>
	/// 起选卡面板滑出，立刻返回「滑完」的信号（面板不在时给一个立刻完成的计时器信号）
	///
	/// 原版滑出与镜头左移同拍起、并行播，所以这里不能自己 await 完再让宿主起左移。
	/// </summary>
	public Tween _close_seed_chooser()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1529");
	}

	/// <summary>
	/// 等一条「可能早就跑完」的补间：`Tween` 结束即被场景树回收，直接 `await tween.finished`
	/// 会对已回收对象 connect（`Parameter "obj" is null`），或者等一个已经发射过的信号而永久挂住。
	/// 所以先看 `is_valid() / is_running()`，跑完（或本来就没有）就只让一帧。
	/// </summary>
	public void _await_tween(Tween tween)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1538");
	}

	/// <summary>
	/// 收掉选卡界面：卡片 / 铲子还给 HUD，Overlay 放开点击（面板滑完才调）
	/// </summary>
	public void _free_chooser()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1546");
	}

	/// <summary>
	/// 把玩家选出的卡组写回 `SeedBank` 并重建 HUD 卡槽栏
	///
	/// 阳光沿用当前余额（选卡期间天降阳光 / 植物产阳光都不会走，与开打前一致）。
	/// </summary>
	public void _apply_chosen_cards(GodotArray chosen)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1558");
	}

	/// <summary>
	/// 选卡界面摆到棋盘原点（800x600 坐标；16:9 下是 (133,0)）
	/// </summary>
	public void _position_chooser(Vector2 origin = default)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1579");
	}

	/// <summary>
	/// 本关是否已经失败（结算事件据此跳过胜利收尾）
	/// </summary>
	public bool is_level_failed()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1590");
	}

	#region 关卡战利品

	/// <summary>
	/// 胜利后的战利品：把本关奖励掉在草坪上，等玩家点开、棋盘淡出完才返回（`BattleEventGain` 调）
	///
	/// 顺序照原版：僵尸倒地那一拍就掉（`Zombie::DropLoot()`）→ 玩家点开（`Coin::Collect()`）
	/// → `FadeOutLevel()` 播胜利音乐、逐辆把没用的小推车换成金币 → 600 tick 白场 → 颁奖屏。
	/// </summary>
	public void gain_level_loot(string loot)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1599");
	}

	/// <summary>
	/// 点开战利品那一拍的特效（原版 `Coin::Collect()` 里连着发的两样）
	///
	///   · `PARTICLE_STARBURST`：在战利品位置炸一圈星（见 [LootEffects]）；
	///   · `FanOutCoins()`：钱袋 5 金币 / 奖杯 1 钻石 / 第 50 关银向日葵 3 钻石 / 金向日葵 5 钻石，
	///     向上扇开 80 tick 后飞向钱袋角落（`(49, 558)`）收掉。
	///
	/// 每一枚飞进钱袋都会 [signal Coin.scored]，宿主在 [method _add_coins] 里记账并点亮左下角钱库 ——
	/// 所以这里的币是**真钱**，`LootDef.coins` 只是给日志 / 文档看的合计值，不再单独入账。
	///
	/// [param drop] 这件战利品：它点开后自己会飞向棋盘中心并放大到 2 倍，
	/// 光芒要挂在它中心一起走（原版 `AttachParticle(mAttachmentID, ..., w/2, h/2)`）。
	/// </summary>
	public void _spawn_loot_collect_fx(LootDef def, Vector2 at, Node2D drop = null)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1643");
	}

	/// <summary>
	/// 光芒的跟随着：战利品还活着就每帧读它的中心（原版 `AttachParticle()`），
	/// 飞完被释放后就停在最后一个位置（不要弹回点击点）
	///
	/// 捕获 `WeakRef` 而不是 `drop` 本身：战利品释放后捕获值会变成 null，
	/// GDScript 会每帧报 `Lambda capture ... was freed`，直接捕获节点的写法一律走这条。
	/// </summary>
	public Callable _follow_anchor(Vector2 at, Node2D drop)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1676");
	}

	/// <summary>
	/// 造一枚钱挂到 `UILayer`（屏幕坐标）：[param kind] 币种（`gold` / `silver` / `diamond`），
	/// [param at] 出生点，[param bank] 钱袋落点
	/// </summary>
	public CoinBase _spawn_coin(StringName kind, Vector2 at, Vector2 bank)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1690");
	}

	/// <summary>
	/// 钱袋落点（屏幕坐标）：棋盘 `(49, 558)` 再补半个币的中心
	/// </summary>
	public Vector2 _coin_bank_target()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1705");
	}

	/// <summary>
	/// 记一笔钱：本关合计 + 左下角钱库（原版 `Coin::ScoreCoin()` → `AddCoins` + `ShowCoinBank()`）
	///
	/// 真正进钱包在通关结算那一步（`AdventureProgress.complete_level(level, _level_coins)`），
	/// 这里只累计本关；钱库显示的是「钱包 + 本关已拾取」，与结算后的总额一致。
	/// </summary>
	public void _add_coins(int value)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1716");
	}

	/// <summary>
	/// 一枚币落袋（[signal Coin.scored]）：先销在途计数，再记账
	/// </summary>
	public void _on_coin_scored(int value)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1726");
	}

	/// <summary>
	/// 一枚币没人点、自己淡掉了（[signal Coin.expired]）：销在途计数，不记账
	/// </summary>
	public void _on_coin_expired()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1732");
	}

	/// <summary>
	/// 2-1 第一次捡到僵尸掉的钱：底部弹一次「存钱来买更酷的道具吧！」
	///
	/// 原版这条提示在 `Coin::Collect()` 末尾（`DisplayAdvice(..., ADVICE_CLICKED_ON_COIN)`）：
	/// 条件 = 冒险首周目（`IsFirstTimeAdventureMode()` = 冒险模式且还没通关过）+ 第 11 关 +
	/// 金 / 银币；`mHelpDisplayed[ADVICE_CLICKED_ON_COIN]` 保证一局只弹一次。
	/// 所以它不是「钱一落地就弹」，而是「第一次把钱收进钱袋」才弹 —— 玩家没点那枚必掉的钱，
	/// 后面捡别的金 / 银币也会补上；钻石不算。
	/// </summary>
	public void _on_coin_advice_check(int _value, CoinBase coin)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1743");
	}

	/// <summary>
	/// 这条提示的关卡 / 周目门槛（见 `_on_coin_advice_check()`；原版 `IsFirstTimeAdventureMode()`）
	/// </summary>
	public bool _can_show_coin_advice()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1756");
	}

	/// <summary>
	/// 等飞向钱袋的币全部落袋（结算前调，免得这几枚记在本关合计之外）
	/// </summary>
	public void _wait_coins_settled()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1765");
	}

	/// <summary>
	/// 钱包里已有的钱（当前用户档的 `coins`）
	/// </summary>
	public int _wallet_coins()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1777");
	}

	/// <summary>
	/// 本关该掉哪件战利品（原版 `Zombie::TrySpawnLevelAward()` 的三支）
	///
	///   · 迷你游戏：已通关过 → 钱袋；正好凑齐第 48 座奖杯 → 金向日葵；其余 → 奖杯；
	///   · 冒险重打（二周目之后 / 这关早就通了）→ 钱袋；
	///   · 冒险首通 → 关卡脚本显式指定，没写就按 `LootAwards` 的关卡表算（种子包 / 里程碑 / 纸条 / 银向日葵）。
	/// </summary>
	public LootDef _pick_level_loot(string loot)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1787");
	}

	/// <summary>
	/// 胜利后锁住草坪操作：手上拿着的卡 / 铲子放下，目标格幽灵与 HUD 铲子一起收回
	/// </summary>
	public void _lock_after_win()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1818");
	}

	/// <summary>
	/// 掉出一件战利品：贴图类自己建图标，种子包类用整张卡面（与原版一样直接落地，不套礼盒）
	///
	/// 挂 `UILayer`（屏幕坐标，不跟相机）：点开后飞向棋盘中心，飞行不受镜头位置影响。
	/// </summary>
	public LootDrop _spawn_loot_drop(LootDef def)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1834");
	}

	/// <summary>
	/// 战利品图标：贴图类返回 null（`LootDrop` 自己建 `Sprite2D`），种子包类返回整张卡面
	/// </summary>
	public CanvasItem _make_loot_icon(LootDef def)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1861");
	}

	/// <summary>
	/// 种子包图标入树后装配卡面（与选卡界面同一张：底板 + 植物 idle 首帧 + 价格）
	/// </summary>
	public void _play_loot_icon_static(CanvasItem icon)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1879");
	}

	/// <summary>
	/// 战利品掉在哪：最后一只僵尸倒下处（屏幕坐标），越界就收回草坪范围
	/// </summary>
	public Vector2 _loot_spawn_position()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1898");
	}

	/// <summary>
	/// 等玩家点开战利品：原版奖励**不会自己消失**，所以这里也不设超时
	/// （只有离开关卡 / 节点被清掉才结束等待，避免少看一次表演把玩家卡住的是「点了就继续」）
	/// </summary>
	public void _wait_loot_picked(LootDrop drop)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1912");
	}

	/// <summary>
	/// 记下最后一只僵尸的位置（战利品就掉在那里），顺手判一次「僵尸掉钱」
	/// </summary>
	public void _on_zombie_died_for_loot(Zombie zombie)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1922");
	}

	/// <summary>
	/// 僵尸自己请求掉战利品（掉头那一帧 / 魅惑雪人当场）：不等倒地，当拍就掉
	/// </summary>
	public void _on_zombie_loot_requested(Zombie zombie, StringName reason)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1930");
	}

	#region 僵尸掉钱

	/// <summary>
	/// 僵尸倒地掉钱（原版 `Zombie::DropLoot()` → `Board::DropLootPiece()`）
	///
	///   · 被小推车碾的**照掉**（原版 `MowDown()` 两条支路都以 `DropLoot()` / `DieWithLoot()` 收尾）；
	///   · 战利品已经掉出来了就不再掉（原版 `HasLevelAwardDropped()`）；
	///   · 首周目前 10 关不掉（`CanDropLoot()`：冒险要打到第 11 关 / 已经通关过）；
	///   · 「小烦恼」关只有 1/4（`IsLittleTroubleLevel() &amp;&amp; Rand(4) != 0`），坚果保龄球整关不掉；
	///   · `Rand(30000)` 的落点按僵尸价值 `mZombieValue` 放大：金色 250、银色 2500；
	///   · 首周目 2-1 第 6 波后掉的第一枚固定成 1000（必出银子）。
	///
	/// 掉出来的钱先抛上草坪再落下，落地后停 7.5 秒（钻石 15 秒）没人点就自己淡掉。
	/// </summary>
	public void _drop_zombie_coin(Zombie zombie, StringName reason = default)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:1947");
	}

	/// <summary>
	/// 保龄球命中掉钱（原版 `Plant::UpdateBowling()` 的 `mLaunchCounter` 分支）：
	/// 从坚果中心往上抛一枚，落到本行草坪上停 7.5 秒，点一下才进袋。
	///
	/// [param board_at] 棋盘坐标（坚果中心）；币挂在 `UILayer`，所以这里补一次棋盘原点。
	/// </summary>
	public void drop_bowling_coin(StringName kind, Vector2 board_at)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2015");
	}

	/// <summary>
	/// 雪人掉钻石：4 颗从倒地位置各自散开下落（原版 `DropLootPiece(COIN_DIAMOND, ...)` × 4）
	/// </summary>
	public void _drop_yeti_diamonds(Zombie zombie)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2037");
	}

	/// <summary>
	/// 2-1 那枚「必掉」的资格：关卡数据要求（`first_coin_after_wave`）、首周目、那一波之后、还没掉过
	/// </summary>
	public bool _is_first_zombie_coin()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2066");
	}

	#endregion

	#region 淡出与推车换钱

	/// <summary>
	/// 等一会儿（`process_always = false`：暂停菜单打开时这段流程跟着停）
	/// </summary>
	public void _wait(float seconds)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2082");
	}

	/// <summary>
	/// 棋盘淡出（原版 `Board::FadeOutLevel()` + `Board::Update()` 的 `mBoardFadeOutCounter`）
	///
	/// 600 tick：整段播胜利音乐；300 tick 补一口 `SOUND_LIGHTFILL`（纸条关不播）；
	/// 200 tick 后转白；同时 200 tick 起每 40 tick 把一辆没用的小推车换成金币。
	/// </summary>
	public void _fade_out_level()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2092");
	}

	/// <summary>
	/// 没用掉的小推车逐辆折金币（原版 `Board::Update()` 里 `mScoreNextMowerCounter` 那段）
	///
	/// 200 tick 后开换、每 40 tick 一辆；首周目 1~10 关不换（`CanDropLoot()` 卡第 11 关）；
	/// 重打给银币（1），首通给金币（5）。币从车头 `+(40, 40)` 冒出来，直接进收集飞向钱袋。
	/// </summary>
	public void _convert_mowers_to_coins()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2115");
	}

	/// <summary>
	/// 这一关给不给掉钱（原版 `CanDropLoot()`：冒险要打过第 11 关 / 已经通关过）
	/// </summary>
	public bool _can_drop_loot()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2138");
	}

	/// <summary>
	/// 全屏白场（点开后棋盘被它盖住，颁奖屏再盖上来）
	/// </summary>
	public ColorRect _ensure_fade_rect()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2148");
	}

	#endregion

	#region 颁奖屏

	/// <summary>
	/// 这一关要不要进颁奖屏（原版 `LawnApp::CheckForGameEnd()` 冒险那一段，顺序照抄）
	///
	///   1. 重打 → 不进（`DoBackToMain()`）；
	///   2. 首周目 1~49 关 → 进（`AWARD_FORLEVEL`）；
	///   3. 第 50 关（此时进度已写，`mFinishedAdventure` 正好是 1）→ 进，走制作名单纸条；
	///   4. 9/19/29/39/49 → 进（二周目也进）；
	///   5. 其余（二周目普通关）→ 不进，直接进下一关（`PreNewGame()`）。
	///
	/// 迷你游戏：只有首次解锁新内容的通关才进。
	/// </summary>
	public bool _should_show_award(GodotDictionary result)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2172");
	}

	/// <summary>
	/// 进颁奖屏：交给 `AwardLauncher` 切到独立场景（原版 `LawnApp::ShowAwardScreen()` 也是整屏换过去）
	///
	/// 终关的第二屏（制作名单纸条）由颁奖场景自己接着盖，本场景不再参与。
	/// </summary>
	public void _enter_award_scene(GodotDictionary result)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2195");
	}

	/// <summary>
	/// 直接进下一关（原版颁奖屏的「下一关」= `PreNewGame(adv, false)`）
	/// </summary>
	public void _enter_next_level(int next_level)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2213");
	}

	#endregion

	/// <summary>
	/// 收尾：通关推进，然后把「战斗结束」交给管理器（流程的 `gain` 与驱动器都会调，幂等）
	///
	/// 原版 `CheckForGameEnd()`：先写进度，再按「重打 / 首通 / 纸条关 / 终关」决定去向。
	/// 这里只写到进度为止 —— 战利品动画已经播完，接下来由 `BattleManager.end_battle()`
	/// 发战斗结束事件，`_on_battle_ended()` 回调再切场景（颁奖屏 / 下一关 / 主菜单）。
	/// </summary>
	public void finish_level()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2226");
	}

	/// <summary>
	/// 战斗结束回调（`BattleManager.battle_ended`；战利品动画播完之后的唯一出口）
	///
	/// 这里只回答「进哪个新场景」：颁奖屏（独立场景）/ 下一关 / 主菜单；
	/// 输的那一路先播 11 秒失败过场再弹石板结算对话框（原版 `DoGameOver()` + `GameOverDialog`，
	/// 见 `模块/失败过场.md`），不切场景。
	/// </summary>
	public void _on_battle_ended(GodotDictionary payload)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2285");
	}

	#endregion

	#region 流程回调

	/// <summary>
	/// 开打：正式战斗段开始后放开草坪操作
	///
	/// 只放开「手」：卡槽 / 传送带什么时候落下由流程的 `show_seed_bank()` 显式决定
	/// （选卡关在 `choose_card()` 里落、传送带关在自己排的那一拍落），这里不再替它们做决定。
	/// 1-1 / 1-5 的教程排在开战前，已经自己 `allow_operation()` 过。
	/// </summary>
	public void _on_battle_started()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2314");
	}

	/// <summary>
	/// 阶段变了：胜利那一拍把场上剩下的阳光自动收走
	///
	/// 原版 `Board::FadeOutLevel()` 对所有 Coin 调 `TryAutoCollectAfterLevelAward()`
	/// （出收集音、照样飞进卡槽）；失败那一边原版没有这一拍，直接掉结算。
	/// </summary>
	public void _on_flow_phase_changed(int phase, int _previous)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2323");
	}

	/// <summary>
	/// 发波：更新进度条，再让关卡脚本跑本关的波次钩子。
	///
	/// 「最后一波」大字不在这里出 —— 原版是发波前 5 tick 由 `Board::NextWaveComing()` 插的，
	/// 走 `BattleFlow.final_wave_incoming`（见 `_on_final_wave_incoming()`）。
	/// 出怪由 `ZombieSpawner` 订阅同一个信号放（它的连接排在本方法之后），
	/// 所以关卡钩子里做的调整对**这一波**已经生效。
	/// </summary>
	public void _on_wave_started(int wave, int total, bool is_flag)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2334");
	}

	/// <summary>
	/// 一大群僵尸即将来袭（原版 `mHugeWaveCountDown = 750` → 显示 7.5 秒）
	/// </summary>
	public void _on_huge_wave_incoming(int _wave)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2342");
	}

	/// <summary>
	/// 大波警报音（原版大波倒计时 725 tick 处）
	/// </summary>
	public void _on_huge_wave_sound()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2348");
	}

	/// <summary>
	/// 一波即将到来（原版 `Board::NextWaveComing()`）：首波 AWOOGA、旗帜波 SIREN
	/// </summary>
	public void _on_next_wave_coming(int wave, bool is_flag)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2353");
	}

	/// <summary>
	/// 最后一波大字（原版 `REANIM_FINAL_WAVE`，发波前 5 tick 就出）
	/// </summary>
	public void _on_final_wave_incoming()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2361");
	}

	/// <summary>
	/// 最后一波音效（原版大字出现后 60 tick）
	/// </summary>
	public void _on_final_wave_sound()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2367");
	}

	/// <summary>
	/// 最后一波已经发完：清场判定归管理器（场上僵尸清光后判胜）
	/// </summary>
	public void _on_all_waves_spawned()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2372");
	}

	#region 生存模式（旗间接续）

	/// <summary>
	/// 本关是不是生存模式（5 场地 × 3 难度那 15 关）
	/// </summary>
	public bool _is_survival_level()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2378");
	}

	/// <summary>
	/// 这一关是不是模组自制关卡（`mods/custom_level` 一类）：进关参数带 `custom_level`
	///
	/// 自制关卡不占冒险序号、不写任何进度：结算只发「战斗结束」事件，不碰 `AdventureProgress` /
	/// `ChallengeProgress`，也不掉战利品（见 `finish_level()` / `gain_level_loot()`）。
	/// </summary>
	public bool _is_custom_level()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2386");
	}

	/// <summary>
	/// 守住一面旗后的过场（`BattleEventStartBattle` 在 `flow.is_waiting_next_stage()` 时 await）
	///
	/// 原版 `Board::FadeOutLevel()` 的生存分支 + `InitSurvivalStage()`：
	///   · 5 秒「更多僵尸即将到来！」+ `SOUND_HUGE_WAVE`，**不放**胜利音乐、不淡出棋盘；
	///   · 5 秒后清掉手上的卡 / 铲子，重开选卡界面（预选保留上一阶的卡组），
	///     再重播「准备…安放…植物」；
	/// 草坪 / 阳光 / 小推车 / 卡槽余额一律不动 —— 所以这里只做表现，不碰管理器的实体。
	///
	/// 与原版的差异：原版这段整个棋盘是冻住的（`GamePause` / `FreezeEffectsForCutscene`），
	/// 本作没冻，天降阳光 / 植物产阳光在过场里照走（写进 `模块/生存模式.md`）。
	/// </summary>
	public void run_survival_stage_interlude(BattleFlow _flow)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2400");
	}

	/// <summary>
	/// 下一阶开表：出怪计划按新一阶的允许表重生成，进度条从 0 重新画
	/// </summary>
	public void _on_survival_next_stage(int stage, int _flags_completed)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2426");
	}

	/// <summary>
	/// 当前卡槽里的卡（生存重选卡时原样预选回去）
	/// </summary>
	public Godot.Collections.Array<CardDef> _current_bank_cards()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2437");
	}

	#endregion

	/// <summary>
	/// 拿起一张卡：做成手持物拿在鼠标上，点草坪种下（ESC 放下；右键不响应）
	/// </summary>
	public void _on_packet_selected(int index, CardDef card)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2450");
	}

	/// <summary>
	/// 再点一次同一张卡：把手持物放下（卡槽选中态由 `SeedBank` 自己清）
	/// </summary>
	public void _on_packet_deselected()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2479");
	}

	/// <summary>
	/// 点了现在不能用的卡：冷却中 / 阳光不足
	///
	/// 音效与阳光数红闪由卡槽栏自己出（`SeedBankWidget._on_packet_clicked`：蜂鸣 +
	/// 原版 `mOutOfMoneyCounter` 那 70 tick 的红字），原版不出文字，所以这里只转发事件。
	/// </summary>
	public void _on_packet_rejected(int index, string reason)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2488");
	}

	/// <summary>
	/// 铲子拿起 / 放下：拿起时把手持物换成铲子（光标由 HUD 画），放下时清掉
	/// </summary>
	public void _on_shovel_toggled(bool held)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2493");
	}

	#endregion

	#region 手持物

	/// <summary>
	/// 植物卡的跟手预览：建一个只定格待机的植物动画实例（拿在手上时才建）
	///
	/// 只有外观，不参与战斗；姿势由拿起来之后补的 `play_static()` 定在 idle 首帧。
	/// </summary>
	public CanvasItem _make_plant_preview(CardDef card)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2525");
	}

	/// <summary>
	/// 手持植物卡点草坪：换算格子 → 管理器校验（阳光 / 冷却 / 占用 / 水面）→ 种下
	///
	/// 返回 true = 这次点击把卡用掉了（手持系统自动放下）；点在场外 / 不能种时返回 false 继续拿着。
	/// </summary>
	public bool _on_hand_place_plant(HeldItem item, Vector2 at)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2550");
	}

	/// <summary>
	/// 把卡槽里的僵尸卡放到草坪上（调试测试沙盒）
	///
	/// 口径同我是僵尸 `IzombieDirector.place_card()`：定点召唤、`mPosX = GridToPixelX(col) - 30`、
	/// 不走出场随机错开；差别只有「不挂脑子目标、不进我是僵尸模式」，僵尸照常往前吃。
	/// </summary>
	public bool _place_zombie_card(int card_index, int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2586");
	}

	/// <summary>
	/// 手持铲子点草坪：这一格有植物就拔掉（铲子一次一株，用完自动放下）
	/// </summary>
	public bool _on_hand_dig(HeldItem _item, Vector2 at)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2612");
	}

	/// <summary>
	/// 操作提示：这一格现在能不能种下手里这张卡（与 `_on_hand_place_plant` 同一套只读校验）
	///
	/// `card_index` 由 `HeldItem.hint_filter = _can_plant_hint.bind(index)` 补在参数末尾。
	/// </summary>
	public bool _can_plant_hint(Vector2I cell, int card_index)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2634");
	}

	/// <summary>
	/// 操作提示：这一格有没有能铲的东西（与 `_on_hand_dig` 同一口径）
	/// </summary>
	public bool _can_dig_hint(Vector2I cell)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2642");
	}

	public void _on_hand_item_taken(HeldItem item)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2651");
	}

	/// <summary>
	/// 手持物点击触发（`HandSystem` 发，不管回调返回什么都会到）
	/// </summary>
	public void _on_hand_item_triggered(HeldItem item, Vector2 at)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2662");
	}

	/// <summary>
	/// 放下手持物：卡槽 / 铲子 / 目标格子幽灵 / HUD 提示跟着收回
	/// </summary>
	public void _on_hand_item_cleared(HeldItem previous)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2672");
	}

	#endregion

	#region HUD

	public void _refresh_hud()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2696");
	}

	/// <summary>
	/// 播一条音效（走 `AssetRegistry` 缓存 + 音效池）
	/// </summary>
	public void _play_sfx(string path)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2718");
	}

	public void _show_result(string text)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2724");
	}

	/// <summary>
	/// 失败结算对话框（照 `stabledecompile-master/Lawn/Widget/LawnDialog.cpp` 的 `GameOverDialog`）：
	///
	///   `LawnDialog(app, DIALOG_GAME_OVER, modal, "[GAME_OVER]", "", "", BUTTONS_FOOTER)`
	///   头字「游戏结束」用 `FONT_DWARVENTODCRAFT24` / `#E0BB62`；
	///   `mLawnYesButton-&gt;SetLabel("[TRY_AGAIN]")` → 页脚一颗石按钮「再次尝试」；
	///   另有 `mMenuButton = MakeButton(1, ..., "[MAIN_MENU_BUTTON]")` 固定在屏幕 (635,-10) 163x46。
	///
	/// 尺寸走 `CalcSize(0,0)`：宽 = 左 107 + 中 93 + 右 120 = 320（不足一张 `dialog_topmiddle` 就补满）；
	/// 高 = `DIALOG_HEADER_OFFSET` 45 + `dialog_top*` 97 + `dialog_bottom*` 112 = 254（正文为空，没有中间行）。
	/// 页脚按钮按 `Resize()` 的算式：x 31 + (246-209)/2 = 49、y 254-36-46+2 = 174、209x46。
	/// 空正文时 `mContentInsets.mTop += 15`，头字基线落在 95，正好在深色内芯里。
	/// </summary>
	public void _show_game_over()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2742");
	}

	#endregion

	#region 失败过场（僵尸吃掉了你的脑子）

	/// <summary>
	/// 整段照 `stabledecompile-master/Lawn/CutScene.cpp`：
	///
	///   `StartZombiesWon()` 停音乐换 `losemusic`、收菜单木牌与铲子、把手放下、开门内景；
	///   `UpdateZombiesWon()` 用 `LostTime*` 排时间轴 —— 1.5s 镜头右移拍房子（2s）、
	///   5.1s / 5.6s 两口啃食、6s 血字从中心爆到满屏 + 压暗 + 尖叫、7~8s 抖、
	///   11s 收字并弹 `GameOverDialog`（本作对应 `_show_game_over()` 的石板对话框）。
	///
	/// 原版过场里 `CutScene::Update()` 不碰 `Board`，棋盘与僵尸全部冻住：
	/// 这里用整棵树暂停等价处理，过场自己的节点挂 `PROCESS_MODE_ALWAYS` 照跑；
	/// 对话框上的「再次尝试」/「主菜单」分别走 `_restart_level()` / `_stop_battle()`（都会解除暂停）。
	/// </summary>
	public void _play_zombies_won_cutscene()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2766");
	}

	/// <summary>
	/// 过场里的等待：`process_always = true`，整棵树暂停时照走
	/// </summary>
	public void _wait_unpaused(float seconds)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2836");
	}

	/// <summary>
	/// 血字 `REANIM_ZOMBIESWON`：摆在棋盘原点（原版 `AddReanimation(-BOARD_OFFSET, 0, ...)`，
	/// 棋盘同时被推到 +BOARD_OFFSET，两者抵消 = 屏幕左上角）；`z_index` 走屏幕演出层
	/// </summary>
	public ReanimAnimator _spawn_zombies_won_splash()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2844");
	}

	/// <summary>
	/// 全屏压暗（原版 `fullscreen` 轨道 alpha 0 → 0.5；`fullscreen2` 名字不匹配，原版不画）
	/// </summary>
	public void _start_zombies_won_darken()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2863");
	}

	/// <summary>
	/// 原版 `SetShakeOverride("ZombiesWon", 1)`：每逻辑帧把血字在 ±1px 里抖
	/// （`mShakeX/Y = RandRangeFloat(-1, 1)`，7s 起抖、8s 停回原位）
	/// </summary>
	public void _shake_zombies_won(Node2D splash, float seconds)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2881");
	}

	#endregion

	#region 1-1 教程 / 演出宿主能力（关卡脚本只认这几个方法；实现全在 `TutorialDirector`）

	/// <summary>
	/// 提示条显示一句台词（空串 = 收起）
	/// </summary>
	public void show_tutorial_hint(string text)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2900");
	}

	/// <summary>
	/// 底部小提示条（原版 `MESSAGE_STYLE_HINT_FAST`）：5 秒后自己收起，不占流程
	/// </summary>
	public void show_tutorial_hint_fast(string text)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2906");
	}

	/// <summary>
	/// 箭头指向：0 = 收起，1 = 卡槽里的植物卡，2 = 场上的阳光，3 = 卡槽右边的铲子，
	/// 4 = 一块能种 `plant_id` 的草地（格心），5 = 草坪上第一株活着的植物
	/// </summary>
	public void point_tutorial_arrow(int target, StringName plant_id)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2913");
	}

	/// <summary>
	/// 教程专属：按关卡给的落点掉一颗阳光，顺便记下箭头要跟的那颗
	/// </summary>
	public void spawn_tutorial_sun(Vector2 position, int value)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2919");
	}

	/// <summary>
	/// 摆上本关的「开局预置植物」（`BattleLevel.initial_plants`）：装配完管理器就调，流程起播前
	///
	/// 每项 `{plant, cells, first_time}`；`first_time = true` 的只在「本关从未通关过」时摆
	/// （1-5 铲子教学那 3 株豌豆射手：重打是保龄球正赛，草坪不能再被堵住）。
	/// 入树 / 占格仍走 `spawn_system_plants()` → `BattleManager.spawn_plant_at()`，这里只做筛选。
	/// </summary>
	public void _apply_initial_plants()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2929");
	}

	/// <summary>
	/// 开局摆植物（原版 `Board::NewPlant()`）：关卡脚本给植物 id 与格子，这里转给管理器
	/// </summary>
	public void spawn_system_plants(StringName plant_id, Godot.Collections.Array<Vector2I> cells)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2950");
	}

	/// <summary>
	/// 教程「种草」闪烁期开 / 关（细节见 `TutorialDirector.set_sod_flash()`）
	/// </summary>
	public void set_tutorial_sod_flash(bool active)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2958");
	}

	/// <summary>
	/// 教程等待条件的唯一数据源；kind 与 `BattleEventWaitAction.Kind` 同序
	/// </summary>
	public GodotDictionary get_tutorial_progress(int kind, StringName plant_id)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2964");
	}

	/// <summary>
	/// 放开玩家操作（教程排在开战之前，靠这一步把草坪打开）
	///
	/// 卡槽栏落下**不归这里管**：首周目 1-1~1-7 由流程的 `set_seed_bank()` 在铺草皮之后落，
	/// 传送带关由自己的 `show_seed_bank()` 落；这里默认顺手补一次只是为了兜底
	/// （`_reveal_seed_bank()` 幂等，已经落过就不再动）。
	///
	/// [param reveal_seed_bank] 1-5 首周目铲子教学传 false：只放开手（能拿铲子 / 铲植物），
	/// 传送带整条继续藏在屏幕上方 —— 原版教学期间卡槽不出现，铲子单独画。
	/// 这种情况下 HUD 只把铲子放出来（`set_shovel_independent(true)`），开战那一拍再整条放下。
	/// </summary>
	public void set_operation_allowed(bool allowed, bool reveal_seed_bank = true)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2977");
	}

	/// <summary>
	/// 卡槽栏落下（幂等；已经落过就不再动）
	/// </summary>
	public void _reveal_seed_bank()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2988");
	}

	/// <summary>
	/// 流程 `show_seed_bank()` 的入口：卡槽 / 传送带从屏幕上方落下
	///
	/// 返回「还要等多久才落到位」（秒）：流程事件拿它决定要不要停一下再走下一步
	/// （原版 `TimeSeedBankOnEnd` 之后才发小推车）。已经落过的返回 0。
	/// </summary>
	public float show_seed_bank()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:2997");
	}

	/// <summary>
	/// 流程 `set_seed_bank()` 的入口：**不弹选卡界面**，按关卡卡组直接把卡槽填好再落下来
	///
	/// 原版 `Board::InitLevel()` 的「卡槽错误的关卡」分支：`!ChooseSeedsOnCurrentLevel()` 时
	/// 按 `GetNumSeedsInBank()`（= min(卡槽上限, 已解锁植物数)）依次填前 N 种植物，全程没有选卡界面；
	/// 卡槽条则整体后移到 `CutScene` 的 `aTimePrepareEnd` 那一拍才落下（首周目 1-1~1-7）。
	///
	/// [param card_ids] 空 = 关卡 `starting_cards` / 解锁进度（`BattleLevel.get_starting_cards()`）；
	/// 非空 = 本步显式指定的卡组（模组关卡中途换卡用）。
	/// 返回卡槽落下还要多久（秒），流程事件据此停到落位（与小推车那一步对齐）。
	/// </summary>
	public float set_seed_bank(Godot.Collections.Array<StringName> card_ids = null)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3014");
	}

	/// <summary>
	/// 卡槽里现在是不是正好是这组卡（按 id 与顺序比）
	/// </summary>
	public bool _bank_has_cards(Godot.Collections.Array<CardDef> cards)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3048");
	}

	/// <summary>
	/// 流程 `setup_conveyor()` 的入口：装配 / 重配传送带卡槽
	///
	/// 各参数留空（延迟传 -1）= 用关卡 `_init()` 的 `conveyor_*`（与进关时 `_create_seed_bank()` 同一口径）。
	/// 重配后皮带仍是停着的，由流程的 `start_conveyor()` 放行。
	/// </summary>
	public void setup_conveyor(Godot.Collections.Array<StringName> cards = null, Godot.Collections.Array<GodotDictionary> weights = null, Godot.Collections.Array<StringName> initial_cards = null, float initial_delay = -1.0f)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3062");
	}

	/// <summary>
	/// 流程 `start_conveyor()` 的入口：皮带开始滑动 + 定时补卡
	/// </summary>
	public void start_conveyor()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3087");
	}

	/// <summary>
	/// 开战事件调：僵王关让 boss 登场（非 boss 关什么都不做）
	/// </summary>
	public void spawn_final_boss()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3095");
	}

	/// <summary>
	/// 起本关的暴雨夜（4-10）：雨 + 黑幕/闪电，原版 `Challenge::UpdateStormyNight()`
	///
	/// 进关第一步就起（黑场从过场一直持续到打完），状态机全在 `StormWeather` 里。
	/// 黑幕要挖空卡槽条 / 铲子 / 菜单，矩形由 HUD 现给（窗口缩放后自动跟上）。
	/// </summary>
	public void start_storm_weather()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3105");
	}

	/// <summary>
	/// 卡 id → 卡定义（没登记的跳过并记一条错误）
	/// </summary>
	public Godot.Collections.Array<CardDef> _resolve_cards(Godot.Collections.Array<StringName> card_ids)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3115");
	}

	/// <summary>
	/// 开战覆盖（流程 `start_battle(wave_count, allowed_zombies)` 显式传数时由开战事件调）
	///
	/// 开打前一刻才生效：`BattleFlow` 重新 `setup()`（波数 / 首波），出怪计划按新波数重生成。
	/// `-1` / 空数组 = 维持进关时配好的那一份。
	/// </summary>
	public void apply_battle_overrides(int wave_count, Godot.Collections.Array<StringName> allowed_zombies)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3130");
	}

	/// <summary>
	/// 只把铲子单独画出来（卡槽继续藏着、玩家操作照旧锁着）
	///
	/// 原版 1-5 一进关 HUD 上就有铲子（`Board::DrawShovel()` 只看关卡 unlocked），
	/// 但过场里板子是锁的、卡槽也还没落下；所以这一步只动 HUD 的「独立显示」开关，
	/// 真正放玩家动手仍然走 `set_operation_allowed(true, false)`。幂等。
	/// </summary>
	public void reveal_shovel()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3145");
	}

	/// <summary>
	/// 小推车入场（车由 BattleManager 建好，这里只发「滚进来」指令）
	/// </summary>
	public void play_lawn_mower_intro()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3151");
	}

	/// <summary>
	/// 「准备…安放…植物」：整条 reanim 播一次（Ready → Set → Plant 由轨道自己排，共 1.75 秒）
	///
	/// 原版把整个 `REANIM_READYSETPLANT` 加在 `RENDER_LAYER_SCREEN_FADE`（画在棋盘 / 卡槽 / 手持物之上），
	/// 所以这里挂 `Overlay` 而不是地图层；播完节点自毁，流程继续去开战。
	/// 资源缺了（场景 / 动画名对不上）只等同样时长，不让一次演出卡住流程。
	/// </summary>
	public void play_ready_set_plant()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3161");
	}

	/// <summary>
	/// 播一段戴夫对话：挂到 UI 层，等他离场才返回（关卡流程 `await` 这段）
	///
	/// 台词每项 `{"text": String, "event": StringName}`；`event` 在念到那一句时发回本类，
	/// 由 `_on_dave_talk_event()` 解释（1-5 的 `show_bowling_stripe`）。
	/// 对话期间 `BattleCrazyDave` 自己铺一块全屏点击板，挡住草坪 / 卡槽的点击。
	/// </summary>
	public void play_dave_dialog(GodotArray lines)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3193");
	}

	/// <summary>
	/// 戴夫离场：释放角色，钱库回左下（原版 `DrawUICoinBank()` 只在 `mCrazyDaveState != OFF` 时让位）
	/// </summary>
	public void _dismiss_dave(BattleCrazyDave dave)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3202");
	}

	/// <summary>
	/// 把戴夫摆到 UI 层（棋盘原点）并开始念 [param lines]；调用方负责 await / 释放
	/// </summary>
	public BattleCrazyDave _spawn_dave(GodotArray lines)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3211");
	}

	/// <summary>
	/// 戴夫推销卡槽（原版 `CutScene` 1501~1570 + `DIALOG_PURCHASE_PACKET_SLOT`）
	///
	/// 钱够：报价两句 → 停下弹「是 / 否」（`hold`）→ 按选择扣钱扩容 / 记一次拒绝 → 念结果。
	/// 钱不够：只有 2-2（[param money_hint_level]）念「攒到 $750 我就卖你点实用的」；
	/// 其余关静默跳过，原版同口径。
	/// </summary>
	public void play_dave_sell(bool money_hint_level)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3233");
	}

	/// <summary>
	/// 报价台词：第一档照 `CRAZY_DAVE_1501`，第二档照 `1551`（只有这两档归戴夫卖）
	/// </summary>
	public GodotArray _dave_offer_lines(PlayerProfile profile, int price)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3279");
	}

	/// <summary>
	/// 钱不够的提示（原版 `CRAZY_DAVE_1401` / `1402`；0 块钱不念第一条）
	/// </summary>
	public GodotArray _dave_money_lines(int price, int coins)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3297");
	}

	/// <summary>
	/// 买完 / 不买之后的结果台词（原版 `1510/1511`、`1560`、`1520/1570`）
	/// </summary>
	public GodotArray _dave_result_lines(bool bought)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3308");
	}

	/// <summary>
	/// 弹「升级到 N 个卡片槽？」的是 / 否框；返回玩家选择（界面起不来按不买处理）
	/// </summary>
	public bool _ask_card_slot_purchase(PlayerProfile profile, int price)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3326");
	}

	/// <summary>
	/// 扣钱 + 记一档卡槽扩充 + 落盘；本关立刻按新格数走（选卡界面读 `get_card_slot_count()`）
	/// </summary>
	public bool _buy_card_slot_upgrade(int price)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3347");
	}

	/// <summary>
	/// 戴夫台词里的触发事件（只认 1-5 用到的这一条，别的一律告警）
	/// </summary>
	public void _on_dave_talk_event(StringName event_name)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3370");
	}

	/// <summary>
	/// 相机归位：先 2 秒移回归位点（棋盘居中），镜头停稳后再收掉预览僵尸；已在归位点就直接返回
	/// 顺序照原版 `CutScene::Update()`：`RemoveCutsceneZombies()` 排在整段过场结束
	/// （`TimePanLeftEnd` 之后的草皮 / 推车 / 准备演出都播完）才调，镜头左移期间预览僵尸一直站在
	/// 街上跟着画面走。先清再移会让玩家在右侧画面里看着整排僵尸凭空消失。
	/// </summary>
	public void play_camera_back()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3382");
	}

	/// <summary>
	/// 关卡级地图三步（流程开头逐个调）：能用的行 / 底图 / 草皮层
	///
	/// 分别对应 `BattleLevel.set_playable_rows()` / `set_background()` / `set_sod_layers()`，
	/// 三步各自可省。二周目整份忽略：原版只有首周目前四关是未铺草皮地图
	/// （`IsFirstTimeAdventureMode()`），二周目起满 5 行草皮、底图也不换。
	/// </summary>
	public void set_playable_rows(GodotArray rows)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3393");
	}

	/// <summary>
	/// 换成本关的底图（原版 `IMAGE_BACKGROUND1UNSODDED`）
	/// </summary>
	public void set_unsodded_background(string path)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3400");
	}

	/// <summary>
	/// 搭本关的草皮层（固定层满宽 / 揭示层宽 0 等 `roll_sod()` 起播）
	/// </summary>
	public void set_sod_layers(GodotArray layers, GodotArray rolls = null)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3407");
	}

	/// <summary>
	/// 关卡级地图能不能改：没在离场、首周目、地图还在
	/// </summary>
	public bool _can_apply_level_map()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3414");
	}

	/// <summary>
	/// 铺草皮（1-1 首周目）：草皮从左往右滚开，2 秒铺完（草皮卷 / 泥点 / digger 音由地图起）
	///
	/// 排在相机归位之后（原版 `TimePanLeftEnd == TimeRollSodStart`）；没有草皮层的关直接返回。
	/// </summary>
	public void play_sod_reveal()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3423");
	}

	/// <summary>
	/// 本关是否**曾经**通关过（教程只播一次）
	///
	/// 口径取 round = 1（不是当前周目）：二周目重打 1-1 / 1-2 时记录里还是首周目的，
	/// 传当前周目会让 `is_cleared()` 永远为 false，教程每轮重播（原版只给首次冒险播教程）。
	/// </summary>
	public bool is_level_cleared()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3433");
	}

	#endregion

	#region 暂停面板

	/// <summary>
	/// 遮罩层是否吃点击：有全屏面板打开时必须吃掉，否则会点到下面的地图 / 卡槽
	/// </summary>
	public void _set_modal(bool active)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3449");
	}

	public void _hide_overlay()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3456");
	}

	public void _toggle_pause_menu()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3468");
	}

	/// <summary>
	/// 打开暂停菜单（原版 ESC / 右上菜单按钮 → `LawnApp::DoNewOptions(false)`）：
	/// 面板是 `NewOptionsDialog` 的战斗分支；原版 Board 也停，所以整棵树暂停
	/// </summary>
	public void _open_pause_menu()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3479");
	}

	public void _close_pause_menu()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3489");
	}

	/// <summary>
	/// 暂停面板关闭（「返回游戏」/ `Esc`）：解除树暂停
	/// </summary>
	public void _on_pause_closed()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3494");
	}

	/// <summary>
	/// 暂停菜单的「重新开始关卡」：原版 `NewOptionsDialog` 先按模式取文案，
	/// 再弹 `DIALOG_CONFIRM_RESTART`（`BUTTONS_YES_NO`，是 = `[RESTART_LABEL]`）
	/// </summary>
	public void _request_restart()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3501");
	}

	/// <summary>
	/// 暂停菜单的「主菜单」：原版 `LawnApp::DoConfirmBackToMain()` 的 `DIALOG_CONFIRM_BACK_TO_MAIN`
	///
	/// 原版正文写「你的游戏已储存」；本作不做关卡内续玩（退出即放弃本关），
	/// 文案改成「本关进度不会保存」，差异见 `docs/模块/选项面板.md`。
	/// </summary>
	public void _request_leave_to_menu()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3511");
	}

	/// <summary>
	/// 重开确认框的标题 / 正文（原版按谜题 / 挑战 / 生存 / 普通四种分支取串）
	/// </summary>
	public string[] _restart_confirm_texts()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3517");
	}

	public void _on_confirm_accepted()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3527");
	}

	/// <summary>
	/// 取消：确认框自己已经隐藏，暂停面板照旧亮着
	/// </summary>
	public void _on_confirm_canceled()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3538");
	}

	/// <summary>
	/// 暂停菜单的「查看图鉴」：原版是模态子对话框，这里把图鉴场景当覆盖层叠在暂停菜单上
	/// </summary>
	public void _open_almanac()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3543");
	}

	/// <summary>
	/// 选卡界面的「图鉴」按钮：关掉之后回到选卡界面（没有暂停菜单要还原）
	/// </summary>
	public void _open_chooser_almanac()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3548");
	}

	public void _open_almanac_overlay(bool return_to_pause)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3552");
	}

	public void _on_almanac_closed()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3572");
	}

	#endregion

	#region 退出

	/// <summary>
	/// 回主菜单
	/// </summary>
	public void _return_to_menu()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3583");
	}

	/// <summary>
	/// 收尾本场战斗：停流程 / 停管理器 / 发「退出关卡」；返回是否这一次真的收了尾
	///
	/// 去颁奖场景与回主菜单都先走这里（区别只在最后切哪个场景）。
	/// </summary>
	public bool _stop_battle()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3602");
	}

	/// <summary>
	/// 暂停菜单的「重新开始关卡」（原版 `BOARDRESULT_RESTART` + `PreNewGame`）：
	/// 从头打同一关
	/// </summary>
	public void _restart_level()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3625");
	}

	/// <summary>
	/// 离开战斗前把暂停状态收干净（切场景 / 重开时不能带着 `paused` 走）
	/// </summary>
	public void _release_pause()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3641");
	}

	/// <summary>
	/// 进关参数 / 资源有问题：提示一下再回主菜单，不留死在战斗场景里
	/// </summary>
	public void _abort(string message)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_screen.gd:3654");
	}

	#endregion

	#endregion // 源版 battle_screen.gd 的 #region 比 #endregion 多一处（GDScript 里只是注释），这里补齐
}
