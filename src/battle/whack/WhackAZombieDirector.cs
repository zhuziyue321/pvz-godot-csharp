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
///   每波**结束前 1 秒**（原版 `mZombieCountDown == 100`）把墓碑补到至少 5 座，首波前不补；
///   最后一波进波后先等 3 秒（`mChallengeStateCounter = 300`）再齐出，最多 20 只路障 / 铁桶；
///   锤死的阳光掉落按僵尸价值 `mZombieValue` 加权，并随当前阳光（200 / 350 / 500）收窄。
///
/// 时间基准：原版按 1/100 秒 tick，这里换算成秒；波边界还是 `BattleFlow` 的
/// `wave_started` / `get_countdown()`（同一个 20 秒倒计时），不另起一套计时。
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
	/// 开局墓碑的列分布（原版 `WhackAZombiePlaceGraves(9)`：第 4~9 列 × 5 行里**不重复**
	/// 挑 9 格，等权；这里先抽格子再折成 `{col, count}`，行仍由 `BattleManager` 随机挑）。
	///
	/// 关卡构造函数里调一次；同一列可能抽到 0~5 座（原版就是这样，不是每列均摊）。
	/// </summary>
	public static Godot.Collections.Array<GodotDictionary> roll_initial_grave_columns(int total)
	{
		var cells = new System.Collections.Generic.List<Vector2I>();
		for (var col = GRAVE_COL_MIN; col <= GRAVE_COL_MAX; col++)
		{
			for (var lane = 0; lane < 5; lane++)
			{
				cells.Add(new Vector2I(col, lane));
			}
		}
		var counts = new int[GRAVE_COL_MAX + 1];
		var count = Mathf.Min(total, cells.Count);
		for (var i = 0; i < count; i++)
		{
			var index = (int)(GD.Randi() % (uint)cells.Count);
			counts[cells[index].X] += 1;
			cells.RemoveAt(index);
		}
		var entries = new Godot.Collections.Array<GodotDictionary>();
		for (var col = GRAVE_COL_MIN; col <= GRAVE_COL_MAX; col++)
		{
			if (counts[col] > 0)
			{
				entries.Add(new GodotDictionary { { "col", col }, { "count", counts[col] } });
			}
		}
		return entries;
	}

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
	/// 波前补碑的提前量（原版 `mZombieCountDown == 100` = 波结束前 1 秒）
	/// </summary>
	public const float REFILL_LEAD_SECONDS = 1.0f;

	/// <summary>
	/// 最后一波进波后到齐出的等待（原版 `mChallengeStateCounter = 300` tick = 3 秒）
	/// </summary>
	public const float FINAL_WAVE_DELAY_SECONDS = 3.0f;

	/// <summary>
	/// 锤子判定半径（原版圆心 = 鼠标上方 20、半径 45）
	/// </summary>
	public const float HAMMER_RADIUS = 45.0f;

	/// <summary>
	/// 锤死掉阳光：原版 `DropLootPiece()` 的 `IsWhackAZombieLevel()` 支 ——
	/// 命中窗口 `RandRangeInt(2500, max) * 僵尸价值`，宽度 30000；每次 3 个 25 阳光
	/// </summary>
	public const int SUN_DROP_WINDOW = 30000;

	public const int SUN_DROP_MIN = 2500;

	/// <summary>
	/// 窗口上限随当前阳光递减（原版 `mSunMoney &lt;= 200 / 350 / 500 / 更高`）
	/// </summary>
	public const int SUN_DROP_MAX_BASE = 5000;

	public const int SUN_DROP_MAX_LOW = 3700;

	public const int SUN_DROP_MAX_MID = 3100;

	public const int SUN_DROP_MAX_HIGH = 2800;

	public const int SUN_DROP_COUNT = 3;

	public const int SUN_DROP_VALUE = 25;

	/// <summary>
	/// 音效
	/// </summary>
	public const string SFX_SWING = "res://pak/sounds/swing.ogg";

	public const string SFX_BONK = "res://pak/sounds/bonk.ogg";

	/// <summary>
	/// 掉阳光的音效（原版 `FOLEY_SPAWN_SUN`，与向日葵产阳光同一个）
	/// </summary>
	public const string SFX_SPAWN_SUN = "res://pak/sounds/throw.ogg";

	/// <summary>
	/// 原版 `FoleyParams::mPitchRange`：每次播放随机升 0~N 个半音
	/// （`TodFoley.cpp`：挥锤 / bonk 2、塑料 5、铁桶 / 掉阳光 10）
	/// </summary>
	public const float PITCH_SWING = 2.0f;

	public const float PITCH_BONK = 2.0f;

	public const float PITCH_PLASTIC = 5.0f;

	public const float PITCH_SHIELD = 10.0f;

	public const float PITCH_SPAWN_SUN = 10.0f;

	/// <summary>
	/// 原版 `FOLEY_SHIELD_HIT` / `FOLEY_PLASTIC_HIT` 各有两个随机样本
	/// （`shieldhit / shieldhit2`、`plastichit / plastichit2`），和子弹命中共用一张表
	/// </summary>
	public static readonly StringName SHIELD_GATE = "whack_shield";

	public static readonly StringName PLASTIC_GATE = "whack_plastic";

	/// <summary>
	/// 命中特效落在 `UILayer`（原版 `RENDER_LAYER_ABOVE_UI`）：压住 HUD / 种子栏 / 金币，
	/// 但仍在锤子（`RenderLayers.UI_CURSOR`）之下、结算面板（`RenderLayers.UI_OVERLAY`）之下
	/// </summary>
	public const int POW_Z_INDEX = RenderLayers.UI_POW;

	/// <summary>
	/// 命中特效（`Pow.xml`：0.2→0.5 倍、7% 寿命内弹到 0.5、50 tick 淡出）
	///
	/// 原版 `AddTodParticle(theX - 3, theY + 9, RENDER_LAYER_ABOVE_UI, PARTICLE_POW)`；
	/// 本作由 [member fx_layer]（`BattleScreen` 的 `UILayer`）承载，坐标先换算成屏幕坐标，
	/// 所以这里直接写 `z_index` —— 同一 CanvasLayer 内和锤子 / HUD 比先后，不是跨层。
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
		/* `ParticleScale .2 .5,7`：7% 寿命（≈3.5 tick）就弹到 0.5，不写就变成整段 50 tick 慢慢胀 */
		{ (Variant)"scale_ramp_end", (Variant)0.07f },
		{ (Variant)"alpha_fade_from", (Variant)0.9f },
		{ (Variant)"z_index", (Variant)POW_Z_INDEX },
	};

	public BattleManager manager = null;

	/// <summary>
	/// 锤子光标（宿主建好后注入；`whack_at()` 只负责命中，挥击动画归它）
	/// </summary>
	public HammerCursor cursor = null;

	/// <summary>
	/// 命中 Pow 的落点（宿主建好后注入 = `BattleScreen` 的 `UILayer`）：
	/// 原版 POW 在 `RENDER_LAYER_ABOVE_UI`，本作挂 UI 层 + 屏幕坐标复刻同一层级；
	/// 空则退回草坪层（缺省粒子带）
	/// </summary>
	public CanvasLayer fx_layer = null;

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

	/// <summary>
	/// 最后一波：离齐出还剩多久（原版 `mChallengeStateCounter = 300`）
	/// </summary>
	private float _final_delay_left = 0.0f;

	/// <summary>
	/// 这一波的「波前补碑」做没做（原版 `mZombieCountDown == 100` 只命中一次）
	/// </summary>
	private bool _refill_done = false;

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
		_final_delay_left = 0.0f;
		_refill_done = false;
		var handler = Callable.From<int, int, bool>(_on_wave_started);
		if (!manager.IsConnected(BattleManager.SignalName.wave_started, handler))
		{
			manager.Connect(BattleManager.SignalName.wave_started, handler);
		}
		manager.sun_changed += _on_sun_changed;
		Log.Info($"打僵尸：机关就绪（墓碑 {manager.get_graves().Count} 座）");
		return true;
	}

	/// <summary>
	/// 停掉放怪（胜负 / 退出关卡时）
	/// </summary>
	public void stop()
	{
		_spawning = false;
		_final_delay_left = 0.0f;
		if (manager != null)
		{
			manager.hold_battle_clear = false;
		}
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
		_refill_done = false;
		if (wave >= total)
		{
			// 原版进最后一波先 `mChallengeStateCounter = 300`：3 秒后才齐出。
			// 这 3 秒里 `mZombieCountDown > 0`，上波最后一只被打死也不能判胜 —— 清场判定先压住
			_spawning = false;
			_final_delay_left = FINAL_WAVE_DELAY_SECONDS;
			manager.hold_battle_clear = true;
			return;
		}
		_spawning = true;
		// 原版 `mChallengeStateCounter = 1`：开波下一拍就冒第一组
		_group_left = 0.02f;
	}

	public override void _Process(double delta)
	{
		// 攒到第一颗阳光 → 整排卡闪（点中一张卡就结束；不依赖放怪窗口，先于下面几支判）
		if (_seed_tutorial == 1 && manager != null && manager.seed_bank != null
			&& manager.seed_bank.selected_index >= 0)
		{
			_seed_tutorial = 2;
			_screen?.get_battle_hud()?.set_tutorial_flash_all(false);
		}
		if (manager == null || manager.flow == null)
		{
			return;
		}
		if (!manager.flow.is_running())
		{
			return;
		}
		if (_final_delay_left > 0.0f)
		{
			_final_delay_left = Mathf.Max(_final_delay_left - (float)delta, 0.0f);
			if (_final_delay_left <= 0.0f)
			{
				_spawn_final_wave();
				// 齐出之后照常判胜：清场判定放开，杀掉这批就结算
				manager.hold_battle_clear = false;
				manager._check_battle_cleared();
			}
			return;
		}
		if (!_spawning)
		{
			return;
		}
		// 最后一波已经发完 / 进入最后一波的收尾窗口：不再冒新怪
		if (manager.flow.all_waves_are_spawned)
		{
			_spawning = false;
			return;
		}
		// 原版 `mZombieCountDown == 100`：波结束前 1 秒把碑补好，下一波第一组就能用；
		// `mCurrentWave > 0` 是原版的门槛 —— 第一波开始前不补（开局就是 9 座）
		if (!_refill_done && _wave >= 1 && manager.flow.get_countdown() <= REFILL_LEAD_SECONDS)
		{
			_refill_done = true;
			_grow_graves();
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
	/// 把墓碑补到至少 5 座（原版 `WhackAZombiePlaceGraves(max(1, 5 - count))`）
	///
	/// 立碑的同时会**铲掉那一格的植物**（原版同一函数里的 `aPlant->Die()`），
	/// 所以第 4~9 列种的土豆雷 / 樱桃有可能被下一波的新碑顶掉。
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
		// 原版 `WhackAZombiePlaceGraves()`：补碑只落位、不撒土也不响（只有过场那一拍才撒）
		manager.spawn_graves(columns, true, silent_rise: true);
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
		// 原版一次 `Rand(100)` 走累积表：先判 3 只，没中再看是否落进「2 只」的区间
		var count_hit = _rng.RandiRange(0, 99);
		if (count_hit < TRIPLE_CHANCE[phase])
		{
			count = 3;
		}
		else if (count_hit < TRIPLE_CHANCE[phase] + DOUBLE_CHANCE[phase])
		{
			count = 2;
		}
		// 原版先定只数、再定类型，最后才把只数截到墓碑数（`aZombieCount` 截断在类型之后），
		// 所以「一次三只但碑不够」时仍然按 3 只那档排除铁桶
		var zombie_id = _pick_type(phase, count);
		count = Mathf.Min(count, graves.Count);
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
	///
	/// **不查「升起来没有」**：原版这两个分支只排除咬咬碑，刚补的碑照样能冒僵尸。
	/// 补碑已经挪到波前 1 秒，正常节奏下第一组出怪时新碑至少升起一半，不会凭空冒怪。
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
			if (grave.is_dying())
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
	/// 铁桶 / 路障共用**一次** `RandRangeInt(0, 99)` 走累积阈值（原版 `aTypeHit` 只掷一次）
	/// </summary>
	public StringName _pick_type(int phase, int count)
	{
		var hit = _rng.RandiRange(0, 99);
		var pail = PAIL_CHANCE[phase];
		if (count < 3 && hit < pail)
		{
			return "pvz:bucket";
		}
		if (hit < pail + CONE_CHANCE[phase])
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
	/// 攒阳光教程的进度：0 = 还没开始、1 = 卡面在闪、2 = 已选过卡（不再管）
	/// （原版 `TUTORIAL_WHACK_A_ZOMBIE_BEFORE_PICK_SEED` → `..._COMPLETED`）
	/// </summary>
	private int _seed_tutorial = 0;

	/// <summary>
	/// 宿主（`BattleScreen`）：HUD 闪卡这些表现件在它身上
	/// </summary>
	private BattleScreen _screen
	{
		get
		{
			var screen = _host as BattleScreen;
			return screen != null && IsInstanceValid(screen) ? screen : null;
		}
	}

	/// <summary>
	/// 攒到第一颗阳光时整排卡开始闪（原版 `Challenge::WhackAZombieUpdate()` 的 `mSunMoney &gt; 0`）
	/// </summary>
	private void _on_sun_changed(int value)
	{
		if (_seed_tutorial != 0 || value <= 0)
		{
			return;
		}
		_seed_tutorial = 1;
		_screen?.get_battle_hud()?.set_tutorial_flash_all(true);
	}

	/// <summary>
	/// 这是不是「最后一波」的预告（原版 `IsWhackAZombieLevel() &amp;&amp; mCurrentWave == mNumWaves - 1`）：
	/// 打僵尸没有旗帜波，靠这一支单独响 SIREN
	/// </summary>
	public bool is_final_wave(int wave)
	{
		return manager != null && manager.flow != null && wave >= manager.flow.wave_count;
	}

	/// <summary>
	/// 僵尸死亡的战利品：先走阳光支（成功就结束），没掷中交给调用方的普通金币那一段
	/// （原版同一个 `aDropHit` 接着算，不是二选一）
	/// </summary>
	/// <returns>true = 已经处理完（含「本来就不该掉」），false = 调用方继续掉普通金币</returns>
	public bool handle_loot(Zombie zombie)
	{
		if (zombie == null || !IsInstanceValid(zombie) || zombie.has_dropped_loot())
		{
			return true;
		}
		return drop_sun_for(zombie);
	}

	/// <summary>
	/// 锤子落点判定（原版 `Challenge::WhackAZombieMouseDown()`）：圆心 = 鼠标上方 20 px，半径 45
	///
	/// 从场上所有活僵尸里挑**画得最靠上**的一只（原版按 render order 从后往前找）：
	/// 命中后调 `Zombie.take_hammer_hit()`（有头盔先吃 900，没有直接死），返回被砸的那只。
	/// </summary>
	private Zombie _whack_zombie_at(Vector2 point, float radius)
	{
		if (manager == null)
		{
			return null;
		}
		var center = point + new Vector2(0.0f, -20.0f);
		Zombie best = null;
		foreach (var zombie in manager.get_zombies())
		{
			if (zombie == null || !IsInstanceValid(zombie) || !zombie.is_alive())
			{
				continue;
			}
			if (!_circle_hits_rect(center, radius, zombie.get_hit_rect()))
			{
				continue;
			}
			if (best == null || zombie.ZIndex >= best.ZIndex)
			{
				best = zombie;
			}
		}
		if (best == null)
		{
			return null;
		}
		best.take_hammer_hit();
		return best;
	}

	/// <summary>
	/// 圆与矩形是否相交（点到矩形最近点 ≤ 半径）
	/// </summary>
	private static bool _circle_hits_rect(Vector2 center, float radius, Rect2 rect)
	{
		var nearest = center.Clamp(rect.Position, rect.Position + rect.Size);
		return center.DistanceTo(nearest) <= radius;
	}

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
		_play_sfx(SFX_SWING, PITCH_SWING);
		var zombie = _whack_zombie_at(point, HAMMER_RADIUS);
		if (zombie == null)
		{
			return;
		}
		if (zombie.is_alive())
		{
			// 头盔吃掉了这一下：铁桶金属声 / 路障塑料声（原版各有两个随机样本，只有这两种盔出声）
			var helmet = zombie.definition != null ? zombie.definition.helmet_kind : new StringName("");
			if (helmet == "bucket")
			{
				_play_variants(BulletImpactEffect.SHIELD_FOLEY, SHIELD_GATE, PITCH_SHIELD);
			}
			else if (helmet == "cone")
			{
				_play_variants(BulletImpactEffect.PLASTIC_FOLEY, PLASTIC_GATE, PITCH_PLASTIC);
			}
			return;
		}
		_play_sfx(SFX_BONK, PITCH_BONK);
		_spawn_pow(point);
		// 原版这里接着调 `mBoard->ClearCursor()`，但 `Challenge::ClearCursor()` 在打僵尸关里
		// 立刻把 `mCursorType` 设回 `CURSOR_TYPE_HAMMER`（`!HasLevelAwardDropped()` 时），
		// 锤子是构造期建好的一只常驻 reanim —— 所以**每锤死一只锤子不会消失**，
		// 只有清场掉奖杯那一下才转成普通光标（本作由 `_level_finished` 收锤）。
		// 战利品不用在这里补：`Zombie.take_hammer_hit()` 走的是 `die_with_loot()`，
		// 已经先 `request_loot()` 进了 `BattleScreen` 的打僵尸支（先判阳光、没中落金币）。
	}

	/// <summary>
	/// 命中 Pow：原版 `AddTodParticle(theX - 3, theY + 9, RENDER_LAYER_ABOVE_UI, PARTICLE_POW)`
	///
	/// 挂了 [member fx_layer] 时把草坪坐标换算成屏幕坐标再挂 UI 层（压 HUD、仍压不过锤子）；
	/// 没挂就退回草坪层（和旧行为一致）。
	/// </summary>
	private void _spawn_pow(Vector2 point)
	{
		var map = manager.get_map();
		if (map == null)
		{
			return;
		}
		var lawn = map.get_lawn();
		if (lawn == null)
		{
			return;
		}
		var world = point + new Vector2(-3.0f, 9.0f);
		if (fx_layer != null)
		{
			TodParticle.spawn(fx_layer, lawn.GetGlobalTransformWithCanvas() * world, POW_PARTICLE);
			return;
		}
		TodParticle.spawn(lawn, world, POW_PARTICLE);
	}

	/// <summary>
	/// 掉阳光（原版 `Zombie::DropLoot()` → `Board::DropLootPiece()` 的打僵尸支）：
	///
	///   命中窗口 = `RandRangeInt(2500, max) * mZombieValue`，掷 `Rand(30000)`；
	///   `max` 随当前阳光收窄：≤200 → 5000、≤350 → 3700、≤500 → 3100、更高 → 2800。
	///   命中就在僵尸中心（x 中点、y 上 1/4）往左排 3 袋，每袋 25。
	///
	/// **所有死亡路径共用**：锤死走 `BattleManager.request_zombie_loot()`，
	/// 炸弹 / 地雷这类走 `BattleScreen` 的战利品回调（`_on_zombie_loot_requested`）再转进来。
	/// 一进来就 `mark_loot_dropped()`，对应原版 `DropLoot()` 先置 `mDroppedLoot`。
	/// </summary>
	/// <returns>这一下有没有真的掉阳光；false 时调用方继续走普通金币那一段（原版顺序）</returns>
	public bool drop_sun_for(Zombie zombie)
	{
		if (zombie == null || !IsInstanceValid(zombie) || zombie.has_dropped_loot())
		{
			return false;
		}
		zombie.mark_loot_dropped();
		var value = Mathf.Max(zombie.get_value(), 1);
		var sun = manager != null && manager.seed_bank != null ? manager.seed_bank.sun : 0;
		var max_hit = sun <= 200 ? SUN_DROP_MAX_BASE
			: sun <= 350 ? SUN_DROP_MAX_LOW
			: sun <= 500 ? SUN_DROP_MAX_MID
			: SUN_DROP_MAX_HIGH;
		var hit = _rng.RandiRange(0, SUN_DROP_WINDOW - 1);
		if (hit < SUN_DROP_MIN * value || hit > max_hit * value)
		{
			return false;
		}
		_play_sfx(SFX_SPAWN_SUN, PITCH_SPAWN_SUN);
		var rect = zombie.get_zombie_rect();
		var center = new Vector2(rect.Position.X + rect.Size.X * 0.5f,
			rect.Position.Y + rect.Size.Y * 0.25f);
		for (var i = 0; i < SUN_DROP_COUNT; i++)
		{
			CoreEvents.emit(CoreEvents.BATTLE_SUN_SPAWN_REQUESTED, new GodotDictionary
			{
				{ "position", center + new Vector2(-20.0f * (i + 1), 0.0f) },
				{ "value", SUN_DROP_VALUE },
			});
		}
		return true;
	}

	#endregion

	public void _play_sfx(string path, float pitchRange = 0.0f)
	{
		var stream = AssetRegistry.get_audio(path);
		if (stream != null)
		{
			SoundManager.Instance.play_foley(stream, 0.0f, default, pitchRange);
		}
	}

	/// <summary>
	/// 一个 FoleyType 有多个随机样本时（原版 `SoundSystemGetNextVariation()` 随机挑一发），
	/// 所有样本共用同一个限流键 —— 0.1 秒内整族只响一次。
	/// </summary>
	private void _play_variants(GodotArray paths, StringName gateKey, float pitchRange)
	{
		if (paths == null || paths.Count == 0)
		{
			return;
		}
		var path = paths[(int)(GD.Randi() % (uint)paths.Count)].AsString();
		var stream = AssetRegistry.get_audio(path);
		if (stream != null)
		{
			SoundManager.Instance.play_foley(stream, 0.0f, gateKey, pitchRange);
		}
	}
}
