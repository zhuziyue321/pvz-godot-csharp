using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 小丑僵尸：抱着玩偶匣走一段路，匣子炸开，炸死周围植物 / 僵尸，自己也不留尸体。
///
/// 照原版 `Zombie::UpdateZombieJackInTheBox()`：
///   · 出场抽一个「还要走多远」`450 + Rand(300)`，5%（`Rand(20) == 0`）直接除以 3 早爆；
///   · 倒计时按 `距离 / mVelX × 2`（`ZOMBIE_LIMP_SPEED_FACTOR`）折算成 tick，走到 0 进 `POPPING`；
///   · `anim_pop` 播完（110 tick）才炸：先把附近的僵尸打死（同行 115 px，含自己以外的），
///     再把植物炸掉（90 px 圆），最后 `DieNoLoot()` 只留粒子。
///
/// 原版的炸点判定走 `KillAllZombiesInRadius` / `KillAllPlantsInRadius`：
/// 僵尸按**同一行 + 半径**，植物按**圆心距离**（跨行也算），这里照抄。
///
/// 移植自 `src/core/zombie/components/zombie_jackbox_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieJackboxComponent : Node
{
	/// <summary>
	/// 原版逻辑帧率
	/// </summary>
	public const float TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// 原版 `ZOMBIE_LIMP_SPEED_FACTOR`：小丑的倒计时按走速折半算
	/// </summary>
	public const int LIMP_SPEED_FACTOR = 2;

	/// <summary>
	/// 原版 `aDistance = 450 + Rand(300)`
	/// </summary>
	public const int DISTANCE_MIN = 450;

	public const int DISTANCE_MAX = 749;

	/// <summary>
	/// 原版 `Rand(20) == 0` 早爆：距离除以 3
	/// </summary>
	public const int EARLY_ROLL = 20;

	/// <summary>
	/// 原版 POPPING 的 `mPhaseCounter = 110`（tick）
	/// </summary>
	public const float POP_TICKS = 110.0f;

	/// <summary>
	/// 原版 `mPhaseCounter == 80` 时播 `FOLEY_JACK_SURPRISE`
	/// </summary>
	public const float SURPRISE_TICK = 80.0f;

	/// <summary>
	/// 原版 `JackInTheBoxZombieRadius` / `JackInTheBoxPlantRadius`
	/// </summary>
	public const float ZOMBIE_RADIUS = 115.0f;

	public const float PLANT_RADIUS = 90.0f;

	/// <summary>
	/// 原版 `KillAllZombiesInRadius` 的伤害（一发必死）
	/// </summary>
	public const int EXPLODE_DAMAGE = 1800;

	public const string SOUND_BOX = "res://pak/sounds/jackinthebox.ogg";

	public const string SOUND_SURPRISE = "res://pak/sounds/jack_surprise.ogg";

	public const string SOUND_EXPLOSION = "res://pak/sounds/explosion.ogg";

	private Zombie _zombie = null;

	/// <summary>
	/// 离炸还有多少 tick（原版 `mPhaseCounter`）
	/// </summary>
	private float _run_left = 0.0f;

	/// <summary>
	/// POPPING 还剩多少 tick
	/// </summary>
	private float _pop_left = 0.0f;

	private bool _popping = false;

	private bool _exploded = false;

	private bool _surprise_played = false;

	public void setup(Zombie host)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_jackbox_component.gd:47");
	}

	/// <summary>
	/// 进树后开始放匣子音乐（原版 `StartZombieSound()` 的 `FOLEY_JACKINTHEBOX`）
	/// </summary>
	public void start()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_jackbox_component.gd:57");
	}

	public bool is_popping()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_jackbox_component.gd:61");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_jackbox_component.gd:65");
	}

	/// <summary>
	/// 停步 → 播 `anim_pop`（原版 `PlayZombieReanim("anim_pop", PLAY_ONCE_AND_HOLD, 20, 28.0f)`）
	/// </summary>
	public void _begin_pop()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_jackbox_component.gd:84");
	}

	/// <summary>
	/// 到点爆炸：僵尸 / 植物 / 粒子 / 棋盘震动，最后自己消失
	/// </summary>
	public void _explode()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_jackbox_component.gd:96");
	}

	/// <summary>
	/// 播一口音效（没有资源时只打一条日志，不阻断行为）
	/// </summary>
	public void _play(string path)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_jackbox_component.gd:126");
	}
}
