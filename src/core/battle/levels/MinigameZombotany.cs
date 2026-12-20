using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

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
		adventure_level = 0;
		display_name = "植物僵尸";
		scene_id = BattleScenes.FRONT_DAY;
		wave_count = WAVE_COUNT;
		zombie_points_multiplier = 1.0f;
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:pea_head", "pvz:wallnut_head",
		};
		respect_zombie_first_wave = true;
		flag_wave_spawns_plain_zombies = false;
		// 解锁雪人后进随机池（原版 `Challenge::InitZombieWaves()` 末尾统一追加）
		yeti_in_random_pool = true;
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 小推车 → 准备安放 → 开战 → 结算
	///
	/// 白天前院、正常选卡（`ChooseSeedsOnCurrentLevel()` 不排除 WAR_AND_PEAS），
	/// 与普通挑战关同一条流程；僵尸头顶的植物不参与流程编排。
	/// </summary>
	public override async Task run_flow(Node host)
	{
		bind_host(host);
		await preview_zombie();
		await choose_card();
		await init_lawn_mover();
		await ready_set_plant();
		await start_battle();
		await gain();
	}
}
