using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 铺草皮：原版首周目 1-1 在**镜头归位之后**才把草皮从左往右滚开。
///
/// 原版 `CutScene::Update()`：`TimePanLeftEnd = TimeRollSodStart = 6000`，
/// 草皮卷 + 撒泥 + digger 音跑 `TimeRollSodStart..End`（6000~8000ms）；
/// 本作把这一拍做成独立事件，由 1-1 的 `run_flow()` 排在「展示僵尸 → 相机归位」之后。
///
/// 没有草皮层的关（非 1-1 首周目）宿主直接返回，不占时间。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_roll_sod.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventRollSod : BattleTimelineEvent
{
	public override async Task run(Node host)
	{
		if (host is BattleScreen screen)
			await screen.play_sod_reveal();
		else
			await wait_seconds(host, 0.0f);
	}
}
