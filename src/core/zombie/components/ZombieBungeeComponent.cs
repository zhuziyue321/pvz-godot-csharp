using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 蹦极僵尸（屋顶）：从天上落到一格、停 3 秒、抓走最上面的植物，再升空消失。
///
/// 照原版 `Zombie::UpdateZombieBungee()` 的相位：
///   · `DIVING`：从 600 px 高空落向目标格（原版 `mAltitude` 3000 → 0，画面上限 600 px，
///     8 px/tick ≈ 3.75 秒）；这一段只播 `drop`、不啃、不推进位移，受击框跟着抬高；
///   · `AT_BOTTOM`：落地播 `idle`，原版 `mPhaseCounter = 300`（3 秒）；
///   · `GRABBING`：播 `grab`（播一次停住），播完把这一格最上面的植物交给
///     `BattleManager.steal_plant_at()` 移除（花盆 / 莲叶垫底那层留下）；
///   · `RAISING`：播 `raise`，0.75 秒升到 600 px 后 `DieNoLoot()`（不掉战利品）。
///
/// 目标格由 `BattleManager.pick_bungee_target()` 选（有植物权重 10000 / 空格 1，
/// 跳过墓碑、咬咬碑、玉米加农炮和别的蹦极已盯上的格）。
///
/// 差异 / 裁剪：
///   · 原版被抓住的植物会跟着蹦极一起升空；本作抓走即移除，不画「拎着植物上升」；
///   · 萝卜伞已接：落到保护圈里播 `block` + boing，原地改回升空；
///   · 原版空降时地面有靶心贴图；本作没接；
///   · 原版在抓取过程中被打死会把植物放回，本作植物已经移除（只影响这一种极端时序）。
///
/// 移植自 `src/core/zombie/components/zombie_bungee_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieBungeeComponent : Node
{
	/// <summary>
	/// 进场高度（原版画面上的 600 px 上限；逻辑 mAltitude 3000 只用于时间换算）
	/// </summary>
	public const float ENTRY_HEIGHT = 600.0f;

	/// <summary>
	/// 降落时长（原版 3000 / 8 px per tick = 375 tick）
	/// </summary>
	public const float DIVE_SECONDS = 3.75f;

	/// <summary>
	/// 这一只的进场高度与降落时长（由投放方改；默认 600 px / 3.75 秒）。
	///
	/// 僵王 `BossBungeeSpawn()` 写 `mAltitude = mPosY - 30`：只有 30 px 高、8 px/tick 落，
	/// 约 4 tick（0.04 秒）就落地，和波次蹦极从 600 px 高空吊下来完全不是一回事。
	/// </summary>
	public float start_height = ENTRY_HEIGHT;

	/// <summary>
	/// 从 `start_height` 落到地面的时长（投放方按 30 px / 800 px/s 折算，约 0.0375 秒）
	/// </summary>
	public float dive_seconds = DIVE_SECONDS;

	/// <summary>
	/// 落地停留（原版 `mPhaseCounter = 300`）
	/// </summary>
	public const float IDLE_SECONDS = 3.0f;

	/// <summary>
	/// 升空时长（原版 `mAltitude += 8` 到 600）
	/// </summary>
	public const float RAISE_SECONDS = 0.75f;

	/// <summary>
	/// 抓取动作长度取不到时的兜底
	/// </summary>
	public const float GRAB_FALLBACK_SECONDS = 0.8f;

	/// <summary>
	/// 抓取动作播完到升空之间留一点停顿，别让 grab 末帧直接跳 raise
	/// </summary>
	public const float GRAB_HOLD_SECONDS = 0.2f;

	/// <summary>
	/// 空投落点相对蹦极的横向偏移（原版 `theDroppedZombie-&gt;mPosX = mPosX - 15.0f`）
	/// </summary>
	public const float DROP_X_OFFSET = 15.0f;

	public static readonly Godot.Collections.Array<string> SOUND_SCREAMS = new Godot.Collections.Array<string>
	{
		"res://pak/sounds/bungee_scream.ogg",
		"res://pak/sounds/bungee_scream2.ogg",
		"res://pak/sounds/bungee_scream3.ogg",
	};

	public const string SOUND_GRASSSTEP = "res://pak/sounds/grassstep.ogg";

	public const string SOUND_FLOOP = "res://pak/sounds/floop.ogg";

	public enum Phase
	{
		WAIT,
		DIVING,
		AT_BOTTOM,
		GRABBING,
		RAISING,
		DONE,
	}

	/// <summary>
	/// 本只盯着的格（`x = 列, y = 行`；`x &lt; 0` = 没目标）。
	/// `BattleManager.pick_bungee_target()` 靠它避开「两只蹦极抢同一格」。
	/// </summary>
	public Vector2I target_cell = new Vector2I(-1, -1);

	/// <summary>
	/// 空投模式（5-5 蹦极闪电战）：落地不抓植物，改为把这只僵尸放到目标格
	/// </summary>
	public Zombie drop_carry = null;

	private Zombie _zombie = null;

	private bool _drop_mode = false;

	private Phase _phase = Phase.WAIT;

	private float _timer = 0.0f;

	private float _height = ENTRY_HEIGHT;

	private bool _started = false;

	public void setup(Zombie host)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_bungee_component.gd:69");
	}

	/// <summary>
	/// 配成空投：把 [param carry] 吊到 [param cell]，落地即放下（原版 `Zombie::BungeeDropZombie()`）
	///
	/// 目标格是预设的，不走 `pick_bungee_target()`；被吊的僵尸在降落期间不画（原版
	/// `Zombie::Draw()` 对 `HEIGHT_GETTING_BUNGEE_DROPPED` 直接 return），落地才显示并开走。
	/// </summary>
	public void setup_drop(Zombie carry, Vector2I cell)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_bungee_component.gd:77");
	}

	/// <summary>
	/// 进树后由 `Zombie._start_special_components()` 调：先藏起来，等出生点写完再定位
	/// </summary>
	public void start()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_bungee_component.gd:85");
	}

	/// <summary>
	/// 已经选中一格、还没抓完（`BattleManager` 选目标时用来排重）
	/// </summary>
	public bool has_target()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_bungee_component.gd:95");
	}

	public int get_phase()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_bungee_component.gd:99");
	}

	/// <summary>
	/// 原版 `Zombie::EffectedByDamage()`：只有落到目标格（`BUNGEE_AT_BOTTOM`）与抓取段吃伤害，
	/// 其余相位（等待 / 空降 / 升空 / 已退场）整段免疫
	/// </summary>
	public bool is_hittable()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_bungee_component.gd:105");
	}

	public void _begin()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_bungee_component.gd:109");
	}

	/// <summary>
	/// 空投：把被吊的僵尸先摆到落点、藏起来、按住不动；落地由 [method _release_carry] 放开
	/// </summary>
	public void _stage_carry(float x, int lane)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_bungee_component.gd:148");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_bungee_component.gd:168");
	}

	/// <summary>
	/// 落地：空投模式先放下被吊的僵尸再升空；偷植物模式先看目标格在不在萝卜伞的保护圈里
	/// —— 在就弹回去（原版 `BungeeLanding()` 的 `FindUmbrellaPlant()` 分支：播 boing、
	/// 伞播 `anim_block`、改 `PHASE_BUNGEE_RISING`，不抓植物）；否则回地面高度、播 idle、
	/// 开始 3 秒停留。
	/// </summary>
	public void _land()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_bungee_component.gd:205");
	}

	/// <summary>
	/// 空投落地：被吊的僵尸显形、松手、开走（原版 `mZombieHeight = HEIGHT_ZOMBIE_NORMAL` + `StartWalkAnim(0)`）
	/// </summary>
	public void _release_carry()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_bungee_component.gd:232");
	}

	/// <summary>
	/// 被萝卜伞弹开：伞播 block，蹦极原地改回升空，直接退场
	/// </summary>
	public void _bounce_off_umbrella(Plant umbrella)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_bungee_component.gd:249");
	}

	/// <summary>
	/// 蹦极先离场（被打死 / 场景收尾）也不能把被吊的僵尸留在「藏着 + 按住」的状态
	/// </summary>
	public override void _ExitTree()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_bungee_component.gd:265");
	}

	/// <summary>
	/// 目标格里（含 3×3 斜对角）有没有萝卜伞
	/// </summary>
	public Plant _find_umbrella()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_bungee_component.gd:271");
	}

	/// <summary>
	/// 抓取：播 grab，播完由 `_lift()` 真正移除植物
	/// </summary>
	public void _grab()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_bungee_component.gd:286");
	}

	/// <summary>
	/// 升空：把目标格最上面的植物交给战斗管理器移除，再播 raise 往上走
	/// </summary>
	public void _lift()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_bungee_component.gd:293");
	}

	// 待核对：返回类型拿不准，暂用 Variant
	public Variant _find_map()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_bungee_component.gd:304");
	}

	public void _play(string path)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_bungee_component.gd:313");
	}
}
