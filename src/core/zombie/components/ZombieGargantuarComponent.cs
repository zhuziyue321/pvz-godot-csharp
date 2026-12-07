using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 巨人僵尸 / 红眼巨人（原版 `ZOMBIE_GARGANTUAR` / `ZOMBIE_REDEYE_GARGANTUAR`，
/// `Zombie::UpdateZombieGargantuar()`）。
///
/// 两件事，按原版顺序判：
///   1. **砸击**：前方攻击框够到植物 → `anim_smash`（16fps、播一次停住）；
///      0.64 相位把**那一格全部植物**压扁（原版 `SquishAllInSquare()`），播完回走路；
///   2. **投小鬼**：还抱着小鬼、本体 &lt; 半血、离房子还有 400 px（`x - 360 &gt; 40`）→
///      `anim_throw`（24fps、播一次停住）；0.74 相位在 `x - 133` 生成小鬼（抛物线由
///      `ZombieImpComponent` 接），播完回走路。
///
/// 巨人不会啃：`_setup_behavior()` 里直接把 `eat_blocked` 固定为 true（原版 `CanTargetPlant()`
/// 不吃任何植物，只砸）。
///
/// 与原版的差异：`Board::ShakeBoard(0, 3)` 的震屏没接（本作没有相机震动层）。
///
/// 移植自 `src/core/zombie/components/zombie_gargantuar_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieGargantuarComponent : Node
{
	/// <summary>
	/// 原版 `ShouldTriggerTimedEvent(0.64f)`：砸击判定落在 smash 动画 64%
	/// </summary>
	public const float SMASH_PHASE = 0.64f;

	/// <summary>
	/// 原版 `ShouldTriggerTimedEvent(0.74f)`：投掷判定落在 throw 动画 74%
	/// </summary>
	public const float THROW_PHASE = 0.74f;

	/// <summary>
	/// 原版 `anim_smash` 的帧率（16fps、混 20 tick）
	/// </summary>
	public const float SMASH_FPS = 16.0f;

	/// <summary>
	/// 原版 `anim_throw` 的帧率（24fps、混 20 tick）
	/// </summary>
	public const float THROW_FPS = 24.0f;

	/// <summary>
	/// 原版 `GetRectOverlap(...) &gt;= 20` 才算够到植物
	/// </summary>
	public const float MIN_OVERLAP = 20.0f;

	/// <summary>
	/// 原版 `mPosX - 360` 的投掷距离门槛
	/// </summary>
	public const float THROW_DISTANCE_BASE = 360.0f;

	public const float THROW_MIN_DISTANCE = 40.0f;

	/// <summary>
	/// 小鬼出生点相对巨人的横向偏移（原版 `mPosX - 133`）
	/// </summary>
	public const float IMP_OFFSET_X = -133.0f;

	/// <summary>
	/// 小鬼被扔出时的初始海拔（原版 `mAltitude = 88`）
	/// </summary>
	public const float IMP_START_ALTITUDE = 88.0f;

	/// <summary>
	/// 被扔出的小鬼横向速度（原版 `mVelX = 3`，px/tick → 300 px/s）
	/// </summary>
	public const float IMP_THROW_SPEED = 300.0f;

	/// <summary>
	/// 扔出去后巨人身上要藏掉的部件（原版 `ReanimShowPrefix("Zombie_imp", HIDDEN)` 等）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> THROWN_HIDDEN_PREFIXES = new Godot.Collections.Array<StringName> { "Zombie_imp", "Zombie_gargantuar_whiterope" };

	public const string SOUND_SMASH = "res://pak/sounds/gargantuar_thump.ogg";

	public const string SOUND_THROW = "res://pak/sounds/imp.ogg";

	/// <summary>
	/// 原版砸钢地刺：巨人自己吃 20、钢地刺按 `SpikeRockTakeDamage()` 掉 50（450 血 = 9 下）
	/// </summary>
	public const int SPIKEROCK_SELF_DAMAGE = 20;

	public const int SPIKEROCK_DAMAGE = 50;

	/// <summary>
	/// 被魅惑的巨人砸僵尸：红眼 1000、普通 500（原版 `TakeDamage(1000, 0U)` / `500`）
	/// </summary>
	public const int RED_EYE_DAMAGE = 1000;

	public const int NORMAL_TARGET_DAMAGE = 500;

	public enum Phase
	{
		NORMAL,
		SMASHING,
		THROWING,
	}

	private Zombie _zombie = null;

	private Phase _phase = Phase.NORMAL;

	/// <summary>
	/// 还抱着小鬼（原版 `mHasObject`）
	/// </summary>
	private bool _has_object = true;

	private float _elapsed = 0.0f;

	private float _length = 0.0f;

	private bool _fired = false;

	private Plant _target = null;

	public void setup(Zombie host)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_gargantuar_component.gd:62");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_gargantuar_component.gd:66");
	}

	/// <summary>
	/// 走路中：先判投掷（原版在找植物之前），再判砸击
	///
	/// 被魅惑的巨人只砸僵尸、不砸植物（原版 `mMindControlled` 分支直接走 `FindZombieTarget()`）。
	/// </summary>
	public void _check_actions()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_gargantuar_component.gd:81");
	}

	public bool _can_throw()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_gargantuar_component.gd:96");
	}

	#region 砸击

	public void _begin_smash(Plant plant)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_gargantuar_component.gd:105");
	}

	public void _advance_smash(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_gargantuar_component.gd:116");
	}

	/// <summary>
	/// 砸击那一帧：原版是现场重找目标（前摇期间被铲掉 / 换种都按新目标算）
	///
	/// 两个原版特例：
	///   · 被魅惑的巨人砸同行的僵尸（`mMindControlled` → `FindZombieTarget()`，红眼 1000 / 普通 500）；
	///   · 砸到钢地刺：巨人自己吃 20，钢地刺按 `SpikeRockTakeDamage()` 掉 50、不整株消失（450 血 = 9 下）。
	/// </summary>
	public void _smash_current_cell()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_gargantuar_component.gd:130");
	}

	/// <summary>
	/// 被魅惑的巨人：砸同行僵尸（原版 `Zombie::UpdateGargantuar()` 的 `mMindControlled` 分支）
	/// </summary>
	public void _smash_zombie_target()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_gargantuar_component.gd:159");
	}

	/// <summary>
	/// 原版 `FindZombieTarget()`：同行、离得最近、横向重叠 ≥ 20 的僵尸（跳过自己和同类魅惑僵尸）
	/// </summary>
	public Zombie _find_zombie_target()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_gargantuar_component.gd:170");
	}

	/// <summary>
	/// 攻击框够得到的最上层植物（同行 + 横向重叠 ≥ 20）
	/// </summary>
	public Plant _find_plant()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_gargantuar_component.gd:191");
	}

	#endregion

	#region 投掷

	public void _begin_throw()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_gargantuar_component.gd:213");
	}

	public void _advance_throw(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_gargantuar_component.gd:223");
	}

	/// <summary>
	/// 0.74 相位：松开小鬼 → 隐掉抱着的部件 → 在 `x - 133` 生成一只抛物线小鬼
	/// </summary>
	public void _throw_imp()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_gargantuar_component.gd:233");
	}

	/// <summary>
	/// 原版投掷距离：`mPosX - 360`，夹在 40~140；屋顶再减 180、下限 -140
	/// </summary>
	public float _throw_distance()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_gargantuar_component.gd:249");
	}

	#endregion

	public void _finish_action()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_gargantuar_component.gd:263");
	}

	public void _play_sound(string path)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_gargantuar_component.gd:269");
	}

	/// <summary>
	/// 原版 `Board::GetRectOverlap()`：只算横轴交集
	/// </summary>
	public float _rect_overlap(Rect2 a, Rect2 b)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_gargantuar_component.gd:280");
	}
}
