using System;

namespace Pvz;

/// <summary>
/// 渲染层级总表（唯一真相源）：所有 `z_index` 都从这里取，不再散落魔数。
///
/// 两条硬规则：
///   1. `z_index` 只在同一个 `CanvasLayer` 内比较，跨层只看 `Layer`；本类的表按层分开。
///   2. Godot 合法区间 `[-4096, 4096]`。本表最高的世界层调试覆盖 <see cref="WORLD_DEBUG"/>(1500)、
///      UI 层结算 <see cref="UI_OVERLAY"/>(160) 都离边界很远 —— **禁止**再往 4090+ 或负数边界塞东西
///      （5000 越界静默失效、4096 贴边没法再加都踩过，见 `docs/模块/实体.md` §3 渲染层级）。
///
/// 世界层（`Layer = 0`，草坪所在画布）：
///   行实体 `lane * ROW_STEP + ROW_*`（最高 296）→ 右侧覆盖 340 → 花瓶锤 800 → 顶层层 1000
///   → 僵王粒子 1010 → 雾 1100 → 阳光 1200 → 调试 1500。
///
/// UI 层（`Layer = 10`，`BattleScreen/UILayer`）：
///   戴夫 / Pow 100 → 锤子 / 房名 110 → 草坪种子包 115 → 手持物 120 → 战利品 / 胜利压暗 130
///   → 金币 / 奖杯 140 → 白场 150 → Overlay / 结算 160。
///
/// 卡槽栏（`HudLayer`）默认在 <see cref="LAYER_HUD"/>(1)、世界层之上；设置页可切
/// <see cref="LAYER_HUD_WORLD"/>(-1) 回原版垫层，被草坪 / 阳光 / 雾盖住。
///
/// 花园 / 商店 / 主菜单各自只有一块画布，数值本来就在 0~300 且不跨模块，不并入本表。
/// 实体内部贴片（黄油、SleepZ 等）用相对自身的小整数，也不进本表。
/// </summary>
public static class RenderLayers
{
	#region 画布层号（CanvasLayer.Layer）

	/// <summary>底图（原版 `CanvasLayerBG`）：先于一切世界内容画</summary>
	public const int LAYER_BACKGROUND = -10;

	/// <summary>
	/// 卡槽栏 / 铲子 / 菜单木牌。**在世界层之上**（1），是一条有意偏离原版层号的移植修正：
	/// 原版它们走 `RENDER_LAYER_UI_BOTTOM`(100000)，比草坪 / 植物 / 僵尸(200000+) 低，
	/// 但原版卡槽栏落在草坪上方不重叠的条带里（800 宽、种子栏只到 x=446），层低看不出来。
	/// 本作宽屏把棋盘居中后，草坪右沿的灌木（第 0 丛 `(710,-20)`）和镜头右移都会伸进卡槽区，
	/// 于是「UI 被草盖」。按 UI 语义把整条卡槽抬到世界层之上，不再复刻那个会被自己场景盖住的层号。
	/// 代价：阳光 / 雾 / 植物僵尸溢出不再压卡槽（原版会盖），卡槽永远在上。
	///
	/// 设置页「画面」组的「卡槽栏使用世界层」（`GameplaySettings.is_card_slot_world_layer()`）会把
	/// `HudLayer` 调回 <see cref="LAYER_HUD_WORLD"/>，恢复原版「被阳光 / 雾 / 植物盖住」的表现；
	/// 4-10 雷雨黑幕的挖洞（`BattleHud.get_storm_blackout_rects()`）就是给这个形态留的兜底。
	/// </summary>
	public const int LAYER_HUD = 1;

	/// <summary>
	/// 卡槽栏的「世界层」形态（设置页「卡槽栏使用世界层」打开时 `HudLayer` 用这一层）。
	/// 原版 `CanvasLayerCardSlot` 就是 -1，垫在草坪 / 植物 / 僵尸 / 雾 / 阳光之下。
	///
	/// 不直接用 <see cref="LAYER_WORLD"/>(0)：Godot 只保证「比默认画布(0)小就垫在下面」，
	/// **同号 0 的 CanvasLayer 跟世界画布的先后是未定义行为**（同一层号谁在前不确定），
	/// 所以「被世界盖住」只有 -1 是稳定的。
	/// </summary>
	public const int LAYER_HUD_WORLD = -1;

