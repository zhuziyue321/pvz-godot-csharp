using Godot;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 迷你游戏「蹦蹦舞会」（原版 `GAMEMODE_CHALLENGE_BUNGEE_BLITZ`，挑战表下标 **33**，
/// 迷你游戏第 4 行第 4 张）：屋顶·白天，30 波，僵尸全部由蹦极空投进场。
///
/// 规则照 `../stabledecompile-master/Lawn/Challenge.cpp` / `Board.cpp`：
///   · `PickZombieWaves()`：挑战模式 30 波（`Board.cpp:738`），出怪点数 ×2（`Board.cpp:847`），
///     首波 2 秒 + 传送带 2 秒来第一张（`Challenge::StartLevel()` 的 `200 / 200`）；
///   · `Challenge::InitZombieWaves()` 的 `IsBungeeBlitzLevel()` 分支：允许普通 / 旗子 / 路障 / 铁桶 / 梯子；
///   · 传送带卡池照 `Challenge::UpdateConveyorBelt()`：花盆 50 / 大嘴花 25 / 南瓜头 15 / 樱桃 10；
///   · 旗帜波固定 5 只偷植物的蹦极、非最终旗帜波整波只有这 5 只，常规僵尸全部空投
///     （共用逻辑见 `BungeeBlitzLevel`）；
///   · `CutScene::AddFlowerPots()`：挑战关在屋顶只预铺 **3 列**花盆（`StageHasRoof()` 分支），
///     本关照原版取 3 列（屋顶冒险关卡本作统一铺 4 列，见 `docs/模块/关卡5-1.md`）；
///   · 原版开场台词只给冒险 5-5（`CutScene.cpp:917` 的 `IsAdventureMode()`），迷你游戏不念戴夫。
///
/// 冒险 5-5 是同一套玩法的 20 波版本（`Adventure0505`）。
/// 存档口径：通关写 `challenge_records[33]`，由 `ChallengeProgress` 统一处理。
/// </summary>
public partial class MinigameBungeeBlitz : BungeeBlitzLevel
{
	public MinigameBungeeBlitz()
	{
		adventure_level = 0;
		display_name = "蹦蹦舞会";
		scene_id = BattleScenes.ROOF;
		// 挑战模式 30 波（原版 `Board::PickZombieWaves()` 的 IsBungeeBlitzLevel 分支）
		wave_count = 30;
		// 原版 `Challenge::StartLevel()` 的 `mZombieCountDown = 200`：开战 2 秒就来第一波
		first_wave_delay = 2.0f;
		// 原版 `Challenge::InitZombieWaves()` 的 IsBungeeBlitzLevel 分支（旗帜由旗帜波固定放）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:flag", "pvz:cone", "pvz:bucket", "pvz:ladder",
		};
		// 蹦极闪电战出怪点数 ×2（原版 `Board.cpp` 同一支）
		zombie_points_multiplier = 2.0f;
		// 蹦极狂欢：出怪预览给每只蹦极在同一行补两只（原版 `IsBungeeBlitzLevel()`）
		is_bungee_blitz = true;
		// 传送带关：不选卡、没有阳光账户、不掉天降阳光
		can_choose_cards = false;
		starting_sun = 0;
		drop_sky_sun = false;
		conveyor_mode = true;
		// 原版同一支写 `mConveyorBeltCounter = 200`：开转 2 秒后滑进第一张卡
		conveyor_initial_delay = 2.0f;
		// 卡池与权重照原版 `Challenge.cpp` 的 `IsBungeeBlitzLevel()` 分支
		conveyor_cards = new Godot.Collections.Array<StringName>
		{
			"pvz:flower_pot", "pvz:chomper", "pvz:pumpkin", "pvz:cherry_bomb",
		};
		conveyor_weights = new Godot.Collections.Array<Godot.Collections.Dictionary>
		{
			new Godot.Collections.Dictionary { { "card", "pvz:flower_pot" }, { "weight", 50 } },
			new Godot.Collections.Dictionary { { "card", "pvz:chomper" }, { "weight", 25 } },
			new Godot.Collections.Dictionary { { "card", "pvz:pumpkin" }, { "weight", 15 } },
			new Godot.Collections.Dictionary { { "card", "pvz:cherry_bomb" }, { "weight", 10 } },
		};
		// 迷你游戏首通只有奖杯，不写 `complete_loot`
	}

	/// <summary>
	/// 流程：铺花盆 → 预览僵尸 → 镜头归位 → 卡槽落下 → 小推车 →
	/// 准备安放植物 → 传送带开转 → 开战 → 结算
	///
	/// 原版迷你游戏不念戴夫（`CutScene.cpp` 的台词分支只认冒险模式），所以比 5-5 少一段对话；
	/// 屋顶先铺花盆，否则僵尸空投下来没地方种。
	/// </summary>
	public override async Task run_flow(Node host)
	{
		bind_host(host);
		// 原版 `CutScene::AddFlowerPots()` 对屋顶挑战关铺 3 列
		await plant_flower_pot_columns(3);
		await preview_zombie(new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:cone", "pvz:bucket", "pvz:ladder",
		});
		// 传送带关没有 `choose_card()`：镜头归位与卡槽落下都要自己写
		await camera_back();
		await show_seed_bank();
		await init_lawn_mover();
		await ready_set_plant();
		await start_conveyor();
		await start_battle();
		await gain();
	}
}
