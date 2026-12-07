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
	/// 这一轮 shoot 已经播了多久 / 动画总长
	/// </summary>
	private float _shot_elapsed = 0.0f;

	private float _shot_length = 0.0f;

	private bool _fired = false;

	/// <summary>
	/// 装填剩余（从 mPhaseCounter 300 tick 折成秒，扣掉 shoot 动画占的时间）
	/// </summary>
	private float _reload_left = 0.0f;

	public void setup(Zombie host)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_catapult_component.gd:47");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_catapult_component.gd:51");
	}

	/// <summary>
	/// 走路中：到 650 之前、有目标、还有弹 → 停下开火
	/// </summary>
	public void _check_start()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_catapult_component.gd:64");
	}

	public void _begin_shot()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_catapult_component.gd:75");
	}

	public void _advance_launching(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_catapult_component.gd:85");
	}

	public void _advance_reloading(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_catapult_component.gd:103");
	}

	public void _finish_to_walk()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_catapult_component.gd:113");
	}

	public void _fire()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_catapult_component.gd:119");
	}

	public Plant _find_target()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_catapult_component.gd:129");
	}

	/// <summary>
	/// 剩余 4 / 3 / 2 / 1 发时依次藏第 1~4 颗可见篮球（原版 `ReanimShowTrack(..., HIDDEN)`）
	/// </summary>
	public void _hide_rack()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_catapult_component.gd:136");
	}

	public void _play_fire_sound()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_catapult_component.gd:145");
	}
}
