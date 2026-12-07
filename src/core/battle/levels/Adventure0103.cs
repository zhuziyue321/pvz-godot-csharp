using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 1-3：前院·白天，8 波。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 首周目地图：1-2 已经把中间三行铺完，本关**没有铺草动画**（原版
/// `CutScene::StartLevelIntro()` 只给 1 / 2 / 4 关设 `mSodTime`），进关就是
/// 未铺草皮底图 + 三行草皮（`mSodPosition = 1000` 的静态画面）。
///
/// 本关没有任何特殊演出（无教程 / 无铺草 / 无戴夫）：流程就是「三步地图设置 + 标准七步」，
/// 不再拆到基类的公共串里 —— 每关的流程都在自己脚本里看得到。
///
/// 移植自 `src/core/battle/levels/adventure_01_03.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0103 : BattleLevel
{
	public Adventure0103()
	{
				adventure_level = 3;
		display_name = "1-3";
		scene_id = BattleScenes.FRONT_DAY;
		wave_count = 8;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 3 关一行；权重 0 的只由固定规则放）
		allowed_zombies = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:flag", "pvz:cone" };
		// 原版本关通关奖励是坚果墙种子包
		complete_loot = "wall_nut_seed_packet";
	}

	/// <summary>
	/// 首周目地图（原版 `mLevel == 3`）：未铺草皮底图 + 中间三行可种，
	/// 三层草皮进关就是满宽（`mSodTime = 0`）—— 没有 `reveal` 层，所以流程里不用 `roll_sod()`。
	/// </summary>
	public override async Task run_flow(Node host)
	{
				bind_host(host);
		await set_playable_rows(new Godot.Collections.Array<int> { 1, 2, 3 });
		await set_background(UNSODDED_BACKGROUND);
		await set_sod_layers(new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary
			{
				{ "texture", "res://assets/image/background/sod1row.png" },
				{ "position", new Vector2(19.0f, 265.0f) },
			},
			new GodotDictionary
			{
				{ "texture", "res://assets/image/background/sod3row.png" },
				{ "position", new Vector2(15.0f, 149.0f) },
			},
		});
		await preview_zombie();
		// 首周目 1-1~1-7 没有选卡：卡槽由关卡直接设定，镜头归位后紧接卡槽落下
		await camera_back();
		await set_seed_bank();
		await init_lawn_mover();
		await ready_set_plant();
		await start_battle();
		await gain();
	}
}
