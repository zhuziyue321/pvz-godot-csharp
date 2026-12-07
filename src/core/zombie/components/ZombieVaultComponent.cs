using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 撑杆跳僵尸的「跑 → 撑杆跳过一株植物 → 掉杆走路」：`Zombie::UpdateZombiePolevaulter()`。
///
/// 三段口径（状态只有 `Zombie.State` 一份，本组件不另开布尔状态机）：
///   · PRE_VAULT：播 `run`，速度 0.66~0.68（数据表），攻击框 `Rect(-29, 0, 70, 115)`；
///     每帧找同行植物，重叠 ≥ 20 就起跳（原版 `FindPlantTarget(ATTACKTYPE_VAULT)`）；
///     掉头之后不跳（原版 `!mHasHead` 直接跳过整支）；每圈 0.16 / 0.67 脚下扬尘。
///   · IN_VAULT：播一次 `jump`（24 fps，原版 `PlayZombieReanim(..., 24.0f)`）。
///     **腾空期间 x 几乎不动**：原版 `aJumpDistance = mX - plantX - 80` 通常只有几个像素，
///     往前那 ~150px 是**动画自己**把身体带过去的（`body1` 从 +42 走到 -109），
///     所以逻辑坐标要等动画放完才补 `mPosX -= 150`（`LANDING_SNAP`）——
///     补完落点恒为「植物 x - 70」，正好越过那株植物、站在它左边。
///     0.2 / 0.4 处播 `grassstep` / `polevault`。
///     0.6~0.7 之间再找一次植物：高坚果 / 巨型坚果 → `bonk` + 撞墙星星 + 落回植物处、
///     下沉 30px 再落回行高（原版 `mPosY -= 30` + `HEIGHT_FALLING`），不再越过去。
///   · POST_VAULT：杆不再显示（`DropZombiePole()` 的粒子），攻击框收回普通值，改播 `walk`，
///     并按原版 `StartWalkAnim()` → `PickRandomSpeed()` 的默认分支重抽走速（0.23~0.37）。
///
/// 不在这里做：啃食（落地后由 `ZombieEatComponent` 接）、朝向、动画倍率（`Zombie` 统一）。
/// 未接：梯子（原版 PRE_VAULT 撞到梯子时改爬梯）、坚果保龄球关的超宽攻击框与「跳跃距离 0」
/// （该关场上没有植物，起跳判定永远不成立，差异记在 `docs/模块/僵尸.md`）。
///
/// 移植自 `src/core/zombie/components/zombie_vault_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieVaultComponent : Node
{
	/// <summary>
	/// 草坪格子宽（原版 `mX - plantX - 80` 里的 80）
	/// </summary>
	public const float CELL_WIDTH = 80.0f;

	/// <summary>
	/// 原版 `UpdateZombiePolevaulter()` 里跳跃动画放完时的 `mPosX -= 150`：
	/// 动画把身体往前送了 ~150px，逻辑坐标补同一量才不「跳完弹回去」。
	/// 起跳点在植物 x + 79 附近，所以落点 = 79 - 80 + 80 - 150 = 植物 x - 70。
	/// </summary>
	public const float LANDING_SNAP = 150.0f;

	/// <summary>
	/// 同行植物判定：与 `ZombieEatComponent` 同一个矩形重叠口径（植物占格问 `Plant.get_collision_rect()`）
	/// </summary>
	public const float MIN_OVERLAP = 20.0f;

	/// <summary>
	/// 音效（原版 `UpdateZombiePolevaulter()` 的定时事件）
	/// </summary>
	public const string GRASSSTEP_FOLEY = "res://pak/sounds/grassstep.ogg";

	public const string POLEVAULT_FOLEY = "res://pak/sounds/polevault.ogg";

	public const string BONK_FOLEY = "res://pak/sounds/bonk.ogg";

	/// <summary>
	/// 撑杆跳动画场景里拿不到时长时的兜底（秒）
	/// </summary>
	public const float JUMP_DURATION_FALLBACK = 1.0f;

	/// <summary>
	/// 原版高坚果 / 巨型坚果（阻挡撑杆跳：`aPlant-&gt;mSeedType == SEED_TALLNUT || SEED_GIANT_WALLNUT`）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> BLOCKER_IDS = new Godot.Collections.Array<StringName> { "pvz:tall_nut", "pvz:giant_wall_nut" };

	/// <summary>
	/// 原版判阻挡的动画窗口 `mAnimTime &gt; 0.6 &amp;&amp; &lt; 0.7`（归一化进度）
	/// </summary>
	public const float BLOCK_WINDOW_MIN = 0.6f;

	/// <summary>
	/// 撞击后整只往下沉多少像素（原版 `mPosY -= 30`，之后 `HEIGHT_FALLING` 每 tick 落 1px）
	/// </summary>
	public const float BLOCK_DROP_Y = 30.0f;

	/// <summary>
	/// 撞墙星星的出生点（原版 `AddTodParticle(aPlant-&gt;mX + 60, aPlant-&gt;mY - 20, ...)`）
	/// </summary>
	public static readonly Vector2 BLOCK_PARTICLE_OFFSET = new Vector2(60.0f, -20.0f);

	/// <summary>
	/// 跑步扬尘的两个时间点（原版 `ShouldTriggerTimedEvent(0.16f / 0.67f)`）
	/// </summary>
	public static readonly Godot.Collections.Array<float> DUST_PHASES = new Godot.Collections.Array<float> { 0.16f, 0.67f };

	/// <summary>
	/// 相位一次跨过半圈 = 重播 / 卡顿，这一圈不补（免得一次撒两把）
	/// </summary>
	public const float PHASE_MAX_STEP = 0.5f;

	private Zombie _zombie = null;

	/// <summary>
	/// 是否正在腾空（只记这一段插值，状态在 `Zombie.State.VAULT`）
	/// </summary>
	private bool _jumping = false;

	private float _start_x = 0.0f;

	/// <summary>
	/// 原版 `aJumpDistance`：腾空期间匀速走多少（通常只有几个像素，剩下的交给动画）
	/// </summary>
	private float _jump_distance = 0.0f;

	private float _duration = JUMP_DURATION_FALLBACK;

	private float _elapsed = 0.0f;

	private bool _played_grassstep = false;

	private bool _played_polevault = false;

	/// <summary>
	/// 0.6~0.7 的阻挡判定这一跳是否已经判过
	/// </summary>
	private bool _block_checked = false;

	/// <summary>
	/// 上一帧 `run` 动画的归一化进度（&lt; 0 = 还没接上这一圈）
	/// </summary>
	private float _last_run_phase = -1.0f;

	public void setup(Zombie host)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_vault_component.gd:67");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_vault_component.gd:71");
	}

	#region 起跳 / 落地

	public void _start_jump(Plant plant)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_vault_component.gd:96");
	}

	public void _advance_jump(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_vault_component.gd:110");
	}

	/// <summary>
	/// 撞上高坚果 / 巨型坚果：当场结束跳跃、落回植物位置（**不补 -150**）
	///
	/// 原版在 0.6~0.7 窗口里 `aJumpEnds = true` → `mPosX = aPlant-&gt;mX`、`mPosY -= 30`、
	/// `HEIGHT_FALLING`（每 tick 落 1px，落地动画由行走组件的 `_follow_row_y()` 接着做）。
	/// </summary>
	public void _land_on_blocker(Plant plant)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_vault_component.gd:138");
	}

	/// <summary>
	/// 动画时长 / 播放倍率 = 真实腾空秒数（原版 `mFrameCount / mAnimRate * 100` tick）
	/// </summary>
	public float _jump_duration()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_vault_component.gd:149");
	}

	#endregion

	#region 内部

	/// <summary>
	/// 起跳前跑动扬尘：原版每圈 0.16 / 0.67 两个时间点各撒一把（`PARTICLE_DUST_FOOT`）
	///
	/// 相位取「当前动画的播放位置 / 动画长度」，与啃食的咬合音同一套算法。
	/// </summary>
	public void _advance_run_dust()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_vault_component.gd:162");
	}

	/// <summary>
	/// 找同行、与起跳框重叠 ≥ 20 的植物（与 `ZombieEatComponent._find_prey()` 同一口径）
	///
	/// 原版走 `GetTopPlantAt(col, row, TOPPLANT_ONLY_NORMAL_POSITION)`：只认「正常位置」的最上层植物
	/// （花盆 / 睡莲 / 南瓜里的不算）。本作还没有植物叠放，等价于「第一个重叠的同行植物」。
	/// </summary>
	public Plant _find_target()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_vault_component.gd:195");
	}

	/// <summary>
	/// 原版 `Board::GetRectOverlap()`：只算横轴的交集（可为负，Y 不参与）
	/// </summary>
	public float _rect_overlap(Rect2 a, Rect2 b)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_vault_component.gd:214");
	}

	public void _play_foley(string path)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_vault_component.gd:219");
	}

	#endregion
}
