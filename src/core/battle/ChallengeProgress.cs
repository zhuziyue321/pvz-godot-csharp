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
		{ (Variant)18, (Variant)"pvz:minigame_raining_seeds" },
		{ (Variant)19, (Variant)"pvz:minigame_04_beghouled" },
		{ (Variant)20, (Variant)"pvz:minigame_invisighoul" },
		{ (Variant)21, (Variant)"pvz:minigame_07_seeing_stars" },
		{ (Variant)22, (Variant)"pvz:minigame_zombiquarium" },
		{ (Variant)23, (Variant)"pvz:minigame_08_beghouled_twist" },
		{ (Variant)24, (Variant)"pvz:minigame_10_little_trouble" },
		{ (Variant)25, (Variant)"pvz:minigame_11_portal_combat" },
		{ (Variant)26, (Variant)"pvz:minigame_12_column" },
		{ (Variant)27, (Variant)"pvz:minigame_bobsled_bonanza" },
		{ (Variant)28, (Variant)"pvz:minigame_zombie_speed" },
		{ (Variant)29, (Variant)"pvz:minigame_15_whack_a_zombie" },
		{ (Variant)30, (Variant)"pvz:minigame_30_last_stand" },
		{ (Variant)33, (Variant)"pvz:minigame_pogo_party" },
		{ (Variant)34, (Variant)"pvz:minigame_final_boss" },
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
	/// 挑战表总条数 = `ChallengeDefs.ENTRIES.Count`（当前 55：生存 15 + 迷你 20 + 解谜 20）。
	/// 派生而非手写常量：往挑战表加一条不用回来改这里。
	/// </summary>
	public static int CHALLENGE_COUNT => ChallengeDefs.ENTRIES.Count;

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
		if (SurvivalProgress.is_survival_index(challenge_index))
			return SurvivalProgress.is_beaten(challenge_index);
		var profile = UserManager.Instance.get_current_profile();
		if (profile == null || challenge_index < 0 || challenge_index >= CHALLENGE_COUNT)
			return false;
		return profile.get_challenge_record(challenge_index) > 0;
	}

	/// <summary>
	/// 还差几座奖杯才凑齐金向日葵（原版 `TrophiesNeedForGoldSunflower()`）
	///
	/// 原版按 48 条挑战记录（生存 / 挑战 / 解谜三页）里「通关过」的条数算，
	/// 本项目只有 `challenge_records` 这一份记录，口径一致。
	/// </summary>
	public static int trophies_needed()
	{
		var profile = UserManager.Instance.get_current_profile();
		if (profile == null)
			return GOLD_SUNFLOWER_TROPHIES;
		var got = 0;
		var count = CHALLENGE_COUNT;
		for (int index = 0; index < count; index++)
		{
			if (SurvivalProgress.is_survival_slot(index))
			{
				// 生存页四个空位没有关，不计奖杯
				if (SurvivalProgress.is_survival_index(index) && SurvivalProgress.is_beaten(index))
					got += 1;
			}
			else if (profile.get_challenge_record(index) > 0)
			{
				got += 1;
			}
		}
		return Mathf.Max(GOLD_SUNFLOWER_TROPHIES - got, 0);
	}

	/// <summary>
	/// 挑战表下标对应的关卡 id；没实现返回空（生存页 0~14 直接查 `SurvivalProgress`）
	/// </summary>
	public static StringName get_level_id(int challenge_index)
	{
		if (SurvivalProgress.is_survival_index(challenge_index))
			return SurvivalProgress.level_id(challenge_index);
		return IMPLEMENTED_LEVELS.TryGetValue(challenge_index, out var value) ? new StringName(value.AsString()) : "";
	}

	/// <summary>
	/// 拼出进关参数（形状与 `AdventureProgress.build_entry()` 对齐，`level` 固定 0）
	///
	/// 没用户 / 关卡没登记 / 脚本坏了返回空字典。
	/// </summary>
	public static GodotDictionary build_entry(int challenge_index, StringName level_id)
	{
		var profile = UserManager.Instance.get_current_profile();
		if (profile == null)
		{
			Log.Warn("挑战进度：没有当前用户，无法生成进关参数");
			return new GodotDictionary();
		}
		var level_def = BattleLevels.create(ModLoader.Instance.registries, level_id);
		if (level_def == null)
		{
			Log.Error(string.Format("挑战进度：关卡 {0} 的定义取不到，进关被拒绝", level_id.ToString()));
			return new GodotDictionary();
		}
		return new GodotDictionary
		{
			{ "level", 0 },
			{ "level_id", level_def.level_id },
			{ "display_name", level_def.display_name },
			{ "challenge_index", challenge_index },
			{ "challenge_name", level_def.display_name },
			{ "round", 1 },
			{ "scene_id", level_def.scene_id },
			{ "flow_id", level_def.flow_id },
			{ "wave_count", level_def.get_wave_count(1) },
			{ "first_wave_delay", level_def.get_first_wave_delay(1) },
			{ "is_replay", profile.get_challenge_record(challenge_index) > 0 },
		};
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
		if (SurvivalProgress.is_survival_index(challenge_index))
		{
			Log.Error(string.Format("挑战进度：生存下标 {0} 要走 complete_survival()，已忽略", challenge_index));
			return new GodotDictionary { { "ok", false } };
		}
		var profile = UserManager.Instance.get_current_profile();
		if (profile == null)
		{
			Log.Error("挑战进度：没有当前用户，通关结算被忽略");
			return new GodotDictionary { { "ok", false } };
		}
		if (challenge_index < 0 || challenge_index >= CHALLENGE_COUNT)
		{
			Log.Error(string.Format("挑战进度：挑战表下标越界（{0}），通关结算被忽略", challenge_index));
			return new GodotDictionary { { "ok", false } };
		}

		var first_clear = profile.get_challenge_record(challenge_index) == 0;
		profile.set_challenge_record(challenge_index, Mathf.Max(profile.get_challenge_record(challenge_index), 1));
		profile.add_coins(coins);
		var unlocked = new Godot.Collections.Array<string>();
		if (first_clear)
		{
			// 原版通关一关后，选关界面把同一页的下一个可玩卡片标成「新」
			unlocked.Add(_touch_new_flag(profile, challenge_index));
		}
		UserManager.Instance.save_users();
		Log.Info(string.Format("挑战进度：「{0}」通关（下标 {1}{2}，金币 {3}）",
			challenge_name, challenge_index, first_clear ? "，首次" : "，重玩", coins));
		return new GodotDictionary
		{
			{ "ok", true },
			{ "challenge_index", challenge_index },
			{ "challenge_name", challenge_name },
			{ "first_clear", first_clear },
			{ "record", profile.get_challenge_record(challenge_index) },
			{ "unlocked", unlocked },
			{ "coins", coins },
		};
	}

	/// <summary>
	/// 首次通关点亮哪一页的「新」标记，返回标记名（计分板 / 选关界面读）
	/// </summary>
	public static string _touch_new_flag(PlayerProfile profile, int challenge_index)
	{
		// 页号从挑战表取（三页共用一份 `ENTRIES`，见 `ChallengeDefs`）
		var entry = ChallengeDefs.ENTRIES[challenge_index].AsGodotDictionary();
		var page = entry.TryGetValue("page", out var page_value) ? page_value.AsInt32() : -1;
		if (page != ChallengeDefs.PAGE_PUZZLE)
		{
			profile.has_new_minigame = true;
			return "minigame";
		}
		if (ChallengeDefs.is_izombie_group(challenge_index))
		{
			profile.has_new_izombie = true;
			return "izombie";
		}
		profile.has_new_scary_potter = true;
		return "scary_potter";
	}

	/// <summary>
	/// 生存页通关结算：记录的是「守住几面旗」而不是「通关次数」，见 `SurvivalProgress.complete()`
	/// </summary>
	public static GodotDictionary complete_survival(int challenge_index, int flags, int coins, string challenge_name)
	{
		if (!SurvivalProgress.is_survival_index(challenge_index))
		{
			Log.Error(string.Format("挑战进度：下标 {0} 不是生存关，已忽略", challenge_index));
			return new GodotDictionary { { "ok", false } };
		}
		return SurvivalProgress.complete(challenge_index, flags, coins, challenge_name);
	}

	/// <summary>
	/// 无尽砸罐子：每轮清完把轮数落盘（原版 `PuzzleSaveStreak()`），返回落盘后的记录
	///
	/// 无尽关不算「通关」：不写奖杯、不点亮「新关卡」，记录只是最高轮数，卡片按「%d轮」显示。
	/// </summary>
	public static int save_pot_streak(int challenge_index, int rounds)
	{
		var profile = UserManager.Instance.get_current_profile();
		if (profile == null)
		{
			Log.Warn("挑战进度：没有当前用户，砸罐子轮数没落盘");
			return 0;
		}
		if (challenge_index < 0 || challenge_index >= CHALLENGE_COUNT)
		{
			Log.Error(string.Format("挑战进度：砸罐子轮数下标越界（{0}）", challenge_index));
			return 0;
		}
		profile.set_challenge_record(challenge_index, Mathf.Max(rounds, 0));
		UserManager.Instance.save_users();
		return profile.get_challenge_record(challenge_index);
	}

	/// <summary>
	/// 无尽我是僵尸：每轮吃完把轮数落盘（原版 `PuzzleSaveStreak()`），返回落盘后的记录
	///
	/// 与无尽砸罐子同口径：不算通关、不写奖杯，记录只是最高轮数。
	/// </summary>
	public static int save_izombie_streak(int challenge_index, int rounds)
	{
		var profile = UserManager.Instance.get_current_profile();
		if (profile == null)
		{
			Log.Warn("挑战进度：没有当前用户，我是僵尸轮数没落盘");
			return 0;
		}
		if (challenge_index < 0 || challenge_index >= CHALLENGE_COUNT)
		{
			Log.Error(string.Format("挑战进度：我是僵尸轮数下标越界（{0}）", challenge_index));
			return 0;
		}
		profile.set_challenge_record(challenge_index, Mathf.Max(rounds, 0));
		UserManager.Instance.save_users();
		return profile.get_challenge_record(challenge_index);
	}
}
