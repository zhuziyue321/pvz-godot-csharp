using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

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
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_05_02.gd:11");
	}

	/// <summary>
	/// 流程：铺花盆 → 预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_05_02.gd:22");
	}
}
