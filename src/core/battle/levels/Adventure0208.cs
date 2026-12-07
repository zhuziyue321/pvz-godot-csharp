using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 2-8：前院·夜晚，10 波。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 原版第 18 关允许表：普通 / 旗帜 / 路障 / 舞王（伴舞在表里也开着，但权重 0，只由舞王召唤）。
/// 舞王僵尸是这一关的新登场僵尸（`starting_level == 18`，原版中段与最后一波各固定一只），
/// 出场后按 `ZombieDancerComponent` 招呼上 / 下 / 左 / 右四只伴舞。
/// 墓碑照 2-7：4 列 1、5 列 2、6 列 2、7 列 3、8 列 3（共 11 座）。
///
/// 移植自 `src/core/battle/levels/adventure_02_08.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0208 : BattleLevel
{
	public Adventure0208()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_02_08.gd:12");
	}

	/// <summary>
	/// 流程：预览僵尸 → 立墓碑 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// 首通奖励走 `LootAwards`：第 18 关是毁灭菇种子包。
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_02_08.gd:32");
	}
}
