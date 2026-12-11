using System.Threading.Tasks;
using Godot;

namespace Pvz;

/// <summary>
/// 迷你游戏「僵尸博士的复仇」（原版 `GAMEMODE_CHALLENGE_FINAL_BOSS`，挑战表下标 **34**，
/// 迷你游戏第 4 行第 5 张）：屋顶·夜，和冒险 5-10 同一场僵王战，**非冒险模式**的四处口径不同。
///
/// 与冒险 5-10 的差异（全部来自原版 `IsAdventureMode()` 分支 / 挑战表）：
///   · **血量 60000**：`Zombie::ZombieInitialize()` 的 `mBodyHealth = mApp->IsAdventureMode() ? 40000 : 60000`，
///     由 `BossServices.boss_health_for()` 按 `adventure_level` 给；
///   · **砸车概率 1/2**：`UpdateBoss()` 里 `Rand(mApp->IsAdventureMode() ? 4 : 2) == 0`，
///     见 `ZombieBossComponent.rv_odds_denominator()`；
///   · **预铺花盆 3 列**：`CutScene::AddFlowerPots()` 没有 `mLevel` 时落到 `StageHasRoof()` 分支（3 列）；
///   · **没有首通戴夫开场**：那 11 句只认首周目冒险模式（`IsFirstTimeAdventureMode()`）。
///
/// 其余全部继承 [Adventure0510]，不复制第二份：传送带 6 卡与权重（花盆 55 / 西瓜 10 / 辣椒 12 /
/// 卷心菜 10 / 玉米 5 / 寒冰菇 8）、开局 4 张 + 10 秒补卡、间隔 ×0.875、第 9 列禁种、
/// 僵王投放表、四拍招式与死亡演出、血条与音乐都走同一套。
///
/// 存档口径：通关写 `challenge_records[34]`，首通掉奖杯 / 重打掉钱袋由
/// `BattleScreen._pick_level_loot()` 的挑战分支统一处理。
///
/// 机制与差异见 `docs/模块/关卡5-10.md` §6。
/// </summary>
public partial class MinigameFinalBoss : Adventure0510
{
	public MinigameFinalBoss()
	{
		// 非冒险关卡：adventure_level 归 0（血 60000 / 砸车 1/2 / 结算走挑战表都由它推出来）
		adventure_level = 0;
		display_name = "僵尸博士的复仇";
	}

	/// <summary>
	/// 流程：铺 3 列花盆 → 镜头归位 → 卡槽落下 → 小推车 → 准备安放植物 → 传送带开转 → 开战 → 结算
	///
	/// 和 5-10 同一段，只是没有戴夫开场（挑战关不念），花盆按屋顶分支铺 3 列。
	/// </summary>
	public override async Task run_flow(Node host)
	{
		bind_host(host);
		await plant_flower_pot_columns(3);
		await camera_back();
		await show_seed_bank();
		await init_lawn_mover();
		await ready_set_plant();
		await start_conveyor();
		await start_battle();
		await gain();
	}
}
