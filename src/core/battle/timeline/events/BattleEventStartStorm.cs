using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 起本关的暴雨夜（原版 `Challenge::StartLevel()` 的暴雨夜分支：`PlayFoley(FOLEY_RAIN)`
/// + `mChallengeState = FLASH_1 / counter = 400`）。
///
/// 只有 4-10 调它。排在流程第一步：从过场开始整块草坪就是黑的，闪电随时会打。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_start_storm.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventStartStorm : BattleTimelineEvent
{
	public static readonly StringName HOST_METHOD = "start_storm_weather";

	public override void run(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/timeline/events/battle_event_start_storm.gd:11");
	}
}
