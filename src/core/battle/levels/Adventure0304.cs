using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 3-4：后院·泳池，30 波（原版第 24 关，后院最后一关）。
///
/// 撑杆跳 + 铁桶 + 读报 + 潜水混编：撑杆跳 / 读报只走草地两行（原版
/// `ZombieTypeCanGoInPool()` 不含它们），水池交给铁桶与潜水。
///
/// 首通奖励是**车钥匙**（`LootAwards` 第 24 关；第 4 / 14 / 24 / 34 / 44 关的道具档），
/// 通关后进度推到第 25 关、商店开门（`PlayerProfile.SHOP_UNLOCK_LEVEL`），
/// 戴夫从此不再推销卡槽（`can_sell_card_slot()` 自己会跳过）。
///
/// 一关一个脚本：改这一关的节奏只动本文件；二周目的波数换算在
/// `BattleLevel.get_wave_count()`，不要在这里展开。泳池规则见 `docs/模块/关卡3-1~3-4.md`。
///
/// 移植自 `src/core/battle/levels/adventure_03_04.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0304 : BattleLevel
{
	public Adventure0304()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_03_04.gd:15");
	}

	/// <summary>
	/// 流程：戴夫推销卡槽 → 预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_03_04.gd:25");
	}
}
