using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 坚果保龄球里滚出去的那颗坚果（原版 `Plant` 的 `WALLNUT_BOWLING` 分支）。
///
/// 行为照 `../stabledecompile-master/Lawn/Plant.cpp` 的 `Plant::UpdateBowling()`：
///   · 刚放出时是 `STATE_NOTREADY`：**只在点击的那一行里直线向右滚**（约 240 px/s），y 不动；
///   · 撞到僵尸之后才切成 `STATE_BOWLING_UP/DOWN`，一边向右一边以约 200 px/s 往相邻行走（斜前方）；
///   · 换行途中每到一个行的中心线做一次判定：命中该行僵尸 → 扣血 / 爆炸，然后**反向弹到相邻行**；
///   · 走到第 0 / 4 行边界会自己弹回来，不会跑出草坪；
///   · 飞出棋盘右沿就消失。
///
/// 伤害口径（原版 `FindTargetZombie()` 分支）：
///   · 有铁网门（且已经在换行）→ 直接 1800（穿过门打死本体）；
///   · 有头盔 → 只扣头盔 900（铁桶要撞两次掉桶、第三次才死）；
///   · 都没有 → 本体 1800。
/// 爆炸坚果（红坚果）第一次碰到僵尸就原地爆，3 行内 90 半径的僵尸各吃 1800。
/// 巨型坚果（坚果保龄球2）2 倍体型 2 倍速、撞谁都是 1800 一次碾过去（`take_bowling_crush()`），
/// 而且**不换行**，一直沿本行滚到右沿。
///
/// 命中掉钱（原版 `mLaunchCounter`，只有普通坚果）：第 2 次 1 银、第 3 次 2 银、
/// 第 4 次 3 银、第 5 次起 1 金；第 5 次同时给「五颗星」成就。
///
/// 表现：本体用 `Wallnut` 的 idle 动画（原版滚动靠 `_ground` 影子轨道表现，本作没有
/// 单独的滚动动画，先让坚果保持 idle 平移，差异记在 `docs/模块/坚果保龄球.md`）。
///
/// 移植自 `src/core/plant/bowling_nut.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BowlingNut : Node2D
{
	/// <summary>
	/// 一颗坚果结束（飞出棋盘 / 爆炸）；管理器据此摘掉引用
	/// </summary>
	[Signal]
	public delegate void finishedEventHandler(BowlingNut nut);

	/// <summary>
	/// 水平滚动速度（px/s；原版由 `_ground` 轨道速度 × 动画速率折算，约 200~300）
	/// </summary>
	public const float ROLL_SPEED = 240.0f;

	/// <summary>
	/// 上下换行速度（px/s；原版每 tick 2 px = 200 px/s）
	/// </summary>
	public const float LANE_SPEED = 200.0f;

	/// <summary>
	/// 单次物理子步的最大位移：防止低帧率直接跨过一行中心
	/// </summary>
	public const float MAX_STEP = 2.0f;

	/// <summary>
	/// 命中判定框（相对坚果原点 = 格子左上；覆盖格子中间那一块）
	/// </summary>
	public static readonly Rect2 ATTACK_RECT = new Rect2(5.0f, 20.0f, 70.0f, 80.0f);

	/// <summary>
	/// 爆炸半径 / 行范围 / 伤害（原版 `KillAllZombiesInRadius(..., 90, 1, ...)`）
	/// </summary>
	public const float EXPLOSION_RADIUS = 90.0f;

	public const int EXPLOSION_ROW_RANGE = 1;

	public const int EXPLOSION_DAMAGE = 1800;

	/// <summary>
	/// 爆炸贴图与音效
	/// </summary>
	public const string EXPLOSION_TEXTURE = "res://pak/images/ExplosionPowie.png";

	public const string EXPLOSION_SOUND = "res://pak/sounds/cherrybomb.ogg";

	public const string LAUNCH_SOUND = "res://pak/sounds/bowling.ogg";

	public const string IMPACT_SOUND = "res://pak/sounds/bowlingimpact.ogg";

	/// <summary>
	/// 巨型坚果（原版 `SEED_GIANT_WALLNUT`）：2 倍体型 + 2 倍速度，判定框跟着放大左移
	/// </summary>
	public static readonly StringName GIANT_PLANT = "pvz:giant_wall_nut";

	public const float GIANT_SCALE = 2.0f;

	/// <summary>
	/// 原版 `Plant::Draw()` 的巨型坚果偏移 `-(42.7 + 33.3), -64`
	/// </summary>
	public static readonly Vector2 GIANT_OFFSET = new Vector2(-76.0f, -64.0f);

	/// <summary>
	/// 判定框：普通坚果 (5,20,70,80) ×2 再套 -76/-64 的落点
	/// </summary>
	public static readonly Rect2 GIANT_ATTACK_RECT = new Rect2(-66.0f, -24.0f, 140.0f, 160.0f);

	public const float GIANT_SPEED_SCALE = 2.0f;

	/// <summary>
	/// 巨型坚果飞出棋盘时多给的余量（原版 `mWidth * (scale - 1)`）
	/// </summary>
	public const float GIANT_EDGE_EXTRA = 70.0f;

	/// <summary>
	/// 命中掉钱的金 / 银（原版 `COIN_SILVER` / `COIN_GOLD`）
	/// </summary>
	public static readonly StringName COIN_SILVER = "silver";

	public static readonly StringName COIN_GOLD = "gold";

	/// <summary>
	/// 「五颗星」成就（原版 `AchievementId::RollSomeHeads`，`AchievementsDefs.ENTRIES` 第 9 条）
	/// </summary>
	public const int ACHIEVEMENT_ROLL_SOME_HEADS = 8;

	/// <summary>
	/// 当前所在行（0 起）
	/// </summary>
	public int lane = 0;

	/// <summary>
	/// 是不是爆炸坚果
	/// </summary>
	public bool explosive = false;

	/// <summary>
	/// 是不是巨型坚果
	/// </summary>
	public bool giant = false;

	private Node _manager = null;

	private int _max_lane = 4;

	/// <summary>
	/// 1 = 正在向下换行，-1 = 向上，0 = 还没碰到僵尸（贴在本行直线滚）
	/// </summary>
	private int _dir = 0;

	private bool _running = false;

	private PlantAnimator _animator = null;

	/// <summary>
	/// 命中掉钱的回调（`BowlingMode` 给，币挂在战斗场景的 UI 层）
	/// </summary>
	private Callable _drop_coin = default;

	/// <summary>
	/// 这一关掉不掉钱（原版 `!IsFirstTimeAdventureMode() || level &gt; 10`）
	/// </summary>
	private bool _coin_rewards = false;

	/// <summary>
	/// 这颗坚果撞到的僵尸数（原版 `mLaunchCounter`）
	/// </summary>
	private int _hit_count = 0;

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/bowling_nut.gd:83");
	}

	/// <summary>
	/// 装配：管理器 + 用的植物卡 + 起始行；调用前节点必须已经在树里
	///
	/// [param drop_coin] 命中掉钱时回调 `(kind: StringName, board_pos: Vector2)`，可不传；
	/// [param coin_rewards] 这一关掉不掉钱（1-5 首通不掉，重打 / 迷你游戏掉）。
	/// </summary>
	public bool setup(Node manager, StringName plant_id, int start_lane, Callable drop_coin = default, bool coin_rewards = false)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/bowling_nut.gd:91");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/bowling_nut.gd:123");
	}

	public void _step(float dt)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/bowling_nut.gd:133");
	}

	/// <summary>
	/// 直线滚阶段：每一步都看一眼本行。
	/// 原版 `UpdateBowling()` 每 tick 都在行中心做 `FindTargetZombie(mRow)`，
	/// 坚果还没换行时「行中心」就是它自己那一行，等价于逐步判定。
	/// </summary>
	public void _check_straight_hit()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/bowling_nut.gd:158");
	}

	/// <summary>
	/// 到达一行中心线：判定命中 → 扣血 / 爆炸；再决定下一次往哪一行走。
	/// 原版 `Plant::UpdateBowling()` 末尾的 `aNewState`：
	///   · 0 / 4 行固定往场内弹；
	///   · 还在走的时候撞到僵尸 → **一律反向**（来回弹）；
	///   · 只有直线滚阶段的第一次命中才 `Rand(2)` 随机上/下；
	///   · 巨型坚果整条不换行（而是 `mSeedType != SEED_GIANT_WALLNUT` 才判）。
	/// </summary>
	public void _on_lane_center()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/bowling_nut.gd:170");
	}

	/// <summary>
	/// 撞到一只僵尸：爆炸坚果原地炸，其余按普通 / 巨型两套伤害口径打
	/// </summary>
	public void _hit(Zombie target)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/bowling_nut.gd:182");
	}

	/// <summary>
	/// 命中之后定方向（原版 `aNewState`）
	/// </summary>
	public void _turn_after_hit()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/bowling_nut.gd:196");
	}

	/// <summary>
	/// 命中掉钱（原版 `Plant::UpdateBowling()` 的 `mLaunchCounter` 分支）
	///
	/// 只有普通坚果计数；爆炸坚果 / 巨型坚果原版也不进这一段。
	/// </summary>
	public void _reward_hit()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/bowling_nut.gd:216");
	}

	public void _drop_coin_at(StringName kind, Vector2 board_pos)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/bowling_nut.gd:237");
	}

	/// <summary>
	/// 「五颗星」成就（原版第 5 次命中时 `GiveAchievement(RollSomeHeads)`）
	/// </summary>
	public void _give_roll_some_heads()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/bowling_nut.gd:243");
	}

	/// <summary>
	/// 找当前行里最靠前（x 最小）的可命中僵尸
	/// </summary>
	public Zombie _find_target_zombie()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/bowling_nut.gd:253");
	}

	/// <summary>
	/// 爆炸：当前行 ±1 行、90 半径内所有僵尸吃 1800，播贴图 + 音效后消失
	/// </summary>
	public void _explode()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/bowling_nut.gd:274");
	}

	public void _spawn_explosion_flash(Vector2 center)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/bowling_nut.gd:290");
	}

	public void _finish()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/bowling_nut.gd:311");
	}

	public float _lane_center_y(int index)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/bowling_nut.gd:320");
	}

	/// <summary>
	/// 当前滚动速度（巨型坚果 ×2，原版 `aSpeed *= 2`）
	/// </summary>
	public float _roll_speed()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/bowling_nut.gd:327");
	}

	/// <summary>
	/// 当前命中判定框（相对坚果原点）
	/// </summary>
	public Rect2 _attack_rect()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/bowling_nut.gd:332");
	}

	public void _play_sound(string path)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/bowling_nut.gd:336");
	}

	/// <summary>
	/// 矩形重叠量（原版 `Board::GetRectOverlap()`：只算横轴，可为负，Y 不参与）
	/// </summary>
	public static float _rect_overlap(Rect2 a, Rect2 b)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/bowling_nut.gd:343");
	}

	/// <summary>
	/// 圆 × 矩形（原版 `GetCircleRectOverlap()`）
	/// </summary>
	public static bool _circle_rect_overlap(Vector2 center, float radius, Rect2 rect)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/bowling_nut.gd:349");
	}
}
