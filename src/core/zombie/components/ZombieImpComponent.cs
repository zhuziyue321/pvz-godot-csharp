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
}
