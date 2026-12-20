using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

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
/// 层级（`RenderLayers.LAYER_*`）：底图 `-10` → 世界层 `0`（草坪 / 阳光，见 `RenderLayers.WORLD_SUN`）
/// → `HudLayer`(`1`：卡槽栏 / 铲子按钮 / 菜单木牌）→ `TopHudLayer`(`9`：钱库 / 进度条 / 波次大字)
/// → `UILayer`(`10`：手持物 / 选卡 / 暂停 / 结算，见 `RenderLayers.UI_*`)。
/// 原版卡槽走 `RENDER_LAYER_UI_BOTTOM`(100000)、比草坪(200000)低，本作宽屏把棋盘居中后
/// 草坪右沿的灌木和镜头右移会伸进卡槽区，所以按 UI 语义把 `HudLayer` 抬到世界层之上；
/// 代价是阳光 / 雾不再压卡槽（原版会盖），卡槽永远在上。
/// 想要原版那套压层：设置页「画面」组勾「卡槽栏使用世界层」，`_apply_card_slot_layer()` 把
/// `HudLayer.Layer` 换回 `LAYER_HUD_WORLD`(-1，原版 `CanvasLayerCardSlot` 同值；设置面板战斗里打开也当场生效)。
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
	/// 坚不可摧每守完一面旗：把植物的状态倒计时压到这个上限（原版 `Challenge::LastStandCompletedStage()`
	/// 的 `mStateCountdown = min(mStateCountdown, 200)`，200 tick = 2 秒）
	/// </summary>
	public const float LAST_STAND_STAGE_CLEAR_CAP_SECONDS = 2.0f;

	/// <summary>
	/// HUD 刷新间隔（秒）：波次倒计时每帧变，但没必要每帧重排 Label
	/// </summary>
	public const float HUD_REFRESH_INTERVAL = 0.1f;

	/// <summary>
	/// 流程等「等玩家」演出时的轮询步长（秒）
	/// </summary>
	public const float CINEMATIC_POLL_STEP = 0.1f;

	/// <summary>
	/// 出错时停留多久再回主菜单（让玩家看到原因）
	/// </summary>
	public const float ABORT_HOLD_TIME = 2.0f;

	/// <summary>
	/// 等角色场景进缓存的兜底上限（毫秒）：超过就按同步读走，宁可卡一下也别把过场挂住
	/// </summary>
	public const ulong SCENE_WAIT_MS = 6000;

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
	public const string ZOMBIES_WON_SCENE = "res://assets/reanim/effects/zombies_won/ZombiesWon.scn";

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
	/// 压暗在 `FADE_Z_INDEX`（胜利白场）之下、血字之上；都压在 HUD / 手持物之上
	/// </summary>
	public const int ZOMBIES_WON_FADE_Z_INDEX = RenderLayers.UI_ZOMBIES_WON_FADE;

	public const int ZOMBIES_WON_SPLASH_Z_INDEX = RenderLayers.UI_SPLASH;

	/// <summary>
	/// 失败结算对话框右上角的「主菜单」石按钮：原版 `GameOverDialog` 构造里
	/// `mMenuButton-&gt;Resize(635 - mX + wideScreenOffsetX, -10 - mY + wideScreenOffsetY, 163, 46)`
	/// —— 对话框局部坐标换算回屏幕后就是棋盘原点 + (635, -10)
	/// </summary>
	public static readonly Vector2 GAME_OVER_MENU_OFFSET = new Vector2(635.0f, -10.0f);

	/// <summary>
	/// 原版 `CursorObject` 这个 80x80 Widget 的左上角相对鼠标的位置
	/// （`CursorObject::Update()`：`mX = mLastMouseX - 25`、`mY = mLastMouseY - 35`）。
	///
	/// `CursorObject::Draw()` 里的坐标全部以这个原点为零点，项目里凡是照抄那套偏移的都得先减掉它。
	/// </summary>
	public static readonly Vector2 HAND_PREVIEW_CURSOR_ORIGIN = new Vector2(-25.0f, -35.0f);

	/// <summary>
	/// 手持植物卡时，跟手预览相对鼠标的偏移（照原版 `CursorObject`）
	///
	/// 原版 `CursorObject::Update()` 把光标框摆在鼠标 `(-25, -35)`，`Draw()` 里植物再落在框内
	/// `(-10, PlantDrawHeightOffset - 10 - 15)` —— 合计约 `(-35, -60)`（地面植物 heightOffset = 0）。
	/// 植物锚点 = 格子左上（R2GA 场景原点就是 reanim 原点），所以悬停格子中心时它正对格子。
	/// 缩放保持 1.0：跟手这株必须和种下去的**一样大**，原版也不缩。
	/// </summary>
	public static readonly Vector2 HAND_PREVIEW_OFFSET = HAND_PREVIEW_CURSOR_ORIGIN + new Vector2(-10.0f, -25.0f);

	/// <summary>
	/// 玉米炮准星（`CobCannon_target.png`，70x63）相对鼠标的**中心**偏移。
	///
	/// 原版 `CursorObject::Draw()`：`DrawImageCel(IMAGE_COBCANNON_TARGET, -11, 7, 0)` 画在光标框里，
	/// 按左上角口径 → 贴图左上角 = 鼠标 + `(-25 - 11, -35 + 7)` = `(-36, -28)`；
	/// 预览是居中精灵，换成中心就是 `(-36 + 35, -28 + 31.5)` = `(-1, 3.5)`，靶心正压光标。
	/// （此前漏了光标框原点，直接把 `-11, 7` 补成中心，准星整体偏了右下 `(25, 35)`。）
	/// </summary>
	public static readonly Vector2 COB_TARGET_PREVIEW_OFFSET = new Vector2(
		HAND_PREVIEW_CURSOR_ORIGIN.X - 11.0f + 35.0f,
		HAND_PREVIEW_CURSOR_ORIGIN.Y + 7.0f + 31.5f);

	/// <summary>
	/// 僵尸卡放到草坪时的水平偏移（原版 `mPosX = GridToPixelX(col) - 30`，我是僵尸同口径）
	/// </summary>
	public const float ZOMBIE_CARD_PLACE_OFFSET = 30.0f;

	/// <summary>
	/// 咬咬碑点草坪时点击点整体下移的像素（原版 `Board::OffsetYForPlanting()`：
	/// `SEED_GRAVEBUSTER` / 飞行植物 `theY += 15`）
	/// </summary>
	public const float GRAVE_BUSTER_PLANTING_OFFSET_Y = 15.0f;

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
	public const string READY_SET_SCENE = "res://assets/reanim/effects/ready_set_plant/StartReadySetPlant.scn";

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
	/// 钱袋的落点：**棋盘坐标**(79, 580) 再加上棋盘原点（钱库绑棋盘、跟着一起居中），
	/// 原版 `UpdateCollected()` 里钱飞去的 `(49, 558)`，再补半个币的中心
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
	/// 累计概率阈值（原版 `Board::DropLootPiece()`）：先盆栽礼盒、再巧克力、再钻石（14）、
	/// 金币（+250）、银币（+2500）。本作没有「商店升级包」，所以钻石那支不会退回金币。
	/// </summary>
	public const int ZOMBIE_PRESENT_PLANT_CHANCE = 12;

	/// <summary>二周目冒险模式（`IsAdventureMode() && !IsFirstTimeAdventureMode()`）翻倍</summary>
	public const int ZOMBIE_PRESENT_PLANT_CHANCE_SECOND = 24;

	public const int ZOMBIE_CHOCOLATE_CHANCE = 36;

	public const int ZOMBIE_CHOCOLATE_CHANCE_SECOND = 72;

	public const int ZOMBIE_COIN_DIAMOND_CHANCE = 14;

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
	/// `_make_coin` 的伪 `kind`：砸罐子无尽奖励的钱袋（`AwardBagCoin`，本体 0 元，
	/// 点开才扇出 5 金币 / 1 钻石）。它不对应 `COIN_SCENES` 里任何一个场景，所以单独给个名。
	/// </summary>
	public static readonly StringName KIND_AWARD_BAG = "award_bag";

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
	public const int FADE_Z_INDEX = RenderLayers.UI_FADE;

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
	/// 道具系统（手套 / 锤子 / 手推车）：道具栏点击 → `HeldItem` → 三件道具的点击行为与冷却
	/// </summary>
	private BattleItems _items = null;

	/// <summary>
	/// 玉米加农炮的防误点：点炮身那一拍的时间 / 位置（原版 `mCobCannonCursorDelayCounter = 30` tick、半径 100）
	/// </summary>
	private int _cob_aim_ms = 0;

	private Vector2 _cob_aim_click = Vector2.Zero;

	/// <summary>
	/// 正在瞄准的那门玉米炮（死了要清准星，原版 `Plant::Die()`）
	/// </summary>
	private Plant _cob_aim_plant = null;

	/// <summary>
	/// `_cob_aim_plant` 的 `removed` 连接句柄（断开时要同一个 Callable）
	/// </summary>
	private Callable _cob_aim_removed = default;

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
	/// 流程实例（`battle_flow` 的战斗段，或 `level_flow` 的整场流程；与 `_manager.get_flow()` 同一个对象）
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
	/// 战利品整段流程（掉落 → 等点开 → 淡出）；`BattleEventGain` 不等它，
	/// 由 `finish_level()` 先 await 这个再结算
	/// </summary>
	private Task _loot_task = null;

	/// <summary>
	/// 正在进行的「等玩家」演出层数（选卡面板 / 戴夫对话）。
	/// 流程事件调完这几个 void 方法后靠 `wait_cinematic_idle()` 等它归零，
	/// 否则后面的开战步骤会在面板还开着的时候跑起来
	/// </summary>
	private int _cinematic_busy = 0;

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
	/// 僵尸水族馆玩法本体（只有 `is_zombiquarium` 的关会建）
	/// </summary>
	private ZombiquariumMode _zombiquarium = null;

	/// <summary>
	/// 坚不可摧的「开始进攻」木牌（只有 `is_last_stand` 的关会建）
	/// </summary>
	private LastStandMode _last_stand_mode = null;

	/// <summary>
	/// 砸罐子：罐子层 + 整关批次流程（挂在本场景下，不占战斗管理器）
	/// </summary>
	private ScaryPotDirector _pots = null;

	/// <summary>
	/// 斗转星移：四扇传送门 + 穿门判定 + 按门挪位
	/// </summary>
	private PortalCombat _portal = null;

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
	/// 种子雨：天上掉免费种子包（原版 `GAMEMODE_CHALLENGE_RAINING_SEEDS`）
	/// </summary>
	private RainingSeedsMode _raining_seeds = null;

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


	private Control _map_slot = null;
	private Control _sun_layer = null;
	private SkySunSpawner _sun_spawner = null;
	private BattleCamera _camera = null;
	private Control _hud_slot = null;
	private CanvasLayer _hud_layer = null;
	private CanvasLayer _ui_layer = null;
	private Control _packet_layer = null;
	private Control _overlay = null;
	private OptionsDialog _pause_dialog = null;
	private PvzConfirmDialog _confirm_dialog = null;
	private PanelContainer _result_panel = null;
	private Label _result_label = null;
	private Button _result_button = null;
	private Control _game_over_dialog = null;
	private PvzStoneButton _game_over_retry = null;
	private PvzStoneButton _game_over_menu = null;
	private Label _abort_label = null;

	#region 进关参数小工具

	private int _entry_int(string key, int fallback = 0)
	{
		return _entry.ContainsKey(key) ? _entry[key].AsInt32() : fallback;
	}

	private bool _entry_bool(string key, bool fallback = false)
	{
		return _entry.ContainsKey(key) ? _entry[key].AsBool() : fallback;
	}

	private StringName _entry_name(string key)
	{
		return _entry.ContainsKey(key) ? _entry[key].AsStringName() : "";
	}

	private string _entry_str(string key)
	{
		return _entry.ContainsKey(key) ? _entry[key].AsString() : "";
	}

	private bool _is_challenge_entry()
	{
		return _entry.ContainsKey("challenge_index");
	}

	/// <summary>
	/// 本局的随机种子（进关参数 `battle_seed`）：联机房主定下后写进参数包，两端同一颗；
	/// 单机没有这个键（返回 0 = 各自随机）
	/// </summary>
	private ulong _battle_seed()
	{
		if (!_entry.ContainsKey("battle_seed"))
		{
			return 0;
		}
		return ulong.TryParse(_entry["battle_seed"].AsString(), out var seed) ? seed : 0;
	}

	/// <summary>
	/// 战斗内的随机数（掉落 / 抖动这类影响玩法的）：有管理器就走本局那条流，
	/// 联机同种子时两端结论一致；没管理器时退回全局流
	/// </summary>
	private uint _battle_randi()
	{
		if (_manager != null && IsInstanceValid(_manager))
		{
			return _manager.get_spawn_rng().Randi();
		}
		return GD.Randi();
	}

	#endregion

	public override void _Ready()
	{
		// 原版 `Board::Board()`：进关先 `StopAllMusic()`（菜单曲不能带进战场），
		// 之后由选卡 / 开战各拍自己起曲（禅境花园不在这条链上，见 `ZenGardenScreen`）
		SoundManager.Instance.stop_music();
		_map_slot = GetNode<Control>("MapSlot");
		_sun_layer = GetNode<Control>("SunLayer");
		_sun_spawner = GetNode<SkySunSpawner>("SunLayer/SkySunSpawner");
		_camera = GetNode<BattleCamera>("BattleCamera");
		_hud_slot = GetNode<Control>("HudLayer/HudSlot");
		_hud_layer = GetNode<CanvasLayer>("HudLayer");
		_apply_card_slot_layer();
		// 设置面板战斗里也能开：改「卡槽栏使用世界层」当场换层，不用重进关
		if (GameplaySettings.Instance != null)
		{
			GameplaySettings.Instance.Changed += _on_gameplay_setting_changed;
		}
		_ui_layer = GetNode<CanvasLayer>("UILayer");
		_overlay = GetNode<Control>("UILayer/Overlay");
		_pause_dialog = GetNode<OptionsDialog>("UILayer/Overlay/PauseDialog");
		_confirm_dialog = GetNode<PvzConfirmDialog>("UILayer/Overlay/ConfirmDialog");
		_result_panel = GetNode<PanelContainer>("UILayer/Overlay/ResultPanel");
		_result_label = GetNode<Label>("UILayer/Overlay/ResultPanel/VBox/ResultLabel");
		_result_button = GetNode<Button>("UILayer/Overlay/ResultPanel/VBox/ResultButton");
		_game_over_dialog = GetNode<Control>("UILayer/Overlay/GameOverDialog");
		_game_over_retry = GetNode<PvzStoneButton>("UILayer/Overlay/GameOverDialog/Retry");
		_game_over_menu = GetNode<PvzStoneButton>("UILayer/Overlay/GameOverMenu");
		_abort_label = GetNode<Label>("UILayer/Overlay/AbortLabel");

		_result_button.Pressed += _return_to_menu;
		// 原版 `GameOverDialog`：页脚「再次尝试」，右上角另挂「主菜单」
		_game_over_retry.Pressed += _restart_level;
		_game_over_menu.Pressed += _return_to_menu;
		_pause_dialog.setup_in_game();
		// 暂停中树是停的，这块面板要自己认「暂停 / 游戏菜单」的当前绑定
		_pause_dialog.close_actions.Clear();
		_pause_dialog.close_actions.Add(KeyBindings.ACTION_PAUSE);
		_pause_dialog.close_actions.Add(KeyBindings.ACTION_MENU);
		_pause_dialog.closed += _on_pause_closed;
		_pause_dialog.almanac_requested += _open_almanac;
		_pause_dialog.restart_requested += _request_restart;
		_pause_dialog.main_menu_requested += _request_leave_to_menu;
		_confirm_dialog.confirmed += _on_confirm_accepted;
		_confirm_dialog.canceled += _on_confirm_canceled;
		_hide_overlay();

		_entry = BattleLauncher.take();
		if (!_setup_level())
		{
			return;
		}
		// 本关会出场的僵尸动画场景现在就丢给后台线程解析（`AssetWarmup`）：
		// 一份僵尸场景要解析 2~5 s，等第一波真正出怪时再同步读，那一帧就硬卡几秒
		_warm_level_zombie_scenes();
		// 进关装配开始前：模组想换卡池 / 改出怪表 / 调参数，挂这里
		CoreEvents.emit(CoreEvents.BATTLE_PREPARING, new GodotDictionary
		{
			{ "level", _entry_int("level") },
			{ "level_id", _level_def != null ? _level_def.level_id : new StringName("") },
			{ "is_replay", _entry_bool("is_replay") },
		});
		_create_seed_bank();
		// 选卡界面几秒后要一次开几十张卡，把本关候选植物的场景插到预热队首（见 `_prioritize_chooser_candidates`）
		_prioritize_chooser_candidates();
		if (!_create_hud())
		{
			return;
		}
		// 能选卡的关：从进关起卡槽卡片与铲子 / 菜单木牌先不画
		if (_level_def != null && _level_def.can_choose_cards)
		{
			_hud.set_chooser_mode(true);
		}
		if (!_create_flow())
		{
			return;
		}
		if (!_create_manager())
		{
			return;
		}
		// 开局预置植物要在流程起播前就摆好（过场第一帧就得看得见）
		_apply_initial_plants();
		_apply_preset_ice();
		_create_modes();
		_create_spawner();
		_create_sun_spawner();
		_create_bullet_collision();
		_connect_sun_requests();
		_create_hand();
		_create_item_system();
		_create_whack_system();
		_create_beghouled_system();
		_create_portal_system();
		_create_pot_system();
		_create_izombie_system();
		_create_placement_preview();
		_create_operation_hints();
		_create_debug_overlay();
		_create_assists();
		_create_packet_layer();
		_place_layers();
		GetViewport().SizeChanged += _place_layers;
		// 安卓实机上 CanvasLayer 下的全屏 Control 可能停在 0 尺寸（暂停面板于是缩在屏幕左上角）：
		// Overlay / 黑底补边各自钉住视口，改比例时自己跟（见 `PvzViewportFit`）
		PvzViewportFit.attach(_overlay);
		PvzViewportFit.attach(GetNode<ColorRect>("BackdropLayer/Letterbox"));
		_create_house_name_notice();
		_refresh_hud();
		SetProcess(true);
		CoreEvents.emit(CoreEvents.BATTLE_LEVEL_ENTERED, new GodotDictionary
		{
			{ "level", _entry_int("level") },
			{ "level_id", _level_def != null ? _level_def.level_id : new StringName("") },
			{ "scene_id", _scene_setting != null ? _scene_setting.id : new StringName("") },
			{ "round", _entry_int("round", 1) },
			{ "wave_count", _entry_int("wave_count") },
			{ "is_replay", _entry_bool("is_replay") },
			// 这一次的完整进关参数包（`BattleLauncher` 那一份的副本）：联机模组原样转给客户端，
			// 免得客户端按 id 反推（自制关卡 / 测试沙盒这类 level 为 0 的关反推不出来）
			{ "entry", _entry.Duplicate(true) },
		});
		_run_level_flow();
	}

	public override void _Process(double delta)
	{
		// 鼓点分层的输入：场上僵尸数（原版 `Music::UpdateMusicBurst()` 每帧读 Board）
		if (SoundManager.Instance != null)
		{
			SoundManager.Instance.set_music_burst_zombies(_count_zombies_on_screen());
		}
		if (_flow == null || _leaving)
		{
			return;
		}
		_hud_accum += (float)delta;
		if (_hud_accum >= HUD_REFRESH_INTERVAL)
		{
			_hud_accum = 0.0f;
			_refresh_hud();
		}
	}

	/// <summary>
	/// 键盘：`空格` = 暂停 / 继续，`Esc` = 游戏菜单（本工程两者落到同一块暂停面板）。
	///
	/// 用 `_Input` 而不是 `_UnhandledInput`：面板里的按钮会持有焦点，空格会被 GUI 先当成
	/// 「按下当前焦点按钮」吃掉，导致「空格呼出 / 恢复」时好时坏。
	/// </summary>
	public override void _Input(InputEvent @event)
	{
		if (_almanac != null)
		{
			return;
		}
		if (GlobalUtils.Instance != null && GlobalUtils.Instance.is_modal_overlay_open())
		{
			return;
		}
		if (@event.IsActionPressed(KeyBindings.ACTION_MENU))
		{
			// 手上还拿着卡 / 铲子时 ESC 先归手持物，空手那一下才弹暂停
			if (_hand != null && _hand.has_item())
			{
				return;
			}
			AcceptEvent();
			_toggle_pause_menu();
			return;
		}
		if (@event.IsActionPressed(KeyBindings.ACTION_PAUSE) && _can_pause_by_key())
		{
			AcceptEvent();
			_toggle_pause_menu();
		}
	}

	private bool _can_pause_by_key()
	{
		return _flow != null && (int)_flow.phase == (int)BattleFlow.Phase.BATTLE;
	}

	#region 外挂辅助（`BattleExtras` 问的几个只读条件 / 转发）

	private bool _can_slide_collect()
	{
		if (_leaving || !_operation_allowed || _almanac != null)
		{
			return false;
		}
		if (_hand != null && _hand.has_item())
		{
			return false;
		}
		return _pause_dialog == null || !_pause_dialog.Visible;
	}

	private bool _can_use_hotkeys()
	{
		if (_leaving || !_operation_allowed || _almanac != null)
		{
			return false;
		}
		return _chooser == null && (_pause_dialog == null || !_pause_dialog.Visible);
	}

	private void _activate_card_slot(int slot)
	{
		if (_hud != null)
		{
			_hud.activate_packet(slot - 1);
		}
	}

	private void _toggle_shovel_hotkey()
	{
		if (_hud != null)
		{
			_hud.toggle_shovel();
		}
	}

	#endregion

	#region 进关装配

	private bool _setup_level()
	{
		if (_entry.Count == 0)
		{
			_abort("没有进关参数\n请从主菜单的冒险木牌进入");
			return false;
		}
		_scene_setting = BattleScenes.find(ModLoader.Instance.registries, _entry_name("scene_id"));
		if (_scene_setting == null)
		{
			_abort($"场景没有登记：{_entry_name("scene_id")}");
			return false;
		}
		var key = _entry.ContainsKey("level_id") ? _entry["level_id"] : _entry["level"];
		_level_def = BattleLevels.create(ModLoader.Instance.registries, key);
		if (_level_def == null)
		{
			_abort($"关卡定义取不到（{key}）");
			return false;
		}
		return _create_map();
	}

	private bool _create_map()
	{
		if (string.IsNullOrEmpty(_scene_setting.map_scene))
		{
			_abort($"场景 {_scene_setting.id} 没有地图场景");
			return false;
		}
		var instance = AssetRegistry.instantiate(_scene_setting.map_scene);
		_map = instance as BattleMap;
		if (_map == null)
		{
			_abort($"地图场景建不起来：{_scene_setting.map_scene}");
			instance?.Free();
			return false;
		}
		_map_slot.AddChild(_map);
		return true;
	}

	private void _create_seed_bank()
	{
		// 原版 `LawnApp::IsChallengeWithoutSeedBank()`（种子雨）：整条卡槽都不存在，
		// 连阳光数 / 铲子也没有，玩家只用天上掉下来的种子包
		if (_level_def != null && !_level_def.has_seed_bank)
		{
			Log.Info("战斗场景：本关没有卡槽栏（挑战无卡槽），不建 SeedBank");
			return;
		}
		var cards = _level_def.get_starting_cards(ModLoader.Instance.registries);
		if (cards.Count == 0)
		{
			Log.Error("战斗场景：本关没有可用卡片，卡槽只占位");
			return;
		}
		var bank = new SeedBank
		{
			// 拉霸：三格卡面当卷轴，卡槽底板换 SunBank
			is_slot_machine = _level_def.is_slot_machine,
			// 坚不可摧：卡片不进冷却，只扣阳光（原版这一关种完立刻恢复可用）
			no_cooldown = _level_def.is_last_stand,
		};
		if (_level_def.conveyor_mode)
		{
			var pool = _level_def.get_conveyor_cards(ModLoader.Instance.registries);
			var initial = _level_def.get_conveyor_initial_cards(ModLoader.Instance.registries);
			// 卡池 + 开局手牌的动画场景后台读起来（传送带第一张卡通常几秒内就掉下来）
			_warm_card_scenes(pool);
			_warm_card_scenes(initial);
			if (!bank.setup_conveyor(pool, _level_def.conveyor_weights, initial,
					_level_def.conveyor_initial_delay))
			{
				return;
			}
			// 僵王战：补卡翻倍 + 按场面调权重（规则写在关卡脚本 `conveyor_weight_for()`）
			bank.conveyor_interval_scale = _level_def.conveyor_interval_scale;
			bank.conveyor_weight_rule = Callable.From((StringName card_id, int weight, SeedBank target, Node field) =>
				_level_def.conveyor_weight_for(card_id, weight, target, field));
			bank.conveyor_context = _manager;
			_seed_bank = bank;
			Log.Info($"战斗场景：传送带卡槽就绪（卡池 {pool.Count} 张 / 开局 {initial.Count} 张）");
			return;
		}
		if (!bank.setup(cards, _level_def.starting_sun))
		{
			return;
		}
		_seed_bank = bank;
		// 卡槽里这几张卡进关后很快就要种（向日葵 / 豌豆），动画场景先在后台上车
		_warm_card_scenes(cards);		Log.Info($"战斗场景：卡槽就绪（{cards.Count} 张卡 / 初始阳光 {bank.sun}）");
	}

	#region 角色场景后台预热

	/// <summary>
	/// 把本关**可能出场**的僵尸动画场景丢进后台预热队列
	///
	/// 点名来源是关卡自己的 `allowed_zombies`（原版 `gZombieAllowedLevels` 逐关一行）+ 僵王关的
	/// `boss_zombie_pool`，不做「全量扫描」：114 份场景总共要解析一分多钟，没必要为了本关用不到的
	/// 僵尸占 CPU。`allowed_zombies` 留空（按登记顺序兜底的老关卡）时这一关就不预热，
	/// 行为与改动前一致，只是第一只僵尸仍旧当场读。
	/// </summary>
	private void _warm_level_zombie_scenes()
	{
		if (_level_def == null)
		{
			return;
		}
		var paths = new System.Collections.Generic.List<string>();
		_collect_zombie_scene_paths(_level_def.allowed_zombies, paths);
		_collect_zombie_scene_paths(_level_def.boss_zombie_pool, paths);
		AssetWarmup.warm(paths);
	}

	/// <summary>
	/// 把卡槽里这些卡的动画场景丢进后台预热队列（向日葵 / 豌豆这种进关几秒就要种的先读）
	///
	/// 传送带关卡给的是卡池 + 开局手牌，两条都要；僵尸卡（我是僵尸模式）走僵尸场景。
	/// </summary>
	private static void _warm_card_scenes(Godot.Collections.Array<CardDef> cards)
	{
		if (cards == null || cards.Count == 0)
		{
			return;
		}
		var paths = new System.Collections.Generic.List<string>();
		foreach (var card in cards)
		{
			_collect_card_scene_path(card, paths);
		}
		AssetWarmup.warm(paths);
	}

	/// <summary>一张卡的动画场景路径（僵尸卡走僵尸场景、植物卡走植物场景；取不到就跳过）</summary>
	private static void _collect_card_scene_path(CardDef card, System.Collections.Generic.List<string> out_paths)
	{
		if (card == null)
		{
			return;
		}
		if (card.is_zombie())
		{
			_collect_zombie_scene_paths(new Godot.Collections.Array<StringName> { card.zombie_id }, out_paths);
			return;
		}
		var def = PlantRegistry.find(ModLoader.Instance.registries, card.plant_id);
		if (def != null && !string.IsNullOrEmpty(def.scene_path))
		{
			out_paths.Add(def.scene_path);
		}
	}

	/// <summary>
	/// 把本关候选卡（选卡界面要画的那几十张）的动画场景插到后台预热队首
	///
	/// 选卡界面在进关后几秒就弹，`_build_grid` 一次开几十张卡、每张卡面都要一份角色场景
	/// （首次读 200~700 ms）。不提前读，就在「弹出」那一帧串行读十几份 —— 这个界面的卡顿全在这儿。
	/// 候选表与 `_run_seed_chooser()` 同源（`get_chooser_pages`，查表不读盘）；
	/// `AssetWarmup.prioritize` 只是调整后台队列顺序，不阻塞进关。
	/// </summary>
	private void _prioritize_chooser_candidates()
	{
		if (_level_def == null || !_level_def.can_choose_cards)
		{
			return;
		}
		var paths = new System.Collections.Generic.List<string>();
		foreach (var card in _chooser_candidates())
		{
			_collect_card_scene_path(card, paths);
		}
		AssetWarmup.prioritize(paths);
	}

	/// <summary>选卡界面的候选卡（把 `get_chooser_pages()` 的分页摊平）</summary>
	private Godot.Collections.Array<CardDef> _chooser_candidates()
	{
		var candidates = new Godot.Collections.Array<CardDef>();
		if (_level_def == null)
		{
			return candidates;
		}
		foreach (var entry in _level_def.get_chooser_pages(ModLoader.Instance.registries))
		{
			if (!entry.ContainsKey("cards"))
			{
				continue;
			}
			foreach (var card_variant in entry["cards"].AsGodotArray())
			{
				if (card_variant.Obj is CardDef card)
				{
					candidates.Add(card);
				}
			}
		}
		return candidates;
	}

	/// <summary>僵尸 id → 它的动画场景路径（取不到的 id 跳过，预热是尽力而为）</summary>
	private static void _collect_zombie_scene_paths(Godot.Collections.Array<StringName> zombie_ids,
		System.Collections.Generic.List<string> out_paths)
	{
		if (zombie_ids == null)
		{
			return;
		}
		foreach (var zombie_id in zombie_ids)
		{
			var def = ZombieRegistry.find(ModLoader.Instance.registries, zombie_id);
			if (def != null && !string.IsNullOrEmpty(def.scene_path))
			{
				out_paths.Add(def.scene_path);
			}
		}
	}

	/// <summary>
	/// 提前读「当前冒险关」会出场的僵尸场景（主菜单停着时调）
	///
	/// 一份僵尸场景要解析 2~5 s，进关后才开始读的话，开场「展示僵尸」只能干等几秒。
	/// 主菜单到进关通常还有好几秒，正好把这批读完。没有用户 / 关卡取不到就安静跳过。
	/// </summary>
	public static void warm_adventure_level_zombies()
	{
		var profile = UserManager.Instance.get_current_profile();
		if (profile == null || profile.level <= 0)
		{
			return;
		}
		var level_def = AdventureProgress.create_level(profile.level, AdventureProgress.get_round());
		if (level_def == null)
		{
			return;
		}
		var paths = new System.Collections.Generic.List<string>();
		_collect_zombie_scene_paths(level_def.allowed_zombies, paths);
		_collect_zombie_scene_paths(level_def.boss_zombie_pool, paths);
		if (paths.Count == 0)
		{
			return;
		}
		AssetWarmup.warm(paths);
	}

	/// <summary>等这批僵尸的场景进缓存：插到预热队首 → 每帧问一次，最多等 [constant SCENE_WAIT_MS]
	///
	/// 等到＝回来建动画只剩 `instantiate()`（几毫秒）；等不到就放行，调用方照旧同步读（行为不退化）。
	/// 走 `ProcessFrame` 而不是 `_Process`，过场被暂停时也能推进。
	/// </summary>
	private async Task _wait_zombie_scenes(Godot.Collections.Array<StringName> zombie_ids)
	{
		var paths = new System.Collections.Generic.List<string>();
		_collect_zombie_scene_paths(zombie_ids, paths);
		if (paths.Count == 0)
		{
			return;
		}
		AssetWarmup.prioritize(paths);
		var deadline = Time.GetTicksMsec() + SCENE_WAIT_MS;
		while (Time.GetTicksMsec() < deadline)
		{
			var pending = false;
			foreach (var path in paths)
			{
				if (!AssetRegistry.is_cached(path))
				{
					pending = true;
					break;
				}
			}
			if (!pending)
			{
				return;
			}
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			if (_leaving || !IsInsideTree())
			{
				return;
			}
		}
		Log.Warn("战斗场景：僵尸场景等到超时仍未读完，展示僵尸按同步读兜底");
	}

	#endregion

	private bool _create_hud()
	{
		var instance = AssetRegistry.instantiate(HUD_SCENE);
		_hud = instance as BattleHud;
		if (_hud == null)
		{
			Log.Error($"战斗场景：HUD 场景实例化失败（{HUD_SCENE}）");
			instance?.Free();
			return false;
		}
		_hud_slot.AddChild(_hud);
		_hud.setup(_seed_bank);
		// 铲子要通关 1-4 才解锁；非冒险模式照原版直接画
		_hud.set_shovel_enabled(_level_def.show_shovel
			&& (!BattleLevels.is_one_of(_level_def.adventure_level, BattleLevels.TUTORIAL_LEVEL_IDS)
				|| AdventureProgress.is_shovel_unlocked()));
		_hud.packet_selected += _on_packet_selected;
		_hud.packet_deselected += _on_packet_deselected;
		_hud.packet_rejected += _on_packet_rejected;
		_hud.menu_pressed += _open_pause_menu;
		_hud.shovel_toggled += _on_shovel_toggled;
		_hud.item_pressed += _on_item_pressed;
		if (_level_def.is_final_boss)
		{
			_hud.set_boss_mode(true);
		}
		return true;
	}

	/// <summary>
	/// 卡槽栏所在的 `HudLayer` 画在哪一层：默认世界层之上（`LAYER_HUD`，宽屏后草坪灌木 / 镜头右移
	/// 会伸进卡槽区）；设置页「画面」组勾上「卡槽栏使用世界层」就回原版那层（`LAYER_HUD_WORLD`，
	/// 原版 `CanvasLayerCardSlot` 的 -1），阳光 / 雾 / 植物会盖住卡槽。只改层号，卡槽状态 / 点击都不受影响。
	/// </summary>
	private void _apply_card_slot_layer()
	{
		if (_hud_layer == null)
		{
			return;
		}
		var world = GameplaySettings.Instance != null && GameplaySettings.Instance.is_card_slot_world_layer();
		_hud_layer.Layer = world ? RenderLayers.LAYER_HUD_WORLD : RenderLayers.LAYER_HUD;
	}

	/// <summary>设置页开关改了立刻生效（同 `BattleMap._on_gameplay_setting_changed`，只认自己那条 key）</summary>
	private void _on_gameplay_setting_changed(StringName key, bool value)
	{
		if (key == GameplaySettings.KEY_CARD_SLOT_WORLD_LAYER)
		{
			_apply_card_slot_layer();
		}
		else if (GameplaySettings.is_item_key(key))
		{
			// 道具开关：刚关掉的那件如果正拿在手上，`BattleItems` 会放下（手推车里的植物放回原格）
			_items?.refresh_enabled();
		}
	}

	private void _place_layers()
	{
		if (_manager == null)
		{
			return;
		}
		var map = _manager.get_map();
		if (map == null)
		{
			return;
		}
		var origin = map.get_battle_origin();
		if (_sun_layer != null)
		{
			_sun_layer.Position = origin;
			_sun_layer.Size = BattleMap.BOARD_SIZE;
		}
		if (_hud != null)
		{
			_hud.place_at(origin);
		}
		if (_packet_layer != null && IsInstanceValid(_packet_layer))
		{
			_packet_layer.Position = origin;
			_packet_layer.Size = BattleMap.BOARD_SIZE;
		}
		_position_chooser(origin);
	}

	/// <summary>
	/// 把 `UILayer/Overlay` 按当前视口钉成全屏矩形。
	///
	/// 安卓实机上这个 CanvasLayer 下的 Control 会停在 `(0,0)` 尺寸：挂在它下面、靠 0.5 锚点
	/// 居中的面板（暂停 / 确认 / 结算 / 失败 / 图鉴覆盖层）就整体落到屏幕左上角
	/// （2026-12-11 APK 反馈：暂停菜单只剩右下四分之一）。引擎的 `size_changed` 在这条
	/// 链路上补不回来，所以除了进关与改比例各钉一次，**每次弹面板之前**还要再钉一次。
	/// </summary>
	private void _fit_overlay_to_viewport()
	{
		PvzViewportFit.fit(_overlay);
	}

	private void _create_house_name_notice()
	{
		if (_ui_layer == null || _level_def == null)
		{
			return;
		}
		var is_challenge = _is_challenge_entry();
		if (_level_def.adventure_level <= 0 && !is_challenge)
		{
			return;
		}
		var instance = AssetRegistry.instantiate(HOUSE_NAME_NOTICE_SCENE);
		var notice = instance as HouseNameNotice;
		if (notice == null)
		{
			Log.Error($"战斗场景：进关房屋名场景实例化失败（{HOUSE_NAME_NOTICE_SCENE}）");
			instance?.Free();
			return;
		}
		// 挂 `UILayer`（屏幕坐标）：原版字钉在屏幕上，镜头右移看僵尸时不跟草坪跑
		_ui_layer.AddChild(notice);
		// 这条字按整屏中线居中：CanvasLayer 下父级可能是 0 宽，把横向铺满自己的视口
		PvzViewportFit.attach(notice, true);
		notice.show_house_name(is_challenge ? _level_def.display_name : _house_name_text(),
			_survival_flags_text());
	}

	private string _survival_flags_text()
	{
		if (_flow is not BattleFlowSurvival survival || survival.survival_stage <= 0)
		{
			return "";
		}
		var flags = Mathf.FloorToInt((float)(survival.survival_stage * survival.waves_per_stage)
			/ BattleFlow.FLAG_WAVE_EVERY);
		return _flags_completed_text(flags);
	}

	private string _house_name_text()
	{
		var profile = UserManager.Instance?.get_current_profile();
		var user_name = profile != null ? profile.name : PLACEHOLDER_PLAYER_NAME;
		return user_name + _house_name_suffix();
	}

	private string _house_name_suffix()
	{
		if (_scene_setting == null)
		{
			return "的房子";
		}
		if (_scene_setting.stage == BattleSceneSetting.Stage.POOL)
		{
			return "的后院";
		}
		if (_scene_setting.stage == BattleSceneSetting.Stage.ROOF)
		{
			return "的屋顶";
		}
		return "的房子";
	}

	private bool _create_flow()
	{
		// 脚本关的 flow_id 在 `battle_flow`，JSON 关在 `level_flow`，宿主两条都认
		_flow = BattleFlows.create_any(ModLoader.Instance.registries, _entry_name("flow_id"));
		if (_flow == null)
		{
			_abort($"战斗流程取不到：{_entry_name("flow_id")}");
			return false;
		}
		_level_def.configure_flow(_flow, _scene_setting, _entry_int("round", 1));
		_flow.huge_wave_incoming += _on_huge_wave_incoming;
		_flow.huge_wave_sound += _on_huge_wave_sound;
		_flow.next_wave_coming += _on_next_wave_coming;
		_flow.final_wave_incoming += _on_final_wave_incoming;
		_flow.final_wave_sound += _on_final_wave_sound;
		_flow.phase_changed += _on_flow_phase_changed;
		if (_flow is BattleFlowSurvival survival)
		{
			survival.next_stage_started += _on_survival_next_stage;
		}
		_level_def.on_flow_started(_flow);
		if (_hud != null)
		{
			_hud.set_level_name(_level_name_text());
		}
		return true;
	}

	private string _level_name_text()
	{
		if (_level_def == null)
		{
			return "";
		}
		if (_level_def.is_survival && _flow is BattleFlowSurvival survival)
		{
			return $"{_level_def.display_name} - {_flags_completed_text(survival.get_flags_completed())}";
		}
		if (_level_def.is_survival)
		{
			return _level_def.display_name;
		}
		if (_level_def.adventure_level > 0)
		{
			return $"关卡{_level_def.display_name}";
		}
		return _level_def.display_name;
	}

	private string _flags_completed_text(int flags)
	{
		var count = Mathf.Max(flags, 0);
		var word = count == 1 ? "1轮" : $"{count}轮";
		return $"{word}面旗帜完成";
	}

	private bool _create_manager()
	{
		_manager = new BattleManager
		{
			Name = "BattleManager",
		};
		AddChild(_manager);
		if (!_manager.setup(_level_def, _scene_setting, _entry_int("round", 1),
				ModLoader.Instance.registries, _flow, _seed_bank, _map, _battle_seed()))
		{
			_abort("战斗管理器初始化失败");
			return false;
		}
		if (_seed_bank != null && _seed_bank.is_conveyor)
		{
			_seed_bank.conveyor_context = _manager;
		}
		// 泳池清洁车 / 屋顶清洁车 / 坚果愈合术 / 钉耙：按当前用户档的商店购买记录
		var profile = UserManager.Instance?.get_current_profile();
		_manager.pool_cleaner_owned = profile != null && profile.owns_pool_cleaner();
		_manager.roof_cleaner_owned = profile != null && profile.owns_roof_cleaner();
		_manager.wall_nut_first_aid_owned = profile != null && profile.owns_wall_nut_first_aid();
		if (profile != null && profile.rake_stock > 0 && _level_def.allow_rake && _manager.place_rake())
		{
			profile.consume_rake();
			UserManager.Instance.save_users();
		}
		_manager.battle_started += _on_battle_started;
		_manager.wave_started += _on_wave_started;
		_manager.all_waves_spawned += _on_all_waves_spawned;
		_manager.battle_ended += _on_battle_ended;
		_manager.zombie_died += _on_zombie_died_for_loot;
		_manager.zombie_loot_requested += _on_zombie_loot_requested;
		_manager.level_award_source += _on_level_award_source;
		// 地图此时已 relayout，镜头停靠点才能按底图算准
		if (_camera != null)
		{
			var start_x = float.NaN;
			if (_level_def != null && _level_def.has_camera_init_x())
			{
				start_x = _level_def.camera_init_x;
			}
			_camera.bind(_map, start_x);
		}
		return true;
	}

	private void _create_modes()
	{
		_tutorial = new TutorialDirector
		{
			Name = "TutorialDirector",
		};
		AddChild(_tutorial);
		if (!_tutorial.setup_mode(_manager, _level_def, this) || !_tutorial.mount(_overlay))
		{
			_tutorial.QueueFree();
			_tutorial = null;
		}
		if (_level_def != null && _level_def.is_bowling)
		{
			_bowling = new BowlingMode
			{
				Name = "BowlingMode",
			};
			AddChild(_bowling);
			if (!_bowling.setup_mode(_manager, _level_def, this))
			{
				_bowling.QueueFree();
				_bowling = null;
			}
		}
		if (_level_def != null && _level_def.is_zombiquarium)
		{
			_zombiquarium = new ZombiquariumMode
			{
				Name = "ZombiquariumMode",
			};
			AddChild(_zombiquarium);
			if (!_zombiquarium.setup_mode(this, _level_def))
			{
				_zombiquarium.QueueFree();
				_zombiquarium = null;
			}
		}
		// 坚不可摧：摆阵阶段右下角的「开始进攻 / 继续进攻」木牌
		if (_level_def != null && _level_def.is_last_stand)
		{
			_last_stand_mode = new LastStandMode
			{
				Name = "LastStandMode",
			};
			AddChild(_last_stand_mode);
			_last_stand_mode.setup_mode(this, _level_def);
		}
	}

	public LastStandMode get_last_stand()
	{
		return _last_stand_mode;
	}

	public ZombiquariumMode get_zombiquarium()
	{
		return _zombiquarium;
	}

	/// <summary>
	/// 我是僵尸导演（脑子层 / 轮次 / 进度都在它身上；没建返回 null）
	/// </summary>
	public IzombieDirector get_izombie_director()
	{
		return _izombie != null && IsInstanceValid(_izombie) ? _izombie : null;
	}

	public void show_bowling_stripe(bool visible = true)
	{
		if (_bowling != null)
		{
			_bowling.show_stripe(visible);
		}
	}

	private void _create_spawner()
	{
		_spawner = new ZombieSpawner
		{
			Name = "ZombieSpawner",
		};
		AddChild(_spawner);
		if (!_spawner.setup(_manager, ModLoader.Instance.registries))
		{
			Log.Warn("战斗场景：出怪系统没有就绪，本场不会出僵尸");
			_spawner.QueueFree();
			_spawner = null;
		}
	}

	private void _create_sun_spawner()
	{
		if (_sun_spawner == null)
		{
			Log.Warn("战斗场景：场景里没有 SkySunSpawner 节点，本关不掉阳光");
			return;
		}
		var drop_sky = _level_def == null || _level_def.drop_sky_sun;
		var large_sun = _level_def != null && _level_def.large_sky_sun;
		_sun_spawner.setup(_manager, _scene_setting, _sun_layer, drop_sky, large_sun, _battle_seed());
		_sun_spawner.set_pick_gate(Callable.From((Vector2 at) => _can_pick_sun(at)));
	}

	/// <summary>
	/// 阳光这一下能不能吃左键（原版命中顺序：手持物 → 卡槽条 → 阳光）
	/// </summary>
	private bool _can_pick_sun(Vector2 at_world)
	{
		if (_hand != null && _hand.has_item())
		{
			return false;
		}
		if (!_operation_allowed)
		{
			return false;
		}
		if (_hud == null || _sun_layer == null)
		{
			return true;
		}
		var screen = _sun_layer.GetGlobalTransformWithCanvas() * at_world;
		return !_hud.get_seed_bank_rect().HasPoint(screen);
	}

	private void _create_bullet_collision()
	{
		var collision = new BulletCollision
		{
			Name = "BulletCollision",
		};
		AddChild(collision);
		collision.setup(_manager);
	}

	private void _connect_sun_requests()
	{
		var events = ModLoader.Instance.events;
		events.subscribe(CoreEvents.BATTLE_SUN_SPAWN_REQUESTED, _on_sun_spawn_requested, 0, this);
		events.subscribe(CoreEvents.BATTLE_COIN_SPAWN_REQUESTED, _on_coin_spawn_requested, 0, this);
		events.subscribe(CoreEvents.BATTLE_COIN_MAGNET_REQUESTED, _on_coin_magnet_requested, 0, this);
		events.subscribe(CoreEvents.BATTLE_PLANT_MORPH_REQUESTED, _on_plant_morph_requested, 0, this);
	}

	private void _on_sun_spawn_requested(GodotDictionary payload)
	{
		if (_sun_spawner == null)
		{
			return;
		}
		var at = payload.ContainsKey("position") ? payload["position"].AsVector2() : Vector2.Zero;
		var value = payload.ContainsKey("value") ? payload["value"].AsInt32() : Sun.DEFAULT_VALUE;
		var scale = payload.ContainsKey("scale") ? payload["scale"].AsSingle() : Sun.DEFAULT_SCALE;
		_sun_spawner.spawn_from_plant(at, value, scale);
	}

	/// <summary>
	/// 金盏花产钱：板坐标 → 屏幕坐标，落一枚会弹跳的 `COIN_MOTION_COIN` 钱
	/// </summary>
	private void _on_coin_spawn_requested(GodotDictionary payload)
	{
		if (_ui_layer == null || _manager == null)
		{
			return;
		}
		var plant = payload.ContainsKey("plant") ? payload["plant"].As<Plant>() : null;
		if (plant != null && (!IsInstanceValid(plant) || !plant.is_alive()))
		{
			return;
		}
		var kind = payload.ContainsKey("kind") ? payload["kind"].AsStringName() : new StringName("silver");
		var board_at = payload.ContainsKey("position") ? payload["position"].AsVector2() : Vector2.Zero;
		var coin = _drop_coin_at(kind, board_at, _coin_ground_y(board_at));
		if (coin == null)
		{
			return;
		}
		Log.Info($"战斗场景：金盏花冒钱（{coin.get_label()}）");
	}

	private static string _coin_scene(StringName kind)
	{
		return COIN_SCENES.ContainsKey(kind) ? COIN_SCENES[kind].AsString() : COIN_SCENES["gold"].AsString();
	}

	/// <summary>
	/// 吸金菇：挑离它最近的一枚「已经能捡」的钱，让它飞进钱袋
	/// </summary>
	private void _on_coin_magnet_requested(GodotDictionary payload)
	{
		if (_ui_layer == null)
		{
			return;
		}
		var plant = payload.ContainsKey("plant") ? payload["plant"].As<Plant>() : null;
		if (plant == null || !IsInstanceValid(plant) || !plant.is_alive())
		{
			return;
		}
		var origin = _manager?.get_map()?.get_battle_origin() ?? Vector2.Zero;
		var center = origin + plant.Position + new Vector2(40.0f, 40.0f);
		CoinBase best = null;
		var best_distance = float.PositiveInfinity;
		foreach (var child in _ui_layer.GetChildren())
		{
			if (child is not CoinBase coin || !coin.can_be_picked())
			{
				continue;
			}
			var distance = center.DistanceTo(coin.Position);
			if (distance < best_distance)
			{
				best_distance = distance;
				best = coin;
			}
		}
		if (best == null)
		{
			return;
		}
		best.request_collect();
		CoreEvents.set_flag(payload, CoreEvents.KEY_FOUND);
	}

	private void _on_plant_morph_requested(GodotDictionary payload)
	{
		if (_manager == null)
		{
			return;
		}
		var plant = payload.ContainsKey("plant") ? payload["plant"].As<Plant>() : null;
		if (plant == null)
		{
			return;
		}
		var target = payload.ContainsKey("target_id") ? payload["target_id"].AsStringName() : new StringName("");
		_manager.morph_plant(plant, target);
	}

	public override void _ExitTree()
	{
		// 倍速是全局的（`Engine.TimeScale`）：中途退出 / 重开这一关也要还原，别把下一关带快
		_restore_game_speed();
		if (GameplaySettings.Instance != null)
		{
			GameplaySettings.Instance.Changed -= _on_gameplay_setting_changed;
		}
		// 本场景注册的监听都挂了 owner = self，一条就能退干净
		ModLoader.Instance.events.unsubscribe_owner(this);
	}

	/// <summary>
	/// 手（拿卡 / 拿铲子 / 拿锤子）与它的三个回调
	/// </summary>
	private bool _create_hand()
	{
		_hand = new HandSystem
		{
			Name = "HandSystem",
		};
		_ui_layer.AddChild(_hand);
		_hand.item_taken += _on_hand_item_taken;
		_hand.item_cleared += _on_hand_item_cleared;
		_hand.item_triggered += _on_hand_item_triggered;
		return true;
	}

	/// <summary>
	/// 道具系统：挂在场景树上（不进 `UILayer`，它自己不需要画东西，UI 在 `BattleHud` 的道具栏里）
	///
	/// 三件道具的开关在设置页，关掉的那件连格子都不画；没有道具栏（HUD 建失败）也照常装，
	/// 只是少一个点击入口，手持物仍可由模组 / 调试直接 `take()`。
	/// </summary>
	private void _create_item_system()
	{
		_items = new BattleItems
		{
			Name = "BattleItems",
		};
		AddChild(_items);
		if (!_items.setup(this, _hand, _hud != null ? _hud.get_item_bar() : null))
		{
			_items.QueueFree();
			_items = null;
		}
	}

	/// <summary>
	/// 道具栏点了某一格：交给 `BattleItems`（冷却 / 拿起来 / 放下都在那里）
	/// </summary>
	private void _on_item_pressed(StringName item_id)
	{
		_items?.press(item_id);
	}

	/// <summary>
	/// 现在能不能用道具：与拿植物卡 / 铲子同一条门槛（过场 / 失败 / 通关后都不行）
	/// </summary>
	public bool can_use_items()
	{
		return _operation_allowed && !_leaving && !_level_finished && _manager != null;
	}

	private void _create_whack_system()
	{
		if (_manager == null || _level_def == null || !_level_def.is_whack_a_zombie)
		{
			return;
		}
		_whack = new WhackAZombieDirector
		{
			Name = "WhackAZombieDirector",
		};
		AddChild(_whack);
		if (!_whack.setup(_manager, this))
		{
			_whack.QueueFree();
			_whack = null;
			return;
		}
		_hammer = new HammerCursor
		{
			Name = "HammerCursor",
		};
		_ui_layer.AddChild(_hammer);
		_hammer.setup(Callable.From(() => _can_show_hammer()));
		_whack.cursor = _hammer;
		// 命中 Pow 原版在 `RENDER_LAYER_ABOVE_UI`：挂 UILayer + 屏幕坐标，压 HUD、仍压不过锤子
		_whack.fx_layer = _ui_layer;
	}

	private void _create_beghouled_system()
	{
		if (_manager == null || _level_def == null)
		{
			return;
		}
		if (!(_level_def.is_beghouled || _level_def.is_beghouled_twist))
		{
			return;
		}
		_beghouled = new BeghouledMode
		{
			Name = "BeghouledMode",
			twist = _level_def.is_beghouled_twist,
		};
		AddChild(_beghouled);
		if (!_beghouled.setup_mode(_manager, _level_def, this))
		{
			_beghouled.QueueFree();
			_beghouled = null;
		}
	}

	public BeghouledMode get_beghouled()
	{
		return _beghouled;
	}

	/// <summary>
	/// 斗转星移的传送门模式（不是这一关返回 null）
	/// </summary>
	private void _create_portal_system()
	{
		if (_manager == null || _level_def == null || !_level_def.is_portal_combat)
		{
			return;
		}
		_portal = new PortalCombat
		{
			Name = "PortalCombat",
		};
		AddChild(_portal);
		if (!_portal.setup(_manager, this))
		{
			_portal.QueueFree();
			_portal = null;
		}
	}

	public PortalCombat get_portal_combat()
	{
		return _portal;
	}

	private void _create_pot_system()
	{
		if (_manager == null || _level_def == null || !_level_def.is_pot_mode)
		{
			return;
		}
		_pots = new ScaryPotDirector
		{
			Name = "ScaryPotDirector",
		};
		AddChild(_pots);
		if (!_pots.setup(_manager, this, BattleLevel.ToVariantArray(_level_def.pot_batches)))
		{
			_pots.QueueFree();
			_pots = null;
		}
	}

	private void _create_izombie_system()
	{
		if (_manager == null || _level_def == null || !_level_def.is_izombie)
		{
			return;
		}
		_izombie = new IzombieDirector
		{
			Name = "IzombieDirector",
		};
		AddChild(_izombie);
		if (!_izombie.setup(_manager, this, _level_def))
		{
			_izombie.QueueFree();
			_izombie = null;
		}
	}

	public void setup_slot_machine()
	{
		if (_slot_machine != null && IsInstanceValid(_slot_machine))
		{
			return;
		}
		if (_level_def == null || !_level_def.is_slot_machine)
		{
			return;
		}
		_slot_machine = new SlotMachineMode
		{
			Name = "SlotMachineMode",
		};
		AddChild(_slot_machine);
		if (!_slot_machine.setup_slot(this))
		{
			_slot_machine.QueueFree();
			_slot_machine = null;
		}
	}

	/// <summary>
	/// 开战前的雾兜底：流程里没走到「小推车」那一拍（没有小推车的自制雾关）时直接把雾放到位
	/// </summary>
	public void finish_fog_roll_in()
	{
		if (_map != null && GodotObject.IsInstanceValid(_map))
		{
			_map.finish_fog_roll_in();
		}
	}

	/// <summary>
	/// 起雨（种子雨：原版 `Challenge::StartLevel()` 的 `FOLEY_RAIN`，只下雨不黑屏）
	/// </summary>
	public void start_rain_weather()
	{
		if (_leaving || _map == null)
		{
			return;
		}
		_map.start_rain_weather();
	}

	/// <summary>
	/// 装种子雨模式：天上开始掉免费种子包（原版 `Challenge::UpdateRainingSeeds()`）
	/// </summary>
	public void setup_raining_seeds()
	{
		if (_raining_seeds != null && IsInstanceValid(_raining_seeds))
		{
			return;
		}
		if (_level_def == null || !_level_def.is_raining_seeds)
		{
			return;
		}
		_raining_seeds = new RainingSeedsMode
		{
			Name = "RainingSeedsMode",
		};
		AddChild(_raining_seeds);
		if (!_raining_seeds.setup_rain_seeds(this))
		{
			_raining_seeds.QueueFree();
			_raining_seeds = null;
		}
	}

	/// <summary>
	/// 种子雨模式（不是种子雨 / 还没装好返回 null）
	/// </summary>
	public RainingSeedsMode get_raining_seeds()
	{
		return _raining_seeds;
	}

	#region 解谜模式转发

	public void spawn_pot_batch(int index, GodotArray batches = null)
	{
		_pots?.spawn_batch_with(index, batches ?? new GodotArray());
	}

	/// <summary>
	/// 砸罐子整关：开打 → 一批批清 → 批间清场 / 戴夫台词 / 摆下一批 → 判胜（源版是协程，
	/// 这里返回 `Task` 让流程事件能等到打完；别写成 `async void`，否则结算会提前跑）
	/// </summary>
	public async Task run_pot_battle(GodotArray batches = null, GodotArray dialogs = null, bool endless = false)
	{
		if (_pots != null)
		{
			await _pots.run_battle(batches ?? new GodotArray(), dialogs ?? new GodotArray(), endless);
		}
	}

	/// <summary>
	/// 我是僵尸整关：摆盘 → 一轮吃完 → 判胜 / 无尽换轮（源版是协程，这里返回 `Task`
	/// 让流程事件能等到打完；别写成 `async void`，否则奖杯和结算会在进关那一帧就跑）
	/// </summary>
	public async Task run_izombie_battle(bool endless = false)
	{
		if (_izombie != null)
		{
			await _izombie.run_battle(endless);
			return;
		}
		// 导演没建起来（关卡标记 / 场景装配异常）：也不能立刻返回——那会让
		// `BattleEventGain` 在进关那一帧结算。这里陪流程耗到分出胜负为止。
		Log.Error("战斗场景：我是僵尸导演不可用，整关流程将不会主动判胜");
		while (IsInstanceValid(this) && _flow != null && !_flow.is_finished())
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
	}

	#endregion

	private bool _can_show_hammer()
	{
		if (!_operation_allowed || _leaving || _level_finished)
		{
			return false;
		}
		if (_hand != null && _hand.has_item())
		{
			return false;
		}
		return _chooser == null && !_pause_dialog.Visible && _almanac == null
			&& (GlobalUtils.Instance == null || !GlobalUtils.Instance.is_modal_overlay_open());
	}

	/// <summary>
	/// 空手点草坪：打僵尸 → 挥锤；砸罐子 → 砸罐；僵尸迷阵 → 盘面拖动；玉米加农炮 → 选目标
	/// </summary>
	public override void _UnhandledInput(InputEvent @event)
	{
		if (!_operation_allowed || _leaving || _level_finished)
		{
			return;
		}
		if (@event is not InputEventMouseButton button || button.ButtonIndex != MouseButton.Left || !button.Pressed)
		{
			return;
		}
		if (_hand != null && _hand.has_item())
		{
			return;
		}
		if (_chooser != null || _pause_dialog.Visible || _almanac != null
			|| (GlobalUtils.Instance != null && GlobalUtils.Instance.is_modal_overlay_open()))
		{
			return;
		}
		var map = _manager?.get_map();
		if (map == null)
		{
			return;
		}
		// 鼠标事件是**视口**坐标；棋盘几何（`get_board_rect()` / `get_cell_at()` / `_origin`）在**画布**里。
		// 相机不在归位点时（对战整局停在 `ENTRY`）两者差一个 `canvas_transform`，一律走 `BattleMap` 的出口。
		var point = map.mouse_canvas_point();
		if (!map.get_board_rect().HasPoint(point))
		{
			return;
		}
		var board_point = map.viewport_to_board(GetViewport().GetMousePosition());
		if (_pots != null)
		{
			if (_pots.try_break_at(board_point))
			{
				AcceptEvent();
			}
			return;
		}
		if (_whack != null)
		{
			// 原版 `Challenge::MouseDown()` 只在 `MouseHitTest` 是 `OBJECT_TYPE_NONE` 时挥锤：
			// 点在植物上不挥（僵尸棚在植物身上时要去旁边点，不能隔着植物敲）
			var cell = map.get_cell_at(point);
			if (cell.X >= 0 && _manager.get_plant_at(cell.Y, cell.X) != null)
			{
				return;
			}
			_hammer?.play_swing();
			_whack.whack_at(board_point);
			AcceptEvent();
			return;
		}
		if (_beghouled != null)
		{
			if (_beghouled.handle_pointer_down(board_point))
			{
				AcceptEvent();
			}
			return;
		}
		var cannon = _find_ready_cob_cannon(board_point);
		if (cannon != null && _begin_cob_aim(cannon, board_point))
		{
			AcceptEvent();
		}
	}

	private Plant _find_ready_cob_cannon(Vector2 board_point)
	{
		if (_manager == null)
		{
			return null;
		}
		foreach (var plant in _manager.get_plants())
		{
			if (plant == null || !IsInstanceValid(plant) || !plant.is_alive())
			{
				continue;
			}
			if (plant.behavior is not PlantCobCannonComponent behavior || !behavior.is_ready_to_fire())
			{
				continue;
			}
			if (plant.get_collision_rect().HasPoint(board_point))
			{
				return plant;
			}
		}
		return null;
	}

	private bool _begin_cob_aim(Plant cannon, Vector2 click_point)
	{
		if (cannon.behavior is not PlantCobCannonComponent behavior || !behavior.try_begin_aim())
		{
			return false;
		}
		if (_hand == null)
		{
			return false;
		}
		// 原版 `mCobCannonCursorDelayCounter = 30` + 100 px 半径：这 0.3 秒内的近点点击算误点。
		// 存视口坐标 —— `HeldItem` 回调拿到的 `at` 是鼠标事件坐标（视口），和棋盘坐标不是一个空间。
		_cob_aim_ms = (int)Time.GetTicksMsec();
		_cob_aim_click = GetViewport().GetMousePosition();
		// 原版 `Plant::Die()` 会把准星清掉：炮死了就放掉手上的瞄准
		_cob_aim_plant = cannon;
		_cob_aim_removed = Callable.From(_on_cob_aim_plant_removed);
		cannon.Connect(Entity.SignalName.removed, _cob_aim_removed);
		_seed_bank?.clear_selection();
		var item = new HeldItem();
		item.setup("cob_cannon_target", "玉米加农炮",
			Callable.From((HeldItem held, Vector2 at) => _on_hand_fire_cob(held, at)));
		item.payload = cannon;
		item.preview_node = _make_cob_target_preview();
		// 原版 `CursorObject::Draw()`：`DrawImageCel(IMAGE_COBCANNON_TARGET, -11, 7, 0)`（左上角口径），
		// 但那坐标是在 80x80 光标框里 —— 得先减框原点 `(-25, -35)` 再换成居中精灵的中心，见常量注释
		item.cursor_offset = COB_TARGET_PREVIEW_OFFSET;
		if (!_hand.take(item))
		{
			// 没拿起来就别把炮留在「瞄准中」的提亮里，也别挂着 removed 连接
			_cob_aim_plant = null;
			cannon.Disconnect(Entity.SignalName.removed, _cob_aim_removed);
			_cob_aim_removed = default;
			behavior.cancel_aim();
			return false;
		}
		return true;
	}

	/// <summary>
	/// 瞄准中的炮被移除（被吃掉 / 铲掉 / 炸掉）：把准星收掉（原版 `Plant::Die()` 里的 `ClearCursor()`）
	/// </summary>
	private void _on_cob_aim_plant_removed()
	{
		_cob_aim_plant = null;
		if (_hand != null && _hand.has_item())
		{
			HeldItem item = _hand.get_item();
			if (item != null && item.id == "cob_cannon_target")
			{
				_hand.clear();
			}
		}
	}

	private CanvasItem _make_cob_target_preview()
	{
		return new Sprite2D
		{
			Texture = AssetRegistry.get_texture("res://pak/images/CobCannon_target.png"),
			Centered = true,
		};
	}

	private bool _on_hand_fire_cob(HeldItem item, Vector2 at)
	{
		if (_manager == null || item == null || !_operation_allowed)
		{
			return false;
		}
		var map = _manager.get_map();
		if (map == null)
		{
			return true;
		}
		// `at` 是鼠标事件坐标（视口）；炮口落点要棋盘局部、格子判定要画布 —— 统一走 `BattleMap` 的出口
		var board_point = map.viewport_to_board(at);
		// 原版 `MouseDownCobcannonFire()`：`y < 80`（画面上方卡槽带）不算落点，但照样清准星
		if (board_point.Y < BattleMap.LAWN_YMIN)
		{
			return true;
		}
		// 原版：点炮身 0.3 秒内、离原点击位置 < 100 px 算误点（继续拿着，不清准星）
		if ((int)Time.GetTicksMsec() - _cob_aim_ms < 300 && at.DistanceTo(_cob_aim_click) < 100.0f)
		{
			return false;
		}
		// 炮没了 / 已经不是就绪态：原版同样走 `ClearCursor()`，别把准星留在手上点不动
		if (item.payload.As<Plant>() is not Plant cannon || !IsInstanceValid(cannon) || !cannon.is_alive())
		{
			return true;
		}
		if (cannon.behavior is not PlantCobCannonComponent behavior)
		{
			return true;
		}
		var cell = map.cell_at_viewport(at);
		if (cell.X < 0)
		{
			return true;
		}
		var target = board_point.Clamp(Vector2.Zero, BattleMap.BOARD_SIZE);
		return behavior.fire_at(target, cell.Y);
	}

	private void _create_placement_preview()
	{
		if (_manager == null || _manager.get_map() == null)
		{
			return;
		}
		_placement_preview = new PlantPlacementPreview
		{
			Name = "PlantPlacementPreview",
		};
		_manager.get_battlefield().AddChild(_placement_preview);
		if (!_placement_preview.setup(_manager,
				Callable.From((int index, int lane, int col) => _placement_reject_reason(index, lane, col))))
		{
			_placement_preview.QueueFree();
			_placement_preview = null;
		}
	}

	/// <summary>
	/// 建「掉在草坪上的免费种子包」的表现层（原版 `COIN_USABLE_SEED_PACKET`）。
	///
	/// 与钱币 / 战利品同挂 `UILayer`（屏幕坐标、不跟相机）：原版这类卡画在
	/// `RENDER_LAYER_FOG, 0, 2` —— 压雾 / 暴雨 / 全部行实体，让给钱库与光标；
	/// 本作雾与雨都在世界层，留在草坪上就会被盖。层节点自身钉在棋盘原点，
	/// 所以卡片的 `Position` 仍按草坪坐标写（更位置 / 补间都不用加 `get_battle_origin()`）。
	/// </summary>
	private void _create_packet_layer()
	{
		if (_ui_layer == null)
		{
			return;
		}
		_packet_layer = new Control
		{
			Name = "PacketLayer",
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
		_packet_layer.ZIndex = RenderLayers.UI_PACKET;
		_ui_layer.AddChild(_packet_layer);
	}

	/// <summary>
	/// 挂一张「掉在草坪上的免费种子包」（种子雨 / 拉霸奖励 / 砸罐子共用）。
	///
	/// 位置按**草坪坐标**传给 [param packet]：层节点已经钉在棋盘原点，不再自己加
	/// `get_battle_origin()`。`z_index` 由层统一给（`RenderLayers.UI_PACKET`），卡自己带的
	/// 世界层 z 在这里没有意义（跨 CanvasLayer 只看 layer）。
	///
	/// 返回 `false` = 层没建好 / 正在离场，调用方自己 `QueueFree()`。
	/// </summary>
	public bool add_lawn_packet(Control packet)
	{
		if (packet == null || _packet_layer == null || !IsInstanceValid(_packet_layer) || _leaving)
		{
			return false;
		}
		packet.ZIndex = 0;
		_packet_layer.AddChild(packet);
		return true;
	}

	/// <summary>
	/// 草坪种子包层（探针 / 模组用；没建出来返回 null）
	/// </summary>
	public Control get_packet_layer()
	{
		return _packet_layer;
	}

	private string _placement_reject_reason(int card_index, int lane, int col)
	{
		if (_bowling != null)
		{
			return _bowling.reject_reason(card_index, lane, col);
		}
		if (_izombie != null)
		{
			return _izombie.reject_reason(card_index, lane, col);
		}
		if (_manager == null)
		{
			return "战斗已经结束";
		}
		// 原版 `Board::CanPlantAt()`：罐子格 / 冰道格一律 `PLANTING_NOT_HERE`
		if (_pots != null && _pots.pot_at_cell(lane, col) is ScaryPot pot && !pot.is_open)
		{
			return "这里被罐子占着，不能种";
		}
		if (_allows_zombie_card_placement() && _is_zombie_card(card_index))
		{
			return _zombie_card_place_reject_reason(card_index, lane, col);
		}
		return _manager.get_place_reject_reason(card_index, lane, col);
	}

	private bool _allows_zombie_card_placement()
	{
		return _level_def != null && _level_def.can_place_zombie_cards && _seed_bank != null;
	}

	private bool _is_zombie_card(int card_index)
	{
		if (_seed_bank == null)
		{
			return false;
		}
		var card = _seed_bank.get_card(card_index);
		return card != null && card.is_zombie();
	}

	private string _zombie_card_place_reject_reason(int card_index, int lane, int col)
	{
		if (_seed_bank == null)
		{
			return "卡槽不可用";
		}
		var bank_reason = _seed_bank.get_reject_reason(card_index);
		if (!string.IsNullOrEmpty(bank_reason))
		{
			return bank_reason;
		}
		var map = _manager.get_map();
		if (map == null)
		{
			return "战斗已经结束";
		}
		if (lane < 0 || lane >= _manager.get_row_count())
		{
			return "这里不能放（行号越界）";
		}
		if (!map.can_use_row(lane))
		{
			return "这一行还没有草皮";
		}
		if (col < 0 || col >= BattleManager.PLANT_COLUMNS)
		{
			return "这里不能放（列号越界）";
		}
		var card = _seed_bank.get_card(card_index);
		if (card == null)
		{
			return "卡片数据缺失";
		}
		if (!card.is_zombie())
		{
			return "这张卡不是僵尸";
		}
		var def = ZombieRegistry.find(ModLoader.Instance.registries, card.zombie_id);
		if (def == null)
		{
			return "这张卡没有对应的僵尸";
		}
		return _level_def != null ? _level_def.get_zombie_card_reject_reason(def, lane, col) : "";
	}

	private void _clear_placement_preview()
	{
		_placement_preview?.clear();
	}

	private void _create_operation_hints()
	{
		if (_manager == null || _manager.get_map() == null)
		{
			return;
		}
		_operation_hints = new OperationHintOverlay
		{
			Name = "OperationHintOverlay",
		};
		_manager.get_map().get_terrain().AddChild(_operation_hints);
		if (!_operation_hints.setup(_manager, _hand))
		{
			_operation_hints.QueueFree();
			_operation_hints = null;
		}
	}

	private void _create_debug_overlay()
	{
		if (_manager == null || _manager.get_map() == null)
		{
			return;
		}
		_debug_overlay = new EntityDebugOverlay
		{
			Name = "EntityDebugOverlay",
		};
		_manager.get_map().get_lawn().AddChild(_debug_overlay);
		if (!_debug_overlay.setup(_manager))
		{
			_debug_overlay.QueueFree();
			_debug_overlay = null;
		}
	}

	private void _create_assists()
	{
		_auto_collector = new AutoCollector
		{
			Name = "AutoCollector",
		};
		AddChild(_auto_collector);
		if (_manager != null && _manager.get_map() != null)
		{
			_damage_numbers = new DamageNumberLayer
			{
				Name = "DamageNumberLayer",
			};
			AddChild(_damage_numbers);
			if (!_damage_numbers.setup(_manager.get_battlefield()))
			{
				_damage_numbers.QueueFree();
				_damage_numbers = null;
			}
		}
		_extra_input = new BattleExtras
		{
			Name = "BattleExtras",
		};
		_extra_input.setup(Callable.From(() => _can_slide_collect()),
			Callable.From(() => _can_use_hotkeys()),
			Callable.From((int slot) => _activate_card_slot(slot)),
			Callable.From(() => _toggle_shovel_hotkey()));
		AddChild(_extra_input);
	}

	private async void _run_level_flow()
	{
		_timeline = new BattleTimelineRunner();
		_timeline.run(_level_def, this);
	}

	#endregion

	#region 调试 / 模组用的宿主能力

	/// <summary>
	/// 联机客户端的钱币闸门：返回 true = 本地不落钱（金盏花产钱 / 僵尸掉钱都拦）
	///
	/// 钱币同步不在本期范围（见 `docs/模块/联机.md` 的「已知裁剪」）：客户端的钱只影响
	/// 结算奖励，房主的钱袋才是账。单机 / 房主不挂（null）。
	/// </summary>
	public static System.Func<bool> coin_spawn_gate = null;

	public BattleManager get_battle_manager()
	{
		return _manager;
	}

	public BattleHud get_battle_hud()
	{
		return _hud;
	}

	public BattleMap get_battle_map()
	{
		return _map;
	}

	public SeedBank get_seed_bank()
	{
		return _seed_bank;
	}

	/// <summary>
	/// 本场选卡界面（不在选卡阶段时返回 null）—— 联机问它「我现在选了什么」
	/// </summary>
	public SeedChooserScreen get_chooser()
	{
		return _chooser != null && IsInstanceValid(_chooser) ? _chooser : null;
	}

	/// <summary>
	/// 联机：把一份合并卡表（`GodotArray` of `CardDef`）写进卡槽
	///
	/// 客户端照房主拼好的那一份对齐，两端「卡槽第几格」才指同一张卡（见 `docs/模块/联机.md`）。
	/// </summary>
	public void set_bank_cards(GodotArray cards)
	{
		_apply_chosen_cards(cards);
	}

	public HandSystem get_hand_system()
	{
		return _hand;
	}

	/// <summary>
	/// 联机用：房主下发的太阳落点直接落到场上（客户端的太阳生成器只收这一路）
	/// </summary>
	public SkySunSpawner get_sun_spawner()
	{
		return _sun_spawner;
	}

	/// <summary>
	/// 自动收集节点（`AutoCollector`）：模式方要强制阳光自动收时读它（对战见 `PvpDirector`）
	/// </summary>
	public AutoCollector get_auto_collector()
	{
		return _auto_collector;
	}

	public Control get_ui_overlay()
	{
		return _overlay;
	}

	public BattleLevel get_battle_level()
	{
		return _level_def;
	}

	public bool is_operation_allowed()
	{
		return _operation_allowed;
	}

	public CanvasItem make_plant_preview(CardDef card)
	{
		return _make_plant_preview(card);
	}

	public bool is_battle_over()
	{
		return _leaving || _result_panel.Visible || _game_over_dialog.Visible;
	}

	#endregion

	#region 流程事件用的宿主能力

	public BattleFlow get_battle_flow()
	{
		return _flow;
	}

	public bool is_flow_cancelled()
	{
		return _leaving;
	}

	/// <summary>
	/// 等「等玩家」的演出收场（选卡面板确认 / 戴夫讲完）。
	///
	/// 这几个宿主方法在 C# 契约里是 `void`（`BattleEvent*` 无法 await），
	/// 流程事件调完它们后接着 await 本方法，就能拿回源版 `await screen.xxx()` 的时序。
	/// </summary>
	public async Task wait_cinematic_idle()
	{
		while (_cinematic_busy > 0)
		{
			if (!IsInstanceValid(this) || _leaving)
			{
				return;
			}
			await _wait(CINEMATIC_POLL_STEP);
		}
		// 浓雾还在从右沿漫进来时也挡住（原版开战 / 出字卡都排在雾到位之后）
		if (_map != null && GodotObject.IsInstanceValid(_map) && _map.is_fog_rolling_in())
		{
			await _map.wait_fog_roll_in();
		}
	}

	/// <summary>
	/// 展示僵尸：把本关整关出怪表摆到街道上（原版 `CutScene::PlaceStreetZombies()`）
	///
	/// ★ **先等场景进缓存再摆**：预览要把出怪表里的每种僵尸都建一遍，每只都要读一份僵尸场景
	/// （首读 2~5 s）。以前这里是同步读 —— 过场第一帧硬卡几秒，正是「进关很卡」的主因。
	/// 现在只等后台线程（`AssetWarmup`，进关时已排队）把它们读进来，主线程照常出帧；
	/// 等不到（读失败 / 模组塞了没登记的 id）就照旧同步读，最多卡一下，行为不退化。
	/// </summary>
	public async Task show_zombie_preview(Godot.Collections.Array<StringName> zombie_ids)
	{
		_clear_zombie_preview();
		if (_manager == null || _manager.get_battlefield() == null)
		{
			return;
		}
		var ids = zombie_ids ?? new Godot.Collections.Array<StringName>();
		if (_spawner != null)
		{
			var plan_ids = _spawner.get_preview_zombie_ids();
			if (plan_ids.Count > 0)
			{
				ids = plan_ids;
			}
		}
		await _wait_zombie_scenes(ids);
		if (_leaving || !IsInsideTree() || _manager == null || _manager.get_battlefield() == null)
		{
			return;
		}
		var preview = new ZombiePreview
		{
			Name = "ZombiePreview",
		};
		if (!preview.setup(_manager, _camera, GetViewportRect().Size))
		{
			preview.Free();
			return;
		}
		_manager.get_battlefield().AddChild(preview);
		// 渐进摆放：每帧建一只（一只约 40 ms），不再一帧建九只硬卡
		var count = preview.build_progressive(ids);
		if (count <= 0)
		{
			preview.clear();
			preview.QueueFree();
			return;
		}
		_zombie_preview = preview;
		Log.Info($"战斗场景：展示僵尸预览（{count} 只 / 出怪表 {ids.Count} 只）");
	}

	/// <summary>
	/// 镜头右移看预览僵尸：等补间落地才返回（源版 `await _camera.move_look_zombie()`）
	///
	/// 补间被掐掉时不发 `finished`，所以按**时长**等，不去 await 补间；本来就停在预览位则立即返回。
	/// 少了这一段，流程会在右移只走了半路时就进「相机归位」，预览看着没播完就被拉回去了。
	/// </summary>
	public async Task move_camera_look_zombie()
	{
		if (_leaving || _camera == null)
		{
			return;
		}
		if (!_camera.move_look_zombie())
		{
			return;
		}
		await _wait(BattleCamera.MOVE_SECONDS);
	}

	private void _clear_zombie_preview()
	{
		if (_zombie_preview != null && IsInstanceValid(_zombie_preview))
		{
			_zombie_preview.clear();
			_zombie_preview.QueueFree();
		}
		_zombie_preview = null;
	}

	public void spawn_graves(Godot.Collections.Array<GodotDictionary> entries)
	{
		if (_leaving || _manager == null)
		{
			return;
		}
		// 原版 `CutScene` 在「统一升碑」那一拍对所有碑各撒一把土（同帧，`FOLEY_DIRT_RISE` 靠 100 ms
		// 去重只响一声）；`spawn_graves()` 就是这个开闸点，所以夜晚关也走 `dust_now`，
		// 不再让每座碑等到 counter 过 0 才各撒各的（那样会散成 0.5 秒、响好几声）
		_manager.spawn_graves(entries, false, false, true);
	}

	/// <summary>
	/// 场上现在有没有墓碑（2-5 的流程在戴夫最后一句立碑，跳过台词时要靠它兜底）
	/// </summary>
	public bool has_graves()
	{
		return _manager != null && _manager.get_graves().Count > 0;
	}

	/// <summary>
	/// 选卡：弹原版 `SeedChooserScreen`，等玩家填满卡槽后确认；
	/// 收尾照 `CutScene`：确认后停 0.24 秒，再面板滑出与镜头左移并行
	/// </summary>
	public async void begin_choose_card(Godot.Collections.Array<CardDef> preselect = null)
	{
		await _run_choose_card_flow(preselect);
	}

	/// <summary>
	/// 选卡整段（可 await 的 Task 版）：[see cref="begin_choose_card"] 与生存阶间过场共用；
	/// 确认 → 等 0.24 秒 → 面板滑出 + 镜头归位 1.5 秒并行 → 释放面板才返回
	/// </summary>
	private async Task _run_choose_card_flow(Godot.Collections.Array<CardDef> preselect = null)
	{
		if (_leaving)
		{
			return;
		}
		_reveal_seed_bank();
		var chosen = await _run_seed_chooser(preselect ?? new Godot.Collections.Array<CardDef>());
		if (_leaving)
		{
			return;
		}
		if (chosen.Count == 0)
		{
			Log.Warn("战斗场景：选卡没有结果，沿用按解锁进度自动填好的卡组");
		}
		else
		{
			_apply_chosen_cards(chosen);
			_remember_last_seed_cards(chosen);
		}
		var card_ids = new Godot.Collections.Array<StringName>();
		foreach (var item in chosen)
		{
			if (item.Obj is CardDef card)
			{
				card_ids.Add(card.id);
			}
		}
		CoreEvents.emit(CoreEvents.CARD_CHOOSE_CONFIRMED, new GodotDictionary
		{
			{ "count", card_ids.Count },
			{ "card_ids", card_ids },
		});
		if (_chooser != null)
		{
			await ToSignal(GetTree().CreateTimer(CHOOSER_CLOSE_DELAY, false), SceneTreeTimer.SignalName.Timeout);
			if (_leaving)
			{
				return;
			}
		}
		else
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			if (_leaving)
			{
				return;
			}
		}
		var closing = _close_seed_chooser();
		await play_camera_back();
		if (_leaving)
		{
			return;
		}
		await _await_tween(closing);
		_free_chooser();
	}

	private async Task<GodotArray> _run_seed_chooser(Godot.Collections.Array<CardDef> preselect)
	{
		if (_level_def == null)
		{
			return new GodotArray();
		}
		var pages = _level_def.get_chooser_pages(ModLoader.Instance.registries);
		var candidates = new Godot.Collections.Array<CardDef>();
		foreach (var entry in pages)
		{
			if (!entry.ContainsKey("cards"))
			{
				continue;
			}
			foreach (var card_variant in entry["cards"].AsGodotArray())
			{
				if (card_variant.Obj is CardDef card)
				{
					candidates.Add(card);
				}
			}
		}
		if (candidates.Count == 0)
		{
			Log.Warn("战斗场景：没有可选的卡，跳过选卡界面");
			return new GodotArray();
		}
		var instance = AssetRegistry.instantiate(CHOOSER_SCENE);
		_chooser = instance as SeedChooserScreen;
		if (_chooser == null)
		{
			Log.Error($"战斗场景：选卡界面实例化失败（{CHOOSER_SCENE}）");
			instance?.Free();
			return new GodotArray();
		}
		_overlay.AddChild(_chooser);
		// 排到 Overlay 最底层：暂停菜单 / 图鉴 / 结算是后加的兄弟节点，要盖在选卡界面之上
		_overlay.MoveChild(_chooser, 0);
		_position_chooser();
		var slots = Mathf.Min(Mathf.Max(_level_def.get_card_slot_count(), 1), candidates.Count);
		// 联机：卡槽按人数切块，本机只拿自己那一块（单机钩子为空）
		if (SeedChooserScreen.slot_limit != null)
		{
			slots = Mathf.Clamp(SeedChooserScreen.slot_limit(slots), 1, slots);
		}
		var locked_count = 0;
		var preselected = new Godot.Collections.Array<CardDef>();
		if (preselect.Count > 0)
		{
			preselected = preselect;
		}
		else
		{
			// 二周目：原版 `CrazyDavePickSeeds()` 先代挑 3 张锁进前 3 槽（至少给玩家留 1 槽）
			locked_count = _level_def.get_locked_card_count(slots, candidates.Count);
			preselected = _level_def.pick_locked_cards(ModLoader.Instance.registries, candidates, locked_count);
			foreach (var card in _level_def.get_preselected_cards(ModLoader.Instance.registries))
			{
				preselected.Add(card);
			}
		}
		if (!_chooser.setup_pages(BattleLevel.ToVariantArray(pages), slots, preselected, locked_count))
		{
			_chooser.QueueFree();
			_chooser = null;
			return new GodotArray();
		}
		// 「用上次的卡」按钮的数据源：本用户上一场开战的卡组（没有记录就是空表，按钮不画）
		var chooser_profile = UserManager.Instance?.get_current_profile();
		_chooser.set_last_cards(chooser_profile != null
			? chooser_profile.last_seed_cards.Duplicate()
			: new GodotArray());
		CoreEvents.emit(CoreEvents.BATTLE_CARD_CHOOSE_OPENED, new GodotDictionary
		{
			{ "level_id", _level_def.level_id },
			{ "slots", slots },
			{ "candidate_count", candidates.Count },
		});
		_chooser.menu_requested += _open_pause_menu;
		_chooser.almanac_requested += _open_chooser_almanac;
		if (_hud != null)
		{
			_hud.set_chooser_mode(true);
		}
		_set_modal(true);
		// 原版选卡时放 `MUSIC_TUNE_CHOOSE_YOUR_SEEDS`（`CutScene::Update()` 的选卡段）
		SoundManager.Instance.play_music(MusicTracks.MUSIC_TUNE_CHOOSE_YOUR_SEEDS);
		_chooser.play_open();
		// 选卡是**等玩家**的：流程事件靠 `wait_cinematic_idle()` 卡在这里，确认后才往下走
		_cinematic_busy += 1;
		var result = await ToSignal(_chooser, "confirmed");
		if (_leaving)
		{
			return new GodotArray();
		}
		return result.Length > 0 ? result[0].AsGodotArray() : new GodotArray();
	}

	private Tween _close_seed_chooser()
	{
		if (_chooser != null && IsInstanceValid(_chooser))
		{
			return _chooser.play_close();
		}
		return null;
	}

	/// <summary>
	/// 等一条「可能早就跑完」的补间：`Tween` 结束即被场景树回收，
	/// 所以先看 `IsValid() / IsRunning()`，跑完（或本来就没有）就只让一帧
	/// </summary>
	private async Task _await_tween(Tween tween)
	{
		if (tween != null && GodotObject.IsInstanceValid(tween) && tween.IsValid() && tween.IsRunning())
		{
			await ToSignal(tween, Tween.SignalName.Finished);
			return;
		}
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
	}

	private void _free_chooser()
	{
		_cinematic_busy = Mathf.Max(_cinematic_busy - 1, 0);
		if (_chooser != null && IsInstanceValid(_chooser))
		{
			_chooser.QueueFree();
		}
		_chooser = null;
		if (_hud != null)
		{
			_hud.set_chooser_mode(false);
		}
		_set_modal(false);
	}

	private void _apply_chosen_cards(GodotArray chosen)
	{
		if (_seed_bank == null)
		{
			Log.Warn("战斗场景：卡槽不可用，选卡结果没有写回");
			return;
		}
		var cards = new Godot.Collections.Array<CardDef>();
		foreach (var item in chosen)
		{
			if (item.Obj is CardDef card)
			{
				cards.Add(card);
			}
		}
		if (cards.Count == 0)
		{
			return;
		}
		var sun = _seed_bank.sun;
		if (!_seed_bank.setup(cards, sun))
		{
			Log.Error("战斗场景：选卡结果写回卡槽失败");
			return;
		}
		_hud?.setup(_seed_bank);
		var ids = new System.Collections.Generic.List<string>();
		foreach (var card in cards)
		{
			ids.Add(card.id.ToString());
		}
		Log.Info($"战斗场景：选卡完成（{cards.Count} 张：{string.Join(", ", ids)}）");
	}

	/// <summary>
	/// 记住这一场开战的卡组（选卡界面「用上次的卡」的数据源）：写进当前用户档并落盘
	///
	/// 每项 `{id, imitater_target}`：模仿者复制卡的 id 都是 `pvz:imitater`，
	/// 要靠后一个字段才知道它模仿的是哪一株（见 `SeedChooserScreen._resolve_last_card()`）。
	/// </summary>
	private void _remember_last_seed_cards(GodotArray chosen)
	{
		var profile = UserManager.Instance?.get_current_profile();
		if (profile == null)
		{
			return;
		}
		var entries = new GodotArray();
		foreach (var item in chosen)
		{
			if (item.Obj is not CardDef card || card == null)
			{
				continue;
			}
			entries.Add(new GodotDictionary
			{
				{ "id", card.id.ToString() },
				// 只有模仿者复制卡才有模仿对象；普通卡的 `imitater_target` 是空壳 StringName，不去碰它
				{ "imitater_target", card.is_imitater_copy ? card.imitater_target.ToString() : "" },
			});
		}
		if (entries.Count == 0)
		{
			return;
		}
		profile.last_seed_cards = entries;
		UserManager.Instance.save_users();
	}

	private void _position_chooser(Vector2 origin = default)
	{
		if (_chooser == null || !IsInstanceValid(_chooser))
		{
			return;
		}
		// 传 (0,0) 或没拿到棋盘原点时现取（4:3 的棋盘原点就是 0，不能靠 <0 判断）
		if (origin.X <= 0.0f)
		{
			if (_manager == null || _manager.get_map() == null)
			{
				return;
			}
			origin = _manager.get_map().get_battle_origin();
		}
		// 面板绑棋盘（与卡槽栏同一套 800x600 坐标），棋盘居中后它就在画面中间那块草坪上
		_chooser.place_at(origin);
	}

	public bool is_level_failed()
	{
		return _flow != null && (int)_flow.phase == (int)BattleFlow.Phase.LOSE;
	}

	#endregion
	#region 关卡战利品

	/// <summary>
	/// 胜利后的战利品：掉在草坪上，等玩家点开、棋盘淡出完才返回（`BattleEventGain` 调）。
	///
	/// 契约里它是 `void`（`BattleEventGain.run()` 不 await 它），紧跟其后的 `finish_level()`
	/// 又会立刻结算；所以这里把整段流程存成 `_loot_task`，由 `finish_level()` 先 await 它，
	/// 保证「点开战利品 → 淡出 → 结算」的先后顺序与原版一致。
	/// </summary>
	public async void gain_level_loot(string loot)
	{
		_loot_task = _gain_level_loot(loot);
		await _loot_task;
	}

	private async Task _gain_level_loot(string loot)
	{
		if (_leaving || _level_finished)
		{
			return;
		}
		// 生存 / 自制关卡没有掉在地上的战利品：锁定操作 + 播完白场就交给 `finish_level()`
		if (_is_survival_level() || _is_custom_level())
		{
			_lock_after_win();
			await _fade_out_level();
			return;
		}
		var loot_def = _pick_level_loot(loot);
		if (loot_def == null)
		{
			Log.Warn($"战斗场景：本关战利品「{loot}」取不到，跳过掉落直接结算");
			return;
		}
		_level_loot = loot_def;
		_lock_after_win();
		// 原版掉奖励那一拍播 `FOLEY_SPAWN_SUN`；胜利音乐要等玩家点开才响
		_play_sfx(SFX_LOOT_SPAWN);
		var drop = _spawn_loot_drop(loot_def);
		if (drop == null)
		{
			return;
		}
		// 点开那一拍的位置：纸条 0.15 秒就原地淡掉被释放，之后再读 `drop.Position` 会落到兜底点
		var picked_at = drop.Position;
		drop.picked += _ => picked_at = drop.Position;
		await _wait_loot_picked(drop);
		if (!IsInstanceValid(this) || _leaving)
		{
			return;
		}
		_spawn_loot_collect_fx(loot_def, picked_at, drop);
		Log.Info($"战斗场景：战利品已收（{loot_def.id} / {loot_def.display_name} / 面值 {loot_def.coins}）");
		await _fade_out_level();
	}

	/// <summary>
	/// 点开战利品那一拍的特效：星爆 + 飞散的币
	/// </summary>
	private void _spawn_loot_collect_fx(LootDef def, Vector2 at, Node2D drop = null)
	{
		if (def == null || _ui_layer == null)
		{
			return;
		}
		LootEffects.burst(_ui_layer, at, LootDrop.Z_INDEX + 1);
		if (def.award == LootDef.Award.NOTE || def.award == LootDef.Award.CREDITS_NOTE)
		{
			LootEffects.present_pickup(_ui_layer, at, LootDrop.Z_INDEX + 1);
		}
		else
		{
			LootEffects.seed_packet_pickup(_ui_layer, at, LootDrop.Z_INDEX - 1, _follow_anchor(at, drop));
		}
		var plan = LootAwards.fan_out(def.award);
		if (plan.Count == 0)
		{
			return;
		}
		var bank = _coin_bank_target();
		foreach (var entry in plan)
		{
			var kind = entry.ContainsKey("kind") ? entry["kind"].AsStringName() : new StringName("gold");
			var count = Mathf.Max(entry.ContainsKey("count") ? entry["count"].AsInt32() : 1, 1);
			for (var index = 0; index < count; index++)
			{
				var coin = _spawn_coin(kind, at, bank);
				if (coin == null)
				{
					return;
				}
				// 原版角度 = PI/2 + PI*(i+1)/(n+1)：从右上方扇到左上方
				var angle = Mathf.Pi * 0.5f + Mathf.Pi * (index + 1) / (count + 1);
				coin.launch(new Vector2(Mathf.Sin(angle), Mathf.Cos(angle)) * COIN_FAN_SPEED);
			}
		}
	}

	/// <summary>
	/// 光芒的跟随着：战利品还活着就每帧读它的中心与缩放，飞完被释放后就停在最后一组值
	///
	/// 返回 `Vector3`（x / y 位置 + z 等比缩放），对应原版 `AttachmentUpdateAndMove()` +
	/// `AttachmentOverrideScale(mScale)` —— 战利品放大到 2 倍时，光柱 / 光斑跟着一起长。
	/// </summary>
	private Callable _follow_anchor(Vector2 at, Node2D drop)
	{
		if (!IsInstanceValid(drop))
		{
			return default;
		}
		var last = at;
		var last_scale = 1.0f;
		var weak = GodotObject.WeakRef(drop);
		return Callable.From<Variant>(() =>
		{
			if (weak.GetRef().As<Node2D>() is Node2D node && !node.IsQueuedForDeletion())
			{
				last = node.Position;
				last_scale = node.Scale.X;
			}
			return new Vector3(last.X, last.Y, last_scale);
		});
	}

	/// <summary>
	/// 造一枚钱币 / 礼盒 / 钱袋（**全场景唯一的创建口**，还没挂进场景）
	///
	/// 这里统一做三件事：过 `coin_spawn_gate`（联机客户端恒拦 → 本端一颗钱都不落）、
	/// 按 `kind` 挑场景、按类型挂 `scored` / `expired`。落地或飞行的装配留给调用方
	/// （`setup_ground` / `setup` 都必须**在 `add_child()` 之前**调），最后由
	/// [`_finish_coin`] 挂进 UI 层。
	///
	/// [param kind] `COIN_SCENES` 里的名（`gold` / `silver` / `diamond`…），或 [`KIND_AWARD_BAG`]；
	/// [param present_content] 非空 = 造礼盒（`plant` / `chocolate`，此时不看 `kind`）；
	/// [param diamond_bag] 只在 `KIND_AWARD_BAG` 时有意义：钻石袋还是金币袋；
	/// [param from_host] 联机客户端补镜像时的后门（不过 `coin_spawn_gate`，与 `BulletRegistry` 的 `from_host` 同款）。
	/// </summary>
	private CoinBase _make_coin(StringName kind, string present_content = "", bool diamond_bag = false,
		bool from_host = false)
	{
		if (_ui_layer == null || _leaving)
		{
			return null;
		}
		if (!from_host && coin_spawn_gate != null && coin_spawn_gate())
		{
			return null;
		}
		CoinBase coin;
		if (present_content != "")
		{
			var present = new GardenPresent { content = present_content };
			// 礼盒点开是「塞一盆植物 / 一块巧克力」，入账不走钱袋
			present.scored += (int _) => _on_garden_present_scored(present);
			coin = present;
		}
		else if (kind == KIND_AWARD_BAG)
		{
			coin = new AwardBagCoin { diamond = diamond_bag };
			coin.scored += _on_coin_scored;
		}
		else
		{
			var scene = _coin_scene(kind);
			coin = AssetRegistry.instantiate(scene) as CoinBase;
			if (coin == null)
			{
				Log.Error($"战斗场景：金币场景实例化失败（{kind} / {scene}）");
				return null;
			}
			coin.scored += _on_coin_scored;
		}
		coin.expired += _on_coin_expired;
		return coin;
	}

	/// <summary>把造好的币挂进 UI 层并记一笔飞行数（`setup*` 之后再调）</summary>
	private void _finish_coin(CoinBase coin)
	{
		_ui_layer.AddChild(coin);
		_coins_in_flight += 1;
	}

	/// <summary>
	/// 落地高度（棋盘坐标 → 屏幕底部，宿主已钳在 80~521）
	///
	/// [param jitter] 要不要加 0~19 的随机左右落地差；**保龄球关不加**（原版那一支是定值）。
	/// </summary>
	private float _coin_ground_y(Vector2 board_at, bool jitter = true)
	{
		var ground = board_at.Y + COIN_GROUND_DROP;
		if (jitter)
		{
			ground += _battle_randi() % COIN_GROUND_JITTER;
		}
		return Mathf.Clamp(ground, COIN_GROUND_Y_MIN, COIN_GROUND_Y_MAX);
	}

	/// <summary>
	/// 在草坪上掉一枚钱（僵尸掉落 / 保龄球命中 / 金盏花产钱 / 雪人钻石 / 砸罐子奖励共用）
	///
	/// [param ground_y] 落地高度，调用方用 [`_coin_ground_y`] 算（砸罐子是定值 `+55`）；
	/// [param bounce] 原版「挂了拾取箭头」那枚会弹一下（只给 2-1 的第一枚僵尸掉币）；
	/// 返回 `null` = 被闸门拦下 / 场景实例化失败，调用方按「这枚没造出来」收尾。
	/// </summary>
	private CoinBase _drop_coin_at(StringName kind, Vector2 board_at, float ground_y,
		bool bounce = false, string present_content = "", bool diamond_bag = false)
	{
		var coin = _make_coin(kind, present_content, diamond_bag);
		if (coin == null)
		{
			return null;
		}
		var origin = _manager?.get_map()?.get_battle_origin() ?? Vector2.Zero;
		// 原版撞边是拿「60x60 的钱框」算的，所以中心留 30
		const float half = 30.0f;
		coin.setup_ground(origin.Y + ground_y,
			new Rect2(origin.X + half, 0.0f, BattleMap.BOARD_SIZE.X - half * 2.0f, 1.0f), bounce);
		coin.Position = origin + board_at;
		_finish_coin(coin);
		return coin;
	}

	/// <summary>
	/// 扇出来 / 收走时飞向钱袋的币（战利品扇币、推车折钱、钱袋点开扇币共用）
	///
	/// [param at] 出生点（屏幕坐标）；[param bank] 收走时飞向哪（屏幕坐标）。
	/// </summary>
	private CoinBase _spawn_coin(StringName kind, Vector2 at, Vector2 bank)
	{
		var coin = _make_coin(kind);
		if (coin == null)
		{
			return null;
		}
		coin.setup(bank);
		coin.Position = at;
		_finish_coin(coin);
		return coin;
	}

	#region 联机镜像（客户端）

	/// <summary>
	/// 场上所有钱（联机快照按它采样）。礼盒 / 钱袋也在里面，调用方自己按 `kind` 筛。
	/// </summary>
	public Godot.Collections.Array<CoinBase> get_coins()
	{
		var coins = new Godot.Collections.Array<CoinBase>();
		if (_ui_layer == null || !IsInstanceValid(_ui_layer))
		{
			return coins;
		}
		foreach (var child in _ui_layer.GetChildren())
		{
			if (child is CoinBase coin && IsInstanceValid(coin) && !coin.is_picked())
			{
				coins.Add(coin);
			}
		}
		return coins;
	}

	/// <summary>本关已经捡到的钱（联机时这份账只有房主说了算）</summary>
	public int get_level_coins()
	{
		return _level_coins;
	}

	/// <summary>
	/// 照房主的值覆盖「本关已捡的钱」（客户端 only：入账在房主那边，本端只把数字对上）
	/// </summary>
	public void set_level_coins(int value)
	{
		var clamped = Mathf.Max(value, 0);
		if (clamped == _level_coins)
		{
			return;
		}
		_level_coins = clamped;
		_refresh_coins_hud();
	}

	/// <summary>
	/// 联机客户端：按房主的编号补一枚**纯画面**钱币（`CoinBase.puppet`）
	///
	/// 不过 `coin_spawn_gate`（这是房主那一枚，不是本地生成），只当画面：位置每拍由快照给，
	/// 点它走 `DropItem.collect_gate` 上传坐标。也**不计入** `_coins_in_flight`。
	///
	/// 只认 `COIN_SCENES` 里那三种（金 / 银 / 钻）：礼盒 / 钱袋没有独立场景，客户端就先不画。
	/// </summary>
	public CoinBase spawn_coin_from_host(int drop_id, StringName kind, Vector2 at)
	{
		if (drop_id <= 0 || _ui_layer == null || !IsInstanceValid(_ui_layer) || !COIN_SCENES.ContainsKey(kind))
		{
			return null;
		}
		var coin = _make_coin(kind, "", false, true);
		if (coin == null)
		{
			return null;
		}
		coin.setup_puppet();
		coin.Position = at;
		coin.drop_id = drop_id;
		coin.Name = "CoinMirror";
		_ui_layer.AddChild(coin);
		return coin;
	}

	#endregion

	private Vector2 _coin_bank_target()
	{
		var origin = _manager?.get_map()?.get_battle_origin() ?? Vector2.Zero;
		// 钱库绑棋盘：落点就是棋盘坐标 (79, 580)，跟着棋盘一起居中
		return origin + COIN_BANK_BOARD_POS;
	}

	/// <summary>
	/// 砸罐子：棋盘抖一下（原版 `Board::ShakeBoard()`；小丑炸罐 4/-6）
	/// </summary>
	public void shake_board(Vector2 amount)
	{
		_camera?.shake(amount);
	}

	/// <summary>
	/// 全屏闪一下（原版 `PARTICLE_SCREEN_FLASH`：50 tick、alpha .5→0、偏黄）：
	/// 砸罐子换批 / 观星 / 水族馆共用这一支
	/// </summary>
	public void play_screen_flash()
	{
		if (_ui_layer == null || _leaving)
		{
			return;
		}
		var flash = new ColorRect
		{
			Name = "ScreenFlash",
			Color = new Color(1.0f, 1.0f, 0.8f, 0.5f),
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
		_ui_layer.AddChild(flash);
		flash.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		PvzViewportFit.attach(flash);
		flash.SetOffsetsPreset(Control.LayoutPreset.FullRect);
		var tween = CreateTween();
		tween.TweenProperty(flash, "modulate:a", 0.0f, 0.5f);
		tween.TweenCallback(Callable.From(() => flash.QueueFree()));
	}

	/// <summary>
	/// 在棋盘坐标掉一件战利品币（钱袋 / 盆栽 / 巧克力…），给模式节点用的通用口
	/// </summary>
	public CoinBase drop_coin_at(StringName kind, Vector2 board_at, float ground_y, bool bounce = true,
		string present_content = "", bool diamond_bag = false)
	{
		return _drop_coin_at(kind, board_at, ground_y, bounce, present_content, diamond_bag);
	}

	/// <summary>
	/// 扇出的一枚币：从屏幕坐标出生、收走时飞钱库（原版 `Coin::FanOutCoins()` 的单枚）
	/// </summary>
	public CoinBase spawn_fanout_coin(StringName kind, Vector2 at)
	{
		return _spawn_coin(kind, at, _coin_bank_target());
	}

	/// <summary>
	/// 本场战斗随机（掉币 / 抽卡同一条序列）
	/// </summary>
	public uint battle_random()
	{
		return _battle_randi();
	}

	/// <summary>
	/// 花园存档（砸罐子奖励判空位 / 巧克力上限）
	/// </summary>
	public GardenSave garden_save()
	{
		return _garden_save();
	}

	private void _add_coins(int value)
	{
		if (value <= 0)
		{
			return;
		}
		_level_coins += value;
		_refresh_coins_hud();
	}

	private void _on_coin_scored(int value)
	{
		_coins_in_flight = Mathf.Max(_coins_in_flight - 1, 0);
		_add_coins(value);
	}

	private void _on_coin_expired()
	{
		_coins_in_flight = Mathf.Max(_coins_in_flight - 1, 0);
	}

	/// <summary>
	/// 2-1 第一次捡到僵尸掉的金 / 银币：底部弹一次「存钱来买更酷的道具吧！」
	/// </summary>
	private void _on_coin_advice_check(int _value, CoinBase coin)
	{
		if (_coin_advice_shown || coin == null || !IsInstanceValid(coin))
		{
			return;
		}
		if (coin.get_kind() != "gold" && coin.get_kind() != "silver")
		{
			return;
		}
		if (!_can_show_coin_advice())
		{
			return;
		}
		_coin_advice_shown = true;
		show_tutorial_hint_fast(COIN_ADVICE_TEXT);
		Log.Info("战斗场景：2-1 第一次捡钱，弹教学提示");
	}

	private bool _can_show_coin_advice()
	{
		if (_is_challenge_entry())
		{
			return false;
		}
		if (_level_def == null || _level_def.first_coin_after_wave <= 0)
		{
			return false;
		}
		return _entry_int("round", 1) <= 1;
	}

	private async Task _wait_coins_settled()
	{
		if (_coins_in_flight <= 0)
		{
			return;
		}
		var waited = 0.0f;
		while (_coins_in_flight > 0 && waited < COIN_SETTLE_MAX_WAIT)
		{
			if (!IsInstanceValid(this) || _leaving)
			{
				return;
			}
			await _wait(LOOT_WAIT_STEP);
			waited += LOOT_WAIT_STEP;
		}
	}

	private int _wallet_coins()
	{
		var profile = UserManager.Instance?.get_current_profile();
		return profile?.coins ?? 0;
	}

	/// <summary>
	/// 钱库显示的唯一算法：**钱包余额 + 本关已捡**（原版 HUD 显示的就是这个数）
	///
	/// 开局 / 捡到钱 / 联机回执 / 买卡槽后都调它 —— 加一处新规则（双倍、本关钱不进钱包）只改这里。
	/// [param wallet] 传了就用它当钱包（刚花完钱那一拍，档案里已经是新值，省一次读）。
	/// </summary>
	private void _refresh_coins_hud(int? wallet = null)
	{
		_hud?.set_coins((wallet ?? _wallet_coins()) + _level_coins);
	}

	/// <summary>
	/// 本关该掉哪件战利品（原版 `Zombie::TrySpawnLevelAward()` 的三支）
	/// </summary>
	private LootDef _pick_level_loot(string loot)
	{
		if (_is_challenge_entry())
		{
			var index = _entry_int("challenge_index");
			if (ChallengeProgress.is_cleared(index))
			{
				return LootRegistry.find(ModLoader.Instance.registries, LootRegistry.MONEY_BAG);
			}
			if (ChallengeProgress.trophies_needed() == 1)
			{
				return LootRegistry.find(ModLoader.Instance.registries, LootRegistry.GOLD_SUNFLOWER);
			}
			return LootRegistry.find(ModLoader.Instance.registries, LootRegistry.TROPHY);
		}
		// 奖励是「掉的那一拍」定的，进度还没写：重打 / 周目在这里定格
		var level = _entry_int("level");
		_level_is_replay = AdventureProgress.is_replay(level);
		var profile = UserManager.Instance?.get_current_profile();
		var finished = profile != null && profile.finished_adventure > 0;
		if (_level_is_replay)
		{
			return LootRegistry.find(ModLoader.Instance.registries, LootRegistry.MONEY_BAG);
		}
		// 二周目：纸条关仍掉纸条，其余一律钱袋（必须排在 `complete_loot` 前面）
		if (finished && level > 0 && LootAwards.note_index(level) == 0)
		{
			return LootRegistry.find(ModLoader.Instance.registries, LootRegistry.MONEY_BAG);
		}
		var explicit_loot = loot?.Trim() ?? "";
		if (!string.IsNullOrEmpty(explicit_loot))
		{
			var loot_def = LootRegistry.find(ModLoader.Instance.registries, explicit_loot);
			if (loot_def != null)
			{
				return loot_def;
			}
			Log.Warn($"战斗场景：战利品「{explicit_loot}」没登记，改按关卡表算");
		}
		return LootRegistry.find(ModLoader.Instance.registries,
			LootAwards.adventure_reward(level, _level_is_replay, finished));
	}

	private void _lock_after_win()
	{
		set_operation_allowed(false);
		_whack?.stop();
		_beghouled?.stop();
		_hand?.clear();
		_clear_placement_preview();
		_hud?.clear_shovel();
	}

	private LootDrop _spawn_loot_drop(LootDef def)
	{
		var instance = AssetRegistry.instantiate(LOOT_SCENE);
		var drop = instance as LootDrop;
		if (drop == null)
		{
			Log.Error($"战斗场景：战利品场景实例化失败（{LOOT_SCENE}）");
			instance?.Free();
			return null;
		}
		var board_rect = new Rect2(Vector2.Zero, new Vector2(800.0f, 600.0f));
		if (_manager != null && _manager.get_map() != null)
		{
			board_rect.Position = _manager.get_map().get_battle_origin();
		}
		var icon = _make_loot_icon(def);
		if (!drop.setup(def, icon, board_rect))
		{
			if (icon != null && IsInstanceValid(icon))
			{
				icon.Free();
			}
			drop.Free();
			return null;
		}
		_ui_layer.AddChild(drop);
		// 入树之后才装配卡面 / 定格首帧
		_play_loot_icon_static(icon);
		_loot_drop = drop;
		drop.begin_drop(_loot_spawn_position());
		Log.Info($"战斗场景：掉落战利品 {def.id}（{def.display_name}）");
		return drop;
	}

	private CanvasItem _make_loot_icon(LootDef def)
	{
		if (def == null || def.kind != LootDef.Kind.SEED_PACKET)
		{
			return null;
		}
		var plant = PlantRegistry.find(ModLoader.Instance.registries, def.plant_id);
		if (plant == null)
		{
			return null;
		}
		var packet = AssetRegistry.instantiate(PACKET_SCENE) as SeedPacketWidget;
		if (packet == null)
		{
			Log.Error($"战斗场景：卡面场景实例化失败（{PACKET_SCENE}）");
			return null;
		}
		// 50x70 的卡按原点居中，缩放照 `LOOT_SEED_SCALE`
		packet.Position = new Vector2(-25.0f, -35.0f) * LOOT_SEED_SCALE;
		packet.Scale = Vector2.One * LOOT_SEED_SCALE;
		packet.SetMeta("loot_card", CardDef.from_plant_def(plant));
		return packet;
	}

	private void _play_loot_icon_static(CanvasItem icon)
	{
		if (icon is SeedPacketWidget packet)
		{
			if (packet.GetMeta("loot_card").Obj is CardDef card)
			{
				packet.setup(0, card);
				packet.set_chooser_mode();
			}
			return;
		}
		if (icon is PlantAnimator animator)
		{
			var anim_name = icon.HasMeta("loot_animation")
				? icon.GetMeta("loot_animation").AsStringName()
				: new StringName("");
			if (anim_name == "")
			{
				return;
			}
			animator.play_static(anim_name);
		}
	}

	private Vector2 _loot_spawn_position()
	{
		var board_pos = LOOT_FALLBACK_CELL;
		if (_last_zombie_death != Vector2.Zero)
		{
			board_pos = _last_zombie_death;
		}
		board_pos.X = Mathf.Clamp(board_pos.X, LOOT_BOARD_X_MIN, LOOT_BOARD_X_MAX);
		board_pos.Y = Mathf.Clamp(board_pos.Y, LOOT_BOARD_Y_MIN, LOOT_BOARD_Y_MAX);
		var origin = _manager?.get_map()?.get_battle_origin() ?? Vector2.Zero;
		return origin + board_pos;
	}

	/// <summary>
	/// 等玩家点开战利品：原版奖励**不会自己消失**，所以这里也不设超时
	/// </summary>
	private async Task _wait_loot_picked(LootDrop drop)
	{
		while (IsInstanceValid(drop) && !drop.is_clicked())
		{
			if (!IsInstanceValid(this) || _leaving)
			{
				return;
			}
			await _wait(LOOT_WAIT_STEP);
		}
		if (_loot_drop == drop)
		{
			_loot_drop = null;
		}
	}

	private void _on_zombie_died_for_loot(Zombie zombie)
	{
		if (zombie == null || !IsInstanceValid(zombie))
		{
			return;
		}
		// 原版 `Zombie::TrySpawnLevelAward()`：奖励掉在 `GetZombieRect()` 的**框中心**
		// （`aZombieRect.mX + w/2, mY + h/2`），不是僵尸原点（脚底那一点）；
		// 同一条路径上掉钱也是按框算的，这里对齐
		Rect2 zombie_rect = zombie.get_zombie_rect();
		_last_zombie_death = zombie.is_boss()
			? zombie.Position
			: zombie_rect.Position + zombie_rect.Size * 0.5f;
		_drop_zombie_coin(zombie, "death");
	}

	/// <summary>
	/// 魅惑掉最后一只敌方僵尸、当场判胜：奖励落点改成这只僵尸的框中心
	/// （原版 `TrySpawnLevelAward()` 的 `SpawnLevelAward()` 就是按它的 `GetZombieRect()` 算的）
	/// </summary>
	private void _on_level_award_source(Zombie zombie)
	{
		if (zombie == null || !IsInstanceValid(zombie))
		{
			return;
		}
		Rect2 zombie_rect = zombie.get_zombie_rect();
		_last_zombie_death = zombie.is_boss()
			? zombie.Position
			: zombie_rect.Position + zombie_rect.Size * 0.5f;
	}

	private void _on_zombie_loot_requested(Zombie zombie, StringName reason)
	{
		if (zombie == null || !IsInstanceValid(zombie))
		{
			return;
		}
		// 打僵尸：任何死亡路径（锤 / 樱桃 / 土豆雷）都先走原版 `DropLootPiece()` 的阳光支；
		// 掷不中再落到普通金币那一段（原版同一个 aDropHit 接着算，不是二选一）
		if (_whack != null)
		{
			if (_whack.handle_loot(zombie))
			{
				return;
			}
			_drop_zombie_coin(zombie, reason, true);
			return;
		}
		_drop_zombie_coin(zombie, reason);
	}

	/// <summary>
	/// 僵尸倒地掉钱（原版 `Zombie::DropLoot()` → `Board::DropLootPiece()`）
	///
	/// [param ignore_marker] 打僵尸关的阳光支已经先 `mark_loot_dropped()`（原版先置
	/// `mDroppedLoot` 再判阳光），阳光没掷中时还要接着走钱这一段，所以这里要放行。
	/// </summary>
	private void _drop_zombie_coin(Zombie zombie, StringName reason = default, bool ignore_marker = false)
	{
		if (_leaving || (coin_spawn_gate != null && coin_spawn_gate()))
		{
			return;
		}
		if (!ignore_marker && zombie.has_dropped_loot())
		{
			return;
		}
		// 雪人必掉 4 颗钻石；已被魅惑的雪人在魅惑那一刻就掉过
		if (zombie.definition != null && zombie.definition.is_yeti())
		{
			// 原版 `Zombie::DropLoot()` 只要雪人落了战利品就记 `mBoard->mKilledYeti = true`
			Adventure0410.mark_yeti_killed();
			if (reason == "mind_control" || !zombie.is_mind_controlled())
			{
				var dropped = YetiLoot.drop(this, zombie);
				if (dropped > 0)
				{
					Log.Info($"战斗场景：雪人掉钻石 ×{dropped}");
				}
				zombie.mark_loot_dropped();
			}
			return;
		}
		if (_level_loot != null || _level_finished)
		{
			return;
		}
		if (!_can_drop_loot())
		{
			return;
		}
		var divisor = _level_def != null ? _level_def.coin_drop_divisor() : 1;
		if (divisor > 1 && _battle_randi() % (uint)divisor != 0)
		{
			return;
		}
		if (_bowling != null)
		{
			return;
		}
		// 原版一进来就置 `mDroppedLoot`：这次没掷中也不会在倒地时再掷一次
		zombie.mark_loot_dropped();
		var value = Mathf.Max(zombie.get_value(), 1);
		var first = _is_first_zombie_coin();
		var hit = first ? ZOMBIE_COIN_FIRST_HIT : (int)(_battle_randi() % ZOMBIE_COIN_DROP_RANGE);
		var garden = _garden_save();
		var profile = UserManager.Instance?.get_current_profile();
		var second_loop = _entry_int("round", 1) > 1;
		var plant_chance = 0;
		if (garden != null && profile != null && profile.finished_adventure > 0 && garden.has_empty_greenhouse())
		{
			plant_chance = second_loop ? ZOMBIE_PRESENT_PLANT_CHANCE_SECOND : ZOMBIE_PRESENT_PLANT_CHANCE;
		}
		var chocolate_chance = plant_chance;
		if (garden != null && garden.is_tool_bought(GardenDefs.Tool.SNAIL)
			&& garden.get_tool_num(GardenDefs.Tool.CHOCOLATE) < GardenDefs.CHOCOLATE_MAX_OWN)
		{
			chocolate_chance += second_loop ? ZOMBIE_CHOCOLATE_CHANCE_SECOND : ZOMBIE_CHOCOLATE_CHANCE;
		}
		var diamond_chance = chocolate_chance + ZOMBIE_COIN_DIAMOND_CHANCE;
		var gold_chance = chocolate_chance + ZOMBIE_COIN_GOLD_CHANCE;
		var silver_chance = chocolate_chance + ZOMBIE_COIN_SILVER_CHANCE;
		StringName kind;
		var present_content = "";
		if (hit < plant_chance * value)
		{
			kind = "present_plant";
			present_content = "plant";
		}
		else if (hit < chocolate_chance * value)
		{
			kind = "present_chocolate";
			present_content = "chocolate";
		}
		else if (hit < diamond_chance * value)
		{
			kind = "diamond";
		}
		else if (hit < gold_chance * value)
		{
			kind = "gold";
		}
		else if (hit < silver_chance * value)
		{
			kind = "silver";
		}
		else
		{
			return;
		}
		var rect = zombie.get_zombie_rect();
		var center = rect.Position + new Vector2(rect.Size.X * 0.5f, rect.Size.Y * 0.25f);
		var board_at = center + ZOMBIE_COIN_OFFSET;
		var coin = _drop_coin_at(kind, board_at, _coin_ground_y(board_at), first, present_content);
		if (coin == null)
		{
			return;
		}
		if (coin is not GardenPresent)
		{
			coin.scored += (int scored) => _on_coin_advice_check(scored, coin);
		}
		_first_coin_dropped = true;
		Log.Info($"战斗场景：僵尸掉钱（{coin.get_label()} / 价值 {value} / 判定 {hit}）");
	}

	/// <summary>
	/// 花园存档（没有当前用户目录 / 没有档就返回 null，掉落分支按原版「不能掉」处理）
	/// </summary>
	private GardenSave _garden_save()
	{
		var dir = UserManager.Instance?.get_current_user_dir();
		if (string.IsNullOrEmpty(dir))
		{
			return null;
		}
		return GardenSave.load_from_dir(dir);
	}

	/// <summary>
	/// 礼盒点开（原版 `Coin::Collect()` 的 `COIN_PRESENT_PLANT` / `COIN_CHOCOLATE` 两支）：
	/// 盆栽随机一株塞进阳光房空位；巧克力进工具库存（上限 10）。
	/// </summary>
	private void _on_garden_present_scored(GardenPresent present)
	{
		_coins_in_flight = Mathf.Max(_coins_in_flight - 1, 0);
		if (present == null || !IsInstanceValid(present))
		{
			return;
		}
		var garden = _garden_save();
		if (garden == null)
		{
			return;
		}
		if (present.content == "chocolate")
		{
			if (garden.add_tool_num(GardenDefs.Tool.CHOCOLATE, 1))
			{
				garden.save();
				show_tutorial_hint_fast("捡到一块巧克力！已经放进禅境花园的工具箱。");
				return;
			}
			return;
		}
		var species = GardenDefs.random_species();
		if (garden.add_plant(GardenDefs.Area.GREENHOUSE, species) >= 0)
		{
			garden.save();
			show_tutorial_hint_fast("捡到一盆植物！已经种进禅境花园的阳光房。");
		}
	}

	public void drop_bowling_coin(StringName kind, Vector2 board_at)
	{
		// 保龄球关的掉落不走落地抖动（原版定值），其余与大路上掉钱完全同一条路
		_drop_coin_at(kind, board_at, _coin_ground_y(board_at, false));
	}

	/// <summary>
	/// 在棋盘坐标掉一枚币，地面高度按落点算：`YetiLoot` 这类「按僵尸位置掉」的走它
	/// </summary>
	public CoinBase drop_coin_here(StringName kind, Vector2 board_at)
	{
		return _drop_coin_at(kind, board_at, _coin_ground_y(board_at));
	}

	private bool _is_first_zombie_coin()
	{
		if (_first_coin_dropped || _is_challenge_entry() || _level_def == null)
		{
			return false;
		}
		if (_level_def.first_coin_after_wave <= 0 || _flow == null)
		{
			return false;
		}
		if (_flow.wave <= _level_def.first_coin_after_wave)
		{
			return false;
		}
		var profile = UserManager.Instance?.get_current_profile();
		if (profile != null && profile.finished_adventure > 0)
		{
			return false;
		}
		return !AdventureProgress.is_replay(_entry_int("level"));
	}

	#endregion

	#region 淡出与推车换钱

	/// <summary>
	/// 等一会儿（`process_always = false`：暂停菜单打开时这段流程跟着停）
	/// </summary>
	private async Task _wait(float seconds)
	{
		if (seconds <= 0.0f)
		{
			return;
		}
		await ToSignal(GetTree().CreateTimer(seconds, false), SceneTreeTimer.SignalName.Timeout);
	}

	/// <summary>
	/// 棋盘淡出（原版 `FadeOutLevel()` + `mBoardFadeOutCounter`）
	/// </summary>
	private async Task _fade_out_level()
	{
		var fade = _ensure_fade_rect();
		fade.Visible = true;
		fade.Color = new Color(1.0f, 1.0f, 1.0f, 0.0f);
		// 原版 `Board::FadeOutLevel()` 之前 `StopAllMusic()`，胜利曲走音效（`winmusic`）
		SoundManager.Instance.stop_music();
		_play_sfx(SFX_WIN_MUSIC);
		_convert_mowers_to_coins();
		await _wait(LOOT_LIGHTFILL_AT);
		if (!IsInstanceValid(this) || _leaving)
		{
			return;
		}
		if (_level_def == null || !_level_def.is_note_level())
		{
			_play_sfx(SFX_LIGHTFILL);
		}
		await _wait(LOOT_FADE_SECONDS - LOOT_FADE_WHITE_SECONDS - LOOT_LIGHTFILL_AT);
		if (!IsInstanceValid(this) || _leaving)
		{
			return;
		}
		var tween = CreateTween();
		tween.TweenProperty(fade, "color:a", 1.0f, LOOT_FADE_WHITE_SECONDS);
		await ToSignal(tween, Tween.SignalName.Finished);
	}

	/// <summary>
	/// 没用掉的小推车逐辆折金币：2 秒后开换、每 0.4 秒一辆；
	/// 首周目 1~10 关不换；重打给银币，首通给金币
	/// </summary>
	private async void _convert_mowers_to_coins()
	{
		if (_manager == null || !_can_drop_loot())
		{
			return;
		}
		var kind = _level_is_replay ? new StringName("silver") : new StringName("gold");
		var bank = _coin_bank_target();
		await _wait(MOWER_COIN_FIRST_DELAY);
		while (IsInstanceValid(this) && !_leaving)
		{
			var mower = _manager.get_bottom_mower();
			if (mower == null)
			{
				return;
			}
			var origin = _manager.get_map()?.get_battle_origin() ?? Vector2.Zero;
			var at = origin + mower.Position + MOWER_COIN_OFFSET;
			// 原版 `FadeOutLevel()`：`AdjustPitch(ClampFloat(6 - CountUntriggerLawnMowers(), 0, 6))`
			// —— 每折一辆音高升 1%，所以要在 `retire()` 之前数（这一辆还挂在场上）
			var pitch = Mathf.Clamp(6 - _manager.count_untriggered_mowers(), 0.0f, 6.0f);
			mower.retire();
			var coin = _spawn_coin(kind, at, bank);
			coin?.collect_now();
			_play_sfx(SFX_POINTS, pitch);
			await _wait(MOWER_COIN_INTERVAL);
		}
	}

	private bool _can_drop_loot()
	{
		if (_is_challenge_entry())
		{
			return true;
		}
		var profile = UserManager.Instance?.get_current_profile();
		if (profile != null && profile.finished_adventure > 0)
		{
			return true;
		}
		return _entry_int("level") >= MOWER_COIN_MIN_LEVEL;
	}

	private ColorRect _ensure_fade_rect()
	{
		if (_fade_rect != null && IsInstanceValid(_fade_rect))
		{
			return _fade_rect;
		}
		_fade_rect = new ColorRect
		{
			Name = "FadeOut",
			ZIndex = FADE_Z_INDEX,
			Color = new Color(1.0f, 1.0f, 1.0f, 0.0f),
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
		_fade_rect.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		_ui_layer.AddChild(_fade_rect);
		// 转场白幕：CanvasLayer 下可能停在 0 尺寸 → 只盖住一个点，自己钉住视口
		PvzViewportFit.attach(_fade_rect);
		return _fade_rect;
	}

	#endregion

	#region 颁奖屏

	/// <summary>
	/// 这一关要不要进颁奖屏（原版 `CheckForGameEnd()` 冒险那一段，顺序照抄）
	/// </summary>
	private bool _should_show_award(GodotDictionary result)
	{
		if (_is_survival_level())
		{
			return false;
		}
		if (_level_loot == null)
		{
			return false;
		}
		if (_is_challenge_entry())
		{
			return result.ContainsKey("first_clear") && result["first_clear"].AsBool();
		}
		if (_level_is_replay)
		{
			return false;
		}
		var profile = UserManager.Instance?.get_current_profile();
		var finished = profile?.finished_adventure ?? 0;
		var level = _entry_int("level");
		// 判定表在 `LootAwards`，和「第 50 关 / 纸条关」那一套同一处
		return LootAwards.adventure_award_visible(level, finished);
	}

	private void _enter_award_scene(GodotDictionary result)
	{
		var payload = new GodotDictionary
		{
			{ "loot_id", _level_loot.id.ToString() },
			{ "level", _entry_int("level") },
			{ "adventure", !_is_challenge_entry() },
			{ "award_override", -1 },
			{ "next_level", result.ContainsKey("next_level") ? result["next_level"].AsInt32() : 0 },
		};
		if (!AwardLauncher.prepare(payload))
		{
			Log.Error("战斗场景：颁奖屏参数不可用，直接回主菜单");
			_return_to_menu();
			return;
		}
		_stop_battle();
		Log.Info($"战斗场景：进入颁奖屏（{_level_loot.display_name}）");
		AwardLauncher.launch();
	}

	private void _enter_next_level(int next_level)
	{
		var entry = AdventureProgress.build_entry(next_level);
		if (entry.Count == 0 || !BattleLauncher.enter(entry))
		{
			Log.Error($"战斗场景：下一关（第 {next_level} 关）进不去，回主菜单");
			_return_to_menu();
		}
	}

	#endregion

	/// <summary>
	/// 收尾：通关推进，然后把「战斗结束」交给管理器（流程的 `gain` 与驱动器都会调，幂等）
	/// </summary>
	public async void finish_level()
	{
		if (_level_finished || _flow == null)
		{
			return;
		}
		_level_finished = true;
		// `BattleEventGain` 不 await 战利品那段（它签名是 void）：这里先把「掉落 → 点开 → 淡出」等完
		if (_loot_task != null && !_loot_task.IsCompleted)
		{
			await _loot_task;
		}
		if (!IsInstanceValid(this))
		{
			return;
		}
		// 先等还在飞的币落袋，否则推车那几枚会落在本关合计之外
		await _wait_coins_settled();
		if (!IsInstanceValid(this))
		{
			return;
		}
		var won = (int)_flow.phase == (int)BattleFlow.Phase.WIN;
		GodotDictionary result;
		if (won)
		{
			_level_def.on_level_won(_flow);
			if (_is_custom_level())
			{
				result = new GodotDictionary
				{
					{ "ok", true }, { "next_level", 0 }, { "round", 0 }, { "coins", _level_coins },
				};
			}
			else if (_is_challenge_entry())
			{
				var challenge_index = _entry_int("challenge_index");
				if (_is_survival_level())
				{
					var survival = _flow as BattleFlowSurvival;
					result = ChallengeProgress.complete_survival(challenge_index,
						survival?.get_flags_completed() ?? 0, _level_coins, _level_def.display_name);
				}
				else
				{
					result = ChallengeProgress.complete(challenge_index, _level_coins, _level_def.display_name);
				}
			}
			else
			{
				result = AdventureProgress.complete_level(_entry_int("level"), _level_coins);
			}
		}
		else
		{
			_level_def.on_level_lost(_flow);
			// 生存打到一半输了也要落盘（原版 `SurvivalSaveScore()`：记到第几面旗）
			if (_is_survival_level() && _is_challenge_entry())
			{
				var survival = _flow as BattleFlowSurvival;
				SurvivalProgress.save_score(_entry_int("challenge_index"), survival?.get_flags_completed() ?? 0);
			}
			result = new GodotDictionary();
		}
		var payload = new GodotDictionary
		{
			{ "won", won },
			{ "level", _entry_int("level") },
			{ "next_level", result.ContainsKey("next_level") ? result["next_level"].AsInt32() : 0 },
			{ "round", result.ContainsKey("round") ? result["round"].AsInt32() : 0 },
			{ "unlocked", result.ContainsKey("unlocked") ? result["unlocked"] : new GodotArray() },
			{ "coins", result.ContainsKey("coins") ? result["coins"].AsInt32() : 0 },
			{ "result", result },
		};
		if (_manager != null)
		{
			_manager.end_battle(payload);
		}
		else
		{
			// 管理器没建起来（异常路径）：至少把事件与路由补上，别把玩家卡在战斗场景里
			CoreEvents.emit(CoreEvents.BATTLE_LEVEL_FINISHED, payload);
			_on_battle_ended(payload);
		}
	}

	/// <summary>
	/// 战斗结束回调：这里只回答「进哪个新场景」。输的那一路先播失败过场再弹石板结算框
	/// </summary>
	private void _on_battle_ended(GodotDictionary payload)
	{
		// 倍速关打完先把全局时间还原：后面接的是失败过场 / 颁奖屏 / 下一关
		_restore_game_speed();
		if (_leaving)
		{
			return;
		}
		if (!payload.ContainsKey("won") || !payload["won"].AsBool())
		{
			if (_level_def != null && !_level_def.uses_zombies_won_cutscene())
			{
				_play_simple_lose();
				return;
			}
			_play_zombies_won_cutscene();
			return;
		}
		var result = payload.ContainsKey("result") ? payload["result"].AsGodotDictionary() : new GodotDictionary();
		if (!result.ContainsKey("ok") || !result["ok"].AsBool())
		{
			_show_result("通关结算失败\n详见日志");
			return;
		}
		if (_should_show_award(result))
		{
			_enter_award_scene(result);
			return;
		}
		var next_level = result.ContainsKey("next_level") ? result["next_level"].AsInt32() : 0;
		if (_level_is_replay || next_level <= 0)
		{
			_return_to_menu();
			return;
		}
		_enter_next_level(next_level);
	}

	#region 流程回调

	private void _on_battle_started()
	{
		_operation_allowed = true;
		Log.Info("战斗场景：玩家操作已放开（开战）");
		// 原版 `CutScene` 走到开战那一拍才 `Music::StartGameMusic()`
		_start_battle_music();
		_apply_game_speed();
	}

	/// <summary>
	/// 整关倍速（原版僵尸快跑：`Challenge::Update()` 每帧多跑一遍 `Board::UpdateGame()`）
	///
	/// 本作的僵尸 / 植物 / 阳光 / 波次倒计时各自在自己的 `_Process` 里按 delta 走，
	/// 所以按同一口径把整棵树的 delta 乘上去（`Engine.TimeScale`）：一帧推进两倍时间。
	/// 只在开战那一刻生效 —— 预览 / 选卡 / 结算仍是正常速度（原版 `Challenge::Update()`
	/// 判 `SCENE_PLAYING` 才多跑那一遍）。
	/// </summary>
	private void _apply_game_speed()
	{
		if (_level_def == null || _level_def.game_speed_scale <= 1.0f)
		{
			return;
		}
		Engine.TimeScale = _level_def.game_speed_scale;
		Log.Info(string.Format("战斗场景：本关按 {0:0.##} 倍速跑（原版同模式的额外 UpdateGame）",
			_level_def.game_speed_scale));
	}

	/// <summary>
	/// 倍速还原成 1（打完 / 离场都要调）：`Engine.TimeScale` 是全局的，留着会把下一关也带快
	/// </summary>
	private void _restore_game_speed()
	{
		if (Mathf.IsEqualApprox((float)Engine.TimeScale, 1.0f))
		{
			return;
		}
		Engine.TimeScale = 1.0;
	}

	/// <summary>
	/// 本关该放哪首 BGM —— 照原版 `Music::StartGameMusic()` 的判定顺序：
	/// 先看游戏模式（僵王 / 迷你游戏 / 传送带关 / 暴雨夜 / 砸罐子·我是僵尸），
	/// 都不是再按场地（迷雾 → 夜晚 → 六行泳池 → 屋顶 → 白天）。
	/// 返回 `MusicTracks` 的键；空串 = 这关不放音乐。
	/// </summary>
	private string _battle_music_tune()
	{
		var level = _level_def;
		var scene = _scene_setting;
		if (level != null)
		{
			if (level.is_final_boss)
			{
				return MusicTracks.MUSIC_TUNE_FINAL_BOSS_BRAINIAC_MANIAC;
			}
			// 原版 `Music::StartGameMusic()` 把「僵尸快跑」和保龄球 / 打僵尸 / 小小大僵尸 / 蹦极
			// 归到同一支 `MUSIC_TUNE_MINIGAME_LOONBOON`
			if (level.is_bowling || level.is_whack_a_zombie || level.is_little_trouble || level.is_bungee_blitz
				|| level.game_speed_scale > 1.0f)
			{
				return MusicTracks.MUSIC_TUNE_MINIGAME_LOONBOON;
			}
			// 冒险 1-10 / 2-10 / 3-10 与排山倒海（整列种植）共用传送带曲；哪几关用写在关卡数据里
			if (level.plays_conveyor_music)
			{
				return MusicTracks.MUSIC_TUNE_CONVEYER;
			}
			if (level.has_storm)
			{
				// 4-10 暴雨夜：原版 `StopAllMusic()` 后整关静音
				return "";
			}
			if (level.is_pot_mode || level.is_izombie)
			{
				return MusicTracks.MUSIC_TUNE_PUZZLE_CEREBRAWL;
			}
		}
		if (scene == null)
		{
			return MusicTracks.MUSIC_TUNE_DAY_GRASSWALK;
		}
		// 原版判的是 `StageHasFog()`：隐形战争用浓雾底图但 `StageHasFog()` 为假，
		// 整片雾不画、曲子按夜晚走（`StageIsNight()` 仍为真）
		if (scene.is_fog && !(level != null && level.suppress_fog))
		{
			return MusicTracks.MUSIC_TUNE_FOG_RIGORMORMIST;
		}
		if (scene.is_night())
		{
			return MusicTracks.MUSIC_TUNE_NIGHT_MOONGRAINS;
		}
		if (scene.is_pool_stage())
		{
			return MusicTracks.MUSIC_TUNE_POOL_WATERYGRAVES;
		}
		if (scene.is_roof_stage())
		{
			return MusicTracks.MUSIC_TUNE_ROOF_GRAZETHEROOF;
		}
		return MusicTracks.MUSIC_TUNE_DAY_GRASSWALK;
	}

	/// <summary>开战音乐：同曲不打断（原版 `MakeSureMusicIsPlaying()`）</summary>
	private void _start_battle_music()
	{
		var tune = _battle_music_tune();
		if (string.IsNullOrEmpty(tune))
		{
			SoundManager.Instance.stop_music();
			return;
		}
		SoundManager.Instance.make_sure_music(tune);
	}

	/// <summary>
	/// 原版 `Board::CountZombiesOnScreen()`：有头、没死 / 没在倒地、没被魅惑的场上僵尸。
	/// 鼓点分层（`Music::UpdateMusicBurst()` 的 ≥10 起 / &lt;4 收）按这个口径数。
	/// </summary>
	private int _count_zombies_on_screen()
	{
		// 每帧都被 `_Process` 读（鼓点分层）；走计数入口，别复制一份僵尸表
		return _manager != null ? _manager.count_enemy_zombies() : 0;
	}

	/// <summary>
	/// 阶段变了：胜利那一拍把场上剩下的阳光自动收走（原版 `TryAutoCollectAfterLevelAward()`）
	/// </summary>
	private void _on_flow_phase_changed(int phase, int previous)
	{
		if (phase == (int)BattleFlow.Phase.WIN && _sun_spawner != null)
		{
			_sun_spawner.auto_collect_all();
		}
	}

	private void _on_wave_started(int wave, int total, bool is_flag)
	{
		if (_hud != null)
		{
			_hud.set_wave(wave, total);
		}
		if (_level_def != null && _flow != null)
		{
			_level_def.on_wave_started(_flow, wave, is_flag);
		}
	}

	private void _on_huge_wave_incoming(int wave)
	{
		_hud?.show_huge_wave_warning();
	}

	private void _on_huge_wave_sound()
	{
		_play_sfx(SFX_HUGE_WAVE);
	}

	private void _on_next_wave_coming(int wave, bool is_flag)
	{
		if (wave <= 1)
		{
			_play_sfx(SFX_AWOOGA);
		}
		// 打僵尸没有旗帜波，原版靠 `mCurrentWave == mNumWaves - 1` 单独放这一声警报
		else if (is_flag || _whack?.is_final_wave(wave) == true)
		{
			_play_sfx(SFX_SIREN);
		}
	}

	private void _on_final_wave_incoming()
	{
		_hud?.show_final_wave();
	}

	private void _on_final_wave_sound()
	{
		_play_sfx(SFX_FINAL_WAVE);
	}

	private void _on_all_waves_spawned()
	{
		// 清场判定归管理器（场上僵尸清光后判胜）
	}

	#region 生存模式

	/// <summary>
	/// 阶间过场在「展示新一阶僵尸」前已经建好出怪计划的阶号（-1 = 没预建）：
	/// 换阶信号 `next_stage_started` 随后到同一阶时不再 `rebuild_survival_stage()` 重掷一次骰，
	/// 保证预览摆的僵尸 = 下一阶真正要出的僵尸（原版 `InitZombieWaves()` 每阶只跑一次）
	/// </summary>
	private int _survival_stage_prebuilt = -1;

	private bool _is_survival_level()
	{
		return _level_def != null && _level_def.is_survival;
	}

	/// <summary>
	/// 自制关卡（模组）：不占冒险序号、不写任何进度、不掉战利品
	/// </summary>
	private bool _is_custom_level()
	{
		return _entry_bool("custom_level");
	}

	/// <summary>
	/// 守住一面旗后的过场（`BattleEventStartBattle` 在 `flow.is_waiting_next_stage()` 时 await）
	/// </summary>
	public async void run_survival_stage_interlude(BattleFlow flow)
	{
		if (_leaving || flow == null)
		{
			return;
		}
		// 整段过场（5 秒 + 展示新一阶僵尸 + 重选卡 + 准备安放）记进「演出中」：
		// 开战事件会先 `wait_cinematic_idle()` 再 `start_next_stage()`
		_cinematic_busy += 1;
		try
		{
			await _run_survival_interlude_flow();
		}
		finally
		{
			_cinematic_busy = Mathf.Max(_cinematic_busy - 1, 0);
		}
		// 重选卡那一段放的是选卡曲，过场结束把本关的曲子接回来（原版 `StartGameMusic()`）
		_start_battle_music();
	}

	private async Task _run_survival_interlude_flow()
	{
		// 坚不可摧的阶间过场整个交给模式节点（原版 `Challenge::LastStandCompletedStage()`）：
		// 不重选卡、不锁操作、不停音乐，只播「成功防守 N 面旗帜」+ 大波音
		if (_last_stand_mode != null)
		{
			await _last_stand_mode.run_stage_interlude();
			return;
		}
		_hand?.clear();
		_hud?.clear_shovel();
		_operation_allowed = false;
		// 生存的阶间断句是「更多僵尸即将到来」
		show_tutorial_hint("更多僵尸即将到来！");
		_play_sfx(SFX_HUGE_WAVE);
		Log.Info($"战斗场景：生存守住一面旗，{SURVIVAL_INTERLUDE_SECONDS} 秒后换下一阶");
		await _wait(SURVIVAL_INTERLUDE_SECONDS);
		if (!IsInstanceValid(this) || _leaving)
		{
			return;
		}
		show_tutorial_hint("");
		// 原版 `Board::InitSurvivalStage()`：先 `InitZombieWaves()` 按下一阶允许表重算整阶出怪表，
		// 再 `StartLevelIntro()` **重播整段开场** ——
		//   收卡槽 → 展示新一阶僵尸（停 1.5 秒 → 镜头右移 2 秒看街道 → 停 0.5 秒）
		//   → 重选卡（面板滑出 + 镜头归位 1.5 秒并行）→ 重播「准备安放」→ 放开操作。
		if (_spawner != null && _flow is BattleFlowSurvival survival_flow)
		{
			// 下一阶的出怪表先建好：预览摆的就是下一阶真正要出的僵尸
			// （`next_stage_started` 到的同一阶不再重建，见 `_survival_stage_prebuilt`）
			var next_stage = survival_flow.survival_stage + 1;
			_spawner.rebuild_survival_stage(next_stage);
			_survival_stage_prebuilt = next_stage;
			_hud?.hide_seed_bank();
			if (_level_def != null)
			{
				await _level_def.preview_zombie();
			}
			if (!IsInstanceValid(this) || _leaving)
			{
				return;
			}
		}
		// 重选卡：原版 `ShowSeedChooserScreen()` 会把上一阶选的卡留在界面上
		await _run_choose_card_flow(_current_bank_cards());
		if (!IsInstanceValid(this) || _leaving)
		{
			return;
		}
		if (_level_def != null && _level_def.can_play_ready_set_plant())
		{
			await _play_ready_set_plant_task();
			if (!IsInstanceValid(this) || _leaving)
			{
				return;
			}
		}
		// 原版 `mApp->StartPlaying()`：整段开场（含「准备安放」）播完才放开操作
		_operation_allowed = true;
	}

	private void _on_survival_next_stage(int stage, int flags_completed)
	{
		if (stage == _survival_stage_prebuilt)
		{
			// 这一阶的整阶计划在阶间过场「展示新一阶僵尸」前已经建好，别再建一次把允许表 / 出怪重掷掉
			Log.Info($"战斗场景：生存第 {stage + 1} 阶出怪计划沿用阶间预览前的那份");
		}
		else
		{
			_spawner?.rebuild_survival_stage(stage);
		}
		_survival_stage_prebuilt = -1;
		_manager?.reset_mower_wave_history();
		if (_hud != null && _flow != null)
		{
			_hud.set_wave(0, _flow.wave_count);
		}
		Log.Info($"战斗场景：生存进入第 {stage + 1} 阶");
	}

	private Godot.Collections.Array<CardDef> _current_bank_cards()
	{
		var cards = new Godot.Collections.Array<CardDef>();
		if (_seed_bank == null)
		{
			return cards;
		}
		for (var index = 0; index < _seed_bank.get_count(); index++)
		{
			var card = _seed_bank.get_card(index);
			if (card != null)
			{
				cards.Add(card);
			}
		}
		return cards;
	}

	#endregion

	/// <summary>
	/// 拿起一张卡：做成手持物拿在鼠标上，点草坪种下
	/// </summary>
	private void _on_packet_selected(int index, CardDef card)
	{
		if (card == null || !_operation_allowed)
		{
			return;
		}
		// 僵尸迷阵：五张卡都不是「拿着去种」的，点一下就是买东西
		if (_beghouled != null && _beghouled.try_buy_packet(index))
		{
			_seed_bank?.clear_selection();
			_clear_placement_preview();
			return;
		}
		// 僵尸水族馆：两张卡是「买潜水僵尸 / 买奖杯」，同样点一下即结算
		if (_zombiquarium != null)
		{
			_zombiquarium.try_buy_packet(index);
			_seed_bank?.clear_selection();
			_clear_placement_preview();
			return;
		}
		_hud?.clear_shovel();
		var item = new HeldItem();
		item.setup(card.id, card.display_name,
			Callable.From((HeldItem held, Vector2 at) => _on_hand_place_plant(held, at)));
		item.payload = index;
		item.preview_node = _make_plant_preview(card);
		item.cursor_offset = HAND_PREVIEW_OFFSET;
		item.hint_filter = Callable.From((Vector2I cell) => _can_plant_hint(cell, index));
		if (_hand == null || !_hand.take(item))
		{
			if (item.preview_node != null && IsInstanceValid(item.preview_node))
			{
				item.preview_node.Free();
			}
			return;
		}
		// 入树后把跟手那株定格在 idle 首帧（原版画的是静态缓存图）
		if (item.preview_node is PlantAnimator animator)
		{
			animator.play_static(card.thumbnail_animation);
		}
		_placement_preview?.show_card(index, card);
	}

	private void _on_packet_deselected()
	{
		_hand?.clear();
	}

	private void _on_packet_rejected(int index, string reason)
	{
		CoreEvents.emit(CoreEvents.CARD_REJECTED, new GodotDictionary
		{
			{ "index", index },
			{ "reason", reason },
		});
	}

	/// <summary>
	/// 铲子拿起 / 放下：拿起时把手持物换成铲子（光标由 HUD 画），放下时清掉
	/// </summary>
	private void _on_shovel_toggled(bool held)
	{
		if (held && !_operation_allowed)
		{
			// 过场里铲子已经画出来、但操作还锁着：HUD 先把「拿在手上」切了，这里回滚
			_hud?.clear_shovel();
			return;
		}
		if (held && _tutorial != null)
		{
			_tutorial.note_shovel_taken();
		}
		CoreEvents.emit(CoreEvents.HAND_SHOVEL_TOGGLED, new GodotDictionary { { "held", held } });
		if (held)
		{
			_seed_bank?.clear_selection();
			// 手上要是还拿着植物卡，换手不经过 `item_cleared`，幽灵得自己收
			_clear_placement_preview();
			if (_hand != null)
			{
				var item = new HeldItem();
				item.setup("shovel", "铲子",
					Callable.From((HeldItem held_item, Vector2 at) => _on_hand_dig(held_item, at)));
				item.hint_filter = Callable.From((Vector2I cell) => _can_dig_hint(cell));
				_hand.take(item);
			}
		}
		else
		{
			if (_hand != null && _hand.get_item() != null && _hand.get_item().id == "shovel")
			{
				_hand.clear();
			}
		}
	}

	#endregion

	#region 手持物

	/// <summary>
	/// 植物卡的跟手预览：建一个只定格待机的动画实例
	/// </summary>
	private CanvasItem _make_plant_preview(CardDef card)
	{
		if (card.is_zombie())
		{
			var zombie_animator = ZombieRegistry.create_animator(ModLoader.Instance.registries, card.zombie_id);
			if (zombie_animator == null)
			{
				return null;
			}
			// 跟手画整只僵尸（原版 `CursorObject` 直接画僵尸本体，不缩成卡面大小）
			zombie_animator.play_static(card.thumbnail_animation);
			return zombie_animator;
		}
		if (card.plant_id == "")
		{
			return null;
		}
		var animator = PlantRegistry.create_animator(ModLoader.Instance.registries, card.plant_id);
		if (animator == null)
		{
			return null;
		}
		// 模仿者的复制卡：跟手预览也照原版洗淡
		if (card.is_imitater_copy)
		{
			animator.Modulate = Plant.IMITATER_WASHED_TINT;
			if (Plant.IMITATER_LESS_WASHED_IDS.Contains(card.plant_id))
			{
				animator.Modulate = Plant.IMITATER_LESS_WASHED_TINT;
			}
		}
		else if (card.plant_id == Plant.EXPLODE_O_NUT_ID)
		{
			// 原版跟手画的是 `ReanimatorCache` 里烘好的卡面（爆炸坚果那张已乘过 `Color(255, 64, 64)`），
			// 这里用活 reanim，得自己补这层红，否则跟手那株是白的
			animator.Modulate = Plant.EXPLODE_O_NUT_TINT;
		}
		return animator;
	}

	//region 指令入口（本地点击与联机指令共用；校验全在这里重做）

	/// <summary>
	/// 权威种植：把一张卡种到 (lane, col)，**所有校验在本端重做一遍**
	///
	/// 本地点击走 `_on_hand_place_plant`（多了光标提示 / 落音），远程指令走这里；两条路
	/// 最后都落到同一段判定，所以「客户端传一条种植物指令」不可能绕开校验。
	///
	/// 特别重验的一条：**拿卡时的阳光检查不算数** —— 拿卡之后阳光可能已经被花掉，
	/// 这里按本端现状再验一次（`SeedBank.try_use()` 落地时还会再扣一次，双保险）。
	/// </summary>
	/// <param name="card_index">卡槽下标（调用方口径）</param>
	/// <param name="card_id">卡 id（可选；对不上就按 id 在本端卡槽里重新定位，容忍两端顺序不同）</param>
	/// <param name="reject">被拒原因（成功时为空）</param>
	public bool command_place_plant(int card_index, StringName card_id, int lane, int col, out string reject)
	{
		reject = "";
		if (_manager == null || _seed_bank == null)
		{
			reject = "战斗还没开始或已经结束";
			return false;
		}
		if (!_operation_allowed || _leaving || _level_finished)
		{
			reject = "现在不能操作（战斗未开始 / 已结束）";
			return false;
		}
		var map = _manager.get_map();
		if (map == null)
		{
			reject = "战斗已经结束";
			return false;
		}
		int count = _seed_bank.get_count();
		if (card_index < 0 || card_index >= count)
		{
			reject = $"卡槽里没有第 {card_index} 张卡";
			return false;
		}
		var card = _seed_bank.get_card(card_index);
		if (card == null)
		{
			reject = "这张卡不存在";
			return false;
		}
		// 两端卡槽顺序可能不一致（各自的选卡 / 传送带状态不同）：按 id 重新定位
		if (!GlobalUtils.is_empty_name(card_id) && card.id != card_id)
		{
			int found = -1;
			for (int i = 0; i < count; i++)
			{
				var candidate = _seed_bank.get_card(i);
				if (candidate != null && candidate.id == card_id)
				{
					found = i;
					break;
				}
			}
			if (found < 0)
			{
				reject = $"卡槽里没有 {card_id} 这张卡";
				return false;
			}
			card_index = found;
			card = _seed_bank.get_card(found);
		}
		if (lane < 0 || lane >= _manager.get_row_count() || col < 0 || col >= BattleManager.PLANT_COLUMNS)
		{
			reject = "格子越界";
			return false;
		}
		bool ignored = _seed_bank.is_use_ignored(card_index);
		// 冷却 / 供给（`get_reject_reason` 内含 packet.is_ready() 与 get_available_sun()）
		if (!ignored)
		{
			var limit = _seed_bank.get_reject_reason(card_index);
			if (!string.IsNullOrEmpty(limit))
			{
				reject = limit;
				return false;
			}
			int cost = card.sun_cost;
			if (cost > 0 && _seed_bank.get_available_sun() < cost)
			{
				reject = $"阳光不够（要 {cost}，现在 {_seed_bank.get_available_sun()}）";
				return false;
			}
		}
		var reason = _placement_reject_reason(card_index, lane, col);
		if (!string.IsNullOrEmpty(reason))
		{
			reject = reason;
			return false;
		}
		bool ok;
		if (_bowling != null)
		{
			ok = _bowling.launch(card_index, lane, col) != null;
		}
		else if (_izombie != null)
		{
			ok = _izombie.place_card(card_index, lane, col) != null;
		}
		else if (_allows_zombie_card_placement() && card.is_zombie())
		{
			ok = _place_zombie_card(card_index, lane, col);
		}
		else
		{
			// 内部会再验一遍（含 BATTLE_PLANT_PLACING 可取消），并通过 try_use 扣阳光 / 进冷却
			ok = _manager.place_plant(card_index, lane, col) != null;
		}
		if (!ok)
		{
			reject = "种不下去（位置或状态在执行时变了）";
			return false;
		}
		_last_stand_mode?.stamp_placement(lane, col);
		return true;
	}

	/// <summary>
	/// 权威铲除：拔掉 (lane, col) 的植物（口径同 `_on_hand_dig`：罐子 / 咬咬碑不响应）
	/// </summary>
	public bool command_dig(int lane, int col, out string reject)
	{
		reject = "";
		if (_manager == null)
		{
			reject = "战斗还没开始或已经结束";
			return false;
		}
		if (!_operation_allowed || _leaving || _level_finished)
		{
			reject = "现在不能操作（战斗未开始 / 已结束）";
			return false;
		}
		var map = _manager.get_map();
		if (map == null || lane < 0 || lane >= _manager.get_row_count()
			|| col < 0 || col >= BattleManager.PLANT_COLUMNS)
		{
			reject = "格子越界";
			return false;
		}
		if (_pots != null && _pots.pot_at_cell(lane, col) is ScaryPot pot && !pot.is_open)
		{
			reject = "罐子不能用铲子（点开它）";
			return false;
		}
		var plant = _manager.get_plant_at(lane, col);
		if (plant == null)
		{
			reject = "这一格没有植物";
			return false;
		}
		if (plant.id == BattleManager.GRAVE_BUSTER_ID)
		{
			reject = "咬咬碑拔不掉（等它自己啃完）";
			return false;
		}
		_last_stand_mode?.refund_shovel(plant);
		_manager.remove_plant(plant);
		return true;
	}

	/// <summary>权威捡阳光：按坐标找最近一颗可捡的阳光收掉（房主侧真实入账）</summary>
	public bool command_pick_sun(Vector2 at, out string reject)
	{
		return _command_pick<Sun>(at, "阳光", out reject);
	}

	/// <summary>权威捡钱币：按坐标找最近一枚可捡的钱收掉</summary>
	public bool command_pick_coin(Vector2 at, out string reject)
	{
		return _command_pick<CoinBase>(at, "钱币", out reject);
	}

	private bool _command_pick<T>(Vector2 at, string what, out string reject) where T : DropItem
	{
		reject = "";
		if (!_operation_allowed || _leaving || _level_finished)
		{
			reject = "现在不能操作（战斗未开始 / 已结束）";
			return false;
		}
		T best = null;
		float best_distance = float.MaxValue;
		foreach (Node node in GetTree().GetNodesInGroup(DropItem.GROUP))
		{
			if (node is not T item || !GodotObject.IsInstanceValid(item) || !item.can_be_picked())
			{
				continue;
			}
			float distance = item.GlobalPosition.DistanceSquaredTo(at);
			if (distance < best_distance)
			{
				best_distance = distance;
				best = item;
			}
		}
		if (best == null)
		{
			reject = $"场上没有可捡的{what}";
			return false;
		}
		best.request_collect();
		return true;
	}

	//endregion

	/// <summary>
	/// 手持植物卡点草坪：换算格子 → 校验 → 种下 / 发坚果 / 放僵尸。
	/// 返回 true = 这次点击把卡用掉了（手持系统自动放下）
	/// </summary>
	private bool _on_hand_place_plant(HeldItem item, Vector2 at)
	{
		if (_manager == null || item == null || !_operation_allowed)
		{
			return false;
		}
		var map = _manager.get_map();
		if (map == null)
		{
			return false;
		}
		var index = item.payload.AsInt32();
		// 原版 `Board::OffsetYForPlanting()`：咬咬碑（与飞行植物）把点击点整体下移 15 px
		// 再换算格子 —— 咬咬碑的原画主体在格子下半截，不偏这一下很容易点到上一行
		var card = _seed_bank?.get_card(index);
		// `at` 是鼠标事件坐标（**视口**），`get_cell_at()` 吃的是**画布**坐标 —— 统一走 `BattleMap` 的出口
		var grid_at = map.viewport_to_canvas(at);
		if (card != null && card.plant_id == BattleManager.GRAVE_BUSTER_ID)
		{
			grid_at += new Vector2(0.0f, GRAVE_BUSTER_PLANTING_OFFSET_Y);
		}
		var cell = map.get_cell_at(grid_at);
		if (cell.X < 0)
		{
			return false;
		}
		return _place_card_at_cell(index, cell);
	}

	/// <summary>
	/// 按格子下卡：**键盘 / 手柄种植的入口**（对战模组里「键盘种植物」就调这个）——
	/// 与鼠标点草坪走同一条 <see cref="_place_card_at_cell"/>，价钱 / 冷却 / 限种 / 发坚果全都一样。
	/// </summary>
	public bool try_plant_card_at(int index, Vector2I cell)
	{
		if (_manager == null || !_operation_allowed || cell.X < 0 || cell.Y < 0)
		{
			return false;
		}
		return _place_card_at_cell(index, cell);
	}

	/// <summary>
	/// 校验并种下第 [param index] 张卡到 [param cell]（鼠标 / 键盘共用的那一步，格子已经换算好）
	/// </summary>
	private bool _place_card_at_cell(int index, Vector2I cell)
	{
		var card = _seed_bank?.get_card(index);
		// 联机客户端：不自己种，把「第几张卡 + 哪一格」交给房主校验执行（本体指令口，见 BattleCommands）
		if (BattleCommands.try_upstream(this, BattleCommands.OP_PLANT,
			BattleCommands.plant_args(index, card != null ? card.id : new StringName(""), cell.Y, cell.X)))
		{
			return true;
		}
		var reason = _placement_reject_reason(index, cell.Y, cell.X);
		if (!string.IsNullOrEmpty(reason))
		{
			// 只有**关卡自己**的限种才弹快速字幕，系统原因原版也不出字幕
			var advice = "";
			if (_bowling == null && _izombie == null)
			{
				advice = _manager.get_place_advice(index, cell.Y, cell.X);
			}
			if (!string.IsNullOrEmpty(advice))
			{
				show_tutorial_hint_fast(advice);
			}
			return false;
		}
		if (_bowling != null)
		{
			return _bowling.launch(index, cell.Y, cell.X) != null;
		}
		if (_izombie != null)
		{
			return _izombie.place_card(index, cell.Y, cell.X) != null;
		}
		if (_allows_zombie_card_placement() && _is_zombie_card(index))
		{
			return _place_zombie_card(index, cell.Y, cell.X);
		}
		if (_manager.place_plant(index, cell.Y, cell.X) == null)
		{
			return false;
		}
		_last_stand_mode?.stamp_placement(cell.Y, cell.X);
		return true;
	}

	/// <summary>
	/// 键盘 / 手柄种植：把落格幽灵摆到第 [param index] 张卡上（换卡时调；格子用
	/// <see cref="set_plant_preview_cell"/> 单独给，免得每帧重建幽灵）
	/// </summary>
	public void show_plant_preview(int index)
	{
		if (_placement_preview == null || _seed_bank == null)
		{
			return;
		}
		var card = index >= 0 ? _seed_bank.get_card(index) : null;
		if (card == null)
		{
			_placement_preview.clear();
			_placement_preview.set_target_cell(null);
			return;
		}
		_placement_preview.show_card(index, card);
	}

	/// <summary>
	/// 免费植物（种子雨 / 拉霸 / 砸罐子掉出来的种子包）：端着的时候也画落格幽灵
	///
	/// 与卡槽卡的唯一区别是没有卡槽下标 —— 判定走 [param can_place] `(lane, col) -&gt; String`
	/// （空串 = 能种），口径与手持物的 `hint_filter` / 落位回调同一份。收起来用
	/// <see cref="clear_plant_preview"/>。
	/// </summary>
	public void show_free_plant_preview(CardDef card, Callable can_place)
	{
		_placement_preview?.show_card(-1, card, can_place);
	}

	/// <summary>
	/// 键盘 / 手柄种植：幽灵钉在哪一格（`null` = 交回鼠标；鼠标玩家不用调）
	/// </summary>
	public void set_plant_preview_cell(Vector2I? cell)
	{
		_placement_preview?.set_target_cell(cell);
	}

	/// <summary>键盘 / 手柄种植：收掉幽灵（放下卡 / 没卡可用）</summary>
	public void clear_plant_preview()
	{
		if (_placement_preview == null)
		{
			return;
		}
		_placement_preview.set_target_cell(null);
		_placement_preview.clear();
	}

	/// <summary>
	/// 植物卡槽收不接鼠标（对战里鼠标归僵尸方时用：不然鼠标能把植物卡抓到手上）
	/// </summary>
	public void set_seed_bank_clickable(bool value)
	{
		_hud?.set_seed_bank_clickable(value);
	}

	/// <summary>
	/// 把卡槽里的僵尸卡放到草坪上（调试测试沙盒）：定点召唤、左偏 30、不走出场随机错开
	/// </summary>
	private bool _place_zombie_card(int card_index, int lane, int col)
	{
		if (_manager == null || _seed_bank == null)
		{
			return false;
		}
		var map = _manager.get_map();
		var card = _seed_bank.get_card(card_index);
		if (map == null || card == null || !card.is_zombie())
		{
			return false;
		}
		var anchor = map.get_plant_anchor(col, lane);
		var zombie = _manager.spawn_summoned_zombie(card.zombie_id, lane,
			new Vector2(anchor.X - ZOMBIE_CARD_PLACE_OFFSET, 0.0f), 0);
		if (zombie == null)
		{
			return false;
		}
		// 卡在「召唤之后」才扣；扣不动就把它撤掉，别留一只白嫖的僵尸
		if (!_seed_bank.try_use_or_undo(card_index, zombie))
		{
			return false;
		}
		CoreEvents.emit_card_used(card_index, card.id, card.sun_cost);
		return true;
	}

	/// <summary>
	/// 手持铲子点草坪：这一格有植物就拔掉；砸罐子关的罐子**不响应**（原版 `ToolHitTest()` 只认植物）
	///
	/// 原版 `MouseDownWithTool()` 不管有没有命中，最后都会 `ClearCursor()` + `FOLEY_DROP`
	/// （点罐子只是收铲、不砸罐），所以这里任何一次点击都算「用掉了」。
	/// </summary>
	private bool _on_hand_dig(HeldItem item, Vector2 at)
	{
		if (_manager == null)
		{
			return true;
		}
		var map = _manager.get_map();
		if (map == null)
		{
			return true;
		}
		// 铲子也是手持回调：`at` 是鼠标事件坐标（视口），换格子走视口出口
		var cell = map.cell_at_viewport(at);
		if (cell.X < 0)
		{
			_play_drop_sfx();
			return true;
		}
		// 联机客户端：铲哪一格交给房主校验执行
		if (BattleCommands.try_upstream(this, BattleCommands.OP_DIG, BattleCommands.cell_args(cell.Y, cell.X)))
		{
			_play_drop_sfx();
			return true;
		}
		// 罐子挡着但铲子不认它：收铲 + 放下音（原版 ToolHitTest 只认植物）
		if (_pots != null && _pots.pot_at_cell(cell.Y, cell.X) is ScaryPot pot && !pot.is_open)
		{
			_play_drop_sfx();
			return true;
		}
		var plant = _manager.get_plant_at(cell.Y, cell.X);
		if (plant == null)
		{
			_play_drop_sfx();
			return true;
		}
		// 原版 `ToolHitTestHelper()` 对 `SEED_GRAVEBUSTER` 返回 `nullptr`（禅境花园除外）：
		// 咬咬碑是「临时施工」，铲子点它不响应，等它自己啃完
		if (plant.id == BattleManager.GRAVE_BUSTER_ID)
		{
			_play_drop_sfx();
			return true;
		}
		_last_stand_mode?.refund_shovel(plant);
		_manager.remove_plant(plant);
		return true;
	}

	private void _play_drop_sfx()
	{
		var stream = AssetRegistry.get_audio(SeedBankWidget.DROP_SOUND);
		if (stream != null)
		{
			SoundManager.Instance.play_foley(stream);
		}
	}

	private bool _can_plant_hint(Vector2I cell, int card_index)
	{
		if (_manager == null || !_operation_allowed || cell.X < 0)
		{
			return false;
		}
		return string.IsNullOrEmpty(_placement_reject_reason(card_index, cell.Y, cell.X));
	}

	private bool _can_dig_hint(Vector2I cell)
	{
		if (_manager == null || !_operation_allowed || cell.X < 0)
		{
			return false;
		}
		// 砸罐子关的罐子铲不掉（原版 `ToolHitTest()` 只认植物），光标也别给可铲提示
		var plant = _manager.get_plant_at(cell.Y, cell.X);
		// 咬咬碑拔不掉（原版 `ToolHitTestHelper()` 返回 `nullptr`），光标也别给可铲提示
		if (plant == null || plant.id == BattleManager.GRAVE_BUSTER_ID)
		{
			return false;
		}
		return true;
	}

	private void _on_hand_item_taken(HeldItem item)
	{
		if (item == null)
		{
			return;
		}
		Log.Info($"战斗场景：拿起手持物 {item.display_name}（{item.id}）");
		CoreEvents.emit(CoreEvents.HAND_TAKEN, new GodotDictionary
		{
			{ "item_id", item.id },
			{ "display_name", item.display_name },
		});
	}

	private void _on_hand_item_triggered(HeldItem item, Vector2 at)
	{
		if (item == null)
		{
			return;
		}
		CoreEvents.emit(CoreEvents.HAND_TRIGGERED, new GodotDictionary
		{
			{ "item_id", item.id },
			{ "at", at },
		});
	}

	/// <summary>
	/// 放下手持物：卡槽 / 铲子 / 目标格子幽灵跟着收回
	/// </summary>
	private void _on_hand_item_cleared(HeldItem previous)
	{
		if (previous == null)
		{
			return;
		}
		CoreEvents.emit(CoreEvents.HAND_CLEARED, new GodotDictionary
		{
			{ "item_id", previous.id },
			{ "display_name", previous.display_name },
		});
		if (previous.id == "shovel")
		{
			_hud?.clear_shovel();
		}
		else if (previous.id == "cob_cannon_target")
		{
			// 取消瞄准：把炮身上的提亮收回，炮回到待机
			if (previous.payload.As<Plant>() is Plant cannon && IsInstanceValid(cannon))
			{
				if (cannon.behavior is PlantCobCannonComponent behavior)
				{
					behavior.cancel_aim();
				}
			}
			if (_cob_aim_plant != null && IsInstanceValid(_cob_aim_plant)
				&& (_cob_aim_removed.Target != null || _cob_aim_removed.Delegate != null))
			{
				_cob_aim_plant.Disconnect(Entity.SignalName.removed, _cob_aim_removed);
			}
			_cob_aim_removed = default;
			_cob_aim_plant = null;
		}
		else
		{
			_seed_bank?.clear_selection();
		}
		_clear_placement_preview();
	}

	#endregion

	#region HUD

	private void _refresh_hud()
	{
		if (_flow == null || _hud == null)
		{
			return;
		}
		_hud.set_wave(_flow.wave, _flow.wave_count);
		// 进度段的**连续**长度；拉霸这类关由关卡直接给比例（阳光 / 2000）
		var ratio_override = _level_def != null ? _level_def.get_progress_ratio_override() : -1.0f;
		_hud.set_meter_ratio(ratio_override >= 0.0f ? ratio_override : _flow.get_meter_progress());
		_hud.set_flags_enabled((_level_def == null || _level_def.progress_meter_shows_flags())
			&& _flow.progress_meter_has_flags());
		_hud.set_progress_visible(_flow.progress_meter_visible() || ratio_override >= 0.0f);
		_hud.set_progress_forced(ratio_override >= 0.0f);
		// 进度条文字（原版 `DrawProgressMeter()` 的文字口径：僵尸迷阵 / 观星以外的几支由关卡自己给）；
		// 有文字就不画小僵尸头，`set_meter_text()` 一并处理
		_hud.set_meter_text(_level_def != null ? _level_def.get_progress_meter_text() : "");
		// 僵王战：没有波次，进度条改画僵王血条
		if (_level_def != null && _level_def.is_final_boss && _manager != null)
		{
			_hud.set_boss_health(_manager.get_boss_health(), _manager.get_boss_max_health());
		}
	}

	/// <summary>
	/// 播一条音效（走 `AssetRegistry` 缓存 + 音效池）
	/// </summary>
	private void _play_sfx(string path)
	{
		_play_sfx(path, 0.0f);
	}

	/// <summary>
	/// 播一条带音高偏移的音效（原版 `AdjustPitch()` 的百分比口径；推车折金币逐辆升调）
	/// </summary>
	private void _play_sfx(string path, float pitch)
	{
		var stream = AssetRegistry.get_audio(path);
		if (stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream, 0.0f, pitch);
		}
	}

	private void _show_result(string text)
	{
		_result_label.Text = text;
		_fit_overlay_to_viewport();
		_result_panel.Show();
		_set_modal(true);
		_result_button.GrabFocus();
	}

	/// <summary>
	/// 失败结算的正文（原版 `GameOverDialog(aMsg)`；普通关是「僵尸吃掉了你的脑子」，
	/// 水族馆是 `[ZOMBIQUARIUM_DEATH_MESSAGE]`）
	/// </summary>
	private void _set_game_over_message(string text)
	{
		var label = _game_over_dialog != null ? _game_over_dialog.GetNodeOrNull<Label>("Title") : null;
		if (label != null)
		{
			label.Text = text;
		}
	}

	/// <summary>
	/// 失败结算对话框（照原版 `GameOverDialog`）：页脚「再次尝试」+ 右上角「主菜单」
	/// </summary>
	private void _show_game_over()
	{
		_fit_overlay_to_viewport();
		_game_over_dialog.Show();
		// 右上角「主菜单」是屏幕坐标，跟着棋盘原点走
		var origin = _map != null ? _map.get_battle_origin() : Vector2.Zero;
		_game_over_menu.Position = origin + GAME_OVER_MENU_OFFSET;
		_game_over_menu.Show();
		_set_modal(true);
		_game_over_retry.GrabFocus();
	}

	#endregion

	#region 失败过场（僵尸吃掉了你的脑子）

	/// <summary>
	/// 非「僵尸进屋」型关卡（僵尸水族馆）的失败结算：照原版 `Board::ZombiesWon()` 的
	/// 水族馆分支 —— 停音乐 / 播失败音乐 → 铺 `REANIM_ZOMBIES_WON` 的 anim_screen + 压暗
	/// → 直接弹 `GameOverDialog`（正文是「你的宠物僵尸已经全部死亡了！」），不走啃脑过场。
	/// </summary>
	private void _play_simple_lose()
	{
		if (_leaving || _zombies_won_started)
		{
			return;
		}
		_zombies_won_started = true;
		SoundManager.Instance.stop_music();
		_play_sfx(SFX_LOSE_MUSIC);
		_hud?.clear_shovel();
		_hand?.clear();
		if (_tutorial != null)
		{
			show_tutorial_hint("");
			point_tutorial_arrow(0, "");
		}
		_set_game_over_message(_simple_lose_message());
		// 原版在弹框前就把 `REANIM_ZOMBIES_WON` 铺上（`anim_screen`）并把 fullscreen 轨道压黑
		_spawn_zombies_won_splash();
		_start_zombies_won_darken();
		// 对话框要压在血字 / 压暗之上（原版是独立 Dialog）
		if (_game_over_dialog != null)
		{
			// 结算对话框压过奖杯 / 白场，仍在 UILayer 内（见 RenderLayers.UI_OVERLAY）
			_game_over_dialog.ZIndex = RenderLayers.UI_OVERLAY;
		}
		GetTree().Paused = true;
		_show_game_over();
	}

	/// <summary>
	/// 走「直接弹结算框」那条路的失败正文：
	/// 坚不可摧是原版 `[LAST_STAND_DEATH_MESSAGE]`（带上守住的旗数），其余是水族馆那句
	/// </summary>
	private string _simple_lose_message()
	{
		var flags = (_flow as BattleFlowSurvival)?.get_flags_completed() ?? 0;
		return _level_def != null ? _level_def.simple_lose_message(flags) : ZombiquariumConst.ADVICE_DEATH;
	}

	/// <summary>
	/// 整段照原版 `CutScene.cpp`：停音乐换 `losemusic` → 镜头右移拍房子 →
	/// 两口啃食 → 血字爆满屏 + 压暗 + 尖叫 → 抖 → 11 秒弹石板结算框
	/// </summary>
	private async void _play_zombies_won_cutscene()
	{
		if (_leaving || _zombies_won_started)
		{
			return;
		}
		_zombies_won_started = true;
		// 原版 `Board::GameOver()` 先 `StopAllMusic()` 再走失败过场（`losemusic` 走音效）
		SoundManager.Instance.stop_music();
		_play_sfx(SFX_LOSE_MUSIC);
		if (_hud != null)
		{
			_hud.set_zombies_won_mode(true);
			_hud.clear_shovel();
		}
		_hand?.clear();
		// 提示条挂在 Overlay 上会压在血字之上，过场里不留教程 UI
		if (_tutorial != null)
		{
			show_tutorial_hint("");
			point_tutorial_arrow(0, "");
		}
		_map?.set_house_door_open(true);
		GetTree().Paused = true;

		await _wait_unpaused(ZOMBIES_WON_PAN_START);
		if (!IsInstanceValid(this) || _leaving)
		{
			return;
		}
		// 镜头默认随树暂停，这段补间要自己跑完，临时改成 ALWAYS
		if (_camera != null)
		{
			_camera.ProcessMode = ProcessModeEnum.Always;
			_camera.move_entry();
		}
		await _wait_unpaused(ZOMBIES_WON_PAN_SECONDS);
		if (!IsInstanceValid(this) || _leaving)
		{
			return;
		}
		// 补间与计时器同帧起跑，落地那一帧可能差一点：直接写死终点再恢复跟随暂停
		if (_camera != null)
		{
			_camera.GlobalPosition = _camera.get_entry_position();
			_camera.ProcessMode = ProcessModeEnum.Inherit;
		}

		await _wait_unpaused(ZOMBIES_WON_CHOMP_FIRST - ZOMBIES_WON_PAN_START - ZOMBIES_WON_PAN_SECONDS);
		if (!IsInstanceValid(this) || _leaving)
		{
			return;
		}
		_play_sfx(SFX_CHOMP);
		await _wait_unpaused(ZOMBIES_WON_CHOMP_SECOND - ZOMBIES_WON_CHOMP_FIRST);
		if (!IsInstanceValid(this) || _leaving)
		{
			return;
		}
		_play_sfx(SFX_CHOMP);
		await _wait_unpaused(ZOMBIES_WON_SPLASH_AT - ZOMBIES_WON_CHOMP_SECOND);
		if (!IsInstanceValid(this) || _leaving)
		{
			return;
		}

		var splash = _spawn_zombies_won_splash();
		_start_zombies_won_darken();
		_play_sfx(SFX_SCREAM);
		await _wait_unpaused(ZOMBIES_WON_SHAKE_START - ZOMBIES_WON_SPLASH_AT);
		if (!IsInstanceValid(this) || _leaving)
		{
			return;
		}
		// 放大走完就定格（原版 `PLAY_ONCE_AND_HOLD`）：血字满屏停住，只留抖动
		if (splash != null && IsInstanceValid(splash))
		{
			splash.set_frozen(true);
		}
		await _shake_zombies_won(splash, ZOMBIES_WON_SHAKE_END - ZOMBIES_WON_SHAKE_START);
		if (!IsInstanceValid(this) || _leaving)
		{
			return;
		}
		await _wait_unpaused(ZOMBIES_WON_END - ZOMBIES_WON_SHAKE_END);
		if (!IsInstanceValid(this) || _leaving)
		{
			return;
		}
		// 原版 `SetFramesForLayer("anim_screen")`：把血字那一层切空，露出结算对话框
		if (splash != null && IsInstanceValid(splash))
		{
			splash.QueueFree();
		}
		_show_game_over();
	}

	/// <summary>
	/// 过场里的等待：`process_always = true`，整棵树暂停时照走
	/// </summary>
	private async Task _wait_unpaused(float seconds)
	{
		if (seconds <= 0.0f)
		{
			return;
		}
		await ToSignal(GetTree().CreateTimer(seconds, true), SceneTreeTimer.SignalName.Timeout);
	}

	/// <summary>
	/// 血字 `REANIM_ZOMBIESWON`：摆在棋盘原点（棋盘同时被推到 +BOARD_OFFSET，两者抵消）
	/// </summary>
	private ReanimAnimator _spawn_zombies_won_splash()
	{
		var animator = new ReanimAnimator
		{
			Name = "ZombiesWon",
		};
		if (!animator.setup_scene(ZOMBIES_WON_SCENE, "ZombiesWon"))
		{
			animator.Free();
			Log.Warn($"战斗场景：失败血字动画取不到（{ZOMBIES_WON_SCENE}）");
			return null;
		}
		animator.ZIndex = ZOMBIES_WON_SPLASH_Z_INDEX;
		animator.ProcessMode = ProcessModeEnum.Always;
		animator.Position = _map != null ? _map.get_battle_origin() : Vector2.Zero;
		_ui_layer.AddChild(animator);
		animator.play(ZOMBIES_WON_ANIMATION, false, ZOMBIES_WON_ANIM_SPEED);
		return animator;
	}

	private void _start_zombies_won_darken()
	{
		if (_zombies_won_fade != null && IsInstanceValid(_zombies_won_fade))
		{
			return;
		}
		var rect = new ColorRect
		{
			Name = "ZombiesWonFade",
			ZIndex = ZOMBIES_WON_FADE_Z_INDEX,
			Color = new Color(0.0f, 0.0f, 0.0f, 0.0f),
			MouseFilter = Control.MouseFilterEnum.Ignore,
			ProcessMode = ProcessModeEnum.Always,
		};
		rect.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		_ui_layer.AddChild(rect);
		// 失败过场黑幕：同 `_ensure_fade_rect()`，自己钉住视口
		PvzViewportFit.attach(rect);
		_zombies_won_fade = rect;
		var tween = rect.CreateTween();
		tween.TweenProperty(rect, "color:a", ZOMBIES_WON_FADE_ALPHA, ZOMBIES_WON_FADE_SECONDS);
	}

	/// <summary>
	/// 原版 `SetShakeOverride("ZombiesWon", 1)`：每逻辑帧把血字在 ±1px 里抖
	/// </summary>
	private async Task _shake_zombies_won(Node2D splash, float seconds)
	{
		if (splash == null || !IsInstanceValid(splash) || seconds <= 0.0f)
		{
			await _wait_unpaused(seconds);
			return;
		}
		var base_pos = splash.Position;
		var deadline = Time.GetTicksMsec() + (ulong)(seconds * 1000.0f);
		while (Time.GetTicksMsec() < deadline)
		{
			if (!IsInstanceValid(splash))
			{
				return;
			}
			splash.Position = base_pos + new Vector2((float)GD.RandRange(-1.0, 1.0), (float)GD.RandRange(-1.0, 1.0));
			// 整棵树暂停时 `process_frame` 照发（暂停只停节点 `_Process`）
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		if (IsInstanceValid(splash))
		{
			splash.Position = base_pos;
		}
	}

	#endregion

	#region 教程 / 演出宿主能力

	public void show_tutorial_hint(string text)
	{
		_tutorial?.show_advice(text);
	}

	public void show_tutorial_hint_fast(string text)
	{
		_tutorial?.show_fast_hint(text);
	}

	public void point_tutorial_arrow(int target, StringName plant_id)
	{
		_tutorial?.point_at(target, plant_id);
	}

	public void spawn_tutorial_sun(Vector2 position, int value)
	{
		_tutorial?.spawn_sun(position, value);
	}

	/// <summary>
	/// 摆上本关的「开局预置植物」：`first_time = true` 的只在「本关从未通关过」时摆
	/// </summary>
	private void _apply_initial_plants()
	{
		if (_level_def == null || _level_def.initial_plants.Count == 0)
		{
			return;
		}
		var cleared = is_level_cleared();
		var placed = 0;
		foreach (var entry in _level_def.initial_plants)
		{
			if (entry.ContainsKey("first_time") && entry["first_time"].AsBool() && cleared)
			{
				continue;
			}
			var plant_id = entry.ContainsKey("plant") ? entry["plant"].AsStringName() : new StringName("");
			if (plant_id == "" || !entry.ContainsKey("cells"))
			{
				Log.Error("战斗场景：initial_plants 里有一条缺少 plant / cells，已跳过");
				continue;
			}
			var cells = new Godot.Collections.Array<Vector2I>();
			foreach (var cell_variant in entry["cells"].AsGodotArray())
			{
				cells.Add(cell_variant.AsVector2I());
			}
			if (cells.Count == 0)
			{
				continue;
			}
			spawn_system_plants(plant_id, cells);
			placed += cells.Count;
		}
		Log.Info($"战斗场景：开局预置植物 {placed} 株");
	}

	/// <summary>
	/// 铺本关的「开局预铺冰道」（全面冻结：非泳池行最左端 400 的永久冰）
	///
	/// 与冰车开过留下的 30 秒冰是两套：这份不会自己化，只有火爆辣椒能把该行化掉。
	/// </summary>
	private void _apply_preset_ice()
	{
		if (_level_def == null || _level_def.preset_ice_min_x <= 0.0f)
		{
			return;
		}
		var map = _manager.get_map();
		if (map == null)
		{
			return;
		}
		var rows = 0;
		for (int row = 0; row < map.rows; row++)
		{
			// 原版 `if (mBoard->mPlantRow[i] != PLANTROW_POOL)`：冰只铺陆地行
			if (map.is_pool_row(row))
			{
				continue;
			}
			map.hold_ice(row, _level_def.preset_ice_min_x);
			rows += 1;
		}
		Log.Info($"战斗场景：开局预铺冰道 {rows} 行");
	}

	public void spawn_system_plants(StringName plant_id, Godot.Collections.Array<Vector2I> cells)
	{
		if (_manager == null)
		{
			return;
		}
		foreach (var cell in cells)
		{
			_manager.spawn_plant_at(plant_id, cell.Y, cell.X);
		}
	}

	public void set_tutorial_sod_flash(bool active)
	{
		_tutorial?.set_sod_flash(active);
	}

	public GodotDictionary get_tutorial_progress(int kind, StringName plant_id)
	{
		return _tutorial != null ? _tutorial.get_progress(kind, plant_id) : new GodotDictionary();
	}

	/// <summary>
	/// 放开玩家操作（教程排在开战之前，靠这一步把草坪打开）
	/// </summary>
	public void set_operation_allowed(bool allowed, bool reveal_seed_bank = true)
	{
		_operation_allowed = allowed;
		if (allowed)
		{
			_hud?.set_shovel_independent(!reveal_seed_bank);
			if (reveal_seed_bank)
			{
				_reveal_seed_bank();
			}
		}
		Log.Info($"战斗场景：玩家操作已{(allowed ? "放开" : "锁住")}");
	}

	private void _reveal_seed_bank()
	{
		_hud?.introduce_seed_bank();
	}

	/// <summary>
	/// 流程 `show_seed_bank()` 的入口：卡槽 / 传送带从屏幕上方落下；
	/// 返回「还要等多久才落到位」（秒）
	/// </summary>
	public float show_seed_bank()
	{
		if (_hud == null)
		{
			return 0.0f;
		}
		var already = _hud.is_seed_bank_revealed();
		_reveal_seed_bank();
		return already ? 0.0f : BattleHud.SEED_BANK_SLIDE_TIME;
	}

	/// <summary>
	/// 流程 `set_seed_bank()` 的入口：**不弹选卡界面**，按关卡卡组直接把卡槽填好再落下来
	/// </summary>
	public float set_seed_bank(Godot.Collections.Array<StringName> card_ids = null)
	{
		if (_leaving || _level_def == null)
		{
			return 0.0f;
		}
		if (_seed_bank == null)
		{
			Log.Warn("战斗场景：没有卡槽，设置卡槽被跳过");
			return 0.0f;
		}
		if (_seed_bank.is_conveyor)
		{
			Log.Warn("战斗场景：本关是传送带，设置卡槽请改用 setup_conveyor()");
			return 0.0f;
		}
		var cards = card_ids != null && card_ids.Count > 0
			? _resolve_cards(card_ids)
			: _level_def.get_starting_cards(ModLoader.Instance.registries);
		if (cards.Count == 0)
		{
			Log.Error("战斗场景：设置卡槽时没有可用卡片");
			return 0.0f;
		}
		// 进关时已经按同一份卡组装配好了：这时只把卡槽放下来，不再重设
		var rebuilt = false;
		if (!_bank_has_cards(cards))
		{
			// 只换卡组，不动阳光
			if (!_seed_bank.setup(cards, _seed_bank.sun))
			{
				Log.Error("战斗场景：设置卡槽失败（卡组为空）");
				return 0.0f;
			}
			rebuilt = true;
		}
		if (_hud != null)
		{
			// 选卡界面那套「卡片 / 铲子 / 菜单木牌先藏」要撤掉
			_hud.set_chooser_mode(false);
			if (rebuilt)
			{
				_hud.setup(_seed_bank);
			}
		}
		Log.Info($"战斗场景：设置卡槽（{cards.Count} 张卡{(rebuilt ? "" : "，沿用进关时那份")}）");
		return show_seed_bank();
	}

	private bool _bank_has_cards(Godot.Collections.Array<CardDef> cards)
	{
		if (_seed_bank == null || _seed_bank.packets.Count != cards.Count)
		{
			return false;
		}
		for (var i = 0; i < cards.Count; i++)
		{
			var packet = _seed_bank.packets[i];
			if (packet == null || packet.card == null || packet.card.id != cards[i].id)
			{
				return false;
			}
		}
		return true;
	}

	/// <summary>
	/// 流程 `setup_conveyor()` 的入口：装配 / 重配传送带卡槽（留空 = 用关卡数据）
	/// </summary>
	public void setup_conveyor(Godot.Collections.Array<StringName> cards = null,
		Godot.Collections.Array<GodotDictionary> weights = null,
		Godot.Collections.Array<StringName> initial_cards = null, float initial_delay = -1.0f)
	{
		if (_seed_bank == null || _level_def == null)
		{
			Log.Warn("战斗场景：没有卡槽，装配传送带被跳过");
			return;
		}
		var pool = cards != null && cards.Count > 0
			? _resolve_cards(cards)
			: _level_def.get_conveyor_cards(ModLoader.Instance.registries);
		var initial = initial_cards != null && initial_cards.Count > 0
			? _resolve_cards(initial_cards)
			: _level_def.get_conveyor_initial_cards(ModLoader.Instance.registries);
		var use_weights = weights != null && weights.Count > 0 ? weights : _level_def.conveyor_weights;
		var delay = initial_delay >= 0.0f ? initial_delay : _level_def.conveyor_initial_delay;
		if (!_seed_bank.setup_conveyor(pool, use_weights, initial, delay))
		{
			Log.Error("战斗场景：传送带装配失败（卡池为空）");
			return;
		}
		_seed_bank.conveyor_interval_scale = _level_def.conveyor_interval_scale;
		_seed_bank.conveyor_weight_rule = Callable.From((StringName card_id, int weight, SeedBank target, Node field) =>
			_level_def.conveyor_weight_for(card_id, weight, target, field));
		_seed_bank.conveyor_context = _manager;
		_hud?.setup(_seed_bank);
		Log.Info($"战斗场景：传送带装配完成（卡池 {pool.Count} 张 / 开局 {initial.Count} 张）");
	}

	public void start_conveyor()
	{
		if (_seed_bank == null || !_seed_bank.is_conveyor)
		{
			Log.Warn("战斗场景：本关不是传送带，start_conveyor 被跳过");
			return;
		}
		_seed_bank.set_conveyor_paused(false);
	}

	public void spawn_final_boss()
	{
		if (_manager == null || _level_def == null || !_level_def.is_final_boss)
		{
			return;
		}
		_manager.spawn_final_boss();
	}

	/// <summary>
	/// 起本关的暴雨夜（4-10）：雨 + 黑幕 / 闪电，黑幕要挖空卡槽条 / 铲子 / 菜单
	/// </summary>
	public void start_storm_weather()
	{
		if (_leaving || _map == null || !IsInstanceValid(_map))
		{
			return;
		}
		var holes = default(Callable);
		if (_hud != null && IsInstanceValid(_hud))
		{
			holes = Callable.From(() => _hud.get_storm_blackout_rects());
		}
		_map.start_storm_weather(holes);
	}

	private Godot.Collections.Array<CardDef> _resolve_cards(Godot.Collections.Array<StringName> card_ids)
	{
		var cards = new Godot.Collections.Array<CardDef>();
		foreach (var card_id in card_ids)
		{
			var card = CardRegistry.find(ModLoader.Instance.registries, card_id);
			if (card == null)
			{
				Log.Error($"战斗场景：卡片 {card_id} 没有登记，已跳过");
				continue;
			}
			cards.Add(card);
		}
		return cards;
	}

	/// <summary>
	/// 开战覆盖（流程 `start_battle(wave_count, allowed_zombies)` 显式传数时由开战事件调）
	/// </summary>
	public void apply_battle_overrides(int wave_count, Godot.Collections.Array<StringName> allowed_zombies)
	{
		var round_index = _entry_int("round", 1);
		if (wave_count > 0 && _flow != null && _level_def != null)
		{
			_level_def.configure_flow(_flow, _scene_setting, round_index, wave_count);
		}
		_spawner?.set_battle_overrides(wave_count, allowed_zombies);
		Log.Info($"战斗场景：开战覆盖（波数 {(wave_count <= 0 ? "关卡字段" : wave_count.ToString())} / " +
			$"允许出怪 {allowed_zombies?.Count ?? 0} 种）");
	}

	/// <summary>
	/// 只把铲子单独画出来（卡槽继续藏着、玩家操作照旧锁着）；幂等
	/// </summary>
	public void reveal_shovel()
	{
		_hud?.set_shovel_independent(true);
	}

	public void play_lawn_mower_intro()
	{
		_manager?.play_lawn_mower_intro();
		// 原版 `CutScene` 的「浓雾漫进来」就在小推车这一拍（`TimeFogRollIn` = 5950ms 起、
		// 200 tick EASE_OUT）：进关时雾停在屏外，从右沿滑进来，2 秒到位。
		// 挂在这里，4-x / 种子雨 / 生存雾关 / 自制 JSON 关都能自动对上拍子。
		if (_map != null && GodotObject.IsInstanceValid(_map))
		{
			_map.roll_in_fog();
		}
	}

	/// <summary>
	/// 「准备…安放…植物」：整条 reanim 播一次（1.75 秒），挂 `Overlay` 画在最上面
	/// </summary>
	public async void play_ready_set_plant()
	{
		await _play_ready_set_plant_task();
	}

	/// <summary>
	/// 可 await 的 Task 版（[see cref="play_ready_set_plant"] 与生存阶间过场共用）：
	/// 播完 1.75 秒字卡才返回
	/// </summary>
	private async Task _play_ready_set_plant_task()
	{
		if (_leaving)
		{
			return;
		}
		// 1.75 秒的演出：记进「演出中」，开战事件会先等它播完
		_cinematic_busy += 1;
		try
		{
			await _play_ready_set_plant_flow();
		}
		finally
		{
			_cinematic_busy = Mathf.Max(_cinematic_busy - 1, 0);
		}
	}

	private async Task _play_ready_set_plant_flow()
	{
		// 原版这一刻雾刚好漫到位（`aTimeReadySetPlant` = 开雾那一拍 + 2000ms）：
		// 没开过就先开（没有小推车的雾关），然后等它滑进来再出字卡
		if (_map != null && GodotObject.IsInstanceValid(_map))
		{
			_map.roll_in_fog();
			await _map.wait_fog_roll_in();
			if (_leaving || !IsInstanceValid(this))
			{
				return;
			}
		}
		// 原版这一刻 `mMusic->FadeOut(150)`：选卡曲在字卡出现的同时淡掉（150 帧 @100fps = 1.5 秒），
		// 之后开战再把本关的曲子接上
		SoundManager.Instance.stop_music(1.5f);
		var animator = new ReanimAnimator
		{
			Name = "ReadySetPlant",
		};
		if (!animator.setup_scene(READY_SET_SCENE, "ReadySetPlant"))
		{
			animator.Free();
			await _wait(READY_SET_SECONDS);
			return;
		}
		var origin = _manager?.get_map()?.get_battle_origin() ?? Vector2.Zero;
		animator.Position = origin + READY_SET_ORIGIN;
		_overlay.AddChild(animator);
		if (!animator.play(READY_SET_ANIMATION, false))
		{
			animator.QueueFree();
			await _wait(READY_SET_SECONDS);
			return;
		}
		var stream = AssetRegistry.get_audio(READY_SET_SOUND);
		if (stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream);
		}
		// `process_always = false`：暂停菜单打开时这段演出跟着一起冻住
		await _wait(READY_SET_SECONDS);
		if (IsInstanceValid(animator))
		{
			animator.QueueFree();
		}
	}

	/// <summary>
	/// 播一段戴夫对话：挂到 UI 层，等他离场才返回（关卡流程 `await` 这段）
	/// </summary>
	public async void play_dave_dialog(GodotArray lines)
	{
		await _run_dave_dialog(lines, false);
	}

	/// <summary>
	/// 5-10 首通那一段：最后一句点完戴夫不走开，被蹦极僵尸拎上天（原版 `anim_grab`）
	/// </summary>
	public async void play_dave_dialog_grab(GodotArray lines)
	{
		await _run_dave_dialog(lines, true);
	}

	private async Task _run_dave_dialog(GodotArray lines, bool grab_exit)
	{
		if (_leaving || _ui_layer == null)
		{
			return;
		}
		var dave = _spawn_dave(lines, grab_exit);
		if (dave == null)
		{
			return;
		}
		await ToSignal(dave, "finished");
		_dismiss_dave(dave);
	}

	private void _dismiss_dave(BattleCrazyDave dave)
	{
		if (!IsInstanceValid(dave))
		{
			_cinematic_busy = Mathf.Max(_cinematic_busy - 1, 0);
			return;
		}
		dave.QueueFree();
		_hud?.set_dave_talking(false);
		_cinematic_busy = Mathf.Max(_cinematic_busy - 1, 0);
	}

	private BattleCrazyDave _spawn_dave(GodotArray lines, bool grab_exit = false)
	{
		var dave = new BattleCrazyDave
		{
			Name = "CrazyDave",
			Position = _manager?.get_map()?.get_battle_origin() ?? Vector2.Zero,
			// 原版 `CrazyDaveEnter()`：进关是风雨夜（冒险 4-10）时整只压成 `Color(64,64,64)`
			stormy_night = _manager != null && _manager.level != null && _manager.level.has_storm,
			// 5-10 首通：收尾改「被蹦极僵尸拎走」
			grab_exit = grab_exit,
		};
		_ui_layer.AddChild(dave);
		dave.talk_event += _on_dave_talk_event;
		// 戴夫在场期间钱库让到右边（原版 `DrawUICoinBank()`）
		_hud?.set_dave_talking(true);
		_cinematic_busy += 1;
		dave.start(lines);
		return dave;
	}

	/// <summary>
	/// 戴夫推销卡槽（原版 `CutScene` 1501~1570 + `DIALOG_PURCHASE_PACKET_SLOT`）
	/// </summary>
	public async void play_dave_sell(bool money_hint_level)
	{
		if (_leaving || _ui_layer == null)
		{
			return;
		}
		var profile = UserManager.Instance?.get_current_profile();
		if (profile == null)
		{
			return;
		}
		var price = profile.get_card_slot_upgrade_price();
		if (price <= 0)
		{
			return;
		}
		var coins = _wallet_coins();
		if (coins < price)
		{
			if (!money_hint_level)
			{
				return;
			}
			play_dave_dialog(_dave_money_lines(price, coins));
			return;
		}
		var dave = _spawn_dave(_dave_offer_lines(profile, price));
		if (dave == null)
		{
			return;
		}
		// 原版报价那一拍会亮钱库
		_refresh_coins_hud(coins);
		// `hold_reached` 与 `finished` 谁先来听谁：角色资源缺失时戴夫会直接 `finished`
		var held = false;
		var finished = false;
		dave.hold_reached += (int index) => held = true;
		dave.finished += () => finished = true;
		while (!held && !finished && !_leaving)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		if (!held)
		{
			_dismiss_dave(dave);
			return;
		}
		var accepted = await _ask_card_slot_purchase(profile, price);
		if (_leaving || !IsInstanceValid(dave))
		{
			_dismiss_dave(dave);
			return;
		}
		var bought = false;
		if (accepted)
		{
			bought = _buy_card_slot_upgrade(price);
		}
		else
		{
			// 原版 `mDidntPurchasePacketUpgrade++`：拒绝两次后戴夫不再提
			profile.card_slot_declines += 1;
			UserManager.Instance.save_users();
		}
		dave.resume_after_hold(_dave_result_lines(bought));
		await ToSignal(dave, "finished");
		_dismiss_dave(dave);
	}

	private GodotArray _dave_offer_lines(PlayerProfile profile, int price)
	{
		var slots = profile.get_card_slot_num();
		var cost = BattleHud.format_money(price);
		var first = profile.card_slot_upgrades == 0;
		var intro = first ? "嘿！想再增加一个卡片槽吗？" : "嘿！想多加一个卡片槽吗？";
		// 原版 1502 在「你」和价格之间有个空格，1552 没有；两句分开搬
		var cost_text = first
			? $"这将花费你 {cost}，之后你每关能选{slots + 1}种植物而不是{slots}种！"
			: $"这将花费你{cost}，之后你每关能选{slots + 1}种植物而不是{slots}种！";
		return new GodotArray
		{
			new GodotDictionary { { "text", intro } },
			new GodotDictionary { { "text", cost_text } },
			// `{NO_CLICK}` + `hold`：这一句不画「点击继续」，等报价框答完再往下
			new GodotDictionary { { "text", "{NO_CLICK}听起来怎么样？" }, { "hold", true } },
		};
	}

	private GodotArray _dave_money_lines(int price, int coins)
	{
		var lines = new GodotArray();
		if (coins > 0)
		{
			lines.Add(new GodotDictionary { { "text", $"嘿，你目前已经收集了 {BattleHud.format_money(coins)} 枚金币！" } });
		}
		lines.Add(new GodotDictionary
		{
			{ "text", $"当你收集到{BattleHud.format_money(price)}时， 我会卖给你一些实用的东西！" },
		});
		return lines;
	}

	private GodotArray _dave_result_lines(bool bought)
	{
		if (!bought)
		{
			return new GodotArray { new GodotDictionary { { "text", "真扫兴啊!" } } };
		}
		var profile = UserManager.Instance?.get_current_profile();
		if (profile == null)
		{
			return new GodotArray { new GodotDictionary { { "text", "好的！" } } };
		}
		var price = profile.get_card_slot_upgrade_price();
		// 第一档买完还会预告第二档（原版 1510），第二档买完只剩一句 1560
		if (profile.card_slot_upgrades < BattleLevel.DAVE_SELL_MAX_UPGRADES && price > 0)
		{
			return new GodotArray
			{
				new GodotDictionary
				{
					{ "text", $"太好了！然后当你攒到{BattleHud.format_money(price)}，" +
						$"我将给你升级到{profile.get_card_slot_num() + 1}个卡片槽！" },
				},
				new GodotDictionary { { "text", "回见！" } },
			};
		}
		return new GodotArray { new GodotDictionary { { "text", "好的！" } } };
	}

	private async Task<bool> _ask_card_slot_purchase(PlayerProfile profile, int price)
	{
		if (_overlay == null)
		{
			return false;
		}
		var instance = AssetRegistry.instantiate(DAVE_SELL_DIALOG_SCENE);
		var dialog = instance as DaveSellDialog;
		if (dialog == null)
		{
			Log.Error($"战斗场景：戴夫报价框实例化失败（{DAVE_SELL_DIALOG_SCENE}）");
			instance?.Free();
			return false;
		}
		_overlay.AddChild(dialog);
		_set_modal(true);
		dialog.open(profile.get_card_slot_num() + 1, BattleHud.format_money(price));
		var answer = await ToSignal(dialog, "answered");
		if (IsInstanceValid(dialog))
		{
			dialog.QueueFree();
		}
		_set_modal(false);
		return answer.Length > 0 && answer[0].AsBool();
	}

	private bool _buy_card_slot_upgrade(int price)
	{
		var profile = UserManager.Instance?.get_current_profile();
		if (profile == null || price <= 0)
		{
			return false;
		}
		if (profile.coins < price || profile.is_card_slot_upgrade_max())
		{
			return false;
		}
		if (!profile.add_card_slot_upgrade())
		{
			return false;
		}
		profile.add_coins(-price);
		UserManager.Instance.save_users();
		// 本关的卡槽格数跟着涨：选卡面板的槽位、卡槽栏的排布都读这一个数
		if (_level_def != null)
		{
			_level_def.card_slot_count = profile.get_card_slot_num();
		}
		_refresh_coins_hud(profile.coins);
		Log.Info($"战斗场景：买下第 {profile.card_slot_upgrades} 档卡槽扩充（-{BattleHud.format_money(price)}，" +
			$"现 {profile.get_card_slot_num()} 格，余额 {BattleHud.format_money(profile.coins)}）");
		return true;
	}

	private void _on_dave_talk_event(StringName event_name)
	{
		if (event_name == "show_bowling_stripe")
		{
			show_bowling_stripe(true);
			return;
		}
		// 2-5：原版 `CRAZY_DAVE_406` 那句 `AdvanceCrazyDaveDialog()` 里
		// `mEnableGraveStones = true` + `AddGraveStoneParticles()` —— 碑在戴夫说完最后一句时升起来
		if (event_name == "spawn_whack_graves")
		{
			if (_level_def != null && _level_def.grave_stones.Count > 0)
			{
				spawn_graves(_level_def.grave_stones);
			}
			return;
		}
		Log.Warn($"战斗场景：戴夫台词事件未处理（{event_name}）");
	}

	/// <summary>
	/// 相机归位：先 1.5 秒移回归位点，镜头停稳后再收掉预览僵尸（源版 `await _camera.move_back_ori()`）
	///
	/// 归位补间没跑起来（本来就在原位）时立即返回，选卡之后的这次调用不会白等。
	/// </summary>
	public async Task play_camera_back()
	{
		if (!_leaving && _camera != null && _camera.move_back_ori())
		{
			await _wait(BattleCamera.BACK_SECONDS);
		}
		if (!GodotObject.IsInstanceValid(this))
		{
			return;
		}
		_clear_zombie_preview();
	}

	public void set_playable_rows(GodotArray rows)
	{
		if (!_can_apply_level_map())
		{
			return;
		}
		_map.set_playable_rows(rows);
	}

	public void set_unsodded_background(string path)
	{
		if (!_can_apply_level_map())
		{
			return;
		}
		_map.set_unsodded_background(path);
	}

	public void set_sod_layers(GodotArray layers, GodotArray rolls = null)
	{
		if (!_can_apply_level_map())
		{
			return;
		}
		_map.set_sod_layers(layers, rolls ?? new GodotArray());
	}

	private bool _can_apply_level_map()
	{
		if (_leaving || _map == null || !IsInstanceValid(_map))
		{
			return false;
		}
		return _entry_int("round", 1) <= 1;
	}

	/// <summary>
	/// 铺草皮：等草皮从左往右滚满 2 秒才返回（源版 `await _map.play_sod_reveal()`）
	///
	/// 没有揭示层的关（非 1-1 首周目）立即返回，不占流程时间。
	/// </summary>
	public async Task play_sod_reveal()
	{
		if (_leaving || _map == null || !IsInstanceValid(_map))
		{
			return;
		}
		if (!_map.play_sod_reveal())
		{
			return;
		}
		await _wait(BattleMap.DEFAULT_SOD_SECONDS);
	}

	/// <summary>
	/// 本关是否**曾经**通关过（教程只播一次）：口径固定取 round = 1
	/// </summary>
	public bool is_level_cleared()
	{
		var dir = UserManager.Instance.get_current_user_dir();
		if (string.IsNullOrEmpty(dir))
		{
			return false;
		}
		var level = _entry_int("level");
		if (level <= 0)
		{
			return false;
		}
		var save = AdventureSave.load_from_dir(dir);
		return save.is_cleared(level, 1);
	}

	#endregion

	#region 暂停面板

	/// <summary>
	/// 遮罩层是否吃点击：有全屏面板打开时必须吃掉，否则会点到下面的地图 / 卡槽
	/// </summary>
	private void _set_modal(bool active)
	{
		_overlay.MouseFilter = active ? Control.MouseFilterEnum.Stop : Control.MouseFilterEnum.Ignore;
		_hand?.set_click_enabled(!active);
	}

	private void _hide_overlay()
	{
		_pause_dialog.Visible = false;
		if (_confirm_dialog != null)
		{
			_confirm_dialog.close();
			_confirm_action = "";
		}
		_result_panel.Hide();
		_game_over_dialog.Hide();
		_game_over_menu.Hide();
		_abort_label.Hide();
		_set_modal(false);
	}

	private void _toggle_pause_menu()
	{
		if (_leaving || _result_panel.Visible || _game_over_dialog.Visible)
		{
			return;
		}
		if (_pause_dialog.Visible)
		{
			_close_pause_menu();
		}
		else
		{
			_open_pause_menu();
		}
	}

	private void _open_pause_menu()
	{
		if (_leaving || _result_panel.Visible || _game_over_dialog.Visible || _pause_dialog.Visible)
		{
			return;
		}
		_hud?.clear_shovel();
		_pause_dialog.open();
		GetTree().Paused = true;
		// 原版 `Board::Pause()` → `Music::GameMusicPause(true)`
		SoundManager.Instance.pause_music(true);
		CoreEvents.emit(CoreEvents.BATTLE_PAUSED, new GodotDictionary { { "paused", true } });
	}

	private void _close_pause_menu()
	{
		_pause_dialog.close();
	}

	private void _on_pause_closed()
	{
		GetTree().Paused = false;
		// 原版 `Board::Pause()` → `Music::GameMusicPause(false)`：从暂停的位置接着放
		SoundManager.Instance.pause_music(false);
		CoreEvents.emit(CoreEvents.BATTLE_PAUSED, new GodotDictionary { { "paused", false } });
	}

	private void _request_restart()
	{
		var texts = _restart_confirm_texts();
		_confirm_action = "restart";
		_confirm_dialog.open(texts[0], texts[1], "重新开始", "取消");
	}

	private void _request_leave_to_menu()
	{
		_confirm_action = "menu";
		_confirm_dialog.open("离开游戏？", "你想要回到\n主菜单吗？\n\n本关进度不会保存。", "离开", "取消");
	}

	/// <summary>
	/// 外部（模组）要求离开本关：不弹「离开游戏？」确认，直接走暂停菜单「离开」那条收尾线
	///
	/// 联机模组用：房主关房 / 换关时，客户端跟着退出去（见 `docs/模块/联机.md`）。
	/// 只做「收尾 + 回程」，不判断该不该退 —— 该不该退由调用方决定。
	/// </summary>
	public void leave_level_now()
	{
		_return_to_menu();
	}

	private string[] _restart_confirm_texts()
	{
		// 文案按模式写在关卡数据里（`BattleLevel.restart_confirm_texts()`）
		return _level_def != null ? _level_def.restart_confirm_texts() : new[] { "重新开始挑战？", "你想要再次从头\n进行这次挑战么？" };
	}

	private void _on_confirm_accepted()
	{
		var action = _confirm_action;
		_confirm_action = "";
		if (action == "restart")
		{
			_restart_level();
		}
		else if (action == "menu")
		{
			_return_to_menu();
		}
	}

	private void _on_confirm_canceled()
	{
		_confirm_action = "";
	}

	private void _open_almanac()
	{
		_open_almanac_overlay(true);
	}

	private void _open_chooser_almanac(StringName plant_id)
	{
		_open_almanac_overlay(false, plant_id);
	}

	private void _open_almanac_overlay(bool return_to_pause, StringName plant_id = default)
	{
		if (_almanac != null || _leaving)
		{
			return;
		}
		var instance = AssetRegistry.instantiate(ALMANAC_SCENE);
		_almanac = instance as Control;
		if (_almanac == null)
		{
			Log.Error($"战斗场景：图鉴场景实例化失败（{ALMANAC_SCENE}）");
			instance?.Free();
			return;
		}
		_almanac_returns_to_pause = return_to_pause;
		_almanac.Set("overlay_mode", true);
		if (plant_id.ToString().Length > 0 && _almanac is AlmanacScreen almanac_screen)
		{
			almanac_screen.set_initial_plant(plant_id);
		}
		// 暂停中也要能点：跟着暂停菜单一起 ALWAYS
		_almanac.ProcessMode = ProcessModeEnum.Always;
		_almanac.TreeExited += _on_almanac_closed;
		if (return_to_pause)
		{
			_pause_dialog.Visible = false;
		}
		_overlay.AddChild(_almanac);
		// 图鉴整页按视口铺自己（与暂停面板同一条链路，父级可能是 0 尺寸）
		PvzViewportFit.fit(_almanac);
	}

	private void _on_almanac_closed()
	{
		_almanac = null;
		if (_leaving || _result_panel.Visible || _game_over_dialog.Visible)
		{
			return;
		}
		if (_almanac_returns_to_pause)
		{
			_pause_dialog.Visible = true;
		}
	}

	#endregion

	#region 退出

	private void _return_to_menu()
	{
		if (!_stop_battle())
		{
			return;
		}
		// 进关参数指定了回程场景（模组关卡）就回那里
		var return_scene = _entry_str("return_scene");
		if (!string.IsNullOrEmpty(return_scene))
		{
			GlobalUtils.Instance.change_scene(return_scene);
			return;
		}
		// 生存本该回生存页（原版 `ShowChallengeScreen(SURVIVAL)`）：选关页属波次 E，
		// 场景脚本还没移植，先回主菜单并落一条日志
		if (_is_survival_level())
		{
			Log.Warn("战斗场景：选关页（挑战 / 生存）尚未移植，退出生存后回主菜单");
			BattleLauncher.leave_to_start_menu();
			return;
		}
		BattleLauncher.leave_to_start_menu();
	}

	/// <summary>
	/// 收尾本场战斗：停流程 / 停管理器 / 发「退出关卡」；返回是否这一次真的收了尾
	/// </summary>
	private bool _stop_battle()
	{
		if (_leaving)
		{
			return false;
		}
		_release_pause();
		_leaving = true;
		_whack?.stop();
		_beghouled?.stop();
		if (_hammer != null)
		{
			_hammer.Visible = false;
		}
		_timeline?.stop();
		_manager?.shutdown();
		CoreEvents.emit(CoreEvents.BATTLE_LEVEL_EXITED, new GodotDictionary
		{
			{ "level", _entry_int("level") },
		});
		return true;
	}

	private void _restart_level()
	{
		if (_leaving)
		{
			return;
		}
		// 原版 `FinishRestartConfirmDialog()` / 暂停菜单重开：把「本局杀没杀掉雪人」带进下一场
		Adventure0410.on_restart_level();
		_release_pause();
		_leaving = true;
		_timeline?.stop();
		_manager?.shutdown();
		var entry = _entry.Duplicate(true);
		Log.Info($"战斗场景：重新开始第 {_entry_int("level")} 关");
		if (!BattleLauncher.enter(entry))
		{
			_abort("重新开始关卡失败：进关参数无效");
		}
	}

	private void _release_pause()
	{
		GetTree().Paused = false;
		if (_pause_dialog != null)
		{
			_pause_dialog.Visible = false;
		}
		if (_confirm_dialog != null)
		{
			_confirm_dialog.close();
		}
		_confirm_action = "";
		if (_almanac != null && IsInstanceValid(_almanac))
		{
			_almanac.QueueFree();
		}
		_almanac = null;
	}

	/// <summary>
	/// 进关参数 / 资源有问题：提示一下再回主菜单，不留死在战斗场景里
	/// </summary>
	private async void _abort(string message)
	{
		Log.Error($"战斗场景：{message.Replace("\n", " ")}");
		_release_pause();
		_leaving = true;
		_timeline?.stop();
		_abort_label.Text = message;
		_abort_label.Show();
		_set_modal(true);
		SetProcess(false);
		await ToSignal(GetTree().CreateTimer(ABORT_HOLD_TIME), SceneTreeTimer.SignalName.Timeout);
		GlobalUtils.Instance.change_scene(START_MENU_SCENE);
	}

	#endregion
}
