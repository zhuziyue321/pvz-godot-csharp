using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 「准备…安放…植物」（原版 `REANIM_READYSETPLANT` / `CutScene::Update()` 的 `aTimeReadySetPlant`）。
///
/// 默认排在「小推车入场」与「开战」之间；播不播由 `BattleLevel.can_play_ready_set_plant()` 决定
/// （首周目 1-1 / 1-2 与不选卡的特殊模式不播，见 `docs/模块/战斗.md` §4.1）。
/// 表现由宿主实现（本事件不认识动画节点）。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_ready_set_plant.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventReadySetPlant : BattleTimelineEvent
{
	public override void run(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/timeline/events/battle_event_ready_set_plant.gd:10");
	}
}
