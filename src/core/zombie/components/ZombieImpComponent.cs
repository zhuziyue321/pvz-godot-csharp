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
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_imp_component.gd:27");
	}

	/// <summary>
	/// 被巨人扔出：给竖直 / 横向初速与起始海拔（像素秒制）
	/// </summary>
	public void start_thrown(float vel_x, float vel_z, float altitude)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_imp_component.gd:32");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_imp_component.gd:48");
	}

	public void _advance_flight(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_imp_component.gd:59");
	}

	public void _finish_landing()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_imp_component.gd:74");
	}

	/// <summary>
	/// 正在飞 / 正在落地（其它组件不用再判 `state`）
	/// </summary>
	public bool is_busy()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_imp_component.gd:84");
	}

	/// <summary>
	/// 原版 `PHASE_IMP_GETTING_THROWN`：腾空段只吃 `DAMAGES_OFF_GROUND`
	/// </summary>
	public bool is_thrown()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_imp_component.gd:89");
	}
}
