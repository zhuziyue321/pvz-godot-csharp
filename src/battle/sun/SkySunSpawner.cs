using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 天降阳光的节拍器：按原版 `Board::UpdateSunSpawning()`（`Lawn/Board.cpp`）的倒计时生成阳光。
///
/// 挂在战斗场景的 `SunLayer` 下（`battle_screen.tscn`），由宿主在 `BattleManager` 装配完成后
/// 调 `setup()` 注入这一场的管理器与场景数据。它只做三件事：
///   1. **该不该掉**：场景数据 `is_day_sun == false`（夜晚关）就不掉，原版 `StageIsNight()`；
///      另外只在 `BattleFlow.Phase.BATTLE` 期间掉（选卡 / 结算阶段不产）；
///   2. **何时掉**：首颗 `RandRangeInt(425, 700)` tick；之后 `min(950, 425 + n*10) + Rand(275)` tick
///      （原版 `SUN_COUNTDOWN` / `SUN_COUNTDOWN_RANGE` / `SUN_COUNTDOWN_MAX`，100 tick 每秒）；
///   3. **掉在哪**：x = `RandRangeInt(100, 649)`，从 y=60 匀速落到 `Rand(250) + 300`；
///      横向 / 落点 / 计时全照原版 `AddCoin(..., COIN_MOTION_FROM_SKY)`。
///
/// 生成出来的 `Sun` 挂到 `SunLayer`（原版 800x600 板坐标；`SunLayer` 由宿主摆到棋盘原点），
/// 被点走后先记进账本的「在途」，飞到卡槽再转成余额 —— 阳光账本仍然只有 `SeedBank` 一份。
///
/// 移植自 `src/battle/sun/sky_sun_spawner.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class SkySunSpawner : Node
{
	/// <summary>
	/// 阳光场景（一颗一颗实例化）
	/// </summary>
	public const string SUN_SCENE = "res://src/battle/sun/sun.tscn";

	/// <summary>
	/// 每颗天降阳光的面值（原版 `COIN_SUN` = 25）
	/// </summary>
	public const int SUN_VALUE = Sun.DEFAULT_VALUE;

	/// <summary>
	/// 天降阳光的倍率（原版 `COIN_SUN` = 1.0）
	/// </summary>
	public const float SUN_SCALE = Sun.DEFAULT_SCALE;

	/// <summary>
	/// 大太阳面值（原版 `COIN_LARGESUN`：`GetSunValue()` = 50）
	/// </summary>
	public const int LARGE_SUN_VALUE = 50;

	/// <summary>
	/// 大太阳倍率（原版 `GetSunScale()` 的 `COIN_LARGESUN` = 2.0）
	/// </summary>
	public const float LARGE_SUN_SCALE = 2.0f;

	/// <summary>
	/// 横向出生范围（原版 `AddCoin(RandRangeInt(100, 649), 60, ...)`）
	/// </summary>
	public const int SPAWN_X_MIN = 100;

	public const int SPAWN_X_MAX = 649;

	/// <summary>
	/// 起始 y（原版 `AddCoin` 的 y = 60，COIN_SUN 没有额外偏移）
	/// </summary>
	public const float SPAWN_START_Y = 60.0f;

	/// <summary>
	/// 落地 y 范围（原版 `mGroundY = Rand(250) + 300`）
	/// </summary>
	public const int GROUND_Y_MIN = 300;

	public const int GROUND_Y_MAX = 549;

	/// <summary>
	/// 原版倒计时常量（tick / 100 每秒）
	/// </summary>
	public const float TICKS_PER_SECOND = 100.0f;

	public const int FIRST_COUNTDOWN_MIN = 425;

	public const int FIRST_COUNTDOWN_MAX = 700;

	public const int COUNTDOWN_BASE = 425;

	public const int COUNTDOWN_RANGE = 275;

	public const int COUNTDOWN_MAX = 950;

	/// <summary>
	/// 这一场的管理器（阳光入账 / 阶段都问它）
	/// </summary>
	private BattleManager _manager = null;

	/// <summary>
	/// 阳光挂哪（战斗场景的 `SunLayer`，坐标 = 原版 800x600 棋盘坐标）
	/// </summary>
	private Control _layer = null;

	/// <summary>
	/// 本场是否掉阳光
	/// </summary>
	private bool _enabled = false;

	/// <summary>
	/// 距下一颗还有多少秒
	/// </summary>
	private float _countdown = 0.0f;

	/// <summary>
	/// 已经掉了几颗（原版 `mNumSunsFallen`，决定下次间隔）
	/// </summary>
	private int _fallen = 0;

	/// <summary>
	/// 掉大太阳（原版 `GAMEMODE_CHALLENGE_SUNNY_DAY` 的天降太阳是 `COIN_LARGESUN`）
	/// </summary>
	private bool _large_sun = false;

	/// <summary>
	/// 宿主注入的「这一下点击归不归阳光」策略（见 `Sun.set_pick_gate()`）
	/// </summary>
	private Callable _pick_gate = default;

	/// <summary>
	/// 随机源（横向 / 落点 / 间隔抖动）
	/// </summary>
	private RandomNumberGenerator _rng = new RandomNumberGenerator();

	/// <summary>
	/// 间隔倍率（默认 1）：死斗时设 3，等于「倒计时 ÷3、掉得更快」（原版 `mSunCountDown /= 3`）
	/// </summary>
	public float countdown_scale = 1.0f;

	/// <summary>
	/// 每次掉落份数（默认 1）：死斗模式 1 设 2（原版 `aSpawnCount = 2`）
	/// </summary>
	public int drop_count = 1;

	/// <summary>
	/// 死斗加速的一次性入口：同时把「正在等的那一颗」也提前，别等完旧间隔才生效
	/// </summary>
	public void set_sudden_scale(float scale, int count)
	{
		countdown_scale = Mathf.Max(1.0f, scale);
		drop_count = Mathf.Max(1, count);
		_countdown /= countdown_scale;
	}

	public override void _Ready()
	{
		SetProcess(false);
	}

	#region 装配

	/// <summary>
	/// 由战斗场景在管理器就绪后调用
	///
	/// [param drop_sky] = 本关要不要天降（`BattleLevel.drop_sky_sun`）；false 只是不掉天空阳光，
	/// 植物产的阳光照样要能落（夜晚关 / 传送带关）。
	/// 返回是否真的会掉天空阳光（false 不是错误）。
	/// </summary>
	public bool setup(BattleManager manager, BattleSceneSetting scene_setting, Control layer, bool drop_sky = true, bool large_sun = false, ulong seed = 0)
	{
		_manager = manager;
		_layer = layer;
		_fallen = 0;
		_large_sun = large_sun;
		if (seed != 0)
		{
			// 联机「可设种子」：同一个种子，天上的阳光同一串时间点 / 落点
			_rng.Seed = seed;
		}
		else
		{
			_rng.Randomize();
		}
		if (_manager == null || _layer == null)
		{
			_enabled = false;
			SetProcess(false);
			Log.Error("天降阳光：管理器或阳光层为空，本关不掉阳光");
			return false;
		}
		_enabled = drop_sky && scene_setting != null && scene_setting.is_day_sun;
		_can_drop_sky = _enabled;
		if (!_enabled)
		{
			SetProcess(false);
			Log.Info($"天降阳光：本关不掉天空阳光（{(scene_setting != null ? scene_setting.id.ToString() : "?")}）");
			return false;
		}
		SetProcess(true);
		_countdown = (float)_rng.RandiRange(FIRST_COUNTDOWN_MIN, FIRST_COUNTDOWN_MAX)
			/ TICKS_PER_SECOND;
		Log.Info($"天降阳光：就绪（首颗 {_countdown:F2} 秒后）");
		return true;
	}

	/// <summary>
	/// 本关能不能掉天空阳光（`setup()` 定下；拉霸要在第一次拉杆前掐住、拉到再放开）
	/// </summary>
	private bool _can_drop_sky = false;

	/// <summary>
	/// 掐住 / 放开天降阳光（原版 `Board::UpdateSunSpawning()` 在 `TUTORIAL_SLOT_MACHINE_PULL`
	/// 期间直接 return —— 拉霸关第一把之前不掉阳光；本关本来就不掉天空阳光时是空操作）
	/// </summary>
	public void set_enabled(bool value)
	{
		if (!_can_drop_sky)
		{
			return;
		}
		_enabled = value;
		SetProcess(value);
	}

	/// <summary>
	/// 注入拾取优先级策略（拿卡 / 放卡不用另行通知：每次点击都会重新问一遍）
	/// </summary>
	public void set_pick_gate(Callable gate)
	{
		_pick_gate = gate;
		foreach (var sun in get_suns())
		{
			sun.set_pick_gate(gate);
		}
	}

	/// <summary>
	/// 场上所有还活着的阳光（不含节拍器自己）
	/// </summary>
	public Godot.Collections.Array<Sun> get_suns()
	{
		var suns = new Godot.Collections.Array<Sun>();
		if (_layer == null || !IsInstanceValid(_layer))
		{
			return suns;
		}
		foreach (Node child in _layer.GetChildren())
		{
			if (child is Sun && IsInstanceValid(child))
			{
				suns.Add((Sun)child);
			}
		}
		return suns;
	}

	/// <summary>
	/// 过关：场上剩下的阳光一起飞进卡槽（原版 `FadeOutLevel()` → `TryAutoCollectAfterLevelAward()`）
	/// </summary>
	public void auto_collect_all()
	{
		foreach (var sun in get_suns())
		{
			sun.auto_collect();
		}
	}

	#endregion

	public override void _Process(double delta)
	{
		if (!_enabled || _manager == null)
		{
			return;
		}
		var flow = _manager.get_flow();
		if (flow == null || flow.phase != BattleFlow.Phase.BATTLE)
		{
			return;
		}
		_countdown -= (float)delta;
		if (_countdown > 0.0f)
		{
			return;
		}
		_spawn_sun();
		_countdown = _next_countdown();
	}

	/// <summary>
	/// 联机客户端的阳光生成闸门：返回 true = 本地一颗都不长（阳光全由房主下发）
	///
	/// 单机 / 房主不挂（null）。这一道闸门**天降与植物共用**（Dream 的 `sun_spawn_gate` 同款）——
	/// 上一版只拦天降、漏了植物，就是「闸门装了没人读」的坑。
	/// </summary>
	public static System.Func<bool> spawn_gate = null;

	/// <summary>
	/// 下一颗的间隔（原版：`min(950, 425 + n*10) + Rand(275)` tick，再按死斗倍率缩短）
	/// </summary>
	public float _next_countdown()
	{
		var base_value = Mathf.Min(COUNTDOWN_MAX, COUNTDOWN_BASE + _fallen * 10);
		var seconds = (float)(base_value + _rng.RandiRange(0, COUNTDOWN_RANGE - 1)) / TICKS_PER_SECOND;
		return seconds / Mathf.Max(1.0f, countdown_scale);
	}

	/// <summary>
	/// 掉一组：默认一颗；死斗模式 1 一次掉两颗（`drop_count = 2`）
	/// </summary>
	public void _spawn_sun()
	{
		if (spawn_gate != null && spawn_gate())
		{
			return;
		}
		// 原版 `mNumSunsFallen++` 每轮只加一次，和掉几份无关
		_fallen += 1;
		for (var index = 0; index < Mathf.Max(1, drop_count); index++)
		{
			_spawn_one_sun();
		}
	}

	private void _spawn_one_sun()
	{
		var sun = _create_sun(_large_sun ? LARGE_SUN_VALUE : SUN_VALUE,
			_large_sun ? LARGE_SUN_SCALE : SUN_SCALE);
		if (sun == null)
		{
			return;
		}
		// 根节点是 reanim 原点，原版的 60x60 左上角要加 CENTER_OFFSET
		var x = (float)_rng.RandiRange(SPAWN_X_MIN, SPAWN_X_MAX) + Sun.CENTER_OFFSET.X;
		var ground_y = (float)_rng.RandiRange(GROUND_Y_MIN, GROUND_Y_MAX)
			+ Sun.CENTER_OFFSET.Y;
		sun.Position = new Vector2(x, SPAWN_START_Y + Sun.CENTER_OFFSET.Y);
		_layer.AddChild(sun);
		sun.begin_fall(ground_y);
	}

	/// <summary>
	/// 植物产阳光（`battle.sun_spawn_requested` 的落地口）：在原位置冒一颗，不做场景昼夜判断
	///
	/// 原版 `AddCoin(mX, mY, COIN_SUN, COIN_MOTION_FROM_PLANT)`：位置是 60x60 框左上角，
	/// 调用方（植物组件）已经换算成根节点坐标，这里不再加偏移。
	/// </summary>
	public Sun spawn_from_plant(Vector2 at, int value, float spawn_scale = Sun.DEFAULT_SCALE)
	{
		if (spawn_gate != null && spawn_gate())
		{
			return null;
		}
		if (_manager == null || _layer == null)
		{
			Log.Warn("植物阳光：阳光层或管理器还没接上，这一颗被丢弃");
			return null;
		}
		var sun = _create_sun(value, spawn_scale);
		if (sun == null)
		{
			return null;
		}
		sun.Position = at;
		_layer.AddChild(sun);
		sun.begin_pop();
		return sun;
	}

	/// <summary>
	/// 联机客户端：照房主的编号 / 位置 / 面值补一颗（不跑 tween，位置随后每帧被快照覆盖）
	///
	/// 走 `_create_sun()` 同一套入账口：客户端点它仍然走 `collect_gate`（上交给房主），
	/// 本地不会记第二笔账。
	/// </summary>
	public Sun spawn_from_host(int drop_id, Vector2 at, int value, float spawn_scale = Sun.DEFAULT_SCALE)
	{
		if (_manager == null || _layer == null)
		{
			return null;
		}
		var sun = _create_sun(value, spawn_scale);
		if (sun == null)
		{
			return null;
		}
		sun.adopt_drop_id(drop_id);
		sun.Position = at;
		_layer.AddChild(sun);
		sun.begin_remote_landed();
		return sun;
	}

	/// <summary>
	/// 教程专属：按关卡给的落点掉一颗阳光（原版 1-1 教学当场掉一颗，不走节拍器）
	///
	/// 与天降阳光同一套实体 / 入账链路，只是横向与落地 y 由关卡脚本指定。
	/// 唯一不同：**落地后不淡出**（`begin_fall(at.y, 0.0)`）。教程流程是「等玩家收走这颗」的线性 await
	/// （`BattleEventWaitAction.Kind.COLLECT_SUN`），阳光自己 7.5 秒后消失 = 教程永远等不到、进度卡死；
	/// 原版那颗也 750 tick 后消失，但原版教程不等它（提示条挂着、后面的天降阳光照旧），本作教程排开战
	/// 之前、节拍器还没启动，场上不会再掉第二颗，所以这里必须把它留到被点走。
	/// </summary>
	public Sun spawn_tutorial(Vector2 at, int value)
	{
		// 教程那颗也归闸门管：联机客户端点了它只会走 `collect_gate` 上传、本地不计数
		// （`get_tutorial_progress` 的 `COLLECT_SUN` 在客户端本来就等不到），留着只是多一颗点不动的太阳
		if (spawn_gate != null && spawn_gate())
		{
			return null;
		}
		if (_manager == null || _layer == null)
		{
			Log.Warn("教程阳光：阳光层还没接上，这一颗被丢弃");
			return null;
		}
		var sun = _create_sun(value, SUN_SCALE);
		if (sun == null)
		{
			return null;
		}
		sun.Position = new Vector2(at.X, SPAWN_START_Y + Sun.CENTER_OFFSET.Y);
		_layer.AddChild(sun);
		sun.begin_fall(at.Y, 0.0f);
		return sun;
	}

	/// <summary>
	/// 造一颗阳光并接上入账口（不入树：位置 / 运动由调用方给）
	/// </summary>
	public Sun _create_sun(int value, float spawn_scale)
	{
		var instance = AssetRegistry.instantiate(SUN_SCENE);
		var sun = instance as Sun;
		if (sun == null)
		{
			Log.Error($"阳光：阳光场景实例化失败（{SUN_SCENE}）");
			if (instance != null)
			{
				instance.Free();
			}
			return null;
		}
		sun.setup(value, _get_collect_target(), spawn_scale);
		sun.set_pick_gate(_pick_gate);
		sun.picking += _on_sun_picking;
		sun.collected += _on_sun_collected;
		return sun;
	}

	/// <summary>
	/// 被点走的那一刻：记进账本的「在途」（原版 `CountSunBeingCollected()`），
	/// 于是这一拍卡面就解灰、种子包能拿起来，不必等飞到
	/// </summary>
	public void _on_sun_picking(int value)
	{
		if (_manager != null)
		{
			_manager.add_pending_sun(value);
		}
	}

	/// <summary>
	/// 飞到卡槽：在途转余额，并让刚够买的卡闪一下（原版 `ScoreCoin()` → `FlashIfReady()`）
	/// </summary>
	public void _on_sun_collected(int value)
	{
		if (_manager != null)
		{
			_manager.collect_sun(value);
		}
	}

	/// <summary>
	/// 卡槽目标点：原版 `UpdateCollected()` 的 `aDestX = 15` / `aDestY = 0`（60x60 左上角）
	/// </summary>
	public Vector2 _get_collect_target()
	{
		return new Vector2(15.0f, 0.0f) + Sun.CENTER_OFFSET;
	}
}
