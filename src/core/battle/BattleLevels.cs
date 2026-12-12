using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// `level` 注册表：冒险 50 关的「id → 关卡脚本」。
///
/// 一关一个脚本（`src/core/battle/levels/adventure_XX_YY.gd`，`extends BattleLevel`），
/// 场景 / 波数 / 首波 / 特殊标记都写在脚本里 —— 脚本决定这一关的流程参数，
/// 也能覆写 `on_wave_started()` 这类钩子做关卡级机制。
///
/// **也可以是一份 JSON**：登记值写 `{json: "res://.../level.json", display_name, adventure_level}`，
/// `create()` 会造一份 `JsonBattleLevel`（参数全在文件里，流程由 `flow` 选标准流程）。
/// 见 `docs/模块/JSON关卡.md`。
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
	/// 冒险总关数（50）；序号合法范围是 1..LEVEL_COUNT，0 是非冒险哨兵
	/// </summary>
	public const int LEVEL_COUNT = AREA_COUNT * LEVELS_PER_AREA;

	/// <summary>
	/// 关卡 id 的命名空间前缀
	/// </summary>
	public const string ID_NAMESPACE = "pvz";

	/// <summary>
	/// 登记值里指向 JSON 文件的键（有它就不再走 `script`，见 `JsonBattleLevel`）
	/// </summary>
	public const string JSON_KEY = "json";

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
		{ (Variant)"pvz:minigame_raining_seeds", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/MinigameRainingSeeds.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"种子雨" } } },
		{ (Variant)"pvz:minigame_15_whack_a_zombie", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/Minigame15WhackAZombie.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"打僵尸" } } },
		{ (Variant)"pvz:minigame_10_little_trouble", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/Minigame10LittleTrouble.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"小小大僵尸" } } },
		{ (Variant)"pvz:minigame_11_portal_combat", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/Minigame11PortalCombat.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"斗转星移" } } },
		{ (Variant)"pvz:minigame_12_column", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/Minigame12Column.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"排山倒海" } } },
		{ (Variant)"pvz:minigame_bobsled_bonanza", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/MinigameBobsledBonanza.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"全面冻结" } } },
		{ (Variant)"pvz:minigame_zombie_speed", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/MinigameZombieSpeed.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"僵尸快跑" } } },
		{ (Variant)"pvz:minigame_07_seeing_stars", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/Minigame07SeeingStars.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"观星" } } },
		{ (Variant)"pvz:minigame_04_beghouled", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/Minigame04Beghouled.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"僵尸迷阵" } } },
		{ (Variant)"pvz:minigame_invisighoul", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/MinigameInvisighoul.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"隐形战争" } } },
		{ (Variant)"pvz:minigame_08_beghouled_twist", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/Minigame08BeghouledTwist.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"僵尸迷阵 旋风" } } },
		{ (Variant)"pvz:minigame_zombiquarium", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/MinigameZombiquarium.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"僵尸水族馆" } } },
		{ (Variant)"pvz:minigame_30_last_stand", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/Minigame30LastStand.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"坚不可摧" } } },
		{ (Variant)"pvz:minigame_pogo_party", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/MinigamePogoParty.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"蹦蹦舞会" } } },
		{ (Variant)"pvz:minigame_final_boss", (Variant)new GodotDictionary { { (Variant)"script", (Variant)"res://src/core/battle/levels/MinigameFinalBoss.cs" }, { (Variant)"adventure_level", (Variant)0 }, { (Variant)"display_name", (Variant)"僵尸博士的复仇" } } },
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
	/// 冒险序号 → 大关号（1-1 → 1，5-10 → 5；非正数返回 0）。
	/// **编号换算只在这里做**：显示名 / 木牌 / 存档派生都调它，别在各处重算 `(level-1)/10`。
	/// </summary>
	public static int area_of(int adventure_level)
	{
		if (adventure_level < 1)
			return 0;
		return (adventure_level - 1) / LEVELS_PER_AREA + 1;
	}

	/// <summary>
	/// 冒险序号 → 大关内的小关号（1-1 → 1，5-10 → 10；非正数返回 0）
	/// </summary>
	public static int sub_of(int adventure_level)
	{
		if (adventure_level < 1)
			return 0;
		return (adventure_level - 1) % LEVELS_PER_AREA + 1;
	}

	/// <summary>
	/// 是不是某大关的最后一小关（1-10 / 2-10 / 3-10 / 4-10 / 5-10）
	/// </summary>
	public static bool is_area_final_level(int adventure_level)
	{
		return adventure_level >= 1 && adventure_level <= LEVEL_COUNT
			&& sub_of(adventure_level) == LEVELS_PER_AREA;
	}

	/// <summary>
	/// 迷你 boss：每大关第 10 关，但 5-10 是最终 boss，不算迷你（原版 `IsMiniBossLevel()`）
	/// </summary>
	public static bool is_mini_boss_level(int adventure_level)
	{
		if (!is_area_final_level(adventure_level))
			return false;
		return area_of(adventure_level) < AREA_COUNT;
	}

	/// <summary>
	/// 最终 boss：冒险最后一关（5-10 = 第 50 关）
	/// </summary>
	public static bool is_final_boss_level(int adventure_level)
	{
		return adventure_level == LEVEL_COUNT;
	}

	#region 关卡 id 规则表（特定关卡的判断走 id，不写关号）

	/// <summary>
	/// 冒险序号 → id 列表（保序；顺序本身有意义时用，例如纸条号 = 第几张）
	/// </summary>
	public static Godot.Collections.Array<StringName> make_ids(params int[] adventure_levels)
	{
		var ids = new Godot.Collections.Array<StringName>();
		foreach (var adventure_level in adventure_levels)
		{
			if (adventure_level < 1 || adventure_level > LEVEL_COUNT)
			{
				Log.Error(string.Format("BattleLevels：关卡号 {0} 越界，规则表里这一条被跳过", adventure_level));
				continue;
			}
			ids.Add(make_id(adventure_level));
		}
		return ids;
	}

	/// <summary>
	/// 冒险序号 → id 集合（O(1) 判定，配 `is_one_of()` 用）
	/// </summary>
	public static HashSet<StringName> make_id_set(params int[] adventure_levels)
	{
		var ids = new HashSet<StringName>();
		foreach (var adventure_level in adventure_levels)
		{
			if (adventure_level < 1 || adventure_level > LEVEL_COUNT)
			{
				Log.Error(string.Format("BattleLevels：关卡号 {0} 越界，规则表里这一条被跳过", adventure_level));
				continue;
			}
			ids.Add(make_id(adventure_level));
		}
		return ids;
	}

	/// <summary>
	/// 关卡（id，或冒险序号；0 / 非冒险关）是不是 id 集合里的
	/// </summary>
	public static bool is_one_of(Variant level, HashSet<StringName> ids)
	{
		if (ids == null || ids.Count == 0)
			return false;
		if (level.VariantType == Variant.Type.Int || level.VariantType == Variant.Type.Float)
		{
			var number = level.AsInt32();
			if (number < 1 || number > LEVEL_COUNT)
				return false;
		}
		var key = _normalize_id(level);
		return !string.IsNullOrEmpty(key) && ids.Contains(new StringName(key));
	}

	/// <summary>
	/// 关卡（id 或冒险序号）→ 完整 id；非法返回空
	/// </summary>
	public static StringName resolve_id(Variant level)
	{
		var key = _normalize_id(level);
		return string.IsNullOrEmpty(key) ? new StringName("") : new StringName(key);
	}

	/// <summary>纸条关：每大关第 9 小关（9 / 19 / 29 / 39 / 49），顺序即纸条号</summary>
	public static readonly Godot.Collections.Array<StringName> NOTE_LEVEL_IDS = make_ids(9, 19, 29, 39, 49);

	/// <summary>纸条关的集合版（判定用）</summary>
	public static readonly HashSet<StringName> NOTE_LEVEL_ID_SET = make_id_set(9, 19, 29, 39, 49);

	/// <summary>教程关 1-1~1-4（铲子 / 铺草 / 卡槽教学）</summary>
	public static readonly HashSet<StringName> TUTORIAL_LEVEL_IDS = make_id_set(1, 2, 3, 4);

	/// <summary>冒险第一关 1-1（首周目没有旗帜波）</summary>
	public static readonly HashSet<StringName> FIRST_LEVEL_IDS = make_id_set(1);

	/// <summary>固定卡槽关 1-1~1-7（原版 `ChooseSeedsOnCurrentLevel()` 的 `mLevel &lt;= 7`）</summary>
	public static readonly HashSet<StringName> FIXED_BANK_LEVEL_IDS = make_id_set(1, 2, 3, 4, 5, 6, 7);

	#endregion

	/// <summary>
	/// 冒险序号 → 关卡 id（1 → `pvz:adventure_01_01`）
	/// </summary>
	public static StringName make_id(int adventure_level)
	{
		return new StringName(string.Format("{0}:{1}", ID_NAMESPACE, base_name(adventure_level)));
	}

	/// <summary>
	/// 冒险序号 → 脚本文件名（1 → `adventure_01_01`）
	/// </summary>
	public static string base_name(int adventure_level)
	{
		if (adventure_level < 1)
			return "";
		return string.Format("adventure_{0:D2}_{1:D2}", area_of(adventure_level), sub_of(adventure_level));
	}

	/// <summary>
	/// 冒险序号 → 脚本路径（`res://src/core/battle/levels/adventure_01_01.gd`）
	///
	/// C# 版口径：文件名 = 类名（`Adventure0101.cs`），所以把 snake 名转成 Pascal 再拼 `.cs`。
	/// </summary>
	public static string script_path(int adventure_level)
	{
		var base_name_value = base_name(adventure_level);
		if (string.IsNullOrEmpty(base_name_value))
			return "";
		return string.Format("{0}/{1}.cs", SCRIPT_DIR, _pascal(base_name_value));
	}

	/// <summary>
	/// 二周目变体的文件名（1 → `adventure_01_01_round2`；与正本同目录）
	/// </summary>
	public static string round_variant_base_name(int adventure_level)
	{
		var base_name_value = base_name(adventure_level);
		if (string.IsNullOrEmpty(base_name_value) || adventure_level > ROUND_VARIANT_LAST_LEVEL)
			return "";
		return base_name_value + ROUND_VARIANT_SUFFIX;
	}

	/// <summary>
	/// 二周目变体的注册 id（1 → `pvz:adventure_01_01_round2`）
	/// </summary>
	public static StringName make_round_variant_id(int adventure_level)
	{
		var base_name_value = round_variant_base_name(adventure_level);
		if (string.IsNullOrEmpty(base_name_value))
			return "";
		return new StringName(string.Format("{0}:{1}", ID_NAMESPACE, base_name_value));
	}

	/// <summary>
	/// 二周目变体的脚本路径；没有变体（1-8 及以后 / 序号非法）返回空串
	/// </summary>
	public static string round_variant_script_path(int adventure_level)
	{
		var base_name_value = round_variant_base_name(adventure_level);
		if (string.IsNullOrEmpty(base_name_value))
			return "";
		return string.Format("{0}/{1}.cs", SCRIPT_DIR, _pascal(base_name_value));
	}

	/// <summary>
	/// 全部冒险关卡 id（1-1 … 5-10，按序号）
	/// </summary>
	public static Godot.Collections.Array<StringName> get_all_ids()
	{
		var ids = new Godot.Collections.Array<StringName>();
		for (int adventure_level = 1; adventure_level <= LEVEL_COUNT; adventure_level++)
			ids.Add(make_id(adventure_level));
		return ids;
	}

	#endregion

	#region 登记

	/// <summary>
	/// 登记 50 关；返回成功条数。脚本缺失只跳过那一关（并报错），不影响其它关
	/// </summary>
	public static int register_into(ModRegistries registries)
	{
		if (registries == null)
		{
			Log.Error("BattleLevels：注册表集合不可用，关卡登记被跳过");
			return 0;
		}
		registries.define_schema(TABLE, EntrySchema.ForDictionary("level",
			("script", Variant.Type.String), ("display_name", Variant.Type.String)));
		var registered = 0;
		for (int adventure_level = 1; adventure_level <= LEVEL_COUNT; adventure_level++)
		{
			var path = script_path(adventure_level);
			if (string.IsNullOrEmpty(path) || !ResourceLoader.Exists(path))
			{
				Log.Error(string.Format("BattleLevels：第 {0} 关的脚本缺失（{1}），本关不会出现在注册表里",
					adventure_level, path));
				continue;
			}
			var level_id = make_id(adventure_level);
			if (registries.register(TABLE, level_id, new GodotDictionary
			{
				{ "script", path },
				{ "adventure_level", adventure_level },
				{ "display_name", display_name_of(adventure_level) },
			}))
				registered += 1;
			// 二周目变体（可选）：只登记 1-1~1-7 里真的存在的那几份；
			// 不进 `get_all_ids()` / 选关页，「50 关」的口径不被它撑大（同 Dream 的 `_round_variant_path_by_id`）。
			var variant_path = round_variant_script_path(adventure_level);
			if (!string.IsNullOrEmpty(variant_path) && ResourceLoader.Exists(variant_path))
			{
				var variant_id = make_round_variant_id(adventure_level);
				if (registries.register(TABLE, variant_id, new GodotDictionary
				{
					{ "script", variant_path },
					{ "adventure_level", adventure_level },
					{ "display_name", display_name_of(adventure_level) },
				}))
					registered += 1;
			}
		}
		foreach (var key in MINIGAME_LEVELS.Keys)
		{
			var level_id = new StringName(key.AsString());
			var data = MINIGAME_LEVELS[key].AsGodotDictionary();
			if (registries.register(TABLE, level_id, data.Duplicate()))
				registered += 1;
		}
		// 生存 15 关：id / 名字只由 `SurvivalProgress` 一处给，脚本名从 id 推
		var survival_ids = SurvivalProgress.get_all_level_ids();
		for (int survival_index = 0; survival_index < survival_ids.Count; survival_index++)
		{
			var level_id = survival_ids[survival_index];
			var path = survival_script_path(level_id);
			if (string.IsNullOrEmpty(path) || !ResourceLoader.Exists(path))
			{
				Log.Error(string.Format("BattleLevels：生存关卡 {0} 的脚本缺失（{1}）", level_id.ToString(), path));
				continue;
			}
			if (registries.register(TABLE, level_id, new GodotDictionary
			{
				{ "script", path },
				{ "adventure_level", 0 },
				{ "display_name", SurvivalProgress.display_name_of(SurvivalProgress.entry_index_of(level_id)) },
			}))
				registered += 1;
		}
		return registered;
	}

	/// <summary>
	/// 登记一条 JSON 关卡（`{json, display_name, adventure_level}`）；返回是否登记成功
	///
	/// 本体 50 关不用这条（仍是脚本）；模组 / 自制关卡想数据化时调它，或者直接
	/// `registries.register("level", id, {json: path, display_name: ...})`。
	/// </summary>
	public static bool register_json_level(ModRegistries registries, StringName level_id, string json_path,
		string display_name = "", int adventure_level = 0)
	{
		if (registries == null || level_id == "" || string.IsNullOrEmpty(json_path))
		{
			Log.Error(string.Format("BattleLevels：JSON 关卡登记参数不完整（{0} → {1}）",
				level_id.ToString(), json_path ?? ""));
			return false;
		}
		var name = display_name;
		if (string.IsNullOrEmpty(name))
		{
			var probe = JsonBattleLevel.load(json_path);
			if (probe != null)
				name = probe.display_name;
		}
		return registries.register(TABLE, level_id, new GodotDictionary
		{
			// schema 要求 script 键存在；JSON 关卡留空，`create()` 看到 json 就优先走 JSON
			{ "script", "" },
			{ JSON_KEY, json_path },
			{ "adventure_level", adventure_level },
			{ "display_name", name },
		});
	}

	/// <summary>
	/// 生存关卡 id → 脚本路径（`pvz:survival_01_normal` → `…/survival_01_normal.gd`）
	/// </summary>
	public static string survival_script_path(StringName level_id)
	{
		var text = level_id.ToString();
		var prefix = ID_NAMESPACE + ":";
		if (!text.StartsWith(prefix, StringComparison.Ordinal))
			return "";
		return string.Format("{0}/{1}.cs", SCRIPT_DIR, _pascal(text.Substring(prefix.Length)));
	}

	/// <summary>
	/// 冒险序号 → 显示名（`1-1`）；只用于登记值，不做本地化
	/// </summary>
	public static string display_name_of(int adventure_level)
	{
		if (adventure_level < 1)
			return "";
		return string.Format("{0}-{1}", area_of(adventure_level), sub_of(adventure_level));
	}

	#endregion

	#region 取用

	/// <summary>
	/// 某关的登记内容（`{script, adventure_level, display_name}`）；没登记返回空字典
	/// </summary>
	public static GodotDictionary find_definition(ModRegistries registries, Variant level_id)
	{
		return RegistryAccess.find_dictionary(registries, TABLE, level_id, "BattleLevels");
	}

	/// <summary>
	/// 造一份关卡实例；没登记 / 脚本坏 / 数据不合法都返回 null（已打日志）。
	/// [param level_id] 可以传 `pvz:adventure_01_01` 或冒险序号 `1`。
	/// </summary>
	public static BattleLevel create(ModRegistries registries, Variant level_id)
	{
		var key = _normalize_id(level_id);
		if (string.IsNullOrEmpty(key))
		{
			Log.Error(string.Format("BattleLevels：非法的关卡 id（{0}）", level_id.ToString()));
			return null;
		}
		var definition = find_definition(registries, key);
		if (definition.Count == 0)
		{
			Log.Error(string.Format("BattleLevels：没有登记关卡 {0}", key));
			return null;
		}
		var json_path_value = definition.TryGetValue(JSON_KEY, out var json_value) ? json_value.AsString() : "";
		BattleLevel level;
		if (!string.IsNullOrEmpty(json_path_value))
		{
			// JSON 关卡：参数全在文件里，不再有脚本
			level = JsonBattleLevel.load(json_path_value);
			if (level == null)
			{
				Log.Error(string.Format("BattleLevels：关卡 {0} 的 JSON 读不出来（{1}）", key, json_path_value));
				return null;
			}
		}
		else
		{
			var script_path_value = definition.TryGetValue("script", out var script_value) ? script_value.AsString() : "";
			if (string.IsNullOrEmpty(script_path_value))
			{
				Log.Error(string.Format("BattleLevels：关卡 {0} 没写 script 路径（也没有 json）", key));
				return null;
			}
			var script = AssetRegistry.get_resource(script_path_value) as Script;
			if (script == null)
			{
				Log.Error(string.Format("BattleLevels：关卡脚本取不到（{0} → {1}）", key, script_path_value));
				return null;
			}
			// `Script` 的 C# 绑定没有 `New()`，走 `call("new")`（与源版 `script.new()` 同义）
			var instance = script.Call("new");
			level = instance.VariantType == Variant.Type.Nil ? null : instance.AsGodotObject() as BattleLevel;
			if (level == null)
			{
				Log.Error(string.Format("BattleLevels：关卡脚本不是 BattleLevel 子类（{0}）", script_path_value));
				return null;
			}
		}
		level.level_id = new StringName(key);
		if (!level.is_valid())
		{
			Log.Error(string.Format("BattleLevels：关卡 {0} 的数据不完整（display_name={1} scene_id={2} wave={3}）",
				key, level.display_name, level.scene_id.ToString(), level.wave_count));
			return null;
		}
		var expected = definition.TryGetValue("adventure_level", out var expected_value) ? expected_value.AsInt32() : 0;
		if (expected > 0 && level.adventure_level != expected)
		{
			Log.Error(string.Format("BattleLevels：关卡 {0} 的 adventure_level 登记为 {1}、脚本里是 {2}，修正后再用",
				key, expected, level.adventure_level));
			return null;
		}
		return level;
	}

	/// <summary>
	/// 按冒险序号造关卡（`create` 的语法糖）
	///
	/// [param round_index] &gt; 1 且这一关登记了 `_round2` 变体时取变体（周目差异各写一份脚本，
	/// 不在正本里写 `if 周目`）；没有变体（1-8 及以后 / 变体文件缺失）回退正本。
	/// </summary>
	public static BattleLevel create_adventure(ModRegistries registries, int adventure_level, int round_index = 1)
	{
		if (adventure_level < 1 || adventure_level > LEVEL_COUNT)
		{
			Log.Error(string.Format("BattleLevels：冒险序号越界（{0}）", adventure_level));
			return null;
		}
		if (round_index > 1)
		{
			var variant_id = make_round_variant_id(adventure_level);
			if (variant_id != "" && find_definition(registries, variant_id).Count > 0)
				return create(registries, variant_id);
		}
		return create(registries, make_id(adventure_level));
	}

	/// <summary>
	/// 这一关有没有登记二周目变体（给「进关预览 / 调试」这类只读口径用）
	/// </summary>
	public static bool has_round_variant(ModRegistries registries, int adventure_level)
	{
		var variant_id = make_round_variant_id(adventure_level);
		return variant_id != "" && find_definition(registries, variant_id).Count > 0;
	}

	/// <summary>
	/// 已登记的关卡 id（登记顺序）；表不存在返回空数组
	/// </summary>
	public static Godot.Collections.Array<StringName> get_registered_ids(ModRegistries registries)
	{
		var ids = new Godot.Collections.Array<StringName>();
		if (registries == null)
			return ids;
		var table = registries.get_registry(TABLE);
		if (table == null)
			return ids;
		foreach (var id in table.get_ids())
			ids.Add(id);
		return ids;
	}

	#endregion

	#region 内部

	/// <summary>
	/// `1` / `"1"` / `"pvz:adventure_01_01"` 统一成完整 key；其余返回空串
	/// </summary>
	public static string _normalize_id(Variant level_id)
	{
		if (level_id.VariantType == Variant.Type.Int || level_id.VariantType == Variant.Type.Float)
			return make_id(level_id.AsInt32()).ToString();
		var text = level_id.AsString();
		if (string.IsNullOrEmpty(text))
			return "";
		if (text.Contains(":"))
			return text;
		if (text.Length > 0 && int.TryParse(text, out var parsed))
			return make_id(parsed).ToString();
		return "";
	}

	/// <summary>
	/// snake 文件名 → 类名（`adventure_01_01[_round2]` → `Adventure0101[Round2]`）
	///
	/// C# 版新增：源版脚本文件名就是 snake，C# 的类名 / 文件名是 Pascal，serpent 转换只用于拼脚本路径。
	/// </summary>
	public static string _pascal(string snake)
	{
		var builder = new System.Text.StringBuilder();
		foreach (var part in snake.Split('_'))
		{
			if (part.Length == 0)
				continue;
			builder.Append(char.ToUpperInvariant(part[0]));
			if (part.Length > 1)
				builder.Append(part.Substring(1));
		}
		return builder.ToString();
	}

	#endregion
}
