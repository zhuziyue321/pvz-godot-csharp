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
	/// 本次下潜已经叫过（原版 `PHASE_BUNGEE_DIVING_SCREAMING`，只叫一次）
	/// </summary>
	private bool _screamed = false;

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

	/// <summary>
	/// 原版 `BungeeLanding()`：`mAltitude &lt; 1500` 才尖叫（原版起跳高度 `BUNGEE_ZOMBIE_HEIGHT = 3000`，
	/// 即掉到一半；本项目 `ENTRY_HEIGHT = 600`，按 3000:600 折算 → 300）。
	/// 僵王关（`IsFinalBossLevel()`）不叫，走下面 `dive_seconds` 的旁路。
	/// </summary>
	public const float SCREAM_HEIGHT = 300.0f;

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
		_zombie = host;
	}

	/// <summary>
	/// 配成空投：把 [param carry] 吊到 [param cell]，落地即放下（原版 `Zombie::BungeeDropZombie()`）
	///
	/// 目标格是预设的，不走 `pick_bungee_target()`；被吊的僵尸在降落期间不画（原版
	/// `Zombie::Draw()` 对 `HEIGHT_GETTING_BUNGEE_DROPPED` 直接 return），落地才显示并开走。
	/// </summary>
	public void setup_drop(Zombie carry, Vector2I cell)
	{
		drop_carry = carry;
		target_cell = cell;
		_drop_mode = true;
	}

	/// <summary>
	/// 进树后由 `Zombie._start_special_components()` 调：先藏起来，等出生点写完再定位
	/// </summary>
	public void start()
	{
		if (_started)
		{
			return;
		}
		_started = true;
		if (_zombie != null)
		{
			_zombie.Visible = false;
		}
		Callable.From(_begin).CallDeferred();
	}

	/// <summary>
	/// 已经选中一格、还没抓完（`BattleManager` 选目标时用来排重）
	/// </summary>
	public bool has_target()
	{
		return target_cell.X >= 0 && _phase != Phase.DONE;
	}

	public int get_phase()
	{
		return (int)_phase;
	}

	/// <summary>
	/// 原版 `Zombie::EffectedByDamage()`：只有落到目标格（`BUNGEE_AT_BOTTOM`）与抓取段吃伤害，
	/// 其余相位（等待 / 空降 / 升空 / 已退场）整段免疫
	/// </summary>
	public bool is_hittable()
	{
		return _phase == Phase.AT_BOTTOM || _phase == Phase.GRABBING;
	}

	/// <summary>
	/// 还在空中（等待 / 下降 / 升空）：影子要跟着高度走（原版 `mAltitude` 一直是正数）
	/// </summary>
	public bool is_airborne_phase()
	{
		return _height > 0.5f;
	}

	public void _begin()
	{
		if (_zombie == null || !GodotObject.IsInstanceValid(_zombie) || !_zombie.is_alive())
		{
			return;
		}
		Vector2I cell = target_cell;
		if (cell.X < 0)
		{
			Callable service = _zombie.bungee_target_service;
			if (service.Target == null && service.Delegate == null)
			{
				Log.Warn("蹦极僵尸：没有注入选目标服务，直接退场");
				_zombie.disappear("bungee_no_service");
				return;
			}
			cell = service.Call().AsVector2I();
			target_cell = cell;
		}
		if (cell.X < 0)
		{
			Log.Info("蹦极僵尸：找不到可落的目标格，直接退场");
			_zombie.disappear("bungee_no_target");
			return;
		}
		BattleMap map = _find_map();
		int lane = cell.Y;
		_zombie.set_cell(lane);
		float x = 0.0f;
		float y = _zombie.Position.Y;
		if (map != null)
		{
			x = map.grid_to_pixel(cell.X, lane).X;
			y = map.get_zombie_y(x, lane);
		}
		_zombie.Position = new Vector2(x, y);
		_zombie.set_motion_hold(true);
		_zombie.set_eat_blocked(true);
		_zombie.set_visual_offset(-start_height);
		if (_zombie.shadow != null)
		{
			_zombie.shadow.Visible = false;
		}
		_zombie.play_bungee_drop();
		if (_drop_mode)
		{
			_stage_carry(x, lane);
		}
		_zombie.Visible = true;
		_phase = Phase.DIVING;
		_timer = dive_seconds;
		_screamed = false;
	}

	/// <summary>
	/// 空投：把被吊的僵尸先摆到落点、藏起来、按住不动；落地由 [method _release_carry] 放开
	/// </summary>
	public void _stage_carry(float x, int lane)
	{
		Zombie carry = drop_carry;
		if (carry == null || !GodotObject.IsInstanceValid(carry))
		{
			return;
		}
		carry.set_cell(lane);
		BattleMap map = _find_map();
		float y = carry.Position.Y;
		if (map != null)
		{
			y = map.get_zombie_y(x - DROP_X_OFFSET, lane);
		}
		carry.Position = new Vector2(x - DROP_X_OFFSET, y);
		carry.set_motion_hold(true);
		carry.set_eat_blocked(true);
		// 跟着蹦极的高度一起抬上去：落地前既看不见也打不到（原版 mAltitude 抬受击框）
		carry.set_visual_offset(-ENTRY_HEIGHT);
		carry.Visible = false;
		if (carry.shadow != null)
		{
			carry.shadow.Visible = false;
		}
	}

	public override void _Process(double delta)
	{
		if (_zombie == null || !GodotObject.IsInstanceValid(_zombie))
		{
			return;
		}
		if (!_zombie.is_alive())
		{
			// 吊着僵尸时被打死：先把被吊的那只放开，别让它永远藏着拖住清场
			if (_drop_mode && _phase != Phase.DONE)
			{
				_release_carry();
				_phase = Phase.DONE;
			}
			return;
		}
		switch (_phase)
		{
			case Phase.DIVING:
				_timer -= (float)delta;
				_height = start_height * Mathf.Clamp(_timer / Mathf.Max(dive_seconds, 0.001f), 0.0f, 1.0f);
				_zombie.set_visual_offset(-_height);
				// 原版在 `mAltitude < 1500` 那一拍才叫（僵王关 `IsFinalBossLevel()` 不叫；
				// 僵王放的那只 `dive_seconds` 只有 0.04 秒，用这个口径把两种区分开）
				if (!_screamed && _height <= SCREAM_HEIGHT && dive_seconds >= 0.5f)
				{
					_screamed = true;
					_play(SOUND_SCREAMS[(int)(GD.Randi() % (uint)SOUND_SCREAMS.Count)]);
				}
				if (_timer <= 0.0f)
				{
					_land();
				}
				break;
			case Phase.AT_BOTTOM:
				_timer -= (float)delta;
				if (_timer <= 0.0f)
				{
					_grab();
				}
				break;
			case Phase.GRABBING:
				_timer -= (float)delta;
				if (_timer <= 0.0f)
				{
					_lift();
				}
				break;
			case Phase.RAISING:
				_timer -= (float)delta;
				_height = ENTRY_HEIGHT * (1.0f - Mathf.Clamp(_timer / RAISE_SECONDS, 0.0f, 1.0f));
				_zombie.set_visual_offset(-_height);
				if (_timer <= 0.0f)
				{
					_phase = Phase.DONE;
					_zombie.disappear("bungee_leave");
				}
				break;
		}
	}

	/// <summary>
	/// 落地：空投模式先放下被吊的僵尸再升空；偷植物模式先看目标格在不在萝卜伞的保护圈里
	/// —— 在就弹回去（原版 `BungeeLanding()` 的 `FindUmbrellaPlant()` 分支：播 boing、
	/// 伞播 `anim_block`、改 `PHASE_BUNGEE_RISING`，不抓植物）；否则回地面高度、播 idle、
	/// 开始 3 秒停留。
	/// </summary>
	public void _land()
	{
		if (_drop_mode)
		{
			_release_carry();
			_height = 0.0f;
			_zombie.set_visual_offset(0.0f);
			if (_zombie.shadow != null)
			{
				_zombie.shadow.Visible = false;
			}
			_zombie.play_bungee_raise();
			_phase = Phase.RAISING;
			_timer = RAISE_SECONDS;
			_play(SOUND_GRASSSTEP);
			return;
		}
		Plant umbrella = _find_umbrella();
		if (umbrella != null)
		{
			_bounce_off_umbrella(umbrella);
			return;
		}
		_height = 0.0f;
		_zombie.set_visual_offset(0.0f);
		if (_zombie.shadow != null)
		{
			_zombie.shadow.Visible = true;
		}
		_zombie.play_bungee_idle();
		_phase = Phase.AT_BOTTOM;
		_timer = IDLE_SECONDS;
		_play(SOUND_GRASSSTEP);
	}

	/// <summary>
	/// 空投落地：被吊的僵尸显形、松手、开走（原版 `mZombieHeight = HEIGHT_ZOMBIE_NORMAL` + `StartWalkAnim(0)`）
	/// </summary>
	public void _release_carry()
	{
		Zombie carry = drop_carry;
		drop_carry = null;
		if (carry == null || !GodotObject.IsInstanceValid(carry))
		{
			return;
		}
		if (!carry.is_alive() || !carry.IsInsideTree())
		{
			return;
		}
		carry.set_visual_offset(0.0f);
		carry.Visible = true;
		carry.set_motion_hold(false);
		carry.set_eat_blocked(false);
		if (carry.shadow != null)
		{
			carry.shadow.Visible = true;
		}
		carry.play_walk(0.0f);
	}

	/// <summary>
	/// 被萝卜伞弹开：伞播 block，蹦极原地改回升空，直接退场
	/// </summary>
	public void _bounce_off_umbrella(Plant umbrella)
	{
		if (umbrella.behavior is PlantUmbrellaComponent component)
		{
			component.block();
		}
		_play(PlantUmbrellaComponent.BOUNCE_SOUND);
		_height = 0.0f;
		_zombie.set_visual_offset(0.0f);
		if (_zombie.shadow != null)
		{
			_zombie.shadow.Visible = false;
		}
		_zombie.play_bungee_raise();
		_phase = Phase.RAISING;
		_timer = RAISE_SECONDS;
		Log.Info("蹦极僵尸：目标格被萝卜伞挡住，弹回升空");
	}

	/// <summary>
	/// 蹦极先离场（被打死 / 场景收尾）也不能把被吊的僵尸留在「藏着 + 按住」的状态
	/// </summary>
	public override void _ExitTree()
	{
		if (_drop_mode)
		{
			_release_carry();
		}
	}

	/// <summary>
	/// 目标格里（含 3×3 斜对角）有没有萝卜伞
	/// </summary>
	public Plant _find_umbrella()
	{
		Node parent = _zombie.GetParent();
		if (parent == null)
		{
			return null;
		}
		foreach (Node child in parent.GetChildren())
		{
			if (child is not Plant plant || !plant.is_alive())
			{
				continue;
			}
			if (plant.behavior is PlantUmbrellaComponent component
				&& component.protects_cell(target_cell.Y, target_cell.X))
			{
				return plant;
			}
		}
		return null;
	}

	/// <summary>
	/// 抓取：播 grab，播完由 `_lift()` 真正移除植物
	/// </summary>
	public void _grab()
	{
		float seconds = _zombie.play_bungee_grab();
		_phase = Phase.GRABBING;
		_timer = Mathf.Max(seconds, GRAB_FALLBACK_SECONDS) + GRAB_HOLD_SECONDS;
	}

	/// <summary>
	/// 升空：把目标格最上面的植物交给战斗管理器移除，再播 raise 往上走
	/// </summary>
	public void _lift()
	{
		Callable steal = _zombie.bungee_steal_service;
		if (steal.Target != null || steal.Delegate != null)
		{
			steal.Call(target_cell.Y, target_cell.X);
		}
		if (_zombie.shadow != null)
		{
			_zombie.shadow.Visible = false;
		}
		_zombie.play_bungee_raise();
		_phase = Phase.RAISING;
		_timer = RAISE_SECONDS;
		_play(SOUND_FLOOP);
	}

	/// <summary>从父链上找战斗地图（蹦极落地 / 空投放怪要按格换算）；不在战场里返回 null</summary>
	public BattleMap _find_map()
	{
		Node node = _zombie.GetParent();
		while (node != null)
		{
			if (node is BattleMap map)
			{
				return map;
			}
			node = node.GetParent();
		}
		return null;
	}

	public void _play(string path)
	{
		if (_zombie == null || !_zombie.IsInsideTree())
		{
			return;
		}
		var stream = AssetRegistry.get_audio(path);
		if (stream == null)
		{
			Log.Warn($"蹦极僵尸：缺少音效 {path}");
			return;
		}
		SoundManager.Instance.play_foley(stream);
	}
}
