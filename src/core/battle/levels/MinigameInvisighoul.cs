using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 迷你游戏「隐形战争」（原版 `GAMEMODE_CHALLENGE_INVISIGHOUL` = "Invisi-ghoul"，
/// 挑战表下标 **20**，迷你游戏第 3 行第 1 张）：后院·夜（浓雾底图但不铺雾），整关僵尸不可见。
///
/// 规则照 `../stabledecompile-master/Lawn/Challenge.cpp` / `Board.cpp`：
///   · 场景 `BACKGROUND_4_FOG`（`Board::PickBackground()`），但 `Board::StageHasFog()` 对它返回 false
///     —— 底图是浓雾的 `background4`、按夜晚算（蘑菇能种），雾层整片不画（`suppress_fog`）；
///   · 僵尸**整只不画**（`Zombie::Draw()` 开头 `if (IsInvisiGhoulLevel()) return;`）：
///     本体 / 影子都不出现，植物照常索敌、子弹照常命中（`zombies_invisible`）；
///   · 传送带（`HasConveyorBeltSeedBank()`）：豌豆 25 / 坚果 15 / 玉米 5 / 窝瓜 15 / 睡莲 30 / 寒冰菇 10，
///     开局已有豌豆 + 寒冰菇两张，2 秒后第一张补卡；补卡间隔 ×2（`aConveyorSpeedMultiplier = 2.0`）；
///   · 20 波、首波 2 秒（`mZombieCountDown = 200`）、每波点数 ×2（`Board::InitZombieWaves()`）；
///   · 允许普通 / 路障 / 铁桶 / 海豚骑士 / 冰车 / 小丑（`Challenge::InitZombieWaves()` 的 INVISIGHOUL 分支），
///     后三种的「最早出现波数」照原版保留（`theWave + 1 < mFirstAllowedWave` 仍生效）；
///   · 0 起前四波第 6 行不出怪（`Board::PickRowForNewZombie()` 的 `theWave <= 3 && aRow == 5`）；
///   · 不选卡、没有阳光账户、不掉天降阳光；不念戴夫（挑战关不念）。
///
/// 挑战表登记在 `ChallengeProgress.IMPLEMENTED_LEVELS[20]`，通关写 `challenge_records[20]`。
/// 机制与差异见 `docs/模块/迷你游戏-隐形战争.md`。
/// </summary>
public partial class MinigameInvisighoul : BattleLevel
{
	/// <summary>
	/// 原版 `Board::PickZombieWaves()`：INVISIGHOUL 落在 20 波那一支
	/// </summary>
	public const int TOTAL_WAVES = 20;

	/// <summary>
	/// 原版 `Challenge::StartLevel()` 为这一关写的 `mZombieCountDown = 200`（2 秒）
	/// </summary>
	public const float FIRST_WAVE_SECONDS = 2.0f;

	/// <summary>
	/// 原版 `Challenge::StartLevel()` 的 `mConveyorBeltCounter = 200`：开转 2 秒来第一张补卡
	/// </summary>
	public const float CONVEYOR_INITIAL_SECONDS = 2.0f;

	/// <summary>
	/// 原版 `aConveyorSpeedMultiplier = 2.0`：400 / 425 / 500 / 1000 tick 各乘 2（皮带更慢）
	/// </summary>
	public const float CONVEYOR_SPEED_MULTIPLIER = 2.0f;

	/// <summary>
	/// 原版睡莲权重衰减上限：`TodAnimateCurve(0, 18, total, 30, 1)`
	/// </summary>
	public const int LILYPAD_WEIGHT_FULL_COUNT = 18;

	public const int LILYPAD_WEIGHT_START = 30;

	public const int LILYPAD_WEIGHT_END = 1;

