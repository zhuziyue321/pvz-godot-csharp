using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 1-7：前院·白天，20 波（第 10 / 20 波旗帜）；没有新僵尸登场。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
/// 流程写在本文件（首周目没有选卡，改走「设置卡槽」；重打 / 二周目才弹选卡界面）。
///
/// 移植自 `src/core/battle/levels/adventure_01_07.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0107 : BattleLevel
{
	public Adventure0107()
	{
				adventure_level = 7;
		display_name = "1-7";
		scene_id = BattleScenes.FRONT_DAY;
		wave_count = 20;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 7 关一行；权重 0 的只由固定规则放）
		allowed_zombies = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:flag", "pvz:cone", "pvz:pole_vaulter" };
		// 原版本关通关奖励是大嘴花种子包（= `LootAwards.award_plant_id(7)`）
		complete_loot = "chomper_seed_packet";
	}

	/// <summary>
	/// 流程：预览僵尸 → 设置卡槽（首周目没有选卡）→ 小推车 → 准备安放植物 → 开战 → 结算
	/// （本关没有专属演出；要加教程 / 演出 / 改节奏，就在这几步中间插）
	/// 这份脚本就是首周目那套 —— 一周目 / 二周目不共用关卡脚本，二周目另有一份。
	/// </summary>
	public override async Task run_flow(Node host)
	{
				bind_host(host);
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
