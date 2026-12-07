using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 1-4：前院·白天，10 波。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 首周目地图：1-2 / 1-3 已经铺好上三行，本关把**剩下两行**铺满 ——
/// 原版先画固定的 `IMAGE_SOD3ROW`，再用正常底图 `IMAGE_BACKGROUND1`
/// 从草坪左沿（源 x=232）往右揭开，2 秒铺完（`DrawImageF` 的 level == 4 分支）。
///
/// 移植自 `src/core/battle/levels/adventure_01_04.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0104 : BattleLevel
{
	public Adventure0104()
	{
				adventure_level = 4;
		display_name = "1-4";
		scene_id = BattleScenes.FRONT_DAY;
		wave_count = 10;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 4 关一行；权重 0 的只由固定规则放）
		allowed_zombies = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:flag", "pvz:cone" };
		// 原版本关通关奖励是铲子（解锁判定在 `PlayerProfile.is_shovel_unlocked()`）
		complete_loot = "shovel";
	}

	public override async Task run_flow(Node host)
	{
				bind_host(host);
		var zombie_list = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:cone" };

		// 首周目地图：上三行沿用已铺好的草皮（固定层），最后两行用正常底图揭开
		// （`src_x` = 底图草坪左沿 232，落点 (12,0)，铺满 773 宽）
		await set_background(UNSODDED_BACKGROUND);
		await set_sod_layers(new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary
			{
				{ "texture", "res://assets/image/background/sod3row.png" },
				{ "position", new Vector2(15.0f, 149.0f) },
			},
			new GodotDictionary
			{
				{ "texture", "res://pak/images/background1.jpg" },
				{ "position", new Vector2(12.0f, 0.0f) },
				{ "reveal", true },
				{ "width", 773.0f },
				{ "src_x", 232.0f },
			},
		}, new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary
			{
				{ "offset", new Vector2(-3.0f, -198.0f) },
				{ "particle", new Vector2(32.0f, 150.0f) },
			},
			new GodotDictionary
			{
				{ "offset", new Vector2(-3.0f, 203.0f) },
				{ "particle", new Vector2(32.0f, 511.0f) },
			},
		});

		await preview_zombie(zombie_list);
		// 首周目 1-1~1-7 没有选卡：卡槽由关卡直接设定
		await camera_back();
		// 镜头归位之后铺满最后两行（原版 `TimePanLeftEnd == TimeRollSodStart`）
		await roll_sod();
		await set_seed_bank();
		await init_lawn_mover();
		await ready_set_plant();
		await start_battle();
		await gain(complete_loot);
	}
}
