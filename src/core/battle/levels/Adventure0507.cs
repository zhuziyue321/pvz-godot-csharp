using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 5-7：屋顶·白天，30 波（二周目 40）。
///
/// 屋顶第七关：开局预铺 4 列花盆，没有戴夫开场。
/// 出怪把梯子与投石车混在一起：梯子给后面的僵尸开路，投石车隔着一排植物砸后排；
/// 蹦极也会从天上下来偷植物（本关允许蹦极，行为见 `docs/模块/僵尸.md` §蹦极、§梯子、§投石车）。
/// 波数比 5-6 多 10，二周目 40。
///
/// 首通奖励是金盏花种子包（`LootAwards` 按第 47 关算，index 38），不写 `complete_loot`。
///
/// 移植自 `src/core/battle/levels/adventure_05_07.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0507 : BattleLevel
{
	public Adventure0507()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_05_07.gd:11");
	}

	/// <summary>
	/// 流程：铺花盆 → 预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_05_07.gd:22");
	}
}
