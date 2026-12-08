using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 「打僵尸」的关卡机关：从墓碑里按原版节奏放怪 + 空手点击的锤子判定。
///
/// 分工：
///   · 墓碑的**实体 / 遮挡 / 咬咬碑**在通用部分（`GraveStone` + `BattleManager`）；
///     本类只按波次决定「什么时候补墓碑、什么时候从哪座碑冒出谁」；
///   · 锤子是**光标 + 一次命中**：光标动画在 `HammerCursor`，命中查询 / 头盔结算在
///     `BattleManager.whack_zombie_at()` / `Zombie.take_hammer_hit()`。
///
/// 规则照 `../stabledecompile-master/Lawn/Challenge.cpp` 的 `WhackAZombieSpawning()`：
///   波 = 20 秒窗口；窗口里每隔 0.3~2 秒冒一组（1~3 只），最后 3 秒不再冒；
///   第 12 波 20 只路障 / 铁桶齐出；每波开头把墓碑补到至少 5 座。
///
/// 与原版的差异（数值都写在常量里，方便回归）：
///   · 补墓碑从「波前 1 秒」挪到「波次开始」（`wave_started` 是唯一可靠的波边界）；
///   · 出土时长沿用 `Zombie.RISE_SECONDS`（1.5 秒），原版这一关会压成 0.5 秒；
///   · 砸死掉 3 个 25 阳光的概率 13%（原版窗口 2500~5000 / 30000）。
///
/// 移植自 `src/battle/whack/whack_a_zombie_director.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class WhackAZombieDirector : Node
{
	/// <summary>
	/// 开局 9 座（原版 `WhackAZombieInitialize()`）
	/// </summary>
	public const int INITIAL_GRAVES = 9;

	/// <summary>
	/// 每波补到至少这么多座（原版 `WhackAZombiePlaceGraves(max(1, 5 - count))`）
	/// </summary>
	public const int GRAVE_KEEP = 5;

	/// <summary>
	/// 墓碑只在第 4~9 列（0 起 3~8）
	/// </summary>
	public const int GRAVE_COL_MIN = 3;

	public const int GRAVE_COL_MAX = 8;

	/// <summary>
	/// 最后一波从墓碑里齐出的只数上限（原版 `aZombieCount = 20`）
	/// </summary>
	public const int FINAL_WAVE_COUNT = 20;

	/// <summary>
	/// 最后一波的走路速度上限（原版 `aMaxSpeed = 2`）
	/// </summary>
	public const float FINAL_WAVE_SPEED_CAP = 2.0f;

	/// <summary>
	/// 出土时长（原版 `mPhaseCounter = 50` tick = 0.5 秒；普通关是 1.5 秒）
	/// </summary>
	public const float RISE_SECONDS = 0.5f;

	/// <summary>
	/// 每组只数 / 铁桶 / 路障的阶段权重（原版 `aDoubleChance` 等六张表）
	/// </summary>
	public static readonly Godot.Collections.Array<int> DOUBLE_CHANCE = new Godot.Collections.Array<int> { 0, 30, 10, 10, 15, 18 };

	public static readonly Godot.Collections.Array<int> TRIPLE_CHANCE = new Godot.Collections.Array<int> { 0, 0, 0, 0, 10, 13 };

	public static readonly Godot.Collections.Array<int> PAIL_CHANCE = new Godot.Collections.Array<int> { 0, 0, 0, 10, 15, 15 };

	public static readonly Godot.Collections.Array<int> CONE_CHANCE = new Godot.Collections.Array<int> { 0, 0, 30, 30, 30, 30 };

	/// <summary>
	/// 组间隔（秒）：原版 100→30 / 200→60 tick，按波数线性缩短
	/// </summary>
	public const float GROUP_MIN_START = 1.0f;

	public const float GROUP_MIN_END = 0.3f;

	public const float GROUP_MAX_START = 2.0f;

	public const float GROUP_MAX_END = 0.6f;

	/// <summary>
	/// 一波最后几秒不再冒新怪（原版 `mZombieCountDown &lt; 300` 直接 return）
	/// </summary>
	public const float WAVE_TAIL_SECONDS = 3.0f;

	/// <summary>
	/// 锤子判定半径（原版圆心 = 鼠标上方 20、半径 45）
	/// </summary>
	public const float HAMMER_RADIUS = 45.0f;

	/// <summary>
	/// 锤死掉阳光：原版 `RandRangeInt(2500, 5000)` / 30000，每次 3 个 25 阳光
	/// </summary>
	public const int SUN_DROP_WINDOW = 30000;

	public const int SUN_DROP_MIN = 2500;

	public const int SUN_DROP_MAX = 5000;

	public const int SUN_DROP_COUNT = 3;

	public const int SUN_DROP_VALUE = 25;

	/// <summary>
	/// 音效
	/// </summary>
	public const string SFX_SWING = "res://pak/sounds/swing.ogg";

	public const string SFX_BONK = "res://pak/sounds/bonk.ogg";

	public const string SFX_PLASTIC = "res://pak/sounds/plastichit.ogg";

	public const string SFX_SHIELD = "res://pak/sounds/shieldhit.ogg";

	/// <summary>
	/// 命中特效的层号：压在锤子光标（4091）之上、钱币 / 奖杯（4094）与胜利白场（4095）之下。
	/// 别写 5000 —— Godot 的 `z_index` 上限 4096，超了会报 `Tried to set Z index to an invalid value`。
	/// </summary>
	public const int POW_Z_INDEX = 4093;

	/// <summary>
	/// 命中特效（`Pow.xml`：0.2→0.5 倍、50 tick 淡出）
	/// </summary>
	public static readonly GodotDictionary POW_PARTICLE = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/Pow.png" },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)50.0f },
		{ (Variant)"system_duration", (Variant)50 },
		{ (Variant)"scale_start_min", (Variant)0.2f },
		{ (Variant)"scale_start_max", (Variant)0.2f },
		{ (Variant)"scale_min", (Variant)0.5f },
		{ (Variant)"scale_max", (Variant)0.5f },
		{ (Variant)"alpha_fade_from", (Variant)0.9f },
		{ (Variant)"z_index", (Variant)POW_Z_INDEX },
	};

	public BattleManager manager = null;

	/// <summary>
	/// 锤子光标（宿主建好后注入；`whack_at()` 只负责命中，挥击动画归它）
	/// </summary>
	public HammerCursor cursor = null;

	private Node _host = null;

	/// <summary>
	/// 当前波（1 起）
	/// </summary>
	private int _wave = 0;

	/// <summary>
	/// 是否在「这一波持续冒怪」的窗口里（最后一波齐出完就关）
	/// </summary>
	private bool _spawning = false;

	/// <summary>
	/// 距离下一组还有多久
	/// </summary>
	private float _group_left = 0.0f;

	private RandomNumberGenerator _rng = new RandomNumberGenerator();

	/// <summary>
	/// 接管一场打僵尸：订阅波次，清掉上一场的状态
	/// </summary>
	public bool setup(BattleManager battle_manager, Node host)
	{
		if (battle_manager == null || battle_manager.level == null)
		{
			Log.Error("打僵尸：战斗管理器或关卡定义为空");
			return false;
		}
		manager = battle_manager;
		_host = host;
		_rng.Randomize();
		_wave = 0;
		_spawning = false;
		_group_left = 0.0f;
		var handler = Callable.From<int, int, bool>(_on_wave_started);
		if (!manager.IsConnected(BattleManager.SignalName.wave_started, handler))
		{
			manager.Connect(BattleManager.SignalName.wave_started, handler);
		}
		Log.Info($"打僵尸：机关就绪（墓碑 {manager.get_graves().Count} 座）");
		return true;
	}

	/// <summary>
	/// 停掉放怪（胜负 / 退出关卡时）
	/// </summary>
	public void stop()
	{
		_spawning = false;
		SetProcess(false);
	}

	#region 波次 / 放怪

	public void _on_wave_started(int wave, int total, bool _is_flag)
	{
		if (manager == null)
		{
			return;
		}
		_wave = wave;
		_grow_graves();
		if (wave >= total)
		{
			_spawning = false;
			_spawn_final_wave();
			return;
		}
		_spawning = true;
		// 原版 `mChallengeStateCounter = 1`：开波下一拍就冒第一组
		_group_left = 0.02f;
	}

	public override void _Process(double delta)
	{
		if (!_spawning || manager == null || manager.flow == null)
		{
			return;
		}
		if (!manager.flow.is_running())
		{
			return;
		}
		// 最后一波已经发完 / 进入最后一波的收尾窗口：不再冒新怪
		if (manager.flow.all_waves_are_spawned)
		{
			_spawning = false;
			return;
		}
		if (manager.flow.get_countdown() < WAVE_TAIL_SECONDS)
		{
			return;
		}
		_group_left -= (float)delta;
		if (_group_left > 0.0f)
		{
			return;
		}
		_spawn_group();
		_group_left = _next_group_delay();
	}

	/// <summary>
	/// 每波开头把墓碑补到至少 5 座（原版波前 100 tick 做；这里放在波边界）
	/// </summary>
	public void _grow_graves()
	{
		if (manager == null)
		{
			return;
		}
		var missing = Mathf.Max(1, GRAVE_KEEP - manager.get_graves().Count);
		var columns = new Godot.Collections.Array<GodotDictionary>();
		var remaining = missing;
		while (remaining > 0)
		{
			var col = _rng.RandiRange(GRAVE_COL_MIN, GRAVE_COL_MAX);
			columns.Add(new GodotDictionary
			{
				{ "col", col },
				{ "count", 1 },
			});
			remaining -= 1;
		}
		manager.spawn_graves(columns);
	}

	/// <summary>
	/// 从墓碑里冒一组：只数 / 类型按当前阶段权重掷（原版同一段代码）
	/// </summary>
	public void _spawn_group()
	{
		var graves = _usable_graves();
		if (graves.Count == 0)
		{
			return;
		}
		var phase = Mathf.Clamp((_wave - 1) * 6 / 12, 0, 5);
		var count = 1;
		// 原版两次独立掷：先判 3 只，没中再判 2 只
		if (_rng.RandiRange(0, 99) < TRIPLE_CHANCE[phase])
		{
			count = 3;
		}
		else if (_rng.RandiRange(0, 99) < DOUBLE_CHANCE[phase])
		{
			count = 2;
		}
		count = Mathf.Min(count, graves.Count);
		var zombie_id = _pick_type(phase, count);
		for (var i = 0; i < count; i++)
		{
			var index = _rng.RandiRange(0, graves.Count - 1);
			var grave = graves[index];
			graves.RemoveAt(index);
			var zombie = manager.spawn_zombie_from_grave(zombie_id, grave.lane, grave.col, _wave,
				RISE_SECONDS);
			if (zombie == null)
			{
				continue;
			}
			zombie.set_walk_speed(_roll_speed(_wave));
		}
		Log.Info($"打僵尸：第 {_wave} 波从墓碑冒 {count} 只（阶段 {phase} / 类型 {zombie_id.ToString()}）");
	}

	/// <summary>
	/// 最后一波：剩下的墓碑各冒一只路障 / 铁桶，最多 20 只（原版 `aIsFinalWave` 分支）
	/// </summary>
	public void _spawn_final_wave()
	{
		var graves = _usable_graves();
		if (graves.Count == 0)
		{
			return;
		}
		var count = Mathf.Min(graves.Count, FINAL_WAVE_COUNT);
		for (var i = 0; i < count; i++)
		{
			var index = _rng.RandiRange(0, graves.Count - 1);
			var grave = graves[index];
			graves.RemoveAt(index);
			var zombie_id = _rng.RandiRange(0, 1) == 0 ? "pvz:cone" : "pvz:bucket";
			var zombie = manager.spawn_zombie_from_grave(zombie_id, grave.lane, grave.col, _wave,
				RISE_SECONDS);
			if (zombie == null)
			{
				continue;
			}
			zombie.set_walk_speed(_rng.RandfRange(0.5f, FINAL_WAVE_SPEED_CAP));
		}
		Log.Info($"打僵尸：最后一波从墓碑齐出 {count} 只");
	}

	/// <summary>
	/// 这一波能出怪的墓碑（还立着、没在消失、上面没有正在啃的咬咬碑）
	/// </summary>
	public Godot.Collections.Array<GraveStone> _usable_graves()
	{
		var result = new Godot.Collections.Array<GraveStone>();
		if (manager == null)
		{
			return result;
		}
		foreach (var grave in manager.get_graves())
		{
			if (grave == null || !IsInstanceValid(grave))
			{
				continue;
			}
			if (grave.is_dying() || !grave.is_risen())
			{
				continue;
			}
			var plant = manager.get_plant_at(grave.lane, grave.col);
			if (plant != null && plant.is_alive() && plant.id == "pvz:grave_buster")
			{
				continue;
			}
			result.Add(grave);
		}
		return result;
	}

	/// <summary>
	/// 类型：铁桶只在「不是一次三只」时出（原版 `aZombieCount &lt; 3`）；
	/// 铁桶 / 路障各掷一次（原版两个独立 `RandRangeInt(0, 99)`，不是一张累积表）
	/// </summary>
	public StringName _pick_type(int phase, int count)
	{
		if (count < 3 && _rng.RandiRange(0, 99) < PAIL_CHANCE[phase])
		{
			return "pvz:bucket";
		}
		if (_rng.RandiRange(0, 99) < CONE_CHANCE[phase])
		{
			return "pvz:cone";
		}
		return "pvz:normal";
	}

	/// <summary>
	/// 组间隔：原版 `TodAnimateCurve(1, 12, wave, 100→30 / 200→60, LINEAR)`
	/// </summary>
	public float _next_group_delay()
	{
		var t = Mathf.Clamp((float)(_wave - 1) / 11.0f, 0.0f, 1.0f);
		var min_seconds = Mathf.Lerp(GROUP_MIN_START, GROUP_MIN_END, t);
		var max_seconds = Mathf.Lerp(GROUP_MAX_START, GROUP_MAX_END, t);
		return _rng.RandfRange(min_seconds, max_seconds);
	}

	/// <summary>
	/// 走路速度：原版 `mVelX = RandRangeFloat(0.5, maxSpeed)`，
	/// `maxSpeed = TodAnimateCurve(1, 12, wave, 1, 3, EASE_IN)`（最后一波单独用 2）
	/// </summary>
	public float _roll_speed(int wave)
	{
		var t = Mathf.Clamp((float)(wave - 1) / 11.0f, 0.0f, 1.0f);
		var max_speed = 1.0f + 2.0f * t * t;
		return _rng.RandfRange(0.5f, max_speed);
	}

	#endregion

	#region 锤子

	/// <summary>
	/// 鼠标点在板坐标 [param point] 上：挥一下锤子，命中最近 / 最上层的一只
	///
	/// `HammerCursor` 已经在宿主那边播过挥击；这里只放音效 / 粒子 / 掉阳光。
	/// </summary>
	public void whack_at(Vector2 point)
	{
		if (manager == null)
		{
			return;
		}
		_play_sfx(SFX_SWING);
		var zombie = manager.whack_zombie_at(point, HAMMER_RADIUS);
		if (zombie == null)
		{
			return;
		}
		if (zombie.is_alive())
		{
			// 头盔吃掉了这一下：铁桶金属声 / 路障塑料声
			var helmet = zombie.definition != null ? zombie.definition.helmet_kind : new StringName("");
			_play_sfx(helmet == "bucket" ? SFX_SHIELD : SFX_PLASTIC);
			return;
		}
		_play_sfx(SFX_BONK);
		if (manager.get_map() != null)
		{
			TodParticle.spawn(manager.get_map().get_lawn(),
				point + new Vector2(-3.0f, 9.0f), POW_PARTICLE);
		}
		_drop_sun(zombie);
	}

	/// <summary>
	/// 锤死掉阳光：13% 掉 3 个 25（原版 `DropLootPiece()` 的 3 个袋子）
	/// </summary>
	public void _drop_sun(Zombie zombie)
	{
		if (zombie == null || !IsInstanceValid(zombie))
		{
			return;
		}
		if (_rng.RandiRange(0, SUN_DROP_WINDOW - 1) >= _rng.RandiRange(SUN_DROP_MIN, SUN_DROP_MAX))
		{
			return;
		}
		for (var i = 0; i < SUN_DROP_COUNT; i++)
		{
			CoreEvents.emit(CoreEvents.BATTLE_SUN_SPAWN_REQUESTED, new GodotDictionary
			{
				{
					"position", zombie.Position + new Vector2(_rng.RandfRange(-24.0f, 24.0f),
						-_rng.RandfRange(30.0f, 60.0f) - (float)i * 6.0f)
				},
				{ "value", SUN_DROP_VALUE },
			});
		}
	}

	#endregion

	public void _play_sfx(string path)
	{
		var stream = AssetRegistry.get_audio(path);
		if (stream != null)
		{
			SoundManager.Instance.play_foley(stream);
		}
	}
}
