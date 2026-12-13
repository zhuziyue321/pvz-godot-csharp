using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 跳跳僵尸：踩着弹簧高跷一路弹跳往前，遇到植物就高高跳过去；踩到高坚果会把高跷崩断，
/// 掉下来变成一只普通步行的僵尸。
///
/// 逐行照 `Zombie::UpdateZombiePogo()`（`Zombie.cpp` 1564–1661）：
///   · 一程 `POGO_BOUNCE_TIME = 80` tick；高度
///     `mAltitude = TodAnimateCurveFloat(80, 0, mPhaseCounter, 9, aHeight + 9, CURVE_BOUNCE_SLOW_MIDDLE)`，
///     即 `9 + InvQuad(1 - |2t - 1|) * aHeight`（t 为本程已过比例）；
///   · `aHeight` 按相位取：普通弹跳 40、高跳 1~6 档 `50 + 20 * (档 - 1)`、
///     前跳 2 档 90、前跳 7 档 170；
///   · 本程第 7 tick 把 `anim_pogo` 播一次停住；第 5 tick 播 `FOLEY_POGO_ZOMBIE`；
///   · 前跳 2 档第 70 tick 判一次高坚果（半空崩断，不等落地）；
///   · I, Zombie 有脑子目标就当场崩断；
///   · 落地（counter 归零）用 `ATTACKTYPE_VAULT` 找前方植物：
///     高跳 1 档且前面有植物 → 前跳 2 档，`mVelX = (mX - plantX + 60) / 80`；
///     其余情况 → 高跳 1 档、`mVelX = 0`（原地弹）；前面没植物 → 回普通弹跳并 `PickRandomSpeed()`。
///
/// 水平位移照原版 `UpdateZombieWalking()` 的 `aSpeed = mVelX` 一支，由本组件按 `_vel_x` 自己推；
/// `ZombieWalkComponent` 在弹跳期间被动（`passive = true`），崩断后立刻交回它按走路动画推进。
/// 原版 `mFrame = ClampInt(3 - mAltitude / 3, 0, 3)` 是旧渲染器选身体帧用的，
/// R2GA 里身体是一整段 reanim，没有对应通道，这里不接（高度只走 `set_visual_offset`）。
/// 高地的 `HIGH_GROUND_HEIGHT` 在本作是地图整格上移（`BattleMap.HIGH_GROUND_HEIGHT`），
/// 不挂在 `mOnHighGround` 上，所以这里也不重复加。
///
/// 移植自 `src/core/zombie/components/zombie_pogo_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombiePogoComponent : Node, IZombieChillGate
{
	/// <summary>
	/// 原版 `POGO_BOUNCE_TIME = 80` tick
	/// </summary>
	public const float BOUNCE_SECONDS = 0.8f;

	/// <summary>
	/// 普通弹跳的峰值高度（原版 `aHeight` 默认 40）
	/// </summary>
	public const float BOUNCE_HEIGHT = 40.0f;

	/// <summary>
	/// 高跳 1 档的峰值（原版 `50 + 20 * (phase - HIGH_BOUNCE_1)`，档 1..6 → 50/70/90/110/130/150）
	/// </summary>
	public const float HIGH_BOUNCE_BASE = 50.0f;

	public const float HIGH_BOUNCE_STEP = 20.0f;

	/// <summary>
	/// 前跳 2 档峰值（原版 `PHASE_POGO_FORWARD_BOUNCE_2` → 90）
	/// </summary>
	public const float FORWARD_BOUNCE_2_HEIGHT = 90.0f;

	/// <summary>
	/// 前跳 7 档峰值（原版 `PHASE_POGO_FORWARD_BOUNCE_7` → 170）
	/// </summary>
	public const float FORWARD_BOUNCE_7_HEIGHT = 170.0f;

	/// <summary>
	/// 起步 / 落地时脚底离地的基准高度（原版曲线两端都是 9）
	/// </summary>
	public const float BASE_HEIGHT = 9.0f;

	/// <summary>
	/// 原版 `PogoBreak()` 把 `mZombieHeight` 切成 `HEIGHT_FALLING`：每 tick `mAltitude -= 1`
	/// （`UpdateZombieFalling()`），落到 0 为止 —— 匀速 1px/tick，不是定时缓动
	/// </summary>
	public const float BREAK_FALL_SPEED = 1.0f;

	/// <summary>
	/// 原版 `PickRandomSpeed()` 的跳跳分支：`IsBouncingPogo()` 时固定 `mVelX = 0.45`
	/// </summary>
	public const float POGO_SPEED = 0.45f;

	/// <summary>
	/// 原版 `mPhaseCounter == 7`：本程第 7 tick 把 `anim_pogo` 的 `mAnimTime` 归零重播一次
	/// </summary>
	public const float TICK_ANIM_RESET = 7.0f;

	/// <summary>
	/// 前跳落点相对植物的身位（原版 `mVelX = (mX - plantX + 60) / 80`）
	/// </summary>
	public const float LEAP_MARGIN = 60.0f;

	/// <summary>
	/// 原版 `FindPlantTarget(ATTACKTYPE_VAULT)` 的重叠门槛
	/// </summary>
	public const float MIN_OVERLAP = 20.0f;

	/// <summary>
	/// 本程播 `FOLEY` / 半空判高坚果的两个 tick 点（原版 5 / 7 / 70，剩余 tick 口径）
	/// </summary>
	public const float TICK_FOLEY = 5.0f;

	public const float TICK_MID_BOUNCE_CHECK = 70.0f;

	public const string SOUND_POGO = "res://pak/sounds/pogo_zombie.ogg";

	public const string SOUND_BONK = "res://pak/sounds/bonk.ogg";

	/// <summary>
	/// 原版 `ZombiePhase` 里跳跳用到的几档
	/// </summary>
	public enum Phase
	{
		BOUNCING,
		HIGH_BOUNCE,
		FORWARD_BOUNCE_2,
		FORWARD_BOUNCE_7,
		BREAKING,
		WALKING,
	}

	private Zombie _zombie = null;

	private Phase _phase = Phase.BOUNCING;

	/// <summary>
	/// 本程剩余 tick（原版 `mPhaseCounter`，浮点只为按秒推进）
	/// </summary>
	private float _ticks_left = 0.0f;

	/// <summary>
	/// 高跳档位（1..6，仅 `Phase.HIGH_BOUNCE` 有意义；原版每落地一次进下一档由外部决定，
	/// 本函数只按档取高度）
	/// </summary>
	private int _bounce_tier = 1;

	private bool _foley_played = false;

	private bool _mid_bounce_checked = false;

	/// <summary>
	/// 崩断后还剩多少 px 掉回地面（原版 `mAltitude`，每 tick -1）
	/// </summary>
	private float _break_left = 0.0f;

	/// <summary>
	/// 当前 mVelX（px/tick）：普通弹跳 0.45、高跳原地 0、前跳 `(mX - plantX + 60) / 80`
	/// </summary>
	private float _vel_x = POGO_SPEED;

	/// <summary>
	/// 本程是否还欠一次「第 7 tick 重播 anim_pogo」（原版 `mAnimTime = 0` + PLAY_ONCE_AND_HOLD）
	/// </summary>
	private bool _anim_reset_pending = true;

	private bool _started = false;

	public void setup(Zombie host)
	{
		_zombie = host;
		// 原版 `mPhaseCounter = Rand(POGO_BOUNCE_TIME) + 1`
		_ticks_left = (float)((GD.Randi() % 80) + 1);
		_phase = Phase.BOUNCING;
		// 原版 `ZombieInitialize()` 末尾 `PickRandomSpeed()`：相位已是 POGO_BOUNCING → 固定 0.45
		_vel_x = POGO_SPEED;
	}

	/// <summary>
	/// 原版 `ZombieInitialize()`：`if (IsIZombieLevel()) mPhaseCounter = 0;`
	/// （I, Zombie 里落地立刻蹦，不用先等半圈）
	/// </summary>
	public void reset_bounce_phase()
	{
		_ticks_left = 0.0f;
		_phase = Phase.BOUNCING;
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
		// 原版跳跳段不吃 `_ground` 轨道：位移全按 `mVelX` 走，这里把行走组件按住，
		// 由本组件按 `mVelX` 自己推（否则 `_ground` 轨道会盖掉前跳速度）
		if (_zombie.walk != null)
		{
			_zombie.walk.passive = true;
			_vel_x = POGO_SPEED;
		}
		// 原版 `PlayZombieReanim("anim_pogo", REANIM_PLAY_ONCE_AND_HOLD, 0, 40.0f)`
		// + `mAnimTime = 1.0f`：出场就定格在弹跳动作后段，不从第 0 帧摆腿
		_zombie.play_pogo_anim(1.0f);
	}

	public bool is_bouncing()
	{
		return _phase == Phase.BOUNCING || _phase == Phase.HIGH_BOUNCE
			|| _phase == Phase.FORWARD_BOUNCE_2 || _phase == Phase.FORWARD_BOUNCE_7;
	}

	/// <summary>
	/// 冻 / 减速门槛（`IZombieChillGate`）：减速不受限；弹跳中不吃冰封
	/// （原版 `CanBeFrozen()` 的 `IsBouncingPogo()`）
	/// </summary>
	public bool can_be_chilled()
	{
		return true;
	}

	public bool can_be_frozen()
	{
		return !is_bouncing();
	}

	/// <summary>
	/// 崩断后正在按 `HEIGHT_FALLING` 往下掉（`mAltitude` 还没到 0）
	/// </summary>
	public bool is_falling()
	{
		return _phase == Phase.BREAKING;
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
		_begin_break(false);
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
			case Phase.HIGH_BOUNCE:
			case Phase.FORWARD_BOUNCE_2:
			case Phase.FORWARD_BOUNCE_7:
				_advance_bounce((float)delta);
				break;
			case Phase.BREAKING:
				_advance_break((float)delta);
				break;
			default:
				break;
		}
	}

	/// <summary>
	/// 弹跳主环（原版 `UpdateZombiePogo()` 的函数体）
	/// </summary>
	public void _advance_bounce(float delta)
	{
		// 原版：`IsDeadOrDying() || IsImmobilizied() || !IsBouncingPogo() || HEIGHT_IN_TO_CHIMNEY` 直接返回
		if (_zombie.state == Zombie.State.DIE || _zombie.state == Zombie.State.STUN
			|| _zombie.is_frozen())
		{
			return;
		}
		float previous = _ticks_left;
		_ticks_left = Mathf.Max(_ticks_left - delta * Zombie.LOGIC_TICKS_PER_SECOND, 0.0f);
		float progress = 1.0f - Mathf.Clamp(_ticks_left / (BOUNCE_SECONDS * 100.0f), 0.0f, 1.0f);
		_zombie.set_visual_offset(-_bounce_height(progress, _phase_height()));
		_advance_position(delta);

		// 原版 `mPhaseCounter == 7`：本程把 `anim_pogo` 的 `mAnimTime` 归零重播一次
		// （一次性播完停在末帧，下一程到这里再重播）
		if (_anim_reset_pending && previous > TICK_ANIM_RESET && _ticks_left <= TICK_ANIM_RESET)
		{
			_anim_reset_pending = false;
			_zombie.play_pogo_anim(0.0f);
		}
		// 原版 `mPhaseCounter == 5`：本程的一声高跷响
		if (!_foley_played && previous > TICK_FOLEY && _ticks_left <= TICK_FOLEY)
		{
			_foley_played = true;
			_play(SOUND_POGO);
		}
		// 原版 `FORWARD_BOUNCE_2 && mPhaseCounter == 70`：半空撞高坚果当场崩断
		if (!_mid_bounce_checked && previous > TICK_MID_BOUNCE_CHECK
			&& _ticks_left <= TICK_MID_BOUNCE_CHECK)
		{
			_mid_bounce_checked = true;
			if (_phase == Phase.FORWARD_BOUNCE_2)
			{
				Plant ahead = _find_plant_ahead();
				if (ahead != null && _is_pogo_breaker(ahead))
				{
					_play(SOUND_BONK);
					ZombieParticles.tall_nut_block(_zombie, ahead.Position + new Vector2(60.0f, -20.0f));
					_begin_break(true);
					return;
				}
			}
		}
		// 原版 I, Zombie：有脑子目标就崩断（每 tick 都判）
		if (_zombie.is_izombie_mode && _zombie.get_brain_target() != null)
		{
			_begin_break(true);
			return;
		}
		if (_ticks_left > 0.0f)
		{
			return;
		}
		_land();
	}

	/// <summary>
	/// 本帧的水平位移（原版 `UpdateZombieWalking()` 的 `aSpeed = mVelX` 一支）：
	/// 普通 / 高跳 / 前跳都走 `_vel_x`；冰冻 ×0.5，唯一例外是前跳 2 档（原版只有它不减半）
	/// </summary>
	public void _advance_position(float delta)
	{
		float per_tick = _vel_x;
		if (_phase != Phase.FORWARD_BOUNCE_2 && _zombie.is_chilled())
		{
			per_tick *= 0.5f;
		}
		float sign = _zombie.facing < 0 ? -1.0f : 1.0f;
		_zombie.Position = new Vector2(
			_zombie.Position.X + per_tick * Zombie.LOGIC_TICKS_PER_SECOND * delta * sign,
			_zombie.Position.Y);
		if (_zombie.definition == null || !_zombie.has_head())
		{
			return;
		}
		if (_zombie.Position.X <= _zombie.definition.board_edge)
		{
			_zombie.on_reached_house();
		}
	}

	/// <summary>
	/// 落地那一拍（原版 `mPhaseCounter == 0` 之后的分支）
	/// </summary>
	public void _land()
	{
		Plant plant = _find_plant_ahead();
		if (plant == null)
		{
			// 原版：`mZombiePhase = PHASE_POGO_BOUNCING; PickRandomSpeed();`
			// PickRandomSpeed 的跳跳分支固定 0.45，不是普通僵尸的 0.23~0.37
			_phase = Phase.BOUNCING;
			_vel_x = POGO_SPEED;
			_restart_cycle();
			return;
		}
		if (_phase == Phase.HIGH_BOUNCE)
		{
			_phase = Phase.FORWARD_BOUNCE_2;
			// 原版 `mVelX = (mX - aPlant->mX + 60) / 80`（px/tick）
			_vel_x = (_zombie.Position.X - plant.Position.X + LEAP_MARGIN) / (BOUNCE_SECONDS * 100.0f);
		}
		else
		{
			// 原版：`PHASE_POGO_HIGH_BOUNCE_1; mVelX = 0.0f;`（原地高跳，不再前进）
			_phase = Phase.HIGH_BOUNCE;
			_bounce_tier = 1;
			_vel_x = 0.0f;
		}
		_restart_cycle();
	}

	public void _restart_cycle()
	{
		_ticks_left = BOUNCE_SECONDS * 100.0f;
		_foley_played = false;
		_mid_bounce_checked = false;
		_anim_reset_pending = true;
	}

	/// <summary>
	/// 当前相位的峰值高度（原版 `aHeight` 的三组分支）
	/// </summary>
	public float _phase_height()
	{
		switch (_phase)
		{
			case Phase.HIGH_BOUNCE:
				return HIGH_BOUNCE_BASE + HIGH_BOUNCE_STEP * (_bounce_tier - 1);
			case Phase.FORWARD_BOUNCE_2:
				return FORWARD_BOUNCE_2_HEIGHT;
			case Phase.FORWARD_BOUNCE_7:
				return FORWARD_BOUNCE_7_HEIGHT;
			default:
				return BOUNCE_HEIGHT;
		}
	}

	/// <summary>
	/// 高跷崩断（原版 `PogoBreak()`）：掉棒、切成普通行走、两个框改回普通尺寸，
	/// 高度交给 `HEIGHT_FALLING`（每 tick 1px 落回地面），落地后按普通僵尸走
	/// </summary>
	public void _begin_break(bool with_particles)
	{
		if (_phase == Phase.BREAKING || _phase == Phase.WALKING)
		{
			return;
		}
		_break_left = _current_height();
		_phase = Phase.BREAKING;
		// 原版 `PogoBreak()` 里 `StartWalkAnim(0)` → `PickRandomSpeed()`：
		// 相位已经是 PHASE_ZOMBIE_NORMAL，抽的是普通僵尸的 0.23~0.37，并且当场开始走
		// （HEIGHT_FALLING 与 UpdateZombieWalking 并行，不是落地后才动）
		_zombie.set_eat_blocked(false);
		if (_zombie.walk != null)
		{
			_zombie.walk.passive = false;
			_zombie.walk.roll_default_speed();
		}
		_zombie.set_zombie_rect_override(new Rect2(36.0f, 17.0f, 42.0f, 115.0f));
		_zombie.set_attack_rect_override(new Rect2(20.0f, 17.0f, 50.0f, 115.0f));
		_zombie.play_walk(0.0f);
		if (with_particles)
		{
			ZombieParticles.pogo_break(_zombie, _break_left);
		}
	}

	/// <summary>
	/// 崩断后的下坠：原版 `UpdateZombieFalling()` 的 `mAltitude -= 1`（px/tick），
	/// 水平位移仍由行走组件按新 `mVelX` 推进
	/// </summary>
	public void _advance_break(float delta)
	{
		_break_left = Mathf.Max(_break_left - BREAK_FALL_SPEED * Zombie.LOGIC_TICKS_PER_SECOND * delta, 0.0f);
		_zombie.set_visual_offset(-_break_left);
		if (_break_left > 0.0f)
		{
			return;
		}
		_phase = Phase.WALKING;
	}

	/// <summary>
	/// 被小推车碾时的 `PogoBreak(0)`：框 / 速度 / 相位都切回普通僵尸（棒子由调用方喷粒子），
	/// 不再走下落动画 —— 紧接着 `MowDown()` 就把相位改成 `MOWERED` 了
	/// </summary>
	public void break_for_mow()
	{
		if (!is_bouncing())
		{
			return;
		}
		_phase = Phase.WALKING;
		_break_left = 0.0f;
		_zombie.set_visual_offset(0.0f);
		_zombie.set_eat_blocked(false);
		if (_zombie.walk != null)
		{
			_zombie.walk.passive = false;
			_zombie.walk.roll_default_speed();
		}
		_zombie.set_zombie_rect_override(new Rect2(36.0f, 17.0f, 42.0f, 115.0f));
		_zombie.set_attack_rect_override(new Rect2(20.0f, 17.0f, 50.0f, 115.0f));
		_zombie.play_walk(0.0f);
	}

	/// <summary>
	/// 弹跳曲线（原版 `CURVE_BOUNCE_SLOW_MIDDLE`）：
	/// `bounce(t) = 1 - |2t - 1|`、`invQuad(u) = 2u - u²`
	/// </summary>
	public float _bounce_height(float progress, float height)
	{
		float t = Mathf.Clamp(progress, 0.0f, 1.0f);
		float bounce = 1.0f - Mathf.Abs(2.0f * t - 1.0f);
		float warped = 2.0f * bounce - bounce * bounce;
		return BASE_HEIGHT + warped * height;
	}

	public float _current_height()
	{
		float progress = 1.0f - Mathf.Clamp(_ticks_left / (BOUNCE_SECONDS * 100.0f), 0.0f, 1.0f);
		return _bounce_height(progress, _phase_height());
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
