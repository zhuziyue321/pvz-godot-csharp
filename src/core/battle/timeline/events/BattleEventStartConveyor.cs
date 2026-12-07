using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 传送带开始滚动（原版 `mConveyorBeltCounter` 从这里起算：卡片滑到卡位 + 定时补新卡）。
///
/// 装配出来时皮带是停着的（`SeedBank.conveyor_paused = true`）：过场 / 教程期间不掉卡，
/// 玩家也拿不到卡。排在小推车之后、`start_battle()` 之前那一拍。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_start_conveyor.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventStartConveyor : BattleTimelineEvent
{
	public static readonly StringName HOST_METHOD = "start_conveyor";

	public override async Task run(Node host)
	{
		if (host is BattleScreen screen)
			screen.start_conveyor();
		else
			Log.Warn("传送带开始滚动：宿主没有 start_conveyor()，皮带不会动");
		await wait_seconds(host, 0.0f);
	}
}
