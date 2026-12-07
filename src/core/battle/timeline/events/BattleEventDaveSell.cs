using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 戴夫推销卡槽扩充：宿主摆出戴夫、报价、弹「是 / 否」框，买不买都接着念完。
///
/// 只搬运一条参数（[member money_hint_level]）；报价 / 扣钱 / 扩容全在宿主
/// `BattleScreen.play_dave_sell()` 里，条件由 `BattleLevel.can_sell_card_slot()` 先判。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_dave_sell.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventDaveSell : BattleTimelineEvent
{
	/// <summary>
	/// 钱不够时是否也要念「攒到 $750 我就卖你点实用的」——原版只有 2-2（第 12 关）这样
	/// </summary>
	public bool money_hint_level = false;

	public override void run(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/timeline/events/battle_event_dave_sell.gd:12");
	}
}
