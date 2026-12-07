using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 迷你游戏的「进度层」：按挑战表下标拼进关参数，通关后写 `PlayerProfile.challenge_records`。
///
/// 与 `AdventureProgress` 的分工相同：关卡怎么打写在 `minigame_XX_*.gd`，
/// 本类只负责「从选关界面进哪一关」和「通关记录 / 奖杯 / 新解锁标记」。
///
/// 挑战记录口径照原版：`PlayerProfile.challenge_records[挑战表下标]`，
/// 0 = 未通关，≥1 = 通关次数；奖杯（迷你游戏关卡奖励）由战斗流程掉，本类只管写记录。
///
/// 移植自 `src/core/battle/challenge_progress.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ChallengeProgress : RefCounted
{
	/// <summary>
	/// 挑战表下标 → 已经能玩的关卡 id（`BattleLevels.MINIGAME_LEVELS` 的子集）
	/// 不在这里的卡片点下去仍是「关卡玩法尚未移植」；生存页 0~14 由 `SurvivalProgress` 直接映射
	/// </summary>
	public static readonly GodotDictionary IMPLEMENTED_LEVELS = new GodotDictionary
	{
		{ (Variant)15, (Variant)"pvz:minigame_zombotany" },
		{ (Variant)31, (Variant)"pvz:minigame_zombotany_2" },
		{ (Variant)16, (Variant)"pvz:minigame_01_bowling" },
		{ (Variant)32, (Variant)"pvz:minigame_02_bowling2" },
		{ (Variant)17, (Variant)"pvz:minigame_03_slot_machine" },
		{ (Variant)19, (Variant)"pvz:minigame_04_beghouled" },
		{ (Variant)21, (Variant)"pvz:minigame_07_seeing_stars" },
		{ (Variant)23, (Variant)"pvz:minigame_08_beghouled_twist" },
		{ (Variant)24, (Variant)"pvz:minigame_10_little_trouble" },
		{ (Variant)29, (Variant)"pvz:minigame_15_whack_a_zombie" },
		{ (Variant)35, (Variant)"pvz:puzzle_vasebreaker_1" },
		{ (Variant)36, (Variant)"pvz:puzzle_vasebreaker_2" },
		{ (Variant)37, (Variant)"pvz:puzzle_vasebreaker_3" },
		{ (Variant)38, (Variant)"pvz:puzzle_vasebreaker_4" },
		{ (Variant)39, (Variant)"pvz:puzzle_vasebreaker_5" },
		{ (Variant)40, (Variant)"pvz:puzzle_vasebreaker_6" },
		{ (Variant)41, (Variant)"pvz:puzzle_vasebreaker_7" },
		{ (Variant)42, (Variant)"pvz:puzzle_vasebreaker_8" },
		{ (Variant)43, (Variant)"pvz:puzzle_vasebreaker_9" },
		{ (Variant)44, (Variant)"pvz:puzzle_vasebreaker_endless" },
		{ (Variant)45, (Variant)"pvz:puzzle_izombie_1" },
		{ (Variant)46, (Variant)"pvz:puzzle_izombie_2" },
		{ (Variant)47, (Variant)"pvz:puzzle_izombie_3" },
		{ (Variant)48, (Variant)"pvz:puzzle_izombie_4" },
		{ (Variant)49, (Variant)"pvz:puzzle_izombie_5" },
		{ (Variant)50, (Variant)"pvz:puzzle_izombie_6" },
		{ (Variant)51, (Variant)"pvz:puzzle_izombie_7" },
		{ (Variant)52, (Variant)"pvz:puzzle_izombie_8" },
		{ (Variant)53, (Variant)"pvz:puzzle_izombie_9" },
		{ (Variant)54, (Variant)"pvz:puzzle_izombie_endless" },
	};

	/// <summary>
	/// 挑战表总条数（`ChallengeDefs.ENTRIES` 现有 55 条：生存 15 + 迷你 20 + 解谜 20）
	/// </summary>
	public const int CHALLENGE_COUNT = 55;

	/// <summary>
	/// 拿满金向日葵奖杯要几座奖杯（原版 `TrophiesNeedForGoldSunflower()` = 48 - 已拿）
	/// </summary>
	public const int GOLD_SUNFLOWER_TROPHIES = 48;

	/// <summary>
	/// 这一项是不是已经通关过（原版 `HasBeatenChallenge()`）
	///
	/// 生存页不是「打过就算」：普通要守满 5 面旗、困难 10 面旗，无限永远不算通关。
	/// </summary>
	public static bool is_cleared(int challenge_index)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/challenge_progress.gd:65");
	}

	/// <summary>
	/// 还差几座奖杯才凑齐金向日葵（原版 `TrophiesNeedForGoldSunflower()`）
	///
	/// 原版按 48 条挑战记录（生存 / 挑战 / 解谜三页）里「通关过」的条数算，
	/// 本项目只有 `challenge_records` 这一份记录，口径一致。
	/// </summary>
	public static int trophies_needed()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/challenge_progress.gd:78");
	}

	/// <summary>
	/// 挑战表下标对应的关卡 id；没实现返回空（生存页 0~14 直接查 `SurvivalProgress`）
	/// </summary>
	public static StringName get_level_id(int challenge_index)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/challenge_progress.gd:94");
	}

	/// <summary>
	/// 拼出进关参数（形状与 `AdventureProgress.build_entry()` 对齐，`level` 固定 0）
	///
	/// 没用户 / 关卡没登记 / 脚本坏了返回空字典。
	/// </summary>
	public static GodotDictionary build_entry(int challenge_index, StringName level_id)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/challenge_progress.gd:103");
	}

	/// <summary>
	/// 通关结算：写挑战记录 + 金币；首次通关时点亮对应页的「新关卡」标记
	///
	/// 原版三个标记分开：迷你游戏 `mHasNewMiniGame` / 花瓶终结者 `mHasNewScaryPotter` /
	/// 我是僵尸 `mHasNewIZombie`，选关界面按页读各自的标记闪「新」。
	/// 返回：`{ok, challenge_index, challenge_name, first_clear, record, unlocked, coins}`
	/// </summary>
	public static GodotDictionary complete(int challenge_index, int coins, string challenge_name)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/challenge_progress.gd:132");
	}

	/// <summary>
	/// 首次通关点亮哪一页的「新」标记，返回标记名（计分板 / 选关界面读）
	/// </summary>
	public static string _touch_new_flag(PlayerProfile profile, int challenge_index)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/challenge_progress.gd:166");
	}

	/// <summary>
	/// 生存页通关结算：记录的是「守住几面旗」而不是「通关次数」，见 `SurvivalProgress.complete()`
	/// </summary>
	public static GodotDictionary complete_survival(int challenge_index, int flags, int coins, string challenge_name)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/challenge_progress.gd:179");
	}

	/// <summary>
	/// 无尽砸罐子：每轮清完把轮数落盘（原版 `PuzzleSaveStreak()`），返回落盘后的记录
	///
	/// 无尽关不算「通关」：不写奖杯、不点亮「新关卡」，记录只是最高轮数，卡片按「%d轮」显示。
	/// </summary>
	public static int save_pot_streak(int challenge_index, int rounds)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/challenge_progress.gd:190");
	}

	/// <summary>
	/// 无尽我是僵尸：每轮吃完把轮数落盘（原版 `PuzzleSaveStreak()`），返回落盘后的记录
	///
	/// 与无尽砸罐子同口径：不算通关、不写奖杯，记录只是最高轮数。
	/// </summary>
	public static int save_izombie_streak(int challenge_index, int rounds)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/challenge_progress.gd:206");
	}
}
