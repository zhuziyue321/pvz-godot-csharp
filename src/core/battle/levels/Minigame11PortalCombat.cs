using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 迷你游戏「斗转星移」（原版 `GAMEMODE_CHALLENGE_PORTAL_COMBAT`，挑战表第 11 号）。
///
/// 规则照 `../stabledecompile-master/Lawn/Challenge.cpp` 的传送门分支：
///   · 前院·夜晚（原版 `Board::InitLevel()` 把这一关归进 `BACKGROUND_2_NIGHT`）、20 波、首波 2 秒、出怪点数 ×2；
///   · 不选卡、不播「准备…安放…植物」；卡从传送带来，皮带 1.5 倍速（原版 `GetConveyorBeltSpeedMultiplier()`）；
///   · 卡池：豌豆 25 / 双发 20 / 火炬树桩 10 / 仙人掌 15 / 坚果 15 / 樱桃 15，第一张 2 秒后到；
///   · 没有阳光掉落；小推车照常；
///   · 允许的僵尸：普通 / 铁桶 / 橄榄球 / 气球（旗帜僵尸由旗帜波固定放）；
///   · 旗帜波之后 45 秒才来下一波；
///   · 四扇传送门与穿门判定见 `PortalCombat`，镜头走正常右移预览（原版不在非滚动名单里）。
///
/// 出怪允许表照 `gZombieAllowedLevels` 的这一行：普通 / 铁桶 / 橄榄球 / 气球，只有 4 种。
/// </summary>
public partial class Minigame11PortalCombat : BattleLevel
{
	public Minigame11PortalCombat()
	{
		adventure_level = 0;
		display_name = "斗转星移";
		scene_id = BattleScenes.FRONT_NIGHT;
		wave_count = 20;
		first_wave_delay = 2.0f;
		can_choose_cards = false;
		starting_sun = 0;
		is_portal_combat = true;
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:bucket", "pvz:football", "pvz:balloon",
		};
		zombie_points_multiplier = 2.0f;
		respect_zombie_first_wave = true;
		// 解锁雪人后进随机池（原版 `Challenge::InitZombieWaves()` 末尾统一追加）
		yeti_in_random_pool = true;
		flag_wave_gap = true;
		conveyor_mode = true;
		conveyor_cards = new Godot.Collections.Array<StringName>
		{
			"pvz:peashooter", "pvz:repeater", "pvz:torchwood", "pvz:cactus",
			"pvz:wall_nut", "pvz:cherry_bomb",
		};
		conveyor_weights = new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary { { "card", "pvz:peashooter" }, { "weight", 25 } },
			new GodotDictionary { { "card", "pvz:repeater" }, { "weight", 20 } },
			new GodotDictionary { { "card", "pvz:torchwood" }, { "weight", 10 } },
			new GodotDictionary { { "card", "pvz:cactus" }, { "weight", 15 } },
			new GodotDictionary { { "card", "pvz:wall_nut" }, { "weight", 15 } },
			new GodotDictionary { { "card", "pvz:cherry_bomb" }, { "weight", 15 } },
		};
		// 原版开局皮带上一张卡都没有，`mConveyorBeltCounter = 200`（2 秒后第一张）
		conveyor_initial_cards = new Godot.Collections.Array<StringName> {  };
		conveyor_initial_delay = 2.0f;
		// 原版 `GetConveyorBeltSpeedMultiplier() = 1.5`：皮带转得快 = 补卡间隔 ×(1/1.5)
		conveyor_interval_scale = 1.0f / 1.5f;
		drop_sky_sun = false;
		show_shovel = true;
	}

	/// <summary>
	/// 流程：预览僵尸 → 镜头归位 → 装配传送带 → 卡槽落下 → 小推车 → 准备安放植物 → 皮带开转 → 开战 → 结算
	///
	/// 不选卡；原版这一关不在「非滚动过场」名单里，也不在 `mReadySetPlantTime = 0` 名单里，
	/// 所以照冒险关走预览 + 镜头归位 + 准备安放植物，卡槽走传送带装配 / 落下。
	/// </summary>
	public override async Task run_flow(Node host)
	{
		bind_host(host);
		await preview_zombie();
		if (_is_flow_cancelled())
			return;
		await camera_back();
		if (_is_flow_cancelled())
			return;
		await setup_conveyor();
		if (_is_flow_cancelled())
			return;
		await show_seed_bank();
		if (_is_flow_cancelled())
			return;
		await init_lawn_mover();
		if (_is_flow_cancelled())
			return;
		// 原版 `StartLevelIntro()` 没有把本关列进 `mReadySetPlantTime = 0` 的名单（不选卡也照播红字）
		await ready_set_plant();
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
