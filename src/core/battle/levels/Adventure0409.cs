using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 4-9：后院·浓雾，20 波（原版第 39 关）。
///
/// 雾仍从第 4 列起。
/// 本关没有新登场僵尸：**铁桶**（37 起）、**气球**（33 起）、**跳跳**（38 起）一起上，
/// 三种反制各管一段 —— 磁力菇吸铁桶、仙人掌 / 三叶草管气球、高坚果管跳跳。
///
/// 上一关奖励的**卷心菜投手**从本关开始进卡池：抛物线越过坚果打后排，
/// 但打不到气球（地面伤害）。
/// 首通奖励不是种子包：第 39 关原版给第四张纸条（`LootRegistry.note_id(4)`），
/// 结算走 `LootAwards.adventure_loot()`，这里不写 `complete_loot`。
///
/// 移植自 `src/core/battle/levels/adventure_04_09.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0409 : BattleLevel
{
	public Adventure0409()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_04_09.gd:13");
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_04_09.gd:24");
	}
}
