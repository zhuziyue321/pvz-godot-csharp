using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 坚果保龄球红线：显示 / 隐藏草坪上那条发射区红线（只影响视觉，不参与判定）。
///
/// 首周目 1-5 的流程是「戴夫说到保龄球时显示」；重打 / 迷你游戏一进关就有。
/// 关卡脚本用 `bowling_stripe()` 兜底，防止戴夫那段被跳过时红线一直藏着。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_bowling_stripe.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventBowlingStripe : BattleTimelineEvent
{
	public bool visible = true;

	public override void run(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/timeline/events/battle_event_bowling_stripe.gd:11");
	}
}
