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
		throw new NotImplementedException("TODO 移植 src/core/battle/survival_waves.gd:46");
	}

	/// <summary>
	/// 第一阶的固定表
	/// </summary>
	public static Godot.Collections.Array<StringName> _first_stage(Godot.Collections.Array<StringName> ids, int difficulty)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/survival_waves.gd:79");
	}

	/// <summary>
	/// 这一种能不能被抽进本阶（原版 `InitZombieWavesSurvival()` 里那一串 continue）
	/// </summary>
	public static bool _is_pickable(StringName zombie_id, Godot.Collections.Array<StringName> ids, int area, int difficulty, int flags_completed)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/survival_waves.gd:87");
	}

	/// <summary>
	/// 按注册表顺序排一遍（抽表是随机的，进生成的顺序还是固定的）
	/// </summary>
	public static Godot.Collections.Array<StringName> _in_registry_order(Godot.Collections.Array<StringName> picked, Godot.Collections.Array<StringName> ids)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/survival_waves.gd:115");
	}
}
