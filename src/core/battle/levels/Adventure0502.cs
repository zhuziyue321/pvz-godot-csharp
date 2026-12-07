using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 5-2：屋顶·白天，20 波（二周目 30）。
///
/// 屋顶第二关：开局照 5-1 预铺第 1~4 列 × 5 行共 20 个花盆，没有戴夫开场。
/// 出怪沿用屋顶已登场的普 / 旗 / 路障 / 铁桶 / 撑杆跳 / 蹦极，本关没有新僵尸；
/// 蹦极的行为见 `docs/模块/僵尸.md` §蹦极。
///
/// 首通奖励是玉米投手种子包（`LootAwards` 按第 42 关算，index 34），不写 `complete_loot`。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 移植自 `src/core/battle/levels/adventure_05_02.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0502 : BattleLevel
{
	public Adventure0502()
	{
		
		adventure_level = 42;
		display_name = "5-2";
		scene_id = BattleScenes.ROOF;
		wave_count = 20;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 42 关一行；权重 0 的只由固定规则放）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:flag", "pvz:cone", "pvz:bucket", "pvz:pole_vaulter", "pvz:bungee",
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
