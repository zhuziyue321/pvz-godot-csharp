using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 迷你游戏「植物僵尸」（ZomBotany，原版 `GAMEMODE_CHALLENGE_WAR_AND_PEAS`，挑战表下标 15 /
/// 迷你游戏第 1 张）：白天前院 20 波，出场的僵尸头顶各挂一株植物。
///
/// 规则照 `../stabledecompile-master/Lawn/Board.cpp` + `Challenge.cpp` + `Zombie.cpp`：
///   · 场景 = 白天前院（`Board::PickBackground()` 的 `BACKGROUND_1_DAY`），5 行 9 列；
///   · 波数 20（`InitZombieWaves()` 的 `mNumWaves = 20`），点数倍率 1；
///   · 允许出怪只有两种（`Challenge.cpp` 那一支）：豌豆僵尸 + 坚果僵尸，**没有普僵**；
///   · 旗帜波照常 ×2.5，但**不补** `min(points, 8)` 只普僵、也不补旗帜僵尸
///     （`InitZombieWaves()` 里 WAR_AND_PEAS 的例外分支）—— 大波只是同两种头更密；
///   · 初始阳光 50，正常选卡（原版 `InitLevel()` 的非特殊模式口径）；
///   · 墓碑 / 天降阳光 / 小推车都按前院常规。
///
/// 僵尸数值与六个头的挂载 / 行为见 `ZombieData.ZOMBIES`（`zombotany` 字段）与
/// `ZombieZombotanyComponent`；机制 / 差异 / 回归清单见 `docs/模块/植物僵尸.md`。
///
/// 移植自 `src/core/battle/levels/minigame_zombotany.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class MinigameZombotany : BattleLevel
{
	/// <summary>
	/// 原版 `InitZombieWaves()`：`GAMEMODE_CHALLENGE_WAR_AND_PEAS` 的 `mNumWaves = 20`
	/// </summary>
	public const int WAVE_COUNT = 20;

	public MinigameZombotany()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_zombotany.gd:21");
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 小推车 → 准备安放 → 开战 → 结算
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_zombotany.gd:42");
	}
}
