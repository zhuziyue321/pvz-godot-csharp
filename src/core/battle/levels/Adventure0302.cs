using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 3-2：后院·泳池，20 波（原版第 22 关）。
///
/// 铁桶 / 读报 / 橄榄球下水：水里只能出普通 / 路障 / 铁桶 / 旗帜与纯水生（原版
/// `ZombieTypeCanGoInPool()`），读报 / 橄榄球只走草地两行（见 `ZombieWaves.can_enter_pool()`）。
///
/// 首通奖励是三线射手种子包（`LootAwards` 按第 22 关算）；通关后解锁迷你游戏
/// （`AdventureProgress.MINIGAMES_UNLOCK_LEVEL` —— 原版是第 5 波后掉礼物，本作在结算那一刻给，
/// 差异见 `docs/模块/关卡3-1~3-4.md` §1）。
///
/// 开场戴夫按原版卖卡槽（12~24 关，见 `BattleLevel.can_sell_card_slot()`）。
///
/// 一关一个脚本：改这一关的节奏只动本文件；二周目的波数换算在
/// `BattleLevel.get_wave_count()`，不要在这里展开。泳池规则见 `docs/模块/关卡3-1~3-4.md`。
///
/// 移植自 `src/core/battle/levels/adventure_03_02.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0302 : BattleLevel
{
	public Adventure0302()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_03_02.gd:17");
	}

	/// <summary>
	/// 流程：戴夫推销卡槽 → 预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_03_02.gd:27");
	}
}
