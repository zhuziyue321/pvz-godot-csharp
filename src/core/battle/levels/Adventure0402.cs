using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 4-2：后院·浓雾，20 波（原版第 32 关）。
///
/// 雾从**第 5 列**起（原版 `LeftFogColumn()` 第 32~36 关 = 5），比 4-1 多盖一列；
/// 浓雾场的夜晚口径、逐格雾 / 清雾 / 吹雾都在 `BattleScenes.FOG` 与 `BattleMap` 里，
/// 关卡不再重复。上一关奖励的路灯花从本关开始进卡池，可以在雾里开洞。
///
/// 新僵尸：**橄榄球僵尸**（`pvz:football`，原版第 32 关起允许）。
/// 首通奖励是仙人掌种子包（`LootAwards` 按第 32 关算，不写 `complete_loot`）。
///
/// 移植自 `src/core/battle/levels/adventure_04_02.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0402 : BattleLevel
{
	public Adventure0402()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_04_02.gd:11");
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_04_02.gd:21");
	}
}
