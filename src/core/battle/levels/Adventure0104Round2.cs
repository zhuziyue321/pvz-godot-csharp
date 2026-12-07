using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 1-4（二周目）：前院·白天，10 波（二周目换成 20 波）。
///
/// 和首周目那份的区别：不掀最后两行草皮（满 5 行直接开打，没有 `roll_sod()`），
/// 不设卡槽改弹选卡；奖励交给 `LootAwards` 判钱袋（不写 `complete_loot`）。
///
/// 移植自 `src/core/battle/levels/adventure_01_04_round2.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0104Round2 : BattleLevel
{
	public Adventure0104Round2()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_04_round2.gd:7");
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_04_round2.gd:17");
	}
}
