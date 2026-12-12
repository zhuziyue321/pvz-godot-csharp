using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 生存模式的「进度层」：11 张卡（5 场地普通 + 5 场地困难 + 泳池无限）的映射、记录与奖杯。
///
/// 与 `AdventureProgress` / `ChallengeProgress` 的分工一致：
///   · 一关怎么打写在 `levels/survival_XX_*.gd`（`SurvivalLevel` 基类 + 参数）；
///   · 本类只回答「第几张卡进哪一关」「打满几面旗算通关」「记录怎么写」。
///
/// 记录口径照原版 `PlayerProfile.challenge_records[挑战表下标]`：
///   · 普通 / 困难：**守住几面旗就记几**（`SurvivalSaveScore()` 写 `GetSurvivalFlagsCompleted()`），
///     普通满 5 面、困难满 10 面才算通关（`HasBeatenChallenge`）；
///   · 无限：只记最高旗数，永远不算通关（卡片上画「最长记录：N 面旗」）。
///
/// 关卡下标与 `ChallengeDefs.ENTRIES` 的生存页一一对应（0~14，按原版数组顺序）：
///   0~4 普通（白天 / 黑夜 / 泳池 / 浓雾 / 屋顶）；
///   5~9 困难；10~14 是第三行 —— **只有中间第 12 格是无限（泳池）**，
///   其余四格是空位（原版生存页第三行没有别的卡）。
///
/// 移植自 `src/core/battle/survival_progress.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class SurvivalProgress : RefCounted
{
	/// <summary>
	/// 场地（对应原版 `BackgroundType` 的白天 / 夜晚 / 泳池 / 浓雾 / 屋顶）
	/// </summary>
	public enum Area
	{
		DAY = 1,
		NIGHT = 2,
		POOL = 3,
		FOG = 4,
		ROOF = 5,
	}

	/// <summary>
	/// 难度（原版 `IsSurvivalNormal / IsSurvivalHard / IsSurvivalEndless`）
	/// </summary>
	public enum Difficulty
	{
		NORMAL = 1,
		HARD = 2,
		ENDLESS = 3,
	}

	/// <summary>
	/// 生存页一共几格（含空位）：由挑战表里 `page == PAGE_SURVIVAL` 的条数派生，不手写 15
	/// </summary>
	public static readonly int ENTRY_COUNT = ChallengeDefs.slot_count_of_page(ChallengeDefs.PAGE_SURVIVAL);

	/// <summary>
	/// 真正能进的关：5 普通 + 5 困难 + 1 无限（不算空位，派生自挑战表）
	/// </summary>
	public static readonly int LEVEL_COUNT = ChallengeDefs.level_count_of_page(ChallengeDefs.PAGE_SURVIVAL);

	/// <summary>
	/// 唯一的无限关落在挑战表第几格（数据里 `endless = true` 的那条；原版 = 12）
	/// </summary>
	public static readonly int ENDLESS_INDEX = _find_endless_index();

	/// <summary>
	/// 普通 / 困难要守住的旗数（原版 `SURVIVAL_NORMAL_FLAGS / SURVIVAL_HARD_FLAGS`）
	/// </summary>
	public const int NORMAL_FLAGS = 5;

	public const int HARD_FLAGS = 10;

	/// <summary>
	/// 每阶（每面旗）的波数（原版 `Board::GetNumWavesPerSurvivalStage()`）：
	/// 普通一阶 10 波（1 面旗），困难 / 无限一阶 20 波（2 面旗）
	/// </summary>
	public const int NORMAL_WAVES_PER_STAGE = 10;

	public const int HARD_WAVES_PER_STAGE = 20;

	/// <summary>
	/// 每多少波一面旗（原版 `GetNumWavesPerFlag()`）
	/// </summary>
	public const int WAVES_PER_FLAG = 10;

	/// <summary>
	/// 场地 → 战斗场景 id
	/// </summary>
	public static readonly GodotDictionary AREA_SCENES = new GodotDictionary
	{
		{ (Variant)(int)Area.DAY, (Variant)BattleScenes.FRONT_DAY },
		{ (Variant)(int)Area.NIGHT, (Variant)BattleScenes.FRONT_NIGHT },
		{ (Variant)(int)Area.POOL, (Variant)BattleScenes.BACKYARD },
		{ (Variant)(int)Area.FOG, (Variant)BattleScenes.FOG },
		{ (Variant)(int)Area.ROOF, (Variant)BattleScenes.ROOF },
	};

	/// <summary>
	/// 场地 → 中文名（与 `ChallengeDefs` 生存页同名）
	/// </summary>
	public static readonly GodotDictionary AREA_NAMES = new GodotDictionary
	{
		{ (Variant)(int)Area.DAY, (Variant)"白天" },
		{ (Variant)(int)Area.NIGHT, (Variant)"黑夜" },
		{ (Variant)(int)Area.POOL, (Variant)"泳池" },
		{ (Variant)(int)Area.FOG, (Variant)"浓雾" },
		{ (Variant)(int)Area.ROOF, (Variant)"屋顶" },
	};

	/// <summary>
	/// 难度 → 关卡 id 后缀 / 名字后缀
	/// </summary>
	public static readonly GodotDictionary DIFFICULTY_KEYS = new GodotDictionary
	{
		{ (Variant)(int)Difficulty.NORMAL, (Variant)"normal" },
		{ (Variant)(int)Difficulty.HARD, (Variant)"hard" },
		{ (Variant)(int)Difficulty.ENDLESS, (Variant)"endless" },
	};

	public static readonly GodotDictionary DIFFICULTY_SUFFIXES = new GodotDictionary
	{
		{ (Variant)(int)Difficulty.NORMAL, (Variant)"" },
		{ (Variant)(int)Difficulty.HARD, (Variant)"(困难)" },
		{ (Variant)(int)Difficulty.ENDLESS, (Variant)"(无限)" },
	};

	#region 下标 → 配置

	/// <summary>
	/// 是不是生存页的格子（含空位；奖杯统计要跳过空位）
	/// </summary>
	public static bool is_survival_slot(int index)
	{
		return index >= 0 && index < ENTRY_COUNT;
	}

	/// <summary>
	/// 是不是能进的生存关（**无限只有泳池一座**：原版第三行只有「泳池(无限)」，
	/// 另外四格是空位；空位不算关，进不去、也不登记关卡）——按挑战表的 `blank` 判，不写死下标
	/// </summary>
	public static bool is_survival_index(int index)
	{
		if (index < 0 || index >= ENTRY_COUNT)
			return false;
		return !ChallengeDefs.is_blank(index);
	}

	/// <summary>
	/// 下标 → 场地（挑战表每行 5 格 = 白天~屋顶，取自 `col`，不靠取模）
	/// </summary>
	public static int area_of(int index)
	{
		if (index < 0 || index >= ENTRY_COUNT)
			return 0;
		return ChallengeDefs.col_of(index) + 1;
	}

	/// <summary>
	/// 下标 → 难度（挑战表三行 = 普通 / 困难 / 无限，取自 `row`）
	/// </summary>
	public static int difficulty_of(int index)
	{
		if (index < 0 || index >= ENTRY_COUNT)
			return 0;
		return ChallengeDefs.row_of(index) + 1;
	}

	/// <summary>
	/// 唯一那座无限关（挑战表里 `endless = true` 的生存格）；数据坏了返回 -1
	/// </summary>
	private static int _find_endless_index()
	{
		for (var index = 0; index < ENTRY_COUNT; index++)
		{
			if (ChallengeDefs.is_endless(index))
				return index;
		}
		return -1;
	}

	/// <summary>
	/// 难度 → 每阶波数
	/// </summary>
	public static int waves_per_stage_of(int difficulty)
	{
		return difficulty == (int)Difficulty.NORMAL ? NORMAL_WAVES_PER_STAGE : HARD_WAVES_PER_STAGE;
	}

	/// <summary>
	/// 难度 → 要守住的旗数（0 = 无尽）
	/// </summary>
	public static int flags_required_of(int difficulty)
	{
		switch (difficulty)
		{
			case (int)Difficulty.NORMAL:
				return NORMAL_FLAGS;
			case (int)Difficulty.HARD:
				return HARD_FLAGS;
			default:
				return 0;
		}
	}

	/// <summary>
	/// 场地 → 战斗场景 id
	/// </summary>
	public static StringName scene_of(int area)
	{
		return AREA_SCENES.TryGetValue(area, out var value) ? new StringName(value.AsString()) : "";
	}

	/// <summary>
	/// 场地 + 难度 → 关卡名（「白天」「黑夜(困难)」…）
	/// </summary>
	public static string display_name(int area, int difficulty)
	{
		var area_name = AREA_NAMES.TryGetValue(area, out var name_value) ? name_value.AsString() : "?";
		var suffix = DIFFICULTY_SUFFIXES.TryGetValue(difficulty, out var suffix_value) ? suffix_value.AsString() : "";
		return string.Format("{0}{1}", area_name, suffix);
	}

	/// <summary>
	/// 下标 → 关卡名
	/// </summary>
	public static string display_name_of(int index)
	{
		return display_name(area_of(index), difficulty_of(index));
	}

	/// <summary>
	/// 下标 → 关卡 id（`pvz:survival_01_normal`）
	/// </summary>
	public static StringName level_id(int index)
	{
		if (!is_survival_index(index))
			return "";
		var key = DIFFICULTY_KEYS[difficulty_of(index)].AsString();
		return new StringName(string.Format("pvz:survival_{0:D2}_{1}", area_of(index), key));
	}

	/// <summary>
	/// 关卡 id → 挑战表下标（登记时取名字用；空位 / 未知返回 -1）
	/// </summary>
	public static int entry_index_of(StringName level_id_value)
	{
		for (int index = 0; index < ENTRY_COUNT; index++)
		{
			if (is_survival_index(index) && level_id(index) == level_id_value)
				return index;
		}
		return -1;
	}

	/// <summary>
	/// 全部生存关 id（登记顺序 = 挑战表下标顺序；空位不登记）
	/// </summary>
	public static Godot.Collections.Array<StringName> get_all_level_ids()
	{
		var ids = new Godot.Collections.Array<StringName>();
		for (int index = 0; index < ENTRY_COUNT; index++)
		{
			if (!is_survival_index(index))
				continue;
			ids.Add(level_id(index));
		}
		return ids;
	}

	#endregion

	#region 记录 / 奖杯

	/// <summary>
	/// 当前记录（0 = 没打过）
	/// </summary>
	public static int record_of(int index)
	{
		var profile = UserManager.Instance.get_current_profile();
		if (profile == null || !is_survival_index(index))
			return 0;
		return profile.get_challenge_record(index);
	}

	/// <summary>
	/// 是否算「通关」（原版 `HasBeatenChallenge`：普通 5 旗 / 困难 10 旗；无限永远不算）
	/// </summary>
	public static bool is_beaten(int index)
	{
		if (!is_survival_index(index))
			return false;
		var required = flags_required_of(difficulty_of(index));
		return required > 0 && record_of(index) >= required;
	}

	/// <summary>
	/// 这一张卡是否是无限关
	/// </summary>
	public static bool is_endless(int index)
	{
		return is_survival_index(index) && difficulty_of(index) == (int)Difficulty.ENDLESS;
	}

	/// <summary>
	/// 打到一半输了也要落盘（原版 `SurvivalSaveScore()`）：只往高了记
	/// </summary>
	public static void save_score(int index, int flags)
	{
		var profile = UserManager.Instance.get_current_profile();
		if (profile == null || !is_survival_index(index) || flags <= 0)
			return;
		var old = profile.get_challenge_record(index);
		if (flags <= old)
			return;
		profile.set_challenge_record(index, flags);
		UserManager.Instance.save_users();
		Log.Info(string.Format("生存进度：「{0}」记录更新到 {1} 面旗", display_name_of(index), flags));
	}

	/// <summary>
	/// 通关结算：写旗数 + 金币；首次达标时点亮「有新生存关」标记
	///
	/// 返回：`{ok, challenge_index, challenge_name, first_clear, record, unlocked, coins}`
	/// </summary>
	public static GodotDictionary complete(int index, int flags, int coins, string challenge_name)
	{
		var profile = UserManager.Instance.get_current_profile();
		if (profile == null)
		{
			Log.Error("生存进度：没有当前用户，通关结算被忽略");
			return new GodotDictionary { { "ok", false } };
		}
		if (!is_survival_index(index))
		{
			Log.Error(string.Format("生存进度：挑战表下标越界（{0}），通关结算被忽略", index));
			return new GodotDictionary { { "ok", false } };
		}
		var required = flags_required_of(difficulty_of(index));
		var old = profile.get_challenge_record(index);
		var first_clear = required > 0 && old < required;
		profile.set_challenge_record(index, Mathf.Max(old, flags));
		profile.add_coins(coins);
		var unlocked = new Godot.Collections.Array<string>();
		if (first_clear)
		{
			profile.has_new_survival = true;
			unlocked.Add("survival");
		}
		UserManager.Instance.save_users();
		Log.Info(string.Format("生存进度：「{0}」通关（下标 {1}，{2} 面旗{3}，金币 {4}）",
			challenge_name, index, flags, first_clear ? "，首次" : "，重玩", coins));
		return new GodotDictionary
		{
			{ "ok", true },
			{ "challenge_index", index },
			{ "challenge_name", challenge_name },
			{ "first_clear", first_clear },
			{ "record", profile.get_challenge_record(index) },
			{ "unlocked", unlocked },
			{ "coins", coins },
		};
	}

	#endregion
}
