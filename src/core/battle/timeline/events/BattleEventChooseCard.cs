using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 选卡：`SeedChooserScreen` 未移植，宿主直接放行、不弹自造面板。
///
/// 与 Dream 一样，能不能选卡不在这里判：不能选卡的关卡（传送带 / 预选卡填满）
/// 由关卡参数 `BattleLevel.can_choose_cards = false` 在 `run_flow()` 里整步跳过。
/// 这样事件本身只做一件事——等人，参数不会堆进来。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_choose_card.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventChooseCard : BattleTimelineEvent
{
	public override void run(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/timeline/events/battle_event_choose_card.gd:9");
	}
}
