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
		throw new NotImplementedException("TODO 移植 src/core/battle/adventure_progress.gd:27");
	}

	/// <summary>
	/// 拼出进关参数；[param level] 传 0 = 打当前该打的那一关。
	/// 没用户 / 序号非法 / 关卡脚本坏了都返回空字典（调用方据此提示，不要进关）。
	/// </summary>
	public static GodotDictionary build_entry(int level = 0)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/adventure_progress.gd:34");
	}

	/// <summary>
	/// 取一关的关卡定义（战斗场景进关时用；不存在返回 null）
	/// </summary>
	public static BattleLevel create_level(int level, int round_index = 1)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/adventure_progress.gd:63");
	}

	/// <summary>
	/// 一关是否是「重玩」（关卡号低于当前进度；原版 `mBoard-&gt;mIsReplay`）
	/// </summary>
	public static bool is_replay(int level)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/adventure_progress.gd:68");
	}

	/// <summary>
	/// 铲子是否已解锁（通关 1-4 之后；判定在 `PlayerProfile.is_shovel_unlocked()`）
	/// </summary>
	public static bool is_shovel_unlocked()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/adventure_progress.gd:74");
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
		throw new NotImplementedException("TODO 移植 src/core/battle/adventure_progress.gd:86");
	}

	#endregion
}
