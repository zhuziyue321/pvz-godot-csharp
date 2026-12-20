using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 1-5（二周目）：前院·白天，**坚果保龄球**（原版 `IsWallnutBowlingLevel()` 的冒险分支）。
///
/// 和首周目那份的区别：
///   · 不摆铲子教学用的 3 株豌豆（草坪是空的，`initial_plants` 整个不写）；
///   · 不播戴夫开场 7 句 / 铲子教学，只从「我们去玩保龄球！」说起（原版重打 / 二周目的那一支）；
///   · 红线一进关就有；传送带 / 小推车 / 第一波的时序与首周目完全一致；
///   · 波数 8 → 二周目按原版换算成 20（保龄球关不加出怪点数，见 `BattleLevel.get_wave_count()`）。
///
/// 一关一个脚本：改二周目这一关的节奏只动本文件。
///
/// 移植自 `src/core/battle/levels/adventure_01_05_round2.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0105Round2 : BattleLevel
{
	/// <summary>
	/// 二周目只播这 5 句（原版 `CRAZY_DAVE_2405` 起，第 1 句带 `show_bowling_stripe`）
	/// </summary>
	public static readonly GodotArray DAVE_SURPRISE_REPLAY = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"我们去玩保龄球！{MOUTH_SMALL_SMILE}" }, { (Variant)"event", (Variant)"show_bowling_stripe" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"{SHOW_WALLNUT}嘿，拿好这个坚果！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"为什么我要给你坚果？{MOUTH_SMALL_OH}" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"因为我疯了！！！！！{MOUTH_BIG_SMILE}" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"现在出发！快给我赢个冠军回来！！！{MOUTH_BIG_SMILE} {SCREAM}" } },
	};

	public Adventure0105Round2()
	{
				adventure_level = 5;
		display_name = "1-5";
		scene_id = BattleScenes.FRONT_DAY;
		wave_count = 8;
		// 原版坚果保龄球 `mZombieCountDown = 200` tick
		first_wave_delay = 2.0f;
		// 本关允许出怪（原版 `InitZombieWavesForLevel()`：保龄球 + 非首周目改走
		// `Challenge::InitZombieWaves()` 的保龄球分支 → 普 / 路障 / 铁桶 / 撑杆 / 读报；旗帜只由旗帜波固定放）
		allowed_zombies = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:flag", "pvz:cone", "pvz:pole_vaulter", "pvz:bucket", "pvz:newspaper" };
		// 保龄球：不选卡、没有阳光账户、点草坪发射而不是种植
		can_choose_cards = false;
		starting_sun = 0;
		is_bowling = true;
		zombie_points_multiplier = 4.0f;
		flag_wave_gap = true;
		conveyor_mode = true;
		conveyor_cards = new Godot.Collections.Array<StringName> { "pvz:wall_nut_bowling", "pvz:explode_o_nut" };
		conveyor_weights = new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary { { "card", "pvz:wall_nut_bowling" }, { "weight", 85 } },
			new GodotDictionary { { "card", "pvz:explode_o_nut" }, { "weight", 15 } },
		};
		conveyor_initial_cards = new Godot.Collections.Array<StringName> { "pvz:wall_nut_bowling" };
		starting_cards = new Godot.Collections.Array<StringName> { "pvz:wall_nut_bowling" };
		drop_sky_sun = false;
		show_shovel = true;
		camera_init_x = BattleCamera.CAM_POS_ORI;
	}

	/// <summary>
	/// 流程：画铲子 → 红线 → 戴夫 5 句 → 传送带 / 卡槽 / 小推车 → 皮带 → 开战 → 结算
	/// （没有预览僵尸：原版 `CutScene::IsNonScrollingCutscene()`）
	/// </summary>
	public override async Task run_flow(Node host)
	{
				bind_host(host);
		await reveal_shovel();
		await bowling_stripe(true);
		await dave_dialog(DAVE_SURPRISE_REPLAY);
		await setup_conveyor();
		await show_seed_bank();
		await init_lawn_mover();
		await start_conveyor();
		await start_battle(wave_count, allowed_zombies);
		await gain();
	}
}
