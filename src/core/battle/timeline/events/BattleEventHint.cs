using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 教程提示条：把一句话写进战斗场景底部的提示条（原版 `MessageWidget` 的 TUTORIAL 档）。
///
/// 传空串 = 收起提示条（见 `battle_screen.show_tutorial_hint()`）；本事件只管显示，
/// 等多久 / 说什么由关卡脚本的 `run_flow()` 排。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_hint.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventHint : BattleTimelineEvent
{
	/// <summary>
	/// 要显示的台词（空串 = 收起）
	/// </summary>
	public string text = "";

	public override async Task run(Node host)
	{
		if (host is BattleScreen screen)
			screen.show_tutorial_hint(text);
		await wait_seconds(host, 0.0f);
	}
}
