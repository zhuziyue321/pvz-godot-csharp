using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 5-4：屋顶·白天，30 波（二周目 40）。
///
/// 屋顶第四关：开局预铺 4 列花盆，没有戴夫开场。
/// 出怪是屋顶的硬仗：普 / 旗 / 路障 + 橄榄球 / 跳跳 / 梯子；跳跳与梯子都能越过
/// 前排植物，梯子架好后还会给后面的僵尸开路，行为见 `docs/模块/僵尸.md` §梯子、
/// §跳跳。波数比前两关多 10，二周目 40。
///
/// 首通奖励是**洒水壶**（`LootAwards` 对第 44 关特判返回 `LootRegistry.WATERING_CAN`），
/// 不是植物种子包，同样不写 `complete_loot`。
///
/// 移植自 `src/core/battle/levels/adventure_05_04.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0504 : BattleLevel
{
	public Adventure0504()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_05_04.gd:12");
	}

	/// <summary>
	/// 流程：铺花盆 → 预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_05_04.gd:23");
	}
}
