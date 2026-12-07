using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 迷你游戏「打僵尸」（原版 `GAMEMODE_CHALLENGE_WHACK_A_ZOMBIE`，挑战表下标 29 = 迷你游戏第 15 张）
///
/// 规则照 `../stabledecompile-master/Lawn/Challenge.cpp` 的 `WhackAZombieSpawning()`：
///   · 夜晚前院、12 波；首波 2 秒，之后固定每 20 秒一波（没有旗帜波、不会提前发波）；
///   · 固定 3 格卡槽：土豆地雷 / 咬咬碑 / 冰川菇，不弹选卡；
///   · 开局 9 座墓碑；每波前补到至少 5 座（少几座补几座，至少补 1 座）；
///   · 每波 20 秒里每隔 0.3~2 秒从墓碑里冒 1~3 只（普通 / 路障 / 铁桶，按阶段权重），
///     出土后走得比普通关快（原版 `mVelX = 0.5~1~3`）；
///   · 最后一波 20 只路障 / 铁桶齐出；锤子砸头直接死，砸到头盔只破头盔（900）。
///
/// 空手点草坪 = 挥锤（`WhackAZombieDirector` + `HammerCursor`）；有手持卡时仍按普通种植走。
/// 墓碑在 `battle_manager` 的通用夜晚墓碑模块里，本关只负责「怎么长、怎么放怪」。
///
/// 移植自 `src/core/battle/levels/minigame_15_whack_a_zombie.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Minigame15WhackAZombie : BattleLevel
{
	public Minigame15WhackAZombie()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_15_whack_a_zombie.gd:16");
	}

	/// <summary>
	/// 入场：非滚动过场。墓碑先升起来 → 卡槽落下 → 小推车 → 开打 → 奖杯。
	/// 原版这一关不播「准备…安放…植物」（`CutScene` 没有这一段），也不选卡。
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_15_whack_a_zombie.gd:57");
	}

	public bool _is_flow_cancelled()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_15_whack_a_zombie.gd:74");
	}
}
