using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 相机从「展示僵尸」的预览位回到草坪原位。
///
/// 宿主负责收掉预览僵尸并等镜头移动完成；选卡结束时也会走同一条归位路径，
/// 所以 1-1 流程里叠在选卡之后的这次调用通常直接返回，不会白等一轮。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_camera_back.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventCameraBack : BattleTimelineEvent
{
	public override async Task run(Node host)
	{
		if (host is BattleScreen screen)
			await screen.play_camera_back();
		else
			await wait_seconds(host, 0.0f);
	}
}
