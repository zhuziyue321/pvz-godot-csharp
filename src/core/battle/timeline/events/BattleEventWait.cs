using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 纯等待 seconds 秒（关卡演出 / 节奏用）。
///
/// 与 Dream `LevelScriptBase.wait()` 对应：关卡脚本里 `await wait_seconds(2.0)` 就停两秒。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_wait.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventWait : BattleTimelineEvent
{
	public float wait_time = 1.0f;

	public override void run(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/timeline/events/battle_event_wait.gd:10");
	}
}
