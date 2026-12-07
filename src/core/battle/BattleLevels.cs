using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// `level` 注册表：冒险 50 关的「id → 关卡脚本」。
///
/// 一关一个脚本（`src/core/battle/levels/adventure_XX_YY.gd`，`extends BattleLevel`），
/// 场景 / 波数 / 首波 / 特殊标记都写在脚本里 —— 脚本决定这一关的流程参数，
/// 也能覆写 `on_wave_started()` 这类钩子做关卡级机制。
///
/// 为什么登记脚本路径而不是实例：
///   · 启动期只登记 50 条字符串，不编译 50 个脚本（Dream 那种静态注册表实测要好几秒）；
///   · 关卡脚本有状态（`BattleLevel` 是 `RefCounted`，`configure_flow()` 会写流程），
///     每次进关 `new()` 一份才干净。
///
/// 登记时机同场景表 / 流程表：`CoreBattleContent.register_all()`，模组 `on_load()` 之前。
/// 取用：`BattleLevels.create(ModLoader.registries, BattleLevels.make_id(1))`
/// 或 `BattleLevels.create_adventure(ModLoader.registries, 1, 周目)`。
/// 二周目变体（`adventure_01_01_round2.gd`）也登记在同一张表里，但不算进 50 关
/// （`create_adventure(..., round &gt; 1)` 才会取到，见 `模块/二周目.md`）。
///
/// 移植自 `src/core/battle/battle_levels.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleLevels : RefCounted
{
	/// <summary>
	/// 注册表名
	/// </summary>
	public static readonly StringName TABLE = "level";

	/// <summary>
	/// 关卡脚本目录
	/// </summary>
	public const string SCRIPT_DIR = "res://src/core/battle/levels";

	/// <summary>
	/// 冒险几大关、每大关几关（原版 5 × 10 = 50）
	/// </summary>
	public const int AREA_COUNT = 5;

	public const int LEVELS_PER_AREA = 10;

	/// <summary>
	/// 关卡 id 的命名空间前缀
	/// </summary>
	public const string ID_NAMESPACE = "pvz";

	/// <summary>
	/// 二周目关卡变体后缀（`adventure_01_01_round2.gd` → `pvz:adventure_01_01_round2`）
	/// </summary>
	public const string ROUND_VARIANT_SUFFIX = "_round2";

	/// <summary>
	/// 只有 1-1~1-7 的首周目流程不弹选卡（直接设卡槽），二周目才需要另一份脚本；
	/// 1-8 起正本本来就是「选卡」流程，二周目共用，不建副本。
	/// </summary>
	public const int ROUND_VARIANT_LAST_LEVEL = 7;

	/// <summary>
	/// 迷你游戏 / 挑战关：`{id: {script, adventure_level, display_name}}`
	/// 只登记已经能玩的；选关界面的入口表在 `ChallengeDefs.IMPLEMENTED_LEVELS`
	/// </summary>
	public static readonly GodotDictionary MINIGAME_LEVELS = new GodotDictionary
	{
		{ (Variant)"pvz:minigame_zombotany", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/MinigameZombotany.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"植物僵尸" } } },
		{ (Variant)"pvz:minigame_zombotany_2", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/MinigameZombotany2.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"植物僵尸 2" } } },
		{ (Variant)"pvz:minigame_01_bowling", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/Minigame01Bowling.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"坚果保龄球" } } },
		{ (Variant)"pvz:minigame_02_bowling2", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/Minigame02Bowling2.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"坚果保龄球2" } } },
		{ (Variant)"pvz:minigame_03_slot_machine", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/Minigame03SlotMachine.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"拉霸" } } },
		{ (Variant)"pvz:minigame_15_whack_a_zombie", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/Minigame15WhackAZombie.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"打僵尸" } } },
		{ (Variant)"pvz:minigame_10_little_trouble", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/Minigame10LittleTrouble.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"小小大僵尸" } } },
		{ (Variant)"pvz:minigame_07_seeing_stars", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/Minigame07SeeingStars.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"观星" } } },
		{ (Variant)"pvz:minigame_04_beghouled", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/Minigame04Beghouled.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"僵尸迷阵" } } },
		{ (Variant)"pvz:minigame_08_beghouled_twist", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/Minigame08BeghouledTwist.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"僵尸迷阵 旋风" } } },
		{ (Variant)"pvz:puzzle_vasebreaker_1", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/PuzzleVasebreaker01.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"花瓶终结者" } } },
		{ (Variant)"pvz:puzzle_vasebreaker_2", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/PuzzleVasebreaker02.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"一路向左" } } },
		{ (Variant)"pvz:puzzle_vasebreaker_3", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/PuzzleVasebreaker03.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"第3个花瓶" } } },
		{ (Variant)"pvz:puzzle_vasebreaker_4", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/PuzzleVasebreaker04.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"连锁反应" } } },
		{ (Variant)"pvz:puzzle_vasebreaker_5", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/PuzzleVasebreaker05.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"金属狂潮" } } },
		{ (Variant)"pvz:puzzle_vasebreaker_6", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/PuzzleVasebreaker06.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"胆怯的制陶工" } } },
		{ (Variant)"pvz:puzzle_vasebreaker_7", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/PuzzleVasebreaker07.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"戏法时刻" } } },
		{ (Variant)"pvz:puzzle_vasebreaker_8", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/PuzzleVasebreaker08.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"连锁反应之二" } } },
		{ (Variant)"pvz:puzzle_vasebreaker_9", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/PuzzleVasebreaker09.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"破坏之王" } } },
		{ (Variant)"pvz:puzzle_vasebreaker_endless", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/PuzzleVasebreakerEndless.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"花瓶终结者(无限)" } } },
		{ (Variant)"pvz:puzzle_izombie_1", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/PuzzleIzombie01.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"僵尸公敌" } } },
		{ (Variant)"pvz:puzzle_izombie_2", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/PuzzleIzombie02.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"僵尸公敌2" } } },
		{ (Variant)"pvz:puzzle_izombie_3", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/PuzzleIzombie03.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"地道战" } } },
		{ (Variant)"pvz:puzzle_izombie_4", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/PuzzleIzombie04.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"完全防御" } } },
		{ (Variant)"pvz:puzzle_izombie_5", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/PuzzleIzombie05.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"死亡气球" } } },
		{ (Variant)"pvz:puzzle_izombie_6", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/PuzzleIzombie06.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"力拔山河" } } },
		{ (Variant)"pvz:puzzle_izombie_7", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/PuzzleIzombie07.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"太空舞步" } } },
		{ (Variant)"pvz:puzzle_izombie_8", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/PuzzleIzombie08.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"飞檐走壁" } } },
		{ (Variant)"pvz:puzzle_izombie_9", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/PuzzleIzombie09.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"大混战" } } },
		{ (Variant)"pvz:puzzle_izombie_endless", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/PuzzleIzombieEndless.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"僵尸公敌(无限)" } } },
	};

	#region id / 路径

	/// <summary>
	/// 冒险序号 → 关卡 id（1 → `pvz:adventure_01_01`）
	/// </summary>
	public static StringName make_id(int adventure_level)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_levels.gd:196");
	}

	/// <summary>
	/// 冒险序号 → 脚本文件名（1 → `adventure_01_01`）
	/// </summary>
	public static string base_name(int adventure_level)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_levels.gd:201");
	}

	/// <summary>
	/// 冒险序号 → 脚本路径（`res://src/core/battle/levels/adventure_01_01.gd`）
	/// </summary>
	public static string script_path(int adventure_level)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_levels.gd:210");
	}

	/// <summary>
	/// 二周目变体的文件名（1 → `adventure_01_01_round2`；与正本同目录）
	/// </summary>
	public static string round_variant_base_name(int adventure_level)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_levels.gd:218");
	}

	/// <summary>
	/// 二周目变体的注册 id（1 → `pvz:adventure_01_01_round2`）
	/// </summary>
	public static StringName make_round_variant_id(int adventure_level)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_levels.gd:226");
	}

	/// <summary>
	/// 二周目变体的脚本路径；没有变体（1-8 及以后 / 序号非法）返回空串
	/// </summary>
	public static string round_variant_script_path(int adventure_level)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_levels.gd:234");
	}

	/// <summary>
	/// 全部冒险关卡 id（1-1 … 5-10，按序号）
	/// </summary>
	public static Godot.Collections.Array<StringName> get_all_ids()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_levels.gd:242");
	}

	#endregion

	#region 登记

	/// <summary>
	/// 登记 50 关；返回成功条数。脚本缺失只跳过那一关（并报错），不影响其它关
	/// </summary>
	public static int register_into(ModRegistries registries)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_levels.gd:252");
	}

	/// <summary>
	/// 生存关卡 id → 脚本路径（`pvz:survival_01_normal` → `…/survival_01_normal.gd`）
	/// </summary>
	public static string survival_script_path(StringName level_id)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_levels.gd:305");
	}

	/// <summary>
	/// 冒险序号 → 显示名（`1-1`）；只用于登记值，不做本地化
	/// </summary>
	public static string display_name_of(int adventure_level)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_levels.gd:314");
	}

	#endregion

	#region 取用

	/// <summary>
	/// 某关的登记内容（`{script, adventure_level, display_name}`）；没登记返回空字典
	/// </summary>
	public static GodotDictionary find_definition(ModRegistries registries, Variant level_id)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_levels.gd:325");
	}

	/// <summary>
	/// 造一份关卡实例；没登记 / 脚本坏 / 数据不合法都返回 null（已打日志）。
	/// [param level_id] 可以传 `pvz:adventure_01_01` 或冒险序号 `1`。
	/// </summary>
	public static BattleLevel create(ModRegistries registries, Variant level_id)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_levels.gd:340");
	}

	/// <summary>
	/// 按冒险序号造关卡（`create` 的语法糖）
	///
	/// [param round_index] &gt; 1 且这一关登记了 `_round2` 变体时取变体（周目差异各写一份脚本，
	/// 不在正本里写 `if 周目`）；没有变体（1-8 及以后 / 变体文件缺失）回退正本。
	/// </summary>
	public static BattleLevel create_adventure(ModRegistries registries, int adventure_level, int round_index = 1)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_levels.gd:378");
	}

	/// <summary>
	/// 这一关有没有登记二周目变体（给「进关预览 / 调试」这类只读口径用）
	/// </summary>
	public static bool has_round_variant(ModRegistries registries, int adventure_level)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_levels.gd:391");
	}

	/// <summary>
	/// 已登记的关卡 id（登记顺序）；表不存在返回空数组
	/// </summary>
	public static Godot.Collections.Array<StringName> get_registered_ids(ModRegistries registries)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_levels.gd:397");
	}

	#endregion

	#region 内部

	/// <summary>
	/// `1` / `"1"` / `"pvz:adventure_01_01"` 统一成完整 key；其余返回空串
	/// </summary>
	public static string _normalize_id(Variant level_id)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_levels.gd:411");
	}

	#endregion
}
