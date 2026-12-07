using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 2-7：前院·夜晚，20 波（第 10 / 20 波旗帜）。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 原版第 17 关允许表：普通 / 旗帜 / 路障 / 铁网门 / 橄榄球（铁桶 / 报纸在 17 关是 0）。
/// 没有新登场僵尸；铁网门与橄榄球沿用前面的登场关。
/// 墓碑变多：4 列 1、5 列 2、6 列 2、7 列 3、8 列 3（共 11 座，原版 `mLevel == 17/18/19` 那一支）。
///
/// 移植自 `src/core/battle/levels/adventure_02_07.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0207 : BattleLevel
{
	public Adventure0207()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_02_07.gd:11");
	}

	/// <summary>
	/// 流程：预览僵尸 → 立墓碑 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// 首通奖励走 `LootAwards`：第 17 关是寒冰菇种子包。
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_02_07.gd:31");
	}
}
