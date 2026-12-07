using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 5-6：屋顶·白天，20 波（二周目 30）。
///
/// 屋顶第六关：开局照 5-1~5-5 预铺第 1~4 列 × 5 行花盆，没有戴夫开场。
/// 本关第一次出**投石车僵尸**（`pvz:catapult`，原版 `mStartingLevel = 46`）：
/// 走到草坪右侧停下，把篮球抛向同行最靠左的植物；行为见 `docs/模块/僵尸.md` §投石车。
///
/// 首通奖励是叶子保护伞种子包（`LootAwards` 按第 46 关算，index 37），不写 `complete_loot`。
///
/// 移植自 `src/core/battle/levels/adventure_05_06.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0506 : BattleLevel
{
	public Adventure0506()
	{
		
		adventure_level = 46;
		display_name = "5-6";
		scene_id = BattleScenes.ROOF;
		wave_count = 20;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 46 关一行；旗帜只由旗帜波固定放）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:flag", "pvz:cone", "pvz:catapult",
		};
	}

	/// <summary>
	/// 流程：铺花盆 → 预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override async Task run_flow(Node host)
	{
				bind_host(host);
		await plant_flower_pot_columns(4);
		await preview_zombie();
		await choose_card();
		await init_lawn_mover();
		await ready_set_plant();
		await start_battle();
		await gain();
	}
}
