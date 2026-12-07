using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 5-8：屋顶·白天，20 波（二周目 30）。
///
/// 屋顶第八关：开局预铺 4 列花盆，没有戴夫开场。
/// 本关第一次出**巨人僵尸**（`pvz:gargantuar`，原版 `mStartingLevel = 48`）：
/// 不啃植物，走到植物前整格砸掉；半血后会把手里的**小鬼**扔到前面。
/// 小鬼 `pvz:imp` 权重 0，只由巨人投掷，不参与随机出怪。
/// 行为见 `docs/模块/僵尸.md` §巨人 / 红眼 / 小鬼。
///
/// 首通奖励是西瓜投手种子包（`LootAwards` 按第 48 关算，index 39），不写 `complete_loot`。
///
/// 移植自 `src/core/battle/levels/adventure_05_08.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0508 : BattleLevel
{
	public Adventure0508()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_05_08.gd:12");
	}

	/// <summary>
	/// 流程：铺花盆 → 预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_05_08.gd:22");
	}
}
