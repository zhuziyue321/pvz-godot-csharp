using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 2-10：前院·夜晚，20 波；**迷你 boss 关**（原版 `LawnApp::IsMiniBossLevel()`：
/// 冒险 10 / 20 / 30 / 40，二周目不加波，波数一直是 20）。
///
/// 本关是夜晚的**传送带关**（原版 `Board::HasConveyorBeltSeedBank()` 含迷你 boss）：
/// 不选卡、不花阳光、不掉天降阳光，皮带按权重抽 7 种夜晚植物；
/// 出怪点数照迷你 boss 乘 3（`ZombieWaves.MINI_BOSS_MULTIPLIER`），首波 1 秒就来。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 原版第 20 关允许表：普通 / 旗帜 / 路障 / 铁网门 / 橄榄球 / 舞王（伴舞权重 0）；
/// 铁桶 / 报纸 / 撑杆跳在 20 关都是 0。
/// 墓碑 13 座：3 列 1、4 列 2、5 列 2、6 列 2、7 列 3、8 列 3（原版 `mLevel &gt;= 20` 那一支）。
///
/// 移植自 `src/core/battle/levels/adventure_02_10.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0210 : BattleLevel
{
	public Adventure0210()
	{
				adventure_level = 20;
		display_name = "2-10";
		scene_id = BattleScenes.FRONT_NIGHT;
		wave_count = 20;
		// 原版迷你 boss `mZombieCountDown = 100` tick：开战 1 秒就发第一波
		first_wave_delay = 1.0f;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 20 关一行；权重 0 的只由固定规则放）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:flag", "pvz:cone", "pvz:screen_door",
			"pvz:football", "pvz:dancer", "pvz:backup_dancer",
		};
		// 迷你 boss：二周目波数停在 20（原版 `PickZombieWaves()` 的 `!IsMiniBossLevel()` 分支）
		is_mini_boss = true;
		// 开场墓碑：第 3 列 1 座、第 4 列 2 座、第 5 列 2 座、第 6 列 2 座、第 7 列 3 座、第 8 列 3 座
		grave_stones = new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary { { "col", 3 }, { "count", 1 } },
			new GodotDictionary { { "col", 4 }, { "count", 2 } },
			new GodotDictionary { { "col", 5 }, { "count", 2 } },
			new GodotDictionary { { "col", 6 }, { "count", 2 } },
			new GodotDictionary { { "col", 7 }, { "count", 3 } },
			new GodotDictionary { { "col", 8 }, { "count", 3 } },
		};
		// 传送带关：不选卡、没有阳光账户、不掉天降阳光（原版传送带卡不花阳光）
		can_choose_cards = false;
		starting_sun = 0;
		drop_sky_sun = false;
		conveyor_mode = true;
		// 冒险第 10 / 20 / 30 关的原版 `StartGameMusic()` 用传送带曲（写在本关，宿主不再比关号）
		plays_conveyor_music = true;
		// 迷你 boss：原版 `mConveyorBeltCounter = 200` tick，2 秒来第一张新卡
		conveyor_initial_delay = 2.0f;
		// 卡池与权重照原版 `Challenge.cpp` 的 `mLevel == 20` 分支
		conveyor_cards = new Godot.Collections.Array<StringName>
		{
			"pvz:grave_buster", "pvz:ice_shroom", "pvz:doom_shroom", "pvz:hypno_shroom",
			"pvz:scaredy_shroom", "pvz:fume_shroom", "pvz:puff_shroom",
		};
		conveyor_weights = new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary { { "card", "pvz:grave_buster" }, { "weight", 20 } },
			new GodotDictionary { { "card", "pvz:ice_shroom" }, { "weight", 15 } },
			new GodotDictionary { { "card", "pvz:doom_shroom" }, { "weight", 15 } },
			new GodotDictionary { { "card", "pvz:hypno_shroom" }, { "weight", 10 } },
			new GodotDictionary { { "card", "pvz:scaredy_shroom" }, { "weight", 15 } },
			new GodotDictionary { { "card", "pvz:fume_shroom" }, { "weight", 15 } },
			new GodotDictionary { { "card", "pvz:puff_shroom" }, { "weight", 10 } },
		};
	}

	/// <summary>
	/// 流程：预览僵尸 → 镜头归位 → 立墓碑 → 卡槽落下 → 小推车 → 准备安放植物 → 传送带开转 → 开战 → 结算
	///
	/// 不选卡，所以没有 `choose_card()`：卡槽落到 6000 tick（镜头归位之后），
	/// 墓碑也在同一拍开始升（原版 `TimeGraveStoneStart`），两个都不阻塞。
	/// 归位走 `camera_back()`，落下走 `show_seed_bank()`（传送带不能用 `set_seed_bank()`）。
	/// </summary>
	public override async Task run_flow(Node host)
	{
				bind_host(host);
		await preview_zombie();
		// 不选卡：卡槽落到镜头归位之后，墓碑也在同一拍开始升（原版 `TimeGraveStoneStart`）
		await camera_back();
		await spawn_graves();
		await show_seed_bank();
		await init_lawn_mover();
		await ready_set_plant();
		await start_conveyor();
		await start_battle();
		await gain();
	}
}
