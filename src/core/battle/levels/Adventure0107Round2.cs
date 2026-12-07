using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 1-7（二周目）：前院·白天，20 波（第 10 / 20 波旗帜；二周目 20 + 10 = 30 波）。
///
/// 和首周目那份的区别只有流程：首周目不弹选卡（`set_seed_bank()`），二周目弹选卡；
/// 奖励交给 `LootAwards` 判钱袋（不写 `complete_loot`）。
///
/// 1-8 起正本本来就是选卡流程，二周目共用，不再建 `_round2` 副本
/// （`BattleLevels.ROUND_VARIANT_LAST_LEVEL`）。
///
/// 移植自 `src/core/battle/levels/adventure_01_07_round2.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0107Round2 : BattleLevel
{
	public Adventure0107Round2()
	{
				adventure_level = 7;
		display_name = "1-7";
		scene_id = BattleScenes.FRONT_DAY;
		wave_count = 20;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 7 关一行；权重 0 的只由固定规则放）
		allowed_zombies = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:flag", "pvz:cone", "pvz:pole_vaulter" };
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