	/// <summary>世界层：行实体 / 粒子 / 雾 / 阳光</summary>
	public const int LAYER_WORLD = 0;

	/// <summary>钱库 / 进度条 / 波次大字（原版 `RENDER_LAYER_COIN_BANK`）</summary>
	public const int LAYER_TOP_HUD = 9;

	/// <summary>手持物 / 暂停 / 结算（原版 `CursorObject` / `RENDER_LAYER_UI_TOP`）</summary>
	public const int LAYER_UI = 10;

	#endregion

	#region 行实体（lane * ROW_STEP + 行内偏移）

	/// <summary>每行的层级步长（原版按行绘制，行号越大越靠前）</summary>
	public const int ROW_STEP = 50;

	/// <summary>墓碑 / 钉耙 / 地面装饰：压在地面上、垫在植物下</summary>
	public const int ROW_GROUND = 5;

	/// <summary>格子高亮（拉霸 / 旋转类模式）</summary>
	public const int ROW_CELL_HIGHLIGHT = 9;

	/// <summary>植物</summary>
	public const int ROW_PLANT = 10;

	/// <summary>我是僵尸模式的脑子</summary>
	public const int ROW_BRAIN = 12;

	/// <summary>梯子 / 花瓶</summary>
	public const int ROW_LADDER = 20;

	/// <summary>僵尸</summary>
	public const int ROW_ZOMBIE = 30;

	/// <summary>坚果保龄球</summary>
	public const int ROW_BOWLING_NUT = 35;

	/// <summary>右侧灌木丛：压僵尸、让小推车</summary>
	public const int ROW_BUSH = 39;

	/// <summary>子弹 / 传送门：压小推车之外的整行</summary>
	public const int ROW_BULLET = 45;

	/// <summary>小推车：压子弹</summary>
	public const int ROW_MOWER = 46;

	/// <summary>伤害数字相对僵尸的偏移</summary>
	public const int ROW_DAMAGE_NUMBER = 2;

	/// <summary>观星模式残影相对格子的偏移</summary>
	public const int ROW_GHOST = 2;

	/// <summary>行实体层级：未落位（lane &lt; 0）时只留行内偏移</summary>
	public static int row(int lane, int offset)
	{
		return lane < 0 ? offset : lane * ROW_STEP + offset;
	}

	#endregion

	#region 世界层顶部（行实体之上、UI 之下）

	/// <summary>
	/// 屋顶右侧的树影 / 电线杆（Android TV 版 `Board::DrawCoverLayer()` 画在最后一行之后）：
	/// 压过全部行实体（最高 `ROW_MOWER` = 296），让给种子包 / 雾 / 阳光。
	/// </summary>
	public const int WORLD_COVER = 340;

	/// <summary>种子包 / 花瓶 / 拉霸零件：压过全部行实体</summary>
	/// <remarks>
	/// 内置调用已清空：掉在草坪上的免费种子包（种子雨 / 拉霸奖励 / 砸罐子）改挂
	/// `UILayer` 的 <see cref="UI_PACKET"/>（见 `BattleScreen.add_lawn_packet()`）。
	/// 常量留着给模组用，别再往世界层挂种子包 —— 世界层在雾（<see cref="WORLD_FOG"/>）之下，会被盖掉。
	/// </remarks>
	public const int WORLD_PACKET = 500;

	/// <summary>花瓶锤子：压过种子包、让给顶层层</summary>
	public const int WORLD_MALLET = 800;

	/// <summary>格子级悬停提示（贝格尔德剪刀）</summary>
	public const int WORLD_SELECT = 900;

	/// <summary>
	/// 世界顶层层（原版 `RENDER_LAYER_TOP`）：粒子 / 种植特效 / 僵王本体。
	/// 与 `TodParticle.DEFAULT_Z_INDEX` / `PlantingEffect.Z_INDEX` / `ZombieBossComponent.TOP_Z_INDEX` 同值。
	/// </summary>
	public const int WORLD_TOP = 1000;

	/// <summary>僵王技能粒子：压在僵王本体上</summary>
	public const int WORLD_BOSS_PARTICLES = 1010;

