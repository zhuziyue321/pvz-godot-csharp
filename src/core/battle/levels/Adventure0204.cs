using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 2-4：前院·夜晚，20 波。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 原版第 14 关允许表：普通 / 旗帜 / 路障 / 撑杆跳 / 铁网门（铁桶、报纸在 14 关都是 0）。
/// 墓碑比前三关多：5 列 1、6 列 1、7 列 2、8 列 3（共 7 座，原版 `mLevel == 14` 那一支）。
///
/// 移植自 `src/core/battle/levels/adventure_02_04.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0204 : BattleLevel
{
	public Adventure0204()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_02_04.gd:10");
	}

	/// <summary>
	/// 流程：预览僵尸 → 立墓碑 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_02_04.gd:28");
	}
}
