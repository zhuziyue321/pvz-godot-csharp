using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 益智模式「花瓶终结者」的公共底座（原版 `GAMEMODE_SCARY_POTTER_1..9` + `_ENDLESS`）
///
/// 和冒险 4-5 是同一套罐子玩法，但那一关是「三批 + 批间戴夫台词」，它留在
/// `adventure_04_05.gd` 里；这里只服务解谜页那 10 张卡：
///   · **一关一盘**：罐子一次摆满（列段照 `Challenge::ScaryPotterPopulate()` 逐条抄）；
///   · 没有选卡、没有看僵尸、没有小推车（原版 `Board::InitLawnMowers()` 的
///     `!IsScaryPotterLevel()` 分支）；卡槽只有 1 张樱桃炸弹、阳光 0、天空不掉阳光；
///   · 「罐空 + 场上无活僵尸」判胜（原版 `ScaryPotterIsCompleted()`），首次通关掉奖杯；
///   · 无尽关（`is_pot_endless`）每轮清完不判胜：记轮数 → 清场 → 摆下一轮。
///
/// 九张盘的内容 / 列段逐项抄 `Challenge::ScaryPotterPopulate()` 的 `mLevel == 0..8` 分支
/// （`columns` 就是原文的「9 列里踢掉 `ScaryPotterDontPlaceInCol()` 那几列」，每列 5 行）。
/// 第 9 张（破坏之王）多一只**僵尸脸**巨人罐：原版 `ScaryPotterChangePotType(ZOMBIE)` 把
/// 巨人罐换成 `POT_ZOMBIE` 外观，提前告诉玩家「这一罐里是巨人」。
///
/// 移植自 `src/core/battle/levels/scary_potter_level.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ScaryPotterLevel : BattleLevel
{
	/// <summary>
	/// 九张盘（下标 = 解谜页「花瓶」组内的序号，见 `ChallengeDefs.puzzle_local_index()`）
	/// </summary>
	public static readonly GodotArray STAGES = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"columns", (Variant)new GodotArray { (Variant)4, (Variant)5, (Variant)6, (Variant)7, (Variant)8 } }, { (Variant)"hint_pots", (Variant)2 }, { (Variant)"plants", (Variant)new GodotDictionary { { (Variant)"pvz:peashooter", (Variant)5 }, { (Variant)"pvz:snow_pea", (Variant)5 }, { (Variant)"pvz:squash", (Variant)5 } } }, { (Variant)"zombies", (Variant)new GodotDictionary { { (Variant)"pvz:normal", (Variant)6 }, { (Variant)"pvz:bucket", (Variant)3 }, { (Variant)"pvz:jack_in_the_box", (Variant)1 } } } },
		(Variant)new GodotDictionary { { (Variant)"columns", (Variant)new GodotArray { (Variant)3, (Variant)4, (Variant)5, (Variant)6, (Variant)7 } }, { (Variant)"hint_pots", (Variant)2 }, { (Variant)"plants", (Variant)new GodotDictionary { { (Variant)"pvz:repeater", (Variant)7 }, { (Variant)"pvz:snow_pea", (Variant)3 }, { (Variant)"pvz:wall_nut", (Variant)3 }, { (Variant)"pvz:potato_mine", (Variant)2 } } }, { (Variant)"zombies", (Variant)new GodotDictionary { { (Variant)"pvz:normal", (Variant)6 }, { (Variant)"pvz:bucket", (Variant)3 }, { (Variant)"pvz:jack_in_the_box", (Variant)1 } } } },
		(Variant)new GodotDictionary { { (Variant)"columns", (Variant)new GodotArray { (Variant)3, (Variant)4, (Variant)5, (Variant)6, (Variant)7, (Variant)8 } }, { (Variant)"hint_pots", (Variant)2 }, { (Variant)"plants", (Variant)new GodotDictionary { { (Variant)"pvz:repeater", (Variant)6 }, { (Variant)"pvz:snow_pea", (Variant)4 }, { (Variant)"pvz:squash", (Variant)2 }, { (Variant)"pvz:hypno_shroom", (Variant)3 }, { (Variant)"pvz:wall_nut", (Variant)3 } } }, { (Variant)"zombies", (Variant)new GodotDictionary { { (Variant)"pvz:normal", (Variant)8 }, { (Variant)"pvz:bucket", (Variant)2 }, { (Variant)"pvz:dancer", (Variant)1 }, { (Variant)"pvz:jack_in_the_box", (Variant)1 } } } },
		(Variant)new GodotDictionary { { (Variant)"columns", (Variant)new GodotArray { (Variant)2, (Variant)3, (Variant)4, (Variant)5, (Variant)6, (Variant)7, (Variant)8 } }, { (Variant)"hint_pots", (Variant)2 }, { (Variant)"plants", (Variant)new GodotDictionary { { (Variant)"pvz:puff_shroom", (Variant)11 }, { (Variant)"pvz:hypno_shroom", (Variant)4 }, { (Variant)"pvz:repeater", (Variant)4 } } }, { (Variant)"zombies", (Variant)new GodotDictionary { { (Variant)"pvz:jack_in_the_box", (Variant)8 }, { (Variant)"pvz:normal", (Variant)7 }, { (Variant)"pvz:football", (Variant)1 } } } },
		(Variant)new GodotDictionary { { (Variant)"columns", (Variant)new GodotArray { (Variant)2, (Variant)3, (Variant)4, (Variant)5, (Variant)6, (Variant)7, (Variant)8 } }, { (Variant)"hint_pots", (Variant)2 }, { (Variant)"plants", (Variant)new GodotDictionary { { (Variant)"pvz:repeater", (Variant)6 }, { (Variant)"pvz:pumpkin", (Variant)3 }, { (Variant)"pvz:squash", (Variant)4 }, { (Variant)"pvz:hypno_shroom", (Variant)2 }, { (Variant)"pvz:snow_pea", (Variant)2 }, { (Variant)"pvz:magnet_shroom", (Variant)3 } } }, { (Variant)"zombies", (Variant)new GodotDictionary { { (Variant)"pvz:normal", (Variant)6 }, { (Variant)"pvz:bucket", (Variant)5 }, { (Variant)"pvz:jack_in_the_box", (Variant)1 }, { (Variant)"pvz:football", (Variant)3 } } } },
		(Variant)new GodotDictionary { { (Variant)"columns", (Variant)new GodotArray { (Variant)2, (Variant)3, (Variant)4, (Variant)5, (Variant)6, (Variant)7, (Variant)8 } }, { (Variant)"hint_pots", (Variant)2 }, { (Variant)"plants", (Variant)new GodotDictionary { { (Variant)"pvz:repeater", (Variant)7 }, { (Variant)"pvz:squash", (Variant)2 }, { (Variant)"pvz:tall_nut", (Variant)5 }, { (Variant)"pvz:threepeater", (Variant)2 }, { (Variant)"pvz:torchwood", (Variant)4 } } }, { (Variant)"zombies", (Variant)new GodotDictionary { { (Variant)"pvz:normal", (Variant)7 }, { (Variant)"pvz:pole_vaulter", (Variant)5 }, { (Variant)"pvz:football", (Variant)2 }, { (Variant)"pvz:jack_in_the_box", (Variant)1 } } } },
		(Variant)new GodotDictionary { { (Variant)"columns", (Variant)new GodotArray { (Variant)3, (Variant)4, (Variant)5, (Variant)6, (Variant)7, (Variant)8 } }, { (Variant)"hint_pots", (Variant)2 }, { (Variant)"plants", (Variant)new GodotDictionary { { (Variant)"pvz:spikeweed", (Variant)13 }, { (Variant)"pvz:wall_nut", (Variant)3 }, { (Variant)"pvz:squash", (Variant)3 } } }, { (Variant)"zombies", (Variant)new GodotDictionary { { (Variant)"pvz:normal", (Variant)10 }, { (Variant)"pvz:bucket", (Variant)1 } } } },
		(Variant)new GodotDictionary { { (Variant)"columns", (Variant)new GodotArray { (Variant)2, (Variant)3, (Variant)4, (Variant)5, (Variant)6, (Variant)7, (Variant)8 } }, { (Variant)"hint_pots", (Variant)2 }, { (Variant)"plants", (Variant)new GodotDictionary { { (Variant)"pvz:puff_shroom", (Variant)7 }, { (Variant)"pvz:tall_nut", (Variant)3 }, { (Variant)"pvz:squash", (Variant)5 }, { (Variant)"pvz:repeater", (Variant)4 } } }, { (Variant)"zombies", (Variant)new GodotDictionary { { (Variant)"pvz:jack_in_the_box", (Variant)8 }, { (Variant)"pvz:normal", (Variant)4 }, { (Variant)"pvz:pogo", (Variant)4 } } } },
		(Variant)new GodotDictionary { { (Variant)"columns", (Variant)new GodotArray { (Variant)2, (Variant)3, (Variant)4, (Variant)5, (Variant)6, (Variant)7, (Variant)8 } }, { (Variant)"hint_pots", (Variant)2 }, { (Variant)"zombie_hint_pots", (Variant)1 }, { (Variant)"plants", (Variant)new GodotDictionary { { (Variant)"pvz:repeater", (Variant)6 }, { (Variant)"pvz:snow_pea", (Variant)2 }, { (Variant)"pvz:peashooter", (Variant)2 }, { (Variant)"pvz:threepeater", (Variant)2 }, { (Variant)"pvz:squash", (Variant)5 }, { (Variant)"pvz:potato_mine", (Variant)1 }, { (Variant)"pvz:wall_nut", (Variant)1 }, { (Variant)"pvz:plantern", (Variant)1 } } }, { (Variant)"zombies", (Variant)new GodotDictionary { { (Variant)"pvz:normal", (Variant)8 }, { (Variant)"pvz:bucket", (Variant)5 }, { (Variant)"pvz:jack_in_the_box", (Variant)1 }, { (Variant)"pvz:gargantuar", (Variant)1 } } } },
	};

	/// <summary>
	/// 无尽关前两轮 = 冒险 4-5 的前两批；第 3 轮起换成「更多植物 + 巨人」的满盘
	/// </summary>
	public static readonly GodotArray ENDLESS_OPENING = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"columns", (Variant)new GodotArray { (Variant)6, (Variant)7, (Variant)8 } }, { (Variant)"hint_pots", (Variant)0 }, { (Variant)"plants", (Variant)new GodotDictionary { { (Variant)"pvz:peashooter", (Variant)5 }, { (Variant)"pvz:squash", (Variant)5 } } }, { (Variant)"zombies", (Variant)new GodotDictionary { { (Variant)"pvz:normal", (Variant)4 }, { (Variant)"pvz:bucket", (Variant)1 } } } },
		(Variant)new GodotDictionary { { (Variant)"columns", (Variant)new GodotArray { (Variant)5, (Variant)6, (Variant)7, (Variant)8 } }, { (Variant)"hint_pots", (Variant)2 }, { (Variant)"plants", (Variant)new GodotDictionary { { (Variant)"pvz:peashooter", (Variant)4 }, { (Variant)"pvz:snow_pea", (Variant)5 }, { (Variant)"pvz:squash", (Variant)4 } } }, { (Variant)"zombies", (Variant)new GodotDictionary { { (Variant)"pvz:normal", (Variant)5 }, { (Variant)"pvz:bucket", (Variant)1 }, { (Variant)"pvz:football", (Variant)1 } } } },
		(Variant)new GodotDictionary { { (Variant)"columns", (Variant)new GodotArray { (Variant)3, (Variant)4, (Variant)5, (Variant)6, (Variant)7 } }, { (Variant)"hint_pots", (Variant)2 }, { (Variant)"plants", (Variant)new GodotDictionary { { (Variant)"pvz:repeater", (Variant)7 }, { (Variant)"pvz:squash", (Variant)2 }, { (Variant)"pvz:snow_pea", (Variant)3 }, { (Variant)"pvz:wall_nut", (Variant)3 } } }, { (Variant)"zombies", (Variant)new GodotDictionary { { (Variant)"pvz:normal", (Variant)6 }, { (Variant)"pvz:bucket", (Variant)3 }, { (Variant)"pvz:jack_in_the_box", (Variant)1 } } } },
	};

	/// <summary>
	/// 无尽满盘（第 3 轮起）：20 株植物 + 1 阳光罐 + 15 只僵尸，刚好铺满第 3~9 列 35 格
	/// </summary>
	public static readonly GodotDictionary ENDLESS_FULL = new GodotDictionary
	{
		{ (Variant)"columns", (Variant)new GodotArray { (Variant)2, (Variant)3, (Variant)4, (Variant)5, (Variant)6, (Variant)7, (Variant)8 } },
		{ (Variant)"hint_pots", (Variant)2 },
		{ (Variant)"plants", (Variant)new GodotDictionary { { (Variant)"pvz:repeater", (Variant)6 }, { (Variant)"pvz:snow_pea", (Variant)2 }, { (Variant)"pvz:peashooter", (Variant)1 }, { (Variant)"pvz:threepeater", (Variant)2 }, { (Variant)"pvz:squash", (Variant)5 }, { (Variant)"pvz:potato_mine", (Variant)1 }, { (Variant)"pvz:wall_nut", (Variant)1 }, { (Variant)"pvz:plantern", (Variant)1 } } },
		{ (Variant)"sun_pots", (Variant)1 },
		{ (Variant)"zombies", (Variant)new GodotDictionary { { (Variant)"pvz:normal", (Variant)8 }, { (Variant)"pvz:bucket", (Variant)5 }, { (Variant)"pvz:jack_in_the_box", (Variant)1 }, { (Variant)"pvz:gargantuar", (Variant)1 } } },
	};

	/// <summary>
	/// 用九张盘里的第几张（0..8）；无尽关不看这个
	/// </summary>
	public int stage_index = 0;

	/// <summary>
	/// 本关在挑战表里的下标（`ChallengeDefs.ENTRIES` / `PlayerProfile.challenge_records` 的 key）
	/// </summary>
	public int challenge_index = -1;

	public ScaryPotterLevel()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/scary_potter_level.gd:135");
	}

	/// <summary>
	/// 子类覆写：写挑战表下标 / 显示名 / 用第几盘（无尽关把 [member is_pot_endless] 打开）
	/// </summary>
	public void configure()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/scary_potter_level.gd:158");
	}

	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/scary_potter_level.gd:162");
	}

	/// <summary>
	/// 第 [param stage] 轮（0 起）的罐子配置；无尽关第 3 轮起按轮次加巨人、减普通僵尸
	/// </summary>
	public override GodotDictionary get_pot_stage(int stage)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/scary_potter_level.gd:176");
	}

	/// <summary>
	/// 无尽：一轮清完就把轮数落盘（原版 `PuzzleSaveStreak()`；输了也不丢）
	/// </summary>
	public override void on_pot_round_cleared(int round)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/scary_potter_level.gd:195");
	}
}
