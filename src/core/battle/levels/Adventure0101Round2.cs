using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 1-1（二周目）：前院·白天，4 波（二周目按原版换算成 20 波）。
///
/// 和首周目那份的区别（`BattleLevels.create_adventure(registries, 1, 2)` 取这一份）：
///   · 地图满 5 行草皮、5 辆小推车 —— 不调 `set_playable_rows` / `set_background` / `set_sod_layers`；
///   · 不播教程，改弹选卡界面（原版 `ChooseSeedsOnCurrentLevel()`：非首周目为 true）；
///   · 开局阳光回到原版二周目的 50（150 只给首周目第 1 关且进度 &lt;= 4）；
///   · 奖励不写 `complete_loot`：二周目由宿主按 `LootAwards` 改判钱袋（见 `docs/模块/二周目.md`）。
///
/// 一关一个脚本：二周目要改本关节奏只动本文件，不在首周目那份里写 `if 周目`。
///
/// 移植自 `src/core/battle/levels/adventure_01_01_round2.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0101Round2 : BattleLevel
{
	public Adventure0101Round2()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_01_round2.gd:12");
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_01_round2.gd:24");
	}
}
