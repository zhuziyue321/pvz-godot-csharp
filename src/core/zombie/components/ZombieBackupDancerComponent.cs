using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 伴舞僵尸：原版 `Zombie::SummonBackupDancer()` / `UpdateZombieBackupDancer()`。
///
///   · 升起复用 `Zombie.rise_from_grave()`（原版 `mAltitude` 从 -200 到 0，1.5 秒），
///     升起时冻在 `anim_armraise` 第 0 帧（原版 `SetAnimRate(0)`），并撒土 + `gravestone_rumble`；
///   · 升出来后始终跟舞王同步：舞王走步段就 `walk` + 前进，舞王举手段 / 指天 / 定格就
///     `armraise` + 站住；舞王死了就自己按同样的 4.6 秒循环跳；
///   · 全组停 / 走由 [ZombieDancerComponent] 统一发 `set_motion_hold()`。
///
/// 移植自 `src/core/zombie/components/zombie_backup_dancer_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieBackupDancerComponent : Node
{
	public const float RISE_SECONDS = 1.5f;

	/// <summary>
	/// 原版 `PARTICLE_DANCER_RISE` 的出生点：`mPosX + 60, mPosY + 110`
	/// </summary>
	public static readonly Vector2 RISE_PARTICLE_OFFSET = new Vector2(60.0f, 110.0f);

	/// <summary>
	/// 舞王死了以后自己的循环，与舞王同口径（23 帧 × 0.2 秒）
	/// </summary>
	public const float DANCE_FRAME_SECONDS = 0.2f;

	public const int DANCE_FRAMES = 23;

	public const float DANCE_CYCLE_SECONDS = (DANCE_FRAME_SECONDS * DANCE_FRAMES);

	public const int WALK_LAST_FRAME = 11;

	public const int RAISE_LAST_FRAME = 21;

	private Zombie _zombie = null;

	private Zombie _leader = null;

	private bool _walking = false;

	private float _dance_time = 0.0f;

	public void setup(Zombie host)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_backup_dancer_component.gd:27");
	}

	/// <summary>
	/// 舞王在 `SummonBackupDancers()` 里建完立刻调：接老大、从地里升
	/// </summary>
	public void attach_leader(Zombie leader)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_backup_dancer_component.gd:32");
	}

	public bool is_rising()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_backup_dancer_component.gd:46");
	}

	/// <summary>
	/// 伴舞现在是不是在走步段（舞王组判定用）
	/// </summary>
	public bool get_is_walking()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_backup_dancer_component.gd:51");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_backup_dancer_component.gd:55");
	}

	/// <summary>
	/// 跟舞王：动作 / 停走都抄老大这一拍
	/// </summary>
	public void _follow_leader()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_backup_dancer_component.gd:73");
	}

	public void _sync_animation(bool walking)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_backup_dancer_component.gd:80");
	}

	/// <summary>
	/// 老大死了：自己按 4.6 秒一圈跳
	/// </summary>
	public void _advance_own_dance(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_backup_dancer_component.gd:93");
	}
}