	public MinigameInvisighoul()
	{
		adventure_level = 0;
		display_name = "隐形战争";
		// 浓雾底图 + 夜晚；雾层由 `suppress_fog` 关掉（原版 `StageHasFog()` 的例外）
		scene_id = BattleScenes.FOG;
		suppress_fog = true;
		zombies_invisible = true;
		wave_count = TOTAL_WAVES;
		first_wave_delay = FIRST_WAVE_SECONDS;
		// 原版 `aZombiePoints *= 2`
		zombie_points_multiplier = 2.0f;
		// 传送带关：不选卡、没有阳光账户、不掉天降阳光
		can_choose_cards = false;
		starting_sun = 0;
		drop_sky_sun = false;
		conveyor_mode = true;
		// 原版 `Challenge::StartLevel()` 的两张开局卡（豌豆射手 + 寒冰菇）
		conveyor_initial_cards = new Godot.Collections.Array<StringName>
		{
			"pvz:peashooter", "pvz:ice_shroom",
		};
		conveyor_initial_delay = CONVEYOR_INITIAL_SECONDS;
		conveyor_interval_scale = CONVEYOR_SPEED_MULTIPLIER;
		conveyor_cards = new Godot.Collections.Array<StringName>
		{
			"pvz:peashooter", "pvz:wall_nut", "pvz:kernel_pult",
			"pvz:squash", "pvz:lily_pad", "pvz:ice_shroom",
		};
		conveyor_weights = new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary { { "card", "pvz:peashooter" }, { "weight", 25 } },
			new GodotDictionary { { "card", "pvz:wall_nut" }, { "weight", 15 } },
			new GodotDictionary { { "card", "pvz:kernel_pult" }, { "weight", 5 } },
			new GodotDictionary { { "card", "pvz:squash" }, { "weight", 15 } },
			new GodotDictionary { { "card", "pvz:lily_pad" }, { "weight", LILYPAD_WEIGHT_START } },
			new GodotDictionary { { "card", "pvz:ice_shroom" }, { "weight", 10 } },
		};
		// 原版 `gZombieAllowedLevels` 的隐形战争一行（旗帜僵尸由旗帜波自己补）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:cone", "pvz:bucket",
			"pvz:dolphin_rider", "pvz:zomboni", "pvz:jack_in_the_box",
		};
		// 解锁雪人后进随机池（原版 `Challenge::InitZombieWaves()` 末尾统一追加）
		yeti_in_random_pool = true;
	}

	/// <summary>
	/// 前四波第 6 行不出怪（原版 `Board::PickRowForNewZombie()`：
	/// `if (mApp->mGameMode == GAMEMODE_CHALLENGE_INVISIGHOUL && theWave <= 3 && aRow == 5) return -1;`）
	///
	/// `theWave` 是 0 起波号（`mCurrentWave`），换成 1 起就是第 1~4 波。
	/// </summary>
	public override bool is_spawn_lane_blocked(int lane, int wave)
	{
		return lane == 5 && wave <= 4;
	}

	/// <summary>
	/// 流程：预览僵尸 → 镜头归位 → 装配传送带 → 卡槽落下 → 小推车 → 准备安放 → 皮带开转 → 开战 → 结算
	///
	/// 原版这一关不是非滚动过场，预览与镜头归位照常走；不选卡，卡槽落在归位之后。
	/// </summary>
	public override async Task run_flow(Node host)
	{
		bind_host(host);
		await preview_zombie();
		await camera_back();
		await setup_conveyor();
		await show_seed_bank();
		await init_lawn_mover();
		await ready_set_plant();
		await start_conveyor();
		await start_battle();
		await gain();
	}

	/// <summary>
	/// 传送带权重：照原版 `Challenge::UpdateConveyorBelt()` 的 `IsInvisiGhoulLevel()` 分支
	///
	///   1. 睡莲随「场上 + 带上」总数线性衰减：`TodAnimateCurve(0, 18, total, 30, 1)`；
	///   2. 通用传送带规则（卡池 > 2 张时生效）：带上同款 ≥ 4 → 1、≥ 3 → 5、与上一张相同 → ÷2。
	/// </summary>
	public override int conveyor_weight_for(StringName card_id, int weight, SeedBank bank, Node battlefield)
	{
		if (bank == null)
		{
			return weight;
		}
		var manager = battlefield as BattleManager;
		int on_belt = bank.count_conveyor_card(card_id);
		int total = on_belt;
		if (manager != null)
		{
			total += _count_plants(manager, card_id);
		}
		int result = weight;
		if (card_id == "pvz:lily_pad")
		{
			float t = Mathf.Clamp((float)total / (float)LILYPAD_WEIGHT_FULL_COUNT, 0.0f, 1.0f);
			result = Mathf.RoundToInt(Mathf.Lerp((float)LILYPAD_WEIGHT_START, (float)LILYPAD_WEIGHT_END, t));
		}
		if (on_belt >= 4)
		{
			result = 1;
		}
		else if (on_belt >= 3)
		{
			result = 5;
		}
		else if (bank.last_conveyor_card == card_id)
		{
			result = (int)(result / 2.0f);
		}
		return Mathf.Max(result, 0);
	}

	/// <summary>
	/// 场上某种植物的存活数（原版 `CountPlantByType()`）
	/// </summary>
	public int _count_plants(BattleManager manager, StringName plant_id)
	{
		int count = 0;
		foreach (Plant plant in manager.get_plants())
		{
			if (plant != null && GodotObject.IsInstanceValid(plant) && plant.is_alive() && plant.id == plant_id)
			{
				count += 1;
			}
		}
		return count;
	}
}
