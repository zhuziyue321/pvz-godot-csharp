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
///   · 「哪一拍该走 / 该举手」读的是**全场共用的全局拍**（`Zombie.get_dance_beat()`，原版
///     `GetDancerFrame()` 读 `mBoard->mMainCounter`），所以伴舞一出土就落在老大那一拍上；
///   · 全组停 / 走由 [ZombieDancerComponent] 统一发 `set_motion_hold()`。
///
/// 移植自 `src/core/zombie/components/zombie_backup_dancer_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieBackupDancerComponent : Node, IZombieBackupDancer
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

	private IZombieBackupDancerHost _zombie = null;

	private IZombieBattle _leader = null;

	private ZombieDancerComponent _leader_dancer = null;

	private bool _walking = false;

	public void setup(IZombieBackupDancerHost host)
	{
		_zombie = host;
	}

	/// <summary>
	/// 自己的老大（舞王）；被策反 / 老大死了以后是 null
	/// </summary>
	public IZombieBattle get_leader()
	{
		if (_leader == null || !GodotObject.IsInstanceValid(_leader.get_host_node()) || !_leader.is_alive())
		{
			return null;
		}
		return _leader;
	}

	/// <summary>
	/// 舞王在 `SummonBackupDancers()` 里建完立刻调：接老大、从地里升
	/// </summary>
	public void attach_leader(IZombieBattle leader, ZombieDancerComponent leader_dancer)
	{
		_leader = leader;
		_leader_dancer = leader_dancer;
		if (_zombie == null || !_zombie.is_alive() || _zombie.is_rising())
		{
			return;
		}
		// 伴舞原版是 `TodAnimateCurve(150, 0, mPhaseCounter, -200, 0, LINEAR)`：1.5 秒全程匀速，
		// 不像墓碑僵尸那样先埋 1 秒（`hold_underground = false`）
		_zombie.rise_from_grave(_zombie.Position, 0.0f, false);
		// 原版升起时 `SetAnimRate(0)`：冻在 `anim_armraise` 第 0 帧
		_zombie.pose_rise_armraise();
		Node parent = _zombie.get_host_node().GetParent();
		if (parent != null)
		{
			ZombieParticles.dancer_rise(parent, _zombie.Position + RISE_PARTICLE_OFFSET,
				_zombie.get_host_node().ZIndex);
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
		if (_leader_dancer != null)
		{
			_leader_dancer.forget_backup(_zombie.get_host_node());
		}
		_leader = null;
		_leader_dancer = null;
	}

	/// <summary>
	/// 伴舞现在是不是在走步段（舞王组判定用）
	/// </summary>
	public bool get_is_walking()
	{
		return !is_rising() && _walking;
	}

	/// <summary>
	/// 从地里往上爬这一拍不啃（原版 `CheckIfPreyCaught()` 挡掉的 `DANCER_RISING`）
	/// </summary>
	public bool blocks_eating()
	{
		return is_rising();
	}

	public override void _Process(double delta)
	{
		if (_zombie == null || !_zombie.is_alive())
		{
			return;
		}
		if (_zombie.is_mowered() || _zombie.is_dying())
		{
			return;
		}
		// 还在升：`Zombie._process()` 推高度，这里等
		if (_zombie.is_rising())
		{
			return;
		}
		// 原版 `Zombie::Update()` 在 `IsImmobilizied()` 时整段不调 `UpdateActions()`
		if (_zombie.is_frozen() || _zombie.is_buttered())
		{
			return;
		}
		// 正在啃植物：动作交给 EAT，吃完再跟舞王
		if (_zombie.is_eating())
		{
			return;
		}
		IZombieBattle leader = get_leader();
		if (leader != null)
		{
			_follow_leader(leader);
		}
		else
		{
			_advance_own_dance();
		}
	}

	/// <summary>
	/// 跟舞王：动作 / 停走都抄老大这一拍
	/// </summary>
	public void _follow_leader(IZombieBattle leader)
	{
		bool walking = _leader_dancer != null && _leader_dancer.get_is_walking();
		// 原版 `ZombieNotWalking()`：老大被定身 / 正在啃、或任意一只伴舞不在走 → 全组站住
		if (walking && _leader_dancer != null && _leader_dancer.group_blocked())
		{
			walking = false;
		}
		_walking = walking;
		_sync_animation(walking);
		_zombie.set_motion_hold(!walking);
	}

	public void _sync_animation(bool walking)
	{
		if (_zombie.get_anim_state() == null)
		{
			return;
		}
		StringName wanted = walking ? Zombie.ANIM_WALK : Zombie.ANIM_ARMRAISE;
		if (_zombie.get_anim_state().get_current_state() == wanted)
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
	/// 老大死了：自己按 4.6 秒一圈跳（原版同样读全局拍，不从老大倒下那一刻重跳）
	/// </summary>
	public void _advance_own_dance()
	{
		float t = Mathf.PosMod(Zombie.get_dance_beat(), DANCE_CYCLE_SECONDS);
		int frame = (int)Mathf.Floor(t / DANCE_FRAME_SECONDS);
		bool walking = frame <= WALK_LAST_FRAME || frame > RAISE_LAST_FRAME;
		_walking = walking;
		_sync_animation(walking);
		_zombie.set_motion_hold(!walking);
	}
}
