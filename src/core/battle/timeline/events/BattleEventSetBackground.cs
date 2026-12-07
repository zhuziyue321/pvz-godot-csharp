using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 换成本关的底图（原版首周目前四关共用 `IMAGE_BACKGROUND1UNSODDED` 未铺草皮版）。
///
/// 与可玩行 / 草皮层分开列，是因为三者各自可省：有的关只换行、有的关只换底图。
/// 二周目起宿主整份忽略（二周目不换底图）。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_set_background.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventSetBackground : BattleTimelineEvent
{
	/// <summary>
	/// 底图路径（`res://` 绝对路径，走 `AssetRegistry`）
	/// </summary>
	public string path = "";

	public override async Task run(Node host)
	{
		if (host is BattleScreen screen)
			screen.set_unsodded_background(path);
		await wait_seconds(host, 0.0f);
	}
}
