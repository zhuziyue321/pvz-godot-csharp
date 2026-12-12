using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 1-10：前院·白天，20 波；**迷你 boss 关**（原版 `LawnApp::IsMiniBossLevel()`：
/// 冒险 10 / 20 / 30 / 40，二周目不按「不足 10 补 20、其余 +10」加波）。
///
/// 本关是冒险第一张**传送带关**（原版 `Board::HasConveyorBeltSeedBank()` 包含迷你 boss）：
/// 不选卡、不花阳光、不掉天降阳光，皮带按权重抽 7 种植物。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 移植自 `src/core/battle/levels/adventure_01_10.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0110 : BattleLevel
{
	public Adventure0110()
	{
				adventure_level = 10;
		display_name = "1-10";
		scene_id = BattleScenes.FRONT_DAY;
		wave_count = 20;
		// 原版迷你 boss `mZombieCountDown = 100` tick：开战 1 秒就发第一波
		first_wave_delay = 1.0f;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 10 关一行；旗帜只由旗帜波固定放）
		allowed_zombies = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:flag", "pvz:cone", "pvz:bucket", "pvz:pole_vaulter" };
		// 迷你 boss：二周目波数停在 20（原版 `PickZombieWaves()` 的 `!IsMiniBossLevel()` 分支）
		is_mini_boss = true;
		// 传送带关：不选卡、没有阳光账户、不掉天降阳光（原版传送带卡不花阳光）
		can_choose_cards = false;
		starting_sun = 0;
		drop_sky_sun = false;
		conveyor_mode = true;
		// 冒险第 10 / 20 / 30 关的原版 `StartGameMusic()` 用传送带曲（写在本关，宿主不再比关号）
		plays_conveyor_music = true;
		// 迷你 boss 关：原版 `Challenge::InitLevel()` 的 `IsMiniBossLevel()` 分支把
		// `mConveyorBeltCounter` 压成 200 tick —— 皮带开转 2 秒就来第一张新卡（不是默认 4 秒）
		conveyor_initial_delay = 2.0f;
		// 卡池与权重照原版 `Challenge.cpp` 的 `mLevel == 10` 分支
		conveyor_cards = new Godot.Collections.Array<StringName>
		{
			"pvz:peashooter", "pvz:cherry_bomb", "pvz:wall_nut", "pvz:repeater",
			"pvz:snow_pea", "pvz:chomper", "pvz:potato_mine",
		};
		conveyor_weights = new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary { { "card", "pvz:peashooter" }, { "weight", 20 } },
			new GodotDictionary { { "card", "pvz:cherry_bomb" }, { "weight", 20 } },
			new GodotDictionary { { "card", "pvz:wall_nut" }, { "weight", 15 } },
			new GodotDictionary { { "card", "pvz:repeater" }, { "weight", 20 } },
			new GodotDictionary { { "card", "pvz:snow_pea" }, { "weight", 10 } },
			new GodotDictionary { { "card", "pvz:chomper" }, { "weight", 5 } },
			new GodotDictionary { { "card", "pvz:potato_mine" }, { "weight", 10 } },
		};
	}

	/// <summary>
	/// 流程：预览僵尸 → 镜头归位 → 卡槽落下 → 小推车 → 准备安放植物 → 传送带开转 → 开战 → 结算
	///
	/// 不选卡，所以没有 `choose_card()`。原版对 `!ChooseSeedsOnCurrentLevel()` 的关卡把卡槽整段后移
	/// `aTimePrepareEnd`，落到 6000 tick —— 也就是**镜头归位之后**才落，不是选卡关的 4000；
	/// 归位走 `camera_back()`，落下走 `show_seed_bank()`（传送带不能用 `set_seed_bank()`）。
	/// 皮带与第一波同一拍启动（与 1-5 同口径）。
	/// </summary>
	public override async Task run_flow(Node host)
	{
				bind_host(host);
		await preview_zombie();
		// 不选卡：卡槽整段后移到镜头归位之后（原版落到 6000 tick），落下走 `show_seed_bank()`
		await camera_back();
		await show_seed_bank();
		await init_lawn_mover();
		await ready_set_plant();
		await start_conveyor();
		await start_battle();
		await gain();
	}
}
