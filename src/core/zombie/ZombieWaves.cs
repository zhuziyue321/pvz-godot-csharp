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
	/// [param respect_first_wave] 随机抽怪是否看僵尸的 `first_wave`（挑战关允许列表直接全开）。
	/// [param opts] 特殊模式的附加项（都可不传）：
	///   · `absolute_wave_index`：生存模式跨阶的 0 起波号（点数按它算，原版
	///     `mSurvivalStage * 每阶波数 + aWave`）；
	///   · `survival_points`：按生存的 `wave * 2 / 5 + 1` 算点数；
	///   · `allow_missing_fill`：最后一波是否补齐没出过的类型（生存无限关不补）；
	///   · `mini_boss`：迷你 boss 关的点数 ×3（关卡数据 `BattleLevel.is_mini_boss`）；
	///   · `final_boss`：最后一波固定补一只巨人（关卡数据 `BattleLevel.is_final_boss`）。
	/// </summary>
	public static Godot.Collections.Array<StringName> build_wave(ModRegistries registries, Godot.Collections.Array<StringName> allowed, int adventure_level, int round_index, int wave_number, bool is_flag, int total_waves, RandomNumberGenerator rng = null, float points_multiplier = 1.0f, bool respect_first_wave = true, GodotDictionary opts = null)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_waves.gd:77");
	}

	/// <summary>
	/// 本波的基础点数：原版 `aZombiePoints`（未乘旗帜波 2.5 的那一份）
	///
	/// 原版三条分支在本作只剩这几条：
	///   生存 → `wave * 2 / 5 + 1`（原版 `IsSurvivalMode()` 那一支，波号是跨阶累计的）；
	///   二周目冒险且不是 1-5 → 同上；其余 → `wave / 3 + 1`。
	/// </summary>
	public static int base_wave_points(int wave_index, int round_index, int adventure_level, bool survival = false)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_waves.gd:151");
	}

	/// <summary>
	/// 迷你 boss 关（原版 `LawnApp::IsMiniBossLevel()`）：冒险 10 / 20 / 30 / 40
	///
	/// 出怪 / 预览实际都读关卡数据 `BattleLevel.is_mini_boss`；这个静态判定留给没有关卡对象
	/// 的调用方做兜底（例如只拿关号算波数的测试），不要再往业务里加调用点。
	/// </summary>
	public static bool is_mini_boss_level(int adventure_level)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_waves.gd:162");
	}

	/// <summary>
	/// 本关「新登场的僵尸」：允许列表里 `starting_level == 本关` 的第一种
	/// （原版 `GetIntroducedZombieType()`；1-1 没有）
	/// </summary>
	public static StringName get_introduced_type(ModRegistries registries, Godot.Collections.Array<StringName> allowed, int adventure_level)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_waves.gd:168");
	}

	/// <summary>
	/// 这一关能不能进随机池 / 最后一波补齐（原版 `CanZombieSpawnOnLevel()`）：
	/// 在关卡脚本给的允许列表里 + `pick_weight &gt; 0`（权重 0 的旗帜 / 伴舞 / 小鬼只由
	/// 固定规则放，不参与随机）
	/// </summary>
	public static bool is_allowed(ModRegistries registries, Godot.Collections.Array<StringName> allowed, StringName zombie_id)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_waves.gd:182");
	}

	/// <summary>
	/// 出怪价值（原版 `mZombieValue`；数据缺失按 1 记，免得一排 0 把循环卡死）
	/// </summary>
	public static int value_of(ModRegistries registries, StringName zombie_id)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_waves.gd:191");
	}

	#endregion

	#region 行类型规则（`ZombieSpawner` 选行用）

	/// <summary>
	/// 只能出现在水面的僵尸（原版 `Board::IsZombieTypePoolOnly()`）
	/// </summary>
	public static bool is_pool_only(StringName zombie_id)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_waves.gd:199");
	}

	/// <summary>
	/// 能不能进泳池行（原版 `Zombie::ZombieTypeCanGoInPool()`）
	/// </summary>
	public static bool can_enter_pool(StringName zombie_id)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_waves.gd:204");
	}

	/// <summary>
	/// 能不能上屋顶坡道（原版 `Zombie::ZombieTypeCanGoOnHighGround()`）
	/// </summary>
	public static bool can_walk_roof(StringName zombie_id)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_waves.gd:209");
	}

	#endregion

	#region 内部

	/// <summary>
	/// 新登场僵尸该不该出现在这一波：矿工 / 气球是第 7 波 + 最后一波，其余是中间波 + 最后一波
	/// </summary>
	public static bool _is_intro_wave(StringName zombie_id, int wave_index, int total_waves)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_waves.gd:216");
	}

	/// <summary>
	/// 最后一波补齐全类型；返回这些僵尸占掉的点数（原版同样扣成负数就不再随机抽）
	/// </summary>
	public static int _append_missing_types(ModRegistries registries, Godot.Collections.Array<StringName> allowed, Godot.Collections.Array<StringName> ids)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_waves.gd:225");
	}

	/// <summary>
	/// 按权重抽一只「价值 ≤ 剩余点数」的僵尸；抽不到返回空
	/// </summary>
	public static StringName _pick_type(ModRegistries registries, Godot.Collections.Array<StringName> allowed, int wave_index, int points, RandomNumberGenerator rng, bool respect_first_wave = true)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_waves.gd:239");
	}

	#endregion
}
