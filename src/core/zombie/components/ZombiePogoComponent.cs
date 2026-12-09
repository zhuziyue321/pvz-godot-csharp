using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 跳跳僵尸：踩着弹簧高跷一路弹跳往前，遇到植物就高高跳过去；踩到高坚果会把高跷崩断，
/// 掉下来变成一只普通步行的僵尸。
///
/// 照原版 `Zombie::UpdateZombiePogo()`：
///   · 每 80 tick 一次落地，高度走 `9 → 高度 + 9` 的弹跳曲线（`CURVE_BOUNCE_SLOW_MIDDLE`）；
///   · 落地那一刻用 `ATTACKTYPE_VAULT` 找前方植物：普通植物接一次「原地高跳 + 前跳」越过，
///     高坚果 / 巨型坚果直接 `PogoBreak()`；
///   · 高跷断了以后按普通僵尸重抽速度（0.23~0.37），掉高跷粒子、落地继续走。
///
/// 原版还有磁力菇吸走高跷的分支，以及「弹跳段不吃不啃」；前者本作磁力菇未移植，后者照做。
///
/// 移植自 `src/core/zombie/components/zombie_pogo_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombiePogoComponent : Node
{
	/// <summary>
	/// 原版 `POGO_BOUNCE_TIME = 80` tick
	/// </summary>
	public const float BOUNCE_SECONDS = 0.8f;

	/// <summary>
	/// 普通弹跳的峰值高度（原版 `aHeight` 取僵尸高度，视觉上约 55 px）
	/// </summary>
	public const float BOUNCE_HEIGHT = 55.0f;

	/// <summary>
	/// 越过植物时的高跳高度（原版高跳段 `mAltitude = aHeight + 9` 里的高跳分支）
	/// </summary>
	public const float LEAP_HEIGHT = 150.0f;

	/// <summary>
	/// 起步 / 落地时脚底离地的基准高度（原版曲线两端都是 9）
	/// </summary>
	public const float BASE_HEIGHT = 9.0f;

	/// <summary>
	/// 原版 `aFallTime = 0.84`（高跷崩断后落地）
	/// </summary>
	public const float BREAK_FALL_SECONDS = 0.84f;

	/// <summary>
	/// 越过的落点：植物左边留出的身位
	/// </summary>
	public const float LEAP_MARGIN = 70.0f;

	/// <summary>
	/// 原版 `FindPlantTarget(ATTACKTYPE_VAULT)` 的重叠门槛
	/// </summary>
	public const float MIN_OVERLAP = 20.0f;

	public const string SOUND_POGO = "res://pak/sounds/pogo_zombie.ogg";

	public enum Phase
	{
		BOUNCING,
		LEAP,
		BREAKING,
		WALKING,
	}

	private Zombie _zombie = null;

	private Phase _phase = Phase.BOUNCING;

	private float _t = 0.0f;

	private float _leap_from = 0.0f;

	private float _leap_to = 0.0f;

	private float _break_from = 0.0f;

	private bool _started = false;

	public void setup(Zombie host)
	{
		_zombie = host;
		_t = (float)GD.Randf() * BOUNCE_SECONDS;
	}

	/// <summary>
	/// 原版 `ZombieInitialize()`：`if (IsIZombieLevel()) mPhaseCounter = 0;`
	/// （I, Zombie 里落地立刻蹦，不用先等半圈）
	/// </summary>
	public void reset_bounce_phase()
	{
		_t = 0.0f;
	}

	/// <summary>
	/// 进树：播 `pogo`、禁啃、开始弹
	/// </summary>
	public void start()
	{
		if (_started)
		{
			return;
		}
		_started = true;
		_zombie.set_eat_blocked(true);
		if (_zombie.eat != null)
		{
			_zombie.eat.target = null;
		}
		_zombie.play_walk_as(ZombieDef.ROLE_POGO, 0.0f);
		_play(SOUND_POGO);
	}

	public bool is_bouncing()
	{
		return _phase == Phase.BOUNCING || _phase == Phase.LEAP;
	}

	/// <summary>
	/// 磁力菇吸杆（原版 `PogoBreak(16)`）：16 = `DAMAGE_DOESNT_LEAVE_BODY`，
	/// 所以不喷断杆碎片（杆本体由磁力菇那边飞走），只切回普通走路
	/// </summary>
	public void break_now()
	{
		if (!is_bouncing())
		{
			return;
		}
		_phase = Phase.BREAKING;
		_t = 0.0f;
		_break_from = _current_height();
		_zombie.set_eat_blocked(false);
		if (_zombie.walk != null)
		{
			_zombie.walk.passive = true;
		}
		_zombie.play_walk(0.0f);
	}

	public override void _Process(double delta)
	{
		if (_zombie == null || !_zombie.is_alive())
		{
			return;
		}
		switch (_phase)
		{
			case Phase.BOUNCING:
				_advance_bounce((float)delta);
				break;
			case Phase.LEAP:
				_advance_leap((float)delta);
				break;
			case Phase.BREAKING:
				_advance_break((float)delta);
				break;
			default:
				break;
		}
	}

	/// <summary>
	/// 普通弹跳：每圈落地时找一次植物，找到就决定「高跳越过」还是「崩断高跷」
	/// </summary>
	public void _advance_bounce(float delta)
	{
		_t += delta;
		float progress = Mathf.PosMod(_t, BOUNCE_SECONDS) / BOUNCE_SECONDS;
		_zombie.set_visual_offset(-_bounce_height(progress, BOUNCE_HEIGHT));
		if (_t < BOUNCE_SECONDS)
		{
			return;
		}
		_t -= BOUNCE_SECONDS;
		Plant plant = _find_plant_ahead();
		if (plant == null)
		{
			return;
		}
		if (_is_pogo_breaker(plant))
		{
			_begin_break();
		}
		else
		{
			_begin_leap(plant);
		}
	}

	/// <summary>
	/// 高跳越过：0.8 秒里从脚下跳到植物左边（原版 `mVelX = (mX - aPlant-&gt;mX + 60) / 80`）
	/// </summary>
	public void _begin_leap(Plant plant)
	{
		_phase = Phase.LEAP;
		_t = 0.0f;
		_leap_from = _zombie.Position.X;
		_leap_to = plant.Position.X - LEAP_MARGIN;
		if (_zombie.walk != null)
		{
			_zombie.walk.passive = true;
		}
	}

	public void _advance_leap(float delta)
	{
		_t += delta;
		float progress = Mathf.Clamp(_t / BOUNCE_SECONDS, 0.0f, 1.0f);
		_zombie.set_visual_offset(-_bounce_height(progress, LEAP_HEIGHT));
		float eased = progress * progress * (3.0f - 2.0f * progress);
		_zombie.Position = new Vector2(Mathf.Lerp(_leap_from, _leap_to, eased), _zombie.Position.Y);
		if (progress < 1.0f)
		{
			return;
		}
		_phase = Phase.BOUNCING;
		_t = 0.0f;
		_zombie.set_visual_offset(0.0f);
		if (_zombie.walk != null)
		{
			_zombie.walk.passive = false;
		}
	}

	/// <summary>
	/// 高跷崩断：掉棒、落地，之后按普通僵尸走
	/// </summary>
	public void _begin_break()
	{
		_phase = Phase.BREAKING;
		_t = 0.0f;
		_break_from = _current_height();
		_zombie.set_eat_blocked(false);
		if (_zombie.walk != null)
		{
			_zombie.walk.passive = true;
		}
		_zombie.play_walk(0.0f);
		ZombieParticles.pogo_break(_zombie);
	}

	public void _advance_break(float delta)
	{
		_t += delta;
		float progress = Mathf.Clamp(_t / BREAK_FALL_SECONDS, 0.0f, 1.0f);
		_zombie.set_visual_offset(-_break_from * (1.0f - progress * progress));
		if (progress < 1.0f)
		{
			return;
		}
		_phase = Phase.WALKING;
		_zombie.set_visual_offset(0.0f);
		if (_zombie.walk != null)
		{
			_zombie.walk.roll_default_speed();
			_zombie.walk.passive = false;
		}
	}

	/// <summary>
	/// 弹跳曲线：两端 9、中间峰值（原版 `CURVE_BOUNCE_SLOW_MIDDLE` 近似成正弦）
	/// </summary>
	public float _bounce_height(float progress, float height)
	{
		return BASE_HEIGHT + Mathf.Sin(progress * Mathf.Pi) * height;
	}

	public float _current_height()
	{
		float progress = Mathf.PosMod(_t, BOUNCE_SECONDS) / BOUNCE_SECONDS;
		return _bounce_height(progress, BOUNCE_HEIGHT);
	}

	/// <summary>
	/// 前方与本只攻击框横向重叠 ≥ 20 的植物（原版 `FindPlantTarget(ATTACKTYPE_VAULT)`）
	/// </summary>
	public Plant _find_plant_ahead()
	{
		Node parent = _zombie.GetParent();
		if (parent == null)
		{
			return null;
		}
		Rect2 attack_rect = _zombie.get_attack_rect();
		var attack = new Rect2(_zombie.Position + attack_rect.Position, attack_rect.Size);
		Plant best = null;
		foreach (Node child in parent.GetChildren())
		{
			if (child is not Plant plant || !plant.is_alive() || !plant.can_be_eaten())
			{
				continue;
			}
			if (plant.lane != _zombie.lane)
			{
				continue;
			}
			Rect2 rect = plant.get_collision_rect();
			if (rect.Position.X > _zombie.Position.X + 40.0f)
			{
				continue;
			}
			float overlap = Mathf.Min(attack.Position.X + attack.Size.X, rect.Position.X + rect.Size.X)
				- Mathf.Max(attack.Position.X, rect.Position.X);
			if (overlap < MIN_OVERLAP)
			{
				continue;
			}
			if (best == null || rect.Position.X > best.get_collision_rect().Position.X)
			{
				best = plant;
			}
		}
		return best;
	}

	/// <summary>
	/// 会崩断高跷的植物：高坚果 / 巨型坚果（原版 `SEED_TALLNUT` / `SEED_GIANT_WALLNUT`）
	/// </summary>
	public bool _is_pogo_breaker(Plant plant)
	{
		return plant.id == "pvz:tall_nut" || plant.id == "pvz:giant_wallnut";
	}

	public void _play(string path)
	{
		if (!_zombie.IsInsideTree())
		{
			return;
		}
		var stream = AssetRegistry.get_audio(path);
		if (stream == null)
		{
			Log.Warn($"跳跳僵尸：缺少音效 {path}");
			return;
		}
		SoundManager.Instance.play_foley(stream);
	}
}
