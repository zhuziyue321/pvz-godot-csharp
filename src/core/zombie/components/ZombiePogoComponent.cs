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
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_pogo_component.gd:42");
	}

	/// <summary>
	/// 进树：播 `pogo`、禁啃、开始弹
	/// </summary>
	public void start()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_pogo_component.gd:48");
	}

	public bool is_bouncing()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_pogo_component.gd:59");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_pogo_component.gd:63");
	}

	/// <summary>
	/// 普通弹跳：每圈落地时找一次植物，找到就决定「高跳越过」还是「崩断高跷」
	/// </summary>
	public void _advance_bounce(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_pogo_component.gd:78");
	}

	/// <summary>
	/// 高跳越过：0.8 秒里从脚下跳到植物左边（原版 `mVelX = (mX - aPlant-&gt;mX + 60) / 80`）
	/// </summary>
	public void _begin_leap(Plant plant)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_pogo_component.gd:95");
	}

	public void _advance_leap(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_pogo_component.gd:104");
	}

	/// <summary>
	/// 高跷崩断：掉棒、落地，之后按普通僵尸走
	/// </summary>
	public void _begin_break()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_pogo_component.gd:119");
	}

	public void _advance_break(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_pogo_component.gd:130");
	}

	/// <summary>
	/// 弹跳曲线：两端 9、中间峰值（原版 `CURVE_BOUNCE_SLOW_MIDDLE` 近似成正弦）
	/// </summary>
	public float _bounce_height(float progress, float height)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_pogo_component.gd:144");
	}

	public float _current_height()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_pogo_component.gd:148");
	}

	/// <summary>
	/// 前方与本只攻击框横向重叠 ≥ 20 的植物（原版 `FindPlantTarget(ATTACKTYPE_VAULT)`）
	/// </summary>
	public Plant _find_plant_ahead()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_pogo_component.gd:154");
	}

	/// <summary>
	/// 会崩断高跷的植物：高坚果 / 巨型坚果（原版 `SEED_TALLNUT` / `SEED_GIANT_WALLNUT`）
	/// </summary>
	public bool _is_pogo_breaker(Plant plant)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_pogo_component.gd:180");
	}

	public void _play(string path)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_pogo_component.gd:184");
	}
}
