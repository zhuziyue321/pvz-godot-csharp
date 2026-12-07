using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 1-3（二周目）：前院·白天，8 波（二周目换成 20 波）。
///
/// 和首周目那份的区别：不摆「未铺草皮底图 + 三行草皮」的地图（满 5 行直接开打），
/// 不设卡槽改弹选卡；奖励交给 `LootAwards` 判钱袋（不写 `complete_loot`）。
///
/// 移植自 `src/core/battle/levels/adventure_01_03_round2.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0103Round2 : BattleLevel
{
	public Adventure0103Round2()
	{
				adventure_level = 3;
		display_name = "1-3";
		scene_id = BattleScenes.FRONT_DAY;
		wave_count = 8;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 3 关一行；权重 0 的只由固定规则放）
		allowed_zombies = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:flag", "pvz:cone" };
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override async Task run_flow(Node host)
	{
				bind_host(host);
		await preview_zombie();
		await choose_card();
		await init_lawn_mover();
		await ready_set_plant();
		await start_battle();
		await gain();
	}
}
