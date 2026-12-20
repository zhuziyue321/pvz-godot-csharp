using Godot;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 迷你游戏「僵尸快跑」（原版 `GAMEMODE_CHALLENGE_SPEED` = "Zombie Nimble Zombie Quick"，
/// 挑战表下标 **28** / 迷你游戏第 3 行第 4 张）：后院泳池，40 波，**整关按 2 倍速跑**。
///
/// 规则照 `../stabledecompile-master/Lawn/Challenge.cpp` / `Board.cpp`：
///   · 场景泳池（`Board::PickBackground()` 把 SPEED 归到 `BACKGROUND_3_POOL`）；
///   · 40 波（`Board::PickZombieWaves()` 的兜底分支：SPEED 既不在 20 波也不在 30 波名单里）；
///   · 首波 18 秒（`Board::InitZombieWaves()` 的默认 `mZombieCountDown = ZOMBIE_COUNTDOWN_FIRST_WAVE`
///     = 1800 tick，`Challenge::StartLevel()` 没有为这一关另外赋值）；
///   · 允许普通 / 路障 / 撑杆 / 海豚骑士（`Challenge::InitZombieWaves()` 的 SPEED 分支）；
///     海豚骑士只落两条水道行（`ZombieWaves.POOL_ONLY_IDS`）；
///   · **2 倍速**：`Challenge::Update()` 在 SPEED 模式里额外再调一次 `mBoard->UpdateGame()`，
///     一帧跑两遍草坪逻辑 —— 僵尸走得快、植物射得快、阳光掉得快、波次倒计时也快一倍。
///     本作落到 `game_speed_scale = 2`，由 `BattleScreen` 在开战时写 `Engine.TimeScale`、打完还原；
///   · 正常选卡、开局 50 阳光、照常掉天降阳光（`HasConveyorBeltSeedBank()` 不含它）；
///   · 迷你游戏不念戴夫（原版的戴夫台词分支只认冒险模式）。
///
/// 挑战表登记在 `ChallengeProgress.IMPLEMENTED_LEVELS[28]`，通关写 `challenge_records[28]`。
/// 机制细节与差异见 `docs/模块/迷你游戏-僵尸快跑.md`。
/// </summary>
public partial class MinigameZombieSpeed : BattleLevel
{
	/// <summary>
	/// 原版 `Board::PickZombieWaves()`：SPEED 落到兜底的 40 波
	/// </summary>
	public const int TOTAL_WAVES = 40;

	/// <summary>
	/// 原版 `GameConstants.h` 的 `ZOMBIE_COUNTDOWN_FIRST_WAVE` = 1800 tick
	/// </summary>
	public const float FIRST_WAVE_SECONDS = 18.0f;

	/// <summary>
	/// 原版 `Challenge::Update()` 对 SPEED 多跑一遍 `Board::UpdateGame()` = 2 倍速
	/// </summary>
	public const float GAME_SPEED = 2.0f;

	public MinigameZombieSpeed()
	{
		adventure_level = 0;
		display_name = "僵尸快跑";
		scene_id = BattleScenes.BACKYARD;
		wave_count = TOTAL_WAVES;
		first_wave_delay = FIRST_WAVE_SECONDS;
		// 整关 2 倍速（原版每帧多跑一遍草坪逻辑）
		game_speed_scale = GAME_SPEED;
		// 原版 `Challenge::InitZombieWaves()` 的 SPEED 分支（旗帜僵尸由旗帜波自己补）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:cone", "pvz:pole_vaulter", "pvz:dolphin_rider",
		};
		// 解锁雪人后进随机池（原版 `Challenge::InitZombieWaves()` 末尾统一追加）
		yeti_in_random_pool = true;
		// 初始阳光 50（`Board::StartLevel()` 的默认分支），正常选卡、正常掉天降阳光
		starting_sun = 50;
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 小推车 → 准备安放 → 开战 → 结算
	///
	/// 与普通挑战关同一条（不是非滚动过场，也没有传送带），差别只有 `game_speed_scale`：
	/// 倍速在开战那一拍才生效，预览与选卡仍按正常速度走。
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
