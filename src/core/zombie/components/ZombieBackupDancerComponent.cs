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
		_zombie = host;
	}

	/// <summary>
	/// 舞王在 `SummonBackupDancers()` 里建完立刻调：接老大、从地里升
	/// </summary>
	public void attach_leader(Zombie leader)
	{
		_leader = leader;
		if (_zombie == null || !_zombie.is_alive() || _zombie.is_rising())
		{
			return;
		}
		// 伴舞原版是 `TodAnimateCurve(150, 0, mPhaseCounter, -200, 0, LINEAR)`：1.5 秒全程匀速，
		// 不像墓碑僵尸那样先埋 1 秒（`hold_underground = false`）
		_zombie.rise_from_grave(_zombie.Position, 0.0f, false);
		// 原版升起时 `SetAnimRate(0)`：冻在 `anim_armraise` 第 0 帧
		_zombie.state = Zombie.State.RISE;
		_zombie.play_state(Zombie.ANIM_ARMRAISE, false, true, 0.0f, 0.0f);
		Node parent = _zombie.GetParent();
		if (parent != null)
		{
			ZombieParticles.dancer_rise(parent, _zombie.Position + RISE_PARTICLE_OFFSET,
				_zombie.ZIndex);
		}
	}

	public bool is_rising()
	{
		return _zombie != null && _zombie.is_alive() && _zombie.is_rising();
	}

	/// <summary>
	/// 被迷糊菇策反：从舞王的 follower 槽里摘掉自己（原版 `StartMindControlled()` 清
	/// `mRelatedZombieID` + 舞王数组里的这一格），之后按自己的 4.6 秒循环跳
	/// </summary>
	public void detach_leader()
	{
		if (_leader != null && GodotObject.IsInstanceValid(_leader) && _leader.dancer != null)
		{
			_leader.dancer.forget_backup(_zombie);
		}
		_leader = null;
	}

	/// <summary>
	/// 伴舞现在是不是在走步段（舞王组判定用）
	/// </summary>
	public bool get_is_walking()
	{
		return !is_rising() && _walking;
	}

	public override void _Process(double delta)
	{
		if (_zombie == null || !_zombie.is_alive())
		{
			return;
		}
		if (_zombie.state == Zombie.State.MOWERED || _zombie.state == Zombie.State.DIE)
		{
			return;
		}
		// 还在升：`Zombie._process()` 推高度，这里等
		if (_zombie.is_rising())
		{
			return;
		}
		// 正在啃植物：动作交给 EAT，吃完再跟舞王
		if (_zombie.is_eating())
		{
			return;
		}
		if (_leader != null && GodotObject.IsInstanceValid(_leader) && _leader.is_alive())
		{
			_follow_leader();
		}
		else
		{
			_advance_own_dance((float)delta);
		}
	}

	/// <summary>
	/// 跟舞王：动作 / 停走都抄老大这一拍
	/// </summary>
	public void _follow_leader()
	{
		bool walking = _leader.dancer != null && _leader.dancer.get_is_walking();
		_walking = walking;
		_sync_animation(walking);
		_zombie.set_motion_hold(!walking);
	}

	public void _sync_animation(bool walking)
	{
		if (_zombie.anim_state == null)
		{
			return;
		}
		StringName wanted = walking ? Zombie.ANIM_WALK : Zombie.ANIM_ARMRAISE;
		if (_zombie.anim_state.get_current_state() == wanted)
		{
			return;
		}
		if (walking)
		{
			_zombie.play_dance_walk();
		}
		else
		{
			_zombie.play_dance_raise();
		}
	}

	/// <summary>
	/// 老大死了：自己按 4.6 秒一圈跳
	/// </summary>
	public void _advance_own_dance(float delta)
	{
		_dance_time += delta;
		int frame = (int)Mathf.Floor(Mathf.PosMod(_dance_time, DANCE_CYCLE_SECONDS) / DANCE_FRAME_SECONDS);
		bool walking = frame <= WALK_LAST_FRAME || frame > RAISE_LAST_FRAME;
		_walking = walking;
		_sync_animation(walking);
		_zombie.set_motion_hold(!walking);
	}
}
