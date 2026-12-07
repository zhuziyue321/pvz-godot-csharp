using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 5-3：屋顶·白天，20 波（二周目 30）。
///
/// 屋顶第三关：开局预铺 4 列花盆，没有戴夫开场。
/// 新僵尸是**梯子僵尸**（`pvz:ladder`，原版 `mStartingLevel = 43` / `mFirstAllowedWave = 10`）：
/// 扛着梯子走到坚果 / 高坚果 / 南瓜头前把梯子架上，之后自己和其他僵尸都从梯子上翻过去，
/// 不再啃那株植物。行为见 `docs/模块/僵尸.md` §梯子。
///
/// 首通奖励是咖啡豆种子包（`LootAwards` 按第 43 关算，index 35），不写 `complete_loot`。
///
/// 移植自 `src/core/battle/levels/adventure_05_03.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0503 : BattleLevel
{
	public Adventure0503()
	{
		
		adventure_level = 43;
		display_name = "5-3";
		scene_id = BattleScenes.ROOF;
		wave_count = 20;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 43 关一行；旗帜只由旗帜波固定放）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:flag", "pvz:cone", "pvz:ladder",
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
