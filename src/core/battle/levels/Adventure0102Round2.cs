using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 1-2（二周目）：前院·白天，6 波（二周目换成 20 波）。
///
/// 和首周目那份的区别：
///   · 不铺三行草皮（满 5 行直接开打）；
///   · 不播向日葵教程，改弹选卡界面；
///   · 首波不再等 50 秒 —— 首周目的 `get_first_wave_delay()` 覆写只认 round 1，
///     本文件不覆写，走基类默认 18 秒；
///   · 奖励交给 `LootAwards` 判钱袋（不写 `complete_loot`）。
///
/// 移植自 `src/core/battle/levels/adventure_01_02_round2.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0102Round2 : BattleLevel
{
	public Adventure0102Round2()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_02_round2.gd:11");
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_02_round2.gd:21");
	}
}
