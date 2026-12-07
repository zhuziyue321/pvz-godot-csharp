using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 气球僵尸：抓着气球飘过草坪，只有能打空中的伤害（仙人掌尖刺 / 三叶草 / 爆炸）能碰到它；
/// 气球本身只有 20 点「飞行血」，打爆以后落地变普通僵尸继续走。
///
/// 照原版 `Zombie::UpdateZombieFlyer()` / `LandFlyer()`：
///   · 飞行段 `mAltitude = 25`、整体画面抬 25 px，受击框 / 啃食框也一起抬（`air_rect`）；
///   · 飞行时只吃 `DAMAGES_FLYING`；炸开（`POPPING`）那 0.5 秒只吃 `DAMAGES_OFF_GROUND`；
///     落地后恢复正常地面判定；
///   · 飞行血打空 → 播 `anim_pop` + `balloon_pop`，0.68 秒里掉回地面，之后 `StartWalkAnim(0)`。
///
/// 原版飞行段不吃 / 不啃（攻击框抬到植物头上），落地后才会啃植物。
///
/// 移植自 `src/core/zombie/components/zombie_balloon_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieBalloonComponent : Node
{
	/// <summary>
	/// 原版 `Zombie.cpp` 构造函数里的 `mFlyingHealth = 20`
	/// </summary>
	public const int FLYING_HEALTH = 20;

	/// <summary>
	/// 原版 `mAltitude = 25`（正数 = 离地高度，画面往上抬）
	/// </summary>
	public const float FLY_HEIGHT = 25.0f;

	/// <summary>
	/// 原版 `playAnim pop` 的时长（24 fps 的 12 帧）
	/// </summary>
	public const float POP_SECONDS = 0.5f;

	/// <summary>
	/// 原版气球掉到地面的 `aFallTime = 0.68`
	/// </summary>
	public const float FALL_SECONDS = 0.68f;

	/// <summary>
	/// 落水先往下沉 20 px（原版 `LandFlyer()` 池子分支的 `mAltitude = -20`）
	/// </summary>
	public const float POOL_SINK_DEPTH = 20.0f;

	public const float POOL_SINK_SECONDS = 0.25f;

	public const string SOUND_POP = "res://pak/sounds/balloon_pop.ogg";

	public enum Phase
	{
		AIR,
		POPPING,
		GROUND,
		SINKING,
	}

	private Zombie _zombie = null;

	/// <summary>
	/// 气球的飞行血（原版 `mFlyingHealth`）
	/// </summary>
	private int _flying_health = FLYING_HEALTH;

	private Phase _phase = Phase.AIR;

	private float _timer = 0.0f;

	/// <summary>
	/// 落水下沉：剩余秒数（原版 `mAltitude` 从 0 沉到 -20）
	/// </summary>
	private float _sink_left = 0.0f;

	/// <summary>
	/// 已经落地的高度（0 = 到地面）
	/// </summary>
	private float _height = FLY_HEIGHT;

	private bool _started = false;

	/// <summary>
	/// 我是僵尸：飞到这条 x 线自动爆（原版 `UpdateZombieFlyer()` 的 `IsIZombieLevel() &amp;&amp; mPosX &lt; 50`
	/// 分支）；NAN = 不启用
	/// </summary>
	public float izombie_pop_x = float.NaN;

	public void setup(Zombie host)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_balloon_component.gd:45");
	}

	/// <summary>
	/// 进树后切飞行姿态：画面抬高、影子藏起来、播 `idle`、不许啃
	/// </summary>
	public void start()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_balloon_component.gd:50");
	}

	public bool is_flying_phase()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_balloon_component.gd:64");
	}

	public bool is_popping()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_balloon_component.gd:68");
	}

	/// <summary>
	/// 这一发伤害先吃气球血，返回还要落到本体上的量（原版 `TakeFlyingDamage()`）
	/// </summary>
	public int take_flying_damage(int amount)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_balloon_component.gd:73");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_balloon_component.gd:83");
	}

	/// <summary>
	/// 气球被打爆（原版 `LandFlyer()`）：播 `anim_pop`，停住啃食
	/// </summary>
	public void _begin_pop()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_balloon_component.gd:117");
	}

	/// <summary>
	/// 落点在水道上就直接淹死（原版 `LandFlyer()` 的 `IsOnPool()` 分支）：
	/// 气球是唯一会飞过泳池的种，砸下来那一格是水面就不该继续走。
	/// 原版这里先 `mAltitude = -20` 沉一格、`PoolSplash(true)`、再 `DieWithLoot()`，所以多一段 `SINKING`。
	/// </summary>
	public void _finish_landing()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_balloon_component.gd:129");
	}

	/// <summary>
	/// 落点所在格是不是水道（原版 `Board::IsPoolSquare(mX + 45, mY)`）
	/// </summary>
	public bool _is_over_pool()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_balloon_component.gd:143");
	}

	// 待核对：返回类型拿不准，暂用 Variant
	public Variant _find_map()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_balloon_component.gd:153");
	}

	public void _play(string path)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_balloon_component.gd:162");
	}
}
