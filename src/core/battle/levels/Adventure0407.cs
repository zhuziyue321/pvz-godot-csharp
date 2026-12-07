using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 4-7：后院·浓雾，20 波（原版第 37 关）。
///
/// 雾从**第 4 列**起（原版 `LeftFogColumn()` 第 37~40 关 = 4），比前五关多压两列。
/// 上一关奖励的**星星果**从本关开始进卡池：一次五颗、五个方向，能打身后与上下行。
///
/// 本关特殊僵尸：**铁桶僵尸**（37 关起重新允许）、**小丑僵尸**（37 关单独放行一档）、
/// **矿工僵尸**（36 关起）。允许表就是原版那一行，别按「难度递增」自己加。
/// 首通奖励是磁力菇种子包（`LootAwards` 按第 37 关算，不写 `complete_loot`）。
///
/// 移植自 `src/core/battle/levels/adventure_04_07.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0407 : BattleLevel
{
	public Adventure0407()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_04_07.gd:11");
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_04_07.gd:22");
	}
}
