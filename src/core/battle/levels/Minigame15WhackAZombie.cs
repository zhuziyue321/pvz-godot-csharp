using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 迷你游戏「打僵尸」（原版 `GAMEMODE_CHALLENGE_WHACK_A_ZOMBIE`，挑战表下标 29 = 迷你游戏第 15 张）
///
/// 规则照 `../stabledecompile-master/Lawn/Challenge.cpp` 的 `WhackAZombieSpawning()`：
///   · 夜晚前院、12 波；首波 2 秒，之后固定每 20 秒一波（没有旗帜波、不会提前发波）；
///   · 固定 3 格卡槽：土豆地雷 / 咬咬碑 / 冰川菇，不弹选卡；
///   · 开局 9 座墓碑；每波前补到至少 5 座（少几座补几座，至少补 1 座）；
///   · 每波 20 秒里每隔 0.3~2 秒从墓碑里冒 1~3 只（普通 / 路障 / 铁桶，按阶段权重），
///     出土后走得比普通关快（原版 `mVelX = 0.5~1~3`）；
///   · 最后一波 20 只路障 / 铁桶齐出；锤子砸头直接死，砸到头盔只破头盔（900）。
///
/// 空手点草坪 = 挥锤（`WhackAZombieDirector` + `HammerCursor`）；有手持卡时仍按普通种植走。
/// 墓碑在 `battle_manager` 的通用夜晚墓碑模块里，本关只负责「怎么长、怎么放怪」。
///
/// 移植自 `src/core/battle/levels/minigame_15_whack_a_zombie.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Minigame15WhackAZombie : BattleLevel
{
	public Minigame15WhackAZombie()
	{
				adventure_level = 0;
		display_name = "打僵尸";
		scene_id = BattleScenes.FRONT_NIGHT;
		wave_count = 12;
		first_wave_delay = 2.0f;
		is_whack_a_zombie = true;
		rise_zombies_from_graves = false;
		can_choose_cards = false;
		card_slot_count = 3;
		starting_cards = new Godot.Collections.Array<StringName>
		{
			"pvz:potato_mine", "pvz:grave_buster", "pvz:ice_shroom",
		};
		starting_sun = 50;
		drop_sky_sun = false;
		show_shovel = false;
		allowed_zombies = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:cone", "pvz:bucket" };
		respect_zombie_first_wave = false;
		camera_init_x = BattleCamera.CAM_POS_ORI;
		grave_stones = new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary { { "col", 3 }, { "count", 2 } },
			new GodotDictionary { { "col", 4 }, { "count", 2 } },
			new GodotDictionary { { "col", 5 }, { "count", 1 } },
			new GodotDictionary { { "col", 6 }, { "count", 1 } },
			new GodotDictionary { { "col", 7 }, { "count", 1 } },
			new GodotDictionary { { "col", 8 }, { "count", 2 } },
		};
	}

	/// <summary>
	/// 入场：非滚动过场。墓碑先升起来 → 卡槽落下 → 小推车 → 开打 → 奖杯。
	/// 原版这一关不播「准备…安放…植物」（`CutScene` 没有这一段），也不选卡。
	/// </summary>
	public override async Task run_flow(Node host)
	{
				bind_host(host);
		await spawn_graves();
		if (_is_flow_cancelled())
			return;
		await show_seed_bank();
		if (_is_flow_cancelled())
			return;
		await init_lawn_mover();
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
