using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 迷你游戏「坚果保龄球2」（原版 `GAMEMODE_CHALLENGE_WALLNUT_BOWLING_2`，挑战表下标 32）
///
/// 与迷你游戏 01 的差别全在 `Challenge.cpp` 的 `IsWallnutBowlingLevel()` 分支里：
///   · 30 波（原版 `mNumWaves = 30`，01 是 20）；
///   · 出怪表多两种：铁网门（`ZOMBIE_DOOR`）、舞王（`ZOMBIE_DANCER`）；
///   · 传送带卡池多一张**巨型坚果**（原版权重 坚果 85 / 爆炸 15 / 巨型 15）——
///     巨型坚果 2 倍体型 2 倍速，撞谁都是 1800 一次碾过去，而且不换行（见 `BowlingNut`）；
///   · 其余照旧：白天前院、首波 2 秒、点数 ×4、不掉天降阳光、没有铲子、旗帜波后 45 秒。
///
/// 点击草坪不是种植：`BowlingMode.launch()` 会在点击的那一行放出一颗
/// `BowlingNut`，沿行向右滚，撞到僵尸后向相邻行弹开（规则见 `docs/模块/坚果保龄球.md`）。
///
/// 移植自 `src/core/battle/levels/minigame_02_bowling2.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Minigame02Bowling2 : BattleLevel
{
	public Minigame02Bowling2()
	{
				adventure_level = 0;
		display_name = "坚果保龄球2";
		scene_id = BattleScenes.FRONT_DAY;
		wave_count = 30;
		first_wave_delay = 2.0f;
		can_choose_cards = false;
		starting_sun = 0;
		is_bowling = true;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 的坚果保龄球 2 一行）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:flag", "pvz:cone", "pvz:pole_vaulter", "pvz:bucket",
			"pvz:newspaper", "pvz:screen_door", "pvz:dancer",
		};
		zombie_points_multiplier = 4.0f;
		respect_zombie_first_wave = true;
		// 解锁雪人后进随机池（原版 `Challenge::InitZombieWaves()` 末尾统一追加）
		yeti_in_random_pool = true;
		flag_wave_gap = true;
		conveyor_mode = true;
		conveyor_cards = new Godot.Collections.Array<StringName>
		{
			"pvz:wall_nut_bowling", "pvz:explode_o_nut", "pvz:giant_wall_nut",
		};
		conveyor_weights = new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary { { "card", "pvz:wall_nut_bowling" }, { "weight", 85 } },
			new GodotDictionary { { "card", "pvz:explode_o_nut" }, { "weight", 15 } },
			new GodotDictionary { { "card", "pvz:giant_wall_nut" }, { "weight", 15 } },
		};
		conveyor_initial_cards = new Godot.Collections.Array<StringName> { "pvz:wall_nut_bowling" };
		starting_cards = new Godot.Collections.Array<StringName> { "pvz:wall_nut_bowling" };
		drop_sky_sun = false;
		show_shovel = false;
		camera_init_x = BattleCamera.CAM_POS_ORI;
	}

	/// <summary>
	/// 入场：与迷你游戏 01 同一条非滚动过场，只是出怪与卡池不同。
	/// </summary>
	public override async Task run_flow(Node host)
	{
				bind_host(host);
		await setup_conveyor();
		if (_is_flow_cancelled())
			return;
		await show_seed_bank();
		if (_is_flow_cancelled())
			return;
		await init_lawn_mover();
		if (_is_flow_cancelled())
			return;
		await start_conveyor();
		if (_is_flow_cancelled())
			return;
		await start_battle();
		if (_is_flow_cancelled())
			return;
		await gain(complete_loot);
	}

	public bool _is_flow_cancelled()
	{
				return _is_cancelled();
	}
}
