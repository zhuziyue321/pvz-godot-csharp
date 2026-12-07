using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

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
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_03_round2.gd:7");
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_03_round2.gd:17");
	}
}
