using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 投石车僵尸（原版 `ZOMBIE_CATAPULT`，`Zombie::UpdateZombieCatapult()`）。
///
/// 车停在 `x &lt;= 650` 后不再前进，往**最靠左的目标植物**扔篮球：
///   `anim_shoot`（24fps、播一次停住）→ 0.545 相位出手 → 播完扣 1 发、切 `anim_idle`（12fps）；
///   每 300 tick（3 秒）一轮，20 发打完 / 没有目标就切回 `anim_walk` 继续走。
///
/// 出手点 / 弹道 / 命中都交出去：本组件只把「哪只僵尸、哪株植物」交给
/// `Zombie.catapult_fire_service`（`BattleManager.catapult_fire()`），篮球实体归子弹层。
///
/// 车上的 5 颗可见篮球：原版在剩余 4/3/2/1 发时依次藏 `Zombie_catapult_basketball`
/// 到 `basketball4`；这里同样按剩余发数藏。
///
/// 移植自 `src/core/zombie/components/zombie_catapult_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieCatapultComponent : Node
{
	/// <summary>
	/// 原版 `mPosX &lt;= 650` 才停
	/// </summary>
	public const float SHOOT_RANGE_X = 650.0f;

	/// <summary>
	/// 原版 `mSummonCounter = 20`：一共 20 发
	/// </summary>
	public const int AMMO = 20;

	/// <summary>
	/// 原版 `mPhaseCounter = 300`（tick）：出手到下一轮的总间隔
	/// </summary>
	public const float SHOT_CYCLE_TICKS = 300.0f;

	/// <summary>
	/// 原版 `ShouldTriggerTimedEvent(0.545f)`：出手落在 shoot 动画 54.5% 处
	/// </summary>
	public const float FIRE_PHASE = 0.545f;

	/// <summary>
	/// 原版 `anim_shoot` 的帧率
	/// </summary>
	public const float SHOOT_FPS = 24.0f;

	/// <summary>
	/// 车上的可见篮球（从第 5 颗往前藏）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> RACK_TRACKS = new Godot.Collections.Array<StringName>
	{
		"Zombie_catapult_basketball",
		"Zombie_catapult_basketball2",
		"Zombie_catapult_basketball3",
		"Zombie_catapult_basketball4",
	};

	public const string SOUND_FIRE = "res://pak/sounds/basketball.ogg";

	/// <summary>
	/// 原版 `CatapultDeath()` 的 spike 分支：`mPhaseCounter = 280` tick（2.8 秒）后才 `DieWithLoot()`
	/// </summary>
	public const float FLAT_DEATH_SECONDS = 2.8f;

	/// <summary>
	/// 爆胎时车帮换 `Zombie_catapult_siding_damage.png`（原版 `IMAGE_REANIM_ZOMBIE_CATAPULT_SIDING_DAMAGE`）
	/// </summary>
	public const string SIDING_TRACK = "Zombie_catapult_siding";

	public const string SIDING_DAMAGE_TEXTURE = "res://pak/reanim/Zombie_catapult_siding_damage.png";

	public enum Phase
	{
		NORMAL,
		LAUNCHING,
		RELOADING,
	}

	private Zombie _zombie = null;

	private Phase _phase = Phase.NORMAL;

	private int _ammo = AMMO;

	/// <summary>
	/// 还剩几发（原版 `mSummonCounter`）；走路动画帧率按「打过没」区分 5.5 / 6.0 fps
	/// </summary>
	public int get_ammo()
	{
		return _ammo;
	}

	/// <summary>
	/// 这一轮 shoot 已经播了多久 / 动画总长
	/// </summary>
	private float _shot_elapsed = 0.0f;

	private float _shot_length = 0.0f;

	private bool _fired = false;

	/// <summary>
	/// 装填剩余（从 mPhaseCounter 300 tick 折成秒，扣掉 shoot 动画占的时间）
	/// </summary>
	private float _reload_left = 0.0f;

	/// <summary>
	/// 轮胎已被地刺扎破（原版 `CatapultDeath()` 的 `DAMAGE_SPIKE` 分支）：车不再前进 / 不再投弹，
	/// 2.8 秒后走 `_play_burst_death()` 爆车消失
	/// </summary>
	private bool _flat = false;

	private float _flat_left = 0.0f;

	public void setup(Zombie host)
	{
		_zombie = host;
	}

	public override void _Process(double delta)
	{
		if (_zombie == null || !_zombie.is_alive() || _zombie.is_frozen())
		{
			return;
		}
		if (_flat)
		{
			_flat_left = Mathf.Max(_flat_left - (float)delta, 0.0f);
			if (_flat_left <= 0.0f)
			{
				_zombie.die(DeathMethods.BURST);
			}
			return;
		}
		switch (_phase)
		{
			case Phase.LAUNCHING:
				_advance_launching((float)delta);
				break;
			case Phase.RELOADING:
				_advance_reloading((float)delta);
				break;
			case Phase.NORMAL:
				_check_start();
				break;
		}
	}

	/// <summary>
	/// 走路中：到 650 之前、有目标、还有弹 → 停下开火
	/// </summary>
	public void _check_start()
	{
		if (_ammo <= 0 || _zombie.Position.X > SHOOT_RANGE_X)
		{
			return;
		}
		if (!_zombie.can_walk())
		{
			return;
		}
		Plant target = _find_target();
		if (target == null)
		{
			return;
		}
		_begin_shot();
	}

	public void _begin_shot()
	{
		_phase = Phase.LAUNCHING;
		_fired = false;
		_shot_elapsed = 0.0f;
		_shot_length = _zombie.play_catapult_shoot();
		if (_shot_length <= 0.0f)
		{
			_shot_length = 1.0f;
		}
		_zombie.set_motion_hold(true);
	}

	public void _advance_launching(float delta)
	{
		_shot_elapsed += delta;
		if (!_fired && _shot_elapsed >= _shot_length * FIRE_PHASE)
		{
			_fired = true;
			_fire();
		}
		if (_shot_elapsed < _shot_length)
		{
			return;
		}
		// 动画播完：扣一发，决定继续装填还是走路（原版 `mLoopCount > 0` 分支）
		_ammo -= 1;
		_hide_rack();
		if (_ammo <= 0)
		{
			_finish_to_walk();
			return;
		}
		_zombie.play_catapult_idle();
		_reload_left = Mathf.Max(SHOT_CYCLE_TICKS / 100.0f - _shot_length, 0.5f);
		_phase = Phase.RELOADING;
	}

	public void _advance_reloading(float delta)
	{
		_reload_left -= delta;
		if (_reload_left > 0.0f)
		{
			return;
		}
		if (_ammo > 0 && _find_target() != null)
		{
			_begin_shot();
		}
		else
		{
			_finish_to_walk();
		}
	}

	public void _finish_to_walk()
	{
		_phase = Phase.NORMAL;
		_zombie.set_motion_hold(false);
		_zombie.play_walk(0.2f);
	}

	public void _fire()
	{
		Plant target = _find_target();
		if (target == null)
		{
			return;
		}
		Callable service = _zombie.catapult_fire_service;
		if (service.Target == null && service.Delegate == null)
		{
			return;
		}
		service.Call(_zombie, target);
		_play_fire_sound();
	}

	public Plant _find_target()
	{
		Callable service = _zombie.catapult_target_service;
		if (service.Target == null && service.Delegate == null)
		{
			return null;
		}
		return service.Call(_zombie.lane, _zombie.Position.X).AsGodotObject() as Plant;
	}

	/// <summary>
	/// 剩余 4 / 3 / 2 / 1 发时依次藏第 1~4 颗可见篮球（原版 `ReanimShowTrack(..., HIDDEN)`）
	/// </summary>
	public void _hide_rack()
	{
		if (_ammo < 1 || _ammo >= AMMO - RACK_TRACKS.Count)
		{
			return;
		}
		var zombie_animator = _zombie.animator as ZombieAnimator;
		if (zombie_animator == null)
		{
			return;
		}
		var prefixes = new Godot.Collections.Array<StringName>
		{
			RACK_TRACKS[RACK_TRACKS.Count - _ammo],
		};
		zombie_animator.add_hidden_prefixes(prefixes);
	}

	public void _play_fire_sound()
	{
		if (!_zombie.IsInsideTree())
		{
			return;
		}
		var stream = AssetRegistry.get_audio(SOUND_FIRE);
		if (stream == null)
		{
			Log.Warn($"投石车：缺少音效 {SOUND_FIRE}");
			return;
		}
		SoundManager.Instance.play_foley(stream);
	}

	/// <summary>
	/// 地刺扎破轮胎（原版 `CatapultDeath()` 的 `DAMAGE_SPIKE` 分支，`Zombie.cpp` 7693~7700）：
	/// `FOLEY_TIRE_POP` + `PARTICLE_ZAMBONI_TIRE` at `(mPosX+29, mPosY+114)` + `mVelX = 0` +
	/// `AddAttachedParticle(47, 77, PARTICLE_ZAMBONI_SMOKE)` + `mPhaseCounter = 280` → 2.8 秒后
	/// `DieWithLoot()`（`PARTICLE_CATAPULT_EXPLOSION` + `FOLEY_EXPLOSION`）。
	///
	/// 倒地动画走 `Zombie_catapult` reanim 的 `anim_bounce`（12fps 播一次停住，原版同款）。
	/// </summary>
	public void on_spike_hit()
	{
		if (_flat || _zombie == null || !_zombie.is_alive())
		{
			return;
		}
		_flat = true;
		_flat_left = FLAT_DEATH_SECONDS;
		_zombie.walk?.set_speed(0.0f);
		_zombie.set_eat_blocked(true);
		// 原版 `TakeBodyDamage()` 在 `CatapultDeath()` 之前先 `SetImageOverride("Zombie_catapult_siding",
		// IMAGE_REANIM_ZOMBIE_CATAPULT_SIDING_DAMAGE)`：车帮换成被打穿那张
		if (_zombie.animator is ZombieAnimator animator)
		{
			animator.set_texture_override(SIDING_TRACK, AssetRegistry.get_texture(SIDING_DAMAGE_TEXTURE));
		}
		_zombie.play_catapult_bounce();
		ZombieParticles.vehicle_tire(_zombie);
		ZombieParticles.vehicle_smoke(_zombie, ZombieParticles.CATAPULT_SMOKE_OFFSET);
	}

	/// <summary>
	/// 轮胎是否已被扎破（原版 `mFlatTires`）
	/// </summary>
	public bool is_flat()
	{
		return _flat;
	}
}