	/// <summary>僵王火球（历史值 250，保持不改语义）</summary>
	public const int WORLD_BOSS_BALL = 250;

	/// <summary>浓雾（原版 `RENDER_LAYER_FOG`）：盖住行实体 / 粒子，让给阳光</summary>
	public const int WORLD_FOG = 1100;

	/// <summary>阳光（原版 `Suns` 层）：盖住雾与实体</summary>
	public const int WORLD_SUN = 1200;

	/// <summary>
	/// 雷雨黑幕 / 雨（原版 `RENDER_ITEM_STORM` = `FOG, 0, 3`）：在雾之上、阳光之下。
	/// **必须显式设**：`StormWeather` 是 `Effects` 里 z=0 的 `Control`，不设就排到所有实体（10~296）
	/// 与雾（1100）下面，黑幕等于没盖。
	/// </summary>
	public const int WORLD_STORM = 1150;

	/// <summary>调试覆盖（碰撞箱 / 血量）：压住世界层一切，仍在 UI 层之下</summary>
	public const int WORLD_DEBUG = 1500;

	#endregion

	#region UI 层内（LAYER_UI 内部比较）

	/// <summary>戴夫（原版先画气泡、最后画角色，靠树序；这里给个起点）</summary>
	public const int UI_DAVE = 100;

	/// <summary>打僵尸命中 Pow（原版 `RENDER_LAYER_ABOVE_UI`）</summary>
	public const int UI_POW = 100;

	/// <summary>锤子光标：压 HUD、让手持物</summary>
	public const int UI_HAMMER = 110;

	/// <summary>房名横幅：压阳光、让手持物</summary>
	public const int UI_HOUSE_NAME = 110;

	/// <summary>
	/// 掉在草坪上的免费种子包（种子雨 / 拉霸奖励 / 砸罐子）。
	///
	/// 原版 `COIN_USABLE_SEED_PACKET` 走 `MakeRenderOrder(RENDER_LAYER_FOG, 0, 2)`：压雾 / 暴雨 /
	/// 全部行实体，让给钱库与光标。本作雾（<see cref="WORLD_FOG"/>）与雨（<see cref="WORLD_STORM"/>）
	/// 都在世界层，所以这类卡必须挂 UI 侧（`BattleScreen/UILayer/PacketLayer`）才盖不过去；
	/// 层内压在锤子 / 房名之上、手持物（<see cref="UI_HAND"/>）与钱币（<see cref="UI_COIN"/>）之下。
	/// </summary>
	public const int UI_PACKET = 115;

	/// <summary>跟手预览（手持物）</summary>
	public const int UI_HAND = 120;

	/// <summary>战利品 / 奖杯图标</summary>
	public const int UI_LOOT = 130;

	/// <summary>胜利后「僵尸吃掉了你的脑子」压暗层</summary>
	public const int UI_ZOMBIES_WON_FADE = 130;

	/// <summary>金币 / 银币 / 钻石</summary>
	public const int UI_COIN = 140;

	/// <summary>胜利奖杯 / 大字</summary>
	public const int UI_SPLASH = 140;

	/// <summary>白场</summary>
	public const int UI_FADE = 150;

	/// <summary>
	/// 铲子光标 / 打僵尸锤子（原版 `mCursorObject` 在 `Board::Draw()` 最末立即绘制）。
	/// 在金币 / 战利品 / 手持物之上（145 &gt; 140），仍让给白场（150）与结算面板（160）。
	/// 铲子光标挂在 `battle_hud.tscn` 的 `CursorLayer`(10)，与 `UILayer` 同层，所以这个值同样生效。
	/// </summary>
	public const int UI_CURSOR = 145;

	/// <summary>暂停 / 选卡 / 结算面板（原版 `RENDER_LAYER_UI_TOP`）</summary>
	public const int UI_OVERLAY = 160;

	#endregion

	/// <summary>Godot `CanvasItem.z_index` 合法下界</summary>
	public const int Z_MIN = -4096;

	/// <summary>Godot `CanvasItem.z_index` 合法上界</summary>
	public const int Z_MAX = 4096;

	/// <summary>夹到 Godot 合法区间（只作兜底，别把边界当层号用）</summary>
	public static int clamp(int z)
	{
		return Math.Clamp(z, Z_MIN, Z_MAX);
	}
}
