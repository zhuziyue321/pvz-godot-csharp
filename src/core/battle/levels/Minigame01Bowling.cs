using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 迷你游戏「坚果保龄球」（原版 `GAMEMODE_CHALLENGE_WALLNUT_BOWLING`，挑战表第 1 关）
///
/// 规则照 `../stabledecompile-master/Lawn/Challenge.cpp` 的 `IsWallnutBowlingLevel` 分支：
///   · 白天前院、20 波、首波 2 秒、出怪点数 ×4；
///   · 不选卡、不播「准备…安放…植物」、镜头直接归位；
///   · 传送带卡槽：开局一张坚果，之后每 4 秒左右补一张（坚果 85% / 爆炸坚果 15%，上限 10 张）；
///   · 没有阳光掉落，也没有铲子；
///   · 允许的僵尸：普通 / 路障 / 铁桶 / 撑杆跳 / 读报（旗帜僵尸由旗帜波固定放）；
///   · 旗帜波之后 45 秒才来下一波（原版 `ZOMBIE_COUNTDOWN_BEFORE_FLAG`）。
///
/// 点击草坪不是种植：`BowlingMode.launch()` 会在点击的那一行放出一颗
/// `BowlingNut`，沿行向右滚，撞到僵尸后向相邻行弹开（规则见 `docs/模块/坚果保龄球.md`）。
///
/// 移植自 `src/core/battle/levels/minigame_01_bowling.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Minigame01Bowling : BattleLevel
{
	public Minigame01Bowling()
	{
				adventure_level = 0;
		display_name = "坚果保龄球";
		scene_id = BattleScenes.FRONT_DAY;
		wave_count = 20;
		first_wave_delay = 2.0f;
		can_choose_cards = false;
		starting_sun = 0;
		is_bowling = true;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 的坚果保龄球一行）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:flag", "pvz:cone", "pvz:pole_vaulter", "pvz:bucket", "pvz:newspaper",
		};
		zombie_points_multiplier = 4.0f;
		respect_zombie_first_wave = true;
		// 解锁雪人后进随机池（原版 `Challenge::InitZombieWaves()` 末尾统一追加）
		yeti_in_random_pool = true;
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
		show_shovel = false;
		camera_init_x = BattleCamera.CAM_POS_ORI;
	}

	/// <summary>
	/// 入场：原版把这一关算作「非滚动过场」，镜头不右移看僵尸，直接开打。
	/// 传送带三步自己排：装配 → 整条落下 → 小推车 → 皮带开转 → 开战 → 奖杯。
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
