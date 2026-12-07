using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 1-2（二周目）：前院·白天，6 波（二周目换成 20 波）。
///
/// 和首周目那份的区别：
///   · 不铺三行草皮（满 5 行直接开打）；
///   · 不播向日葵教程，改弹选卡界面；
///   · 首波不再等 50 秒 —— 首周目的 `get_first_wave_delay()` 覆写只认 round 1，
///     本文件不覆写，走基类默认 18 秒；
///   · 奖励交给 `LootAwards` 判钱袋（不写 `complete_loot`）。
///
/// 移植自 `src/core/battle/levels/adventure_01_02_round2.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0102Round2 : BattleLevel
{
	public Adventure0102Round2()
	{
				adventure_level = 2;
		display_name = "1-2";
		scene_id = BattleScenes.FRONT_DAY;
		wave_count = 6;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 2 关一行；权重 0 的只由固定规则放）
		allowed_zombies = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:flag" };
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override async Task run_flow(Node host)
	{
				bind_host(host);
		var zombie_list = new Godot.Collections.Array<StringName> { "pvz:normal" };
		await preview_zombie(zombie_list);
		await choose_card();
		await init_lawn_mover();
		await ready_set_plant();
		await start_battle();
		await gain();
	}
}
