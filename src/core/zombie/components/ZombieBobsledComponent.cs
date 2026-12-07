using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 雪橇车：照原版 `Zombie::UpdateZombieBobsled()` 的「滑 → 起跳下车 → 变普通僵尸」，
/// 外加冰道约束。
///
///   · 出场先滑 `mPhaseCounter = 500` tick（5 秒），期间车速固定 `mVelX = 0.6`、播 `push`；
///     这一段不啃植物（原版 `CheckIfPreyCaught()` 只认 `PHASE_ZOMBIE_NORMAL`）；
///   · 500 tick 到点 → `PHASE_BOBSLED_BOARDING`，播一次 `jump`（20fps），播完变成正常僵尸：
///     重抽走速、换 `walk`、恢复啃食；
///   · **冰道**：`mPosX + 10 &lt; mIceMinX` 时每 tick 吃 6 点（600/秒），离冰一秒就散架；
///     没冰时 `mIceMinX` 是 800，所以刚出场那 80px 不算脱轨。
///
/// 本作只做「一辆车 = 一只僵尸」的近似：原版 4 名队员是 4 只独立僵尸（`mFollowerZombieID`），
/// 下车后按站位各走各的；本作没有拆队 / 合队系统，下车后仍是一只（啃食按 1 张嘴算）。
/// 差异见 `docs/模块/关卡3-6~3-9.md` §4。
///
/// 移植自 `src/core/zombie/components/zombie_bobsled_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieBobsledComponent : Node
{
	/// <summary>
	/// 原版 `mPhaseCounter = 500`（100 tick/s）
	/// </summary>
	public const float SLIDE_SECONDS = 5.0f;

	/// <summary>
	/// 原版 `mVelX = 0.6`
	/// </summary>
	public const float SLIDE_SPEED = 0.6f;

	/// <summary>
	/// 下车跳跃的播放倍率（原版 `PlayZombieReanim("anim_jump", ..., 20, 20.0f)`）
	/// </summary>
	public const float BOARDING_ANIM_SPEED = (20.0f / 12.0f);

	/// <summary>
	/// 原版每 tick 的脱轨伤害（`TakeDamage(6, 8U)`）与逻辑帧率
	/// </summary>
	public const int OFF_ICE_DAMAGE_PER_TICK = 6;

	public const float TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// 动画拿不到时长时的兜底（秒）
	/// </summary>
	public const float BOARDING_FALLBACK = 0.6f;

	private Zombie _zombie = null;

	// 待核对：_map 的类型拿不准，暂用 Variant
	private Variant _map;

	/// <summary>
	/// 滑行剩余秒数
	/// </summary>
	private float _slide_left = SLIDE_SECONDS;

	/// <summary>
	/// 下车跳跃剩余秒数（&lt;= 0 且 `_dismounting` 才是没开始）
	/// </summary>
	private float _dismount_left = 0.0f;

	private bool _dismounting = false;

	/// <summary>
	/// 还没结算的脱轨伤害（原版每 tick 6 点，这里按秒攒够 1 点再扣）
	/// </summary>
	private float _off_ice_accum = 0.0f;

	/// <summary>
	/// 滑行段要等到 `_ready()` 播完默认 `walk` 之后再换 `push`，否则会被盖回去
	/// </summary>
	private bool _push_started = false;

	/// <summary>
	/// 滑行已经结束（下车只做一次；`_slide_left` 归零后会一直 &lt;= 0）
	/// </summary>
	private bool _slide_done = false;

	public void setup(Zombie host)
	{
		_zombie = host;
		if (host.definition == null || !host.definition.is_bobsled())
		{
			SetProcess(false);
			return;
		}
		// 滑行段不许啃（原版 `PHASE_ZOMBIE_NORMAL` 之外的相位不找猎物）
		host.set_eat_blocked(true);
		if (host.walk != null)
		{
			host.walk.set_speed(SLIDE_SPEED);
		}
	}

	/// <summary>
	/// 还坐在雪橇上（原版 `IsBobsledTeamWithSled()`：这种被小推车碾不能翻滚，雪橇一起炸飞）
	/// </summary>
	public bool has_sled()
	{
		return !_slide_done && !_dismounting;
	}

	public override void _Process(double delta)
	{
		if (_zombie == null || !GodotObject.IsInstanceValid(_zombie) || !_zombie.is_alive())
		{
			return;
		}
		if (_zombie.state == Zombie.State.DIE || _zombie.state == Zombie.State.MOWERED)
		{
			return;
		}
		if (!_push_started)
		{
			_push_started = true;
			_zombie.play_walk_as(ZombieDef.ROLE_PUSH, 0.0f);
		}
		_apply_off_ice_damage((float)delta);
		if (_zombie.state == Zombie.State.DIE)
		{
			return;
		}
		if (_dismounting)
		{
			_advance_dismount((float)delta);
			return;
		}
		if (_slide_done)
		{
			return;
		}
		_slide_left = Mathf.Max(_slide_left - (float)delta, 0.0f);
		if (_slide_left <= 0.0f)
		{
			_start_dismount();
		}
	}

	/// <summary>
	/// 下车跳：播一次 `jump`，播完接走路（原版 `PHASE_BOBSLED_BOARDING`）
	/// </summary>
	public void _start_dismount()
	{
		_slide_done = true;
		_dismounting = true;
		_zombie.set_eat_blocked(true);
		if (!_zombie.play_state(Zombie.ANIM_VAULT, false, false, BOARDING_ANIM_SPEED, 0.0f))
		{
			Log.Warn("Bobsled：没有 jump 动画，直接下车");
			_finish_dismount();
			return;
		}
		_dismount_left = _boarding_seconds();
	}

	public void _advance_dismount(float delta)
	{
		_dismount_left = Mathf.Max(_dismount_left - delta, 0.0f);
		if (_dismount_left <= 0.0f)
		{
			_finish_dismount();
		}
	}

	/// <summary>
	/// 下车完成：摘掉 `push`、重抽走速、恢复啃食（原版 `PickRandomSpeed()` + 普通僵尸相位）
	/// </summary>
	public void _finish_dismount()
	{
		if (!_dismounting)
		{
			return;
		}
		_dismounting = false;
		if (_zombie == null || !GodotObject.IsInstanceValid(_zombie) || !_zombie.is_alive())
		{
			return;
		}
		if (_zombie.walk != null)
		{
			_zombie.walk.roll_default_speed();
		}
		_zombie.set_eat_blocked(false);
		_zombie.play_walk(0.0f);
	}

	/// <summary>
	/// 跳跃动画的真实秒数（按播放倍率折算）
	/// </summary>
	public float _boarding_seconds()
	{
		var animator = _zombie.animator as ZombieAnimator;
		if (animator == null)
		{
			return BOARDING_FALLBACK;
		}
		float length = animator.get_current_animation_length();
		if (length <= 0.0f)
		{
			return BOARDING_FALLBACK;
		}
		return Mathf.Max(length / BOARDING_ANIM_SPEED, 0.1f);
	}

	/// <summary>
	/// 原版 `UpdateZombieBobsled()`：`mPosX + 10 &lt; mIceMinX` 就按 tick 扣血
	/// </summary>
	public void _apply_off_ice_damage(float delta)
	{
		Variant map = _resolve_map();
		if (map.VariantType == Variant.Type.Nil)
		{
			return;
		}
		GodotObject map_obj = map.AsGodotObject();
		if (map_obj.Call("has_ice_at", _zombie.lane, _zombie.Position.X).AsBool())
		{
			_off_ice_accum = 0.0f;
			return;
		}
		_off_ice_accum += (float)OFF_ICE_DAMAGE_PER_TICK * TICKS_PER_SECOND * delta;
		int whole = (int)_off_ice_accum;
		if (whole <= 0)
		{
			return;
		}
		_off_ice_accum -= (float)whole;
		_zombie.take_body_damage(whole);
	}

	// 待核对：返回类型拿不准，暂用 Variant
	public Variant _resolve_map()
	{
		if (_map.VariantType != Variant.Type.Nil)
		{
			var cached = _map.AsGodotObject();
			if (GodotObject.IsInstanceValid(cached))
			{
				return _map;
			}
		}
		Node lawn = _zombie.GetParent();
		Node candidate = lawn?.GetParent();
		_map = candidate != null && candidate.GetType().Name == "BattleMap" ? candidate : default;
		return _map;
	}
}
