using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 每场一个的**出怪执行器**：把 `ZombieWaves` 算出来的一波清单放进场。
///
/// 分工：
///   · 「这一波出哪些僵尸」= `ZombieWaves.build_wave()`（纯数据，允许种类取关卡脚本的
///     `allowed_zombies`）；
///   · 「放在哪一行」= 本类（水面 / 屋顶 / 舞王的行限制，原版
///     `Board::RowCanHaveZombieType()`）；
///   · 「建实体 / 入树 / 登记」= `BattleManager.spawn_zombie()`。
///
/// 进场口径（原版 `Zombie::ZombieInitialize()` + `Board::SpawnZombieWave()`）：
/// 一波同帧全部生成，位置只在 0~40 像素里随机错开；旗帜波再整体往场外挪 40 像素。
///
/// 与原版的差异：
///   · 割草机行保护已接（原版 `mWaveRowGotLawnMowered` 的 0.01 / 0.5 权重）；
///   · 钉耙吸引已接（原版 `RAKE_ATTRACTING → RAKE_WAITING`），其余可用行仍按权重随机。
///
/// 泳池行的僵尸不再换类型：类型照旧（路障 / 铁桶 / 旗帜都保留），走进水道由
/// `ZombiePoolComponent` 按原版 `CheckForPool()` 挂上 `Zombie_duckytube` 部件
/// （`pvz:ducky_tube` 只留给展示僵尸的「鸭子救生圈」那一只）。
///
/// 移植自 `src/core/battle/zombie_spawner.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieSpawner : Node
{
	/// <summary>
	/// 原版 `ZOMBIE_START_RANDOM_OFFSET`：一波内每只的入场错开（像素）
	/// </summary>
	public const float SPAWN_RANDOM_OFFSET = 40.0f;

	/// <summary>
	/// 原版旗帜波额外往场外挪的像素（`if (IsFlagWave) mPosX += 40.0f`）
	/// </summary>
	public const float FLAG_WAVE_EXTRA_OFFSET = 40.0f;

	/// <summary>
	/// 前几波水面只出纯水生僵尸（原版 `RowCanHaveZombieType()` 的 `aCurrentWave &lt; 5`）
	/// </summary>
	public const int FIRST_POOL_SAFE_WAVES = 5;

	/// <summary>
	/// 原版 `Board::CanAddBobSled()`：至少有一行的冰道已进入这个 x 以内（`mIceMinX &lt; 700`）
	/// </summary>
	public const float BOBSLED_MIN_ICE_X = 700.0f;

	/// <summary>
	/// 原版 `SpawnZombieWave()` 放不了雪橇车时改放的普通僵尸数（`MAX_ZOMBIE_FOLLOWERS = 4`）
	/// </summary>
	public const int BOBSLED_REPLACEMENT_COUNT = 4;

	/// <summary>
	/// 本场管理器（进程内唯一入口；随战斗场景销毁）
	/// </summary>
	public BattleManager manager = null;

	/// <summary>
	/// 注册表集合（`ZombieWaves` / 类型替换用）
	/// </summary>
	private ModRegistries _registries = null;

	/// <summary>
	/// 本关允许出现的僵尸（`BattleLevel.allowed_zombies` 解析结果）
	/// </summary>
	private Godot.Collections.Array<StringName> _allowed = new Godot.Collections.Array<StringName> {  };

	/// <summary>
	/// 开战覆盖的首周目波数（-1 = 用关卡字段；`set_battle_overrides()` 写）
	/// </summary>
	private int _wave_count_override = -1;

	/// <summary>
	/// 本波放出的僵尸（调试 / 关卡脚本读）
	/// </summary>
	private Godot.Collections.Array<Zombie> _wave_zombies = new Godot.Collections.Array<Zombie> {  };

	/// <summary>
	/// 整关出怪表（setup 时一次性预生成；每项一波）
	///
	/// 原版 `Board::PickZombieWaves()` 在开场就把 `mZombiesInWave` 填满，
	/// 展示僵尸按这份表统计；本作同样在开战前预生成，波次开始时直接取用。
	/// </summary>
	private Godot.Collections.Array<GodotArray> _wave_plan = new Godot.Collections.Array<GodotArray> {  };

	private RandomNumberGenerator _rng;

	/// <summary>原版 `CanSpawnYetis()` 在本场开局时的快照（雪人固定登场 / 随机池 &amp; 预览共用）</summary>
	private bool _can_spawn_yeti = false;

	/// <summary>原版 `mSawYeti`：上一局杀掉雪人后立刻重开，这一场不再安排固定雪人（随机池仍可抽到）</summary>
	private bool _yeti_blocked = false;

	/// <summary>
	/// 接管一场战斗：取本关允许列表并订阅 `wave_started`
	///
	/// 反过来的装配顺序不行：`BattleManager` 必须在 `setup()` 之后、开打之前就绪，
	/// 否则第一波的 `wave_started` 会漏掉（宿主的 `_ready()` 里先建管理器再建本类）。
	/// </summary>
	public bool setup(BattleManager battle_manager, ModRegistries registries)
	{
		if (battle_manager == null || battle_manager.level == null)
		{
			Log.Error("出怪系统：战斗管理器或关卡定义为空，无法建立");
			return false;
		}
		manager = battle_manager;
		_registries = registries;
		_rng ??= new RandomNumberGenerator();
		_rng.Randomize();
		_allowed = manager.level.get_allowed_zombies(registries);
		// 原版 `InitZombieWaves()`：`PickZombieWaves()` 读上一局重开带来的 `mSawYeti`，随后清回 false；
		// `mKilledYeti` 属于每一局，新开一场从 false 起算
		_yeti_blocked = Adventure0410.consume_pending_saw_yeti();
		_can_spawn_yeti = AdventureProgress.can_spawn_yetis();
		Adventure0410.killed_yeti_this_battle = false;
		// 打僵尸没有常规出怪表：僵尸由关卡脚本从墓碑里一只只放（见 `WhackAZombieDirector`）
		if (manager.level != null && manager.level.is_whack_a_zombie)
		{
			_wave_plan.Clear();
			Log.Info("出怪系统：打僵尸关跳过常规出怪表（墓碑放怪由关卡接管）");
			return true;
		}
		_build_wave_plan();
		var callback = Callable.From<int, int, bool>(_on_wave_started);
		if (!manager.IsConnected(BattleManager.SignalName.wave_started, callback))
			manager.Connect(BattleManager.SignalName.wave_started, callback);
		Log.Info(string.Format("出怪系统：就绪（{0} / 允许 {1} 种僵尸 / 共 {2} 波）",
			manager.level.level_id.ToString(), _allowed.Count,
			manager.level.get_wave_count(manager.round_index)));
		return true;
	}

	/// <summary>
	/// 整关出怪表（按波次；展示僵尸 / 调试探针读）
	/// </summary>
	public Godot.Collections.Array<GodotArray> get_wave_plan()
	{
		return _wave_plan;
	}

	/// <summary>
	/// 展示僵尸用的整关清单（摊平所有波次；预览自己按原版规则过滤旗帜 / 雪人等）
	/// </summary>
	public Godot.Collections.Array<StringName> get_preview_zombie_ids()
	{
		var ids = new Godot.Collections.Array<StringName>();
		foreach (var wave in _wave_plan)
		{
			foreach (var id in wave)
				ids.Add(new StringName(id.AsString()));
		}
		return ids;
	}

	/// <summary>
	/// 本波已经放出的僵尸（宿主 / 调试探针用；波与波之间会被下一波覆盖）
	/// </summary>
	public Godot.Collections.Array<Zombie> get_wave_zombies()
	{
		var out_list = new Godot.Collections.Array<Zombie>();
		foreach (var zombie in _wave_zombies)
		{
			if (GodotObject.IsInstanceValid(zombie))
				out_list.Add(zombie);
		}
		return out_list;
	}

	/// <summary>
	/// 手工放一波（关卡脚本做「固定登场」时可以直接调；`is_flag` 只影响入场偏移）
	///
	/// [param wave_number] 同时写进 `Zombie.from_wave`：波次提前发波按它统计「本波还剩多少血」，
	/// 关卡脚本补放的僵尸也该记在当波，否则会拖住下一波的提前触发。
	/// </summary>
	public Godot.Collections.Array<Zombie> spawn_wave(Godot.Collections.Array<StringName> zombie_ids, int wave_number, bool is_flag = false)
	{
		_wave_zombies.Clear();
		if (manager == null || !GodotObject.IsInstanceValid(manager))
			return _wave_zombies;
		var extra = is_flag ? FLAG_WAVE_EXTRA_OFFSET : 0.0f;
		foreach (var zombie_id in zombie_ids)
		{
			// 原版 `SpawnZombieWave()`：抽到雪橇车但全场没有可用冰道（`CanAddBobSled() == false`，
			// 至少一行 `mIceMinX < 700` 才算有）→ 改放 4 只普通僵尸，每只各自选行
			if (zombie_id == "pvz:bobsled" && !_can_add_bobsled())
			{
				for (int count = 0; count < BOBSLED_REPLACEMENT_COUNT; count++)
				{
					var normal_lane = _pick_lane("pvz:normal", wave_number);
					var normal = manager.spawn_zombie("pvz:normal", normal_lane, extra, wave_number);
					if (normal != null)
						_wave_zombies.Add(normal);
				}
				continue;
			}
			var lane = _pick_lane(zombie_id, wave_number);
			var zombie = manager.spawn_zombie(zombie_id, lane, extra, wave_number);
			if (zombie != null)
				_wave_zombies.Add(zombie);
		}
		Log.Info(string.Format("出怪系统：第 {0} 波放出 {1}/{2} 只（{3}）",
			wave_number, _wave_zombies.Count, zombie_ids.Count, is_flag ? "旗帜波" : "普通波"));
		return _wave_zombies;
	}

	/// <summary>
	/// 开战覆盖（`BattleEventStartBattle` → `battle_screen.apply_battle_overrides()` 调）
	///
	/// 关卡脚本在流程里 `start_battle(wave_count, allowed_zombies)` 显式传数时，波数 / 允许表
	/// 到开打前一刻才定；这里按覆盖值把整关计划重生成一遍，展示僵尸仍用进关时那份。
	/// [param wave_count] 首周目波数（-1 = 用关卡字段），换算仍走 `BattleLevel.convert_wave_count()`。
	/// </summary>
	public void set_battle_overrides(int wave_count, Godot.Collections.Array<StringName> allowed)
	{
		_wave_count_override = wave_count;
		if (allowed != null && allowed.Count > 0)
			_allowed = allowed;
		_build_wave_plan();
	}

	/// <summary>
	/// 本局实际波数（覆盖优先，其次关卡字段的二周目换算）
	/// </summary>
	public int _resolve_wave_count()
	{
		if (manager == null || manager.level == null)
			return 0;
		if (_wave_count_override > 0)
			return manager.level.convert_wave_count(_wave_count_override, manager.round_index);
		return manager.level.get_wave_count(manager.round_index);
	}

	#region 内部：订流程

	/// <summary>
	/// 开场预生成整关出怪表（原版 `PickZombieWaves()` 在进关时就填好 `mZombiesInWave`）
	///
	/// 提前算好有两个好处：展示僵尸统计的就是真正会出的僵尸；波次开始时不再掷骰，
	/// 重开同一局也走同一份表。
	/// </summary>
	public void _build_wave_plan()
	{
		_wave_plan.Clear();
		if (manager == null || manager.level == null)
			return;
		// 生存 / 坚不可摧：整关计划按「一阶一份」算，第 1 阶由这里建，后面每阶由 `rebuild_survival_stage()`
		if (manager.level.is_survival || manager.level.is_last_stand)
		{
			_build_survival_plan(0);
			return;
		}
		var total = _resolve_wave_count();
		if (total <= 0)
			return;
		var flow = manager.get_flow();
		for (int wave = 1; wave <= total; wave++)
		{
			// `BattleFlow.is_flag_wave()` 是 1 起口径（`_spawn_next_wave()` 直接传 wave）
			var is_flag = flow != null && flow.is_flag_wave(wave);
			// 关卡脚本的「固定客串」钩子（4-10 中段的雪人）：生成规则仍在 `ZombieWaves`，
			// 这里只让关卡在成表之后加 / 减一只，别把点数重算一遍
			var ids = ZombieWaves.build_wave(_registries, _allowed,
				manager.level.adventure_level, manager.round_index,
				wave, is_flag, total, _rng,
				manager.level.zombie_points_multiplier,
				manager.level.respect_zombie_first_wave,
				new GodotDictionary
				{
					{ "can_spawn_yeti", _can_spawn_yeti },
					{ "yeti_blocked", _yeti_blocked },
					{ "yeti_in_random", _yeti_in_random() },
					{ "mini_boss", manager.level.is_mini_boss },
					{ "final_boss", manager.level.is_final_boss },
					{ "flag_wave_plain", manager.level.flag_wave_spawns_plain_zombies },
					{ "ignore_zombie_value", manager.level.ignore_zombie_value },
					{ "bowling", manager.level.is_bowling },
					{ "column", manager.level.column_waves },
				});
			var decorated = manager.level.decorate_wave(ids, wave, total, manager.round_index);
			var wave_array = new GodotArray();
			foreach (var id in decorated)
				wave_array.Add(id);
			_wave_plan.Add(wave_array);
		}
	}

	/// <summary>
	/// 生存换阶：按新一阶的允许表重生成整阶计划（原版 `InitSurvivalStage() → InitZombieWaves()`）
	///
	/// 计划只覆盖「这一阶的 10 / 20 波」，波号 1 起；跨阶的波号只喂给点数公式，
	/// 所以第 2 阶第 1 波的点数 = `(10) * 2 / 5 + 1`（普通），与原版一致。
	/// </summary>
	public void rebuild_survival_stage(int stage)
	{
		if (manager == null || manager.level == null
			|| (!manager.level.is_survival && !manager.level.is_last_stand))
			return;
		_build_survival_plan(stage);
		Log.Info(string.Format("出怪系统：生存第 {0} 阶计划就绪（允许 {1} 种 / {2} 波）",
			stage + 1, _allowed.Count, _wave_plan.Count));
	}

	/// <summary>
	/// 本场随机池是否挂雪人：冒险关按解锁状态，挑战 / 迷你游戏看关卡标记 `yeti_in_random_pool`
	/// </summary>
	private bool _yeti_in_random()
	{
		if (!_can_spawn_yeti || manager == null || manager.level == null)
			return false;
		return manager.level.adventure_level > 0 || manager.level.yeti_in_random_pool;
	}

	/// <summary>
	/// 建某一阶的整阶计划
	/// </summary>
	public void _build_survival_plan(int stage)
	{
		_wave_plan.Clear();
		_wave_zombies.Clear();
		var total = _resolve_wave_count();
		if (total <= 0)
			return;
		_allowed = manager.level.get_survival_allowed_zombies(_registries, stage);
		var flow = manager.get_flow();
		var endless = flow is BattleFlowSurvival survival_flow && survival_flow.endless;
		// 原版 `Board::GetSurvivalFlagsCompleted()`（建表时 `mCurrentWave = 0`）：阶段数 × 每阶波数 / 10；
		// 坚不可摧再乘一次 `mSurvivalStage`（`Board.cpp:2993`）
		bool is_last_stand = manager.level.is_last_stand;
		int survival_flags = 0;
		if (manager.level.is_survival || is_last_stand)
		{
			survival_flags = stage * total / 10;
			if (is_last_stand)
				survival_flags *= stage;
		}
		bool survival_endless = endless || is_last_stand;
		// 原版 `Board.cpp:770`：坚不可摧前几阶一律不算「最后一波」，
		// 所以 `PutInMissingZombies()`（补没出过的类型）只在最后一阶的最后一波走
		var fill_missing = !endless
			&& (!is_last_stand || stage >= Math.Max(manager.level.survival_flags - 1, 0));
		for (int wave = 1; wave <= total; wave++)
		{
			var is_flag = flow != null && flow.is_flag_wave(wave);
			var ids = ZombieWaves.build_wave(_registries, _allowed,
				manager.level.adventure_level, manager.round_index,
				wave, is_flag, total, _rng,
				manager.level.zombie_points_multiplier,
				manager.level.respect_zombie_first_wave,
				new GodotDictionary
				{
					{ "absolute_wave_index", stage * total + wave - 1 },
					{ "survival_points", true },
					{ "survival_curve", manager.level.is_survival || is_last_stand },
					{ "survival_flags", survival_flags },
					{ "survival_endless", survival_endless },
					{ "wave_point_offset", manager.level.wave_point_offset },
					{ "allow_missing_fill", fill_missing },
					{ "can_spawn_yeti", _can_spawn_yeti },
					{ "yeti_blocked", _yeti_blocked },
					{ "yeti_in_random", _yeti_in_random() },
					{ "mini_boss", manager.level.is_mini_boss },
					{ "final_boss", manager.level.is_final_boss },
					{ "flag_wave_plain", manager.level.flag_wave_spawns_plain_zombies },
					{ "ignore_zombie_value", manager.level.ignore_zombie_value },
					{ "bowling", manager.level.is_bowling },
					{ "column", manager.level.column_waves },
				});
			var decorated = manager.level.decorate_wave(ids, wave, total, manager.round_index);
			var wave_array = new GodotArray();
			foreach (var id in decorated)
				wave_array.Add(id);
			_wave_plan.Add(wave_array);
		}
	}

	public void _on_wave_started(int wave, int total, bool is_flag)
	{
		if (manager == null || !GodotObject.IsInstanceValid(manager))
			return;
		var ids = new Godot.Collections.Array<StringName>();
		if (wave >= 1 && wave <= _wave_plan.Count)
		{
			foreach (var id in _wave_plan[wave - 1])
				ids.Add(new StringName(id.AsString()));
		}
		else
		{
			// 预生成失败 / 外部手工加波时退回现算，宁可出怪也不要静默少一波
			ids = ZombieWaves.build_wave(_registries, _allowed,
				manager.level.adventure_level, manager.round_index,
				wave, is_flag, total, _rng,
				manager.level.zombie_points_multiplier,
				manager.level.respect_zombie_first_wave,
				new GodotDictionary
				{
					{ "can_spawn_yeti", _can_spawn_yeti },
					{ "yeti_blocked", _yeti_blocked },
					{ "yeti_in_random", _yeti_in_random() },
					{ "mini_boss", manager.level.is_mini_boss },
					{ "final_boss", manager.level.is_final_boss },
					{ "flag_wave_plain", manager.level.flag_wave_spawns_plain_zombies },
					{ "ignore_zombie_value", manager.level.ignore_zombie_value },
					{ "bowling", manager.level.is_bowling },
					{ "column", manager.level.column_waves },
				});
			ids = manager.level.decorate_wave(ids, wave, total, manager.round_index);
		}
		manager.level.spawn_wave_zombies(this, ids, wave, is_flag);
	}

	#endregion

	#region 内部：选行

	/// <summary>
	/// 原版 `Board::CanAddBobSled()`：任意一行有冰且 `mIceMinX &lt; 700`
	/// （没有冰的行 `get_ice_min_x()` 返回 `NO_ICE_X = 800`，天然不满足）
	/// </summary>
	private bool _can_add_bobsled()
	{
		if (manager == null || !GodotObject.IsInstanceValid(manager))
			return false;
		var map = manager.get_map();
		if (map == null)
			return false;
		var rows = manager.get_row_count();
		for (int row = 0; row < rows; row++)
		{
			if (map.get_ice_min_x(row) < BOBSLED_MIN_ICE_X)
				return true;
		}
		return false;
	}

	/// <summary>
	/// 挑一条这一只僵尸能走的行（原版 `Board::PickRowForNewZombie()`）
	///
	/// 可用行按「丢车保护」加权随机：刚丢车的行权重降到 0.01，下一波 0.5，
	/// 再往后恢复 1.0（原版 `mWaveRowGotLawnMowered` 的口径）。
	/// 一行都挑不出来时退回全部行 —— 宁可放在不合地形的行，
	/// 也不要「本波少了一只」把清场判定拖住。
	/// </summary>
	public int _pick_lane(StringName zombie_id, int wave_number)
	{
		var rows = manager.get_row_count();
		if (rows <= 0)
			return 0;
		var map = manager.get_map();
		var wave_index = Mathf.Max(wave_number - 1, 0);
		// 钉耙拉客：还空着的耙子优先拉一只「这一行放得下」的僵尸过去
		// （原版 `PickRowForNewZombie()` 先判 `GRIDITEM_STATE_RAKE_ATTRACTING`）
		var rake = manager.get_rake();
		if (rake != null && rake.state == Rake.State.ATTRACTING
			&& _row_allows(zombie_id, rake.lane, wave_index, map, rows) && rake.attract())
			return rake.lane;
		var candidates = new Godot.Collections.Array<int>();
		for (int row = 0; row < rows; row++)
		{
			// 1-1 首周目只有中间一行铺了草皮，僵尸也只能从这一行来
			if (map != null && !map.can_use_row(row))
				continue;
			if (_row_allows(zombie_id, row, wave_index, map, rows))
				candidates.Add(row);
		}
		if (candidates.Count == 0)
		{
			for (int row = 0; row < rows; row++)
			{
				if (map == null || map.can_use_row(row))
					candidates.Add(row);
			}
		}
		if (candidates.Count == 0)
			candidates.Add(0);
		return _weighted_pick(candidates, wave_number);
	}

	/// <summary>
	/// 原版 `PickRowForNewZombie()` 的丢车保护：
	/// `waves_mowered = theWave - mWaveRowGotLawnMowered[row]`，≤1 → 0.01、==2 → 0.5、其余 1.0
	/// </summary>
	public float _mower_row_weight(int row, int wave_number)
	{
		var triggered_wave = manager.get_mower_triggered_wave(row);
		if (triggered_wave < 0)
			return 1.0f;
		var waves_since = wave_number - triggered_wave;
		if (waves_since <= 1)
			return 0.01f;
		if (waves_since == 2)
			return 0.5f;
		return 1.0f;
	}

	public int _weighted_pick(Godot.Collections.Array<int> candidates, int wave_number)
	{
		// 斗转星移：出怪行按「本行有没有门 / 门离小推车几格」加权（原版 `PortalCombatRowSpawnWeight()`，
		// 与原版一致地**顶掉**丢车保护）
		var portal = manager != null && manager.GetTree() != null
				? manager.GetTree().GetFirstNodeInGroup(PortalCombat.GROUP) as PortalCombat
				: null;
		var weights = new System.Collections.Generic.List<float>();
		var total = 0.0f;
		foreach (var row in candidates)
		{
			var weight = portal != null ? portal.row_spawn_weight(row) : _mower_row_weight(row, wave_number);
			weights.Add(weight);
			total += weight;
		}
		if (total <= 0.0f)
			return candidates[_rng.RandiRange(0, candidates.Count - 1)];
		var pick = _rng.RandfRange(0.0f, total);
		var accumulated = 0.0f;
		for (int i = 0; i < candidates.Count; i++)
		{
			accumulated += weights[i];
			if (pick <= accumulated)
				return candidates[i];
		}
		return candidates[candidates.Count - 1];
	}

	/// <summary>
	/// 这一行放不放得下这种僵尸（原版 `Board::RowCanHaveZombieType()`）
	/// </summary>
	public bool _row_allows(StringName zombie_id, int row, int wave_index, BattleMap map, int rows)
	{
		// 关卡自己挡行（原版 `Board::PickRowForNewZombie()` 排在最前：隐形战争前几波第 6 行不出怪）
		if (manager != null && manager.level != null
			&& manager.level.is_spawn_lane_blocked(row, wave_index + 1))
			return false;
		var in_pool = map != null && map.is_pool_row(row);
		if (in_pool)
		{
			// 泳池行只收能进水的；前 5 波只收潜水 / 海豚这类纯水生
			if (!ZombieWaves.can_enter_pool(zombie_id))
				return false;
			if (wave_index < FIRST_POOL_SAFE_WAVES && !ZombieWaves.is_pool_only(zombie_id))
				return false;
		}
		else if (ZombieWaves.is_pool_only(zombie_id))
		{
			return false;
		}
		// 原版 `Board::RowCanHaveZombieType()`：雪橇车只出在已经有冰道的行
		if (zombie_id == "pvz:bobsled"
			&& (map == null || map.get_ice_min_x(row) >= IceTrail.NO_ICE_X))
			return false;
		if (map != null && map.is_roof_stage() && !ZombieWaves.can_walk_roof(zombie_id))
			return false;
		// 非泳池关的舞王要保证上下两行能站伴舞，只落中间行
		if (zombie_id == "pvz:dancer" && (map == null || !map.is_pool_stage()))
			return row > 0 && row < rows - 1;
		return true;
	}

	#endregion
}
