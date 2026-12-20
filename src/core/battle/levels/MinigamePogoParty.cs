using Godot;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 迷你游戏「蹦蹦舞会」（原版 `GAMEMODE_CHALLENGE_POGO_PARTY`，挑战表下标 **33**，
/// 迷你游戏第 4 行第 4 张）：屋顶·白天，30 波，**全场只有蹦蹦僵尸**。
///
/// 规则照 `../stabledecompile-master/Lawn/Challenge.cpp` / `Board.cpp`：
///   · `Board::PickZombieWaves()` 的 30 波分支（`GAMEMODE_CHALLENGE_POGO_PARTY`），无点数倍率；
///   · 首波 **55 秒**（`Challenge::StartLevel()` 的 `mZombieCountDown = 5500`），
///     不是常规挑战关的 2 秒 / 18 秒；
///   · `Challenge::InitZombieWaves()` 的 POGO_PARTY 分支：只允许 `ZOMBIE_POGO`；
///   · 旗帜波照常 ×2.5，并照原版先补 `min(points, 8)` 只普通僵尸 + 1 只旗帜僵尸
///     （`PutZombieInWave()` 不查允许列表；原版 `PickZombieWaves()` 的旗帜波分支只排除植物僵尸两关），
///     剩余点数再补蹦蹦僵尸 —— 对应默认 `flag_wave_spawns_plain_zombies = true`；
///   · POGO_PARTY 不走「僵尸最早出现波数」的限制（`Board.cpp:2982` 的排除项），
///     第 1 波就可能来蹦蹦 —— 对应 `respect_zombie_first_wave = false`；
///   · 同一段排除也把「剩余点数够不够买」一并跳过（`theZombiePoints &lt; mZombieValue`），
///     所以前几波点数只有 1~3 也能出价值 4 的蹦蹦 —— 对应 `ignore_zombie_value = true`；
///   · 屋顶没有墓碑（`StageHasGraveStones()` 对 POGO_PARTY 返回 false），场景自动不带墓碑；
///   · `CutScene::AddFlowerPots()` 的 `StageHasRoof()` 分支：挑战关预铺 **3 列**花盆；
///   · 初始阳光 50（`Board::StartLevel()` 的默认分支），正常选卡、正常掉天降阳光；
///   · 迷你游戏不念戴夫（原版的戴夫台词分支只认冒险模式）。
///
/// 蹦蹦僵尸本体的弹跳 / 越过植物 / 踩高坚果崩断由 `ZombiePogoComponent` 提供，
/// 见 `docs/模块/僵尸.md` §跳跳僵尸；选卡界面没有额外限制，玩家可自行带高坚果 / 磁力菇。
///
/// 存档口径：通关写 `challenge_records[33]`，由 `ChallengeProgress` 统一处理。
/// </summary>
public partial class MinigamePogoParty : BattleLevel
{
	public MinigamePogoParty()
	{
		adventure_level = 0;
		display_name = "蹦蹦舞会";
		scene_id = BattleScenes.ROOF;
		// 挑战模式 30 波（原版 `Board::PickZombieWaves()` 的 POGO_PARTY 分支）
		wave_count = 30;
		// 原版 `Challenge::StartLevel()` 的 `mZombieCountDown = 5500`：开战 55 秒才来第一波
		first_wave_delay = 55.0f;
		// 原版 `Challenge::InitZombieWaves()` 的 POGO_PARTY 分支：只有蹦蹦僵尸
		allowed_zombies = new Godot.Collections.Array<StringName> { "pvz:pogo" };
		// 第 1 波就可能来蹦蹦（原版把 POGO_PARTY 排除在 first_allowed_wave 限制之外）
		respect_zombie_first_wave = false;
		// 也不看剩余点数：前几波只有 1~3 点，照样能出价值 4 的蹦蹦
		// （原版 `PickZombieType()` 对 POGO_PARTY 整段跳过 `theZombiePoints < mZombieValue`）
		ignore_zombie_value = true;
		// 原版排除雪人的四关之一（打僵尸 / 小小大僵尸 / 蹦蹦舞会 / 空袭），不进随机池
		yeti_in_random_pool = false;
		// 初始阳光 50（`Board::StartLevel()` 的默认分支），正常选卡、正常掉天降阳光
		starting_sun = 50;
		// 迷你游戏首通只有奖杯，不写 `complete_loot`
	}

	/// <summary>
	/// 流程：铺花盆 → 预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	///
	/// 原版这一关是「正常选卡」的挑战关（`ChooseSeedsOnCurrentLevel()` 不排除 POGO_PARTY），
	/// 所以走 `choose_card()`；屋顶先铺花盆，否则选完卡没地方种。
	/// </summary>
	public override async Task run_flow(Node host)
	{
		bind_host(host);
		// 原版 `CutScene::AddFlowerPots()` 对屋顶挑战关铺 3 列
		await plant_flower_pot_columns(3);
		await preview_zombie();
		await choose_card();
		await init_lawn_mover();
		await ready_set_plant();
		await start_battle();
		await gain();
	}
}
