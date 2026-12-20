using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 一关的**出怪表**：把原版 `Board::PickZombieWaves()` 的「一波」算法搬成纯数据计算。
///
/// 本类不建节点、不认识地图与表现层，只回答「第 N 波该出哪些僵尸」；
/// 实际放怪（挑行 / 入场偏移 / 入树）由 `ZombieSpawner` 做。
///
/// **本关允许哪些僵尸由关卡脚本给**（`BattleLevel.allowed_zombies`，原版
/// `gZombieAllowedLevels` 的 1~50 行已经拆进各自的关卡脚本）：
/// 这样一关的出怪种类和它的波数 / 场景 / 流程一起写在同一个文件里，
/// 改一关不用动全局表，模组关卡也不用「登记到第几关」。
///
/// 与原版逐项对齐（`Lawn/Board.cpp` 的 `PickZombieWaves()` / `PickZombieType()` /
/// `PutInMissingZombies()` / `GetIntroducedZombieType()`）：
///   · 每波点数：首周目 `wave / 3 + 1`；二周目（且不是 1-5）`wave * 2 / 5 + 1`；
///   · 旗帜波：先补 `min(点数, 8)` 只普僵 + 1 只旗帜僵尸，点数再 ×2.5；
///   · 关卡点数倍率（保龄球 / 小小大僵尸 ×4）乘在旗帜波之后**剩下的**点子上（原版同序）；
///   · 新登场僵尸：中间波与最后一波各一只（矿工 / 气球提前到第 7 波）；
///   · 最后一波：本关允许的类型里没出过的各补一只（`PutInMissingZombies()`）；
///   · 剩余点数按 `mPickWeight` 抽，抽不起就停（原版不拿普僵补余额）。
///
/// 与原版的差异（都是因为本作还没接对应系统，写在这里免得重踩）：
///   · 割草机行保护（`mWaveRowGotLawnMowered`）没接 —— 选行在 `ZombieSpawner` 里均等随机；
///   · 时间顺序之外的模式差异走 `opts`：生存的点数按跨阶波号算、无限关不补最后一波；
///   · 4-10 的雪人、5-10 的僵王不进自然出怪（关卡脚本的允许列表里本来也没有）；
///   · 旗帜波判定与 `BattleFlow.is_flag_wave()` 同源（首周目不足 10 波整关一旗、1-1 无旗）。
///
/// 移植自 `src/core/zombie/zombie_waves.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieWaves : RefCounted
{
	/// <summary>
	/// 原版 `MAX_ZOMBIES_IN_WAVE`：一波最多几只
	/// </summary>
	public const int MAX_ZOMBIES_IN_WAVE = 50;

	/// <summary>
	/// 原版 `aPlainZombiesNum = min(aZombiePoints, 8)`：旗帜波先补的普僵上限
	/// </summary>
	public const int FLAG_WAVE_PLAIN_CAP = 8;

	/// <summary>
	/// 原版旗帜波的点数倍率（`aZombiePoints *= 2.5f`）
	/// </summary>
	public const float FLAG_WAVE_MULTIPLIER = 2.5f;

	/// <summary>
	/// 迷你 boss 关剩余点数倍率（原版 `IsMiniBossLevel()` 分支的 `aZombiePoints *= 3`）
	/// </summary>
	public const int MINI_BOSS_MULTIPLIER = 3;

	/// <summary>
	/// 原版 `mLevel == 50` 的终波额外放一只伽刚特尔
	/// </summary>
	public const int FINAL_BOSS_LEVEL = 50;

	public static readonly StringName FINAL_BOSS_ZOMBIE = "pvz:gargantuar";

	/// <summary>雪人（原版 4-10 固定登场；解锁后也会进随机池）</summary>
	public static readonly StringName YETI_ID = "pvz:yeti";

	/// <summary>
	/// 新登场僵尸「提前到第 7 波」的两类（原版 `ZOMBIE_DIGGER` / `ZOMBIE_BALLOON`）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> EARLY_INTRO_IDS = new Godot.Collections.Array<StringName> { "pvz:digger", "pvz:balloon" };

	/// <summary>
	/// 只能在水面出现的僵尸（原版 `Board::IsZombieTypePoolOnly()`）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> POOL_ONLY_IDS = new Godot.Collections.Array<StringName> { "pvz:snorkel", "pvz:dolphin_rider" };

	/// <summary>
	/// 能进泳池的僵尸（原版 `Zombie::ZombieTypeCanGoInPool()`；植物僵尸六种里窝瓜头不可入水）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> POOL_CAPABLE_IDS = new Godot.Collections.Array<StringName>
	{
		"pvz:normal",
		"pvz:flag",
		"pvz:cone",
		"pvz:bucket",
		"pvz:snorkel",
		"pvz:dolphin_rider",
		"pvz:balloon",
		"pvz:pea_head",
		"pvz:wallnut_head",
		"pvz:jalapeno_head",
		"pvz:gatling_head",
		"pvz:tallnut_head",
	};

	/// <summary>
	/// 上不了屋顶坡道的僵尸（原版 `Zombie::ZombieTypeCanGoOnHighGround()`）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> ROOF_BLOCKED_IDS = new Godot.Collections.Array<StringName> { "pvz:zomboni", "pvz:bobsled" };

	#region 波次计划

	/// <summary>
	/// 造一波的僵尸清单（不建实体）
	///
	/// [param allowed] 本关允许的种类（关卡脚本的 `allowed_zombies`，已按登记顺序）；
	/// [param wave_number] 1 起（与 `BattleFlow.wave_started` 同口径）；
	/// [param is_flag] 用流程给的判定，保证出怪内容与进度条 / 大波提示一致；
	/// [param points_multiplier] 点数倍率（原版 `aZombiePoints *= 4` 的坚果保龄球等）；
	/// [param respect_first_wave] 随机抽怪是否看僵尸的 `first_wave`（只有蹦蹦舞会 / 全面冻结 /
	/// 空袭在原版被排除；其余挑战 / 迷你游戏照常解锁）。
	/// [param opts] 特殊模式的附加项（都可不传）：
	///   · `absolute_wave_index`：生存模式跨阶的 0 起波号（点数按它算，原版
	///     `mSurvivalStage * 每阶波数 + aWave`）；
	///   · `survival_points`：按生存的 `wave * 2 / 5 + 1` 算点数；
	///   · `wave_point_offset`：点数再往后顺延几波（坚不可摧 10，原版点数公式里的 `+ 10`）；
	///   · `allow_missing_fill`：最后一波是否补齐没出过的类型（生存无限关不补）；
	///   · `mini_boss`：迷你 boss 关的点数 ×3（关卡数据 `BattleLevel.is_mini_boss`）；
	///   · `final_boss`：最后一波固定补一只巨人（关卡数据 `BattleLevel.is_final_boss`）。
	/// </summary>
	public static Godot.Collections.Array<StringName> build_wave(ModRegistries registries, Godot.Collections.Array<StringName> allowed, int adventure_level, int round_index, int wave_number, bool is_flag, int total_waves, RandomNumberGenerator rng = null, float points_multiplier = 1.0f, bool respect_first_wave = true, GodotDictionary opts = null)
	{
		RandomNumberGenerator generator = rng;
		if (generator == null)
		{
			generator = new RandomNumberGenerator();
			generator.Randomize();
		}
		GodotDictionary options = opts ?? new GodotDictionary();
		int wave_index = Math.Max(wave_number - 1, 0);
		int absolute_index = _opt_int(options, "absolute_wave_index", -1);
		int points_index = absolute_index >= 0 ? absolute_index : wave_index;
		/* 坚不可摧：原版点数按 `mSurvivalStage * 10 + aWave + 10` 算，比生存多顺延 10 波 */
		points_index += Math.Max(_opt_int(options, "wave_point_offset", 0), 0);
		int points = base_wave_points(points_index, round_index, adventure_level,
			_opt_bool(options, "survival_points", false),
			_opt_bool(options, "bowling", false));
		var ids = new Godot.Collections.Array<StringName>();

		// 旗帜波：普僵 + 旗帜僵尸（原版先写死这两批，再让剩余点数随机）
		// 植物僵尸两关是例外（`Board::InitZombieWaves()` 的 WAR_AND_PEAS 分支）：只乘 2.5，
		// 不补普僵、也不补旗帜僵尸（那两关本来就没有这两型）
		if (is_flag)
		{
			if (_opt_bool(options, "flag_wave_plain", true))
			{
				int plain = Math.Min(points, FLAG_WAVE_PLAIN_CAP);
				points = (int)((float)points * FLAG_WAVE_MULTIPLIER);
				for (int i = 0; i < plain; i += 1)
				{
					ids.Add("pvz:normal");
					points -= value_of(registries, "pvz:normal");
				}
				ids.Add("pvz:flag");
				points -= value_of(registries, "pvz:flag");
			}
			else
			{
				points = (int)((float)points * FLAG_WAVE_MULTIPLIER);
			}
		}

		// 关卡点数额率（原版这一支排在旗帜波之后：`aZombiePoints *= 4`）——
		// 放前面会把旗帜波的 `min(points, 8)` 和 2.5 倍一起放大，大波会肥得离谱
		points = Mathf.RoundToInt((float)points * Mathf.Max(points_multiplier, 0.0f));

		// 迷你 boss 关（1-10 / 2-10 / 3-10 / 4-10）：旗帜波补完后再乘 3（原版同序）
		// 由关卡数据 `BattleLevel.is_mini_boss` 经 `opts["mini_boss"]` 传进来
		if (_opt_bool(options, "mini_boss", false))
		{
			points *= MINI_BOSS_MULTIPLIER;
		}

		// 本关新登场的僵尸：中间波与最后一波各固定一只
		// 4-10 的「新登场」是雪人（原版 `GetIntroducedZombieType()` 返回 YETI，条件 `!mSawYeti`）：
		// 只在中间波固定放一只、扣 4 点，最后一波不补（原版 `aIntroZombieType == ZOMBIE_YETI` 分支）
		StringName intro = get_introduced_type(registries, allowed, adventure_level);
		if (adventure_level == 40 && _opt_bool(options, "can_spawn_yeti", false))
		{
			if (!_opt_bool(options, "yeti_blocked", false)
				&& wave_index == Mathf.FloorToInt((float)total_waves / 2.0f)
				&& ids.Count < MAX_ZOMBIES_IN_WAVE)
			{
				ids.Add(YETI_ID);
				points -= value_of(registries, YETI_ID);
			}
		}
		else if (intro != "" && _is_intro_wave(intro, wave_index, total_waves)
			&& ids.Count < MAX_ZOMBIES_IN_WAVE)
		{
			ids.Add(intro);
			points -= value_of(registries, intro);
		}

		// 最后一波：5-10 固定一只巨人，再把本关允许、但没出过的各补一只
		// （原版 `mLevel == 50` 的固定刷怪 + `PutInMissingZombies()` 同序）
		if (wave_index == total_waves - 1)
		{
			if (_opt_bool(options, "final_boss", false) && allowed.Contains(FINAL_BOSS_ZOMBIE)
				&& ids.Count < MAX_ZOMBIES_IN_WAVE)
			{
				ids.Add(FINAL_BOSS_ZOMBIE);
				points -= value_of(registries, FINAL_BOSS_ZOMBIE);
			}
			// 生存无限关不补（原版 `!IsSurvivalEndless` 才走 PutInMissingZombies）
			if (_opt_bool(options, "allow_missing_fill", true))
			{
				points -= _append_missing_types(registries, allowed, ids);
			}
		}

		// 排山倒海（原版 COLUMN 分支，`Board.cpp:900`）：排在最后一波补齐之后、随机抽点之前，
		// 固定塞怪照样扣点数（`PutZombieInWave()`），扣到负数后本波随机补充直接不再抽
		if (_opt_bool(options, "column", false))
		{
			if (wave_index % 10 == 5)
				points -= _append_fixed(registries, ids, "pvz:ladder", 10);
			if (wave_index % 10 == 8)
				points -= _append_fixed(registries, ids, "pvz:jack_in_the_box", 10);
			if (wave_index == 19)
				points -= _append_fixed(registries, ids, "pvz:gargantuar", 3);
			if (wave_index == 29)
				points -= _append_fixed(registries, ids, "pvz:gargantuar", 5);
		}

		// 剩余点数：按权重抽（先排掉买不起的，再抽 —— 原版 `PickZombieType()` 的做法）
		// 冒险模式解锁雪人后，原版 `CanZombieSpawnOnLevel(YETI)` 返回 `CanSpawnYetis()`，
		// 所有冒险关的 `mZombieAllowed` 都会挂上雪人（权重 1 / value 4 / first_wave 1），随机池照挂
		Godot.Collections.Array<StringName> pick_pool = allowed;
		if (_opt_bool(options, "yeti_in_random", false) && !allowed.Contains(YETI_ID))
		{
			pick_pool = new Godot.Collections.Array<StringName>();
			foreach (StringName allowed_id in allowed)
				pick_pool.Add(allowed_id);
			pick_pool.Add(YETI_ID);
		}
		while (points > 0 && ids.Count < MAX_ZOMBIES_IN_WAVE)
		{
			StringName picked = _pick_type(registries, pick_pool, wave_index, points, generator,
				respect_first_wave, _opt_bool(options, "ignore_zombie_value", false),
				_opt_int(options, "survival_flags", 0),
				_opt_bool(options, "survival_curve", false),
				_opt_bool(options, "survival_endless", false),
				is_flag);
			if (picked == "")
			{
				break;
			}
			ids.Add(picked);
			points -= value_of(registries, picked);
		}
		return ids;
	}

	/// <summary>
	/// 本波的基础点数：原版 `aZombiePoints`（未乘旗帜波 2.5 的那一份）
	///
	/// 原版三条分支在本作只剩这几条：
	///   生存 → `wave * 2 / 5 + 1`（原版 `IsSurvivalMode()` 那一支，波号是跨阶累计的）；
	///   二周目冒险且不是 1-5（坚果保龄球）→ 同上；其余 → `wave / 3 + 1`。
	///
	/// [param bowling] 本关是不是保龄球（关卡数据 `BattleLevel.is_bowling`）：
	/// 原版这里比的是「关号 != 5」，等价于排除 1-5；改用关卡标记后不再认关号。
	/// </summary>
	public static int base_wave_points(int wave_index, int round_index, int adventure_level, bool survival = false, bool bowling = false)
	{
		if (survival || (round_index > 1 && !bowling))
		{
			return Mathf.FloorToInt((float)wave_index * 2.0f / 5.0f) + 1;
		}
		return Mathf.FloorToInt((float)wave_index / 3.0f) + 1;
	}

	/// <summary>
	/// 迷你 boss 关（原版 `LawnApp::IsMiniBossLevel()`）：冒险 10 / 20 / 30 / 40
	///
	/// 出怪 / 预览实际都读关卡数据 `BattleLevel.is_mini_boss`；这个静态判定留给没有关卡对象
	/// 的调用方做兜底（例如只拿关号算波数的测试），不要再往业务里加调用点。
	/// </summary>
	public static bool is_mini_boss_level(int adventure_level)
	{
		// 换算只有一份：`BattleLevels.is_mini_boss_level()`（每大关第 10 关，5-10 是最终 boss 不算）
		return BattleLevels.is_mini_boss_level(adventure_level);
	}

	/// <summary>
	/// 本关「新登场的僵尸」：允许列表里 `starting_level == 本关` 的第一种
	/// （原版 `GetIntroducedZombieType()`；1-1 没有）
	/// </summary>
	public static StringName get_introduced_type(ModRegistries registries, Godot.Collections.Array<StringName> allowed, int adventure_level)
	{
		if (adventure_level <= 1 || registries == null)
		{
			return "";
		}
		foreach (StringName zombie_id in allowed)
		{
			ZombieDef def = ZombieRegistry.find(registries, zombie_id);
			if (def != null && def.starting_level == adventure_level)
			{
				return zombie_id;
			}
		}
		return "";
	}

	/// <summary>
	/// 这一关能不能进随机池 / 最后一波补齐（原版 `CanZombieSpawnOnLevel()`）：
	/// 在关卡脚本给的允许列表里 + `pick_weight &gt; 0`（权重 0 的旗帜 / 伴舞 / 小鬼只由
	/// 固定规则放，不参与随机）
	/// </summary>
	public static bool is_allowed(ModRegistries registries, Godot.Collections.Array<StringName> allowed, StringName zombie_id)
	{
		if (!allowed.Contains(zombie_id))
		{
			return false;
		}
		ZombieDef def = ZombieRegistry.find(registries, zombie_id);
		return def != null && def.pick_weight > 0;
	}

	/// <summary>
	/// 出怪价值（原版 `mZombieValue`；数据缺失按 1 记，免得一排 0 把循环卡死）
	/// </summary>
	public static int value_of(ModRegistries registries, StringName zombie_id)
	{
		ZombieDef def = ZombieRegistry.find(registries, zombie_id);
		return def != null ? Math.Max(def.value, 1) : 1;
	}

	#endregion

	#region 行类型规则（`ZombieSpawner` 选行用）

	/// <summary>
	/// 只能出现在水面的僵尸（原版 `Board::IsZombieTypePoolOnly()`）
	/// </summary>
	public static bool is_pool_only(StringName zombie_id)
	{
		return POOL_ONLY_IDS.Contains(zombie_id);
	}

	/// <summary>
	/// 对战（VS）的水路口径：除蹦极 / 鸽子外**所有**僵尸都能下水
	/// （电视版 `ZombieTypeCanGoInPool()` 的 `IsVSMode()` 分支，`Zombie.cpp` 5949-5954）。
	///
	/// 由对战导演在泳池场景开局时置位、退场清掉；默认 false = 冒险那张白名单。
	/// </summary>
	public static bool vs_pool_all = false;

	/// <summary>
	/// 能不能进泳池行（原版 `Zombie::ZombieTypeCanGoInPool()`）
	/// </summary>
	public static bool can_enter_pool(StringName zombie_id)
	{
		if (vs_pool_all)
		{
			return zombie_id != VS_POOL_EXCLUDED_ID;
		}
		return POOL_CAPABLE_IDS.Contains(zombie_id);
	}

	/// <summary>VS 水路里唯一被剔掉的那只（本作没有鸽子，原版剔的是蹦极 / 鸽子）</summary>
	public static readonly StringName VS_POOL_EXCLUDED_ID = "pvz:bungee";

	/// <summary>
	/// 能不能上屋顶坡道（原版 `Zombie::ZombieTypeCanGoOnHighGround()`）
	/// </summary>
	public static bool can_walk_roof(StringName zombie_id)
	{
		return !ROOF_BLOCKED_IDS.Contains(zombie_id);
	}

	#endregion

	#region 内部

	/// <summary>
	/// 新登场僵尸该不该出现在这一波：矿工 / 气球是第 7 波 + 最后一波，其余是中间波 + 最后一波
	/// </summary>
	public static bool _is_intro_wave(StringName zombie_id, int wave_index, int total_waves)
	{
		if (wave_index == total_waves - 1)
		{
			return true;
		}
		if (EARLY_INTRO_IDS.Contains(zombie_id))
		{
			return wave_index + 1 == 7;
		}
		return wave_index == Mathf.FloorToInt((float)total_waves / 2.0f);
	}

	/// <summary>
	/// 最后一波补齐全类型；返回这些僵尸占掉的点数（原版同样扣成负数就不再随机抽）
	/// </summary>
	public static int _append_missing_types(ModRegistries registries, Godot.Collections.Array<StringName> allowed, Godot.Collections.Array<StringName> ids)
	{
		int added = 0;
		foreach (StringName zombie_id in allowed)
		{
			if (ids.Count >= MAX_ZOMBIES_IN_WAVE)
			{
				break;
			}
			if (ids.Contains(zombie_id) || !is_allowed(registries, allowed, zombie_id))
			{
				continue;
			}
			ids.Add(zombie_id);
			added += value_of(registries, zombie_id);
		}
		return added;
	}

	/// <summary>
	/// 往一波里直接塞固定僵尸（原版 `PutZombieInWave()`），返回应扣的点数
	/// </summary>
	private static int _append_fixed(ModRegistries registries, Godot.Collections.Array<StringName> ids, StringName zombie_id, int count)
	{
		int unit = value_of(registries, zombie_id);
		for (int i = 0; i < count; i += 1)
		{
			ids.Add(zombie_id);
		}
		return unit * count;
	}

	/// <summary>
	/// 按权重抽一只「价值 ≤ 剩余点数」的僵尸；抽不到返回空
	///
	/// [param survival_flags] 原版 `aFlags`（体重衰减 / 最早波数前移的进度）；
	/// [param survival_curve] 生存 / 坚不可摧的普通 / 路障权重衰减；
	/// [param survival_endless] 原版 `IsSurvivalEndless || IsLastStand`：蹦极只限旗帜波、
	///   `first_wave` 随 `aFlags` 在 18→50 区间前移 0→15 波。
	/// </summary>
	public static StringName _pick_type(ModRegistries registries, Godot.Collections.Array<StringName> allowed, int wave_index, int points, RandomNumberGenerator rng, bool respect_first_wave = true, bool ignore_value = false, int survival_flags = 0, bool survival_curve = false, bool survival_endless = false, bool is_flag_wave = false)
	{
		var candidates = new Godot.Collections.Array<StringName>();
		var weights = new System.Collections.Generic.List<int>();
		int total_weight = 0;
		foreach (StringName zombie_id in allowed)
		{
			ZombieDef def = ZombieRegistry.find(registries, zombie_id);
			if (def == null || def.value <= 0)
			{
				continue;
			}
			int weight = def.pick_weight;
			// 原版 `PickZombieType()` 开头是 if / else-if：生存无尽与坚不可摧的蹦极只限旗帜波，
			// 并且这一支绕过「最早波数 / 剩余点数」检查
			bool bungee_flag_only = survival_endless && zombie_id == "pvz:bungee";
			if (bungee_flag_only)
			{
				if (!is_flag_wave)
				{
					continue;
				}
			}
			else
			{
				// 原版把蹦蹦舞会这类关卡整段跳过「剩余点数」检查（见 `ignore_zombie_value`）
				if (!ignore_value && def.value > points)
				{
					continue;
				}
				int first_allowed = def.first_wave;
				if (survival_endless)
				{
					int shift = _curve_linear(18, 50, survival_flags, 0, 15);
					first_allowed = Math.Max(first_allowed - shift, 1);
				}
				if (respect_first_wave && wave_index + 1 < first_allowed)
				{
					continue;
				}
			}
			if (!is_allowed(registries, allowed, zombie_id))
			{
				continue;
			}
			// 原版 `Board.cpp:3048`：普通 / 路障权重按旗帜数线性衰减（10→50，普通 ÷10、路障 ÷4）
			if (survival_curve)
			{
				if (zombie_id == "pvz:normal")
				{
					weight = _curve_linear(10, 50, survival_flags, weight, weight / 10);
				}
				else if (zombie_id == "pvz:cone")
				{
					weight = _curve_linear(10, 50, survival_flags, weight, weight / 4);
				}
			}
			if (weight <= 0)
			{
				continue;
			}
			candidates.Add(zombie_id);
			weights.Add(weight);
			total_weight += weight;
		}
		if (candidates.Count == 0 || total_weight <= 0)
		{
			return "";
		}
		int roll = rng.RandiRange(0, total_weight - 1);
		for (int i = 0; i < candidates.Count; i += 1)
		{
			roll -= weights[i];
			if (roll < 0)
			{
				return candidates[i];
			}
		}
		return candidates[candidates.Count - 1];
	}

	/// <summary>
	/// 原版 `TodAnimateCurve(start, end, age, from, to, LINEAR)`：区间外取端点，线性插值四舍五入
	/// </summary>
	private static int _curve_linear(int start, int end, int age, int from, int to)
	{
		if (start == end)
		{
			return age >= start ? to : from;
		}
		float t = ((float)age - (float)start) / ((float)end - (float)start);
		t = Mathf.Clamp(t, 0.0f, 1.0f);
		return Mathf.RoundToInt(Mathf.Lerp((float)from, (float)to, t));
	}

	#endregion

	#region 取值辅助

	/// <summary>
	/// 选项取值（缺键用兜底，等价 GDScript 的 `opts.get(key, fallback)`）
	/// </summary>
	private static int _opt_int(GodotDictionary opts, string key, int fallback)
	{
		if (!opts.ContainsKey(key))
		{
			return fallback;
		}
		Variant value = opts[key];
		return value.VariantType == Variant.Type.Nil ? fallback : value.AsInt32();
	}

	private static bool _opt_bool(GodotDictionary opts, string key, bool fallback)
	{
		if (!opts.ContainsKey(key))
		{
			return fallback;
		}
		Variant value = opts[key];
		return value.VariantType == Variant.Type.Nil ? fallback : value.AsBool();
	}

	#endregion
}
