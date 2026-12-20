using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险模式的「进度层」：按当前存档拿进关参数，通关后推进存档。
///
/// 分工：
///   · **这一关怎么打**（场景 / 波数 / 首波 / 特殊规则）在关卡脚本里，见 `BattleLevel` 与
///     `src/core/battle/levels/adventure_XX_YY.gd`；本类只负责「该打第几关」；
///   · `PlayerProfile`（`user://users/&lt;id&gt;/profile.json`）：下一关 / 金币 / 周目 / 模式解锁的权威；
///   · `AdventureSave`（`user://users/&lt;id&gt;/adventure.json`）：每关通关记录 / 奖励。
///
/// 关卡序号口径照原版：1 = 1-1，50 = 5-10。
///
/// 通关推进照原版 `LawnApp::UpdatePlayerProfileForFinishingLevel()`：
///   · 非最后一关且不是重玩 → `level + 1`；
///   · 通关 5-10 → `level = 1`、`finished_adventure + 1`、解锁生存模式；
///   · 重玩低关只写记录 / 金币，不动 `level`。
/// 解锁礼物的时机与原版不同：原版是 3-2 / 4-6 第 5 波后掉礼物，这里在通关那一刻直接给
/// （当前没有道具掉落系统；换成掉落时只改本文件，见 `docs/模块/战斗.md`）。
///
/// 移植自 `src/core/battle/adventure_progress.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class AdventureProgress : RefCounted
{
	/// <summary>
	/// 通关 3-2（第 22 关）解锁迷你游戏 / 4-6（第 36 关）解锁解谜（原版礼物关）
	/// </summary>
	public const int MINIGAMES_UNLOCK_LEVEL = 22;

	public const int PUZZLE_UNLOCK_LEVEL = 36;

	#region 进关参数

	/// <summary>
	/// 当前周目（首周目 = 1；`finished_adventure` 是已通关周目数）
	/// </summary>
	public static int get_round()
	{
		var profile = UserManager.Instance.get_current_profile();
		return profile != null ? profile.finished_adventure + 1 : 1;
	}

	/// <summary>
	/// 原版 `LawnApp::CanSpawnYetis()`：通关过一次冒险，且二周目（`finished_adventure &gt;= 2`）
	/// 或当前进度已到雪人的起始关（`profile.level &gt;= 40`）
	/// </summary>
	public const int YETI_STARTING_LEVEL = 40;

	public static bool can_spawn_yetis()
	{
		var profile = UserManager.Instance.get_current_profile();
		if (profile == null || profile.finished_adventure <= 0)
			return false;
		return profile.finished_adventure >= 2 || profile.level >= YETI_STARTING_LEVEL;
	}

	/// <summary>
	/// 拼出进关参数；[param level] 传 0 = 打当前该打的那一关。
	/// 没用户 / 序号非法 / 关卡脚本坏了都返回空字典（调用方据此提示，不要进关）。
	/// </summary>
	public static GodotDictionary build_entry(int level = 0)
	{
		var profile = UserManager.Instance.get_current_profile();
		if (profile == null)
		{
			Log.Warn("冒险进度：没有当前用户，无法生成进关参数");
			return new GodotDictionary();
		}
		var target = level > 0 ? level : profile.level;
		if (target < 1 || target > PlayerProfile.MAX_LEVEL)
		{
			Log.Error(string.Format("冒险进度：关卡序号非法（{0}）", target));
			return new GodotDictionary();
		}
		// 周目先算：二周目 1-1~1-7 取 `_round2` 变体脚本（见 `BattleLevels.create_adventure()`）
		var current_round = profile.finished_adventure + 1;
		var level_def = BattleLevels.create_adventure(ModLoader.Instance.registries, target, current_round);
		if (level_def == null)
		{
			Log.Error(string.Format("冒险进度：第 {0} 关的定义取不到，进关被拒绝", target));
			return new GodotDictionary();
		}
		return new GodotDictionary
		{
			{ "level", target },
			{ "level_id", level_def.level_id },
			{ "display_name", level_def.display_name },
			{ "round", current_round },
			{ "scene_id", level_def.scene_id },
			{ "flow_id", level_def.flow_id },
			{ "wave_count", level_def.get_wave_count(current_round) },
			{ "first_wave_delay", level_def.get_first_wave_delay(current_round) },
			{ "is_replay", target < profile.level },
		};
	}

	/// <summary>
	/// 取一关的关卡定义（战斗场景进关时用；不存在返回 null）
	/// </summary>
	public static BattleLevel create_level(int level, int round_index = 1)
	{
		return BattleLevels.create_adventure(ModLoader.Instance.registries, level, round_index);
	}

	/// <summary>
	/// 一关是否是「重玩」（关卡号低于当前进度；原版 `mBoard-&gt;mIsReplay`）
	/// </summary>
	public static bool is_replay(int level)
	{
		var profile = UserManager.Instance.get_current_profile();
		return profile != null && level < profile.level;
	}

	/// <summary>
	/// 铲子是否已解锁（通关 1-4 之后；判定在 `PlayerProfile.is_shovel_unlocked()`）
	/// </summary>
	public static bool is_shovel_unlocked()
	{
		var profile = UserManager.Instance.get_current_profile();
		return profile != null && profile.is_shovel_unlocked();
	}

	#endregion

	#region 通关结算

	/// <summary>
	/// 一关通关后推进存档（幂等：重复调用只会重复写同一份记录 + 金币）。
	///
	/// [param coins] 本关拾取的金币（由战斗侧结算传入；没有金币系统时传 0）
	/// [param is_replay_override] 是否重玩；不传时按「关卡号 &lt; 当前进度」自动判断
	/// 返回：`{ok, level, round, next_level, finished_round, unlocked, coins}`
	/// </summary>
	public static GodotDictionary complete_level(int level, int coins, bool is_replay_override = false)
	{
		var profile = UserManager.Instance.get_current_profile();
		if (profile == null)
		{
			Log.Error("冒险进度：没有当前用户，通关结算被忽略");
			return new GodotDictionary { { "ok", false } };
		}
		if (level < 1 || level > PlayerProfile.MAX_LEVEL)
		{
			Log.Error(string.Format("冒险进度：关卡序号非法（{0}），通关结算被忽略", level));
			return new GodotDictionary { { "ok", false } };
		}

		var current_round = profile.finished_adventure + 1;
		var replay = is_replay_override || level < profile.level;

		// 明细先落：记录
		var save = AdventureSave.load_from_dir(UserManager.Instance.get_current_user_dir());
		save.mark_cleared(level, current_round, coins);
		save.save();

		profile.add_coins(coins);
		var unlocked = new Godot.Collections.Array<string>();
		var started_next_round = false;
		var next_level = profile.level;

		if (!replay)
		{
			if (level >= PlayerProfile.MAX_LEVEL)
			{
				// 通关 5-10：回到 1-1、周目 +1、解锁生存模式（原版 SetLevel(51) / SetLevel(1) 的分支）
				profile.level = 1;
				profile.finished_adventure += 1;
				started_next_round = true;
				if (!profile.has_unlocked_survival_mode)
				{
					profile.has_unlocked_survival_mode = true;
					unlocked.Add("survival_mode");
				}
			}
			else
			{
				profile.level = level + 1;
			}
			next_level = profile.level;
			if (level == MINIGAMES_UNLOCK_LEVEL && !profile.has_unlocked_minigames)
			{
				profile.has_unlocked_minigames = true;
				unlocked.Add("minigames");
			}
			if (level == PUZZLE_UNLOCK_LEVEL && !profile.has_unlocked_puzzle_mode)
			{
				profile.has_unlocked_puzzle_mode = true;
				unlocked.Add("puzzle");
			}
		}

		UserManager.Instance.save_users();
		Log.Info(string.Format("冒险进度：通关第 {0} 关（周目 {1}{2}，金币 {3}，下一关 {4}）",
			level, current_round, replay ? "，重玩" : "", coins, next_level));
		var result = new GodotDictionary
		{
			{ "ok", true },
			{ "level", level },
			{ "round", current_round },
			{ "next_level", next_level },
			{ "finished_round", started_next_round },
			{ "unlocked", unlocked },
			{ "coins", coins },
		};
		CoreEvents.emit(CoreEvents.ADVENTURE_LEVEL_COMPLETED, result.Duplicate());
		CoreEvents.emit(CoreEvents.ADVENTURE_PROGRESS_CHANGED, new GodotDictionary
		{
			{ "level", level },
			{ "next_level", next_level },
			{ "round", current_round },
			{ "unlocked", unlocked },
			{ "coins", coins },
			{ "is_replay", replay },
		});
		return result;
	}

	#endregion
}
