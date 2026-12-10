using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 小鬼僵尸（原版 `ZOMBIE_IMP`，`Zombie::UpdateZombieImp()`）。
///
/// 被巨人扔出来时走抛物线：
///   · 初始海拔 `mAltitude = 88`，竖直速度 `mVelZ = 0.5 * (投掷距离 / 3) * 0.05`（px/tick）；
///   · 每 tick：`mAltitude += mVelZ + 0.5 * (-0.05)`、`mVelZ -= 0.05`、`mPosX -= mVelX`；
///   · 海拔降到 0 → 播 `anim_land`（24fps、播一次停住），播完转普通走路。
///
/// 飞行 / 落地期间不推进行走、不啃；落地后交还普通僵尸的走 / 啃。
/// 抛物线用像素秒制积分（重力 `0.05 * 100² = 500 px/s²`），落点与逐 tick 公式一致。
///
/// 移植自 `src/core/zombie/components/zombie_imp_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieImpComponent : Node
{
	/// <summary>
	/// 原版 `THOWN_ZOMBIE_GRAVITY = 0.05`（px/tick²）
	/// </summary>
	public const float GRAVITY = ((0.05f * 100.0f) * 100.0f);

	/// <summary>
	/// 原版 `anim_land` 帧率
	/// </summary>
	public const float LAND_FPS = 24.0f;

	private Zombie _zombie = null;

	private bool _flying = false;

	private bool _landing = false;

	private float _altitude = 0.0f;

	private float _vel_z = 0.0f;

	private float _vel_x = 0.0f;

	private float _land_left = 0.0f;

	public void setup(Zombie host)
	{
		_zombie = host;
	}

	/// <summary>
	/// 被巨人扔出：给竖直 / 横向初速与起始海拔（像素秒制）
	///
	/// 原版 `UpdateZombieGargantuar()` 的投掷块还会把巨人的三件事一起过继给小鬼：
	/// `mScaleZombie`（缩放连着本体血量一起乘 `s²`）、`mChilledCounter`（挨冻同步）、
	/// `mMindControlled`（魅惑巨人扔出来的小鬼也是魅惑的，朝右飞）。
	/// </summary>
	public void start_thrown(float vel_x, float vel_z, float altitude, float scale = 1.0f,
		bool mind_controlled = false, bool chilled = false)
	{
		if (_zombie == null)
		{
			return;
		}
		if (scale > 0.0f && !Mathf.IsEqualApprox(scale, 1.0f))
		{
			_zombie.set_body_scale(scale);
		}
		if (chilled)
		{
			_zombie.apply_chill();
		}
		if (mind_controlled)
		{
			_zombie.start_mind_controlled();
		}
		_vel_x = vel_x;
		_vel_z = vel_z;
		_altitude = Mathf.Max(altitude, 0.0f);
		_flying = true;
		_landing = false;
		_zombie.set_motion_hold(true);
		_zombie.set_eat_blocked(true);
		if (_zombie.shadow != null)
		{
			_zombie.shadow.Visible = false;
		}
		_zombie.set_visual_offset(-_altitude);
		_zombie.play_imp_thrown();
	}

	public override void _Process(double delta)
	{
		if (_zombie == null || !_zombie.is_alive() || _zombie.is_frozen())
		{
			return;
		}
		if (_flying)
		{
			_advance_flight((float)delta);
		}
		else if (_landing)
		{
			_land_left -= (float)delta;
			if (_land_left <= 0.0f)
			{
				_finish_landing();
			}
		}
		else
		{
			// 爆炸小鬼：落地（或直接站上草坪）之后才走自爆表
			_advance_pop((float)delta);
		}
	}

	public void _advance_flight(float delta)
	{
		_vel_z -= GRAVITY * delta;
		_altitude += _vel_z * delta;
		_zombie.Position = new Vector2(_zombie.Position.X - _vel_x * delta, _zombie.Position.Y);
		_zombie.set_visual_offset(-Mathf.Max(_altitude, 0.0f));
		if (_altitude <= 0.0f)
		{
			_altitude = 0.0f;
			_flying = false;
			_landing = true;
			_zombie.set_visual_offset(0.0f);
			_land_left = _zombie.play_imp_land();
			if (_land_left <= 0.0f)
			{
				_land_left = 0.5f;
			}
		}
	}

	public void _finish_landing()
	{
		_landing = false;
		_zombie.set_motion_hold(false);
		_zombie.set_eat_blocked(false);
		if (_zombie.shadow != null)
		{
			_zombie.shadow.Visible = true;
		}
		_zombie.play_walk(0.0f);
	}

	/// <summary>
	/// 正在飞 / 正在落地（其它组件不用再判 `state`）
	/// </summary>
	public bool is_busy()
	{
		return _flying || _landing;
	}

	/// <summary>
	/// 原版 `PHASE_IMP_GETTING_THROWN`：腾空段只吃 `DAMAGES_OFF_GROUND`
	/// </summary>
	public bool is_thrown()
	{
		return _flying;
	}

	#region 爆炸小鬼（`ZOMBIE_SUPER_FAN_IMP` 的 `DoSpecial()`）

	/// <summary>
	/// 原版逻辑帧率
	/// </summary>
	public const float TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// 原版 `PHASE_IMP_PRE_RUN` 进 `PHASE_IMP_RUNNING` 时 `mPhaseCounter = RandRangeInt(1100, 1650)`：
	/// 落地起跑后一边啃一边倒计时，啃着啃着归零就自爆（不啃不爆，跟普通小鬼的 VS 自灭同一支）
	/// </summary>
	public const int POP_TRIGGER_TICKS_MIN = 1100;

	public const int POP_TRIGGER_TICKS_MAX = 1650;

	/// <summary>
	/// 原版 `PHASE_IMP_POPPING`：`anim_explode` 播到 0.20 秒才 `DoSpecial()` + `DieNoLoot()`
	/// </summary>
	public const float POP_DELAY_SECONDS = 0.2f;

	/// <summary>
	/// 原版 `SuperFanImpPlantRadius` / `SuperFanImpZombieRadius`
	/// </summary>
	public const float POP_PLANT_RADIUS = 40.0f;

	public const float POP_ZOMBIE_RADIUS = 40.0f;

	/// <summary>
	/// 原版 `SUPER_FAN_IMP_POP_DAMAGE`（打植物 301；僵尸那半边是 `KillAllZombiesInRadius`，一发必死）
	/// </summary>
	public const int POP_DAMAGE = 301;

	/// <summary>
	/// 僵尸被半径清场时的伤害（原版 `KillAllZombiesInRadius` 走必死）
	/// </summary>
	public const int POP_ZOMBIE_DAMAGE = 1800;

	/// <summary>
	/// 原版 `ShakeBoard(4, -6)`
	/// </summary>
	public static readonly Vector2 POP_SHAKE = new Vector2(4.0f, -6.0f);

	public const string SOUND_EXPLOSION = "res://pak/sounds/explosion.ogg";

	private bool _pop_enabled = false;

	private bool _popping = false;

	private bool _exploded = false;

	/// <summary>
	/// 离自爆还有多少秒（原版 `mPhaseCounter` 折成秒）
	/// </summary>
	private float _pop_left = 0.0f;

	/// <summary>
	/// 炸开动画的剩余秒数
	/// </summary>
	private float _pop_wait = 0.0f;

	/// <summary>
	/// 打开爆炸小鬼的自爆（电视版对战里由 `PvpRules.apply_vs_zombie_balance()` 调）。
	/// 参数是打植物的伤害与两个半径，方便以后接巨人小鬼（151 伤害）一类的扩展类型。
	/// </summary>
	public void set_pop(int plant_damage = POP_DAMAGE, float plant_radius = POP_PLANT_RADIUS,
		float zombie_radius = POP_ZOMBIE_RADIUS)
	{
		_pop_enabled = true;
		_pop_plant_damage = plant_damage;
		_pop_plant_radius = plant_radius;
		_pop_zombie_radius = zombie_radius;
		_pop_left = (float)GD.RandRange(POP_TRIGGER_TICKS_MIN, POP_TRIGGER_TICKS_MAX) / TICKS_PER_SECOND;
	}

	private int _pop_plant_damage = POP_DAMAGE;

	private float _pop_plant_radius = POP_PLANT_RADIUS;

	private float _pop_zombie_radius = POP_ZOMBIE_RADIUS;

	/// <summary>
	/// 是否开着自爆（探针 / 其它组件问状态用）
	/// </summary>
	public bool is_pop_armed()
	{
		return _pop_enabled && !_exploded;
	}

	public bool is_popping()
	{
		return _popping;
	}

	/// <summary>
	/// 自爆计时：只有「正在啃植物」才走表（原版 `if (mIsEating) { if (mPhaseCounter <= 0) doPop = true; }`）
	/// </summary>
	public void _advance_pop(float delta)
	{
		if (!_pop_enabled || _exploded)
		{
			return;
		}
		if (_popping)
		{
			_pop_wait -= delta;
			if (_pop_wait <= 0.0f)
			{
				_explode();
			}
			return;
		}
		if (!_zombie.is_eating())
		{
			return;
		}
		_pop_left -= delta;
		if (_pop_left <= 0.0f)
		{
			_begin_pop();
		}
	}

	/// <summary>
	/// 原版 `anim_explode`（PLAY_ONCE_AND_HOLD，12fps）：工程的小鬼场景没有这根轨道，
	/// 所以只停步、停啃，0.20 秒后直接炸（见 `docs/模块/僵尸.md` 的差异）
	/// </summary>
	public void _begin_pop()
	{
		_popping = true;
		_pop_wait = POP_DELAY_SECONDS;
		if (_zombie.walk != null)
		{
			_zombie.walk.passive = true;
		}
		_zombie.set_eat_blocked(true);
		if (_zombie.eat != null)
		{
			_zombie.eat.target = null;
		}
	}

	/// <summary>
	/// 原版 `DoSpecial()` 的 `SUPER_FAN_IMP` 分支：音效 + 震屏 + 半径 40 清僵尸 + 半径 40 打植物 301
	/// （魅惑时只清僵尸、不打植物），最后 `DieNoLoot()` 不留尸体
	/// </summary>
	public void _explode()
	{
		_exploded = true;
		_play_sound(SOUND_EXPLOSION);
		_shake_camera(POP_SHAKE);
		Node parent = _zombie.GetParent();
		Vector2 center = _zombie.get_zombie_rect().GetCenter();
		bool mind_controlled = _zombie.is_mind_controlled();
		if (parent != null)
		{
			foreach (Node child in parent.GetChildren())
			{
				if (child is Zombie other && other != _zombie && other.is_alive() && other.lane == _zombie.lane
					&& Bullet._distance_to_rect(center, other.get_zombie_rect()) <= _pop_zombie_radius)
				{
					other.take_damage(DamageKeys.create(POP_ZOMBIE_DAMAGE, _zombie, 0,
						DamageKeys.TYPE_EXPLOSION));
				}
			}
			if (!mind_controlled)
			{
				foreach (Node child in parent.GetChildren())
				{
					if (child is not Plant plant || !plant.is_alive())
					{
						continue;
					}
					// 原版 `PlantsTakeDamageInRadius()` 按圆心距离算，跨行也算
					if (center.DistanceTo(plant.get_collision_rect().GetCenter()) <= _pop_plant_radius)
					{
						plant.take_damage(DamageKeys.create(_pop_plant_damage, _zombie, 0,
							DamageKeys.TYPE_EXPLOSION));
					}
				}
			}
			ZombieParticles.jackbox_explode(parent, center, _zombie.ZIndex);
		}
		_zombie.disappear("super_fan_imp_explode");
	}

	public void _play_sound(string path)
	{
		if (!_zombie.IsInsideTree())
		{
			return;
		}
		AudioStream stream = AssetRegistry.get_audio(path);
		if (stream == null)
		{
			Log.Warn($"爆炸小鬼：缺少音效 {path}");
			return;
		}
		SoundManager.Instance.play_foley(stream);
	}

	public void _shake_camera(Vector2 amount)
	{
		if (!_zombie.IsInsideTree())
		{
			return;
		}
		if (_zombie.GetViewport().GetCamera2D() is BattleCamera camera)
		{
			camera.shake(amount);
		}
	}

	#endregion
}
