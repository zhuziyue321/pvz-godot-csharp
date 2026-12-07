using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 5-9：屋顶·白天，30 波（二周目 40）。
///
/// 屋顶第九关：开局预铺 4 列花盆，没有戴夫开场。
/// 本关是屋顶的混编硬仗：铁桶 / 小丑 / 蹦极 / 梯子 / 投石车 / 巨人同场，
/// 小丑会炸掉周围一格、巨人半血投小鬼、梯子给后续僵尸开路。
/// 行为分别见 `docs/模块/僵尸.md` §梯子、§投石车、§巨人 / 红眼 / 小鬼，
/// 小丑见 `docs/模块/迷雾僵尸.md` §小丑。
///
/// 首通奖励是**第 5 张纸条**（`LootAwards` 对第 49 关返回 `note_id(5)`），
/// 不是植物种子包，同样不写 `complete_loot`。
///
/// 移植自 `src/core/battle/levels/adventure_05_09.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0509 : BattleLevel
{
	public Adventure0509()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_05_09.gd:13");
	}

	/// <summary>
	/// 流程：铺花盆 → 预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_05_09.gd:25");
	}
}
