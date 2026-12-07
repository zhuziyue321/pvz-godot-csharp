using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 1-9：前院·白天，20 波（第 10 / 20 波旗帜）；没有新植物奖励，
/// 首通掉第 1 张僵尸纸条（原版 x-9 分支，`LootAwards.note_index(9) == 1`）。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
/// 流程走基类的默认串（展示僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 战利品）。
///
/// 移植自 `src/core/battle/levels/adventure_01_09.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0109 : BattleLevel
{
	public Adventure0109()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_09.gd:9");
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// （本关没有专属演出；要加教程 / 演出 / 改节奏，就在这几步中间插）
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_09.gd:22");
	}
}
