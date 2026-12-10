using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 生存模式每阶的「允许出怪表」（原版 `Challenge::InitZombieWavesSurvival()`）。
///
/// 原版不是一张固定表：**每守住一面旗就换一份**，越往后越多、越狠。
/// 这里逐条照抄：
///   1. 第一阶：普通 + 1/5 报纸或 4/5 路障（困难 / 无限再多一个铁桶）；
///   2. 第二阶起：从**全表按注册顺序**随机抽 `min(阶数 + 1, 9)` 种，抽到重复就重抽，
///      再按场地裁剪：
///        · 泳池专属（潜水 / 海豚）只在泳池 / 浓雾；
///        · 屋顶不出矿工 / 舞王；
///        · 黑夜 / 浓雾不出冰车；
///        · 非屋顶的普通 / 困难不出蹦极（无限可以）；
///        · 普通难度只到潜水僵尸（铁桶之后的新僵尸留给困难 / 无限）；
///        · 还没守住 10 面旗不出红眼巨人；
///   3. 「只由别人带出来」的僵尸（旗帜 / 伴舞 / 小鬼 / 僵王 / 鸭子圈 / 雪人）永远不进表。
///
/// 原版用的是关卡固定种子的 `MTRand`；这里用调用方传进来的 `RandomNumberGenerator`
/// （同一关连续抽，结果不可复现但分布一致）。
///
/// 移植自 `src/core/battle/survival_waves.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class SurvivalWaves : RefCounted
{
	/// <summary>
	/// 场地（与 `SurvivalProgress.Area` 对齐）
	/// </summary>
	public const int AREA_NIGHT = 2;

	public const int AREA_POOL = 3;

	public const int AREA_FOG = 4;

	public const int AREA_ROOF = 5;

	/// <summary>
	/// 难度（与 `SurvivalProgress.Difficulty` 对齐）
	/// </summary>
	public const int NORMAL = 1;

	public const int HARD = 2;

	public const int ENDLESS = 3;

	/// <summary>
	/// 泳池专属：只在有水的场地出场
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> POOL_ONLY_IDS = new Godot.Collections.Array<StringName> { "pvz:snorkel", "pvz:dolphin_rider" };

	/// <summary>
	/// 只由别人带出来 / 不能当常规出怪的僵尸
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> SPAWNED_ONLY_IDS = new Godot.Collections.Array<StringName>
	{
		"pvz:flag",
		"pvz:backup_dancer",
		"pvz:imp",
		"pvz:boss",
		"pvz:ducky_tube",
		"pvz:yeti",
	};

	/// <summary>
	/// 屋顶不出的两种（会从地底 / 从后面绕）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> ROOF_BANNED_IDS = new Godot.Collections.Array<StringName> { "pvz:digger", "pvz:dancer" };

	/// <summary>
	/// 单次抽表的兜底次数（表最大 27 种，正常几十次就抽满；防呆用）
	/// </summary>
	public const int PICK_GUARD = 2000;

	/// <summary>
	/// 第 `stage` 阶（0 起）的允许表；`waves_per_stage` 只用来算「已经守住几面旗」
	/// </summary>
	public static Godot.Collections.Array<StringName> allowed_for_stage(ModRegistries registries, int stage, int area, int difficulty, int waves_per_stage, RandomNumberGenerator rng)
	{
		var ids = ZombieRegistry.get_registered_ids(registries);
		if (ids.Count == 0)
		{
			Log.Warn("生存出怪：僵尸表为空，先按空表处理");
			return new Godot.Collections.Array<StringName>();
		}
		if (stage <= 0)
			return _first_stage(ids, difficulty);
		if (rng == null)
		{
			rng = new RandomNumberGenerator();
			rng.Randomize();
		}

		var picked = new Godot.Collections.Array<StringName> { "pvz:normal" };
		// 原版：1/5 报纸、4/5 路障（二者只出其一）
		if (rng.RandiRange(0, 4) == 0)
			picked.Add("pvz:newspaper");
		else
			picked.Add("pvz:cone");

		// 原版 `GetSurvivalFlagsCompleted()`：`mSurvivalStage * 每阶波数 / 每旗波数`
		// 建「第 stage+1 阶」的计划时 mSurvivalStage 正好等于 stage，已经守住的旗数就是 stage 阶打完的旗数
		var flags_completed = (int)((float)waves_per_stage * (float)stage / 10.0f);
		var capacity = Mathf.Min(stage + 1, 9);
		var guard = 0;
		while (capacity > 0 && guard < PICK_GUARD)
		{
			guard += 1;
			var candidate = ids[rng.RandiRange(0, ids.Count - 1)];
			if (picked.Contains(candidate) || !_is_pickable(candidate, ids, area, difficulty, flags_completed))
				continue;
			picked.Add(candidate);
			capacity -= 1;
		}
		return _in_registry_order(picked, ids);
	}

	/// <summary>
	/// 第一阶的固定表
	/// </summary>
	public static Godot.Collections.Array<StringName> _first_stage(Godot.Collections.Array<StringName> ids, int difficulty)
	{
		var picked = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:cone" };
		if (difficulty != NORMAL)
			picked.Add("pvz:bucket");
		return _in_registry_order(picked, ids);
	}

	/// <summary>
	/// 这一种能不能被抽进本阶（原版 `InitZombieWavesSurvival()` 里那一串 continue）
	/// </summary>
	public static bool _is_pickable(StringName zombie_id, Godot.Collections.Array<StringName> ids, int area, int difficulty, int flags_completed)
	{
		if (SPAWNED_ONLY_IDS.Contains(zombie_id))
			return false;
		if (POOL_ONLY_IDS.Contains(zombie_id) && area != AREA_POOL && area != AREA_FOG)
			return false;
		if (area == AREA_ROOF && ROOF_BANNED_IDS.Contains(zombie_id))
			return false;
		if ((area == AREA_NIGHT || area == AREA_FOG) && zombie_id == "pvz:zomboni")
			return false;
		if (zombie_id == "pvz:bungee" && area != AREA_ROOF && difficulty != ENDLESS)
			return false;
		var index = ids.IndexOf(zombie_id);
		if (index < 0)
			return false;
		// 红眼巨人：还没守住 10 面旗不出
		var redeye = ids.IndexOf("pvz:redeye_gargantuar");
		if (redeye >= 0 && flags_completed < 10 && index >= redeye)
			return false;
		// 普通难度只到潜水僵尸为止
		if (difficulty == NORMAL)
		{
			var snorkel = ids.IndexOf("pvz:snorkel");
			if (snorkel >= 0 && index > snorkel)
				return false;
		}
		return true;
	}

	/// <summary>
	/// 按注册表顺序排一遍（抽表是随机的，进生成的顺序还是固定的）
	/// </summary>
	public static Godot.Collections.Array<StringName> _in_registry_order(Godot.Collections.Array<StringName> picked, Godot.Collections.Array<StringName> ids)
	{
		var ordered = new Godot.Collections.Array<StringName>();
		foreach (var zombie_id in ids)
		{
			if (picked.Contains(zombie_id))
				ordered.Add(zombie_id);
		}
		return ordered;
	}
}
