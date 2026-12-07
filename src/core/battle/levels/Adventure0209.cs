using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 2-9：前院·夜晚，20 波（第 10 / 20 波旗帜）。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 原版第 19 关允许表：普通 / 旗帜 / 路障 / 铁网门 / 舞王（伴舞权重 0）。
/// 本关没有新登场僵尸；铁网门与舞王都已在前两关登场。
/// 墓碑 11 座（4 列 1、5 列 2、6 列 2、7 列 3、8 列 3），与 2-7 / 2-8 同一支。
/// 首通奖励不是种子包：第 19 关原版给第二张纸条（`LootRegistry.note_id(2)`）。
///
/// 移植自 `src/core/battle/levels/adventure_02_09.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0209 : BattleLevel
{
	public Adventure0209()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_02_09.gd:12");
	}

	/// <summary>
	/// 流程：预览僵尸 → 立墓碑 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// 首通奖励由 `LootAwards.note_index(19)` 给第二张纸条，这里不写 `complete_loot`。
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_02_09.gd:32");
	}
}
