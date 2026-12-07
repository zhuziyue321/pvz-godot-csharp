using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 矿工僵尸：从右侧**地下**一路挖到草坪左边，钻出来愣一下，再掉头朝右、从背后啃植物。
///
/// 照原版 `Zombie::UpdateZombieDigger()`：
///   · `TUNNELING`：`x &lt; 10` 之前一直在地下（画面藏起来，只留 `DiggerTunnel` 泥土粒子），
///     走速 0.66~0.68，只吃 `DAMAGES_UNDERGROUND`；
///   · 到左边切 `RISING`（130 tick）：整体从地下 120 px 抬到地面，前 40 tick 露头、
///     `mPhaseCounter == 30` 播 `anim_landing`；出土段只吃 `DAMAGES_OFF_GROUND`；
///   · 落地后 `STUNNED`：播 `anim_dizzy` 转两圈；
///   · 再 `WALKING`：掉头朝右、速度固定 0.12（原版 `PickRandomSpeed()` 的矿工分支），
///     从背后啃植物。
///
/// 原版还有「磁力菇吸走镐子后原地发呆再空手爬出来」一段；本作磁力菇未移植，
/// 挖到一半被吸镐的分支先不做（记在 `docs/模块/迷雾僵尸.md`）。
///
/// 移植自 `src/core/zombie/components/zombie_digger_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieDiggerComponent : Node
{
	public const float TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// 原版 `mPhaseCounter = 130`
	/// </summary>
	public const float RISE_TICKS = 130.0f;

	/// <summary>
	/// 原版 `mAltitude` 从 -120 起（负 = 地下）
	/// </summary>
	public const float TUNNEL_DEPTH = 120.0f;

	/// <summary>
	/// 原版 `PHASE_DIGGER_WALKING` 的 `mVelX = 0.12`
	/// </summary>
	public const float WALK_SPEED = 0.12f;

	/// <summary>
	/// 出土前 40 tick 只露头（`min(mPhaseCounter, 40)`）
	/// </summary>
	public const float RISE_CLIP_EXTRA = 40.0f;

	/// <summary>
	/// 每隔多久撒一把泥土（纯表现）
	/// </summary>
	public const float DIRT_INTERVAL = 0.1f;

	public const string SOUND_DIG = "res://pak/sounds/digger_zombie.ogg";

	public const string SOUND_RISE = "res://pak/sounds/dirt_rise.ogg";

	public enum Phase
	{
		TUNNELING,
		RISING,
		STUNNED,
		WALKING,
	}

	private Zombie _zombie = null;

	private Phase _phase = Phase.TUNNELING;

	private float _rise_left = RISE_TICKS;

	private float _dirt_left = 0.0f;

	private float _stun_left = 0.0f;

	private bool _landing_played = false;

	private bool _started = false;

	public void setup(Zombie host)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_digger_component.gd:43");
	}

	/// <summary>
	/// 进树：藏起本体、切挖掘动画、开始放挖土音乐
	/// </summary>
	public void start()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_digger_component.gd:48");
	}

	public bool is_underground()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_digger_component.gd:64");
	}

	public bool is_rising_phase()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_digger_component.gd:68");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_digger_component.gd:72");
	}

	/// <summary>
	/// 地下推进：手动按走速挪（挖掘动画没有可用的 `_ground` 位移）
	/// </summary>
	public void _advance_tunnel(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_digger_component.gd:89");
	}

	/// <summary>
	/// 到左边：露头，播 `anim_drill` + `DiggerRise` 泥土
	/// </summary>
	public void _begin_rise()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_digger_component.gd:102");
	}

	/// <summary>
	/// 出土：-120 → 20（缓出）→ 0（缓入）；前 40 tick 裁掉地下那截
	/// </summary>
	public void _advance_rise(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_digger_component.gd:114");
	}

	public float _rise_altitude()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_digger_component.gd:126");
	}

	/// <summary>
	/// 落地发呆：播 `anim_dizzy`，两圈后起身
	/// </summary>
	public void _begin_stun()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_digger_component.gd:136");
	}

	/// <summary>
	/// 起身：掉头朝右、慢速走、可以啃植物
	/// </summary>
	public void _begin_walking()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_digger_component.gd:147");
	}

	public void _play(string path)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_digger_component.gd:162");
	}
}
