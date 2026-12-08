using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 关卡戴夫对话：把一段台词交给宿主播完（角色出场 → 逐句等点击 → 离场）。
///
/// 台词内容属于关卡，事件只负责搬运：`lines` 每项 `{"text": String, "event": StringName}`，
/// `event` 非空时宿主在念到那句时按事件名处理（1-5：显示保龄球红线）。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_dave_dialog.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventDaveDialog : BattleTimelineEvent
{
	/// <summary>
	/// 台词数组（由关卡脚本构造，见 `BattleLevel.dave_dialog()`）
	/// </summary>
	public GodotArray lines = new GodotArray {  };

	/// <summary>
	/// 收尾改「被蹦极僵尸拎走」（原版 5-10 首通的 `anim_grab`）
	/// </summary>
	public bool grab_exit = false;

	public override async Task run(Node host)
	{
		if (host is BattleScreen screen)
		{
			if (grab_exit)
			{
				screen.play_dave_dialog_grab(lines);
			}
			else
			{
				screen.play_dave_dialog(lines);
			}
			// 宿主是 `void`（协程），等戴夫讲完离场再走下一步
			await screen.wait_cinematic_idle();
		}
		else
		{
			await wait_seconds(host, 0.0f);
		}
	}
}
