using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冰车：照原版 `Zombie::UpdateZamboni()` + `CheckForZombieStep()` → `CheckSquish(ATTACKTYPE_DRIVE_OVER)`。
///
/// 三件事：
///   · **车速**：`mVelX = TodAnimateCurveFloat(700, 300, mPosX, 0.25, 0.05)`（只在 `mPosX &gt; 400` 生效），
///     越靠近屋子开得越慢。冰车 reanim 没有 `_ground` 轨道，行走组件正好退回「每 tick 走满
///     `mVelX`」那一支，改速度就是改世界速度；
///   · **碾压**：攻击框 `Rect(10, -13, 133, 140)` 与同行植物横向重叠 ≥ 20、且不是地刺，
///     就当场碾死（原版 `SquishAllInSquare()`）继续开，不减速、不停车；
///   · **冰道**：车头 `x + 118`（下限 25）写进本行的 `mIceMinX`，冰计时器顶回 3000 tick。
///
/// 不在这里做：地刺扎破轮胎（`mFlatTires` + `anim_wheelie*`）、死亡爆炸的烟雾 / 轮胎粒子
/// （原版 `ZamboniDeath()`），差异见 `docs/模块/关卡3-6~3-9.md` §4。
///
/// 移植自 `src/core/zombie/components/zombie_zamboni_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieZamboniComponent : Node
{
	/// <summary>
	/// 原版 `SquishAllInSquare()` 是「直接杀死」，本作用一发超量碾压伤害走同一条伤害管线
	/// （地刺 / 南瓜这类护甲也一炮清掉，和原版「碾过去就是没了」等价）
	/// </summary>
	public const int SQUISH_DAMAGE = 99999;

	/// <summary>
	/// 原版 `CheckSquish()`：横向重叠 ≥ 20 才算压到
	/// </summary>
	public const float MIN_OVERLAP = 20.0f;

	/// <summary>
	/// 原版 `UpdateZamboni()` 的速度曲线端点与区间
	/// </summary>
	public const float SPEED_FAST_X = 700.0f;

	public const float SPEED_SLOW_X = 300.0f;

	public const float SPEED_FAST = 0.25f;

	public const float SPEED_SLOW = 0.05f;

	/// <summary>
	/// 曲线只在 `mPosX &gt; 400` 时重算，进 400 之内保持最后算出的 0.05
	/// </summary>
	public const float SPEED_CURVE_LIMIT_X = 400.0f;

	/// <summary>
	/// 冰道：车头前 118px 起铺，最左到 25（原版 `UpdateZamboni()`）
	/// </summary>
	public const float ICE_AHEAD_X = 118.0f;

	public const float ICE_MIN_X = 25.0f;

	/// <summary>
	/// 原版 `ZamboniDeath()`：爆胎后 `mPhaseCounter = 280` tick（2.8 秒）再进 `ZOMBIE_DYING`
	/// </summary>
	public const float FLAT_DEATH_SECONDS = 2.8f;

	private Zombie _zombie = null;

	// 待核对：_map 的类型拿不准，暂用 Variant
	private Variant _map;

	/// <summary>
	/// 轮胎已被地刺扎破（原版 `mFlatTires`）：车停死、不再铺冰 / 碾压，2.8 秒后倒地
	/// </summary>
	private bool _flat = false;

	private float _flat_left = 0.0f;

	public void setup(Zombie host)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zamboni_component.gd:41");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zamboni_component.gd:50");
	}

	/// <summary>
	/// 地刺扎破轮胎（原版 `ZamboniDeath()`：`mVelX = 0`、`mFlatTires = true`、
	/// 播 `anim_wheelie`、`mPhaseCounter = 280` tick 后倒地；之后再挨地刺也只会原地哼）
	///
	/// 近似：本作冰车 reanim 没有 `wheelie` 轨道，这里只把车停死 + 藏车轮贴图，
	/// 2.8 秒后走普通倒地（轮胎粒子也省）。
	/// </summary>
	public void on_spike_hit()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zamboni_component.gd:71");
	}

	/// <summary>
	/// 原版 `UpdateZamboni()` 的车速曲线：700 → 0.25、300 → 0.05，线性
	/// </summary>
	public void _apply_speed_curve()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zamboni_component.gd:82");
	}

	/// <summary>
	/// 车头铺冰：只在陆地行生效（水道行冰车进不去，`can_enter_pool` 已经排掉）
	/// </summary>
	public void _lay_ice()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zamboni_component.gd:90");
	}

	/// <summary>
	/// 碾过同行植物：重叠 ≥ 20 就整格碾死（原版 `SquishAllInSquare()` 会连带压掉同格叠种）
	/// </summary>
	public void _crush_plants()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zamboni_component.gd:98");
	}

	/// <summary>
	/// 从僵尸的父层（`Lawn`）往上取地图；取不到就每帧重试
	/// </summary>
	// 待核对：返回类型拿不准，暂用 Variant
	public Variant _resolve_map()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zamboni_component.gd:118");
	}

	/// <summary>
	/// 原版 `Board::GetRectOverlap()`：只算横轴交集
	/// </summary>
	public float _rect_overlap(Rect2 a, Rect2 b)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zamboni_component.gd:127");
	}
}
