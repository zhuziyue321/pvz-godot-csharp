using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 迷你游戏「植物僵尸 2」（ZomBotany 2，原版 `GAMEMODE_CHALLENGE_WAR_AND_PEAS_2`，挑战表下标 31 /
/// 迷你游戏第 17 张）：后院泳池 30 波，植物头从两种扩到六种。
///
/// 规则照 `../stabledecompile-master/Lawn/Board.cpp` + `Challenge.cpp` + `Zombie.cpp`：
///   · 场景 = 后院泳池（`Board::PickBackground()` 的 `BACKGROUND_3_POOL`），6 行（2 行水道）；
///   · 波数 30（`InitZombieWaves()` 的 `mNumWaves = 30` 那一支），点数倍率 1；
///   · 允许出怪六种（`Challenge.cpp` 的 WAR_AND_PEAS_2 那一支）：
///     豌豆 / 坚果 / 火爆辣椒 / 机枪豌豆 / 高坚果 / 窝瓜，**没有普僵**；
///   · 旗帜波照常 ×2.5，但不补普僵 / 旗帜僵尸（与第一关同一条例外）；
///   · 五种头会下水，**窝瓜头不会**（原版 `ZombieTypeCanGoInPool()` 漏了它，Dream 也按陆地记）——
///     见 `ZombieWaves.POOL_CAPABLE_IDS`；
///   · 初始阳光 50，正常选卡。
///
/// 僵尸数值与行为见 `ZombieData.ZOMBIES` / `ZombieZombotanyComponent`；
/// 机制 / 差异 / 回归清单见 `docs/模块/植物僵尸.md`。
///
/// 移植自 `src/core/battle/levels/minigame_zombotany_2.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class MinigameZombotany2 : BattleLevel
{
	/// <summary>
	/// 原版 `InitZombieWaves()`：`GAMEMODE_CHALLENGE_WAR_AND_PEAS_2` 的 `mNumWaves = 30`
	/// </summary>
	public const int WAVE_COUNT = 30;

	public MinigameZombotany2()
	{
				adventure_level = 0;
		display_name = "植物僵尸 2";
		scene_id = BattleScenes.BACKYARD;
		wave_count = WAVE_COUNT;
		zombie_points_multiplier = 1.0f;
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:pea_head", "pvz:wallnut_head", "pvz:jalapeno_head",
			"pvz:gatling_head", "pvz:tallnut_head", "pvz:squash_head",
		};
		respect_zombie_first_wave = false;
		flag_wave_spawns_plain_zombies = false;
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 小推车 → 准备安放 → 开战 → 结算
	/// </summary>
	public override async Task run_flow(Node host)
	{
				adventure_level = 0;
		display_name = "植物僵尸 2";
		scene_id = BattleScenes.BACKYARD;
		wave_count = WAVE_COUNT;
		zombie_points_multiplier = 1.0f;
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:pea_head", "pvz:wallnut_head", "pvz:jalapeno_head",
			"pvz:gatling_head", "pvz:tallnut_head", "pvz:squash_head",
		};
		respect_zombie_first_wave = false;
		flag_wave_spawns_plain_zombies = false;
	}
}
